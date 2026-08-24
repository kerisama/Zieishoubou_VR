using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
#if UNITY_EDITOR
using UnityEditor;
#endif

/// <summary>
/// Titleシーンの画面遷移と役割説明を管理する。
/// シーン上の既存UIはオブジェクト名で接続し、RoleInfoは実行時に構築する。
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
        Practice
    }

    const string TitleSceneName = "Title";
    const string DefaultGameSceneName = "Game";

    const string ReportRoleName = "通報・報告";
    const string FiremanRoleName = "初期消火";
    const string EscortRoleName = "避難誘導";

    public const string ReportAction =
        "1. 火災を発見する。\n" +
        "2. 消防へ通報する。\n" +
        "3. 火災状況を他の従業員へ報告する。\n" +
        "4. 火災発生を客へ伝える。";

    public const string FiremanAction =
        "1. 火災を発見する。\n" +
        "2. 消火器に照準を合わせ、左クリックで持つ。\n" +
        "3. 火元に照準を合わせ、左クリックを長押しして放射する。\n" +
        "4. 消火後はZキーで消火器を置く。";

    public const string EscortAction =
        "1. 火災発生を客へ伝える。\n" +
        "2. 安全な避難口を確認する。\n" +
        "3. Eキーで客へ進行方向を指示する。\n" +
        "4. Qキーで近くの客を引率し、安全な出口へ誘導する。";

    [SerializeField] string gameSceneName = DefaultGameSceneName;

    public static TrainingRole SelectedRole { get; private set; }
    public static GameMode SelectedGameMode { get; private set; }

    public GameObject TitlePanel => titlePanel;
    public GameObject RoleSelect => roleSelect;
    public GameObject RoleInfo => roleInfo;
    public TMP_Text RoleTitleText => roleTitleText;
    public TMP_Text ActionText => actionText;

    GameObject titlePanel;
    GameObject roleSelect;
    GameObject roleInfo;
    TMP_Text roleTitleText;
    TMP_Text actionText;

    Button titleStartButton;
    Button reconButton;
    Button quitButton;
    Button reportButton;
    Button firemanButton;
    Button escortButton;
    Button roleSelectReturnButton;
    Button returnButton;
    Button roleStartButton;

    bool initialized;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetSceneHook()
    {
        SceneManager.sceneLoaded -= EnsureControllerForScene;
        SelectedRole = TrainingRole.None;
        SelectedGameMode = GameMode.None;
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
        roleSelect = FindSceneObject("RoleSelect");

        if (titlePanel == null || roleSelect == null)
        {
            Debug.LogError("TitleSceneController: TitlePanelまたはRoleSelectが見つかりません。", this);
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
        StretchToParent(roleSelect.transform as RectTransform);

        titleStartButton = FindButton(titlePanel.transform, "Start");
        reconButton = FindButton(titlePanel.transform, "Recon");
        quitButton = FindButton(titlePanel.transform, "Quit");
        reportButton = FindButton(roleSelect.transform, "Report");
        firemanButton = FindButton(roleSelect.transform, "Fireman");
        escortButton = FindButton(roleSelect.transform, "Escort");

        if (titleStartButton == null || reconButton == null || quitButton == null ||
            reportButton == null || firemanButton == null || escortButton == null)
        {
            Debug.LogError("TitleSceneController: 必要なボタンがTitleシーンに揃っていません。", this);
            enabled = false;
            return;
        }

        // TitlePanel内のColumnが非アクティブで保存されていても表示できるようにする。
        titleStartButton.transform.parent.gameObject.SetActive(true);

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

        CreateOrConnectRoleInfo(canvasTransform);
        if (roleInfo == null || roleTitleText == null || actionText == null ||
            roleSelectReturnButton == null || returnButton == null || roleStartButton == null)
        {
            Debug.LogError("TitleSceneController: RoleInfoを構築できませんでした。", this);
            enabled = false;
            return;
        }

        ConnectButtons();
        initialized = true;
        ShowTitle();
    }

    void ConnectButtons()
    {
        titleStartButton.onClick.RemoveAllListeners();
        titleStartButton.onClick.AddListener(ShowRoleSelect);

        reconButton.onClick.RemoveAllListeners();
        reconButton.onClick.AddListener(OpenRecon);

        quitButton.onClick.RemoveAllListeners();
        quitButton.onClick.AddListener(QuitGame);

        reportButton.onClick.RemoveAllListeners();
        reportButton.onClick.AddListener(SelectReport);

        firemanButton.onClick.RemoveAllListeners();
        firemanButton.onClick.AddListener(SelectFireman);

        escortButton.onClick.RemoveAllListeners();
        escortButton.onClick.AddListener(SelectEscort);

        roleSelectReturnButton.onClick.RemoveAllListeners();
        roleSelectReturnButton.onClick.AddListener(ReturnToTitle);

        returnButton.onClick.RemoveAllListeners();
        returnButton.onClick.AddListener(ReturnToRoleSelect);

        roleStartButton.onClick.RemoveAllListeners();
        roleStartButton.onClick.AddListener(StartTraining);
    }

    public void ShowTitle()
    {
        SelectedRole = TrainingRole.None;
        SelectedGameMode = GameMode.None;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        SetOnlyActive(titlePanel);
        SelectButton(titleStartButton);
    }

    public void ShowRoleSelect()
    {
        SetOnlyActive(roleSelect);
        SelectButton(reportButton);
    }

    public void ReturnToTitle()
    {
        ShowTitle();
    }

    public void SelectReport()
    {
        ShowRoleInfo(TrainingRole.Report);
    }

    public void SelectFireman()
    {
        ShowRoleInfo(TrainingRole.Fireman);
    }

    public void SelectEscort()
    {
        ShowRoleInfo(TrainingRole.Escort);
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
        roleTitleText.text = GetRoleName(role) + "：操作方法";
        actionText.text = GetRoleAction(role);
        SetOnlyActive(roleInfo);
        SelectButton(returnButton);
    }

    public void ReturnToRoleSelect()
    {
        ShowRoleSelect();
    }

    public void OpenRecon()
    {
        SelectedRole = TrainingRole.None;
        SelectedGameMode = GameMode.Recon;
        LoadGameScene();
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

    void LoadGameScene()
    {
        if (!Application.CanStreamedLevelBeLoaded(gameSceneName))
        {
            Debug.LogError("TitleSceneController: GameシーンがBuild Settingsに登録されていません。", this);
            return;
        }

        SceneManager.LoadScene(gameSceneName);
    }

    void SetOnlyActive(GameObject activePanel)
    {
        if (titlePanel != null)
        {
            titlePanel.SetActive(activePanel == titlePanel);
        }

        if (roleSelect != null)
        {
            roleSelect.SetActive(activePanel == roleSelect);
        }

        if (roleInfo != null)
        {
            roleInfo.SetActive(activePanel == roleInfo);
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
        clone.onClick.RemoveAllListeners();

        TMP_Text text = clone.GetComponentInChildren<TMP_Text>(true);
        if (text != null)
        {
            text.text = label;
        }

        return clone;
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
