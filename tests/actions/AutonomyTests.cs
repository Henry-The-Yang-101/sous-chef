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

        w = new World();
        var rack = w.Delivery();
        rack.Add(new Pickup());
        var bottom = AssemblyPlate(w, rack);
        var top = AssemblyPlate(w, rack);
        var stack = new GameObject("clean stack");
        stack.Add(new CleanPlateStack());
        stack.Add(new ServerStack()).m_stackItems.AddRange(new[] { bottom, top });
        stack.Add(new Pickup());
        rack.GetComponent<ServerAttachStation>().Item = stack;
        var food = AssemblyFood(w, w.Target, "fish");
        w.Delivery();
        request = AssemblyJob(w, new[] { bottom, top }, new[] { food }, Leaf("fish"));
        request.Assembly.Bases.Clear();
        request.Assembly.Components.Clear();
        StartAssembly(w, request);
        for (int i = 0; i < 10 && !w.Skills.Run.Running; i++) w.Tick(.1f);
        Check(w.Tasks.Owns(top) && !w.Tasks.Owns(bottom) && w.Tasks.IntendedTarget == rack && w.Skills.Run.Operation == "pick_up",
            "a returned stack must first dispense its exposed plate through the rack, never a buried plate");
        w.Tasks.Cancel("test");
    }
}
