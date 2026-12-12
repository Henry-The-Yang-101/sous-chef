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
        private NavigationActions observer;

        internal void Clear() { routes.Clear(); observer = null; actor = null; floor = null; refreshAt = 0; complete = false; }
        internal void Observe(PlayerControls player, NavigationActions navigation)
        {
            if (player == null || player.GroundCollider == null) { Clear(); return; }
            float now = Time.realtimeSinceStartup;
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
        private bool OnSupport(GameObject target)
        { return observer != null && target != null && observer.SharesCurrentSupport(target); }
        internal bool OtherSide(GameObject target)
        {
            return Divided && !OwnSide(target) && (Peer.OwnSide(target) || !OnSupport(target) && Peer.OnSupport(target));
        }
        internal bool HasWindow { get { return Any(target => target.GetComponent<ServerPlateStation>() != null); } }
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

        internal Func<string, TaskActions> ActiveAssembly { get; set; }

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

        private KitchenChoice Relay(AssemblyOrder order, bool assigned)
        {
            if (Area == null || !Area.Divided) return null;
            // Use the lead chef's actual plate, stage contents and batch
            // identities. Forecasting a second empty plate duplicates work.
            var lead = assigned ? ActiveAssembly?.Invoke(order.Id) : this;
            if (lead == null || lead.assembly == null) return null;
            foreach (var need in lead.AssemblyNeeds(forRelay: true))
            {
                var consumer = assigned ? Area.Peer : Consumer(need.Stage);
                if (consumer == null) continue;
                foreach (var entry in inventory.Items)
                {
                    if (!entry.Supply || entry.IngredientId == null || !AssemblyPreparation.Produces(entry.Item, need.Goal)) continue;
                    bool chop = entry.Item.GetComponent<WorkableItem>() != null;
                    var board = !chop || consumer.HasBoard ? consumer : consumer.Peer;
                    if (chop && !board.HasBoard) continue;
                    bool prepare = Area == board && board != consumer;
                    if (!prepare && (Area == board || board.OwnSide(entry.Source))) continue;
                    // Count loose food separately from plate and processor
                    // contents. A portion already across the gap blocks a new
                    // fetch, while one still here should be used before stock.
                    var existing = inventory.Items.Find(item => !item.Supply && item.Item != null &&
                        item.IngredientId != null && !TaskNative.Burnt(item.Item) && AssemblyPreparation.Produces(item.Item, need.Goal));
                    if (existing == null && !Area.OwnSide(entry.Source)) continue;
                    var source = existing ?? entry;
                    if (source.InUse || Foreign(source.Source) || Foreign(source.Item) ||
                        !source.Supply && source.Item != ActionObservations.Held(chef) &&
                        (Area.OtherSide(source.Source) || !Area.OwnSide(source.Source) &&
                            !Reachable(source.Source) && !navigation.SharesCurrentSupport(source.Source))) continue;
                    if (!prepare && chop && source.Item.GetComponent<WorkableItem>() == null) continue;
                    var job = Duty("prepare_near_player", source.Source, assigned || prepare ? 2 : 3);
                    job.Support = order;
                    job.Request.Player = Area.Peer.Player;
                    job.Request.Items.Add(new PreparationRequest { Selector = entry.IngredientId,
                        Preparation = prepare ? "chopped" : "raw", Quantity = 1 });
                    job.Offer.Reason = prepare ? "return_prepared_ingredient" : chop ? "pass_to_chopping_board" : "pass_to_processor";
                    job.Offer.Stage = entry.IngredientName;
                    if (prepare) job.Offer.Remaining += 5;
                    job.Offer.Slack = order.Expires ? order.Ticket.Remaining - job.Offer.Remaining : Single.MaxValue;
                    return job;
                }
            }
            return null;
        }
    }
}
