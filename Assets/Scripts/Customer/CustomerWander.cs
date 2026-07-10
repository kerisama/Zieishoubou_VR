using UnityEngine;
using UnityEngine.AI;

[RequireComponent(typeof(NavMeshAgent))]
public class CustomerWander : MonoBehaviour
{
    public NavMeshAgent agent;
    public float wanderRadius = 5f;
    public float waitTimeMin = 1f;
    public float waitTimeMax = 3f;
    public float destinationTolerance = 0.5f;
    public int maxSampleAttempts = 20;

    float waitTimer;
    bool waitingForExternalMove;

    void Awake()
    {
        if (agent == null)
        {
            agent = GetComponent<NavMeshAgent>();
        }

        if (agent == null)
        {
            agent = gameObject.AddComponent<NavMeshAgent>();
        }
    }

    void OnEnable()
    {
        waitTimer = 0f;
        SetNextDestination();
    }

    void Update()
    {
        if (agent == null || !agent.isOnNavMesh)
        {
            return;
        }

        if (agent.pathPending)
        {
            return;
        }

        if (waitingForExternalMove)
        {
            if (agent.remainingDistance > Mathf.Max(destinationTolerance, agent.stoppingDistance))
            {
                return;
            }

            waitingForExternalMove = false;
            waitTimer = Random.Range(waitTimeMin, waitTimeMax);
            return;
        }

        if (agent.remainingDistance > Mathf.Max(destinationTolerance, agent.stoppingDistance))
        {
            return;
        }

        waitTimer -= Time.deltaTime;

        if (waitTimer <= 0f)
        {
            SetNextDestination();
        }
    }

    public void NotifyExternalDestinationSet()
    {
        waitingForExternalMove = true;
    }

    void SetNextDestination()
    {
        if (agent == null || !agent.isOnNavMesh)
        {
            return;
        }

        if (TryGetRandomPoint(transform.position, wanderRadius, out Vector3 destination))
        {
            agent.SetDestination(destination);
            waitTimer = Random.Range(waitTimeMin, waitTimeMax);
        }
    }

    bool TryGetRandomPoint(Vector3 center, float radius, out Vector3 result)
    {
        for (int i = 0; i < maxSampleAttempts; i++)
        {
            Vector2 randomCircle = Random.insideUnitCircle * radius;
            Vector3 randomPoint = center + new Vector3(randomCircle.x, 0f, randomCircle.y);

            if (NavMesh.SamplePosition(randomPoint, out NavMeshHit hit, radius, NavMesh.AllAreas))
            {
                result = hit.position;
                return true;
            }
        }

        result = center;
        return false;
    }
}
