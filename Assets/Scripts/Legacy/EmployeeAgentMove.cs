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
        FireFighterMode, // 消火器を取得して初期消火
        EmergencyCallMode, // 火災から離れた場所で通報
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

    [Header("FireFighterMode 設定")]
    public string extinguisherTag = "Extinguisher";
    public float extinguisherPickupDistance = 1.2f;
    [Range(2f, 3f)] public float firefightingDistance = 3f;
    public float extinguisherSprayInterval = 0.15f;
    public float extinguisherDischargeDuration = 30f;
    public Transform extinguisherHoldPoint;

    [Header("EmergencyCallMode 設定")]
    public float callSafeDistance = 10f;
    public float emergencyCallDuration = 2f;

    public static event System.Action<EmployeeAgentMove> FireAlertBroadcast;
    public static event System.Action<EmployeeAgentMove, bool> FireOutcomeBroadcast;

    [Header("デバッグ")]
    public bool debugLogs = false;
    public bool drawGizmos = true;

    // ---- 内部変数 ----
    NavMeshAgent agent;
    Rigidbody gravityBody;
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
    float scheduledDeltaTime;
    int blockedRecoveryAttempts;

    // FireFighterMode / EmergencyCallMode
    static readonly HashSet<GameObject> reservedExtinguishers = new HashSet<GameObject>();
    GameObject targetExtinguisher;
    GameObject heldExtinguisher;
    Rigidbody heldExtinguisherBody;
    Collider[] heldExtinguisherColliders;
    FireExtinguishable targetFire;
    float timerSpray;
    float extinguisherDischargeRemaining;
    LineRenderer employeeSprayLine;
    float employeeSprayLineUntil;
    Vector3 emergencyCallPosition;
    bool hasEmergencyCallPosition;
    float emergencyCallStartedAt = -1f;
    int emergencyCallConversationStep;
    bool emergencyCallCompleted;
    bool fireAlertSent;
    bool fireOutcomeSent;

    // ---- IScheduledAgent ----

    public bool IsActive() => isActiveAndEnabled && !(deathState?.IsDead ?? false);

    public void ScheduledTick(float deltaTime)
    {
        scheduledDeltaTime = deltaTime;
        // 炎チェック
        timerFireCheck += scheduledDeltaTime;
        if (timerFireCheck >= fireCheckInterval)
        {
            timerFireCheck = 0f;
            if (behaviorMode != EmployeeBehavior.FireFighterMode &&
                behaviorMode != EmployeeBehavior.EmergencyCallMode)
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
            case EmployeeBehavior.FireFighterMode: UpdateFireFighterMode();   break;
            case EmployeeBehavior.EmergencyCallMode: UpdateEmergencyCallMode(); break;
        }
        if (behaviorMode != EmployeeBehavior.FireFighterMode &&
            behaviorMode != EmployeeBehavior.EmergencyCallMode)
            CheckGoalArrival();
        RecoverIfBlockedByFollowers();
    }

    // ====== Unity ライフサイクル ======

    protected void Awake()
    {
        agent = GetComponent<NavMeshAgent>();
        gravityBody = GetComponent<Rigidbody>();
        if (gravityBody == null) gravityBody = gameObject.AddComponent<Rigidbody>();
        gravityBody.useGravity = true;
        gravityBody.isKinematic = false;
        gravityBody.interpolation = RigidbodyInterpolation.Interpolate;
        gravityBody.constraints |= RigidbodyConstraints.FreezeRotation;

        // 経路探索はNavMeshAgent、実際の移動と落下はRigidbodyが担当する。
        agent.updatePosition = false;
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
            case EmployeeBehavior.FireFighterMode: InitializeFireFighterMode();   break;
            case EmployeeBehavior.EmergencyCallMode: InitializeEmergencyCallMode(); break;
        }

        AgentRegistry.Instance?.Register(this);
        AgentUpdateScheduler.Instance?.Register(this);
    }

    protected void OnDestroy()
    {
        ReleaseExtinguisherReservation();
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

    protected void FixedUpdate()
    {
        ApplyNavMeshHorizontalVelocity();
    }

    void ApplyNavMeshHorizontalVelocity()
    {
        if (gravityBody == null || gravityBody.isKinematic) return;

        Vector3 velocity = gravityBody.linearVelocity;
        if (agent != null && agent.enabled && agent.isOnNavMesh)
        {
            Vector3 desired = agent.desiredVelocity;
            velocity.x = desired.x;
            velocity.z = desired.z;
            gravityBody.linearVelocity = velocity;

            // 内部の経路位置を物理位置へ追従させ、上下位置はNavMeshに固定しない。
            Vector3 next = agent.nextPosition;
            agent.nextPosition = new Vector3(gravityBody.position.x, next.y, gravityBody.position.z);
            return;
        }

        velocity.x = 0f;
        velocity.z = 0f;
        gravityBody.linearVelocity = velocity;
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
            timerRepath += scheduledDeltaTime;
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

        timerCheckFollowers += scheduledDeltaTime;
        if (timerCheckFollowers >= checkFollowersInterval)
        {
            timerCheckFollowers = 0f;
            CheckAndMaintainFollowers();
        }

        if (!groupAcquired || followers.Count == 0)
        {
            timerSearchCustomers += scheduledDeltaTime;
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

        timerRepath += scheduledDeltaTime;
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
            timerRepath += scheduledDeltaTime;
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
            timerTeach += scheduledDeltaTime;
            if (timerTeach >= teachInterval)
            {
                timerTeach = 0f;
                TeachEvacuationDirection();
            }

            timerCountCustomers += scheduledDeltaTime;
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
            timerCheckFollowers += scheduledDeltaTime;
            if (timerCheckFollowers >= checkFollowersInterval)
            {
                timerCheckFollowers = 0f;
                CheckAndMaintainFollowers();
            }

            timerRepath += scheduledDeltaTime;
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
        timerTeach += scheduledDeltaTime;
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
            timerRepath += scheduledDeltaTime;
            if (timerRepath >= repathInterval)
            {
                timerRepath = 0f;
                if (targetGoal != null) SetDestinationToGoal(targetGoal);
            }
            return;
        }

        // 出口でスタンバイ: 通りかかる客に声掛け
        timerTeach += scheduledDeltaTime;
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
        timerTeach += scheduledDeltaTime;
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

    // ====== FireFighterMode ======

    void InitializeFireFighterMode()
    {
        fireOutcomeSent = false;
        targetFire = FindNearestActiveFire();
        FindAndMoveToNearestExtinguisher();
    }

    void UpdateFireFighterMode()
    {
        if (employeeSprayLine && employeeSprayLine.enabled &&
            Time.time >= employeeSprayLineUntil)
            employeeSprayLine.enabled = false;

        if (heldExtinguisher == null)
        {
            if (targetExtinguisher == null || !targetExtinguisher.activeInHierarchy)
            {
                ReleaseExtinguisherReservation();
                FindAndMoveToNearestExtinguisher();
                return;
            }

            Vector3 toExtinguisher = targetExtinguisher.transform.position - transform.position;
            toExtinguisher.y = 0f;
            if (toExtinguisher.sqrMagnitude <=
                extinguisherPickupDistance * extinguisherPickupDistance)
            {
                PickUpTargetExtinguisher();
                targetFire = FindNearestActiveFire();
                MoveToFirefightingPosition();
                return;
            }

            RepathToPosition(targetExtinguisher.transform.position, goalSampleMaxDistance);
            return;
        }

        if (targetFire == null || targetFire.IsExtinguished ||
            targetFire.IsUnextinguishable)
        {
            targetFire = FindNearestActiveFire();
            if (targetFire == null)
            {
                agent.ResetPath();
                agent.isStopped = true;
                TryBroadcastFireOutcome();
                return;
            }
            MoveToFirefightingPosition();
        }

        Vector3 firePosition = targetFire.transform.position;
        Vector3 fireAimPoint = GetFireBaseAimPoint(targetFire);
        Vector3 toFire = firePosition - transform.position;
        toFire.y = 0f;
        float effectiveDistance = GetEffectiveFirefightingDistance();
        if (toFire.magnitude > effectiveDistance + 0.35f)
        {
            if (RepathTimerElapsed()) MoveToFirefightingPosition();
            return;
        }

        agent.ResetPath();
        agent.isStopped = true;
        if (toFire.sqrMagnitude > 0.001f)
        {
            Vector3 aimDirection = fireAimPoint - GetExtinguisherNozzlePosition();
            aimDirection.y = Mathf.Min(aimDirection.y, 0f);
            Quaternion look = Quaternion.LookRotation(aimDirection.normalized, Vector3.up);
            transform.rotation = Quaternion.RotateTowards(
                transform.rotation, look, agent.angularSpeed * scheduledDeltaTime);
        }

        if (extinguisherDischargeRemaining <= 0f)
        {
            if (employeeSprayLine) employeeSprayLine.enabled = false;
            return;
        }

        extinguisherDischargeRemaining =
            Mathf.Max(0f, extinguisherDischargeRemaining - scheduledDeltaTime);
        // 消火量は噴射中の毎フレーム加算する。表示エフェクトだけを間引く。
        targetFire.ReceiveExtinguisherSpray();
        timerSpray += scheduledDeltaTime;
        if (timerSpray >= extinguisherSprayInterval)
        {
            timerSpray = 0f;
            ShowEmployeeExtinguisherSpray(fireAimPoint);
        }
    }

    void TryBroadcastFireOutcome()
    {
        if (fireOutcomeSent)
        {
            return;
        }

        bool observedFire = false;
        bool anyUnextinguishable = false;
        bool allExtinguished = true;
        foreach (FireExtinguishable fire in FindObjectsByType<FireExtinguishable>(
                     FindObjectsInactive.Include))
        {
            if (fire == null || fire.gameObject.scene != gameObject.scene)
            {
                continue;
            }
            observedFire = true;
            anyUnextinguishable |= fire.IsUnextinguishable;
            allExtinguished &= fire.IsExtinguished;
        }

        if (!observedFire || (!anyUnextinguishable && !allExtinguished))
        {
            return;
        }

        fireOutcomeSent = true;
        bool succeeded = allExtinguished && !anyUnextinguishable;
        FireOutcomeBroadcast?.Invoke(this, succeeded);
        Debug.Log(succeeded
            ? $"({name})が他の従業員に消火完了を伝えました"
            : $"({name})が他の従業員に消火失敗を伝えました",
            this);
    }

    void FindAndMoveToNearestExtinguisher()
    {
        GameObject nearest = null;
        float nearestSqr = Mathf.Infinity;
        GameObject[] extinguishers;
        try { extinguishers = GameObject.FindGameObjectsWithTag(extinguisherTag); }
        catch (UnityException)
        {
            Debug.LogWarning($"{name}: Extinguisher tag '{extinguisherTag}' is not defined.", this);
            return;
        }

        foreach (GameObject item in extinguishers)
        {
            if (!item || !item.activeInHierarchy || reservedExtinguishers.Contains(item)) continue;
            float sqr = (transform.position - item.transform.position).sqrMagnitude;
            if (sqr < nearestSqr) { nearestSqr = sqr; nearest = item; }
        }

        targetExtinguisher = nearest;
        if (nearest == null)
        {
            Debug.LogWarning($"{name}: No available extinguisher found.", this);
            return;
        }
        reservedExtinguishers.Add(nearest);
        SetDestinationNear(nearest.transform.position, goalSampleMaxDistance);
    }

    void PickUpTargetExtinguisher()
    {
        heldExtinguisher = targetExtinguisher;
        targetExtinguisher = null;
        if (!heldExtinguisher) return;

        if (!extinguisherHoldPoint)
        {
            extinguisherHoldPoint = new GameObject("Employee Extinguisher Hold Point").transform;
            extinguisherHoldPoint.SetParent(transform);
            extinguisherHoldPoint.localPosition = new Vector3(0.35f, 0.8f, 0.45f);
            extinguisherHoldPoint.localRotation = Quaternion.identity;
        }

        heldExtinguisherBody = heldExtinguisher.GetComponent<Rigidbody>();
        heldExtinguisherColliders = heldExtinguisher.GetComponentsInChildren<Collider>();
        heldExtinguisher.transform.SetParent(extinguisherHoldPoint);
        heldExtinguisher.transform.localPosition = Vector3.zero;
        heldExtinguisher.transform.localRotation = Quaternion.identity;
        if (heldExtinguisherBody)
        {
            heldExtinguisherBody.isKinematic = true;
            heldExtinguisherBody.useGravity = false;
            heldExtinguisherBody.linearVelocity = Vector3.zero;
            heldExtinguisherBody.angularVelocity = Vector3.zero;
        }
        SetHeldExtinguisherColliders(false);
        extinguisherDischargeRemaining = extinguisherDischargeDuration;
        CreateEmployeeSprayLine();
    }

    void MoveToFirefightingPosition()
    {
        if (!targetFire) return;
        Vector3 firePosition = targetFire.transform.position;
        Vector3 away = transform.position - firePosition;
        away.y = 0f;
        if (away.sqrMagnitude < 0.01f) away = -transform.forward;
        float effectiveDistance = GetEffectiveFirefightingDistance();

        Vector3 bestPosition = Vector3.zero;
        float bestLength = Mathf.Infinity;
        bool found = false;
        for (int i = 0; i < 8; i++)
        {
            Vector3 direction = Quaternion.Euler(0f, i * 45f, 0f) * away.normalized;
            Vector3 candidate = firePosition + direction * effectiveDistance;
            if (!NavMesh.SamplePosition(candidate, out NavMeshHit hit,
                Mathf.Max(goalSampleMaxDistance, 2f), areaMask))
                continue;
            if (!NavMesh.CalculatePath(transform.position, hit.position, areaMask, workPath) ||
                workPath.status != NavMeshPathStatus.PathComplete)
                continue;
            float length = PathLength(workPath);
            if (length < bestLength)
            {
                bestLength = length;
                bestPosition = hit.position;
                found = true;
            }
        }

        if (found) SetDestinationNear(bestPosition, 0.5f);
        else Debug.LogWarning($"{name}: Cannot reach a firefighting position.", this);
    }

    float GetEffectiveFirefightingDistance()
    {
        float distance = firefightingDistance;
        if (targetFire)
        {
            FireSpreadController spread = targetFire.GetComponent<FireSpreadController>();
            if (spread)
                distance = Mathf.Max(distance, spread.CurrentRadius + spread.blockedMargin + agent.radius);
        }
        return Mathf.Clamp(distance, 2f, 3f);
    }

    // ====== EmergencyCallMode ======

    void InitializeEmergencyCallMode()
    {
        emergencyCallCompleted = false;
        emergencyCallStartedAt = -1f;
        emergencyCallConversationStep = 0;
        fireAlertSent = false;
        hasEmergencyCallPosition = TryFindEmergencyCallPosition(out emergencyCallPosition);
        if (hasEmergencyCallPosition)
            hasEmergencyCallPosition = SetEmergencyCallDestination();
        if (!hasEmergencyCallPosition)
            Debug.LogWarning($"【従業員】{name}: 通報を行う安全な場所が見つかりません。", this);
    }

    void UpdateEmergencyCallMode()
    {
        if (emergencyCallCompleted)
        {
            return;
        }
        if (!hasEmergencyCallPosition)
        {
            hasEmergencyCallPosition = TryFindEmergencyCallPosition(out emergencyCallPosition);
            if (!hasEmergencyCallPosition) return;
            hasEmergencyCallPosition = SetEmergencyCallDestination();
            return;
        }

        float tolerance = Mathf.Max(arriveTolerance, 0.5f);
        bool hasArrived = !agent.pathPending &&
                          agent.isOnNavMesh &&
                          agent.remainingDistance <= tolerance;
        if (!hasArrived)
        {
            if (RepathTimerElapsed() && !SetEmergencyCallDestination())
                hasEmergencyCallPosition = false;
            return;
        }

        agent.ResetPath();
        agent.isStopped = true;
        if (!fireAlertSent)
        {
            // 通報係の訓練手順に合わせ、119番通報を始める前に
            // 火災位置と避難上の注意を周囲へ共有する。
            BroadcastFireAlert();
        }
        if (emergencyCallStartedAt < 0f) emergencyCallStartedAt = Time.time;

        float elapsed = Time.time - emergencyCallStartedAt;
        float conversationInterval = Mathf.Max(0f, emergencyCallDuration) / 3f;
        while (emergencyCallConversationStep < 3 &&
               elapsed >= conversationInterval * emergencyCallConversationStep)
        {
            LogEmergencyCallConversation(emergencyCallConversationStep);
            emergencyCallConversationStep++;
        }

        if (elapsed >= Mathf.Max(0f, emergencyCallDuration))
        {
            emergencyCallCompleted = true;
            Debug.Log("【従業員】通報が完了しました", this);
        }
    }

    void LogEmergencyCallConversation(int step)
    {
        switch (step)
        {
            case 0:
                Debug.Log("消防「火事ですか。救急ですか。」従業員「火事です。」", this);
                break;
            case 1:
                Debug.Log("消防「場所を教えてください」従業員「□□区△△町〇〇丁目○番〇〇号　〇〇ビルです」", this);
                break;
            case 2:
                Debug.Log("消防「何が燃えていますか」従業員「（燃えているもの）が燃えています」", this);
                break;
        }
    }

    void BroadcastFireAlert()
    {
        fireAlertSent = true;
        var employees = AgentRegistry.Instance?.Employees;
        if (employees != null)
        {
            for (int i = 0; i < employees.Count; i++)
            {
                var record = employees[i];
                if (record.Agent != null && record.Agent != this && record.IsAlive)
                    record.Agent.ReceiveFireAlert(this);
            }
        }

        GameObject player = GameObject.Find("Player");
        if (player != null)
            player.SendMessage("OnEmployeeFireAlert", this, SendMessageOptions.DontRequireReceiver);

        FireAlertBroadcast?.Invoke(this);
        Debug.Log($"({name})が他の従業員とプレイヤーに火災発生を伝えました", this);
    }

    public void ReceiveFireAlert(EmployeeAgentMove caller)
    {
        if (isInEmergencyMode) return;
        isInEmergencyMode = true;
        Debug.Log($"({name})が{caller.name}から火災発生の連絡を受けました", this);

        switch (behaviorMode)
        {
            case EmployeeBehavior.LeadGroup:
                if (!groupAcquired)
                {
                    AcquireCustomerGroup(true);
                    if (groupAcquired) SetDestinationToNearestSafeGoal();
                }
                break;
            case EmployeeBehavior.TeachAndEscape:
                if (!isEscaping) StartEscapingWithGroup();
                break;
            case EmployeeBehavior.VoiceOnly:
            case EmployeeBehavior.StationAtExit:
            case EmployeeBehavior.Placard:
                if (!isSelfEvacuating) StartSelfEvacuation();
                break;
        }
    }

    bool TryFindEmergencyCallPosition(out Vector3 safePosition)
    {
        safePosition = transform.position;
        if (!TryFindNearestEmergencyFirePosition(out Vector3 firePosition))
        {
            if (!NavMesh.SamplePosition(transform.position, out NavMeshHit current,
                agentSnapMaxDistance, areaMask)) return false;
            safePosition = current.position;
            return true;
        }

        Vector3 away = transform.position - firePosition;
        away.y = 0f;
        if (away.sqrMagnitude < 0.01f) away = -transform.forward;

        bool foundReachablePosition = false;
        float bestDistanceFromFireSqr = -1f;
        float desiredSafeDistance = Mathf.Max(callSafeDistance, 1f);
        for (int radiusStep = 0; radiusStep < 3; radiusStep++)
        {
            float radius = desiredSafeDistance * (1f - radiusStep * 0.25f);
            for (int i = 0; i < 8; i++)
            {
                Vector3 direction = Quaternion.Euler(0f, i * 45f, 0f) * away.normalized;
                Vector3 candidate = firePosition + direction * radius;
                if (!NavMesh.SamplePosition(candidate, out NavMeshHit hit, 4f, areaMask)) continue;
                if (!NavMesh.CalculatePath(transform.position, hit.position, areaMask, workPath) ||
                    workPath.status != NavMeshPathStatus.PathComplete)
                    continue;

                float distanceFromFireSqr = (hit.position - firePosition).sqrMagnitude;
                if (distanceFromFireSqr > bestDistanceFromFireSqr)
                {
                    bestDistanceFromFireSqr = distanceFromFireSqr;
                    safePosition = hit.position;
                    foundReachablePosition = true;
                }

                if (distanceFromFireSqr >= desiredSafeDistance * desiredSafeDistance * 0.64f)
                    return true;
            }
        }
        return foundReachablePosition;
    }

    bool TryFindNearestEmergencyFirePosition(out Vector3 firePosition)
    {
        firePosition = Vector3.zero;
        float nearestSqr = Mathf.Infinity;

        if (FireSpreadManager.Instance != null)
        {
            foreach (Vector3 flamePosition in FireSpreadManager.Instance.GetAllFlamePositions())
            {
                float sqr = (transform.position - flamePosition).sqrMagnitude;
                if (sqr >= nearestSqr) continue;
                nearestSqr = sqr;
                firePosition = flamePosition;
            }
        }

        // Fireタグが設定されていない既存の火災オブジェクトにも対応する。
        foreach (FireExtinguishable fire in FindObjectsByType<FireExtinguishable>())
        {
            if (!fire || fire.IsExtinguished || !fire.gameObject.activeInHierarchy) continue;
            float sqr = (transform.position - fire.transform.position).sqrMagnitude;
            if (sqr >= nearestSqr) continue;
            nearestSqr = sqr;
            firePosition = fire.transform.position;
        }

        return nearestSqr < Mathf.Infinity;
    }

    bool SetEmergencyCallDestination()
    {
        float sampleDistance = Mathf.Max(goalSampleMaxDistance, 3f);
        if (!agent || !agent.isOnNavMesh ||
            !NavMesh.SamplePosition(emergencyCallPosition, out NavMeshHit hit,
                sampleDistance, areaMask))
            return false;

        // 到着判定と実際のNavMesh目的地を必ず同じ座標にする。
        emergencyCallPosition = hit.position;
        agent.ResetPath();
        agent.isStopped = false;
        hasActiveDestination = agent.SetDestination(emergencyCallPosition);
        return hasActiveDestination;
    }

    bool RepathTimerElapsed()
    {
        timerRepath += scheduledDeltaTime;
        if (timerRepath < repathInterval) return false;
        timerRepath = 0f;
        return true;
    }

    void RepathToPosition(Vector3 position, float sampleDistance)
    {
        if (RepathTimerElapsed()) SetDestinationNear(position, sampleDistance);
    }

    bool SetDestinationNear(Vector3 position, float sampleDistance)
    {
        if (!agent || !agent.isOnNavMesh ||
            !NavMesh.SamplePosition(position, out NavMeshHit hit, sampleDistance, areaMask))
            return false;
        agent.ResetPath();
        agent.isStopped = false;
        hasActiveDestination = agent.SetDestination(hit.position);
        return hasActiveDestination;
    }

    FireExtinguishable FindNearestActiveFire()
    {
        FireExtinguishable nearest = null;
        float nearestSqr = Mathf.Infinity;
        foreach (FireExtinguishable fire in FindObjectsByType<FireExtinguishable>())
        {
            if (!fire || fire.IsExtinguished ||
                fire.IsUnextinguishable ||
                !fire.gameObject.activeInHierarchy) continue;
            float sqr = (transform.position - fire.transform.position).sqrMagnitude;
            if (sqr < nearestSqr) { nearestSqr = sqr; nearest = fire; }
        }
        return nearest;
    }

    void SetHeldExtinguisherColliders(bool enabled)
    {
        if (heldExtinguisherColliders == null) return;
        foreach (Collider item in heldExtinguisherColliders)
            if (item) item.enabled = enabled;
    }

    void CreateEmployeeSprayLine()
    {
        if (employeeSprayLine) return;
        GameObject lineObject = new GameObject("Employee Extinguisher Spray");
        lineObject.transform.SetParent(transform);
        employeeSprayLine = lineObject.AddComponent<LineRenderer>();
        employeeSprayLine.positionCount = 2;
        employeeSprayLine.useWorldSpace = true;
        employeeSprayLine.startWidth = 0.08f;
        employeeSprayLine.endWidth = 0.02f;
        employeeSprayLine.startColor = Color.white;
        employeeSprayLine.endColor = new Color(1f, 1f, 1f, 0f);
        employeeSprayLine.enabled = false;
        Shader shader = Shader.Find("Sprites/Default");
        if (shader) employeeSprayLine.material = new Material(shader);
    }

    void ShowEmployeeExtinguisherSpray(Vector3 fireRoot)
    {
        CreateEmployeeSprayLine();
        Vector3 start = extinguisherHoldPoint
            ? extinguisherHoldPoint.position
            : transform.position + Vector3.up;
        employeeSprayLine.SetPosition(0, start);
        employeeSprayLine.SetPosition(1, fireRoot);
        employeeSprayLine.enabled = true;
        employeeSprayLineUntil = Time.time + extinguisherSprayInterval * 1.5f;
    }

    Vector3 GetExtinguisherNozzlePosition()
    {
        return extinguisherHoldPoint
            ? extinguisherHoldPoint.position
            : transform.position + Vector3.up;
    }

    static Vector3 GetFireBaseAimPoint(FireExtinguishable fire)
    {
        if (!fire) return Vector3.zero;
        // FireExtinguishable / FireSpreadController のTransformが火災発生面に置かれている。
        // 拡大するParticleやHazard Colliderの中心ではなく、常に根元を照準する。
        return fire.transform.position + Vector3.up * 0.15f;
    }

    void ReleaseExtinguisherReservation()
    {
        if (targetExtinguisher) reservedExtinguishers.Remove(targetExtinguisher);
        if (heldExtinguisher) reservedExtinguishers.Remove(heldExtinguisher);
        targetExtinguisher = null;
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

        stoppedWhileLeadingTimer += scheduledDeltaTime;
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
        ReleaseExtinguisherReservation();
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
            case EmployeeBehavior.FireFighterMode: InitializeFireFighterMode();   break;
            case EmployeeBehavior.EmergencyCallMode: InitializeEmergencyCallMode(); break;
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
