using System;
using System.Collections.Generic;
using SousChef.Core;
using UnityEngine;

namespace SousChef.Plugin.Navigation
{
    // A portal is a directed native transport edge, never a walking chord.
    // Only the selected trigger is exempted during its checked entry/exit walk.
    internal sealed class PortalLink
    {
        public Teleportal Source;
        public ServerTeleportal Server;
        public ServerTeleportalPlayerSender Sender;
        public ServerTeleportal ExitServer;
        public TeleportalPlayerReceiver Receiver;
        public ServerTeleportalPlayerReceiver ServerReceiver;
        public Collider Trigger, ExitTrigger;
        public Vector3 Entry, Exit, RawExit;
        public float StagingDistance = 1.25f;
        public bool Valid, HasMoved, GeometryObserved;
        private sealed class Stop { public Vector3 Position; public float Duration; }
        private readonly List<Stop> stops = new List<Stop>();
        private float restingSince = -1;
        private Stop currentStop;
        public bool CrossesGap;
        private Vector3 lastAttachPosition;
        private float lastAttachTime = -1;
        public Vector3 ReceiverVelocity { get; private set; }
        public void ObserveReceiver()
        {
            // Refresh and the entry check can run in the same Unity frame.
            // Keep that second read from erasing a velocity just measured.
            float now = Time.time;
            if (lastAttachTime == now) return;
            var position = Receiver.m_attachPoint.position;
            if (lastAttachTime >= 0 && now > lastAttachTime)
            {
                var displacement = position - lastAttachPosition;
                if (now - lastAttachTime > .25f)
                {
                    // A pause or a missing observation splits the visit.
                    restingSince = -1; currentStop = null;
                }
                else if (displacement.sqrMagnitude > .000001f)
                {
                    if (restingSince >= 0 && lastAttachTime - restingSince >= .25f)
                    {
                        if (currentStop == null) stops.Add(currentStop = new Stop { Position = lastAttachPosition });
                        currentStop.Duration = lastAttachTime - restingSince;
                    }
                    restingSince = -1; currentStop = null;
                }
                else if (HasMoved && restingSince < 0)
                {
                    restingSince = lastAttachTime;
                    currentStop = stops.Find(stop => (stop.Position - position).sqrMagnitude < .0025f);
                }
                if (displacement.sqrMagnitude > .000001f) HasMoved = true;
                ReceiverVelocity = displacement / (now - lastAttachTime);
            }
            lastAttachTime = now;
            lastAttachPosition = position;
        }
        public float? RemainingDwell
        {
            get
            {
                // A stationary receiver can start moving during the send
                // animation. Expire a missed departure instead of indefinitely
                // blocking a newly fixed exit.
                if (!CrossesGap) return null;
                // On a stop-and-go receiver, the first moving frame can
                // have almost zero speed. The stop has ended regardless.
                // Continuously moving receivers still use projected support.
                if (stops.Count != 0 && restingSince < 0) return 0;
                if (currentStop == null) return null;
                float remaining = currentStop.Duration - (lastAttachTime - restingSince);
                return remaining >= -.25f ? (float?)Mathf.Max(0, remaining) : null;
            }
        }
        public string GeometryReason;
        public object GeometryFailure;
        public int Id { get { return Source.GetInstanceID(); } }
        public bool Connected
        {
            get
            {
                return Source != null && Source.isActiveAndEnabled && Server != null && Server.isActiveAndEnabled &&
                    Sender != null && Sender.isActiveAndEnabled && (ExitServer == null || ExitServer.isActiveAndEnabled) &&
                    Trigger != null && Trigger.enabled && Trigger.isTrigger &&
                    Receiver != null && Receiver.isActiveAndEnabled && ServerReceiver != null && ServerReceiver.isActiveAndEnabled &&
                    Source.m_exitPortal == Receiver.gameObject && Receiver.m_attachPoint != null &&
                    (ExitTrigger == null || (ExitTrigger.enabled && ExitTrigger.gameObject.activeInHierarchy));
            }
        }
        public bool Ready(PlayerControls chef)
        {
            var traveller = chef.GetComponent<ServerTeleportablePlayer>();
            return Connected && traveller != null && traveller.CanTeleport(Server) &&
                Server.CanTeleport(traveller) && !Server.IsReceiving() && ServerReceiver.CanTeleportTo(traveller);
        }
        public float SendDuration
        {
            get
            {
                var sender = Source == null ? null : Source.GetComponent<TeleportalPlayerSender>();
                return (Source == null ? 0 : Source.m_receiveDelay) +
                    (sender == null || sender.m_SenderAnimation == null ? 0 : sender.m_SenderAnimation.m_CurveTime);
            }
        }
        public float Timeout
        {
            get
            {
                return Mathf.Clamp(5f + SendDuration + (Source == null ? 0 : Source.m_cooldownTime) +
                    (Receiver == null || Receiver.m_ReceiverAnimation == null ? 0 : Receiver.m_ReceiverAnimation.m_CurveTime), 5, 30);
            }
        }
        public static bool Travelling(PlayerControls chef)
        {
            if (chef == null) return false;
            var server = chef.GetComponent<ServerTeleportablePlayer>();
            var client = chef.GetComponent<ClientTeleportablePlayer>();
            return (server != null && server.IsTeleporting()) || (client != null && client.IsTeleporting());
        }
    }

    internal sealed partial class WalkPhysics
    {
        private readonly Dictionary<int, PortalLink> portals = new Dictionary<int, PortalLink>();
        private sealed class PortalConnector { public bool Valid; public GroundSample[] Support; }
        private readonly Dictionary<int, Dictionary<WalkCell, PortalConnector>> portalEntries = new Dictionary<int, Dictionary<WalkCell, PortalConnector>>();
        private readonly Dictionary<int, Dictionary<WalkCell, PortalConnector>> portalExits = new Dictionary<int, Dictionary<WalkCell, PortalConnector>>();
        private Collider permittedPortalTrigger, exitPortal;
        public PortalLink Portal(int id) { PortalLink link; return portals.TryGetValue(id, out link) ? link : null; }
        public void ObservePortalMotion()
        {
            foreach (var link in portals.Values)
                if (link.Connected) link.ObserveReceiver();
        }
        private Vector3 exitDirection;
        public void LeavePortal(PortalLink link)
        {
            exitPortal = link.ExitTrigger;
            if (exitPortal == null) return;
            Vector3 away = link.Exit - exitPortal.bounds.center; away.y = 0;
            exitDirection = away.normalized;
        }
        public bool ExitClearance(Vector3 position, out Vector3 stance)
        {
            stance = position;
            if (exitPortal == null || !exitPortal.enabled || exitDirection.sqrMagnitude < .9f) return false;
            // A bidirectional portal can send the chef straight back if a turn
            // at the attach point sweeps the body into its trigger. Walk clear
            // on the arrival side before turning toward the next waypoint.
            Bounds bounds = exitPortal.bounds;
            Vector3 center = bounds.center; center.y = position.y;
            float extent = Mathf.Abs(exitDirection.x) * bounds.extents.x + Mathf.Abs(exitDirection.z) * bounds.extents.z;
            float clearance = extent + nativeRadius + .1f;
            if (Vector3.Distance(position, center) >= clearance) { exitPortal = null; return false; }
            Vector3 guess = center + exitDirection * (clearance + .2f); Collider support;
            return PortalOutward(exitPortal, position, guess) && PortalStand(guess, exitPortal, out stance, out support) &&
                PortalSegment(position, stance, exitPortal);
        }
        public object PortalDiagnostics()
        {
            var result = new List<object>();
            foreach (PortalLink link in portals.Values)
                result.Add(SousChef.Core.Json.Object("id", link.Id, "valid", link.Valid, "geometryReason", link.GeometryReason, "geometryFailure", link.GeometryFailure, "groundPlayer", link.Receiver == null ? null : (object)link.Receiver.m_groundPlayer, "entry", Values.Vector(link.Entry), "exit", Values.Vector(link.Exit), "rawExit", Values.Vector(link.RawExit)));
            return result;
        }

        private void RefreshPortals()
        {
            // Connector geometry shares the walking cache's invalidation rules.
            // Flow and native availability remain live, outside this cache.
            if (Changed || changed.Count > 0) { portalEntries.Clear(); portalExits.Clear(); }
            var present = new HashSet<int>();
            for (int i = 0; i < nearbyCount; i++)
            {
                Collider trigger = nearby[i];
                if (trigger == null || !trigger.isTrigger) continue;
                var source = trigger.GetComponent<Teleportal>();
                if (source == null || source.m_exitPortal == null) continue;
                var sender = source.GetComponent<ServerTeleportalPlayerSender>();
                var receiver = source.m_exitPortal.GetComponent<TeleportalPlayerReceiver>();
                var serverReceiver = source.m_exitPortal.GetComponent<ServerTeleportalPlayerReceiver>();
                var server = source.GetComponent<ServerTeleportal>();
                if (sender == null || !sender.isActiveAndEnabled || receiver == null || serverReceiver == null || server == null) continue;
                int id = source.GetInstanceID(); present.Add(id);
                PortalLink link;
                bool known = portals.TryGetValue(id, out link);
                if (!known) portals[id] = link = new PortalLink();
                Vector3 oldEntry = link.Entry, oldExit = link.Exit;
                Collider oldTrigger = link.Trigger, oldExitTrigger = link.ExitTrigger;
                link.Source = source; link.Server = server; link.Sender = sender; link.Trigger = trigger;
                link.ExitServer = source.m_exitPortal.GetComponent<ServerTeleportal>();
                link.Receiver = receiver; link.ServerReceiver = serverReceiver;
                link.ExitTrigger = source.m_exitPortal.GetComponent<Collider>();
                link.Valid = PortalGeometry(link);
                if (known && ((oldEntry - link.Entry).sqrMagnitude > .0025f || (oldExit - link.Exit).sqrMagnitude > .0025f)) link.HasMoved = true;
                link.GeometryFailure = link.Valid || !TraceEnabled ? null : Failure;
                if (!oldEntry.Equals(link.Entry) || !oldExit.Equals(link.Exit) || oldTrigger != link.Trigger || oldExitTrigger != link.ExitTrigger)
                { portalEntries.Remove(id); portalExits.Remove(id); }
            }
            var removed = new List<int>();
            foreach (var pair in portals) if (!present.Contains(pair.Key)) { pair.Value.Valid = false; removed.Add(pair.Key); }
            foreach (int id in removed) { portals.Remove(id); portalEntries.Remove(id); portalExits.Remove(id); }
        }

        public bool PortalGeometry(PortalLink link)
        {
            link.GeometryReason = "configuration";
            if (!link.Connected || link.Source.m_teleportArc <= 0 || link.Receiver.m_ReceiverAnimation == null) return false;
            link.ObserveReceiver();
            // The native activation cone points along the portal's local +X.
            Vector3 facing = link.Source.transform.right; facing.y = 0;
            if (facing.sqrMagnitude < .99f) return false;
            Vector3 extent = link.Trigger.bounds.extents;
            float front = Mathf.Abs(facing.x) * extent.x + Mathf.Abs(facing.z) * extent.z;
            // Native trigger contact happens at the front of the capsule. The
            // trigger centre can sit behind the portal's solid frame/wall.
            Vector3 entry = link.Trigger.bounds.center + facing.normalized * (front + nativeRadius - .06f);
            entry.y = link.Source.transform.position.y;
            Collider ground; Vector3 point;
            link.GeometryReason = "entry_clearance";
            if (!PortalStand(entry, link.Trigger, out point, out ground)) return false;
            if (link.GeometryObserved && (link.Entry - point).sqrMagnitude > .0025f) link.HasMoved = true;
            link.Entry = point;
            // Some native portals sit on a shallow raised platform. Keep the
            // long turning approach where it fits, otherwise brake on the
            // furthest checked, level stance available in front of the lip.
            link.StagingDistance = 1.25f;
            Vector3 stance; Collider stanceGround;
            while (link.StagingDistance > .4f)
            {
                Vector3 guess = link.Entry + facing.normalized * link.StagingDistance;
                if (PortalStand(guess, link.Trigger, out stance, out stanceGround) && Mathf.Abs(stance.y - link.Entry.y) < .03f &&
                    PortalSegment(stance, link.Entry, link.Trigger)) break;
                link.StagingDistance = link.StagingDistance > .8f ? .8f : .4f;
            }
            // Match ClientTeleportalPlayerReceiver: grounded attach-point offset
            // plus the native animation's final position (not the portal centre).
            link.GeometryReason = "receiver_ground";
            Transform attach = link.Receiver.m_attachPoint;
            int count = Physics.RaycastNonAlloc(attach.position, Vector3.down, hits, 2f, groundMask, QueryTriggerInteraction.Ignore); Queries++;
            if (count == hits.Length) { Overflow = true; return false; }
            float distance = Single.MaxValue; Vector3 offset = Vector3.zero;
            for (int i = 0; i < count; i++)
                if (hits[i].collider != null && hits[i].distance < distance)
                { distance = hits[i].distance; offset = hits[i].point - attach.position; }
            if (!link.Receiver.m_groundPlayer || distance == Single.MaxValue) offset = Vector3.zero;
            link.GeometryReason = "exit_clearance";
            Vector3 exit = attach.position + attach.rotation * link.Receiver.m_ReceiverAnimation.m_TargetPositionValue + offset;
            link.RawExit = exit;
            if (!SupportedExit(link, exit, out point))
            {
                if (link.HasMoved) link.CrossesGap = true;
                return false;
            }
            if (link.GeometryObserved && (link.Exit - point).sqrMagnitude > .0025f) link.HasMoved = true;
            link.Exit = point; link.GeometryObserved = true; link.GeometryReason = "ready";
            return true;
        }
        private bool SupportedExit(PortalLink link, Vector3 exit, out Vector3 point)
        {
            Collider ground; point = exit;
            return (exit - Position).sqrMagnitude <= (Range - 2) * (Range - 2) &&
                PortalStand(exit, link.ExitTrigger, out point, out ground, 4.1f) &&
                PortalLandingClear(exit, point, link.ExitTrigger);
        }
        public bool ProjectedLandingClear(PortalLink link, float approach)
        {
            // The native receiver chooses the arrival point after the sender
            // animation and its delay. Only use a prediction to veto entry:
            // both the measured exit and the actual arrival stay checked.
            float horizon = approach + link.SendDuration;
            if (link.RemainingDwell <= horizon) return false;
            Vector3 drift = link.ReceiverVelocity * horizon;
            Vector3 point;
            return drift.sqrMagnitude < .0001f || SupportedExit(link, link.RawExit + drift, out point);
        }
        private bool PortalStand(Vector3 guess, Collider trigger, out Vector3 point, out Collider ground, float drop = -1)
        {
            Collider saved = permittedPortalTrigger; permittedPortalTrigger = trigger;
            try { RaycastHit hit; return Stand(guess, out point, out ground, radius, out hit, drop); }
            finally { permittedPortalTrigger = saved; }
        }
        public bool PortalLandingClear(Vector3 from, Vector3 to, Collider trigger)
        {
            Vector3 delta = from - to;
            if (delta.y < -.1f || delta.y > 4.01f || delta.x*delta.x + delta.z*delta.z > .01f) return Fail("portal_landing_displacement", from);
            Vector3 supported; Collider support;
            if (!PortalStand(to, trigger, out supported, out support) || Vector3.Distance(supported, to) > .1f)
                return Fail("portal_landing_support", to);
            Collider saved = permittedPortalTrigger; permittedPortalTrigger = trigger;
            try
            {
                Vector3 low, high; Capsule(from, out low, out high, ContactRadius);
                int count = Physics.OverlapCapsuleNonAlloc(low, high, ContactRadius, overlaps, ~0, QueryTriggerInteraction.Collide); Queries++;
                if (count == overlaps.Length) { Overflow = true; return false; }
                var separating = new HashSet<Collider>();
                for (int i = 0; i < count; i++)
                {
                    Collider obstacle = overlaps[i];
                    if (!Blocks(obstacle)) continue;
                    // Native receiver animations disable collision, and some
                    // elevated exits restore it touching the underside of the
                    // kitchen ceiling. Permit only a proven downward separation
                    // along the checked landing, never lateral obstacle escape.
                    // Use the stored full-size body, since the native animation
                    // shrinks/disables the chef collider while receiving. A level
                    // box's horizontal underside proves downward separation.
                    if (Dangerous(obstacle) || !(obstacle is BoxCollider) ||
                        Mathf.Abs(Vector3.Dot(obstacle.transform.up, Vector3.up)) < .9999f ||
                        obstacle.bounds.center.y < from.y + height * .5f ||
                        to.y + height - Skin >= obstacle.bounds.min.y)
                        return Fail("portal_landing_overlap", from, obstacle);
                    separating.Add(obstacle);
                }
                float length = delta.magnitude;
                if (length < .0001f) return true;
                count = Physics.CapsuleCastNonAlloc(low, high, ContactRadius, -delta / length, hits, length, ~0, QueryTriggerInteraction.Collide); Queries++;
                if (count == hits.Length) { Overflow = true; return false; }
                for (int i = 0; i < count; i++)
                    if (Blocks(hits[i].collider) && !separating.Contains(hits[i].collider)) return Fail("portal_landing_sweep", from, hits[i].collider);
                return true;
            }
            finally { permittedPortalTrigger = saved; }
        }
        public bool PortalSegment(Vector3 from, Vector3 to, Collider trigger, int history = 0)
        { return PortalSegment(from, to, trigger, ref history); }
        public bool PortalSegment(Vector3 from, Vector3 to, Collider trigger, ref int history)
        {
            Collider saved = permittedPortalTrigger; permittedPortalTrigger = trigger;
            int result = history;
            try
            {
                bool clear = Segment(from, to, Vector3.Distance(from, Position) < .02f ? ContactRadius : radius, true, null, value => result = value, history);
                history = result; return clear;
            }
            finally { permittedPortalTrigger = saved; }
        }
        public bool PortalEntry(Vector3 from, PortalLink link, int history = 0)
        {
            return InPortalArc(from, link) && PortalSegment(from, link.Entry, link.Trigger, history);
        }
        private bool PortalApproachAligned(Vector3 from, PortalLink link)
        {
            Vector3 delta = from - link.Entry; delta.y = 0;
            Vector3 outward = link.Source.transform.right; outward.y = 0; outward = outward.normalized;
            float along = Vector3.Dot(delta, outward);
            // Begin turning on the open floor, before native movement's update
            // lag can carry a lateral approach into the narrow portal frame.
            return along >= link.StagingDistance - .05f && (delta - outward * along).magnitude <= .2f;
        }
        public bool PortalApproach(Vector3 from, PortalLink link)
        {
            if (!link.Connected) return false;
            Vector3 delta = from - link.Entry; delta.y = 0;
            Vector3 outward = link.Source.transform.right; outward.y = 0; outward = outward.normalized;
            float along = Vector3.Dot(delta, outward);
            return along >= Mathf.Max(.2f, link.StagingDistance - .25f) &&
                (delta - outward * along).magnitude <= (link.StagingDistance < 1 ? .2f : .5f) && PortalEntry(from, link);
        }
        private bool InPortalArc(Vector3 from, PortalLink link)
        {
            if (!link.Valid || !link.Connected || Vector3.Distance(from, link.Entry) > 2f) return false;
            Vector3 delta = from - link.Trigger.bounds.center; delta.y = 0;
            // Stay strictly inside the activation cone, including at first contact.
            if (Vector3.Dot(delta.normalized, link.Source.transform.right) <= Mathf.Cos(link.Source.m_teleportArc * Mathf.Deg2Rad) + .02f) return false;
            return true;
        }
        private bool PortalConnectorClear(PortalLink link, WalkCell cell, bool entering, out int history)
        {
            var cache = entering ? portalEntries : portalExits;
            Dictionary<WalkCell, PortalConnector> connectors;
            if (!cache.TryGetValue(link.Id, out connectors)) cache[link.Id] = connectors = new Dictionary<WalkCell, PortalConnector>();
            WalkCell key = GeometryCell(cell); PortalConnector connector;
            Vector3 from = entering ? Point(cell) : link.Exit, to = entering ? link.Entry : Point(cell);
            if (!connectors.TryGetValue(key, out connector))
            {
                var samples = new List<GroundSample>();
                Collider saved = permittedPortalTrigger;
                permittedPortalTrigger = entering ? link.Trigger : PortalOutward(link.ExitTrigger, from, to) ? link.ExitTrigger : null;
                bool valid;
                try { valid = Segment(from, to, radius, false, samples); }
                finally { permittedPortalTrigger = saved; }
                connectors[key] = connector = new PortalConnector { Valid = valid, Support = samples.ToArray() };
            }
            history = entering ? cell.SurfaceHistory : 0;
            if (!connector.Valid) return false;
            IMovingSurface current = null, previous = null;
            if (history != 0) surfaceHistories.TryGetValue(history, out previous);
            bool first = true;
            foreach (GroundSample sample in connector.Support)
            {
                if (sample.Ground == null) return false;
                if (first) { current = MovingSurface(sample.Ground); first = false; }
                TrackSurface(sample.Ground, sample.Point, ref current, ref previous);
                if (!CanWalkDirection(from, to, sample.Ground, sample.Point, previous)) return false;
            }
            history = SurfaceHistory(previous); return true;
        }
        private IEnumerable<WalkEdge> WithPortals(WalkCell cell, IEnumerable<WalkEdge> walking)
        {
            foreach (var edge in walking) yield return edge;
            Vector3 from = Point(cell);
            foreach (PortalLink link in portals.Values)
            {
                int history;
                if (!InPortalArc(from, link) || !PortalApproachAligned(from, link) || !PortalConnectorClear(link, cell, true, out history)) continue;
                // Teleport displacement adds no walking distance. Entry and exit
                // connectors retain their full distances and fresh physics checks.
                yield return new WalkEdge(new WalkCell(
                    Mathf.RoundToInt(link.Exit.x / Spacing), Mathf.RoundToInt(link.Exit.y / HeightBand),
                    Mathf.RoundToInt(link.Exit.z / Spacing), 0, link.Id), Vector3.Distance(from, link.Entry));
            }
        }
        private IEnumerable<WalkEdge> PortalDepartures(PortalLink link)
        {
            if (!link.Valid || !link.Connected) yield break;
            int x = Mathf.RoundToInt(link.Exit.x / Spacing), y = Mathf.RoundToInt(link.Exit.y / HeightBand), z = Mathf.RoundToInt(link.Exit.z / Spacing);
            for (int dx = -3; dx <= 3; dx++) for (int dz = -3; dz <= 3; dz++)
            {
                var key = new WalkCell(x + dx, y, z + dz); Probe probe = Sample(key);
                if (!probe.Valid || Vector3.Distance(probe.Point, link.Exit) > 1.6f ||
                    (probe.Point - Position).sqrMagnitude > (Range - 2) * (Range - 2) ||
                    (!PortalOutward(link.ExitTrigger, link.Exit, probe.Point) && !Segment(link.Exit, probe.Point))) continue;
                int history;
                if (PortalConnectorClear(link, key, false, out history))
                {
                    var resolved = Resolved(key, probe); resolved.SurfaceHistory = history;
                    yield return new WalkEdge(resolved, Vector3.Distance(link.Exit, probe.Point));
                }
            }
        }
        private bool CanExitPortal(Vector3 from, Vector3 to)
        {
            if (exitPortal == null || !exitPortal.enabled) return false;
            Vector3 centre = exitPortal.bounds.center; centre.y = from.y;
            if (Vector3.Distance(from, centre) > 2f) return false;
            return PortalOutward(exitPortal, from, to);
        }
        private static bool PortalOutward(Collider trigger, Vector3 from, Vector3 to)
        {
            if (trigger == null) return true;
            Vector3 away = from - trigger.bounds.center; away.y = 0;
            // Endpoint radius alone also accepts a chord through the trigger
            // to the opposite side. Require the whole segment to move outward.
            return Vector3.Dot(to - from, away) >= -.0001f;
        }
        public bool PortalDeparture(Vector3 from, Vector3 to, PortalLink link, ref int history)
        { return PortalSegment(from, to, PortalOutward(link.ExitTrigger, from, to) ? link.ExitTrigger : null, ref history); }
        private bool StartSegment(Vector3 from, Vector3 to, Action<int> history)
        {
            Collider saved = permittedPortalTrigger;
            if (CanExitPortal(from, to)) permittedPortalTrigger = exitPortal;
            try { return Segment(from, to, ContactRadius, true, null, history); }
            finally { permittedPortalTrigger = saved; }
        }
    }
}
