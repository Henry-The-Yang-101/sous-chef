using System;
using System.Collections.Generic;
using SousChef.Core;
using SousChef.Plugin.Navigation;
using UnityEngine;

namespace SousChef.Plugin.Actions
{
    // Positive access evidence for distributing work. A partial route search
    // alone cannot establish that the other chef owns a station. Retain recent
    // successes while a moving floor is rebuilding its route tree.
    internal sealed class KitchenAccess
    {
        internal KitchenAccess Peer { get; set; }
        internal int Player { get; set; }
        private readonly Dictionary<GameObject, float> routes = new Dictionary<GameObject, float>();
        private readonly HashSet<GameObject> current = new HashSet<GameObject>();
        private readonly Dictionary<GameObject, CounterMotion> visits = new Dictionary<GameObject, CounterMotion>();
        private float lastObservation;
        private readonly HashSet<GameObject> prep = new HashSet<GameObject>();
        private bool hasCooker, hasMixer;
        private bool HasEquipment { get { return hasCooker || hasMixer; } }
        internal bool HasBoard { get; private set; }
        internal bool HasWindow { get; private set; }
        private Collider floor, connectedFloor;
        private float refreshAt;
        private bool complete, confirmed;
        private PlayerControls actor;
        private NavigationActions observer;

        private void ClearRoles()
        {
            prep.Clear(); HasBoard = HasWindow = hasCooker = hasMixer = false;
        }

        internal void Clear()
        {
            ClearRoles(); routes.Clear(); current.Clear(); visits.Clear(); observer = null; actor = null; floor = connectedFloor = null; refreshAt = 0;
            confirmed = complete = false;
        }
        internal void Observe(PlayerControls player, NavigationActions navigation, float now)
        {
            if (player == null || player.GroundCollider == null) { Clear(); return; }
            if (floor != player.GroundCollider || player != actor) Clear();
            if (now < refreshAt) return;
            refreshAt = now + .5f;
            actor = player; observer = navigation;
            var catalog = (Json.Record)navigation.Available(player);
            bool exhaustive = (bool)catalog["complete"];
            var local = new List<GameObject>();
            var known = new HashSet<int>();
            foreach (Json.Record route in (List<object>)catalog["destinations"]) known.Add((int)route["objectInstanceId"]);
            foreach (var station in navigation.Targets())
            {
                if (station.GetComponent<ServerAttachStation>() != null && known.Contains(station.GetInstanceID()))
                { local.Add(station); continue; }
                if (station.GetComponent<ServerWorkstation>() == null && station.GetComponent<PickupItemSpawner>() == null &&
                    station.GetComponent<ServerPlateStation>() == null && !TaskNative.Equipment(station)) continue;
                if (known.Contains(station.GetInstanceID()) || !exhaustive && navigation.SharesCurrentSupport(station))
                    local.Add(station);
            }
            var otherFloor = Peer?.actor == null ? null : Peer.actor.GroundCollider;
            UpdateRoutes(player.GroundCollider, local, exhaustive, now,
                !exhaustive && navigation.HasWalkway(otherFloor) ? otherFloor : null);
        }

        internal void UpdateRoutes(Collider support, IEnumerable<GameObject> reachable, bool exhaustive, float now,
            Collider walkwayTo = null)
        {
            // One cold catalogue per chef can show disjoint halves of a
            // connected floor. Require a second observation on that support.
            confirmed = exhaustive || floor != null && floor == support;
            if (floor != support) visits.Clear();
            if (floor != support || exhaustive) routes.Clear();
            floor = support;
            connectedFloor = walkwayTo;
            complete = exhaustive;
            lastObservation = now;
            current.Clear();
            foreach (var station in reachable)
            {
                current.Add(station);
                routes[station] = now + 4;
                if (!visits.ContainsKey(station) && station.GetComponent<DynamicGridLocation>() != null &&
                    station.GetComponent<ServerAttachStation>() != null) visits.Add(station, new CounterMotion());
            }
            foreach (var station in new List<GameObject>(visits.Keys))
            {
                if (station == null) { visits.Remove(station); continue; }
                var track = visits[station];
                bool reachableNow = current.Contains(station);
                track.Observe(station.transform.position, now, reachableNow, floor);
                if (reachableNow && observer != null && (!track.LocalDock.HasValue || track.ParkedHere))
                    track.LocalDock = observer.LocalDock(station, floor) ?? track.LocalDock;
            }
            ClearRoles();
            // Classify a station once per catalogue, not per candidate portion.
            foreach (var target in new List<GameObject>(routes.Keys))
            {
                if (target == null || routes[target] < now) { routes.Remove(target); continue; }
                bool board = target.GetComponent<ServerWorkstation>() != null;
                if (board || target.GetComponent<PickupItemSpawner>() != null) prep.Add(target);
                HasBoard |= board;
                HasWindow |= target.GetComponent<ServerPlateStation>() != null;
                if (TaskNative.Equipment(target))
                {
                    if (TaskNative.IsMixer(target)) hasMixer = true;
                    else hasCooker = true;
                }
            }
        }

        internal bool Travels(GameObject counter)
        {
            return counter != null && (visits.TryGetValue(counter, out var here) && here.Travels ||
                Peer != null && Peer.visits.TryGetValue(counter, out var there) && there.Travels);
        }
        internal bool OwnSide(GameObject target) { return target != null && CanUse(target); }
        internal bool Docked(GameObject target)
        {
            return target != null && visits.TryGetValue(target, out var track) &&
                !track.Settling && track.StillAtStop(target.transform.position);
        }
        private bool OnSupport(GameObject target)
        { return observer != null && target != null && observer.SharesCurrentSupport(target); }
        internal bool OtherSide(GameObject target)
        {
            return Divided && !OwnSide(target) && (Peer.OwnSide(target) || !OnSupport(target) && Peer.OnSupport(target));
        }
        internal bool ExclusiveToPeer(GameObject target)
        {
            return Peer != null && complete && Peer.OwnSide(target) && !OwnSide(target);
        }
        // The catalogue updates less often than the input loop. A counter
        // can leave between observations, even after a complete route proof.
        private bool CanUse(GameObject counter)
        {
            return (current.Contains(counter) || !complete && routes.ContainsKey(counter)) &&
                (!visits.TryGetValue(counter, out var track) || track.StillAtStop(counter.transform.position));
        }
        // The sender needs a route now. The receiver needs either an
        // immediate route or evidence from this same counter's observed
        // travel to a reachable stop. Never infer motion from the layout.
        internal float TimeToPeer(GameObject counter, float loadSeconds = 0)
        {
            if (Peer == null || counter == null || !CanUse(counter)) return float.MaxValue;
            if (Peer.CanUse(counter)) return 0;
            if (!Divided || !visits.TryGetValue(counter, out var here) ||
                loadSeconds > 0 && (here.Settling || here.LoadingSeconds(Now) < loadSeconds)) return float.MaxValue;
            return Peer.NextArrival(counter);
        }
        internal float Now { get { return Math.Max(lastObservation, Peer?.lastObservation ?? 0); } }
        internal Vector3? Dock(GameObject counter, Collider support)
        {
            return support != null && support == floor && counter != null &&
                visits.TryGetValue(counter, out var track) ? track.LocalDock : null;
        }
        internal float NextArrival(GameObject counter)
        {
            if (Peer == null || counter == null || !visits.TryGetValue(counter, out var track)) return float.MaxValue;
            float next = track.ArrivalSeconds(Now);
            if (next < float.MaxValue || !Peer.visits.TryGetValue(counter, out var sender)) return next;
            return sender.ObservedTripTo(track, Now);
        }
        internal bool HasProcessor(AssemblySchedule.Stage stage) { return stage.Mixing ? hasMixer : hasCooker; }
        // A checked crossing justifies asking the directed navigator for
        // a serving route. It does not make a remote board locally usable.
        internal bool HasWalkway
        {
            get { return Peer != null && floor != null && Peer.floor != null &&
                (connectedFloor == Peer.floor || Peer.connectedFloor == floor); }
        }
        internal bool AcrossWalkway(GameObject target)
        {
            return HasWalkway && (Peer.OwnSide(target) || Peer.OnSupport(target));
        }

        internal bool Divided
        {
            get
            {
                if (Peer == null || !confirmed || !Peer.confirmed || floor == null || Peer.floor == null || routes.Count == 0 || Peer.routes.Count == 0 ||
                    floor == Peer.floor && !(complete && Peer.complete)) return false;
                // Two complete searches can prove an exclusive serving route
                // even when the two cooks can use the same prep surfaces.
                if (complete && Peer.complete && HasWindow != Peer.HasWindow) return true;
                // Opposite sides can share dispensers along the dividing
                // counter while only one can cook and the other can chop.
                if (HasBoard != Peer.HasBoard && HasEquipment != Peer.HasEquipment && HasBoard != HasEquipment)
                    return true;
                // Boards and cookers may instead be together, with every
                // dispenser on the opposite side. Still compare actual access.
                return !prep.Overlaps(Peer.prep);
            }
        }
        internal object Describe()
        {
            var carriers = new List<object>();
            foreach (var station in visits.Keys)
            {
                float transit = TimeToPeer(station);
                if (transit > 0 && transit < float.MaxValue)
                {
                    float loading = visits[station].LoadingSeconds(Now);
                    carriers.Add(Json.Object("id", station.GetInstanceID(), "arrivalSeconds", transit,
                        "loadingSeconds", loading == float.MaxValue ? null : (object)loading));
                }
            }
            return Json.Object("divided", Divided, "hasBoard", HasBoard, "hasWindow", HasWindow,
                "walkway", HasWalkway,
                "stations", routes.Count, "complete", complete, "outgoing", carriers);
        }
    }

    internal sealed partial class TaskActions
    {
        internal KitchenAccess Area { get; set; }

        internal Func<string, TaskActions> ActiveAssembly { get; set; }
        internal Func<string, AssembledDefinitionNode> IncomingIngredient { get; set; }
        internal AssembledDefinitionNode SharedBoardOutput { get; set; }

        // A split route has three possible endpoints: source, board and
        // processor (or service window). Only send across an actual boundary.
        // The recipe and dispenser tree determine whether chopping is needed.
        private KitchenAccess Consumer(AssemblySchedule.Stage stage)
        {
            if (stage.Processing)
            {
                bool here = Area.HasProcessor(stage), there = Area.Peer.HasProcessor(stage);
                if (here != there) return here ? Area : Area.Peer;
                if (!here) return null;
            }
            if (Area.HasWindow != Area.Peer.HasWindow) return Area.HasWindow ? Area : Area.Peer;
            return null;
        }

        // If two orders share a component, the cook can incorporate it
        // into either plate. Send the next ingredient for the plate they
        // are actually making before volunteering another recipe's work.
        private KitchenChoice BlockedRelay(List<AssemblyOrder> orders, TaskActions current, GameObject held)
        {
            if (Area == null || !Area.Divided || current?.assembly?.Waiting == null ||
                !current.assembly.Order.Live || !current.CanMeetPartner) return null;
            foreach (var order in orders)
            {
                var lead = ActiveAssembly?.Invoke(order.Id);
                if (lead == null || held != null && !lead.CanMeetPartner) continue;
                var pass = Relay(order, lead, true, held);
                if (pass != null) return pass;
            }
            // Never interrupt an occupied carrier for a different pickup.
            return held == null ? Relay(current.assembly.Order, current, false) : null;
        }

        private KitchenChoice Relay(AssemblyOrder order, TaskActions lead, bool teammate, GameObject requiredItem = null)
        {
            if (Area == null || Area.Peer == null) return null;
            // Use the lead chef's actual plate, stage contents and batch
            // identities. Forecasting a second empty plate duplicates work.
            if (lead == null || lead.assembly == null) return null;
            if (!Area.Divided) return teammate ? SharedPreparation(order, lead) : null;
            foreach (var need in lead.AssemblyNeeds(forRelay: true))
            {
                if (teammate && lead.chef != chef && AssemblyPreparation.Produces(ActionObservations.Held(lead.chef), need.Goal)) continue;
                var consumer = teammate ? Area.Peer : Consumer(need.Stage);
                if (consumer == null) continue;
                foreach (var entry in inventory.Items)
                {
                    if (!entry.Supply || entry.IngredientId == null || !AssemblyPreparation.Produces(entry.Item, need.Goal)) continue;
                    bool chop = entry.Item.GetComponent<WorkableItem>() != null;
                    // When the supplier has a local board and the consumer
                    // cannot get this ingredient, send it already prepared.
                    // This frees the receiving chef to tend the processor.
                    bool localPrep = chop && Area != consumer && Area.HasBoard &&
                        !consumer.OwnSide(entry.Source) && Area.OwnSide(entry.Source);
                    var board = localPrep ? Area : !chop || consumer.HasBoard ? consumer : consumer.Peer;
                    if (chop && !board.HasBoard) continue;
                    bool prepare = Area == board && board != consumer;
                    if (!prepare && (Area == board || board.OwnSide(entry.Source))) continue;
                    // Count loose food separately from plate and processor
                    // contents. A portion already across the gap blocks a new
                    // fetch, while one still here should be used before stock.
                    var held = ActionObservations.Held(chef);
                    LogisticsItem existing = null;
                    bool supplied = false;
                    foreach (var item in inventory.Items)
                    {
                        if (item.Supply || item.Item == null || item.IngredientId == null || TaskNative.Burnt(item.Item) ||
                            !AssemblyPreparation.Produces(item.Item, need.Goal)) continue;
                        // Station occupants appear before loose items in the
                        // inventory. A reserved portion stranded here must not
                        // mask the one in hand. Food already at its destination
                        // takes precedence over both, regardless of scan order.
                        if (item.Item != held && (board != Area && board.OwnSide(item.Source) ||
                            item.Item.GetComponent<WorkableItem>() == null && consumer.OwnSide(item.Source)))
                        { supplied = true; break; }
                        if (existing == null || item.Item == held || existing.Item != held &&
                            (existing.InUse || Foreign(existing.Source) || Foreign(existing.Item))) existing = item;
                    }
                    if (supplied) continue;
                    if (existing == null && !Area.OwnSide(entry.Source)) continue;
                    var source = existing ?? entry;
                    if (requiredItem != null && source.Item != requiredItem) continue;
                    if (source.InUse || Foreign(source.Source) || Foreign(source.Item) ||
                        !source.Supply && source.Item != held &&
                        (Area.OtherSide(source.Source) || !Area.OwnSide(source.Source) &&
                            !Reachable(source.Source) && !navigation.SharesCurrentSupport(source.Source))) continue;
                    // A completed portion on a shared board is already at
                    // its destination. Picking it back up makes the other
                    // chef chase a moving ingredient and starts a pass loop.
                    if (existing != null && existing.Item.GetComponent<WorkableItem>() == null &&
                        (consumer.OwnSide(existing.Source) || !prepare && chop)) continue;
                    return IngredientJob(order, need, entry, source.Source, prepare, teammate ? 2 : 3,
                        prepare ? "return_prepared_ingredient" : chop ? "pass_to_chopping_board" : "pass_to_processor");
                }
            }
            return null;
        }

        // Spare capacity may prepare one independent input for a live ticket.
        // Only volunteer a fresh portion when the cook is already doing
        // something else, no loose stock exists and both can use the board.
        private KitchenChoice SharedPreparation(AssemblyOrder order, TaskActions lead)
        {
            if (!Area.HasBoard || !Area.Peer.HasBoard || ActionObservations.Held(chef) != null ||
                lead.IntendedTarget == null && !lead.ProtectingBatch()) return null;
            foreach (var need in lead.AssemblyNeeds())
            {
                if (AssemblyPreparation.Produces(ActionObservations.Held(lead.chef), need.Goal) ||
                    inventory.Items.Exists(item => !item.Supply && item.Item != null && item.IngredientId != null &&
                    !TaskNative.Burnt(item.Item) && AssemblyPreparation.Produces(item.Item, need.Goal))) continue;
                foreach (var entry in inventory.Items)
                {
                    if (!entry.Supply || entry.IngredientId == null || entry.Item.GetComponent<WorkableItem>() == null ||
                        !AssemblyPreparation.Produces(entry.Item, need.Goal) || !Reachable(entry.Source) ||
                        lead.Reserves(entry.Source) || !Obtainable(entry, "move_item")) continue;
                    bool occupied;
                    var board = Board(entry.Item, out occupied, true);
                    if (board == null || !Area.Peer.OwnSide(board)) continue;
                    return IngredientJob(order, need, entry, entry.Source, true, 3, "prepare_on_shared_board");
                }
            }
            return null;
        }

        private KitchenChoice IngredientJob(AssemblyOrder order, AssemblyNeed need, LogisticsItem supply,
            GameObject source, bool chop, int priority, string reason)
        {
            var job = Duty("prepare_near_player", source, priority);
            job.Support = order;
            job.Portion = need.Goal;
            job.SharedBoard = chop;
            job.Request.Player = Area.Peer.Player;
            job.Request.Items.Add(new PreparationRequest { Selector = supply.IngredientId,
                Preparation = chop ? "chopped" : "raw", Quantity = 1 });
            job.Offer.Reason = reason;
            job.Offer.Stage = supply.IngredientName;
            if (chop) job.Offer.Remaining += 5;
            job.Offer.Slack = order.Expires ? order.Ticket.Remaining - job.Offer.Remaining : Single.MaxValue;
            job.Offer.Feasible = job.Offer.Slack >= 0;
            return job;
        }
    }
}
