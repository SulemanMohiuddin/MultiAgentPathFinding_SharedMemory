using UnityEngine;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Sensors;

namespace CityTraffic
{
    /// <summary>
    /// Child agent: drives a car along the route given by the CityMasterAgent.
    ///
    /// STOP / GO CONTROL. Steering is NOT learned: a geometric path follower (pure pursuit, Autopilot.Steer)
    /// keeps the car on the route and also caps the speed in sharp turns (its cornering limit).
    /// The learned policy controls only the car's speed: it picks a target speed between 0 (stop) and the
    /// speed limit, i.e. when to go, how fast, and when to slow down or stop for cars, road blocks and lights.
    /// A P-controller turns the target speed into throttle / brake.
    /// Also acts as a sensor for the master: reports blocked and congested roads.
    ///
    /// Action (continuous): [0] target speed, -1 = stop .. +1 = speed limit
    /// Vector observations: 19 (see CollectObservations) + ray perception sensor.
    /// </summary>
    [RequireComponent(typeof(CarController), typeof(RouteFollower))]
    public class CarAgent : Agent
    {
        public enum HeuristicMode { Autopilot, Keyboard }

        public const int ObservationSize = 19;
        public const int ActionSize = 1;

        [Header("References")]
        public CityMasterAgent master;
        public string carLabel = "Car";
        public Color carColor = Color.white;

        [Header("Heuristic (used when no model / Heuristic Only)")]
        public HeuristicMode heuristicMode = HeuristicMode.Autopilot;

        [Header("Stop / go control")]
        [Tooltip("Range of the 'what is directly ahead on my path' observation.")]
        public float aheadScanRange = 40f;

        [Header("Road reporting")]
        public float reportInterval = 0.5f;
        public float blockScanRange = 30f;
        [Tooltip("Seconds of crawling behind traffic before reporting the road as congested.")]
        public float congestionReportDelay = 4f;

        [Header("Rewards")]
        public float progressReward = 0.004f;
        [Tooltip("Small penalty per step while off the road (no reset).")]
        public float offRoadPenalty = 0.002f;
        [Tooltip("Small one-off penalty each time the car leaves the road.")]
        public float leaveRoadPenalty = 0.05f;
        public float speedingPenalty = 0.01f;
        public float timePenalty = 0.0005f;
        public float waypointReward = 0.05f;
        [Tooltip("Running a red light fails the run (car resets), so it can never pay off against arriving on time.")]
        public float redLightPenalty = 5f;
        [Tooltip("Hitting a car, barrier, building, tree or pole: the run fails and the car resets.")]
        public float collisionPenalty = 5f;
        public float maxStuckTime = 30f;
        [Tooltip("The trip fails and the car resets this many seconds after its deadline.")]
        public float lateFailTime = 30f;
        public float lateFailPenalty = 1f;

        [Header("Arrival time rewards")]
        [Tooltip("Reward for reaching the destination at all.")]
        public float destinationReward = 1f;
        [Tooltip("Extra reward for a fast arrival: full bonus at the free-flow time, falling to 0 at the deadline.")]
        public float onTimeBonus = 1f;
        [Tooltip("Deadline = free-flow trip time (incl. average light waits) x this factor.")]
        public float deadlineFactor = 1.5f;
        [Tooltip("One-off penalty when the deadline passes before the car arrives.")]
        public float missedDeadlinePenalty = 0.25f;
        [Tooltip("Extra penalty per step while the car is past its deadline.")]
        public float latePenalty = 0.001f;

        public CarController Car { get; private set; }
        /// <summary>The speed the policy asked for this step (after the cornering limit), m/s.</summary>
        public float TargetSpeedMs { get; private set; }
        public RouteFollower Route { get; private set; }
        public float TripStartTime { get; private set; }
        /// <summary>Free-flow time of the trip, extended when the master re-routes the car around a closure.</summary>
        public float TripExpectedTime { get; private set; }
        /// <summary>Free-flow time of the originally planned trip (used to score the master's planning).</summary>
        public float TripBaselineTime { get; private set; }
        public float TripElapsed => Time.time - TripStartTime;
        public float TripDeadline => TripExpectedTime * deadlineFactor;
        public bool HasTrip => Route != null && Route.HasRoute && TripExpectedTime > 0f;
        public bool IsLate => HasTrip && TripElapsed > TripDeadline;
        public int OnTimeArrivals { get; private set; }
        public int Arrivals { get; private set; }
        /// <summary>Failed runs: crashes, trips more than lateFailTime past the deadline, stuck.</summary>
        public int Failures { get; private set; }
        public string LastFailure { get; private set; } = "";
        public int Crashes { get; private set; }
        public string Status { get; private set; } = "";

        bool deadlineMissed;
        bool wasOnRoad = true;
        float stuckTimer;
        float reportTimer;
        float congestionTimer;
        int reportedCongestedEdge = -1;

        public override void Initialize()
        {
            Car = GetComponent<CarController>();
            Route = GetComponent<RouteFollower>();
            if (master == null) master = transform.root.GetComponentInChildren<CityMasterAgent>(); // own environment only
            if (Route.network == null) Route.network = master.network;
            Route.WaypointReached += OnWaypointReached;
            Route.DestinationReached += OnDestinationReached;
            master.RegisterCar(this);
        }

        public override void OnEpisodeBegin()
        {
            stuckTimer = congestionTimer = 0f;
            wasOnRoad = true;
            reportedCongestedEdge = -1;
            master.RespawnCar(this);
        }

        public void PlaceAt(Vector3 position, Quaternion rotation, int edgeId)
        {
            Car.ResetCar(position, rotation);
            Route.ClearRoute(edgeId);
            TripExpectedTime = 0f;
        }

        /// <summary>Called by the master when it gives the car a new destination.</summary>
        public void StartTrip(float freeFlowTime)
        {
            TripStartTime = Time.time;
            TripExpectedTime = TripBaselineTime = Mathf.Max(freeFlowTime, 1f);
            deadlineMissed = false;
        }

        /// <summary>
        /// Called by the master when it re-routes the car (e.g. around a closure). A detour is not the car's
        /// fault, so the deadline moves out to cover the new route's free-flow time from here.
        /// </summary>
        public void ExtendTrip(float remainingFreeFlowTime)
        {
            if (TripExpectedTime <= 0f) { StartTrip(remainingFreeFlowTime); return; }
            float needed = TripElapsed + remainingFreeFlowTime;
            if (needed > TripExpectedTime) TripExpectedTime = needed;
        }

        // ------------------------------------------------------------------ Observations
        public override void CollectObservations(VectorSensor sensor)
        {
            Vector3 pos = transform.position;
            float maxSpeed = Car.MaxSpeedMs;
            float limit = Car.CurrentSpeedLimitKmh;

            sensor.AddObservation(Route.HasRoute ? 1f : 0f);                                   // 1
            sensor.AddObservation(Car.ForwardSpeed / maxSpeed);                                // 2
            sensor.AddObservation(limit / Car.maxSpeedKmh);                                    // 3
            sensor.AddObservation(Mathf.Clamp((Car.SpeedKmh - limit) / 20f, -1f, 1f));         // 4

            // Upcoming turn: how fast the path follower will allow us to go, and how far away the turn is.
            if (Route.HasRoute)
            {
                Autopilot.Steer(Car, Route, out _, out float alpha);
                float cap = Autopilot.CornerSpeedCap(Car, Route, alpha);
                sensor.AddObservation(Mathf.Clamp01(cap / maxSpeed));                          // 5
                sensor.AddObservation(Mathf.Clamp01(Route.DistanceToNextTurn(pos) / 60f));     // 6
            }
            else
            {
                sensor.AddObservation(0f);
                sensor.AddObservation(1f);
            }

            bool hasLight = Autopilot.TryGetLightAhead(Route, pos, out float stopDist, out LightState light);
            sensor.AddObservation(hasLight ? Mathf.Clamp01(stopDist / 60f) : 1f);              // 7
            sensor.AddObservation(hasLight && light == LightState.Red ? 1f : 0f);              // 8
            sensor.AddObservation(hasLight && light == LightState.Yellow ? 1f : 0f);           // 9
            sensor.AddObservation(!hasLight || light == LightState.Green ? 1f : 0f);           // 10

            // What is directly ahead on the path (car or road block), how far, and how fast we close in on it.
            bool ahead = false, aheadIsBlock = false;
            float aheadDist = aheadScanRange, closing = 0f;
            if (Route.HasRoute)
            {
                Vector3 dir = Route.GetLookAheadPoint(pos, 10f) - pos;
                if (Autopilot.ScanAhead(Car, dir, aheadScanRange, out aheadDist, out Collider hit))
                {
                    ahead = true;
                    aheadIsBlock = hit.CompareTag(CityTags.Obstacle);
                    Vector3 otherVel = hit.attachedRigidbody != null ? hit.attachedRigidbody.velocity : Vector3.zero;
                    dir.y = 0f;
                    closing = Vector3.Dot(GetComponent<Rigidbody>().velocity - otherVel, dir.normalized);
                }
            }
            sensor.AddObservation(ahead ? 1f : 0f);                                            // 11
            sensor.AddObservation(Mathf.Clamp01(aheadDist / aheadScanRange));                  // 12
            sensor.AddObservation(aheadIsBlock ? 1f : 0f);                                     // 13
            sensor.AddObservation(Mathf.Clamp(closing / maxSpeed, -1f, 1f));                   // 14

            var cond = master.GetCondition(Route.CurrentEdge);
            sensor.AddObservation(cond == RoadCondition.Blocked ? 1f : 0f);                    // 15
            sensor.AddObservation(cond == RoadCondition.Congested ? 1f : 0f);                  // 16
            sensor.AddObservation(Route.HasRoute && Route.Current.kind == WaypointKind.Turn ? 1f : 0f); // 17 inside a turn

            // Time budget: 1 at the start of a trip, 0 at the deadline, negative when late.
            sensor.AddObservation(HasTrip ? Mathf.Clamp((TripDeadline - TripElapsed) / TripDeadline, -1f, 1f) : 1f); // 18
            sensor.AddObservation(IsLate ? 1f : 0f);                                           // 19
        }

        // ------------------------------------------------------------------ Actions & rewards
        public override void OnActionReceived(ActionBuffers actions)
        {
            float action = Mathf.Clamp(actions.ContinuousActions[0], -1f, 1f);

            if (!Route.HasRoute)
            {
                Car.SetInputs(0f, Car.ForwardSpeed > 0.3f ? -1f : 0f);
                return;
            }

            // Steering and the cornering limit come from the path follower; the policy only chooses go / stop.
            float steer = Autopilot.Steer(Car, Route, out _, out float alpha);
            float cap = Autopilot.CornerSpeedCap(Car, Route, alpha);
            TargetSpeedMs = Mathf.Min((action + 1f) * 0.5f * Car.SpeedLimitMs, cap);
            Car.SetInputs(steer, Autopilot.SpeedControl(Car, TargetSpeedMs));

            Vector3 pos = transform.position;
            float limitMs = Mathf.Max(Car.SpeedLimitMs, 1f);

            // Progress along the route, relative to the speed limit.
            float pathSpeed = Vector3.Dot(GetComponent<Rigidbody>().velocity, Route.PathDirection);
            AddReward(progressReward * Mathf.Clamp(pathSpeed / limitMs, -1f, 1f));

            // Speeding (only possible if the limiter is off or has tolerance).
            if (Car.IsOverSpeedLimit)
                AddReward(-speedingPenalty * Mathf.Clamp01((Car.SpeedKmh - Car.CurrentSpeedLimitKmh) / Car.CurrentSpeedLimitKmh));

            if (!Car.OnRoad) AddReward(-offRoadPenalty);
            AddReward(-timePenalty);
            if (IsLate) AddReward(-latePenalty);
        }

        void FixedUpdate()
        {
            if (Car == null) return;
            float dt = Time.fixedDeltaTime;
            Vector3 pos = transform.position;
            Route.Tick(pos);

            // Off-road: minor penalty only (the per-step part is in OnActionReceived)
            if (wasOnRoad && !Car.OnRoad) AddReward(-leaveRoadPenalty);
            wasOnRoad = Car.OnRoad;

            // Stuck (not caused by a red light or a known blocked/congested road)
            bool atLight = Autopilot.TryGetLightAhead(Route, pos, out float ld, out LightState ls) && ls != LightState.Green && ld < 30f;
            bool knownTraffic = master.GetCondition(Route.CurrentEdge) != RoadCondition.Clear;
            if (Car.SpeedKmh < 2f && !atLight && !knownTraffic) stuckTimer += dt; else stuckTimer = 0f;
            if (stuckTimer > maxStuckTime)
            {
                master.NotifyStuck(this);
                Fail("stuck", -0.5f);
                return;
            }

            // Deadline
            if (!deadlineMissed && IsLate)
            {
                deadlineMissed = true;
                AddReward(-missedDeadlinePenalty);
                Status = "late";
                master.NotifyDeadlineMissed(this);
            }
            if (HasTrip && TripElapsed > TripDeadline + lateFailTime)
            {
                master.NotifyTripFailed(this);
                Fail($"{lateFailTime:0}s past deadline", -lateFailPenalty);
                return;
            }

            reportTimer -= dt;
            if (reportTimer <= 0f)
            {
                reportTimer = reportInterval;
                ScanAndReport(atLight);
            }
        }

        /// <summary>Look ahead along the route and tell the master about blocked or congested roads.</summary>
        void ScanAndReport(bool waitingAtLight)
        {
            if (!Route.HasRoute) return;
            Vector3 pos = transform.position;
            Vector3 dir = Route.GetLookAheadPoint(pos, 10f) - pos;

            bool sawSomething = Autopilot.ScanAhead(Car, dir, blockScanRange, out float dist, out Collider hit);

            // 1) Road block ahead -> report blocked
            if (sawSomething && hit.CompareTag(CityTags.Obstacle))
            {
                var obstacle = hit.GetComponentInParent<RoadObstacle>();
                if (obstacle != null && obstacle.segment != null)
                {
                    // Single-lane closure: report exactly that lane. Full closure: our lane + the opposite one.
                    int edge = !obstacle.fullClosure && obstacle.blockedEdge >= 0
                        ? obstacle.blockedEdge
                        : Route.network.EdgeOfSegmentInDirection(obstacle.segment, Route.PathDirection);
                    master.ReportRoadCondition(this, edge, RoadCondition.Blocked, obstacle.fullClosure, obstacle.transform.position);
                    Status = $"sees {(obstacle.fullClosure ? "road" : "lane")} block on {obstacle.segment.roadName}";
                    return;
                }
            }

            // 2) Crawling behind other cars (not a red light) -> report congestion
            int currentEdge = Route.CurrentEdge;
            bool crawlingBehindCar = sawSomething && hit.CompareTag(CityTags.Car) && dist < 15f && Car.SpeedKmh < 8f;
            if (crawlingBehindCar && !waitingAtLight) congestionTimer += reportInterval;
            else congestionTimer = 0f;

            if (congestionTimer >= congestionReportDelay && currentEdge >= 0 &&
                master.GetCondition(currentEdge) == RoadCondition.Clear)
            {
                master.ReportRoadCondition(this, currentEdge, RoadCondition.Congested, false);
                reportedCongestedEdge = currentEdge;
                Status = "in traffic";
            }

            // 3) The reported problem on this road is not there any more -> report it clear again
            if (!sawSomething && currentEdge >= 0 && master.GetCondition(currentEdge) != RoadCondition.Clear &&
                master.CanConfirmClear(currentEdge, pos, Car.SpeedKmh, blockScanRange))
            {
                bool wasBlock = master.GetCondition(currentEdge) == RoadCondition.Blocked;
                master.ReportRoadCondition(this, currentEdge, RoadCondition.Clear, wasBlock);
                if (reportedCongestedEdge == currentEdge) reportedCongestedEdge = -1;
                Status = "road clear";
            }
        }

        void OnWaypointReached(Waypoint wp)
        {
            if (wp.kind == WaypointKind.StopLine && !Route.IsExemptStopLine(wp))
            {
                var node = Route.network.Intersections[wp.nodeId];
                var edge = Route.network.GetEdge(wp.edgeId);
                if (node.trafficLight != null &&
                    node.trafficLight.GetStateForDirection(edge.direction) == LightState.Red)
                {
                    master.NotifyRedLight(this);
                    Fail("ran a red light", -redLightPenalty);
                    return;
                }
            }
            if (wp.kind != WaypointKind.Destination) AddReward(waypointReward);
        }

        void OnDestinationReached()
        {
            Arrivals++;
            float trip = TripElapsed;
            float ratio = trip / Mathf.Max(TripExpectedTime, 1f);
            // Full bonus when arriving in the free-flow time, linearly down to 0 at the deadline.
            float bonus = onTimeBonus * Mathf.Clamp01((deadlineFactor - ratio) / Mathf.Max(deadlineFactor - 1f, 0.01f));
            AddReward(destinationReward + bonus);
            if (!deadlineMissed) OnTimeArrivals++;
            Status = deadlineMissed ? $"arrived late ({trip:0}s)" : $"arrived on time ({trip:0}s, bonus +{bonus:0.00})";
            var stats = Academy.Instance.StatsRecorder;
            stats.Add("City/Trip success", 1f);
            stats.Add("City/On time", deadlineMissed ? 0f : 1f);
            stats.Add("City/Trip time ratio", ratio);
            master.NotifyArrival(this, trip);
        }

        void OnCollisionEnter(Collision collision)
        {
            var col = collision.collider;
            if (col.CompareTag(CityTags.Car) || col.CompareTag(CityTags.Obstacle) ||
                col.CompareTag(CityTags.Building) || col.CompareTag(CityTags.Prop))
            {
                Crashes++;
                string what = col.CompareTag(CityTags.Prop) ? col.name.ToLower().Contains("trunk") ? "tree" : "pole" : col.tag.ToLower();
                Status = $"crashed into {what}";
                master.NotifyCrash(this);
                Fail($"crashed into {what}", -collisionPenalty);
            }
        }

        /// <summary>The run failed: penalty, count it, record it for TensorBoard, reset the car (new episode).</summary>
        void Fail(string reason, float penalty)
        {
            Failures++;
            LastFailure = reason;
            Status = $"FAILED: {reason}";
            AddReward(penalty);
            var stats = Academy.Instance.StatsRecorder;
            stats.Add("City/Trip success", 0f);
            string key = reason.StartsWith("crashed") ? "City/Fail crash"
                       : reason.StartsWith("ran a red") ? "City/Fail red light"
                       : reason == "stuck" ? "City/Fail stuck" : "City/Fail late";
            stats.Add(key, 1f, StatAggregationMethod.Sum);
            EndEpisode();
        }

        // ------------------------------------------------------------------ Heuristic
        public override void Heuristic(in ActionBuffers actionsOut)
        {
            var a = actionsOut.ContinuousActions;
            if (heuristicMode == HeuristicMode.Keyboard)
            {
                a[0] = Input.GetAxisRaw("Vertical");   // up = speed limit, nothing = half, down = stop
                return;
            }
            // Rule-based driver's target speed, expressed as this policy's action.
            Autopilot.Drive(Car, Route, blockScanRange, out _, out _, out float desired);
            a[0] = Mathf.Clamp(desired / Mathf.Max(Car.SpeedLimitMs, 1f) * 2f - 1f, -1f, 1f);
        }
    }
}
