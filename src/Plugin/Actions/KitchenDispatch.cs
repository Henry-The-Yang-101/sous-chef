using System;
using System.Collections.Generic;
using SousChef.Core;

namespace SousChef.Plugin.Actions
{
    // There are at most two controlled seats. Consider complete assignments
    // (including an idle seat) so a flexible chef can leave the only job their
    // teammate can do. The priority of a ticket comes from its quickest viable
    // plan. A longer walk must never make the same ticket look more urgent.
    internal sealed class KitchenDispatch
    {
        private readonly List<KitchenChoice>[] options;
        private readonly KitchenChoice[] current, best;
        private readonly Dictionary<string, WorkOffer> quickest = new Dictionary<string, WorkOffer>();
        private readonly List<string> priority = new List<string>();

        internal static KitchenChoice[] Select(params List<KitchenChoice>[] options)
        {
            var dispatcher = new KitchenDispatch(options);
            dispatcher.Assign(0);
            return dispatcher.best;
        }

        private KitchenDispatch(List<KitchenChoice>[] options)
        {
            this.options = options;
            current = new KitchenChoice[options.Length];
            best = new KitchenChoice[options.Length];
            foreach (var seat in options)
                foreach (var job in seat)
                {
                    if (!job.Offer.Ready) continue;
                    WorkOffer old;
                    if (!quickest.TryGetValue(job.Key, out old)) priority.Add(job.Key);
                    else if (job.Offer.Feasible != old.Feasible ? old.Feasible : Duration(old) <= Duration(job.Offer)) continue;
                    quickest[job.Key] = job.Offer;
                }
            priority.Sort(CompareJobs);
        }

        private static float Duration(WorkOffer offer)
        { return offer.Remaining + offer.PassiveSeconds + offer.Cost; }

        private int CompareJobs(string left, string right)
        {
            var a = quickest[left]; var b = quickest[right];
            // Emergencies and already plated dishes come first. Among ordinary
            // tickets use least slack for feasible meals, and the smallest
            // shortfall when all remaining estimates miss their deadlines.
            if (a.Class >= 2 && b.Class >= 2 && a.Feasible != b.Feasible) return a.Feasible ? -1 : 1;
            if (a.Class != b.Class) return a.Class.CompareTo(b.Class);
            if (a.Slack != b.Slack) return a.Feasible ? a.Slack.CompareTo(b.Slack) : b.Slack.CompareTo(a.Slack);
            return Duration(a).CompareTo(Duration(b));
        }

        private void Assign(int seat)
        {
            if (seat == options.Length)
            {
                if (Improves()) Array.Copy(current, best, current.Length);
                return;
            }
            foreach (var job in options[seat])
            {
                if (!job.Offer.Ready || !job.Offer.Feasible && quickest[job.Key].Feasible) continue;
                bool conflict = false;
                for (int i = 0; i < seat; i++)
                    if (current[i] != null && (current[i].Key == job.Key || job.Target != null && current[i].Target == job.Target))
                    { conflict = true; break; }
                if (conflict) continue;
                current[seat] = job;
                Assign(seat + 1);
            }
            current[seat] = null;
            Assign(seat + 1);
        }

        private bool Improves()
        {
            foreach (var key in priority)
            {
                bool candidate = false, existing = false;
                for (int i = 0; i < current.Length; i++)
                {
                    candidate |= current[i] != null && current[i].Key == key;
                    existing |= best[i] != null && best[i].Key == key;
                }
                if (candidate != existing) return candidate;
            }
            // Same jobs. Avoid interrupting work, then minimize total time.
            int interruptions = 0;
            float difference = 0;
            for (int i = 0; i < current.Length; i++)
            {
                if (current[i] != null)
                { if (current[i].Interrupts) interruptions++; difference += Duration(current[i].Offer); }
                if (best[i] != null)
                { if (best[i].Interrupts) interruptions--; difference -= Duration(best[i].Offer); }
            }
            return interruptions != 0 ? interruptions < 0 : difference < 0;
        }
    }
}
