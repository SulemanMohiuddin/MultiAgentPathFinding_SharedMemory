using UnityEngine;

namespace MapfV2
{
    /// <summary>
    /// The shared-memory array of one arena: one slot per robot.
    /// The assigner (rule or learned master) writes the goal fields; each robot writes its
    /// own state and short-horizon intent every decision and reads the slots of robots
    /// within communication range. What a robot may read is set by CommMode, so the memory
    /// can be ablated field by field (none / positions / positions + intent).
    /// </summary>
    public class SharedMemory
    {
        public class Slot
        {
            public bool active;
            // written by the assigner
            public bool hasGoal;
            public Vector2Int goalCell;
            public int taskId = -1;
            // written by the robot (arena-local frame)
            public Vector3 position;
            public Vector3 velocity;
            public readonly Vector3[] intent = new Vector3[RobotAgent.MaxIntent];
            public float confidence;
            public float writeTime;
        }

        public readonly Slot[] Slots;
        public long FloatsRead;   // communication load accounting
        public long Reads;

        public SharedMemory(int size)
        {
            Slots = new Slot[size];
            for (int i = 0; i < size; i++) Slots[i] = new Slot();
        }

        public void Clear()
        {
            foreach (var s in Slots)
            {
                s.active = false; s.hasGoal = false; s.taskId = -1;
                s.velocity = Vector3.zero; s.confidence = 0f;
            }
            FloatsRead = 0; Reads = 0;
        }
    }
}
