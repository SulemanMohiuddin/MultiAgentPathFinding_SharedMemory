using System;
using System.Collections.Generic;
using System.Globalization;
using Unity.MLAgents;
using UnityEngine;

namespace MapfV2
{
    public enum MapType { Warehouse = 0, Maze = 1, Rooms = 2, RandomObstacles = 3, Mixed = 4, Legacy = 5 }
    public enum TaskMode { OneShot = 0, Lifelong = 1 }
    public enum AssignerType { Random = 0, Greedy = 1, Hungarian = 2, Congestion = 3, LearnedMaster = 4 }
    public enum CommMode { None = 0, Positions = 1, PositionsAndIntent = 2 }

    /// <summary>
    /// One place for every experiment knob. Values come from, in increasing priority:
    /// the inspector, the trainer YAML (environment_parameters), and the command line
    /// of a standalone build (e.g. -assigner 2 -num_robots 4). Arenas call Refresh()
    /// at the start of every episode, so curriculum changes apply at episode boundaries.
    /// </summary>
    [DefaultExecutionOrder(-500)]
    public class MapfSettings : MonoBehaviour
    {
        public static MapfSettings Instance { get; private set; }

        [Header("Task")]
        public int numRobots = 2;
        public MapType mapType = MapType.Mixed;
        [Range(8, 24)] public int gridSize = 12;
        [Tooltip("Map Type = Legacy: number of the old maze prefab (Assets/Maps/MapN), imported as a fixed layout")]
        public int legacyMap = 5;
        [Range(0f, 0.4f)] public float obstacleDensity = 0.2f;
        public TaskMode taskMode = TaskMode.OneShot;
        [Tooltip("Lifelong mode: open tasks beyond one per robot")]
        public int extraTasks = 2;
        public float episodeSeconds = 60f;
        [Tooltip("One-shot: end the episode as a failure when no robot has made progress for this long")]
        public float deadlockSeconds = 12f;

        [Header("Coordination")]
        public AssignerType assigner = AssignerType.Random;
        public CommMode commMode = CommMode.PositionsAndIntent;
        [Range(1, 4)] public int intentHorizon = 4;
        public float commRange = 8f;
        [Tooltip("Robots observe the direction of the next cells of their grid shortest path")]
        public bool guidance = true;

        [Header("Robustness knobs")]
        public int dynObstacles = 0;
        public float dynObstacleSpeed = 1f;
        [Range(0f, 1f)] public float actionNoise = 0f;
        [Range(0f, 1f)] public float delayProb = 0f;
        public int delayDecisions = 10;

        [Header("Evaluation (no trainer connected)")]
        public bool evalMode = false;
        public int evalSeed = 0;
        public int evalEpisodes = 200;
        [Tooltip("0 = training maps, 1 = held-out test maps")]
        public int mapSplit = 1;
        public string condition = "dev";
        public bool logTrainEpisodes = false;
        public float evalTimeScale = 20f;

        [Header("Frozen models (names from the Model Library)")]
        public string robotModelName = "";
        public string masterModelName = "";
        [Tooltip("Set by mapf_tools/run_eval.ps1 (-git_commit); recorded in every CSV row")]
        public string gitCommit = "";

        public const int MaxRobots = 16;

        // ---- resolution -------------------------------------------------------
        readonly Dictionary<string, string> cli = new Dictionary<string, string>();
        Dictionary<string, float> defaults;

        void Awake()
        {
            Instance = this;
            ParseCommandLine();
            defaults = Snapshot();
            // With a trainer connected, evaluation mode is off unless the YAML asks for it.
            if (Academy.Instance.IsCommunicatorOn) defaults["eval_mode"] = 0;
            ResolveSimSeed();
            condition = condition.Trim();
            ApplyStrings();
            Refresh();
            if (evalMode && !Academy.Instance.IsCommunicatorOn)
            {
                Time.timeScale = evalTimeScale;
                Application.targetFrameRate = -1;
                QualitySettings.vSyncCount = 0;
            }
        }

        // ---- simulation seed ----------------------------------------------------
        /// <summary>
        /// Seed of the simulation's own randomness during training: map choice, spawn points, goals,
        /// moving obstacles and robot faults. With a trainer connected it is the seed ML-Agents gives this
        /// environment copy (mlagents-learn --seed S gives copy k the seed S + k). "-sim_seed N" overrides it.
        /// Without either (Play in the editor with no trainer) it falls back to the clock.
        /// </summary>
        public int SimSeed { get; private set; }
        /// <summary>Where SimSeed came from: "trainer", "command line" or "clock" (not reproducible).</summary>
        public string SimSeedSource { get; private set; } = "clock";

        void ResolveSimSeed()
        {
            if (cli.TryGetValue("sim_seed", out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s))
            {
                SimSeed = s; SimSeedSource = "command line";
            }
            else if (Academy.Instance.IsCommunicatorOn)
            {
                // The Academy stores the trainer's seed in a private field (and seeds UnityEngine.Random with it).
                var f = typeof(Academy).GetField("m_InferenceSeed",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                SimSeed = f != null ? (int)f.GetValue(Academy.Instance)
                                    : UnityEngine.Random.Range(int.MinValue, int.MaxValue);
                SimSeedSource = "trainer";
            }
            else
            {
                SimSeed = Environment.TickCount; SimSeedSource = "clock";
            }
            Debug.Log($"[MAPFv2] Simulation seed {SimSeed} ({SimSeedSource})");
        }

        /// <summary>Deterministic mix of several integers into one seed (stable across runs and platforms).</summary>
        public static int MixSeed(params int[] values)
        {
            unchecked
            {
                uint h = 2166136261u;
                foreach (var v in values)
                {
                    uint x = (uint)v;
                    for (int b = 0; b < 4; b++) { h ^= (x & 0xFF); h *= 16777619u; x >>= 8; }
                }
                h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12;
                return (int)(h & 0x7FFFFFFF);
            }
        }

        void ParseCommandLine()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i].StartsWith("-") && !args[i + 1].StartsWith("-"))
                    cli[args[i].TrimStart('-').ToLowerInvariant()] = args[i + 1];
            foreach (var a in args)
                if (a == "-mapf_eval") cli["eval_mode"] = "1";
        }

        Dictionary<string, float> Snapshot() => new Dictionary<string, float>
        {
            ["num_robots"] = numRobots, ["map_type"] = (int)mapType, ["grid_size"] = gridSize, ["legacy_map"] = legacyMap,
            ["obstacle_density"] = obstacleDensity, ["task_mode"] = (int)taskMode, ["extra_tasks"] = extraTasks,
            ["episode_seconds"] = episodeSeconds, ["deadlock_seconds"] = deadlockSeconds,
            ["assigner"] = (int)assigner, ["comm_mode"] = (int)commMode, ["intent_horizon"] = intentHorizon,
            ["comm_range"] = commRange, ["guidance"] = guidance ? 1 : 0,
            ["dyn_obstacles"] = dynObstacles, ["dyn_obstacle_speed"] = dynObstacleSpeed,
            ["action_noise"] = actionNoise, ["delay_prob"] = delayProb, ["delay_decisions"] = delayDecisions,
            ["eval_mode"] = evalMode ? 1 : 0, ["eval_seed"] = evalSeed, ["eval_episodes"] = evalEpisodes,
            ["map_split"] = mapSplit, ["log_train_episodes"] = logTrainEpisodes ? 1 : 0,
            ["eval_time_scale"] = evalTimeScale,
        };

        float Get(string key)
        {
            float v = defaults[key];
            if (Academy.IsInitialized) v = Academy.Instance.EnvironmentParameters.GetWithDefault(key, v);
            if (cli.TryGetValue(key, out var s) &&
                float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var c)) v = c;
            return v;
        }

        void ApplyStrings()
        {
            if (cli.TryGetValue("condition", out var c)) condition = c.Trim();
            if (cli.TryGetValue("robot_model", out var r)) robotModelName = r;
            if (cli.TryGetValue("master_model", out var m)) masterModelName = m;
            if (cli.TryGetValue("git_commit", out var g)) gitCommit = g.Trim();
        }

        /// <summary>Re-reads every numeric knob. Called by each arena at episode start.</summary>
        public void Refresh()
        {
            numRobots = Mathf.Clamp(Mathf.RoundToInt(Get("num_robots")), 1, MaxRobots);
            mapType = (MapType)Mathf.Clamp(Mathf.RoundToInt(Get("map_type")), 0, 5);
            legacyMap = Mathf.Clamp(Mathf.RoundToInt(Get("legacy_map")), 0, 99); // 0 = a different base map each episode
            gridSize = Mathf.Clamp(Mathf.RoundToInt(Get("grid_size")), 8, 24);
            obstacleDensity = Mathf.Clamp(Get("obstacle_density"), 0f, 0.4f);
            taskMode = (TaskMode)Mathf.Clamp(Mathf.RoundToInt(Get("task_mode")), 0, 1);
            extraTasks = Mathf.Max(0, Mathf.RoundToInt(Get("extra_tasks")));
            episodeSeconds = Mathf.Max(5f, Get("episode_seconds"));
            deadlockSeconds = Mathf.Max(2f, Get("deadlock_seconds"));
            assigner = (AssignerType)Mathf.Clamp(Mathf.RoundToInt(Get("assigner")), 0, 4);
            commMode = (CommMode)Mathf.Clamp(Mathf.RoundToInt(Get("comm_mode")), 0, 2);
            intentHorizon = Mathf.Clamp(Mathf.RoundToInt(Get("intent_horizon")), 1, RobotAgent.MaxIntent);
            commRange = Mathf.Max(1f, Get("comm_range"));
            guidance = Get("guidance") > 0.5f;
            dynObstacles = Mathf.Clamp(Mathf.RoundToInt(Get("dyn_obstacles")), 0, Arena.MaxDynObstacles);
            dynObstacleSpeed = Mathf.Max(0f, Get("dyn_obstacle_speed"));
            actionNoise = Mathf.Clamp01(Get("action_noise"));
            delayProb = Mathf.Clamp01(Get("delay_prob"));
            delayDecisions = Mathf.Max(1, Mathf.RoundToInt(Get("delay_decisions")));
            evalMode = Get("eval_mode") > 0.5f;
            evalSeed = Mathf.RoundToInt(Get("eval_seed"));
            evalEpisodes = Mathf.Max(1, Mathf.RoundToInt(Get("eval_episodes")));
            mapSplit = Mathf.Clamp(Mathf.RoundToInt(Get("map_split")), 0, 1);
            logTrainEpisodes = Get("log_train_episodes") > 0.5f;
            evalTimeScale = Mathf.Max(1f, Get("eval_time_scale"));
        }
    }
}
