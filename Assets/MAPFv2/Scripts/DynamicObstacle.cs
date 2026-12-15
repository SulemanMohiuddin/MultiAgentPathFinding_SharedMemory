using UnityEngine;

namespace MapfV2
{
    /// <summary>Non-cooperative moving obstacle: patrols back and forth along a straight free corridor.</summary>
    [RequireComponent(typeof(Rigidbody))]
    public class DynamicObstacle : MonoBehaviour
    {
        Vector3 a, b; float speed; bool toB = true; Rigidbody rb; Transform root;

        public void Setup(Transform arenaRoot, Vector3 localA, Vector3 localB, float spd)
        {
            root = arenaRoot; a = localA; b = localB; speed = spd; toB = true;
            rb = GetComponent<Rigidbody>();
            rb.isKinematic = true;
            transform.localPosition = a;
        }

        void FixedUpdate()
        {
            if (root == null || speed <= 0f) return;
            var target = toB ? b : a;
            var p = Vector3.MoveTowards(transform.localPosition, target, speed * Time.fixedDeltaTime);
            if ((p - target).sqrMagnitude < 1e-4f) toB = !toB;
            rb.MovePosition(root.TransformPoint(p));
        }
    }
}
