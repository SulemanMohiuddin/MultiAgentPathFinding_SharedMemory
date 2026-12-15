using System.Collections.Generic;
using System.Diagnostics;
using Unity.MLAgents;
using Unity.MLAgents.Policies;
using Unity.MLAgents.Sensors;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace MapfV2
{
    /// <summary>
    /// One environment instance: procedural map, robots, tasks, the shared-memory array,
    /// goal assignment (rule-based or learned master), dynamic obstacles, episode
    /// lifecycle and per-episode metrics (TensorBoard + CSV).
    /// </summary>
    public class Arena : MonoBehaviour
    {
        public const string WallTag = "MapfWall", RobotTag = "MapfRobot", ObstacleTag = "MapfObstacle";
        public const int MaxDynObstacles = 6;
        public const int DecisionPeriod = 5;      // physics steps per robot decision (0.1 s)
        public const int TestSeedOffset = 1_000_000; // training maps use seeds below this, test maps at or above

        [Header("Wiring (set by the scene builder)")]
        public int arenaIndex;
        public float cellSize = 1.5f;
        public List<RobotAgent> robots = new List<RobotAgent>();
        public MasterAgent master;
        public Transform floor;
        public Transform wallRoot;
        public List<Renderer> goalMarkers = new List<Renderer>();
        public List<DynamicObstacle> obstacles = new List<DynamicObstacle>();
        public Material wallMaterial;
        public Material unassignedGoalMaterial;
        public List<Material> robotMaterials = new List<Material>();

        // ---- public state ----
        public MapfSettings Settings { get; private set; }
        public GridMap Grid { get; private set; }
        public SharedMemory Memory { get; private set; }
        public float Elapsed { get; private set; }
        public bool Running { get; private set; }
        public int ActiveRobots { get; private set; }
        public float ArenaSize => Grid != null ? Grid.W * Grid.Cell : 20f;
        public float TimeFraction => Settings != null ? Mathf.Clamp01(Elapsed / Settings.episodeSeconds) : 0f;
        [HideInInspector] public int CollRobotPairs;

        class Task
        {
            public int id; public Vector2Int cell; public int robot = -1;
            public float assignTime; public int assignDist; public bool done; public int marker = -1;
        }

        readonly List<Task> tasks = new List<Task>();
        readonly List<int> waiting = new List<int>();
        readonly List<GameObject> wallPool = new List<GameObject>();
        readonly Stack<int> freeMarkers = new Stack<int>();
        SimpleMultiAgentGroup group;
        System.Random rng, epRng;
        int nextTaskId, stepCount, episodesRun, evalIndex, mapSeed;
        MapType mapTypeUsed;
        float lastProgressTime, realStart;
        bool deadlock;
        // metrics
        float assignCost, assignCostOpt, freeFlowSoc, assignMs;
        int masterDecisions, masterAgree, goalsDone, tasksCreated;
        static int arenaCount, finishedArenas;
        /// <summary>A fixed base map (Resources/MapfLegacyMaps/MapN.txt), parsed once.</summary>
        class LegacyMap
        {
            public GridMap grid;
            public readonly List<Vector4> boxes = new List<Vector4>();
            public readonly List<float> yaws = new List<float>();
            public readonly List<Mover> movers = new List<Mover>();
        }
        struct Mover { public Vector3 a, b; public Vector2 size; public float yaw, speed; }
        static readonly Dictionary<int, LegacyMap> legacyMaps = new Dictionary<int, LegacyMap>();
        static int legacyMapCount = -1;
        LegacyMap legacy; int legacyMapUsed;
        Vector3[] obstacleDefaultScale;

        /// <summary>Number of imported base maps (Map1..MapN, consecutive).</summary>
        static int LegacyMapCount()
        {
            if (legacyMapCount < 0)
            {
                legacyMapCount = 0;
                while (Resources.Load<TextAsset>($"MapfLegacyMaps/Map{legacyMapCount + 1}") != null) legacyMapCount++;
            }
            return legacyMapCount;
        }

        static LegacyMap LoadLegacy(int id)
        {
            if (legacyMaps.TryGetValue(id, out var m)) return m;
            var txt = Resources.Load<TextAsset>($"MapfLegacyMaps/Map{id}");
            if (txt == null) return null;
            m = new LegacyMap();
            m.grid = new GridMap(GridMap.Parse(txt.text, out var cell, m.boxes, m.yaws), cell);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            foreach (var raw in txt.text.Split('\n'))
            {
                var l = raw.Trim();
                if (!l.StartsWith("mover=")) continue;
                var f = l.Substring(6).Split(',');
                float P(int i) => float.Parse(f[i], inv);
                m.movers.Add(new Mover
                {
                    a = new Vector3(P(0), 0.5f, P(1)), b = new Vector3(P(2), 0.5f, P(3)),
                    size = new Vector2(P(4), P(5)), yaw = P(6), speed = P(7)
                });
            }
            legacyMaps[id] = m;
            return m;
        }

        // ------------------------------------------------------------------------------
        void Start()
        {
            Settings = MapfSettings.Instance;
            if (Settings == null) { Debug.LogError("[MAPFv2] No MapfSettings in the scene"); enabled = false; return; }
            arenaCount = FindObjectsOfType<Arena>().Length;
            Memory = new SharedMemory(robots.Count);
            group = new SimpleMultiAgentGroup();
            // training randomness (map choice, spawns, goals, obstacles, faults) follows the simulation seed
            rng = new System.Random(MapfSettings.MixSeed(Settings.SimSeed, arenaIndex, 1));
            for (int i = 0; i < robots.Count; i++)
            {
                robots[i].arena = this; robots[i].index = i;
                robots[i].SeedNoise(MapfSettings.MixSeed(Settings.SimSeed, arenaIndex, i, 2));
            }
            if (master != null) master.arena = this;
            ApplyFrozenModels();
            StartEpisode();
        }

        void ApplyFrozenModels()
        {
            var lib = FindObjectOfType<ModelLibrary>();
            if (lib == null) return;
            var rm = lib.Find(Settings.robotModelName);
            if (rm != null)
                foreach (var r in robots)
                {
                    r.SetModel(RobotAgent.BehaviorNameConst, rm);
                    r.GetComponent<BehaviorParameters>().BehaviorType = BehaviorType.InferenceOnly;
                }
            var mm = lib.Find(Settings.masterModelName);
            if (mm != null && master != null)
            {
                master.SetModel(MasterAgent.BehaviorNameConst, mm);
                master.GetComponent<BehaviorParameters>().BehaviorType = BehaviorType.InferenceOnly;
            }
        }

        // ------------------------------------------------------------------------------
        void StartEpisode()
        {
            Settings.Refresh();
            var S = Settings;

            // seeds: training draws fresh maps from the training range; evaluation walks a fixed
            // list of held-out (or training) maps and fixed spawn seeds, interleaved over arenas
            if (S.evalMode)
            {
                evalIndex = arenaIndex + episodesRun * arenaCount;
                if (evalIndex >= S.evalEpisodes) { Idle(); return; }
                mapSeed = (S.mapSplit == 1 ? TestSeedOffset : 0) + evalIndex;
                epRng = new System.Random(unchecked(S.evalSeed * 7_919_993 + evalIndex * 104_729 + 17));
                // faults (action noise, delays) are the same in episode i for every model and condition
                for (int i = 0; i < robots.Count; i++) robots[i].SeedNoise(MapfSettings.MixSeed(S.evalSeed, evalIndex, i, 3));
            }
            else
            {
                mapSeed = rng.Next(0, TestSeedOffset);
                epRng = rng;
            }

            BuildMap(S);

            int n = S.numRobots; // trimmed below if the map has too few spaced cells
            ActiveRobots = n;
            Memory.Clear();
            tasks.Clear(); waiting.Clear(); nextTaskId = 0;
            freeMarkers.Clear();
            for (int i = goalMarkers.Count - 1; i >= 0; i--) { goalMarkers[i].gameObject.SetActive(false); freeMarkers.Push(i); }

            // spawn points at least MinSeparation apart (cells can be smaller than a robot on fine grids)
            var cells = SpacedCells(epRng);
            int ci = 0;
            int taskWanted = S.taskMode == TaskMode.OneShot ? S.numRobots : S.numRobots + S.extraTasks;
            n = Mathf.Min(n, robots.Count, Mathf.Max(1, cells.Count * S.numRobots / Mathf.Max(1, S.numRobots + taskWanted)));
            ActiveRobots = n;
            for (int i = 0; i < robots.Count; i++)
            {
                var r = robots[i];
                if (i < n)
                {
                    if (!r.gameObject.activeSelf) r.gameObject.SetActive(true);
                    var pos = Grid.CellToLocal(cells[ci++]) + Vector3.up * 0.5f;
                    r.ResetRobot(pos, 90f * epRng.Next(4));
                    group.RegisterAgent(r);
                    waiting.Add(i);
                }
                else if (r.gameObject.activeSelf)
                {
                    group.UnregisterAgent(r);
                    r.gameObject.SetActive(false);
                }
            }

            int taskCount = S.taskMode == TaskMode.OneShot ? n : n + S.extraTasks;
            for (int k = 0; k < taskCount && ci < cells.Count; k++) AddTask(cells[ci++]);
            tasksCreated = tasks.Count;

            SetupObstacles(S, cells, ci);

            Elapsed = 0f; stepCount = 0; lastProgressTime = 0f; deadlock = false;
            CollRobotPairs = 0; assignCost = assignCostOpt = freeFlowSoc = assignMs = 0f;
            masterDecisions = masterAgree = goalsDone = 0;
            realStart = Time.realtimeSinceStartup;

            bool learned = S.assigner == AssignerType.LearnedMaster;
            if (master != null)
            {
                if (master.gameObject.activeSelf != learned) master.gameObject.SetActive(learned);
                if (learned) master.ClearRequest();
            }

            // one-shot reference: optimal total path cost for the initial problem
            if (S.taskMode == TaskMode.OneShot)
            {
                var cost = CostMatrix(waiting, OpenTasks(), false);
                assignCostOpt = Assigners.TotalCost(cost, Assigners.Hungarian(cost));
            }

            Running = true;
            DoAssignments();
        }

        void BuildMap(MapfSettings S)
        {
            if (S.mapType == MapType.Legacy)
            {
                // fixed layout of an old maze (same map in training and evaluation: a replication, not a generalisation test)
                mapTypeUsed = MapType.Legacy;
                // legacy_map 0: a different base map every episode (one shared policy over all of them);
                // in evaluation the maps are cycled in order so every map gets the same number of episodes
                int n = Mathf.Max(1, LegacyMapCount());
                legacyMapUsed = S.legacyMap > 0 ? S.legacyMap
                              : S.evalMode ? 1 + evalIndex % n : 1 + rng.Next(n);
                legacy = LoadLegacy(legacyMapUsed);
                if (legacy == null)
                {
                    Debug.LogError($"[MAPFv2] Base map Map{legacyMapUsed} not imported (Tools > MAPF v2 > Import Old Maps)");
                    S.mapType = MapType.Mixed;
                    BuildMap(S);
                    return;
                }
                Grid = legacy.grid;
                mapSeed = -legacyMapUsed;
            }
            else
                for (int attempt = 0; attempt < 10; attempt++)
                {
                    var mapRng = new System.Random(mapSeed + attempt * 7_777_777);
                    mapTypeUsed = S.mapType == MapType.Mixed ? (MapType)mapRng.Next(4) : S.mapType;
                    Grid = new GridMap(GridMap.Generate(mapTypeUsed, S.gridSize, S.obstacleDensity, mapRng), cellSize);
                    if (Grid.Free.Count >= 3 * S.numRobots + S.extraTasks + 6) break;
                }
            float cs = Grid.Cell;
            int k = 0;
            if (mapTypeUsed == MapType.Legacy && legacy.boxes.Count > 0)
            {
                // old maps: draw the original wall boxes; the grid is only used for planning
                for (int i = 0; i < legacy.boxes.Count; i++)
                {
                    var b = legacy.boxes[i];
                    PlaceWall(k++, new Vector3(b.x, 0.5f, b.y), new Vector3(b.z, 1f, b.w), legacy.yaws[i]);
                }
                // outer frame so nothing leaves the grid
                float hw = Grid.W * cs * 0.5f, hh = Grid.H * cs * 0.5f;
                PlaceWall(k++, new Vector3(0, 0.5f, hh), new Vector3(2 * hw, 1f, cs), 0f);
                PlaceWall(k++, new Vector3(0, 0.5f, -hh), new Vector3(2 * hw, 1f, cs), 0f);
                PlaceWall(k++, new Vector3(hw, 0.5f, 0), new Vector3(cs, 1f, 2 * hh), 0f);
                PlaceWall(k++, new Vector3(-hw, 0.5f, 0), new Vector3(cs, 1f, 2 * hh), 0f);
            }
            else
                for (int x = 0; x < Grid.W; x++)
                    for (int y = 0; y < Grid.H; y++)
                        if (Grid.Raw[x, y])
                            PlaceWall(k++, Grid.CellToLocal(new Vector2Int(x, y)) + Vector3.up * 0.5f, new Vector3(cs, 1f, cs), 0f);
            for (int i = k; i < wallPool.Count; i++) if (wallPool[i].activeSelf) wallPool[i].SetActive(false);
            if (floor != null)
            {
                float s = Grid.W * cs / 10f;
                floor.localScale = new Vector3(s, 1f, s);
            }
        }

        void PlaceWall(int k, Vector3 localPos, Vector3 scale, float yaw)
        {
            GameObject w;
            if (k < wallPool.Count) w = wallPool[k];
            else
            {
                w = GameObject.CreatePrimitive(PrimitiveType.Cube);
                w.name = "Wall"; w.tag = WallTag;
                w.transform.SetParent(wallRoot, false);
                if (wallMaterial != null) w.GetComponent<Renderer>().sharedMaterial = wallMaterial;
                wallPool.Add(w);
            }
            w.transform.localPosition = localPos;
            w.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);
            w.transform.localScale = scale;
            if (!w.activeSelf) w.SetActive(true);
        }

        bool HasMovers => mapTypeUsed == MapType.Legacy && legacy != null && legacy.movers.Count > 0;

        void SetupObstacles(MapfSettings S, List<Vector2Int> cells, int start)
        {
            if (obstacleDefaultScale == null)
            {
                obstacleDefaultScale = new Vector3[obstacles.Count];
                for (int k = 0; k < obstacles.Count; k++) obstacleDefaultScale[k] = obstacles[k].transform.localScale;
            }
            int used = 0;
            for (int k = 0; k < obstacles.Count; k++)
            {
                var o = obstacles[k];
                bool placed = false;
                o.transform.localScale = obstacleDefaultScale[k];
                o.transform.localRotation = Quaternion.identity;
                if (HasMovers)
                {
                    // the base map's own moving blocks, exactly as in the original scene
                    if (k < legacy.movers.Count)
                    {
                        var m = legacy.movers[k];
                        if (!o.gameObject.activeSelf) o.gameObject.SetActive(true);
                        o.transform.localScale = new Vector3(m.size.x, 1f, m.size.y);
                        o.transform.localRotation = Quaternion.Euler(0f, m.yaw, 0f);
                        o.Setup(transform, m.a, m.b, m.speed);
                        used++;
                    }
                    else if (o.gameObject.activeSelf) o.gameObject.SetActive(false);
                    continue;
                }
                if (k < S.dynObstacles)
                    for (int tries = 0; tries < 30 && !placed; tries++)
                    {
                        var c = start < cells.Count ? cells[start + epRng.Next(cells.Count - start)]
                                                    : Grid.Free[epRng.Next(Grid.Free.Count)];
                        bool horiz = epRng.Next(2) == 0;
                        var dir = horiz ? Vector2Int.right : Vector2Int.up;
                        var a = c; var b = c;
                        while (Grid.IsFree(a - dir)) a -= dir;
                        while (Grid.IsFree(b + dir)) b += dir;
                        if ((Mathf.Abs(b.x - a.x) + Mathf.Abs(b.y - a.y)) * Grid.Cell < 4.5f) continue; // track of at least 4.5 m
                        if (!o.gameObject.activeSelf) o.gameObject.SetActive(true);
                        o.Setup(transform, Grid.CellToLocal(a) + Vector3.up * 0.4f, Grid.CellToLocal(b) + Vector3.up * 0.4f,
                                S.dynObstacleSpeed);
                        placed = true; used++;
                    }
                if (!placed && o.gameObject.activeSelf) o.gameObject.SetActive(false);
            }
        }

        const float MinSeparation = 1.2f; // metres between spawn points, goals and robots at reset

        /// <summary>True if p is on (or next to) the path swept by one of the base map's moving blocks.</summary>
        bool NearMoverTrack(Vector3 p)
        {
            if (!HasMovers) return false;
            foreach (var m in legacy.movers)
            {
                var a = new Vector2(m.a.x, m.a.z); var b = new Vector2(m.b.x, m.b.z); var q = new Vector2(p.x, p.z);
                var ab = b - a;
                float t = ab.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector2.Dot(q - a, ab) / ab.sqrMagnitude) : 0f;
                float half = 0.5f * Mathf.Max(m.size.x, m.size.y);
                if ((a + t * ab - q).magnitude < half + 0.6f) return true;
            }
            return false;
        }

        List<Vector2Int> SpacedCells(System.Random r)
        {
            var all = new List<Vector2Int>(Grid.Free);
            Shuffle(all, r);
            if (Grid.Cell >= MinSeparation) return all;
            var picked = new List<Vector2Int>();
            var pts = new List<Vector3>();
            foreach (var c in all)
            {
                var p = Grid.CellToLocal(c);
                if (NearMoverTrack(p)) continue;
                bool ok = true;
                foreach (var q in pts) if ((p - q).sqrMagnitude < MinSeparation * MinSeparation) { ok = false; break; }
                if (!ok) continue;
                picked.Add(c); pts.Add(p);
                if (picked.Count >= 4 * MapfSettings.MaxRobots + 16) break;
            }
            return picked;
        }

        Task AddTask(Vector2Int cell)
        {
            var t = new Task { id = nextTaskId++, cell = cell };
            if (freeMarkers.Count > 0)
            {
                t.marker = freeMarkers.Pop();
                var m = goalMarkers[t.marker];
                m.transform.localPosition = Grid.CellToLocal(cell) + Vector3.up * 0.02f;
                m.sharedMaterial = unassignedGoalMaterial;
                m.gameObject.SetActive(true);
            }
            tasks.Add(t);
            return t;
        }

        List<Task> OpenTasks()
        {
            var open = new List<Task>();
            foreach (var t in tasks) if (!t.done && t.robot < 0) open.Add(t);
            return open;
        }

        Vector2Int RobotCell(int i) => Grid.PlanCell(robots[i].transform.localPosition);

        float PathCost(int robot, Task t)
        {
            int d = Grid.Dist(RobotCell(robot), t.cell);
            return d < 0 ? Assigners.Unreachable : d;
        }

        int Crowd(Task t, int exceptRobot)
        {
            int c = 0;
            var p = Grid.CellToLocal(t.cell);
            for (int i = 0; i < ActiveRobots; i++)
            {
                if (i == exceptRobot || robots[i].Parked) continue;
                var q = robots[i].transform.localPosition;
                if (new Vector2(p.x - q.x, p.z - q.z).magnitude < 3.75f) c++;
            }
            foreach (var o in tasks)
                if (o != t && !o.done && o.robot >= 0 && (Grid.CellToLocal(o.cell) - Grid.CellToLocal(t.cell)).magnitude <= 3f) c++;
            return c;
        }

        float[,] CostMatrix(List<int> rs, List<Task> ts, bool congestion)
        {
            var c = new float[rs.Count, ts.Count];
            for (int i = 0; i < rs.Count; i++)
                for (int j = 0; j < ts.Count; j++)
                    c[i, j] = PathCost(rs[i], ts[j]) + (congestion ? (4.5f / Grid.Cell) * Crowd(ts[j], rs[i]) : 0f); // 4.5 m of path per crowding unit
            return c;
        }

        // ------------------------------------------------------------------------------
        void DoAssignments()
        {
            if (!Running || waiting.Count == 0) return;
            var open = OpenTasks();
            if (open.Count == 0) return;
            var S = Settings;

            if (S.assigner == AssignerType.LearnedMaster)
            {
                if (master == null || master.Busy) return;
                int r = waiting[0];
                if (open.Count > MasterAgent.MaxCandidates)
                {
                    open.Sort((a, b) => PathCost(r, a).CompareTo(PathCost(r, b)));
                    open.RemoveRange(MasterAgent.MaxCandidates, open.Count - MasterAgent.MaxCandidates);
                }
                var ids = new List<int>();
                foreach (var t in open) ids.Add(t.id);
                master.Ask(r, ids);
                return;
            }

            var sw = Stopwatch.StartNew();
            var rs = new List<int>(waiting);
            int[] pick;
            switch (S.assigner)
            {
                case AssignerType.Greedy: pick = Assigners.Greedy(CostMatrix(rs, open, false)); break;
                case AssignerType.Hungarian: pick = Assigners.Hungarian(CostMatrix(rs, open, false)); break;
                case AssignerType.Congestion: pick = Assigners.Hungarian(CostMatrix(rs, open, true)); break;
                default: pick = Assigners.Random(rs.Count, open.Count, epRng); break;
            }
            assignMs += (float)sw.Elapsed.TotalMilliseconds;
            for (int i = 0; i < rs.Count; i++)
                if (pick[i] >= 0) Assign(rs[i], open[pick[i]]);
        }

        void Assign(int robot, Task t)
        {
            int d = Grid.Dist(RobotCell(robot), t.cell);
            if (d < 0) d = Grid.MaxDist;
            t.robot = robot; t.assignTime = Elapsed; t.assignDist = d;
            var slot = Memory.Slots[robot];
            slot.hasGoal = true; slot.goalCell = t.cell; slot.taskId = t.id;
            waiting.Remove(robot);
            assignCost += d;
            if (Settings.taskMode == TaskMode.Lifelong)
            {
                // myopic reference: nearest open task for this robot at this moment
                float best = d;
                foreach (var o in tasks) if (!o.done && (o.robot < 0 || o == t)) best = Mathf.Min(best, PathCost(robot, o));
                assignCostOpt += best;
            }
            freeFlowSoc += d * Grid.Cell / robots[robot].maxSpeed;
            if (t.marker >= 0 && robotMaterials.Count > 0)
                goalMarkers[t.marker].sharedMaterial = robotMaterials[robot % robotMaterials.Count];
            robots[robot].OnGoalAssigned();
        }

        // ---- learned master interface ----
        Task TaskById(int id) { foreach (var t in tasks) if (t.id == id) return t; return null; }

        public void WriteMasterObservation(VectorSensor s, int robot, List<int> cands)
        {
            s.AddObservation(ActiveRobots / (float)MapfSettings.MaxRobots);
            s.AddObservation(Mathf.Clamp01(OpenTasks().Count / (float)MasterAgent.MaxCandidates));
            s.AddObservation(TimeFraction);
            s.AddObservation(waiting.Count / (float)Mathf.Max(1, ActiveRobots));
            float maxD = Grid.MaxDist;
            var rp = robots[robot].transform.localPosition;
            for (int k = 0; k < MasterAgent.MaxCandidates; k++)
            {
                var t = k < cands.Count ? TaskById(cands[k]) : null;
                if (t == null) { for (int f = 0; f < MasterAgent.PerCandidate; f++) s.AddObservation(0f); continue; }
                var tp = Grid.CellToLocal(t.cell);
                float self = Mathf.Min(PathCost(robot, t), maxD);
                float rival = maxD, anyOther = maxD;
                foreach (int w in waiting) if (w != robot) rival = Mathf.Min(rival, PathCost(w, t));
                for (int i = 0; i < ActiveRobots; i++)
                    if (i != robot && !robots[i].Parked) anyOther = Mathf.Min(anyOther, PathCost(i, t));
                s.AddObservation(1f);
                s.AddObservation(self / maxD);
                s.AddObservation((tp.x - rp.x) / ArenaSize);
                s.AddObservation((tp.z - rp.z) / ArenaSize);
                s.AddObservation(Mathf.Min(rival, maxD) / maxD);
                s.AddObservation(Mathf.Min(anyOther, maxD) / maxD);
                s.AddObservation(Crowd(t, robot) / (float)Mathf.Max(1, ActiveRobots));
            }
        }

        public void ApplyMasterChoice(int robot, int taskId)
        {
            if (!Running || !waiting.Contains(robot)) return;
            var t = TaskById(taskId);
            if (t == null || t.done || t.robot >= 0) return;
            // agreement with the optimal (Hungarian) choice for this robot right now
            var open = OpenTasks();
            var rs = new List<int>(waiting);
            var h = Assigners.Hungarian(CostMatrix(rs, open, false));
            int row = rs.IndexOf(robot);
            masterDecisions++;
            if (row >= 0 && h[row] >= 0 && open[h[row]] == t) masterAgree++;
            Assign(robot, t);
        }

        public float MasterTaskDistance(int robot, int taskId)
        {
            var t = TaskById(taskId);
            return t == null ? Grid.MaxDist : PathCost(robot, t);
        }

        // ------------------------------------------------------------------------------
        public void NoteProgress() => lastProgressTime = Elapsed;

        public void OnRobotArrived(RobotAgent r)
        {
            var slot = Memory.Slots[r.index];
            var t = TaskById(slot.taskId);
            slot.hasGoal = false; slot.taskId = -1;
            goalsDone++;
            NoteProgress();
            if (ActiveRobots > 0) group.AddGroupReward(1f / ActiveRobots);
            if (t != null)
            {
                t.done = true;
                if (t.marker >= 0) { goalMarkers[t.marker].gameObject.SetActive(false); freeMarkers.Push(t.marker); t.marker = -1; }
                if (Settings.assigner == AssignerType.LearnedMaster && master != null && master.gameObject.activeSelf)
                {
                    float freeFlow = t.assignDist * Grid.Cell / r.maxSpeed;
                    float actual = Mathf.Max(0.1f, Elapsed - t.assignTime);
                    master.AddReward(Mathf.Clamp01(freeFlow / actual));
                }
            }
            if (Settings.taskMode == TaskMode.OneShot)
            {
                r.ArrivalTime = Elapsed;
                r.Park();
            }
            else
            {
                // lifelong: a new task appears on a free cell, the robot asks for a new goal
                var c = Grid.Free[epRng.Next(Grid.Free.Count)];
                for (int tries = 0; tries < 30 && TooCloseToTask(c); tries++) c = Grid.Free[epRng.Next(Grid.Free.Count)];
                AddTask(c); tasksCreated++;
                waiting.Add(r.index);
                DoAssignments();
            }
        }

        bool TooCloseToTask(Vector2Int c)
        {
            var p = Grid.CellToLocal(c);
            foreach (var t in tasks)
                if (!t.done && (Grid.CellToLocal(t.cell) - p).magnitude < MinSeparation) return true;
            return false;
        }

        void FixedUpdate()
        {
            if (!Running) return;
            float dt = Time.fixedDeltaTime;
            Elapsed += dt; stepCount++;
            bool decide = stepCount % DecisionPeriod == 0;

            for (int i = 0; i < ActiveRobots && Running; i++) robots[i].Tick(dt);
            if (!Running) return;
            for (int i = 0; i < ActiveRobots; i++)
            {
                var r = robots[i];
                if (r.Parked) continue;
                if (decide) r.Decide(); else r.Repeat();
            }
            if (waiting.Count > 0) DoAssignments();

            var S = Settings;
            bool noProgress = Elapsed - lastProgressTime > S.deadlockSeconds;
            if (S.taskMode == TaskMode.OneShot)
            {
                bool allDone = true;
                for (int i = 0; i < ActiveRobots; i++) if (!robots[i].Parked) { allDone = false; break; }
                if (allDone) { End(true); return; }
                if (noProgress) { deadlock = true; End(false); return; }
            }
            else if (noProgress) deadlock = true;
            if (Elapsed >= S.episodeSeconds) End(false);
        }

        void End(bool success)
        {
            Running = false;
            var S = Settings;
            var row = Metrics(success);
            Record(row);
            if (S.evalMode || S.logTrainEpisodes) EvalLogger.Write(row);

            int unfinished = 0;
            for (int i = 0; i < ActiveRobots; i++) if (!robots[i].Parked) unfinished++;

            if (success) { group.AddGroupReward(0.5f); group.EndGroupEpisode(); }
            else group.GroupEpisodeInterrupted();

            if (master != null && master.gameObject.activeSelf)
            {
                if (S.taskMode == TaskMode.OneShot)
                {
                    master.AddReward(-0.5f * unfinished);
                    master.EndEpisode();
                }
                else master.EpisodeInterrupted();
                master.ClearRequest();
            }
            episodesRun++;
            StartEpisode();
        }

        void Idle()
        {
            Running = false;
            foreach (var r in robots) if (r.gameObject.activeSelf) r.gameObject.SetActive(false);
            if (master != null) master.gameObject.SetActive(false);
            finishedArenas++;
            Debug.Log($"[MAPFv2] Arena {arenaIndex} finished its evaluation episodes ({finishedArenas}/{arenaCount})");
            if (finishedArenas >= arenaCount)
            {
                EvalLogger.Close();
                Debug.Log("[MAPFv2] Evaluation complete: " + EvalLogger.LastPath);
#if UNITY_EDITOR
                UnityEditor.EditorApplication.isPlaying = false;
#else
                Application.Quit();
#endif
            }
        }

        // ------------------------------------------------------------------------------
        Dictionary<string, string> Metrics(bool success)
        {
            var S = Settings;
            float makespan = 0f, soc = 0f, path = 0f, wait = 0f, mean = 0f, sq = 0f;
            int cw = 0, co = 0;
            for (int i = 0; i < ActiveRobots; i++)
            {
                var r = robots[i];
                float arr = r.ArrivalTime >= 0 ? r.ArrivalTime : Elapsed;
                makespan = Mathf.Max(makespan, arr);
                soc += arr; path += r.PathLength; wait += r.WaitTime;
                cw += r.CollWall; co += r.CollObstacle;
                mean += r.GoalsDone; sq += r.GoalsDone * r.GoalsDone;
            }
            int n = Mathf.Max(1, ActiveRobots);
            mean /= n;
            float fairness = Mathf.Sqrt(Mathf.Max(0f, sq / n - mean * mean));
            bool oneShot = S.taskMode == TaskMode.OneShot;
            float wall = Time.realtimeSinceStartup - realStart;
            string F(float v) => v.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
            return new Dictionary<string, string>
            {
                ["condition"] = S.condition,
                ["git_commit"] = S.gitCommit,
                ["sim_seed"] = S.evalMode ? "" : S.SimSeedSource == "clock" ? "clock" : S.SimSeed.ToString(),
                ["eval_seed"] = S.eval_seed_string(),
                ["robot_model"] = S.robotModelName,
                ["master_model"] = S.masterModelName,
                ["arena"] = arenaIndex.ToString(),
                ["episode"] = S.evalMode ? evalIndex.ToString() : episodesRun.ToString(),
                ["split"] = S.evalMode ? (S.mapSplit == 1 ? "test" : "train") : "train",
                ["map_type"] = mapTypeUsed == MapType.Legacy ? $"Base{legacyMapUsed}" : mapTypeUsed.ToString(),
                ["map_seed"] = mapSeed.ToString(),
                ["grid_size"] = S.gridSize.ToString(),
                ["num_robots"] = ActiveRobots.ToString(),
                ["task_mode"] = S.taskMode.ToString(),
                ["assigner"] = S.assigner.ToString(),
                ["comm_mode"] = S.commMode.ToString(),
                ["dyn_obstacles"] = S.dynObstacles.ToString(),
                ["dyn_obstacle_speed"] = F(S.dynObstacleSpeed),
                ["action_noise"] = F(S.actionNoise),
                ["delay_prob"] = F(S.delayProb),
                ["success"] = oneShot ? (success ? "1" : "0") : "",
                ["goals_reached"] = goalsDone.ToString(),
                ["goals_total"] = (oneShot ? ActiveRobots : tasksCreated).ToString(),
                ["coll_robot"] = CollRobotPairs.ToString(),
                ["coll_wall"] = cw.ToString(),
                ["coll_obstacle"] = co.ToString(),
                ["steps"] = stepCount.ToString(),
                ["duration_s"] = F(Elapsed),
                ["makespan_s"] = oneShot ? F(makespan) : "",
                ["sum_of_costs_s"] = oneShot ? F(soc) : "",
                ["free_flow_soc_s"] = F(freeFlowSoc),
                ["path_length_m"] = F(path),
                ["wait_time_s"] = F(wait),
                ["deadlock"] = deadlock ? "1" : "0",
                ["throughput_per_min"] = F(goalsDone / Mathf.Max(1e-3f, Elapsed / 60f)),
                ["fairness_std"] = F(fairness),
                ["assign_cost"] = F(assignCost),
                ["assign_cost_opt"] = F(assignCostOpt),
                ["master_decisions"] = masterDecisions.ToString(),
                ["master_agree"] = masterDecisions > 0 ? F(masterAgree / (float)masterDecisions) : "",
                ["assign_ms"] = F(assignMs),
                ["comm_floats_per_read"] = Memory.Reads > 0 ? F(Memory.FloatsRead / (float)Memory.Reads) : "0",
                ["wall_ms_per_step"] = F(1000f * wall / Mathf.Max(1, stepCount)),
            };
        }

        void Record(Dictionary<string, string> m)
        {
            var sr = Academy.Instance.StatsRecorder;
            float P(string k) => float.TryParse(m[k], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0f;
            int n = Mathf.Max(1, ActiveRobots);
            float minutes = Mathf.Max(1e-3f, Elapsed / 60f);
            if (Settings.taskMode == TaskMode.OneShot)
            {
                sr.Add("MAPF/Success", P("success"));
                sr.Add("MAPF/Makespan (s)", P("makespan_s"));
                if (P("free_flow_soc_s") > 0) sr.Add("MAPF/SoC over free-flow", P("sum_of_costs_s") / P("free_flow_soc_s"));
            }
            else sr.Add("MAPF/Throughput (goals per min)", P("throughput_per_min"));
            sr.Add("MAPF/Goals reached share", P("goals_reached") / Mathf.Max(1f, P("goals_total")));
            sr.Add("MAPF/Robot collisions per robot-min", P("coll_robot") / (n * minutes));
            sr.Add("MAPF/Wall collisions per robot-min", P("coll_wall") / (n * minutes));
            sr.Add("MAPF/Deadlock", P("deadlock"));
            sr.Add("MAPF/Num robots", n);
            if (P("assign_cost_opt") > 0) sr.Add("MAPF/Assign cost over optimal", P("assign_cost") / P("assign_cost_opt"));
            if (masterDecisions > 0) sr.Add("Master/Agree with Hungarian", masterAgree / (float)masterDecisions);
        }

        static void Shuffle<T>(List<T> list, System.Random r)
        {
            for (int i = list.Count - 1; i > 0; i--) { int k = r.Next(i + 1); (list[i], list[k]) = (list[k], list[i]); }
        }
    }

    static class SettingsExt
    {
        public static string eval_seed_string(this MapfSettings s) => s.evalMode ? s.evalSeed.ToString() : "";
    }
}
