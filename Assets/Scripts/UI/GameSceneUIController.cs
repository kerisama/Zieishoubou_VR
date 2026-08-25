using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// Gameシーンに配置済みのUIforRecon／UIforPracticeを制御する。
/// UIオブジェクトは生成せず、既存階層を名前で接続する。
/// </summary>
public sealed class GameSceneUIController : MonoBehaviour
{
    const string GameSceneName = "Game";
    const string DefaultTitleSceneName = "Title";
    const string PlaceholderScore = "hogehoge";

    [SerializeField] string titleSceneName = DefaultTitleSceneName;
    [SerializeField, Min(0.1f)] float exitArrivalDistance = 2.5f;
    [SerializeField, Min(0.1f)] float statusRefreshInterval = 0.5f;

    public GameObject UIforPractice => practicePanel;
    public GameObject UIforRecon => reconPanel;
    public GameObject UIforResult => resultPanel;
    public GameObject UIforScenarioBuild => scenarioBuildPanel;
    public TMP_Text Situation => situationText;
    public TMP_Text ToDo => toDoText;
    public TMP_Text TimeDisplay => timeDisplayText;
    public bool IsReconMode => currentMode == TitleSceneController.GameMode.Recon;

    readonly List<Transform> exits = new List<Transform>();
    readonly TMP_Text[] resultScoreTexts = new TMP_Text[4];

    GameObject practicePanel;
    GameObject reconPanel;
    GameObject resultPanel;
    GameObject scenarioBuildPanel;
    GameObject keypadPanel;
    GameObject dialogueRoot;
    TMP_Text situationText;
    TMP_Text toDoText;
    TMP_Text timeDisplayText;
    TMP_Text resultTitleText;
    Button titleButton;
    Transform player;
    TitleSceneController.GameMode currentMode;
    float trainingStartedAt;
    float nextStatusRefreshAt;
    float nextExitSearchAt;
    float timeScaleBeforeResult = 1f;
    int lastDisplayedSecond = -1;
    bool observedFire;
    bool resultDisplayed;
    bool pausedByResult;
    bool returningToTitle;
    bool warnedMissingExit;
    bool initialized;
    bool networkExitNotified;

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

        practicePanel = FindSceneObject(gameObject.scene, "UIforPractice");
        reconPanel = FindSceneObject(gameObject.scene, "UIforRecon");
        resultPanel = FindSceneObject(gameObject.scene, "UIforResult");
        scenarioBuildPanel = FindSceneObject(gameObject.scene, "UIforScenarioBuild");
        keypadPanel = FindSceneObject(gameObject.scene, "KeypadPanel");
        dialogueRoot = FindSceneObject(gameObject.scene, "DialogueRoot");

        currentMode = TitleSceneController.SelectedGameMode;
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

        Canvas canvas = practicePanel.GetComponentInParent<Canvas>(true);
        if (canvas != null)
        {
            // 保存時にゼロになっているCanvasスケールを表示可能な値へ戻す。
            canvas.transform.localScale = Vector3.one;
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
        CacheExits();

        if (currentMode == TitleSceneController.GameMode.Recon)
        {
            HideReportingUi();
        }

        trainingStartedAt = Time.unscaledTime;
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

    void Update()
    {
        if (!initialized || returningToTitle)
        {
            return;
        }

        if (currentMode == TitleSceneController.GameMode.Recon)
        {
            UpdateReconMode();
            return;
        }

        if (resultDisplayed)
        {
            HideReportingUi();
            return;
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
            else if (!networkExitNotified && HasPlayerReachedExit())
            {
                networkExitNotified = GameMultiplayerController.TryNotifyLocalExit();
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

        resultDisplayed = true;
        PauseForResult();
        resultTitleText.text = GetRoleDisplayName(TitleSceneController.SelectedRole) +
                               "：リザルト";

        foreach (TMP_Text scoreText in resultScoreTexts)
        {
            scoreText.text = PlaceholderScore;
        }

        practicePanel.SetActive(false);
        reconPanel.SetActive(false);
        HideReportingUi();

        // 既存Canvas内で最前面にし、タイトルへ戻るボタンを操作可能にする。
        resultPanel.transform.SetAsLastSibling();
        resultPanel.SetActive(true);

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
            GameObject[] taggedExits = GameObject.FindGameObjectsWithTag("Exit");
            foreach (GameObject exit in taggedExits)
            {
                if (exit.scene == gameObject.scene)
                {
                    exits.Add(exit.transform);
                }
            }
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

    void RefreshTimeDisplay()
    {
        float elapsedTime = GameMultiplayerController.IsActive
            ? GameMultiplayerController.Instance.SynchronizedElapsedTime
            : Time.unscaledTime - trainingStartedAt;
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

    void RefreshPracticeDisplay()
    {
        FireExtinguishable[] fires = Object.FindObjectsByType<FireExtinguishable>(
            FindObjectsInactive.Include,
            FindObjectsSortMode.None);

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
                $"火災状況：延焼中（残り{activeFireCount}箇所／消火不能{unextinguishableCount}箇所）";
        }
        else
        {
            situationText.text =
                $"火災状況：火災発生中（残り{activeFireCount}箇所）";
        }

        bool reportCompleted = GameMultiplayerController.IsActive &&
                               GameMultiplayerController.Instance.IsReportCompleted;
        toDoText.text = BuildToDoText(
            TitleSceneController.SelectedRole,
            activeFireCount,
            fireExtinguished,
            reportCompleted);
    }

    static string BuildToDoText(
        TitleSceneController.TrainingRole role,
        int activeFireCount,
        bool fireExtinguished,
        bool reportCompleted)
    {
        switch (role)
        {
            case TitleSceneController.TrainingRole.Report:
                if (reportCompleted)
                {
                    return "ToDo（通報・報告）：消防への通報が完了しました。避難してください。";
                }
                if (activeFireCount > 0)
                {
                    return "ToDo（通報・報告）：火災場所と状況を確認し、消防へ通報してください。";
                }

                return fireExtinguished
                    ? "ToDo（通報・報告）：鎮火状況を他の従業員へ報告してください。"
                    : "ToDo（通報・報告）：館内を確認し、火災を発見してください。";

            case TitleSceneController.TrainingRole.Fireman:
                if (activeFireCount > 0)
                {
                    return "ToDo（初期消火）：消火器を取り、火元へ放射してください。";
                }

                return fireExtinguished
                    ? "ToDo（初期消火）：火元を確認し、再燃を警戒してください。"
                    : "ToDo（初期消火）：消火器の位置を確認してください。";

            case TitleSceneController.TrainingRole.Escort:
                if (activeFireCount > 0)
                {
                    return "ToDo（避難誘導）：客へ火災を伝え、安全な出口へ誘導してください。";
                }

                return fireExtinguished
                    ? "ToDo（避難誘導）：避難した客の安全を確認してください。"
                    : "ToDo（避難誘導）：客と避難口の位置を確認してください。";

            default:
                return "ToDo：役割が選択されていません。";
        }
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
