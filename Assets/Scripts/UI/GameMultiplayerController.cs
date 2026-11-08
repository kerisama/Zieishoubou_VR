using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;

/// <summary>
/// GameシーンのLAN同期を行う。プレイヤーは各所有者が入力し、
/// NPC・火災・訓練完了判定はHostだけが進行してSlaveへスナップショットを配信する。
/// </summary>
[DefaultExecutionOrder(-500)]
public sealed class GameMultiplayerController : MonoBehaviour
{
    sealed class RemotePlayer
    {
        public string MemberId;
        public GameObject Object;
        public Transform Transform;
        public Vector3 TargetPosition;
        public Quaternion TargetRotation;
        public bool HasState;
    }

    sealed class AgentEntity
    {
        public string Id;
        public GameObject Object;
        public Transform Transform;
        public Behaviour AuthorityBehaviour;
        public NavMeshAgent NavMeshAgent;
        public Vector3 TargetPosition;
        public Quaternion TargetRotation;
        public bool HasState;
    }

    sealed class FireEntity
    {
        public string Id;
        public FireExtinguishable Extinguishable;
        public FireSpreadController Spread;
    }

    sealed class ExtinguisherEntity
    {
        public string Id;
        public GameObject Object;
        public Transform Transform;
        public Transform OriginalParent;
        public ExtinguisherAnimationController Animation;
        public string OwnerId = string.Empty;
    }

    const string GameSceneName = "Game";
    const string TitleSceneName = "Title";
    const float PlayerSendInterval = 1f / 15f;
    const float WorldSendInterval = 0.1f;
    const float FireSendInterval = 0.2f;
    const float ItemSendInterval = 0.5f;
    const float SpraySendInterval = 1f / 15f;
    // 放射の命中は毎フレーム発生する。命中時間を貯めてこの間隔でまとめて送る。
    const float ExtinguishSendInterval = 1f / 15f;
    // Host が1回の EXTINGUISH で受け付ける放射時間の上限（HandleExtinguishCommand と同じ値）。
    const float MaximumExtinguishDeltaPerCommand = 0.15f;
    const float CommunicationSendInterval = 0.5f;
    const float ReportNotificationRetryInterval = 0.5f;
    const float MaximumPlayerStep = 8f;
    const float MaximumWorldCoordinate = 10000f;
    const float ExitValidationDistance = 4f;

    static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    static GameMultiplayerController instance;

    readonly Dictionary<string, RemotePlayer> remotePlayers =
        new Dictionary<string, RemotePlayer>();
    readonly List<AgentEntity> agents = new List<AgentEntity>();
    readonly Dictionary<string, AgentEntity> agentsById =
        new Dictionary<string, AgentEntity>();
    readonly List<FireEntity> fires = new List<FireEntity>();
    readonly Dictionary<string, FireEntity> firesById =
        new Dictionary<string, FireEntity>();
    readonly List<ExtinguisherEntity> extinguishers = new List<ExtinguisherEntity>();
    readonly Dictionary<string, ExtinguisherEntity> extinguishersById =
        new Dictionary<string, ExtinguisherEntity>();
    readonly Dictionary<GameObject, string> extinguisherIdsByObject =
        new Dictionary<GameObject, string>();
    readonly HashSet<string> leadingMembers = new HashSet<string>();
    readonly HashSet<string> exitedMembers = new HashSet<string>();
    readonly HashSet<string> replayReadyMembers = new HashSet<string>();
    readonly List<Transform> exits = new List<Transform>();

    LanMultiplayerSession session;
    Transform localPlayer;
    float nextPlayerSendTime;
    float nextWorldSendTime;
    float nextFireSendTime;
    float nextItemSendTime;
    float nextSpraySendTime;
    float nextExtinguishSendTime;
    FireEntity pendingExtinguishFire;
    float pendingExtinguishDelta;
    Vector3 pendingExtinguishHitPoint;
    bool fireSnapshotDirty;
    float nextCommunicationSendTime;
    float nextReportNotificationTime;
    float hostStartedAt;
    float synchronizedElapsedTime;
    float nextExitRequestTime;
    bool reportCompleted;
    bool reportNotificationPending;
    bool trainingFinished;
    bool trainingPaused;
    string pauseReason = string.Empty;
    string finishReason = string.Empty;
    float pauseStartedAt;
    float accumulatedPausedTime;
    bool returningToTitle;
    bool initialized;

    public static GameMultiplayerController Instance => instance;
    public static bool IsActive => instance != null && instance.initialized;
    public bool IsHost => session != null && session.IsHost;
    public bool IsTrainingFinished => trainingFinished;
    public bool IsTrainingPaused => trainingPaused;
    public string PauseReason => pauseReason;
    public string FinishReason => finishReason;
    public bool IsReportCompleted => reportCompleted;
    public int ReplayReadyCount => replayReadyMembers.Count;
    public int ParticipantCount => session != null ? session.GetMembers().Count : 0;
    public bool IsLocalReplayReady => session != null && replayReadyMembers.Contains(session.LocalPeerId);
    public float SynchronizedElapsedTime => IsHost
        ? Mathf.Max(0f, Time.unscaledTime - hostStartedAt - accumulatedPausedTime -
            (trainingPaused ? Time.unscaledTime - pauseStartedAt : 0f))
        : Mathf.Max(0f, synchronizedElapsedTime);

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetSceneHook()
    {
        instance = null;
        SceneManager.sceneLoaded -= EnsureControllerForScene;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void RegisterSceneHook()
    {
        SceneManager.sceneLoaded -= EnsureControllerForScene;
        SceneManager.sceneLoaded += EnsureControllerForScene;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void EnsureControllerForInitialScene()
    {
        EnsureControllerForScene(SceneManager.GetActiveScene(), LoadSceneMode.Single);
    }

    static void EnsureControllerForScene(Scene scene, LoadSceneMode loadMode)
    {
        if (!scene.IsValid() || scene.name != GameSceneName ||
            !LanMultiplayerSession.HasInstance ||
            !LanMultiplayerSession.Instance.IsSessionActive)
        {
            return;
        }

        ScenarioPracticeLoader.ApplyIfNeeded(scene);

        foreach (GameObject root in scene.GetRootGameObjects())
        {
            GameMultiplayerController existing =
                root.GetComponentInChildren<GameMultiplayerController>(true);
            if (existing != null)
            {
                existing.Initialize();
                return;
            }
        }

        GameObject host = new GameObject(nameof(GameMultiplayerController));
        SceneManager.MoveGameObjectToScene(host, scene);
        host.AddComponent<GameMultiplayerController>();
    }

    void Awake()
    {
        if (gameObject.scene.name != GameSceneName)
        {
            enabled = false;
            return;
        }
        Initialize();
    }

    void Initialize()
    {
        if (initialized)
        {
            return;
        }

        session = LanMultiplayerSession.Instance;
        if (session == null || !session.IsSessionActive)
        {
            enabled = false;
            return;
        }

        ScenarioPracticeLoader.ApplyIfNeeded(gameObject.scene);

        localPlayer = ScenarioSceneCatalog.FindPlayerObject(gameObject.scene)?.transform;
        if (localPlayer == null)
        {
            Debug.LogError("GameMultiplayerController: Playerが見つかりません。", this);
            enabled = false;
            return;
        }

        instance = this;
        TrainingCommunicationState.EnsureForScene(gameObject.scene);
        CacheExits();
        CacheAuthorityEntities();
        RefreshRemotePlayers();

        session.GameCommandReceived += HandleGameCommand;
        session.GameStateReceived += HandleGameState;
        session.MemberListChanged += HandleMemberListChanged;
        session.RoleAssignmentsChanged += RefreshRemotePlayerAppearance;
        session.SessionDisconnected += HandleSessionDisconnected;
        session.ParticipantDisconnected += HandleParticipantDisconnected;
        session.ReplayLobbyRequested += HandleReplayLobbyRequested;

        if (!session.IsHost)
        {
            DisableClientWorldSimulation();
        }

        hostStartedAt = Time.unscaledTime;
        synchronizedElapsedTime = 0f;
        nextPlayerSendTime = Time.unscaledTime;
        nextWorldSendTime = Time.unscaledTime;
        nextFireSendTime = Time.unscaledTime;
        nextItemSendTime = Time.unscaledTime;
        nextSpraySendTime = Time.unscaledTime;
        nextExtinguishSendTime = Time.unscaledTime;
        nextCommunicationSendTime = Time.unscaledTime;
        initialized = true;

        if (session.IsHost)
        {
            ConfigureDedicatedServerObserver();
            if (GetComponent<DedicatedServerMonitor>() == null)
            {
                gameObject.AddComponent<DedicatedServerMonitor>();
            }
            OnlineSessionRecorder.Ensure(this);
            for (int i = 0; i < extinguishers.Count; i++)
            {
                BroadcastItemState(extinguishers[i]);
            }
            BroadcastExitState();
            BroadcastCommunicationState();
        }
    }

    void OnDestroy()
    {
        if (trainingPaused)
        {
            Time.timeScale = 1f;
        }
        if (session != null)
        {
            session.GameCommandReceived -= HandleGameCommand;
            session.GameStateReceived -= HandleGameState;
            session.MemberListChanged -= HandleMemberListChanged;
            session.RoleAssignmentsChanged -= RefreshRemotePlayerAppearance;
            session.SessionDisconnected -= HandleSessionDisconnected;
            session.ParticipantDisconnected -= HandleParticipantDisconnected;
            session.ReplayLobbyRequested -= HandleReplayLobbyRequested;
        }

        if (instance == this)
        {
            instance = null;
        }
    }

    void Update()
    {
        if (!initialized || returningToTitle)
        {
            return;
        }

        float now = Time.unscaledTime;
        if (!session.IsHost && now >= nextPlayerSendTime)
        {
            SendLocalPlayerState();
            nextPlayerSendTime = now + PlayerSendInterval;
        }

        // 放射をやめた後に貯まっている命中時間も、送信間隔が来たら送り切る。
        if (pendingExtinguishFire != null && now >= nextExtinguishSendTime)
        {
            FlushPendingExtinguisherHit();
        }

        if (reportNotificationPending && !reportCompleted &&
            now >= nextReportNotificationTime)
        {
            SendPendingReportNotification();
        }

        if (session.IsHost)
        {
            if (!trainingFinished && !trainingPaused &&
                SynchronizedElapsedTime >= TrainingSessionSettings.MaximumTrainingSeconds)
            {
                FinishFromAdministrator("MaximumTrainingTimeReached", false);
            }
            if (now >= nextWorldSendTime)
            {
                BroadcastWorldSnapshot();
                nextWorldSendTime = now + WorldSendInterval;
            }
            // 消火の命中で状態が変わったときは、定期送信を待たずに1フレームにつき1回だけ配信する。
            if (fireSnapshotDirty || now >= nextFireSendTime)
            {
                BroadcastFireSnapshot();
                fireSnapshotDirty = false;
                nextFireSendTime = now + FireSendInterval;
            }
            if (now >= nextItemSendTime)
            {
                for (int i = 0; i < extinguishers.Count; i++)
                {
                    BroadcastItemState(extinguishers[i]);
                }
                nextItemSendTime = now + ItemSendInterval;
            }
            if (now >= nextCommunicationSendTime)
            {
                BroadcastCommunicationState();
                nextCommunicationSendTime = now + CommunicationSendInterval;
            }
        }

        InterpolateRemotePlayers();
        TickRemoteSprayEffects();
        if (!session.IsHost)
        {
            InterpolateAgents();
        }
    }

    public static bool TrySubmitExtinguisherHit(
        FireExtinguishable fire,
        Vector3 hitPoint,
        float sprayDeltaTime)
    {
        if (!IsActive || fire == null)
        {
            return false;
        }

        instance.QueueExtinguisherHit(fire, hitPoint, sprayDeltaTime);
        return true;
    }

    /// <summary>
    /// 放射中は毎フレーム命中するため、命中時間を貯めて <see cref="ExtinguishSendInterval"/>
    /// ごとに1件の EXTINGUISH にまとめる。Host 側の放射時間の合計は変わらない。
    /// </summary>
    void QueueExtinguisherHit(
        FireExtinguishable fire,
        Vector3 hitPoint,
        float sprayDeltaTime)
    {
        FireEntity entity = FindFireEntity(fire);
        if (pendingExtinguishFire != null && pendingExtinguishFire.Id != entity.Id)
        {
            FlushPendingExtinguisherHit();
        }

        pendingExtinguishFire = entity;
        pendingExtinguishHitPoint = hitPoint;
        pendingExtinguishDelta += Mathf.Clamp(
            sprayDeltaTime,
            0f,
            MaximumExtinguishDeltaPerCommand);

        if (Time.unscaledTime >= nextExtinguishSendTime ||
            pendingExtinguishDelta >= MaximumExtinguishDeltaPerCommand)
        {
            FlushPendingExtinguisherHit();
        }
    }

    void FlushPendingExtinguisherHit()
    {
        FireEntity entity = pendingExtinguishFire;
        float delta = Mathf.Min(pendingExtinguishDelta, MaximumExtinguishDeltaPerCommand);
        pendingExtinguishFire = null;
        pendingExtinguishDelta = 0f;
        nextExtinguishSendTime = Time.unscaledTime + ExtinguishSendInterval;
        if (entity == null || delta <= 0f)
        {
            return;
        }

        string command = "EXTINGUISH|" + EncodeField(entity.Id) + "|" +
                         Float(delta) + "|" +
                         Vector(pendingExtinguishHitPoint);
        session.SendGameCommand(command);
    }

    /// <summary>
    /// 登録済みの炎を探す。GetStableId は階層をたどって文字列を作るので、
    /// 毎フレーム呼ばれる放射の経路では登録時に作ったIDを使い回す。
    /// </summary>
    FireEntity FindFireEntity(FireExtinguishable fire)
    {
        for (int i = 0; i < fires.Count; i++)
        {
            if (fires[i].Extinguishable == fire)
            {
                return fires[i];
            }
        }

        string id = GetStableId(fire.transform);
        if (!firesById.TryGetValue(id, out FireEntity entity))
        {
            entity = new FireEntity { Id = id, Extinguishable = fire };
        }
        return entity;
    }

    public static bool TryRequestExtinguisherPickup(
        PlayerExtinguisherController controller,
        GameObject extinguisher)
    {
        if (!IsActive || controller == null || extinguisher == null)
        {
            return false;
        }

        if (!instance.TryGetExtinguisherItemId(extinguisher, out string itemId))
        {
            return false;
        }

        instance.session.SendGameCommand("ITEM_PICKUP|" + EncodeField(itemId));
        return true;
    }

    public static bool TryRequestExtinguisherDrop(
        PlayerExtinguisherController controller,
        GameObject extinguisher,
        Vector3 dropPosition,
        Quaternion dropRotation)
    {
        if (!IsActive || controller == null || extinguisher == null)
        {
            return false;
        }

        if (!instance.TryGetExtinguisherItemId(extinguisher, out string itemId))
        {
            return false;
        }

        instance.session.SendGameCommand(
            "ITEM_DROP|" + EncodeField(itemId) + "|" +
            Vector(dropPosition) + "|" + QuaternionValue(dropRotation));
        return true;
    }

    /// <summary>
    /// 安全ピン抜き・ホース抜きの段階変更をHostへ要求する。
    /// 段階はHostが確定してからITEM_ANIMで全員へ配信されるため、
    /// 所有者の画面と他プレイヤーの画面で同じアニメーションが再生される。
    /// </summary>
    public static bool TryRequestExtinguisherPreparation(
        PlayerExtinguisherController controller,
        GameObject extinguisher,
        ExtinguisherAnimationController.OperationPhase requestedPhase)
    {
        if (!IsActive || controller == null || extinguisher == null)
        {
            return false;
        }

        if (!instance.TryGetExtinguisherItemId(extinguisher, out string itemId))
        {
            return false;
        }

        instance.session.SendGameCommand(
            "ITEM_ANIM|" + EncodeField(itemId) + "|" +
            ((int)requestedPhase).ToString(Invariant));
        return true;
    }

    /// <summary>
    /// 放射の噴射演出を他プレイヤーへ配信する。毎フレーム呼ばれるので送信は間引く。
    /// 所有者自身の画面は配信を待たずに描画済みなので、戻り値は演出の可否には使わない。
    /// </summary>
    public static bool TrySubmitExtinguisherSpray(
        PlayerExtinguisherController controller,
        GameObject extinguisher,
        Vector3 endPoint)
    {
        if (!IsActive || controller == null || extinguisher == null ||
            !IsFinite(endPoint))
        {
            return false;
        }

        float now = Time.unscaledTime;
        if (now < instance.nextSpraySendTime)
        {
            return true;
        }

        if (!instance.TryGetExtinguisherItemId(extinguisher, out string itemId))
        {
            return false;
        }

        instance.nextSpraySendTime = now + SpraySendInterval;
        instance.session.SendGameCommand(
            "SPRAY|" + EncodeField(itemId) + "|" + Vector(endPoint));
        return true;
    }

    public static bool TrySubmitCustomerCommand(Vector3 direction, bool toggleLead)
    {
        if (!IsActive)
        {
            return false;
        }

        direction.y = 0f;
        if (direction.sqrMagnitude <= 0.001f)
        {
            return true;
        }
        direction.Normalize();
        instance.session.SendGameCommand(
            "CUSTOMER|" + (toggleLead ? "LEAD" : "MOVE") + "|" + Vector(direction));
        return true;
    }

    public static bool TryNotifyEmergencyCallCompleted()
    {
        if (!IsActive)
        {
            return false;
        }

        if (instance.reportCompleted)
        {
            return true;
        }

        instance.reportNotificationPending = true;
        return instance.SendPendingReportNotification();
    }

    bool SendPendingReportNotification()
    {
        bool submitted = session.SendGameCommand("REPORT");
        nextReportNotificationTime = Time.unscaledTime + ReportNotificationRetryInterval;
        if (reportCompleted)
        {
            reportNotificationPending = false;
        }
        return submitted;
    }

    public static bool TryNotifyReporterSituationShared()
    {
        if (!IsActive)
        {
            return false;
        }
        instance.session.SendGameCommand("SITUATION_SHARE");
        return true;
    }

    public static bool TryNotifyFireOutcomeReported()
    {
        if (!IsActive)
        {
            return false;
        }
        instance.session.SendGameCommand("FIRE_OUTCOME_REPORT");
        return true;
    }

    /// <summary>
    /// 自分が出口へ到達したとHostが確定したかどうか。観戦モードへの移行判定に使う。
    /// </summary>
    public static bool IsLocalMemberExited =>
        IsActive && instance.exitedMembers.Contains(instance.session.LocalPeerId);

    public static bool TryNotifyLocalExit()
    {
        if (!IsActive)
        {
            return false;
        }

        string localId = instance.session.LocalPeerId;
        if (instance.exitedMembers.Contains(localId))
        {
            return true;
        }

        if (Time.unscaledTime >= instance.nextExitRequestTime)
        {
            instance.session.SendGameCommand("EXIT");
            instance.nextExitRequestTime = Time.unscaledTime + 0.5f;
        }
        return instance.exitedMembers.Contains(localId);
    }

    public static bool TryRequestReturnToTitle()
    {
        if (!IsActive)
        {
            return false;
        }
        instance.session.SendGameCommand("RETURN_TITLE");
        return true;
    }

    public static bool TryRequestReplay()
    {
        if (!IsActive || !instance.trainingFinished || instance.session.IsHost)
        {
            return false;
        }
        if (instance.replayReadyMembers.Contains(instance.session.LocalPeerId))
        {
            return true;
        }
        return instance.session.SendGameCommand("REPLAY_READY");
    }

    void HandleGameCommand(string senderId, string command)
    {
        if (!session.IsHost || string.IsNullOrEmpty(senderId) || string.IsNullOrEmpty(command))
        {
            return;
        }
        string[] fields = command.Split('|');
        if (fields.Length == 0)
        {
            return;
        }
        if (trainingPaused || (trainingFinished && fields[0] != "RETURN_TITLE" &&
                               fields[0] != "REPLAY_READY"))
        {
            return;
        }
        if (fields[0] != "PLAYER")
        {
            OnlineSessionRecorder.RecordRequest(
                senderId,
                session.CurrentCommandId,
                fields[0],
                command);
        }

        switch (fields[0])
        {
            case "PLAYER":
                HandlePlayerCommand(senderId, fields);
                break;
            case "EXTINGUISH":
                HandleExtinguishCommand(senderId, fields);
                break;
            case "ITEM_PICKUP":
                HandleItemPickupCommand(senderId, fields);
                break;
            case "ITEM_DROP":
                HandleItemDropCommand(senderId, fields);
                break;
            case "ITEM_ANIM":
                HandleItemPreparationCommand(senderId, fields);
                break;
            case "SPRAY":
                HandleSprayCommand(senderId, fields);
                break;
            case "CUSTOMER":
                HandleCustomerCommand(senderId, fields);
                break;
            case "REPORT":
                HandleReportCommand(senderId);
                break;
            case "SITUATION_SHARE":
                HandleSituationShareCommand(senderId);
                break;
            case "FIRE_OUTCOME_REPORT":
                HandleFireOutcomeReportCommand(senderId);
                break;
            case "EXIT":
                HandleExitCommand(senderId);
                break;
            case "RETURN_TITLE":
                if (trainingFinished)
                {
                    IssueReturnToTitle();
                }
                break;
            case "REPLAY_READY":
                if (trainingFinished && replayReadyMembers.Add(senderId))
                {
                    BroadcastReplayState();
                    if (replayReadyMembers.Count >= session.GetMembers().Count)
                    {
                        session.BeginReplayLobby();
                    }
                }
                break;
        }
    }

    void HandleGameState(string sourceId, string state)
    {
        if (session.IsHost || string.IsNullOrEmpty(state))
        {
            return;
        }

        string[] fields = state.Split('|');
        if (fields.Length == 0)
        {
            return;
        }

        switch (fields[0])
        {
            case "PLAYER":
                ApplyRemotePlayerState(sourceId, fields);
                break;
            case "WORLD":
                ApplyWorldSnapshot(fields);
                break;
            case "FIRE":
                ApplyFireSnapshot(fields);
                break;
            case "ITEM":
                ApplyItemState(fields);
                break;
            case "ITEM_ANIM":
                ApplyItemPreparationState(fields);
                break;
            case "SPRAY":
                ApplySprayState(fields);
                break;
            case "REPORT_STATE":
                reportCompleted = fields.Length == 2 && fields[1] == "1";
                if (reportCompleted)
                {
                    reportNotificationPending = false;
                }
                break;
            case "COMMUNICATION_STATE":
                ApplyCommunicationState(fields);
                break;
            case "EXIT_STATE":
                ApplyExitState(fields);
                break;
            case "RETURN_TITLE":
                LoadTitleScene();
                break;
            case "SESSION":
                ApplySessionState(fields);
                break;
            case "REPLAY_STATE":
                ApplyReplayState(fields);
                break;
        }
    }

    void HandlePlayerCommand(string senderId, string[] fields)
    {
        if (fields.Length != 8 || !TryParseVector(fields, 1, out Vector3 position) ||
            !TryParseQuaternion(fields, 4, out Quaternion rotation) ||
            !IsFinite(position) || !IsFinite(rotation))
        {
            return;
        }

        Transform senderTransform = GetMemberTransform(senderId);
        if (senderTransform == null)
        {
            return;
        }

        // A remote clone is initially created at this peer's own spawn point. In a
        // role-based scenario that point can legitimately be far away from the
        // sender's spawn point, so the first authoritative state must establish the
        // validation origin. Apply the step limit only after that initial state.
        if (senderId != session.LocalPeerId &&
            remotePlayers.TryGetValue(senderId, out RemotePlayer remote) &&
            remote.HasState &&
            (position - remote.TargetPosition).sqrMagnitude >
            MaximumPlayerStep * MaximumPlayerStep)
        {
            return;
        }

        if (senderId != session.LocalPeerId)
        {
            ApplyRemotePlayerState(senderId, fields);
        }
        session.BroadcastGameState(senderId, string.Join("|", fields));
    }

    void HandleExtinguishCommand(string senderId, string[] fields)
    {
        if (fields.Length != 6)
        {
            LogRejectedExtinguish(senderId, "field-count=" + fields.Length);
            return;
        }
        if (session.GetRole(senderId) != TitleSceneController.TrainingRole.Fireman)
        {
            LogRejectedExtinguish(senderId, "role=" + session.GetRole(senderId));
            return;
        }
        if (!TryFloat(fields[2], out float sprayDelta) ||
            !TryParseVector(fields, 3, out Vector3 hitPoint))
        {
            LogRejectedExtinguish(senderId, "invalid-numeric-payload");
            return;
        }

        string fireId = DecodeField(fields[1]);
        if (!firesById.TryGetValue(fireId, out FireEntity fire) ||
            fire.Extinguishable == null)
        {
            LogRejectedExtinguish(senderId, "unknown-fire=" + fireId);
            return;
        }
        if (!fire.Extinguishable.CanBeExtinguished)
        {
            LogRejectedExtinguish(
                senderId,
                "fire-unavailable extinguished=" + fire.Extinguishable.IsExtinguished +
                " reasons=" + fire.Extinguishable.UnextinguishableReasons);
            return;
        }

        Transform senderTransform = GetMemberTransform(senderId);
        if (senderTransform == null)
        {
            LogRejectedExtinguish(senderId, "missing-player-transform");
            return;
        }
        if (!MemberOwnsExtinguisher(senderId))
        {
            LogRejectedExtinguish(senderId, "no-extinguisher-ownership");
            return;
        }

        float playerDistance = Vector3.Distance(
            GetAuthoritativeMemberPosition(senderId),
            fire.Extinguishable.transform.position);
        if (playerDistance > 12f)
        {
            LogRejectedExtinguish(senderId, "player-distance=" + Float(playerDistance));
            return;
        }

        float hitDistance = Vector3.Distance(
            hitPoint,
            fire.Extinguishable.transform.position);
        if (hitDistance > 4f)
        {
            LogRejectedExtinguish(
                senderId,
                "hit-distance=" + Float(hitDistance) +
                " fire=" + fireId +
                " hit=" + Vector(hitPoint) +
                " host-fire=" + Vector(fire.Extinguishable.transform.position));
            return;
        }

        fire.Extinguishable.ReceiveExtinguisherSpray(
            Mathf.Clamp(sprayDelta, 0f, MaximumExtinguishDeltaPerCommand));
        OnlineSessionRecorder.RecordAccepted(
            senderId, session.CurrentCommandId, "EXTINGUISH", fireId, Vector(hitPoint));
        // 複数人の命中を1回の配信にまとめる（Update で送る）。
        fireSnapshotDirty = true;
    }

    static void LogRejectedExtinguish(string senderId, string reason)
    {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        Debug.LogWarning(
            "GameMultiplayerController: rejected EXTINGUISH from " + senderId +
            " (" + reason + ").");
#endif
    }

    void HandleItemPickupCommand(string senderId, string[] fields)
    {
        if (fields.Length != 2 ||
            session.GetRole(senderId) != TitleSceneController.TrainingRole.Fireman)
        {
            return;
        }

        string itemId = DecodeField(fields[1]);
        if (!extinguishersById.TryGetValue(itemId, out ExtinguisherEntity item) ||
            item.Object == null || !string.IsNullOrEmpty(item.OwnerId) ||
            MemberOwnsExtinguisher(senderId))
        {
            return;
        }

        Transform memberTransform = GetMemberTransform(senderId);
        if (memberTransform == null ||
            Vector3.Distance(GetAuthoritativeMemberPosition(senderId), item.Transform.position) > 4f)
        {
            return;
        }

        ApplyItemOwnership(item, senderId, item.Transform.position, item.Transform.rotation);
        OnlineSessionRecorder.RecordAccepted(
            senderId, session.CurrentCommandId, "ITEM_PICKUP", itemId);
        BroadcastItemState(item);
    }

    void HandleItemDropCommand(string senderId, string[] fields)
    {
        if (fields.Length != 9 ||
            !TryParseVector(fields, 2, out Vector3 requestedPosition) ||
            !TryParseQuaternion(fields, 5, out Quaternion requestedRotation))
        {
            return;
        }

        string itemId = DecodeField(fields[1]);
        if (!extinguishersById.TryGetValue(itemId, out ExtinguisherEntity item) ||
            item.OwnerId != senderId)
        {
            return;
        }

        Transform memberTransform = GetMemberTransform(senderId);
        if (memberTransform == null ||
            Vector3.Distance(GetAuthoritativeMemberPosition(senderId), requestedPosition) > 4f)
        {
            requestedPosition = memberTransform != null
                ? memberTransform.position + memberTransform.forward
                : item.Transform.position;
            requestedRotation = memberTransform != null
                ? Quaternion.LookRotation(memberTransform.forward, Vector3.up)
                : item.Transform.rotation;
        }

        ApplyItemOwnership(item, string.Empty, requestedPosition, requestedRotation);
        OnlineSessionRecorder.RecordAccepted(
            senderId, session.CurrentCommandId, "ITEM_DROP", itemId, Vector(requestedPosition));
        BroadcastItemState(item);
    }

    void HandleItemPreparationCommand(string senderId, string[] fields)
    {
        if (fields.Length != 3 ||
            session.GetRole(senderId) != TitleSceneController.TrainingRole.Fireman ||
            !TryParsePreparationPhase(
                fields[2],
                out ExtinguisherAnimationController.OperationPhase requestedPhase))
        {
            return;
        }

        string itemId = DecodeField(fields[1]);
        if (!extinguishersById.TryGetValue(itemId, out ExtinguisherEntity item) ||
            item.Animation == null || item.OwnerId != senderId)
        {
            return;
        }

        // BeginPhase は段階の前後関係を検証するので、飛ばし読みの要求はここで弾かれる。
        if (!item.Animation.BeginPhase(requestedPhase))
        {
            return;
        }

        OnlineSessionRecorder.RecordAccepted(
            senderId, session.CurrentCommandId, "ITEM_ANIM", itemId, requestedPhase.ToString());
        BroadcastItemPreparationState(item);
    }

    void HandleSprayCommand(string senderId, string[] fields)
    {
        if (fields.Length != 5 ||
            session.GetRole(senderId) != TitleSceneController.TrainingRole.Fireman ||
            !TryParseVector(fields, 2, out Vector3 endPoint) ||
            !IsFinite(endPoint))
        {
            return;
        }

        string itemId = DecodeField(fields[1]);
        if (!extinguishersById.TryGetValue(itemId, out ExtinguisherEntity item) ||
            item.OwnerId != senderId ||
            item.Animation == null || !item.Animation.IsReadyToDischarge)
        {
            return;
        }

        // ApplySprayState は所有者自身の端末では何もしないので、
        // Host が自分で放射している場合に二重再生にはならない。
        ApplySprayState(fields);
        OnlineSessionRecorder.RecordAccepted(
            senderId, session.CurrentCommandId, "SPRAY", itemId, Vector(endPoint));
        session.BroadcastGameState(senderId, string.Join("|", fields));
    }

    void HandleCustomerCommand(string senderId, string[] fields)
    {
        // 客への指示は避難誘導係だけの操作ではない。通報係の火災案内もこの経路を通るため、
        // 役割が割り当てられている参加者からの指示はすべて受け付ける（単独訓練と同じ挙動）。
        // 誰がどこへ指示できるかは MoveNearbyCustomers 側の距離判定で制限している。
        if (fields.Length != 5 ||
            session.GetRole(senderId) == TitleSceneController.TrainingRole.None ||
            !TryParseVector(fields, 2, out Vector3 direction))
        {
            return;
        }

        Transform leader = GetMemberTransform(senderId);
        if (leader == null)
        {
            return;
        }

        if (fields[1] == "MOVE")
        {
            MoveNearbyCustomers(leader.position, direction);
        }
        else if (fields[1] == "LEAD")
        {
            ToggleNearbyCustomerLead(senderId, leader);
        }
        OnlineSessionRecorder.RecordAccepted(
            senderId, session.CurrentCommandId, "CUSTOMER", fields[1], Vector(direction));
    }

    void HandleReportCommand(string senderId)
    {
        if (session.GetRole(senderId) != TitleSceneController.TrainingRole.Report ||
            !TrainingCommunicationState.IsReporterSituationShared)
        {
            return;
        }

        reportCompleted = true;
        if (senderId == session.LocalPeerId)
        {
            reportNotificationPending = false;
        }
        OnlineSessionRecorder.RecordAccepted(
            senderId, session.CurrentCommandId, "REPORT", string.Empty);
        session.BroadcastGameState(session.LocalPeerId, "REPORT_STATE|1");
    }

    void HandleSituationShareCommand(string senderId)
    {
        if (session.GetRole(senderId) != TitleSceneController.TrainingRole.Report ||
            reportCompleted ||
            TrainingCommunicationState.IsReporterSituationShared)
        {
            return;
        }

        TrainingCommunicationState.CaptureSituation(
            gameObject.scene,
            out string fireLocation,
            out string unavailableExits);
        TrainingCommunicationState.ApplyReporterSituation(fireLocation, unavailableExits);
        OnlineSessionRecorder.RecordAccepted(
            senderId, session.CurrentCommandId, "SITUATION_SHARE", string.Empty, fireLocation);
        BroadcastCommunicationState();
    }

    void HandleFireOutcomeReportCommand(string senderId)
    {
        if (session.GetRole(senderId) != TitleSceneController.TrainingRole.Fireman ||
            TrainingCommunicationState.IsFireOutcomeReported ||
            !TrainingCommunicationState.TryGetCurrentFireOutcome(
                gameObject.scene,
                out bool succeeded))
        {
            return;
        }

        TrainingCommunicationState.CaptureSituation(
            gameObject.scene,
            out string fireLocation,
            out string unavailableExits);
        TrainingCommunicationState.ApplyFireOutcome(
            succeeded,
            fireLocation,
            unavailableExits);
        OnlineSessionRecorder.RecordAccepted(
            senderId, session.CurrentCommandId, "FIRE_OUTCOME_REPORT", string.Empty,
            succeeded ? "success" : "failed");
        BroadcastCommunicationState();
    }

    void BroadcastCommunicationState()
    {
        if (session == null || !session.IsHost)
        {
            return;
        }

        session.BroadcastGameState(
            session.LocalPeerId,
            "COMMUNICATION_STATE|" +
            (TrainingCommunicationState.IsReporterSituationShared ? "1" : "0") + "|" +
            (TrainingCommunicationState.IsFireOutcomeReported ? "1" : "0") + "|" +
            (TrainingCommunicationState.WasExtinguishingSuccessful ? "1" : "0") + "|" +
            EncodeField(TrainingCommunicationState.ReporterFireLocation) + "|" +
            EncodeField(TrainingCommunicationState.ReporterUnavailableExits) + "|" +
            EncodeField(TrainingCommunicationState.OutcomeFireLocation) + "|" +
            EncodeField(TrainingCommunicationState.OutcomeUnavailableExits));
    }

    static void ApplyCommunicationState(string[] fields)
    {
        if (fields.Length != 8)
        {
            return;
        }
        if (fields[1] == "1")
        {
            TrainingCommunicationState.ApplyReporterSituation(
                DecodeField(fields[4]),
                DecodeField(fields[5]));
        }
        if (fields[2] == "1")
        {
            TrainingCommunicationState.ApplyFireOutcome(
                fields[3] == "1",
                DecodeField(fields[6]),
                DecodeField(fields[7]));
        }
    }

    void HandleExitCommand(string senderId)
    {
        Transform memberTransform = GetMemberTransform(senderId);
        if (memberTransform == null || !IsNearExit(GetAuthoritativeMemberPosition(senderId)))
        {
            return;
        }

        exitedMembers.Add(senderId);
        OnlineSessionRecorder.RecordAccepted(
            senderId, session.CurrentCommandId, "EXIT", string.Empty);
        EvaluateTrainingFinished();
        BroadcastExitState();
    }

    void SendLocalPlayerState()
    {
        if (localPlayer == null || !session.IsSessionActive)
        {
            return;
        }

        Quaternion rotation = localPlayer.rotation;
        session.SendGameCommand(
            "PLAYER|" + Vector(localPlayer.position) + "|" + QuaternionValue(rotation));
    }

    void ApplyRemotePlayerState(string memberId, string[] fields)
    {
        if (memberId == session.LocalPeerId || fields.Length != 8 ||
            !TryParseVector(fields, 1, out Vector3 position) ||
            !TryParseQuaternion(fields, 4, out Quaternion rotation))
        {
            return;
        }

        if (!remotePlayers.TryGetValue(memberId, out RemotePlayer remote))
        {
            CreateRemotePlayer(memberId);
            if (!remotePlayers.TryGetValue(memberId, out remote))
            {
                return;
            }
        }

        remote.TargetPosition = position;
        remote.TargetRotation = rotation;
        if (!remote.HasState)
        {
            remote.Transform.SetPositionAndRotation(position, rotation);
            remote.HasState = true;
        }
    }

    void BroadcastWorldSnapshot()
    {
        var builder = new StringBuilder("WORLD|");
        builder.Append(Float(SynchronizedElapsedTime)).Append('|')
            .Append(reportCompleted ? '1' : '0').Append('|')
            .Append(trainingFinished ? '1' : '0');
        for (int i = 0; i < agents.Count; i++)
        {
            AgentEntity entity = agents[i];
            bool active = entity.Object != null && entity.Object.activeInHierarchy;
            builder.Append('|').Append(EncodeField(entity.Id)).Append(',');
            if (entity.Transform != null)
            {
                builder.Append(Float(entity.Transform.position.x)).Append(',')
                    .Append(Float(entity.Transform.position.y)).Append(',')
                    .Append(Float(entity.Transform.position.z)).Append(',')
                    .Append(Float(entity.Transform.eulerAngles.y)).Append(',');
            }
            else
            {
                builder.Append("0,0,0,0,");
            }
            builder.Append(active ? '1' : '0');
        }
        session.BroadcastGameState(session.LocalPeerId, builder.ToString());
    }

    void ApplyWorldSnapshot(string[] fields)
    {
        if (fields.Length < 4 || !TryFloat(fields[1], out synchronizedElapsedTime))
        {
            return;
        }

        reportCompleted = fields[2] == "1";
        if (reportCompleted)
        {
            reportNotificationPending = false;
        }
        trainingFinished |= fields[3] == "1";

        for (int i = 4; i < fields.Length; i++)
        {
            string[] values = fields[i].Split(',');
            if (values.Length != 6)
            {
                continue;
            }

            string id = DecodeField(values[0]);
            if (!agentsById.TryGetValue(id, out AgentEntity entity) || entity.Object == null ||
                !TryFloat(values[1], out float x) || !TryFloat(values[2], out float y) ||
                !TryFloat(values[3], out float z) || !TryFloat(values[4], out float yaw))
            {
                continue;
            }

            bool active = values[5] == "1";
            if (entity.Object.activeSelf != active)
            {
                entity.Object.SetActive(active);
            }
            if (!active)
            {
                entity.HasState = false;
                continue;
            }

            entity.TargetPosition = new Vector3(x, y, z);
            entity.TargetRotation = Quaternion.Euler(0f, yaw, 0f);
            if (!entity.HasState)
            {
                entity.Transform.SetPositionAndRotation(
                    entity.TargetPosition,
                    entity.TargetRotation);
                entity.HasState = true;
            }
        }
    }

    void BroadcastFireSnapshot()
    {
        var builder = new StringBuilder("FIRE");
        for (int i = 0; i < fires.Count; i++)
        {
            FireEntity entity = fires[i];
            FireExtinguishable fire = entity.Extinguishable;
            if (fire == null)
            {
                continue;
            }

            FireSpreadController spread = entity.Spread;
            builder.Append('|').Append(EncodeField(entity.Id)).Append(',')
                .Append(Float(fire.SprayedTime)).Append(',')
                .Append(fire.IsExtinguished ? '1' : '0').Append(',')
                .Append((int)fire.UnextinguishableReasons).Append(',')
                .Append(Float(spread != null ? spread.CurrentRadius : 0f)).Append(',')
                .Append(Float(spread != null ? spread.CurrentHeight : 0f)).Append(',')
                .Append(spread != null && spread.HasReachedCeiling ? '1' : '0').Append(',')
                .Append(Float(spread != null ? spread.DetectedCeilingHeight : float.PositiveInfinity));
        }
        session.BroadcastGameState(session.LocalPeerId, builder.ToString());
    }

    void ApplyFireSnapshot(string[] fields)
    {
        for (int i = 1; i < fields.Length; i++)
        {
            string[] values = fields[i].Split(',');
            if (values.Length != 8)
            {
                continue;
            }

            string id = DecodeField(values[0]);
            if (!firesById.TryGetValue(id, out FireEntity entity) ||
                entity.Extinguishable == null ||
                !TryFloat(values[1], out float sprayedTime) ||
                !int.TryParse(values[3], out int reasonValue) ||
                !TryFloat(values[4], out float radius) ||
                !TryFloat(values[5], out float height) ||
                !TryFloat(values[7], out float ceilingHeight))
            {
                continue;
            }

            entity.Extinguishable.ApplyNetworkState(
                sprayedTime,
                values[2] == "1",
                (FireUnextinguishableReason)reasonValue);
            entity.Spread?.ApplyNetworkState(
                radius,
                height,
                values[6] == "1",
                ceilingHeight);
        }
    }

    void BroadcastItemState(ExtinguisherEntity item)
    {
        if (item == null || item.Transform == null)
        {
            return;
        }

        // 途中参加や取りこぼしからも復帰できるよう、操作段階も定期スナップショットに載せる。
        int phaseValue = item.Animation != null
            ? (int)item.Animation.Phase
            : (int)ExtinguisherAnimationController.OperationPhase.Stowed;

        session.BroadcastGameState(
            session.LocalPeerId,
            "ITEM|" + EncodeField(item.Id) + "|" + EncodeField(item.OwnerId) + "|" +
            Vector(item.Transform.position) + "|" + QuaternionValue(item.Transform.rotation) +
            "|" + phaseValue.ToString(Invariant));
    }

    void BroadcastItemPreparationState(ExtinguisherEntity item)
    {
        if (item == null || item.Animation == null)
        {
            return;
        }

        session.BroadcastGameState(
            session.LocalPeerId,
            "ITEM_ANIM|" + EncodeField(item.Id) + "|" +
            ((int)item.Animation.Phase).ToString(Invariant));
    }

    void ApplyItemPreparationState(string[] fields)
    {
        if (fields.Length != 3 ||
            !TryParsePreparationPhase(
                fields[2],
                out ExtinguisherAnimationController.OperationPhase phase))
        {
            return;
        }

        string itemId = DecodeField(fields[1]);
        if (extinguishersById.TryGetValue(itemId, out ExtinguisherEntity item) &&
            item.Animation != null)
        {
            item.Animation.ApplyNetworkPhase(phase);
        }
    }

    void ApplySprayState(string[] fields)
    {
        if (fields.Length != 5 || !TryParseVector(fields, 2, out Vector3 endPoint))
        {
            return;
        }

        string itemId = DecodeField(fields[1]);
        if (!extinguishersById.TryGetValue(itemId, out ExtinguisherEntity item) ||
            string.IsNullOrEmpty(item.OwnerId) ||
            item.OwnerId == session.LocalPeerId)
        {
            // 自分が持っている消火器の噴射は、既にローカルで描画済み。
            return;
        }

        GetExtinguisherController(item.OwnerId)?.ApplyNetworkSpray(endPoint);
    }

    /// <summary>
    /// 他プレイヤーの PlayerExtinguisherController は無効化されていて Update が
    /// 回らないため、噴射演出の消灯をここから進める。
    /// </summary>
    void TickRemoteSprayEffects()
    {
        for (int i = 0; i < extinguishers.Count; i++)
        {
            string ownerId = extinguishers[i].OwnerId;
            if (string.IsNullOrEmpty(ownerId) || ownerId == session.LocalPeerId)
            {
                continue;
            }

            GetExtinguisherController(ownerId)?.TickNetworkSpray();
        }
    }

    static bool TryParsePreparationPhase(
        string value,
        out ExtinguisherAnimationController.OperationPhase phase)
    {
        phase = ExtinguisherAnimationController.OperationPhase.Stowed;
        if (!int.TryParse(value, NumberStyles.Integer, Invariant, out int phaseValue) ||
            !Enum.IsDefined(
                typeof(ExtinguisherAnimationController.OperationPhase),
                phaseValue))
        {
            return false;
        }

        phase = (ExtinguisherAnimationController.OperationPhase)phaseValue;
        return true;
    }

    void ApplyItemState(string[] fields)
    {
        if (fields.Length != 11 ||
            !TryParseVector(fields, 3, out Vector3 position) ||
            !TryParseQuaternion(fields, 6, out Quaternion rotation) ||
            !TryParsePreparationPhase(
                fields[10],
                out ExtinguisherAnimationController.OperationPhase phase))
        {
            return;
        }

        string itemId = DecodeField(fields[1]);
        string ownerId = DecodeField(fields[2]);
        if (!extinguishersById.TryGetValue(itemId, out ExtinguisherEntity item))
        {
            return;
        }

        // 所有権の適用は消火器を収納状態へ戻すことがあるので、段階の反映はその後に行う。
        ApplyItemOwnership(item, ownerId, position, rotation);
        item.Animation?.ApplyNetworkPhase(phase);
    }

    void ApplyItemOwnership(
        ExtinguisherEntity item,
        string newOwnerId,
        Vector3 freePosition,
        Quaternion freeRotation)
    {
        if (item == null || item.Object == null)
        {
            return;
        }

        if (!string.IsNullOrEmpty(item.OwnerId) && item.OwnerId != newOwnerId)
        {
            PlayerExtinguisherController previousController =
                GetExtinguisherController(item.OwnerId);
            if (previousController != null && previousController.HeldExtinguisher == item.Object)
            {
                previousController.ApplyNetworkDrop(freePosition, freeRotation);
            }
        }

        if (string.IsNullOrEmpty(newOwnerId))
        {
            PlayerExtinguisherController previousController =
                GetExtinguisherController(item.OwnerId);
            if (previousController != null && previousController.HeldExtinguisher == item.Object)
            {
                previousController.ApplyNetworkDrop(freePosition, freeRotation);
            }
            else
            {
                item.Transform.SetParent(item.OriginalParent);
                item.Transform.SetPositionAndRotation(freePosition, freeRotation);
                Rigidbody body = item.Object.GetComponent<Rigidbody>();
                if (body != null)
                {
                    body.isKinematic = false;
                    body.useGravity = true;
                }
                foreach (Collider collider in item.Object.GetComponentsInChildren<Collider>(true))
                {
                    collider.enabled = true;
                }
            }
            // 所有者のいた端末以外でも、床に置かれた消火器は収納ポーズへ戻す。
            item.Animation?.ResetToStowed();
            item.OwnerId = string.Empty;
            return;
        }

        PlayerExtinguisherController ownerController = GetExtinguisherController(newOwnerId);
        if (ownerController == null)
        {
            return;
        }

        ownerController.ApplyNetworkPickup(item.Object);
        item.OwnerId = newOwnerId;
    }

    bool MemberOwnsExtinguisher(string memberId)
    {
        for (int i = 0; i < extinguishers.Count; i++)
        {
            if (extinguishers[i].OwnerId == memberId)
            {
                return true;
            }
        }
        return false;
    }

    bool TryGetExtinguisherItemId(GameObject extinguisher, out string itemId)
    {
        itemId = null;
        if (extinguisher == null)
        {
            return false;
        }

        if (extinguisherIdsByObject.TryGetValue(extinguisher, out itemId))
        {
            return true;
        }

        GameObject resolved =
            PlayerExtinguisherController.ResolveExtinguisherRoot(extinguisher.transform);
        if (resolved != null && extinguisherIdsByObject.TryGetValue(resolved, out itemId))
        {
            return true;
        }

        Transform requested = extinguisher.transform;
        for (int i = 0; i < extinguishers.Count; i++)
        {
            Transform registered = extinguishers[i].Transform;
            if (registered == null)
            {
                continue;
            }

            if (requested == registered ||
                requested.IsChildOf(registered) ||
                registered.IsChildOf(requested))
            {
                itemId = extinguishers[i].Id;
                return true;
            }
        }

        return false;
    }

    PlayerExtinguisherController GetExtinguisherController(string memberId)
    {
        Transform memberTransform = GetMemberTransform(memberId);
        return memberTransform != null
            ? memberTransform.GetComponent<PlayerExtinguisherController>()
            : null;
    }

    void MoveNearbyCustomers(Vector3 origin, Vector3 direction)
    {
        direction.y = 0f;
        if (direction.sqrMagnitude <= 0.001f)
        {
            return;
        }
        direction.Normalize();

        for (int i = 0; i < agents.Count; i++)
        {
            CustomerAgentMove customer = agents[i].AuthorityBehaviour as CustomerAgentMove;
            if (customer != null && customer.isActiveAndEnabled &&
                Vector3.Distance(origin, customer.transform.position) <= 5f)
            {
                customer.MoveInDirection(direction);
            }
        }
    }

    void ToggleNearbyCustomerLead(string memberId, Transform leader)
    {
        bool stopLeading = leadingMembers.Contains(memberId);
        int followSlot = 0;
        for (int i = 0; i < agents.Count; i++)
        {
            CustomerAgentMove customer = agents[i].AuthorityBehaviour as CustomerAgentMove;
            if (customer == null)
            {
                continue;
            }

            if (stopLeading)
            {
                if (customer.IsFollowing(leader))
                {
                    customer.StopFollowing();
                }
            }
            else if (customer.isActiveAndEnabled &&
                     Vector3.Distance(leader.position, customer.transform.position) <= 5f &&
                     customer.FollowTarget(leader, followSlot))
            {
                followSlot++;
            }
        }

        if (stopLeading)
        {
            leadingMembers.Remove(memberId);
        }
        else if (followSlot > 0)
        {
            leadingMembers.Add(memberId);
        }
    }

    void BroadcastExitState()
    {
        var builder = new StringBuilder("EXIT_STATE|");
        builder.Append(trainingFinished ? '1' : '0');
        foreach (string id in exitedMembers)
        {
            builder.Append('|').Append(EncodeField(id));
        }
        session.BroadcastGameState(session.LocalPeerId, builder.ToString());
    }

    void BroadcastReplayState()
    {
        var builder = new StringBuilder("REPLAY_STATE");
        foreach (string id in replayReadyMembers)
        {
            builder.Append('|').Append(EncodeField(id));
        }
        session.BroadcastGameState(session.LocalPeerId, builder.ToString());
    }

    void ApplyReplayState(string[] fields)
    {
        replayReadyMembers.Clear();
        for (int i = 1; i < fields.Length; i++)
        {
            string id = DecodeField(fields[i]);
            if (!string.IsNullOrEmpty(id))
            {
                replayReadyMembers.Add(id);
            }
        }
    }

    void ApplyExitState(string[] fields)
    {
        if (fields.Length < 2)
        {
            return;
        }

        trainingFinished = fields[1] == "1";
        exitedMembers.Clear();
        for (int i = 2; i < fields.Length; i++)
        {
            string id = DecodeField(fields[i]);
            if (!string.IsNullOrEmpty(id))
            {
                exitedMembers.Add(id);
            }
        }
    }

    void EvaluateTrainingFinished()
    {
        List<LanMultiplayerSession.SessionMember> currentMembers = session.GetMembers();
        if (currentMembers.Count == 0)
        {
            return;
        }

        for (int i = 0; i < currentMembers.Count; i++)
        {
            if (!exitedMembers.Contains(currentMembers[i].Id))
            {
                return;
            }
        }
        trainingFinished = true;
        finishReason = "AllParticipantsEvacuated";
        BroadcastSessionState("FINISHED");
        OnlineSessionRecorder.RecordSystem("FINISH", finishReason);
        OnlineSessionRecorder.Finish(finishReason, false);
    }

    void CacheAuthorityEntities()
    {
        CustomerAgentMove[] customers = FindObjectsByType<CustomerAgentMove>(
            FindObjectsInactive.Include);
        for (int i = 0; i < customers.Length; i++)
        {
            AddAgent(customers[i]);
        }

        EmployeeAgentMove[] employees = FindObjectsByType<EmployeeAgentMove>(
            FindObjectsInactive.Include);
        for (int i = 0; i < employees.Length; i++)
        {
            AddAgent(employees[i]);
        }
        agents.Sort((left, right) => string.CompareOrdinal(left.Id, right.Id));

        FireExtinguishable[] sceneFires = FindObjectsByType<FireExtinguishable>(
            FindObjectsInactive.Include);
        for (int i = 0; i < sceneFires.Length; i++)
        {
            FireExtinguishable fire = sceneFires[i];
            if (fire.gameObject.scene != gameObject.scene)
            {
                continue;
            }
            string id = GetStableId(fire.transform);
            var entity = new FireEntity
            {
                Id = id,
                Extinguishable = fire,
                Spread = fire.GetComponent<FireSpreadController>()
            };
            fires.Add(entity);
            firesById[id] = entity;
        }
        fires.Sort((left, right) => string.CompareOrdinal(left.Id, right.Id));

        var cachedExtinguisherObjects = new HashSet<GameObject>();
        Transform[] sceneTransforms = FindObjectsByType<Transform>(
            FindObjectsInactive.Exclude);
        for (int i = 0; i < sceneTransforms.Length; i++)
        {
            Transform candidate = sceneTransforms[i];
            if (candidate.gameObject.scene != gameObject.scene)
            {
                continue;
            }

            GameObject extinguisherObject =
                PlayerExtinguisherController.ResolveExtinguisherRoot(candidate);
            if (extinguisherObject == null ||
                extinguisherObject.scene != gameObject.scene ||
                extinguisherObject.GetComponentInParent<Canvas>(true) != null ||
                (localPlayer != null &&
                 (extinguisherObject.transform == localPlayer ||
                  extinguisherObject.transform.IsChildOf(localPlayer))) ||
                !cachedExtinguisherObjects.Add(extinguisherObject))
            {
                continue;
            }

            Transform extinguisherTransform = extinguisherObject.transform;
            string id = GetStableId(extinguisherTransform);
            var item = new ExtinguisherEntity
            {
                Id = id,
                Object = extinguisherObject,
                Transform = extinguisherTransform,
                OriginalParent = extinguisherTransform.parent,
                Animation = ExtinguisherAnimationController.EnsureOn(extinguisherObject)
            };
            extinguishers.Add(item);
            extinguishersById[id] = item;
            extinguisherIdsByObject[item.Object] = id;
        }
        extinguishers.Sort((left, right) => string.CompareOrdinal(left.Id, right.Id));
    }

    void AddAgent(Behaviour authorityBehaviour)
    {
        if (authorityBehaviour == null || authorityBehaviour.gameObject.scene != gameObject.scene)
        {
            return;
        }

        string id = GetStableId(authorityBehaviour.transform);
        if (agentsById.ContainsKey(id))
        {
            return;
        }

        var entity = new AgentEntity
        {
            Id = id,
            Object = authorityBehaviour.gameObject,
            Transform = authorityBehaviour.transform,
            AuthorityBehaviour = authorityBehaviour,
            NavMeshAgent = authorityBehaviour.GetComponent<NavMeshAgent>()
        };
        agents.Add(entity);
        agentsById[id] = entity;
    }

    void DisableClientWorldSimulation()
    {
        for (int i = 0; i < agents.Count; i++)
        {
            if (agents[i].AuthorityBehaviour != null)
            {
                agents[i].AuthorityBehaviour.enabled = false;
            }
            if (agents[i].NavMeshAgent != null)
            {
                agents[i].NavMeshAgent.enabled = false;
            }
            Rigidbody body = agents[i].Object != null
                ? agents[i].Object.GetComponent<Rigidbody>()
                : null;
            if (body != null)
            {
                body.linearVelocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
                body.useGravity = false;
                body.isKinematic = true;
            }
        }

        for (int i = 0; i < fires.Count; i++)
        {
            if (fires[i].Spread != null)
            {
                fires[i].Spread.enabled = false;
            }
        }
    }

    void RefreshRemotePlayers()
    {
        List<LanMultiplayerSession.SessionMember> currentMembers = session.GetMembers();
        var validIds = new HashSet<string>();
        for (int i = 0; i < currentMembers.Count; i++)
        {
            string id = currentMembers[i].Id;
            validIds.Add(id);
            if (id != session.LocalPeerId && !remotePlayers.ContainsKey(id))
            {
                CreateRemotePlayer(id);
            }
        }

        var removed = new List<string>();
        foreach (KeyValuePair<string, RemotePlayer> pair in remotePlayers)
        {
            if (!validIds.Contains(pair.Key))
            {
                if (pair.Value.Object != null)
                {
                    Destroy(pair.Value.Object);
                }
                removed.Add(pair.Key);
                leadingMembers.Remove(pair.Key);
                exitedMembers.Remove(pair.Key);
            }
        }
        for (int i = 0; i < removed.Count; i++)
        {
            remotePlayers.Remove(removed[i]);
        }
        RefreshRemotePlayerAppearance();
    }

    void CreateRemotePlayer(string memberId)
    {
        if (localPlayer == null || string.IsNullOrEmpty(memberId) || memberId == session.LocalPeerId)
        {
            return;
        }

        GameObject clone = Instantiate(localPlayer.gameObject);
        clone.name = "RemotePlayer_" + memberId;
        clone.transform.SetPositionAndRotation(localPlayer.position, localPlayer.rotation);

        foreach (Camera cameraComponent in clone.GetComponentsInChildren<Camera>(true))
        {
            cameraComponent.enabled = false;
        }
        foreach (AudioListener listener in clone.GetComponentsInChildren<AudioListener>(true))
        {
            listener.enabled = false;
        }
        foreach (PlayerMovement movement in clone.GetComponentsInChildren<PlayerMovement>(true))
        {
            movement.enabled = false;
        }
        foreach (MouseLook look in clone.GetComponentsInChildren<MouseLook>(true))
        {
            look.enabled = false;
        }
        foreach (PlayerExtinguisherController extinguisher in
                 clone.GetComponentsInChildren<PlayerExtinguisherController>(true))
        {
            extinguisher.enabled = false;
        }
        foreach (PlayerCustomerCommand command in
                 clone.GetComponentsInChildren<PlayerCustomerCommand>(true))
        {
            command.enabled = false;
        }
        foreach (CharacterController controller in clone.GetComponentsInChildren<CharacterController>(true))
        {
            controller.enabled = false;
        }
        foreach (Collider collider in clone.GetComponentsInChildren<Collider>(true))
        {
            collider.enabled = false;
        }
        foreach (Rigidbody body in clone.GetComponentsInChildren<Rigidbody>(true))
        {
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
            body.useGravity = false;
            body.isKinematic = true;
        }

        remotePlayers[memberId] = new RemotePlayer
        {
            MemberId = memberId,
            Object = clone,
            Transform = clone.transform,
            TargetPosition = clone.transform.position,
            TargetRotation = clone.transform.rotation
        };
        ApplyRemotePlayerAppearance(remotePlayers[memberId]);
    }

    void RefreshRemotePlayerAppearance()
    {
        foreach (RemotePlayer remote in remotePlayers.Values)
        {
            ApplyRemotePlayerAppearance(remote);
        }
    }

    void ApplyRemotePlayerAppearance(RemotePlayer remote)
    {
        if (remote.Object == null)
        {
            return;
        }

        Color color = GetRoleColor(session.GetRole(remote.MemberId));
        foreach (Renderer renderer in remote.Object.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer is LineRenderer || renderer.material == null)
            {
                continue;
            }
            if (renderer.material.HasProperty("_BaseColor"))
            {
                renderer.material.SetColor("_BaseColor", color);
            }
            if (renderer.material.HasProperty("_Color"))
            {
                renderer.material.color = color;
            }
        }
    }

    void InterpolateRemotePlayers()
    {
        float rate = 18f * Time.unscaledDeltaTime;
        foreach (RemotePlayer remote in remotePlayers.Values)
        {
            if (!remote.HasState || remote.Transform == null)
            {
                continue;
            }
            remote.Transform.position = Vector3.Lerp(
                remote.Transform.position,
                remote.TargetPosition,
                Mathf.Clamp01(rate));
            remote.Transform.rotation = Quaternion.Slerp(
                remote.Transform.rotation,
                remote.TargetRotation,
                Mathf.Clamp01(rate));
        }
    }

    void InterpolateAgents()
    {
        float rate = 14f * Time.unscaledDeltaTime;
        for (int i = 0; i < agents.Count; i++)
        {
            AgentEntity entity = agents[i];
            if (!entity.HasState || entity.Transform == null ||
                entity.Object == null || !entity.Object.activeInHierarchy)
            {
                continue;
            }
            entity.Transform.position = Vector3.Lerp(
                entity.Transform.position,
                entity.TargetPosition,
                Mathf.Clamp01(rate));
            entity.Transform.rotation = Quaternion.Slerp(
                entity.Transform.rotation,
                entity.TargetRotation,
                Mathf.Clamp01(rate));
        }
    }

    void HandleMemberListChanged()
    {
        if (session.IsHost)
        {
            var validIds = new HashSet<string>();
            List<LanMultiplayerSession.SessionMember> membersNow = session.GetMembers();
            for (int i = 0; i < membersNow.Count; i++)
            {
                validIds.Add(membersNow[i].Id);
            }

            for (int i = 0; i < extinguishers.Count; i++)
            {
                ExtinguisherEntity item = extinguishers[i];
                if (string.IsNullOrEmpty(item.OwnerId) || validIds.Contains(item.OwnerId))
                {
                    continue;
                }

                Vector3 dropPosition = item.Transform != null
                    ? item.Transform.position
                    : Vector3.zero;
                Quaternion dropRotation = item.Transform != null
                    ? item.Transform.rotation
                    : Quaternion.identity;
                ApplyItemOwnership(item, string.Empty, dropPosition, dropRotation);
                BroadcastItemState(item);
            }
        }

        RefreshRemotePlayers();
        if (session.IsHost)
        {
            EvaluateTrainingFinished();
            BroadcastExitState();
        }
    }

    void ConfigureDedicatedServerObserver()
    {
        if (!session.IsDedicatedServer || localPlayer == null)
        {
            return;
        }

        GameSceneUIController traineeUi =
            FindAnyObjectByType<GameSceneUIController>(FindObjectsInactive.Include);
        if (traineeUi != null)
        {
            traineeUi.HideTraineeUiForDedicatedServer();
            traineeUi.enabled = false;
        }

        // The scene's authored player camera is reused as the PC overview camera,
        // but the PC must never perform trainee actions or create an XR trainee rig.
        foreach (PlayerExtinguisherController controller in
                 localPlayer.GetComponentsInChildren<PlayerExtinguisherController>(true))
        {
            controller.enabled = false;
        }
        foreach (PlayerCustomerCommand command in
                 localPlayer.GetComponentsInChildren<PlayerCustomerCommand>(true))
        {
            command.enabled = false;
        }
        foreach (PlayerMovement movement in localPlayer.GetComponentsInChildren<PlayerMovement>(true))
        {
            movement.enabled = false;
        }
        foreach (MouseLook look in localPlayer.GetComponentsInChildren<MouseLook>(true))
        {
            look.enabled = false;
        }
    }

    public Transform GetObservedMember(string memberId)
    {
        return GetMemberTransform(memberId);
    }

    public Camera GetObserverCamera()
    {
        return localPlayer != null ? localPlayer.GetComponentInChildren<Camera>(true) : Camera.main;
    }

    void HandleParticipantDisconnected(string memberId)
    {
        if (session.IsHost && !trainingFinished)
        {
            // 理由は VR 側の ToDo にも表示されるので、内部 ID ではなく表示名を使う。
            AdminPause("参加者「" + GetMemberDisplayName(memberId) + "」の通信が途絶しました");
        }
    }

    string GetMemberDisplayName(string memberId)
    {
        List<LanMultiplayerSession.SessionMember> currentMembers = session.GetMembers();
        for (int i = 0; i < currentMembers.Count; i++)
        {
            if (currentMembers[i].Id == memberId &&
                !string.IsNullOrWhiteSpace(currentMembers[i].DisplayName))
            {
                return currentMembers[i].DisplayName;
            }
        }
        return memberId;
    }

    public void AdminPause(string reason = "管理者一時停止")
    {
        if (!session.IsHost || trainingFinished || trainingPaused)
        {
            return;
        }
        trainingPaused = true;
        pauseStartedAt = Time.unscaledTime;
        pauseReason = string.IsNullOrWhiteSpace(reason) ? "管理者一時停止" : reason;
        Time.timeScale = 0f;
        StopAllNetworkSprays();
        BroadcastSessionState("PAUSED");
        OnlineSessionRecorder.RecordSystem("PAUSE", pauseReason);
    }

    public void AdminResume()
    {
        if (!session.IsHost || trainingFinished || !trainingPaused)
        {
            return;
        }
        accumulatedPausedTime += Mathf.Max(0f, Time.unscaledTime - pauseStartedAt);
        trainingPaused = false;
        pauseReason = string.Empty;
        Time.timeScale = 1f;
        BroadcastSessionState("RUNNING");
        OnlineSessionRecorder.RecordSystem("RESUME", "AdministratorResume");
    }

    public void AdminFinish()
    {
        FinishFromAdministrator("AdministratorFinished", false);
    }

    public void AdminAbort()
    {
        FinishFromAdministrator("AdministratorAborted", true);
    }

    void FinishFromAdministrator(string reason, bool aborted)
    {
        if (!session.IsHost || trainingFinished)
        {
            return;
        }
        if (trainingPaused)
        {
            accumulatedPausedTime += Mathf.Max(0f, Time.unscaledTime - pauseStartedAt);
        }
        trainingPaused = false;
        trainingFinished = true;
        finishReason = reason;
        pauseReason = string.Empty;
        Time.timeScale = 1f;
        StopAllNetworkSprays();
        BroadcastExitState();
        BroadcastSessionState(aborted ? "ABORTED" : "FINISHED");
        OnlineSessionRecorder.RecordSystem(aborted ? "ABORT" : "FINISH", reason);
        OnlineSessionRecorder.Finish(reason, aborted);
    }

    void BroadcastSessionState(string phase)
    {
        session.BroadcastGameState(
            session.LocalPeerId,
            "SESSION|" + phase + "|" + Float(SynchronizedElapsedTime) + "|" +
            EncodeField(trainingPaused ? pauseReason : finishReason));
    }

    void ApplySessionState(string[] fields)
    {
        if (fields.Length != 4 || !TryFloat(fields[2], out synchronizedElapsedTime))
        {
            return;
        }
        string reason = DecodeField(fields[3]);
        switch (fields[1])
        {
            case "PAUSED":
                trainingPaused = true;
                pauseReason = reason;
                Time.timeScale = 0f;
                StopAllNetworkSprays();
                break;
            case "RUNNING":
                trainingPaused = false;
                pauseReason = string.Empty;
                Time.timeScale = 1f;
                break;
            case "FINISHED":
            case "ABORTED":
                trainingPaused = false;
                trainingFinished = true;
                finishReason = reason;
                Time.timeScale = 1f;
                StopAllNetworkSprays();
                break;
        }
    }

    void StopAllNetworkSprays()
    {
        for (int i = 0; i < extinguishers.Count; i++)
        {
            string ownerId = extinguishers[i].OwnerId;
            if (!string.IsNullOrEmpty(ownerId))
            {
                GetExtinguisherController(ownerId)?.StopNetworkSpray();
            }
        }
    }

    void HandleSessionDisconnected(string reason)
    {
        if (!returningToTitle)
        {
            Debug.LogWarning("GameMultiplayerController: " + reason, this);
            LoadTitleScene();
        }
    }

    void HandleReplayLobbyRequested()
    {
        LoadTitleScene();
    }

    void IssueReturnToTitle()
    {
        if (returningToTitle)
        {
            return;
        }
        session.BroadcastGameState(session.LocalPeerId, "RETURN_TITLE");
        LoadTitleScene();
    }

    void LoadTitleScene()
    {
        if (returningToTitle)
        {
            return;
        }

        returningToTitle = true;
        Time.timeScale = 1f;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        if (Application.CanStreamedLevelBeLoaded(TitleSceneName))
        {
            SceneManager.LoadScene(TitleSceneName);
        }
        else
        {
            returningToTitle = false;
            Debug.LogError("GameMultiplayerController: TitleシーンがBuild Settingsにありません。", this);
        }
    }

    Transform GetMemberTransform(string memberId)
    {
        if (memberId == session.LocalPeerId)
        {
            return localPlayer;
        }
        return remotePlayers.TryGetValue(memberId, out RemotePlayer remote)
            ? remote.Transform
            : null;
    }

    Vector3 GetAuthoritativeMemberPosition(string memberId)
    {
        if (memberId == session.LocalPeerId)
        {
            return localPlayer != null ? localPlayer.position : Vector3.zero;
        }

        if (remotePlayers.TryGetValue(memberId, out RemotePlayer remote))
        {
            return remote.HasState ? remote.TargetPosition : remote.Transform.position;
        }
        return Vector3.zero;
    }

    void CacheExits()
    {
        exits.Clear();
        try
        {
            TrainingExitUtility.CollectExitTriggers(gameObject.scene, exits);
        }
        catch (UnityException exception)
        {
            Debug.LogException(exception, this);
        }
    }

    bool IsNearExit(Vector3 position)
    {
        float maximumSqr = ExitValidationDistance * ExitValidationDistance;
        for (int i = 0; i < exits.Count; i++)
        {
            if (exits[i] != null &&
                (exits[i].position - position).sqrMagnitude <= maximumSqr)
            {
                return true;
            }
        }
        return false;
    }

    static GameObject FindSceneObject(Scene scene, string objectName)
    {
        foreach (GameObject root in scene.GetRootGameObjects())
        {
            if (root.name == objectName)
            {
                return root;
            }
            foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
            {
                if (child.name == objectName)
                {
                    return child.gameObject;
                }
            }
        }
        return null;
    }

    static string GetStableId(Transform transformValue)
    {
        if (transformValue == null)
        {
            return string.Empty;
        }

        // Raw sibling indices are not stable across peers because runtime-created
        // remote players and fire hazard volumes can be inserted in a different
        // order. A name path plus the ordinal among same-named siblings remains
        // stable while still distinguishing repeated prefab children.
        var segments = new List<string>();
        Transform current = transformValue;
        while (current != null)
        {
            string encodedName = Convert.ToBase64String(
                Encoding.UTF8.GetBytes(current.name ?? string.Empty));
            segments.Add(
                encodedName.Length.ToString(Invariant) + ":" + encodedName + ":" +
                GetSameNameOrdinal(current).ToString(Invariant));
            current = current.parent;
        }
        segments.Reverse();
        return string.Join("/", segments);
    }

    static int GetSameNameOrdinal(Transform value)
    {
        int ordinal = 0;
        if (value.parent != null)
        {
            Transform parent = value.parent;
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform sibling = parent.GetChild(i);
                if (sibling == value)
                {
                    break;
                }
                if (sibling.name == value.name)
                {
                    ordinal++;
                }
            }
            return ordinal;
        }

        Scene scene = value.gameObject.scene;
        if (!scene.IsValid())
        {
            return value.GetSiblingIndex();
        }
        GameObject[] roots = scene.GetRootGameObjects();
        for (int i = 0; i < roots.Length; i++)
        {
            if (roots[i].transform == value)
            {
                break;
            }
            if (roots[i].name == value.name)
            {
                ordinal++;
            }
        }
        return ordinal;
    }

    static Color GetRoleColor(TitleSceneController.TrainingRole role)
    {
        switch (role)
        {
            case TitleSceneController.TrainingRole.Report:
                return new Color(0.2f, 0.65f, 1f);
            case TitleSceneController.TrainingRole.Fireman:
                return new Color(1f, 0.25f, 0.15f);
            case TitleSceneController.TrainingRole.Escort:
                return new Color(0.25f, 0.9f, 0.4f);
            default:
                return Color.white;
        }
    }

    static string Float(float value)
    {
        if (float.IsPositiveInfinity(value))
        {
            return "Infinity";
        }
        if (float.IsNegativeInfinity(value))
        {
            return "-Infinity";
        }
        return value.ToString("R", Invariant);
    }

    static string Vector(Vector3 value)
    {
        return Float(value.x) + "|" + Float(value.y) + "|" + Float(value.z);
    }

    static string QuaternionValue(Quaternion value)
    {
        return Float(value.x) + "|" + Float(value.y) + "|" +
               Float(value.z) + "|" + Float(value.w);
    }

    static bool TryParseVector(string[] fields, int start, out Vector3 value)
    {
        value = default;
        if (start < 0 || fields.Length <= start + 2 ||
            !TryFloat(fields[start], out float x) ||
            !TryFloat(fields[start + 1], out float y) ||
            !TryFloat(fields[start + 2], out float z))
        {
            return false;
        }
        value = new Vector3(x, y, z);
        return IsFinite(value);
    }

    static bool TryParseQuaternion(string[] fields, int start, out Quaternion value)
    {
        value = Quaternion.identity;
        if (start < 0 || fields.Length <= start + 3 ||
            !TryFloat(fields[start], out float x) ||
            !TryFloat(fields[start + 1], out float y) ||
            !TryFloat(fields[start + 2], out float z) ||
            !TryFloat(fields[start + 3], out float w))
        {
            return false;
        }
        value = new Quaternion(x, y, z, w).normalized;
        return IsFinite(value);
    }

    static bool TryFloat(string value, out float result)
    {
        return float.TryParse(
            value,
            NumberStyles.Float,
            Invariant,
            out result);
    }

    static bool IsFinite(Vector3 value)
    {
        return IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z) &&
               Mathf.Abs(value.x) <= MaximumWorldCoordinate &&
               Mathf.Abs(value.y) <= MaximumWorldCoordinate &&
               Mathf.Abs(value.z) <= MaximumWorldCoordinate;
    }

    static bool IsFinite(Quaternion value)
    {
        return IsFinite(value.x) && IsFinite(value.y) &&
               IsFinite(value.z) && IsFinite(value.w);
    }

    static bool IsFinite(float value)
    {
        return !float.IsNaN(value) && !float.IsInfinity(value);
    }

    static string EncodeField(string value)
    {
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(value ?? string.Empty));
    }

    static string DecodeField(string value)
    {
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(value ?? string.Empty));
        }
        catch (FormatException)
        {
            return string.Empty;
        }
    }
}
