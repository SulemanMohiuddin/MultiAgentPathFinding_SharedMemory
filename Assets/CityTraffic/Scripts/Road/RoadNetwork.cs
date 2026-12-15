using System;
using System.Collections.Generic;
using UnityEngine;

namespace CityTraffic
{
    /// <summary>
    /// Road graph built from the Intersection and RoadSegment children of this object.
    /// Every RoadSegment becomes two directed edges (one per lane, right-hand traffic).
    /// Provides edge-based Dijkstra routing (no U-turns unless unavoidable) and waypoint generation.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public class RoadNetwork : MonoBehaviour
    {
        [Tooltip("Distance from the road centre line to the centre of each lane.")]
        public float laneOffset = 2.25f;
        [Tooltip("Lane width used for lane-keeping maths.")]
        public float laneWidth = 4.5f;
        [Tooltip("Extra cost (seconds) for a U-turn. U-turns are only used when there is no other way.")]
        public float uTurnPenalty = 300f;

        public Intersection[] Intersections { get; private set; }
        public RoadSegment[] Segments { get; private set; }
        public readonly List<DirectedEdge> Edges = new List<DirectedEdge>();

        readonly Dictionary<long, int> edgeLookup = new Dictionary<long, int>();
        readonly Dictionary<RoadSegment, int[]> segmentEdges = new Dictionary<RoadSegment, int[]>();
        List<int>[] outgoing;
        bool built;

        void Awake() => Build();

        public void Build()
        {
            if (built) return;
            built = true;

            Intersections = GetComponentsInChildren<Intersection>();
            Segments = GetComponentsInChildren<RoadSegment>();
            for (int i = 0; i < Intersections.Length; i++) Intersections[i].id = i;
            for (int i = 0; i < Segments.Length; i++) Segments[i].id = i;

            outgoing = new List<int>[Intersections.Length];
            for (int i = 0; i < outgoing.Length; i++) outgoing[i] = new List<int>();

            foreach (var seg in Segments)
            {
                if (seg.a == null || seg.b == null)
                {
                    Debug.LogWarning($"RoadSegment {seg.name} is missing an intersection reference.", seg);
                    continue;
                }
                int ab = AddEdge(seg, seg.a, seg.b);
                int ba = AddEdge(seg, seg.b, seg.a);
                Edges[ab].reverseId = ba;
                Edges[ba].reverseId = ab;
                segmentEdges[seg] = new[] { ab, ba };
            }
        }

        int AddEdge(RoadSegment seg, Intersection from, Intersection to)
        {
            Vector3 pa = from.Position;
            Vector3 pb = to.Position;
            Vector3 dir = pb - pa;
            dir.y = 0f;
            dir.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, dir);

            var e = new DirectedEdge
            {
                id = Edges.Count,
                from = from.id,
                to = to.id,
                segment = seg,
                direction = dir,
                right = right,
                laneStart = pa + dir * from.HalfSize + right * laneOffset,
                laneEnd = pb - dir * to.HalfSize + right * laneOffset,
            };
            e.laneStart.y = e.laneEnd.y = transform.position.y;
            e.length = Vector3.Distance(e.laneStart, e.laneEnd);
            Edges.Add(e);
            edgeLookup[Key(from.id, to.id)] = e.id;
            outgoing[from.id].Add(e.id);
            return e.id;
        }

        static long Key(int a, int b) => ((long)a << 32) | (uint)b;

        public DirectedEdge GetEdge(int id) => id >= 0 && id < Edges.Count ? Edges[id] : null;

        public int FindEdge(int fromNode, int toNode) =>
            edgeLookup.TryGetValue(Key(fromNode, toNode), out int id) ? id : -1;

        /// <summary>Both directed edges of a segment: [a->b, b->a].</summary>
        public int[] EdgesOfSegment(RoadSegment seg) =>
            seg != null && segmentEdges.TryGetValue(seg, out var e) ? e : Array.Empty<int>();

        /// <summary>The directed edge of <paramref name="seg"/> whose travel direction best matches <paramref name="travelDir"/>.</summary>
        public int EdgeOfSegmentInDirection(RoadSegment seg, Vector3 travelDir)
        {
            var e = EdgesOfSegment(seg);
            if (e.Length < 2) return -1;
            return Vector3.Dot(Edges[e[0]].direction, travelDir) >= 0f ? e[0] : e[1];
        }

        /// <summary>Projection (0..1) of a world position onto the lane of an edge.</summary>
        public float ProgressAlongEdge(int edgeId, Vector3 pos)
        {
            var e = Edges[edgeId];
            return Mathf.Clamp01(Vector3.Dot(pos - e.laneStart, e.direction) / Mathf.Max(e.length, 0.01f));
        }

        public Vector3 PointOnEdge(int edgeId, float t)
        {
            var e = Edges[edgeId];
            return Vector3.Lerp(e.laneStart, e.laneEnd, t);
        }

        /// <summary>
        /// Edge-based Dijkstra from <paramref name="startEdge"/> (the lane the car is on) to <paramref name="goalEdge"/>.
        /// <paramref name="edgeCost"/> returns the traversal cost of an edge in seconds (PositiveInfinity = unusable).
        /// Returns the list of edge ids, starting with startEdge, or null when no route exists.
        /// </summary>
        public List<int> FindRoute(int startEdge, int goalEdge, Func<DirectedEdge, float> edgeCost)
        {
            if (startEdge < 0 || goalEdge < 0) return null;
            int n = Edges.Count;
            var dist = new float[n];
            var prev = new int[n];
            var done = new bool[n];
            for (int i = 0; i < n; i++) { dist[i] = float.PositiveInfinity; prev[i] = -1; }
            dist[startEdge] = 0f;

            // The graph is small (a few hundred edges at most), so a linear-scan Dijkstra is plenty.
            while (true)
            {
                int u = -1;
                float best = float.PositiveInfinity;
                for (int i = 0; i < n; i++)
                    if (!done[i] && dist[i] < best) { best = dist[i]; u = i; }
                if (u < 0) return null;
                if (u == goalEdge) break;
                done[u] = true;

                var eu = Edges[u];
                foreach (int v in outgoing[eu.to])
                {
                    if (done[v]) continue;
                    float c = edgeCost(Edges[v]);
                    if (float.IsPositiveInfinity(c)) continue;
                    if (v == eu.reverseId) c += uTurnPenalty;
                    float nd = dist[u] + c;
                    if (nd < dist[v]) { dist[v] = nd; prev[v] = u; }
                }
            }

            var path = new List<int>();
            for (int e = goalEdge; e >= 0; e = prev[e]) path.Add(e);
            path.Reverse();
            return path;
        }

        /// <summary>Sum of edge costs along a path (the first edge counts half: the car is already on it).</summary>
        public float PathCost(List<int> path, Func<DirectedEdge, float> edgeCost)
        {
            float c = 0f;
            for (int i = 0; i < path.Count; i++)
            {
                float ec = edgeCost(Edges[path[i]]);
                c += i == 0 ? ec * 0.5f : ec;
                if (i > 0 && path[i] == Edges[path[i - 1]].reverseId) c += uTurnPenalty;
            }
            return c;
        }

        public float PathLength(List<int> path)
        {
            float l = 0f;
            foreach (int e in path) l += Edges[e].length;
            return l;
        }

        /// <summary>Converts an edge path to driveable waypoints (lane starts, turn corners, stop lines, destination).</summary>
        public List<Waypoint> BuildWaypoints(List<int> path)
        {
            var wps = new List<Waypoint>();
            for (int i = 0; i < path.Count; i++)
            {
                var e = Edges[path[i]];
                if (i > 0)
                {
                    var p = Edges[path[i - 1]];
                    if (p.reverseId == e.id)
                    {
                        // U-turn: swing through the middle of the intersection
                        Vector3 c = Intersections[p.to].Position + p.direction * 1.5f;
                        c.y = e.laneStart.y;
                        wps.Add(new Waypoint { position = c, edgeId = e.id, kind = WaypointKind.Turn, nodeId = -1 });
                    }
                    else if (Vector3.Dot(p.direction, e.direction) < 0.7f)
                    {
                        Vector3 corner = LineIntersection(p.laneEnd, p.direction, e.laneStart, e.direction);
                        wps.Add(new Waypoint { position = corner, edgeId = e.id, kind = WaypointKind.Turn, nodeId = -1 });
                    }
                }

                wps.Add(new Waypoint { position = e.laneStart, edgeId = e.id, kind = WaypointKind.LaneStart, nodeId = -1 });

                if (i == path.Count - 1)
                    wps.Add(new Waypoint { position = e.Midpoint, edgeId = e.id, kind = WaypointKind.Destination, nodeId = -1 });
                else
                    wps.Add(new Waypoint { position = e.laneEnd, edgeId = e.id, kind = WaypointKind.StopLine, nodeId = e.to });
            }
            return wps;
        }

        static Vector3 LineIntersection(Vector3 p1, Vector3 d1, Vector3 p2, Vector3 d2)
        {
            float cross = d1.x * d2.z - d1.z * d2.x;
            if (Mathf.Abs(cross) < 1e-4f) return (p1 + p2) * 0.5f;
            float t = ((p2.x - p1.x) * d2.z - (p2.z - p1.z) * d2.x) / cross;
            return p1 + d1 * t;
        }

        void OnDrawGizmosSelected()
        {
            if (!built) return;
            Gizmos.color = Color.cyan;
            foreach (var e in Edges)
            {
                Gizmos.DrawLine(e.laneStart + Vector3.up * 0.2f, e.laneEnd + Vector3.up * 0.2f);
                Gizmos.DrawSphere(e.laneEnd + Vector3.up * 0.2f, 0.3f);
            }
        }
    }
}
