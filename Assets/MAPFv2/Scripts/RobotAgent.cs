using System.Collections.Generic;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Sensors;
using UnityEngine;

namespace MapfV2
{
    /// <summary>
    /// Path agent. All robots share one behaviour ("Robot") and therefore one policy
    /// (parameter sharing, review item 5). Inputs: own state + goal read from the shared
    /// memory, a 360-degree ray sensor, and a variable-length set of neighbour slots read
    /// from the shared memory (BufferSensor -> attention), so the network does not grow
    /// with the number of robots. Actions: two discrete branches (move, turn).
    /// The arena drives decisions (every DecisionPeriod physics steps) so robots that are
    /// parked at their goal stop producing training samples.
    /// </summary>
    [RequireComponent(typeof(Rigidbody))]
    public class RobotAgent : Agent
    {
        public const int MaxIntent = 4;
        public const int VectorObsSize = 12;
        public const int NeighbourSize = 15;
        public const int MaxNeighbours = 8;
        public const string BehaviorNameConst = "Robot";

        public Arena arena;
        public int index;
        public float maxSpeed = 2f;
        public float turnRate = 180f;

        [Header("Rewards")]
        public float goalReward = 1f;
        public float progressReward = 0.02f;   // per 1.5 m of shortest-path progress
        public float timePenalty = 0.001f;     // per decision
        public float robotCollisionPenalty = 0.3f;
        public float wallCollisionPenalty = 0.1f;
        public float obstacleCollisionPenalty = 0.3f;

        // ---- state (read by the arena for metrics) ----
        public bool Parked { get; private set; }
        public float PathLength, WaitTime, ArrivalTime = -1f, StillTime;
        public int GoalsDone, CollRobot, CollWall, CollObstacle;

        Rigidbody rb;
        BufferSensorComponent buffer;
        int move, turn, delayLeft, lastGeo = -1;
        bool freshDecision;
        Vector3 lastPos;
        readonly Vector2Int[] path = new Vector2Int[MaxIntent];
        readonly List<(float d, int j)> nearby = new List<(float, int)>();
        readonly float[] entity = new float[NeighbourSize];
        System.Random rng = new System.Random();

        SharedMemory.Slot Slot => arena.Memory.Slots[index];
        MapfSettings S => arena.Settings;

        public override void Initialize()
        {
            rb = GetComponent<Rigidbody>();
            buffer = GetComponent<BufferSensorComponent>();
        }

        /// <summary>Seeds this robot's fault randomness (action noise, delays); called by the arena.</summary>
        public void SeedNoise(int seed) => rng = new System.Random(seed);

        public override void OnEpisodeBegin() { } // the arena resets robots

        /// <summary>Called by the arena when an episode (re)starts.</summary>
        public void ResetRobot(Vector3 localPos, float yawDeg)
        {
            if (rb == null) rb = GetComponent<Rigidbody>();
            Parked = false;
            rb.isKinematic = false;
            transform.localPosition = localPos;
            transform.localRotation = Quaternion.Euler(0f, yawDeg, 0f);
            rb.velocity = Vector3.zero; rb.angularVelocity = Vector3.zero;
            lastPos = localPos;
            PathLength = WaitTime = StillTime = 0f; ArrivalTime = -1f;
            GoalsDone = CollRobot = CollWall = CollObstacle = 0;
            move = turn = delayLeft = 0; lastGeo = -1; freshDecision = false;
            WriteMemory();
        }

        public void OnGoalAssigned() { lastGeo = -1; }

        public void Park()
        {
            Parked = true;
            rb.velocity = Vector3.zero; rb.angularVelocity = Vector3.zero;
            rb.isKinematic = true; // a parked robot is an obstacle, it cannot be pushed
            WriteMemory();
        }

        public void Decide() { freshDecision = true; RequestDecision(); }
        public void Repeat() { RequestAction(); }

        // ---- per physics step bookkeeping, called by the arena ----
        public void Tick(float dt)
        {
            if (Parked) return;
            var p = transform.localPosition;
            float moved = Vector3.Distance(new Vector3(p.x, 0, p.z), new Vector3(lastPos.x, 0, lastPos.z));
            PathLength += moved; lastPos = p;
            bool slow = rb.velocity.magnitude < 0.1f;
            StillTime = slow ? StillTime + dt : 0f;
            var slot = Slot;
            if (!slot.hasGoal) return;
            if (slow) WaitTime += dt;
            var cell = arena.Grid.PlanCell(p);
            int geo = arena.Grid.Dist(cell, slot.goalCell);
            if (geo >= 0)
            {
                if (lastGeo >= 0 && geo != lastGeo)
                {
                    AddReward(progressReward * (lastGeo - geo) * arena.Grid.Cell / 1.5f); // per 1.5 m of progress
                    if (geo < lastGeo) arena.NoteProgress();
                }
                lastGeo = geo;
            }
            var g = arena.Grid.CellToLocal(slot.goalCell);
            if (new Vector2(p.x - g.x, p.z - g.z).magnitude < 0.45f)
            {
                AddReward(goalReward);
                GoalsDone++;
                arena.OnRobotArrived(this);
            }
        }

        // ---- shared memory write (own slot) ----
        public void WriteMemory()
        {
            var slot = Slot;
            var p = transform.localPosition;
            slot.active = true;
            slot.position = p;
            slot.velocity = (rb != null && !rb.isKinematic) ? rb.velocity : Vector3.zero;
            slot.confidence = 1f - Mathf.Clamp01(StillTime / 3f);
            slot.writeTime = arena.Elapsed;
            if (slot.hasGoal && !Parked && arena.Grid != null)
            {
                // intent waypoints every ~1.5 m along the planned path
                arena.Grid.PathAheadStride(arena.Grid.PlanCell(p), slot.goalCell, path, MaxIntent, arena.Grid.Cells(1.5f));
                for (int k = 0; k < MaxIntent; k++) slot.intent[k] = arena.Grid.CellToLocal(path[k]);
            }
            else
                for (int k = 0; k < MaxIntent; k++) slot.intent[k] = p;
        }

        Vector2 Local(Vector3 worldDir)
        {
            var l = transform.InverseTransformDirection(worldDir);
            return new Vector2(l.x, l.z);
        }

        public override void CollectObservations(VectorSensor sensor)
        {
            WriteMemory();
            var slot = Slot;
            var p = transform.localPosition;
            float size = arena.ArenaSize;
            bool hasGoal = slot.hasGoal && !Parked;
            if (hasGoal)
            {
                var g = arena.Grid.CellToLocal(slot.goalCell);
                var rel = g - p; rel.y = 0;
                var l = Local(rel);
                sensor.AddObservation(1f);
                sensor.AddObservation(l.x / size);
                sensor.AddObservation(l.y / size);
                sensor.AddObservation(rel.magnitude / size);
                if (S.guidance)
                {
                    var cell = arena.Grid.PlanCell(p);
                    int d = arena.Grid.Dist(cell, slot.goalCell);
                    sensor.AddObservation(d >= 0 ? d / (float)arena.Grid.MaxDist : 1f);
                    // farthest point up to 3 m along the shortest path that is reachable in a straight line
                    var target = cell == slot.goalCell ? g : arena.Grid.LookAhead(p, slot.goalCell, 3f);
                    var dir = target - p; dir.y = 0;
                    var ld = Local(dir).normalized;
                    sensor.AddObservation(ld.x);
                    sensor.AddObservation(ld.y);
                }
                else { sensor.AddObservation(0f); sensor.AddObservation(0f); sensor.AddObservation(0f); }
            }
            else
                for (int i = 0; i < 7; i++) sensor.AddObservation(0f);

            var v = Local(rb.isKinematic ? Vector3.zero : rb.velocity) / maxSpeed;
            sensor.AddObservation(v.x);
            sensor.AddObservation(v.y);
            sensor.AddObservation(rb.isKinematic ? 0f : rb.angularVelocity.y * Mathf.Rad2Deg / turnRate);
            sensor.AddObservation(arena.TimeFraction);
            sensor.AddObservation(delayLeft > 0 ? 1f : 0f);

            AddNeighbours(p);
        }

        void AddNeighbours(Vector3 p)
        {
            if (buffer == null || S.commMode == CommMode.None) return;
            var slots = arena.Memory.Slots;
            nearby.Clear();
            for (int j = 0; j < arena.ActiveRobots; j++)
            {
                if (j == index || !slots[j].active) continue;
                float d = Vector3.Distance(slots[j].position, p);
                if (d <= S.commRange) nearby.Add((d, j));
            }
            nearby.Sort((a, b) => a.d.CompareTo(b.d));
            int n = Mathf.Min(nearby.Count, MaxNeighbours);
            int h = S.intentHorizon;
            for (int k = 0; k < n; k++)
            {
                var s = slots[nearby[k].j];
                System.Array.Clear(entity, 0, entity.Length);
                var rel = Local(s.position - p);
                var rv = Local(s.velocity);
                entity[0] = rel.x / S.commRange; entity[1] = rel.y / S.commRange;
                entity[2] = rv.x / maxSpeed; entity[3] = rv.y / maxSpeed;
                entity[4] = nearby[k].d / S.commRange;
                entity[5] = s.hasGoal ? 1f : 0f;
                int floats = 6;
                if (S.commMode == CommMode.PositionsAndIntent)
                {
                    for (int w = 0; w < MaxIntent; w++)
                    {
                        var ip = Local(s.intent[Mathf.Min(w, h - 1)] - p);
                        entity[6 + 2 * w] = ip.x / S.commRange;
                        entity[7 + 2 * w] = ip.y / S.commRange;
                    }
                    entity[14] = s.confidence;
                    floats += 2 * h + 1;
                }
                buffer.AppendObservation(entity);
                arena.Memory.FloatsRead += floats;
            }
            arena.Memory.Reads++;
        }

        public override void OnActionReceived(ActionBuffers actions)
        {
            if (Parked) return;
            if (freshDecision)
            {
                freshDecision = false;
                move = actions.DiscreteActions[0];
                turn = actions.DiscreteActions[1];
                if (S.actionNoise > 0f && rng.NextDouble() < S.actionNoise)
                {
                    move = rng.Next(3); turn = rng.Next(3);
                }
                if (delayLeft > 0) delayLeft--;
                else if (S.delayProb > 0f && rng.NextDouble() < S.delayProb) delayLeft = S.delayDecisions;
                if (delayLeft > 0) { move = 0; turn = 0; }
                AddReward(-timePenalty);
            }
            float speed = move == 1 ? maxSpeed : move == 2 ? -0.5f * maxSpeed : 0f;
            float yaw = turn == 1 ? -turnRate : turn == 2 ? turnRate : 0f;
            var fwd = transform.forward; fwd.y = 0;
            rb.velocity = fwd.normalized * speed;
            rb.angularVelocity = new Vector3(0f, yaw * Mathf.Deg2Rad, 0f);
        }

        public override void Heuristic(in ActionBuffers actionsOut)
        {
            var d = actionsOut.DiscreteActions;
            d[0] = Input.GetKey(KeyCode.W) ? 1 : Input.GetKey(KeyCode.S) ? 2 : 0;
            d[1] = Input.GetKey(KeyCode.A) ? 1 : Input.GetKey(KeyCode.D) ? 2 : 0;
            if (index != 0 || !Application.isFocused || !Input.anyKey) ScriptedHeuristic(ref d);
        }

        // Simple path follower so the scene can be tested without a trained model.
        void ScriptedHeuristic(ref ActionSegment<int> d)
        {
            var slot = Slot;
            if (!slot.hasGoal || Parked) { d[0] = 0; d[1] = 0; return; }
            var p = transform.localPosition;
            var cell = arena.Grid.PlanCell(p);
            var target = cell == slot.goalCell ? arena.Grid.CellToLocal(slot.goalCell) : arena.Grid.LookAhead(p, slot.goalCell, 1.5f);
            var dir = target - p; dir.y = 0;
            float ang = Vector3.SignedAngle(transform.forward, dir, Vector3.up);
            d[1] = ang < -12f ? 1 : ang > 12f ? 2 : 0;
            d[0] = Mathf.Abs(ang) < 45f ? 1 : 0;
        }

        void OnCollisionEnter(Collision c)
        {
            if (arena == null || !arena.Running) return;
            var go = c.collider.gameObject;
            float k = Parked ? 0f : 1f; // a parked robot is not blamed for being hit
            if (go.CompareTag(Arena.RobotTag))
            {
                CollRobot++;
                AddReward(-robotCollisionPenalty * k);
                var other = go.GetComponent<RobotAgent>();
                if (other != null && index < other.index) arena.CollRobotPairs++;
            }
            else if (go.CompareTag(Arena.WallTag)) { CollWall++; AddReward(-wallCollisionPenalty * k); }
            else if (go.CompareTag(Arena.ObstacleTag)) { CollObstacle++; AddReward(-obstacleCollisionPenalty * k); }
        }
    }
}
