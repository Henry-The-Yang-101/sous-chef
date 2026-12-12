using System;
using System.Collections.Generic;
using SousChef.Core;
using UnityEngine;

namespace SousChef.Plugin.Actions
{
    // One unit of demand is an actual ticket, not a recipe name. A duty has
    // one owner until its next verified completion or a change of assignment.
    internal sealed class KitchenChoice
    {
        public TaskRequest Request;
        public WorkOffer Offer;
        public AssemblyOrder Support;
        public AssembledDefinitionNode Portion;
        public bool Interrupts { get; set; }
        public bool SharedBoard;
        public KitchenExchange Exchange;
        public string Key { get { return Support != null ? "prep_" + Support.Id : Request.Assembly == null ? Request.Action : Request.Assembly.Order; } }
        public GameObject Target;

        private bool Uses(GameObject item)
        {
            return item != null && (Target == item || Exchange != null &&
                (Exchange.Counter == item || Exchange.Item == item));
        }
        internal bool Conflicts(KitchenChoice other)
        {
            return Key == other.Key || Uses(other.Target) || other.Exchange != null &&
                (Uses(other.Exchange.Counter) || Uses(other.Exchange.Item));
        }
    }

    internal sealed partial class TaskActions
    {
        internal bool Coordinated { get; set; }
        internal PartnerWork Partners { get; set; }
        internal System.Func<AssemblyOrder, AssemblyOrder> Replacement { get; set; }

        private bool ContinueOrder()
        {
            if (assembly.Order.Live) return true;
            var replacement = Replacement == null ? null : Replacement(assembly.Order);
            if (replacement == null) return false;
            assembly.Order = replacement;
            request.Assembly.Order = replacement.Id;
            assembly.Record("equivalent_ticket_reassigned");
            return true;
        }
        internal bool WaitingToPass { get { return Run.Running && waitingReason == "waiting_for_player_handoff"; } }
        internal bool CanMeetPartner
        {
            get
            {
                return !Run.Running || assembly != null && assembly.Waiting != null &&
                    !childStarted && CanReassign && !ProtectingBatch();
            }
        }
        internal long Steps { get { return verifiedInteractions; } }
        internal bool CanReassign { get { return restoration == null && !navigation.NativeTeleportInProgress(chef) && (!childStarted || child.CanRetry); } }
        internal GameObject IntendedTarget { get { return step == null ? null : step.Target; } }
        internal bool Reserves(GameObject item)
        {
            if (item == null || !Run.Running) return false;
            // Reserve the destination while walking, not just after the input
            // edge. A board also owns its successor when chopping replaces food.
            var destination = IntendedTarget;
            return exchange != null && (item == exchange.Item || item == exchange.Counter) ||
                item == destination || destination != null && ActionObservations.Occupant(destination) == item ||
                item == ActionObservations.Held(chef) || Owns(item);
        }

        // Report the same ownership predicates used at the input edge.
        // Include resources that aren't the immediate walking target, such
        // as the far end of a handoff, a cooling vessel or a board successor.
        internal List<int> ReservationIds()
        {
            var ids = new List<int>();
            if (!Run.Running) return ids;
            var items = new HashSet<GameObject>(ownedFood) { IntendedTarget, ActionObservations.Held(chef) };
            if (IntendedTarget != null) items.Add(ActionObservations.Occupant(IntendedTarget));
            items.UnionWith(ownedSinks);
            foreach (var board in ownedBoards)
                if (board != null) { items.Add(board); items.Add(ActionObservations.Occupant(board)); }
            if (exchange != null) { items.Add(exchange.Item); items.Add(exchange.Counter); }
            if (assembly != null)
            {
                items.Add(assembly.Base);
                foreach (var stage in assembly.Stages) items.Add(stage.Vessel);
            }
            if (preparation != null)
                foreach (var batch in preparation.Cooking) { items.Add(batch.Container); items.Add(batch.Station); }
            foreach (var item in items) if (Reserves(item)) ids.Add(item.GetInstanceID());
            return ids;
        }

        internal bool ProtectingBatch(bool strandedOnly = false)
        {
            if (assembly == null) return false;
            foreach (var stage in assembly.Stages)
            {
                if (!stage.Processing || stage.Vessel == null || LogisticsInventory.Empty(stage.Vessel) || TaskNative.Burnt(stage.Vessel)) continue;
                foreach (var station in assembly.Equipment)
                {
                    if (!TaskNative.Equipment(station) || ActionObservations.Occupant(station) != stage.Vessel) continue;
                    if (!strandedOnly) return true;
                    // A platform may separate the cook from an already loaded
                    // processor. Release ownership only with positive access
                    // for the peer and a finished batch ready to be rescued.
                    if (Area != null && Area.ExclusiveToPeer(station) && TaskNative.Ready(stage.Vessel, stage.Mixing)) return true;
                }
            }
            return false;
        }

        // Match each plate, including one already on its way to the window,
        // against at most one ticket. Prefer unassigned copies of the recipe.
        internal static HashSet<string> CoveredOrders(List<AssemblyOrder> orders, IEnumerable<GameObject> plates,
            HashSet<string> assigned, PartnerWork partners = null)
        {
            var covered = new HashSet<string>();
            var seen = new HashSet<GameObject>();
            foreach (var plate in plates)
            {
                if (plate == null || !seen.Add(plate) || partners != null && partners.Uses(plate) ||
                    plate.GetComponent<ServerPlate>() == null || LogisticsInventory.Empty(plate)) continue;
                var contents = RecipeProof.Composition(plate);
                AssemblyOrder best = null;
                foreach (var order in orders)
                {
                    if (covered.Contains(order.Id) || partners != null && partners.Covers(order.Id) ||
                        !AssemblyResources.PlateFits(order, plate, contents) ||
                        !RecipeProof.Equal(contents, order.Goal)) continue;
                    if (best == null || assigned.Contains(best.Id) && !assigned.Contains(order.Id) ||
                        assigned.Contains(best.Id) == assigned.Contains(order.Id) && order.Ticket.Remaining < best.Ticket.Remaining)
                        best = order;
                }
                if (best != null) covered.Add(best.Id);
            }
            return covered;
        }

        private IEnumerable<GameObject> VisibleMeals()
        {
            foreach (var entry in inventory.Items) if (!entry.Supply) yield return entry.Item;
            foreach (var held in inventory.OtherHeldItems) yield return held;
        }

        private float TravelSeconds(GameObject destination)
        {
            if (destination == null || destination == ActionObservations.Held(chef)) return 0;
            float distance = inventory.DistanceTo(destination);
            if (distance == Single.MaxValue) distance = Vector3.Distance(chef.transform.position, destination.transform.position);
            return distance / Math.Max(.1f, chef.Movement.RunSpeed);
        }

        // A blocked kitchen must explain the last set of unassigned tickets,
        // including work skipped before any native action could be started.
        internal readonly List<object> DeferredOrders = new List<object>();
        private KitchenChoice DeferOrder(string reason)
        {
            DeferredOrders.Add(Json.Object("order", assembly.Order.Id, "recipe", assembly.Order.Recipe.name,
                "reason", reason, "baseId", assembly.Base == null ? null : (object)assembly.Base.GetInstanceID(),
                "parts", assembly.Components.Count, "pending", AssemblyNeeds().Count));
            return null;
        }

        // Forecast the real next dependency with the same reachability, stock,
        // transfer and preparation checks as execution. No input or reservation
        // is issued by this disposable planning view.
        private KitchenChoice QuoteOrder(AssemblyOrder order)
        {
            assembly = new AssemblySchedule { Automatic = true, Order = order };
            assembly.Initialize();
            RefreshAssemblyResources();
            assembly.Base = SelectAssemblyBase();
            SelectAssemblyWorkspace();
            var next = SelectAssemblyWork();
            if (next == null) return DeferOrder(assembly.Waiting ??
                (assembly.Base == null ? "no_available_plate" : "waiting_for_assembly_dependency"));
            if (next.Utility == "wash_plate" || next.Storage) return DeferOrder(next.Utility ?? "storage_only");
            if (Area != null && Area.Divided && (next.Operation == "dispense_component" && !Area.OwnSide(next.Source) &&
                Area.Peer.OwnSide(next.Source) || next.Stage.Processing && !Area.HasProcessor(next.Stage) && Area.Peer.HasProcessor(next.Stage)))
                return DeferOrder("peer_station");
            var target = next.Destination;
            if (next.Operation == "pick_component")
            {
                var entry = AssemblyEntry(next.Source);
                if (entry != null) target = entry.Source;
            }
            float travel = TravelSeconds(target);
            float work = 2 + travel;
            foreach (var need in AssemblyNeeds())
            {
                bool chop = assembly.Supplies.Exists(source => {
                    var spawner = source.GetComponent<PickupItemSpawner>();
                    return spawner != null && spawner.m_itemPrefab != null && spawner.m_itemPrefab.GetComponent<WorkableItem>() != null &&
                        AssemblyPreparation.Produces(spawner.m_itemPrefab, need.Goal);
                });
                work += chop ? 7 : 3;
            }
            float passive = 0;
            foreach (var stage in assembly.Stages)
            {
                if (!stage.Processing || StageComplete(stage)) continue;
                work += 3;
                float remaining = stage.Vessel == null ? Single.MaxValue : TaskNative.Remaining(stage.Vessel, stage.Mixing);
                passive = Math.Max(passive, remaining == Single.MaxValue ? ProcessingBudget(stage.Mixing) : remaining);
            }
            // A newly discovered cooked ingredient is a component until this
            // cook owns it. Its deadline on a hot station is still time to ruin.
            bool rescue = next.Rescue || next.Operation == "pick_component" && TaskNative.Equipment(target) &&
                ActionObservations.Receiver(target) == next.Source && TaskNative.ReadyAt(target);
            float slack = rescue ? TaskNative.Remaining(next.Source, TaskNative.IsMixer(target), true) - travel :
                order.Expires ? order.Ticket.Remaining - work - passive : Single.MaxValue;
            return new KitchenChoice { Request = new TaskRequest { Action = "assemble_dish", Assembly = new AssemblyRequest { Order = order.Id } },
                Target = target, Offer = new WorkOffer { Class = rescue ? 0 : 2, Stage = next.Operation,
                    Reason = order.Recipe.name, Slack = slack, Feasible = slack >= 0, Remaining = work, PassiveSeconds = passive } };
        }

        private KitchenChoice Duty(string action, GameObject target, int priority, float deadline = Single.MaxValue)
        {
            float cost = TravelSeconds(target);
            return new KitchenChoice { Request = new TaskRequest { Action = action }, Target = target,
                Offer = new WorkOffer { Class = priority, Reason = action, Stage = action, Remaining = cost + 1,
                    Slack = deadline == Single.MaxValue ? deadline : deadline - cost } };
        }

        internal List<KitchenChoice> Choices(PlayerControls actor, List<AssemblyOrder> orders, HashSet<string> assigned, bool dutiesOnly, TaskActions current = null)
        {
            DeferredOrders.Clear();
            var choices = new List<KitchenChoice>();
            // Directed routes may be tried before a moving map is complete.
            // A chef still in the air cannot start one, even when a finished
            // plate is visible. Existing jobs retain their transport handling.
            if (actor == null || actor.GroundCollider == null) return choices;
            chef = actor;
            inventory.BeginObservation();
            try
            {
                RefreshWorld();
                // A pass can take several seconds to line up. If a plate has
                // arrived for service, let the courier park that ingredient
                // and collect it before the route disappears again.
                bool courier = dutiesOnly && current != null && current.assembly == null;
                // A blocked cook holding a portion may be waiting on the
                // other side's plate or appliance. Release only that exact
                // portion here, never preempt a productive carrying trip.
                if (dutiesOnly && !courier && ActionObservations.Held(actor) != null)
                {
                    var transfer = OfferExchange(orders);
                    if (transfer != null) choices.Add(transfer);
                    // Splitting up during a pickup can strand the supplier
                    // with exactly what a waiting cook needs. Only volunteer
                    // the item in hand, after both cooks have stopped work.
                    else if (Area != null && Area.Divided && current != null && current.CanMeetPartner)
                        foreach (var order in orders)
                        {
                            var lead = ActiveAssembly?.Invoke(order.Id);
                            if (lead == null || !lead.CanMeetPartner) continue;
                            var pass = Relay(order, lead, true, ActionObservations.Held(actor));
                            if (pass != null) choices.Add(pass);
                        }
                    return choices;
                }
                GameObject window;
                var dish = PlatedDish(out window);
                if (dish != null && (!courier || Area.OwnSide(dish.Source)))
                {
                    float expiry;
                    DishExpiry(dish.Item, window, out expiry);
                    choices.Add(Duty("deliver_completed_dishes", dish.Source, 1, expiry));
                }
                if (courier) return choices;
                var extinguisher = ReachableFireTool();
                if (extinguisher != null) choices.Add(Duty("put_out_fire", extinguisher.Source, 0, 0));
                var ready = ProcessingStation(true, true);
                if (ready != null)
                    choices.Add(Duty("monitor_equipment", ready, 0, TaskNative.Remaining(ActionObservations.Receiver(ready), TaskNative.IsMixer(ready), true)));
                if (dish == null)
                {
                    var exchangeJob = OfferExchange(orders);
                    if (exchangeJob != null && (!dutiesOnly || current?.assembly?.Waiting != null || exchangeJob.Offer.PassiveSeconds > 0))
                        choices.Add(exchangeJob);
                }
                if (dutiesOnly)
                {
                    // A chef blocked on an ingredient can be the only one who
                    // can supply the other board. Do not wait for a timeout.
                    if (current != null && current.assembly != null && current.assembly.Waiting != null &&
                        current.assembly.Order.Live && !current.ProtectingBatch())
                    {
                        var handoff = Relay(current.assembly.Order, current, false);
                        if (handoff != null) choices.Add(handoff);
                    }
                    return choices;
                }
                var burnt = BurntSource();
                if (burnt != null && RubbishBin() != null) choices.Add(Duty("toss_burnt_food", burnt.Source, 1));
                var sink = Sink();
                if (sink != null && !Foreign(sink) && HasDirtyDishes(sink))
                {
                    bool clean = inventory.Items.Exists(item => item.CleanPlate && !item.InUse && !Foreign(LogisticsChecks.Payload(item)));
                    choices.Add(Duty("wash_dishes", sink, clean ? 3 : 1));
                }
                var covered = CoveredOrders(orders, VisibleMeals(), assigned, Partners);
                foreach (var order in orders)
                {
                    if (covered.Contains(order.Id) || Partners != null && Partners.Covers(order.Id))
                    {
                        DeferredOrders.Add(Json.Object("order", order.Id, "recipe", order.Recipe.name,
                            "reason", covered.Contains(order.Id) ? "plated" : "partner"));
                        continue;
                    }
                    bool taken = assigned.Contains(order.Id);
                    if (!taken)
                    {
                        var choice = QuoteOrder(order);
                        if (choice != null) choices.Add(choice);
                    }
                    var relay = Relay(order, taken ? ActiveAssembly?.Invoke(order.Id) : this, taken);
                    if (relay != null) choices.Add(relay);
                }
                if (choices.Count == 0)
                {
                    var storage = OfferStorage();
                    if (storage != null) choices.Add(storage);
                }
                return choices;
            }
            finally { assembly = null; inventory.EndObservation(); }
        }
    }
}
