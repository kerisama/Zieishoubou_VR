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

    public bool IsOpen => keypadPanel != null && keypadPanel.activeSelf;

    GameObject keypadPanel;
    Component inputDisplay;
    string enteredNumber = string.Empty;
    MouseLook mouseLook;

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

        // InputDisplay's background is white in the scene, so keep its text visible.
        if (inputDisplay is Graphic displayGraphic)
        {
            displayGraphic.color = Color.black;
        }

        UpdateDisplay();
    }

    void Update()
    {
        if (WasRKeyPressed() && keypadPanel != null && !keypadPanel.activeSelf)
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
        Debug.Log(enteredNumber == EmergencyNumber ? "通報しました" : "番号が違います");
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
