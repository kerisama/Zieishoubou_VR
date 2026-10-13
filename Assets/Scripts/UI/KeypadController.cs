using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Controls the telephone keypad whose objects are named KeypadPanel,
/// Button0...Button9, InputDisplay, Close, Clear and OK.
/// </summary>
public sealed class KeypadController : MonoBehaviour
{
    const string GameSceneName = "Game";
    const string EmergencyNumber = "119";
    // 通報のやり取りの配置（画面中央からの距離、px）。
    const float SubtitleGapFromCenter = 20f;
    const float EmergencyTypeButtonsY = -280f;

    [SerializeField] float subtitleDuration = 2.5f;
    [SerializeField] float subtitleInterval = 0.4f;

    public bool IsOpen => keypadPanel != null && keypadPanel.activeSelf;
    public bool IsCallActive => awaitingEmergencyType || callSequence != null;

    GameObject keypadPanel;
    Component inputDisplay;
    string enteredNumber = string.Empty;
    MouseLook mouseLook;
    GameObject dialogueRoot;
    GameObject emergencyTypeButtons;
    Component firefighterSubtitle;
    Component callerSubtitle;
    bool awaitingEmergencyType;
    Coroutine callSequence;
    bool uiInitialized;
    bool dialogueUiInitialized;
    bool missingKeypadWarningLogged;
    bool missingDialogueWarningLogged;
    bool openRequested;

    static bool IsReconMode =>
        TitleSceneController.SelectedGameMode == TitleSceneController.GameMode.Recon;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetSceneHook()
    {
        SceneManager.sceneLoaded -= EnsureControllerForLoadedScene;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void RegisterSceneHook()
    {
        SceneManager.sceneLoaded -= EnsureControllerForLoadedScene;
        SceneManager.sceneLoaded += EnsureControllerForLoadedScene;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void EnsureControllerForInitialScene()
    {
        EnsureForScene(SceneManager.GetActiveScene());
    }

    static void EnsureControllerForLoadedScene(Scene scene, LoadSceneMode loadMode)
    {
        EnsureForScene(scene);
    }

    public static KeypadController EnsureForScene(Scene scene)
    {
        if (!scene.IsValid() || !scene.isLoaded || scene.name != GameSceneName)
        {
            return null;
        }

        foreach (GameObject root in scene.GetRootGameObjects())
        {
            KeypadController existing = root.GetComponentInChildren<KeypadController>(true);
            if (existing != null)
            {
                return existing;
            }
        }

        GameObject host = new GameObject(nameof(KeypadController));
        SceneManager.MoveGameObjectToScene(host, scene);
        return host.AddComponent<KeypadController>();
    }

    void Start()
    {
        EnsureUiInitialized();
    }

    bool EnsureUiInitialized()
    {
        if (uiInitialized && keypadPanel != null)
        {
            return true;
        }

        uiInitialized = false;
        if (!FindAndConnectUi())
        {
            if (!missingKeypadWarningLogged)
            {
                Debug.LogWarning(
                    "KeypadController: KeypadPanelの読込を待っています。" +
                    "シーン復元後に自動で再接続します。");
                missingKeypadWarningLogged = true;
            }
            return false;
        }

        mouseLook = FindAnyObjectByType<MouseLook>();
        keypadPanel.SetActive(false);

        // InputDisplay's background is white in the scene, so keep its text visible.
        if (inputDisplay is Graphic displayGraphic)
        {
            displayGraphic.color = Color.black;
        }

        uiInitialized = true;
        UpdateDisplay();
        EnsureDialogueUiInitialized();
        return true;
    }

    bool EnsureDialogueUiInitialized()
    {
        if (dialogueUiInitialized && dialogueRoot != null &&
            firefighterSubtitle != null && callerSubtitle != null)
        {
            return true;
        }

        dialogueUiInitialized = false;
        if (!FindAndConnectDialogueUi())
        {
            if (!missingDialogueWarningLogged)
            {
                Debug.LogWarning(
                    "KeypadController: 通報会話UIの読込を待っています。" +
                    "利用可能になり次第、自動で再接続します。");
                missingDialogueWarningLogged = true;
            }
            return false;
        }

        dialogueUiInitialized = true;
        return true;
    }

    bool FindAndConnectDialogueUi()
    {
        Transform dialogueTransform = FindSceneTransform("DialogueRoot");
        Transform firefighterTransform = FindSceneTransform("FirefighterSubtitle");
        Transform callerTransform = FindSceneTransform("CallerSubtitle");
        Transform buttonsTransform = FindSceneTransform("EmergencyTypeButtons");
        Transform fireButtonTransform = FindSceneTransform("ButtonFire");
        Transform ambulanceButtonTransform = FindSceneTransform("ButtonAmbulance");

        Component foundFirefighterSubtitle = FindTextComponent(firefighterTransform);
        Component foundCallerSubtitle = FindTextComponent(callerTransform);
        Button fireButton = fireButtonTransform != null
            ? fireButtonTransform.GetComponent<Button>()
            : null;
        Button ambulanceButton = ambulanceButtonTransform != null
            ? ambulanceButtonTransform.GetComponent<Button>()
            : null;

        if (dialogueTransform == null || buttonsTransform == null ||
            foundFirefighterSubtitle == null || foundCallerSubtitle == null ||
            fireButton == null || ambulanceButton == null)
        {
            return false;
        }

        dialogueRoot = dialogueTransform.gameObject;
        emergencyTypeButtons = buttonsTransform.gameObject;
        firefighterSubtitle = foundFirefighterSubtitle;
        callerSubtitle = foundCallerSubtitle;

        fireButton.onClick.AddListener(SelectFire);
        ambulanceButton.onClick.AddListener(SelectAmbulance);

        ConfigureDialogueLayout();
        dialogueRoot.SetActive(false);
        return true;
    }

    /// <summary>
    /// 通報のやり取りを画面（VR では目の前のパネル）の中央に出す。シーンでは字幕が左揃えで、
    /// 消防署の言葉も中央から上に離れているため、短い言葉ほど左上に寄って見えていた。
    /// 消防署の言葉は中央のすぐ上、自分の言葉は中央のすぐ下に、どちらも中央揃えで並べる。
    /// </summary>
    void ConfigureDialogueLayout()
    {
        PlaceSubtitleAtCenter(firefighterSubtitle, true);
        PlaceSubtitleAtCenter(callerSubtitle, false);

        if (emergencyTypeButtons.transform is RectTransform buttons)
        {
            buttons.anchorMin = new Vector2(0.5f, 0.5f);
            buttons.anchorMax = new Vector2(0.5f, 0.5f);
            buttons.anchoredPosition = new Vector2(0f, EmergencyTypeButtonsY);
        }
    }

    static void PlaceSubtitleAtCenter(Component subtitle, bool aboveCenter)
    {
        if (subtitle.transform is RectTransform rect)
        {
            rect.anchorMin = new Vector2(0.5f, 0.5f);
            rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, aboveCenter ? 0f : 1f);
            rect.anchoredPosition = new Vector2(0f, aboveCenter ? SubtitleGapFromCenter : -SubtitleGapFromCenter);
        }

        // 複数行になったときも中央から離れる向きへ伸びるよう、上の字幕は下揃え、下の字幕は上揃えにする。
        if (subtitle is TMP_Text tmpText)
        {
            tmpText.alignment = aboveCenter ? TextAlignmentOptions.Bottom : TextAlignmentOptions.Top;
        }
        else if (subtitle is Text legacyText)
        {
            legacyText.alignment = aboveCenter ? TextAnchor.LowerCenter : TextAnchor.UpperCenter;
        }
    }

    void Update()
    {
        if (IsReconMode)
        {
            openRequested = false;
            if (EnsureUiInitialized())
            {
                HideReportingUiForRecon();
            }
            return;
        }

        if (!IsCallActive && !IsOpen && WasRKeyPressed())
        {
            HandleCommunicationKey();
        }

        if (!EnsureUiInitialized())
        {
            return;
        }

        if (openRequested)
        {
            OpenWhenReady();
        }
    }

    bool FindAndConnectUi()
    {
        Transform panelTransform = FindSceneTransform("KeypadPanel");
        if (panelTransform == null)
        {
            return false;
        }

        keypadPanel = panelTransform.gameObject;
        Transform displayTransform = FindChild(panelTransform, "InputDisplay");
        if (displayTransform != null)
        {
            inputDisplay = displayTransform.GetComponentInChildren<Text>(true);
            if (inputDisplay == null)
            {
                // TextMeshPro is supported without forcing this project to reference its assembly.
                foreach (Component component in displayTransform.GetComponentsInChildren<Component>(true))
                {
                    if (component.GetType().Name == "TextMeshProUGUI" || component.GetType().Name == "TMP_Text")
                    {
                        inputDisplay = component;
                        break;
                    }
                }
            }
        }

        for (int digit = 0; digit <= 9; digit++)
        {
            int capturedDigit = digit;
            ConnectButton(panelTransform, "Button" + digit, () => AddDigit(capturedDigit));
        }

        ConnectButton(panelTransform, "Close", Close);
        ConnectButton(panelTransform, "Clear", Clear);
        ConnectButton(panelTransform, "OK", Confirm);
        return true;
    }

    void ConnectButton(Transform panel, string objectName, UnityAction action)
    {
        Transform buttonTransform = FindChild(panel, objectName);
        if (buttonTransform == null && !objectName.StartsWith("Button"))
        {
            buttonTransform = FindChild(panel, "Button" + objectName);
        }
        Button button = buttonTransform != null ? buttonTransform.GetComponent<Button>() : null;
        if (button == null)
        {
            Debug.LogWarning("KeypadController: " + objectName + " が見つかりません。");
            return;
        }

        button.onClick.AddListener(action);
    }

    public void Open()
    {
        if (IsReconMode)
        {
            openRequested = false;
            HideReportingUiForRecon();
            return;
        }

        if (!CanOpenEmergencyCall())
        {
            return;
        }

        openRequested = true;
        OpenWhenReady();
    }

    void HandleCommunicationKey()
    {
        switch (TitleSceneController.SelectedRole)
        {
            case TitleSceneController.TrainingRole.Report:
                if (!TrainingCommunicationState.IsReporterSituationShared)
                {
                    TrainingCommunicationState.TryShareReporterSituation();
                    return;
                }
                if (!IsEmergencyCallCompleted())
                {
                    Open();
                }
                return;

            case TitleSceneController.TrainingRole.Fireman:
                TrainingCommunicationState.TryReportFireOutcome();
                return;

            default:
                return;
        }
    }

    static bool CanOpenEmergencyCall()
    {
        return TitleSceneController.SelectedRole == TitleSceneController.TrainingRole.Report &&
               TrainingCommunicationState.IsReporterSituationShared &&
               !IsEmergencyCallCompleted();
    }

    static bool IsEmergencyCallCompleted()
    {
        return (OfficialTrainingSessionTracker.Instance != null &&
                OfficialTrainingSessionTracker.Instance.IsEmergencyCallCompleted) ||
               (GameMultiplayerController.IsActive &&
                GameMultiplayerController.Instance.IsReportCompleted);
    }

    void OpenWhenReady()
    {
        if (!openRequested || IsCallActive)
        {
            return;
        }

        if (IsOpen)
        {
            openRequested = false;
            return;
        }

        if (!EnsureUiInitialized())
        {
            return;
        }

        openRequested = false;
        enteredNumber = string.Empty;
        UpdateDisplay();
        // KeypadPanel is serialized before the practice HUD in Game.unity.
        // Without moving this modal to the front, the HUD's transparent text
        // raycast areas overlap the top row (1, 2 and 3) and consume clicks.
        keypadPanel.transform.SetAsLastSibling();
        keypadPanel.SetActive(true);

        if (mouseLook != null)
        {
            mouseLook.enabled = false;
        }

        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    void HideReportingUiForRecon()
    {
        if (keypadPanel != null && keypadPanel.activeSelf)
        {
            keypadPanel.SetActive(false);
        }

        if (dialogueRoot != null && dialogueRoot.activeSelf)
        {
            dialogueRoot.SetActive(false);
        }

        if (emergencyTypeButtons != null && emergencyTypeButtons.activeSelf)
        {
            emergencyTypeButtons.SetActive(false);
        }
    }

    public void Close()
    {
        openRequested = false;
        if (keypadPanel != null)
        {
            keypadPanel.SetActive(false);
        }
        Cursor.visible = false;
        Cursor.lockState = CursorLockMode.Locked;

        if (mouseLook != null)
        {
            mouseLook.enabled = true;
        }
    }

    public void Clear()
    {
        enteredNumber = string.Empty;
        UpdateDisplay();
    }

    public void Confirm()
    {
        if (enteredNumber == EmergencyNumber)
        {
            StartEmergencyCall();
            return;
        }

        Debug.Log("番号が違います");
    }

    void StartEmergencyCall()
    {
        if (IsReconMode)
        {
            HideReportingUiForRecon();
            return;
        }

        if (!EnsureUiInitialized() || !EnsureDialogueUiInitialized())
        {
            Close();
            return;
        }

        keypadPanel.SetActive(false);
        enteredNumber = string.Empty;
        UpdateDisplay();

        dialogueRoot.transform.SetAsLastSibling();
        dialogueRoot.SetActive(true);
        SetSubtitle(firefighterSubtitle, "こちら消防署です。\n火事ですか？救急ですか？");
        SetSubtitle(callerSubtitle, string.Empty);
        awaitingEmergencyType = true;
        emergencyTypeButtons?.SetActive(true);
    }

    void SelectFire()
    {
        if (!awaitingEmergencyType)
        {
            return;
        }

        awaitingEmergencyType = false;
        emergencyTypeButtons?.SetActive(false);
        SetSubtitle(callerSubtitle, "火事です");
        callSequence = StartCoroutine(ContinueEmergencyCall());
    }

    void SelectAmbulance()
    {
        if (awaitingEmergencyType)
        {
            SetSubtitle(callerSubtitle, "違います");
        }
    }

    IEnumerator ContinueEmergencyCall()
    {
        yield return new WaitForSeconds(subtitleDuration);

        yield return ShowExchange(
            "場所を教えてください",
            "□□区△△町○○丁目○番○○号　○○ビルです");

        string burningObject = Random.value < 0.5f
            ? "段ボールが燃えています"
            : "電源コードが燃えています";
        yield return ShowExchange("何が燃えていますか", burningObject);

        yield return ShowExchange("何階建ての何階ですか", "12階建ての7階です");

        yield return ShowExchange(
            "今お使いの電話番号と、あなたのお名前を教えてください",
            "電話番号は000-0000-0000です。名前は○○です。");

        SetSubtitle(callerSubtitle, string.Empty);
        SetSubtitle(firefighterSubtitle,
            "消防車を向かわせましたので、サイレンが聞こえたら誘導をお願いします");
        yield return new WaitForSeconds(subtitleDuration);

        EndEmergencyCall();
    }

    IEnumerator ShowExchange(string firefighterLine, string callerLine)
    {
        SetSubtitle(callerSubtitle, string.Empty);
        SetSubtitle(firefighterSubtitle, firefighterLine);
        yield return new WaitForSeconds(subtitleDuration);

        SetSubtitle(firefighterSubtitle, string.Empty);
        yield return new WaitForSeconds(subtitleInterval);

        SetSubtitle(callerSubtitle, callerLine);
        yield return new WaitForSeconds(subtitleDuration);
    }

    void EndEmergencyCall()
    {
        callSequence = null;
        awaitingEmergencyType = false;
        SetSubtitle(firefighterSubtitle, string.Empty);
        SetSubtitle(callerSubtitle, string.Empty);
        emergencyTypeButtons?.SetActive(false);
        dialogueRoot?.SetActive(false);
        OfficialTrainingSessionTracker.TryRecordEmergencyCallCompleted();
        GameMultiplayerController.TryNotifyEmergencyCallCompleted();
        Close();
    }

    static Component FindTextComponent(Transform target)
    {
        if (target == null)
        {
            return null;
        }

        Text legacyText = target.GetComponent<Text>();
        if (legacyText != null)
        {
            return legacyText;
        }

        foreach (Component component in target.GetComponents<Component>())
        {
            if (component.GetType().Name == "TextMeshProUGUI" || component.GetType().Name == "TMP_Text")
            {
                return component;
            }
        }

        return null;
    }

    static void SetSubtitle(Component subtitle, string text)
    {
        if (subtitle is Text legacyText)
        {
            legacyText.text = text;
            return;
        }

        subtitle?.GetType().GetProperty("text")?.SetValue(subtitle, text, null);
    }

    void AddDigit(int digit)
    {
        enteredNumber += digit.ToString();
        UpdateDisplay();
    }

    void UpdateDisplay()
    {
        if (inputDisplay is Text legacyText)
        {
            legacyText.text = enteredNumber;
            legacyText.SetVerticesDirty();
            return;
        }

        if (inputDisplay != null)
        {
            var textProperty = inputDisplay.GetType().GetProperty("text");
            textProperty?.SetValue(inputDisplay, enteredNumber, null);

            if (inputDisplay is Graphic displayGraphic)
            {
                displayGraphic.SetVerticesDirty();
            }

            Canvas.ForceUpdateCanvases();
        }
    }

    static Transform FindChild(Transform root, string objectName)
    {
        foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
        {
            if (child.name == objectName)
            {
                return child;
            }
        }

        return null;
    }

    static Transform FindSceneTransform(string objectName)
    {
        Scene activeScene = SceneManager.GetActiveScene();
        Transform match = FindSceneTransform(activeScene, objectName);
        if (match != null)
        {
            return match;
        }

        for (int sceneIndex = 0; sceneIndex < SceneManager.sceneCount; sceneIndex++)
        {
            Scene scene = SceneManager.GetSceneAt(sceneIndex);
            if (scene == activeScene)
            {
                continue;
            }

            match = FindSceneTransform(scene, objectName);
            if (match != null)
            {
                return match;
            }
        }

        return null;
    }

    static Transform FindSceneTransform(Scene scene, string objectName)
    {
        if (!scene.IsValid() || !scene.isLoaded)
        {
            return null;
        }

        foreach (GameObject root in scene.GetRootGameObjects())
        {
            Transform match = FindChild(root.transform, objectName);
            if (match != null)
            {
                return match;
            }
        }

        return null;
    }

    static bool WasRKeyPressed()
    {
        if (VRInput.XPressedThisFrame)
        {
            return true;
        }

#if ENABLE_INPUT_SYSTEM
        if (Keyboard.current != null && Keyboard.current.rKey.wasPressedThisFrame)
        {
            return true;
        }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetKeyDown(KeyCode.R);
#else
        return false;
#endif
    }

}
