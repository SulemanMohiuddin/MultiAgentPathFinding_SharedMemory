using System;
using System.Collections.Generic;
using UnityEngine;

namespace CityTraffic
{
    /// <summary>
    /// Holds a car's current route (edge path + waypoints) and tracks progress along it.
    /// Shared by the ML car agents and the scripted NPC traffic.
    /// </summary>
    public class RouteFollower : MonoBehaviour
    {
        public RoadNetwork network;
        public float reachRadius = 3f;
        public float turnReachRadius = 3f;

        [Header("Route line (optional)")]
        public LineRenderer routeLine;
        public float routeLineHeight = 0.3f;

        public readonly List<int> EdgePath = new List<int>();
        public readonly List<Waypoint> Waypoints = new List<Waypoint>();
        public int Index { get; private set; }
        public Vector3 PreviousPoint { get; private set; }
        public int DestinationEdge { get; private set; } = -1;
        /// <summary>The last lane the car was known to be on (kept when the route ends).</summary>
        public int LastEdge { get; private set; } = -1;

        /// <summary>Fired for every waypoint passed. Second argument: the car's position when it passed.</summary>
        public event Action<Waypoint> WaypointReached;
        public event Action DestinationReached;

        public bool HasRoute => Index < Waypoints.Count;
        public Waypoint Current => Waypoints[Index];
        public int CurrentEdge => HasRoute ? Current.edgeId : LastEdge;

        float lineTimer;

        public void ClearRoute(int lastEdge = -1)
        {
            EdgePath.Clear();
            Waypoints.Clear();
            Index = 0;
            DestinationEdge = -1;
            if (lastEdge >= 0) LastEdge = lastEdge;
            UpdateLine(transform.position, true);
        }

        public void SetRoute(List<int> path, int startIndex, Vector3 fromPosition)
        {
            exemptStopLine = null;
            EdgePath.Clear();
            EdgePath.AddRange(path);
            Waypoints.Clear();
            Waypoints.AddRange(network.BuildWaypoints(path));
            Index = Mathf.Clamp(startIndex, 0, Waypoints.Count);
            PreviousPoint = fromPosition;
            DestinationEdge = path[path.Count - 1];
            if (HasRoute) LastEdge = Current.edgeId;
            UpdateLine(fromPosition, true);
        }

        /// <summary>
        /// Route that starts with a U-turn: the car is on the lane opposite to path[0] (its own lane is
        /// blocked ahead), so it first swings across onto path[0] and then follows the route.
        /// </summary>
        public void SetRouteWithUTurn(List<int> path, Vector3 carPosition)
        {
            SetRoute(path, 1, carPosition);
            var e = network.GetEdge(path[0]);
            float t = Vector3.Dot(carPosition - e.laneStart, e.direction);
            Vector3 onLane = e.laneStart + e.direction * t;
            // Point on the opposite lane a little ahead of the car (in its old direction): a natural U-turn arc.
            Vector3 turnPoint = onLane - e.direction * 3.7f;
            turnPoint.y = e.laneStart.y;
            Waypoints.Insert(Index, new Waypoint { position = turnPoint, edgeId = path[0], kind = WaypointKind.Turn, nodeId = -1 });

            // If the U-turn ends right at the stop line, the car physically cannot stop for it.
            exemptStopLine = null;
            if (Index + 1 < Waypoints.Count && Waypoints[Index + 1].kind == WaypointKind.StopLine &&
                Vector3.Distance(turnPoint, Waypoints[Index + 1].position) < 12f)
                exemptStopLine = Waypoints[Index + 1].position;

            UpdateLine(carPosition, true);
        }

        Vector3? exemptStopLine;

        /// <summary>True for a stop line the car could not stop at because a forced U-turn ended on it.</summary>
        public bool IsExemptStopLine(Waypoint wp) =>
            exemptStopLine.HasValue && (wp.position - exemptStopLine.Value).sqrMagnitude < 0.01f;

        /// <summary>
        /// Where a new route for this car must start: the lane it is on (or about to enter) and
        /// the waypoint index inside a freshly built route for that lane. False while turning.
        /// </summary>
        public bool TryGetPlanningStart(out int edge, out int startIndex)
        {
            if (HasRoute)
            {
                var wp = Current;
                edge = wp.edgeId;
                startIndex = wp.kind == WaypointKind.LaneStart ? 0 : 1;
                return wp.kind != WaypointKind.Turn;
            }
            edge = LastEdge;
            startIndex = 1;
            return edge >= 0;
        }

        /// <summary>Edges still ahead of the car, including the one it is on.</summary>
        public IEnumerable<int> RemainingEdges()
        {
            if (!HasRoute) yield break;
            int k = EdgePath.IndexOf(Current.edgeId);
            if (k < 0) yield break;
            for (int i = k; i < EdgePath.Count; i++) yield return EdgePath[i];
        }

        public bool RouteContainsAhead(int edgeId)
        {
            foreach (int e in RemainingEdges())
                if (e == edgeId) return true;
            return false;
        }

        /// <summary>Advance through waypoints the car has reached or driven past.</summary>
        public void Tick(Vector3 pos)
        {
            int guard = 0;
            while (HasRoute && guard++ < 8)
            {
                var wp = Current;
                Vector3 to = wp.position - pos;
                to.y = 0f;
                float dist = to.magnitude;
                Vector3 segDir = PathDirection;

                bool reached;
                if (wp.kind == WaypointKind.StopLine)
                    // Only counts once the car's centre actually crosses the stop line.
                    reached = Vector3.Dot(pos - wp.position, segDir) > 0f && dist < 8f;
                else
                {
                    float r = wp.kind == WaypointKind.Turn ? turnReachRadius : reachRadius;
                    reached = dist < r || (Vector3.Dot(pos - wp.position, segDir) > 0f && dist < 6f);
                }

                if (!reached) break;

                PreviousPoint = wp.position;
                Index++;
                if (HasRoute) LastEdge = Current.edgeId;
                WaypointReached?.Invoke(wp);
                if (wp.kind == WaypointKind.Destination) DestinationReached?.Invoke();
            }

            lineTimer -= Time.fixedDeltaTime;
            if (lineTimer <= 0f) { lineTimer = 0.25f; UpdateLine(pos, false); }
        }

        /// <summary>Direction of the current path piece (previous waypoint -> current waypoint).</summary>
        public Vector3 PathDirection
        {
            get
            {
                if (!HasRoute) return transform.forward;
                Vector3 d = Current.position - PreviousPoint;
                d.y = 0f;
                return d.sqrMagnitude > 0.01f ? d.normalized : transform.forward;
            }
        }

        /// <summary>Signed distance from the path line (positive = right of the path).</summary>
        public float LateralOffset(Vector3 pos)
        {
            if (!HasRoute) return 0f;
            Vector3 dir = PathDirection;
            Vector3 right = Vector3.Cross(Vector3.up, dir);
            Vector3 rel = pos - PreviousPoint;
            rel.y = 0f;
            return Vector3.Dot(rel, right);
        }

        public Vector3 PeekPoint(int ahead)
        {
            if (Waypoints.Count == 0) return transform.position;
            return Waypoints[Mathf.Min(Index + ahead, Waypoints.Count - 1)].position;
        }

        /// <summary>Point on the path roughly <paramref name="lookAhead"/> metres ahead (pure pursuit target).</summary>
        public Vector3 GetLookAheadPoint(Vector3 pos, float lookAhead)
        {
            if (!HasRoute) return pos + transform.forward * lookAhead;

            // Project onto the current path piece, then walk forward along the remaining waypoints.
            Vector3 a = PreviousPoint;
            Vector3 b = Current.position;
            Vector3 ab = b - a; ab.y = 0f;
            float len = ab.magnitude;
            Vector3 dir = len > 0.01f ? ab / len : transform.forward;
            float along = Mathf.Clamp(Vector3.Dot(pos - a, dir), 0f, len);
            float remaining = lookAhead;
            float pieceLeft = len - along;
            Vector3 cursor = a + dir * along;

            int i = Index;
            while (true)
            {
                if (remaining <= pieceLeft) return cursor + dir * remaining;
                remaining -= pieceLeft;
                cursor = Waypoints[i].position;
                if (Waypoints[i].kind == WaypointKind.Destination || i + 1 >= Waypoints.Count) return cursor;
                Vector3 next = Waypoints[i + 1].position - cursor; next.y = 0f;
                pieceLeft = next.magnitude;
                dir = pieceLeft > 0.01f ? next / pieceLeft : dir;
                i++;
            }
        }

        /// <summary>The next stop line on the current lane, if the car is heading to one.</summary>
        public bool TryGetStopLineAhead(Vector3 pos, out float distance, out Waypoint stopLine)
        {
            distance = 0f;
            stopLine = default;
            if (!HasRoute) return false;
            for (int i = Index; i < Mathf.Min(Index + 2, Waypoints.Count); i++)
            {
                var wp = Waypoints[i];
                if (wp.kind == WaypointKind.StopLine)
                {
                    Vector3 d = wp.position - pos; d.y = 0f;
                    distance = d.magnitude;
                    stopLine = wp;
                    return true;
                }
                if (wp.kind != WaypointKind.LaneStart) return false;
            }
            return false;
        }

        /// <summary>Distance to the next turn corner (or destination) within the next few waypoints.</summary>
        public float DistanceToNextTurn(Vector3 pos)
        {
            if (!HasRoute) return float.PositiveInfinity;
            float d = Vector3.Distance(pos, Current.position);
            for (int i = Index; i < Mathf.Min(Index + 3, Waypoints.Count); i++)
            {
                if (i > Index) d += Vector3.Distance(Waypoints[i - 1].position, Waypoints[i].position);
                if (Waypoints[i].kind == WaypointKind.Turn || Waypoints[i].kind == WaypointKind.Destination) return d;
            }
            return float.PositiveInfinity;
        }

        void UpdateLine(Vector3 pos, bool force)
        {
            if (routeLine == null) return;
            if (!HasRoute) { routeLine.positionCount = 0; return; }
            int count = Waypoints.Count - Index + 1;
            routeLine.positionCount = count;
            Vector3 up = Vector3.up * routeLineHeight;
            routeLine.SetPosition(0, new Vector3(pos.x, 0f, pos.z) + up);
            for (int i = 1; i < count; i++) routeLine.SetPosition(i, Waypoints[Index + i - 1].position + up);
        }
    }
}
