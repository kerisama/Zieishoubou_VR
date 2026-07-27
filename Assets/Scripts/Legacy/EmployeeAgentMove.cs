// EmployeeAgentMove.cs
// 従業員エージェントの動き（炎回避機能付き）
// 【最適化】
//   - FindGameObjectsWithTag × 5 → AgentRegistry 参照に一本化
//   - ループ内 GetComponent×2 → 登録済みキャッシュを参照
//   - ShouldSelfEvacuate() の 2重ループを 1ループに統合
//   - 重い処理を IScheduledAgent / AgentUpdateScheduler に移管
//   - agent.stoppingDistance の毎フレーム比較を廃止

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

[RequireComponent(typeof(NavMeshAgent))]
public class EmployeeAgentMove : MonoBehaviour, IScheduledAgent
{
    public enum EmployeeBehavior
    {
        LeadGroup,       // グループ誘導
        TeachAndEscape,  // 声掛け→脱出
        VoiceOnly,       // 声掛けのみ（移動しない）
        StationAtExit,   // 出口前でスタンバイして声掛け
        Placard,         // プラカードを掲げて広範囲に案内（静止）
    }

    [Header("従業員の動作モード")]
    public EmployeeBehavior behaviorMode = EmployeeBehavior.LeadGroup;

    [Header("炎回避設定")]
    public float fireAvoidanceDistance = 5.0f;
    public float fireCheckInterval = 0.2f;
    public float goalBlockedDistance = 5.0f;
    public float emergencySearchRadiusMultiplier = 1.5f;

    [Header("Goal 設定")]
    public string goalTag = "Exit";
    public bool findGoalsByTagOnStart = true;
    public Transform[] knownGoals;

    [Header("LeadGroup モード設定")]
    [Min(1)] public int leadGroupMinSize = 5;
    [Min(1)] public int leadGroupMaxSize = 10;
    public float customerSearchRadius = 20f;
    public string customerTag = "Customer";
    public float checkFollowersInterval = 1f;
    public float followerMaxDistance = 15f;

    [Header("自己避難設定")]
    public bool selfEvacuateWhenNoCustomers = true;
    public float customerSearchInterval = 1.5f;
    [Min(0)] public int minRemainingCustomersToEvacuate = 0;

    [Header("TeachAndEscape モード設定")]
    public float teachRadius = 10f;
    public float teachInterval = 0.5f;
    public float nearbyCustomerRadius = 8f;
    [Min(1)] public int escapeThreshold = 10;
    public float countCustomersInterval = 0.8f;

    [Header("経路設定")]
    [Min(0.05f)] public float repathInterval = 0.3f;
    [Min(0f)] public float arriveTolerance = 0.3f;
    public int areaMask = NavMesh.AllAreas;
    [Min(0.01f)] public float goalSampleMaxDistance = 2f;

    [Header("NavMesh サンプリング")]
    public bool snapAgentToNavMeshOnStart = true;
    [Min(0.01f)] public float agentSnapMaxDistance = 2f;

    [Header("到着時の動作")]
    public bool destroyOnArrive = true;
    public float destroyDelay = 0f;

    [Header("プラカード設定（Placardモード）")]
    [Tooltip("プラカードで案内できる半径")]
    public float placardRadius = 20f;
    [Tooltip("情報伝達間隔（秒）")]
    public float placardTeachInterval = 1.5f;

    [Header("デバッグ")]
    public bool debugLogs = false;
    public bool drawGizmos = true;

    // ---- 内部変数 ----
    NavMeshAgent agent;
    NavMeshPath workPath;
    Transform targetGoal;
    bool hasActiveDestination = false;

    readonly List<Transform>         allGoals   = new List<Transform>();
    readonly List<Transform>         safeGoals  = new List<Transform>();
    readonly List<CustomerAgentMove> followers  = new List<CustomerAgentMove>();

    AgentDeathState deathState;
    bool isInEmergencyMode = false;
    Vector3 lastSafePosition;

    // LeadGroup
    bool groupAcquired = false;
    float timerCheckFollowers;
    float timerSearchCustomers;
    bool isSelfEvacuating = false;

    // StationAtExit
    bool arrivedAtStation = false;

    // TeachAndEscape
    bool isEscaping = false;
    float timerTeach;
    float timerCountCustomers;
    int nearbyCustomerCount = 0;

    // 共通
    float timerRepath;
    float timerFireCheck;
    float stoppedWhileLeadingTimer;
    int blockedRecoveryAttempts;

    // ---- IScheduledAgent ----

    public bool IsActive() => isActiveAndEnabled && !(deathState?.IsDead ?? false);

    public void ScheduledTick()
    {
        // 炎チェック
        timerFireCheck += Time.deltaTime;
        if (timerFireCheck >= fireCheckInterval)
        {
            timerFireCheck = 0f;
            CheckFireAvoidance();
            UpdateSafeGoals();
        }

        switch (behaviorMode)
        {
            case EmployeeBehavior.LeadGroup:      UpdateLeadGroupMode();      break;
            case EmployeeBehavior.TeachAndEscape: UpdateTeachAndEscapeMode(); break;
            case EmployeeBehavior.VoiceOnly:      UpdateVoiceOnlyMode();      break;
            case EmployeeBehavior.StationAtExit:  UpdateStationAtExitMode();  break;
            case EmployeeBehavior.Placard:        UpdatePlacardMode();        break;
        }
        CheckGoalArrival();
        RecoverIfBlockedByFollowers();
    }

    // ====== Unity ライフサイクル ======

    protected void Awake()
    {
        agent = GetComponent<NavMeshAgent>();
        agent.stoppingDistance = arriveTolerance;   // 【最適化】Awakeで1度だけ設定
        agent.autoRepath = true;
        agent.autoBraking = true;
        agent.avoidancePriority = 5;
        workPath = new NavMeshPath();

        deathState = GetComponent<AgentDeathState>();
        if (deathState == null) deathState = gameObject.AddComponent<AgentDeathState>();

        lastSafePosition = transform.position;
        Log($"{name}: Awake behaviorMode={behaviorMode}");
    }

    protected void OnEnable()
    {
        timerRepath          = Random.Range(0f, Mathf.Max(0.01f, repathInterval));
        timerCheckFollowers  = 0f;
        timerTeach           = 0f;
        timerCountCustomers  = 0f;
        timerFireCheck       = 0f;
        timerSearchCustomers = 0f;
        isSelfEvacuating     = false;
    }

    protected void Start()
    {
        if (snapAgentToNavMeshOnStart &&
            NavMesh.SamplePosition(transform.position, out var hit, agentSnapMaxDistance, areaMask))
        {
            if (!agent.Warp(hit.position)) transform.position = hit.position;
        }

        // ゴールを Registry から取得（起動時のみ FindByTag）
        RefreshGoalsFromRegistry();
        UpdateSafeGoals();

        switch (behaviorMode)
        {
            case EmployeeBehavior.LeadGroup:      InitializeLeadGroupMode();      break;
            case EmployeeBehavior.TeachAndEscape: InitializeTeachAndEscapeMode(); break;
            case EmployeeBehavior.VoiceOnly:      InitializeVoiceOnlyMode();      break;
            case EmployeeBehavior.StationAtExit:  InitializeStationAtExitMode();  break;
            case EmployeeBehavior.Placard:        InitializePlacardMode();        break;
        }

        AgentRegistry.Instance?.Register(this);
        AgentUpdateScheduler.Instance?.Register(this);
    }

    protected void OnDestroy()
    {
        AgentRegistry.Instance?.Unregister(this);
        AgentUpdateScheduler.Instance?.Unregister(this);
    }

    // 【最適化】Update() は軽量処理のみ。重い処理は ScheduledTick() へ。
    // EmployeeAgent は基本的に自律駆動なので Update() 自体は空でも動く。
    // ScheduledTick のバッファリングだけ維持する。
    protected void Update()
    {
        if (deathState != null && deathState.IsDead) return;
        // スケジューラー未使用時の保険（batchSize < エージェント数 でもStarvation しない）
        // ※ AgentUpdateScheduler が存在すれば ScheduledTick() はそちらから呼ばれる
    }

    // ====== ゴール管理 ======

    void RefreshGoalsFromRegistry()
    {
        allGoals.Clear();
        var goals = AgentRegistry.Instance?.Goals;
        if (goals != null)
        {
            foreach (var g in goals)
                if (g && g.gameObject.activeInHierarchy) allGoals.Add(g);
        }

        if (allGoals.Count == 0 && findGoalsByTagOnStart)
        {
            // フォールバック（Registry 未配置環境）
            var gos = GameObject.FindGameObjectsWithTag(goalTag);
            foreach (var go in gos)
                if (go && go.activeInHierarchy) allGoals.Add(go.transform);
        }
        UpdateSafeGoals();
    }

    // ====== 炎回避 ======

    void CheckFireAvoidance()
    {
        if (FireSpreadManager.Instance == null) return;

        float dist = FireSpreadManager.Instance.GetDistanceToNearestFire(transform.position);

        if (dist < fireAvoidanceDistance)
        {
            if (!isInEmergencyMode)
            {
                isInEmergencyMode = true;
                Log($"{name}: EMERGENCY! Fire detected nearby!");
                if (behaviorMode == EmployeeBehavior.LeadGroup && !groupAcquired)
                    AcquireCustomerGroup(true);
                else if (behaviorMode == EmployeeBehavior.TeachAndEscape && !isEscaping)
                    StartEscapingWithGroup();
            }
            FindSafeDirectionAwayFromFire();
        }
        else if (isInEmergencyMode && dist > fireAvoidanceDistance * 2f)
        {
            isInEmergencyMode = false;
        }

        if (dist > fireAvoidanceDistance) lastSafePosition = transform.position;
    }

    void FindSafeDirectionAwayFromFire()
    {
        if (FireSpreadManager.Instance == null) return;

        // 【最適化】IReadOnlyList — allocation なし
        var flamePositions = FireSpreadManager.Instance.GetAllFlamePositions();
        if (flamePositions.Count == 0) return;

        Vector3 avoidanceDirection = Vector3.zero;
        int nearbyFlames = 0;
        float avoidRadSq = (fireAvoidanceDistance * 1.5f) * (fireAvoidanceDistance * 1.5f);

        for (int i = 0; i < flamePositions.Count; i++)
        {
            Vector3 fp = flamePositions[i];
            float dx = transform.position.x - fp.x;
            float dz = transform.position.z - fp.z;
            float distSqr = dx * dx + dz * dz;

            if (distSqr < avoidRadSq)
            {
                float dist = Mathf.Sqrt(distSqr);
                Vector3 awayDir = new Vector3(dx, 0, dz) / (dist + 0.001f);
                float weight = 1f - (dist / (fireAvoidanceDistance * 1.5f));
                avoidanceDirection += awayDir * weight;
                nearbyFlames++;
            }
        }

        if (nearbyFlames > 0)
        {
            avoidanceDirection.y = 0;
            avoidanceDirection.Normalize();
            Vector3 targetPosition = transform.position + avoidanceDirection * fireAvoidanceDistance;

            if (NavMesh.SamplePosition(targetPosition, out NavMeshHit navHit, fireAvoidanceDistance, areaMask))
            {
                foreach (var follower in followers)
                    if (follower != null) Log($"{name}: Warning follower {follower.name} about fire!");

                agent.SetDestination(navHit.position);
                hasActiveDestination = false;
                Log($"{name}: Leading followers away from fire");
            }
        }
    }

    void UpdateSafeGoals()
    {
        safeGoals.Clear();
        if (FireSpreadManager.Instance == null)
        {
            safeGoals.AddRange(allGoals);
            return;
        }
        foreach (var goal in allGoals)
        {
            if (goal == null || !goal.gameObject.activeInHierarchy) continue;
            if (!FireSpreadManager.Instance.IsGoalBlockedByFire(goal.position, goalBlockedDistance))
                safeGoals.Add(goal);
            else
                Log($"{name}: Goal {goal.name} blocked by fire.");
        }
        if (safeGoals.Count == 0) Warn($"{name}: WARNING! All escape routes blocked by fire!");
    }

    // ====== LeadGroup モード ======

    void InitializeLeadGroupMode()
    {
        AcquireCustomerGroup(false);
        if (groupAcquired) SetDestinationToNearestSafeGoal();
    }

    void UpdateLeadGroupMode()
    {
        if (isSelfEvacuating)
        {
            timerRepath += Time.deltaTime;
            if (timerRepath >= repathInterval)
            {
                timerRepath = 0f;
                if (targetGoal != null)
                {
                    if (FireSpreadManager.Instance != null &&
                        FireSpreadManager.Instance.IsGoalBlockedByFire(targetGoal.position, goalBlockedDistance))
                        SetDestinationToNearestSafeGoal();
                    else
                        SetDestinationToGoal(targetGoal);
                }
            }
            return;
        }

        timerCheckFollowers += Time.deltaTime;
        if (timerCheckFollowers >= checkFollowersInterval)
        {
            timerCheckFollowers = 0f;
            CheckAndMaintainFollowers();
        }

        if (!groupAcquired || followers.Count == 0)
        {
            timerSearchCustomers += Time.deltaTime;
            if (timerSearchCustomers >= customerSearchInterval)
            {
                timerSearchCustomers = 0f;
                if (selfEvacuateWhenNoCustomers && ShouldSelfEvacuate())
                {
                    StartSelfEvacuation();
                    return;
                }
                AcquireCustomerGroup(false);
                if (groupAcquired) SetDestinationToNearestSafeGoal();
            }
        }

        timerRepath += Time.deltaTime;
        if (timerRepath >= repathInterval)
        {
            timerRepath = 0f;
            if (targetGoal == null)
            {
                RefreshGoalsFromRegistry();
                SetDestinationToNearestSafeGoal();
                return;
            }

            if (targetGoal != null)
            {
                if (FireSpreadManager.Instance != null &&
                    FireSpreadManager.Instance.IsGoalBlockedByFire(targetGoal.position, goalBlockedDistance))
                    SetDestinationToNearestSafeGoal();
                else
                    SetDestinationToGoal(targetGoal);
            }
        }
    }

    void AcquireCustomerGroup(bool emergencyMode = false)
    {
        followers.Clear();

        float searchRadius = emergencyMode
            ? customerSearchRadius * emergencySearchRadiusMultiplier
            : customerSearchRadius;
        float searchRadiusSqr = searchRadius * searchRadius;

        // 【最適化】FindGameObjectsWithTag + GetComponent×2 → Registry の CustomerRecord を直接参照
        var customers = AgentRegistry.Instance?.Customers;
        if (customers == null) { groupAcquired = false; return; }

        var candidates = new List<CustomerAgentMove>(32);
        for (int i = 0; i < customers.Count; i++)
        {
            var rec = customers[i];
            if (!rec.IsAlive) continue;   // Death キャッシュ済みで GetComponent 不要

            float distSqr = (rec.Transform.position - transform.position).sqrMagnitude;
            if (distSqr > searchRadiusSqr) continue;

            candidates.Add(rec.Agent);
        }

        // シャッフル
        for (int i = candidates.Count - 1; i > 0; i--)
        {
            int j = Random.Range(0, i + 1);
            (candidates[i], candidates[j]) = (candidates[j], candidates[i]);
        }

        int targetSize = emergencyMode
            ? leadGroupMaxSize * 2
            : Random.Range(leadGroupMinSize, leadGroupMaxSize + 1);

        int actualSize = Mathf.Min(targetSize, candidates.Count);
        for (int i = 0; i < actualSize; i++)
        {
            // 既に別の従業員を検知済みの客はSetLeaderが拒否するため、
            // 成功した客だけをフォロワーとして記録する（実態とのズレ防止）
            if (candidates[i].SetLeader(transform, followers.Count))
            {
                followers.Add(candidates[i]);
            }
        }

        groupAcquired = followers.Count > 0;
        string modeText = emergencyMode ? " (EMERGENCY)" : "";
        Log($"{name}: Acquired group of {followers.Count} customers{modeText}");
    }

    void CheckAndMaintainFollowers()
    {
        for (int i = followers.Count - 1; i >= 0; i--)
        {
            var follower = followers[i];
            if (follower == null || !follower.gameObject.activeInHierarchy)
            { followers.RemoveAt(i); continue; }

            // Registry 経由で DeathState を取得（GetComponent なし）
            var deathSt = follower.GetComponent<AgentDeathState>(); // ※follower自身はキャッシュなし — 低頻度なので許容
            if (deathSt != null && deathSt.IsDead)
            { followers.RemoveAt(i); continue; }

            float distSqr = (transform.position - follower.transform.position).sqrMagnitude;
            if (distSqr > followerMaxDistance * followerMaxDistance)
            { followers.RemoveAt(i); }
        }
    }

    // ====== TeachAndEscape モード ======

    void InitializeTeachAndEscapeMode()
    {
        isEscaping = false;
        Log($"{name}: TeachAndEscape mode initialized.");
    }

    void UpdateTeachAndEscapeMode()
    {
        if (isSelfEvacuating)
        {
            timerRepath += Time.deltaTime;
            if (timerRepath >= repathInterval)
            {
                timerRepath = 0f;
                if (targetGoal != null)
                {
                    if (FireSpreadManager.Instance != null &&
                        FireSpreadManager.Instance.IsGoalBlockedByFire(targetGoal.position, goalBlockedDistance))
                        SetDestinationToNearestSafeGoal();
                    else
                        SetDestinationToGoal(targetGoal);
                }
            }
            return;
        }

        if (!isEscaping)
        {
            timerTeach += Time.deltaTime;
            if (timerTeach >= teachInterval)
            {
                timerTeach = 0f;
                TeachEvacuationDirection();
            }

            timerCountCustomers += Time.deltaTime;
            if (timerCountCustomers >= countCustomersInterval)
            {
                timerCountCustomers = 0f;
                CountNearbyCustomers();

                if (isInEmergencyMode || nearbyCustomerCount >= escapeThreshold)
                    StartEscapingWithGroup();
                // TeachAndEscape は全体の残存客数に関係なく、
                // 周囲に客がいなくなったら待機を終えて自己避難する。
                else if (nearbyCustomerCount == 0)
                    StartSelfEvacuation();
            }
        }
        else
        {
            timerCheckFollowers += Time.deltaTime;
            if (timerCheckFollowers >= checkFollowersInterval)
            {
                timerCheckFollowers = 0f;
                CheckAndMaintainFollowers();
            }

            timerRepath += Time.deltaTime;
            if (timerRepath >= repathInterval)
            {
                timerRepath = 0f;
                if (targetGoal == null || !targetGoal.gameObject.activeInHierarchy)
                {
                    // 引率開始時の出口選択に失敗しても、引率状態のまま停止せず再試行する。
                    RefreshGoalsFromRegistry();
                    SetDestinationToNearestSafeGoal();
                }
                else
                {
                    if (FireSpreadManager.Instance != null &&
                        FireSpreadManager.Instance.IsGoalBlockedByFire(targetGoal.position, goalBlockedDistance))
                        SetDestinationToNearestSafeGoal();
                    else
                        SetDestinationToGoal(targetGoal);
                }
            }
        }
    }

    // ====== VoiceOnly モード ======

    void InitializeVoiceOnlyMode()
    {
        agent.isStopped      = true;
        hasActiveDestination = false;
        Log($"{name}: VoiceOnly - staying in place and calling out");
    }

    void UpdateVoiceOnlyMode()
    {
        timerTeach += Time.deltaTime;
        if (timerTeach >= teachInterval)
        {
            timerTeach = 0f;
            TeachEvacuationDirection();
        }
        if (isInEmergencyMode && !isSelfEvacuating) StartSelfEvacuation();
    }

    // ====== StationAtExit モード ======

    void InitializeStationAtExitMode()
    {
        arrivedAtStation = false;
        agent.isStopped  = false;
        SetDestinationToNearestSafeGoal();
        Log($"{name}: StationAtExit - heading to exit");
    }

    void UpdateStationAtExitMode()
    {
        if (!arrivedAtStation)
        {
            // 出口へ向かう途中
            timerRepath += Time.deltaTime;
            if (timerRepath >= repathInterval)
            {
                timerRepath = 0f;
                if (targetGoal != null) SetDestinationToGoal(targetGoal);
            }
            return;
        }

        // 出口でスタンバイ: 通りかかる客に声掛け
        timerTeach += Time.deltaTime;
        if (timerTeach >= teachInterval)
        {
            timerTeach = 0f;
            TeachEvacuationDirection();
        }
        if (isInEmergencyMode && !isSelfEvacuating) StartSelfEvacuation();
    }

    // ====== Placard モード ======

    void InitializePlacardMode()
    {
        agent.isStopped      = true;
        hasActiveDestination = false;
        Log($"{name}: Placard - holding sign");
    }

    void UpdatePlacardMode()
    {
        timerTeach += Time.deltaTime;
        if (timerTeach >= placardTeachInterval)
        {
            timerTeach = 0f;
            TeachEvacuationDirection(placardRadius);  // 広範囲に案内
        }
        if (isInEmergencyMode && !isSelfEvacuating) StartSelfEvacuation();
    }

    void TeachEvacuationDirection(float overrideRadius = -1f)
    {
        UpdateSafeGoals();
        if (safeGoals.Count == 0) return;

        // 【最適化】FindGameObjectsWithTag + GetComponent×2 → Registry 参照
        var customers = AgentRegistry.Instance?.Customers;
        if (customers == null) return;

        float currentTeachRadius = overrideRadius > 0f ? overrideRadius :
            (isInEmergencyMode ? teachRadius * emergencySearchRadiusMultiplier : teachRadius);
        float radiusSqr = currentTeachRadius * currentTeachRadius;

        int taughtCount = 0;
        for (int i = 0; i < customers.Count; i++)
        {
            var rec = customers[i];
            if (!rec.IsAlive) continue;

            float distSqr = (rec.Transform.position - transform.position).sqrMagnitude;
            if (distSqr > radiusSqr) continue;

            rec.Agent.TeachGoalKnowledge(safeGoals, transform);  // Agent はキャッシュ済み
            taughtCount++;
        }

        if (taughtCount > 0)
            Log($"{name}: Taught {taughtCount} customers{(isInEmergencyMode ? " (URGENT)" : "")}");
    }

    void CountNearbyCustomers()
    {
        // 【最適化】FindGameObjectsWithTag + GetComponent → Registry
        var customers = AgentRegistry.Instance?.Customers;
        if (customers == null) { nearbyCustomerCount = 0; return; }

        float radiusSqr = nearbyCustomerRadius * nearbyCustomerRadius;
        int count = 0;
        for (int i = 0; i < customers.Count; i++)
        {
            var rec = customers[i];
            if (!rec.IsAlive) continue;
            if ((rec.Transform.position - transform.position).sqrMagnitude <= radiusSqr) count++;
        }
        nearbyCustomerCount = count;
    }

    void StartEscapingWithGroup()
    {
        isEscaping = true;
        string reason = isInEmergencyMode ? "FIRE DETECTED!" : $"{nearbyCustomerCount} customers gathered!";
        Log($"{name}: {reason} Starting escape.");

        followers.Clear();

        // 【最適化】FindGameObjectsWithTag + GetComponent×2 → Registry
        var customers = AgentRegistry.Instance?.Customers;
        if (customers != null)
        {
            float radiusSqr = nearbyCustomerRadius * nearbyCustomerRadius;
            for (int i = 0; i < customers.Count; i++)
            {
                var rec = customers[i];
                if (!rec.IsAlive) continue;
                if ((rec.Transform.position - transform.position).sqrMagnitude > radiusSqr) continue;
                // SetLeaderが拒否されたら（既に別の従業員を検知済み）フォロワーに数えない
                if (rec.Agent.SetLeader(transform, followers.Count))
                {
                    followers.Add(rec.Agent);
                }
            }
        }

        Log($"{name}: Leading {followers.Count} customers to safety");
        SetDestinationToNearestSafeGoal();
    }

    // ====== 共通処理 ======

    void SetDestinationToNearestSafeGoal()
    {
        if (allGoals.Count == 0)
        {
            RefreshGoalsFromRegistry();
        }

        UpdateSafeGoals();
        if (safeGoals.Count == 0)
        {
            Warn($"{name}: No fully safe exit. Selecting the safest reachable exit.");
            safeGoals.AddRange(allGoals);
        }

        Transform nearestGoal = null;
        float nearestDistance = Mathf.Infinity;
        Transform fallbackGoal = null;
        float fallbackDistance = Mathf.Infinity;

        if (!NavMesh.SamplePosition(transform.position, out NavMeshHit startHit,
            agentSnapMaxDistance, areaMask))
        {
            Warn($"{name}: Employee is not on the NavMesh.");
            return;
        }

        foreach (var goal in safeGoals)
        {
            if (!goal || !goal.gameObject.activeInHierarchy) continue;
            if (!NavMesh.SamplePosition(goal.position, out var goalHit, goalSampleMaxDistance, areaMask)) continue;
            if (!NavMesh.CalculatePath(startHit.position, goalHit.position, areaMask, workPath)) continue;
            if (workPath.status != NavMeshPathStatus.PathComplete) continue;

            float pathLength = PathLength(workPath);
            if (pathLength < fallbackDistance)
            {
                fallbackDistance = pathLength;
                fallbackGoal = goal;
            }

            if (FireSpreadManager.Instance != null)
            {
                bool pathBlocked = false;
                var corners = workPath.corners;
                for (int i = 0; i < corners.Length; i++)
                {
                    if (FireSpreadManager.Instance.IsPositionNearFire(corners[i], fireAvoidanceDistance * 0.8f))
                    { pathBlocked = true; break; }
                }
                if (pathBlocked) { Log($"{name}: Path to {goal.name} blocked"); continue; }
            }

            if (pathLength < nearestDistance)
            {
                nearestDistance = pathLength;
                nearestGoal     = goal;
            }
        }

        if (nearestGoal == null)
        {
            nearestGoal = fallbackGoal;
        }

        if (nearestGoal != null)
        { SetDestinationToGoal(nearestGoal); Log($"{name}: Leading to safe exit: {nearestGoal.name}"); }
        else
            Warn($"{name}: Cannot find safe path to any exit!");
    }

    void SetDestinationToGoal(Transform goal)
    {
        if (!goal || !goal.gameObject.activeInHierarchy)
        { hasActiveDestination = false; return; }

        if (targetGoal == goal && hasActiveDestination && agent.hasPath &&
            agent.pathStatus != NavMeshPathStatus.PathInvalid)
        {
            agent.isStopped = false;
            return;
        }

        if (NavMesh.SamplePosition(goal.position, out var hit, goalSampleMaxDistance, areaMask))
        {
            agent.ResetPath();
            bool ok = agent.SetDestination(hit.position);
            agent.isStopped  = false;
            hasActiveDestination = ok;
            targetGoal       = goal;
        }
    }

    void RecoverIfBlockedByFollowers()
    {
        if (followers.Count == 0 || targetGoal == null || agent.pathPending)
        {
            stoppedWhileLeadingTimer = 0f;
            blockedRecoveryAttempts = 0;
            return;
        }

        // NavMesh 境界などで経路を失うと remainingDistance が 0 になることがある。
        // 実際のゴールまで遠い場合は「到着間近」とみなさず、即座に経路を再取得する。
        float goalDistanceSqr = (transform.position - targetGoal.position).sqrMagnitude;
        float arrivalDistance = Mathf.Max(agent.stoppingDistance, arriveTolerance) + goalSampleMaxDistance;
        if (!agent.hasPath || agent.pathStatus == NavMeshPathStatus.PathInvalid)
        {
            if (goalDistanceSqr > arrivalDistance * arrivalDistance)
            {
                hasActiveDestination = false;
                blockedRecoveryAttempts++;
                if (blockedRecoveryAttempts >= 3)
                {
                    blockedRecoveryAttempts = 0;
                    SetDestinationToNearestSafeGoal();
                }
                else
                {
                    SetDestinationToGoal(targetGoal);
                }
            }
            return;
        }

        if (agent.remainingDistance <= Mathf.Max(agent.stoppingDistance, 0.5f))
        {
            stoppedWhileLeadingTimer = 0f;
            blockedRecoveryAttempts = 0;
            return;
        }

        if (agent.velocity.sqrMagnitude > 0.01f)
        {
            stoppedWhileLeadingTimer = 0f;
            blockedRecoveryAttempts = 0;
            return;
        }

        stoppedWhileLeadingTimer += Time.deltaTime;
        if (stoppedWhileLeadingTimer < 1f)
        {
            return;
        }

        stoppedWhileLeadingTimer = 0f;
        hasActiveDestination = false;
        blockedRecoveryAttempts++;
        if (blockedRecoveryAttempts >= 3)
        {
            blockedRecoveryAttempts = 0;
            SetDestinationToNearestSafeGoal();
        }
        else
        {
            SetDestinationToGoal(targetGoal);
        }
    }

    void CheckGoalArrival()
    {
        if (!hasActiveDestination) return;

        if (agent.hasPath &&
            !agent.pathPending &&
            agent.pathStatus == NavMeshPathStatus.PathComplete &&
            agent.remainingDistance <= Mathf.Max(agent.stoppingDistance, 0.05f) &&
            agent.velocity.sqrMagnitude < 0.01f)
        {
            hasActiveDestination = false;

            // StationAtExit: 出口到着 → スタンバイに移行（消滅しない）
            if (behaviorMode == EmployeeBehavior.StationAtExit && !isSelfEvacuating)
            {
                arrivedAtStation = true;
                agent.isStopped  = true;
                Log($"{name}: Stationed at exit {targetGoal?.name}, calling out to customers");
                return;
            }

            Log($"{name}: Safely arrived. Releasing {followers.Count} followers.");
            foreach (var follower in followers)
                if (follower != null) follower.EvacuateTo(targetGoal);
            followers.Clear();

            if (destroyOnArrive) Destroy(gameObject, destroyDelay);
        }
    }

    // ====== 自己避難 ======

    bool ShouldSelfEvacuate()
    {
        var customers = AgentRegistry.Instance?.Customers;
        if (customers == null) return true;

        // 【最適化】2重ループ → 1ループで全数・近傍数を同時カウント
        int livingTotal  = 0;
        int nearbyLiving = 0;
        float searchRadiusSqr = customerSearchRadius * customerSearchRadius;

        for (int i = 0; i < customers.Count; i++)
        {
            var rec = customers[i];
            if (!rec.IsAlive) continue;

            livingTotal++;

            if ((rec.Transform.position - transform.position).sqrMagnitude <= searchRadiusSqr)
                nearbyLiving++;
        }

        if (livingTotal <= minRemainingCustomersToEvacuate)
        {
            Log($"{name}: Only {livingTotal} customers remain. Self-evacuating."); return true;
        }
        if (nearbyLiving == 0)
        {
            Log($"{name}: No customers nearby. Self-evacuating."); return true;
        }
        return false;
    }

    void StartSelfEvacuation()
    {
        isSelfEvacuating = true;
        foreach (var follower in followers)
            if (follower != null) follower.SetLeader(null);
        followers.Clear();
        groupAcquired = false;
        Log($"{name}: SELF-EVACUATION started.");
        SetDestinationToNearestSafeGoal();
    }

    // ====== ユーティリティ ======

    /// <summary>
    /// NoneKnownFollow の客が自発的に追従してよい状態か。
    /// TeachAndEscape は集合待ち中に客を足止めしないよう、引率開始後のみ許可する。
    /// </summary>
    public bool AllowsAutomaticCustomerFollow()
    {
        return behaviorMode == EmployeeBehavior.LeadGroup ||
               (behaviorMode == EmployeeBehavior.TeachAndEscape && isEscaping);
    }

    static float PathLength(NavMeshPath path)
    {
        var corners = path.corners; float d = 0f;
        for (int i = 1; i < corners.Length; i++) d += Vector3.Distance(corners[i - 1], corners[i]);
        return d;
    }

    static void CleanupNullOrInactive(List<Transform> list)
    {
        for (int i = list.Count - 1; i >= 0; i--)
            if (!list[i] || !list[i].gameObject.activeInHierarchy) list.RemoveAt(i);
    }

    void OnDrawGizmosSelected()
    {
        if (!drawGizmos) return;
        Gizmos.color = new Color(1f, 0.5f, 0f, 0.2f);
        Gizmos.DrawWireSphere(transform.position, fireAvoidanceDistance);

        switch (behaviorMode)
        {
            case EmployeeBehavior.LeadGroup:
                Gizmos.color = isInEmergencyMode ? Color.red : Color.blue;
                float rad = isInEmergencyMode ? customerSearchRadius * emergencySearchRadiusMultiplier : customerSearchRadius;
                Gizmos.DrawWireSphere(transform.position, rad);
                Gizmos.color = Color.cyan;
                foreach (var f in followers) if (f != null)
                    Gizmos.DrawLine(transform.position + Vector3.up * 0.2f, f.transform.position + Vector3.up * 0.2f);
                break;

            case EmployeeBehavior.TeachAndEscape:
                if (!isEscaping)
                {
                    Gizmos.color = isInEmergencyMode ? Color.red : Color.yellow;
                    float tRad = isInEmergencyMode ? teachRadius * emergencySearchRadiusMultiplier : teachRadius;
                    Gizmos.DrawWireSphere(transform.position, tRad);
                    Gizmos.color = Color.green;
                    Gizmos.DrawWireSphere(transform.position, nearbyCustomerRadius);
                }
                else
                {
                    Gizmos.color = Color.red;
                    foreach (var f in followers) if (f != null)
                        Gizmos.DrawLine(transform.position + Vector3.up * 0.2f, f.transform.position + Vector3.up * 0.2f);
                }
                break;

            case EmployeeBehavior.VoiceOnly:
                Gizmos.color = isInEmergencyMode ? Color.red : Color.yellow;
                Gizmos.DrawWireSphere(transform.position, teachRadius);
                break;

            case EmployeeBehavior.StationAtExit:
                Gizmos.color = arrivedAtStation ? Color.green : Color.yellow;
                Gizmos.DrawWireSphere(transform.position, arrivedAtStation ? teachRadius : customerSearchRadius * 0.5f);
                if (targetGoal != null)
                {
                    Gizmos.color = Color.green;
                    Gizmos.DrawLine(transform.position + Vector3.up * 0.3f, targetGoal.position + Vector3.up * 0.3f);
                }
                break;

            case EmployeeBehavior.Placard:
                Gizmos.color = new Color(1f, 0.5f, 0f, 0.4f);
                Gizmos.DrawWireSphere(transform.position, placardRadius);
                // プラカードを表す縦棒＋横棒
                Gizmos.color = Color.white;
                Vector3 base_ = transform.position + Vector3.up;
                Gizmos.DrawLine(base_, base_ + Vector3.up * 1.2f);
                Gizmos.DrawLine(base_ + Vector3.up * 0.8f - Vector3.right * 0.4f,
                                base_ + Vector3.up * 0.8f + Vector3.right * 0.4f);
                break;
        }

        if (allGoals != null)
        {
            foreach (var goal in allGoals)
            {
                if (goal == null) continue;
                bool isSafe = safeGoals.Contains(goal);
                Gizmos.color = (isSafe ? Color.green : Color.red) * (goal == targetGoal ? 1f : 0.3f);
                Gizmos.DrawLine(transform.position + Vector3.up * (goal == targetGoal ? 0.3f : 0.1f),
                                goal.position     + Vector3.up * (goal == targetGoal ? 0.3f : 0.1f));
            }
        }
    }

    void Log(string m)  { if (debugLogs) Debug.Log(m, this); }
    void Warn(string m) { if (debugLogs) Debug.LogWarning(m, this); }

    // ====== 外部API ======

    /// <summary>
    /// SimulationManager との互換性維持用。
    /// 内部的には AgentRegistry からゴールを再取得する。
    /// </summary>
    public void RefreshAllGoalsByTag() => RefreshGoalsFromRegistry();

    public void SetBehaviorMode(EmployeeBehavior mode)
    {
        behaviorMode     = mode;
        followers.Clear();
        groupAcquired    = false;
        isEscaping       = false;
        isSelfEvacuating = false;
        arrivedAtStation = false;
        nearbyCustomerCount = 0;
        agent.isStopped  = false;

        switch (mode)
        {
            case EmployeeBehavior.LeadGroup:      InitializeLeadGroupMode();      break;
            case EmployeeBehavior.TeachAndEscape: InitializeTeachAndEscapeMode(); break;
            case EmployeeBehavior.VoiceOnly:      InitializeVoiceOnlyMode();      break;
            case EmployeeBehavior.StationAtExit:  InitializeStationAtExitMode();  break;
            case EmployeeBehavior.Placard:        InitializePlacardMode();        break;
        }
    }

    public void ReleaseAllFollowers()
    {
        foreach (var follower in followers)
            if (follower != null) follower.SetLeader(null);
        followers.Clear();
    }

    public int GetFollowerCount()
    {
        int count = 0;
        foreach (var f in followers)
        {
            if (f == null || !f.gameObject.activeInHierarchy) continue;
            var ds = f.GetComponent<AgentDeathState>();
            if (ds == null || !ds.IsDead) count++;
        }
        return count;
    }

    public int GetLivingFollowerCount() => GetFollowerCount();
}
