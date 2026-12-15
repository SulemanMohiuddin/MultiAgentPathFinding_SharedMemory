using System.Collections.Generic;
using UnityEngine;
using Unity.MLAgents;
using Unity.MLAgents.Sensors;

namespace CityTraffic
{
    /// <summary>
    /// Presentation camera system for demos and for watching training.
    /// The scene can hold several identical copies of the city ("environments") that train in parallel.
    /// Every view below shows the currently selected environment, except E (all environments).
    ///
    ///   E        All environments: live overhead tile of every city (click a tile to open it)
    ///   [ ]      Previous / next environment      F1..F10  jump to environment 1..10
    ///   G        Grid: control-centre map + live chase cam of every agent car (default)
    ///   M        Full-screen control-centre map (routes, destinations, closures)
    ///   0 / O    Free overview (arrow keys pan, mouse wheel zoom)
    ///   1 2 3    Follow a car          V  toggle chase cam / dash cam
    ///   S        Street (CCTV) cams - press again for the next camera; they track the nearest agent car
    ///   D        Director: automatic camera that cuts to cars when something happens
    ///   R        Show / hide the cars' sensor rays (what the agents "see")
    ///   N        Minimap on / off      Tab  master log on / off      H  help
    /// </summary>
    public class CameraDirector : MonoBehaviour
    {
        public enum ViewMode { Grid, Map, Overview, FollowCar, StreetCam, Director, AllEnvs }

        [Tooltip("Environment shown first. Every CityMasterAgent in the scene is picked up automatically.")]
        public CityMasterAgent master;
        public Camera mainCamera;
        public ViewMode startMode = ViewMode.Grid;

        [Header("Overview (relative to environment 1; shifted when you switch environment)")]
        public Vector3 overviewPosition = new Vector3(0f, 135f, -110f);
        public Vector3 overviewEuler = new Vector3(52f, 0f, 0f);
        public float panSpeed = 80f;

        [Header("Car cameras")]
        public Vector3 chaseOffset = new Vector3(0f, 4.5f, -10f);
        public Vector3 dashOffset = new Vector3(0f, 1.75f, 1.3f);

        [Header("Street cameras")]
        public int streetCamCount = 4;
        public float streetCamHeight = 13f;
        public float streetCamCornerOffset = 6.8f;
        public float streetCamTrackRange = 75f;

        [Header("Director")]
        public float directorShotLength = 10f;
        public float eventShotLength = 7f;

        [Header("Overlays")]
        public bool showSensors = true;
        public bool showMinimap = true;
        public bool showHelp = false;

        const int MapLayer = 31;     // only the map cameras render this layer
        const int SensorLayer = 30;  // sensor rays: not drawn on the maps
        const float TopBar = 30f;    // pixels

        class StreetCam
        {
            public Vector3 position;
            public Vector3 lookAtDefault;
            public string name;
            public Transform tracked;
        }

        class CarView
        {
            public CarAgent agent;
            public Camera cam;
            public Transform icon;
            public Transform iconLabel;
            public Transform destination;
            public Transform destinationLabel;
            public LineRenderer mapRoute;
            public RayPerceptionSensorComponent3D rays;
            public readonly List<LineRenderer> rayLines = new List<LineRenderer>();
            public Vector3 lastPos;
        }

        class EnvView
        {
            public int index;
            public CityMasterAgent master;
            public Bounds bounds;
            public readonly List<CarView> cars = new List<CarView>();
            public readonly List<StreetCam> streetCams = new List<StreetCam>();
            public Camera tileCam;
            public string flash;      // last important event, shown on the overhead tile
            public float flashTimer;
            public System.Action<CarAgent, string, bool> handler;
        }

        ViewMode mode;
        int followIndex;
        bool dashcam;
        int streetIndex;
        bool showMasterLog = true;

        readonly List<EnvView> envs = new List<EnvView>();
        int envIndex;
        EnvView Env => envs[envIndex];
        List<CarView> Cars => Env.cars;
        List<StreetCam> StreetCams => Env.streetCams;

        Camera mapCam;
        Material rayMaterial;
        Font font;
        Transform overlayRoot;
        int tileCols = 1, tileRows = 1;

        // Director state
        float shotTimer;
        int shotKind;
        CarAgent directorCar;
        int directorStreetCam;

        // Event banner
        string banner;
        float bannerTimer;
        bool snapMain = true;

        GUIStyle titleStyle, labelStyle, smallStyle, bannerStyle, boxStyle, recStyle, tileStyle;

        // ================================================================== Setup
        void Start()
        {
            if (mainCamera == null) mainCamera = Camera.main;
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            rayMaterial = new Material(Shader.Find("Sprites/Default"));
            overlayRoot = new GameObject("Presentation Overlays").transform;

            mainCamera.cullingMask &= ~(1 << MapLayer);
            mainCamera.depth = 0;

            var masters = new List<CityMasterAgent>(FindObjectsOfType<CityMasterAgent>());
            masters.Sort((a, b) => a.environmentIndex.CompareTo(b.environmentIndex));
            if (masters.Count == 0) { Debug.LogError("CameraDirector: no CityMasterAgent in the scene."); enabled = false; return; }

            CreateMapCamera();
            foreach (var m in masters)
            {
                var e = new EnvView { index = envs.Count, master = m };
                envs.Add(e);
                m.network.Build();
                e.bounds = ComputeBounds(m);
                CreateStreetCams(e);
                foreach (var agent in m.cars) CreateCarView(e, agent);
                CreateTileCam(e);
                e.handler = (car, msg, important) => OnCarEvent(e, car, msg, important);
                m.CarEvent += e.handler;
            }
            tileCols = Mathf.Clamp(Mathf.CeilToInt(Mathf.Sqrt(envs.Count * 16f / 9f)), 1, envs.Count);
            tileRows = Mathf.CeilToInt(envs.Count / (float)tileCols);

            // The overview position in the inspector is relative to environment 1.
            int start = master != null ? Mathf.Max(0, masters.IndexOf(master)) : 0;
            overviewPosition += envs[start].bounds.center - envs[0].bounds.center;
            envIndex = start;
            FrameMapCamera();
            SetMode(startMode);
        }

        void OnDestroy()
        {
            foreach (var e in envs)
                if (e.master != null) e.master.CarEvent -= e.handler;
        }

        static Bounds ComputeBounds(CityMasterAgent m)
        {
            var nodes = m.network.Intersections;
            var b = new Bounds(nodes[0].Position, Vector3.zero);
            foreach (var n in nodes) b.Encapsulate(n.Position);
            b.Expand(new Vector3(20f, 0f, 20f));
            return b;
        }

        Camera MakeTopDownCamera(string name, int depth)
        {
            var go = new GameObject(name);
            go.transform.SetParent(overlayRoot, false);
            var cam = go.AddComponent<Camera>();
            cam.orthographic = true;
            cam.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            cam.nearClipPlane = 1f;
            cam.farClipPlane = 600f;
            cam.cullingMask = ~(1 << SensorLayer);
            cam.depth = depth;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.12f, 0.14f, 0.16f);
            return cam;
        }

        void CreateMapCamera() => mapCam = MakeTopDownCamera("Map Camera", 2);

        void CreateTileCam(EnvView e)
        {
            e.tileCam = MakeTopDownCamera($"Overhead Env {e.index + 1}", 3);
            e.tileCam.transform.position = e.bounds.center + Vector3.up * 300f;
            e.tileCam.enabled = false;
        }

        void FrameMapCamera() => mapCam.transform.position = Env.bounds.center + Vector3.up * 300f;

        static void FitOrtho(Camera cam, Bounds b) =>
            cam.orthographicSize = Mathf.Max(b.size.z, b.size.x / Mathf.Max(cam.aspect, 0.1f)) * 0.5f;

        void CreateStreetCams(EnvView e)
        {
            var nodes = new List<Intersection>(e.master.network.Intersections);
            Vector3 c = e.bounds.center;
            nodes.Sort((a, b) => (a.Position - c).sqrMagnitude.CompareTo((b.Position - c).sqrMagnitude));

            var poleMat = MakeLitMaterial(new Color(0.25f, 0.26f, 0.28f));
            var camMat = MakeLitMaterial(new Color(0.9f, 0.9f, 0.9f));
            for (int i = 0; i < Mathf.Min(streetCamCount, nodes.Count); i++)
            {
                var node = nodes[i];
                // Corner pointing away from the city centre, so the camera looks back across the city.
                Vector3 away = node.Position - c; away.y = 0f;
                if (away.sqrMagnitude < 1f) away = new Vector3(-1f, 0f, -1f);
                Vector3 diag = new Vector3(Mathf.Sign(away.x == 0 ? -1 : away.x), 0f, Mathf.Sign(away.z == 0 ? -1 : away.z));
                Vector3 ground = node.Position + diag * streetCamCornerOffset;
                var sc = new StreetCam
                {
                    position = ground + Vector3.up * streetCamHeight,
                    lookAtDefault = node.Position,
                    name = $"CAM {i + 1}  -  {IntersectionName(e, node)}",
                };
                e.streetCams.Add(sc);

                // A pole with a CCTV camera on top, so the cameras exist in the world too.
                var pole = Prim(PrimitiveType.Cylinder, "Street Cam Pole", ground + Vector3.up * streetCamHeight * 0.5f,
                                new Vector3(0.2f, streetCamHeight * 0.5f, 0.2f), poleMat, 0);
                pole.transform.SetParent(overlayRoot, true);
                var body = Prim(PrimitiveType.Cube, "Street Cam", sc.position + Vector3.up * 0.3f, new Vector3(0.5f, 0.45f, 1.1f), camMat, 0);
                body.transform.rotation = Quaternion.LookRotation(node.Position - ground);
                body.transform.SetParent(overlayRoot, true);

                // Map icon
                var icon = Prim(PrimitiveType.Cube, "Street Cam Icon", ground + Vector3.up * 18f, new Vector3(3f, 0.5f, 3f),
                                MakeUnlitMaterial(Color.white), MapLayer);
                icon.transform.SetParent(overlayRoot, true);
                MapText(icon.transform.position + new Vector3(0f, 0.5f, -3.2f), $"C{i + 1}", Color.white, 0.5f);
            }
        }

        static string IntersectionName(EnvView e, Intersection node)
        {
            var names = new List<string>();
            foreach (var seg in e.master.network.Segments)
            {
                if (seg.a != node && seg.b != node) continue;
                string n = seg.roadName;
                int hash = n.IndexOf(" #");
                if (hash > 0) n = n.Substring(0, hash);
                if (!names.Contains(n)) names.Add(n);
            }
            return string.Join(" & ", names);
        }

        void CreateCarView(EnvView e, CarAgent agent)
        {
            int n = e.cars.Count + 1;
            var v = new CarView { agent = agent, rays = agent.GetComponent<RayPerceptionSensorComponent3D>() };

            var camGo = new GameObject($"Car Cam E{e.index + 1}-{n}");
            camGo.transform.SetParent(overlayRoot, false);
            v.cam = camGo.AddComponent<Camera>();
            v.cam.cullingMask = ~(1 << MapLayer);
            v.cam.depth = 1;
            v.cam.fieldOfView = 65f;
            v.cam.nearClipPlane = 0.1f;
            v.cam.enabled = false;

            Color c = agent.carColor;
            var mat = MakeUnlitMaterial(c);

            // Map icon: unscaled root (rotates with the car) holding a disc and a heading arrow.
            var icon = new GameObject($"Map Icon E{e.index + 1} {agent.carLabel}") { layer = MapLayer }.transform;
            icon.SetParent(overlayRoot, false);
            var disc = Prim(PrimitiveType.Cylinder, "Disc", Vector3.zero, new Vector3(7f, 0.3f, 7f), mat, MapLayer);
            disc.transform.SetParent(icon, false);
            var arrow = Prim(PrimitiveType.Cube, "Heading", Vector3.zero, new Vector3(1.8f, 0.4f, 4f), mat, MapLayer);
            arrow.transform.SetParent(icon, false);
            arrow.transform.localPosition = new Vector3(0f, 0f, 4.5f);
            v.icon = icon;
            v.iconLabel = MapText(Vector3.zero, n.ToString(), Color.black, 0.9f).transform;

            var dest = Prim(PrimitiveType.Cube, $"Destination E{e.index + 1} {agent.carLabel}", Vector3.zero, new Vector3(5f, 0.3f, 5f), mat, MapLayer);
            dest.transform.SetParent(overlayRoot, true);
            dest.transform.rotation = Quaternion.Euler(0f, 45f, 0f);
            v.destination = dest.transform;
            v.destinationLabel = MapText(Vector3.zero, $"D{n}", Color.black, 0.6f).transform;

            var lineGo = new GameObject($"Map Route E{e.index + 1} {agent.carLabel}") { layer = MapLayer };
            lineGo.transform.SetParent(overlayRoot, false);
            v.mapRoute = lineGo.AddComponent<LineRenderer>();
            v.mapRoute.useWorldSpace = true;
            v.mapRoute.widthMultiplier = 2.4f;
            v.mapRoute.numCornerVertices = 2;
            v.mapRoute.sharedMaterial = mat;
            v.mapRoute.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            v.mapRoute.alignment = LineAlignment.TransformZ;
            lineGo.transform.rotation = Quaternion.Euler(90f, 0f, 0f);

            v.lastPos = agent.transform.position;
            e.cars.Add(v);
        }

        // ================================================================== Input & modes
        void Update()
        {
            if (Input.GetKeyDown(KeyCode.E)) SetMode(ViewMode.AllEnvs);
            if (Input.GetKeyDown(KeyCode.LeftBracket) || Input.GetKeyDown(KeyCode.PageUp)) SelectEnv(envIndex - 1);
            if (Input.GetKeyDown(KeyCode.RightBracket) || Input.GetKeyDown(KeyCode.PageDown)) SelectEnv(envIndex + 1);
            for (int i = 0; i < Mathf.Min(envs.Count, 12); i++)
                if (Input.GetKeyDown(KeyCode.F1 + i)) SelectEnv(i);

            if (Input.GetKeyDown(KeyCode.G)) SetMode(ViewMode.Grid);
            if (Input.GetKeyDown(KeyCode.M)) SetMode(ViewMode.Map);
            if (Input.GetKeyDown(KeyCode.Alpha0) || Input.GetKeyDown(KeyCode.O)) SetMode(ViewMode.Overview);
            for (int i = 0; i < Mathf.Min(Cars.Count, 9); i++)
                if (Input.GetKeyDown(KeyCode.Alpha1 + i)) { followIndex = i; SetMode(ViewMode.FollowCar); }
            if (Input.GetKeyDown(KeyCode.V)) { dashcam = !dashcam; snapMain = true; }
            if (Input.GetKeyDown(KeyCode.S))
            {
                if (mode == ViewMode.StreetCam) streetIndex = (streetIndex + 1) % Mathf.Max(StreetCams.Count, 1);
                SetMode(ViewMode.StreetCam);
            }
            if (Input.GetKeyDown(KeyCode.D)) SetMode(ViewMode.Director);
            if (Input.GetKeyDown(KeyCode.R)) showSensors = !showSensors;
            if (Input.GetKeyDown(KeyCode.N)) { showMinimap = !showMinimap; ApplyLayout(); }
            if (Input.GetKeyDown(KeyCode.Tab)) showMasterLog = !showMasterLog;
            if (Input.GetKeyDown(KeyCode.H)) showHelp = !showHelp;

            // Click an overhead tile to open that environment.
            if (mode == ViewMode.AllEnvs && Input.GetMouseButtonDown(0))
            {
                Vector2 p = new Vector2(Input.mousePosition.x / Screen.width, Input.mousePosition.y / Screen.height);
                foreach (var e in envs)
                    if (e.tileCam.rect.Contains(p)) { SelectEnv(e.index); SetMode(ViewMode.Grid); break; }
            }

            bannerTimer -= Time.unscaledDeltaTime;
            foreach (var e in envs) e.flashTimer -= Time.unscaledDeltaTime;
            if (mode == ViewMode.Director)
            {
                shotTimer -= Time.unscaledDeltaTime;
                if (shotTimer <= 0f) NextDirectorShot();
            }
        }

        void SelectEnv(int i)
        {
            if (envs.Count == 0) return;
            i = (i % envs.Count + envs.Count) % envs.Count;
            if (i == envIndex) return;
            overviewPosition += envs[i].bounds.center - Env.bounds.center;
            foreach (var v in Cars) v.cam.enabled = false;
            envIndex = i;
            followIndex = Mathf.Min(followIndex, Mathf.Max(0, Cars.Count - 1));
            streetIndex = 0;
            directorCar = null;
            bannerTimer = 0f;
            FrameMapCamera();
            if (mode == ViewMode.AllEnvs) return;
            snapMain = true;
            if (mode == ViewMode.Director) NextDirectorShot();
            ApplyLayout();
        }

        void SetMode(ViewMode m)
        {
            mode = m;
            snapMain = true;
            if (m == ViewMode.Director) NextDirectorShot();
            ApplyLayout();
        }

        void ApplyLayout()
        {
            bool all = mode == ViewMode.AllEnvs;
            bool grid = mode == ViewMode.Grid;
            bool map = mode == ViewMode.Map;

            mainCamera.enabled = !grid && !map && !all;
            mainCamera.rect = new Rect(0f, 0f, 1f, 1f);

            mapCam.enabled = !all && (grid || map || showMinimap);
            if (grid) mapCam.rect = new Rect(0f, 0f, 0.62f, 1f);
            else if (map) mapCam.rect = new Rect(0f, 0f, 1f, 1f);
            else mapCam.rect = new Rect(0.75f, 0.03f, 0.23f, 0.36f);

            foreach (var e in envs)
            {
                bool current = e == Env;
                for (int i = 0; i < e.cars.Count; i++)
                {
                    e.cars[i].cam.enabled = grid && current;
                    float h = 1f / e.cars.Count;
                    e.cars[i].cam.rect = new Rect(0.62f, 1f - (i + 1) * h, 0.38f, h);
                }

                // Overhead tiles: a tileCols x tileRows grid below the top bar.
                e.tileCam.enabled = all;
                float usable = 1f - TopBar / Mathf.Max(Screen.height, 1);
                float tw = 1f / tileCols, th = usable / tileRows;
                int col = e.index % tileCols, row = e.index / tileCols;
                const float gap = 0.003f;
                e.tileCam.rect = new Rect(col * tw + gap, usable - (row + 1) * th + gap, tw - 2f * gap, th - 2f * gap);
            }
        }

        void NextDirectorShot()
        {
            shotTimer = directorShotLength;
            shotKind = (shotKind + 1) % 4;
            if (Cars.Count > 0) directorCar = Cars[Random.Range(0, Cars.Count)].agent;
            if (shotKind == 1)
            {
                // Use a street cam only if one can see a car right now; otherwise skip to the next shot type.
                directorStreetCam = -1;
                foreach (var v in Cars)
                {
                    int sc = NearestStreetCam(v.agent.transform.position);
                    if (sc >= 0) { directorStreetCam = sc; directorCar = v.agent; break; }
                }
                if (directorStreetCam < 0) shotKind = 2;
            }
            snapMain = true;
        }

        void OnCarEvent(EnvView e, CarAgent car, string message, bool important)
        {
            if (!important) return;
            e.flash = message;
            e.flashTimer = 4f;
            if (e != Env) return;
            banner = message;
            bannerTimer = 4f;
            if (mode == ViewMode.Director && car != null)
            {
                directorCar = car;
                shotKind = 0;
                shotTimer = eventShotLength;
                snapMain = true;
            }
        }

        /// <summary>Nearest street cam (of the current environment) that can see <paramref name="p"/>, or -1.</summary>
        int NearestStreetCam(Vector3 p)
        {
            int best = -1;
            float bd = float.MaxValue;
            for (int i = 0; i < StreetCams.Count; i++)
            {
                if (!CanSee(StreetCams[i], p)) continue;
                float d = (StreetCams[i].position - p).sqrMagnitude;
                if (d < bd) { bd = d; best = i; }
            }
            return best;
        }

        /// <summary>
        /// A street cam sees along the roads that meet at its intersection; anything else is hidden by buildings.
        /// </summary>
        bool CanSee(StreetCam sc, Vector3 p)
        {
            Vector3 d = p - sc.lookAtDefault;
            if (d.x * d.x + d.z * d.z > streetCamTrackRange * streetCamTrackRange) return false;
            return Mathf.Min(Mathf.Abs(d.x), Mathf.Abs(d.z)) < 7f;
        }

        // ================================================================== Cameras
        void LateUpdate()
        {
            if (envs.Count == 0) return;
            float dt = Mathf.Max(Time.deltaTime, Time.unscaledDeltaTime * 0.25f);

            // Map camera framing
            FitOrtho(mapCam, Env.bounds);
            if (mode == ViewMode.AllEnvs)
            {
                ApplyLayout(); // tile rects depend on the window size (top bar is in pixels)
                foreach (var e in envs) FitOrtho(e.tileCam, e.bounds);
            }

            foreach (var e in envs)
            {
                bool current = e == Env;
                foreach (var v in e.cars)
                {
                    if (v.agent == null) continue;
                    Transform t = v.agent.transform;
                    bool jumped = (t.position - v.lastPos).sqrMagnitude > 400f; // respawned
                    v.lastPos = t.position;

                    if (v.cam.enabled) PlaceChase(v.cam.transform, t, dt, jumped);
                    UpdateMapOverlay(v);
                    // Rays only for the environment on screen: Perceive() costs real ray casts.
                    if (current && mode != ViewMode.AllEnvs) UpdateSensorRays(v);
                    else HideRays(v);
                }
            }

            if (!mainCamera.enabled) return;
            Transform cam = mainCamera.transform;
            switch (mode)
            {
                case ViewMode.Overview:
                    UpdateOverview(dt);
                    break;
                case ViewMode.FollowCar:
                    if (followIndex < Cars.Count) FollowCar(cam, Cars[followIndex].agent.transform, dashcam, dt);
                    break;
                case ViewMode.StreetCam:
                    if (StreetCams.Count > 0) UpdateStreetCam(StreetCams[streetIndex], dt);
                    break;
                case ViewMode.Director:
                    UpdateDirector(dt);
                    break;
            }
            snapMain = false;
        }

        void FollowCar(Transform cam, Transform car, bool dash, float dt)
        {
            mainCamera.fieldOfView = dash ? 70f : 60f;
            mainCamera.nearClipPlane = dash ? 0.05f : 0.3f;
            if (dash)
            {
                cam.SetPositionAndRotation(car.TransformPoint(dashOffset), car.rotation * Quaternion.Euler(4f, 0f, 0f));
                return;
            }
            PlaceChase(cam, car, dt, snapMain);
        }

        void PlaceChase(Transform cam, Transform car, float dt, bool snap)
        {
            Vector3 desired = car.TransformPoint(chaseOffset);
            Quaternion look = Quaternion.LookRotation(car.position + car.forward * 8f + Vector3.up * 0.5f - desired);
            if (snap)
            {
                cam.SetPositionAndRotation(desired, look);
                return;
            }
            float k = 1f - Mathf.Exp(-8f * dt);
            cam.position = Vector3.Lerp(cam.position, desired, k);
            cam.rotation = Quaternion.Slerp(cam.rotation, Quaternion.LookRotation(car.position + car.forward * 8f + Vector3.up * 0.5f - cam.position), k);
        }

        void UpdateOverview(float dt)
        {
            mainCamera.fieldOfView = 60f;
            mainCamera.nearClipPlane = 0.3f;
            // Arrow keys only: W/A/S/D are camera shortcuts (S = street cams, D = director).
            float x = (Input.GetKey(KeyCode.RightArrow) ? 1f : 0f) - (Input.GetKey(KeyCode.LeftArrow) ? 1f : 0f);
            float z = (Input.GetKey(KeyCode.UpArrow) ? 1f : 0f) - (Input.GetKey(KeyCode.DownArrow) ? 1f : 0f);
            overviewPosition += new Vector3(x, 0f, z) * panSpeed * Time.unscaledDeltaTime;
            overviewPosition += Quaternion.Euler(overviewEuler) * Vector3.forward * Input.mouseScrollDelta.y * 15f;
            Transform cam = mainCamera.transform;
            if (snapMain) { cam.SetPositionAndRotation(overviewPosition, Quaternion.Euler(overviewEuler)); return; }
            float k = 1f - Mathf.Exp(-5f * Time.unscaledDeltaTime);
            cam.position = Vector3.Lerp(cam.position, overviewPosition, k);
            cam.rotation = Quaternion.Slerp(cam.rotation, Quaternion.Euler(overviewEuler), k);
        }

        void UpdateStreetCam(StreetCam sc, float dt)
        {
            Transform cam = mainCamera.transform;
            mainCamera.nearClipPlane = 0.3f;

            // Track the nearest agent car the camera can actually see, otherwise watch the intersection.
            Transform target = null;
            float best = float.MaxValue;
            foreach (var v in Cars)
            {
                if (!CanSee(sc, v.agent.transform.position)) continue;
                float d = (v.agent.transform.position - sc.position).sqrMagnitude;
                if (d < best) { best = d; target = v.agent.transform; }
            }
            sc.tracked = target;
            Vector3 lookAt = target != null ? target.position + Vector3.up : sc.lookAtDefault;
            float dist = Vector3.Distance(sc.position, lookAt);
            float fov = target != null ? Mathf.Clamp(2f * Mathf.Atan(9f / dist) * Mathf.Rad2Deg, 18f, 60f) : 60f;

            Quaternion rot = Quaternion.LookRotation(lookAt - sc.position);
            if (snapMain)
            {
                cam.SetPositionAndRotation(sc.position, rot);
                mainCamera.fieldOfView = fov;
                return;
            }
            float k = 1f - Mathf.Exp(-4f * dt);
            cam.SetPositionAndRotation(sc.position, Quaternion.Slerp(cam.rotation, rot, k));
            mainCamera.fieldOfView = Mathf.Lerp(mainCamera.fieldOfView, fov, k);
        }

        void UpdateDirector(float dt)
        {
            if (directorCar == null && Cars.Count > 0) directorCar = Cars[0].agent;
            if (directorCar == null) return;
            switch (shotKind)
            {
                case 0: FollowCar(mainCamera.transform, directorCar.transform, false, dt); break;
                case 1: if (directorStreetCam >= 0) UpdateStreetCam(StreetCams[directorStreetCam], dt); break;
                case 2: UpdateOverview(dt); break;
                case 3: FollowCar(mainCamera.transform, directorCar.transform, true, dt); break;
            }
        }

        // ================================================================== Map overlay & sensors
        void UpdateMapOverlay(CarView v)
        {
            Transform t = v.agent.transform;
            v.icon.position = new Vector3(t.position.x, 20f, t.position.z);
            v.icon.rotation = Quaternion.Euler(0f, t.eulerAngles.y, 0f);
            v.iconLabel.position = new Vector3(t.position.x, 21f, t.position.z);

            var route = v.agent.Route;
            bool has = route != null && route.HasRoute;
            v.destination.gameObject.SetActive(has);
            v.destinationLabel.gameObject.SetActive(has);
            if (!has) { v.mapRoute.positionCount = 0; return; }

            var last = route.Waypoints[route.Waypoints.Count - 1].position;
            v.destination.position = new Vector3(last.x, 19f, last.z);
            v.destinationLabel.position = new Vector3(last.x, 20f, last.z);

            int count = route.Waypoints.Count - route.Index + 1;
            v.mapRoute.positionCount = count;
            v.mapRoute.SetPosition(0, new Vector3(t.position.x, 15f, t.position.z));
            for (int i = 1; i < count; i++)
            {
                var p = route.Waypoints[route.Index + i - 1].position;
                v.mapRoute.SetPosition(i, new Vector3(p.x, 15f, p.z));
            }
        }

        static void HideRays(CarView v)
        {
            foreach (var l in v.rayLines)
                if (l.enabled) l.enabled = false;
        }

        void UpdateSensorRays(CarView v)
        {
            if (v.rays == null) return;
            if (!showSensors) { HideRays(v); return; }

            var input = v.rays.GetRayPerceptionInput();
            var output = RayPerceptionSensor.Perceive(input);
            var outs = output.RayOutputs;
            if (outs == null) return;

            while (v.rayLines.Count < outs.Length)
            {
                var go = new GameObject("Sensor Ray") { layer = SensorLayer };
                go.transform.SetParent(overlayRoot, false);
                var lr = go.AddComponent<LineRenderer>();
                lr.useWorldSpace = true;
                lr.positionCount = 2;
                lr.widthMultiplier = 0.08f;
                lr.sharedMaterial = rayMaterial;
                lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                lr.receiveShadows = false;
                v.rayLines.Add(lr);
            }

            for (int i = 0; i < v.rayLines.Count; i++)
            {
                var lr = v.rayLines[i];
                if (i >= outs.Length) { lr.enabled = false; continue; }
                var o = outs[i];
                Vector3 end = o.HasHit ? Vector3.Lerp(o.StartPositionWorld, o.EndPositionWorld, o.HitFraction) : o.EndPositionWorld;
                Color c = new Color(0.3f, 1f, 0.4f, 0.35f);  // nothing seen
                if (o.HasHit)
                {
                    string tag = o.HitTagIndex >= 0 && o.HitTagIndex < input.DetectableTags.Count ? input.DetectableTags[o.HitTagIndex] : "";
                    c = tag == CityTags.Car ? new Color(1f, 0.15f, 0.15f, 0.95f)
                      : tag == CityTags.Obstacle ? new Color(1f, 0.55f, 0f, 0.95f)
                      : tag == CityTags.Building ? new Color(0.4f, 0.7f, 1f, 0.8f)
                      : tag == CityTags.Prop ? new Color(0.85f, 0.4f, 1f, 0.9f)
                      : new Color(1f, 1f, 1f, 0.6f);
                }
                lr.enabled = true;
                lr.startColor = c;
                lr.endColor = c;
                lr.SetPosition(0, o.StartPositionWorld);
                lr.SetPosition(1, end);
            }
        }

        // ================================================================== HUD
        void InitStyles()
        {
            if (titleStyle != null) return;
            titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 18, fontStyle = FontStyle.Bold, richText = true };
            titleStyle.normal.textColor = Color.white;
            labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 14, richText = true };
            labelStyle.normal.textColor = Color.white;
            smallStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, richText = true };
            smallStyle.normal.textColor = new Color(0.9f, 0.9f, 0.9f);
            tileStyle = new GUIStyle(smallStyle) { fontSize = 11, wordWrap = true };
            bannerStyle = new GUIStyle(GUI.skin.box) { fontSize = 20, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, richText = true, wordWrap = true };
            bannerStyle.normal.textColor = Color.white;
            bannerStyle.normal.background = MakeTex(new Color(0.75f, 0.1f, 0.1f, 0.85f));
            boxStyle = new GUIStyle(GUI.skin.box);
            boxStyle.normal.background = MakeTex(new Color(0f, 0f, 0f, 0.55f));
            recStyle = new GUIStyle(labelStyle) { fontSize = 16, fontStyle = FontStyle.Bold };
        }

        void OnGUI()
        {
            if (envs.Count == 0) return;
            InitStyles();
            float W = Screen.width, H = Screen.height;

            // ---- Top bar
            bool training = Academy.IsInitialized && Academy.Instance.IsCommunicatorOn;
            string state = !training ? "<color=#fd5>DEMO</color> (trained model / heuristic)"
                : CityMasterAgent.MasterLearns ? "<color=#5f5>TRAINING</color> cars + master"
                : "<color=#5f5>TRAINING</color> stage 1: cars only (master uses quickest-route rule)";
            GUI.Box(new Rect(0, 0, W, TopBar), GUIContent.none, boxStyle);
            string steps = Academy.IsInitialized ? $"   |   Step {Academy.Instance.TotalStepCount:N0}" : "";
            string env = mode == ViewMode.AllEnvs ? $"{envs.Count} environments" : $"ENV {envIndex + 1}/{envs.Count}  ([ ] to switch, E = all)";
            GUI.Label(new Rect(10, 4, W - 20, 24),
                $"<b>{ModeTitle()}</b>   |   {env}   |   {state}{steps}   |   Time x{Time.timeScale:0.#}   |   H = help", labelStyle);

            // ---- Master logs: only the environment on screen
            foreach (var e in envs)
            {
                bool current = e == Env;
                e.master.showGui = current && showMasterLog && mode != ViewMode.AllEnvs;
                e.master.logToConsole = current;
                if (current)
                    e.master.guiRect = mode == ViewMode.Grid || mode == ViewMode.Map
                        ? new Rect(10, H - 290, 430, 280)
                        : new Rect(10, 96, 430, 280);   // below the camera captions
            }

            // ---- Per-mode panels
            switch (mode)
            {
                case ViewMode.AllEnvs:
                    foreach (var e in envs) TileLabel(e);
                    break;
                case ViewMode.Grid:
                    PanelLabel(mapCam.rect, $"<b>CONTROL CENTRE MAP  -  ENV {envIndex + 1}</b>  -  coloured lines = planned routes, D = destination, red road = closed, orange = congested");
                    for (int i = 0; i < Cars.Count; i++)
                    {
                        PanelLabel(Cars[i].cam.rect, CarLine(Cars[i].agent, i));
                        Rect r = ToGuiRect(Cars[i].cam.rect);
                        GUI.Box(new Rect(r.x, r.y, 4, r.height), GUIContent.none, ColorBox(Cars[i].agent.carColor));
                    }
                    break;
                case ViewMode.Map:
                    PanelLabel(mapCam.rect, $"<b>CONTROL CENTRE MAP  -  ENV {envIndex + 1}</b>  -  routes planned by the Master agent");
                    break;
                case ViewMode.FollowCar:
                    if (followIndex < Cars.Count) CarCard(Cars[followIndex].agent, followIndex, dashcam ? "DASH CAM" : "CHASE CAM");
                    break;
                case ViewMode.StreetCam:
                    if (StreetCams.Count > 0) StreetCamHud(StreetCams[streetIndex]);
                    break;
                case ViewMode.Director:
                    if (shotKind == 1 && directorStreetCam >= 0) StreetCamHud(StreetCams[directorStreetCam]);
                    else if ((shotKind == 0 || shotKind == 3) && directorCar != null)
                        CarCard(directorCar, Cars.FindIndex(c => c.agent == directorCar), shotKind == 3 ? "DASH CAM" : "CHASE CAM");
                    break;
            }

            if (mapCam.enabled && mode != ViewMode.Grid && mode != ViewMode.Map)
                PanelLabel(mapCam.rect, $"<b>MAP  -  ENV {envIndex + 1}</b>");

            // ---- Event banner (current environment only)
            if (mode != ViewMode.AllEnvs && bannerTimer > 0f && !string.IsNullOrEmpty(banner))
            {
                float bw = Mathf.Min(760f, W - 40f);
                GUI.Box(new Rect((W - bw) * 0.5f, 42f, bw, 46f), banner, bannerStyle);
            }

            // ---- Ray legend
            if (showSensors && mode != ViewMode.Map && mode != ViewMode.AllEnvs)
                GUI.Label(new Rect(W - 470, H - 24, 460, 22),
                    "Sensor rays: <color=#f44>car</color>  <color=#f90>road block</color>  <color=#6bf>building</color>  <color=#d6f>tree/pole</color>  <color=#5f6>clear</color>  (R)", smallStyle);

            if (showHelp) HelpPanel(W, H);
        }

        /// <summary>Caption on an overhead tile: totals for that environment, plus its latest event.</summary>
        void TileLabel(EnvView e)
        {
            int arrived = 0, onTime = 0, failed = 0;
            foreach (var v in e.cars)
            {
                if (v.agent == null) continue;
                arrived += v.agent.Arrivals;
                onTime += v.agent.OnTimeArrivals;
                failed += v.agent.Failures;
            }
            int blocks = e.master.traffic != null ? e.master.traffic.ActiveRoadBlocks : 0;
            Rect r = ToGuiRect(e.tileCam.rect);
            bool flash = e.flashTimer > 0f && !string.IsNullOrEmpty(e.flash);
            float h = flash ? 52f : 36f;
            GUI.Box(new Rect(r.x, r.y, r.width, h), GUIContent.none, boxStyle);
            if (e == Env) GUI.Box(new Rect(r.x, r.y, r.width, 3), GUIContent.none, ColorBox(new Color(1f, 0.85f, 0.2f)));
            string text = $"<b>ENV {e.index + 1}</b>   arrived {arrived}  (<color=#5f5>on time {onTime}</color>)   <color=#f66>failed {failed}</color>\n" +
                          $"road blocks {blocks}   master reward {e.master.GetCumulativeReward():0.0}";
            if (flash) text += $"\n<color=#f88>{e.flash}</color>";
            GUI.Label(new Rect(r.x + 6, r.y + 2, r.width - 8, h), text, tileStyle);
        }

        string ModeTitle()
        {
            switch (mode)
            {
                case ViewMode.AllEnvs: return "ALL ENVIRONMENTS  (click one to open it)";
                case ViewMode.Grid: return "MULTI-VIEW";
                case ViewMode.Map: return "CONTROL CENTRE MAP";
                case ViewMode.Overview: return "CITY OVERVIEW";
                case ViewMode.FollowCar: return $"FOLLOWING CAR {followIndex + 1}";
                case ViewMode.StreetCam: return "STREET CAMERAS";
                default: return "AUTO DIRECTOR";
            }
        }

        string CarLine(CarAgent a, int i)
        {
            var c = a.Car;
            string road = c.CurrentSegment != null ? c.CurrentSegment.roadName : (c.CurrentIntersection != null ? "intersection" : "off road");
            string speedCol = c.IsOverSpeedLimit ? "#f55" : "#fff";
            return $"<b>CAR {i + 1}</b> {a.carLabel.Replace($"Car {i + 1} ", "")}   " +
                   $"<color={speedCol}>{c.SpeedKmh:0}</color>/{c.CurrentSpeedLimitKmh:0} km/h   {road}\n" +
                   (a.HasTrip ? $"trip <color={(a.IsLate ? "#f55" : a.TripElapsed > a.TripExpectedTime ? "#fd5" : "#5f5")}>{a.TripElapsed:0}s</color> / deadline {a.TripDeadline:0}s   " : "") +
                   $"reward {a.GetCumulativeReward():0.00}   ep {a.CompletedEpisodes + 1}   on time {a.OnTimeArrivals}/{a.Arrivals}   failed {a.Failures}   <i>{a.Status}</i>";
        }

        void CarCard(CarAgent a, int i, string camName)
        {
            if (a == null || i < 0) return;
            float W = Screen.width;
            Rect r = new Rect(W * 0.5f - 300f, Screen.height - 96f, 600f, 86f);
            GUI.Box(r, GUIContent.none, boxStyle);
            GUI.Box(new Rect(r.x, r.y, 6, r.height), GUIContent.none, ColorBox(a.carColor));
            GUI.Label(new Rect(r.x + 14, r.y + 4, r.width - 20, 24), $"<b>{camName}  -  ENV {envIndex + 1}  -  {a.carLabel}</b>   (V switches chase / dash)", labelStyle);
            GUI.Label(new Rect(r.x + 14, r.y + 28, r.width - 20, 56), CarLine(a, i), labelStyle);
        }

        void StreetCamHud(StreetCam sc)
        {
            float W = Screen.width;
            bool blink = Mathf.Repeat(Time.unscaledTime, 1f) < 0.6f;
            GUI.Label(new Rect(20, 40, 700, 26), (blink ? "<color=#f33>●</color> " : "   ") + $"<b>REC</b>   ENV {envIndex + 1}   " + sc.name, recStyle);
            GUI.Label(new Rect(W - 230, 40, 220, 26), System.DateTime.Now.ToString("yyyy-MM-dd  HH:mm:ss"), recStyle);
            string tracking = sc.tracked != null ? $"tracking {sc.tracked.GetComponent<CarAgent>().carLabel}" : "no agent car in range";
            GUI.Label(new Rect(20, 64, 600, 22), tracking + "   (S = next camera)", smallStyle);
        }

        void PanelLabel(Rect viewport, string text)
        {
            Rect r = ToGuiRect(viewport);
            float y = Mathf.Max(r.y, TopBar); // keep clear of the top bar
            GUI.Box(new Rect(r.x, y, r.width, 40), GUIContent.none, boxStyle);
            GUI.Label(new Rect(r.x + 10, y + 2, r.width - 14, 38), text, smallStyle);
        }

        void HelpPanel(float W, float H)
        {
            Rect r = new Rect(W * 0.5f - 240, H * 0.5f - 205, 480, 410);
            GUI.Box(r, GUIContent.none, boxStyle);
            GUI.Label(new Rect(r.x + 16, r.y + 10, r.width - 30, r.height - 20),
                "<b>CAMERA CONTROLS</b>\n\n" +
                "E          All environments, overhead (click one to open)\n" +
                "[  ]       Previous / next environment\n" +
                "F1..F10    Jump to environment 1..10\n\n" +
                "G          Multi-view: map + all car cams\n" +
                "M          Full-screen control-centre map\n" +
                "0 / O      City overview (arrow keys pan, wheel zoom)\n" +
                "1 2 3      Follow a car,  V = chase / dash cam\n" +
                "S          Street CCTV cams (press again: next)\n" +
                "D          Auto director (cuts to events)\n" +
                "R          Sensor rays on / off\n" +
                "N          Minimap on / off\n" +
                "Tab        Master agent log on / off\n" +
                "H          Close help", labelStyle);
        }

        Rect ToGuiRect(Rect viewport) =>
            new Rect(viewport.x * Screen.width, (1f - viewport.y - viewport.height) * Screen.height,
                     viewport.width * Screen.width, viewport.height * Screen.height);

        readonly Dictionary<Color, GUIStyle> colorBoxes = new Dictionary<Color, GUIStyle>();
        GUIStyle ColorBox(Color c)
        {
            if (!colorBoxes.TryGetValue(c, out var s))
            {
                s = new GUIStyle(GUI.skin.box);
                s.normal.background = MakeTex(c);
                colorBoxes[c] = s;
            }
            return s;
        }

        // ================================================================== Helpers
        static Texture2D MakeTex(Color c)
        {
            var t = new Texture2D(1, 1);
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        static Material MakeUnlitMaterial(Color c)
        {
            var sh = Shader.Find("Universal Render Pipeline/Unlit");
            if (sh == null) sh = Shader.Find("Unlit/Color");
            var m = new Material(sh);
            m.SetColor("_BaseColor", c);
            m.SetColor("_Color", c);
            return m;
        }

        static Material MakeLitMaterial(Color c)
        {
            var sh = Shader.Find("Universal Render Pipeline/Lit");
            if (sh == null) sh = Shader.Find("Standard");
            var m = new Material(sh);
            m.SetColor("_BaseColor", c);
            m.SetColor("_Color", c);
            return m;
        }

        static GameObject Prim(PrimitiveType type, string name, Vector3 pos, Vector3 scale, Material mat, int layer)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            Destroy(go.GetComponent<Collider>());
            go.layer = layer;
            go.transform.position = pos;
            go.transform.localScale = scale;
            var r = go.GetComponent<Renderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = layer == MapLayer ? UnityEngine.Rendering.ShadowCastingMode.Off : UnityEngine.Rendering.ShadowCastingMode.On;
            return go;
        }

        GameObject MapText(Vector3 pos, string text, Color color, float size)
        {
            var go = new GameObject($"Map Text {text}") { layer = MapLayer };
            go.transform.SetParent(overlayRoot, false);
            go.transform.position = pos;
            go.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            var tm = go.AddComponent<TextMesh>();
            tm.text = text;
            tm.font = font;
            tm.fontSize = 64;
            tm.characterSize = size;
            tm.anchor = TextAnchor.MiddleCenter;
            tm.alignment = TextAlignment.Center;
            tm.color = color;
            go.GetComponent<MeshRenderer>().sharedMaterial = font.material;
            return go;
        }
    }
}
