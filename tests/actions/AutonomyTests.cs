using System.Collections.Generic;
using System.Linq;
using SousChef.Core;
using SousChef.Plugin.Actions;
using UnityEngine;

internal static partial class Program
{
    private static void AutonomousOrders()
    {
        JointDispatch();
        DirectedServingRoutes();
        DirectedPreparationRoutes();
        DividedKitchen();
        AssignedRelay();
        PrioritizeActivePlate();
        SharedBoard();
        ExchangeCounters();
        MovingExchange();
        DockWindows();
        IncomingPlate();
        RemotePlating();
        ReturnWashedPlate();
        FinishAcrossWalkway();
        MovingWashStation();
        HeatAccessTransfer();
        SpoiledBatch();
        FireProgress();
        TimedShipment();
        RefilledPan();
        IdleCargo();
        LatePreparationBase();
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
        var floor = w.Chef.GroundCollider;
        w.Chef.GroundCollider = null;
        Check(w.Tasks.Choices(w.Chef, orders, assigned, false).Count == 0,
            "an ungrounded chef cannot keep winning work while a teammate can act");
        w.Chef.GroundCollider = floor;
        Check(w.Tasks.Choices(w.Chef, orders, assigned, false).Any(job => job.Request.Assembly != null),
            "a fresh landing immediately restores eligibility");
        w.Tasks.ReservedByOther = (_, target) => target == supply;
        Check(!w.Tasks.Choices(w.Chef, orders, assigned, false).Any(job => job.Request.Assembly != null),
            "a peer en route to the only dispenser blocks another concurrent pickup");
        w.Tasks.ReservedByOther = null;
        var human = new GameObject("human");
        var partner = human.Add(new PlayerControls());
        var carrier = human.Add(new ServerPlayerAttachmentCarrier());
        var controls = human.Add(new ClientPlayerControlsImpl_Default());
        var raw = AssemblyRawPrefab(w, "fish");
        carrier.Item = raw;
        var work = new PartnerWork();
        work.Observe(new[] { partner }, orders);
        Check(work.Uses(raw) && work.Covers(order.Id) && !work.Covers(orders[1].Id),
            "one human-held raw portion covers one matching order, not all copies");
        w.Tasks.Partners = work;
        Check(w.Tasks.Choices(w.Chef, orders, new HashSet<string>(), false).Single(c => c.Request.Assembly != null).Key == orders[1].Id,
            "a human preparing one ticket leaves the next copy available");
        carrier.Item = null;
        controls.Current = w.Target.GetComponent<ClientInteractable>();
        w.Target.GetComponent<ServerAttachStation>().Item = raw;
        work.Observe(new[] { partner }, orders);
        Check(work.Uses(w.Target) && work.Covers(order.Id), "a human actively chopping reserves the board and expected ingredient");
        controls.Current = null;
        w.Target.GetComponent<ServerAttachStation>().Item = null;
        work.Observe(new[] { partner }, orders);
        Check(!work.Uses(w.Target) && !work.Covers(order.Id), "abandoned work returns to the planning pool");
        plate.GetComponent<ServerIngredientContainer>().Contents.Add(Leaf("fish"));
        var covered = TaskActions.CoveredOrders(orders, new[] { plate, plate }, assigned);
        Check(covered.SetEquals(new[] { orders[1].Id }), "one completed plate covers one unassigned ticket, even with duplicate observations");
        var other = AssemblyPlate(w, w.Delivery(), Leaf("fish"));
        Check(TaskActions.CoveredOrders(orders, new[] { plate, other }, assigned).Count == 2,
            "two completed matching plates cover two actual tickets");
        carrier.Item = plate;
        work.Observe(new[] { partner }, orders, assigned);
        Check(work.Covers(orders[1].Id) && !work.Covers(order.Id) &&
            TaskActions.CoveredOrders(orders, new[] { plate }, assigned, work).Count == 0,
            "the human's finished plate covers the free ticket once, preserving an active matching assembly");
        work.Observe(new[] { partner }, orders);
        Check(work.Covers(orders[1].Id) && TaskActions.CoveredOrders(orders, new[] { plate, other }, assigned, work).SetEquals(assigned),
            "a held meal keeps its ticket while a second plate covers the other copy");
        work.Observe(new[] { partner }, new List<AssemblyOrder> { order }, assigned);
        Check(work.Covers(order.Id) && !work.Covers(orders[1].Id), "the human meal replaces redundant work when only one ticket remains");
        carrier.Item = null;
        work.Observe(new[] { partner }, orders);
        Check(w.Tasks.Start(w.Chef, 0, new ControlCommand { Operation = "task", Task = request }) == "invalid_task_owner",
            "invalid task lease cannot produce a false admission");

        w = new World();
        plate = AssemblyPlate(w, w.Delivery());
        var fish = AssemblyFood(w, w.Target, "fish");
        request = AssemblyJob(w, new[] { plate }, new[] { fish }, Leaf("fish"));
        request.Assembly.Bases.Clear(); request.Assembly.Components.Clear();
        order = AssemblyOrders.Observe()[0];
        tickets = order.Controller.m_activeOrders;
        tickets.Add(new OrderController.ServerOrderData { ID = new OrderController.OrderID { m_id = 12 }, Remaining = 80,
            RecipeListEntry = tickets[0].RecipeListEntry });
        w.Tasks.Replacement = old => AssemblyOrders.Observe().Single();
        StartAssembly(w, request);
        tickets.RemoveAt(0);
        Check(DriveAssembly(w) == 1 && request.Assembly.Order == AssemblyOrders.Observe().Single().Id &&
            w.Tasks.Run.State == "succeeded", "equivalent live demand can inherit the same plate and request");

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

    private static void JointDispatch()
    {
        KitchenChoice Job(string key, float time, float deadline, GameObject station = null)
        {
            return new KitchenChoice { Request = new TaskRequest { Action = key }, Target = station,
                Offer = new WorkOffer { Class = 2, Remaining = time, Slack = deadline - time, Feasible = deadline >= time } };
        }
        var fast = Job("first", 3, 20);
        var slow = Job("first", 14, 20);
        var left = new List<KitchenChoice> { fast };
        var right = new List<KitchenChoice> { slow };
        var selected = KitchenDispatch.Select(left, right);
        Check(selected[0] == fast && selected[1] == null,
            "two quotes for one ticket give the shorter trip to one chef, despite the longer trip's lower slack");
        var second = Job("second", 6, 30);
        left.Add(second);
        selected = KitchenDispatch.Select(left, right);
        Check(selected[0] == second && selected[1] == slow,
            "the flexible chef leaves the shared job for the chef without an alternative");
        var nearby = Job("second", 4, 30);
        right.Add(nearby);
        selected = KitchenDispatch.Select(left, right);
        Check(selected[0] == fast && selected[1] == nearby, "minimize total travel for the same ticket set");
        var station = new GameObject("shared board");
        fast.Target = slow.Target = second.Target = nearby.Target = station;
        selected = KitchenDispatch.Select(left, right);
        Check(selected[0] == fast && selected[1] == null, "two seats cannot dispatch to the same resource");
        nearby.Target = new GameObject("pickup surface");
        nearby.Exchange = new KitchenExchange { Counter = station };
        selected = KitchenDispatch.Select(left, right);
        Check(selected[0] == fast && selected[1] == null,
            "a transfer owns its destination counter even when its first target is the pickup");
        nearby.Target = station; nearby.Exchange = null;
        fast.Interrupts = true;
        selected = KitchenDispatch.Select(left, right);
        Check(selected[0] == null && selected[1] == slow, "prefer an idle seat over interrupting a teammate");
        var doomed = Job("first", 25, 20);
        selected = KitchenDispatch.Select(left, new List<KitchenChoice> { doomed });
        Check(selected[0] == fast && selected[1] == null, "never switch a feasible ticket to an infeasible route");
        var shortfall = Job("late", 6, 5);
        Check(KitchenDispatch.Select(new List<KitchenChoice> { doomed, shortfall })[0] == shortfall,
            "the closest deadline miss gets the last chance when no estimate fits");
        var rescue = Job("rescue", 2, 2);
        rescue.Offer.Class = 0;
        Check(KitchenDispatch.Select(new List<KitchenChoice> { fast, rescue })[0] == rescue,
            "urgent safety work preempts the normal ticket order");
        var atRisk = Job("hot food", 3, 2);
        atRisk.Offer.Class = 0;
        Check(KitchenDispatch.Select(new List<KitchenChoice> { atRisk, rescue })[0] == atRisk &&
            KitchenDispatch.Select(new List<KitchenChoice> { rescue, atRisk })[0] == atRisk,
            "the shortest safety margin wins independently of ticket feasibility and enumeration order");
    }

    private static void DirectedServingRoutes()
    {
        var w = new World();
        var window = ServingKitchen(w);
        var plate = Dish(w);
        w.Target.GetComponent<ServerAttachStation>().Item = plate;
        w.Tasks.ConfigureScheduling(w.Chef, new TaskRequest { Action = "deliver_completed_dishes" });
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var inventory = (LogisticsInventory)typeof(TaskActions).GetField("inventory", flags).GetValue(w.Tasks);
        var select = typeof(TaskActions).GetMethod("PlatedDish", flags);
        var catalog = (Json.Record)w.Navigation.Available(w.Chef);
        catalog["complete"] = false;
        catalog["destinations"] = new List<object>();
        inventory.BeginObservation();
        inventory.Refresh(w.Chef, catalog);
        object[] result = { null };
        Check(select.Invoke(w.Tasks, result) == null, "manual delivery retains the original route requirement");
        w.Tasks.Coordinated = true;
        Check(((LogisticsItem)select.Invoke(w.Tasks, result))?.Item == plate && (GameObject)result[0] == window,
            "a moving kitchen can request exact pickup and serving routes while the broad map rebuilds");
        w.Tasks.ReservedByOther = (_, item) => item == plate;
        Check(select.Invoke(w.Tasks, result) == null, "a targeted route never bypasses the teammate's plate reservation");
        w.Tasks.ReservedByOther = null;
        var area = new KitchenAccess { Player = 1 };
        var remote = new GameObject("window floor").Add(new BoxCollider());
        area.Peer = new KitchenAccess { Player = 2, Peer = area };
        area.Peer.UpdateRoutes(remote, new[] { window }, true, 0);
        area.UpdateRoutes(w.Chef.GroundCollider, new[] { w.Target }, true, 0);
        w.Tasks.Area = area;
        Check(area.Divided && select.Invoke(w.Tasks, result) == null,
            "a window on an isolated floor cannot take priority over a plate handoff");
        area.UpdateRoutes(w.Chef.GroundCollider, new[] { w.Target }, false, 1, remote);
        Check(area.Divided && ((LogisticsItem)select.Invoke(w.Tasks, result))?.Item == plate,
            "a checked walkway permits a directed delivery while retaining separate prep roles");
        catalog["complete"] = true;
        Check(select.Invoke(w.Tasks, result) == null, "a complete map proving the window unreachable still wins");
        inventory.EndObservation();
        w.Chef.GroundCollider = null;
        Check(w.Tasks.Choices(w.Chef, AssemblyOrders.Observe(), new HashSet<string>(), false).Count == 0,
            "a chef still airborne after transport cannot claim an unverified directed serving route");
    }

    private static void DirectedPreparationRoutes()
    {
        var w = new World();
        var plate = AssemblyPlate(w, w.Delivery());
        var raw = SpawnAssemblyIngredient(w, AssemblyRawPrefab(w, "onion"));
        w.Target.GetComponent<ServerAttachStation>().Item = raw;
        var request = AssemblyJob(w, new[] { plate }, new[] { raw }, Leaf("onion"));
        w.Tasks.ConfigureScheduling(w.Chef, request);
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var inventory = (LogisticsInventory)typeof(TaskActions).GetField("inventory", flags).GetValue(w.Tasks);
        var quote = typeof(TaskActions).GetMethod("QuoteOrder", flags);
        var catalog = (Json.Record)w.Navigation.Available(w.Chef);
        catalog["complete"] = false;
        catalog["destinations"] = new List<object>();
        inventory.BeginObservation();
        inventory.Refresh(w.Chef, catalog);
        object[] args = { AssemblyOrders.Observe().Single() };
        w.Tasks.Coordinated = true;
        var choice = (KitchenChoice)quote.Invoke(w.Tasks, args);
        Check(choice?.Target == w.Target && choice.Offer.Stage == "prepare_component",
            "an existing portion on a board can request a directed route during a partial search");
        w.Tasks.ReservedByOther = (_, item) => item == raw;
        Check(quote.Invoke(w.Tasks, args) == null,
            "directed preparation does not take over the partner's ingredient");
        w.Tasks.ReservedByOther = null;
        catalog["complete"] = true;
        Check(quote.Invoke(w.Tasks, args) == null, "exhausted reachability cannot be overridden for a distant portion");
        inventory.EndObservation();
    }

    private static void LatePreparationBase()
    {
        var w = new World();
        var plate = AssemblyPlate(w, w.Delivery());
        var holder = w.Delivery();
        holder.Add(new Pickup());
        holder.transform.position = new Vector3(-2,0,0);
        var request = AssemblyJob(w, new[] { plate }, new GameObject[0], Leaf("bun"), Leaf("cheese"));
        request.Assembly.Bases.Clear();
        StartAssembly(w, request);
        w.Tick(.1f);
        Check(w.Tasks.Owns(plate), "a ticket can reserve an empty plate before its preparation base arrives");
        var bun = new GameObject("fresh base");
        bun.Add(new PhysicalAttachment()); bun.Add(new Pickup()); bun.Add(new IngredientTransfer());
        bun.Add(new PreparationContainer { m_ingredientOrderNode = new Definition { name = "bun", m_uID = 1 } });
        bun.Add(new BaseComposition());
        bun.Add(new ServerIngredientContainer());
        holder.GetComponent<ServerAttachStation>().Item = bun;
        AssemblyFood(w, w.Target, "cheese");
        int additions = DriveAssembly(w, beforeArrival: (target, operation) => {
            if (operation == "transfer_contents" && ActionObservations.Receiver(target) == plate)
                Check(RecipeProof.Equal(RecipeProof.Composition(bun), Recipe(Leaf("bun"), Leaf("cheese"))),
                    "a newly discovered base takes additions before plating");
        });
        Check(additions == 2 && w.Tasks.Run.State == "succeeded", "preparation bases discovered mid-order reach the final plate");
    }

    private static void DividedKitchen()
    {
        var w = new World();
        var plate = AssemblyPlate(w, w.Delivery());
        var source = w.Delivery();
        var root = AssemblyRawPrefab(w, "sample");
        source.Add(new Pickup());
        source.Add(new PickupItemSpawner { m_itemPrefab = root });
        AssemblyJob(w, new[] { plate }, new GameObject[0], Leaf("sample"));
        var first = new KitchenAccess { Player = 1 };
        var second = new KitchenAccess { Player = 2, Peer = first };
        first.Peer = second;
        var floor = w.Chef.GroundCollider;
        var remote = new GameObject("second support").Add(new BoxCollider());
        var window = UnityEngine.Object.FindObjectsOfType<ServerPlateStation>().Single().gameObject;
        first.UpdateRoutes(floor, new[] { source, window }, false, 1);
        Check(!first.Divided, "missing peer observations do not prove a divided kitchen");
        second.UpdateRoutes(remote, new[] { w.Target }, false, 1);
        Check(!first.Divided, "one cold partial map cannot establish a split");
        first.UpdateRoutes(floor, new[] { source, window }, false, 1.5f);
        second.UpdateRoutes(remote, new[] { w.Target }, false, 1.5f);
        Check(first.Divided && second.Divided && !first.HasBoard && second.HasBoard, "positive access identifies disjoint stations");
        var stove = new GameObject("stove");
        stove.Add(new ServerCookingStation());
        second.UpdateRoutes(remote, new[] { w.Target, stove }, false, 1.55f);
        Check(first.Divided && second.Divided,
            "the roles remain split when the same cook has both the worktop and the stove and the other has all supplies");
        w.Tasks.Coordinated = true;
        w.Tasks.Area = first;
        var orders = AssemblyOrders.Observe();
        var delivery = w.Tasks.Choices(w.Chef, orders, new HashSet<string>(), false).Single(job => job.Support != null);
        Check(delivery.Request.Player == 2 && delivery.Request.Items.Single().Preparation == "raw" &&
            delivery.Key != orders[0].Id, "raw food travels to the chef with the board");
        var portion = SpawnAssemblyIngredient(w, root);
        w.Target.GetComponent<ServerAttachStation>().Item = portion;
        Check(!w.Tasks.Choices(w.Chef, orders, new HashSet<string>(), false).Any(job => job.Support != null),
            "an existing portion blocks another fetch");
        w.Tasks.Area = second;
        delivery = w.Tasks.Choices(w.Chef, orders, new HashSet<string>(), false).Single(job => job.Support != null);
        Check(delivery.Request.Player == 1 && delivery.Request.Items.Single().Preparation == "chopped" && delivery.Target == w.Target,
            "the board chef prepares and returns the observed portion");
        Check(delivery.SharedBoard, "a prepared handoff can finish on a board that becomes shared");
        first.UpdateRoutes(floor, new[] { window, w.Target }, true, 1.6f);
        second.UpdateRoutes(remote, new[] { source, w.Target }, true, 1.6f);
        var ready = SpawnAssemblyIngredient(w, root.GetComponent<WorkableItem>().Next);
        w.Target.GetComponent<ServerAttachStation>().Item = ready;
        Check(first.Divided && !w.Tasks.Choices(w.Chef, orders, new HashSet<string>(), false).Any(job => job.Support != null),
            "a shared chopped portion needs neither an extra pickup nor a return pass");
        second.UpdateRoutes(remote, new[] { w.Target }, true, 2);
        first.UpdateRoutes(floor, new[] { w.Target, source }, true, 2);
        Check(!first.Divided && !w.Tasks.Choices(w.Chef, orders, new HashSet<string>(), false).Any(job => job.Support != null),
            "shared stations retire a temporary division");
        first.UpdateRoutes(floor, new[] { source }, false, 3);
        Check(!first.Divided, "a partial search keeps recent access evidence");
        first.UpdateRoutes(floor, new[] { source }, false, 7);
        Check(first.Divided, "stale access evidence ages out as platforms move");
        second.Clear();
        Check(!first.Divided, "losing the teammate invalidates split planning");
    }

    private static void AssignedRelay()
    {
        var w = new World();
        var plate = AssemblyPlate(w, w.Delivery());
        var source = w.Delivery();
        var prefab = AssemblyRawPrefab(w, "grain", 0);
        source.Add(new Pickup());
        source.Add(new PickupItemSpawner { m_itemPrefab = prefab });
        var request = AssemblyJob(w, new[] { plate }, new GameObject[0], Leaf("grain"), Leaf("sample"));
        var orders = AssemblyOrders.Observe();
        var window = UnityEngine.Object.FindObjectsOfType<ServerPlateStation>().Single().gameObject;
        var first = new KitchenAccess { Player = 1 };
        var second = new KitchenAccess { Player = 2, Peer = first };
        first.Peer = second;
        first.UpdateRoutes(w.Chef.GroundCollider, new[] { source }, true, 1);
        second.UpdateRoutes(new GameObject("second support").Add(new BoxCollider()), new[] { window }, true, 1);
        var assigned = new HashSet<string> { orders[0].Id };
        var planner = new TaskActions(w.Navigation, w.Skills, _ => { }, () => { }) {
            Coordinated = true, Area = first, ActiveAssembly = id => id == orders[0].Id ? w.Tasks : null };
        StartAssembly(w, request);
        var choices = planner.Choices(w.Chef, orders, assigned, false);
        Check(choices.Single().Support == orders[0] && choices[0].Request.Items.Single().Preparation == "raw",
            "a helper only supplies the missing unprocessed portion of an active peer ticket");
        w.Tick(.1f);
        var ingredient = SpawnAssemblyIngredient(w, prefab);
        w.Hold(ingredient);
        var handoff = planner.Choices(w.Chef, orders, assigned, true, w.Tasks);
        Check(handoff.Single().Target == ingredient && handoff[0].Support == orders[0],
            "a blocked cook can immediately pass a held portion needed by a waiting teammate");
        var stranded = SpawnAssemblyIngredient(w, prefab);
        w.Target.GetComponent<ServerAttachStation>().Item = stranded;
        planner.ReservedByOther = (_, item) => item == stranded;
        first.UpdateRoutes(w.Chef.GroundCollider, new[] { source, w.Target }, true, 2);
        handoff = planner.Choices(w.Chef, orders, assigned, true, w.Tasks);
        Check(handoff.Single().Target == ingredient,
            "a reserved ingredient on the sender's counter cannot mask a matching portion in hand");
        first.UpdateRoutes(w.Chef.GroundCollider, new[] { source }, true, 3);
        second.UpdateRoutes(new GameObject("moved floor").Add(new BoxCollider()), new[] { window, w.Target }, true, 3);
        Check(!planner.Choices(w.Chef, orders, assigned, true, w.Tasks).Any(c => c.Support != null),
            "a portion already on the receiving side suppresses a duplicate pass");
        w.Target.GetComponent<ServerAttachStation>().Item = null;
        planner.ReservedByOther = null;
        w.Hold(SpawnAssemblyIngredient(w, AssemblyRawPrefab(w, "other", 0)));
        Check(!planner.Choices(w.Chef, orders, assigned, true, w.Tasks).Any(c => c.Support != null),
            "carrying something else does not authorize leaving an order for a fresh fetch");
        w.Hold(null);
        plate.GetComponent<ServerIngredientContainer>().Contents.Add(Leaf("grain"));
        Check(!planner.Choices(w.Chef, orders, assigned, false).Any(c => c.Support != null),
            "an addition on the lead chef's actual plate retires the relay without a second dispense");
        w.Tasks.Cancel("test");
    }

    private static void PrioritizeActivePlate()
    {
        var w = new World();
        var blockedPlate = AssemblyPlate(w, w.Delivery());
        var activePlate = AssemblyPlate(w, w.Delivery());
        var apple = w.Delivery();
        var pear = w.Delivery();
        apple.Add(new Pickup()); pear.Add(new Pickup());
        apple.Add(new PickupItemSpawner { m_itemPrefab = AssemblyRawPrefab(w, "apple") });
        pear.Add(new PickupItemSpawner { m_itemPrefab = AssemblyRawPrefab(w, "pear") });
        var blocked = AssemblyJob(w, new[] { blockedPlate }, new GameObject[0], Leaf("apple"));
        var tickets = AssemblyOrders.Observe().Single().Controller.m_activeOrders;
        tickets.Add(new OrderController.ServerOrderData { ID = new OrderController.OrderID { m_id = 8 }, Remaining = 110,
            RecipeListEntry = new RecipeList.Entry { m_order = new OrderDefinitionNode { name = "pear", Node = Recipe(Leaf("pear")) } } });
        var orders = AssemblyOrders.Observe();
        StartAssembly(w, blocked); w.Tick(.1f);
        var request = new TaskRequest { Action = "assemble_dish", Assembly = new AssemblyRequest { Order = orders[1].Id } };
        request.Assembly.Bases.Add(w.Navigation.RegisterItem(activePlate));
        var lead = new TaskActions(w.Navigation, w.Skills, _ => { }, () => { });
        Check(lead.Start(w.Chef, 2, new ControlCommand { Id = "peer", Operation = "task", Task = request }) == null,
            "the other chef owns a distinct ticket and plate");
        var area = new KitchenAccess { Player = 1 };
        area.Peer = new KitchenAccess { Player = 2, Peer = area };
        area.UpdateRoutes(w.Chef.GroundCollider, new[] { w.Target, apple, pear }, true, 0);
        var window = UnityEngine.Object.FindObjectsOfType<ServerPlateStation>().Single().gameObject;
        area.Peer.UpdateRoutes(new GameObject("other floor").Add(new BoxCollider()), new[] { window }, true, 0);
        var planner = new TaskActions(w.Navigation, w.Skills, _ => { }, () => { }) {
            Area = area, Coordinated = true, ActiveAssembly = id => id == orders[1].Id ? lead : null };
        var assigned = new HashSet<string> { orders[1].Id };
        var rescue = planner.Choices(w.Chef, orders, assigned, true, w.Tasks).Single();
        Check(rescue.Target == pear && rescue.Support == orders[1],
            "a blocked supplier sends the ingredient for the active plate before departing on a different order");
        var choices = planner.Choices(w.Chef, orders, assigned, false).Where(c => c.Support != null).ToList();
        Check(choices.Count == 2 && KitchenDispatch.Select(choices)[0].Target == pear,
            "a speculative portion does not displace a dependency of the active assembly");
        lead.Cancel("test"); w.Tasks.Cancel("test");
    }

    private static TaskRequest CookingBatch(World w, out GameObject burner, out GameObject pan, out ServerCookingHandler handler,
        params AssembledDefinitionNode[] extras)
    {
        burner = w.Delivery(); burner.Add(new Pickup()); burner.Add(new ServerCookingStation());
        var plate = AssemblyPlate(w, w.Delivery());
        pan = new GameObject("batch"); pan.Add(new Pickup()); pan.Add(new PhysicalAttachment()); pan.Add(new IngredientTransfer());
        pan.Add(new ServerIngredientContainer()).Contents.Add(Leaf("grain"));
        var step = new CookingStepData { m_uID = 11 };
        pan.Add(new CookingHandler { m_cookingType = step }); pan.Add(new CookableContainer());
        handler = pan.Add(new ServerCookingHandler()); pan.Add(new ProcessorComposition { Step = step });
        burner.GetComponent<ServerAttachStation>().Item = pan;
        var goal = new CookedCompositeAssembledNode { m_composition = new[] { Leaf("grain") }, m_cookingStep = step,
            m_progress = CookedCompositeOrderNode.CookingProgress.Cooked };
        var request = AssemblyJob(w, new[] { plate }, new GameObject[0], new AssembledDefinitionNode[] { goal }.Concat(extras).ToArray());
        request.Assembly.Equipment.Add(w.Navigation.RegisterItem(pan));
        request.Assembly.Equipment.Add(w.IdOf(burner));
        return request;
    }

    private static void RefilledPan()
    {
        var w = new World();
        var request = CookingBatch(w, out _, out var pan, out var handler, Leaf("salad"));
        handler.m_ServerData.m_cookingState = ProcessingState.Completed;
        handler.m_ServerData.m_cookingProgress = 2 * handler.AccessCookingTime - 1;
        w.Tasks.Coordinated = true;
        var quote = w.Tasks.Choices(w.Chef, AssemblyOrders.Observe(), new HashSet<string>(), false)
            .Single(job => job.Request.Assembly != null);
        Check(quote.Offer.Class == 0 && quote.Offer.Slack <= 1,
            "a hot batch is quoted against time to ruin even if the order has plenty of time");
        w.Tasks.ReservedByOther = (_, _) => false;
        StartAssembly(w, request);
        Check(DriveAssembly(w, 48) == 1 && w.Tasks.Run.Running && w.Carrier.Item == null,
            "after plating one batch the cook parks its pan and waits on a different ingredient");
        Check(!w.Tasks.Reserves(pan), "a returned empty pan is available");
        pan.GetComponent<ServerIngredientContainer>().Contents.Add(Leaf("second batch"));
        Check(!w.Tasks.Reserves(pan) && !w.Tasks.ReservationIds().Contains(pan.GetInstanceID()),
            "another chef refilling a released pan cannot revive the old ticket's claim");
        w.Tasks.Cancel("test");
    }

    private static void HeatAccessTransfer()
    {
        var w = new World();
        var request = CookingBatch(w, out var burner, out _, out var handler);
        var area = new KitchenAccess { Player = 1 };
        area.Peer = new KitchenAccess { Player = 2, Peer = area };
        var remote = new GameObject("peer").Add(new BoxCollider());
        area.UpdateRoutes(w.Chef.GroundCollider, new[] { w.Target }, false, 1);
        area.Peer.UpdateRoutes(remote, new[] { burner }, true, 1);
        w.Tasks.Area = area; w.Tasks.Coordinated = true;
        StartAssembly(w, request);
        w.Tick();
        Check(w.Tasks.ProtectingBatch(), "the cook owns the active vessel");
        handler.m_ServerData.m_cookingState = ProcessingState.Completed;
        Check(!w.Tasks.ProtectingBatch(true), "an incomplete route catalogue cannot surrender a hot batch");
        area.UpdateRoutes(w.Chef.GroundCollider, new[] { w.Target }, true, 2);
        Check(w.Tasks.ProtectingBatch(true), "a finished batch becomes transferable after its processor moves out of reach");
        area.UpdateRoutes(w.Chef.GroundCollider, new[] { burner }, true, 3);
        Check(!w.Tasks.ProtectingBatch(true), "a recovered route keeps the original cook");
        w.Tasks.Cancel("test");
    }

    private static void SpoiledBatch()
    {
        var w = new World();
        var request = CookingBatch(w, out var station, out var pan, out var handler);
        request.Assembly.Bases.Clear(); request.Assembly.Equipment.Clear();
        w.Delivery().Add(new ServerRubbishBin());
        w.Tasks.Coordinated = true;
        handler.m_ServerData.m_cookingState = ProcessingState.Progressing;
        StartAssembly(w, request);
        w.Tick();
        Check(w.Tasks.Reserves(pan), "a batch in progress belongs to the active assembly");
        var cleaner = new TaskActions(w.Navigation, w.Skills, _ => { }, () => { }) {
            Coordinated = true, ReservedByOther = (_, target) => w.Tasks.Reserves(target) };
        var orders = AssemblyOrders.Observe();
        bool CleanupOffered() => cleaner.Choices(w.Chef, orders, new HashSet<string> { orders[0].Id }, false)
            .Any(job => job.Request.Action == "toss_burnt_food");
        handler.m_ServerData.m_cookingState = ProcessingState.Ruined;
        Check(!CleanupOffered(), "a newly ruined vessel still claimed by the other chef cannot be dispatched for disposal");
        for (int i=0; i<8 && w.Tasks.Reserves(pan); i++) w.Tick(.1f);
        Check(w.Tasks.Run.Running && !w.Tasks.Reserves(pan) && CleanupOffered(),
            "replanning releases just the spoiled batch so the other chef can clean it up");
        cleaner.ReservedByOther = (_, target) => target == station;
        Check(!CleanupOffered(), "disposal cannot take a vessel from the other chef's reserved station");
        w.Tasks.Cancel("test");
    }

    private static void FireProgress()
    {
        var w = new World();
        var tool = new GameObject("extinguisher");
        tool.Add(new ServerFireExtinguishSpray());
        w.Hold(tool);
        w.Tasks.ConfigureScheduling(w.Chef, new TaskRequest { Action = "put_out_fire" });
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var spray = typeof(TaskActions).GetMethod("SprayUntil", flags);
        bool burning = true;
        var step = (TaskStep)spray.Invoke(w.Tasks, new object[] { tool, w.Target, "extinguishing",
            (System.Func<bool>)(() => !burning) });
        Check(!step.Progress() && w.Tasks.Steps == 0, "pressing spray alone cannot extend a stalled job");
        burning = false;
        Check(step.Progress() && w.Tasks.Steps == 1, "a verified extinguished fire is progress even when other fires remain");
    }

    private static void TimedShipment()
    {
        foreach (bool imminent in new[] { false, true })
        {
            var w = new World();
            var holder = w.Delivery();
            var finished = AssemblyPlate(w, holder, Leaf("salad"));
            var boat = w.Delivery();
            boat.Add(new DynamicGridLocation { AccessGridManager = boat.Add(new QuadGridManager { Station = boat }) });
            var request = CookingBatch(w, out var burner, out var pan, out var handler);
            handler.m_ServerData.m_cookingState = ProcessingState.Progressing;
            handler.m_ServerData.m_cookingProgress = imminent ? handler.AccessCookingTime - 1 : 0;
            AssemblyOrders.Observe()[0].Controller.m_activeOrders.Add(new OrderController.ServerOrderData {
                ID = new OrderController.OrderID { m_id = 8 }, Remaining = 50,
                RecipeListEntry = new RecipeList.Entry { m_order = new OrderDefinitionNode { name = "salad", Node = Recipe(Leaf("salad")) } }
            });
            var window = UnityEngine.Object.FindObjectsOfType<ServerPlateStation>().Single().gameObject;
            var area = new KitchenAccess { Player = 1 };
            area.Peer = new KitchenAccess { Player = 2, Peer = area };
            var remote = new GameObject("peer").Add(new BoxCollider());
            var dock = boat.transform.position;
            area.UpdateRoutes(w.Chef.GroundCollider, new[] { burner, holder, boat }, true, 1);
            boat.transform.position = dock + new Vector3(5,0,0);
            area.UpdateRoutes(w.Chef.GroundCollider, new[] { burner, holder }, true, 3);
            area.Peer.UpdateRoutes(remote, new[] { window, boat }, true, 3);
            boat.transform.position = dock;
            area.Peer.UpdateRoutes(remote, new[] { window }, true, 5);
            area.UpdateRoutes(w.Chef.GroundCollider, new[] { burner, holder, boat }, true, 5);
            w.Tasks.Area = area; w.Tasks.Coordinated = true;
            StartAssembly(w, request);
            DriveAssembly(w, 36);
            Check(w.Tasks.Run.Running && w.Tasks.Reserves(pan) && !w.Tasks.Reserves(finished),
                "a side trip never completes the open assembly or leaves a shipped plate reserved");
            Check(ActionObservations.Occupant(imminent ? holder : boat) == finished,
                imminent ? "imminent food prevents a shipment" : "a verified departure can fit within unattended cooking time");
            w.Tasks.Cancel("test");
        }
    }

    private static void IdleCargo()
    {
        var w = new World();
        var food = w.Ingredient("surplus");
        food.Add(new PhysicalAttachment()); food.Add(new Pickup());
        var surface = w.Delivery(); w.Hold(food);
        w.Tasks.Coordinated = true;
        var orders = new List<AssemblyOrder>();
        var job = w.Tasks.Choices(w.Chef, orders, new HashSet<string>(), false).Single();
        Check(job.Exchange?.Storage == true && job.Exchange.Counter == surface && job.Exchange.Item == food,
            "a chef returning to idle frees their hands on a stable counter");
        w.Tasks.ConfigureExchange(job.Exchange);
        Check(w.Tasks.Start(w.Chef, 1, new ControlCommand { Operation = "task", Id = "store", Task = job.Request }) == null,
            "idle storage accepts the observed cargo");
        DriveAssembly(w);
        Check(w.Tasks.Run.State == "succeeded" && ActionObservations.Occupant(surface) == food &&
            !w.Tasks.Choices(w.Chef, orders, new HashSet<string>(), false).Any(),
            "storage preserves the exact item and does not trigger a pickup loop");
    }

    private static void MovingWashStation()
    {
        var w = new World();
        w.Target.Add(new ServerWashingStation());
        var counter = w.Delivery();
        counter.Add(new Pickup());
        var dirty = new GameObject("dirty dishes");
        dirty.Add(new ServerDirtyPlateStack()); dirty.Add(new ServerStack()); dirty.Add(new PhysicalAttachment());
        counter.GetComponent<ServerAttachStation>().Item = dirty;
        w.Tasks.ConfigureScheduling(w.Chef, new TaskRequest { Action = "wash_dishes" });
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var inventory = (LogisticsInventory)typeof(TaskActions).GetField("inventory", flags).GetValue(w.Tasks);
        var sink = typeof(TaskActions).GetMethod("Sink", flags);
        var sources = typeof(TaskActions).GetMethod("DirtySources", flags);
        var catalog = (Json.Record)w.Navigation.Available(w.Chef);
        catalog["complete"] = false;
        catalog["destinations"] = new List<object>();
        inventory.BeginObservation();
        inventory.Refresh(w.Chef, catalog);
        GameObject Sink() => (GameObject)sink.Invoke(w.Tasks, new object[] { false });
        List<LogisticsItem> Dirty() => (List<LogisticsItem>)sources.Invoke(w.Tasks, null);
        Check(Sink() == null && Dirty().Count == 0, "manual wash discovery still waits for a route");
        w.Tasks.Coordinated = true;
        Check(Sink() == w.Target && Dirty().Single().Item == dirty,
            "a local sink and its dirty stack can request a directed route during a partial search");
        w.Tasks.ReservedByOther = (_, item) => item == w.Target || item == dirty;
        Check(Sink() == null && Dirty().Count == 0, "a partner's sink and dirty stack remain reserved");
        w.Tasks.ReservedByOther = null;
        catalog["complete"] = true;
        Check(Sink() == null && Dirty().Count == 0, "the washer respects a complete negative route result");
        inventory.EndObservation();
    }

    private static void ReturnWashedPlate()
    {
        var w = new World();
        var rack = w.Delivery();
        var plate = AssemblyPlate(w, rack);
        var station = w.Delivery();
        var food = AssemblyFood(w, station, "sliced");
        var surface = w.Delivery();
        var request = AssemblyJob(w, new[] { plate }, new[] { food }, Leaf("sliced"));
        var area = new KitchenAccess { Player = 1 };
        var remote = new GameObject("preparation floor").Add(new BoxCollider());
        area.Peer = new KitchenAccess { Player = 2, Peer = area };
        area.Peer.UpdateRoutes(remote, new[] { surface, station }, true, 0);
        area.UpdateRoutes(w.Chef.GroundCollider, new[] { rack }, true, 0);
        w.Tasks.Area = area;
        w.Tasks.Coordinated = true;
        w.Tasks.ConfigureScheduling(w.Chef, request);
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var inventory = (LogisticsInventory)typeof(TaskActions).GetField("inventory", flags).GetValue(w.Tasks);
        var quote = typeof(TaskActions).GetMethod("QuoteOrder", flags);
        var catalog = (Json.Record)w.Navigation.Available(w.Chef);
        catalog["complete"] = false;
        catalog["destinations"] = new List<object>();
        inventory.BeginObservation();
        inventory.Refresh(w.Chef, catalog);
        object[] args = { AssemblyOrders.Observe().Single() };
        Check(quote.Invoke(w.Tasks, args) == null, "a washed plate cannot be taken across a disconnected kitchen");
        area.UpdateRoutes(w.Chef.GroundCollider, new[] { rack }, false, 1, remote);
        var carry = (KitchenChoice)quote.Invoke(w.Tasks, args);
        Check(carry?.Target == rack && carry.Offer.Stage == "pick_up",
            "an empty plate can travel to ready food on a connected floor");
        w.Tasks.ReservedByOther = (_, item) => item == surface;
        Check(quote.Invoke(w.Tasks, args) == null, "a reserved prep surface cannot receive a plate");
        w.Tasks.ReservedByOther = (_, item) => item == food;
        Check(quote.Invoke(w.Tasks, args) == null, "a teammate's food cannot trigger a competing plate delivery");
        w.Tasks.ReservedByOther = null;
        rack.GetComponent<ServerAttachStation>().Item = null;
        w.Hold(plate);
        inventory.BeginObservation();
        inventory.Refresh(w.Chef, catalog);
        carry = (KitchenChoice)quote.Invoke(w.Tasks, args);
        Check(carry?.Target == surface && carry.Offer.Stage == "place_at",
            "a held empty plate is routed to the free counter on the side with ready ingredients");
        inventory.EndObservation();
    }

    private static void FinishAcrossWalkway()
    {
        var w = new World();
        var counter = w.Delivery();
        var plate = AssemblyPlate(w, counter, Leaf("one"));
        var station = w.Delivery();
        var food = AssemblyFood(w, station, "two");
        StartAssembly(w, AssemblyJob(w, new[] { plate }, new[] { food }, Leaf("one"), Leaf("two")));
        var area = new KitchenAccess { Player = 1 };
        area.Peer = new KitchenAccess { Player = 2, Peer = area };
        var remote = new GameObject("moving floor").Add(new BoxCollider());
        var local = new[] { station, w.Target };
        area.Peer.UpdateRoutes(remote, new[] { counter }, true, 0);
        area.UpdateRoutes(w.Chef.GroundCollider, local, false, 0);
        area.UpdateRoutes(w.Chef.GroundCollider, local, false, 1, remote);
        w.Tasks.Area = area;
        w.Tasks.Coordinated = true;
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var inventory = (LogisticsInventory)typeof(TaskActions).GetField("inventory", flags).GetValue(w.Tasks);
        var schedule = (AssemblySchedule)typeof(TaskActions).GetField("assembly", flags).GetValue(w.Tasks);
        schedule.Base = schedule.Root.Vessel = plate;
        var select = typeof(TaskActions).GetMethod("SelectStageWork", flags);
        object Work() => select.Invoke(w.Tasks, new object[] { schedule.Root, true });
        var catalog = (Json.Record)w.Navigation.Available(w.Chef);
        catalog["complete"] = false;
        catalog["destinations"] = new List<object>();
        counter.transform.position += Vector3.up * 3;
        inventory.BeginObservation();
        inventory.Refresh(w.Chef, catalog);
        Check(Work() == null, "a temporary crossing cannot trigger a speculative pickup");
        station.GetComponent<ServerAttachStation>().Item = null;
        w.Hold(food);
        inventory.BeginObservation();
        inventory.Refresh(w.Chef, catalog);
        var job = Work();
        Check(job != null && (string)job.GetType().GetField("Operation").GetValue(job) == "transfer_contents" &&
            (GameObject)job.GetType().GetField("Destination").GetValue(job) == counter,
            "a held addition can request a route to its partial plate across a checked crossing");
        w.Tasks.ReservedByOther = (_, item) => item == counter;
        Check(Work() == null, "a reservation takes precedence over the crossing");
        w.Tasks.ReservedByOther = null;
        catalog["complete"] = true;
        Check(Work() == null, "a crossing cannot override a completed search with no route to the plate");
        catalog["complete"] = false;
        area.UpdateRoutes(w.Chef.GroundCollider, local, false, 2);
        Check(Work() == null, "losing the crossing revokes the remote transfer");
        inventory.EndObservation();
        w.Tasks.Cancel("test_complete");
    }

    private static void RemotePlating()
    {
        var w = new World();
        var counter = w.Delivery();
        var plate = AssemblyPlate(w, counter);
        var dough = new GameObject("base");
        dough.Add(new PreparationContainer()); dough.Add(new PhysicalAttachment());
        dough.Add(new Pickup()); dough.Add(new IngredientTransfer());
        dough.Add(new ServerIngredientContainer()).Contents.Add(Leaf("tomato"));
        var cooking = new CookingStepData { m_uID = 71 };
        dough.Add(new CookingHandler { m_cookingType = cooking });
        dough.Add(new CookableContainer());
        dough.Add(new ServerCookingHandler()).m_ServerData.m_cookingState = ProcessingState.Completed;
        dough.Add(new CookableBaseComposition { Step = cooking });
        w.Hold(dough);
        var goal = new CookedCompositeAssembledNode { m_composition = new[] { Leaf("dough"), Leaf("tomato") },
            m_cookingStep = cooking, m_progress = CookedCompositeOrderNode.CookingProgress.Cooked };
        AssemblyJob(w, new[] { plate }, new GameObject[0], goal);
        var window = UnityEngine.Object.FindObjectsOfType<ServerPlateStation>().Single().gameObject;
        var area = new KitchenAccess { Player = 1 };
        area.Peer = new KitchenAccess { Player = 2, Peer = area };
        area.Peer.UpdateRoutes(new GameObject("peer").Add(new BoxCollider()), new[] { counter, w.Target }, true, 1);
        area.UpdateRoutes(w.Chef.GroundCollider, new[] { w.Target, window, counter }, true, 1);
        w.Tasks.Coordinated = true;
        w.Tasks.Area = area;
        var orders = AssemblyOrders.Observe();
        Check(!w.Tasks.Choices(w.Chef, orders, new HashSet<string>(), false).Any(c => c.Exchange != null),
            "a chef with a direct plating route keeps their cooked base");
        area.UpdateRoutes(w.Chef.GroundCollider, new[] { w.Target, window }, true, 2);
        var transfer = w.Tasks.Choices(w.Chef, orders, new HashSet<string>(), true).Single(c => c.Exchange != null);
        Check(transfer.Exchange.Item == dough && transfer.Exchange.Counter == w.Target && transfer.Exchange.PlateSource == counter,
            "the blocked cook may hand over cooked food for remote plating on a shared board");
        w.Tasks.ConfigureExchange(transfer.Exchange);
        Check(w.Tasks.Start(w.Chef, 1, new ControlCommand { Operation = "task", Id = "handoff", Task = transfer.Request }) == null,
            "cooked base handoff accepted");
        DriveAssembly(w);
        Check(w.Tasks.Run.State == "succeeded" && ActionObservations.Occupant(w.Target) == dough,
            "cooked contents are preserved for the plating chef");
    }

    private static void MovingExchange()
    {
        var w = new World();
        var carrier = w.Delivery();
        carrier.Add(new DynamicGridLocation());
        var other = w.Delivery();
        var area = new KitchenAccess { Player = 1 };
        area.Peer = new KitchenAccess { Player = 2, Peer = area };
        var here = w.Chef.GroundCollider;
        var there = new GameObject("second support").Add(new BoxCollider());

        carrier.transform.position = Vector3.zero;
        area.UpdateRoutes(here, new[] { carrier, w.Target }, true, 1);
        area.Peer.UpdateRoutes(there, new[] { other }, true, 1);
        Check(area.TimeToPeer(carrier) == float.MaxValue, "an unseen stop is not a shipping route");
        carrier.transform.position = new Vector3(5, 0, 0);
        area.UpdateRoutes(here, new[] { w.Target }, false, 3);
        area.Peer.UpdateRoutes(there, new[] { other, carrier }, true, 3);
        Check(area.TimeToPeer(carrier) == float.MaxValue && area.Peer.TimeToPeer(carrier) == float.MaxValue,
            "neither a stale stance nor one-way movement proves a return route");
        carrier.transform.position = Vector3.zero;
        area.UpdateRoutes(here, new[] { w.Target, carrier }, true, 5);
        area.Peer.UpdateRoutes(there, new[] { other }, true, 5);
        Check(area.TimeToPeer(carrier) == 2, "a complete observed round trip predicts the next reachable stop");
        w.Tasks.Area = area;
        Check(w.Tasks.CounterArrival(carrier, 2) == float.MaxValue, "a manual task does not use a team's route");
        w.Tasks.Coordinated = true;
        Check(w.Tasks.CounterArrival(carrier, 2) == 2 && w.Tasks.CounterArrival(carrier, 3) == float.MaxValue,
            "a fresh ingredient job can use prior travel only for the observed receiver");
        area.UpdateRoutes(here, new[] { w.Target }, false, 5.5f);
        Check(area.TimeToPeer(carrier) == 1.5f, "a partial search during pickup keeps the same docked counter");
        carrier.transform.position = new Vector3(0, 0, 1);
        area.UpdateRoutes(here, new[] { w.Target }, false, 6);
        Check(area.TimeToPeer(carrier) == float.MaxValue, "a missed departure invalidates the sender's route immediately");
        area.Peer.Clear();
        area.UpdateRoutes(here, new[] { w.Target, carrier }, true, 7);
        Check(area.TimeToPeer(carrier) == float.MaxValue, "never reuse a carrying route after a change of support");
    }

    private static void DockWindows()
    {
        var w = new World();
        var counter = w.Delivery();
        counter.Add(new DynamicGridLocation { AccessGridManager = counter.Add(new QuadGridManager { Station = counter }) });
        var here = w.Chef.GroundCollider;
        var there = new GameObject("other raft").Add(new BoxCollider());
        var window = w.Delivery();
        window.Add(new ServerPlateStation());
        var area = new KitchenAccess { Player = 1 };
        area.Peer = new KitchenAccess { Player = 2, Peer = area };
        void Observe(float now, float x, bool local, bool remote, bool complete = true)
        {
            counter.transform.position = here.transform.position + here.transform.right * x;
            area.UpdateRoutes(here, local ? new[] { w.Target, counter } : new[] { w.Target }, complete, now);
            area.Peer.UpdateRoutes(there, remote ? new[] { window, counter } : new[] { window }, true, now);
        }
        Observe(0, 2, true, false);
        Observe(2, 2, true, false);
        Observe(5, 8, false, true);
        Observe(7, 8, false, true);
        Observe(10, 2, true, false);
        Check(area.TimeToPeer(counter, 3) == 5, "a partial first visit cannot establish the maximum loading time");
        Observe(12, 2, true, false);
        Observe(15, 8, false, true);
        Observe(17, 8, false, true);
        Observe(20, 2, true, false);
        Check(area.TimeToPeer(counter, 1) == 5 && area.TimeToPeer(counter, 3) == float.MaxValue,
            "only trips that can load before the observed departure use this window");
        var fixedCounter = w.Delivery();
        fixedCounter.transform.position = new Vector3(-4,0,0);
        fixedCounter.Add(new DynamicGridLocation { AccessGridManager = fixedCounter.Add(new QuadGridManager { Station = fixedCounter }) });
        w.Tasks.Area = area;
        w.Tasks.Coordinated = true;
        var spare = w.Ingredient("spare");
        spare.Add(new PhysicalAttachment()); spare.Add(new Pickup());
        w.Hold(spare);
        for (int n = 0; n < 12; n++) { w.Tick(.11f); w.Navigation.Available(w.Chef); }
        var storage = w.Tasks.Choices(w.Chef, new List<AssemblyOrder>(), new HashSet<string>(), false).Single();
        Check(storage.Exchange.Counter == fixedCounter && area.Peer.Travels(counter),
            "storage leaves the nearer travelling counter free and uses a stationary dynamic station");
        here.transform.position = new Vector3(3,0,4);
        here.transform.yaw = 1;
        here.transform.lossyScale = new Vector3(3,1,3);
        Observe(21, 2, false, false, false);
        Check(area.TimeToPeer(counter, .5f) == 4 && area.TimeToPeer(counter, 1.5f) == float.MaxValue,
            "a partial catalogue on a rotating raft retains the dock and counts down its remaining time");
        counter.transform.position += Vector3.right;
        Check(area.TimeToPeer(counter) == float.MaxValue,
            "between catalogue samples relative movement invalidates the last loaded route");
        Observe(22, 4, false, false);
        Observe(28, 4, false, false);
        Check(area.Peer.NextArrival(counter) == float.MaxValue,
            "a missed stop cannot be rolled into a new arrival by the sender");
        Observe(30, 2.4f, true, false);
        Check(!area.Docked(counter), "a passing route at the edge of a known stop is not yet a pickup");
        Observe(30.5f, 2, true, false);
        Check(area.Docked(counter), "returning to the observed parked position allows another pickup");
    }

    private static void IncomingPlate()
    {
        foreach (var outcome in new[] { "delivered", "no_stop", "departed_before_pickup" })
        {
            var w = new World();
            var window = ServingKitchen(w);
            window.transform.position = new Vector3(-2,0,0);
            var counter = w.Delivery();
            counter.Add(new Pickup());
            counter.Add(new DynamicGridLocation { AccessGridManager = counter.Add(new QuadGridManager { Station = counter }) });
            var dish = Dish(w);
            var here = w.Chef.GroundCollider;
            var remote = new GameObject("remote floor").Add(new BoxCollider());
            var area = new KitchenAccess { Player = 2 };
            area.Peer = new KitchenAccess { Player = 1, Peer = area };
            w.Tasks.Area = area;
            w.Tasks.Coordinated = true;
            for (int n = 0; n < 12; n++) { w.Tick(.11f); w.Navigation.Available(w.Chef); }
            area.Observe(w.Chef, w.Navigation, 1);
            var dock = counter.transform.position;
            void Away(float time)
            {
                counter.transform.position = new Vector3(70,0,0);
                area.UpdateRoutes(here, new[] { window }, true, time);
                area.Peer.UpdateRoutes(remote, new[] { w.Target, counter }, true, time);
            }
            void Return(float time)
            {
                counter.transform.position = dock;
                area.UpdateRoutes(here, new[] { window, counter }, true, time);
                area.Peer.UpdateRoutes(remote, new[] { w.Target }, true, time);
            }
            Away(5); Return(9); Away(13);
            counter.GetComponent<ServerAttachStation>().Item = dish;
            var orders = new List<AssemblyOrder>();
            var jobs = new HashSet<string>();
            Check(!w.Tasks.Choices(w.Chef, orders, jobs, false).Any(c => c.Incoming != null),
                "a distant plate does not tie up the courier for the whole ride");
            w.Hold(w.Ingredient("spare"));
            Check(w.Tasks.Choices(w.Chef, orders, jobs, false).Any(c => c.Incoming?.Plate == dish),
                "a busy courier starts earlier to leave time for a checked drop and a walk");
            w.Hold(null);
            Away(16.7f);
            w.Tasks.ReservedByOther = (_, item) => item == dish;
            Check(!w.Tasks.Choices(w.Chef, orders, jobs, false).Any(c => c.Incoming != null),
                "a plate reserved by its sender cannot trigger an early pickup");
            w.Tasks.ReservedByOther = null;
            var choice = w.Tasks.Choices(w.Chef, orders, jobs, false).Single(c => c.Incoming != null);
            Check(choice.Target == counter && choice.Incoming.Plate == dish,
                "the courier can meet the exact dish on the next observed cycle");
            w.Tasks.Incoming = choice.Incoming;
            StartDishTask(w);
            w.Tick(); w.Tick();
            Check(w.Tasks.Run.Phase == "meeting_moving_counter" && !w.Inputs.Contains(1) && !w.Skills.Run.Running,
                "the forecast alone cannot issue a pickup");
            if (outcome != "no_stop") Return(17);
            if (outcome == "departed_before_pickup")
            {
                for (int n = 0; n < 16 && !w.Skills.Run.Running; n++) w.Tick(.11f);
                Check(w.Skills.Run.Running && w.Skills.Run.Operation == "pick_up",
                    "the arriving dish starts a directed pickup");
            }
            if (outcome != "delivered")
            {
                Away(20);
                for (int n = 0; n < 10; n++) w.Tick(.11f);
                Check(w.Tasks.Run.Reason == "incoming_dish_changed" && !w.Inputs.Contains(1) &&
                    w.Navigation.Action.State == "idle",
                    $"a missed dock releases the courier without claiming a delivery ({outcome})");
            }
            else
            {
                window.GetComponent<ServerAttachStation>().Item = w.Ingredient("obstruction");
                Return(20);
                for (int n = 0; n < 6; n++) w.Tick(.11f);
                Check(w.Tasks.Run.Running && !w.Inputs.Contains(1),
                    "a docked plate can outlast the forecast while the service window is busy");
                window.GetComponent<ServerAttachStation>().Item = null;
                FinishDishTask(w, window, 1);
            }
        }
    }

    private static void ExchangeCounters()
    {
        foreach (bool occupied in new[] { false, true })
        {
            var w = new World();
            var holder = w.Delivery();
            var plate = AssemblyPlate(w, holder, Leaf("sample"));
            var surface = w.Delivery();
            var cooker = w.Delivery(); cooker.Add(new ServerCookingStation());
            AssemblyJob(w, new[] { plate }, new GameObject[0], Leaf("sample"));
            var window = UnityEngine.Object.FindObjectsOfType<ServerPlateStation>().Single().gameObject;
            var area = new KitchenAccess { Player = 1 };
            area.Peer = new KitchenAccess { Player = 2, Peer = area };
            var remote = new GameObject("second support").Add(new BoxCollider());
            area.UpdateRoutes(w.Chef.GroundCollider, new[] { holder, surface, cooker }, true, 1);
            area.Peer.UpdateRoutes(remote, new[] { window, w.Target }, true, 1);
            w.Tasks.Coordinated = true;
            w.Tasks.Area = area;
            var orders = AssemblyOrders.Observe();
            w.Tasks.Choices(w.Chef, orders, new HashSet<string>(), false);
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var offer = typeof(TaskActions).GetMethod("OfferExchange", flags);
            Check(offer.Invoke(w.Tasks, new object[] { orders }) == null, "a divided kitchen without a shared surface cannot exchange a plate");
            area.Peer.UpdateRoutes(remote, new[] { window, w.Target, surface }, true, 2);
            var choice = (KitchenChoice)offer.Invoke(w.Tasks, new object[] { orders });
            Check(choice?.Exchange?.Item == plate && choice.Exchange.Counter == surface, "a matching plate is offered on a mutually reachable counter");
            var command = new ControlCommand { Operation = "task", Id = "exchange", Task = choice.Request };
            Check(w.Tasks.Start(w.Chef, 1, command) != null, "an unconfigured executor cannot stage a meal");
            w.Tasks.ConfigureExchange(choice.Exchange);
            Check(w.Tasks.Start(w.Chef, 1, command) == null && w.Tasks.Reserves(plate) && w.Tasks.Reserves(surface),
                "the transfer reserves its exact cargo and counter");
            var claims = w.Tasks.ReservationIds();
            Check(claims.Contains(plate.GetInstanceID()) && claims.Contains(surface.GetInstanceID()),
                "the audit includes the destination even before the pickup starts");
            var other = w.Ingredient("other");
            if (occupied) surface.GetComponent<ServerAttachStation>().Item = other;
            DriveAssembly(w);
            Check(w.Tasks.ReservationIds().Count == 0, "terminal tasks release all transport reservations");
            if (occupied) Check(w.Tasks.Run.State == "blocked" && ActionObservations.Occupant(surface) == other,
                "a late occupant cancels the handoff before an incorrect press");
            else Check(w.Tasks.Run.State == "succeeded" && ActionObservations.Occupant(surface) == plate && w.Carrier.Item == null,
                "verified transfer leaves the same plate for the chef with window access");
        }
    }

    private static void SharedBoard()
    {
        var w = new World();
        var plate = AssemblyPlate(w, w.Delivery());
        var a = w.Delivery(); a.Add(new Pickup());
        a.Add(new PickupItemSpawner { m_itemPrefab = AssemblyRawPrefab(w, "first") });
        var b = w.Delivery(); b.Add(new Pickup());
        b.Add(new PickupItemSpawner { m_itemPrefab = AssemblyRawPrefab(w, "second") });
        var job = AssemblyJob(w, new[] { plate }, new GameObject[0], Leaf("first"), Leaf("second"));
        job.Assembly.Bases.Clear();
        var orders = AssemblyOrders.Observe();
        var taken = new HashSet<string> { orders[0].Id };
        var area = new KitchenAccess { Player = 2 };
        area.Peer = new KitchenAccess { Player = 1, Peer = area };
        var stations = new[] { a, b, w.Target };
        area.UpdateRoutes(w.Chef.GroundCollider, stations, true, 1);
        area.Peer.UpdateRoutes(w.Chef.GroundCollider, stations, true, 1);
        var helper = new TaskActions(w.Navigation, w.Skills, _ => { }, () => { }) {
            Area = area, Coordinated = true, ActiveAssembly = id => w.Tasks };
        w.Tasks.Coordinated = true;
        StartAssembly(w, job);
        for (int i = 0; i < 12 && w.Tasks.IntendedTarget == null; i++) w.Tick(.1f);
        var first = w.Tasks.IntendedTarget;
        var option = helper.Choices(w.Chef, orders, taken, false).Single(c => c.SharedBoard);
        Check((first == a || first == b) && option.Target == (first == a ? b : a),
            "the spare chef offers the missing input independent of the active pickup");
        w.Tasks.IncomingIngredient = id => option.Portion;
        Check(!helper.Choices(w.Chef, orders, taken, false).Any(c => c.SharedBoard),
            "an in-flight helper portion suppresses a duplicate fetch for that ticket");
        w.Tasks.Cancel("test");
        var teammate = new GameObject("lead");
        teammate.Add(new PlayerIDProvider { Id = 0 });
        teammate.Add(new PlayerControls { GroundCollider = w.Chef.GroundCollider });
        w.Tasks.Area = area;
        w.Tasks.SharedBoardOutput = option.Portion;
        Check(w.Tasks.Start(w.Chef, 1, new ControlCommand { Operation = "task", Id = "prep", Task = option.Request }) == null,
            "an independent shared board preparation is accepted");
        DriveAssembly(w);
        Check(w.Tasks.Run.State == "succeeded" && w.Carrier.Item == null &&
            RecipeProof.Equal(RecipeProof.Composition(ActionObservations.Occupant(w.Target)), option.Portion),
            "the helper leaves verified output on the shared board without a throw");
    }
}
