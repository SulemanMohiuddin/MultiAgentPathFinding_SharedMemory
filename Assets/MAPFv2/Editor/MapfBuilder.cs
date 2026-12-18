using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Barracuda;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Policies;
using Unity.MLAgents.Sensors;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace MapfV2.EditorTools
{
    /// <summary>
    /// Tools > MAPF v2: builds the experiment scene, imports trained models from results/,
    /// freezes robots for master training, and makes a standalone build for headless runs.
    /// </summary>
    public static class MapfBuilder
    {
        const string Root = "Assets/MAPFv2";
        const string MatDir = Root + "/Materials";
        const string ModelDir = Root + "/Models";
        const string ScenePath = Root + "/Scenes/MAPFv2.unity";
        const int TrainingArenas = 8;
        const int GoalMarkers = 24;
        const float ArenaSpacing = 45f;

        [MenuItem("Tools/MAPF v2/Build Scene (8 training arenas)")]
        public static void BuildTraining() => Build(TrainingArenas);

        [MenuItem("Tools/MAPF v2/Build Scene (1 arena, for viewing)")]
        public static void BuildSingle() => Build(1);

        static void Build(int arenas)
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            Folder("Assets", "MAPFv2"); Folder(Root, "Materials"); Folder(Root, "Scenes"); Folder(Root, "Models");
            Tag(Arena.WallTag); Tag(Arena.RobotTag); Tag(Arena.ObstacleTag);
            PlayerSettings.runInBackground = true;

            var wall = Mat("Wall", new Color(0.22f, 0.24f, 0.28f));
            var floorM = Mat("Floor", new Color(0.86f, 0.86f, 0.83f));
            var goalGrey = Mat("Goal Unassigned", new Color(0.55f, 0.55f, 0.55f));
            var obstacleM = Mat("Dynamic Obstacle", new Color(1f, 0.45f, 0.05f));
            var nose = Mat("Robot Nose", new Color(0.1f, 0.1f, 0.1f));
            var robotMats = new List<Material>();
            for (int i = 0; i < MapfSettings.MaxRobots; i++)
                robotMats.Add(Mat($"Robot {i}", Color.HSVToRGB((i * 0.61803f) % 1f, 0.75f, 0.95f)));

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var light = new GameObject("Sun").AddComponent<Light>();
            light.type = LightType.Directional; light.intensity = 1.1f;
            light.transform.rotation = Quaternion.Euler(55f, -30f, 0f);

            var cam = new GameObject("Overview Camera").AddComponent<Camera>();
            cam.tag = "MainCamera";
            cam.transform.position = new Vector3(0f, 32f, -14f);
            cam.transform.rotation = Quaternion.Euler(68f, 0f, 0f);
            cam.backgroundColor = new Color(0.12f, 0.13f, 0.15f); cam.clearFlags = CameraClearFlags.SolidColor;

            var settingsGo = new GameObject("MAPF Settings");
            settingsGo.AddComponent<MapfSettings>();
            var lib = settingsGo.AddComponent<ModelLibrary>();
            FillLibrary(lib);

            for (int a = 0; a < arenas; a++)
                BuildArena(a, new Vector3(a * ArenaSpacing, 0f, 0f), wall, floorM, goalGrey, obstacleM, nose, robotMats);

            EditorSceneManager.SaveScene(scene, ScenePath);
            AddToBuildSettings(ScenePath);
            Debug.Log($"[MAPFv2] Built {ScenePath} with {arenas} arena(s)");
        }

        static void BuildArena(int index, Vector3 pos, Material wall, Material floorM, Material goalGrey, Material obstacleM,
                               Material noseM, List<Material> robotMats)
        {
            var root = new GameObject($"Arena {index}");
            root.transform.position = pos;
            var arena = root.AddComponent<Arena>();
            arena.arenaIndex = index;
            arena.wallMaterial = wall;
            arena.unassignedGoalMaterial = goalGrey;
            arena.robotMaterials = robotMats;

            var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
            floor.name = "Floor";
            floor.transform.SetParent(root.transform, false);
            floor.transform.localScale = new Vector3(1.8f, 1f, 1.8f);
            floor.GetComponent<Renderer>().sharedMaterial = floorM;
            arena.floor = floor.transform;

            var walls = new GameObject("Walls");
            walls.transform.SetParent(root.transform, false);
            arena.wallRoot = walls.transform;

            for (int i = 0; i < MapfSettings.MaxRobots; i++)
                arena.robots.Add(BuildRobot(root.transform, i, robotMats[i], noseM));

            var masterGo = new GameObject("Master");
            masterGo.transform.SetParent(root.transform, false);
            var master = masterGo.AddComponent<MasterAgent>();
            master.MaxStep = 0;
            var mbp = masterGo.GetComponent<BehaviorParameters>();
            mbp.BehaviorName = MasterAgent.BehaviorNameConst;
            mbp.BrainParameters.VectorObservationSize = MasterAgent.ObservationSize;
            mbp.BrainParameters.NumStackedVectorObservations = 1;
            mbp.BrainParameters.ActionSpec = ActionSpec.MakeDiscrete(MasterAgent.MaxCandidates);
            masterGo.SetActive(false);
            arena.master = master;

            for (int i = 0; i < GoalMarkers; i++)
            {
                var g = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                g.name = $"Goal {i}";
                Object.DestroyImmediate(g.GetComponent<Collider>());
                g.transform.SetParent(root.transform, false);
                g.transform.localScale = new Vector3(0.9f, 0.02f, 0.9f);
                var r = g.GetComponent<Renderer>(); r.sharedMaterial = goalGrey;
                g.SetActive(false);
                arena.goalMarkers.Add(r);
            }

            for (int i = 0; i < Arena.MaxDynObstacles; i++)
            {
                var o = GameObject.CreatePrimitive(PrimitiveType.Cube);
                o.name = $"Moving Obstacle {i}";
                o.tag = Arena.ObstacleTag;
                o.transform.SetParent(root.transform, false);
                o.transform.localScale = new Vector3(0.8f, 0.8f, 0.8f);
                o.GetComponent<Renderer>().sharedMaterial = obstacleM;
                var rb = o.AddComponent<Rigidbody>(); rb.isKinematic = true;
                arena.obstacles.Add(o.AddComponent<DynamicObstacle>());
                o.SetActive(false);
            }
        }

        static RobotAgent BuildRobot(Transform parent, int i, Material body, Material noseM)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            go.name = $"Robot {i}";
            go.tag = Arena.RobotTag;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(i * 1.2f, 0.5f, 0f);
            go.transform.localScale = new Vector3(0.7f, 0.5f, 0.7f); // radius 0.35 m, height 1 m
            go.GetComponent<Renderer>().sharedMaterial = body;

            var noseGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
            noseGo.name = "Heading";
            Object.DestroyImmediate(noseGo.GetComponent<Collider>());
            noseGo.transform.SetParent(go.transform, false);
            noseGo.transform.localPosition = new Vector3(0f, 0.5f, 0.45f);
            noseGo.transform.localScale = new Vector3(0.3f, 0.3f, 0.3f);
            noseGo.GetComponent<Renderer>().sharedMaterial = noseM;

            var rb = go.AddComponent<Rigidbody>();
            rb.mass = 10f; rb.drag = 0f; rb.angularDrag = 0f; rb.useGravity = false;
            rb.constraints = RigidbodyConstraints.FreezePositionY | RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationZ;
            rb.collisionDetectionMode = CollisionDetectionMode.Continuous;

            var agent = go.AddComponent<RobotAgent>();
            agent.index = i;
            agent.MaxStep = 0;
            var bp = go.GetComponent<BehaviorParameters>();
            bp.BehaviorName = RobotAgent.BehaviorNameConst;
            bp.BrainParameters.VectorObservationSize = RobotAgent.VectorObsSize;
            bp.BrainParameters.NumStackedVectorObservations = 1;
            bp.BrainParameters.ActionSpec = ActionSpec.MakeDiscrete(3, 3);

            var rays = go.AddComponent<RayPerceptionSensorComponent3D>();
            rays.SensorName = "RobotRays";
            rays.DetectableTags = new List<string> { Arena.WallTag, Arena.RobotTag, Arena.ObstacleTag };
            rays.RaysPerDirection = 6;    // 13 rays, every 30 degrees, full circle
            rays.MaxRayDegrees = 180f;
            rays.SphereCastRadius = 0.15f;
            rays.RayLength = 6f;
            rays.StartVerticalOffset = 0f;
            rays.EndVerticalOffset = 0f;
            rays.ObservationStacks = 1;

            var buf = go.AddComponent<BufferSensorComponent>();
            buf.SensorName = "NeighbourSlots";
            buf.ObservableSize = RobotAgent.NeighbourSize;
            buf.MaxNumObservables = RobotAgent.MaxNeighbours;
            return agent;
        }

        // ---------------------------------------------------------------- models
        [MenuItem("Tools/MAPF v2/Import Trained Models from results")]
        public static void ImportModels()
        {
            Folder("Assets", "MAPFv2"); Folder(Root, "Models");
            var results = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "results"));
            int n = 0;
            if (Directory.Exists(results))
                foreach (var dir in Directory.GetDirectories(results))
                {
                    string run = Path.GetFileName(dir);
                    foreach (var b in new[] { RobotAgent.BehaviorNameConst, MasterAgent.BehaviorNameConst })
                    {
                        var src = Path.Combine(dir, b + ".onnx");
                        if (!File.Exists(src)) continue;
                        var dst = $"{ModelDir}/{run}_{b}.onnx";
                        File.Copy(src, Path.GetFullPath(Path.Combine(Application.dataPath, "..", dst)), true);
                        n++;
                    }
                }
            AssetDatabase.Refresh();
            var lib = Object.FindObjectOfType<ModelLibrary>();
            if (lib != null) { FillLibrary(lib); EditorSceneManager.MarkSceneDirty(lib.gameObject.scene); }
            Debug.Log($"[MAPFv2] Imported {n} model(s) into {ModelDir}. Save the scene to keep the library.");
        }

        static void FillLibrary(ModelLibrary lib)
        {
            lib.models.Clear();
            foreach (var guid in AssetDatabase.FindAssets("t:NNModel", new[] { ModelDir }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                lib.models.Add(new ModelLibrary.Entry
                {
                    name = Path.GetFileNameWithoutExtension(path),
                    model = AssetDatabase.LoadAssetAtPath<NNModel>(path)
                });
            }
            EditorUtility.SetDirty(lib);
        }

        /// <summary>
        /// For the command line: opens the scene, imports every results/&lt;run&gt;/Robot.onnx and Master.onnx,
        /// saves the scene and builds the player. Exits with code 1 if the build fails.
        ///   Unity.exe -batchmode -quit -projectPath . -executeMethod MapfV2.EditorTools.MapfBuilder.ImportModelsAndBuild
        /// </summary>
        public static void ImportModelsAndBuild()
        {
            var scene = EditorSceneManager.OpenScene(ScenePath);
            ImportModels();
            EditorSceneManager.SaveScene(scene);
            var lib = Object.FindObjectOfType<ModelLibrary>();
            Debug.Log($"[MAPFv2] Model library: {string.Join(", ", lib.models.Select(m => m.name))}");
            var outDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Builds", "MAPFv2"));
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = Path.Combine(outDir, "MAPFv2.exe"),
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None,
            });
            Debug.Log($"[MAPFv2] Player build: {report.summary.result}, {report.summary.totalErrors} error(s) -> {outDir}");
            if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded) EditorApplication.Exit(1);
        }

        [MenuItem("Tools/MAPF v2/Build Player (Windows, for --num-envs and evaluation)")]
        public static void BuildPlayer()
        {
            var outDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Builds", "MAPFv2"));
            Directory.CreateDirectory(outDir);
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = Path.Combine(outDir, "MAPFv2.exe"),
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None,
            });
            Debug.Log($"[MAPFv2] Player build: {report.summary.result}, {report.summary.totalErrors} error(s) -> {outDir}");
        }

        // ---------------------------------------------------------------- old maps
        const float NewRobotDiameter = 0.7f;
        const float LegacyCell = NewRobotDiameter / 4f; // a quarter robot width per cell (planning only), in new metres

        /// <summary>
        /// The six base maps of the original study, named in the order of the results folders
        /// (Dynamic Env, Map 2 ... Map 6). The source prefab names do not follow that order, so the
        /// mapping was made from the pictures of each map.
        /// </summary>
        static readonly (string name, string prefab)[] BaseMaps =
        {
            ("Map1", "Assets/Prefabs/env 1.prefab"), // empty room with one moving block ("Dynamic Env")
            ("Map2", "Assets/Maps/Map2.prefab"),     // thin-wall maze
            ("Map3", "Assets/Maps/Map5.prefab"),     // blocky maze
            ("Map4", "Assets/Maps/Map3.prefab"),     // scattered blocks
            ("Map5", "Assets/Maps/Map6.prefab"),     // zig-zag corridor
            ("Map6", "Assets/Maps/Map4.prefab"),     // grid of rooms
        };

        /// <summary>
        /// Rasterises the six base maps into fixed layouts for Map Type = Legacy (Resources/MapfLegacyMaps/MapN.txt).
        /// The layout is scaled so that the old robot-to-corridor proportions are kept for the new 0.7 m robots.
        /// Moving blocks (MovingObs1) become 'mover' lines instead of walls.
        /// </summary>
        [MenuItem("Tools/MAPF v2/Import Old Maps as Fixed Layouts")]
        public static void ImportOldMaps()
        {
            Folder("Assets", "MAPFv2"); Folder(Root, "Resources"); Folder(Root + "/Resources", "MapfLegacyMaps");
            foreach (var old in AssetDatabase.FindAssets("t:TextAsset", new[] { Root + "/Resources/MapfLegacyMaps" }))
                AssetDatabase.DeleteAsset(AssetDatabase.GUIDToAssetPath(old));
            float oldDiam = OldRobotDiameter();
            float scale = NewRobotDiameter / oldDiam;
            float res = LegacyCell / scale; // old metres per cell
            const float OldRobotSpeed = 4f, NewRobotSpeed = 2f; // moving blocks keep their speed relative to the robots
            int done = 0;
            foreach (var (name, path) in BaseMaps)
            {
                if (!File.Exists(Path.GetFullPath(Path.Combine(Application.dataPath, "..", path))))
                { Debug.LogWarning($"[MAPFv2] {name}: {path} not found, skipped"); continue; }
                var root = PrefabUtility.LoadPrefabContents(path);
                try
                {
                    var boxes = new List<BoxCollider>();
                    var movers = new List<(BoxCollider box, Vector3 a, Vector3 b, float speed)>();
                    foreach (var bc in root.GetComponentsInChildren<BoxCollider>(true))
                    {
                        var go = bc.gameObject;
                        bool isWall = go.CompareTag("walls") || go.name.ToLowerInvariant().Contains("wall");
                        if (!isWall) continue;
                        var mov = go.GetComponent("MovingObs1") as MonoBehaviour;
                        if (mov != null)
                        {
                            var so = new SerializedObject(mov);
                            var pa = so.FindProperty("pointA").objectReferenceValue as Transform;
                            var pb = so.FindProperty("pointB").objectReferenceValue as Transform;
                            float sp = so.FindProperty("speed").floatValue;
                            if (pa != null && pb != null) movers.Add((bc, pa.position, pb.position, sp));
                            continue;
                        }
                        boxes.Add(bc); // the old walls are triggers (OnTriggerEnter)
                    }
                    if (boxes.Count == 0) { Debug.LogWarning($"[MAPFv2] {name}: no wall colliders, skipped"); continue; }

                    float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
                    foreach (var bc in boxes)
                        for (int c = 0; c < 8; c++)
                        {
                            var corner = bc.center + Vector3.Scale(bc.size * 0.5f,
                                new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1));
                            var w = bc.transform.TransformPoint(corner);
                            minX = Mathf.Min(minX, w.x); maxX = Mathf.Max(maxX, w.x);
                            minZ = Mathf.Min(minZ, w.z); maxZ = Mathf.Max(maxZ, w.z);
                        }
                    int W = Mathf.CeilToInt((maxX - minX) / res) + 2, H = Mathf.CeilToInt((maxZ - minZ) / res) + 2;
                    var blocked = new bool[W, H];
                    int wallCells = 0;
                    for (int x = 0; x < W; x++)
                        for (int y = 0; y < H; y++)
                        {
                            if (x == 0 || y == 0 || x == W - 1 || y == H - 1) { blocked[x, y] = true; wallCells++; continue; }
                            float cx0 = minX + (x - 1) * res, cz0 = minZ + (y - 1) * res;
                            int hits = 0;
                            for (int sx = 0; sx < 4; sx++)
                                for (int sz = 0; sz < 4; sz++)
                                {
                                    var p = new Vector3(cx0 + (sx + 0.5f) * res / 4f, 0f, cz0 + (sz + 0.5f) * res / 4f);
                                    foreach (var bc in boxes)
                                    {
                                        var wp = new Vector3(p.x, bc.transform.TransformPoint(bc.center).y, p.z);
                                        var l = bc.transform.InverseTransformPoint(wp) - bc.center;
                                        if (Mathf.Abs(l.x) <= bc.size.x * 0.5f && Mathf.Abs(l.z) <= bc.size.z * 0.5f) { hits++; break; }
                                    }
                                }
                            bool hit = hits >= 4; // a cell is wall when at least a quarter of it is covered
                            blocked[x, y] = hit;
                            if (hit) wallCells++;
                        }
                    var inv = System.Globalization.CultureInfo.InvariantCulture;
                    var sb = new System.Text.StringBuilder();
                    sb.AppendLine("cell=" + LegacyCell.ToString(inv));
                    // original wall boxes in arena-local metres (grid centre = arena origin), scaled to the new robots
                    float cxOld = minX + ((W - 1) * 0.5f - 0.5f) * res, czOld = minZ + ((H - 1) * 0.5f - 0.5f) * res;
                    foreach (var bc in boxes)
                    {
                        var c = bc.transform.TransformPoint(bc.center);
                        var ls = bc.transform.lossyScale;
                        float sx = Mathf.Abs(bc.size.x * ls.x) * scale, sz = Mathf.Abs(bc.size.z * ls.z) * scale;
                        float yaw = bc.transform.rotation.eulerAngles.y;
                        sb.AppendLine("box=" + string.Join(",", new[] { (c.x - cxOld) * scale, (c.z - czOld) * scale, sx, sz, yaw }
                            .Select(v => v.ToString("0.####", inv))));
                    }
                    for (int r = 0; r < H; r++)
                    {
                        int y = H - 1 - r;
                        for (int x = 0; x < W; x++) sb.Append(blocked[x, y] ? '#' : '.');
                        sb.AppendLine();
                    }
                    foreach (var m in movers)
                    {
                        var ls = m.box.transform.lossyScale;
                        float sx = Mathf.Abs(m.box.size.x * ls.x) * scale, sz = Mathf.Abs(m.box.size.z * ls.z) * scale;
                        float yaw = m.box.transform.rotation.eulerAngles.y;
                        float speed = m.speed * NewRobotSpeed / OldRobotSpeed;
                        sb.AppendLine("mover=" + string.Join(",", new[] { (m.a.x - cxOld) * scale, (m.a.z - czOld) * scale,
                            (m.b.x - cxOld) * scale, (m.b.z - czOld) * scale, sx, sz, yaw, speed }.Select(v => v.ToString("0.####", inv))));
                    }
                    var outPath = $"{Root}/Resources/MapfLegacyMaps/{name}.txt";
                    File.WriteAllText(Path.GetFullPath(Path.Combine(Application.dataPath, "..", outPath)), sb.ToString());
                    var g = new GridMap(blocked, LegacyCell);
                    Debug.Log($"[MAPFv2] {name} (from {Path.GetFileNameWithoutExtension(path)}): {boxes.Count} walls, {movers.Count} moving, {W}x{H} cells of {LegacyCell} m " +
                              $"(old extent {maxX - minX:0.0} x {maxZ - minZ:0.0} m), {g.Free.Count} free cells after robot-width inflation");
                    done++;
                }
                finally { PrefabUtility.UnloadPrefabContents(root); }
            }
            AssetDatabase.Refresh();
            Debug.Log($"[MAPFv2] Imported {done} old map(s); old robot diameter {oldDiam:0.00} m -> scale x{scale:0.00}");
        }

        static float OldRobotDiameter()
        {
            const string envPrefab = "Assets/Prefabs/env 1.prefab";
            float d = 0f;
            if (File.Exists(Path.GetFullPath(Path.Combine(Application.dataPath, "..", envPrefab))))
            {
                var root = PrefabUtility.LoadPrefabContents(envPrefab);
                try
                {
                    foreach (var t in root.GetComponentsInChildren<Transform>(true))
                    {
                        if (t.name != "Agent") continue;
                        var r = t.GetComponent<Renderer>();
                        if (r != null) d = Mathf.Max(r.bounds.size.x, r.bounds.size.z);
                        if (d <= 0f) d = Mathf.Max(t.lossyScale.x, t.lossyScale.z);
                        break;
                    }
                }
                finally { PrefabUtility.UnloadPrefabContents(root); }
            }
            if (d <= 0.05f) { Debug.LogWarning("[MAPFv2] Old robot size not found, assuming 0.7 m"); d = 0.7f; }
            return d;
        }

        // ---------------------------------------------------------------- helpers
        static Material Mat(string name, Color c)
        {
            string path = $"{MatDir}/{name}.mat";
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m == null) { m = new Material(shader); AssetDatabase.CreateAsset(m, path); }
            m.SetColor("_BaseColor", c); m.SetColor("_Color", c);
            EditorUtility.SetDirty(m);
            return m;
        }

        static void Folder(string parent, string name)
        {
            if (!AssetDatabase.IsValidFolder($"{parent}/{name}")) AssetDatabase.CreateFolder(parent, name);
        }

        static void Tag(string tag)
        {
            var asset = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0];
            var so = new SerializedObject(asset);
            var tags = so.FindProperty("tags");
            for (int i = 0; i < tags.arraySize; i++)
                if (tags.GetArrayElementAtIndex(i).stringValue == tag) return;
            tags.InsertArrayElementAtIndex(tags.arraySize);
            tags.GetArrayElementAtIndex(tags.arraySize - 1).stringValue = tag;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        static void AddToBuildSettings(string path)
        {
            var scenes = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            if (scenes.Exists(s => s.path == path)) return;
            scenes.Add(new EditorBuildSettingsScene(path, true));
            EditorBuildSettings.scenes = scenes.ToArray();
        }
    }
}
