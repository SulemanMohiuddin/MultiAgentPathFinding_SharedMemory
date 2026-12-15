using UnityEngine;

namespace CityTraffic
{
    /// <summary>
    /// Scripted background traffic. Drives with the Autopilot to random destinations using
    /// plain shortest paths. NPCs do NOT know about road closures, so they queue behind
    /// barriers and create the congestion the ML cars have to report and route around.
    /// </summary>
    [RequireComponent(typeof(CarController), typeof(RouteFollower))]
    public class NpcCar : MonoBehaviour
    {
        public TrafficManager traffic;
        public float scanRange = 25f;
        [Tooltip("Seconds stuck (not waiting at a red light) before the NPC is respawned elsewhere.")]
        public float stuckRespawnTime = 25f;

        CarController car;
        RouteFollower route;
        float stuckTimer;
        float respawnDelay = -1f;

        void Awake()
        {
            car = GetComponent<CarController>();
            route = GetComponent<RouteFollower>();
            route.DestinationReached += OnDestinationReached;
        }

        public void Spawn()
        {
            if (!traffic.TryGetSpawnPose(out Vector3 pos, out Quaternion rot, out int edge))
            {
                respawnDelay = 1f;
                return;
            }
            car.ResetCar(pos, rot);
            route.ClearRoute(edge);
            stuckTimer = 0f;
            respawnDelay = -1f;
            PlanNewTrip();
        }

        void PlanNewTrip()
        {
            if (!route.TryGetPlanningStart(out int start, out int startIndex)) return;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                int goal = traffic.RandomDestinationEdge(start, 50f);
                var path = traffic.network.FindRoute(start, goal, e => e.FreeFlowTime);
                if (path != null && path.Count > 1)
                {
                    route.SetRoute(path, startIndex, transform.position);
                    return;
                }
            }
        }

        void OnDestinationReached() => PlanNewTrip();

        void FixedUpdate()
        {
            if (respawnDelay >= 0f)
            {
                respawnDelay -= Time.fixedDeltaTime;
                car.SetInputs(0f, 0f);
                if (respawnDelay < 0f) Spawn();
                return;
            }

            route.Tick(transform.position);
            if (!route.HasRoute) PlanNewTrip();

            Autopilot.Drive(car, route, scanRange, out float steer, out float throttle);
            car.SetInputs(steer, throttle);

            bool waitingAtLight = Autopilot.TryGetLightAhead(route, transform.position, out float d, out LightState s)
                                  && s != LightState.Green && d < 25f;
            if (car.SpeedKmh < 2f && !waitingAtLight) stuckTimer += Time.fixedDeltaTime;
            else stuckTimer = 0f;
            if (stuckTimer > stuckRespawnTime || !car.OnRoad && stuckTimer > 3f) Spawn();
        }

        void OnCollisionEnter(Collision collision)
        {
            if (collision.collider.CompareTag(CityTags.Building))
                respawnDelay = 0.5f;
        }
    }
}
