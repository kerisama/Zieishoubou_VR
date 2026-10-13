using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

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
public sealed class VRInput : MonoBehaviour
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

    public static bool IsActive => instance != null && VRRuntime.UseVRControls;

    public static bool TriggerPressedThisFrame =>
        IsActive && instance.rightTrigger.WasPressedThisFrame();
    public static bool TriggerReleasedThisFrame =>
        IsActive && instance.rightTrigger.WasReleasedThisFrame();
    public static bool TriggerHeld => IsActive && instance.rightTrigger.IsPressed();
    public static bool GripPressedThisFrame =>
        IsActive && instance.rightGrip.WasPressedThisFrame();
    public static bool LeftGripHeld => IsActive && instance.leftGrip.IsPressed();
    public static bool APressedThisFrame => IsActive && instance.buttonA.WasPressedThisFrame();
    public static bool BPressedThisFrame => IsActive && instance.buttonB.WasPressedThisFrame();
    public static bool XPressedThisFrame => IsActive && instance.buttonX.WasPressedThisFrame();
    public static bool YPressedThisFrame => IsActive && instance.buttonY.WasPressedThisFrame();
    /// <summary>左コントローラーのメニュー（☰）ボタン。右手側はシステム用でアプリからは使えない。</summary>
    public static bool MenuPressedThisFrame => IsActive && instance.menuButton.WasPressedThisFrame();
    public static Vector2 LeftStick =>
        IsActive ? Vector2.ClampMagnitude(instance.leftStick.ReadValue<Vector2>(), 1f) : Vector2.zero;
    public static Vector2 RightStick =>
        IsActive ? Vector2.ClampMagnitude(instance.rightStick.ReadValue<Vector2>(), 1f) : Vector2.zero;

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
}
