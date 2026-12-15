using UnityEngine;

namespace CityTraffic
{
    /// <summary>Road works / accident barrier placed on a road segment by the TrafficManager.</summary>
    public class RoadObstacle : MonoBehaviour
    {
        public RoadSegment segment;
        [Tooltip("True if the barrier closes both directions of the road.")]
        public bool fullClosure = true;
        [Tooltip("For a single-lane closure: the directed edge (lane) that is closed. -1 for a full closure.")]
        public int blockedEdge = -1;
    }
}
