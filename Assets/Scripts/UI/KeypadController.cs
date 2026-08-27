using System.Collections;
using UnityEngine;
using UnityEngine.Events;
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
    const string EmergencyNumber = "119";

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

    static bool IsReconMode =>
        TitleSceneController.SelectedGameMode == TitleSceneController.GameMode.Recon;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void CreateController()
    {
        if (FindFirstObjectByType<KeypadController>() != null)
        {
            return;
        }

        new GameObject(nameof(KeypadController)).AddComponent<KeypadController>();
    }

    void Start()
    {
        if (!FindAndConnectUi())
        {
            Debug.LogError("KeypadController: Canvas内にKeypadPanelが見つかりません。");
            enabled = false;
            return;
        }

        mouseLook = FindFirstObjectByType<MouseLook>();
        keypadPanel.SetActive(false);
        FindAndConnectDialogueUi();

        // InputDisplay's background is white in the scene, so keep its text visible.
        if (inputDisplay is Graphic displayGraphic)
        {
            displayGraphic.color = Color.black;
        }

        UpdateDisplay();
    }

    void FindAndConnectDialogueUi()
    {
        Transform dialogueTransform = FindSceneTransform("DialogueRoot");
        Transform firefighterTransform = FindSceneTransform("FirefighterSubtitle");
        Transform callerTransform = FindSceneTransform("CallerSubtitle");
        Transform buttonsTransform = FindSceneTransform("EmergencyTypeButtons");

        dialogueRoot = dialogueTransform != null ? dialogueTransform.gameObject : null;
        emergencyTypeButtons = buttonsTransform != null ? buttonsTransform.gameObject : null;
        firefighterSubtitle = FindTextComponent(firefighterTransform);
        callerSubtitle = FindTextComponent(callerTransform);

        ConnectSceneButton("ButtonFire", SelectFire);
        ConnectSceneButton("ButtonAmbulance", SelectAmbulance);

        if (dialogueRoot != null)
        {
            dialogueRoot.SetActive(false);
        }
    }

    void Update()
    {
        if (IsReconMode)
        {
            HideReportingUiForRecon();
            return;
        }

        if (!IsCallActive && WasRKeyPressed() && keypadPanel != null && !keypadPanel.activeSelf)
        {
            Open();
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
            HideReportingUiForRecon();
            return;
        }

        if (IsCallActive)
        {
            return;
        }

        enteredNumber = string.Empty;
        UpdateDisplay();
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
        keypadPanel.SetActive(false);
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

        keypadPanel.SetActive(false);
        enteredNumber = string.Empty;
        UpdateDisplay();

        if (dialogueRoot == null || firefighterSubtitle == null || callerSubtitle == null)
        {
            Debug.LogError("KeypadController: 通報会話用のUIが見つかりません。");
            Close();
            return;
        }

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
            "□□区△△町〇〇丁目〇番〇〇号　〇〇ビルです");

        string burningObject = Random.value < 0.5f
            ? "段ボールが燃えています"
            : "電源コードが燃えています";
        yield return ShowExchange("何が燃えていますか", burningObject);

        yield return ShowExchange("何階建ての何階ですか", "12階建ての7階です");

        yield return ShowExchange(
            "今お使いの電話番号と、あなたのお名前を教えてください",
            "電話番号は000-0000-0000です。名前は〇〇です。");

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

    void ConnectSceneButton(string objectName, UnityAction action)
    {
        Transform buttonTransform = FindSceneTransform(objectName);
        Button button = buttonTransform != null ? buttonTransform.GetComponent<Button>() : null;
        if (button != null)
        {
            button.onClick.AddListener(action);
        }
        else
        {
            Debug.LogWarning("KeypadController: " + objectName + " が見つかりません。");
        }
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
        foreach (Transform candidate in Resources.FindObjectsOfTypeAll<Transform>())
        {
            if (candidate.name == objectName && candidate.gameObject.scene.IsValid())
            {
                return candidate;
            }
        }

        return null;
    }

    static bool WasRKeyPressed()
    {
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
