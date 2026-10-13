// CustomerAgentMove.cs
// 客エージェントの動き（炎回避機能付き）
// 【最適化】
//   - FindGameObjectsWithTag を AgentRegistry 参照に置き換え
//   - myKnownGoals.Contains を HashSet O(1) に変更
//   - 重い処理（センサー・経路計算）を IScheduledAgent / AgentUpdateScheduler に移管
//   - agent.stoppingDistance の毎フレーム比較を廃止

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

[RequireComponent(typeof(NavMeshAgent))]
public class CustomerAgentMove : MonoBehaviour, IScheduledAgent
{
    public enum KnowledgeMode { AllKnown, PartialKnown, NoneKnownSearch, NoneKnownFollow }
    public enum CustomerType  { Normal, Child, Elderly, Disabled, Rubbernecker, NormalcyBias }

    [Header("Knowledge モード")]
    public KnowledgeMode knowledgeMode = KnowledgeMode.AllKnown;

    [Header("属性タイプ")]
    public CustomerType customerType = CustomerType.Normal;

    [Header("Goal 設定")]
    public string goalTag = "Exit";
    public bool findGoalsByTagOnStart = true;
    public Transform[] knownGoalsManual;
    public bool autoPickRandomSubset = true;
    [Min(1)] public int randomSubsetSize = 2;

    [Header("炎回避設定")]
    public float fireAvoidanceDistance = 5.0f;
    public float fireCheckInterval = 0.2f;
    public float goalBlockedDistance = 5.0f;
    [Range(0f, 1f)] public float panicProbability = 0.3f;

    [Header("Search（NoneKnownSearch/Follow共通）")]
    public float senseRadius = 12f;
    public float senseInterval = 0.35f;
    public bool requireLineOfSight = false;
    public LayerMask lineOfSightObstacles = ~0;
    public float eyeHeight = 1.6f;

    [Header("Wander（Search用の徘徊）")]
    public float wanderRadius = 8f;
    public float wanderRadiusMax = 25f;
    public float wanderRadiusGrowth = 1.6f;
    public float wanderArriveTolerance = 0.4f;
    public float wanderRepathInterval = 0.9f;
    public float idleAfterWanderMin = 0f;
    public float idleAfterWanderMax = 0f;
    [Tooltip("過去の徘徊地点からこの距離内の候補は再訪しない（循環防止）")]
    public float wanderHistoryRadius = 4f;

    [Header("Follow（NoneKnownFollow 用）")]
    public string leaderTag = "Customer";
    public string employeeTag = "Employee";
    public float leaderSenseRadius = 15f;
    public float leaderMinSpeed = 0.2f;
    public float leaderAcquireInterval = 0.5f;
    public float leaderLoseDistance = 22f;
    public float followBackDistance = 1.2f;
    public float followSideOffset = 0.6f;
    public float followRepathInterval = 0.25f;
    public float employeeSenseInterval = 0.5f;

    [Header("経路更新（共通）")]
    [Min(0.05f)] public float repathInterval = 0.3f;
    [Min(0f)] public float arriveTolerance = 0.3f;
    public int areaMask = NavMesh.AllAreas;
    public bool preferReachableOnly = true;
    public bool allowPartialPathFallback = true;

    [Header("NavMesh サンプリング")]
    public bool snapAgentToNavMeshOnStart = true;
    [Min(0.01f)] public float agentSnapMaxDistance = 2f;
    [Min(0.01f)] public float goalSampleMaxDistance = 2f;

    [Header("到着時の動作")]
    public bool destroyOnArrive = true;
    public float destroyDelay = 0f;

    [Header("デバッグ")]
    public bool debugLogs = false;
    public bool drawGizmos = true;

    [Header("子供属性")]
    [Tooltip("panicProbability への乗数（子供はパニックになりやすい）")]
    public float childPanicMultiplier = 2.5f;

    [Header("高齢者属性")]
    [Tooltip("移動速度・回転速度への乗数")]
    public float elderlySpeedMultiplier = 0.5f;

    [Header("身体障がい者属性")]
    [Tooltip("聴覚障がい: senseRadius / leaderSenseRadius への乗数")]
    public float disabledSenseMultiplier = 0.35f;
    [Tooltip("階段を含まないNavMeshエリアマスク（UnityのNavMesh Areaで階段エリアを除外して設定）")]
    public int disabledAreaMask = NavMesh.AllAreas;

    [Header("正常性バイアス属性")]
    [Tooltip("最初の停止時間（秒）の下限・上限")]
    public float normalcyBiasIdleMin = 15f;
    public float normalcyBiasIdleMax = 40f;
    [Tooltip("徘徊速度への乗数")]
    public float normalcyBiasSpeedMultiplier = 0.25f;

    [Header("待機（その場でじっとする）")]
    [Tooltip("従業員またはプレイヤーの指示を受けるまで、その場から動かない")]
    public bool stayInPlaceUntilInstructed = false;

    // ---- 内部変数 ----
    NavMeshAgent agent;
    Rigidbody gravityBody;
    NavMeshPath workPath;
    Transform currentBest;
    bool hasActiveDestination = false;

    // 【最適化】myKnownGoals（イテレーション用）+ _myKnownGoalsSet（O(1) Contains 用）
    readonly List<Transform>   myKnownGoals    = new List<Transform>();
    readonly HashSet<Transform> _myKnownGoalsSet = new HashSet<Transform>();
    readonly List<Transform>   safeGoals       = new List<Transform>();

    // Fire avoidance
    float timerFireCheck;
    bool isInPanic = false;
    Vector3 lastSafePosition;
    AgentDeathState deathState;

    // Search/Wander
    float timerSense, timerWanderRepath, idleTimer;
    Vector3 currentWanderTarget;
    bool hasWanderTarget = false;
    float dynamicWanderRadius;
    float timerEmployeeSense;

    // 循環徘徊防止: 最近訪れた地点の履歴
    const int WanderHistorySize = 5;
    readonly Queue<Vector3> wanderHistory = new Queue<Vector3>();

    // 属性フラグ（ApplyTypeAttributes で設定）
    bool isRubbernecker;
    bool isNormalcyBias;

    // Follow
    Transform leader;
    NavMeshAgent leaderAgent;
    float timerLeaderAcquire, timerFollowRepath;
    int sideSign;

    Transform assignedLeader;
    bool isFollowingEmployee;
    Transform firstDetectedEmployee;
    int assignedFollowSlot = -1;
    int defaultAvoidancePriority;

    // Repath
    float timerRepath;

    // Stuck
    float timerStuck;
    Vector3 lastPos;
    public float stuckSpeedThreshold = 0.05f;
    public float stuckMoveEpsilon = 0.1f;
    public float stuckCheckInterval = 0.6f;
    public float taughtDepartureSpread = 0f;
    public float congestionSideStepDistance = 1.5f;
    float instructionHoldUntil;
    float congestionRecoveryUntil;
    bool waitingToDepart;
    bool playerMoveCommandActive;
    bool playerFollowCommandActive;
    bool isWaitingInPlace;

    // プレイヤーの移動指示（MoveInDirection）: 示された方向へ進む距離と、許容する遠回り（経路長 ÷ 直線距離）
    const float PlayerCommandMaxDistance = 20f;
    const float PlayerCommandMinDistance = 2f;
    const float PlayerCommandMaxDetourRatio = 1.5f;

    // プレイヤーへの追従（FollowTarget）: 進む向きとみなす移動量と、プレイヤーとの間に必ず空ける距離
    const float PlayerFollowHeadingStep = 0.2f;
    const float PlayerFollowPersonalSpace = 1.4f;
    Vector3 playerFollowHeading = Vector3.forward;
    Vector3 playerFollowLastLeaderPosition;

    // ---- IScheduledAgent ----
    public bool IsActive() => isActiveAndEnabled && !(deathState?.IsDead ?? false);

    /// <summary>指示を待ってその場に留まっているか。</summary>
    public bool IsWaitingInPlace => isWaitingInPlace;

    /// <summary>
    /// 従業員やプレイヤーの指示の対象にできるか。
    /// マルチプレイのクライアントでは本体の制御が止められている（コンポーネントが無効）ので、
    /// isActiveAndEnabled ではなくオブジェクトの有無と生死で判定する。
    /// </summary>
    public bool CanReceiveInstruction =>
        gameObject.activeInHierarchy && !(deathState != null && deathState.IsDead);

    /// <summary>
    /// スケジューラーから呼ばれる重い処理。
    /// センサー・炎チェック・経路再計算をここにまとめ、Update() から除外。
    /// </summary>
    public void ScheduledTick()
    {
        if (isWaitingInPlace)
        {
            // 指示を受けるまでは炎回避も徘徊も経路探索も行わない。
            return;
        }

        if (playerMoveCommandActive || playerFollowCommandActive)
        {
            return;
        }

        if (Time.time < instructionHoldUntil || Time.time < congestionRecoveryUntil)
        {
            return;
        }

        // 炎チェック＆セーフゴール更新
        timerFireCheck += Time.deltaTime;
        if (timerFireCheck >= fireCheckInterval)
        {
            timerFireCheck = 0f;
            CheckFireAvoidance();
            UpdateSafeGoals();
        }

        // Goal 感知
        timerSense += Time.deltaTime;
        if (timerSense >= senseInterval)
        {
            timerSense = 0f;
            SenseNearbyGoalsAndLearn();
        }

        // 従業員検知
        timerEmployeeSense += Time.deltaTime;
        if (timerEmployeeSense >= employeeSenseInterval)
        {
            timerEmployeeSense = 0f;
            DetectNearbyEmployee();
        }

        // 経路再計算
        timerRepath += Time.deltaTime;
        if (timerRepath >= repathInterval)
        {
            timerRepath = 0f;
            if (knowledgeMode == KnowledgeMode.AllKnown || knowledgeMode == KnowledgeMode.PartialKnown)
            {
                CleanupNullOrInactive(myKnownGoals, _myKnownGoalsSet);
                EvaluateAndSetBestDestination();
            }
        }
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
        agent.stoppingDistance = arriveTolerance;  // 【最適化】Awakeで1度だけ設定
        agent.autoRepath = true;
        agent.autoBraking = true;
        defaultAvoidancePriority = 40 + Mathf.Abs(GetEntityId().GetHashCode() % 45);
        agent.avoidancePriority = defaultAvoidancePriority;

        workPath           = new NavMeshPath();
        dynamicWanderRadius = wanderRadius;
        lastPos            = transform.position;
        lastSafePosition   = transform.position;
        sideSign           = (Random.value < 0.5f) ? -1 : +1;

        deathState = GetComponent<AgentDeathState>();
        if (deathState == null) deathState = gameObject.AddComponent<AgentDeathState>();

        Log($"{name}: Awake mode={knowledgeMode}");
    }

    protected void OnEnable()
    {
        timerRepath         = Random.Range(0f, Mathf.Max(0.01f, repathInterval));
        timerSense          = Random.Range(0f, Mathf.Max(0.01f, senseInterval));
        timerWanderRepath   = Random.Range(0f, Mathf.Max(0.1f, wanderRepathInterval));
        timerLeaderAcquire  = Random.Range(0f, Mathf.Max(0.1f, leaderAcquireInterval));
        timerFollowRepath   = 0f;
        timerStuck          = 0f;
        timerEmployeeSense  = Random.Range(0f, Mathf.Max(0.1f, employeeSenseInterval));
        timerFireCheck      = 0f;
    }

    protected void Start()
    {
        ApplyTypeAttributes();  // 属性固有パラメータを先に適用

        if (snapAgentToNavMeshOnStart &&
            NavMesh.SamplePosition(transform.position, out var hit, agentSnapMaxDistance, areaMask))
        {
            if (!agent.Warp(hit.position)) transform.position = hit.position;
        }

        // ゴール初期化（AllKnown / PartialKnown）
        if (findGoalsByTagOnStart &&
            (knowledgeMode == KnowledgeMode.AllKnown || knowledgeMode == KnowledgeMode.PartialKnown))
        {
            // 起動時のみ使用 — ランタイム呼び出しは Registry に切り替え
            RefreshAllGoalsByTagOnce();
        }
        BuildKnowledgeOnStart();

        if (stayInPlaceUntilInstructed)
        {
            // 教わった出口は保持したまま、目的地だけ持たせずにその場へ留める。
            BeginWaitingInPlace();
        }
        else
        {
            switch (knowledgeMode)
            {
                case KnowledgeMode.AllKnown:
                case KnowledgeMode.PartialKnown:
                    EvaluateAndSetBestDestination(); break;
                case KnowledgeMode.NoneKnownSearch:
                    ForceNewWanderDestination(true); break;
                case KnowledgeMode.NoneKnownFollow:
                    DetectNearbyEmployee();
                    if (firstDetectedEmployee == null) AcquireLeader(true);
                    break;
            }
        }

        // 【最適化】AgentRegistry と AgentUpdateScheduler に登録
        AgentRegistry.Instance?.Register(this);
        AgentUpdateScheduler.Instance?.Register(this);
    }

    protected void OnDestroy()
    {
        AgentRegistry.Instance?.Unregister(this);
        AgentUpdateScheduler.Instance?.Unregister(this);
    }

    protected void Update()
    {
        // 【最適化】死亡チェックのみ。重い処理は ScheduledTick() へ。
        if (deathState != null && deathState.IsDead) return;

        if (isWaitingInPlace)
        {
            HoldWaitingPosition();
            return;
        }

        if (playerMoveCommandActive)
        {
            UpdatePlayerMoveCommand();
            return;
        }

        if (waitingToDepart)
        {
            if (Time.time < instructionHoldUntil)
            {
                agent.isStopped = true;
                return;
            }

            waitingToDepart = false;
            agent.isStopped = false;
            EvaluateAndSetBestDestination();
        }

        // ---- Follow 用の軽量処理（毎フレーム必要）----
        if (knowledgeMode == KnowledgeMode.NoneKnownFollow)
        {
            if (assignedLeader != null)
            {
                leader      = assignedLeader;
                leaderAgent = assignedLeader.GetComponent<NavMeshAgent>();
            }

            timerLeaderAcquire += Time.deltaTime;
            if (!playerFollowCommandActive && timerLeaderAcquire >= leaderAcquireInterval)
            {
                timerLeaderAcquire = 0f;
                if (!leader || !leader.gameObject.activeInHierarchy ||
                    Vector3.Distance(transform.position, leader.position) > leaderLoseDistance)
                {
                    if (firstDetectedEmployee != null && firstDetectedEmployee.gameObject.activeInHierarchy)
                    {
                        float d = Vector3.Distance(transform.position, firstDetectedEmployee.position);
                        if (d <= senseRadius * 1.5f &&
                            AllowsAutomaticFollow(firstDetectedEmployee))
                        {
                            SetLeader(firstDetectedEmployee);
                            Log($"{name}: Re-following first detected employee {firstDetectedEmployee.name}");
                        }
                    }
                    else if (assignedLeader == null)
                    {
                        AcquireLeader(false);
                    }
                }
            }

            timerFollowRepath += Time.deltaTime;
            if (timerFollowRepath >= followRepathInterval)
            {
                timerFollowRepath = 0f;
                if (leader) FollowLeaderTick();
                else if (assignedLeader == null) AcquireLeader(false);
            }
        }

        // ---- Search 用の徘徊（軽量）----
        if (knowledgeMode == KnowledgeMode.NoneKnownSearch)
        {
            if (idleTimer > 0f) idleTimer -= Time.deltaTime;

            timerWanderRepath += Time.deltaTime;
            if (timerWanderRepath >= wanderRepathInterval)
            {
                timerWanderRepath = 0f;
                bool arrived = !agent.pathPending && agent.remainingDistance <= Mathf.Max(wanderArriveTolerance, 0.05f);
                bool slow    = agent.velocity.magnitude < stuckSpeedThreshold * 0.5f;
                if (idleTimer <= 0f && (arrived || slow))
                    ForceNewWanderDestination(false);
            }
        }

        // ---- Stuck 監視 ----
        StuckWatchdog();

        // NavMesh上の目的地点への到着だけでは消滅させない。
        // 実際の避難完了と消滅は Exit トリガーへの接触時だけ行う。
        if (hasActiveDestination &&
            agent.hasPath &&
            !agent.pathPending &&
            agent.pathStatus == NavMeshPathStatus.PathComplete &&
            agent.remainingDistance <= Mathf.Max(agent.stoppingDistance, 0.05f) &&
            agent.velocity.sqrMagnitude < 0.01f)
        {
            hasActiveDestination = false;
        }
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

    // ====== ゴール管理（HashSet 最適化） ======

    void AddKnownGoal(Transform t)
    {
        if (t != null && _myKnownGoalsSet.Add(t)) myKnownGoals.Add(t);
    }

    void AddKnownGoalRange(IReadOnlyList<Transform> list)
    {
        foreach (var t in list) AddKnownGoal(t);
    }

    void ClearKnownGoals()
    {
        myKnownGoals.Clear();
        _myKnownGoalsSet.Clear();
    }

    // ====== 炎回避 ======

    void CheckFireAvoidance()
    {
        if (FireSpreadManager.Instance == null) return;
        if (isNormalcyBias) return;                         // 正常性バイアス: 火災を認識しない
        if (isRubbernecker) { MoveTowardFire(); return; }  // 野次馬: 炎に近づく

        float distanceToFire = FireSpreadManager.Instance.GetDistanceToNearestFire(transform.position);

        if (distanceToFire < fireAvoidanceDistance)
        {
            if (!isInPanic && Random.value < panicProbability)
            {
                isInPanic = true;
                agent.speed *= 1.5f;
                Log($"{name}: PANIC! Fire too close!");
            }
            FindSafeDirectionAwayFromFire();
        }
        else if (isInPanic && distanceToFire > fireAvoidanceDistance * 2f)
        {
            isInPanic = false;
            agent.speed /= 1.5f;
        }

        if (distanceToFire > fireAvoidanceDistance) lastSafePosition = transform.position;
    }

    void FindSafeDirectionAwayFromFire()
    {
        if (FireSpreadManager.Instance == null) return;

        // 【最適化】IReadOnlyList を返すため allocation なし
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
                agent.SetDestination(navHit.position);
                hasActiveDestination = false;
                Log($"{name}: Avoiding fire, moving to safe position");
            }
        }
    }

    void MoveTowardFire()
    {
        var flames = FireSpreadManager.Instance?.GetAllFlamePositions();
        if (flames == null || flames.Count == 0) return;

        Vector3 towardFire = Vector3.zero;
        int count = 0;
        float attractRadSq = (fireAvoidanceDistance * 4f) * (fireAvoidanceDistance * 4f);

        for (int i = 0; i < flames.Count; i++)
        {
            float dx = flames[i].x - transform.position.x;
            float dz = flames[i].z - transform.position.z;
            float distSq = dx * dx + dz * dz;
            if (distSq < attractRadSq) { towardFire += new Vector3(dx, 0, dz).normalized; count++; }
        }

        if (count > 0 && towardFire.sqrMagnitude > 0.01f)
        {
            towardFire.Normalize();
            float distToFire = FireSpreadManager.Instance.GetDistanceToNearestFire(transform.position);
            // 安全距離の0.8倍より近い場合は近づかない（完全に飛び込まない）
            if (distToFire > fireAvoidanceDistance * 0.8f)
            {
                Vector3 target = transform.position + towardFire * fireAvoidanceDistance * 2f;
                if (NavMesh.SamplePosition(target, out var navHit, fireAvoidanceDistance, areaMask))
                {
                    agent.SetDestination(navHit.position);
                    hasActiveDestination = false;
                    Log($"{name}: Rubbernecker - attracted to fire!");
                }
            }
        }
    }

    void UpdateSafeGoals()
    {
        safeGoals.Clear();
        if (FireSpreadManager.Instance == null)
        {
            safeGoals.AddRange(myKnownGoals);
            return;
        }
        foreach (var goal in myKnownGoals)
        {
            if (goal == null || !goal.gameObject.activeInHierarchy) continue;
            if (!FireSpreadManager.Instance.IsGoalBlockedByFire(goal.position, goalBlockedDistance))
                safeGoals.Add(goal);
            else
                Log($"{name}: Goal {goal.name} is blocked by fire!");
        }
    }

    // ====== 初期知識 ======

    // 起動時のみ使う FindByTag（ランタイムでは Registry を使う）
    void RefreshAllGoalsByTagOnce()
    {
        var gos = GameObject.FindGameObjectsWithTag(goalTag);
        foreach (var go in gos)
            if (go && go.activeInHierarchy)
                AgentRegistry.Instance?.RegisterGoal(go.transform);
    }

    void BuildKnowledgeOnStart()
    {
        ClearKnownGoals();

        if (knowledgeMode == KnowledgeMode.AllKnown)
        {
            // Registry のゴールを全部知っている
            var registryGoals = AgentRegistry.Instance?.Goals;
            if (registryGoals != null) AddKnownGoalRange(registryGoals);
        }
        else if (knowledgeMode == KnowledgeMode.PartialKnown)
        {
            bool added = false;
            if (knownGoalsManual != null && knownGoalsManual.Length > 0)
            {
                foreach (var t in knownGoalsManual)
                    if (t && t.gameObject.activeInHierarchy) { AddKnownGoal(t); added = true; }
            }
            if (!added && autoPickRandomSubset)
            {
                var registryGoals = AgentRegistry.Instance?.Goals;
                if (registryGoals != null && registryGoals.Count > 0)
                {
                    int count = Mathf.Min(randomSubsetSize, registryGoals.Count);
                    var tmp = new List<Transform>(registryGoals);
                    for (int i = tmp.Count - 1; i > 0; i--)
                    {
                        int j = Random.Range(0, i + 1);
                        (tmp[i], tmp[j]) = (tmp[j], tmp[i]);
                    }
                    for (int i = 0; i < count; i++) AddKnownGoal(tmp[i]);
                }
            }
            CleanupNullOrInactive(myKnownGoals, _myKnownGoalsSet);
        }
        UpdateSafeGoals();
    }

    // ====== 属性適用 ======

    void ApplyTypeAttributes()
    {
        switch (customerType)
        {
            case CustomerType.Child:
                // パニックになりやすい
                panicProbability = Mathf.Clamp01(panicProbability * childPanicMultiplier);
                break;

            case CustomerType.Elderly:
                // 移動が遅い
                agent.speed        *= elderlySpeedMultiplier;
                agent.angularSpeed *= elderlySpeedMultiplier;
                break;

            case CustomerType.Disabled:
                // 耳が聞こえない → 声掛け反応範囲を縮小
                senseRadius      *= disabledSenseMultiplier;
                leaderSenseRadius *= disabledSenseMultiplier;
                // 階段が使えない → NavMeshエリアマスクを制限
                areaMask          = disabledAreaMask;
                agent.areaMask    = disabledAreaMask;
                // 出口を知らない場合は追従モード（付き添いが必要）
                if (knowledgeMode == KnowledgeMode.NoneKnownSearch ||
                    knowledgeMode == KnowledgeMode.NoneKnownFollow)
                    knowledgeMode = KnowledgeMode.NoneKnownFollow;
                break;

            case CustomerType.Rubbernecker:
                // 炎の方向へ向かう（CheckFireAvoidanceで分岐）
                isRubbernecker = true;
                break;

            case CustomerType.NormalcyBias:
                // 動かない・ゆっくり徘徊・火災を認識しない
                isNormalcyBias      = true;
                agent.speed        *= normalcyBiasSpeedMultiplier;
                agent.angularSpeed *= normalcyBiasSpeedMultiplier;
                knowledgeMode       = KnowledgeMode.NoneKnownSearch;
                // 長い初期待機（idleTimerのチェックでForceNewWanderDestinationをブロック）
                idleTimer = Random.Range(normalcyBiasIdleMin, normalcyBiasIdleMax);
                break;
        }
    }

    // ====== Goal 感知 ======

    void SenseNearbyGoalsAndLearn()
    {
        // 【最適化】FindGameObjectsWithTag → AgentRegistry.Goals（allocation なし）
        var goals = AgentRegistry.Instance?.Goals;
        if (goals == null) return;

        int learned = 0;
        Transform nearestGoalInRange = null;
        float nearestDistSqr = float.MaxValue;
        float sqr = senseRadius * senseRadius;
        Vector3 eye = transform.position + Vector3.up * eyeHeight;

        for (int i = 0; i < goals.Count; i++)
        {
            var goalTransform = goals[i];
            if (!goalTransform || !goalTransform.gameObject.activeInHierarchy) continue;

            Vector3 gp = goalTransform.position;
            float distSqr = (gp - transform.position).sqrMagnitude;
            if (distSqr > sqr) continue;

            if (requireLineOfSight)
            {
                Vector3 target = gp + Vector3.up * 0.5f;
                if (Physics.Linecast(eye, target, out var hit, lineOfSightObstacles, QueryTriggerInteraction.Ignore))
                    if (hit.transform != goalTransform) continue;
            }

            if (!NavMesh.SamplePosition(gp, out _, goalSampleMaxDistance, areaMask)) continue;

            // 【最適化】HashSet で O(1) Contains チェック
            if (!_myKnownGoalsSet.Contains(goalTransform))
            {
                AddKnownGoal(goalTransform);
                learned++;
            }

            if (distSqr < nearestDistSqr)
            {
                nearestDistSqr    = distSqr;
                nearestGoalInRange = goalTransform;
            }
        }

        if (learned > 0)
        {
            Log($"{name}: learned {learned} goal(s), now={myKnownGoals.Count}");
            UpdateSafeGoals();
        }

        // 正常性バイアス: 出口を見つけても自発的に向かわない
        // 従業員に追従中は、出口を感知しただけで隊列を離脱させない（EvaluateAndSetBestDestinationと同じガード）
        if (nearestGoalInRange != null && !isNormalcyBias && !isFollowingEmployee)
        {
            bool isSafe = FireSpreadManager.Instance == null ||
                !FireSpreadManager.Instance.IsGoalBlockedByFire(nearestGoalInRange.position, goalBlockedDistance);
            if (isSafe) ForceGoToGoal(nearestGoalInRange);
        }
    }

    void ForceGoToGoal(Transform goal)
    {
        if (goal == null) return;
        if (currentBest == goal && hasActiveDestination) return;

        leader = null; leaderAgent = null; assignedLeader = null;
        isFollowingEmployee = false; hasWanderTarget = false;

        if (knowledgeMode == KnowledgeMode.NoneKnownSearch || knowledgeMode == KnowledgeMode.NoneKnownFollow)
            knowledgeMode = KnowledgeMode.PartialKnown;

        if (NavMesh.SamplePosition(goal.position, out var hit, goalSampleMaxDistance, areaMask))
        {
            agent.ResetPath();
            bool ok = agent.SetDestination(hit.position);
            agent.isStopped = false;
            hasActiveDestination = ok;
            currentBest = goal;
            Log($"{name}: FORCED to go to detected goal: {goal.name}");
        }
    }

    // ====== 従業員検知 ======

    void DetectNearbyEmployee()
    {
        if (firstDetectedEmployee != null)
        {
            if (!firstDetectedEmployee.gameObject.activeInHierarchy)
            {
                firstDetectedEmployee = null;
            }
            else
            {
                if (!isFollowingEmployee && knowledgeMode == KnowledgeMode.NoneKnownFollow)
                {
                    float d = Vector3.Distance(transform.position, firstDetectedEmployee.position);
                    if (d <= senseRadius && AllowsAutomaticFollow(firstDetectedEmployee))
                    {
                        SetLeader(firstDetectedEmployee);
                        Log($"{name}: Auto-following detected employee {firstDetectedEmployee.name}");
                    }
                }
                return;
            }
        }

        // 【最適化】FindGameObjectsWithTag → AgentRegistry.Employees
        var employees = AgentRegistry.Instance?.Employees;
        if (employees == null) return;

        float closestDistSqr = senseRadius * senseRadius;
        Transform closestEmployee = null;

        for (int i = 0; i < employees.Count; i++)
        {
            var rec = employees[i];
            if (!rec.IsAlive) continue;

            float distSqr = (rec.Transform.position - transform.position).sqrMagnitude;
            if (distSqr < closestDistSqr)
            {
                closestDistSqr  = distSqr;
                closestEmployee = rec.Transform;
            }
        }

        if (closestEmployee != null)
        {
            firstDetectedEmployee = closestEmployee;
            Log($"{name}: First employee detected: {closestEmployee.name}");
            if (knowledgeMode == KnowledgeMode.NoneKnownFollow &&
                AllowsAutomaticFollow(closestEmployee))
            {
                SetLeader(closestEmployee);
                Log($"{name}: Auto-following detected employee {closestEmployee.name}");
            }
        }
    }

    bool AllowsAutomaticFollow(Transform employee)
    {
        if (employee == null) return false;
        var employeeAgent = employee.GetComponent<EmployeeAgentMove>();
        return employeeAgent == null || employeeAgent.AllowsAutomaticCustomerFollow();
    }

    // ====== 徘徊 ======

    void ForceNewWanderDestination(bool resetRadius)
    {
        if (idleTimer > 0f) return;
        if (resetRadius) dynamicWanderRadius = wanderRadius;

        const int triesPerRadius = 8;
        float radius = dynamicWanderRadius;

        for (int grow = 0; grow < 3; grow++)
        {
            for (int i = 0; i < triesPerRadius; i++)
            {
                Vector2 r = Random.insideUnitCircle * radius;
                Vector3 candidate = transform.position + new Vector3(r.x, 0f, r.y);

                if (FireSpreadManager.Instance != null &&
                    FireSpreadManager.Instance.IsPositionNearFire(candidate, fireAvoidanceDistance))
                    continue;

                if (NavMesh.SamplePosition(candidate, out var hit, Mathf.Min(2.5f, radius), areaMask))
                {
                    // 過去に訪れた地点に近すぎる候補はスキップして循環を防ぐ
                    bool tooClose = false;
                    float histSqr = wanderHistoryRadius * wanderHistoryRadius;
                    foreach (var past in wanderHistory)
                        if ((hit.position - past).sqrMagnitude < histSqr) { tooClose = true; break; }
                    if (tooClose) continue;

                    agent.ResetPath();
                    bool ok = agent.SetDestination(hit.position);
                    agent.isStopped = false;
                    if (ok)
                    {
                        wanderHistory.Enqueue(hit.position);
                        if (wanderHistory.Count > WanderHistorySize) wanderHistory.Dequeue();
                        currentWanderTarget = hit.position;
                        hasWanderTarget = true;
                        idleTimer = Random.Range(idleAfterWanderMin, idleAfterWanderMax);
                        dynamicWanderRadius = Mathf.Min(radius * wanderRadiusGrowth, wanderRadiusMax);
                        return;
                    }
                }
            }
            radius = Mathf.Min(radius * wanderRadiusGrowth, wanderRadiusMax);
        }
        hasWanderTarget = false;
    }

    // ====== リーダー取得 & 追従 ======

    void AcquireLeader(bool initial)
    {
        leader = null; leaderAgent = null;

        float bestScore = Mathf.Infinity;
        Transform best = null; NavMeshAgent bestNav = null;

        var registry = AgentRegistry.Instance;
        if (registry == null) goto fallback;

        // 【最適化】FindGameObjectsWithTag × 2 → Registry 参照（allocation なし）
        var customers = registry.Customers;
        for (int i = 0; i < customers.Count; i++)
        {
            var rec = customers[i];
            if (rec.Agent == this || !rec.IsAlive) continue;
            // 出口を知らないエージェントをリーダーにすると A→B→A の循環が発生するためスキップ
            var cMode = rec.Agent.knowledgeMode;
            if (cMode == KnowledgeMode.NoneKnownSearch || cMode == KnowledgeMode.NoneKnownFollow) continue;

            float d = Vector3.Distance(transform.position, rec.Transform.position);
            if (d > leaderSenseRadius) continue;
            if (rec.Nav == null || !rec.Nav.hasPath || rec.Nav.velocity.magnitude < leaderMinSpeed) continue;

            if (d < bestScore) { bestScore = d; best = rec.Transform; bestNav = rec.Nav; }
        }

        var employees = registry.Employees;
        for (int i = 0; i < employees.Count; i++)
        {
            var rec = employees[i];
            if (!rec.IsAlive) continue;

            float d = Vector3.Distance(transform.position, rec.Transform.position);
            if (d > leaderSenseRadius) continue;
            if (rec.Nav == null || !rec.Nav.hasPath || rec.Nav.velocity.magnitude < leaderMinSpeed) continue;

            float score = d - 5f;   // 従業員優先ボーナス
            if (score < bestScore) { bestScore = score; best = rec.Transform; bestNav = rec.Nav; }
        }

        fallback:
        if (best != null)
        {
            leader = best; leaderAgent = bestNav;
            FollowLeaderTick();
        }
        else if (initial)
        {
            knowledgeMode = KnowledgeMode.NoneKnownSearch;
            ForceNewWanderDestination(true);
        }
    }

    void FollowLeaderTick()
    {
        if (!leader)
        {
            leader = null; leaderAgent = null; assignedLeader = null; isFollowingEmployee = false;
            if (playerFollowCommandActive)
            {
                playerFollowCommandActive = false;
                ResumeAutonomousMovement();
            }
            return;
        }

        if (leaderAgent != null &&
            (!leaderAgent.hasPath || leaderAgent.velocity.magnitude < leaderMinSpeed))
        {
            float dist = Vector3.Distance(transform.position, leader.position);
            float waitDist = isFollowingEmployee ? 8f : 2.5f;
            if (dist > waitDist)
            {
                if (assignedLeader == null || !isFollowingEmployee) AcquireLeader(false);
                return;
            }
        }

        if (playerFollowCommandActive)
        {
            if (TryGetPlayerFollowPoint(out Vector3 followPoint))
            {
                agent.SetDestination(followPoint);
                agent.isStopped = false;
                hasActiveDestination = false;
            }
            else if (agent.hasPath)
            {
                // 間を空けて立てる場所がないときはその場で待つ（プレイヤーの位置へは向かわない）。
                agent.ResetPath();
            }

            return;
        }

        Vector3 fwd = leader.forward;
        if (fwd.sqrMagnitude < 0.01f) fwd = (leader.position - transform.position).normalized;

        float backDistance = followBackDistance;
        float sideDistance = followSideOffset * sideSign;

        if (isFollowingEmployee && assignedFollowSlot >= 0)
        {
            GetFollowSlotOffset(assignedFollowSlot, out backDistance, out sideDistance);
        }

        Vector3 target = leader.position
                        - fwd.normalized * backDistance
                        + Vector3.Cross(Vector3.up, fwd).normalized * sideDistance;

        if (NavMesh.SamplePosition(target, out NavMeshHit hit, 2.5f, areaMask))
        {
            agent.SetDestination(hit.position);
            agent.isStopped = false;
            hasActiveDestination = false;
        }

        float maxDist = (isFollowingEmployee || playerFollowCommandActive)
            ? leaderLoseDistance * 2f
            : leaderLoseDistance;
        if (!playerFollowCommandActive &&
            Vector3.Distance(transform.position, leader.position) > maxDist)
        {
            Log($"{name}: Lost leader (distance > {maxDist})");
            leader = null; leaderAgent = null;
            if (assignedLeader != null)
            {
                assignedLeader = null; isFollowingEmployee = false;
                if (myKnownGoals.Count > 0)
                {
                    knowledgeMode = KnowledgeMode.PartialKnown;
                    EvaluateAndSetBestDestination();
                }
            }
        }
    }

    /// <summary>グループで付いて行くときの列の位置（2 人ずつ横に並び、後ろへ列を作る）。</summary>
    void GetFollowSlotOffset(int slot, out float backDistance, out float sideDistance)
    {
        int row = slot / 2;
        int column = slot % 2 == 0 ? -1 : 1;
        backDistance = 1.8f + row * 1.3f;
        sideDistance = column * Mathf.Max(followSideOffset, 0.9f);
    }

    /// <summary>
    /// プレイヤーについて行くときの目的地。プレイヤーが進んでいる向きの後ろ（割り当てられた列）に付く。
    /// プレイヤーより前にいる客は、回り込むとぶつかるので今いる側のまま同じだけ距離を保つ。
    /// どちらもプレイヤーとの間を PlayerFollowPersonalSpace 以上空け、押さないようにする。
    /// </summary>
    /// <remarks>
    /// プレイヤーの向き（transform.forward）は使わない。VR では体の向きと歩く向きが一致せず、
    /// 「後ろ」がプレイヤーの進む先になって客が正面からぶつかってくるため。
    /// </remarks>
    bool TryGetPlayerFollowPoint(out Vector3 point)
    {
        Vector3 leaderPosition = leader.position;
        Vector3 moved = Vector3.ProjectOnPlane(leaderPosition - playerFollowLastLeaderPosition, Vector3.up);
        if (moved.magnitude >= PlayerFollowHeadingStep)
        {
            playerFollowHeading = moved.normalized;
            playerFollowLastLeaderPosition = leaderPosition;
        }

        GetFollowSlotOffset(Mathf.Max(assignedFollowSlot, 0), out float backDistance, out float sideDistance);
        float keepDistance = Mathf.Max(
            new Vector2(backDistance, sideDistance).magnitude, PlayerFollowPersonalSpace);
        Vector3 toCustomer = Vector3.ProjectOnPlane(transform.position - leaderPosition, Vector3.up);
        Vector3 ownSide = toCustomer.sqrMagnitude > 0.01f
            ? leaderPosition + toCustomer.normalized * keepDistance
            : leaderPosition - playerFollowHeading * keepDistance;

        Vector3 behind = leaderPosition
                         - playerFollowHeading * backDistance
                         + Vector3.Cross(Vector3.up, playerFollowHeading) * sideDistance;
        bool isAhead = Vector3.Dot(toCustomer, playerFollowHeading) > 0f;

        // 後ろの列に棚などで立てないときも、回り込まずに今いる側で待つ。
        return TrySamplePlayerFollowPoint(isAhead ? ownSide : behind, leaderPosition, out point) ||
               (!isAhead && TrySamplePlayerFollowPoint(ownSide, leaderPosition, out point));
    }

    bool TrySamplePlayerFollowPoint(Vector3 candidate, Vector3 leaderPosition, out Vector3 point)
    {
        point = Vector3.zero;
        if (!NavMesh.SamplePosition(candidate, out NavMeshHit hit, 2.5f, areaMask) ||
            Vector3.ProjectOnPlane(hit.position - leaderPosition, Vector3.up).magnitude <
            PlayerFollowPersonalSpace)
        {
            return false;
        }

        point = hit.position;
        return true;
    }

    /// <summary>
    /// 追従を始めた時点では、客から見てプレイヤーのいる向きを進む向きとみなす。
    /// こうすると客はいま立っている側の後ろに付き、プレイヤーの前を横切らない。
    /// </summary>
    void ResetPlayerFollowHeading()
    {
        Vector3 toLeader = Vector3.ProjectOnPlane(leader.position - transform.position, Vector3.up);
        if (toLeader.sqrMagnitude < 0.01f)
        {
            toLeader = Vector3.ProjectOnPlane(leader.forward, Vector3.up);
        }

        playerFollowHeading = toLeader.sqrMagnitude > 0.0001f ? toLeader.normalized : Vector3.forward;
        playerFollowLastLeaderPosition = leader.position;
    }

    // ====== 最短 Goal へ ======

    void EvaluateAndSetBestDestination()
    {
        if (isFollowingEmployee) return;

        UpdateSafeGoals();
        var candidates = safeGoals;

        if (candidates.Count == 0)
        {
            // フォールバック: Registry の全ゴールを試す
            var all = AgentRegistry.Instance?.Goals;
            if (all != null && all.Count > myKnownGoals.Count)
            {
                AddKnownGoalRange(all);
                UpdateSafeGoals();
                candidates = safeGoals;
            }

            if (candidates.Count == 0)
            {
                Log($"{name}: No safe goals available! Wandering...");
                knowledgeMode = KnowledgeMode.NoneKnownSearch;
                ForceNewWanderDestination(true);
                return;
            }
        }

        Transform best = null;
        float bestCost = Mathf.Infinity;
        Vector3 from = agent.transform.position;

        foreach (var g in candidates)
        {
            if (!g || !g.gameObject.activeInHierarchy) continue;
            if (!NavMesh.SamplePosition(g.position, out var gh, goalSampleMaxDistance, areaMask)) continue;
            if (!NavMesh.CalculatePath(from, gh.position, areaMask, workPath)) continue;

            if (workPath.status == NavMeshPathStatus.PathComplete)
            {
                float len = PathLength(workPath);

                if (FireSpreadManager.Instance != null)
                {
                    bool blocked = false;
                    var corners = workPath.corners;
                    for (int i = 0; i < corners.Length; i++)
                    {
                        if (FireSpreadManager.Instance.IsPositionNearFire(corners[i], fireAvoidanceDistance * 0.8f))
                        { blocked = true; break; }
                    }
                    if (blocked) len += 100f;
                }

                if (len < bestCost) { bestCost = len; best = g; }
            }
            else if (!preferReachableOnly && allowPartialPathFallback &&
                     workPath.corners != null && workPath.corners.Length >= 2)
            {
                float len = PathLength(workPath) + 5f;
                if (len < bestCost) { bestCost = len; best = g; }
            }
        }

        if (best != null && NavMesh.SamplePosition(best.position, out var bestHit, goalSampleMaxDistance, areaMask))
        {
            if (currentBest == best && hasActiveDestination && agent.hasPath &&
                agent.pathStatus != NavMeshPathStatus.PathInvalid)
            {
                agent.isStopped = false;
                return;
            }

            agent.ResetPath();
            bool ok = agent.SetDestination(bestHit.position);
            agent.isStopped = false;
            hasActiveDestination = ok;
            currentBest = best;
            leader = null; leaderAgent = null; hasWanderTarget = false; assignedLeader = null;
        }
        else
        {
            hasActiveDestination = false;
        }
    }

    // ====== Stuck 監視 ======

    void StuckWatchdog()
    {
        timerStuck += Time.deltaTime;
        if (timerStuck < stuckCheckInterval) return;
        timerStuck = 0f;

        float moved = Vector3.Distance(transform.position, lastPos);
        lastPos = transform.position;

        bool almostStopped = agent.velocity.magnitude < stuckSpeedThreshold && moved < stuckMoveEpsilon;
        if (!almostStopped) return;

        if (knowledgeMode == KnowledgeMode.NoneKnownSearch)
        {
            ForceNewWanderDestination(false);
        }
        else if (knowledgeMode == KnowledgeMode.NoneKnownFollow)
        {
            // プレイヤーについて行く客は、プレイヤーが止まれば後ろで立ち止まるのが正常なので、
            // 動かないからといって別のリーダーを探さない。
            if (playerFollowCommandActive)
            {
                return;
            }

            if (firstDetectedEmployee != null && firstDetectedEmployee.gameObject.activeInHierarchy)
            {
                float d = Vector3.Distance(transform.position, firstDetectedEmployee.position);
                if (d <= senseRadius * 1.5f &&
                    AllowsAutomaticFollow(firstDetectedEmployee))
                {
                    SetLeader(firstDetectedEmployee);
                    Log($"{name}: Stuck - Re-following first detected employee {firstDetectedEmployee.name}");
                }
                else
                {
                    AcquireLeader(false);
                    Log($"{name}: Stuck - Re-acquiring leader");
                }
            }
            else
            {
                AcquireLeader(false);
            }
        }
        else
        {
            if (!TryCongestionSideStep())
            {
                hasActiveDestination = false;
                EvaluateAndSetBestDestination();
            }
            Log($"{name}: Stuck - clearing congestion");
        }
    }

    void UpdatePlayerMoveCommand()
    {
        if (agent.pathPending)
        {
            return;
        }

        if (agent.hasPath &&
            agent.remainingDistance > Mathf.Max(agent.stoppingDistance, arriveTolerance))
        {
            agent.isStopped = false;
            return;
        }

        playerMoveCommandActive = false;
        ResumeAutonomousMovement();
    }

    void ResumeAutonomousMovement()
    {
        if (myKnownGoals.Count > 0)
        {
            knowledgeMode = KnowledgeMode.PartialKnown;
            EvaluateAndSetBestDestination();
        }
        else
        {
            knowledgeMode = KnowledgeMode.NoneKnownSearch;
            ForceNewWanderDestination(true);
        }
    }

    bool TryCongestionSideStep()
    {
        Vector3 right = transform.right;
        right.y = 0f;
        if (right.sqrMagnitude <= 0.001f) right = Vector3.right;

        Vector3 candidate = transform.position +
                            right.normalized * sideSign * congestionSideStepDistance -
                            transform.forward * 0.5f;

        if (!NavMesh.SamplePosition(candidate, out NavMeshHit hit,
            congestionSideStepDistance, areaMask))
        {
            return false;
        }

        agent.ResetPath();
        agent.isStopped = false;
        congestionRecoveryUntil = Time.time + 0.75f;
        return agent.SetDestination(hit.position);
    }

    // ====== ユーティリティ ======

    static float PathLength(NavMeshPath p)
    {
        var cs = p.corners; float d = 0f;
        for (int i = 1; i < cs.Length; i++) d += Vector3.Distance(cs[i - 1], cs[i]);
        return d;
    }

    /// <summary>List と HashSet を同期しながらnull/非アクティブを除去</summary>
    static void CleanupNullOrInactive(List<Transform> list, HashSet<Transform> set)
    {
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var t = list[i];
            if (!t || !t.gameObject.activeInHierarchy)
            {
                set.Remove(t);
                list.RemoveAt(i);
            }
        }
    }

    void OnDrawGizmosSelected()
    {
        if (!drawGizmos) return;
        Gizmos.color = Color.yellow;
        Gizmos.DrawWireSphere(transform.position, senseRadius);
        Gizmos.color = new Color(1f, 0.5f, 0f, 0.2f);
        Gizmos.DrawWireSphere(transform.position, fireAvoidanceDistance);
        if (myKnownGoals != null)
        {
            foreach (var goal in myKnownGoals)
            {
                if (goal != null)
                {
                    bool safe = safeGoals != null && safeGoals.Contains(goal);
                    Gizmos.color = safe ? Color.green : Color.red;
                    Gizmos.DrawLine(transform.position + Vector3.up * 0.05f, goal.position + Vector3.up * 0.05f);
                }
            }
        }
        if (firstDetectedEmployee != null)
        {
            Gizmos.color = Color.blue;
            Vector3 start = transform.position + Vector3.up * 0.15f;
            Vector3 end   = firstDetectedEmployee.position + Vector3.up * 0.15f;
            int segments = 10;
            for (int i = 0; i < segments; i++)
            {
                if (i % 2 == 0)
                {
                    Gizmos.DrawLine(
                        Vector3.Lerp(start, end, (float)i / segments),
                        Vector3.Lerp(start, end, (float)(i + 1) / segments));
                }
            }
        }
        if (leader)
        {
            Gizmos.color = isFollowingEmployee ? Color.red : Color.magenta;
            Gizmos.DrawLine(transform.position + Vector3.up * 0.1f, leader.position + Vector3.up * 0.1f);
        }
        if (currentBest)
        {
            Gizmos.color = Color.green;
            Gizmos.DrawLine(transform.position + Vector3.up * 0.05f, currentBest.position + Vector3.up * 0.05f);
        }
        if (hasWanderTarget)
        {
            Gizmos.color = Color.cyan;
            Gizmos.DrawWireSphere(currentWanderTarget, 0.2f);
        }

        // 属性タイプ表示
        if (customerType != CustomerType.Normal)
        {
            Gizmos.color = customerType switch
            {
                CustomerType.Child        => new Color(1f, 0.85f, 0f),   // 黄
                CustomerType.Elderly      => new Color(0.6f, 0.4f, 0.9f), // 紫
                CustomerType.Disabled     => new Color(0f, 0.8f, 1f),    // 水色
                CustomerType.Rubbernecker => Color.red,                   // 赤
                CustomerType.NormalcyBias => Color.gray,                  // グレー
                _                         => Color.white
            };
            Gizmos.DrawWireSphere(transform.position + Vector3.up * 0.6f, 0.35f);
        }
    }

    void Log(string m)  { if (debugLogs) Debug.Log(m, this); }
    void Warn(string m) { if (debugLogs) Debug.LogWarning(m, this); }

    // ====== 待機（その場でじっとする） ======

    /// <summary>
    /// 指示を受けるまでその場に留まる。徘徊・出口への移動・従業員への自動追従をすべて止める。
    /// </summary>
    public void BeginWaitingInPlace()
    {
        isWaitingInPlace = true;
        hasActiveDestination = false;
        hasWanderTarget = false;
        waitingToDepart = false;
        currentBest = null;
        leader = null;
        leaderAgent = null;
        assignedLeader = null;
        isFollowingEmployee = false;
        playerMoveCommandActive = false;
        playerFollowCommandActive = false;
        HoldWaitingPosition();
        Log($"{name}: Waiting in place until instructed");
    }

    /// <summary>
    /// 従業員またはプレイヤーの指示を受けて待機を解除する。
    /// </summary>
    /// <returns>待機中だったか。既に動いている客なら false。</returns>
    bool ReleaseWaitingInPlace(string instructedBy)
    {
        if (!isWaitingInPlace) return false;

        isWaitingInPlace = false;
        if (agent && agent.isOnNavMesh) agent.isStopped = false;
        Log($"{name}: Instructed by {instructedBy} - stops waiting");
        return true;
    }

    void HoldWaitingPosition()
    {
        if (!agent || !agent.isOnNavMesh) return;
        if (agent.hasPath) agent.ResetPath();
        if (!agent.isStopped) agent.isStopped = true;
    }

    // ====== 外部API ======

    public bool SetLeader(Transform newLeader)
    {
        return SetLeader(newLeader, -1);
    }

    /// <returns>リーダー設定が実際に反映されたか（既に別の従業員を検知済みの場合は拒否されfalseを返す）</returns>
    public bool SetLeader(Transform newLeader, int followSlot)
    {
        if (newLeader == null)
        {
            assignedLeader = null; leader = null; leaderAgent = null; isFollowingEmployee = false;
            assignedFollowSlot = -1;
            agent.avoidancePriority = defaultAvoidancePriority;
            if (myKnownGoals.Count > 0)
            { knowledgeMode = KnowledgeMode.PartialKnown; EvaluateAndSetBestDestination(); }
            else
            { knowledgeMode = KnowledgeMode.NoneKnownSearch; ForceNewWanderDestination(true); }
            Log($"{name}: Leader released");
            return true;
        }

        // 待機中は自動追従の処理そのものが止まっているため、ここへ来るのは
        // 従業員のグループ誘導かプレイヤーの指示だけ。
        ReleaseWaitingInPlace(newLeader.name);

        bool isEmployee = newLeader.CompareTag(employeeTag);
        if (isEmployee)
        {
            if (firstDetectedEmployee == null) firstDetectedEmployee = newLeader;
            if (firstDetectedEmployee != newLeader)
            { Log($"{name}: Rejecting leader {newLeader.name}"); return false; }
        }

        assignedLeader = newLeader;
        assignedFollowSlot = followSlot;
        leader         = newLeader;
        leaderAgent    = newLeader.GetComponent<NavMeshAgent>();

        if (isEmployee)
        {
            isFollowingEmployee = true;
            agent.avoidancePriority = Mathf.Clamp(60 + Mathf.Max(followSlot, 0), 60, 89);
            Log($"{name}: Following employee {newLeader.name}");
        }
        else            { isFollowingEmployee = false; Log($"{name}: Following customer {newLeader.name}"); }

        knowledgeMode   = KnowledgeMode.NoneKnownFollow;
        hasWanderTarget = false;
        return true;
    }

    public void TeachGoalKnowledge(List<Transform> goals, Transform teacher = null)
    {
        if (goals == null || goals.Count == 0) return;

        if (teacher != null && teacher.CompareTag(employeeTag))
        {
            if (firstDetectedEmployee == null) firstDetectedEmployee = teacher;
            if (firstDetectedEmployee != teacher)
            { Log($"{name}: Rejecting knowledge from {teacher.name}"); return; }
        }

        int learnedCount = 0;
        foreach (var g in goals)
        {
            if (g && !_myKnownGoalsSet.Contains(g))   // 【最適化】HashSet でチェック
            { AddKnownGoal(g); learnedCount++; }
        }

        if (learnedCount > 0)
        {
            Log($"{name}: Taught {learnedCount} goal(s), total: {myKnownGoals.Count}");
            UpdateSafeGoals();
        }

        if (isFollowingEmployee) { Log($"{name}: Knowledge stored, still following employee"); return; }

        if (isWaitingInPlace)
        {
            // じっとしている客は、従業員に出口を教わった時点で避難を始める。
            ReleaseWaitingInPlace(teacher != null ? teacher.name : "従業員");
            leader = null; leaderAgent = null; assignedLeader = null; hasWanderTarget = false;
            agent.avoidancePriority = defaultAvoidancePriority;
            if (myKnownGoals.Count > 0 && knowledgeMode != KnowledgeMode.AllKnown)
            {
                knowledgeMode = KnowledgeMode.PartialKnown;
            }
            instructionHoldUntil = Time.time;
            waitingToDepart = false;
            agent.ResetPath();
            agent.isStopped = false;
            EvaluateAndSetBestDestination();
            Log($"{name}: Told to evacuate with {myKnownGoals.Count} goal(s)");
            return;
        }

        if (myKnownGoals.Count > 0 && knowledgeMode != KnowledgeMode.AllKnown)
        {
            // PartialKnown の客でも、従業員から新しい出口を学んだ場合は目的地を再評価する。
            // 以前はモード遷移時しか評価されず、先に選んだ（より遠い）出口を維持していた。
            bool shouldStartDeparture =
                !waitingToDepart &&
                (knowledgeMode != KnowledgeMode.PartialKnown || learnedCount > 0);
            knowledgeMode = KnowledgeMode.PartialKnown;
            leader = null; leaderAgent = null; assignedLeader = null; hasWanderTarget = false;
            agent.avoidancePriority = defaultAvoidancePriority;

            if (shouldStartDeparture)
            {
                instructionHoldUntil = Time.time;
                waitingToDepart = false;
                agent.ResetPath();
                agent.isStopped = false;
                EvaluateAndSetBestDestination();
            }
            Log($"{name}: Switched to PartialKnown with {myKnownGoals.Count} goal(s)");
        }
    }

    /// <summary>
    /// SimulationManager との互換性維持用。
    /// 内部的には AgentRegistry からゴールを再取得して知識を再構築する。
    /// </summary>
    public void RefreshAllGoalsByTag() => BuildKnowledgeOnStart();

    public void SetKnowledgeMode(KnowledgeMode mode)
    {
        knowledgeMode = mode;
        BuildKnowledgeOnStart();
        isFollowingEmployee = false;
        firstDetectedEmployee = null;

        switch (mode)
        {
            case KnowledgeMode.AllKnown:
            case KnowledgeMode.PartialKnown:
                EvaluateAndSetBestDestination(); break;
            case KnowledgeMode.NoneKnownSearch:
                leader = null; leaderAgent = null; assignedLeader = null; ForceNewWanderDestination(true); break;
            case KnowledgeMode.NoneKnownFollow:
                hasWanderTarget = false; assignedLeader = null; AcquireLeader(true); break;
        }
    }

    public bool MoveInDirection(Vector3 direction)
    {
        direction.y = 0f;
        if (!agent || !agent.isOnNavMesh || direction.sqrMagnitude <= 0.001f) return false;

        ReleaseWaitingInPlace("プレイヤーの移動指示");
        agent.ResetPath();
        agent.isStopped = false;
        playerFollowCommandActive = false;
        hasActiveDestination = false;
        assignedLeader = null;
        leader = null;
        leaderAgent = null;

        if (TryFindCommandDestination(direction.normalized, out Vector3 destination))
        {
            playerMoveCommandActive = agent.SetDestination(destination);
            if (playerMoveCommandActive)
            {
                return true;
            }
        }

        playerMoveCommandActive = false;
        ResumeAutonomousMovement();
        return false;
    }

    /// <summary>
    /// プレイヤーに示された方向へ進むための目的地を探す。
    /// まず NavMesh 上を棚や壁に当たるまでまっすぐ進んだ地点を使い、すぐ塞がれているときだけ、
    /// その方向の先にある地点のうち遠回りにならずに行ける所を選ぶ。
    /// （経路の形を問わず先の地点へ向かわせると、棚を大きく回り込んで示した方向と逆へ歩き出すことがある）
    /// </summary>
    bool TryFindCommandDestination(Vector3 direction, out Vector3 destination)
    {
        Vector3 start = agent.nextPosition;
        destination = start + direction * PlayerCommandMaxDistance;
        if (NavMesh.Raycast(start, destination, out NavMeshHit blocked, areaMask))
        {
            destination = blocked.position;
        }

        if (Vector3.Distance(start, destination) >= PlayerCommandMinDistance)
        {
            return true;
        }

        for (float distance = PlayerCommandMaxDistance; distance >= PlayerCommandMinDistance; distance -= 2f)
        {
            if (!NavMesh.SamplePosition(start + direction * distance, out NavMeshHit hit,
                goalSampleMaxDistance, areaMask))
            {
                continue;
            }

            if (!agent.CalculatePath(hit.position, workPath) ||
                workPath.status != NavMeshPathStatus.PathComplete)
            {
                continue;
            }

            float straightDistance = Vector3.Distance(start, hit.position);
            if (PathLength(workPath) > straightDistance * PlayerCommandMaxDetourRatio + 1f)
            {
                continue;
            }

            destination = hit.position;
            return true;
        }

        return false;
    }

    public bool FollowTarget(Transform target, int slotIndex)
    {
        if (target == null) return false;
        ReleaseWaitingInPlace("プレイヤーの誘導");
        playerMoveCommandActive = false;
        SetLeader(target, slotIndex);
        playerFollowCommandActive = leader == target;
        if (playerFollowCommandActive)
        {
            ResetPlayerFollowHeading();
            agent.isStopped = false;
            FollowLeaderTick();
        }
        return leader == target;
    }

    public void StopFollowing()
    {
        playerFollowCommandActive = false;
        SetLeader(null);
    }

    public bool IsFollowing(Transform target)
    {
        return leader == target;
    }

    public bool EvacuateTo(Transform exit)
    {
        if (exit == null || !agent || !agent.isOnNavMesh) return false;
        ReleaseWaitingInPlace("避難誘導");
        SetLeader(null);
        AddKnownGoal(exit);
        knowledgeMode = KnowledgeMode.PartialKnown;
        ForceGoToGoal(exit);
        return currentBest == exit || hasActiveDestination;
    }

    void OnTriggerEnter(Collider other)
    {
        if (!other.CompareTag("Exit")) return;
        OfficialTrainingSessionTracker.TryRecordCustomerEvacuated(this);
        Debug.Log($"{gameObject.name}は避難しました");
        Destroy(gameObject);
    }
}
