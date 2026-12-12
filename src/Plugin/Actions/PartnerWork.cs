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
        private readonly Dictionary<GameObject, string> allocation = new Dictionary<GameObject, string>();
        private readonly List<object> evidence = new List<object>();

        internal bool Uses(GameObject item) { return item != null && busy.Contains(item); }
        internal bool Covers(string ticket) { return claimed.Contains(ticket); }
        internal object Describe() { return evidence.ToArray(); }

        internal void Clear()
        {
            busy.Clear(); committed.Clear(); claimed.Clear(); evidence.Clear(); allocation.Clear();
        }

        internal void Observe(IEnumerable<PlayerControls> partners, List<AssemblyOrder> tickets, HashSet<string> assigned = null)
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
                    Allocate(ActionObservations.Occupant(interaction.gameObject), tickets, assigned);
                }
                Allocate(ActionObservations.Held(player), tickets, assigned);
            }
            foreach (var item in new List<GameObject>(allocation.Keys))
                if (item == null || !busy.Contains(item)) allocation.Remove(item);
        }
        private void Allocate(GameObject item, List<AssemblyOrder> tickets, HashSet<string> assigned)
        {
            if (item == null || !busy.Add(item) || TaskNative.Burnt(item)) return;
            bool plate = item.GetComponent<ServerPlate>() != null;
            var contents = plate ? RecipeProof.Composition(item) : AssemblyPreparation.Composition(item);
            if (contents == null || RecipeProof.Empty(contents)) return;
            // An exact meal beats a compatible partial dish. Preserve a
            // continuing contribution across planning ticks, and give fresh
            // work to an unassigned copy before interrupting a teammate.
            string previous;
            allocation.TryGetValue(item, out previous);
            AssemblyOrder best = null;
            int bestRank = int.MaxValue;
            foreach (var order in tickets)
            {
                if (claimed.Contains(order.Id)) continue;
                bool exact = RecipeProof.Equal(contents, order.Goal);
                int rank = (exact ? 0 : 4) + (order.Id == previous ? 0 : 2) +
                    (assigned != null && assigned.Contains(order.Id) ? 1 : 0);
                if (rank >= bestRank) continue;
                if (plate)
                {
                    if (!AssemblyResources.PlateFits(order, item, contents)) continue;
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
                    if (!exact && !parts.Exists(part => RecipeProof.Equal(part, contents))) continue;
                }
                best = order;
                bestRank = rank;
            }
            if (best == null) { allocation.Remove(item); return; }
            allocation[item] = best.Id;
            if (plate || RecipeProof.Equal(contents, best.Goal)) claimed.Add(best.Id);
            if (!plate)
            {
                List<AssembledDefinitionNode> portions;
                if (!committed.TryGetValue(best.Id, out portions)) committed[best.Id] = portions = new List<AssembledDefinitionNode>();
                portions.Add(contents);
            }
            evidence.Add(Json.Object("order", best.Id, "item", item.name, "instanceId", item.GetInstanceID(),
                "coversOrder", claimed.Contains(best.Id)));
        }

        internal void Credit(string ticket, List<AssembledDefinitionNode> stock)
        {
            List<AssembledDefinitionNode> portions;
            if (committed.TryGetValue(ticket, out portions)) stock.AddRange(portions);
        }
    }
}
