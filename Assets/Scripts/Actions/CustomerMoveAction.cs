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
    public float followDistance = 2f;
    public float followSideSpacing = 1.1f;
    public float followDestinationRefreshInterval = 0.2f;
    public float followDestinationMoveThreshold = 0.5f;
    public float evacuationPathRefreshInterval = 0.5f;

    Vector3 commandedDirection;
    float commandEndTime;
    bool commandActive;
    Transform followTarget;
    Transform evacuationTarget;
    int followSlotIndex;
    float nextFollowRefreshTime;
    float nextEvacuationRefreshTime;
    Vector3 lastFollowDestination;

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
        followTarget = null;
        evacuationTarget = null;
        SetWanderExternalControl(true);
        commandedDirection = direction;
        commandEndTime = Time.time + commandDuration;
        commandActive = true;

        if (SetNextCommandDestination())
        {
            return true;
        }

        commandActive = false;
        SetWanderExternalControl(false);
        return false;
    }

    public bool FollowTarget(Transform target, int slotIndex)
    {
        if (target == null || agent == null || !agent.isOnNavMesh)
        {
            return false;
        }

        followTarget = target;
        evacuationTarget = null;
        SetWanderExternalControl(true);
        followSlotIndex = slotIndex;
        commandActive = false;
        nextFollowRefreshTime = 0f;

        if (SetNextFollowDestination(true))
        {
            return true;
        }

        followTarget = null;
        SetWanderExternalControl(false);
        return false;
    }

    public void StopFollowing()
    {
        if (followTarget == null)
        {
            return;
        }

        followTarget = null;
        nextFollowRefreshTime = 0f;
        SetWanderExternalControl(false);
    }

    public bool IsFollowing(Transform target)
    {
        return followTarget == target;
    }

    public bool EvacuateTo(Transform exit)
    {
        if (exit == null || agent == null || !agent.isOnNavMesh)
        {
            return false;
        }

        followTarget = null;
        commandActive = false;
        evacuationTarget = exit;
        nextEvacuationRefreshTime = 0f;
        SetWanderExternalControl(true);
        return TrySetDestination(exit.position);
    }

    void Update()
    {
        if (followTarget != null)
        {
            UpdateFollowDestination();
            return;
        }

        if (evacuationTarget != null)
        {
            UpdateEvacuationDestination();
            return;
        }

        if (!commandActive || agent == null || !agent.isOnNavMesh)
        {
            return;
        }

        if (Time.time >= commandEndTime)
        {
            commandActive = false;
            SetWanderExternalControl(false);
            return;
        }

        if (agent.pathPending)
        {
            return;
        }

        if (agent.remainingDistance <= Mathf.Max(destinationRefreshDistance, agent.stoppingDistance))
        {
            commandActive = SetNextCommandDestination();
            if (!commandActive)
            {
                SetWanderExternalControl(false);
            }
        }
    }

    void UpdateEvacuationDestination()
    {
        if (agent == null || !agent.isOnNavMesh)
        {
            return;
        }

        if (evacuationTarget == null)
        {
            return;
        }

        if (Time.time >= nextEvacuationRefreshTime)
        {
            nextEvacuationRefreshTime = Time.time + evacuationPathRefreshInterval;
            TrySetDestination(evacuationTarget.position);
        }
    }

    void UpdateFollowDestination()
    {
        if (agent == null || !agent.isOnNavMesh)
        {
            followTarget = null;
            return;
        }

        if (Time.time < nextFollowRefreshTime)
        {
            return;
        }

        nextFollowRefreshTime = Time.time + followDestinationRefreshInterval;
        SetNextFollowDestination(false);
    }

    bool SetNextFollowDestination(bool force)
    {
        Vector3 targetPoint = GetFollowDestination();

        if (!force && (targetPoint - lastFollowDestination).sqrMagnitude < followDestinationMoveThreshold * followDestinationMoveThreshold)
        {
            return true;
        }

        if (TrySetDestination(targetPoint))
        {
            lastFollowDestination = targetPoint;
            return true;
        }

        return false;
    }

    Vector3 GetFollowDestination()
    {
        Vector3 leaderForward = followTarget.forward;
        leaderForward.y = 0f;

        if (leaderForward.sqrMagnitude <= 0.001f)
        {
            leaderForward = Vector3.forward;
        }

        leaderForward.Normalize();
        Vector3 leaderRight = Vector3.Cross(Vector3.up, leaderForward).normalized;
        float sideOffset = GetFollowSideOffset(followSlotIndex) * followSideSpacing;

        return followTarget.position - leaderForward * followDistance + leaderRight * sideOffset;
    }

    float GetFollowSideOffset(int slotIndex)
    {
        if (slotIndex <= 0)
        {
            return 0f;
        }

        int row = (slotIndex + 1) / 2;
        return slotIndex % 2 == 1 ? -row : row;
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
            if (!agent.SetDestination(navHit.position))
            {
                return false;
            }

            if (wander != null)
            {
                wander.NotifyExternalDestinationSet();
            }

            return true;
        }

        return false;
    }

    void SetWanderExternalControl(bool controlled)
    {
        if (wander != null)
        {
            wander.SetExternalControl(controlled);
        }
    }
}
