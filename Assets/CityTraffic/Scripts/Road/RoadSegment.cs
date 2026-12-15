using UnityEngine;

namespace CityTraffic
{
    /// <summary>
    /// A two-way road between two intersections. The collider on this object is what cars
    /// ray-cast against to know which road they are on (and therefore the speed limit).
    /// </summary>
    public class RoadSegment : MonoBehaviour
    {
        public int id;
        public string roadName = "Street";
        public Intersection a;
        public Intersection b;

        [Header("Rules")]
        [Tooltip("Speed limit for this road in km/h.")]
        public float speedLimitKmh = 50f;

        [Header("Status visual (shown when a car reports this road)")]
        public Renderer statusOverlay;
        public Material congestedMaterial;
        public Material blockedMaterial;

        public float SpeedLimitMs => speedLimitKmh / 3.6f;

        RoadCondition shownCondition = RoadCondition.Clear;

        public void SetStatusVisual(RoadCondition condition)
        {
            if (statusOverlay == null || condition == shownCondition) return;
            shownCondition = condition;
            statusOverlay.enabled = condition != RoadCondition.Clear;
            if (condition == RoadCondition.Blocked && blockedMaterial != null)
                statusOverlay.sharedMaterial = blockedMaterial;
            else if (condition == RoadCondition.Congested && congestedMaterial != null)
                statusOverlay.sharedMaterial = congestedMaterial;
        }
    }
}
