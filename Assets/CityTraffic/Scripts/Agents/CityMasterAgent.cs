using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Sensors;

namespace CityTraffic
{
    /// <summary>
    /// Central master agent ("traffic control centre").
    /// - Receives road reports (blocked / congested / clear) from the car agents.
    /// - Keeps a live map of road conditions; reports expire unless they are confirmed again.
    /// - Plans routes for the cars. For every route request it builds up to 3 candidate routes
    ///   (Dijkstra with the live conditions + alternative routes) and the policy picks one.
    /// - When a car reports a blocked or congested road, every other car whose route uses
    ///   that road is re-routed.
    ///
    /// Action (discrete, 1 branch of 3): which candidate route to give the car.
    /// Observations: 20 (6 per candidate + 2 global). Heuristic = cheapest estimated route,
    /// so the system already works before the master is trained.
    /// </summary>
    public class CityMasterAgent : Agent
    {
        public const int MaxCandidates = 3;
        public const int FeaturesPerCandidate = 6;
        public const int ObservationSize = MaxCandidates * FeaturesPerCandidate + 3;

        [Header("References")]
        public RoadNetwork network;
        public TrafficManager traffic;
        public List<CarAgent> cars = new List<CarAgent>();

        [Header("Road knowledge")]
        public float blockedReportLifetime = 90f;
        public float congestedReportLifetime = 30f;
        [Tooltip("Travel time multiplier for a congested road.")]
        public float congestionCostMultiplier = 4f;
        [Tooltip("Extra seconds per other car already routed over an edge (spreads cars over the city).")]
        public float sharedEdgeCost = 2f;
        [Tooltip("Average seconds lost at each traffic light (added to every edge's travel time).")]
        public float intersectionDelay = 5f;

        [Header("Planning")]
        public float minTripDistance = 80f;
        public int decisionsPerEpisode = 100;

        [Header("Debug")]
        public bool showGui = true;
        [Tooltip("Which copy of the city this master runs (set by the scene builder).")]
        public int environmentIndex;

        /// <summary>
        /// False during stage 1 of training (cars only): set <c>train_master: 0</c> under environment_parameters
        /// in the trainer config. When not connected to a trainer (demo / inference) the master always runs
        /// its own behaviour (trained model, or the heuristic).
        /// </summary>
        public static bool MasterLearns =>
            !(Academy.IsInitialized && Academy.Instance.IsCommunicatorOn) ||
            Academy.Instance.EnvironmentParameters.GetWithDefault("train_master", 1f) > 0.5f;
        public Rect guiRect = new Rect(10, 10, 430, 300);

        /// <summary>Fired for things worth showing on screen: (car, message, important).</summary>
        public event System.Action<CarAgent, string, bool> CarEvent;
        public bool logToConsole = true;

        class EdgeReport
        {
            public RoadCondition condition;
            public float time;
            public string reporter;
            public Vector3? position; // where the blockage is, if known
        }

        class RouteRequest
        {
            public CarAgent car;
            public bool newDestination;
            public string reason;
            public float notBefore;
        }

        class Candidate
        {
            public List<int> path;
            public float cost;
            public float freeFlowTime;
            public float length;
            public float congestedFraction;
            public float sharedFraction;
        }

        readonly Dictionary<int, EdgeReport> reports = new Dictionary<int, EdgeReport>();
        readonly List<RouteRequest> queue = new List<RouteRequest>();
        readonly List<string> log = new List<string>();
        RouteRequest pending;
        List<Candidate> pendingCandidates;
        int pendingStartIndex;
        int pendingPlanningEdge;
        bool pendingUTurn;
        int decisionCount;
        float sweepTimer;

        // ------------------------------------------------------------------ Registration
        public void RegisterCar(CarAgent car)
        {
            if (!cars.Contains(car)) cars.Add(car);
        }

        public override void Initialize()
        {
            if (network == null) network = transform.root.GetComponentInChildren<RoadNetwork>(); // own environment only
            if (traffic == null) traffic = transform.root.GetComponentInChildren<TrafficManager>();
            network.Build();
        }

        public override void OnEpisodeBegin()
        {
            // The city keeps running between master episodes; an episode is just a block of decisions.
            decisionCount = 0;
        }

        // ------------------------------------------------------------------ Road reports
        public RoadCondition GetCondition(int edgeId)
        {
            if (edgeId < 0 || !reports.TryGetValue(edgeId, out var r)) return RoadCondition.Clear;
            return IsExpired(r) ? RoadCondition.Clear : r.condition;
        }

        bool IsExpired(EdgeReport r)
        {
            float life = r.condition == RoadCondition.Blocked ? blockedReportLifetime : congestedReportLifetime;
            return Time.time - r.time > life;
        }

        /// <summary>Called by a car that sees a blocked / congested / clear road.</summary>
        public void ReportRoadCondition(CarAgent reporter, int edgeId, RoadCondition condition, bool bothDirections,
                                        Vector3? position = null)
        {
            if (edgeId < 0) return;
            bool changed = SetCondition(edgeId, condition, reporter.carLabel, position);
            int rev = network.GetEdge(edgeId).reverseId;
            if (bothDirections && rev >= 0) changed |= SetCondition(rev, condition, reporter.carLabel, position);
            if (!changed) return;

            var seg = network.GetEdge(edgeId).segment;
            string where = bothDirections
                ? seg.roadName
                : $"{seg.roadName} ({TrafficManager.DirectionName(network.GetEdge(edgeId).direction).ToLower()}bound lane)";
            Log($"{reporter.carLabel} reports {where} is {condition.ToString().ToUpper()}");

            if (condition == RoadCondition.Clear)
            {
                CarEvent?.Invoke(reporter, $"{reporter.carLabel}: {where} is clear again", false);
                return;
            }

            // Re-plan for every car whose remaining route uses the reported road (including the reporter).
            var others = new List<string>();
            foreach (var car in cars)
            {
                bool affected = car.Route.RouteContainsAhead(edgeId) ||
                                (bothDirections && rev >= 0 && car.Route.RouteContainsAhead(rev));
                if (affected)
                {
                    RequestRoute(car, false, $"{seg.roadName} {condition.ToString().ToLower()}");
                    if (car != reporter)
                    {
                        Log($"  -> re-routing {car.carLabel} around {seg.roadName}");
                        others.Add(car.carLabel);
                    }
                }
            }

            string action = others.Count > 0 ? $"Master re-routes {string.Join(", ", others)}" : "Master updates the city map";
            CarEvent?.Invoke(reporter, $"{reporter.carLabel} reports {where} {condition.ToString().ToUpper()}  ->  {action}", true);
        }

        /// <summary>
        /// True if a car at <paramref name="pos"/> on <paramref name="edgeId"/>, whose forward scan currently sees
        /// nothing, proves the report wrong. Congestion: the car is moving freely. Blockage: the reported
        /// blockage point is right in front of the car (within sensor range) and the car does not see it.
        /// </summary>
        public bool CanConfirmClear(int edgeId, Vector3 pos, float speedKmh, float sensorRange)
        {
            if (edgeId < 0 || !reports.TryGetValue(edgeId, out var r) || IsExpired(r)) return false;
            if (r.condition == RoadCondition.Blocked && r.position.HasValue)
            {
                float ahead = Vector3.Dot(r.position.Value - pos, network.GetEdge(edgeId).direction);
                return ahead > 0f && ahead < sensorRange * 0.8f;
            }
            return speedKmh > 20f;
        }

        bool SetCondition(int edgeId, RoadCondition condition, string reporter, Vector3? position)
        {
            RoadCondition before = GetCondition(edgeId);
            if (condition == RoadCondition.Clear)
            {
                reports.Remove(edgeId);
            }
            else
            {
                // A congestion report never downgrades a known block.
                if (before == RoadCondition.Blocked && condition == RoadCondition.Congested) return false;
                reports[edgeId] = new EdgeReport { condition = condition, time = Time.time, reporter = reporter, position = position };
            }
            UpdateSegmentVisual(network.GetEdge(edgeId).segment);
            return before != condition;
        }

        void UpdateSegmentVisual(RoadSegment seg)
        {
            var c = RoadCondition.Clear;
            foreach (int e in network.EdgesOfSegment(seg))
            {
                var ec = GetCondition(e);
                if (ec > c) c = ec;
            }
            seg.SetStatusVisual(c);
        }

        // ------------------------------------------------------------------ Car lifecycle
        public void RespawnCar(CarAgent car)
        {
            queue.RemoveAll(r => r.car == car);
            if (pending != null && pending.car == car) pending = null;

            if (traffic.TryGetSpawnPose(out Vector3 pos, out Quaternion rot, out int edge))
                car.PlaceAt(pos, rot, edge);
            RequestRoute(car, true, "spawn");
        }

        public void RequestRoute(CarAgent car, bool newDestination, string reason, float delay = 0f)
        {
            var existing = queue.Find(r => r.car == car);
            if (existing != null)
            {
                existing.newDestination |= newDestination;
                return;
            }
            queue.Add(new RouteRequest { car = car, newDestination = newDestination, reason = reason, notBefore = Time.time + delay });
        }

        [Header("Master rewards")]
        [Tooltip("Extra master reward when a car arrives before its deadline.")]
        public float onTimeArrivalBonus = 0.5f;
        [Tooltip("Master penalty when a car misses its deadline.")]
        public float missedDeadlinePenalty = 0.3f;

        public void NotifyArrival(CarAgent car, float tripTime)
        {
            // Scored against the ORIGINAL plan's free-flow time, so detours the master chooses still count against it:
            // +1 when the car arrives in the free-flow time, 0 at twice that, negative if slower.
            float baseline = Mathf.Max(car.TripBaselineTime, 1f);
            AddReward(Mathf.Clamp(2f - tripTime / baseline, -1f, 1f));
            bool onTime = tripTime <= car.TripDeadline;
            if (onTime) AddReward(onTimeArrivalBonus);
            Log($"{car.carLabel} arrived {(onTime ? "ON TIME" : "LATE")} in {tripTime:0}s (free-flow {baseline:0}s, deadline {car.TripDeadline:0}s)");
            CarEvent?.Invoke(car, $"{car.carLabel} arrived {(onTime ? "on time" : "late")} in {tripTime:0}s (deadline {car.TripDeadline:0}s)", false);
            RequestRoute(car, true, "arrived");
        }

        [Tooltip("Master penalty when a car's trip fails for being far too late.")]
        public float tripFailedPenalty = 0.5f;

        public void NotifyTripFailed(CarAgent car)
        {
            AddReward(-tripFailedPenalty);
            Log($"{car.carLabel} FAILED: {car.lateFailTime:0}s past its deadline - reset");
            CarEvent?.Invoke(car, $"{car.carLabel} is {car.lateFailTime:0}s past its deadline - run failed, car resets", true);
        }

        public void NotifyDeadlineMissed(CarAgent car)
        {
            AddReward(-missedDeadlinePenalty);
            Log($"{car.carLabel} missed its {car.TripDeadline:0}s deadline");
            CarEvent?.Invoke(car, $"{car.carLabel} missed its {car.TripDeadline:0}s deadline", false);
        }

        public void NotifyStuck(CarAgent car)
        {
            AddReward(-0.3f);
            Log($"{car.carLabel} got stuck");
        }

        public void NotifyCrash(CarAgent car)
        {
            Log($"{car.carLabel} crashed ({car.Status})");
            // Early in training crashes are constant, so only make them headline events in demos.
            bool training = Academy.IsInitialized && Academy.Instance.IsCommunicatorOn;
            CarEvent?.Invoke(car, $"{car.carLabel} {car.Status} - episode ends, car respawns", !training);
        }

        public void NotifyRedLight(CarAgent car)
        {
            Log($"{car.carLabel} ran a red light");
            CarEvent?.Invoke(car, $"{car.carLabel} ran a red light (penalty)", false);
        }

        // ------------------------------------------------------------------ Planning loop
        void FixedUpdate()
        {
            sweepTimer -= Time.fixedDeltaTime;
            if (sweepTimer <= 0f)
            {
                sweepTimer = 1f;
                SweepExpiredReports();
            }

            if (pending != null || queue.Count == 0) return;

            for (int i = 0; i < queue.Count; i++)
            {
                var req = queue[i];
                if (Time.time < req.notBefore) continue;
                if (!req.car.isActiveAndEnabled) { queue.RemoveAt(i); return; }
                if (!req.car.Route.TryGetPlanningStart(out int startEdge, out int startIndex)) continue; // mid-turn: try later
                queue.RemoveAt(i);
                Process(req, startEdge, startIndex);
                return;
            }
        }

        void SweepExpiredReports()
        {
            var expired = reports.Where(kv => IsExpired(kv.Value)).Select(kv => kv.Key).ToList();
            foreach (int e in expired)
            {
                reports.Remove(e);
                UpdateSegmentVisual(network.GetEdge(e).segment);
            }
        }

        void Process(RouteRequest req, int startEdge, int startIndex)
        {
            int planningEdge = startEdge;

            // The car's own lane is blocked ahead of it: turn around and plan from the opposite lane.
            bool uTurn = false;
            var se = network.GetEdge(startEdge);
            if (reports.TryGetValue(startEdge, out var rep) && !IsExpired(rep) && rep.condition == RoadCondition.Blocked)
            {
                Vector3 carPos = req.car.transform.position;
                bool blockAhead = !rep.position.HasValue || Vector3.Dot(rep.position.Value - carPos, se.direction) > 0f;
                if (blockAhead && se.reverseId >= 0)
                {
                    uTurn = true;
                    startEdge = se.reverseId;
                    startIndex = 1;
                }
            }

            int goal = req.newDestination || req.car.Route.DestinationEdge < 0
                ? traffic.RandomDestinationEdge(startEdge, minTripDistance)
                : req.car.Route.DestinationEdge;

            if (goal == startEdge && !req.newDestination && !uTurn) return; // already on the final lane

            var candidates = BuildCandidates(startEdge, goal, req.car);
            if (candidates.Count == 0)
            {
                if (req.newDestination || req.car.Route.DestinationEdge < 0)
                    RequestRoute(req.car, true, "no route, new destination", 1f);
                else
                {
                    Log($"Destination of {req.car.carLabel} is cut off - giving it a new destination");
                    RequestRoute(req.car, true, "destination cut off", 0.5f);
                }
                return;
            }

            if (uTurn) Log($"{req.car.carLabel}: road ahead closed - U-turn");

            if (candidates.Count == 1)
            {
                Assign(req, candidates[0], startIndex, uTurn);
                return;
            }

            if (!MasterLearns)
            {
                // Stage 1 (cars only): plan with the built-in rule - quickest estimated route - and never
                // send a decision to the trainer, so mlagents-learn does not train the master at all.
                int best = 0;
                for (int i = 1; i < candidates.Count; i++) if (candidates[i].cost < candidates[best].cost) best = i;
                Assign(req, candidates[best], startIndex, uTurn);
                return;
            }

            pending = req;
            pendingCandidates = candidates;
            pendingStartIndex = startIndex;
            pendingPlanningEdge = planningEdge;
            pendingUTurn = uTurn;
            RequestDecision();
        }

        float EdgeCost(DirectedEdge e, CarAgent forCar)
        {
            var cond = GetCondition(e.id);
            if (cond == RoadCondition.Blocked) return float.PositiveInfinity;
            float c = e.FreeFlowTime;
            if (cond == RoadCondition.Congested) c *= congestionCostMultiplier;
            c += intersectionDelay;
            foreach (var other in cars)
                if (other != forCar && other.Route.RouteContainsAhead(e.id)) c += sharedEdgeCost;
            return c;
        }

        List<Candidate> BuildCandidates(int start, int goal, CarAgent car)
        {
            var result = new List<Candidate>();
            var penalty = new Dictionary<int, float>();

            for (int k = 0; k < MaxCandidates + 2 && result.Count < MaxCandidates; k++)
            {
                var path = network.FindRoute(start, goal,
                    e => EdgeCost(e, car) * (penalty.TryGetValue(e.id, out float p) ? p : 1f));
                if (path == null) break;

                foreach (int e in path) penalty[e] = (penalty.TryGetValue(e, out float p) ? p : 1f) * 1.8f;
                if (result.Any(c => c.path.SequenceEqual(path))) continue;

                // The start lane only counts from where the car is, so a block behind/ahead of it doesn't make it unusable.
                float cost = network.PathCost(path, e => e.id == start ? e.FreeFlowTime + intersectionDelay : EdgeCost(e, car));
                if (float.IsPositiveInfinity(cost)) continue;

                int congested = 0, shared = 0;
                foreach (int e in path)
                {
                    if (GetCondition(e) == RoadCondition.Congested) congested++;
                    foreach (var other in cars)
                        if (other != car && other.Route.RouteContainsAhead(e)) { shared++; break; }
                }

                result.Add(new Candidate
                {
                    path = path,
                    cost = cost,
                    freeFlowTime = network.PathCost(path, e => e.FreeFlowTime + intersectionDelay),
                    length = network.PathLength(path),
                    congestedFraction = (float)congested / path.Count,
                    sharedFraction = (float)shared / path.Count,
                });
            }
            return result;
        }

        void Assign(RouteRequest req, Candidate c, int startIndex, bool uTurn)
        {
            var car = req.car;
            if (uTurn) car.Route.SetRouteWithUTurn(c.path, car.transform.position);
            else car.Route.SetRoute(c.path, startIndex, car.transform.position);
            if (req.newDestination) car.StartTrip(c.freeFlowTime);
            else car.ExtendTrip(c.freeFlowTime);
            if (req.reason != "spawn" && req.reason != "arrived")
                Log($"{car.carLabel}: new route ({req.reason}), {c.length:0} m, ~{c.cost:0}s");
        }

        // ------------------------------------------------------------------ ML-Agents
        public override void CollectObservations(VectorSensor sensor)
        {
            for (int i = 0; i < MaxCandidates; i++)
            {
                if (pending != null && pendingCandidates != null && i < pendingCandidates.Count)
                {
                    var c = pendingCandidates[i];
                    sensor.AddObservation(1f);
                    sensor.AddObservation(Mathf.Clamp01(c.length / 1000f));
                    sensor.AddObservation(Mathf.Clamp01(c.freeFlowTime / 180f));
                    sensor.AddObservation(Mathf.Clamp01(c.cost / 180f));
                    sensor.AddObservation(c.congestedFraction);
                    sensor.AddObservation(c.sharedFraction);
                }
                else
                {
                    for (int f = 0; f < FeaturesPerCandidate; f++) sensor.AddObservation(0f);
                }
            }
            int blocked = reports.Values.Count(r => r.condition == RoadCondition.Blocked && !IsExpired(r));
            int congested = reports.Values.Count(r => r.condition == RoadCondition.Congested && !IsExpired(r));
            sensor.AddObservation(Mathf.Clamp01(blocked / 10f));
            sensor.AddObservation(Mathf.Clamp01(congested / 10f));

            // Urgency of the car being planned: share of its time budget left (1 = new trip, <0 = already late).
            float budget = 1f;
            if (pending != null && !pending.newDestination && pending.car.HasTrip)
                budget = Mathf.Clamp((pending.car.TripDeadline - pending.car.TripElapsed) / pending.car.TripDeadline, -1f, 1f);
            sensor.AddObservation(budget);
        }

        public override void WriteDiscreteActionMask(IDiscreteActionMask actionMask)
        {
            int count = pendingCandidates != null && pending != null ? pendingCandidates.Count : MaxCandidates;
            for (int i = Mathf.Max(count, 1); i < MaxCandidates; i++)
                actionMask.SetActionEnabled(0, i, false);
        }

        public override void OnActionReceived(ActionBuffers actions)
        {
            if (pending == null || pendingCandidates == null || pendingCandidates.Count == 0) return;

            int choice = Mathf.Clamp(actions.DiscreteActions[0], 0, pendingCandidates.Count - 1);
            var req = pending;
            var chosen = pendingCandidates[choice];
            pending = null;
            pendingCandidates = null;

            // Re-check the car can still take a route from where we planned it.
            if (req.car.Route.TryGetPlanningStart(out int edge, out _) && edge == pendingPlanningEdge)
                Assign(req, chosen, pendingStartIndex, pendingUTurn);
            else
                RequestRoute(req.car, req.newDestination, req.reason);

            decisionCount++;
            if (decisionsPerEpisode > 0 && decisionCount >= decisionsPerEpisode) EndEpisode();
        }

        public override void Heuristic(in ActionBuffers actionsOut)
        {
            var d = actionsOut.DiscreteActions;
            d[0] = 0;
            if (pendingCandidates == null) return;
            float best = float.PositiveInfinity;
            for (int i = 0; i < pendingCandidates.Count; i++)
                if (pendingCandidates[i].cost < best) { best = pendingCandidates[i].cost; d[0] = i; }
        }

        // ------------------------------------------------------------------ Debug UI
        void Log(string msg)
        {
            string line = $"[{Time.time:0.0}] {msg}";
            log.Add(line);
            if (log.Count > 12) log.RemoveAt(0);
            // Console logging is slow at training speed, so only log to the console when not training.
            if (logToConsole && !(Academy.IsInitialized && Academy.Instance.IsCommunicatorOn))
                Debug.Log($"<b>[Master]</b> {msg}");
        }

        void OnGUI()
        {
            if (!showGui) return;
            if (guiBackground == null)
            {
                guiBackground = new Texture2D(1, 1);
                guiBackground.SetPixel(0, 0, new Color(0f, 0f, 0f, 0.6f));
                guiBackground.Apply();
            }
            var box = new GUIStyle(GUI.skin.box);
            box.normal.background = guiBackground;
            var style = new GUIStyle(GUI.skin.label) { richText = true, fontSize = 12 };
            style.normal.textColor = Color.white;

            GUILayout.BeginArea(guiRect, box);
            GUILayout.Label($"<b>CITY MASTER AGENT  -  ENV {environmentIndex + 1}</b>   reward {GetCumulativeReward():0.00}   decisions {decisionCount}", style);
            foreach (var car in cars)
            {
                if (car == null || car.Car == null) continue;
                GUILayout.Label($"{car.carLabel}: {car.Car.SpeedKmh,3:0}/{car.Car.CurrentSpeedLimitKmh:0} km/h  " +
                                $"arrived {car.Arrivals}  failed {car.Failures}  {car.Status}", style);
            }
            int blocked = reports.Values.Count(r => r.condition == RoadCondition.Blocked && !IsExpired(r));
            int congested = reports.Values.Count(r => r.condition == RoadCondition.Congested && !IsExpired(r));
            GUILayout.Label($"<color=#f66>Known blocked lanes: {blocked}</color>   <color=#fa4>congested: {congested}</color>   route queue: {queue.Count}", style);
            int maxLines = Mathf.Max(1, Mathf.FloorToInt((guiRect.height - 110f) / 17f));
            for (int i = Mathf.Max(0, log.Count - maxLines); i < log.Count; i++) GUILayout.Label(log[i], style);
            GUILayout.EndArea();
        }

        Texture2D guiBackground;
    }
}
