using System.Collections.Generic;
using SousChef.Core;
using UnityEngine;

namespace SousChef.Plugin.Navigation
{
    internal sealed partial class NavigationActions
    {
        private readonly Dictionary<int, PortalLink> portalSteps = new Dictionary<int, PortalLink>();
        private PortalLink activePortal;
        private float portalStarted, portalReplanUntil;
        private bool waitingPortalRoute;
        private bool sawTeleport, sawReceive;
        private Vector3 expectedPortalExit;
        private int teleportsCompleted;
        private int portalBrakeFrames;
        private string portalPhase;
        public bool NativeTeleportInProgress(PlayerControls player)
        { return player == chef && activePortal != null && Action.State == "navigating" && PortalLink.Travelling(player); }
        internal object DescribePortal()
        {
            return activePortal == null ? null : Json.Object("entranceId", activePortal.Source == null ? 0 : activePortal.Id,
                "phase", portalPhase, "receiverVelocity", Values.Vector(activePortal.ReceiverVelocity),
                "sendSeconds", activePortal.SendDuration, "remainingDwell", activePortal.RemainingDwell,
                "entry", Values.Vector(activePortal.Entry), "exit", Values.Vector(activePortal.Exit));
        }
        private bool RouteSegment(Vector3 from, int index)
        {
            PortalLink portal;
            return portalSteps.TryGetValue(index, out portal) ? physics.PortalApproach(from, portal) : physics.Segment(from, route[index]);
        }
        private void TickPortal(int commandMilliseconds)
        {
            if (Time.realtimeSinceStartup - portalStarted > activePortal.Timeout) { Stop("teleport_timeout"); return; }
            if (!activePortal.Connected) { Stop("teleport_unavailable"); return; }
            if (PortalLink.Travelling(chef))
            {
                if (!sawTeleport) Trace("teleport_started", activePortal.Exit, Vector3.zero);
                if (!sawReceive && activePortal.ServerReceiver.IsReceiving())
                {
                    if (!physics.PortalGeometry(activePortal)) { Stop("teleport_exit_unsafe"); return; }
                    expectedPortalExit = activePortal.Exit; sawReceive = true;
                }
                sawTeleport = true; portalPhase = "teleporting";
                move(Vector3.zero, commandMilliseconds); return;
            }
            if (sawTeleport)
            {
                // Native animations restore the collider and controls themselves.
                // Accept only the linked exit, then build a fresh walking tree.
                string error = physics.Refresh(chef);
                if ((error == "not_grounded" || (error == null && physics.Position.y - expectedPortalExit.y > .15f)) &&
                    sawReceive && (physics.PortalLandingClear(physics.Position, expectedPortalExit, activePortal.ExitTrigger) ||
                        (Vector3.Distance(physics.Position, expectedPortalExit) <= .6f && physics.NeedsGroundSettling())))
                { move(Vector3.zero, commandMilliseconds); return; }
                if (error != null) { Stop(error); return; }
                if (!sawReceive) expectedPortalExit = activePortal.Exit;
                if (Vector3.Distance(physics.Position, expectedPortalExit) > .6f)
                { Stop("teleport_exit_mismatch"); return; }
                physics.LeavePortal(activePortal); teleportsCompleted++;
                if (activePortal.HasMoved) portalReplanUntil = Time.realtimeSinceStartup + 15f;
                Trace("teleport_complete", activePortal.Exit, Vector3.zero);
                // Consume the entry and arrival together. If the fresh search
                // hits its budget, retention must validate the remaining walk,
                // not attempt to walk back across the completed teleport.
                waypoint = Mathf.Min(route.Count - 1, waypoint + 2);
                activePortal = null; lastPlan = -1; settlingSince = -1;
                ResetWalkingProgress();
                haveMotion = motionSampleValid = false; arrival.Reset(); facingSince = -1;
                move(Vector3.zero, commandMilliseconds); return;
            }
            string refreshError = physics.Refresh(chef);
            if (refreshError != null) { Stop(refreshError); return; }
            if (!physics.PortalGeometry(activePortal))
            {
                // A moving receiver may pass through a temporarily blocked
                // landing while we are still approaching the entrance. Hold
                // before native transport starts; the shared timeout bounds it.
                if (activePortal.HasMoved && activePortal.GeometryReason == "exit_clearance")
                {
                    portalPhase = "waiting_portal_geometry";
                    Trace(portalPhase, activePortal.Entry, Vector3.zero);
                    move(Vector3.zero, commandMilliseconds); return;
                }
                Stop("teleport_entry_blocked"); return;
            }
            if (CoordinatedWalking && activePortal.HasMoved && waypoint + 1 < route.Count)
            {
                // A safe landing can still be on a different island from the
                // route we selected. Reuse the route only if its exit connects.
                var plannedExit = route[waypoint + 1];
                if (Vector3.Distance(plannedExit, activePortal.Exit) > physics.BodyRadius &&
                    !physics.PortalSegment(activePortal.Exit, plannedExit, activePortal.ExitTrigger))
                {
                    Trace("portal_exit_changed", activePortal.Exit, Vector3.zero);
                    activePortal = null; lastPlan = -1;
                    move(Vector3.zero, commandMilliseconds); return;
                }
            }
            if (!physics.PortalEntry(physics.Position, activePortal))
            { Stop("teleport_entry_blocked"); return; }
            if (YieldAtPortal(activePortal, commandMilliseconds)) return;
            Vector3 position = physics.Position, direction = activePortal.Entry - position; direction.y = 0;
            float speed = physics.Speed(chef.GroundCollider), x, z;
            // Turning back into a recently used portal can itself arm the
            // trigger. Check the landing before turning or walking into it.
            if (CoordinatedWalking && speed > 0 &&
                !physics.ProjectedLandingClear(activePortal, direction.magnitude / speed + Time.deltaTime))
            {
                portalPhase = "waiting_portal_landing";
                Trace(portalPhase, activePortal.Entry, Vector3.zero);
                move(Vector3.zero, commandMilliseconds); return;
            }
            if (!activePortal.Ready(chef))
            {
                portalPhase = "waiting_portal";
                // Native recently-teleported suppression clears when the chef
                // faces back into the portal, as well as after leaving its trigger.
                PlayerControlsHelper.TurnTowardsDirection(chef.gameObject, activePortal.Entry - physics.Position,
                    chef.Movement.TurnSpeed, Time.deltaTime);
                Trace(portalPhase, activePortal.Entry, Vector3.zero);
                move(Vector3.zero, commandMilliseconds); return;
            }
            portalPhase = "entering_portal";
            // Neutralize the preceding lateral command before the narrow entry.
            // Native motion can integrate that command for another physics frame
            // even after this Update changes the logical input, especially at 20 FPS.
            if (portalBrakeFrames > 0)
            {
                portalBrakeFrames--; Trace("portal_braking", activePortal.Entry, Vector3.zero);
                move(Vector3.zero, commandMilliseconds); return;
            }
            if (direction.magnitude < .06f)
            { move(Vector3.zero, commandMilliseconds); return; }
            Vector3 drift = chef.WindReceiver == null ? Vector3.zero : chef.WindReceiver.GetVelocity();
            if (chef.SurfaceMovable != null) drift += chef.SurfaceMovable.GetVelocity();
            if (!WalkingSteering.Direction(direction.x, direction.z, drift.x, drift.z, speed, out x, out z))
            { Stop("flow_prevents_walking"); return; }
            Vector3 input = new Vector3(x, 0, z);
            Vector3 step = position + (input * speed + drift) * Mathf.Max(commandMilliseconds / 1000f, Time.deltaTime);
            if (!physics.PortalSegment(position, step, activePortal.Trigger)) { Stop("teleport_entry_blocked"); return; }
            Trace(portalPhase, activePortal.Entry, input);
            move(input, commandMilliseconds);
        }
    }
}
