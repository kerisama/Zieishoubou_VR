using UnityEngine;
using UnityEngine.AI;

[RequireComponent(typeof(NavMeshAgent))]
public class CustomerMoveAction : MonoBehaviour
{
    public NavMeshAgent agent;
    public CustomerWander wander;
    public float maxMoveDistance = 20f;
    public float navMeshSampleRadius = 2f;
    public LayerMask aimLayerMask = Physics.DefaultRaycastLayers;
    public int fallbackSamples = 10;
    public float commandDuration = 8f;
    public float destinationRefreshDistance = 1.5f;

    Vector3 commandedDirection;
    float commandEndTime;
    bool commandActive;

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

        if (wander == null)
        {
            wander = GetComponent<CustomerWander>();
        }
    }

    public bool MoveToAimDirection(Ray aimRay)
    {
        Vector3 direction = aimRay.direction;
        direction.y = 0f;
        return MoveInDirection(direction);
    }

    public bool MoveInDirection(Vector3 direction)
    {
        if (agent == null || !agent.isOnNavMesh)
        {
            return false;
        }

        direction.y = 0f;

        if (direction.sqrMagnitude <= 0.001f)
        {
            return false;
        }

        direction.Normalize();
        commandedDirection = direction;
        commandEndTime = Time.time + commandDuration;
        commandActive = true;

        if (SetNextCommandDestination())
        {
            return true;
        }

        commandActive = false;
        return false;
    }

    void Update()
    {
        if (!commandActive || agent == null || !agent.isOnNavMesh)
        {
            return;
        }

        if (Time.time >= commandEndTime)
        {
            commandActive = false;
            return;
        }

        if (agent.pathPending)
        {
            return;
        }

        if (agent.remainingDistance <= Mathf.Max(destinationRefreshDistance, agent.stoppingDistance))
        {
            commandActive = SetNextCommandDestination();
        }
    }

    bool SetNextCommandDestination()
    {
        if (TrySetDestination(transform.position + commandedDirection * maxMoveDistance))
        {
            return true;
        }

        for (int i = fallbackSamples - 1; i >= 1; i--)
        {
            float distance = maxMoveDistance * i / fallbackSamples;

            if (TrySetDestination(transform.position + commandedDirection * distance))
            {
                return true;
            }
        }

        return false;
    }

    bool TrySetDestination(Vector3 targetPoint)
    {
        if (NavMesh.SamplePosition(targetPoint, out NavMeshHit navHit, navMeshSampleRadius, NavMesh.AllAreas))
        {
            agent.SetDestination(navHit.position);
            if (wander != null)
            {
                wander.NotifyExternalDestinationSet();
            }

            return true;
        }

        return false;
    }
}
