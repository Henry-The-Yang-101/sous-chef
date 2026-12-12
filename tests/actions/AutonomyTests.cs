using System.Collections.Generic;
using System.Linq;
using SousChef.Core;
using SousChef.Plugin.Actions;
using UnityEngine;

internal static partial class Program
{
    private static void AutonomousOrders()
    {
        var w = new World();
        var plate = AssemblyPlate(w, w.Delivery());
        var supply = w.Delivery();
        supply.Add(new Pickup());
        supply.Add(new PickupItemSpawner { m_itemPrefab = AssemblyRawPrefab(w, "fish") });
        var request = AssemblyJob(w, new[] { plate }, new GameObject[0], Leaf("fish"));
        var order = AssemblyOrders.Observe()[0];
        var tickets = order.Controller.m_activeOrders;
        tickets.Add(new OrderController.ServerOrderData { ID = new OrderController.OrderID { m_id = 8 }, Remaining = 55,
            RecipeListEntry = tickets[0].RecipeListEntry });
        var orders = AssemblyOrders.Observe();
        var assigned = new HashSet<string> { order.Id };
        w.Tasks.Coordinated = true;
        var proposals = w.Tasks.Choices(w.Chef, orders, assigned, false);
        var choice = proposals.Single(job => job.Request.Action == "assemble_dish");
        Check(choice.Key == orders[1].Id && choice.Request.Assembly.Automatic && choice.Target == supply,
            "an identical second ticket creates independent demand with a recipe-derived first step");
        Check(!w.Tasks.Run.Running && w.Inputs.Count == 0 && !w.Tasks.Owns(plate),
            "forecasting does not acquire input or retain tentative resources");
        w.Tasks.ReservedByOther = (_, target) => target == supply;
        Check(!w.Tasks.Choices(w.Chef, orders, assigned, false).Any(job => job.Request.Assembly != null),
            "a peer en route to the only dispenser blocks another concurrent pickup");
        w.Tasks.ReservedByOther = null;
        plate.GetComponent<ServerIngredientContainer>().Contents.Add(Leaf("fish"));
        var covered = TaskActions.CoveredOrders(orders, new[] { plate, plate }, assigned);
        Check(covered.SetEquals(new[] { orders[1].Id }), "one completed plate covers one unassigned ticket, even with duplicate observations");
        var other = AssemblyPlate(w, w.Delivery(), Leaf("fish"));
        Check(TaskActions.CoveredOrders(orders, new[] { plate, other }, assigned).Count == 2,
            "two completed matching plates cover two actual tickets");
        Check(w.Tasks.Start(w.Chef, 0, new ControlCommand { Operation = "task", Task = request }) == "invalid_task_owner",
            "invalid task lease cannot produce a false admission");
    }
}
