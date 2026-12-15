using UnityEngine;

namespace CityTraffic
{
    /// <summary>
    /// Rule-based driver: pure-pursuit steering, speed limit, slowing for turns, stopping for
    /// red/yellow lights and for cars or obstacles ahead.
    /// Used by NPC traffic, and by the car agents' Heuristic() so you can test the scene or
    /// record demonstrations before any model is trained.
    /// </summary>
    public static class Autopilot
    {
        public const float TurnSpeedMs = 6f;
        public const float StopGap = 6.5f;   // bumper-to-bumper gap kept behind cars/obstacles (centre to hit point)

        public static void Drive(CarController car, RouteFollower route, float scanRange, out float steer, out float throttle) =>
            Drive(car, route, scanRange, out steer, out throttle, out _);

        /// <summary>Same as above, also returning the target speed (m/s) the rules chose.</summary>
        public static void Drive(CarController car, RouteFollower route, float scanRange, out float steer, out float throttle, out float desired)
        {
            desired = 0f;
            steer = 0f;
            throttle = 0f;
            Transform t = car.transform;
            Vector3 pos = t.position;

            if (!route.HasRoute)
            {
                throttle = car.ForwardSpeed > 0.3f ? -1f : 0f;
                return;
            }

            steer = Steer(car, route, out Vector3 target, out float alpha);
            bool sharpTurn = Mathf.Abs(alpha) > 60f * Mathf.Deg2Rad;
            bool uTurning = route.Current.kind == WaypointKind.Turn && sharpTurn;

            // --- Desired speed ---
            desired = car.EffectiveMaxSpeedMs * 0.95f;
            if (!car.speedLimiterEnabled) desired = Mathf.Min(desired, car.SpeedLimitMs * 0.95f);
            desired = Mathf.Min(desired, CornerSpeedCap(car, route, alpha));

            if (route.Current.kind == WaypointKind.Destination)
            {
                float dd = Vector3.Distance(pos, route.Current.position);
                desired = Mathf.Min(desired, Mathf.Max(3f, SpeedToStopIn(dd, 3f)));
            }

            // Traffic lights
            if (TryGetLightAhead(route, pos, out float stopDist, out LightState light) && light != LightState.Green)
            {
                float brakingNeeded = car.ForwardSpeed * car.ForwardSpeed / (2f * car.brakeMs2 * 0.7f);
                bool mustStop = light == LightState.Red || brakingNeeded < stopDist - 1f;
                if (mustStop) desired = Mathf.Min(desired, SpeedToStopIn(stopDist - 3f, car.brakeMs2 * 0.45f));
            }

            // Cars / obstacles ahead
            Vector3 scanDir = (target - pos); scanDir.y = 0f;
            if (ScanAhead(car, scanDir, scanRange, out float hitDist, out Collider hit))
            {
                // While swinging round in a U-turn, the road block we are turning away from is not in our path.
                bool ignore = uTurning && hit.CompareTag(CityTags.Obstacle);
                if (!ignore) desired = Mathf.Min(desired, SpeedToStopIn(hitDist - StopGap, car.brakeMs2 * 0.5f));
            }

            throttle = SpeedControl(car, desired);
        }

        /// <summary>Longitudinal P-controller: throttle / brake to reach <paramref name="desired"/> m/s, never reversing.</summary>
        public static float SpeedControl(CarController car, float desired)
        {
            float err = desired - car.ForwardSpeed;
            float throttle = Mathf.Clamp(err * 0.5f, -1f, 1f);
            if (desired < 0.3f && car.ForwardSpeed < 0.4f) throttle = 0f; // hold still, don't reverse
            return throttle;
        }

        /// <summary>
        /// Lateral control: pure pursuit on a look-ahead point of the route. Returns the steering input (-1..1),
        /// the look-ahead target and the angle to it (radians, + = right).
        /// </summary>
        public static float Steer(CarController car, RouteFollower route, out Vector3 target, out float alpha)
        {
            Transform t = car.transform;
            float lookAhead = Mathf.Clamp(Mathf.Abs(car.ForwardSpeed) * 0.9f, 4.5f, 14f);
            target = route.GetLookAheadPoint(t.position, lookAhead);
            Vector3 local = t.InverseTransformPoint(target);
            alpha = Mathf.Atan2(local.x, local.z);
            float ld = Mathf.Max(new Vector2(local.x, local.z).magnitude, 0.1f);
            float wheelAngle = Mathf.Atan2(2f * car.wheelBase * Mathf.Sin(alpha), ld) * Mathf.Rad2Deg;
            float steer = Mathf.Clamp(wheelAngle / Mathf.Max(car.CurrentMaxSteerAngle, 1f), -1f, 1f);
            // Target behind us (e.g. during a U-turn): full lock towards it (left if dead behind).
            if (local.z < 0f) steer = local.x > 0.5f ? 1f : -1f;
            return steer;
        }

        /// <summary>
        /// Cornering limit of the path follower (m/s): slow for the next turn and crawl through sharp ones.
        /// A physical limit of the steering layer, not a driving decision.
        /// </summary>
        public static float CornerSpeedCap(CarController car, RouteFollower route, float alpha)
        {
            float cap = float.MaxValue;
            if (Mathf.Abs(alpha) > 60f * Mathf.Deg2Rad) cap = 3f;
            float turnDist = route.DistanceToNextTurn(car.transform.position);
            if (turnDist < 30f)
                cap = Mathf.Min(cap, Mathf.Max(TurnSpeedMs, SpeedToStopIn(turnDist, 3f) + TurnSpeedMs * 0.5f));
            return cap;
        }

        public static bool TryGetLightAhead(RouteFollower route, Vector3 pos, out float distance, out LightState state)
        {
            state = LightState.Green;
            if (!route.TryGetStopLineAhead(pos, out distance, out Waypoint stop)) return false;
            var node = route.network.Intersections[stop.nodeId];
            if (node.trafficLight == null) return false;
            var edge = route.network.GetEdge(stop.edgeId);
            state = node.trafficLight.GetStateForDirection(edge.direction);
            return true;
        }

        /// <summary>Sphere-cast ahead for cars and obstacles (ignores buildings, kerbs and the car itself).</summary>
        public static bool ScanAhead(CarController car, Vector3 direction, float range, out float distance, out Collider hitCollider)
        {
            distance = range;
            hitCollider = null;
            if (direction.sqrMagnitude < 0.01f) direction = car.transform.forward;
            direction.Normalize();

            Vector3 origin = car.transform.position + Vector3.up * 0.9f;
            var hits = Physics.SphereCastAll(origin, 1.1f, direction, range, ~0, QueryTriggerInteraction.Ignore);
            bool found = false;
            foreach (var h in hits)
            {
                if (h.collider.attachedRigidbody != null && h.collider.attachedRigidbody.gameObject == car.gameObject) continue;
                if (h.distance <= 0f) continue; // overlapping at start: handled by collision logic
                if (!h.collider.CompareTag(CityTags.Car) && !h.collider.CompareTag(CityTags.Obstacle)) continue;
                if (h.distance < distance)
                {
                    distance = h.distance;
                    hitCollider = h.collider;
                    found = true;
                }
            }
            return found;
        }

        public static float SpeedToStopIn(float distance, float decel) =>
            distance <= 0f ? 0f : Mathf.Sqrt(2f * decel * distance);
    }

    public static class CityTags
    {
        public const string Car = "Car";
        public const string Obstacle = "Obstacle";
        public const string Building = "Building";
        /// <summary>Trees, traffic-light poles and sign poles beside the road.</summary>
        public const string Prop = "Prop";
    }
}
