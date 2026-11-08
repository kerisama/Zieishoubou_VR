using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

/// <summary>
/// TitleからGameまでLAN接続を保持し、役割・準備状態とゲーム用メッセージを管理する。
/// Hostを常に権威側とし、Slaveからの要求はHostで検証してから全員へ配信する。
/// </summary>
[DefaultExecutionOrder(-1000)]
public sealed class LanMultiplayerSession : MonoBehaviour
{
    public sealed class SessionMember
    {
        internal SessionMember(string id, string displayName)
        {
            Id = id;
            DisplayName = displayName;
        }

        public string Id { get; }
        public string DisplayName { get; }
    }

    const string MemberStateMessage = "MEMBER_STATE";
    const string RoleRequestMessage = "ROLE_REQUEST";
    const string RoleStateMessage = "ROLE_STATE";
    const string RoleRejectMessage = "ROLE_REJECT";
    const string ReadyRequestMessage = "READY_REQUEST";
    const string ReadyStateMessage = "READY_STATE";
    const string LoadGameMessage = "LOAD_GAME";
    const string ScenarioStateMessage = "SCENARIO_STATE";
    const string SessionSettingsStateMessage = "SESSION_SETTINGS_STATE";
    const string ReplayLobbyMessage = "REPLAY_LOBBY";
    const string GameCommandMessage = "GAME_COMMAND";
    const string GameStateMessage = "GAME_STATE";
    const string HeartbeatMessage = "HEARTBEAT";
    const float HeartbeatIntervalSeconds = 1f;
    const float HeartbeatTimeoutSeconds = 3f;
    // VR端末は Game シーンを同期読み込みするため、読み込み中はハートビートを送れない。
    // Quest では数秒〜十数秒かかるので、Game シーンに入ったこと（最初のゲームコマンド）を
    // 確認するまでは、この長い猶予で通信途絶を判定する。
    const float SceneLoadHeartbeatTimeoutSeconds = 60f;

    static LanMultiplayerSession instance;
    static bool applicationQuitting;

    readonly List<SessionMember> members = new List<SessionMember>();
    readonly Dictionary<string, TitleSceneController.TrainingRole> roles =
        new Dictionary<string, TitleSceneController.TrainingRole>();
    readonly HashSet<string> readyMembers = new HashSet<string>();
    readonly Dictionary<string, Dictionary<string, string>> processedCommands =
        new Dictionary<string, Dictionary<string, string>>();
    readonly Dictionary<string, float> lastHeartbeats = new Dictionary<string, float>();
    readonly HashSet<string> timedOutMembers = new HashSet<string>();
    // ゲーム開始後、Game シーンからのゲームコマンドを受け取った参加者（読み込み完了済み）。
    readonly HashSet<string> membersInGame = new HashSet<string>();

    LanRoomService roomService;
    bool gameLoadIssued;
    bool replayLobby;
    float nextHeartbeatTime;

    public static LanMultiplayerSession Instance
    {
        get
        {
            if (instance == null && !applicationQuitting)
            {
                instance = FindAnyObjectByType<LanMultiplayerSession>();
                if (instance == null)
                {
                    instance = new GameObject(nameof(LanMultiplayerSession))
                        .AddComponent<LanMultiplayerSession>();
                }
            }
            return instance;
        }
    }

    public static bool HasInstance => instance != null;
    internal LanRoomService RoomService => roomService;
    public bool IsSessionActive => roomService != null && roomService.IsSessionActive;
    public bool IsHost => roomService != null && roomService.IsHost;
    public bool IsDedicatedServer => IsHost;
    public bool IsClient => roomService != null && roomService.IsClient;
    public string LocalPeerId => roomService != null ? roomService.LocalPeerId : string.Empty;
    public string HostPeerId => roomService != null ? roomService.HostPeerId : string.Empty;
    public bool IsLocalReady => readyMembers.Contains(LocalPeerId);
    public bool IsGameLoadIssued => gameLoadIssued;
    public bool IsReplayLobby => replayLobby;
    public bool CanStartGame
    {
        get
        {
            if (!IsHost || !IsSessionActive || gameLoadIssued || members.Count == 0)
            {
                return false;
            }

            for (int i = 0; i < members.Count; i++)
            {
                string id = members[i].Id;
                if (GetRole(id) == TitleSceneController.TrainingRole.None ||
                    !readyMembers.Contains(id))
                {
                    return false;
                }
            }
            return true;
        }
    }
    public string CurrentCommandId { get; private set; } = string.Empty;

    public TitleSceneController.TrainingRole LocalRole => GetRole(LocalPeerId);

    public event Action MemberListChanged;
    public event Action RoleAssignmentsChanged;
    public event Action ReadyStateChanged;
    public event Action<string> RoleRequestRejected;
    public event Action GameSceneRequested;
    public event Action ReplayLobbyRequested;
    public event Action<string> SessionDisconnected;
    public event Action<string, string> GameCommandReceived;
    public event Action<string, string> GameStateReceived;
    public event Action<string> ParticipantDisconnected;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        instance = null;
        applicationQuitting = false;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void EnsureCreated()
    {
        _ = Instance;
    }

    void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(gameObject);
            return;
        }

        instance = this;
        DontDestroyOnLoad(gameObject);
        roomService = new LanRoomService();
        roomService.SessionStarted += HandleSessionStarted;
        roomService.SessionMessageReceived += HandleSessionMessage;
        roomService.MembersChanged += HandleServiceMembersChanged;
        roomService.MemberDisconnected += HandleMemberDisconnected;
        roomService.ConnectionLost += HandleConnectionLost;
    }

    void Update()
    {
        roomService?.Pump();
        TickHeartbeat();
    }

    void OnApplicationQuit()
    {
        applicationQuitting = true;
    }

    void OnDestroy()
    {
        if (instance != this)
        {
            return;
        }

        if (roomService != null)
        {
            roomService.SessionStarted -= HandleSessionStarted;
            roomService.SessionMessageReceived -= HandleSessionMessage;
            roomService.MembersChanged -= HandleServiceMembersChanged;
            roomService.MemberDisconnected -= HandleMemberDisconnected;
            roomService.ConnectionLost -= HandleConnectionLost;
            roomService.Dispose();
            roomService = null;
        }

        instance = null;
    }

    public List<SessionMember> GetMembers()
    {
        return new List<SessionMember>(members);
    }

    /// <summary>Host でハートビートが途絶えている参加者なら true（PC 管理画面の表示用）。</summary>
    public bool IsMemberCommunicationLost(string memberId)
    {
        return !string.IsNullOrEmpty(memberId) && timedOutMembers.Contains(memberId);
    }

    /// <summary>
    /// ゲーム開始後、その参加者の Game シーンからのコマンドをまだ受け取っていなければ true
    /// （VR端末がシーンを読み込み中）。PC 管理画面の表示用。
    /// </summary>
    public bool IsMemberLoadingGame(string memberId)
    {
        return IsHost && gameLoadIssued && !string.IsNullOrEmpty(memberId) &&
               !membersInGame.Contains(memberId);
    }

    public TitleSceneController.TrainingRole GetRole(string memberId)
    {
        if (!string.IsNullOrEmpty(memberId) &&
            roles.TryGetValue(memberId, out TitleSceneController.TrainingRole role))
        {
            return role;
        }
        return TitleSceneController.TrainingRole.None;
    }

    public bool IsRoleAvailable(TitleSceneController.TrainingRole role)
    {
        if (role == TitleSceneController.TrainingRole.None)
        {
            return false;
        }

        string localId = LocalPeerId;
        foreach (KeyValuePair<string, TitleSceneController.TrainingRole> assignment in roles)
        {
            if (assignment.Key != localId && assignment.Value == role)
            {
                return false;
            }
        }
        return true;
    }

    public bool RequestRole(TitleSceneController.TrainingRole role)
    {
        if (!IsSessionActive || role == TitleSceneController.TrainingRole.None)
        {
            return false;
        }

        if (IsHost)
        {
            return TryAssignRole(LocalPeerId, role);
        }

        return roomService.SendSessionMessageToHost(
            RoleRequestMessage + "|" + ((int)role).ToString());
    }

    public bool SetLocalReady(bool ready)
    {
        if (!IsSessionActive || GetRole(LocalPeerId) == TitleSceneController.TrainingRole.None)
        {
            return false;
        }

        if (IsHost)
        {
            SetReady(LocalPeerId, ready);
            return true;
        }

        return roomService.SendSessionMessageToHost(
            ReadyRequestMessage + "|" + (ready ? "1" : "0"));
    }

    public bool SendGameCommand(string command)
    {
        if (!IsSessionActive || string.IsNullOrEmpty(command))
        {
            return false;
        }

        if (IsHost)
        {
            // The PC is a dedicated authority server and never submits trainee actions.
            return false;
        }

        return roomService.SendSessionMessageToHost(
            GameCommandMessage + "|" + Guid.NewGuid().ToString("N") + "|" +
            EncodeField(command));
    }

    public bool BroadcastGameState(string sourceMemberId, string state)
    {
        if (!IsSessionActive || !IsHost || string.IsNullOrEmpty(state))
        {
            return false;
        }

        return roomService.BroadcastSessionMessage(
            LocalPeerId,
            GameStateMessage + "|" + EncodeField(sourceMemberId) + "|" + EncodeField(state));
    }

    /// <summary>PC管理者の操作で、準備済みの全VR端末へゲーム開始を指示する。</summary>
    public bool RequestGameStart()
    {
        return TryIssueGameLoad();
    }

    /// <summary>全VR端末の再訓練同意後、接続を維持したまま次の設定画面へ戻す。</summary>
    public bool BeginReplayLobby()
    {
        if (!IsHost || !IsSessionActive || !gameLoadIssued)
        {
            return false;
        }

        if (!roomService.BroadcastSessionMessage(LocalPeerId, ReplayLobbyMessage))
        {
            return false;
        }

        ResetForReplayLobby();
        BroadcastMemberState();
        BroadcastRoleState();
        BroadcastReadyState();
        ReplayLobbyRequested?.Invoke();
        return true;
    }

    public void StopSession()
    {
        roomService?.Stop();
        ClearNegotiationState();
    }

    void HandleSessionStarted()
    {
        ClearNegotiationState();
        if (IsHost)
        {
            RefreshMembersFromHostService();
            BroadcastMemberState();
            BroadcastRoleState();
            BroadcastReadyState();
        }
        else
        {
            string localId = LocalPeerId;
            if (!string.IsNullOrEmpty(localId))
            {
                members.Add(new SessionMember(localId, SystemInfo.deviceName));
            }
            MemberListChanged?.Invoke();
        }
    }

    void HandleServiceMembersChanged()
    {
        if (!IsSessionActive || !IsHost)
        {
            return;
        }

        RefreshMembersFromHostService();
        BroadcastMemberState();
        BroadcastRoleState();
        BroadcastReadyState();
    }

    void HandleMemberDisconnected(string memberId)
    {
        if (!IsSessionActive || !IsHost)
        {
            return;
        }

        roles.Remove(memberId);
        readyMembers.Remove(memberId);
        lastHeartbeats.Remove(memberId);
        timedOutMembers.Remove(memberId);
        membersInGame.Remove(memberId);
        processedCommands.Remove(memberId);
        ParticipantDisconnected?.Invoke(memberId);
        RefreshMembersFromHostService();
        BroadcastMemberState();
        BroadcastRoleState();
        BroadcastReadyState();
    }

    void HandleConnectionLost()
    {
        if (IsHost)
        {
            return;
        }

        string reason = "Hostとの接続が終了しました。";
        ClearNegotiationState();
        SessionDisconnected?.Invoke(reason);
    }

    void HandleSessionMessage(string senderId, string message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return;
        }

        string[] fields = message.Split('|');
        if (fields.Length == 0)
        {
            return;
        }

        if (IsHost)
        {
            HandleClientMessage(senderId, fields);
        }
        else if (senderId == HostPeerId)
        {
            HandleHostMessage(fields);
        }
    }

    void HandleClientMessage(string senderId, string[] fields)
    {
        if (!ContainsMember(senderId))
        {
            return;
        }

        switch (fields[0])
        {
            case RoleRequestMessage:
                if (fields.Length == 2 && int.TryParse(fields[1], out int requestedRole))
                {
                    TryAssignRole(senderId, (TitleSceneController.TrainingRole)requestedRole);
                }
                break;

            case ReadyRequestMessage:
                if (fields.Length == 2)
                {
                    SetReady(senderId, fields[1] == "1");
                }
                break;

            case GameCommandMessage:
                if (fields.Length == 3 && gameLoadIssued &&
                    AcceptCommandId(senderId, fields[1], fields[2]))
                {
                    if (membersInGame.Add(senderId))
                    {
                        // ここから通常のタイムアウトで判定する。読み込み中の空白は数えない。
                        lastHeartbeats[senderId] = Time.realtimeSinceStartup;
                    }
                    CurrentCommandId = fields[1];
                    try
                    {
                        GameCommandReceived?.Invoke(senderId, DecodeField(fields[2]));
                    }
                    finally
                    {
                        CurrentCommandId = string.Empty;
                    }
                }
                break;

            case HeartbeatMessage:
                lastHeartbeats[senderId] = Time.realtimeSinceStartup;
                timedOutMembers.Remove(senderId);
                break;
        }
    }

    void HandleHostMessage(string[] fields)
    {
        switch (fields[0])
        {
            case MemberStateMessage:
                ApplyMemberState(fields);
                break;

            case RoleStateMessage:
                ApplyRoleState(fields);
                break;

            case ReadyStateMessage:
                ApplyReadyState(fields);
                break;

            case RoleRejectMessage:
                if (fields.Length == 3 && DecodeField(fields[1]) == LocalPeerId)
                {
                    RoleRequestRejected?.Invoke(DecodeField(fields[2]));
                }
                break;

            case LoadGameMessage:
                if (!gameLoadIssued)
                {
                    gameLoadIssued = true;
                    GameSceneRequested?.Invoke();
                }
                break;

            case ScenarioStateMessage:
                if (fields.Length == 2)
                {
                    string scenarioJson = DecodeField(fields[1]);
                    if (!ScenarioRuntimeState.TryApplyNetworkPayload(
                            scenarioJson, out string scenarioError))
                    {
                        ScenarioRuntimeState.SetActive(null, string.Empty);
                        Debug.LogError("LanMultiplayerSession: " + scenarioError, this);
                    }
                }
                break;

            case SessionSettingsStateMessage:
                if (fields.Length == 2 &&
                    !TrainingSessionSettings.TryApplyNetworkPayload(DecodeField(fields[1])))
                {
                    Debug.LogError("LanMultiplayerSession: Hostから受信した訓練設定が正しくありません。", this);
                }
                break;

            case ReplayLobbyMessage:
                ResetForReplayLobby();
                ReplayLobbyRequested?.Invoke();
                break;

            case GameStateMessage:
                if (fields.Length == 3 && gameLoadIssued)
                {
                    GameStateReceived?.Invoke(DecodeField(fields[1]), DecodeField(fields[2]));
                }
                break;
        }
    }

    bool TryAssignRole(string memberId, TitleSceneController.TrainingRole requestedRole)
    {
        if (!IsHost || !ContainsMember(memberId) ||
            requestedRole <= TitleSceneController.TrainingRole.None ||
            requestedRole > TitleSceneController.TrainingRole.Escort)
        {
            RejectRole(memberId, "選択された役割が正しくありません。");
            return false;
        }

        foreach (KeyValuePair<string, TitleSceneController.TrainingRole> assignment in roles)
        {
            if (assignment.Key != memberId && assignment.Value == requestedRole)
            {
                RejectRole(memberId, "その役割は他の参加者が選択済みです。");
                return false;
            }
        }

        roles[memberId] = requestedRole;
        readyMembers.Remove(memberId);
        BroadcastRoleState();
        BroadcastReadyState();
        RoleAssignmentsChanged?.Invoke();
        ReadyStateChanged?.Invoke();
        return true;
    }

    void RejectRole(string memberId, string reason)
    {
        if (memberId == LocalPeerId)
        {
            RoleRequestRejected?.Invoke(reason);
            return;
        }

        roomService.SendSessionMessageToPeer(
            memberId,
            RoleRejectMessage + "|" + EncodeField(memberId) + "|" + EncodeField(reason));
    }

    void SetReady(string memberId, bool ready)
    {
        if (!IsHost || !ContainsMember(memberId) ||
            GetRole(memberId) == TitleSceneController.TrainingRole.None)
        {
            return;
        }

        if (ready)
        {
            readyMembers.Add(memberId);
        }
        else
        {
            readyMembers.Remove(memberId);
        }

        BroadcastReadyState();
        ReadyStateChanged?.Invoke();
    }

    bool TryIssueGameLoad()
    {
        if (!CanStartGame)
        {
            return false;
        }

        string scenarioPayload = ScenarioRuntimeState.CreateNetworkPayload();
        bool scenarioSent = roomService.BroadcastSessionMessage(
            LocalPeerId,
            ScenarioStateMessage + "|" + EncodeField(scenarioPayload));
        if (!scenarioSent)
        {
            Debug.LogError("LanMultiplayerSession: シナリオを全参加者へ送信できませんでした。", this);
            return false;
        }

        string settingsPayload = TrainingSessionSettings.CreateNetworkPayload();
        if (!roomService.BroadcastSessionMessage(
                LocalPeerId,
                SessionSettingsStateMessage + "|" + EncodeField(settingsPayload)))
        {
            Debug.LogError("LanMultiplayerSession: 訓練設定を全参加者へ送信できませんでした。", this);
            return false;
        }

        membersInGame.Clear();
        gameLoadIssued = true;
        replayLobby = false;
        roomService.BroadcastSessionMessage(LocalPeerId, LoadGameMessage);
        GameSceneRequested?.Invoke();
        return true;
    }

    void RefreshMembersFromHostService()
    {
        List<LanRoomService.MemberInfo> serviceMembers = roomService.GetSessionMembers();
        members.Clear();
        var validIds = new HashSet<string>();
        for (int i = 0; i < serviceMembers.Count; i++)
        {
            LanRoomService.MemberInfo member = serviceMembers[i];
            members.Add(new SessionMember(member.Id, member.DisplayName));
            validIds.Add(member.Id);
            if (!lastHeartbeats.ContainsKey(member.Id))
            {
                lastHeartbeats[member.Id] = Time.realtimeSinceStartup;
            }
        }

        RemoveUnknownKeys(roles, validIds);
        readyMembers.RemoveWhere(id => !validIds.Contains(id));
        RemoveUnknownKeys(lastHeartbeats, validIds);
        timedOutMembers.RemoveWhere(id => !validIds.Contains(id));
        RemoveUnknownKeys(processedCommands, validIds);
        MemberListChanged?.Invoke();
    }

    void BroadcastMemberState()
    {
        if (!IsHost || !IsSessionActive)
        {
            return;
        }

        var builder = new StringBuilder(MemberStateMessage);
        for (int i = 0; i < members.Count; i++)
        {
            builder.Append('|')
                .Append(EncodeField(members[i].Id))
                .Append(',')
                .Append(EncodeField(members[i].DisplayName));
        }
        roomService.BroadcastSessionMessage(LocalPeerId, builder.ToString());
    }

    void BroadcastRoleState()
    {
        if (!IsHost || !IsSessionActive)
        {
            return;
        }

        var builder = new StringBuilder(RoleStateMessage);
        foreach (KeyValuePair<string, TitleSceneController.TrainingRole> assignment in roles)
        {
            builder.Append('|')
                .Append(EncodeField(assignment.Key))
                .Append(',')
                .Append((int)assignment.Value);
        }
        roomService.BroadcastSessionMessage(LocalPeerId, builder.ToString());
    }

    void BroadcastReadyState()
    {
        if (!IsHost || !IsSessionActive)
        {
            return;
        }

        var builder = new StringBuilder(ReadyStateMessage);
        foreach (string memberId in readyMembers)
        {
            builder.Append('|').Append(EncodeField(memberId));
        }
        roomService.BroadcastSessionMessage(LocalPeerId, builder.ToString());
    }

    void ApplyMemberState(string[] fields)
    {
        var updated = new List<SessionMember>();
        for (int i = 1; i < fields.Length; i++)
        {
            string[] pair = fields[i].Split(',');
            if (pair.Length != 2)
            {
                continue;
            }

            string id = DecodeField(pair[0]);
            string displayName = DecodeField(pair[1]);
            if (!string.IsNullOrEmpty(id))
            {
                updated.Add(new SessionMember(id, displayName));
            }
        }

        members.Clear();
        members.AddRange(updated);
        var validIds = new HashSet<string>();
        for (int i = 0; i < members.Count; i++)
        {
            validIds.Add(members[i].Id);
        }
        RemoveUnknownKeys(roles, validIds);
        readyMembers.RemoveWhere(id => !validIds.Contains(id));
        MemberListChanged?.Invoke();
    }

    void ApplyRoleState(string[] fields)
    {
        roles.Clear();
        for (int i = 1; i < fields.Length; i++)
        {
            string[] pair = fields[i].Split(',');
            if (pair.Length == 2 && int.TryParse(pair[1], out int roleValue) &&
                roleValue > (int)TitleSceneController.TrainingRole.None &&
                roleValue <= (int)TitleSceneController.TrainingRole.Escort)
            {
                string id = DecodeField(pair[0]);
                if (!string.IsNullOrEmpty(id))
                {
                    roles[id] = (TitleSceneController.TrainingRole)roleValue;
                }
            }
        }
        RoleAssignmentsChanged?.Invoke();
    }

    void ApplyReadyState(string[] fields)
    {
        readyMembers.Clear();
        for (int i = 1; i < fields.Length; i++)
        {
            string id = DecodeField(fields[i]);
            if (!string.IsNullOrEmpty(id))
            {
                readyMembers.Add(id);
            }
        }
        ReadyStateChanged?.Invoke();
    }

    bool ContainsMember(string memberId)
    {
        for (int i = 0; i < members.Count; i++)
        {
            if (members[i].Id == memberId)
            {
                return true;
            }
        }
        return false;
    }

    void TickHeartbeat()
    {
        if (!IsSessionActive)
        {
            return;
        }

        float now = Time.realtimeSinceStartup;
        if (!IsHost)
        {
            if (now >= nextHeartbeatTime)
            {
                roomService.SendSessionMessageToHost(HeartbeatMessage);
                nextHeartbeatTime = now + HeartbeatIntervalSeconds;
            }
            return;
        }

        for (int i = 0; i < members.Count; i++)
        {
            string memberId = members[i].Id;
            if (!lastHeartbeats.TryGetValue(memberId, out float lastSeen))
            {
                lastHeartbeats[memberId] = now;
                continue;
            }
            float timeout = gameLoadIssued && !membersInGame.Contains(memberId)
                ? SceneLoadHeartbeatTimeoutSeconds
                : HeartbeatTimeoutSeconds;
            if (now - lastSeen > timeout && timedOutMembers.Add(memberId))
            {
                ParticipantDisconnected?.Invoke(memberId);
            }
        }
    }

    bool AcceptCommandId(string senderId, string commandId, string encodedPayload)
    {
        if (!Guid.TryParseExact(commandId, "N", out _))
        {
            return false;
        }
        if (!processedCommands.TryGetValue(senderId, out Dictionary<string, string> commands))
        {
            commands = new Dictionary<string, string>();
            processedCommands[senderId] = commands;
        }
        if (commands.TryGetValue(commandId, out string previousPayload))
        {
            if (previousPayload != encodedPayload)
            {
                Debug.LogWarning(
                    "LanMultiplayerSession: 同じcommandIdが異なる内容で再利用されました: " +
                    senderId + "/" + commandId, this);
            }
            return false;
        }
        if (commands.Count >= 512)
        {
            commands.Clear();
        }
        commands[commandId] = encodedPayload;
        return true;
    }

    void ClearNegotiationState()
    {
        members.Clear();
        roles.Clear();
        readyMembers.Clear();
        processedCommands.Clear();
        lastHeartbeats.Clear();
        timedOutMembers.Clear();
        membersInGame.Clear();
        nextHeartbeatTime = 0f;
        CurrentCommandId = string.Empty;
        gameLoadIssued = false;
        replayLobby = false;
    }

    void ResetForReplayLobby()
    {
        roles.Clear();
        readyMembers.Clear();
        processedCommands.Clear();
        timedOutMembers.Clear();
        membersInGame.Clear();
        CurrentCommandId = string.Empty;
        gameLoadIssued = false;
        replayLobby = true;
        RoleAssignmentsChanged?.Invoke();
        ReadyStateChanged?.Invoke();
    }

    static void RemoveUnknownKeys<T>(Dictionary<string, T> dictionary, HashSet<string> validIds)
    {
        var removed = new List<string>();
        foreach (string id in dictionary.Keys)
        {
            if (!validIds.Contains(id))
            {
                removed.Add(id);
            }
        }
        for (int i = 0; i < removed.Count; i++)
        {
            dictionary.Remove(removed[i]);
        }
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
