using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Policies;
using Unity.MLAgents.Sensors;

namespace CityTraffic.EditorTools
{
    /// <summary>
    /// Tools > City Traffic > Build City Scene
    /// Generates a complete city: road grid with lanes and stop lines, traffic lights, speed-limit
    /// signs, sidewalks, buildings, trees, a control-centre tower holding the master agent,
    /// 3 ML car agents, NPC traffic and road-block prefabs. Saved to Assets/CityTraffic/Scenes.
    /// </summary>
    public static class CityBuilder
    {
        const string Root = "Assets/CityTraffic";
        const string MatDir = Root + "/Materials";
        const string PrefabDir = Root + "/Prefabs";
        const string SceneDir = Root + "/Scenes";
        const string ScenePath = SceneDir + "/CityTraffic.unity";

        const int Grid = 4;              // intersections per side
        const float Block = 70f;         // distance between intersections
        const float RoadWidth = 9f;      // 2 lanes of 4.5 m
        const float LaneOffset = 2.25f;
        const float LaneWidth = 4.5f;

        // Training environments: identical copies of the city, side by side, all feeding the same brains.
        const int TrainingEnvCount = 10;
        const int EnvColumns = 5;
        const float EnvSpacing = 520f;   // = ground size, so the grass fields join up

        static readonly string[] RowNames = { "South Road", "Main Avenue", "Park Avenue", "North Road" };
        static readonly float[] RowLimits = { 50f, 60f, 50f, 50f };
        static readonly string[] ColNames = { "West Road", "Market Street", "School Street", "East Road" };
        static readonly float[] ColLimits = { 50f, 40f, 30f, 50f };

        static Material asphalt, grass, sidewalk, plaza, lineWhite, lineYellow, statusBlocked, statusCongested;
        static Material poleGrey, housingBlack, signRed, signWhite, trunk, leaves, glass, darkTrim, headlight;
        static Material redOn, redOff, yellowOn, yellowOff, greenOn, greenOff, brakeOn, brakeOff;
        static Material barrierRed, barrierWhite, coneOrange, towerMat, towerGlass;
        static Material[] buildingMats;
        static Font font;

        [MenuItem("Tools/City Traffic/Build City Scene (10 training environments)")]
        public static void Build() => BuildScene(TrainingEnvCount);

        [MenuItem("Tools/City Traffic/Build City Scene (single environment)")]
        public static void BuildSingle() => BuildScene(1);

        static void BuildScene(int envCount)
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

            EnsureFolder("Assets", "CityTraffic");
            EnsureFolder(Root, "Materials");
            EnsureFolder(Root, "Prefabs");
            EnsureFolder(Root, "Scenes");
            EnsureTag(CityTags.Car);
            EnsureTag(CityTags.Obstacle);
            EnsureTag(CityTags.Building);
            EnsureTag(CityTags.Prop);
            // Keep simulating when Unity loses focus, otherwise mlagents-learn times out.
            PlayerSettings.runInBackground = true;
            CreateMaterials();
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

            var rng = new System.Random(12345);
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // ---------------------------------------------------------------- Lighting
            var sun = new GameObject("Sun").AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 1.2f;
            sun.shadows = LightShadows.Soft;
            sun.transform.rotation = Quaternion.Euler(50f, -35f, 0f);
            RenderSettings.sun = sun;
            RenderSettings.skybox = AssetDatabase.GetBuiltinExtraResource<Material>("Default-Skybox.mat");
            RenderSettings.ambientMode = AmbientMode.Skybox;

            // ---------------------------------------------------------------- City + road network
            // Everything that belongs to one environment lives under this root, so it can be cloned.
            var envRoot = new GameObject("Environment 1");
            var city = new GameObject("City");
            city.transform.SetParent(envRoot.transform, false);
            var network = city.AddComponent<RoadNetwork>();
            network.laneOffset = LaneOffset;
            network.laneWidth = LaneWidth;

            float origin = -(Grid - 1) * Block * 0.5f;
            float extent = (Grid - 1) * Block + RoadWidth;

            var ground = Box("Ground", city.transform, new Vector3(0f, -0.05f, 0f), new Vector3(extent + 300f, 0.1f, extent + 300f), grass, true);
            ground.isStatic = true;

            var roadsRoot = new GameObject("Roads").transform; roadsRoot.SetParent(city.transform);
            var nodesRoot = new GameObject("Intersections").transform; nodesRoot.SetParent(city.transform);
            var blocksRoot = new GameObject("Blocks").transform; blocksRoot.SetParent(city.transform);
            var propsRoot = new GameObject("Props").transform; propsRoot.SetParent(city.transform);

            // Intersections
            var nodes = new Intersection[Grid, Grid];
            for (int i = 0; i < Grid; i++)
            for (int j = 0; j < Grid; j++)
            {
                Vector3 p = new Vector3(origin + i * Block, 0f, origin + j * Block);
                var go = Box($"Intersection {i}-{j}", nodesRoot, p, new Vector3(RoadWidth, 0.1f, RoadWidth), asphalt, true);
                var node = go.AddComponent<Intersection>();
                node.size = RoadWidth;
                nodes[i, j] = node;
            }

            // Road segments
            for (int j = 0; j < Grid; j++)
            for (int i = 0; i < Grid - 1; i++)
                CreateRoad(roadsRoot, propsRoot, nodes[i, j], nodes[i + 1, j], $"{RowNames[j]} #{i + 1}", RowLimits[j]);
            for (int i = 0; i < Grid; i++)
            for (int j = 0; j < Grid - 1; j++)
                CreateRoad(roadsRoot, propsRoot, nodes[i, j], nodes[i, j + 1], $"{ColNames[i]} #{j + 1}", ColLimits[i]);

            // Traffic lights
            foreach (var node in nodes) CreateTrafficLight(node);

            // Blocks, buildings, trees, control centre
            int centre = (Grid - 1) / 2;
            Transform masterTransform = null;
            for (int bi = 0; bi < Grid - 1; bi++)
            for (int bj = 0; bj < Grid - 1; bj++)
            {
                Vector3 c = new Vector3(origin + (bi + 0.5f) * Block, 0f, origin + (bj + 0.5f) * Block);
                bool isCentre = bi == centre && bj == centre;
                var t = CreateBlock(blocksRoot, c, isCentre, rng);
                if (isCentre) masterTransform = t;
            }
            CreateOuterSidewalks(blocksRoot, extent);

            // ---------------------------------------------------------------- Prefabs
            var npcPrefab = CreateNpcPrefab();
            var blockPrefab = CreateRoadBlockPrefab("RoadBlock", RoadWidth, "ROAD CLOSED", true);
            var laneBlockPrefab = CreateRoadBlockPrefab("LaneBlock", LaneWidth, "LANE CLOSED", false);

            // ---------------------------------------------------------------- Traffic manager
            var trafficGo = new GameObject("Traffic Manager");
            trafficGo.transform.SetParent(envRoot.transform, false);
            var traffic = trafficGo.AddComponent<TrafficManager>();
            traffic.network = network;
            traffic.npcPrefab = npcPrefab;
            traffic.roadBlockPrefab = blockPrefab;
            traffic.laneBlockPrefab = laneBlockPrefab;

            // ---------------------------------------------------------------- Master agent
            var masterGo = new GameObject("City Master Agent");
            masterGo.transform.SetParent(masterTransform, false);
            masterGo.transform.localPosition = new Vector3(0f, 45f, 0f);
            var master = masterGo.AddComponent<CityMasterAgent>();
            master.network = network;
            master.traffic = traffic;
            var mbp = masterGo.GetComponent<BehaviorParameters>();
            mbp.BehaviorName = "CityMaster";
            mbp.BrainParameters.VectorObservationSize = CityMasterAgent.ObservationSize;
            mbp.BrainParameters.NumStackedVectorObservations = 1;
            mbp.BrainParameters.ActionSpec = ActionSpec.MakeDiscrete(CityMasterAgent.MaxCandidates);
            master.MaxStep = 0;
            master.environmentIndex = 0;

            // ---------------------------------------------------------------- Agent cars
            var carColors = new[] { new Color(0.85f, 0.1f, 0.1f), new Color(0.1f, 0.35f, 0.95f), new Color(0.98f, 0.8f, 0.05f) };
            var colorNames = new[] { "Red", "Blue", "Yellow" };
            for (int k = 0; k < 3; k++)
            {
                var car = CreateAgentCar(k, carColors[k], colorNames[k], master, network);
                car.transform.position = new Vector3(origin + Block * 0.5f + k * 10f, 0f, origin - LaneOffset);
                car.transform.SetParent(envRoot.transform, true);
                master.cars.Add(car);
            }

            // ---------------------------------------------------------------- Environment copies
            // Instantiate remaps every reference inside the copy (master -> its own cars, network, traffic),
            // so each copy is a fully independent city. Far enough apart that sensors never see the neighbours.
            for (int k = 1; k < envCount; k++)
            {
                var copy = Object.Instantiate(envRoot);
                copy.name = $"Environment {k + 1}";
                copy.transform.position = new Vector3((k % EnvColumns) * EnvSpacing, 0f, (k / EnvColumns) * EnvSpacing);
                copy.GetComponentInChildren<CityMasterAgent>().environmentIndex = k;
            }

            // ---------------------------------------------------------------- Camera
            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            var cam = camGo.AddComponent<Camera>();
            cam.farClipPlane = 1500f;
            camGo.AddComponent<AudioListener>();
            var director = camGo.AddComponent<CameraDirector>();
            director.master = master;
            director.mainCamera = cam;
            director.overviewPosition = new Vector3(0f, extent * 0.62f, -extent * 0.5f);
            camGo.transform.position = director.overviewPosition;
            camGo.transform.eulerAngles = director.overviewEuler;

            EditorSceneManager.SaveScene(scene, ScenePath);
            AddSceneToBuildSettings(ScenePath);
            AssetDatabase.SaveAssets();
            Debug.Log($"City Traffic scene built with {envCount} environment(s) and saved to {ScenePath}");
        }

        // ==================================================================== Roads
        static void CreateRoad(Transform roadsRoot, Transform propsRoot, Intersection a, Intersection b, string name, float limit)
        {
            Vector3 pa = a.transform.position, pb = b.transform.position;
            Vector3 dir = (pb - pa).normalized;
            Vector3 right = Vector3.Cross(Vector3.up, dir);
            float length = Vector3.Distance(pa, pb) - RoadWidth;
            Vector3 mid = (pa + pb) * 0.5f;
            Quaternion rot = Quaternion.LookRotation(dir);

            var road = Box(name, roadsRoot, mid, new Vector3(RoadWidth, 0.1f, length), asphalt, true, rot);
            var seg = road.AddComponent<RoadSegment>();
            seg.roadName = name;
            seg.a = a;
            seg.b = b;
            seg.speedLimitKmh = limit;
            seg.blockedMaterial = statusBlocked;
            seg.congestedMaterial = statusCongested;

            // Markings (no colliders, sit just above the asphalt)
            var marks = road.transform;
            Box("Centre Line L", marks, mid + right * 0.15f + Vector3.up * 0.06f, new Vector3(0.12f, 0.01f, length), lineYellow, false, rot, true);
            Box("Centre Line R", marks, mid - right * 0.15f + Vector3.up * 0.06f, new Vector3(0.12f, 0.01f, length), lineYellow, false, rot, true);
            Box("Edge Line L", marks, mid + right * (RoadWidth * 0.5f - 0.3f) + Vector3.up * 0.06f, new Vector3(0.15f, 0.01f, length), lineWhite, false, rot, true);
            Box("Edge Line R", marks, mid - right * (RoadWidth * 0.5f - 0.3f) + Vector3.up * 0.06f, new Vector3(0.15f, 0.01f, length), lineWhite, false, rot, true);

            var overlay = Box("Status Overlay", marks, mid + Vector3.up * 0.075f, new Vector3(2.2f, 0.01f, length - 2f), statusBlocked, false, rot, true);
            var overlayRenderer = overlay.GetComponent<Renderer>();
            overlayRenderer.enabled = false;
            seg.statusOverlay = overlayRenderer;

            // Per direction: stop line + speed-limit sign
            foreach (var (from, to) in new[] { (a, b), (b, a) })
            {
                Vector3 f = from.transform.position, t = to.transform.position;
                Vector3 d = (t - f).normalized;
                Vector3 r = Vector3.Cross(Vector3.up, d);
                Vector3 stop = t - d * (RoadWidth * 0.5f + 0.3f) + r * LaneOffset + Vector3.up * 0.06f;
                Box("Stop Line", marks, stop, new Vector3(LaneWidth - 0.5f, 0.01f, 0.5f), lineWhite, false, Quaternion.LookRotation(d), true);

                Vector3 signPos = f + d * (RoadWidth * 0.5f + 5f) + r * (RoadWidth * 0.5f + 1.3f);
                CreateSpeedSign(propsRoot, signPos, d, limit);
            }
        }

        static void CreateSpeedSign(Transform parent, Vector3 pos, Vector3 travelDir, float limit)
        {
            var sign = new GameObject($"Speed Limit {limit:0}").transform;
            sign.SetParent(parent, false);
            sign.position = pos;
            Solid(Cyl("Pole", sign, pos + Vector3.up * 1.3f, new Vector3(0.12f, 1.3f, 0.12f), poleGrey, Quaternion.identity));
            Quaternion face = Quaternion.LookRotation(-travelDir) * Quaternion.Euler(90f, 0f, 0f);
            Vector3 discPos = pos + Vector3.up * 2.9f;
            Cyl("Ring", sign, discPos, new Vector3(1.1f, 0.03f, 1.1f), signRed, face);
            Cyl("Face", sign, discPos - travelDir * 0.03f, new Vector3(0.85f, 0.03f, 0.85f), signWhite, face);
            Text(sign, $"{limit:0}", discPos - travelDir * 0.07f, Quaternion.LookRotation(travelDir), 0.09f, Color.black);
        }

        // ==================================================================== Traffic lights
        static void CreateTrafficLight(Intersection node)
        {
            var tl = node.gameObject.AddComponent<TrafficLight>();
            node.trafficLight = tl;
            tl.redOn = redOn; tl.redOff = redOff;
            tl.yellowOn = yellowOn; tl.yellowOff = yellowOff;
            tl.greenOn = greenOn; tl.greenOff = greenOff;

            Vector3 c = node.transform.position;
            Vector3[] approaches = { Vector3.forward, Vector3.back, Vector3.right, Vector3.left };
            foreach (var d in approaches)
            {
                Vector3 r = Vector3.Cross(Vector3.up, d);
                float k = RoadWidth * 0.5f + 0.9f;
                Vector3 corner = c - d * k + r * k;
                var root = new GameObject(d.z != 0 ? "Signal NS" : "Signal EW").transform;
                root.SetParent(node.transform, true);
                root.position = corner;

                Solid(Cyl("Pole", root, corner + Vector3.up * 2.6f, new Vector3(0.22f, 2.6f, 0.22f), poleGrey, Quaternion.identity));
                Vector3 headPos = c - d * k + r * LaneOffset + Vector3.up * 4.7f;
                Vector3 armMid = (corner + headPos) * 0.5f; armMid.y = 5.1f;
                Box("Arm", root, armMid, new Vector3(0.14f, 0.14f, Vector3.Distance(corner, new Vector3(headPos.x, 0, headPos.z)) + 0.3f),
                    poleGrey, false, Quaternion.LookRotation(-r), true);
                Quaternion faceRot = Quaternion.LookRotation(-d);
                Box("Housing", root, headPos, new Vector3(0.6f, 1.6f, 0.45f), housingBlack, false, faceRot, true);

                var head = new LightHead { northSouth = Mathf.Abs(d.z) > Mathf.Abs(d.x) };
                Vector3 front = -d * 0.24f;
                head.red = Sph("Red", root, headPos + front + Vector3.up * 0.5f, 0.38f, redOff).GetComponent<Renderer>();
                head.yellow = Sph("Yellow", root, headPos + front, 0.38f, yellowOff).GetComponent<Renderer>();
                head.green = Sph("Green", root, headPos + front - Vector3.up * 0.5f, 0.38f, greenOff).GetComponent<Renderer>();
                tl.heads.Add(head);
            }
        }

        // ==================================================================== Blocks & buildings
        static Transform CreateBlock(Transform parent, Vector3 centre, bool controlCentre, System.Random rng)
        {
            float size = Block - RoadWidth;
            var block = Box(controlCentre ? "Control Centre Block" : "Block", parent, centre + Vector3.up * 0.075f,
                            new Vector3(size, 0.15f, size), sidewalk, true);
            block.isStatic = true;

            // Street trees along the kerb
            for (int side = 0; side < 4; side++)
            {
                Vector3 n = Quaternion.Euler(0f, side * 90f, 0f) * Vector3.forward;
                Vector3 along = Vector3.Cross(Vector3.up, n);
                for (float s = -size * 0.5f + 12f; s <= size * 0.5f - 12f; s += 13f)
                    Tree(block.transform, centre + n * (size * 0.5f - 1.6f) + along * s, rng);
            }

            if (controlCentre)
            {
                Box("Plaza", block.transform, centre + Vector3.up * 0.16f, new Vector3(size - 8f, 0.02f, size - 8f), plaza, false, Quaternion.identity, true);
                var tower = new GameObject("Control Centre Tower").transform;
                tower.SetParent(block.transform, true);
                tower.position = centre;
                var b = Box("Tower Base", tower, centre + Vector3.up * 15f, new Vector3(16f, 30f, 16f), towerMat, true);
                b.tag = CityTags.Building;
                Box("Tower Glass", tower, centre + Vector3.up * 35f, new Vector3(13f, 10f, 13f), towerGlass, false, Quaternion.identity, true);
                Box("Tower Roof", tower, centre + Vector3.up * 40.5f, new Vector3(15f, 1f, 15f), towerMat, false, Quaternion.identity, true);
                Cyl("Antenna", tower, centre + Vector3.up * 46f, new Vector3(0.4f, 5f, 0.4f), poleGrey, Quaternion.identity);
                Sph("Beacon", tower, centre + Vector3.up * 51.2f, 1.2f, redOn);
                foreach (var dir in new[] { Vector3.forward, Vector3.back, Vector3.left, Vector3.right })
                    Text(tower, "CONTROL CENTER", centre + Vector3.up * 26f + dir * 8.05f, Quaternion.LookRotation(-dir), 0.35f, Color.white);
                return tower;
            }

            // 2 x 2 lots
            float lot = size * 0.5f;
            for (int x = 0; x < 2; x++)
            for (int z = 0; z < 2; z++)
            {
                Vector3 lotCentre = centre + new Vector3((x - 0.5f) * lot, 0f, (z - 0.5f) * lot);
                float w = Range(rng, 13f, lot - 9f);
                float d = Range(rng, 13f, lot - 9f);
                float h = Range(rng, 10f, 48f);
                Vector3 jitter = new Vector3(Range(rng, -1.5f, 1.5f), 0f, Range(rng, -1.5f, 1.5f));
                Vector3 basePos = lotCentre + jitter;
                var mat = buildingMats[rng.Next(buildingMats.Length)];
                var bld = Box("Building", block.transform, basePos + Vector3.up * (0.15f + h * 0.5f), new Vector3(w, h, d), mat, true);
                bld.tag = CityTags.Building;
                bld.isStatic = true;
                for (float y = 3f; y < h - 1.5f; y += 3.6f)
                    Box("Windows", bld.transform, basePos + Vector3.up * (0.15f + y), new Vector3(w + 0.08f, 1.3f, d + 0.08f), glass, false, Quaternion.identity, true);
                Box("Roof", bld.transform, basePos + Vector3.up * (0.15f + h + 0.6f), new Vector3(w * 0.4f, 1.2f, d * 0.4f), darkTrim, false, Quaternion.identity, true);
            }
            return block.transform;
        }

        static void CreateOuterSidewalks(Transform parent, float extent)
        {
            float w = 6f;
            float half = extent * 0.5f + w * 0.5f;
            float len = extent + 2f * w;
            Box("Sidewalk N", parent, new Vector3(0f, 0.075f, half), new Vector3(len, 0.15f, w), sidewalk, true);
            Box("Sidewalk S", parent, new Vector3(0f, 0.075f, -half), new Vector3(len, 0.15f, w), sidewalk, true);
            Box("Sidewalk E", parent, new Vector3(half, 0.075f, 0f), new Vector3(w, 0.15f, extent), sidewalk, true);
            Box("Sidewalk W", parent, new Vector3(-half, 0.075f, 0f), new Vector3(w, 0.15f, extent), sidewalk, true);
        }

        static void Tree(Transform parent, Vector3 pos, System.Random rng)
        {
            var t = new GameObject("Tree").transform;
            t.SetParent(parent, true);
            t.position = pos;
            float s = Range(rng, 0.8f, 1.2f);
            Solid(Cyl("Trunk", t, pos + Vector3.up * 1.4f * s, new Vector3(0.3f, 1.4f * s, 0.3f), trunk, Quaternion.identity));
            Sph("Crown", t, pos + Vector3.up * 3.6f * s, 2.8f * s, leaves);
        }

        // ==================================================================== Vehicles
        static GameObject BuildCarObject(string name, Material paint, out Transform[] steer, out Transform[] spin, out Renderer[] brakes)
        {
            var root = new GameObject(name);
            root.tag = CityTags.Car;
            var rb = root.AddComponent<Rigidbody>();
            rb.mass = 1200f;
            rb.drag = 0f;
            rb.angularDrag = 0f;
            var col = root.AddComponent<BoxCollider>();
            col.center = new Vector3(0f, 0.95f, 0f);
            col.size = new Vector3(1.9f, 1.3f, 4.4f);

            var body = new GameObject("Body").transform;
            body.SetParent(root.transform, false);
            Box("Chassis", body, new Vector3(0f, 0.7f, 0f), new Vector3(1.9f, 0.6f, 4.3f), paint, false, Quaternion.identity, true);
            Box("Bumpers", body, new Vector3(0f, 0.45f, 0f), new Vector3(1.94f, 0.3f, 4.42f), darkTrim, false, Quaternion.identity, true);
            Box("Cabin", body, new Vector3(0f, 1.3f, -0.25f), new Vector3(1.7f, 0.6f, 2.2f), paint, false, Quaternion.identity, true);
            Box("Windows", body, new Vector3(0f, 1.27f, -0.25f), new Vector3(1.74f, 0.42f, 2.26f), glass, false, Quaternion.identity, true);
            Box("Headlight L", body, new Vector3(-0.6f, 0.75f, 2.16f), new Vector3(0.4f, 0.15f, 0.05f), headlight, false, Quaternion.identity, true);
            Box("Headlight R", body, new Vector3(0.6f, 0.75f, 2.16f), new Vector3(0.4f, 0.15f, 0.05f), headlight, false, Quaternion.identity, true);
            brakes = new[]
            {
                Box("Brake Light L", body, new Vector3(-0.6f, 0.8f, -2.16f), new Vector3(0.4f, 0.15f, 0.05f), brakeOff, false, Quaternion.identity, true).GetComponent<Renderer>(),
                Box("Brake Light R", body, new Vector3(0.6f, 0.8f, -2.16f), new Vector3(0.4f, 0.15f, 0.05f), brakeOff, false, Quaternion.identity, true).GetComponent<Renderer>(),
            };

            var steerList = new List<Transform>();
            var spinList = new List<Transform>();
            foreach (var (x, z) in new[] { (-0.88f, 1.3f), (0.88f, 1.3f), (-0.88f, -1.3f), (0.88f, -1.3f) })
            {
                var pivot = new GameObject("Wheel Pivot").transform;
                pivot.SetParent(root.transform, false);
                pivot.localPosition = new Vector3(x, 0.35f, z);
                var spinT = new GameObject("Wheel Spin").transform;
                spinT.SetParent(pivot, false);
                var wheel = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                Object.DestroyImmediate(wheel.GetComponent<Collider>());
                wheel.name = "Wheel";
                wheel.transform.SetParent(spinT, false);
                wheel.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
                wheel.transform.localScale = new Vector3(0.7f, 0.13f, 0.7f);
                wheel.GetComponent<Renderer>().sharedMaterial = darkTrim;
                if (z > 0) steerList.Add(pivot);
                spinList.Add(spinT);
            }
            steer = steerList.ToArray();
            spin = spinList.ToArray();
            return root;
        }

        static CarController SetupCarController(GameObject go, Transform[] steer, Transform[] spin, Renderer[] brakes, float maxKmh)
        {
            var cc = go.AddComponent<CarController>();
            cc.maxSpeedKmh = maxKmh;
            cc.steerPivots = steer;
            cc.spinPivots = spin;
            cc.brakeLights = brakes;
            cc.brakeLightOn = brakeOn;
            cc.brakeLightOff = brakeOff;
            return cc;
        }

        static NpcCar CreateNpcPrefab()
        {
            var paint = Mat("Car Paint NPC", new Color(0.78f, 0.8f, 0.82f), smooth: 0.7f);
            var go = BuildCarObject("NPC Car", paint, out var steer, out var spin, out var brakes);
            SetupCarController(go, steer, spin, brakes, 60f);
            go.AddComponent<RouteFollower>();
            go.AddComponent<NpcCar>();
            var prefab = PrefabUtility.SaveAsPrefabAsset(go, PrefabDir + "/NpcCar.prefab");
            Object.DestroyImmediate(go);
            return prefab.GetComponent<NpcCar>();
        }

        static CarAgent CreateAgentCar(int index, Color color, string colorName, CityMasterAgent master, RoadNetwork network)
        {
            var paint = Mat($"Car Paint {colorName}", color, smooth: 0.75f);
            var go = BuildCarObject($"Agent Car {index + 1} ({colorName})", paint, out var steer, out var spin, out var brakes);
            SetupCarController(go, steer, spin, brakes, 70f);

            // Route line in the car colour
            var lineGo = new GameObject("Route Line");
            lineGo.transform.SetParent(go.transform, false);
            var line = lineGo.AddComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.widthMultiplier = 0.7f;
            line.positionCount = 0;
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.sharedMaterial = Mat($"Route {colorName}", color, unlit: true);
            line.numCornerVertices = 2;

            var route = go.AddComponent<RouteFollower>();
            route.network = network;
            route.routeLine = line;

            // Marker above the car so you can spot it from the overview camera
            var marker = Box("Marker", go.transform, new Vector3(0f, 4f, 0f), Vector3.one * 1.1f, Mat($"Marker {colorName}", color, emissive: true), false, Quaternion.Euler(45f, 0f, 45f), true);
            Text(go.transform, $"{index + 1}", new Vector3(0f, 5.4f, 0f), Quaternion.Euler(60f, 0f, 0f), 0.25f, Color.white);

            var agent = go.AddComponent<CarAgent>();
            agent.master = master;
            agent.carLabel = $"Car {index + 1} ({colorName})";
            agent.carColor = color;
            agent.MaxStep = 0;

            var bp = go.GetComponent<BehaviorParameters>();
            bp.BehaviorName = "CarAgent";
            bp.BrainParameters.VectorObservationSize = CarAgent.ObservationSize;
            bp.BrainParameters.NumStackedVectorObservations = 1;
            bp.BrainParameters.ActionSpec = ActionSpec.MakeContinuous(CarAgent.ActionSize); // stop / go: throttle-brake only

            var dr = go.AddComponent<DecisionRequester>();
            dr.DecisionPeriod = 5;
            dr.TakeActionsBetweenDecisions = true;

            var rays = go.AddComponent<RayPerceptionSensorComponent3D>();
            rays.SensorName = "CarRays";
            rays.DetectableTags = new List<string> { CityTags.Car, CityTags.Obstacle, CityTags.Building, CityTags.Prop };
            rays.RaysPerDirection = 6;
            rays.MaxRayDegrees = 90f;
            rays.SphereCastRadius = 0.4f;
            rays.RayLength = 35f;
            rays.StartVerticalOffset = 0.8f;
            rays.EndVerticalOffset = 0.8f;
            rays.ObservationStacks = 1;

            return agent;
        }

        /// <summary>Barrier + cones across <paramref name="width"/> metres, centred on its pivot, facing along local Z.</summary>
        static RoadObstacle CreateRoadBlockPrefab(string fileName, float width, string label, bool fullClosure)
        {
            var root = new GameObject(fileName);
            root.tag = CityTags.Obstacle;
            var col = root.AddComponent<BoxCollider>();
            col.center = new Vector3(0f, 0.7f, 0f);
            col.size = new Vector3(width - 0.4f, 1.4f, 1.2f);
            var obstacle = root.AddComponent<RoadObstacle>();
            obstacle.fullClosure = fullClosure;

            int n = Mathf.Max(2, Mathf.RoundToInt(width / 1.1f));
            float w = (width - 0.6f) / n;
            for (int i = 0; i < n; i++)
            {
                float x = -width * 0.5f + 0.3f + w * (i + 0.5f);
                Box("Board", root.transform, new Vector3(x, 1.0f, 0f), new Vector3(w, 0.35f, 0.12f), i % 2 == 0 ? barrierRed : barrierWhite, false, Quaternion.identity, true);
                Box("Board Low", root.transform, new Vector3(x, 0.5f, 0f), new Vector3(w, 0.25f, 0.12f), i % 2 == 0 ? barrierWhite : barrierRed, false, Quaternion.identity, true);
            }
            foreach (float x in new[] { -width * 0.5f + 0.4f, 0f, width * 0.5f - 0.4f })
                Box("Leg", root.transform, new Vector3(x, 0.6f, 0f), new Vector3(0.12f, 1.2f, 0.5f), poleGrey, false, Quaternion.identity, true);

            float coneHalf = width * 0.5f - 0.9f;
            int cones = Mathf.Max(2, Mathf.RoundToInt(coneHalf * 2f / 2.2f) + 1);
            foreach (float z in new[] { -2.5f, 2.5f })
            for (int i = 0; i < cones; i++)
            {
                float x = Mathf.Lerp(-coneHalf, coneHalf, cones == 1 ? 0.5f : (float)i / (cones - 1));
                Cyl("Cone", root.transform, new Vector3(x, 0.4f, z), new Vector3(0.45f, 0.4f, 0.45f), coneOrange, Quaternion.identity);
                Cyl("Cone Band", root.transform, new Vector3(x, 0.5f, z), new Vector3(0.47f, 0.08f, 0.47f), barrierWhite, Quaternion.identity);
            }
            Text(root.transform, label, new Vector3(0f, 1.6f, -0.1f), Quaternion.identity, 0.12f, Color.white);
            Text(root.transform, label, new Vector3(0f, 1.6f, 0.1f), Quaternion.Euler(0f, 180f, 0f), 0.12f, Color.white);

            var prefab = PrefabUtility.SaveAsPrefabAsset(root, $"{PrefabDir}/{fileName}.prefab");
            Object.DestroyImmediate(root);
            return prefab.GetComponent<RoadObstacle>();
        }

        // ==================================================================== Materials
        static void CreateMaterials()
        {
            asphalt = Mat("Asphalt", new Color(0.17f, 0.17f, 0.19f), smooth: 0.15f);
            grass = Mat("Grass", new Color(0.28f, 0.5f, 0.22f), smooth: 0.05f);
            sidewalk = Mat("Sidewalk", new Color(0.62f, 0.62f, 0.6f), smooth: 0.1f);
            plaza = Mat("Plaza", new Color(0.75f, 0.7f, 0.62f), smooth: 0.2f);
            lineWhite = Mat("Line White", new Color(0.95f, 0.95f, 0.95f));
            lineYellow = Mat("Line Yellow", new Color(0.95f, 0.78f, 0.1f));
            statusBlocked = Mat("Status Blocked", new Color(1f, 0.1f, 0.1f), emissive: true);
            statusCongested = Mat("Status Congested", new Color(1f, 0.55f, 0f), emissive: true);
            poleGrey = Mat("Pole Grey", new Color(0.35f, 0.36f, 0.38f), smooth: 0.5f);
            housingBlack = Mat("Signal Housing", new Color(0.06f, 0.06f, 0.06f));
            signRed = Mat("Sign Red", new Color(0.85f, 0.05f, 0.05f));
            signWhite = Mat("Sign White", Color.white);
            trunk = Mat("Tree Trunk", new Color(0.36f, 0.24f, 0.14f));
            leaves = Mat("Tree Leaves", new Color(0.2f, 0.45f, 0.15f));
            glass = Mat("Glass", new Color(0.16f, 0.24f, 0.32f), smooth: 0.9f);
            darkTrim = Mat("Dark Trim", new Color(0.08f, 0.08f, 0.09f), smooth: 0.3f);
            headlight = Mat("Headlight", new Color(1f, 0.97f, 0.85f), emissive: true);
            redOn = Mat("Lamp Red On", new Color(1f, 0.08f, 0.05f), emissive: true);
            redOff = Mat("Lamp Red Off", new Color(0.25f, 0.03f, 0.03f));
            yellowOn = Mat("Lamp Yellow On", new Color(1f, 0.75f, 0.05f), emissive: true);
            yellowOff = Mat("Lamp Yellow Off", new Color(0.25f, 0.2f, 0.03f));
            greenOn = Mat("Lamp Green On", new Color(0.1f, 1f, 0.3f), emissive: true);
            greenOff = Mat("Lamp Green Off", new Color(0.03f, 0.22f, 0.06f));
            brakeOn = Mat("Brake Light On", new Color(1f, 0.05f, 0.05f), emissive: true);
            brakeOff = Mat("Brake Light Off", new Color(0.35f, 0.03f, 0.03f));
            barrierRed = Mat("Barrier Red", new Color(0.85f, 0.08f, 0.08f));
            barrierWhite = Mat("Barrier White", new Color(0.95f, 0.95f, 0.95f));
            coneOrange = Mat("Cone Orange", new Color(1f, 0.4f, 0.02f));
            towerMat = Mat("Tower", new Color(0.82f, 0.84f, 0.88f), smooth: 0.6f);
            towerGlass = Mat("Tower Glass", new Color(0.2f, 0.55f, 0.75f), smooth: 0.95f, emissive: true);
            buildingMats = new[]
            {
                Mat("Building 1", new Color(0.78f, 0.72f, 0.62f)),
                Mat("Building 2", new Color(0.62f, 0.66f, 0.72f)),
                Mat("Building 3", new Color(0.7f, 0.5f, 0.42f)),
                Mat("Building 4", new Color(0.86f, 0.85f, 0.8f)),
                Mat("Building 5", new Color(0.5f, 0.55f, 0.58f)),
                Mat("Building 6", new Color(0.66f, 0.6f, 0.5f)),
            };
        }

        static Material Mat(string name, Color c, float smooth = 0.3f, bool emissive = false, bool unlit = false)
        {
            string path = $"{MatDir}/{name}.mat";
            Shader shader = Shader.Find(unlit ? "Universal Render Pipeline/Unlit" : "Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find(unlit ? "Unlit/Color" : "Standard");
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m == null)
            {
                m = new Material(shader);
                AssetDatabase.CreateAsset(m, path);
            }
            else m.shader = shader;

            m.SetColor("_BaseColor", c);
            m.SetColor("_Color", c);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smooth);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smooth);
            if (emissive)
            {
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", c * 1.5f);
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            }
            else m.DisableKeyword("_EMISSION");
            EditorUtility.SetDirty(m);
            return m;
        }

        // ==================================================================== Primitive helpers
        static GameObject Box(string name, Transform parent, Vector3 worldPos, Vector3 scale, Material mat, bool keepCollider,
                              Quaternion? rotation = null, bool local = false)
        {
            return Prim(PrimitiveType.Cube, name, parent, worldPos, scale, mat, keepCollider, rotation ?? Quaternion.identity, local);
        }

        static GameObject Cyl(string name, Transform parent, Vector3 pos, Vector3 scale, Material mat, Quaternion rotation) =>
            Prim(PrimitiveType.Cylinder, name, parent, pos, scale, mat, false, rotation, IsLocalSpace(parent));

        /// <summary>Gives a pole or tree trunk a collider and the Prop tag, so cars can hit (and see) it.</summary>
        static void Solid(GameObject cylinder)
        {
            cylinder.AddComponent<CapsuleCollider>();
            cylinder.tag = CityTags.Prop;
            cylinder.isStatic = true;
        }

        static GameObject Sph(string name, Transform parent, Vector3 pos, float diameter, Material mat) =>
            Prim(PrimitiveType.Sphere, name, parent, pos, Vector3.one * diameter, mat, false, Quaternion.identity, IsLocalSpace(parent));

        // Vehicle / prefab parts are built around a root at the origin, so local == world there.
        static bool IsLocalSpace(Transform parent) => false;

        static GameObject Prim(PrimitiveType type, string name, Transform parent, Vector3 pos, Vector3 scale, Material mat,
                               bool keepCollider, Quaternion rotation, bool local)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            if (!keepCollider) Object.DestroyImmediate(go.GetComponent<Collider>());
            if (parent != null) go.transform.SetParent(parent, false);
            // All positions are given in world space; parents used while building sit at their
            // final world position with identity rotation & scale, so world == parent-relative + parent position.
            go.transform.position = pos;
            go.transform.rotation = rotation;
            SetWorldScale(go.transform, scale);
            go.GetComponent<Renderer>().sharedMaterial = mat;
            return go;
        }

        static void SetWorldScale(Transform t, Vector3 worldScale)
        {
            Vector3 ps = t.parent != null ? t.parent.lossyScale : Vector3.one;
            t.localScale = new Vector3(worldScale.x / ps.x, worldScale.y / ps.y, worldScale.z / ps.z);
        }

        static void Text(Transform parent, string text, Vector3 pos, Quaternion rot, float charSize, Color color)
        {
            var go = new GameObject($"Text {text}");
            go.transform.SetParent(parent, false);
            go.transform.position = pos;
            go.transform.rotation = rot;
            SetWorldScale(go.transform, Vector3.one);
            var tm = go.AddComponent<TextMesh>();
            tm.text = text;
            tm.font = font;
            tm.fontSize = 64;
            tm.characterSize = charSize;
            tm.anchor = TextAnchor.MiddleCenter;
            tm.alignment = TextAlignment.Center;
            tm.color = color;
            go.GetComponent<MeshRenderer>().sharedMaterial = font.material;
        }

        static float Range(System.Random rng, float min, float max) => min + (float)rng.NextDouble() * (max - min);

        // ==================================================================== Project setup
        static void EnsureFolder(string parent, string name)
        {
            if (!AssetDatabase.IsValidFolder($"{parent}/{name}")) AssetDatabase.CreateFolder(parent, name);
        }

        static void EnsureTag(string tag)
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

        static void AddSceneToBuildSettings(string path)
        {
            var scenes = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            if (scenes.Exists(s => s.path == path)) return;
            scenes.Add(new EditorBuildSettingsScene(path, true));
            EditorBuildSettings.scenes = scenes.ToArray();
        }
    }
}
