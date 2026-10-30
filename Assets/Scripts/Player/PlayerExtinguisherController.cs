using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif
#if UNITY_EDITOR
using UnityEditor;
#endif

public class PlayerExtinguisherController : MonoBehaviour
{
    /// <summary>デスクトップ操作時の消火器の保持位置（カメラからの相対位置）。</summary>
    public static readonly Vector3 DefaultHoldPointOffset = new Vector3(0.35f, -0.85f, 0.75f);

    public Camera aimCamera;
    [Tooltip("Optional controller ray origin. The XR rig assigns the right controller.")]
    public Transform aimTransform;
    public Transform holdPoint;
    public string extinguisherNameKeyword = "fire_extinguisher";
    public float pickupRange = 3f;
    public float dropDistance = 1f;
    public float fireRange = 6f;
    public float sprayEffectRange = 9f;
    public float dischargeDuration = 30f;
    public float extinguishHitRadius = 1.25f;
    public LayerMask pickupLayers = Physics.DefaultRaycastLayers;
    public LayerMask targetLayers = Physics.DefaultRaycastLayers;
    public KeyCode dropKey = KeyCode.Z;
    public Color sprayColor = Color.white;
    public float sprayDuration = 0.2f;
    public float sprayWidth = 0.08f;
    public bool addMissingCollidersOnStart = true;
    public GameObject pressurisedSteamPrefab;
    public string pressurisedSteamPrefabPath = "Assets/Prefab/PressurisedSteam.prefab";

    GameObject heldExtinguisher;
    Transform originalParent;
    Rigidbody heldBody;
    Collider[] heldColliders;
    LineRenderer sprayLine;
    GameObject steamEffect;
    ParticleSystem[] steamParticles;
    ExtinguisherAnimationController extinguisherAnimation;
    float sprayEndTime;
    float dischargeRemaining;

    public GameObject HeldExtinguisher => heldExtinguisher;

    /// <summary>持っている消火器の高さ（m）。拾った時点の見た目の大きさから測る。持っていなければ 0。</summary>
    public float HeldExtinguisherHeight { get; private set; }

    /// <summary>安全ピンを抜き終えたか。ToDo表示の「消火器：使用可能です」に対応する。</summary>
    public bool IsExtinguisherUsable =>
        heldExtinguisher != null &&
        extinguisherAnimation != null &&
        extinguisherAnimation.IsPinPulled;

    public bool IsReadyToDischarge =>
        heldExtinguisher != null &&
        extinguisherAnimation != null &&
        extinguisherAnimation.IsReadyToDischarge;

    void Awake()
    {
        if (aimCamera == null)
        {
            aimCamera = GetComponentInChildren<Camera>();
        }

        if (aimCamera == null)
        {
            aimCamera = Camera.main;
        }

        if (holdPoint == null)
        {
            CreateHoldPoint();
        }

        if (addMissingCollidersOnStart)
        {
            AddMissingExtinguisherColliders();
        }

        LoadSteamPrefabIfNeeded();
        CreateSprayLine();
    }

    void Update()
    {
        if (heldExtinguisher == null)
        {
            if (WasLeftClickPressed())
            {
                TryPickUpExtinguisher();
            }
        }
        else
        {
            UpdateHeldExtinguisherOperation();
        }

        if (heldExtinguisher != null && WasDropPressed())
        {
            DropExtinguisher();
        }

        UpdateSprayLine();
    }

    void TryPickUpExtinguisher()
    {
        GameObject extinguisher = FindAimedExtinguisher();

        if (extinguisher == null)
        {
            return;
        }

        if (GameMultiplayerController.TryRequestExtinguisherPickup(this, extinguisher))
        {
            return;
        }

        ApplyNetworkPickup(extinguisher);
    }

    public void ApplyNetworkPickup(GameObject extinguisher)
    {
        if (extinguisher == null || heldExtinguisher == extinguisher)
        {
            return;
        }

        if (heldExtinguisher != null)
        {
            return;
        }

        heldExtinguisher = extinguisher;
        HeldExtinguisherHeight = MeasureHeight(extinguisher);
        originalParent = heldExtinguisher.transform.parent;
        heldBody = heldExtinguisher.GetComponent<Rigidbody>();
        heldColliders = heldExtinguisher.GetComponentsInChildren<Collider>();

        heldExtinguisher.transform.SetParent(holdPoint);
        heldExtinguisher.transform.localPosition = Vector3.zero;
        heldExtinguisher.transform.localRotation = Quaternion.identity;

        if (heldBody != null)
        {
            heldBody.isKinematic = true;
            heldBody.useGravity = false;
            heldBody.linearVelocity = Vector3.zero;
            heldBody.angularVelocity = Vector3.zero;
        }

        SetHeldCollidersEnabled(false);
        dischargeRemaining = dischargeDuration;
        extinguisherAnimation = ExtinguisherAnimationController.EnsureOn(heldExtinguisher);
        extinguisherAnimation?.ResetToStowed();
        OfficialTrainingSessionTracker.TryRecordExtinguisherPickup(transform);
    }

    static float MeasureHeight(GameObject extinguisher)
    {
        bool hasBounds = false;
        Bounds bounds = default;
        foreach (Renderer renderer in extinguisher.GetComponentsInChildren<Renderer>())
        {
            if (renderer is ParticleSystemRenderer || renderer is LineRenderer ||
                renderer is TrailRenderer)
            {
                continue;
            }

            if (hasBounds)
            {
                bounds.Encapsulate(renderer.bounds);
            }
            else
            {
                bounds = renderer.bounds;
                hasBounds = true;
            }
        }

        return hasBounds ? bounds.size.y : 0f;
    }

    void UpdateHeldExtinguisherOperation()
    {
        if (extinguisherAnimation == null)
        {
            // An unprepared extinguisher must never bypass the pin/hose steps.
            return;
        }

        // F-05 の操作順序判定のため、確定した準備段階を毎フレーム記録する。
        OfficialTrainingSessionTracker.TryRecordExtinguisherPreparation(
            transform,
            extinguisherAnimation.IsPinPulled,
            extinguisherAnimation.IsReadyToDischarge);

        // トリガー（デスクトップでは左クリック）1回目で安全ピンを抜き、2回目でホースを抜く。
        // 取得したフレームは上の分岐を通らないので、拾った直後に
        // ピン抜きまで進んでしまうことはない。
        if (WasLeftClickPressed())
        {
            TryAdvanceHeldExtinguisherPreparation();
        }

        // ホースを抜き終えるまでは放射しない。2回目のクリックを押したままなら、
        // ホースが出そろった時点でそのまま放射へ移る。
        if (extinguisherAnimation.IsReadyToDischarge && IsLeftClickHeld())
        {
            FireExtinguisher();
        }
    }

    public bool TryAdvanceHeldExtinguisherPreparation()
    {
        if (heldExtinguisher == null || extinguisherAnimation == null)
        {
            return false;
        }

        switch (extinguisherAnimation.Phase)
        {
            case ExtinguisherAnimationController.OperationPhase.Stowed:
                return RequestPreparationPhase(
                    ExtinguisherAnimationController.OperationPhase.PullingPin);

            case ExtinguisherAnimationController.OperationPhase.PinPulled:
                return RequestPreparationPhase(
                    ExtinguisherAnimationController.OperationPhase.PullingHose);

            default:
                return false;
        }
    }

    /// <summary>
    /// マルチプレイ時はHostが段階を確定して全員へ配信するため、自分の画面でも
    /// 配信を待ってから再生する。拾う・落とすと同じ流れに揃えることで、
    /// 自分と相手で同じポーズが再生される。
    /// </summary>
    bool RequestPreparationPhase(
        ExtinguisherAnimationController.OperationPhase requestedPhase)
    {
        if (GameMultiplayerController.TryRequestExtinguisherPreparation(
                this,
                heldExtinguisher,
                requestedPhase))
        {
            return true;
        }

        return extinguisherAnimation.BeginPhase(requestedPhase);
    }

    GameObject FindAimedExtinguisher()
    {
        if (aimCamera == null)
        {
            return null;
        }

        Ray aimRay = GetAimRay();
        RaycastHit[] hits = Physics.RaycastAll(
            aimRay,
            pickupRange,
            pickupLayers,
            QueryTriggerInteraction.Ignore);
        System.Array.Sort(hits, CompareRaycastHitDistance);

        foreach (RaycastHit hit in hits)
        {
            if (hit.collider == null)
            {
                continue;
            }

            Transform hitTransform = hit.collider.transform;
            if (hitTransform == transform || hitTransform.IsChildOf(transform))
            {
                // The camera can start inside the player's own colliders.
                continue;
            }

            GameObject hitRoot = GetExtinguisherRoot(hitTransform);
            if (hitRoot != null)
            {
                return hitRoot;
            }

            // Do not allow picking an extinguisher through a wall or another object.
            break;
        }

        return null;
    }

    static int CompareRaycastHitDistance(RaycastHit left, RaycastHit right)
    {
        return left.distance.CompareTo(right.distance);
    }

    void AddMissingExtinguisherColliders()
    {
        Renderer[] renderers = FindObjectsByType<Renderer>();

        foreach (Renderer item in renderers)
        {
            if (item == null)
            {
                continue;
            }

            if (GetExtinguisherRoot(item.transform) == null)
            {
                continue;
            }

            if (item.GetComponent<Collider>() == null)
            {
                BoxCollider collider = item.gameObject.AddComponent<BoxCollider>();
                MeshFilter meshFilter = item.GetComponent<MeshFilter>();

                if (meshFilter != null && meshFilter.sharedMesh != null)
                {
                    collider.center = meshFilter.sharedMesh.bounds.center;
                    collider.size = meshFilter.sharedMesh.bounds.size;
                }
            }
        }
    }

    GameObject GetExtinguisherRoot(Transform target)
    {
        return ResolveExtinguisherRoot(target, extinguisherNameKeyword);
    }

    /// <summary>
    /// Resolves both the original scene extinguisher and scenario-created copies.
    /// Scenario copies are renamed, so their marker/tag is the authoritative identity.
    /// </summary>
    public static GameObject ResolveExtinguisherRoot(
        Transform target,
        string preferredNameKeyword = "fire_extinguisher")
    {
        if (target == null)
        {
            return null;
        }

        ScenarioObjectMarker marker = target.GetComponentInParent<ScenarioObjectMarker>(true);
        if (marker != null && marker.Record != null &&
            marker.Record.kind == ScenarioObjectKind.Extinguisher)
        {
            return marker.gameObject;
        }

        Transform current = target;

        while (current != null)
        {
            try
            {
                if (current.CompareTag("Extinguisher"))
                {
                    return current.gameObject;
                }
            }
            catch (UnityException)
            {
                // Older scenes may not define the optional Extinguisher tag.
            }

            current = current.parent;
        }

        current = target;

        while (current != null)
        {
            string objectName = current.name;
            bool preferredNameMatches =
                !string.IsNullOrWhiteSpace(preferredNameKeyword) &&
                objectName.IndexOf(
                    preferredNameKeyword,
                    System.StringComparison.OrdinalIgnoreCase) >= 0;
            bool conventionalNameMatches =
                objectName.Equals("Extinguisher", System.StringComparison.OrdinalIgnoreCase) ||
                objectName.Contains("消火器");

            if (preferredNameMatches || conventionalNameMatches)
            {
                return current.gameObject;
            }

            current = current.parent;
        }

        return null;
    }

    void FireExtinguisher()
    {
        if (aimCamera == null || heldExtinguisher == null)
        {
            return;
        }
        if (dischargeRemaining <= 0f)
        {
            return;
        }
        dischargeRemaining = Mathf.Max(0f, dischargeRemaining - Time.deltaTime);
        OfficialTrainingSessionTracker.TryRecordExtinguisherDischarge(transform);

        Ray aimRay = GetAimRay();
        Vector3 effectEndPoint = aimRay.origin + aimRay.direction * sprayEffectRange;

        if (Physics.SphereCast(aimRay, extinguishHitRadius, out RaycastHit hit,
            fireRange, targetLayers, QueryTriggerInteraction.Collide))
        {
            effectEndPoint = hit.point;
            if (!SendExtinguisherHit(hit.collider, hit.point))
            {
                FireExtinguishable nearbyFire = FindNearestFire(hit.point, extinguishHitRadius * 2f);
                if (nearbyFire != null)
                {
                    OfficialTrainingSessionTracker.TryRecordFireTarget(transform, nearbyFire);
                    if (!GameMultiplayerController.TrySubmitExtinguisherHit(
                            nearbyFire,
                            hit.point,
                            Time.deltaTime))
                    {
                        nearbyFire.ReceiveExtinguisherSpray();
                    }
                }
            }
        }

        ShowSprayLine(effectEndPoint);
        ShowSteamEffect(aimRay.direction);
        // 噴射は毎フレーム続く演出なので、自分の画面は待たずに描き、
        // 他プレイヤーへは間引いた頻度で配信する。
        GameMultiplayerController.TrySubmitExtinguisherSpray(
            this,
            heldExtinguisher,
            effectEndPoint);
    }

    /// <summary>
    /// ネットワークで受け取った放射演出を再生する。所有者以外の端末では
    /// このコンポーネントは無効化されていてUpdateが回らないため、
    /// 消灯は <see cref="TickNetworkSpray"/> が担当する。
    /// </summary>
    public void ApplyNetworkSpray(Vector3 endPoint)
    {
        if (heldExtinguisher == null)
        {
            return;
        }

        Vector3 direction = endPoint - GetSprayOrigin();
        if (direction.sqrMagnitude <= 0.0001f)
        {
            direction = transform.forward;
        }

        ShowSprayLine(endPoint);
        ShowSteamEffect(direction.normalized);
    }

    /// <summary>
    /// 無効化されたコントローラーの放射演出を時間切れで消すために外部から呼ばれる。
    /// </summary>
    public void TickNetworkSpray()
    {
        UpdateSprayLine();
    }

    /// <summary>停止・切断・避難時に放射演出を即時停止する。</summary>
    public void StopNetworkSpray()
    {
        HideSprayEffects();
    }

    bool SendExtinguisherHit(Collider targetCollider, Vector3 hitPoint)
    {
        FireExtinguishable fire = targetCollider.GetComponentInParent<FireExtinguishable>();

        if (fire != null)
        {
            OfficialTrainingSessionTracker.TryRecordFireTarget(transform, fire);
            if (!GameMultiplayerController.TrySubmitExtinguisherHit(
                    fire,
                    hitPoint,
                    Time.deltaTime))
            {
                fire.ReceiveExtinguisherSpray();
            }
            return true;
        }

        targetCollider.SendMessageUpwards("Extinguish", SendMessageOptions.DontRequireReceiver);
        targetCollider.SendMessageUpwards("TakeExtinguisherHit", SendMessageOptions.DontRequireReceiver);
        return false;
    }

    FireExtinguishable FindNearestFire(Vector3 point, float radius)
    {
        FireExtinguishable nearest = null;
        float bestSqr = radius * radius;
        foreach (FireExtinguishable fire in FindObjectsByType<FireExtinguishable>())
        {
            if (fire == null || fire.IsExtinguished || fire.IsUnextinguishable) continue;
            float sqr = (fire.transform.position - point).sqrMagnitude;
            if (sqr <= bestSqr)
            {
                bestSqr = sqr;
                nearest = fire;
            }
        }
        return nearest;
    }

    public void DropExtinguisher()
    {
        Vector3 forward = aimCamera != null ? aimCamera.transform.forward : transform.forward;
        forward.y = 0f;

        if (forward.sqrMagnitude <= 0.001f)
        {
            forward = transform.forward;
        }

        forward.Normalize();

        Vector3 dropPosition = transform.position + forward * dropDistance;
        Quaternion dropRotation = Quaternion.LookRotation(forward, Vector3.up);
        if (GameMultiplayerController.TryRequestExtinguisherDrop(
                this,
                heldExtinguisher,
                dropPosition,
                dropRotation))
        {
            return;
        }

        ApplyNetworkDrop(dropPosition, dropRotation);
    }

    public void ApplyNetworkDrop(Vector3 dropPosition, Quaternion dropRotation)
    {
        if (heldExtinguisher == null)
        {
            return;
        }

        heldExtinguisher.transform.SetParent(originalParent);
        heldExtinguisher.transform.position = dropPosition;
        heldExtinguisher.transform.rotation = dropRotation;

        if (heldBody != null)
        {
            heldBody.isKinematic = false;
            heldBody.useGravity = true;
        }

        SetHeldCollidersEnabled(true);
        HideSprayEffects();

        extinguisherAnimation?.ResetToStowed();

        heldExtinguisher = null;
        HeldExtinguisherHeight = 0f;
        originalParent = null;
        heldBody = null;
        heldColliders = null;
        extinguisherAnimation = null;
    }

    void CreateHoldPoint()
    {
        GameObject holdObject = new GameObject("Extinguisher Hold Point");
        Transform parent = aimCamera != null ? aimCamera.transform : transform;
        holdObject.transform.SetParent(parent);
        holdObject.transform.localPosition = DefaultHoldPointOffset;
        holdObject.transform.localRotation = Quaternion.identity;
        holdPoint = holdObject.transform;
    }

    void CreateSprayLine()
    {
        GameObject sprayObject = new GameObject("Extinguisher Spray Line");
        sprayObject.transform.SetParent(transform);

        sprayLine = sprayObject.AddComponent<LineRenderer>();
        sprayLine.positionCount = 2;
        sprayLine.useWorldSpace = true;
        sprayLine.startWidth = sprayWidth;
        sprayLine.endWidth = sprayWidth * 0.25f;
        sprayLine.startColor = sprayColor;
        sprayLine.endColor = new Color(sprayColor.r, sprayColor.g, sprayColor.b, 0f);
        sprayLine.enabled = false;

        Shader shader = Shader.Find("Sprites/Default");
        if (shader != null)
        {
            sprayLine.material = new Material(shader);
            sprayLine.material.color = sprayColor;
        }
    }

    void ShowSprayLine(Vector3 endPoint)
    {
        if (sprayLine == null)
        {
            CreateSprayLine();
        }

        sprayLine.SetPosition(0, GetSprayOrigin());
        sprayLine.SetPosition(1, endPoint);
        sprayLine.enabled = true;
        sprayEndTime = Time.time + sprayDuration;
    }

    Vector3 GetSprayOrigin()
    {
        if (extinguisherAnimation != null && extinguisherAnimation.Nozzle != null)
        {
            return extinguisherAnimation.Nozzle.position;
        }
        if (holdPoint != null)
        {
            return holdPoint.position;
        }
        return aimCamera != null ? aimCamera.transform.position : transform.position;
    }

    void HideSprayEffects()
    {
        if (sprayLine != null)
        {
            sprayLine.enabled = false;
        }
        if (steamEffect != null && steamEffect.activeSelf)
        {
            StopSteamEffect();
        }
        sprayEndTime = 0f;
    }

    void UpdateSprayLine()
    {
        if (sprayLine != null && sprayLine.enabled && Time.time >= sprayEndTime)
        {
            sprayLine.enabled = false;
        }

        if (steamEffect != null && steamEffect.activeSelf && Time.time >= sprayEndTime)
        {
            StopSteamEffect();
        }
    }

    void LoadSteamPrefabIfNeeded()
    {
#if UNITY_EDITOR
        if (pressurisedSteamPrefab == null && !string.IsNullOrEmpty(pressurisedSteamPrefabPath))
        {
            pressurisedSteamPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(pressurisedSteamPrefabPath);
        }
#endif
    }

    void ShowSteamEffect(Vector3 direction)
    {
        if (pressurisedSteamPrefab == null)
        {
            return;
        }

        if (steamEffect == null)
        {
            steamEffect = Instantiate(pressurisedSteamPrefab);
            steamParticles = steamEffect.GetComponentsInChildren<ParticleSystem>();
        }

        Transform effectParent = extinguisherAnimation != null &&
                                 extinguisherAnimation.Nozzle != null
            ? extinguisherAnimation.Nozzle
            : holdPoint != null
                ? holdPoint
                : transform;
        steamEffect.transform.SetParent(effectParent);
        steamEffect.transform.localPosition = Vector3.zero;
        steamEffect.transform.rotation = Quaternion.LookRotation(direction, Vector3.up);

        if (!steamEffect.activeSelf)
        {
            steamEffect.SetActive(true);
        }

        foreach (ParticleSystem particle in steamParticles)
        {
            if (particle != null && !particle.isPlaying)
            {
                particle.Play();
            }
        }
    }

    void StopSteamEffect()
    {
        foreach (ParticleSystem particle in steamParticles)
        {
            if (particle != null)
            {
                particle.Stop();
            }
        }

        steamEffect.SetActive(false);
    }

    void SetHeldCollidersEnabled(bool enabled)
    {
        if (heldColliders == null)
        {
            return;
        }

        foreach (Collider item in heldColliders)
        {
            if (item != null)
            {
                item.enabled = enabled;
            }
        }
    }

    bool WasLeftClickPressed()
    {
        if (VRInput.IsActive)
        {
            return VRInput.TriggerPressedThisFrame &&
                   !VRInput.IsPointerOverInteractiveUI;
        }

#if ENABLE_INPUT_SYSTEM
        if (Mouse.current != null)
        {
            return Mouse.current.leftButton.wasPressedThisFrame;
        }
#endif

#if ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetMouseButtonDown(0);
#else
        return false;
#endif
    }

    bool IsLeftClickHeld()
    {
        if (VRInput.IsActive)
        {
            return VRInput.TriggerHeld &&
                   !VRInput.IsPointerOverInteractiveUI;
        }

#if ENABLE_INPUT_SYSTEM
        if (Mouse.current != null)
        {
            return Mouse.current.leftButton.isPressed;
        }
#endif

#if ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetMouseButton(0);
#else
        return false;
#endif
    }

    bool WasDropPressed()
    {
        if (VRInput.IsActive)
        {
            return VRInput.GripPressedThisFrame;
        }

#if ENABLE_INPUT_SYSTEM
        if (Keyboard.current != null)
        {
            return Keyboard.current.zKey.wasPressedThisFrame;
        }
#endif

#if ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetKeyDown(dropKey);
#else
        return false;
#endif
    }

    Ray GetAimRay()
    {
        if (aimTransform != null)
        {
            return new Ray(aimTransform.position, aimTransform.forward);
        }

        return VRInput.GetInteractionRay(aimCamera);
    }
}
