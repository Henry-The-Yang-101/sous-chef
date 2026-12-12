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
                public float LastProgress;
                public readonly Dictionary<string, float> RetryAfter = new Dictionary<string, float>();
            }
            private readonly List<Cook> cooks = new List<Cook>();
            private readonly ChefControl primary;
            private readonly Queue<object> events = new Queue<object>();
            private long round, sequence;
            internal bool stopped;
            private float nextPlan, elapsed;
            private string error;

            internal AutonomousKitchen(ChefControl control, bool pair)
            {
                primary = control;
                if (pair) Add(new ChefControl(PlayerInputLookup.Player.One));
                Add(primary);
            }
            private void Add(ChefControl control)
            {
                control.team = this;
                cooks.Add(new Cook { Control = control, Planner = NewTask(control, control.interactions) });
            }
            private TaskActions NewTask(ChefControl control, InteractionActions child)
            {
                var task = new TaskActions(control.navigation, child, control.Buttons, control.FinishLogistics) { Coordinated = true };
                task.ReservedByOther = (requester, item) => {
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
                        "position", target == null ? null : Values.Vector(target.transform.position),
                        "held", item == null ? null : item.name, "heldId", item == null ? null : (object)item.GetInstanceID(),
                        "target", destination == null ? null : destination.name, "targetId", destination == null ? null : (object)destination.GetInstanceID(),
                        "job", cook.Choice == null ? null : cook.Choice.Key, "action", cook.Choice == null ? null : control.tasks.Describe(),
                        "navigation", control.navigation.Action.Reason, "stalledSeconds", cook.Choice == null ? 0 : elapsed - cook.LastProgress));
                }
                return Json.Object("mode", cooks.Count == 2 ? "auto" : "auto-assist", "stopped", stopped,
                    "error", error, "agents", agents, "events", events.ToArray());
            }

            internal void Tick(KitchenGate gate)
            {
                if (gate.InRound && gate.Role == "host" && (primary.flow != gate.Flow || !primary.localRound))
                {
                    stopped = false; events.Clear(); sequence = 0; elapsed = nextPlan = 0; error = null;
                    foreach (var cook in cooks) { cook.RetryAfter.Clear(); cook.Choice = null; cook.Planner.Reset("new_round"); }
                }
                foreach (var cook in cooks) cook.Control.Tick(gate);
                if (stopped || !primary.localRound) return;
                if (round != primary.roundSequence) round = primary.roundSequence;
                foreach (var cook in cooks)
                {
                    var control = cook.Control;
                    if (control.unavailable != null)
                    {
                        if (!control.PreservingSuspension(control.unavailable))
                            foreach (var member in cooks)
                            {
                                member.Control.Revoke("waiting_for_local_chefs");
                                member.Choice = null;
                            }
                        return;
                    }
                }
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

            private void Plan()
            {
                var orders = AssemblyOrders.Observe();
                var taken = new HashSet<string>();
                foreach (var cook in cooks)
                {
                    if (cook.Choice == null) continue;
                    var task = cook.Control.tasks;
                    if (task.Steps != cook.Steps) { cook.Steps = task.Steps; cook.LastProgress = elapsed; }
                    if (!task.Run.Running)
                    {
                        Record(cook, task.Run.State, task.Run.Reason);
                        if (task.Run.State != "succeeded") cook.RetryAfter[cook.Choice.Key] = elapsed + 2;
                        cook.Choice = null;
                    }
                    else if (elapsed - cook.LastProgress > 9 && task.CanReassign && !task.ProtectingBatch())
                    {
                        Yield(cook, "no_verified_progress");
                        continue;
                    }
                    if (cook.Choice != null) taken.Add(cook.Choice.Key);
                }

                var proposals = new Dictionary<Cook, List<KitchenChoice>>();
                foreach (var cook in cooks)
                {
                    var control = cook.Control;
                    bool busy = cook.Choice != null;
                    if (busy && (cook.Choice.Request.Assembly == null || !control.tasks.CanReassign ||
                        control.tasks.ProtectingBatch() || ActionObservations.Held(control.target) != null)) continue;
                    proposals.Add(cook, cook.Planner.Choices(control.target, orders, taken, busy));
                }
                // Compare the same priority classes across seats. Prefer idle
                // capacity over interrupting useful work for a shared duty.
                while (proposals.Count != 0)
                {
                    Cook winner = null; KitchenChoice best = null;
                    foreach (var pair in proposals)
                        foreach (var choice in pair.Value)
                        {
                            float retry;
                            if (taken.Contains(choice.Key) || pair.Key.RetryAfter.TryGetValue(choice.Key, out retry) && elapsed < retry) continue;
                            if (winner != null && choice.Offer.Class == best.Offer.Class && (pair.Key.Choice == null) != (winner.Choice == null))
                            {
                                if (winner.Choice == null) continue;
                            }
                            else if (!choice.Offer.PreferTo(best == null ? null : best.Offer)) continue;
                            best = choice; winner = pair.Key;
                        }
                    if (winner == null) break;
                    proposals.Remove(winner);
                    if (winner.Choice != null) Yield(winner, "urgent_" + best.Request.Action);
                    if (Start(winner, best)) taken.Add(best.Key);
                }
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
                int owner = Int32.MaxValue - control.PlayerNumber;
                if (!control.lease.Claim(owner, control.Now, true)) return false;
                control.Restore(); control.Install(); control.navigationSequence = 0;
                control.interactions = new InteractionActions(control.navigation, control.Buttons, control.FinishInteraction);
                control.tasks = NewTask(control, control.interactions);
                control.lastWasTask = true;
                cook.Choice = choice;
                string reason = control.tasks.Start(control.target, owner, new ControlCommand {
                    Operation = "task", Id = "auto_" + round + "_" + (sequence + 1), Task = choice.Request });
                if (reason != null)
                {
                    Record(cook, "rejected", reason);
                    control.lease.Revoke(reason); control.Restore();
                    cook.RetryAfter[choice.Key] = elapsed + 1; cook.Choice = null;
                    return false;
                }
                cook.Steps = 0; cook.LastProgress = elapsed;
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
                    cook.Control.team = null;
                    if (cook.Control != primary) cook.Control.Dispose();
                }
            }
        }
    }
}
