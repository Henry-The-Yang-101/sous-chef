using System;
using UnityEngine;

namespace SousChef.Plugin.Actions
{
    // One counter, as seen from one chef's support. Keep distances in game
    // units even if the floor collider has a non-unit scale.
    internal sealed class CounterMotion
    {
        private Collider floor;
        private bool sampled, visited, away, sawArrival;
        private Vector3? parked;
        internal bool Travels { get; private set; }
        internal Vector3? LocalDock { get; set; }
        private Vector3 position, velocity, stop, lastReachable;
        private float time, lastVisit, lastAccess, period, dwell;

        private Vector3 Relative(Vector3 point)
        {
            return floor == null ? point :
                Quaternion.Inverse(floor.transform.rotation) * (point - floor.transform.position);
        }

        public void Delay(float seconds)
        { time += seconds; lastVisit += seconds; lastAccess += seconds; }

        public void Observe(Vector3 world, float now, bool reachable, Collider support = null)
        {
            if (floor != support || now < time)
            {
                sampled = visited = away = Travels = sawArrival = false;
                parked = null;
                velocity = Vector3.zero;
                period = dwell = 0;
                floor = support;
            }
            var point = Relative(world);
            if (sampled && now > time + .01f) velocity = (point - position) / (now - time);
            position = point; time = now; sampled = true;
            if (!reachable)
            {
                // An incomplete search is not a departure. Require physical
                // separation from the last position with a proven route.
                if (visited && !away && Vector3.Distance(point, lastReachable) > .6f)
                {
                    away = Travels = true;
                    // At startup a counter may already be halfway through
                    // its stay. Only time a visit when we saw it arrive.
                    if (sawArrival) dwell = lastAccess - lastVisit;
                }
                return;
            }
            lastReachable = point; lastAccess = now;
            if (visited && !away)
            {
                if (velocity.sqrMagnitude < .01f) parked = point;
                return;
            }
            sawArrival = away;
            // A different reachable stop on the same floor starts a new
            // observation. Do not conflate it with a return to the first one.
            if (!visited || Vector3.Distance(point, stop) > .75f)
            {
                LocalDock = parked = null;
                stop = point;
                period = dwell = 0;
            }
            else
            {
                float cycle = now - lastVisit;
                period = cycle > 1 ? cycle : 0;
            }
            lastVisit = now; visited = true; away = false;
        }

        internal bool StillAtStop(Vector3 world)
        { return visited && !away && Vector3.Distance(Relative(world), lastReachable) < .05f; }

        // A counter can become reachable for a frame as it slows down.
        // When we have seen it park, wait for that part of the approach
        // before committing a new trip. Pass-through counters have no stop.
        internal bool Settling
        { get { return Travels && parked.HasValue && !ParkedHere; } }
        internal bool ParkedHere
        { get { return parked.HasValue && Vector3.Distance(position, parked.Value) <= .1f; } }

        // Window estimates guide the decision to start a trip. They never
        // authorize a press, or close a route with no measured dwell time.
        internal float LoadingSeconds(float now)
        {
            return !away && period > 0 && dwell > 0 ? Math.Max(0, lastVisit + dwell - now) : Single.MaxValue;
        }

        public float ArrivalSeconds(float now)
        {
            if (!visited || !away) return Single.MaxValue;
            // An observed cycle includes acceleration and stops. Do not roll
            // a missed arrival forward forever if the kitchen changes layout.
            if (period > 0)
            {
                float remaining = lastVisit + period - now;
                if (remaining > 0) return remaining;
            }
            if (velocity.sqrMagnitude > .01f && now - time <= 1)
            {
                float duration = Vector3.Dot(stop - position, velocity) / velocity.sqrMagnitude;
                if (duration > 0 && duration <= 30 && Vector3.Distance(position + velocity * duration, stop) < .75f)
                    return Math.Max(.1f, duration - (now - time));
            }
            return Single.MaxValue;
        }

        // After a full round trip the sender can predict the next arrival
        // even before the receiver has observed two visits of its own.
        internal float ObservedTripTo(CounterMotion destination, float now)
        {
            if (period <= 0 || !destination.away || destination.lastVisit <= lastVisit - period ||
                destination.lastVisit >= lastVisit) return Single.MaxValue;
            float remaining = destination.lastVisit + period - now;
            return remaining > 0 ? remaining : Single.MaxValue;
        }
    }
}
