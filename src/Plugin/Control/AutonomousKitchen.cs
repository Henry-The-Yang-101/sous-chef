using System;
using System.Collections.Generic;
using SousChef.Core;
using SousChef.Plugin.Actions;
using UnityEngine;

namespace SousChef.Plugin.Control
{
    internal sealed partial class ChefControl
    {
        private AutonomousKitchen team;
        private bool makingSpace;
        private int InternalOwner { get { return Int32.MaxValue - PlayerNumber; } }

        // Keep neutral bindings between jobs so a held physical button cannot
        // leak into an idle autonomous seat. Stop and round exit restore them.
        private bool HoldSeat()
        {
            if (lease.Owner(Now) == InternalOwner) return scheme != null;
            if (!lease.Claim(InternalOwner, Now, true)) return false;
            Restore(); Install(); navigationSequence = 0;
            return true;
        }

        // The bridge owns one round-scoped dispatcher. Only the normal P2
        // endpoint can observe or stop it. No additional network input path.
        internal sealed class AutonomousKitchen : IDisposable
        {
            private sealed class Cook
            {
                public ChefControl Control;
                public TaskActions Planner;
                public KitchenChoice Choice;
                public long Steps;
                public float LastProgress, LastMovement, PassingUntil, HoldUntil, PassRequestedAt = -1;
                public Vector3 LastPosition;
                public Collider LastSupport;
                public void TrackPosition(float time)
                {
                    var chef = Control.target;
                    var support = chef.GroundCollider;
                    var position = support == null ? chef.transform.position :
                        support.transform.InverseTransformPoint(chef.transform.position);
                    if (LastSupport == support && (position - LastPosition).sqrMagnitude < .5625f) return;
                    LastPosition = position; LastSupport = support; LastMovement = time;
                }
                public readonly Dictionary<string, float> RetryAfter = new Dictionary<string, float>();
            }
            private readonly List<Cook> cooks = new List<Cook>();
            private readonly ChefControl primary;
            private readonly PartnerWork partners = new PartnerWork();
            private readonly Queue<object> events = new Queue<object>();
            private long sequence;
            internal bool stopped;
            private float nextPlan, elapsed, nextPass;
            private string error;

            internal AutonomousKitchen(ChefControl control, bool pair)
            {
                primary = control;
                if (pair) Add(new ChefControl(PlayerInputLookup.Player.One));
                Add(primary);
                if (pair)
                    foreach (var cook in cooks)
                    {
                        cook.Planner.Area.Peer = cooks.Find(peer => peer != cook).Planner.Area;
                        cook.Control.navigation.CoordinatePortals = true;
                    }
            }
            private void Add(ChefControl control)
            {
                control.team = this;
                control.navigation.CoordinatedWalking = true;
                var planner = NewTask(control, control.interactions);
                planner.Area = new KitchenAccess { Player = control.PlayerNumber };
                planner.ActiveAssembly = id => {
                    foreach (var peer in cooks)
                        if (peer.Control != control && peer.Choice != null && peer.Choice.Key == id &&
                            peer.Control.tasks.Run.Running) return peer.Control.tasks;
                    return null;
                };
                cooks.Add(new Cook { Control = control, Planner = planner });
            }
            private TaskActions NewTask(ChefControl control, InteractionActions child)
            {
                var task = new TaskActions(control.navigation, child, control.Buttons, control.FinishLogistics) { Coordinated = true, Partners = partners };
                task.IncomingIngredient = id => {
                    foreach (var peer in cooks)
                        if (peer.Control != control && peer.Choice?.Support?.Id == id && peer.Control.tasks.Run.Running)
                            return peer.Choice.Portion;
                    return null;
                };
                task.Replacement = previous => {
                    // Native scoring consumes the oldest matching ticket, which
                    // may differ from the one whose plate just reached the window.
                    foreach (var next in AssemblyOrders.Observe())
                    {
                        if (next.Controller != previous.Controller || next.Recipe != previous.Recipe || partners.Covers(next.Id) ||
                            cooks.Exists(other => other.Choice != null && other.Choice.Key == next.Id)) continue;
                        var owner = cooks.Find(cook => cook.Control == control);
                        if (owner == null || owner.Choice == null) return null;
                        Record(owner, "retargeted", next.Id);
                        return next;
                    }
                    return null;
                };
                task.ReservedByOther = (requester, item) => {
                    if (partners.Uses(item)) return true;
                    foreach (var other in cooks)
                        if (other.Control != control && other.Control.tasks.Reserves(item)) return true;
                    return false;
                };
                return task;
            }
            private void Record(Cook cook, string outcome, string reason)
            {
                var choice = cook.Choice;
                events.Enqueue(Json.Object("sequence", ++sequence, "time", Time.realtimeSinceStartup,
                    "player", cook.Control.PlayerNumber, "outcome", outcome, "reason", reason,
                    "job", choice.Key, "action", choice.Request.Action, "offer", choice.Offer.Describe(outcome),
                    "steps", cook.Control.tasks.Steps));
                while (events.Count > 48) events.Dequeue();
            }
            internal object Describe()
            {
                var agents = new List<object>();
                foreach (var cook in cooks)
                {
                    var control = cook.Control;
                    var target = control.target;
                    var item = target == null ? null : ActionObservations.Held(target);
                    var destination = control.tasks.IntendedTarget;
                    agents.Add(Json.Object("player", control.PlayerNumber, "reason", control.unavailable,
                        "claimed", control.lease.Owner(control.Now) != 0, "suspended", control.suspendedAt >= 0,
                        "reservations", control.tasks.ReservationIds(),
                        "deferred", cook.Choice == null && !stopped ? cook.Planner.DeferredOrders.ToArray() : null,
                        "access", cook.Planner.Area.Describe(), "position", target == null ? null : Values.Vector(target.transform.position),
                        "held", item == null ? null : item.name, "heldId", item == null ? null : (object)item.GetInstanceID(),
                        "target", destination == null ? null : destination.name, "targetId", destination == null ? null : (object)destination.GetInstanceID(),
                        "makingSpace", control.makingSpace, "job", cook.Choice == null ? null : cook.Choice.Key, "action", cook.Choice == null ? null : control.tasks.Describe(),
                        "navigation", control.navigation.Action.Reason, "portal", control.navigation.DescribePortal(),
                        "stalledSeconds", cook.Choice == null ? 0 : elapsed - cook.LastProgress));
                }
                return Json.Object("mode", cooks.Count == 2 ? "auto" : "auto-assist", "stopped", stopped,
                    "error", error, "partners", partners.Describe(), "agents", agents, "events", events.ToArray());
            }

            internal void Tick(KitchenGate gate)
            {
                bool local = gate.InRound && gate.Role == "host";
                // The P2 control server answers status inside its Tick. Retire
                // the team's jobs before that first out-of-round response,
                // alongside each seat's normal binding and lease teardown.
                if (local != primary.localRound || local && primary.flow != gate.Flow)
                {
                    if (local) { stopped = false; events.Clear(); sequence = 0; elapsed = nextPlan = nextPass = 0; error = null; }
                    partners.Clear();
                    foreach (var cook in cooks)
                    {
                        cook.RetryAfter.Clear(); cook.Choice = null;
                        cook.Planner.Reset("round_changed"); cook.Planner.Area.Clear(); cook.Planner.DeferredOrders.Clear();
                        cook.PassRequestedAt = -1; cook.HoldUntil = cook.PassingUntil = 0;
                    }
                }
                foreach (var cook in cooks) cook.Control.Tick(gate);
                if (stopped || !local) return;
                foreach (var cook in cooks)
                {
                    var control = cook.Control;
                    if (control.unavailable != null)
                    {
                        if (control.unavailable == "paused" || control.unavailable == "game_unfocused") return;
                        if (!control.PreservingSuspension(control.unavailable) && cook.Choice != null)
                        {
                            Record(cook, "interrupted", control.unavailable);
                            cook.Choice = null;
                        }
                        // Never start P1 in a single-player, ambiguous or remote
                        // session. A temporary respawn only affects its own seat.
                        if (control.target == null || control.config == null || !control.config.IsLocal())
                        {
                            foreach (var member in cooks)
                            {
                                member.Control.Revoke("waiting_for_local_chefs");
                                member.Choice = null;
                            }
                            return;
                        }
                        // Travelling between two portals repeatedly is not
                        // evidence of a successful pickup or preparation.
                        if (control.unavailable != "native_transport") cook.LastProgress = elapsed;
                    }
                }
                foreach (var cook in cooks)
                    if (cook.Control.unavailable == null) cook.Control.HoldSeat();
                elapsed += Time.unscaledDeltaTime;
                if (elapsed < nextPlan) return;
                nextPlan = elapsed + .25f;
                try { Plan(); error = null; }
                catch (Exception e)
                {
                    error = e.ToString();
                    Debug.LogWarning("Sous Chef autonomous planning: " + error);
                    nextPlan = elapsed + 1;
                }
            }

            private void ResolveTraffic()
            {
                foreach (var cook in cooks)
                {
                    var control = cook.Control;
                    if (!control.makingSpace || control.unavailable != null) continue;
                    if (elapsed < cook.PassingUntil && (control.navigation.Action.State == "navigating" ||
                        elapsed < cook.HoldUntil)) return;
                    if (control.navigation.Action.State == "navigating") control.navigation.Stop("passing_timeout");
                    control.makingSpace = false;
                    if (control.tasks.Run.Running) control.tasks.Resume();
                    else { control.lease.Revoke("path_cleared"); control.Restore(); }
                }
                if (cooks.Count < 2 || cooks.Exists(cook => cook.Control.unavailable != null)) return;
                foreach (var cook in cooks)
                {
                    if (!cook.Control.tasks.WaitingToPass) cook.PassRequestedAt = -1;
                    else if (cook.PassRequestedAt < 0) cook.PassRequestedAt = elapsed;
                }
                if (elapsed < nextPass) return;
                foreach (var cook in cooks)
                {
                    var control = cook.Control;
                    foreach (var peer in cooks)
                    {
                        var waiting = peer.Control;
                        Vector3 point;
                        if (control == waiting || control.tasks.Run.Running && !control.tasks.CanReassign) continue;
                        bool clearing = waiting.navigation.WaitingFor(control.target);
                        if (clearing)
                        {
                            if (!control.navigation.PassingSpace(control.target, waiting.navigation, out point)) continue;
                        }
                        else if (peer.PassRequestedAt < 0 || elapsed - peer.PassRequestedAt < 1 ||
                            !control.tasks.CanMeetPartner || ActionObservations.Held(control.target) != null ||
                            !control.navigation.ReceivingPosition(control.target, waiting.target.transform.position, out point)) continue;
                        if (control.tasks.Run.Running)
                        {
                            if (!control.tasks.Suspend()) continue;
                            Record(cook, "yielding", clearing ? "clear_teammate_route" : "meet_ingredient_pass");
                        }
                        else if (!control.HoldSeat()) continue;
                        control.makingSpace = true;
                        // Remain clear through the complete landing animation.
                        cook.HoldUntil = elapsed + (waiting.navigation.WaitingAtPortal ? 2.5f : .5f);
                        cook.PassingUntil = cook.HoldUntil + 1.5f;
                        nextPass = cook.PassingUntil + .5f;
                        control.navigation.StartPosition(control.target, control.InternalOwner, waiting.target.gameObject, point, !clearing);
                        return;
                    }
                }
            }

            private void Plan()
            {
                ResolveTraffic();
                var orders = AssemblyOrders.Observe();
                if (cooks.Count > 1)
                    foreach (var cook in cooks)
                        cook.Planner.Area.Observe(cook.Control.unavailable == null ? cook.Control.target : null, cook.Control.navigation, elapsed);
                var taken = new HashSet<string>();
                foreach (var cook in cooks)
                    if (cook.Choice != null && cook.Control.tasks.Run.Running) taken.Add(cook.Choice.Key);
                partners.Observe(primary.localTeammates.FindAll(player => !cooks.Exists(cook => cook.Control.target == player)), orders, taken);
                taken.Clear();
                foreach (var cook in cooks)
                {
                    if (cook.Choice == null) continue;
                    var task = cook.Control.tasks;
                    if (cook.Control.unavailable != null || cook.Control.makingSpace)
                    { taken.Add(cook.Choice.Key); continue; }
                    cook.TrackPosition(elapsed);
                    if (task.Steps != cook.Steps) { cook.Steps = task.Steps; cook.LastProgress = elapsed; }
                    if (!task.Run.Running)
                    {
                        Record(cook, task.Run.State, task.Run.Reason);
                        if (task.Run.State != "succeeded") cook.RetryAfter[cook.Choice.Key] = elapsed + 2;
                        cook.Choice = null;
                    }
                    else if (cook.Choice.Support != null && !cook.Choice.Support.Live && task.CanReassign)
                    {
                        Yield(cook, "support_ticket_expired");
                        continue;
                    }
                    else if (task.CanReassign && task.ProtectingBatch(strandedOnly: true))
                    {
                        Yield(cook, "processor_access_moved_to_peer");
                        continue;
                    }
                    else if (partners.Covers(cook.Choice.Key) && task.CanReassign && !task.ProtectingBatch())
                    {
                        Yield(cook, "partner_covering_ticket");
                        continue;
                    }
                    else if (elapsed - cook.LastProgress > Math.Max(9, task.PendingTransitSeconds + 2) &&
                        (elapsed - cook.LastMovement > 3 || elapsed - cook.LastProgress > 22) &&
                        task.CanReassign && (!task.ProtectingBatch() || elapsed - cook.LastProgress > 30))
                    {
                        Yield(cook, "no_verified_progress");
                        continue;
                    }
                    if (cook.Choice != null) taken.Add(cook.Choice.Key);
                }

                var proposals = new List<KitchenChoice>[cooks.Count];
                for (int i = 0; i < cooks.Count; i++)
                {
                    var cook = cooks[i];
                    var control = cook.Control;
                    proposals[i] = new List<KitchenChoice>();
                    if (control.unavailable != null || control.makingSpace) continue;
                    bool busy = cook.Choice != null;
                    if (busy && !CanInterrupt(cook)) continue;
                    foreach (var choice in cook.Planner.Choices(control.target, orders, taken, busy, control.tasks))
                    {
                        float retry;
                        if (taken.Contains(choice.Key) || cook.RetryAfter.TryGetValue(choice.Key, out retry) && elapsed < retry) continue;
                        choice.Interrupts = busy;
                        proposals[i].Add(choice);
                    }
                }
                var selected = KitchenDispatch.Select(proposals);
                for (int i = 0; i < selected.Length; i++)
                {
                    var job = selected[i];
                    if (job == null) continue;
                    if (job.Interrupts) Yield(cooks[i], "urgent_" + job.Request.Action);
                    Start(cooks[i], job);
                }
            }
            private bool CanInterrupt(Cook cook)
            {
                var task = cook.Control.tasks;
                if (!task.CanReassign) return false;
                if (cook.Choice.Support != null) return cook.Planner.Area.HasWindow;
                if (cook.Choice.Request.Assembly == null || task.ProtectingBatch()) return false;
                return ActionObservations.Held(cook.Control.target) == null ||
                    task.CanMeetPartner && elapsed - cook.LastProgress >= 1;
            }

            private void Yield(Cook cook, string why)
            {
                Record(cook, "reassigned", why);
                cook.RetryAfter[cook.Choice.Key] = elapsed + 3;
                cook.Control.tasks.Cancel(why);
                cook.Choice = null;
            }

            private bool Start(Cook cook, KitchenChoice choice)
            {
                var control = cook.Control;
                // Positive run IDs are required by ActionRun. Reserve the high end
                // of the range, separate from the server's sequential client IDs.
                int owner = control.InternalOwner;
                if (!control.HoldSeat()) return false;
                control.tasks.Reset("next_autonomous_job");
                control.interactions = new InteractionActions(control.navigation, control.Buttons, control.FinishInteraction);
                control.tasks = NewTask(control, control.interactions);
                control.tasks.Area = cook.Planner.Area;
                control.tasks.Incoming = choice.Incoming;
                if (choice.SharedBoard) control.tasks.SharedBoardOutput = choice.Portion;
                if (choice.Exchange != null) control.tasks.ConfigureExchange(choice.Exchange);
                control.lastWasTask = true;
                cook.Choice = choice;
                string reason = control.tasks.Start(control.target, owner, new ControlCommand {
                    Operation = "task", Id = "auto_" + primary.roundSequence + "_" + (sequence + 1), Task = choice.Request });
                if (reason != null)
                {
                    Record(cook, "rejected", reason);
                    control.lease.Revoke(reason); control.Restore();
                    cook.RetryAfter[choice.Key] = elapsed + 1; cook.Choice = null;
                    return false;
                }
                cook.Steps = 0; cook.LastProgress = cook.LastMovement = elapsed; cook.TrackPosition(elapsed);
                Record(cook, "assigned", choice.Offer.Reason);
                return true;
            }
            internal void Stop()
            {
                stopped = true;
                foreach (var cook in cooks)
                {
                    cook.Control.Revoke("stopped"); cook.Choice = null;
                }
            }
            public void Dispose()
            {
                Stop();
                foreach (var cook in cooks)
                {
                    cook.Planner.Reset("disposed");
                    cook.Control.navigation.CoordinatePortals = false;
                    cook.Control.team = null;
                    cook.Control.navigation.CoordinatedWalking = false;
                    if (cook.Control != primary) cook.Control.Dispose();
                }
            }
        }
    }
}
