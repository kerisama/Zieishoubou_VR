using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

public interface IScheduledAgent
{
    bool IsActive();
    void ScheduledTick(float deltaTime);
}

public class AgentDeathState : MonoBehaviour
{
    public bool IsDead { get; private set; }

    public void MarkDead()
    {
        IsDead = true;
    }
}

public class AgentRegistry : MonoBehaviour
{
    public sealed class CustomerRecord
    {
        public CustomerAgentMove Agent;
        public Transform Transform;
        public NavMeshAgent Nav;
        public AgentDeathState Death;
        public bool IsAlive => Agent != null && Agent.isActiveAndEnabled &&
                               (Death == null || !Death.IsDead);
    }

    public sealed class EmployeeRecord
    {
        public EmployeeAgentMove Agent;
        public Transform Transform;
        public NavMeshAgent Nav;
        public AgentDeathState Death;
        public bool IsAlive => Agent != null && Agent.isActiveAndEnabled &&
                               (Death == null || !Death.IsDead);
    }

    public static AgentRegistry Instance { get; private set; }
    public readonly List<CustomerRecord> Customers = new List<CustomerRecord>();
    public readonly List<EmployeeRecord> Employees = new List<EmployeeRecord>();
    public readonly List<Transform> Goals = new List<Transform>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Create()
    {
        if (Instance == null)
        {
            new GameObject("Agent Registry").AddComponent<AgentRegistry>();
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void RegisterSceneGoals()
    {
        if (Instance == null) return;
        Instance.Goals.Clear();
        foreach (GameObject exit in GameObject.FindGameObjectsWithTag("Exit"))
        {
            if (exit != null &&
                TrainingExitUtility.IsConcreteExitTrigger(exit, exit.scene))
            {
                Instance.RegisterGoal(exit.transform);
            }
        }
    }

    void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        DontDestroyOnLoad(gameObject);
    }

    public void Register(CustomerAgentMove customer)
    {
        if (customer == null || Customers.Exists(item => item.Agent == customer)) return;
        Customers.Add(new CustomerRecord
        {
            Agent = customer,
            Transform = customer.transform,
            Nav = customer.GetComponent<NavMeshAgent>(),
            Death = customer.GetComponent<AgentDeathState>()
        });
    }

    public void Register(EmployeeAgentMove employee)
    {
        if (employee == null || Employees.Exists(item => item.Agent == employee)) return;
        Employees.Add(new EmployeeRecord
        {
            Agent = employee,
            Transform = employee.transform,
            Nav = employee.GetComponent<NavMeshAgent>(),
            Death = employee.GetComponent<AgentDeathState>()
        });
    }

    public void Unregister(CustomerAgentMove customer)
    {
        Customers.RemoveAll(item => item.Agent == null || item.Agent == customer);
    }

    public void Unregister(EmployeeAgentMove employee)
    {
        Employees.RemoveAll(item => item.Agent == null || item.Agent == employee);
    }

    public void RegisterGoal(Transform goal)
    {
        if (goal != null && !Goals.Contains(goal)) Goals.Add(goal);
    }
}

public class AgentUpdateScheduler : MonoBehaviour
{
    const float TickInterval = 1f / 20f;

    sealed class ScheduledEntry
    {
        public IScheduledAgent Agent;
        public float LastTickTime;
        public float NextTickTime;
    }

    public static AgentUpdateScheduler Instance { get; private set; }
    readonly List<ScheduledEntry> agents = new List<ScheduledEntry>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Create()
    {
        if (Instance == null)
        {
            new GameObject("Agent Update Scheduler").AddComponent<AgentUpdateScheduler>();
        }
    }

    void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        DontDestroyOnLoad(gameObject);
    }

    void Update()
    {
        float now = Time.time;
        for (int i = agents.Count - 1; i >= 0; i--)
        {
            ScheduledEntry entry = agents[i];
            IScheduledAgent scheduled = entry.Agent;
            Object unityObject = scheduled as Object;
            if (scheduled == null || unityObject == null)
            {
                agents.RemoveAt(i);
            }
            else if (!scheduled.IsActive())
            {
                entry.LastTickTime = now;
                entry.NextTickTime = now + TickInterval;
            }
            else if (now >= entry.NextTickTime)
            {
                float elapsed = Mathf.Clamp(
                    now - entry.LastTickTime,
                    Time.deltaTime,
                    0.25f);
                entry.LastTickTime = now;
                entry.NextTickTime = now + TickInterval;
                scheduled.ScheduledTick(elapsed);
            }
        }
    }

    public void Register(IScheduledAgent scheduled)
    {
        if (scheduled == null || agents.Exists(entry => entry.Agent == scheduled))
        {
            return;
        }

        float now = Time.time;
        float stagger = (agents.Count % 8) * (TickInterval / 8f);
        agents.Add(new ScheduledEntry
        {
            Agent = scheduled,
            LastTickTime = now,
            NextTickTime = now + stagger
        });
    }

    public void Unregister(IScheduledAgent scheduled)
    {
        agents.RemoveAll(entry => entry.Agent == scheduled);
    }
}

public class FireSpreadManager : MonoBehaviour
{
    public static FireSpreadManager Instance { get; private set; }
    readonly List<Vector3> flamePositions = new List<Vector3>();
    int flamePositionsCachedFrame = -1;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Create()
    {
        if (Instance == null)
        {
            new GameObject("Fire Spread Manager").AddComponent<FireSpreadManager>();
        }
    }

    void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        DontDestroyOnLoad(gameObject);
    }

    public IReadOnlyList<Vector3> GetAllFlamePositions()
    {
        // 同一フレーム内では複数のエージェント・複数箇所から呼ばれるため、
        // フレーム単位でキャッシュしFindGameObjectsWithTagの呼び出し回数を抑える
        if (flamePositionsCachedFrame == Time.frameCount)
        {
            return flamePositions;
        }

        flamePositionsCachedFrame = Time.frameCount;
        flamePositions.Clear();
        foreach (GameObject fire in GameObject.FindGameObjectsWithTag("Fire"))
        {
            FireExtinguishable state = fire.GetComponentInParent<FireExtinguishable>();
            if (fire.activeInHierarchy && (state == null || !state.IsExtinguished))
            {
                flamePositions.Add(fire.transform.position);
            }
        }

        return flamePositions;
    }

    public float GetDistanceToNearestFire(Vector3 position)
    {
        float nearest = float.PositiveInfinity;
        foreach (Vector3 flame in GetAllFlamePositions())
        {
            nearest = Mathf.Min(nearest, Vector3.Distance(position, flame));
        }

        return nearest;
    }

    public bool IsGoalBlockedByFire(Vector3 position, float distance)
    {
        return IsPositionNearFire(position, distance);
    }

    public bool IsPositionNearFire(Vector3 position, float distance)
    {
        return GetDistanceToNearestFire(position) < distance;
    }
}
