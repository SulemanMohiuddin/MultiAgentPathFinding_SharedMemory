using System.Collections.Generic;
using UnityEngine;

namespace CityTraffic
{
    /// <summary>
    /// Makes the city dynamic: spawns NPC traffic and randomly closes roads with road-work barriers
    /// that are removed again after a while. Also provides safe spawn points and destinations.
    /// The master agent is NOT told about closures; it only learns about them from car reports.
    /// </summary>
    public class TrafficManager : MonoBehaviour
    {
        public RoadNetwork network;

        [Header("NPC traffic")]
        public NpcCar npcPrefab;
        public int npcCount = 8;

        [Header("Road closures")]
        [Tooltip("Barrier across the whole road (both directions).")]
        public RoadObstacle roadBlockPrefab;
        [Tooltip("Barrier across one lane only (one direction).")]
        public RoadObstacle laneBlockPrefab;
        public bool spawnRoadBlocks = true;
        [Tooltip("Chance that a new closure only closes one lane instead of the whole road.")]
        [Range(0f, 1f)] public float singleLaneChance = 0.5f;
        [Tooltip("Where along the road a barrier may appear (0 = start of the road, 1 = end). Keeps barriers out of intersections.")]
        public Vector2 positionAlongRoadRange = new Vector2(0.15f, 0.85f);
        public int maxActiveRoadBlocks = 2;
        public Vector2 roadBlockIntervalRange = new Vector2(15f, 35f);
        public Vector2 roadBlockLifetimeRange = new Vector2(60f, 120f);

        readonly List<NpcCar> npcs = new List<NpcCar>();
        readonly List<(RoadObstacle obstacle, float removeAt)> activeBlocks = new List<(RoadObstacle, float)>();
        float nextBlockTime;

        public IReadOnlyList<NpcCar> Npcs => npcs;
        public int ActiveRoadBlocks => activeBlocks.Count;

        void Awake()
        {
            // Keep simulating when the Unity window loses focus, or the trainer times out and crashes.
            Application.runInBackground = true;
        }

        void Start()
        {
            if (network == null) network = transform.root.GetComponentInChildren<RoadNetwork>(); // own environment only
            network.Build();

            for (int i = 0; i < npcCount && npcPrefab != null; i++)
            {
                var npc = Instantiate(npcPrefab, transform);
                npc.name = $"NPC Car {i + 1}";
                npc.traffic = this;
                npc.GetComponent<RouteFollower>().network = network;
                npcs.Add(npc);
                npc.Spawn();
            }
            nextBlockTime = Time.time + Random.Range(5f, 10f);
        }

        void FixedUpdate()
        {
            float now = Time.time;
            for (int i = activeBlocks.Count - 1; i >= 0; i--)
            {
                if (now >= activeBlocks[i].removeAt || activeBlocks[i].obstacle == null)
                {
                    if (activeBlocks[i].obstacle != null) Destroy(activeBlocks[i].obstacle.gameObject);
                    activeBlocks.RemoveAt(i);
                }
            }

            if (spawnRoadBlocks && roadBlockPrefab != null && now >= nextBlockTime)
            {
                nextBlockTime = now + Random.Range(roadBlockIntervalRange.x, roadBlockIntervalRange.y);
                if (activeBlocks.Count < maxActiveRoadBlocks) TrySpawnRoadBlock();
            }
        }

        public bool IsSegmentClosed(RoadSegment seg)
        {
            foreach (var b in activeBlocks)
                if (b.obstacle != null && b.obstacle.segment == seg) return true;
            return false;
        }

        void TrySpawnRoadBlock()
        {
            var segs = network.Segments;
            for (int attempt = 0; attempt < 10; attempt++)
            {
                var seg = segs[Random.Range(0, segs.Length)];
                if (IsSegmentClosed(seg)) continue;
                var edges = network.EdgesOfSegment(seg);
                if (edges.Length < 2) continue;

                // Random lane (direction), random closure type, random spot along the road.
                var e = network.GetEdge(edges[Random.Range(0, 2)]);
                bool singleLane = laneBlockPrefab != null && Random.value < singleLaneChance;
                float t = Random.Range(positionAlongRoadRange.x, positionAlongRoadRange.y);
                Vector3 laneCentre = network.PointOnEdge(e.id, t);
                Vector3 position = singleLane ? laneCentre : laneCentre - e.right * network.laneOffset; // road centre line

                // Don't drop a barrier on top of a car.
                bool carThere = false;
                foreach (var c in Physics.OverlapBox(position + Vector3.up, new Vector3(6f, 0.8f, 6f), Quaternion.identity, ~0,
                                                     QueryTriggerInteraction.Ignore))
                    if (c.CompareTag(CityTags.Car)) { carThere = true; break; }
                if (carThere) continue;

                var prefab = singleLane ? laneBlockPrefab : roadBlockPrefab;
                var block = Instantiate(prefab, position, Quaternion.LookRotation(e.direction), transform);
                block.segment = seg;
                block.fullClosure = !singleLane;
                block.blockedEdge = singleLane ? e.id : -1;
                block.name = singleLane ? $"LaneBlock ({seg.roadName}, {DirectionName(e.direction)}bound)"
                                        : $"RoadBlock ({seg.roadName})";
                activeBlocks.Add((block, Time.time + Random.Range(roadBlockLifetimeRange.x, roadBlockLifetimeRange.y)));
                return;
            }
        }

        public static string DirectionName(Vector3 d) =>
            Mathf.Abs(d.z) >= Mathf.Abs(d.x) ? (d.z > 0f ? "North" : "South") : (d.x > 0f ? "East" : "West");

        /// <summary>A free spot in the middle part of a random lane, facing the travel direction.</summary>
        public bool TryGetSpawnPose(out Vector3 position, out Quaternion rotation, out int edgeId)
        {
            network.Build();
            for (int attempt = 0; attempt < 30; attempt++)
            {
                edgeId = Random.Range(0, network.Edges.Count);
                var e = network.GetEdge(edgeId);
                if (IsSegmentClosed(e.segment)) continue;
                position = network.PointOnEdge(edgeId, Random.Range(0.15f, 0.45f));
                rotation = Quaternion.LookRotation(e.direction);
                if (Physics.CheckBox(position + Vector3.up * 1f, new Vector3(1.6f, 0.6f, 4.5f), rotation, ~0,
                                     QueryTriggerInteraction.Ignore))
                    continue;
                return true;
            }
            position = Vector3.zero;
            rotation = Quaternion.identity;
            edgeId = -1;
            return false;
        }

        /// <summary>A random lane at least <paramref name="minDistance"/> metres from the start lane.</summary>
        public int RandomDestinationEdge(int startEdge, float minDistance)
        {
            Vector3 from = network.GetEdge(startEdge).Midpoint;
            int fallback = -1;
            for (int attempt = 0; attempt < 30; attempt++)
            {
                int e = Random.Range(0, network.Edges.Count);
                if (e == startEdge || e == network.GetEdge(startEdge).reverseId) continue;
                fallback = e;
                if (Vector3.Distance(from, network.GetEdge(e).Midpoint) >= minDistance) return e;
            }
            return fallback;
        }
    }
}
