using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using VRTraining.MVP;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Gameシーンに配置済みのUIforRecon／UIforPracticeを制御する。
/// 既存階層を名前で接続し、リザルトの詳細スクロール領域だけを実行時に構築する。
/// </summary>
public sealed class GameSceneUIController : MonoBehaviour
{
    const string GameSceneName = "Game";
    const string DefaultTitleSceneName = "Title";
    const float TrainingTextScale = 0.25f;
    const float ResultTextScale = 0.7f;
    const float ResultScrollbarWidth = 28f;
    const float ResultScrollbarSpacing = 12f;

    [SerializeField] string titleSceneName = DefaultTitleSceneName;
    [SerializeField, Min(0.1f)] float exitArrivalDistance = 2.5f;
    [SerializeField, Min(0.1f)] float statusRefreshInterval = 0.5f;

    public GameObject UIforPractice => practicePanel;
    public GameObject UIforRecon => reconPanel;
    public GameObject UIforResult => resultPanel;
    public GameObject UIforScenarioBuild => scenarioBuildPanel;
    public GameObject UIforReconPause => reconPausePanel;
    public TMP_Text Situation => situationText;
    public TMP_Text ToDo => toDoText;
    public TMP_Text TimeDisplay => timeDisplayText;
    public bool IsReconMode => currentMode == TitleSceneController.GameMode.Recon;
    public bool IsReconPaused => pausedByReconMenu;
    public bool IsSpectating => spectating;

    readonly List<Transform> exits = new List<Transform>();
    readonly List<Behaviour> reconPausedPlayerControls = new List<Behaviour>();
    readonly List<Behaviour> spectatorSuspendedControls = new List<Behaviour>();
    readonly TMP_Text[] resultScoreTexts = new TMP_Text[4];

    GameObject practicePanel;
    GameObject reconPanel;
    GameObject resultPanel;
    GameObject scenarioBuildPanel;
    GameObject reconPausePanel;
    GameObject keypadPanel;
    GameObject dialogueRoot;
    TMP_Text situationText;
    TMP_Text toDoText;
    TMP_Text timeDisplayText;
    TMP_Text resultTitleText;
    Button titleButton;
    Button replayButton;
    Button reconContinueButton;
    Button reconAbortButton;
    RectTransform resultDetailsContent;
    Transform player;
    Camera playerCamera;
    PlayerExtinguisherController playerExtinguisher;
    OfficialTrainingSessionTracker trainingTracker;
    SpectatorCameraController spectatorCamera;
    TitleSceneController.GameMode currentMode;
    float trainingStartedAt;
    float nextStatusRefreshAt;
    float nextExitSearchAt;
    float timeScaleBeforeResult = 1f;
    float timeScaleBeforeReconPause = 1f;
    int lastDisplayedSecond = -1;
    bool observedFire;
    bool fireDiscovered;
    bool resultDisplayed;
    bool pausedByResult;
    bool pausedByReconMenu;
    bool returningToTitle;
    bool warnedMissingExit;
    bool initialized;
    bool networkExitNotified;
    bool spectating;
    bool warnedMissingSpectatorCamera;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetSceneHook()
    {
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
        if (!scene.IsValid() || scene.name != GameSceneName)
        {
            return;
        }

        if (TitleSceneController.SelectedGameMode == TitleSceneController.GameMode.Practice)
        {
            ScenarioPracticeLoader.ApplyIfNeeded(scene);
        }
        else if (TitleSceneController.SelectedGameMode == TitleSceneController.GameMode.ScenarioBuild)
        {
            ScenarioBuildController.EnsureForScene(scene, loadMode);
        }

        foreach (GameObject root in scene.GetRootGameObjects())
        {
            GameSceneUIController existing =
                root.GetComponentInChildren<GameSceneUIController>(true);
            if (existing != null)
            {
                existing.Initialize();
                return;
            }
        }

        GameObject host = FindSceneObject(scene, "UIManager");
        if (host == null)
        {
            host = new GameObject(nameof(GameSceneUIController));
            SceneManager.MoveGameObjectToScene(host, scene);
        }

        host.AddComponent<GameSceneUIController>();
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

        if (TitleSceneController.SelectedGameMode == TitleSceneController.GameMode.Practice)
        {
            ScenarioPracticeLoader.ApplyIfNeeded(gameObject.scene);
        }
        TrainingCommunicationState.EnsureForScene(gameObject.scene);

        practicePanel = FindSceneObject(gameObject.scene, "UIforPractice");
        reconPanel = FindSceneObject(gameObject.scene, "UIforRecon");
        resultPanel = FindSceneObject(gameObject.scene, "UIforResult");
        scenarioBuildPanel = FindSceneObject(gameObject.scene, "UIforScenarioBuild");
        keypadPanel = FindSceneObject(gameObject.scene, "KeypadPanel");
        dialogueRoot = FindSceneObject(gameObject.scene, "DialogueRoot");

        currentMode = TitleSceneController.SelectedGameMode;
        if (IsDedicatedServerSession())
        {
            // 管理PCは訓練参加者ではない。参加者向けHUDやリザルトを残すと、
            // DedicatedServerMonitor と重なり、入力も旧UI側に奪われる。
            HideTraineeUiForDedicatedServer();
            initialized = true;
            enabled = false;
            return;
        }

        if (currentMode == TitleSceneController.GameMode.ScenarioBuild)
        {
            SetPanelActive(practicePanel, false);
            SetPanelActive(reconPanel, false);
            SetPanelActive(resultPanel, false);
            SetPanelActive(keypadPanel, false);
            SetPanelActive(dialogueRoot, false);
            ScenarioBuildController.EnsureForScene(gameObject.scene);
            initialized = true;
            enabled = false;
            return;
        }

        if (resultPanel != null)
        {
            // シーン上でアクティブに保存されていても、訓練終了までは表示しない。
            resultPanel.SetActive(false);
        }

        if (practicePanel == null || reconPanel == null || resultPanel == null)
        {
            Debug.LogError(
                "GameSceneUIController: UIforPractice、UIforRecon、UIforResultのいずれかが見つかりません。",
                this);
            enabled = false;
            return;
        }

        situationText = FindText(practicePanel.transform, "Situation");
        toDoText = FindText(practicePanel.transform, "ToDo");
        timeDisplayText = FindText(practicePanel.transform, "TimeDisplay");
        resultTitleText = FindText(resultPanel.transform, "Title") ??
                          FindText(resultPanel.transform, "TItle");
        titleButton = FindButton(resultPanel.transform, "TitleButton");

        bool missingResultScore = false;
        for (int index = 0; index < resultScoreTexts.Length; index++)
        {
            resultScoreTexts[index] = FindText(resultPanel.transform, "Score" + (index + 1));
            missingResultScore |= resultScoreTexts[index] == null;
        }

        if (situationText == null || toDoText == null || timeDisplayText == null ||
            resultTitleText == null || titleButton == null || missingResultScore)
        {
            Debug.LogError(
                "GameSceneUIController: 訓練UIまたはリザルトUIに必要な部品が見つかりません。",
                this);
            enabled = false;
            return;
        }

        ConfigurePracticeTodoLayout();
        ConfigureTrainingTextSize();
        ConfigureResultLayout();
        ConfigureReplayControl();
        ConfigureResultTextSize();

        Canvas canvas = practicePanel.GetComponentInParent<Canvas>(true);
        if (canvas != null)
        {
            // 保存時にゼロになっているCanvasスケールを表示可能な値へ戻す。
            canvas.transform.localScale = Vector3.one;

            if (currentMode == TitleSceneController.GameMode.Recon)
            {
                ConfigureReconPauseMenu(canvas);
            }
        }

        if (currentMode == TitleSceneController.GameMode.None)
        {
            // Gameシーンを直接再生した場合は訓練UIを表示する。
            currentMode = TitleSceneController.GameMode.Practice;
        }

        practicePanel.SetActive(currentMode == TitleSceneController.GameMode.Practice);
        reconPanel.SetActive(currentMode == TitleSceneController.GameMode.Recon);
        resultPanel.SetActive(false);
        SetPanelActive(scenarioBuildPanel, false);

        titleButton.onClick.RemoveListener(ReturnToTitle);
        titleButton.onClick.AddListener(ReturnToTitle);

        player = ScenarioSceneCatalog.FindPlayerObject(gameObject.scene)?.transform;
        playerCamera = FindPlayerCamera(player);
        playerExtinguisher = player != null
            ? player.GetComponentInChildren<PlayerExtinguisherController>(true)
            : null;
        CacheExits();

        if (currentMode == TitleSceneController.GameMode.Recon)
        {
            HideReportingUi();
        }

        trainingStartedAt = Time.unscaledTime;
        if (currentMode == TitleSceneController.GameMode.Practice)
        {
            trainingTracker = GetComponent<OfficialTrainingSessionTracker>();
            if (trainingTracker == null)
            {
                trainingTracker = gameObject.AddComponent<OfficialTrainingSessionTracker>();
            }
            trainingTracker.Initialize(gameObject.scene, player);
        }
        nextStatusRefreshAt = trainingStartedAt + statusRefreshInterval;
        nextExitSearchAt = trainingStartedAt + 1f;
        initialized = true;

        if (currentMode == TitleSceneController.GameMode.Practice)
        {
            RefreshPracticeDisplay();
            RefreshTimeDisplay();
        }
    }

    static void SetPanelActive(GameObject panel, bool active)
    {
        if (panel != null)
        {
            panel.SetActive(active);
        }
    }

    static bool IsDedicatedServerSession()
    {
        return LanMultiplayerSession.HasInstance &&
               LanMultiplayerSession.Instance.IsSessionActive &&
               LanMultiplayerSession.Instance.IsDedicatedServer;
    }

    /// <summary>
    /// PC管理サーバーでは参加者向けの旧UIを表示しない。
    /// GameMultiplayerController からも呼べるようにし、シーン初期化順に依存させない。
    /// </summary>
    public void HideTraineeUiForDedicatedServer()
    {
        practicePanel ??= FindSceneObject(gameObject.scene, "UIforPractice");
        reconPanel ??= FindSceneObject(gameObject.scene, "UIforRecon");
        resultPanel ??= FindSceneObject(gameObject.scene, "UIforResult");
        scenarioBuildPanel ??= FindSceneObject(gameObject.scene, "UIforScenarioBuild");
        reconPausePanel ??= FindSceneObject(gameObject.scene, "UIforReconPause");
        keypadPanel ??= FindSceneObject(gameObject.scene, "KeypadPanel");
        dialogueRoot ??= FindSceneObject(gameObject.scene, "DialogueRoot");

        SetPanelActive(practicePanel, false);
        SetPanelActive(reconPanel, false);
        SetPanelActive(resultPanel, false);
        SetPanelActive(scenarioBuildPanel, false);
        SetPanelActive(reconPausePanel, false);
        SetPanelActive(keypadPanel, false);
        SetPanelActive(dialogueRoot, false);
    }

    void ConfigurePracticeTodoLayout()
    {
        RectTransform rect = toDoText.rectTransform;
        float height = Mathf.Max(rect.sizeDelta.y, 420f);
        float top = rect.anchoredPosition.y + rect.sizeDelta.y * (1f - rect.pivot.y);
        Vector2 size = rect.sizeDelta;
        size.y = height;
        rect.sizeDelta = size;
        Vector2 position = rect.anchoredPosition;
        position.y = top - height * (1f - rect.pivot.y);
        rect.anchoredPosition = position;

        toDoText.enableAutoSizing = true;
        toDoText.fontSizeMin = 34f;
        toDoText.fontSizeMax = 100f;
    }

    void ConfigureTrainingTextSize()
    {
        ScaleTextInPanel(practicePanel, TrainingTextScale);
        ScaleTextInPanel(reconPanel, TrainingTextScale);
    }

    void ConfigureResultTextSize()
    {
        ScaleTextInPanel(resultPanel, ResultTextScale);
    }

    static void ScaleTextInPanel(GameObject panel, float scale)
    {
        if (panel == null)
        {
            return;
        }

        TMP_Text[] texts = panel.GetComponentsInChildren<TMP_Text>(true);
        foreach (TMP_Text text in texts)
        {
            text.fontSize *= scale;
            text.fontSizeMin *= scale;
            text.fontSizeMax *= scale;
        }
    }

    void Update()
    {
        if (!initialized || returningToTitle)
        {
            return;
        }

        if (currentMode == TitleSceneController.GameMode.Recon)
        {
            if (WasPauseMenuPressed())
            {
                if (pausedByReconMenu)
                {
                    CloseReconPauseMenu();
                }
                else
                {
                    OpenReconPauseMenu();
                }
                return;
            }

            if (pausedByReconMenu)
            {
                HideReportingUi();
                return;
            }

            UpdateReconMode();
            return;
        }

        if (resultDisplayed)
        {
            HideReportingUi();
            RefreshReplayControl();
            return;
        }

        if (spectating)
        {
            // 避難済みなので自分の訓練操作は行わない。残りの参加者の進行だけを映し続ける。
            HideReportingUi();
            if (GameMultiplayerController.IsActive &&
                GameMultiplayerController.Instance.IsTrainingFinished)
            {
                ShowPracticeResult();
                return;
            }

            RefreshTimeDisplay();
            if (Time.unscaledTime >= nextStatusRefreshAt)
            {
                RefreshPracticeDisplay();
                nextStatusRefreshAt = Time.unscaledTime + statusRefreshInterval;
            }
            return;
        }

        if ((TitleSceneController.SelectedRole == TitleSceneController.TrainingRole.Report ||
             TitleSceneController.SelectedRole == TitleSceneController.TrainingRole.Fireman) &&
            !fireDiscovered && WasFireConfirmationPressed())
        {
            if (TryConfirmVisibleFire())
            {
                RefreshPracticeDisplay();
            }
            else
            {
                Debug.LogWarning(
                    "確認入力を検出しましたが、照準の先に確認可能な炎がありません。",
                    this);
            }
        }

        if (GameMultiplayerController.IsActive)
        {
            if (GameMultiplayerController.Instance.IsTrainingFinished)
            {
                ShowPracticeResult();
                return;
            }

            if (!networkExitNotified && HasPlayerReachedExit())
            {
                networkExitNotified = GameMultiplayerController.TryNotifyLocalExit();
            }

            // 到達をHostが確定してから移行する。到達通知を取りこぼしても、
            // Hostの出口状態が届いた時点で観戦モードに入る。
            if (GameMultiplayerController.IsLocalMemberExited)
            {
                EnterSpectatorMode();
                return;
            }
        }
        else if (HasPlayerReachedExit())
        {
            ShowPracticeResult();
            return;
        }

        RefreshTimeDisplay();
        if (Time.unscaledTime >= nextStatusRefreshAt)
        {
            RefreshPracticeDisplay();
            nextStatusRefreshAt = Time.unscaledTime + statusRefreshInterval;
        }
    }

    void UpdateReconMode()
    {
        // Reconでは通報操作を行わないため、通報UIが他の入力から
        // 再表示されても同じフレーム内に非表示へ戻す。
        HideReportingUi();

        if (GameMultiplayerController.IsActive)
        {
            if (GameMultiplayerController.Instance.IsTrainingFinished)
            {
                ReturnToTitle();
            }
            else
            {
                if (!networkExitNotified && HasPlayerReachedExit())
                {
                    networkExitNotified = GameMultiplayerController.TryNotifyLocalExit();
                }

                if (GameMultiplayerController.IsLocalMemberExited)
                {
                    EnterSpectatorMode();
                }
            }
        }
        else if (HasPlayerReachedExit())
        {
            ReturnToTitle();
        }
    }

    bool HasPlayerReachedExit()
    {
        if (player == null)
        {
            player = FindSceneObject(gameObject.scene, "Player")?.transform;
            if (player == null)
            {
                return false;
            }
        }

        if (exits.Count == 0 && Time.unscaledTime >= nextExitSearchAt)
        {
            CacheExits();
            nextExitSearchAt = Time.unscaledTime + 1f;
        }

        float arrivalDistanceSquared = exitArrivalDistance * exitArrivalDistance;
        for (int index = exits.Count - 1; index >= 0; index--)
        {
            Transform exit = exits[index];
            if (exit == null || !exit.gameObject.activeInHierarchy)
            {
                exits.RemoveAt(index);
                continue;
            }

            Vector3 distance = exit.position - player.position;
            if (distance.sqrMagnitude <= arrivalDistanceSquared)
            {
                return true;
            }
        }

        return false;
    }

    void ShowPracticeResult()
    {
        if (resultDisplayed || currentMode != TitleSceneController.GameMode.Practice)
        {
            return;
        }

        // リザルト表示中に操作が復活しないよう、観戦中に止めた操作はそのままにする。
        ExitSpectatorMode(false);
        resultDisplayed = true;
        float elapsedSeconds = GetElapsedTime();
        bool synchronizedCallCompleted = GameMultiplayerController.IsActive &&
                                         GameMultiplayerController.Instance.IsReportCompleted;
        bool playerEvacuated = HasPlayerReachedExit();
        OfficialTrainingObservation observation = trainingTracker != null
            ? trainingTracker.Capture(
                ToOfficialRole(TitleSceneController.SelectedRole),
                elapsedSeconds,
                playerEvacuated,
                synchronizedCallCompleted)
            : CreateFallbackObservation(elapsedSeconds, playerEvacuated);
        OfficialTrainingResult evaluation = OfficialTrainingEvaluator.Evaluate(observation);

        PauseForResult();
        resultTitleText.text = BuildResultTitle(evaluation);

        for (int index = 0; index < resultScoreTexts.Length; index++)
        {
            OfficialScoreSection section = evaluation.Sections[index];
            resultScoreTexts[index].text = BuildResultSectionText(
                section,
                index == resultScoreTexts.Length - 1);
        }

        practicePanel.SetActive(false);
        reconPanel.SetActive(false);
        HideReportingUi();

        // 既存Canvas内で最前面にし、タイトルへ戻るボタンを操作可能にする。
        resultPanel.transform.SetAsLastSibling();
        resultPanel.SetActive(true);
        RefreshResultLayout();

        if (player != null)
        {
            PlayerMovement playerMovement = player.GetComponent<PlayerMovement>();
            if (playerMovement != null)
            {
                playerMovement.enabled = false;
            }

            MouseLook mouseLook = player.GetComponentInChildren<MouseLook>(true);
            if (mouseLook != null)
            {
                mouseLook.enabled = false;
            }
        }

        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        titleButton.Select();
        RefreshReplayControl();
    }

    void ConfigureReplayControl()
    {
        if (!GameMultiplayerController.IsActive || titleButton == null)
        {
            return;
        }

        replayButton = Instantiate(titleButton, titleButton.transform.parent);
        replayButton.gameObject.name = "ReplayButton";
        replayButton.onClick = new Button.ButtonClickedEvent();
        replayButton.onClick.AddListener(RequestReplay);

        RectTransform titleRect = titleButton.transform as RectTransform;
        RectTransform replayRect = replayButton.transform as RectTransform;
        titleRect.anchorMin = new Vector2(0.12f, 0.035f);
        titleRect.anchorMax = new Vector2(0.40f, 0.12f);
        replayRect.anchorMin = new Vector2(0.44f, 0.035f);
        replayRect.anchorMax = new Vector2(0.88f, 0.12f);
        titleRect.offsetMin = titleRect.offsetMax = Vector2.zero;
        replayRect.offsetMin = replayRect.offsetMax = Vector2.zero;
        RefreshReplayControl();
    }

    void RequestReplay()
    {
        if (GameMultiplayerController.TryRequestReplay())
        {
            RefreshReplayControl();
        }
    }

    void RefreshReplayControl()
    {
        if (replayButton == null || !GameMultiplayerController.IsActive)
        {
            return;
        }

        GameMultiplayerController network = GameMultiplayerController.Instance;
        TMP_Text label = replayButton.GetComponentInChildren<TMP_Text>(true);
        if (network.IsHost)
        {
            replayButton.interactable = false;
            if (label != null)
            {
                label.text = "再訓練の同意 " + network.ReplayReadyCount + "/" + network.ParticipantCount;
            }
            return;
        }

        replayButton.interactable = !network.IsLocalReplayReady;
        if (label != null)
        {
            label.text = network.IsLocalReplayReady
                ? "同意済み（全員の回答待ち）"
                : "同じメンバーでもう一度訓練する";
            label.enableAutoSizing = true;
            label.fontSizeMin = 18f;
            label.fontSizeMax = 34f;
        }
    }

    void PauseForResult()
    {
        if (pausedByResult)
        {
            return;
        }

        timeScaleBeforeResult = Time.timeScale > 0f ? Time.timeScale : 1f;
        Time.timeScale = 0f;
        pausedByResult = true;
    }

    void RestoreTimeScale()
    {
        if (!pausedByResult)
        {
            return;
        }

        Time.timeScale = timeScaleBeforeResult;
        pausedByResult = false;
    }

    void OnDestroy()
    {
        ExitSpectatorMode();
        RestoreReconPauseForDestroy();
        RestoreTimeScale();
    }

    void HideReportingUi()
    {
        if (keypadPanel != null && keypadPanel.activeSelf)
        {
            keypadPanel.SetActive(false);
        }

        if (dialogueRoot != null && dialogueRoot.activeSelf)
        {
            dialogueRoot.SetActive(false);
        }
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
            Debug.LogError("GameSceneUIController: Exitタグが登録されていません。", this);
            Debug.LogException(exception, this);
        }

        if (exits.Count == 0 && !warnedMissingExit)
        {
            warnedMissingExit = true;
            Debug.LogWarning(
                "GameSceneUIController: Exitタグ付きオブジェクトが見つかりません。",
                this);
        }
    }

    void ReturnToTitle()
    {
        if (pausedByReconMenu)
        {
            CloseReconPauseMenu();
        }
        ExitSpectatorMode();

        if (GameMultiplayerController.TryRequestReturnToTitle())
        {
            return;
        }

        returningToTitle = true;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;

        if (!Application.CanStreamedLevelBeLoaded(titleSceneName))
        {
            returningToTitle = false;
            Debug.LogError(
                "GameSceneUIController: TitleシーンがBuild Settingsに登録されていません。",
                this);
            return;
        }

        RestoreTimeScale();
        SceneManager.LoadScene(titleSceneName);
    }

    void ConfigureReconPauseMenu(Canvas canvas)
    {
        reconPausePanel = new GameObject(
            "UIforReconPause",
            typeof(RectTransform),
            typeof(CanvasRenderer),
            typeof(Image));
        reconPausePanel.layer = resultPanel.layer;
        RectTransform panelRect = reconPausePanel.GetComponent<RectTransform>();
        panelRect.SetParent(canvas.transform, false);
        Stretch(panelRect);

        Image sourceBackdrop = resultPanel.GetComponent<Image>();
        Image pauseBackdrop = reconPausePanel.GetComponent<Image>();
        if (sourceBackdrop != null)
        {
            pauseBackdrop.material = sourceBackdrop.material;
            pauseBackdrop.sprite = sourceBackdrop.sprite;
            pauseBackdrop.type = sourceBackdrop.type;
            pauseBackdrop.preserveAspect = sourceBackdrop.preserveAspect;
            pauseBackdrop.color = sourceBackdrop.color;
        }
        else
        {
            pauseBackdrop.color = new Color(0f, 0f, 0f, 0.7f);
        }
        pauseBackdrop.raycastTarget = true;

        TMP_Text pauseTitle = Instantiate(resultTitleText, reconPausePanel.transform);
        pauseTitle.gameObject.name = "PauseTitle";
        pauseTitle.gameObject.SetActive(true);
        pauseTitle.text = "訓練を一時停止中";
        pauseTitle.alignment = TextAlignmentOptions.Center;
        pauseTitle.enableAutoSizing = true;
        pauseTitle.fontSizeMin = 36f;
        pauseTitle.fontSizeMax = 80f;
        LayoutAnchoredRect(
            pauseTitle.rectTransform,
            new Vector2(0.20f, 0.64f),
            new Vector2(0.80f, 0.79f));

        reconContinueButton = CreateReconPauseButton(
            "ContinueButton",
            "訓練を続ける",
            new Vector2(0.36f, 0.43f),
            new Vector2(0.64f, 0.54f),
            CloseReconPauseMenu);
        reconAbortButton = CreateReconPauseButton(
            "AbortButton",
            "訓練を中断する",
            new Vector2(0.36f, 0.27f),
            new Vector2(0.64f, 0.38f),
            AbortReconTraining);

        Navigation continueNavigation = reconContinueButton.navigation;
        continueNavigation.mode = Navigation.Mode.Explicit;
        continueNavigation.selectOnUp = reconAbortButton;
        continueNavigation.selectOnDown = reconAbortButton;
        reconContinueButton.navigation = continueNavigation;

        Navigation abortNavigation = reconAbortButton.navigation;
        abortNavigation.mode = Navigation.Mode.Explicit;
        abortNavigation.selectOnUp = reconContinueButton;
        abortNavigation.selectOnDown = reconContinueButton;
        reconAbortButton.navigation = abortNavigation;

        reconPausePanel.SetActive(false);
    }

    Button CreateReconPauseButton(
        string objectName,
        string label,
        Vector2 anchorMin,
        Vector2 anchorMax,
        UnityEngine.Events.UnityAction action)
    {
        Button button = Instantiate(titleButton, reconPausePanel.transform);
        button.gameObject.name = objectName;
        button.gameObject.SetActive(true);
        button.onClick = new Button.ButtonClickedEvent();
        button.onClick.AddListener(action);
        LayoutAnchoredRect(button.transform as RectTransform, anchorMin, anchorMax);

        TMP_Text labelText = button.GetComponentInChildren<TMP_Text>(true);
        if (labelText != null)
        {
            labelText.text = label;
            labelText.alignment = TextAlignmentOptions.Center;
            labelText.enableAutoSizing = true;
            labelText.fontSizeMin = 28f;
            labelText.fontSizeMax = 64f;
        }
        return button;
    }

    void OpenReconPauseMenu()
    {
        if (pausedByReconMenu || reconPausePanel == null ||
            currentMode != TitleSceneController.GameMode.Recon)
        {
            return;
        }

        timeScaleBeforeReconPause = Time.timeScale > 0f ? Time.timeScale : 1f;
        Time.timeScale = 0f;
        pausedByReconMenu = true;
        if (spectatorCamera != null)
        {
            spectatorCamera.enabled = false;
        }
        SuspendReconPlayerControls();
        HideReportingUi();

        reconPausePanel.transform.SetAsLastSibling();
        reconPausePanel.SetActive(true);
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        reconContinueButton.Select();
    }

    void CloseReconPauseMenu()
    {
        if (!pausedByReconMenu)
        {
            return;
        }

        Time.timeScale = timeScaleBeforeReconPause;
        pausedByReconMenu = false;
        if (reconPausePanel != null)
        {
            reconPausePanel.SetActive(false);
        }
        RestoreReconPlayerControls();
        if (spectatorCamera != null)
        {
            spectatorCamera.enabled = true;
        }
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
    }

    void AbortReconTraining()
    {
        CloseReconPauseMenu();
        ReturnToTitle();
    }

    /// <summary>
    /// 出口へ到達したプレイヤーを観戦モードへ移す。プレイヤー本体は出口に残し、
    /// 複製した自由飛行カメラで残りの参加者の訓練を見られるようにする。
    /// </summary>
    void EnterSpectatorMode()
    {
        if (spectating)
        {
            return;
        }

        if (GameMultiplayerController.IsActive &&
            !GameMultiplayerController.Instance.IsHost)
        {
            // VR参加者は他プレイヤーの視点へ切り替えない。出口到達時の自分の
            // HMD視点を保ったまま操作だけを止め、全員の終了を待つ。
            spectating = true;
            SuspendSpectatorPlayerControls();
            HideReportingUi();
            RefreshPracticeDisplay();
            return;
        }

        if (player == null)
        {
            player = ScenarioSceneCatalog.FindPlayerObject(gameObject.scene)?.transform;
        }
        if (playerCamera == null)
        {
            playerCamera = FindPlayerCamera(player);
        }
        if (player == null || playerCamera == null)
        {
            if (!warnedMissingSpectatorCamera)
            {
                warnedMissingSpectatorCamera = true;
                Debug.LogWarning(
                    "GameSceneUIController: 観戦モード用のカメラが見つかりません。",
                    this);
            }
            return;
        }

        spectatorCamera = SpectatorCameraController.CreateFrom(playerCamera);
        if (spectatorCamera == null)
        {
            return;
        }

        spectating = true;

        // 施設から持ち出さないよう、出口で消火器を置く。
        if (playerExtinguisher == null)
        {
            playerExtinguisher = player.GetComponentInChildren<PlayerExtinguisherController>(true);
        }
        if (playerExtinguisher != null && playerExtinguisher.HeldExtinguisher != null)
        {
            playerExtinguisher.DropExtinguisher();
        }

        SuspendSpectatorPlayerControls();

        // プレイヤー側のカメラと音声は観戦カメラへ譲る。
        // VR では同じカメラ（HMD）を使い続けるので無効化しない。
        if (!spectatorCamera.UsesSourceCamera)
        {
            playerCamera.enabled = false;
            AudioListener playerListener = playerCamera.GetComponent<AudioListener>();
            if (playerListener != null)
            {
                playerListener.enabled = false;
            }
        }

        HideReportingUi();
        RefreshPracticeDisplay();
    }

    void ExitSpectatorMode(bool restorePlayerControls = true)
    {
        if (!spectating)
        {
            return;
        }

        spectating = false;
        if (spectatorCamera != null)
        {
            spectatorCamera.Release();
            spectatorCamera = null;
        }

        if (playerCamera != null)
        {
            playerCamera.enabled = true;
            AudioListener playerListener = playerCamera.GetComponent<AudioListener>();
            if (playerListener != null)
            {
                playerListener.enabled = true;
            }
        }

        if (restorePlayerControls)
        {
            RestoreSpectatorPlayerControls();
        }
        else
        {
            spectatorSuspendedControls.Clear();
        }
    }

    void SuspendSpectatorPlayerControls()
    {
        spectatorSuspendedControls.Clear();
        if (player == null)
        {
            return;
        }

        DisableForSpectator(player.GetComponent<PlayerMovement>());
        DisableForSpectator(player.GetComponentInChildren<MouseLook>(true));
        DisableForSpectator(player.GetComponent<PlayerCustomerCommand>());
        DisableForSpectator(player.GetComponent<PlayerExtinguisherController>());
    }

    void DisableForSpectator(Behaviour behaviour)
    {
        if (behaviour == null || !behaviour.enabled)
        {
            return;
        }

        behaviour.enabled = false;
        spectatorSuspendedControls.Add(behaviour);
    }

    void RestoreSpectatorPlayerControls()
    {
        for (int i = 0; i < spectatorSuspendedControls.Count; i++)
        {
            Behaviour behaviour = spectatorSuspendedControls[i];
            if (behaviour != null)
            {
                behaviour.enabled = true;
            }
        }
        spectatorSuspendedControls.Clear();
    }

    void SuspendReconPlayerControls()
    {
        reconPausedPlayerControls.Clear();
        if (player == null)
        {
            player = ScenarioSceneCatalog.FindPlayerObject(gameObject.scene)?.transform;
        }
        if (player == null)
        {
            return;
        }

        DisableForReconPause(player.GetComponent<PlayerMovement>());
        DisableForReconPause(player.GetComponentInChildren<MouseLook>(true));
        DisableForReconPause(player.GetComponent<PlayerCustomerCommand>());
        DisableForReconPause(player.GetComponent<PlayerExtinguisherController>());
    }

    void DisableForReconPause(Behaviour behaviour)
    {
        if (behaviour == null || !behaviour.enabled)
        {
            return;
        }

        behaviour.enabled = false;
        reconPausedPlayerControls.Add(behaviour);
    }

    void RestoreReconPlayerControls()
    {
        for (int i = 0; i < reconPausedPlayerControls.Count; i++)
        {
            Behaviour behaviour = reconPausedPlayerControls[i];
            if (behaviour != null)
            {
                behaviour.enabled = true;
            }
        }
        reconPausedPlayerControls.Clear();
    }

    void RestoreReconPauseForDestroy()
    {
        if (!pausedByReconMenu)
        {
            return;
        }

        Time.timeScale = timeScaleBeforeReconPause;
        pausedByReconMenu = false;
        RestoreReconPlayerControls();
    }

    void RefreshTimeDisplay()
    {
        float elapsedTime = GetElapsedTime();
        int elapsedSeconds = Mathf.Max(0, Mathf.FloorToInt(elapsedTime));
        if (elapsedSeconds == lastDisplayedSecond)
        {
            return;
        }

        lastDisplayedSecond = elapsedSeconds;
        int minutes = elapsedSeconds / 60;
        int seconds = elapsedSeconds % 60;
        timeDisplayText.text = $"{minutes:00}:{seconds:00}";
    }

    float GetElapsedTime()
    {
        return GameMultiplayerController.IsActive
            ? GameMultiplayerController.Instance.SynchronizedElapsedTime
            : Mathf.Max(0f, Time.unscaledTime - trainingStartedAt);
    }

    void RefreshPracticeDisplay()
    {
        FireExtinguishable[] fires = Object.FindObjectsByType<FireExtinguishable>(
            FindObjectsInactive.Include);

        int activeFireCount = 0;
        int unextinguishableCount = 0;

        foreach (FireExtinguishable fire in fires)
        {
            if (fire == null || fire.gameObject.scene != gameObject.scene)
            {
                continue;
            }

            if (!fire.gameObject.activeInHierarchy)
            {
                observedFire |= fire.IsExtinguished;
                continue;
            }

            observedFire = true;
            if (fire.IsExtinguished)
            {
                continue;
            }

            activeFireCount++;
            if (fire.IsUnextinguishable)
            {
                unextinguishableCount++;
            }
        }

        bool fireExtinguished = observedFire && activeFireCount == 0;
        if (activeFireCount == 0)
        {
            situationText.text = fireExtinguished
                ? "火災状況：鎮火しました。"
                : "火災状況：火災は確認されていません。";
        }
        else if (unextinguishableCount > 0)
        {
            situationText.text =
                $"火災状況：延焼中（残り{activeFireCount}箇所、消火不能{unextinguishableCount}箇所）";
        }
        else
        {
            situationText.text =
                $"火災状況：火災発生中（残り{activeFireCount}箇所）";
        }

        bool emergencyCallCompleted =
            (trainingTracker != null && trainingTracker.IsEmergencyCallCompleted) ||
            (GameMultiplayerController.IsActive &&
             GameMultiplayerController.Instance.IsReportCompleted);
        if (playerExtinguisher == null && player != null)
        {
            playerExtinguisher = player.GetComponentInChildren<PlayerExtinguisherController>(true);
        }
        bool extinguisherReady =
            playerExtinguisher != null && playerExtinguisher.IsExtinguisherUsable;
        bool reporterSituationShared =
            TrainingCommunicationState.IsReporterSituationShared;
        bool fireOutcomeReported =
            TrainingCommunicationState.IsFireOutcomeReported;
        bool customerFireWarningGiven =
            trainingTracker != null && trainingTracker.HasWarnedCustomers;
        string toDo = spectating
            ? BuildSpectatorToDoText(spectatorCamera != null && spectatorCamera.UsesSourceCamera)
            : BuildToDoText(
                TitleSceneController.SelectedRole,
                activeFireCount,
                unextinguishableCount,
                fireExtinguished,
                emergencyCallCompleted,
                fireDiscovered,
                extinguisherReady,
                reporterSituationShared,
                fireOutcomeReported,
                customerFireWarningGiven,
                VRInput.IsActive);
        if (GameMultiplayerController.IsActive &&
            GameMultiplayerController.Instance.IsTrainingPaused)
        {
            // 一時停止中は時間が止まり移動もできないので、理由と待つことを先頭に出す。
            // （VR では左手の HUD にも同じ文が表示される）
            toDo = BuildMultiplayerPausedNotice(GameMultiplayerController.Instance.PauseReason) +
                   toDo;
        }
        toDoText.text = toDo + BuildSharedSituationText(
            TitleSceneController.SelectedRole,
            reporterSituationShared,
            fireOutcomeReported,
            TrainingCommunicationState.WasExtinguishingSuccessful,
            TrainingCommunicationState.ReporterFireLocation,
            TrainingCommunicationState.ReporterUnavailableExits,
            TrainingCommunicationState.OutcomeFireLocation,
            TrainingCommunicationState.OutcomeUnavailableExits);
    }

    /// <summary>マルチプレイで PC（Host）が訓練を一時停止しているときに ToDo の先頭へ出す案内。</summary>
    static string BuildMultiplayerPausedNotice(string reason)
    {
        string notice = "【訓練は一時停止中です】\nPC側で再開されるまでお待ちください。";
        if (!string.IsNullOrWhiteSpace(reason))
        {
            notice += "\n理由：" + reason;
        }
        return notice + "\n\n";
    }

    /// <param name="vrControls">観戦カメラが XR リグ（コントローラー操作）なら true。</param>
    static string BuildSpectatorToDoText(bool vrControls)
    {
        if (vrControls)
        {
            return "観戦モード\n" +
                   "・避難が完了しました。残りの参加者の訓練を見学できます。\n" +
                   "・左スティック：移動（壁をすり抜けて移動できます）\n" +
                   "・右スティック左右：向きを変える、上下：上昇・下降\n" +
                   "・左グリップを握っている間：加速";
        }

        return "観戦モード\n" +
               "・避難が完了しました。残りの参加者の訓練を見学できます。\n" +
               "・WASD：移動、マウス：視点、Space・E：上昇、左Ctrl・Q：下降\n" +
               "・左Shift：加速（壁をすり抜けて移動できます）";
    }

    bool TryConfirmVisibleFire()
    {
        if (player == null)
        {
            player = ScenarioSceneCatalog.FindPlayerObject(gameObject.scene)?.transform;
        }
        if (playerCamera == null)
        {
            playerCamera = FindPlayerCamera(player);
        }
        if (player == null || playerCamera == null)
        {
            return false;
        }

        FireExtinguishable[] fires = Object.FindObjectsByType<FireExtinguishable>(
            FindObjectsInactive.Include);

        for (int i = 0; i < fires.Length; i++)
        {
            FireExtinguishable fire = fires[i];
            if (fire == null || fire.gameObject.scene != gameObject.scene ||
                !fire.gameObject.activeInHierarchy || fire.IsExtinguished ||
                !FireVisibilityUtility.IsAimedAt(playerCamera, fire, player))
            {
                continue;
            }

            fireDiscovered = true;
            OfficialTrainingSessionTracker.TryRecordFireDiscovered(player, fire);
            string roleName = TitleSceneController.SelectedRole ==
                              TitleSceneController.TrainingRole.Fireman
                ? "消火係"
                : "通報係";
            Debug.Log(roleName + "が炎に照準を合わせ、火災を確認しました。", fire);
            return true;
        }

        return false;
    }

    static Camera FindPlayerCamera(Transform playerRoot)
    {
        if (playerRoot != null)
        {
            Camera[] cameras = playerRoot.GetComponentsInChildren<Camera>(true);
            for (int i = 0; i < cameras.Length; i++)
            {
                if (cameras[i] != null && cameras[i].isActiveAndEnabled)
                {
                    return cameras[i];
                }
            }
            if (cameras.Length > 0)
            {
                return cameras[0];
            }
        }

        Camera mainCamera = Camera.main;
        return mainCamera != null && mainCamera.gameObject.scene.IsValid()
            ? mainCamera
            : null;
    }

    static string BuildToDoText(
        TitleSceneController.TrainingRole role,
        int activeFireCount,
        int unextinguishableCount,
        bool fireExtinguished,
        bool emergencyCallCompleted,
        bool fireDiscovered,
        bool extinguisherReady,
        bool reporterSituationShared,
        bool fireOutcomeReported,
        bool customerFireWarningGiven,
        bool vrControls)
    {
        switch (role)
        {
            case TitleSceneController.TrainingRole.Report:
                if (emergencyCallCompleted)
                {
                    if (!customerFireWarningGiven)
                    {
                        return "ToDo（通報・報告）：Aボタンで周りの客に「" +
                               PlayerCustomerCommand.ReporterFireWarningMessage +
                               "」と伝えてください。";
                    }
                    return "ToDo（通報・報告）：消防への通報が完了しました。避難してください。";
                }
                if (!fireDiscovered)
                {
                    return "ToDo（通報・報告）：炎に照準を合わせて右トリガーで確認してください。";
                }
                if (!reporterSituationShared)
                {
                    return "ToDo（通報・報告）：Xボタンで他の従業員に火災位置と使えない出口を伝えてください。";
                }

                return "ToDo（通報・報告）：電話機に照準を合わせてYボタンで119番通報してください。";

            case TitleSceneController.TrainingRole.Fireman:
                if (!fireDiscovered && !reporterSituationShared)
                {
                    return "ToDo（初期消火）：炎に照準を合わせて右トリガーで確認するか、通報係から火災情報を受けてください。";
                }
                if (unextinguishableCount > 0)
                {
                    return AddExtinguisherStatus(
                        fireOutcomeReported
                            ? "ToDo（初期消火）：避難誘導を開始してください。"
                            : "ToDo（初期消火）：消火を中止し、火災状況と消火失敗を報告してください。",
                        extinguisherReady);
                }
                if (activeFireCount > 0)
                {
                    return AddExtinguisherStatus(
                        "ToDo（初期消火）：消火器を取り、火元へ放射してください。",
                        extinguisherReady);
                }

                return AddExtinguisherStatus(fireExtinguished
                    ? (fireOutcomeReported
                        ? "ToDo（初期消火）：避難誘導を開始してください。"
                        : "ToDo（初期消火）：火元を確認し、消火完了を報告してください。")
                    : "ToDo（初期消火）：消火器の位置を確認してください。",
                    extinguisherReady);

            case TitleSceneController.TrainingRole.Escort:
                if (activeFireCount > 0)
                {
                    return "ToDo（避難誘導）：客へ火災を伝え、安全な出口へ誘導してください。\n" +
                           BuildEscortControlGuide(vrControls);
                }

                return fireExtinguished
                    ? "ToDo（避難誘導）：避難した客の安全を確認してください。"
                    : "ToDo（避難誘導）：客と避難口の位置を確認してください。";

            default:
                return "ToDo：役割が選択されていません。";
        }
    }

    /// <summary>避難誘導の操作案内（半径 5m 以内の客が対象）。</summary>
    /// <param name="vrControls">コントローラーで操作しているなら true。</param>
    static string BuildEscortControlGuide(bool vrControls)
    {
        return vrControls
            ? "・Aボタン：右手のレイで指した方向へ避難させる\n" +
              "・Bボタン：自分について来させる（もう一度押すと解除）"
            : "・Eキー：見ている方向へ避難させる\n" +
              "・Qキー：自分について来させる（もう一度押すと解除）";
    }

    static string AddExtinguisherStatus(string toDo, bool extinguisherReady)
    {
        return extinguisherReady
            ? toDo + "\n消火器：使用可能です"
            : toDo;
    }

    static string BuildSharedSituationText(
        TitleSceneController.TrainingRole role,
        bool reporterSituationShared,
        bool fireOutcomeReported,
        bool extinguishingSuccessful,
        string reporterFireLocation,
        string reporterUnavailableExits,
        string outcomeFireLocation,
        string outcomeUnavailableExits)
    {
        if (role == TitleSceneController.TrainingRole.Fireman &&
            reporterSituationShared)
        {
            return "\n火災位置：" + reporterFireLocation +
                   "\n使えない出口：" + reporterUnavailableExits;
        }
        if (role != TitleSceneController.TrainingRole.Escort &&
            role != TitleSceneController.TrainingRole.Report)
        {
            return string.Empty;
        }
        if (fireOutcomeReported)
        {
            return "\n消火結果：" + (extinguishingSuccessful ? "消火完了" : "消火失敗") +
                   "\n火災位置：" + outcomeFireLocation +
                   "\n使えない出口：" + outcomeUnavailableExits;
        }
        if (role == TitleSceneController.TrainingRole.Escort &&
            reporterSituationShared)
        {
            return "\n火災位置：" + reporterFireLocation +
                   "\n使えない出口：" + reporterUnavailableExits;
        }
        return string.Empty;
    }

    static string GetRoleDisplayName(TitleSceneController.TrainingRole role)
    {
        switch (role)
        {
            case TitleSceneController.TrainingRole.Report:
                return "通報・報告";
            case TitleSceneController.TrainingRole.Fireman:
                return "初期消火";
            case TitleSceneController.TrainingRole.Escort:
                return "避難誘導";
            default:
                return "役割未選択";
        }
    }

    void ConfigureResultLayout()
    {
        LayoutGroup[] existingLayoutGroups = resultPanel.GetComponents<LayoutGroup>();
        for (int i = 0; i < existingLayoutGroups.Length; i++)
        {
            existingLayoutGroups[i].enabled = false;
        }

        RectTransform titleRect = resultTitleText.rectTransform;
        titleRect.anchorMin = new Vector2(0.06f, 0.84f);
        titleRect.anchorMax = new Vector2(0.94f, 0.97f);
        titleRect.offsetMin = Vector2.zero;
        titleRect.offsetMax = Vector2.zero;
        titleRect.localScale = Vector3.one;
        resultTitleText.enableAutoSizing = true;
        resultTitleText.fontSizeMin = 36f;
        resultTitleText.fontSizeMax = 80f;
        resultTitleText.alignment = TextAlignmentOptions.Center;

        RectTransform buttonRect = titleButton.GetComponent<RectTransform>();
        buttonRect.anchorMin = new Vector2(0.38f, 0.035f);
        buttonRect.anchorMax = new Vector2(0.62f, 0.12f);
        buttonRect.offsetMin = Vector2.zero;
        buttonRect.offsetMax = Vector2.zero;
        buttonRect.localScale = Vector3.one;

        GameObject scrollObject = new GameObject(
            "ResultDetails",
            typeof(RectTransform),
            typeof(Image),
            typeof(ScrollRect));
        scrollObject.layer = resultPanel.layer;
        RectTransform scrollRectTransform = scrollObject.GetComponent<RectTransform>();
        scrollRectTransform.SetParent(resultPanel.transform, false);
        scrollRectTransform.anchorMin = new Vector2(0.08f, 0.15f);
        scrollRectTransform.anchorMax = new Vector2(0.92f, 0.82f);
        scrollRectTransform.offsetMin = Vector2.zero;
        scrollRectTransform.offsetMax = Vector2.zero;

        Image scrollRaycastArea = scrollObject.GetComponent<Image>();
        scrollRaycastArea.color = new Color(0f, 0f, 0f, 0.01f);

        GameObject viewportObject = new GameObject(
            "Viewport",
            typeof(RectTransform),
            typeof(RectMask2D));
        viewportObject.layer = resultPanel.layer;
        RectTransform viewportRect = viewportObject.GetComponent<RectTransform>();
        viewportRect.SetParent(scrollRectTransform, false);
        viewportRect.anchorMin = Vector2.zero;
        viewportRect.anchorMax = Vector2.one;
        viewportRect.offsetMin = Vector2.zero;
        viewportRect.offsetMax = new Vector2(
            -(ResultScrollbarWidth + ResultScrollbarSpacing),
            0f);

        GameObject contentObject = new GameObject(
            "Content",
            typeof(RectTransform),
            typeof(VerticalLayoutGroup),
            typeof(ContentSizeFitter));
        contentObject.layer = resultPanel.layer;
        resultDetailsContent = contentObject.GetComponent<RectTransform>();
        resultDetailsContent.SetParent(viewportRect, false);
        resultDetailsContent.anchorMin = new Vector2(0f, 1f);
        resultDetailsContent.anchorMax = new Vector2(1f, 1f);
        resultDetailsContent.pivot = new Vector2(0.5f, 1f);
        resultDetailsContent.anchoredPosition = Vector2.zero;
        resultDetailsContent.sizeDelta = Vector2.zero;

        VerticalLayoutGroup detailsLayout = contentObject.GetComponent<VerticalLayoutGroup>();
        detailsLayout.padding = new RectOffset(24, 24, 24, 24);
        detailsLayout.spacing = 24f;
        detailsLayout.childAlignment = TextAnchor.UpperLeft;
        detailsLayout.childControlWidth = true;
        detailsLayout.childControlHeight = true;
        detailsLayout.childForceExpandWidth = true;
        detailsLayout.childForceExpandHeight = false;

        ContentSizeFitter fitter = contentObject.GetComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        for (int i = 0; i < resultScoreTexts.Length; i++)
        {
            TMP_Text scoreText = resultScoreTexts[i];
            scoreText.rectTransform.SetParent(resultDetailsContent, false);
            scoreText.rectTransform.localScale = Vector3.one;
            scoreText.enableAutoSizing = false;
            scoreText.fontSize = 42f;
            scoreText.alignment = TextAlignmentOptions.TopLeft;
            scoreText.textWrappingMode = TextWrappingModes.Normal;
            scoreText.overflowMode = TextOverflowModes.Overflow;
            scoreText.richText = true;
            scoreText.raycastTarget = false;
            scoreText.margin = new Vector4(12f, 8f, 12f, 8f);

            LayoutElement layoutElement = scoreText.GetComponent<LayoutElement>();
            if (layoutElement == null)
            {
                layoutElement = scoreText.gameObject.AddComponent<LayoutElement>();
            }
            layoutElement.minHeight = 160f;
            layoutElement.preferredHeight = 240f;
        }

        ScrollRect scrollRect = scrollObject.GetComponent<ScrollRect>();
        scrollRect.viewport = viewportRect;
        scrollRect.content = resultDetailsContent;
        scrollRect.horizontal = false;
        scrollRect.vertical = true;
        scrollRect.movementType = ScrollRect.MovementType.Clamped;
        scrollRect.inertia = true;
        scrollRect.scrollSensitivity = 55f;
        scrollRect.verticalScrollbar = CreateResultScrollbar(scrollRectTransform);
        scrollRect.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;
    }

    static Scrollbar CreateResultScrollbar(RectTransform parent)
    {
        GameObject scrollbarObject = new GameObject(
            "VerticalScrollbar",
            typeof(RectTransform),
            typeof(CanvasRenderer),
            typeof(Image),
            typeof(Scrollbar));
        scrollbarObject.layer = parent.gameObject.layer;

        RectTransform scrollbarRect = scrollbarObject.GetComponent<RectTransform>();
        scrollbarRect.SetParent(parent, false);
        scrollbarRect.anchorMin = new Vector2(1f, 0f);
        scrollbarRect.anchorMax = Vector2.one;
        scrollbarRect.pivot = new Vector2(1f, 0.5f);
        scrollbarRect.anchoredPosition = Vector2.zero;
        scrollbarRect.sizeDelta = new Vector2(ResultScrollbarWidth, 0f);

        Image background = scrollbarObject.GetComponent<Image>();
        background.color = new Color(0.08f, 0.1f, 0.13f, 0.8f);

        GameObject slidingAreaObject = new GameObject(
            "Sliding Area",
            typeof(RectTransform));
        slidingAreaObject.layer = scrollbarObject.layer;
        RectTransform slidingArea = slidingAreaObject.GetComponent<RectTransform>();
        slidingArea.SetParent(scrollbarRect, false);
        slidingArea.anchorMin = Vector2.zero;
        slidingArea.anchorMax = Vector2.one;
        slidingArea.offsetMin = new Vector2(4f, 4f);
        slidingArea.offsetMax = new Vector2(-4f, -4f);

        GameObject handleObject = new GameObject(
            "Handle",
            typeof(RectTransform),
            typeof(CanvasRenderer),
            typeof(Image));
        handleObject.layer = scrollbarObject.layer;
        RectTransform handleRect = handleObject.GetComponent<RectTransform>();
        handleRect.SetParent(slidingArea, false);
        handleRect.anchorMin = Vector2.zero;
        handleRect.anchorMax = Vector2.one;
        handleRect.offsetMin = Vector2.zero;
        handleRect.offsetMax = Vector2.zero;

        Image handleImage = handleObject.GetComponent<Image>();
        handleImage.color = new Color(0.78f, 0.84f, 0.9f, 0.95f);

        Scrollbar scrollbar = scrollbarObject.GetComponent<Scrollbar>();
        scrollbar.handleRect = handleRect;
        scrollbar.targetGraphic = handleImage;
        scrollbar.direction = Scrollbar.Direction.BottomToTop;
        scrollbar.numberOfSteps = 0;

        Navigation navigation = scrollbar.navigation;
        navigation.mode = Navigation.Mode.None;
        scrollbar.navigation = navigation;
        return scrollbar;
    }

    void RefreshResultLayout()
    {
        Canvas.ForceUpdateCanvases();
        float availableWidth = resultDetailsContent != null
            ? resultDetailsContent.rect.width - 72f
            : 0f;
        if (availableWidth <= 0f)
        {
            RectTransform panelRect = resultPanel.GetComponent<RectTransform>();
            availableWidth = Mathf.Max(800f, panelRect.rect.width * 0.8f);
        }

        for (int i = 0; i < resultScoreTexts.Length; i++)
        {
            TMP_Text scoreText = resultScoreTexts[i];
            Vector2 preferred = scoreText.GetPreferredValues(
                scoreText.text,
                availableWidth,
                0f);
            LayoutElement layoutElement = scoreText.GetComponent<LayoutElement>();
            layoutElement.preferredHeight = Mathf.Max(160f, preferred.y + 36f);
        }

        LayoutRebuilder.ForceRebuildLayoutImmediate(resultDetailsContent);
        Canvas.ForceUpdateCanvases();
        ScrollRect scrollRect = resultDetailsContent.GetComponentInParent<ScrollRect>();
        if (scrollRect != null)
        {
            scrollRect.verticalNormalizedPosition = 1f;
        }
    }

    /// <summary>
    /// 学習点に安全判定・時間評価を併記する。学習点だけで合否は示さない。
    /// </summary>
    static string BuildResultTitle(OfficialTrainingResult evaluation)
    {
        var builder = new StringBuilder();
        builder.Append(GetRoleDisplayName(TitleSceneController.SelectedRole))
            .Append("　学習点 ");
        if (!evaluation.HasLearningScore)
        {
            builder.Append("未採点（計測不足）");
        }
        else
        {
            builder.Append(evaluation.LearningScore.ToString("0.0")).Append(" / 100");
            if (!evaluation.IsLearningScoreConfirmed)
            {
                builder.Append("（参考値・未確定）");
            }
        }

        builder.Append("　安全 ").Append(GetSafetyVerdictText(evaluation.SafetyVerdict));
        builder.Append("　時間 ").Append(GetTimeVerdictText(evaluation.TimeVerdict));
        return builder.ToString();
    }

    static string GetSafetyVerdictText(OfficialSafetyVerdict verdict)
    {
        switch (verdict)
        {
            case OfficialSafetyVerdict.Confirmed:
                return "<color=#66E08A>確認済み</color>";
            case OfficialSafetyVerdict.RetrainingRequired:
                return "<color=#FF7B72>要再訓練</color>";
            case OfficialSafetyVerdict.EvaluationIncomplete:
                return "<color=#F2C94C>評価未完了</color>";
            default:
                return "<color=#AAB2BF>未評価</color>";
        }
    }

    static string GetTimeVerdictText(OfficialTimeVerdict verdict)
    {
        switch (verdict)
        {
            case OfficialTimeVerdict.WithinTargets:
                return "<color=#66E08A>目標内</color>";
            case OfficialTimeVerdict.ImprovementRequired:
                return "<color=#F2C94C>要改善</color>";
            default:
                return "<color=#AAB2BF>未評価</color>";
        }
    }

    static string BuildResultSectionText(
        OfficialScoreSection section,
        bool includeDisclaimer)
    {
        var builder = new StringBuilder();
        builder.Append("<size=37.8><b>")
            .Append(section.DisplayName)
            .Append("　");
        if (!section.IsApplicable)
        {
            builder.Append("集計対象なし</b></size>");
        }
        else if (section.IsConfirmed)
        {
            builder.Append(section.ObservedAchievementRate.ToString("0.0"))
                .Append(" / 100</b></size>");
        }
        else if (section.HasObservedRate)
        {
            builder.Append("未確定</b></size>")
                .Append("　参考 ")
                .Append(section.ObservedAchievementRate.ToString("0.0"));
        }
        else
        {
            builder.Append("未採点</b></size>");
        }

        if (section.IsApplicable)
        {
            builder.Append("　達成 ")
                .Append(section.AchievedCount)
                .Append(" / 計測 ")
                .Append(section.MeasuredCount)
                .Append(" / 適用 ")
                .Append(section.ApplicableCount)
                .Append("　計測充足率 ")
                .Append(section.MeasurementCoverage.ToString("0.0"))
                .Append('%');
        }

        for (int i = 0; i < section.Criteria.Count; i++)
        {
            OfficialCriterionResult criterion = section.Criteria[i];
            builder.Append('\n')
                .Append(GetCriterionMark(criterion.State))
                .Append(" [")
                .Append(criterion.Code)
                .Append("] ")
                .Append(criterion.Label);
            if (!criterion.Aggregated)
            {
                builder.Append(" <size=20><color=#8A94A6>[集計外]</color></size>");
            }

            if (criterion.SafetyCritical)
            {
                builder.Append(" <size=20><color=#F2C94C>[安全必須]</color></size>");
            }

            if (!string.IsNullOrEmpty(criterion.Evidence))
            {
                builder.Append(" <size=22.4><color=#B8C1CC>（")
                    .Append(criterion.Evidence)
                    .Append("）</color></size>");
            }
        }

        if (includeDisclaimer)
        {
            builder.Append(
                "\n\n<size=21><color=#B8C1CC>" +
                "基準参照：広島市 自衛消防訓練資料、東京消防庁 防火管理体制指導マニュアル・行動チェック表\n" +
                "「？」は計測できないため区分点の分子・分母から除外。「－」は今回の状況では適用なし。\n" +
                "学習点は行動手順と情報連携のみで構成し、安全性と対応時間は独立に判定する。\n" +
                "※本仕様は公的資料を参考にした独自の教材評価で、法定訓練の実施や公的認定の証明ではありません。" +
                "</color></size>");
        }

        return builder.ToString();
    }

    static string GetCriterionMark(OfficialCriterionState state)
    {
        switch (state)
        {
            case OfficialCriterionState.Achieved:
                return "<color=#66E08A>○</color>";
            case OfficialCriterionState.Missed:
                return "<color=#FF7B72>×</color>";
            case OfficialCriterionState.NotApplicable:
                return "<color=#AAB2BF>－</color>";
            default:
                return "<color=#F2C94C>？</color>";
        }
    }

    static OfficialTrainingRole ToOfficialRole(
        TitleSceneController.TrainingRole role)
    {
        switch (role)
        {
            case TitleSceneController.TrainingRole.Fireman:
                return OfficialTrainingRole.Firefighter;
            case TitleSceneController.TrainingRole.Escort:
                return OfficialTrainingRole.EvacuationGuide;
            default:
                return OfficialTrainingRole.Reporter;
        }
    }

    static OfficialTrainingObservation CreateFallbackObservation(
        float elapsedSeconds,
        bool playerEvacuated)
    {
        // 観測器がない場合は、確実に判定できる自身の避難だけを記録する。
        var observation = new OfficialTrainingObservation
        {
            Role = ToOfficialRole(TitleSceneController.SelectedRole),
            ElapsedSeconds = elapsedSeconds
        };
        string evidence = playerEvacuated
            ? "安全区域（出口）への到達を確認"
            : "安全区域への到達を確認できず";
        observation.Record("S-01", playerEvacuated, evidence);
        observation.Record("S-03", playerEvacuated, evidence);
        observation.Record("S-04", playerEvacuated, evidence);
        return observation;
    }

    /// <summary>一時停止メニューの開閉（デスクトップは Esc、VR は左コントローラーのメニューボタン）。</summary>
    static bool WasPauseMenuPressed()
    {
        if (VRInput.MenuPressedThisFrame)
        {
            return true;
        }

#if ENABLE_INPUT_SYSTEM
        if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
        {
            return true;
        }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetKeyDown(KeyCode.Escape);
#else
        return false;
#endif
    }

    static bool WasFireConfirmationPressed()
    {
        if (VRInput.IsActive)
        {
            return VRInput.TriggerPressedThisFrame &&
                   !VRInput.IsPointerOverInteractiveUI;
        }

#if ENABLE_INPUT_SYSTEM
        if (Keyboard.current != null && Keyboard.current.gKey.wasPressedThisFrame)
        {
            return true;
        }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetKeyDown(KeyCode.G);
#else
        return false;
#endif
    }

    static void Stretch(RectTransform rect)
    {
        if (rect == null)
        {
            return;
        }

        LayoutAnchoredRect(rect, Vector2.zero, Vector2.one);
    }

    static void LayoutAnchoredRect(
        RectTransform rect,
        Vector2 anchorMin,
        Vector2 anchorMax)
    {
        if (rect == null)
        {
            return;
        }

        rect.anchorMin = anchorMin;
        rect.anchorMax = anchorMax;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        rect.localScale = Vector3.one;
    }

    static TMP_Text FindText(Transform root, string objectName)
    {
        Transform match = FindChild(root, objectName);
        return match != null ? match.GetComponent<TMP_Text>() : null;
    }

    static Button FindButton(Transform root, string objectName)
    {
        Transform match = FindChild(root, objectName);
        return match != null ? match.GetComponent<Button>() : null;
    }

    static GameObject FindSceneObject(Scene scene, string objectName)
    {
        foreach (GameObject root in scene.GetRootGameObjects())
        {
            Transform match = FindChild(root.transform, objectName);
            if (match != null)
            {
                return match.gameObject;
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
}
