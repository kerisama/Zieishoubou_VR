using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Events;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
#if UNITY_EDITOR
using UnityEditor;
#endif

/// <summary>PC管理画面で選択した訓練条件を、シーン遷移とLAN同期を越えて保持する。</summary>
public static class TrainingSessionSettings
{
    [System.Serializable]
    sealed class Payload
    {
        public string mapName;
        public int maximumTrainingMinutes;
        public int maximumPlayers;
    }

    public const string DefaultMapName = "スーパーマーケット";
    public const int MinimumPlayers = 1;
    public const int MaximumPlayersLimit = 3;

    public static string MapName { get; private set; } = DefaultMapName;
    public static int MaximumTrainingMinutes { get; private set; } = 15;
    public static int MaximumPlayers { get; private set; } = 3;
    public static float MaximumTrainingSeconds => MaximumTrainingMinutes * 60f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Reset()
    {
        MapName = DefaultMapName;
        MaximumTrainingMinutes = 15;
        MaximumPlayers = 3;
    }

    public static void Configure(string mapName, int maximumTrainingMinutes, int maximumPlayers)
    {
        MapName = string.IsNullOrWhiteSpace(mapName) ? DefaultMapName : mapName.Trim();
        MaximumTrainingMinutes = Mathf.Clamp(maximumTrainingMinutes, 1, 120);
        MaximumPlayers = Mathf.Clamp(maximumPlayers, MinimumPlayers, MaximumPlayersLimit);
    }

    public static string CreateNetworkPayload()
    {
        return JsonUtility.ToJson(new Payload
        {
            mapName = MapName,
            maximumTrainingMinutes = MaximumTrainingMinutes,
            maximumPlayers = MaximumPlayers
        });
    }

    public static bool TryApplyNetworkPayload(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            Payload payload = JsonUtility.FromJson<Payload>(json);
            if (payload == null)
            {
                return false;
            }
            Configure(payload.mapName, payload.maximumTrainingMinutes, payload.maximumPlayers);
            return true;
        }
        catch (System.ArgumentException)
        {
            return false;
        }
    }
}

/// <summary>
/// Titleシーンのモード選択、LANルーム待機、役割説明の画面遷移を管理する。
/// シーン上の既存UIはオブジェクト名で接続し、不足する画面は既存パネルを複製して構築する。
/// </summary>
public sealed class TitleSceneController : MonoBehaviour
{
    public enum TrainingRole
    {
        None,
        Report,
        Fireman,
        Escort
    }

    public enum GameMode
    {
        None,
        Recon,
        Practice,
        ScenarioBuild
    }

    public enum MultiplayerRole
    {
        None,
        Host,
        Slave
    }

    enum RoleSelectOrigin
    {
        None,
        Single,
        Host,
        Slave
    }

    const string TitleSceneName = "Title";
    const string DefaultGameSceneName = "Game";

    const string ReportRoleName = "通報・報告";
    const string FiremanRoleName = "初期消火";
    const string EscortRoleName = "避難誘導";

    public const string ReportAction =
        "1. 左スティックで移動し、炎に照準を合わせて右トリガーで火災場所を確認する。\n" +
        "2. Xボタンで火災位置と使えない出口を他の従業員へ報告する。\n" +
        "3. 報告後、電話機に照準を合わせてYボタンで119番通報する。\n" +
        "4. Aボタンで周りの客へ火災発生を伝える。\n" +
        "5. 消火結果を受けて最新の火災状況を確認し、避難する。";

    public const string FiremanAction =
        "1. 左スティックで移動し、右トリガーで火災を確認する。\n" +
        "2. 近くの消火器に照準を合わせ、右トリガーで持つ。\n" +
        "3. 火元から約5m離れ、照準を合わせて右トリガーを長押しして放射する。\n" +
        "4. 消火完了または消火失敗をXボタンで他の従業員へ報告する。\n" +
        "5. 報告後は安全な出口へ避難する。";

    public const string EscortAction =
        "1. 左スティックで移動し、火災発生を確認する。\n" +
        "2. 安全な避難口を確認する。\n" +
        "3. Aボタンで客へ呼びかけ、進行方向を指示する。\n" +
        "4. Bボタンで近くの客を連れ、安全な出口へ誘導する。\n" +
        "5. 共有された火災位置と使えない出口を確認する。";

    [SerializeField] string gameSceneName = DefaultGameSceneName;

    public static TrainingRole SelectedRole { get; private set; }
    public static GameMode SelectedGameMode { get; private set; }
    public static MultiplayerRole SelectedMultiplayerRole { get; private set; }

    public GameObject TitlePanel => titlePanel;
    public GameObject ModeSelect => modeSelect;
    public GameObject MultiPlay => multiPlay;
    public GameObject HostRoom => hostRoom;
    public GameObject SlaveRoom => slaveRoom;
    public GameObject RoleSelect => roleSelect;
    public GameObject RoleInfo => roleInfo;
    public GameObject ServerSetup => serverSetup;
    public TMP_Text RoleTitleText => roleTitleText;
    public TMP_Text ActionText => actionText;
    public TMP_Text LoadedScenarioText => loadedScenarioText;

    GameObject titlePanel;
    GameObject modeSelect;
    GameObject multiPlay;
    GameObject hostRoom;
    GameObject slaveRoom;
    GameObject roleSelect;
    GameObject roleInfo;
    GameObject serverSetup;
    TMP_Text roleTitleText;
    TMP_Text actionText;
    TMP_Text roleSelectHeadingText;
    TMP_Text loadedScenarioText;

    Button titleStartButton;
    Button reconButton;
    Button scenarioBuildButton;
    Button scenarioLoadButton;
    Button quitButton;
    Button vrTurnStyleButton;
    Button vrFrameRateButton;
    Button singleButton;
    Button multiButton;
    Button modeSelectReturnButton;
    Button hostButton;
    Button slaveButton;
    Button multiPlayReturnButton;
    Button hostStartButton;
    Button hostMembersSurface;
    Button hostRoomReturnButton;
    Button slaveRoomTemplateButton;
    Button slaveRefreshButton;
    Button slaveRoomReturnButton;
    Button reportButton;
    Button firemanButton;
    Button escortButton;
    Button roleSelectReturnButton;
    Button returnButton;
    Button roleStartButton;
    Button serverScenarioButton;
    Button serverMapButton;
    Button serverTimeButton;
    Button serverPlayersButton;
    Button serverScenarioBuildButton;
    Button serverPublishButton;
    Button serverQuitButton;
    TMP_Text serverStatusText;

    TMP_Text hostMembersText;
    readonly List<Button> slaveRoomButtons = new List<Button>();
    LanMultiplayerSession multiplayerSession;
    LanRoomService lanRoom;
    RoleSelectOrigin roleSelectOrigin;
    TrainingRole pendingRole;
    string roleSelectionStatus = string.Empty;
    bool loadingGameScene;
    bool slaveWaitingForHost;
    string hostStatus = string.Empty;
    string slaveStatus = string.Empty;
    string joinedRoomName = string.Empty;
    bool initialized;

    static readonly int[] TrainingMinuteChoices = { 5, 10, 15, 20, 30, 45, 60 };

    public static bool IsPcServerBuild
    {
        get
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return false;
#else
            return true;
#endif
        }
    }

    static string titleLoadedScenarioPath = string.Empty;

    public const string ScenarioRequiredMessage = "シナリオを選択してください";
    static readonly Color LoadedScenarioTextColor = Color.white;
    static readonly Color ScenarioRequiredTextColor = new Color(1f, 0.82f, 0.25f, 1f);

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetSceneHook()
    {
        SceneManager.sceneLoaded -= EnsureControllerForScene;
        SelectedRole = TrainingRole.None;
        SelectedGameMode = GameMode.None;
        SelectedMultiplayerRole = MultiplayerRole.None;
        titleLoadedScenarioPath = string.Empty;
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
        if (!scene.IsValid() || scene.name != TitleSceneName)
        {
            return;
        }

        foreach (GameObject root in scene.GetRootGameObjects())
        {
            TitleSceneController existingController =
                root.GetComponentInChildren<TitleSceneController>(true);
            if (existingController != null)
            {
                existingController.Initialize();
                return;
            }
        }

        GameObject controllerObject = new GameObject(nameof(TitleSceneController));
        SceneManager.MoveGameObjectToScene(controllerObject, scene);
        controllerObject.AddComponent<TitleSceneController>();
    }

    void Awake()
    {
        if (gameObject.scene.name != TitleSceneName)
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

        titlePanel = FindSceneObject("TitlePanel");
        modeSelect = FindSceneObject("ModeSelect");
        roleSelect = FindSceneObject("RoleSelect");

        if (titlePanel == null || modeSelect == null || roleSelect == null)
        {
            Debug.LogError("TitleSceneController: TitlePanel、ModeSelect、RoleSelectのいずれかが見つかりません。", this);
            enabled = false;
            return;
        }

        RectTransform canvasTransform = titlePanel.transform.parent as RectTransform;
        if (canvasTransform == null)
        {
            Debug.LogError("TitleSceneController: TitlePanelを格納するCanvasが見つかりません。", this);
            enabled = false;
            return;
        }

        // 保存時のGameビュー解像度に依存しない状態へ戻す。
        canvasTransform.localScale = Vector3.one;
        StretchToParent(modeSelect.transform as RectTransform);
        StretchToParent(roleSelect.transform as RectTransform);

        titleStartButton = FindButton(titlePanel.transform, "Start");
        reconButton = FindButton(titlePanel.transform, "Recon");
        scenarioBuildButton = FindButton(titlePanel.transform, "ScenarioBuild");
        scenarioLoadButton = FindButton(titlePanel.transform, "ScenarioLoad");
        quitButton = FindButton(titlePanel.transform, "Quit");
        singleButton = FindButton(modeSelect.transform, "Single");
        multiButton = FindButton(modeSelect.transform, "Multi");
        modeSelectReturnButton = FindButton(modeSelect.transform, "Return");
        reportButton = FindButton(roleSelect.transform, "Report");
        firemanButton = FindButton(roleSelect.transform, "Fireman");
        escortButton = FindButton(roleSelect.transform, "Escort");

        if (scenarioBuildButton == null && reconButton != null)
        {
            scenarioBuildButton = CloneButton(
                reconButton,
                reconButton.transform.parent,
                "ScenarioBuild",
                "シナリオ作成");
            scenarioBuildButton.transform.SetSiblingIndex(reconButton.transform.GetSiblingIndex() + 1);
        }

        if (titleStartButton == null || reconButton == null || scenarioBuildButton == null ||
            quitButton == null ||
            singleButton == null || multiButton == null || modeSelectReturnButton == null ||
            reportButton == null || firemanButton == null || escortButton == null)
        {
            Debug.LogError("TitleSceneController: 必要なボタンがTitleシーンに揃っていません。", this);
            enabled = false;
            return;
        }

        // VR の視点回転（右スティックで向きを変えるときの動き方）の設定。終了の上に置き、
        // VR で起動しているときだけ表示する（Update で切り替える）。
        vrTurnStyleButton = CloneButton(
            quitButton,
            quitButton.transform.parent,
            "VRTurnStyle",
            GetVRTurnStyleLabel());
        vrTurnStyleButton.transform.SetSiblingIndex(quitButton.transform.GetSiblingIndex());
        vrTurnStyleButton.gameObject.SetActive(VRRuntime.UseVRControls);

        // デバッグ用：左手のパネルに現在のフレームレートを出すかどうか。視点回転の下、終了の上に置く。
        vrFrameRateButton = CloneButton(
            quitButton,
            quitButton.transform.parent,
            "VRFrameRate",
            GetVRFrameRateLabel());
        vrFrameRateButton.transform.SetSiblingIndex(quitButton.transform.GetSiblingIndex());
        vrFrameRateButton.gameObject.SetActive(VRRuntime.UseVRControls);

        // TitlePanel内のColumnが非アクティブで保存されていても表示できるようにする。
        titleStartButton.transform.parent.gameObject.SetActive(true);
        CreateOrConnectLoadedScenarioText();
        if (!IsPcServerBuild)
        {
            reconButton.gameObject.SetActive(false);
            scenarioBuildButton.gameObject.SetActive(false);
            if (scenarioLoadButton != null)
            {
                scenarioLoadButton.gameObject.SetActive(false);
            }
        }

        roleSelectReturnButton = FindButton(roleSelect.transform, "Return");
        if (roleSelectReturnButton == null)
        {
            roleSelectReturnButton = CloneButton(
                titleStartButton,
                reportButton.transform.parent,
                "Return",
                "戻る");
            roleSelectReturnButton.transform.SetAsLastSibling();
        }

        CreateOrConnectMultiplayerPanels(canvasTransform);
        CreateOrConnectServerSetup(canvasTransform);
        CreateOrConnectRoleInfo(canvasTransform);
        if (multiPlay == null || hostRoom == null || slaveRoom == null || serverSetup == null ||
            hostButton == null || slaveButton == null || multiPlayReturnButton == null ||
            hostStartButton == null || hostMembersText == null || hostRoomReturnButton == null ||
            slaveRoomTemplateButton == null || slaveRefreshButton == null || slaveRoomReturnButton == null ||
            roleInfo == null || roleTitleText == null || actionText == null ||
            serverScenarioButton == null || serverMapButton == null || serverTimeButton == null ||
            serverPlayersButton == null || serverScenarioBuildButton == null ||
            serverPublishButton == null || serverQuitButton == null || serverStatusText == null ||
            roleSelectReturnButton == null || returnButton == null || roleStartButton == null)
        {
            Debug.LogError("TitleSceneController: 画面遷移に必要なUIを構築できませんでした。", this);
            enabled = false;
            return;
        }

        roleSelectHeadingText = FindPanelHeading(roleSelect);

        multiplayerSession = LanMultiplayerSession.Instance;
        lanRoom = multiplayerSession.RoomService;
        lanRoom.RoomsChanged += UpdateSlaveRoomButtons;
        lanRoom.MembersChanged += UpdateHostMembers;
        lanRoom.StatusChanged += HandleLanStatusChanged;
        lanRoom.JoinedRoom += HandleJoinedRoom;
        lanRoom.ConnectionLost += HandleConnectionLost;
        lanRoom.SessionStarted += HandleNetworkSessionStarted;
        multiplayerSession.RoleAssignmentsChanged += HandleRoleAssignmentsChanged;
        multiplayerSession.ReadyStateChanged += HandleReadyStateChanged;
        multiplayerSession.RoleRequestRejected += HandleRoleRequestRejected;
        multiplayerSession.GameSceneRequested += HandleSynchronizedGameStart;
        multiplayerSession.ReplayLobbyRequested += HandleReplayLobbyRequested;

        ConnectButtons();
        initialized = true;
        if (multiplayerSession.IsReplayLobby && multiplayerSession.IsSessionActive)
        {
            if (IsPcServerBuild && multiplayerSession.IsHost)
            {
                ShowServerSetup(true);
            }
            else
            {
                SelectedMultiplayerRole = MultiplayerRole.Slave;
                roleSelectOrigin = RoleSelectOrigin.Slave;
                ShowRoleSelect();
            }
        }
        else if (IsPcServerBuild)
        {
            ShowServerSetup();
        }
        else
        {
            ShowTitle();
        }
    }

    void ConnectButtons()
    {
        SetButtonAction(titleStartButton, ShowModeSelect);
        SetButtonAction(reconButton, OpenRecon);
        SetButtonAction(scenarioBuildButton, OpenScenarioBuild);
        if (scenarioBuildButton != null && !ScenarioBuildController.IsSupportedOnThisPlatform)
        {
            // シナリオ作成は PC の画面で行うので、Meta Quest 単体では選べないようにする。
            scenarioBuildButton.interactable = false;
            AppendButtonLabel(scenarioBuildButton, "（PC版のみ）");
        }
        if (scenarioLoadButton != null)
        {
            SetButtonAction(scenarioLoadButton, LoadScenarioFromTitle);
        }
        SetButtonAction(vrTurnStyleButton, ToggleVRTurnStyle);
        SetButtonAction(vrFrameRateButton, ToggleVRFrameRate);
        SetButtonAction(quitButton, QuitGame);

        SetButtonAction(singleButton, SelectSingle);
        SetButtonAction(multiButton, ShowMultiPlay);
        SetButtonAction(modeSelectReturnButton, ReturnToTitle);

        SetButtonAction(hostButton, ShowHostRoom);
        SetButtonAction(slaveButton, ShowSlaveRoom);
        SetButtonAction(multiPlayReturnButton, ShowModeSelect);

        SetButtonAction(hostStartButton, StartWithCurrentMembers);
        SetButtonAction(hostRoomReturnButton, CancelPublishedServer);
        SetButtonAction(slaveRefreshButton, RefreshRooms);
        SetButtonAction(slaveRoomReturnButton, ShowModeSelect);

        SetButtonAction(reportButton, SelectReport);
        SetButtonAction(firemanButton, SelectFireman);
        SetButtonAction(escortButton, SelectEscort);
        SetButtonAction(roleSelectReturnButton, ReturnFromRoleSelect);
        SetButtonAction(returnButton, ReturnToRoleSelect);
        SetButtonAction(roleStartButton, StartTraining);

        SetButtonAction(serverScenarioButton, LoadScenarioForServer);
        SetButtonAction(serverMapButton, RefreshServerSetup);
        SetButtonAction(serverTimeButton, CycleMaximumTrainingTime);
        SetButtonAction(serverPlayersButton, CycleMaximumPlayers);
        SetButtonAction(serverScenarioBuildButton, OpenScenarioBuild);
        SetButtonAction(serverPublishButton, PublishServer);
        SetButtonAction(serverQuitButton, QuitGame);
    }

    void Update()
    {
        // VR の視点回転の設定は VR で起動しているときだけ出す。XR は起動から少し遅れて動き出すので毎フレーム確かめる。
        bool showVRSettings = VRRuntime.UseVRControls;
        if (vrTurnStyleButton != null && vrTurnStyleButton.gameObject.activeSelf != showVRSettings)
        {
            vrTurnStyleButton.gameObject.SetActive(showVRSettings);
        }

        if (vrFrameRateButton != null && vrFrameRateButton.gameObject.activeSelf != showVRSettings)
        {
            vrFrameRateButton.gameObject.SetActive(showVRSettings);
        }
    }

    void OnDestroy()
    {
        if (lanRoom == null)
        {
            return;
        }

        lanRoom.RoomsChanged -= UpdateSlaveRoomButtons;
        lanRoom.MembersChanged -= UpdateHostMembers;
        lanRoom.StatusChanged -= HandleLanStatusChanged;
        lanRoom.JoinedRoom -= HandleJoinedRoom;
        lanRoom.ConnectionLost -= HandleConnectionLost;
        lanRoom.SessionStarted -= HandleNetworkSessionStarted;
        if (multiplayerSession != null)
        {
            multiplayerSession.RoleAssignmentsChanged -= HandleRoleAssignmentsChanged;
            multiplayerSession.ReadyStateChanged -= HandleReadyStateChanged;
            multiplayerSession.RoleRequestRejected -= HandleRoleRequestRejected;
            multiplayerSession.GameSceneRequested -= HandleSynchronizedGameStart;
            multiplayerSession.ReplayLobbyRequested -= HandleReplayLobbyRequested;
        }
        lanRoom = null;
        multiplayerSession = null;
    }

    public void ShowTitle()
    {
        if (IsPcServerBuild)
        {
            ShowServerSetup(multiplayerSession != null && multiplayerSession.IsReplayLobby);
            return;
        }

        multiplayerSession?.StopSession();
        SelectedRole = TrainingRole.None;
        SelectedGameMode = GameMode.None;
        SelectedMultiplayerRole = MultiplayerRole.None;
        roleSelectOrigin = RoleSelectOrigin.None;
        pendingRole = TrainingRole.None;
        roleSelectionStatus = string.Empty;
        loadingGameScene = false;
        ResetSlaveWaitingState();
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        SetOnlyActive(titlePanel);
        RefreshLoadedScenarioText();
        SelectButton(titleStartButton);
    }

    public void ShowModeSelect()
    {
        multiplayerSession?.StopSession();
        SelectedRole = TrainingRole.None;
        SelectedMultiplayerRole = MultiplayerRole.None;
        roleSelectOrigin = RoleSelectOrigin.None;
        pendingRole = TrainingRole.None;
        roleSelectionStatus = string.Empty;
        ResetSlaveWaitingState();
        SetOnlyActive(modeSelect);
        SelectButton(singleButton);
    }

    public void ShowServerSetup()
    {
        ShowServerSetup(false);
    }

    void ShowServerSetup(bool preservePublishedSession)
    {
        if (!preservePublishedSession)
        {
            multiplayerSession?.StopSession();
        }
        SelectedRole = TrainingRole.None;
        SelectedGameMode = GameMode.None;
        SelectedMultiplayerRole = MultiplayerRole.Host;
        roleSelectOrigin = RoleSelectOrigin.Host;
        pendingRole = TrainingRole.None;
        loadingGameScene = false;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        SetOnlyActive(serverSetup);
        RefreshServerSetup();
        SelectButton(serverScenarioButton);
    }

    void LoadScenarioForServer()
    {
        if (!ScenarioFileSystem.TryLoadWithDialog(
                out ScenarioDefinition scenario,
                out string path,
                out string error))
        {
            if (!string.IsNullOrEmpty(error))
            {
                serverStatusText.text = error;
            }
            return;
        }

        ScenarioRuntimeState.SetActive(scenario, path);
        titleLoadedScenarioPath = path;
        serverStatusText.text = "シナリオを読み込みました。";
        RefreshServerSetup();
    }

    void CycleMaximumTrainingTime()
    {
        int current = TrainingSessionSettings.MaximumTrainingMinutes;
        int next = TrainingMinuteChoices[0];
        for (int i = 0; i < TrainingMinuteChoices.Length; i++)
        {
            if (TrainingMinuteChoices[i] > current)
            {
                next = TrainingMinuteChoices[i];
                break;
            }
        }
        TrainingSessionSettings.Configure(
            TrainingSessionSettings.MapName,
            next,
            TrainingSessionSettings.MaximumPlayers);
        RefreshServerSetup();
    }

    void CycleMaximumPlayers()
    {
        int next = TrainingSessionSettings.MaximumPlayers >= TrainingSessionSettings.MaximumPlayersLimit
            ? TrainingSessionSettings.MinimumPlayers
            : TrainingSessionSettings.MaximumPlayers + 1;
        TrainingSessionSettings.Configure(
            TrainingSessionSettings.MapName,
            TrainingSessionSettings.MaximumTrainingMinutes,
            next);
        RefreshServerSetup();
    }

    void RefreshServerSetup()
    {
        if (serverSetup == null)
        {
            return;
        }

        string scenarioName = ScenarioRuntimeState.ActiveScenario != null
            ? ScenarioRuntimeState.ActiveScenario.scenarioName
            : "未選択";
        SetButtonLabel(serverScenarioButton, "シナリオ：" + scenarioName, 30f);
        SetButtonLabel(serverMapButton, "マップ：" + TrainingSessionSettings.MapName, 30f);
        SetButtonLabel(
            serverTimeButton,
            "最大訓練時間：" + TrainingSessionSettings.MaximumTrainingMinutes + "分",
            30f);
        SetButtonLabel(
            serverPlayersButton,
            "同時接続人数：" + TrainingSessionSettings.MaximumPlayers + "人",
            30f);

        bool replayPublished = multiplayerSession != null && multiplayerSession.IsReplayLobby &&
                               multiplayerSession.IsSessionActive;
        serverScenarioBuildButton.interactable = !replayPublished;
        serverPlayersButton.interactable = !replayPublished;
        SetButtonLabel(serverPublishButton, replayPublished ? "設定を確定" : "サーバー公開", 36f);
        if (string.IsNullOrWhiteSpace(serverStatusText.text))
        {
            serverStatusText.text = replayPublished
                ? "VRプレイヤーとの接続を維持しています。次の訓練条件を設定してください。"
                : "訓練条件を設定してサーバーを公開してください。";
        }
    }

    void PublishServer()
    {
        if (!ScenarioRuntimeState.HasActiveScenario)
        {
            serverStatusText.text = "シナリオを選択してください。";
            SelectButton(serverScenarioButton);
            return;
        }

        ResetSlaveWaitingState();
        SelectedRole = TrainingRole.None;
        SelectedMultiplayerRole = MultiplayerRole.Host;
        roleSelectOrigin = RoleSelectOrigin.Host;
        hostStatus = "VRプレイヤーを待っています。";
        SetOnlyActive(hostRoom);

        if (multiplayerSession.IsReplayLobby && multiplayerSession.IsSessionActive &&
            multiplayerSession.IsHost)
        {
            hostStatus = "接続を維持しています。VR側のロール選択と準備完了を待っています。";
            UpdateHostMembers();
            SelectButton(hostStartButton);
            return;
        }

        string roomName = GetLocalPlayerName() + " PC管理サーバー";
        if (!lanRoom.StartHost(
                roomName,
                "PC管理者",
                TrainingSessionSettings.MaximumPlayers,
                out string error))
        {
            hostStartButton.interactable = false;
            hostMembersText.text = error + "\n戻るボタンで設定画面へ戻ってください。";
            SelectButton(hostRoomReturnButton);
            return;
        }

        hostStartButton.interactable = false;
        UpdateHostMembers();
        SelectButton(hostRoomReturnButton);
    }

    void CancelPublishedServer()
    {
        multiplayerSession?.StopSession();
        serverStatusText.text = string.Empty;
        ShowServerSetup();
    }

    public void SelectSingle()
    {
        multiplayerSession?.StopSession();
        // VR単体版はGameシーンに組み込まれた標準シナリオだけを使用する。
        ScenarioRuntimeState.SetActive(null, string.Empty);
        titleLoadedScenarioPath = string.Empty;
        SelectedMultiplayerRole = MultiplayerRole.None;
        roleSelectOrigin = RoleSelectOrigin.Single;
        ShowRoleSelect();
    }

    public void ShowMultiPlay()
    {
        if (!IsPcServerBuild)
        {
            ShowSlaveRoom();
            return;
        }

        multiplayerSession?.StopSession();
        SelectedRole = TrainingRole.None;
        SelectedMultiplayerRole = MultiplayerRole.None;
        roleSelectOrigin = RoleSelectOrigin.None;
        hostStatus = string.Empty;
        pendingRole = TrainingRole.None;
        roleSelectionStatus = string.Empty;
        ResetSlaveWaitingState();
        SetOnlyActive(multiPlay);
        SelectButton(hostButton);
    }

    public void ShowHostRoom()
    {
        PublishServer();
    }

    public void ShowSlaveRoom()
    {
        SelectedRole = TrainingRole.None;
        SelectedMultiplayerRole = MultiplayerRole.Slave;
        roleSelectOrigin = RoleSelectOrigin.Slave;
        ResetSlaveWaitingState();
        SetOnlyActive(slaveRoom);

        if (!lanRoom.StartDiscovery(out string error))
        {
            slaveStatus = error;
            slaveRefreshButton.interactable = true;
        }

        UpdateSlaveRoomButtons();
        SelectButton(slaveRefreshButton);
    }

    public void ShowRoleSelect()
    {
        if (roleSelectOrigin == RoleSelectOrigin.None)
        {
            roleSelectOrigin = RoleSelectOrigin.Single;
        }

        SetOnlyActive(roleSelect);
        UpdateMultiplayerRoleButtons();
        SelectButton(GetFirstAvailableRoleButton());
    }

    public void ReturnToTitle()
    {
        ShowTitle();
    }

    public void ReturnFromRoleSelect()
    {
        if (roleSelectOrigin == RoleSelectOrigin.Host || roleSelectOrigin == RoleSelectOrigin.Slave)
        {
            ShowMultiPlay();
            return;
        }

        ShowModeSelect();
    }

    public void SelectReport()
    {
        SelectRole(TrainingRole.Report);
    }

    public void SelectFireman()
    {
        SelectRole(TrainingRole.Fireman);
    }

    public void SelectEscort()
    {
        SelectRole(TrainingRole.Escort);
    }

    void SelectRole(TrainingRole role)
    {
        if (SelectedMultiplayerRole == MultiplayerRole.None ||
            multiplayerSession == null || !multiplayerSession.IsSessionActive)
        {
            ShowRoleInfo(role);
            return;
        }

        pendingRole = role;
        roleSelectionStatus = "Hostへ役割を確認しています…";
        UpdateMultiplayerRoleButtons();
        if (!multiplayerSession.RequestRole(role))
        {
            pendingRole = TrainingRole.None;
            roleSelectionStatus = "役割の選択を送信できませんでした。";
            UpdateMultiplayerRoleButtons();
        }
    }

    public void ShowRoleInfo(TrainingRole role)
    {
        if (role == TrainingRole.None)
        {
            Debug.LogWarning("TitleSceneController: 表示する役割が選択されていません。", this);
            ShowRoleSelect();
            return;
        }

        SelectedRole = role;
        pendingRole = TrainingRole.None;
        roleTitleText.text = GetRoleName(role) + "：操作方法";
        actionText.text = GetRoleAction(role);
        roleStartButton.interactable = true;
        SetButtonLabel(roleStartButton, "スタート", 38f);
        SetOnlyActive(roleInfo);
        SelectButton(returnButton);
    }

    public void ReturnToRoleSelect()
    {
        if (multiplayerSession != null && multiplayerSession.IsSessionActive &&
            multiplayerSession.IsLocalReady)
        {
            multiplayerSession.SetLocalReady(false);
        }
        ShowRoleSelect();
    }

    public void StartWithCurrentMembers()
    {
        if (!lanRoom.IsSessionActive)
        {
            if (!lanRoom.StartHostedSession(out string error))
            {
                hostStatus = error;
                UpdateHostMembers();
            }
            return;
        }

        if (!multiplayerSession.RequestGameStart())
        {
            hostStatus = "全VRプレイヤーのロール選択と準備完了を待っています。";
            UpdateHostMembers();
        }
    }

    public void RefreshRooms()
    {
        if (slaveWaitingForHost)
        {
            return;
        }

        slaveStatus = "同じLAN内の部屋を検索しています…";
        if (!lanRoom.StartDiscovery(out string error))
        {
            slaveStatus = error;
        }
        UpdateSlaveRoomButtons();
    }

    void JoinSelectedRoom(LanRoomService.RoomInfo room)
    {
        if (room == null || slaveWaitingForHost)
        {
            return;
        }

        slaveWaitingForHost = true;
        joinedRoomName = room.Name;
        slaveStatus = room.Name + " に接続しています…";
        UpdateSlaveRoomButtons();

        if (!lanRoom.JoinRoom(room, GetLocalPlayerName(), out string error))
        {
            slaveWaitingForHost = false;
            joinedRoomName = string.Empty;
            slaveStatus = error;
            UpdateSlaveRoomButtons();
        }
    }

    void HandleLanStatusChanged(string status)
    {
        if (hostRoom != null && hostRoom.activeSelf)
        {
            hostStatus = status;
            UpdateHostMembers();
        }

        if (slaveRoom != null && slaveRoom.activeSelf)
        {
            slaveStatus = status;
            UpdateSlaveRoomButtons();
        }
    }

    void HandleJoinedRoom(string roomName)
    {
        if (slaveRoom == null || !slaveRoom.activeSelf)
        {
            return;
        }

        slaveWaitingForHost = true;
        joinedRoomName = roomName;
        slaveStatus = "Hostの「このメンバーで始める」を待っています…";
        UpdateSlaveRoomButtons();
        SelectButton(slaveRoomReturnButton);
    }

    void HandleConnectionLost()
    {
        if (SelectedMultiplayerRole != MultiplayerRole.Slave)
        {
            return;
        }


        if ((roleSelect != null && roleSelect.activeSelf) ||
            (roleInfo != null && roleInfo.activeSelf))
        {
            SelectedRole = TrainingRole.None;
            pendingRole = TrainingRole.None;
            ShowSlaveRoom();
            slaveStatus = "Hostとの接続が終了しました。\n部屋を再検索しています…";
            UpdateSlaveRoomButtons();
            return;
        }

        if (slaveRoom == null || !slaveRoom.activeSelf)
        {
            return;
        }

        string connectionResult = string.IsNullOrWhiteSpace(slaveStatus)
            ? "Hostとの接続が終了しました。"
            : slaveStatus;
        ResetSlaveWaitingState();
        if (!lanRoom.StartDiscovery(out string error))
        {
            slaveStatus = connectionResult + "\n" + error;
        }
        else
        {
            slaveStatus = connectionResult + "\n部屋を再検索しています…";
        }
        UpdateSlaveRoomButtons();
    }

    void HandleNetworkSessionStarted()
    {
        bool cameFromHost = hostRoom != null && hostRoom.activeSelf;
        bool cameFromSlave = slaveRoom != null && slaveRoom.activeSelf;
        if (!cameFromHost && !cameFromSlave)
        {
            return;
        }

        roleSelectOrigin = cameFromHost ? RoleSelectOrigin.Host : RoleSelectOrigin.Slave;
        SelectedMultiplayerRole = cameFromHost ? MultiplayerRole.Host : MultiplayerRole.Slave;
        ResetSlaveWaitingState();
        pendingRole = TrainingRole.None;
        if (cameFromHost)
        {
            // The Windows PC is a dedicated authority server. It owns no trainee
            // role and waits on this management screen while Quest clients choose
            // roles, load the scenario and report Ready.
            hostStatus = "VR側のロール選択と準備完了を待っています。";
            hostStartButton.interactable = false;
            SetButtonLabel(hostStartButton, "準備完了待ち", 30f);
            SetOnlyActive(hostRoom);
            UpdateHostMembers();
            return;
        }
        roleSelectionStatus = "参加者ごとに異なる役割を選択してください。";
        ShowRoleSelect();
    }

    void HandleRoleAssignmentsChanged()
    {
        if (multiplayerSession == null || !multiplayerSession.IsSessionActive)
        {
            return;
        }

        if (multiplayerSession.IsHost)
        {
            UpdateHostMembers();
            return;
        }

        TrainingRole localRole = multiplayerSession.LocalRole;
        UpdateMultiplayerRoleButtons();
        if (pendingRole != TrainingRole.None && localRole == pendingRole)
        {
            SelectedRole = localRole;
            roleSelectionStatus = GetRoleName(localRole) + "を選択しました。";
            ShowRoleInfo(localRole);
        }
    }

    void HandleReadyStateChanged()
    {
        if (multiplayerSession != null && multiplayerSession.IsHost)
        {
            UpdateHostMembers();
            return;
        }

        if (roleInfo == null || !roleInfo.activeSelf || multiplayerSession == null)
        {
            return;
        }

        if (multiplayerSession.IsLocalReady)
        {
            roleStartButton.interactable = false;
            SetButtonLabel(roleStartButton, "準備完了（待機中）", 31f);
        }
    }

    void HandleRoleRequestRejected(string reason)
    {
        pendingRole = TrainingRole.None;
        roleSelectionStatus = string.IsNullOrWhiteSpace(reason)
            ? "その役割は選択できません。"
            : reason;
        if (roleSelect != null && !roleSelect.activeSelf)
        {
            SetOnlyActive(roleSelect);
        }
        UpdateMultiplayerRoleButtons();
        SelectButton(GetFirstAvailableRoleButton());
    }

    void HandleSynchronizedGameStart()
    {
        if (loadingGameScene || multiplayerSession == null ||
            !multiplayerSession.IsSessionActive)
        {
            return;
        }

        if (multiplayerSession.IsDedicatedServer)
        {
            loadingGameScene = true;
            SelectedRole = TrainingRole.None;
            SelectedGameMode = GameMode.Practice;
            LoadGameScene();
            return;
        }

        TrainingRole assignedRole = multiplayerSession.LocalRole;
        if (assignedRole == TrainingRole.None)
        {
            Debug.LogError("TitleSceneController: Hostからゲーム開始を受信しましたが役割が未割当です。", this);
            return;
        }

        loadingGameScene = true;
        SelectedRole = assignedRole;
        SelectedGameMode = GameMode.Practice;
        LoadGameScene();
    }

    void HandleReplayLobbyRequested()
    {
        if (gameObject.scene.name == TitleSceneName)
        {
            if (IsPcServerBuild && multiplayerSession.IsHost)
            {
                ShowServerSetup(true);
            }
            else
            {
                SelectedMultiplayerRole = MultiplayerRole.Slave;
                roleSelectOrigin = RoleSelectOrigin.Slave;
                ShowRoleSelect();
            }
        }
    }

    void UpdateHostMembers()
    {
        if (hostMembersText == null || lanRoom == null)
        {
            return;
        }

        List<string> members = lanRoom.GetMembers();
        int capacity = lanRoom.HostedCapacity;
        string roomName = lanRoom.HostedRoomName;
        var lines = new List<string>
        {
            string.IsNullOrWhiteSpace(roomName) ? "PC管理サーバー" : roomName,
            "VR参加者 " + members.Count + "/" + capacity
        };
        for (int i = 0; i < members.Count; i++)
        {
            lines.Add("・" + members[i]);
        }

        if (!string.IsNullOrWhiteSpace(hostStatus))
        {
            lines.Add(hostStatus);
        }
        hostMembersText.text = string.Join("\n", lines);
        if (!lanRoom.IsSessionActive && members.Count == capacity)
        {
            if (!lanRoom.StartHostedSession(out string startError))
            {
                hostStatus = startError;
            }
            else
            {
                hostStatus = "接続完了。各VRプレイヤーのロール選択を待っています。";
            }
        }

        if (!lanRoom.IsSessionActive)
        {
            bool hasConnectedMembers = members.Count > 0;
            hostStartButton.interactable = hasConnectedMembers;
            SetButtonLabel(
                hostStartButton,
                hasConnectedMembers ? "このメンバーで開始" : "VR端末の接続待ち",
                hasConnectedMembers ? 30f : 28f);
        }
        else
        {
            bool canStart = multiplayerSession != null && multiplayerSession.CanStartGame;
            hostStartButton.interactable = canStart;
            SetButtonLabel(
                hostStartButton,
                canStart ? "訓練開始" : "ロール選択・準備完了待ち",
                canStart ? 36f : 27f);
        }
    }

    void UpdateSlaveRoomButtons()
    {
        if (slaveRoomTemplateButton == null || lanRoom == null)
        {
            return;
        }

        if (slaveWaitingForHost)
        {
            EnsureSlaveRoomButtonCount(1);
            HideSlaveRoomButtonsAfter(1);
            Button waitingSurface = slaveRoomButtons[0];
            waitingSurface.gameObject.SetActive(true);
            waitingSurface.interactable = false;
            string title = string.IsNullOrWhiteSpace(joinedRoomName) ? "部屋へ接続中" : joinedRoomName;
            SetButtonLabel(waitingSurface, title + "\n" + slaveStatus, 26f);
            slaveRefreshButton.interactable = false;
            return;
        }

        List<LanRoomService.RoomInfo> rooms = lanRoom.GetRooms();
        int visibleRoomCount = Mathf.Min(rooms.Count, 5);
        EnsureSlaveRoomButtonCount(Mathf.Max(1, visibleRoomCount));
        HideSlaveRoomButtonsAfter(Mathf.Max(1, visibleRoomCount));
        slaveRefreshButton.interactable = true;

        if (visibleRoomCount == 0)
        {
            Button statusSurface = slaveRoomButtons[0];
            statusSurface.gameObject.SetActive(true);
            statusSurface.interactable = false;
            string message = string.IsNullOrWhiteSpace(slaveStatus)
                ? "参加できる部屋がありません。\n更新して再検索してください。"
                : slaveStatus;
            SetButtonLabel(statusSurface, message, 25f);
            return;
        }

        for (int i = 0; i < visibleRoomCount; i++)
        {
            LanRoomService.RoomInfo room = rooms[i];
            Button roomButton = slaveRoomButtons[i];
            bool isFull = room.MemberCount >= room.Capacity;
            roomButton.gameObject.name = "Room_" + room.Id;
            roomButton.gameObject.SetActive(true);
            roomButton.enabled = true;
            roomButton.interactable = !isFull;
            SetButtonLabel(
                roomButton,
                room.Name + "  （" + room.MemberCount + "/" + room.Capacity + "）" +
                (isFull ? " 満員" : string.Empty),
                30f);
            if (isFull)
            {
                roomButton.onClick = new Button.ButtonClickedEvent();
            }
            else
            {
                SetButtonAction(roomButton, () => JoinSelectedRoom(room));
            }
        }
    }

    void EnsureSlaveRoomButtonCount(int count)
    {
        while (slaveRoomButtons.Count < count)
        {
            Button clone = Instantiate(slaveRoomTemplateButton, slaveRoomTemplateButton.transform.parent);
            clone.gameObject.name = "Room";
            clone.transform.SetSiblingIndex(slaveRefreshButton.transform.GetSiblingIndex());
            slaveRoomButtons.Add(clone);
        }
    }

    void HideSlaveRoomButtonsAfter(int count)
    {
        for (int i = count; i < slaveRoomButtons.Count; i++)
        {
            slaveRoomButtons[i].gameObject.SetActive(false);
        }
    }

    void ResetSlaveWaitingState()
    {
        slaveWaitingForHost = false;
        joinedRoomName = string.Empty;
        slaveStatus = string.Empty;
    }

    static string GetLocalPlayerName()
    {
        string deviceName = SystemInfo.deviceName;
        return string.IsNullOrWhiteSpace(deviceName) ? "Player" : deviceName;
    }

    public void OpenRecon()
    {
        SelectedRole = TrainingRole.None;
        SelectedGameMode = GameMode.Recon;
        LoadGameScene();
    }

    public void OpenScenarioBuild()
    {
        if (!ScenarioBuildController.IsSupportedOnThisPlatform)
        {
            return;
        }

        multiplayerSession?.StopSession();
        SelectedRole = TrainingRole.None;
        SelectedMultiplayerRole = MultiplayerRole.None;
        SelectedGameMode = GameMode.ScenarioBuild;
        titleLoadedScenarioPath = string.Empty;
        ScenarioRuntimeState.SetActive(null, string.Empty);
        LoadGameScene();
    }

    public void LoadScenarioFromTitle()
    {
        if (!ScenarioFileSystem.TryLoadWithDialog(
                out ScenarioDefinition scenario,
                out string path,
                out string error))
        {
            if (!string.IsNullOrEmpty(error))
            {
                Debug.LogError(error, this);
            }
            return;
        }

        UseTitleScenario(scenario, path);
    }

    /// <summary>
    /// タイトル画面でロードしたシナリオとして登録し、タイトル画面を表示し直す。
    /// </summary>
    public void UseTitleScenario(ScenarioDefinition scenario, string path)
    {
        multiplayerSession?.StopSession();
        ScenarioRuntimeState.SetActive(scenario, path);
        titleLoadedScenarioPath = path;
        ShowTitle();
    }

    public void StartTraining()
    {
        if (SelectedRole == TrainingRole.None)
        {
            Debug.LogWarning("TitleSceneController: 役割を選択してから訓練を開始してください。", this);
            ShowRoleSelect();
            return;
        }

        SelectedGameMode = GameMode.Practice;
        if (SelectedMultiplayerRole != MultiplayerRole.None)
        {
            if (multiplayerSession == null || !multiplayerSession.IsSessionActive)
            {
                Debug.LogError("TitleSceneController: マルチプレイ接続が終了しています。", this);
                ShowMultiPlay();
                return;
            }

            roleStartButton.interactable = false;
            SetButtonLabel(roleStartButton, "準備完了（待機中）", 31f);
            if (!multiplayerSession.SetLocalReady(true))
            {
                roleStartButton.interactable = true;
                SetButtonLabel(roleStartButton, "スタート", 38f);
                Debug.LogError("TitleSceneController: 準備完了をHostへ送信できませんでした。", this);
                return;
            }
            return;
        }

        LoadGameScene();
    }

    public void QuitGame()
    {
#if UNITY_EDITOR
        EditorApplication.isPlaying = false;
#else
        Application.Quit();
#endif
    }

    /// <summary>VR で右スティックを左右に倒したときの向きの変え方を、段階式と滑らかで切り替える。</summary>
    public void ToggleVRTurnStyle()
    {
        VRComfortSettings.Turn = VRComfortSettings.Turn == VRComfortSettings.TurnStyle.Smooth
            ? VRComfortSettings.TurnStyle.Snap
            : VRComfortSettings.TurnStyle.Smooth;

        TMP_Text label = vrTurnStyleButton != null
            ? vrTurnStyleButton.GetComponentInChildren<TMP_Text>(true)
            : null;
        if (label != null)
        {
            label.text = GetVRTurnStyleLabel();
        }
    }

    static string GetVRTurnStyleLabel()
    {
        return VRComfortSettings.Turn == VRComfortSettings.TurnStyle.Smooth
            ? "VRの視点回転：滑らか"
            : "VRの視点回転：段階式";
    }

    /// <summary>デバッグ用：左手のパネルに現在のフレームレートを出すかどうかを切り替える。</summary>
    public void ToggleVRFrameRate()
    {
        VRDebugSettings.ShowFrameRate = !VRDebugSettings.ShowFrameRate;

        TMP_Text label = vrFrameRateButton != null
            ? vrFrameRateButton.GetComponentInChildren<TMP_Text>(true)
            : null;
        if (label != null)
        {
            label.text = GetVRFrameRateLabel();
        }
    }

    static string GetVRFrameRateLabel()
    {
        return VRDebugSettings.ShowFrameRate
            ? "FPS表示（デバッグ）：オン"
            : "FPS表示（デバッグ）：オフ";
    }

    void LoadGameScene()
    {
        if (!Application.CanStreamedLevelBeLoaded(gameSceneName))
        {
            Debug.LogError("TitleSceneController: GameシーンがBuild Settingsに登録されていません。", this);
            return;
        }

        if (SelectedMultiplayerRole == MultiplayerRole.None ||
            multiplayerSession == null || !multiplayerSession.IsSessionActive)
        {
            multiplayerSession?.StopSession();
        }
        SceneManager.LoadScene(gameSceneName);
    }

    void SetOnlyActive(GameObject activePanel)
    {
        if (titlePanel != null)
        {
            titlePanel.SetActive(activePanel == titlePanel);
        }

        if (modeSelect != null)
        {
            modeSelect.SetActive(activePanel == modeSelect);
        }

        if (multiPlay != null)
        {
            multiPlay.SetActive(activePanel == multiPlay);
        }

        if (hostRoom != null)
        {
            hostRoom.SetActive(activePanel == hostRoom);
        }

        if (slaveRoom != null)
        {
            slaveRoom.SetActive(activePanel == slaveRoom);
        }

        if (roleSelect != null)
        {
            roleSelect.SetActive(activePanel == roleSelect);
        }

        if (roleInfo != null)
        {
            roleInfo.SetActive(activePanel == roleInfo);
        }

        if (serverSetup != null)
        {
            serverSetup.SetActive(activePanel == serverSetup);
        }
    }

    void CreateOrConnectLoadedScenarioText()
    {
        Transform column = titleStartButton != null ? titleStartButton.transform.parent : null;
        if (column == null)
        {
            return;
        }

        Transform existing = FindChild(titlePanel.transform, "LoadedScenario");
        loadedScenarioText = existing != null ? existing.GetComponent<TMP_Text>() : null;
        if (loadedScenarioText == null)
        {
            TMP_Text template = FindPanelHeading(titlePanel);
            if (template == null)
            {
                template = titleStartButton.GetComponentInChildren<TMP_Text>(true);
            }
            if (template == null)
            {
                Debug.LogError(
                    "TitleSceneController: ロード済みシナリオ名の表示に使うテキストが見つかりません。",
                    this);
                return;
            }

            loadedScenarioText = Instantiate(template, column);
            loadedScenarioText.gameObject.name = "LoadedScenario";
        }

        RectTransform rect = loadedScenarioText.rectTransform;
        rect.sizeDelta = new Vector2(700f, 55f);
        rect.localScale = Vector3.one;
        loadedScenarioText.color = LoadedScenarioTextColor;
        loadedScenarioText.fontSize = 32f;
        loadedScenarioText.enableAutoSizing = true;
        loadedScenarioText.fontSizeMin = 18f;
        loadedScenarioText.fontSizeMax = 32f;
        loadedScenarioText.alignment = TextAlignmentOptions.Center;
        loadedScenarioText.textWrappingMode = TextWrappingModes.Normal;
        loadedScenarioText.overflowMode = TextOverflowModes.Ellipsis;
        loadedScenarioText.richText = false;
        loadedScenarioText.raycastTarget = false;

        if (scenarioLoadButton != null)
        {
            loadedScenarioText.transform.SetSiblingIndex(
                scenarioLoadButton.transform.GetSiblingIndex() + 1);
        }
        loadedScenarioText.gameObject.SetActive(false);
    }

    void RefreshLoadedScenarioText()
    {
        if (loadedScenarioText == null)
        {
            return;
        }

        bool shouldShow = HasTitleLoadedScenario();
        loadedScenarioText.gameObject.SetActive(shouldShow);
        if (!shouldShow)
        {
            return;
        }

        string scenarioName = Path.GetFileNameWithoutExtension(titleLoadedScenarioPath);
        if (string.IsNullOrWhiteSpace(scenarioName) &&
            ScenarioRuntimeState.ActiveScenario != null)
        {
            scenarioName = ScenarioRuntimeState.ActiveScenario.scenarioName;
        }
        loadedScenarioText.text = "ロードしたシナリオ：" + scenarioName;
        loadedScenarioText.color = LoadedScenarioTextColor;
        RebuildLoadedScenarioTextLayout();
    }

    void ShowScenarioRequiredMessage()
    {
        if (loadedScenarioText == null)
        {
            Debug.LogWarning("TitleSceneController: " + ScenarioRequiredMessage, this);
            return;
        }

        loadedScenarioText.text = ScenarioRequiredMessage;
        loadedScenarioText.color = ScenarioRequiredTextColor;
        loadedScenarioText.gameObject.SetActive(true);
        RebuildLoadedScenarioTextLayout();
    }

    void RebuildLoadedScenarioTextLayout()
    {
        RectTransform column = loadedScenarioText.transform.parent as RectTransform;
        if (column != null)
        {
            LayoutRebuilder.ForceRebuildLayoutImmediate(column);
        }
    }

    /// <summary>
    /// シングルとHostはタイトルでロードしたシナリオで訓練する。未ロードならタイトルへ戻して促す。
    /// SlaveはHostのシナリオを受け取るため、この確認を通らない。
    /// </summary>
    bool EnsureTitleScenarioLoaded()
    {
        if (HasTitleLoadedScenario())
        {
            return true;
        }

        ShowTitle();
        ShowScenarioRequiredMessage();
        SelectButton(scenarioLoadButton != null ? scenarioLoadButton : titleStartButton);
        return false;
    }

    static bool HasTitleLoadedScenario()
    {
        return ScenarioRuntimeState.HasActiveScenario &&
               !string.IsNullOrWhiteSpace(titleLoadedScenarioPath) &&
               string.Equals(
                   ScenarioRuntimeState.ActiveFilePath,
                   titleLoadedScenarioPath,
                   System.StringComparison.OrdinalIgnoreCase);
    }

    void CreateOrConnectMultiplayerPanels(RectTransform canvasTransform)
    {
        multiPlay = GetOrClonePanel(canvasTransform, "MultiPlay");
        hostRoom = GetOrClonePanel(canvasTransform, "HostRoom");
        slaveRoom = GetOrClonePanel(canvasTransform, "SlaveRoom");

        if (multiPlay == null || hostRoom == null || slaveRoom == null)
        {
            return;
        }

        SetPanelHeading(multiPlay, "マルチプレイ");
        PreparePanelColumn(multiPlay, 500f);
        hostButton = FindButtonAny(multiPlay.transform, "Host", "Single");
        slaveButton = FindButtonAny(multiPlay.transform, "Slave", "Multi");
        multiPlayReturnButton = FindButton(multiPlay.transform, "Return");
        ConfigureButton(hostButton, "Host", "Host（部屋を作る）", 38f);
        ConfigureButton(slaveButton, "Slave", "Slave（部屋に入る）", 38f);
        ConfigureButton(multiPlayReturnButton, "Return", "戻る", 38f);

        SetPanelHeading(hostRoom, "Host：部屋を作成");
        PreparePanelColumn(hostRoom, 620f);
        hostStartButton = FindButtonAny(hostRoom.transform, "StartMembers", "Single");
        hostMembersSurface = FindButtonAny(hostRoom.transform, "Members", "Multi");
        hostRoomReturnButton = FindButton(hostRoom.transform, "Return");
        ConfigureButton(hostStartButton, "StartMembers", "このメンバーで始める", 32f);
        ConfigureButton(hostMembersSurface, "Members", "参加メンバー", 27f);
        ConfigureButton(hostRoomReturnButton, "Return", "戻る", 38f);
        if (hostStartButton != null)
        {
            (hostStartButton.transform as RectTransform).sizeDelta = new Vector2(700f, 95f);
        }
        if (hostMembersSurface != null)
        {
            hostMembersSurface.onClick = new Button.ButtonClickedEvent();
            hostMembersSurface.navigation = new Navigation { mode = Navigation.Mode.None };
            hostMembersSurface.enabled = false;
            RectTransform membersRect = hostMembersSurface.transform as RectTransform;
            membersRect.sizeDelta = new Vector2(700f, 210f);
            hostMembersText = hostMembersSurface.GetComponentInChildren<TMP_Text>(true);
            if (hostMembersText != null)
            {
                hostMembersText.textWrappingMode = TextWrappingModes.Normal;
                hostMembersText.overflowMode = TextOverflowModes.Ellipsis;
                hostMembersText.alignment = TextAlignmentOptions.Center;
                hostMembersText.raycastTarget = false;
            }

            if (hostStartButton != null)
            {
                hostMembersSurface.transform.SetSiblingIndex(hostStartButton.transform.GetSiblingIndex());
            }
        }

        SetPanelHeading(slaveRoom, "Slave：部屋を選ぶ");
        PreparePanelColumn(slaveRoom, 760f);
        slaveRoomTemplateButton = FindButtonAny(slaveRoom.transform, "Room", "Single");
        slaveRefreshButton = FindButtonAny(slaveRoom.transform, "Refresh", "Multi");
        slaveRoomReturnButton = FindButton(slaveRoom.transform, "Return");
        ConfigureButton(slaveRoomTemplateButton, "Room", "部屋を検索しています…", 27f);
        ConfigureButton(slaveRefreshButton, "Refresh", "更新", 36f);
        ConfigureButton(slaveRoomReturnButton, "Return", "戻る", 38f);
        if (slaveRoomTemplateButton != null)
        {
            (slaveRoomTemplateButton.transform as RectTransform).sizeDelta = new Vector2(700f, 90f);
            slaveRoomButtons.Clear();
            slaveRoomButtons.Add(slaveRoomTemplateButton);
        }

        multiPlay.SetActive(false);
        hostRoom.SetActive(false);
        slaveRoom.SetActive(false);
    }

    void CreateOrConnectServerSetup(RectTransform canvasTransform)
    {
        serverSetup = GetOrClonePanel(canvasTransform, "ServerSetup");
        if (serverSetup == null)
        {
            return;
        }

        SetPanelHeading(serverSetup, "サーバー作成");
        PreparePanelColumn(serverSetup, 920f);
        Transform column = FindChild(serverSetup.transform, "Column");
        if (column == null)
        {
            return;
        }

        serverScenarioButton = FindButtonAny(serverSetup.transform, "Scenario", "Single");
        serverMapButton = FindButtonAny(serverSetup.transform, "Map", "Multi");
        serverTimeButton = FindButtonAny(serverSetup.transform, "MaximumTime", "Return");
        ConfigureButton(serverScenarioButton, "Scenario", "シナリオ：未選択", 30f);
        ConfigureButton(serverMapButton, "Map", "マップ：スーパーマーケット", 30f);
        ConfigureButton(serverTimeButton, "MaximumTime", "最大訓練時間：15分", 30f);

        serverPlayersButton = CloneButton(
            serverTimeButton, column, "MaximumPlayers", "同時接続人数：3人");
        serverScenarioBuildButton = CloneButton(
            serverTimeButton, column, "ScenarioBuild", "シナリオ作成");
        serverPublishButton = CloneButton(
            serverTimeButton, column, "Publish", "サーバー公開");
        serverQuitButton = CloneButton(serverTimeButton, column, "Quit", "終了");

        TMP_Text textTemplate = FindPanelHeading(serverSetup);
        if (textTemplate != null)
        {
            serverStatusText = Instantiate(textTemplate, column);
            serverStatusText.gameObject.name = "ServerStatus";
            serverStatusText.text = string.Empty;
            serverStatusText.fontSize = 25f;
            serverStatusText.enableAutoSizing = true;
            serverStatusText.fontSizeMin = 17f;
            serverStatusText.fontSizeMax = 25f;
            serverStatusText.alignment = TextAlignmentOptions.Center;
            serverStatusText.textWrappingMode = TextWrappingModes.Normal;
            serverStatusText.raycastTarget = false;
            serverStatusText.rectTransform.sizeDelta = new Vector2(700f, 70f);
        }

        serverSetup.SetActive(false);
    }

    GameObject GetOrClonePanel(RectTransform canvasTransform, string panelName)
    {
        Transform existing = FindChild(canvasTransform, panelName);
        if (existing != null)
        {
            StretchToParent(existing as RectTransform);
            return existing.gameObject;
        }

        GameObject clone = Instantiate(modeSelect, canvasTransform);
        clone.name = panelName;
        StretchToParent(clone.transform as RectTransform);
        clone.transform.SetAsLastSibling();
        clone.SetActive(false);
        return clone;
    }

    static void SetPanelHeading(GameObject panel, string heading)
    {
        Transform column = FindChild(panel.transform, "Column");
        if (column == null)
        {
            return;
        }

        for (int i = 0; i < column.childCount; i++)
        {
            TMP_Text text = column.GetChild(i).GetComponent<TMP_Text>();
            if (text == null)
            {
                continue;
            }

            text.text = heading;
            text.fontSize = 52f;
            text.textWrappingMode = TextWrappingModes.Normal;
            return;
        }
    }

    static void PreparePanelColumn(GameObject panel, float height)
    {
        RectTransform column = FindChild(panel.transform, "Column") as RectTransform;
        if (column == null)
        {
            return;
        }

        column.anchoredPosition = Vector2.zero;
        column.sizeDelta = new Vector2(700f, height);
        VerticalLayoutGroup layout = column.GetComponent<VerticalLayoutGroup>();
        if (layout != null)
        {
            layout.spacing = 12f;
        }
    }

    void CreateOrConnectRoleInfo(RectTransform canvasTransform)
    {
        roleInfo = FindChild(canvasTransform, "RoleInfo")?.gameObject;
        if (roleInfo == null)
        {
            CreateRoleInfo(canvasTransform);
            return;
        }

        roleTitleText = FindChild(roleInfo.transform, "Text (TMP)")?.GetComponent<TMP_Text>();
        actionText = FindChild(roleInfo.transform, "Action")?.GetComponent<TMP_Text>();
        returnButton = FindButton(roleInfo.transform, "Return");
        roleStartButton = FindButton(roleInfo.transform, "Start");
        StretchToParent(roleInfo.transform as RectTransform);
    }

    void CreateRoleInfo(RectTransform canvasTransform)
    {
        roleInfo = new GameObject("RoleInfo", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        roleInfo.layer = titlePanel.layer;
        RectTransform roleInfoTransform = roleInfo.GetComponent<RectTransform>();
        roleInfoTransform.SetParent(canvasTransform, false);
        StretchToParent(roleInfoTransform);
        roleInfo.GetComponent<Image>().color = new Color(0.035f, 0.065f, 0.11f, 0.96f);

        TMP_Text roleSelectHeading = roleSelect.GetComponentInChildren<TMP_Text>(true);
        if (roleSelectHeading == null)
        {
            return;
        }

        roleTitleText = Instantiate(roleSelectHeading, roleInfoTransform);
        roleTitleText.gameObject.name = "Text (TMP)";
        roleTitleText.text = "役割：操作方法";
        roleTitleText.fontSize = 60f;
        roleTitleText.alignment = TextAlignmentOptions.Center;
        roleTitleText.raycastTarget = false;
        SetAnchors(roleTitleText.rectTransform, 0.08f, 0.74f, 0.92f, 0.92f);

        actionText = Instantiate(roleSelectHeading, roleInfoTransform);
        actionText.gameObject.name = "Action";
        actionText.text = string.Empty;
        actionText.fontSize = 36f;
        actionText.alignment = TextAlignmentOptions.TopLeft;
        actionText.textWrappingMode = TextWrappingModes.Normal;
        actionText.overflowMode = TextOverflowModes.Overflow;
        actionText.lineSpacing = 8f;
        actionText.paragraphSpacing = 16f;
        actionText.raycastTarget = false;
        SetAnchors(actionText.rectTransform, 0.12f, 0.29f, 0.88f, 0.73f);

        returnButton = CloneButton(titleStartButton, roleInfoTransform, "Return", "戻る");
        roleStartButton = CloneButton(titleStartButton, roleInfoTransform, "Start", "スタート");

        SetAnchors(returnButton.transform as RectTransform, 0.16f, 0.09f, 0.46f, 0.22f);
        SetAnchors(roleStartButton.transform as RectTransform, 0.54f, 0.09f, 0.84f, 0.22f);

        roleInfoTransform.SetAsLastSibling();
        roleInfo.SetActive(false);
    }

    static Button CloneButton(Button source, Transform parent, string objectName, string label)
    {
        Button clone = Instantiate(source, parent);
        clone.gameObject.name = objectName;
        clone.gameObject.SetActive(true);
        clone.onClick = new Button.ButtonClickedEvent();

        TMP_Text text = clone.GetComponentInChildren<TMP_Text>(true);
        if (text != null)
        {
            text.text = label;
        }

        return clone;
    }

    static void ConfigureButton(Button button, string objectName, string label, float fontSize)
    {
        if (button == null)
        {
            return;
        }

        button.gameObject.name = objectName;
        button.gameObject.SetActive(true);
        button.enabled = true;
        button.interactable = true;
        button.onClick = new Button.ButtonClickedEvent();
        SetButtonLabel(button, label, fontSize);
    }

    static void SetButtonLabel(Button button, string label, float fontSize)
    {
        if (button == null)
        {
            return;
        }

        TMP_Text text = button.GetComponentInChildren<TMP_Text>(true);
        if (text == null)
        {
            return;
        }

        text.text = label;
        if (fontSize > 0f)
        {
            text.fontSize = fontSize;
        }
        text.textWrappingMode = TextWrappingModes.Normal;
        text.overflowMode = TextOverflowModes.Ellipsis;
    }

    static void AppendButtonLabel(Button button, string suffix)
    {
        TMP_Text text = button != null ? button.GetComponentInChildren<TMP_Text>(true) : null;
        if (text != null && !text.text.EndsWith(suffix, System.StringComparison.Ordinal))
        {
            text.text += suffix;
        }
    }

    static void SetButtonAction(Button button, UnityAction action)
    {
        if (button == null)
        {
            return;
        }

        // 新しいイベントへ差し替え、シーンに残ったPersistent Listenerも含めて一本化する。
        button.onClick = new Button.ButtonClickedEvent();
        button.onClick.AddListener(action);
    }

    static string GetRoleName(TrainingRole role)
    {
        switch (role)
        {
            case TrainingRole.Report:
                return ReportRoleName;
            case TrainingRole.Fireman:
                return FiremanRoleName;
            case TrainingRole.Escort:
                return EscortRoleName;
            default:
                return string.Empty;
        }
    }

    static string GetRoleAction(TrainingRole role)
    {
        switch (role)
        {
            case TrainingRole.Report:
                return ReportAction;
            case TrainingRole.Fireman:
                return FiremanAction;
            case TrainingRole.Escort:
                return EscortAction;
            default:
                return string.Empty;
        }
    }

    void UpdateMultiplayerRoleButtons()
    {
        SetButtonLabel(reportButton, ReportRoleName, 38f);
        SetButtonLabel(firemanButton, FiremanRoleName, 38f);
        SetButtonLabel(escortButton, EscortRoleName, 38f);

        bool isNetworkRoleSelection = SelectedMultiplayerRole != MultiplayerRole.None &&
                                      multiplayerSession != null &&
                                      multiplayerSession.IsSessionActive;
        if (!isNetworkRoleSelection)
        {
            reportButton.interactable = true;
            firemanButton.interactable = true;
            escortButton.interactable = true;
            if (roleSelectHeadingText != null)
            {
                roleSelectHeadingText.text = "役割を選択";
            }
            return;
        }

        TrainingRole localRole = multiplayerSession.LocalRole;
        ConfigureRoleChoiceButton(reportButton, TrainingRole.Report, localRole);
        ConfigureRoleChoiceButton(firemanButton, TrainingRole.Fireman, localRole);
        ConfigureRoleChoiceButton(escortButton, TrainingRole.Escort, localRole);
        if (roleSelectHeadingText != null)
        {
            roleSelectHeadingText.text = string.IsNullOrWhiteSpace(roleSelectionStatus)
                ? "役割を選択"
                : "役割を選択\n" + roleSelectionStatus;
            roleSelectHeadingText.fontSize = 44f;
        }
    }

    void ConfigureRoleChoiceButton(Button button, TrainingRole role, TrainingRole localRole)
    {
        bool selectedByLocal = localRole == role;
        bool available = selectedByLocal || multiplayerSession.IsRoleAvailable(role);
        button.interactable = available;
        string suffix = selectedByLocal
            ? "（自分が選択中）"
            : available ? string.Empty : "（選択済み）";
        SetButtonLabel(button, GetRoleName(role) + suffix, 34f);
    }

    Button GetFirstAvailableRoleButton()
    {
        if (reportButton != null && reportButton.interactable)
        {
            return reportButton;
        }
        if (firemanButton != null && firemanButton.interactable)
        {
            return firemanButton;
        }
        if (escortButton != null && escortButton.interactable)
        {
            return escortButton;
        }
        return roleSelectReturnButton;
    }

    static TMP_Text FindPanelHeading(GameObject panel)
    {
        Transform column = panel != null ? FindChild(panel.transform, "Column") : null;
        if (column == null)
        {
            return null;
        }

        for (int i = 0; i < column.childCount; i++)
        {
            TMP_Text text = column.GetChild(i).GetComponent<TMP_Text>();
            if (text != null)
            {
                return text;
            }
        }
        return null;
    }

    GameObject FindSceneObject(string objectName)
    {
        foreach (GameObject root in gameObject.scene.GetRootGameObjects())
        {
            Transform match = FindChild(root.transform, objectName);
            if (match != null)
            {
                return match.gameObject;
            }
        }

        return null;
    }

    static Button FindButton(Transform root, string objectName)
    {
        Transform match = FindChild(root, objectName);
        return match != null ? match.GetComponent<Button>() : null;
    }

    static Button FindButtonAny(Transform root, params string[] objectNames)
    {
        for (int i = 0; i < objectNames.Length; i++)
        {
            Button button = FindButton(root, objectNames[i]);
            if (button != null)
            {
                return button;
            }
        }
        return null;
    }

    static Transform FindChild(Transform root, string objectName)
    {
        if (root.name == objectName)
        {
            return root;
        }

        foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
        {
            if (child.name == objectName)
            {
                return child;
            }
        }

        return null;
    }

    static void StretchToParent(RectTransform rectTransform)
    {
        if (rectTransform == null)
        {
            return;
        }

        rectTransform.anchorMin = Vector2.zero;
        rectTransform.anchorMax = Vector2.one;
        rectTransform.anchoredPosition = Vector2.zero;
        rectTransform.sizeDelta = Vector2.zero;
        rectTransform.localScale = Vector3.one;
    }

    static void SetAnchors(RectTransform rectTransform, float minX, float minY, float maxX, float maxY)
    {
        rectTransform.anchorMin = new Vector2(minX, minY);
        rectTransform.anchorMax = new Vector2(maxX, maxY);
        rectTransform.anchoredPosition = Vector2.zero;
        rectTransform.sizeDelta = Vector2.zero;
        rectTransform.localScale = Vector3.one;
    }

    static void SelectButton(Button button)
    {
        if (button == null || EventSystem.current == null)
        {
            return;
        }

        EventSystem.current.SetSelectedGameObject(button.gameObject);
    }
}
