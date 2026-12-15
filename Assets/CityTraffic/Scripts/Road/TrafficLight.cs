using System;
using System.Collections.Generic;
using UnityEngine;

namespace CityTraffic
{
    [Serializable]
    public class LightHead
    {
        [Tooltip("True = controls north/south (Z axis) traffic, false = east/west (X axis).")]
        public bool northSouth;
        public Renderer red;
        public Renderer yellow;
        public Renderer green;
    }

    /// <summary>
    /// Two-phase signal: north/south green, then east/west green, with yellow and an all-red gap.
    /// </summary>
    public class TrafficLight : MonoBehaviour
    {
        public float greenTime = 14f;
        public float yellowTime = 3f;
        public float allRedTime = 1.5f;
        public bool randomizeOffset = true;
        public float startOffset;

        public List<LightHead> heads = new List<LightHead>();
        public Material redOn, redOff, yellowOn, yellowOff, greenOn, greenOff;

        float timer;
        LightState lastNs = (LightState)(-1);
        LightState lastEw = (LightState)(-1);

        float PhaseLength => greenTime + yellowTime + allRedTime;
        float CycleLength => 2f * PhaseLength;

        void Start()
        {
            if (randomizeOffset) startOffset = UnityEngine.Random.Range(0f, CycleLength);
            timer = startOffset;
            RefreshVisuals();
        }

        void FixedUpdate()
        {
            timer += Time.fixedDeltaTime;
            if (timer >= CycleLength) timer -= CycleLength;
            RefreshVisuals();
        }

        public LightState GetState(bool northSouth)
        {
            bool nsPhase = timer < PhaseLength;
            float local = nsPhase ? timer : timer - PhaseLength;
            if (nsPhase != northSouth) return LightState.Red;
            if (local < greenTime) return LightState.Green;
            if (local < greenTime + yellowTime) return LightState.Yellow;
            return LightState.Red;
        }

        /// <summary>State of the light seen by a car travelling in <paramref name="travelDirection"/>.</summary>
        public LightState GetStateForDirection(Vector3 travelDirection)
        {
            return GetState(Mathf.Abs(travelDirection.z) >= Mathf.Abs(travelDirection.x));
        }

        void RefreshVisuals()
        {
            LightState ns = GetState(true);
            LightState ew = GetState(false);
            if (ns == lastNs && ew == lastEw) return;
            lastNs = ns;
            lastEw = ew;

            foreach (var h in heads)
            {
                LightState s = h.northSouth ? ns : ew;
                if (h.red) h.red.sharedMaterial = s == LightState.Red ? redOn : redOff;
                if (h.yellow) h.yellow.sharedMaterial = s == LightState.Yellow ? yellowOn : yellowOff;
                if (h.green) h.green.sharedMaterial = s == LightState.Green ? greenOn : greenOff;
            }
        }
    }
}
