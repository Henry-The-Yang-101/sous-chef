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
        internal KitchenAccess Peer;
        internal int Player;
        private readonly Dictionary<GameObject, float> routes = new Dictionary<GameObject, float>();
        private Collider floor;
        private float refreshAt;
        private bool complete;
        private PlayerControls actor;

        internal void Clear() { routes.Clear(); actor = null; floor = null; refreshAt = 0; complete = false; }
        internal void Observe(PlayerControls player, NavigationActions navigation)
        {
            if (player == null || player.GroundCollider == null) { Clear(); return; }
            float now = Time.realtimeSinceStartup;
            if (floor != player.GroundCollider || player != actor) Clear();
            if (now < refreshAt) return;
            refreshAt = now + .5f;
            actor = player;
            var catalog = (Json.Record)navigation.Available(player);
            bool exhaustive = (bool)catalog["complete"];
            var local = new List<GameObject>();
            var known = new HashSet<int>();
            foreach (Json.Record route in (List<object>)catalog["destinations"]) known.Add((int)route["objectInstanceId"]);
            foreach (var station in navigation.Targets())
            {
                if (station.GetComponent<ServerWorkstation>() == null && station.GetComponent<PickupItemSpawner>() == null &&
                    station.GetComponent<ServerPlateStation>() == null && !TaskNative.Equipment(station)) continue;
                if (known.Contains(station.GetInstanceID()) || !exhaustive && navigation.SharesCurrentSupport(station))
                    local.Add(station);
            }
            UpdateRoutes(player.GroundCollider, local, exhaustive, now);
        }

        internal void UpdateRoutes(Collider support, IEnumerable<GameObject> reachable, bool exhaustive, float now)
        {
            if (floor != support || exhaustive) routes.Clear();
            floor = support;
            complete = exhaustive;
            foreach (var station in reachable) routes[station] = now + 4;
            foreach (var target in new List<GameObject>(routes.Keys))
                if (target == null || routes[target] < now) routes.Remove(target);
        }

        internal bool OwnSide(GameObject target) { return target != null && routes.ContainsKey(target); }
        internal bool HasBoard { get { return Any(target => target.GetComponent<ServerWorkstation>() != null); } }
        internal bool HasProcessor(AssemblySchedule.Stage stage)
        { return Any(target => AssemblyResources.StationFor(stage, target)); }
        private bool Any(Predicate<GameObject> predicate)
        {
            foreach (var target in routes.Keys) if (target != null && predicate(target)) return true;
            return false;
        }
        internal bool Divided
        {
            get
            {
                if (Peer == null || floor == null || Peer.floor == null || routes.Count == 0 || Peer.routes.Count == 0 ||
                    floor == Peer.floor && !(complete && Peer.complete)) return false;
                return !Any(target => Peer.OwnSide(target) && (target.GetComponent<ServerWorkstation>() != null ||
                    target.GetComponent<PickupItemSpawner>() != null));
            }
        }
        internal object Describe()
        {
            return Json.Object("divided", Divided, "hasBoard", HasBoard, "stations", routes.Count, "complete", complete);
        }
    }

    internal sealed partial class TaskActions
    {
        internal KitchenAccess Area { get; set; }

        // Divide a recipe at a real capability boundary. Send one missing
        // portion to a board, or finish the observed portion and send it to
        // the chef who can use it. The existing verified handoff handles
        // counters, catches, safe ground passes and moving transports.
        private KitchenChoice Relay(AssemblyOrder order)
        {
            if (Area == null || !Area.Divided || Area.HasBoard == Area.Peer.HasBoard) return null;
            bool prepare = Area.HasBoard;
            foreach (var need in AssemblyNeeds())
            {
                foreach (var entry in inventory.Items)
                {
                    if (!entry.Supply || entry.IngredientId == null || entry.Item.GetComponent<WorkableItem>() == null ||
                        !AssemblyPreparation.Produces(entry.Item, need.Goal)) continue;
                    var boardSide = prepare ? Area : Area.Peer;
                    var receivingSide = boardSide.Peer;
                    if (need.Stage.Processing && !receivingSide.HasProcessor(need.Stage)) continue;
                    if (!receivingSide.OwnSide(entry.Source) && !boardSide.OwnSide(entry.Source)) continue;
                    var existing = inventory.Items.Find(item => !item.Supply && item.Item != null &&
                        !TaskNative.Burnt(item.Item) && AssemblyPreparation.Produces(item.Item, need.Goal));
                    // One outstanding portion per input. Re-observe the stock
                    // after the pass before authorizing another dispenser.
                    if (!prepare && (existing != null || boardSide.OwnSide(entry.Source))) continue;
                    if (prepare && existing == null && !boardSide.OwnSide(entry.Source)) continue;
                    var source = existing ?? entry;
                    if (source.InUse || Foreign(source.Source) || Foreign(source.Item) ||
                        !source.Supply && source.Item != ActionObservations.Held(chef) && !Reachable(source.Source) &&
                        !navigation.SharesCurrentSupport(source.Source)) continue;
                    var job = Duty("prepare_near_player", source.Source, prepare ? 2 : 3);
                    job.Support = order;
                    job.Request.Player = Area.Peer.Player;
                    job.Request.Items.Add(new PreparationRequest { Selector = entry.IngredientId,
                        Preparation = prepare ? "chopped" : "raw", Quantity = 1 });
                    job.Offer.Reason = prepare ? "return_prepared_ingredient" : "pass_to_chopping_board";
                    job.Offer.Stage = entry.IngredientName;
                    job.Offer.Slack = order.Expires ? order.Ticket.Remaining - job.Offer.Remaining : Single.MaxValue;
                    return job;
                }
            }
            return null;
        }
    }
}
