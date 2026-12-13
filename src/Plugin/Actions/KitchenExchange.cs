using System;
using System.Collections.Generic;
using SousChef.Core;
using UnityEngine;

namespace SousChef.Plugin.Actions
{
    // Some meals cannot be thrown. Stage the real item on a counter
    // accessible to both chefs and let its new owner observe it there.
    internal sealed class KitchenExchange
    {
        internal GameObject Item, Source, Counter, PlateSource;
        internal AssemblyOrder Order;
        internal bool Storage { get { return Order == null; } }
        internal AssembledDefinitionNode Contents;
        internal AssemblySchedule.Stage Processing;
    }

    internal sealed partial class TaskActions
    {
        private KitchenExchange exchange;
        private const string ExchangeAction = "stage_for_teammate";
        private const string StorageAction = "stage_held_item";

        // Register only on the internal executor that was assigned this
        // exact exchange. This is never a network command or a manual option.
        internal void ConfigureExchange(KitchenExchange transfer)
        {
            exchange = transfer;
            Register(transfer.Storage ? StorageAction : ExchangeAction, CanExchange, StageForTeammate);
        }

        // A cancelled ticket or an unexpected catch can leave the receiver
        // unable to collect the next pass. Never fetch cargo solely to park
        // it. Prefer returning empty cookware, then an ordinary stable counter.
        private KitchenChoice OfferStorage()
        {
            var held = ActionObservations.Held(chef);
            if (held == null || Foreign(held)) return null;
            var destination = ReturnStation(held, navigation.Targets(), Foreign) ?? Parking(held);
            // Only loose food can use the checked drop fallback. Keep tools,
            // plates and loaded vessels in hand until a surface is available.
            if (destination == null && held.GetComponent<IngredientPropertiesComponent>() == null) return null;
            var choice = Duty(StorageAction, destination, 4);
            choice.Exchange = new KitchenExchange { Item = held, Counter = destination };
            return choice;
        }

        private bool NeedsPeer(AssemblySchedule.Stage stage, GameObject plateSource = null)
        {
            if (Area?.Peer == null) return false;
            if (plateSource != null) return !Area.OwnSide(plateSource) && Area.Peer.OwnSide(plateSource);
            if (!Area.Divided) return false;
            return stage == null ? !Area.HasWindow && Area.Peer.HasWindow :
                !Area.HasProcessor(stage) && Area.Peer.HasProcessor(stage);
        }

        private GameObject RemotePlate(AssemblyOrder order, GameObject food)
        {
            GameObject remote = null;
            foreach (var item in inventory.Items)
            {
                if (item.Supply || item.InUse || item.Item == null || item.Source == null) continue;
                var plate = LogisticsChecks.Payload(item);
                if (!AssemblyResources.PlateFits(order, plate) || !AssemblyTransfer(food, plate, order.Goal)) continue;
                if (Area.OwnSide(item.Source)) return null;
                if (Area.Peer.OwnSide(item.Source)) remote = item.Source;
            }
            return remote;
        }

        // Budget the walk to the pickup, the onward trip and both inputs.
        // The catalogue only gives routes from the current chef position.
        private float LoadingTime(GameObject source, GameObject counter)
        {
            if (source == null) return TravelSeconds(counter) + .25f;
            float onward = Vector3.Distance(source.transform.position, counter.transform.position) /
                Math.Max(.1f, chef.Movement.RunSpeed);
            return TravelSeconds(source) + onward + .5f;
        }

        private KitchenChoice OfferExchange(List<AssemblyOrder> orders)
        {
            if (Area?.Peer == null) return null;
            var held = ActionObservations.Held(chef);
            KitchenChoice best = null;
            foreach (var item in inventory.Items)
            {
                if (held != null && item.Item != held || item.Supply || item.InUse || item.Item == null || item.Empty || TaskNative.Burnt(item.Item) ||
                    Foreign(item.Item) || Foreign(item.Source) || TaskNative.Equipment(item.Holder)) continue;
                bool plate = item.Item.GetComponent<ServerPlate>() != null;
                if (plate ? !NeedsPeer(null) : item.Item.GetComponent<PreparationContainer>() == null) continue;
                if (item.Item != held && (Area.Peer.OwnSide(item.Source) ||
                    Area.TimeToPeer(item.Source) < float.MaxValue || !Obtainable(item, "move_item"))) continue;
                var contents = RecipeProof.Composition(item.Item);
                if (contents == null || RecipeProof.Empty(contents)) continue;
                foreach (var order in orders)
                {
                    AssemblySchedule.Stage stage = null;
                    GameObject plateSource = null;
                    if (plate)
                    {
                        if (!AssemblyResources.PlateFits(order, item.Item, contents) || !RecipeProof.Equal(contents, order.Goal)) continue;
                    }
                    else if (AssemblyResources.Ready(item.Item, contents) && RecipeProof.Subset(contents, order.Goal))
                    {
                        // A cooked preparation base can be plated only where
                        // a compatible plate actually is, even if the service
                        // window itself has moved to the cook's side.
                        plateSource = RemotePlate(order, item.Item);
                        if (plateSource == null) continue;
                    }
                    else
                    {
                        var recipe = new AssemblySchedule { Order = order };
                        recipe.Initialize();
                        stage = recipe.Stages.Find(s => s.Processing && RecipeProof.Equal(contents, s.Inputs) &&
                            AssemblyResources.VesselFor(s, item.Item) && NeedsPeer(s));
                        if (stage == null) continue;
                    }
                    GameObject counter = null; float bestCost = float.MaxValue, transit = 0;
                    foreach (var target in navigation.Targets())
                    {
                        float load = LoadingTime(item.Item == held ? null : item.Source, target);
                        float delay = Area.TimeToPeer(target, load);
                        if (delay == float.MaxValue || target.GetComponent<ServerConveyorStation>() != null ||
                            ActionObservations.Occupant(target) != null) continue;
                        bool board = target.GetComponent<ServerWorkstation>() != null;
                        if (!board && !Counter(target) || !CanDeliver(item.Item, target)) continue;
                        float cost = load + delay;
                        if (board) cost += 1;
                        if (cost < bestCost) { counter = target; bestCost = cost; transit = delay; }
                    }
                    if (counter == null) continue;
                    var job = Duty(ExchangeAction, item.Item == held ? counter : item.Source,
                        plate || plateSource != null ? 1 : 2, order.Expires ? order.Ticket.Remaining : float.MaxValue);
                    job.Exchange = new KitchenExchange { Order = order, Item = item.Item, Contents = contents,
                        Source = item.Source, Counter = counter, Processing = stage, PlateSource = plateSource };
                    job.Offer.PassiveSeconds = transit;
                    job.Offer.Reason = transit > 0 ? "send_on_moving_counter" :
                        plate ? "pass_finished_dish" : plateSource != null ? "pass_for_plating" : "pass_loaded_base";
                    if (job.Offer.PreferTo(best?.Offer)) best = job;
                }
            }
            return best;
        }

        private bool CanExchange()
        {
            if (!Coordinated || exchange == null || exchange.Item == null || Foreign(exchange.Item)) return false;
            if (exchange.Storage)
            {
                if (ActionObservations.Held(chef) != exchange.Item) return false;
                if (exchange.Counter == null) return exchange.Item.GetComponent<IngredientPropertiesComponent>() != null;
            }
            else if (!exchange.Order.Live || !NeedsPeer(exchange.Processing, exchange.PlateSource) ||
                Area.TimeToPeer(exchange.Counter) == float.MaxValue || !RecipeProof.Equal(RecipeProof.Composition(exchange.Item), exchange.Contents) ||
                assembly != null && AssemblyHeatDue(true))
                return false;
            return ActionObservations.Occupant(exchange.Counter) == null && CanDeliver(exchange.Item, exchange.Counter);
        }

        // A departure can fall entirely within a cooking interval. Keep the
        // original assembly and its reservations alive. Budget the pickup,
        // placement and return to every hot batch just as for a recipe step.
        // Once walking, CanExchange checks the live return deadline without
        // charging again for an outward leg that is already in progress.
        private KitchenExchange ExchangeWhileCooking()
        {
            if (!Coordinated || Area == null || !Area.Divided || Area.HasWindow || !Area.Peer.HasWindow ||
                ActionObservations.Held(chef) != null || !ProtectingBatch() || AssemblyHeatDue(true)) return null;
            var job = OfferExchange(AssemblyOrders.Observe());
            if (job == null || job.Offer.PassiveSeconds <= 0 || job.Exchange.Item.GetComponent<ServerPlate>() == null ||
                Owns(job.Exchange.Item) || AssemblyTripDeadline(job.Exchange.Source, job.Exchange.Counter) != null) return null;
            return job.Exchange;
        }

        private IEnumerable<TaskStep> StageForTeammate()
        {
            if (ActionObservations.Held(chef) != exchange.Item)
            {
                var pickup = Do("pick_up", exchange.Source);
                pickup.UseHeld = held => held == exchange.Item;
                pickup.BeforePress = () => CanExchange() && ActionObservations.Receiver(exchange.Source) == exchange.Item;
                pickup.AbandonBeforePress = () => !pickup.BeforePress();
                pickup.ReplanOnBlock = true;
                yield return pickup;
            }
            if (!CanExchange() || ActionObservations.Held(chef) != exchange.Item) yield break;
            if (exchange.Storage && exchange.Counter == null)
            {
                var drop = DropCargo(exchange.Item);
                yield return drop;
                if (drop.Succeeded) completed++;
                yield break;
            }
            var place = Do("place_at", exchange.Counter);
            place.BeforePress = () => CanExchange() && ActionObservations.Held(chef) == exchange.Item;
            place.AbandonBeforePress = () => !place.BeforePress();
            place.ReplanOnBlock = true;
            yield return place;
            if (place.Succeeded && ActionObservations.Occupant(exchange.Counter) == exchange.Item)
            {
                ownedFood.Remove(exchange.Item);
                if (assembly == null) completed++;
                else assembly.Record("shipment_verified", assembly.Root, exchange.Item, exchange.Counter);
            }
        }
    }
}
