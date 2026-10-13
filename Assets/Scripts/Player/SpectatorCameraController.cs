using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// 出口へ到達して観戦モードへ移ったプレイヤーのための自由飛行カメラ。
/// プレイヤー本体は出口に残したまま複製したカメラだけを動かすので、
/// 他プレイヤーからは避難済みの位置に立って見える。
/// </summary>
[DisallowMultipleComponent]
public sealed class SpectatorCameraController : MonoBehaviour
{
    [SerializeField, Min(0.1f)] float moveSpeed = 8f;
    [SerializeField, Min(0.1f)] float verticalSpeed = 6f;
    [SerializeField, Min(1f)] float boostMultiplier = 3f;
    [SerializeField, Min(1f)] float mouseSensitivity = 100f;
    [SerializeField, Min(0.1f)] float vrMoveSpeed = 3f;
    // VR では速すぎると酔いやすいので、デスクトップ（3 倍）より控えめにする。
    [SerializeField, Min(1f)] float vrBoostMultiplier = 2f;
    [SerializeField, Min(1f)] float vrSnapTurnAngle = 45f;

    float pitch;
    float yaw;
    VRPlayerRig xrRig;
    bool vrTurnLatched;

    /// <summary>
    /// true のときは観戦用に別カメラを作らず、プレイヤーのカメラ（XR の頭）をそのまま使う。
    /// 呼び出し側はプレイヤーカメラを無効化してはいけない。
    /// </summary>
    public bool UsesSourceCamera => xrRig != null;

    /// <summary>
    /// 既存のプレイヤーカメラを複製して観戦カメラを作る。URPのカメラ設定と
    /// AudioListenerをそのまま引き継げるので、見え方と音が変わらない。
    /// 元のカメラはプレイヤーに付けたまま無効化するだけなので、
    /// 他プレイヤーの複製元としての階層は壊れない。
    /// VR では頭の追従を保つため、カメラを複製せず XR リグごと自由移動させる。
    /// </summary>
    public static SpectatorCameraController CreateFrom(Camera source)
    {
        if (source == null)
        {
            return null;
        }

        VRPlayerRig rig = VRPlayerRig.Active;
        if (VRInput.IsActive && rig != null && rig.Origin != null && rig.HeadCamera == source)
        {
            SpectatorCameraController vrController =
                new GameObject("Spectator Rig Controller").AddComponent<SpectatorCameraController>();
            vrController.xrRig = rig;
            rig.DetachForSpectating();
            return vrController;
        }

        GameObject spectator = Instantiate(
            source.gameObject,
            source.transform.position,
            source.transform.rotation);
        spectator.name = "Spectator Camera";
        spectator.transform.SetParent(null, true);

        // 消火器の保持ポイントなど、実行時にカメラの子として作られたものは持ち込まない。
        for (int index = spectator.transform.childCount - 1; index >= 0; index--)
        {
            Destroy(spectator.transform.GetChild(index).gameObject);
        }

        Camera spectatorCamera = spectator.GetComponent<Camera>();
        if (spectatorCamera != null)
        {
            spectatorCamera.enabled = true;
        }

        AudioListener listener = spectator.GetComponent<AudioListener>();
        if (listener != null)
        {
            listener.enabled = true;
        }

        SpectatorCameraController controller =
            spectator.AddComponent<SpectatorCameraController>();
        controller.InitializeAngles();
        return controller;
    }

    public void Release()
    {
        if (xrRig != null)
        {
            xrRig.ReattachAfterSpectating();
            xrRig = null;
        }

        Destroy(gameObject);
    }

    void InitializeAngles()
    {
        Vector3 angles = transform.eulerAngles;
        yaw = angles.y;
        pitch = angles.x > 180f ? angles.x - 360f : angles.x;
    }

    void OnEnable()
    {
        if (VRInput.IsActive)
        {
            return;
        }

        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
    }

    void Update()
    {
        // リザルトやポーズで timeScale が 0 になっても視点操作は残したいので
        // 実時間で進める。
        float deltaTime = Time.unscaledDeltaTime;
        if (xrRig != null)
        {
            UpdateXRFlight(deltaTime);
            return;
        }

        UpdateLook(deltaTime);
        UpdateFlight(deltaTime);
    }

    /// <summary>
    /// VR 観戦: 左スティックで頭の向きへ水平移動、右スティック上下で昇降、左右でスナップターン、
    /// 左グリップを握っている間は加速。
    /// </summary>
    void UpdateXRFlight(float deltaTime)
    {
        if (xrRig.Origin == null || xrRig.HeadCamera == null || VRUINavigator.HasNavigableUI)
        {
            return;
        }

        Transform head = xrRig.HeadCamera.transform;
        Vector3 forward = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
        Vector3 right = Vector3.ProjectOnPlane(head.right, Vector3.up).normalized;
        Vector2 moveInput = VRInput.LeftStick;
        Vector2 turnInput = VRInput.RightStick;

        Vector3 move = (right * moveInput.x + forward * moveInput.y) * vrMoveSpeed;
        if (Mathf.Abs(turnInput.y) > Mathf.Abs(turnInput.x))
        {
            move += Vector3.up * (turnInput.y * verticalSpeed * 0.5f);
        }

        if (VRInput.LeftGripHeld)
        {
            move *= vrBoostMultiplier;
        }

        xrRig.Origin.transform.position += move * deltaTime;

        if (vrTurnLatched)
        {
            vrTurnLatched = Mathf.Abs(turnInput.x) >= 0.35f;
        }
        else if (Mathf.Abs(turnInput.x) >= 0.75f && Mathf.Abs(turnInput.x) > Mathf.Abs(turnInput.y))
        {
            vrTurnLatched = true;
            xrRig.Origin.RotateAroundCameraUsingOriginUp(Mathf.Sign(turnInput.x) * vrSnapTurnAngle);
        }
    }

    void UpdateLook(float deltaTime)
    {
        Vector2 mouseDelta = GetMouseDelta() * mouseSensitivity * deltaTime;
        yaw += mouseDelta.x;
        pitch = Mathf.Clamp(pitch - mouseDelta.y, -89f, 89f);
        transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
    }

    void UpdateFlight(float deltaTime)
    {
        Vector2 horizontal = GetHorizontalInput();
        Vector3 move = transform.right * horizontal.x + transform.forward * horizontal.y;
        move = Vector3.ClampMagnitude(move, 1f) * moveSpeed;
        move += Vector3.up * (GetVerticalInput() * verticalSpeed);

        if (IsBoostHeld())
        {
            move *= boostMultiplier;
        }

        // 壁の判定は行わない。避難済みのプレイヤーが施設内を俯瞰できるようにする。
        transform.position += move * deltaTime;
    }

    Vector2 GetHorizontalInput()
    {
#if ENABLE_INPUT_SYSTEM
        if (Keyboard.current != null)
        {
            Vector2 input = Vector2.zero;
            if (Keyboard.current.aKey.isPressed || Keyboard.current.leftArrowKey.isPressed)
            {
                input.x -= 1f;
            }
            if (Keyboard.current.dKey.isPressed || Keyboard.current.rightArrowKey.isPressed)
            {
                input.x += 1f;
            }
            if (Keyboard.current.sKey.isPressed || Keyboard.current.downArrowKey.isPressed)
            {
                input.y -= 1f;
            }
            if (Keyboard.current.wKey.isPressed || Keyboard.current.upArrowKey.isPressed)
            {
                input.y += 1f;
            }
            return Vector2.ClampMagnitude(input, 1f);
        }
#endif

#if ENABLE_LEGACY_INPUT_MANAGER
        return Vector2.ClampMagnitude(
            new Vector2(Input.GetAxisRaw("Horizontal"), Input.GetAxisRaw("Vertical")),
            1f);
#else
        return Vector2.zero;
#endif
    }

    float GetVerticalInput()
    {
#if ENABLE_INPUT_SYSTEM
        if (Keyboard.current != null)
        {
            float input = 0f;
            if (Keyboard.current.spaceKey.isPressed || Keyboard.current.eKey.isPressed)
            {
                input += 1f;
            }
            if (Keyboard.current.leftCtrlKey.isPressed || Keyboard.current.qKey.isPressed)
            {
                input -= 1f;
            }
            return input;
        }
#endif

#if ENABLE_LEGACY_INPUT_MANAGER
        float legacyInput = 0f;
        if (Input.GetKey(KeyCode.Space) || Input.GetKey(KeyCode.E))
        {
            legacyInput += 1f;
        }
        if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.Q))
        {
            legacyInput -= 1f;
        }
        return legacyInput;
#else
        return 0f;
#endif
    }

    bool IsBoostHeld()
    {
#if ENABLE_INPUT_SYSTEM
        if (Keyboard.current != null)
        {
            return Keyboard.current.leftShiftKey.isPressed;
        }
#endif

#if ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetKey(KeyCode.LeftShift);
#else
        return false;
#endif
    }

    Vector2 GetMouseDelta()
    {
#if ENABLE_INPUT_SYSTEM
        if (Mouse.current != null)
        {
            return Mouse.current.delta.ReadValue();
        }
#endif

#if ENABLE_LEGACY_INPUT_MANAGER
        return new Vector2(Input.GetAxis("Mouse X"), Input.GetAxis("Mouse Y"));
#else
        return Vector2.zero;
#endif
    }
}
