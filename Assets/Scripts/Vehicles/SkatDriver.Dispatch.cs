using Unity.Profiling;
using UnityEngine;

namespace Legacy.Vehicles
{
    public sealed partial class SkatDriver
    {
        static readonly ProfilerMarker DispatchMarker = new("Skat.Driver.Dispatch");

        // A failed escape belongs to this vehicle, not the infantryman who
        // happened to drive it. The player can still take the wheel.
        internal bool RouteBlocked { get; private set; }

        enum Dispatch { Idle, Preferred, Any, Ready }
        Dispatch dispatch;
        int dispatchRevision;
        Vector3 dispatchOrigin;
        Vector3[] checkedZones;
        bool failedMotion, trafficAtFailure, armedAtProbe;
        float nextProbe;

        void ResetDispatch()
        {
            dispatch = Dispatch.Idle;
            RouteBlocked = failedMotion = trafficAtFailure = false;
            nextProbe = 0;
            route.Reset();
        }

        void RememberConditions(SurfaceNavigator nav)
        {
            dispatchOrigin = transform.position;
            dispatchRevision = nav.Revision;
            armedAtProbe = craft.Body.CanOperate;
            var zones = orders.RecoveryZones;
            if (checkedZones == null || checkedZones.Length != zones.Length)
                checkedZones = new Vector3[zones.Length];
            System.Array.Copy(zones, checkedZones, zones.Length);
        }

        bool NewDeparture()
        {
            if (Distance(transform.position, dispatchOrigin) > 1f ||
                Mathf.Abs(transform.position.y - dispatchOrigin.y) > .8f ||
                craft.Body.CanOperate != armedAtProbe) return true;
            var zones = orders.RecoveryZones;
            if (checkedZones == null || zones.Length != checkedZones.Length) return true;
            for (int i = 0; i < zones.Length; i++)
                if (zones[i] != checkedZones[i]) return true;
            return false;
        }

        bool TrafficInWay() => PivotBlocked(transform.position) ||
            TrafficAhead(transform.position, transform.forward, 6.5f, out _);

        void BlockAndLeave()
        {
            if (!RouteBlocked)
            {
                RememberConditions(Pathfinder.Single.Navigator);
                RouteBlocked = true;
                // A path existed but the hull could not follow it. A change
                // elsewhere in the battle cannot clear this obstruction.
                failedMotion = crossing != Crossing.None || route.Count > 1 || blockedAt != 0;
                trafficAtFailure = failedMotion && TrafficInWay();
                nextProbe = Time.time + 2f;
                dispatch = Dispatch.Idle;
                meeting?.End();
            }
            Leave();
        }

        bool CanRecheck(SurfaceNavigator nav)
        {
            if (!RouteBlocked || NewDeparture()) return true;
            if (Time.time < nextProbe) return false;
            nextProbe = Time.time + (failedMotion ? 1f : 4f);
            if (trafficAtFailure && !TrafficInWay()) return true;
            if (nav.Revision == dispatchRevision) return false;
            // Failed path searches can be repaired by edits farther along the
            // route. Re-test them off-seat, never by repeatedly recruiting.
            if (!failedMotion) return true;
            var margin = new Vector3(12f, 0, 12f);
            bool changed = nav.Changed(dispatchOrigin - margin, dispatchOrigin + margin, dispatchRevision);
            dispatchRevision = nav.Revision;
            return changed;
        }

        void CancelDispatch()
        {
            if (dispatch == Dispatch.Idle) return;
            dispatch = Dispatch.Idle;
            route.Reset();
            orders.Reset();
        }

        // Use the normal budgeted planner before reserving any infantryman.
        // Carry the verified route through boarding and recheck edits on the way.
        bool CanDispatch(SurfaceNavigator nav)
        {
            if (craft.Occupied || !craft.Body.CanDrive || !craft.Driver.AvailableToBot || craft.Motor.Speed > .5f)
            {
                CancelDispatch();
                return false;
            }
            using var sample = DispatchMarker.Auto();
            if (dispatch != Dispatch.Idle && NewDeparture()) CancelDispatch();
            if (dispatch == Dispatch.Ready)
            {
                if (route.Valid(nav, 1)) return true;
                CancelDispatch();
            }
            if (dispatch == Dispatch.Idle)
            {
                if (!CanRecheck(nav)) return false;
                RememberConditions(nav);
                route.ClearSmall = armedAtProbe;
                route.StartForward = transform.forward;
                orders.Reset();
                if (orders.Choose(false, false) && orders.Current != SkatOrder.Regroup)
                {
                    dispatch = Dispatch.Preferred;
                    Destination = orders.Goal;
                    route.Begin(nav, dispatchOrigin, Destination, Vector3.zero);
                }
                else
                {
                    dispatch = Dispatch.Any;
                    route.BeginDispatch(nav, dispatchOrigin, orders);
                }
            }
            route.Advance(nav);
            if (route.Searching) return false;
            if (route.Count < 2)
            {
                if (dispatch == Dispatch.Preferred)
                {
                    orders.Reject();
                    dispatch = Dispatch.Any;
                    route.BeginDispatch(nav, dispatchOrigin, orders);
                    return false;
                }
                RouteBlocked = true;
                failedMotion = trafficAtFailure = false;
                nextProbe = Time.time + 4f;
                CancelDispatch();
                return false;
            }
            if (dispatch == Dispatch.Any)
            {
                Destination = route[route.Count - 1];
                orders.AcceptRecovery(route.ReachedZone, Destination);
            }
            dispatch = Dispatch.Ready;
            RouteBlocked = failedMotion = trafficAtFailure = false;
            return true;
        }

        void Launch(SurfaceNavigator nav)
        {
            if (dispatch != Dispatch.Ready) return;
            dispatch = Dispatch.Idle;
            if (NewDeparture() || route.Count < 2 || !route.Valid(nav, 1))
            {
                route.Reset();
                orders.Reset();
                return;
            }
            next = route.IsPassage(1) ? 0 : 1;
            PlanCount++;
            orderAt = Time.time;
            launchUntil = Time.time + 3f;
        }
    }
}
