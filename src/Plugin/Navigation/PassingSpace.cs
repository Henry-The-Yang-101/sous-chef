using UnityEngine;

namespace SousChef.Plugin.Navigation
{
    internal sealed partial class NavigationActions
    {
        private PlayerControls blockedBy;
        private float blockedSince;
        private Vector3 blockedHeading, blockedOrigin;
        internal bool CoordinatePortals { get; set; }
        internal bool WaitingAtPortal { get { return activePortal != null && yieldingPlayer; } }

        internal bool WaitingFor(PlayerControls player)
        {
            return player != null && player == blockedBy && yieldingPlayer && Time.realtimeSinceStartup - blockedSince >= .45f;
        }

        private void ObserveBlocker(PlayerControls player, Vector3 heading)
        {
            if (player != blockedBy)
            {
                blockedBy = player;
                blockedSince = Time.realtimeSinceStartup;
            }
            blockedHeading = heading.normalized;
            blockedOrigin = physics.Position;
        }

        // The native sender can start before a player at the far end has
        // left the receiver. An opposing chef at the staging point then pushes
        // the arriving chef straight back into the trigger. Treat the short
        // walk out of the receiver as part of the occupied transport lane.
        internal bool YieldAtPortal(PortalLink portal, int milliseconds)
        {
            if (!CoordinatePortals || localTeammates == null || portal.ExitTrigger == null) return false;
            var direction = portal.Exit - portal.ExitTrigger.bounds.center;
            direction.y = 0;
            if (direction.sqrMagnitude < .001f) return false;
            direction = direction.normalized;
            foreach (var other in localTeammates)
            {
                if (other == null || !other.isActiveAndEnabled || other.m_bRespawning) continue;
                var shape = other.GetComponent<CapsuleCollider>();
                if (shape == null || !shape.enabled || shape.isTrigger) continue;
                var bounds = shape.bounds;
                if (portal.Exit.y >= bounds.max.y || portal.Exit.y + physics.BodyBounds.size.y <= bounds.min.y) continue;
                float width = physics.BodyRadius + Mathf.Max(bounds.extents.x, bounds.extents.z) + PassingMargin;
                var offset = bounds.center - portal.Exit;
                offset.y = 0;
                var nearest = direction * Mathf.Clamp(Vector3.Dot(offset, direction), 0, width);
                if ((offset - nearest).sqrMagnitude >= width * width) continue;
                ObserveBlocker(other, direction);
                blockedOrigin = portal.Exit;
                return SendYield(portal.Exit, Vector3.zero, milliseconds, "waiting_for_portal_exit");
            }
            ResetPlayerYield();
            return false;
        }

        // A throw can be out of range even from the sender's best stance.
        // Move a free receiver towards the sender on its own reachable floor.
        // Only offer a material improvement with a safe stationary endpoint.
        // The throw planner independently checks the actual flight and landing.
        internal bool ReceivingPosition(PlayerControls receiver, Vector3 sender, out Vector3 point)
        {
            point = Vector3.zero;
            if (receiver == null || receiver.GroundCollider == null) return false;
            PrepareStances(receiver);
            if (search == null || physics.NeedsGroundSettling()) return false;
            float initial = Vector3.Distance(physics.Position, sender);
            float best = initial - WalkPhysics.Spacing * 2;
            bool found = false;
            foreach (var cell in search.Settled)
            {
                if (cell.Portal != 0) continue;
                Vector3 candidate = physics.Point(cell);
                float distance = Vector3.Distance(candidate, sender);
                float cost = search.Distances[cell];
                // Avoid chasing the other cook on a connected floor. Leave
                // enough room for two bodies and the arriving portion.
                if (distance < (physics.BodyRadius + PassingMargin) * 4 || cost > initial) continue;
                float score = distance + cost * .15f;
                Vector3 stance;
                if (score >= best || !TryStance(candidate, out stance) || Vector3.Distance(candidate, stance) > .04f) continue;
                point = stance; best = score; found = true;
            }
            return found;
        }

        // Only the coordinated peer may volunteer to move. Search a short
        // supported segment away from the blocked path; the normal navigator
        // separately certifies every step, including other chefs and drift.
        internal bool PassingSpace(PlayerControls actor, NavigationActions waiting, out Vector3 point)
        {
            point = Vector3.zero;
            if (actor == null || waiting.chef == null || !waiting.WaitingFor(actor) ||
                physics.Refresh(actor) != null || actor.GroundCollider == null) return false;
            Vector3 origin = physics.Position;
            Vector3 path = waiting.blockedHeading;
            Vector3 offset = origin - waiting.blockedOrigin;
            offset.y = path.y = 0;
            if (path.sqrMagnitude < .01f) return false;
            Vector3 normal = new Vector3(-path.z, 0, path.x);
            if (Vector3.Dot(normal, offset) < 0) normal = -normal;
            float width = physics.BodyRadius + waiting.physics.BodyRadius + PassingMargin + ReleaseMargin;
            foreach (float away in new[] { 0f, .5f, 1f, -.5f })
                for (int side = 1; side >= -1; side -= 2)
                {
                    var shift = (normal * side + path * away) * (width + .25f);
                    if (Vector3.Dot(offset, shift) < -.01f || Mathf.Abs(Vector3.Dot(offset + shift, normal)) < width) continue;
                    Vector3 stance;
                    if (!TryStance(origin + shift, out stance) || Mathf.Abs(stance.y - origin.y) > .2f ||
                        !physics.Segment(origin, stance)) continue;
                    point = stance;
                    return true;
                }
            return false;
        }
    }
}
