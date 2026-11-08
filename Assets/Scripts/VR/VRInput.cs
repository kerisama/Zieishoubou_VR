using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Readers;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Visuals;

/// <summary>
/// ゲームプレイ用の OpenXR コントローラー入力（Input System）。
/// バインドは XRI Default Input Actions と同じ用途（usage）指定なので、
/// Quest 2 / 3 の Touch・Touch Plus・Touch Pro のどれでも同じボタン割り当てになる。
/// XR が動いていないときは各値が false / zero を返し、各スクリプトのデスクトップ入力が使われる。
/// </summary>
/// <remarks>
/// 割り当て: UI はスティックで項目を選ぶか右手のレイで指し、A（レイ使用時はトリガーも可）で決定 /
/// 右トリガー=消火器操作・ドア / 右グリップ=消火器を置く /
/// A=客へ指示（右手のレイの方向へ向かわせる） / B=客を誘導 / X=通報（キーパッド） / Y=電話機を使う /
/// 左スティック=移動 / 右スティック左右=スナップターン /
/// 左メニュー（☰）=マップ確認中の一時停止メニュー（タイトルへ戻る） /
/// 観戦中のみ: 右スティック上下=上昇・下降 / 左グリップ（握っている間）=加速
/// </remarks>
[DefaultExecutionOrder(-9900)]
[DisallowMultipleComponent]
public sealed class VRInput : MonoBehaviour, IXRInputButtonReader
{
    public const string RightPrimaryButtonBinding = "<XRController>{RightHand}/{PrimaryButton}";
    public const string RightTriggerButtonBinding = "<XRController>{RightHand}/{TriggerButton}";
    public const string RightTriggerValueBinding = "<XRController>{RightHand}/{Trigger}";

    static VRInput instance;

    InputAction rightTrigger;
    InputAction rightGrip;
    InputAction leftGrip;
    InputAction buttonA;
    InputAction buttonB;
    InputAction buttonX;
    InputAction buttonY;
    InputAction menuButton;
    InputAction leftStick;
    InputAction rightStick;

    Transform rightRayOrigin;
    NearFarInteractor rightInteractor;
    XRButtonState xrRightTrigger;
    XRButtonState xrRightGrip;
    XRButtonState xrLeftGrip;
    XRButtonState xrPrimaryButton;
    XRButtonState xrSecondaryButton;
    XRButtonState xrLeftPrimaryButton;
    XRButtonState xrLeftSecondaryButton;
    XRButtonState xrMenuButton;
    float xrRightTriggerValue;
    Vector2 xrLeftStick;
    Vector2 xrRightStick;

    public static bool IsActive => instance != null && VRRuntime.UseVRControls;

    public static bool TriggerPressedThisFrame =>
        IsActive && (instance.rightTrigger.WasPressedThisFrame() || instance.xrRightTrigger.PressedThisFrame);
    public static bool TriggerReleasedThisFrame =>
        IsActive && (instance.rightTrigger.WasReleasedThisFrame() || instance.xrRightTrigger.ReleasedThisFrame);
    public static bool TriggerHeld =>
        IsActive && (instance.rightTrigger.IsPressed() || instance.xrRightTrigger.Held);
    public static bool GripPressedThisFrame =>
        IsActive && (instance.rightGrip.WasPressedThisFrame() || instance.xrRightGrip.PressedThisFrame);
    public static bool LeftGripHeld =>
        IsActive && (instance.leftGrip.IsPressed() || instance.xrLeftGrip.Held);
    public static bool APressedThisFrame =>
        IsActive && (instance.buttonA.WasPressedThisFrame() || instance.xrPrimaryButton.PressedThisFrame);
    public static bool BPressedThisFrame =>
        IsActive && (instance.buttonB.WasPressedThisFrame() || instance.xrSecondaryButton.PressedThisFrame);
    public static bool XPressedThisFrame =>
        IsActive && (instance.buttonX.WasPressedThisFrame() || instance.xrLeftPrimaryButton.PressedThisFrame);
    public static bool YPressedThisFrame =>
        IsActive && (instance.buttonY.WasPressedThisFrame() || instance.xrLeftSecondaryButton.PressedThisFrame);
    /// <summary>左コントローラーのメニュー（☰）ボタン。右手側はシステム用でアプリからは使えない。</summary>
    public static bool MenuPressedThisFrame =>
        IsActive && (instance.menuButton.WasPressedThisFrame() || instance.xrMenuButton.PressedThisFrame);
    public static Vector2 LeftStick => IsActive
        ? PreferLargerStick(instance.leftStick.ReadValue<Vector2>(), instance.xrLeftStick)
        : Vector2.zero;
    public static Vector2 RightStick => IsActive
        ? PreferLargerStick(instance.rightStick.ReadValue<Vector2>(), instance.xrRightStick)
        : Vector2.zero;

    /// <summary>
    /// 右手のレイがボタンなどの操作できる UI を指しているなら true。
    /// UI を決定する A / トリガーで、客への指示やドア・消火器まで同時に反応させないために使う。
    /// </summary>
    public static bool IsPointerOverInteractiveUI => TryGetPointedSelectable(out _);

    /// <summary>右手のレイが指している、操作できる UI 項目（ボタンなど）を取得する。</summary>
    public static bool TryGetPointedSelectable(out Selectable selectable)
    {
        selectable = null;
        if (!IsActive || instance.rightInteractor == null ||
            !instance.rightInteractor.isActiveAndEnabled ||
            !instance.rightInteractor.TryGetCurrentUIRaycastResult(out RaycastResult result) ||
            result.gameObject == null)
        {
            return false;
        }

        selectable = result.gameObject.GetComponentInParent<Selectable>();
        return selectable != null;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        instance = null;
    }

    void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(this);
            return;
        }

        instance = this;
        rightTrigger = CreateButton("VR Right Trigger", RightTriggerButtonBinding);
        rightGrip = CreateButton("VR Right Grip", "<XRController>{RightHand}/{GripButton}");
        leftGrip = CreateButton("VR Left Grip", "<XRController>{LeftHand}/{GripButton}");
        buttonA = CreateButton("VR A", RightPrimaryButtonBinding);
        buttonB = CreateButton("VR B", "<XRController>{RightHand}/{SecondaryButton}");
        buttonX = CreateButton("VR X", "<XRController>{LeftHand}/{PrimaryButton}");
        buttonY = CreateButton("VR Y", "<XRController>{LeftHand}/{SecondaryButton}");
        menuButton = CreateButton("VR Menu", "<XRController>{LeftHand}/{MenuButton}");
        leftStick = CreateStick("VR Left Stick", "<XRController>{LeftHand}/{Primary2DAxis}");
        rightStick = CreateStick("VR Right Stick", "<XRController>{RightHand}/{Primary2DAxis}");
    }

    void OnEnable()
    {
        SetActionsEnabled(true);
    }

    void OnDisable()
    {
        SetActionsEnabled(false);
        ResetXRDeviceFallback();
    }

    void Update()
    {
        if (!VRRuntime.UseVRControls)
        {
            ResetXRDeviceFallback();
            return;
        }

        UnityEngine.XR.InputDevice right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
        float triggerValue = ReadFloat(right, UnityEngine.XR.CommonUsages.trigger);
        bool triggerPressed = ReadButton(right, UnityEngine.XR.CommonUsages.triggerButton) || triggerValue >= 0.55f;
        xrRightTrigger.Update(triggerPressed);
        xrRightTriggerValue = triggerValue;
        xrRightGrip.Update(ReadButton(right, UnityEngine.XR.CommonUsages.gripButton));
        xrPrimaryButton.Update(ReadButton(right, UnityEngine.XR.CommonUsages.primaryButton));
        xrSecondaryButton.Update(ReadButton(right, UnityEngine.XR.CommonUsages.secondaryButton));
        xrRightStick = ReadStick(right);

        UnityEngine.XR.InputDevice left = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
        xrLeftGrip.Update(ReadButton(left, UnityEngine.XR.CommonUsages.gripButton));
        xrLeftPrimaryButton.Update(ReadButton(left, UnityEngine.XR.CommonUsages.primaryButton));
        xrLeftSecondaryButton.Update(ReadButton(left, UnityEngine.XR.CommonUsages.secondaryButton));
        xrMenuButton.Update(ReadButton(left, UnityEngine.XR.CommonUsages.menuButton));
        xrLeftStick = ReadStick(left);
    }

    void OnDestroy()
    {
        if (instance != this)
        {
            return;
        }

        instance = null;
        foreach (InputAction action in AllActions())
        {
            action?.Dispose();
        }
    }

    /// <summary>XR リグの右手（Near-Far Interactor）をゲーム用のレイとして登録する。</summary>
    public static void RegisterRightHand(Transform rayOrigin, NearFarInteractor interactor)
    {
        if (instance == null)
        {
            return;
        }

        instance.rightRayOrigin = rayOrigin;
        instance.rightInteractor = interactor;

        if (interactor == null)
        {
            return;
        }

        interactor.enabled = true;
        interactor.enableFarCasting = true;
        interactor.enableUIInteraction = true;

        var uiPress = new XRInputButtonReader(
            "VR UI Press",
            "VR UI Press Value",
            false,
            XRInputButtonReader.InputSourceMode.ObjectReference);
        uiPress.SetObjectReference(instance);
        interactor.uiPressInput = uiPress;

        foreach (CurveVisualController visual in
                 interactor.GetComponentsInChildren<CurveVisualController>(true))
        {
            visual.gameObject.SetActive(true);
            visual.enabled = true;
            visual.extendLineToEmptyHit = true;
            visual.extensionRate = 0f;
            visual.maxVisualCurveDistance = Mathf.Max(visual.maxVisualCurveDistance, 6f);
        }

        Debug.Log("[VR] Right controller ray and Quest UI input are ready.", interactor);
    }

    public static void UnregisterRightHand(Transform rayOrigin)
    {
        if (instance != null && instance.rightRayOrigin == rayOrigin)
        {
            instance.rightRayOrigin = null;
            instance.rightInteractor = null;
        }
    }

    /// <summary>
    /// 操作対象を探すレイ。XR では右コントローラーの指す方向、
    /// デスクトップでは画面中央（照準）を通るレイを返す。
    /// </summary>
    public static Ray GetInteractionRay(Camera fallbackCamera)
    {
        if (IsActive && instance.rightRayOrigin != null)
        {
            Transform origin = instance.rightRayOrigin;
            return new Ray(origin.position, origin.forward);
        }

        if (fallbackCamera != null)
        {
            return fallbackCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
        }

        return new Ray(Vector3.zero, Vector3.forward);
    }

    void SetActionsEnabled(bool enabled)
    {
        foreach (InputAction action in AllActions())
        {
            if (action == null)
            {
                continue;
            }

            if (enabled)
            {
                action.Enable();
            }
            else
            {
                action.Disable();
            }
        }
    }

    InputAction[] AllActions()
    {
        return new[]
        {
            rightTrigger, rightGrip, leftGrip, buttonA, buttonB, buttonX, buttonY, menuButton, leftStick, rightStick
        };
    }

    static InputAction CreateButton(string name, string binding)
    {
        return new InputAction(name, InputActionType.Button, binding);
    }

    static InputAction CreateStick(string name, string binding)
    {
        return new InputAction(name, InputActionType.Value, binding, expectedControlType: "Vector2");
    }

    static Vector2 PreferLargerStick(Vector2 inputSystemValue, Vector2 xrDeviceValue)
    {
        Vector2 value = inputSystemValue.sqrMagnitude >= xrDeviceValue.sqrMagnitude
            ? inputSystemValue
            : xrDeviceValue;
        return Vector2.ClampMagnitude(value, 1f);
    }

    static Vector2 ReadStick(UnityEngine.XR.InputDevice device)
    {
        return device.isValid &&
               device.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxis, out Vector2 value)
            ? Vector2.ClampMagnitude(value, 1f)
            : Vector2.zero;
    }

    static bool ReadButton(UnityEngine.XR.InputDevice device, InputFeatureUsage<bool> usage)
    {
        return device.isValid && device.TryGetFeatureValue(usage, out bool value) && value;
    }

    static float ReadFloat(UnityEngine.XR.InputDevice device, InputFeatureUsage<float> usage)
    {
        return device.isValid && device.TryGetFeatureValue(usage, out float value) ? value : 0f;
    }

    public bool ReadIsPerformed()
    {
        return TriggerHeld;
    }

    public bool ReadWasPerformedThisFrame()
    {
        return TriggerPressedThisFrame;
    }

    public bool ReadWasCompletedThisFrame()
    {
        return TriggerReleasedThisFrame;
    }

    public float ReadValue()
    {
        if (!IsActive)
        {
            return 0f;
        }

        return Mathf.Max(rightTrigger.ReadValue<float>(), xrRightTriggerValue);
    }

    public bool TryReadValue(out float value)
    {
        value = ReadValue();
        return IsActive;
    }

    void ResetXRDeviceFallback()
    {
        xrRightTrigger.Reset();
        xrRightGrip.Reset();
        xrLeftGrip.Reset();
        xrPrimaryButton.Reset();
        xrSecondaryButton.Reset();
        xrLeftPrimaryButton.Reset();
        xrLeftSecondaryButton.Reset();
        xrMenuButton.Reset();
        xrRightTriggerValue = 0f;
        xrLeftStick = Vector2.zero;
        xrRightStick = Vector2.zero;
    }

    struct XRButtonState
    {
        public bool Held { get; private set; }
        public bool PressedThisFrame { get; private set; }
        public bool ReleasedThisFrame { get; private set; }

        public void Update(bool held)
        {
            PressedThisFrame = held && !Held;
            ReleasedThisFrame = !held && Held;
            Held = held;
        }

        public void Reset()
        {
            Held = false;
            PressedThisFrame = false;
            ReleasedThisFrame = false;
        }
    }
}
