using System;
using UnityEngine;

namespace CityTraffic
{
    /// <summary>What a car has reported about a road (directed lane).</summary>
    public enum RoadCondition { Clear = 0, Congested = 1, Blocked = 2 }

    public enum LightState { Green = 0, Yellow = 1, Red = 2 }

    public enum WaypointKind
    {
        LaneStart,   // start of a lane, just after an intersection
        StopLine,    // end of a lane, at the traffic light stop line
        Turn,        // corner point inside an intersection
        Destination  // the car's goal (middle of the goal lane)
    }

    [Serializable]
    public struct Waypoint
    {
        public Vector3 position;
        public int edgeId;      // the directed edge (lane) this waypoint belongs to
        public WaypointKind kind;
        public int nodeId;      // StopLine: the intersection ahead, otherwise -1
    }

    /// <summary>One direction of travel on a road segment (a lane).</summary>
    public class DirectedEdge
    {
        public int id;
        public int from;
        public int to;
        public int reverseId = -1;
        public RoadSegment segment;
        public Vector3 direction;  // normalized, flat
        public Vector3 right;      // right-hand side of the direction of travel
        public Vector3 laneStart;  // world position
        public Vector3 laneEnd;    // world position (stop line)
        public float length;       // laneStart -> laneEnd

        public Vector3 Midpoint => (laneStart + laneEnd) * 0.5f;
        public float FreeFlowTime => length / Mathf.Max(segment.SpeedLimitMs, 1f);
    }
}
