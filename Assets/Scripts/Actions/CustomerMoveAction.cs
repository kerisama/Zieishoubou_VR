using UnityEngine;
using UnityEngine.AI;

[RequireComponent(typeof(NavMeshAgent))]
public class CustomerMoveAction : MonoBehaviour
{
    public NavMeshAgent agent;
    public float maxMoveDistance = 20f;
    public float navMeshSampleRadius = 2f;
    public LayerMask aimLayerMask = Physics.DefaultRaycastLayers;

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

    public bool MoveToAimDirection(Ray aimRay)
    {
        if (agent == null || !agent.isOnNavMesh)
        {
            return false;
        }

        Vector3 targetPoint = aimRay.origin + aimRay.direction * maxMoveDistance;

        if (Physics.Raycast(aimRay, out RaycastHit hit, maxMoveDistance, aimLayerMask, QueryTriggerInteraction.Ignore))
        {
            targetPoint = hit.point;
        }

        if (NavMesh.SamplePosition(targetPoint, out NavMeshHit navHit, navMeshSampleRadius, NavMesh.AllAreas))
        {
            agent.SetDestination(navHit.position);
            return true;
        }

        return false;
    }
}
