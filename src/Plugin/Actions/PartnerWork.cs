using System.Collections.Generic;
using SousChef.Core;
using UnityEngine;

namespace SousChef.Plugin.Actions
{
    // Rebuild the human contribution from native hands and active interactions.
    // An ingredient is a promise against one ticket only. The assembly executor
    // still needs to see real food before it can authorize a transfer.
    internal sealed class PartnerWork
    {
        private readonly HashSet<GameObject> busy = new HashSet<GameObject>();
        private readonly Dictionary<string, List<AssembledDefinitionNode>> committed =
            new Dictionary<string, List<AssembledDefinitionNode>>();
        private readonly HashSet<string> claimed = new HashSet<string>();
        private readonly List<object> evidence = new List<object>();

        internal bool Uses(GameObject item) { return item != null && busy.Contains(item); }
        internal bool Covers(string ticket) { return claimed.Contains(ticket); }
        internal object Describe() { return evidence.ToArray(); }

        internal void Observe(IEnumerable<PlayerControls> partners, List<AssemblyOrder> tickets)
        {
            busy.Clear(); committed.Clear(); claimed.Clear(); evidence.Clear();
            foreach (var player in partners)
            {
                if (player == null) continue;
                var controls = player.GetComponent<ClientPlayerControlsImpl_Default>();
                var interaction = controls == null ? null : controls.GetCurrentlyInteracting();
                if (interaction != null)
                {
                    busy.Add(interaction.gameObject);
                    Allocate(ActionObservations.Occupant(interaction.gameObject), tickets);
                }
                Allocate(ActionObservations.Held(player), tickets);
            }
        }
        private void Allocate(GameObject item, List<AssemblyOrder> tickets)
        {
            if (item == null || !busy.Add(item) || TaskNative.Burnt(item)) return;
            bool plate = item.GetComponent<ServerPlate>() != null;
            var contents = plate ? RecipeProof.Composition(item) : AssemblyPreparation.Composition(item);
            if (contents == null || RecipeProof.Empty(contents)) return;
            foreach (var order in tickets)
            {
                if (claimed.Contains(order.Id)) continue;
                if (plate)
                {
                    if (!AssemblyResources.PlateFits(order, item, contents)) continue;
                    // Complete plates are matched once by CoveredOrders.
                    if (RecipeProof.Equal(contents, order.Goal)) return;
                    claimed.Add(order.Id);
                }
                else
                {
                    var parts = RecipeProof.Parts(order.Goal);
                    for (int i = 0; i < parts.Count; i++)
                        if (parts[i] is CompositeAssembledNode step)
                            foreach (var input in step.m_composition) parts.Add(input);
                    var reserved = new List<AssembledDefinitionNode>();
                    Credit(order.Id, reserved);
                    foreach (var part in reserved)
                    {
                        int at = parts.FindIndex(value => RecipeProof.Equal(part, value));
                        if (at >= 0) parts.RemoveAt(at);
                    }
                    if (!parts.Exists(part => RecipeProof.Equal(part, contents))) continue;
                    reserved.Add(contents);
                    committed[order.Id] = reserved;
                    if (RecipeProof.Equal(contents, order.Goal)) claimed.Add(order.Id);
                }
                evidence.Add(Json.Object("order", order.Id, "item", item.name, "instanceId", item.GetInstanceID()));
                break;
            }
        }

        internal void Credit(string ticket, List<AssembledDefinitionNode> stock)
        {
            List<AssembledDefinitionNode> portions;
            if (committed.TryGetValue(ticket, out portions)) stock.AddRange(portions);
        }
    }
}
