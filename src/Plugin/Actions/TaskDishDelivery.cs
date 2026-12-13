using System;
using System.Collections.Generic;
using SousChef.Core;
using UnityEngine;

namespace SousChef.Plugin.Actions
{
    internal sealed class DockPickup
    {
        public GameObject Counter, Plate, Window;
        public Collider Floor;
        public Vector3 Local;
        public float Deadline;
    }

    internal sealed partial class TaskActions
    {
        internal DockPickup Incoming { get; set; }

        // Start clearing hands and walking just before a finished meal docks.
        // A forecast can justify walking on our own floor only. The pickup
        // still requires a fresh route and the normal native identity checks.
        private KitchenChoice IncomingMeal()
        {
            if (Area == null || !Area.HasWindow || !Area.Divided) return null;
            KitchenChoice best = null;
            foreach (var entry in inventory.Items)
            {
                var counter = entry.Holder;
                if (counter == null || entry.InUse || entry.Item.GetComponent<ServerPlate>() == null ||
                    Foreign(counter) || Foreign(entry.Item) || Area.OwnSide(counter)) continue;
                var floor = chef.GroundCollider;
                var local = Area.Dock(counter, floor);
                if (!local.HasValue) continue;
                float arrival = Area.NextArrival(counter);
                float walk = Vector3.Distance(chef.transform.position, floor.transform.TransformPoint(local.Value)) /
                    Math.Max(.1f, chef.Movement.RunSpeed);
                // Parking can take a counter search and a checked floor drop.
                // Budget that separately so it cannot consume the walk time.
                float parking = ActionObservations.Held(chef) == null ? 0 : ParkingSearchSeconds + 3;
                float lead = walk + .5f + parking;
                if (arrival > Math.Min(4 + parking, lead)) continue;
                var window = ServingWindow(entry.Item, out float expiry);
                if (window == null || arrival >= expiry) continue;
                var job = Duty("deliver_completed_dishes", counter, 1, expiry);
                job.Offer.Reason = "meet_incoming_dish";
                job.Offer.Remaining = Math.Max(lead, arrival) + 1;
                job.Offer.Slack = expiry - job.Offer.Remaining;
                job.Offer.Feasible = job.Offer.Slack >= 0;
                job.Incoming = new DockPickup { Counter = counter, Plate = entry.Item, Window = window,
                    Floor = floor, Local = local.Value, Deadline = Area.Now + arrival + 2 };
                if (job.Offer.PreferTo(best?.Offer)) best = job;
            }
            return best;
        }

        private bool MissedPickup()
        {
            // An observed stop takes precedence over a forecast. Give the
            // navigator one more alignment attempt while the counter is here.
            return Incoming.Floor == null || chef.GroundCollider != Incoming.Floor ||
                Area.Now > Incoming.Deadline && (Area.Now > Incoming.Deadline + 4 || !Area.Docked(Incoming.Counter)) ||
                Incoming.Counter == null || Incoming.Plate == null || ActionObservations.Occupant(Incoming.Counter) != Incoming.Plate ||
                Foreign(Incoming.Counter) || Foreign(Incoming.Plate) || !DishReady(Incoming.Plate, Incoming.Window);
        }

        partial void RegisterDishDelivery() { Register("deliver_completed_dishes", DishDeliveryAvailable, DeliverCompletedDishes); }

        // A moving support can invalidate the broad route catalogue every
        // frame. Try a directed route to an unclassified window, or across
        // a verified walkway to the other chef's floor.
        // Never override a completed search or native scoring and press checks.
        private bool TryServingRoute(GameObject target)
        { return target.GetComponent<ServerPlateStation>() != null && (Reachable(target) || Coordinated && !botSearchComplete &&
            (Area == null || !Area.OtherSide(target) || Area.HasWalkway && Area.Peer.OwnSide(target))); }

        private bool DishDeliveryAvailable()
        {
            RefreshWorld();
            foreach (GameObject target in navigation.Targets())
                if (TryServingRoute(target)) return true;
            return false;
        }

        private bool DishReady(GameObject item, GameObject destination)
        { float expiry; return DishExpiry(item, destination, out expiry); }

        private bool DishExpiry(GameObject item, GameObject destination, out float expiry)
        {
            expiry = Single.MaxValue;
            if (item == null || !item.activeInHierarchy || destination == null || !destination.activeInHierarchy) return false;
            var plate = item.GetComponent<ServerPlate>();
            var station = destination.GetComponent<ServerPlateStation>();
            if (plate == null || plate.IsReserved() || LogisticsInventory.Empty(item) || station == null) return false;
            var composition = plate.GetOrderComposition();
            if (composition == null) return false;
            // The same recipe and plating-step match used by native scoring.
            // A nonempty plate alone can still be raw, partial or the wrong meal.
            foreach (var flow in UnityEngine.Object.FindObjectsOfType<ServerKitchenFlowControllerBase>())
            {
                var monitor = flow.GetMonitorForTeam(station.GetTeamID());
                var orders = monitor == null ? null : monitor.OrdersController;
                if (orders == null) continue;
                OrderController.OrderID order; float fraction;
                if (!orders.FindBestOrderForRecipe(composition, plate.GetPlatingStep(), out order, out fraction)) continue;
                // The matcher returns a fraction of the ticket's lifetime.
                // Compare actual seconds so differing order lifetimes cannot
                // invert which ticket will expire first.
                foreach (var active in ActionObservations.Read<List<OrderController.ServerOrderData>>(orders, "m_activeOrders"))
                    if (active.ID.Equals(order) && active.Remaining >= 0 && active.Remaining < expiry) expiry = active.Remaining;
            }
            return expiry != Single.MaxValue;
        }

        private GameObject ServingWindow(GameObject item)
        { float expiry; return ServingWindow(item, out expiry); }

        private GameObject ServingWindow(GameObject item, out float expiry)
        {
            GameObject best = null; float distance = Single.MaxValue; expiry = Single.MaxValue;
            foreach (GameObject target in navigation.Targets())
            {
                float candidate;
                if (TryServingRoute(target) && DishExpiry(item, target, out candidate) &&
                    (candidate < expiry || candidate == expiry && inventory.DistanceTo(target) < distance) &&
                    ActionObservations.Occupant(target) == null && CanDeliver(item, target))
                { best = target; distance = inventory.DistanceTo(target); expiry = candidate; }
            }
            return best;
        }

        private bool CanCollectDish(LogisticsItem item)
        {
            // A cached route can survive the counter's departure. Check its
            // current pose both when choosing the dish and before pressing.
            if (item.Holder != null && Area?.Travels(item.Holder) == true && !Area.Docked(item.Holder))
                return false;
            return !item.InUse && Obtainable(item, "move_item", Coordinated);
        }

        private LogisticsItem PlatedDish(out GameObject destination)
        {
            RefreshWorld(); LogisticsItem best = null; destination = null; float distance = Single.MaxValue, expiry = Single.MaxValue;
            GameObject held = ActionObservations.Held(chef);
            foreach (LogisticsItem item in inventory.Items)
            {
                if (item.Supply || item.Item.GetComponent<ServerPlate>() == null || !CanCollectDish(item)) continue;
                float candidate;
                GameObject window = ServingWindow(item.Item, out candidate);
                if (window == null) continue;
                // Do this before comparing walking costs: a ready plate in P2's
                // own hands never needs another pickup or a parking detour.
                if (System.Object.ReferenceEquals(item.Item, held)) { destination = window; return item; }
                float cost = item.Distance + inventory.DistanceTo(window);
                if (candidate < expiry || candidate == expiry && cost < distance)
                { best = item; destination = window; distance = cost; expiry = candidate; }
            }
            return best;
        }

        private bool CanTakeDish(GameObject item, GameObject destination)
        {
            RefreshWorld();
            float expiry;
            if (!DishExpiry(item, destination, out expiry)) return false;
            GameObject preferredWindow;
            LogisticsItem preferred = PlatedDish(out preferredWindow);
            if (preferred != null && !System.Object.ReferenceEquals(preferred.Item, item))
            {
                float earlier;
                if (DishExpiry(preferred.Item, preferredWindow, out earlier) && earlier < expiry) return false;
            }
            foreach (LogisticsItem entry in inventory.Items)
                if (System.Object.ReferenceEquals(entry.Item, item)) return CanCollectDish(entry);
            return false;
        }

        private const float ParkingSearchSeconds = 1;
        private IEnumerable<TaskStep> FreeHandsForDish(GameObject item, GameObject source)
        {
            var excluded = new HashSet<GameObject>();
            while (System.Object.ReferenceEquals(ActionObservations.Held(chef), item))
            {
                GameObject counter = null; float searchUntil = Time.realtimeSinceStartup + ParkingSearchSeconds;
                yield return Until("checking_nearby_counters", delegate {
                    if (Coordinated) counter = ReturnStation(item, navigation.Targets(), excluded.Contains);
                    if (counter == null) counter = Parking(item, excluded: excluded, maxDistance: 5, probeUnknown: Coordinated);
                    // A distant/incomplete map frontier must not prevent the
                    // requested fallback after trying the nearby counters.
                    return counter != null || botSearchComplete || Time.realtimeSinceStartup >= searchUntil;
                });
                if (counter == null)
                {
                    // Extend the normal placement primitive with a checked floor
                    // release. No task changes the carrier or an item's pose.
                    yield return DropCargo(item, source);
                    yield break;
                }
                TaskStep placement = Do("place_at", counter); placement.ReplanOnBlock = true;
                yield return placement;
                if (placement.Succeeded) yield break;
                excluded.Add(counter);
            }
        }

        private IEnumerable<TaskStep> DeliverCompletedDishes()
        {
            if (Incoming != null)
            {
                var approach = WalkTo(Incoming.Counter, Incoming.Local, anchor: Incoming.Floor,
                    obsolete: () => MissedPickup() || Area.Docked(Incoming.Counter));
                approach.Phase = "meeting_moving_counter";
                approach.Target = Incoming.Counter;
                approach.EmptyHands = true;
                approach.FreeHands = held => FreeHandsForDish(held, Incoming.Counter);
                yield return approach;
            }
            while (MoreRequested)
            {
                LogisticsItem dish = null; GameObject destination = null;
                yield return Until("waiting_for_plated_dish", delegate {
                    dish = PlatedDish(out destination);
                    return dish != null || Incoming != null && MissedPickup();
                });
                if (dish == null) yield break;
                GameObject item = dish.Item;
                if (!System.Object.ReferenceEquals(ActionObservations.Held(chef), item))
                {
                    TaskStep pickup = Do("pick_up", dish.Source);
                    pickup.ReplanOnBlock = true;
                    pickup.FreeHands = held => FreeHandsForDish(held, dish.Source);
                    pickup.ReplanForHeld = held => ServingWindow(held) != null;
                    pickup.AbandonBeforePress = () => !CanTakeDish(item, destination);
                    Func<bool> ready = pickup.Ready;
                    pickup.Ready = () => CanTakeDish(item, destination) && ready();
                    yield return pickup;
                    if (!pickup.Succeeded) continue;
                }
                if (!System.Object.ReferenceEquals(ActionObservations.Held(chef), item)) continue;
                // An alignment failure can outlast the stop. Keep the deadline
                // until the pickup is confirmed instead of waiting another lap.
                Incoming = null;
                TaskStep serve = Do("place_at", destination);
                serve.ReplanOnBlock = true;
                serve.AbandonBeforePress = () => !DishReady(item, destination);
                Func<bool> canServe = serve.Ready;
                serve.Ready = () => System.Object.ReferenceEquals(ActionObservations.Held(chef), item) && DishReady(item, destination) && canServe();
                yield return serve;
                if (serve.Succeeded) completed++;
            }
        }
    }
}
