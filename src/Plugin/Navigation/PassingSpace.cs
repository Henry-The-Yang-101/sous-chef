using UnityEngine;

namespace SousChef.Plugin.Navigation
{
    internal sealed partial class NavigationActions
    {
        private PlayerControls blockedBy;
        private float blockedSince;
        private Vector3 blockedHeading;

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
            Vector3 offset = origin - waiting.physics.Position;
            offset.y = path.y = 0;
            if (path.sqrMagnitude < .01f || offset.sqrMagnitude < .01f) return false;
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
