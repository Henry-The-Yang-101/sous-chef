using System.Collections.Generic;
using SousChef.Core;
using UnityEngine;

namespace SousChef.Plugin.Actions
{
    // Some meals cannot be thrown. Stage the real item on a counter
    // accessible to both chefs and let its new owner observe it there.
    internal sealed class KitchenExchange
    {
        internal GameObject Item, Source, Counter;
        internal AssemblyOrder Order;
        internal AssembledDefinitionNode Contents;
        internal AssemblySchedule.Stage Processing;
    }

    internal sealed partial class TaskActions
    {
        private KitchenExchange exchange;
        private const string ExchangeAction = "stage_for_teammate";

        // Register only on the internal executor that was assigned this
        // exact exchange. This is never a network command or a manual option.
        internal void ConfigureExchange(KitchenExchange transfer)
        {
            exchange = transfer;
            Register(ExchangeAction, CanExchange, StageForTeammate);
        }

        private bool NeedsPeer(AssemblySchedule.Stage stage)
        {
            if (Area == null || !Area.Divided) return false;
            return stage == null ? !Area.HasWindow && Area.Peer.HasWindow :
                !Area.HasProcessor(stage) && Area.Peer.HasProcessor(stage);
        }

        private KitchenChoice OfferExchange(List<AssemblyOrder> orders)
        {
            if (Area == null || !Area.Divided) return null;
            var held = ActionObservations.Held(chef);
            KitchenChoice best = null;
            foreach (var item in inventory.Items)
            {
                if (held != null && item.Item != held || item.Supply || item.InUse || item.Item == null || item.Empty || TaskNative.Burnt(item.Item) ||
                    Foreign(item.Item) || Foreign(item.Source) || TaskNative.Equipment(item.Holder)) continue;
                bool plate = item.Item.GetComponent<ServerPlate>() != null;
                if (plate ? !NeedsPeer(null) : item.Item.GetComponent<PreparationContainer>() == null) continue;
                if (item.Item != held && (Area.Peer.OwnSide(item.Source) || !Obtainable(item, "move_item"))) continue;
                var contents = RecipeProof.Composition(item.Item);
                if (contents == null || RecipeProof.Empty(contents)) continue;
                foreach (var order in orders)
                {
                    AssemblySchedule.Stage stage = null;
                    if (plate)
                    {
                        if (!AssemblyResources.PlateFits(order, item.Item, contents) || !RecipeProof.Equal(contents, order.Goal)) continue;
                    }
                    else
                    {
                        var recipe = new AssemblySchedule { Order = order };
                        recipe.Initialize();
                        stage = recipe.Stages.Find(s => s.Processing && RecipeProof.Equal(contents, s.Inputs) &&
                            AssemblyResources.VesselFor(s, item.Item) && NeedsPeer(s));
                        if (stage == null) continue;
                    }
                    GameObject counter = null; float bestCost = float.MaxValue;
                    foreach (var target in navigation.Targets())
                    {
                        if (!Area.Shared(target) || !Counter(target) || target.GetComponent<ServerConveyorStation>() != null ||
                            ActionObservations.Occupant(target) != null || !CanDeliver(item.Item, target)) continue;
                        float cost = inventory.DistanceTo(target);
                        if (cost < bestCost) { counter = target; bestCost = cost; }
                    }
                    if (counter == null) continue;
                    var job = Duty(ExchangeAction, item.Item == held ? counter : item.Source,
                        plate ? 1 : 2, order.Expires ? order.Ticket.Remaining : float.MaxValue);
                    job.Exchange = new KitchenExchange { Order = order, Item = item.Item, Contents = contents,
                        Source = item.Source, Counter = counter, Processing = stage };
                    job.Offer.Reason = plate ? "pass_finished_dish" : "pass_loaded_base";
                    if (job.Offer.PreferTo(best?.Offer)) best = job;
                }
            }
            return best;
        }

        private bool CanExchange()
        {
            return Coordinated && exchange != null && exchange.Order.Live && NeedsPeer(exchange.Processing) &&
                exchange.Item != null && !Foreign(exchange.Item) && Area.Shared(exchange.Counter) &&
                RecipeProof.Equal(RecipeProof.Composition(exchange.Item), exchange.Contents) &&
                ActionObservations.Occupant(exchange.Counter) == null && CanDeliver(exchange.Item, exchange.Counter);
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
            var place = Do("place_at", exchange.Counter);
            place.BeforePress = () => CanExchange() && ActionObservations.Held(chef) == exchange.Item;
            place.AbandonBeforePress = () => !place.BeforePress();
            place.ReplanOnBlock = true;
            yield return place;
            if (place.Succeeded && ActionObservations.Occupant(exchange.Counter) == exchange.Item) completed++;
        }
    }
}
