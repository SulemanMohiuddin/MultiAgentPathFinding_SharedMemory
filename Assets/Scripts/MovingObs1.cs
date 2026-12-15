using UnityEngine;
using System.Collections;

public class MovingObs1 : MonoBehaviour
{
    [Header("Environment Reference")]
    public Transform envTransform;

    [Header("Movement Points")]
    public Transform pointA;
    public Transform pointB;

    [Header("Movement Settings")]
    public float speed = 2f;
    public float waitTimeAtEnd = 0f;

    private Transform currentTarget;
    private bool isWaiting = false;

    void Start()
    {
        if (envTransform == null || pointA == null || pointB == null)
        {
            Debug.LogError($"{gameObject.name}: Please assign envTransform, pointA, and pointB.");
            enabled = false;
            return;
        }

        // Parent to the environment to ensure local movement
        transform.SetParent(envTransform, false);
        transform.position = pointA.position;
        currentTarget = pointB;
    }

    void Update()
    {
        if (isWaiting) return;

        transform.position = Vector3.MoveTowards(transform.position, currentTarget.position, speed * Time.deltaTime);

        if (Vector3.Distance(transform.position, currentTarget.position) < 0.01f)
        {
            StartCoroutine(SwitchTargetAfterWait());
        }
    }

    private IEnumerator SwitchTargetAfterWait()
    {
        isWaiting = true;

        if (waitTimeAtEnd > 0f)
            yield return new WaitForSeconds(waitTimeAtEnd);

        currentTarget = (currentTarget == pointA) ? pointB : pointA;
        isWaiting = false;
    }
}
