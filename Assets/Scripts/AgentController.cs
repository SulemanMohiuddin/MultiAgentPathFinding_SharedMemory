using System.Collections;
using UnityEngine;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Sensors;

public class AgentController : Agent
{
    public Transform target;
    [SerializeField] private float moveSpeed = 4f;
    public MasterController coordinator;

    private Rigidbody rb;
    Material envMaterial;
    public GameObject env;

    public override void Initialize()
    {
        rb = GetComponent<Rigidbody>();
        envMaterial = env.GetComponent<Renderer>().material;
        envMaterial.color = Color.white;

        // Ensure coordinator is set
        if (coordinator == null)
            coordinator = FindObjectOfType<MasterController>();
    }

    public override void OnEpisodeBegin()
    {
        transform.localPosition = GetValidSpawnPosition(null);
    }

    private Vector3 GetValidSpawnPosition(Vector3? existingObjPosition)
    {
        Vector3 spawnPosition;
        int maxAttempts = 100;
        int attempts = 0;

        do
        {
            spawnPosition = new Vector3(
                Random.Range(-4.3f, 4.3f),
                0.3f,
                Random.Range(-4.3f, 4.3f)
            );
            attempts++;
        } while (
            !IsPositionValid(spawnPosition) ||
            (existingObjPosition.HasValue &&
             !CheckOverlap(spawnPosition, existingObjPosition.Value, 1.0f)) &&
            attempts < maxAttempts
        );

        return spawnPosition;
    }

    private bool IsPositionValid(Vector3 position)
    {
        GameObject[] walls = GameObject.FindGameObjectsWithTag("walls");
        foreach (GameObject wall in walls)
        {
            if (Vector3.Distance(position, wall.transform.localPosition) < 1.0f)
                return false;
        }
        return true;
    }

    public bool CheckOverlap(Vector3 pos1, Vector3 pos2, float minDistance)
    {
        return Vector3.Distance(pos1, pos2) >= minDistance;
    }

    public override void CollectObservations(VectorSensor sensor)
    {
        sensor.AddObservation(transform.localPosition);
        sensor.AddObservation(target.localPosition);
    }

    public override void OnActionReceived(ActionBuffers actions)
    {
        float moveRotate = actions.ContinuousActions[0];
        float moveForward = actions.ContinuousActions[1];

        rb.MovePosition(transform.position + transform.forward * moveForward * moveSpeed * Time.deltaTime);
        transform.Rotate(0f, moveRotate * moveSpeed, 0f, Space.Self);
    }

    public override void Heuristic(in ActionBuffers actionsOut)
    {
        var actions = actionsOut.ContinuousActions;
        actions[0] = Input.GetAxisRaw("Horizontal");
        actions[1] = Input.GetAxisRaw("Vertical");
    }

    private void OnTriggerEnter(Collider other)
    {
        if (coordinator == null)
            coordinator = FindObjectOfType<MasterController>();

        if (other.CompareTag("Goal"))
        {
            envMaterial.color = Color.green;
            AddReward(2f);
            EndEpisode();

            float timeTaken = StepCount * Time.fixedDeltaTime;
            coordinator?.NotifyGoalReached(this, timeTaken);

            // Reset floor color
            coordinator?.ResetFloorColor();
        }

        if (other.CompareTag("walls"))
        {
            envMaterial.color = Color.red;
            AddReward(-1f);
            EndEpisode();

            // Floor turns red
            coordinator?.SetFloorColor(coordinator.collisionColor);
        }

    }
        private void OnCollisionEnter(Collision collision)
{
        if (collision.gameObject.CompareTag("Agent"))
        {
            envMaterial.color = Color.yellow;
            AddReward(-1f);
            EndEpisode();

            coordinator?.SetFloorColor(coordinator.collisionColor);
        }
}

}
