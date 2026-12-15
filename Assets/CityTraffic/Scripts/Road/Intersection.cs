using UnityEngine;

namespace CityTraffic
{
    /// <summary>A node of the road graph. Usually carries a traffic light.</summary>
    public class Intersection : MonoBehaviour
    {
        public int id;
        [Tooltip("Width/length of the square intersection box (normally equals the road width).")]
        public float size = 9f;
        public TrafficLight trafficLight;

        public float HalfSize => size * 0.5f;
        public Vector3 Position => transform.position;
    }
}
