using System.Collections.Generic;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Sensors;
using UnityEngine;

namespace MapfV2
{
    /// <summary>
    /// Learned goal assigner (review item 4 / roadmap "fix the master"): a discrete action that
    /// picks one candidate task index for the robot that is waiting, with invalid slots masked.
    /// It writes the choice into the shared memory through the arena. Its episode ends when the
    /// arena episode ends, so returns are finite and entropy / agreement can be tracked.
    /// Reward: per completed task, free-flow time / actual time (0..1); one-shot episodes add
    /// -0.5 per robot that did not reach its goal.
    /// </summary>
    public class MasterAgent : Agent
    {
        public const int MaxCandidates = 8;
        public const int PerCandidate = 7;
        public const int ObservationSize = 4 + MaxCandidates * PerCandidate;
        public const string BehaviorNameConst = "Master";

        public Arena arena;
        readonly List<int> candidates = new List<int>();
        int requestRobot = -1;

        public bool Busy => requestRobot >= 0;

        public void Ask(int robot, List<int> candidateTaskIds)
        {
            requestRobot = robot;
            candidates.Clear(); candidates.AddRange(candidateTaskIds);
            RequestDecision();
        }

        public void ClearRequest() { requestRobot = -1; candidates.Clear(); }

        public override void OnEpisodeBegin() { }

        public override void CollectObservations(VectorSensor sensor)
        {
            if (requestRobot < 0 || arena == null || arena.Grid == null)
            {
                for (int i = 0; i < ObservationSize; i++) sensor.AddObservation(0f);
                return;
            }
            arena.WriteMasterObservation(sensor, requestRobot, candidates);
        }

        public override void WriteDiscreteActionMask(IDiscreteActionMask actionMask)
        {
            int n = Mathf.Max(1, candidates.Count); // always leave slot 0 enabled
            for (int i = n; i < MaxCandidates; i++) actionMask.SetActionEnabled(0, i, false);
        }

        public override void OnActionReceived(ActionBuffers actions)
        {
            if (requestRobot < 0 || candidates.Count == 0) { ClearRequest(); return; }
            int a = Mathf.Clamp(actions.DiscreteActions[0], 0, candidates.Count - 1);
            int robot = requestRobot, task = candidates[a];
            ClearRequest();
            arena.ApplyMasterChoice(robot, task);
        }

        // Without a model the master picks the nearest task for the waiting robot.
        public override void Heuristic(in ActionBuffers actionsOut)
        {
            var d = actionsOut.DiscreteActions;
            int best = 0; float bd = float.MaxValue;
            for (int i = 0; i < candidates.Count; i++)
            {
                float c = arena.MasterTaskDistance(requestRobot, candidates[i]);
                if (c < bd) { bd = c; best = i; }
            }
            d[0] = best;
        }
    }
}
