using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

/// <summary>
/// ローカルプレイヤーに XR リグを取り付け、HMD とコントローラーで操作できるようにする。
/// 移動・衝突は従来どおり PlayerMovement（Rigidbody）が担当し、ここでは
/// 頭の位置合わせ、スナップターン、右手レイと消火器の保持位置の受け渡しを行う。
/// </summary>
/// <remarks>
/// <para>
/// プレイヤーはカプセルを細くするため不均一に拡大縮小されている（シーンでは 0.5, 1, 0.5）。
/// リグをそのまま子にすると頭や手の動きまで横方向に半分に縮み、コントローラーの見た目も歪むので、
/// 拡大率を打ち消す親（XR Rig Anchor）を挟んで実寸で追従させる。
/// </para>
/// <para>
/// プレイヤーはリモート表示やシナリオ配置のために複製されることがある。
/// 複製側ではこのコンポーネントが XR リグを取り除いてから自分自身も削除する。
/// </para>
/// </remarks>
[DefaultExecutionOrder(-9000)]
[DisallowMultipleComponent]
public sealed class VRPlayerRig : MonoBehaviour
{
    const float SnapTurnAngle = 45f;
    const float SnapTurnPressThreshold = 0.75f;
    const float SnapTurnReleaseThreshold = 0.35f;
    const string RigAnchorName = "XR Rig Anchor";
    // 腕で方向を示すときの右肩の位置（頭の中心から右へ）。
    const float ShoulderOffset = 0.18f;
    // 右肩から右手までの水平距離がこれより短いときは、腕を伸ばしていないとみなす。
    const float MinArmExtension = 0.2f;
    static readonly Vector3 HoldPointOffset = new Vector3(0f, -0.04f, 0.08f);
    static readonly Quaternion HoldPointRotation = Quaternion.Euler(10f, 0f, 0f);
    // 消火器は底面が原点なので、そのままでは手の上に乗って見える。高さの 30% ぶん下げて持たせる。
    const float HoldHeightDropRatio = 0.3f;

    static VRPlayerRig active;

    readonly VRRigUtility.RecenterRequest recenter = new VRRigUtility.RecenterRequest();

    Transform rigAnchor;
    XROrigin origin;
    Camera headCamera;
    Rigidbody body;
    PlayerMovement movement;
    MeshRenderer bodyRenderer;
    bool bodyRendererHidden;
    Vector3 authoredCameraLocalPosition;
    Transform leftController;
    Transform rightController;
    Transform rightRayOrigin;
    Transform holdPoint;
    PlayerExtinguisherController extinguisherController;
    bool snapTurnLatched;
    bool detached;

    /// <summary>現在のローカルプレイヤーのリグ（XR 動作中のみ）。</summary>
    public static VRPlayerRig Active => active;

    public XROrigin Origin => origin;
    public Camera HeadCamera => headCamera;
    /// <summary>左手コントローラー（追跡が途切れている間は非アクティブになる）。</summary>
    public Transform LeftController => leftController;
    public bool IsDetached => detached;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        active = null;
    }

    void Awake()
    {
        if (!IsAuthoritativePlayer())
        {
            StripFromClone();
            Destroy(this);
            return;
        }

        active = this;
        movement = GetComponent<PlayerMovement>();
        body = GetComponent<Rigidbody>();
        bodyRenderer = GetComponent<MeshRenderer>();
        headCamera = GetComponentInChildren<Camera>(true);
        if (headCamera != null)
        {
            authoredCameraLocalPosition = headCamera.transform.localPosition;
        }

        rigAnchor = CreateRigAnchor();
        origin = VRRigUtility.CreateRig(rigAnchor, headCamera);
        if (origin == null)
        {
            return;
        }

        FindHands();
        CreateHoldPoint();
        ConfigureGameplayComponents();
    }

    void OnEnable()
    {
        Application.onBeforeRender += UpdateHoldPoint;
        VRRigUtility.SetTrackingOriginListener(HandleTrackingOriginUpdated, true);
    }

    void OnDisable()
    {
        Application.onBeforeRender -= UpdateHoldPoint;
        VRRigUtility.SetTrackingOriginListener(HandleTrackingOriginUpdated, false);
    }

    void OnDestroy()
    {
        if (active == this)
        {
            active = null;
        }

        VRInput.UnregisterRightHand(rightRayOrigin);
    }

    void Update()
    {
        if (origin == null || detached || !VRInput.IsActive)
        {
            return;
        }

        UpdateSnapTurn();
    }

    void LateUpdate()
    {
        if (origin == null)
        {
            return;
        }

        if (!detached && recenter.ConsumeWhenReady())
        {
            VRRigUtility.AlignHead(origin, transform.position, transform.forward);
        }

        UpdateHoldPoint();
    }

    /// <summary>観戦モード: プレイヤー本体を残したまま、XR リグだけを自由に動かせるようにする。</summary>
    public void DetachForSpectating()
    {
        if (detached || origin == null)
        {
            return;
        }

        detached = true;
        origin.transform.SetParent(null, true);
    }

    public void ReattachAfterSpectating()
    {
        if (!detached || origin == null)
        {
            return;
        }

        detached = false;
        origin.transform.SetParent(rigAnchor, false);
        origin.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
        recenter.Request();
    }

    /// <summary>
    /// 右手で示した水平方向。右肩から右手へ向かう向き（腕を伸ばした方向）を返す。
    /// 腕を伸ばしていない（右手が肩の近くにある）ときは、コントローラーの指す向きを使う。
    /// </summary>
    /// <param name="handPosition">右手（コントローラー）の位置。</param>
    /// <returns>右手が追跡できていないなどで方向を決められないときは false。</returns>
    public bool TryGetRightHandPointing(out Vector3 handPosition, out Vector3 direction)
    {
        handPosition = Vector3.zero;
        direction = Vector3.zero;
        if (origin == null || headCamera == null || rightController == null ||
            !rightController.gameObject.activeInHierarchy)
        {
            return false;
        }

        Transform head = headCamera.transform;
        Vector3 headRight = Vector3.ProjectOnPlane(head.right, Vector3.up);
        Vector3 shoulder = head.position + headRight.normalized * ShoulderOffset;
        handPosition = rightController.position;

        Vector3 arm = Vector3.ProjectOnPlane(handPosition - shoulder, Vector3.up);
        if (arm.magnitude >= MinArmExtension)
        {
            direction = arm.normalized;
            return true;
        }

        Transform pointer = rightRayOrigin != null ? rightRayOrigin : rightController;
        Vector3 pointing = Vector3.ProjectOnPlane(pointer.forward, Vector3.up);
        if (pointing.sqrMagnitude < 0.01f)
        {
            return false;
        }

        direction = pointing.normalized;
        return true;
    }

    bool IsAuthoritativePlayer()
    {
        bool anotherPlayerIsActive = active != null && active != this &&
                                     active.gameObject.scene == gameObject.scene;
        return !anotherPlayerIsActive &&
               ScenarioSceneCatalog.FindPlayerObject(gameObject.scene) == gameObject;
    }

    void StripFromClone()
    {
        PlayerExtinguisherController cloneExtinguisher =
            GetComponentInChildren<PlayerExtinguisherController>(true);
        foreach (XROrigin cloneOrigin in GetComponentsInChildren<XROrigin>(true))
        {
            // リモート表示では、デスクトップ版と同じ位置で消火器を持たせる。
            if (cloneExtinguisher != null && cloneExtinguisher.holdPoint != null &&
                cloneExtinguisher.holdPoint.IsChildOf(cloneOrigin.transform))
            {
                cloneExtinguisher.holdPoint = CreateDesktopHoldPoint();
            }

            // 拡大率を打ち消す親（XR Rig Anchor）ごと取り除く。
            Transform rigParent = cloneOrigin.transform.parent;
            GameObject rigRoot = rigParent != null && rigParent != transform && rigParent.name == RigAnchorName
                ? rigParent.gameObject
                : cloneOrigin.gameObject;
            rigRoot.SetActive(false);
            DestroyImmediate(rigRoot);
        }

        if (active != null && active.bodyRendererHidden)
        {
            MeshRenderer cloneRenderer = GetComponent<MeshRenderer>();
            if (cloneRenderer != null)
            {
                cloneRenderer.enabled = true;
            }
        }
    }

    Transform CreateDesktopHoldPoint()
    {
        Vector3 cameraLocalPosition = active != null
            ? active.authoredCameraLocalPosition
            : Vector3.zero;
        Transform point = new GameObject("Extinguisher Hold Point").transform;
        point.SetParent(transform, false);
        point.SetLocalPositionAndRotation(
            cameraLocalPosition + PlayerExtinguisherController.DefaultHoldPointOffset,
            Quaternion.identity);
        return point;
    }

    /// <summary>
    /// プレイヤーの足元に、プレイヤーの拡大率を打ち消す親を作る（ここから下は実寸になる）。
    /// プレイヤーは Y 軸まわりにしか回らないので、軸ごとの逆数で打ち消せる。
    /// </summary>
    Transform CreateRigAnchor()
    {
        Vector3 scale = transform.lossyScale;
        Transform anchor = new GameObject(RigAnchorName).transform;
        anchor.SetParent(transform, false);
        anchor.localPosition = FindFloorLocalPosition();
        anchor.localScale = new Vector3(
            1f / Mathf.Max(Mathf.Abs(scale.x), 0.0001f),
            1f / Mathf.Max(Mathf.Abs(scale.y), 0.0001f),
            1f / Mathf.Max(Mathf.Abs(scale.z), 0.0001f));
        return anchor;
    }

    Vector3 FindFloorLocalPosition()
    {
        foreach (Collider candidate in GetComponents<Collider>())
        {
            if (candidate is CharacterController || candidate.isTrigger || !candidate.enabled)
            {
                continue;
            }

            Vector3 bottom = transform.position;
            bottom.y = candidate.bounds.min.y;
            return transform.InverseTransformPoint(bottom);
        }

        return Vector3.zero;
    }

    void FindHands()
    {
        foreach (NearFarInteractor interactor in
                 origin.GetComponentsInChildren<NearFarInteractor>(true))
        {
            Transform controller = interactor.transform.parent != null
                ? interactor.transform.parent
                : interactor.transform;
            if (interactor.handedness == InteractorHandedness.Left && leftController == null)
            {
                leftController = controller;
            }
            else if (interactor.handedness == InteractorHandedness.Right && rightRayOrigin == null)
            {
                rightRayOrigin = interactor.transform;
                rightController = controller;
                VRInput.RegisterRightHand(rightRayOrigin, interactor);
            }
        }

        if (rightRayOrigin == null)
        {
            Debug.LogWarning("VRPlayerRig: 右手の Near-Far Interactor が見つかりません。", origin);
        }

        if (leftController == null)
        {
            Debug.LogWarning("VRPlayerRig: 左手の Near-Far Interactor が見つかりません。", origin);
        }
    }

    void CreateHoldPoint()
    {
        Transform parent = origin.CameraFloorOffsetObject != null
            ? origin.CameraFloorOffsetObject.transform
            : origin.transform;

        // コントローラーは追跡が途切れると非表示になるため、保持位置は子にせず姿勢だけを追従させる。
        holdPoint = new GameObject("VR Extinguisher Hold Point").transform;
        holdPoint.SetParent(parent, false);
        UpdateHoldPoint();
    }

    void UpdateHoldPoint()
    {
        if (holdPoint == null || rightController == null ||
            !rightController.gameObject.activeInHierarchy)
        {
            return;
        }

        Quaternion rotation = rightController.rotation * HoldPointRotation;
        float drop = extinguisherController != null
            ? extinguisherController.HeldExtinguisherHeight * HoldHeightDropRatio
            : 0f;
        holdPoint.SetPositionAndRotation(
            rightController.TransformPoint(HoldPointOffset) + rotation * (Vector3.down * drop),
            rotation);
    }

    void ConfigureGameplayComponents()
    {
        MouseLook mouseLook = GetComponentInChildren<MouseLook>(true);
        if (mouseLook != null)
        {
            mouseLook.enabled = false;
        }

        // 自分の体のカプセルが視界に入らないようにする（複製側では StripFromClone で戻す）。
        if (bodyRenderer != null && bodyRenderer.enabled)
        {
            bodyRenderer.enabled = false;
            bodyRendererHidden = true;
        }

        if (movement != null && headCamera != null)
        {
            movement.movementOrientation = headCamera.transform;
        }

        extinguisherController = GetComponentInChildren<PlayerExtinguisherController>(true);
        if (extinguisherController != null)
        {
            if (rightRayOrigin != null)
            {
                extinguisherController.aimTransform = rightRayOrigin;
            }

            extinguisherController.holdPoint = holdPoint;
        }

        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = false;
    }

    void UpdateSnapTurn()
    {
        // 移動できない状態（リザルト・観戦・一時停止など）や、スティックで UI を選んでいる間は向きも変えない。
        if ((movement != null && !movement.enabled) || VRUINavigator.HasNavigableUI)
        {
            snapTurnLatched = false;
            return;
        }

        float input = VRInput.RightStick.x;
        if (snapTurnLatched)
        {
            if (Mathf.Abs(input) < SnapTurnReleaseThreshold)
            {
                snapTurnLatched = false;
            }

            return;
        }

        if (Mathf.Abs(input) < SnapTurnPressThreshold)
        {
            return;
        }

        snapTurnLatched = true;
        RotateAroundHead(Mathf.Sign(input) * SnapTurnAngle);
    }

    void RotateAroundHead(float angle)
    {
        Vector3 pivot = headCamera != null ? headCamera.transform.position : transform.position;
        Quaternion delta = Quaternion.AngleAxis(angle, Vector3.up);
        Vector3 position = pivot + delta * (transform.position - pivot);
        Quaternion rotation = delta * transform.rotation;

        if (body != null)
        {
            body.position = position;
            body.rotation = rotation;
        }

        transform.SetPositionAndRotation(position, rotation);
    }

    void HandleTrackingOriginUpdated(XRInputSubsystem _)
    {
        // Meta ボタン長押しなどでシステム側の正面がリセットされたら、プレイヤーの向きに合わせ直す。
        recenter.Request();
    }
}
