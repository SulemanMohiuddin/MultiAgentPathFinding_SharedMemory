using UnityEngine;

namespace CityTraffic
{
    /// <summary>
    /// Car physics using a kinematic bicycle model on a Rigidbody:
    /// - acceleration, braking, coasting and a slow reverse gear
    /// - steering angle that is rate-limited and shrinks at high speed (no instant spins)
    /// - yaw from wheelbase and steering angle, so the car turns like a car (it cannot rotate in place)
    /// - full lateral grip (no sideways sliding)
    /// - speed limiter that follows the speed limit of the road the car is on
    /// The Rigidbody stays dynamic so collisions are still detected and resolved.
    /// </summary>
    [RequireComponent(typeof(Rigidbody))]
    public class CarController : MonoBehaviour
    {
        [Header("Engine / brakes")]
        public float maxSpeedKmh = 70f;
        [Tooltip("Acceleration at full throttle (m/s^2).")]
        public float accelerationMs2 = 4.5f;
        [Tooltip("Deceleration at full brake (m/s^2).")]
        public float brakeMs2 = 9f;
        [Tooltip("Rolling resistance / engine braking with no input (m/s^2).")]
        public float coastDecelMs2 = 1.2f;
        public float maxReverseKmh = 10f;

        [Header("Steering")]
        public float wheelBase = 2.6f;
        public float maxSteerAngle = 35f;
        [Tooltip("Fraction of max steering angle still available at top speed.")]
        [Range(0.1f, 1f)] public float highSpeedSteerFactor = 0.35f;
        [Tooltip("How fast the steering wheel turns (degrees per second at the wheels).")]
        public float steerSpeed = 120f;

        [Header("Speed limiter")]
        [Tooltip("When on, the car can never go faster than the speed limit of the road it is on.")]
        public bool speedLimiterEnabled = true;
        [Tooltip("Allowed margin above the speed limit (km/h).")]
        public float limiterToleranceKmh = 0f;
        public float defaultSpeedLimitKmh = 50f;

        [Header("Visuals (optional)")]
        public Transform[] steerPivots;   // front wheel pivots, rotated around Y
        public Transform[] spinPivots;    // all wheels, rotated around X
        public float wheelRadius = 0.35f;
        public Renderer[] brakeLights;
        public Material brakeLightOn;
        public Material brakeLightOff;

        public float SteerInput { get; private set; }
        public float ThrottleInput { get; private set; }
        /// <summary>Signed speed along the car's forward axis (m/s).</summary>
        public float ForwardSpeed { get; private set; }
        public float SpeedKmh => Mathf.Abs(ForwardSpeed) * 3.6f;
        public float CurrentSteerAngle { get; private set; }
        public float CurrentSpeedLimitKmh { get; private set; }
        public RoadSegment CurrentSegment { get; private set; }
        public Intersection CurrentIntersection { get; private set; }
        public bool OnRoad { get; private set; }
        public float MaxSpeedMs => maxSpeedKmh / 3.6f;
        public float SpeedLimitMs => CurrentSpeedLimitKmh / 3.6f;
        public bool IsOverSpeedLimit => SpeedKmh > CurrentSpeedLimitKmh + 2f;
        public float EffectiveMaxSpeedMs => speedLimiterEnabled
            ? Mathf.Min(MaxSpeedMs, (CurrentSpeedLimitKmh + limiterToleranceKmh) / 3.6f)
            : MaxSpeedMs;
        /// <summary>Largest steering angle available at the current speed.</summary>
        public float CurrentMaxSteerAngle =>
            maxSteerAngle * Mathf.Lerp(1f, highSpeedSteerFactor, Mathf.Clamp01(Mathf.Abs(ForwardSpeed) / MaxSpeedMs));

        Rigidbody rb;
        bool brakeLightsShown;

        void Awake()
        {
            rb = GetComponent<Rigidbody>();
            rb.useGravity = false;
            rb.constraints = RigidbodyConstraints.FreezePositionY |
                             RigidbodyConstraints.FreezeRotationX |
                             RigidbodyConstraints.FreezeRotationZ;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.collisionDetectionMode = CollisionDetectionMode.Continuous;
            CurrentSpeedLimitKmh = defaultSpeedLimitKmh;
            SetBrakeLights(false);
        }

        /// <param name="steer">-1 (full left) .. 1 (full right)</param>
        /// <param name="throttle">-1 (full brake / reverse) .. 1 (full throttle)</param>
        public void SetInputs(float steer, float throttle)
        {
            SteerInput = Mathf.Clamp(steer, -1f, 1f);
            ThrottleInput = Mathf.Clamp(throttle, -1f, 1f);
        }

        public void ResetCar(Vector3 position, Quaternion rotation)
        {
            if (rb == null) rb = GetComponent<Rigidbody>();
            rb.velocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.position = position;
            rb.rotation = rotation;
            transform.SetPositionAndRotation(position, rotation);
            ForwardSpeed = 0f;
            CurrentSteerAngle = 0f;
            SetInputs(0f, 0f);
            DetectRoad(position);
        }

        void FixedUpdate()
        {
            float dt = Time.fixedDeltaTime;
            DetectRoad(rb.position);

            // If a collision slowed us down, adopt the real speed.
            float actual = Vector3.Dot(rb.velocity, transform.forward);
            float v = Mathf.Abs(actual) < Mathf.Abs(ForwardSpeed) - 0.5f ? actual : ForwardSpeed;

            // --- Steering (rate limited, reduced at speed) ---
            float targetAngle = SteerInput * CurrentMaxSteerAngle;
            CurrentSteerAngle = Mathf.MoveTowards(CurrentSteerAngle, targetAngle, steerSpeed * dt);

            // --- Longitudinal ---
            float t = ThrottleInput;
            if (t > 0.01f)
            {
                if (v < -0.1f) v = Mathf.MoveTowards(v, 0f, brakeMs2 * t * dt);           // stop reversing first
                else v += accelerationMs2 * t * (1f - 0.4f * Mathf.Clamp01(v / MaxSpeedMs)) * dt;
            }
            else if (t < -0.01f)
            {
                if (v > 0.1f) v = Mathf.MoveTowards(v, 0f, brakeMs2 * -t * dt);           // brake
                else v -= accelerationMs2 * 0.5f * -t * dt;                                // reverse
            }
            else
            {
                v = Mathf.MoveTowards(v, 0f, coastDecelMs2 * dt);
            }

            // --- Speed limiter: never above the road's speed limit (and the car's top speed) ---
            float vMax = EffectiveMaxSpeedMs;
            if (v > vMax) v = Mathf.Max(vMax, v - Mathf.Max(brakeMs2 * 0.5f, accelerationMs2) * dt);
            v = Mathf.Max(v, -maxReverseKmh / 3.6f);
            ForwardSpeed = v;

            // --- Bicycle model yaw ---
            float yawRate = v / wheelBase * Mathf.Tan(CurrentSteerAngle * Mathf.Deg2Rad); // rad/s
            Quaternion rot = rb.rotation * Quaternion.Euler(0f, yawRate * Mathf.Rad2Deg * dt, 0f);
            rb.MoveRotation(rot);
            rb.velocity = rot * Vector3.forward * v;
            rb.angularVelocity = Vector3.zero;

            UpdateVisuals(dt);
        }

        void DetectRoad(Vector3 position)
        {
            // Cast from just under the car's collider so we never hit ourselves.
            if (Physics.Raycast(position + Vector3.up * 0.2f, Vector3.down, out RaycastHit hit, 1f,
                                ~0, QueryTriggerInteraction.Ignore))
            {
                CurrentSegment = hit.collider.GetComponent<RoadSegment>();
                CurrentIntersection = CurrentSegment == null ? hit.collider.GetComponent<Intersection>() : null;
            }
            else
            {
                CurrentSegment = null;
                CurrentIntersection = null;
            }

            OnRoad = CurrentSegment != null || CurrentIntersection != null;
            // Inside an intersection keep the limit of the road we came from.
            if (CurrentSegment != null) CurrentSpeedLimitKmh = CurrentSegment.speedLimitKmh;
        }

        void UpdateVisuals(float dt)
        {
            if (steerPivots != null)
                foreach (var p in steerPivots)
                    if (p) p.localRotation = Quaternion.Euler(0f, CurrentSteerAngle, 0f);

            if (spinPivots != null)
            {
                float deg = ForwardSpeed / Mathf.Max(wheelRadius, 0.05f) * Mathf.Rad2Deg * dt;
                foreach (var w in spinPivots)
                    if (w) w.Rotate(deg, 0f, 0f, Space.Self);
            }

            SetBrakeLights(ThrottleInput < -0.05f || (ThrottleInput <= 0.01f && Mathf.Abs(ForwardSpeed) < 0.2f));
        }

        void SetBrakeLights(bool on)
        {
            if (brakeLights == null || brakeLightOn == null || brakeLightOff == null) return;
            if (on == brakeLightsShown) return;
            brakeLightsShown = on;
            foreach (var r in brakeLights)
                if (r) r.sharedMaterial = on ? brakeLightOn : brakeLightOff;
        }
    }
}
