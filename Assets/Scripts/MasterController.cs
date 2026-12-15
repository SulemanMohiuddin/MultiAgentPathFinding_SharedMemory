using System.Collections.Generic;
using UnityEngine;
using Unity.MLAgents;

[System.Serializable]
public class GoalData
{
    public GameObject goalObject;
    public int priority;
}

public class MasterController : Agent
{
    public GameObject goalPrefab;
    public GameObject env;
    public int initialGoalCount = 3;
    public List<GoalData> goalQueue = new List<GoalData>();
    public List<AgentController> agents = new List<AgentController>();
    public List<Agent1Controller> agent1s = new List<Agent1Controller>();

    private float decisionInterval = 5f;
    private Dictionary<AgentController, float> goalTimers = new Dictionary<AgentController, float>();
    private Dictionary<Agent1Controller, float> agent1Timers = new Dictionary<Agent1Controller, float>();

    public GameObject floorObject;
    public Color collisionColor = Color.red;
    public Color timeoutColor = Color.yellow;
    private Material floorMaterial;
    private Color originalFloorColor;

    public Color highPriorityColor = Color.red;
    public Color mediumPriorityColor = Color.yellow;
    public Color lowPriorityColor = Color.green;

    public override void Initialize()
    {
        if (floorObject != null)
        {
            floorMaterial = floorObject.GetComponent<Renderer>().material;
            originalFloorColor = floorMaterial.color;
        }

        foreach (var agent in agents)
            goalTimers[agent] = 0f;

        foreach (var agent1 in agent1s)
            agent1Timers[agent1] = 0f;
    }

    public override void OnEpisodeBegin()
    {
        ClearGoals();
        SpawnInitialGoals();
        AssignGoalsToAgentList(agents);
        AssignGoalsToAgent1List(agent1s);
        ResetFloorColor();
    }

    private void Update()
    {
        List<AgentController> updatedAgents = new List<AgentController>();
        List<Agent1Controller> updatedAgent1s = new List<Agent1Controller>();

        foreach (var pair in new List<KeyValuePair<AgentController, float>>(goalTimers))
        {
            goalTimers[pair.Key] += Time.deltaTime;

            if (goalTimers[pair.Key] >= decisionInterval)
            {
                var goalData = goalQueue.Find(g => g.goalObject == pair.Key.target?.gameObject);
                if (goalData != null)
                {
                    AddReward(-1f * goalData.priority); // Negative reward
                    SetFloorColor(timeoutColor);

                    RelocateGoal(goalData.goalObject);
                    goalQueue.Remove(goalData);
                    goalQueue.Add(goalData);
                }

                goalTimers[pair.Key] = 0;
                updatedAgents.Add(pair.Key);
            }
        }

        foreach (var pair in new List<KeyValuePair<Agent1Controller, float>>(agent1Timers))
        {
            agent1Timers[pair.Key] += Time.deltaTime;

            if (agent1Timers[pair.Key] >= decisionInterval)
            {
                var goalData = goalQueue.Find(g => g.goalObject == pair.Key.target?.gameObject);
                if (goalData != null)
                {
                    AddReward(-1f * goalData.priority); // Negative reward
                    SetFloorColor(timeoutColor);

                    RelocateGoal(goalData.goalObject);
                    goalQueue.Remove(goalData);
                    goalQueue.Add(goalData);
                }

                agent1Timers[pair.Key] = 0;
                updatedAgent1s.Add(pair.Key);
            }
        }

        AssignGoalsToAgentList(updatedAgents);
        AssignGoalsToAgent1List(updatedAgent1s);
    }

    private void ClearGoals()
    {
        foreach (var goal in goalQueue)
        {
            if (goal.goalObject != null)
                Destroy(goal.goalObject);
        }
        goalQueue.Clear();
    }

    private void SpawnInitialGoals()
    {
        for (int i = 0; i < initialGoalCount; i++)
        {
            SpawnRandomGoal();
        }
    }

    public void SpawnRandomGoal()
    {
        Vector3 localSpawnPosition = GetValidLocalPosition(null);
        GameObject newGoal = Instantiate(goalPrefab, env.transform);
        newGoal.transform.localPosition = localSpawnPosition;

        int randomPriority = Random.Range(1, 4); // 1 = low, 2 = med, 3 = high
        Renderer r = newGoal.GetComponent<Renderer>();
        if (r != null)
        {
            if (randomPriority == 3) r.material.color = highPriorityColor;
            else if (randomPriority == 2) r.material.color = mediumPriorityColor;
            else r.material.color = lowPriorityColor;
        }

        goalQueue.Add(new GoalData { goalObject = newGoal, priority = randomPriority });
    }

    public void RelocateGoal(GameObject goalObject)
    {
        Vector3 localSpawnPosition = GetValidLocalPosition(null);
        goalObject.transform.localPosition = localSpawnPosition;
    }

    private Vector3 GetValidLocalPosition(GameObject referenceObject)
{
    Vector3 spawnPosition = Vector3.zero;
    int maxAttempts = 100;
    int attempts = 0;

    Bounds bounds = goalPrefab.GetComponent<Collider>().bounds;
    Vector3 halfExtents = bounds.extents;

    do
    {
        spawnPosition = new Vector3(
            Random.Range(-4.5f, 4.5f),
            0.3f,
            Random.Range(-4.5f, 4.5f)
        );

        attempts++;
    }
    while (
        !IsSpawnAreaClear(spawnPosition, halfExtents) &&
        attempts < maxAttempts
    );

    if (attempts >= maxAttempts)
    {
        Debug.LogWarning("Max spawn attempts reached. Spawning goal anyway.");
    }

    return spawnPosition;
}

private bool IsSpawnAreaClear(Vector3 center, Vector3 halfExtents)
{
    Collider[] colliders = Physics.OverlapBox(center, halfExtents, Quaternion.identity);
    foreach (var col in colliders)
    {
        if (col.CompareTag("walls"))
        {
            return false; // Invalid if colliding with wall
        }
    }
    return true;
}

    private bool CheckOverlap(Vector3 obj1, Vector3 obj2, float minDistance)
    {
        return Vector3.Distance(obj1, obj2) >= minDistance;
    }

    public void NotifyGoalReached(AgentController agent, float timeTaken)
    {
        var goalData = goalQueue.Find(g => g.goalObject == agent.target?.gameObject);
        if (goalData != null)
        {
            AddReward(2f * goalData.priority); // Positive reward
            RelocateGoal(goalData.goalObject);
        }

        goalTimers[agent] = 0f;
        AssignGoalsToAgentList(new List<AgentController> { agent });
        ResetFloorColor();
    }

    public void NotifyGoalReached(Agent1Controller agent, float timeTaken)
    {
        var goalData = goalQueue.Find(g => g.goalObject == agent.target?.gameObject);
        if (goalData != null)
        {
            AddReward(2f * goalData.priority); // Positive reward
            RelocateGoal(goalData.goalObject);
        }

        agent1Timers[agent] = 0f;
        AssignGoalsToAgent1List(new List<Agent1Controller> { agent });
        ResetFloorColor();
    }

    private void AssignGoalsToAgentList(List<AgentController> agentsToUpdate)
    {
        List<GoalData> availableGoals = new List<GoalData>(goalQueue);

        foreach (var agent in agentsToUpdate)
        {
            if (availableGoals.Count == 0)
                break;

            GoalData closest = availableGoals[0];
            float closestDist = Vector3.Distance(agent.transform.position, closest.goalObject.transform.position);

            foreach (var goal in availableGoals)
            {
                if (goal.goalObject == null) continue;

                float dist = Vector3.Distance(agent.transform.position, goal.goalObject.transform.position);
                if (dist < closestDist)
                {
                    closest = goal;
                    closestDist = dist;
                }
            }

            if (closest.goalObject != null)
            {
                agent.target = closest.goalObject.transform;
                goalTimers[agent] = 0f;
                availableGoals.Remove(closest);
            }
        }
    }

    private void AssignGoalsToAgent1List(List<Agent1Controller> agent1sToUpdate)
    {
        List<GoalData> availableGoals = new List<GoalData>(goalQueue);

        foreach (var agent1 in agent1sToUpdate)
        {
            if (availableGoals.Count == 0)
                break;

            GoalData closest = availableGoals[0];
            float closestDist = Vector3.Distance(agent1.transform.position, closest.goalObject.transform.position);

            foreach (var goal in availableGoals)
            {
                if (goal.goalObject == null) continue;

                float dist = Vector3.Distance(agent1.transform.position, goal.goalObject.transform.position);
                if (dist < closestDist)
                {
                    closest = goal;
                    closestDist = dist;
                }
            }

            if (closest.goalObject != null)
            {
                agent1.target = closest.goalObject.transform;
                agent1Timers[agent1] = 0f;
                availableGoals.Remove(closest);
            }
        }
    }

    public void SetFloorColor(Color color)
    {
        if (floorMaterial != null)
            floorMaterial.color = color;
    }

    public void ResetFloorColor()
    {
        if (floorMaterial != null)
            floorMaterial.color = originalFloorColor;
    }
}
