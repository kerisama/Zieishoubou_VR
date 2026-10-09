using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// supermarket2 内のドアを、照準先へのトリガー（デスクトップでは左クリック）で開閉できるようにする。
/// FBXのドア階層を実行時に検出するため、モデルを再配置した場合も個別設定は不要。
/// </summary>
[DisallowMultipleComponent]
public sealed class SupermarketDoorInteractor : MonoBehaviour
{
    const string SupermarketObjectName = "supermarket2";
    const string SlidingDoorName = "Door_Entrance";

    [SerializeField, Min(0.5f)] float interactionRange = 3f;
    [SerializeField, Min(0.05f)] float openSeconds = 0.65f;
    [SerializeField, Range(15f, 120f)] float swingOpenAngle = 90f;

    readonly List<DoorMotion> doors = new List<DoorMotion>();
    readonly Dictionary<Collider, DoorMotion> colliderToDoor =
        new Dictionary<Collider, DoorMotion>();

    Camera interactionCamera;
    PlayerExtinguisherController extinguisherController;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void RegisterSceneInstaller()
    {
        SceneManager.sceneLoaded -= InstallForScene;
        SceneManager.sceneLoaded += InstallForScene;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void InstallForInitiallyLoadedScenes()
    {
        for (int index = 0; index < SceneManager.sceneCount; index++)
        {
            InstallForScene(SceneManager.GetSceneAt(index), LoadSceneMode.Additive);
        }
    }

    static void InstallForScene(Scene scene, LoadSceneMode _)
    {
        if (!scene.IsValid() || !scene.isLoaded)
        {
            return;
        }

        foreach (GameObject sceneRoot in scene.GetRootGameObjects())
        {
            Transform[] transforms = sceneRoot.GetComponentsInChildren<Transform>(true);
            foreach (Transform candidate in transforms)
            {
                if (!candidate.name.Equals(SupermarketObjectName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (candidate.GetComponent<SupermarketDoorInteractor>() == null)
                {
                    candidate.gameObject.AddComponent<SupermarketDoorInteractor>();
                }
            }
        }
    }

    void Awake()
    {
        DiscoverDoors();
    }

    void Update()
    {
        foreach (DoorMotion door in doors)
        {
            door.UpdateMotion(Time.deltaTime, openSeconds);
        }

        if (!WasLeftClickPressed() || ShouldReserveClickForAnotherInteraction())
        {
            return;
        }

        DoorMotion aimedDoor = FindAimedDoor();
        if (aimedDoor == null)
        {
            return;
        }

        Vector3 observerPosition = interactionCamera != null
            ? interactionCamera.transform.position
            : transform.position;
        aimedDoor.Toggle(observerPosition, swingOpenAngle);
    }

    void DiscoverDoors()
    {
        doors.Clear();
        colliderToDoor.Clear();

        Transform[] transforms = GetComponentsInChildren<Transform>(true);
        foreach (Transform candidate in transforms)
        {
            if (!IsDoorRoot(candidate))
            {
                continue;
            }

            Transform leftLeaf = FindDirectChild(candidate, candidate.name + "_LeafL");
            Transform rightLeaf = FindDirectChild(candidate, candidate.name + "_LeafR");
            if (leftLeaf == null && rightLeaf == null)
            {
                continue;
            }

            bool isSliding = candidate.name.Equals(SlidingDoorName, StringComparison.Ordinal);
            DoorMotion door = new DoorMotion(candidate, leftLeaf, rightLeaf, isSliding);
            doors.Add(door);

            foreach (Collider doorCollider in candidate.GetComponentsInChildren<Collider>(true))
            {
                if (doorCollider != null)
                {
                    colliderToDoor[doorCollider] = door;
                }
            }
        }

        if (doors.Count > 0)
        {
            Debug.Log($"supermarket2: {doors.Count} doors are ready for left-click interaction.", this);
        }
    }

    DoorMotion FindAimedDoor()
    {
        if (interactionCamera == null)
        {
            interactionCamera = Camera.main;
        }

        if (interactionCamera == null)
        {
            return null;
        }

        Ray ray = MetaQuestInput.GetInteractionRay(interactionCamera);
        RaycastHit[] hits = Physics.RaycastAll(
            ray,
            interactionRange,
            Physics.DefaultRaycastLayers,
            QueryTriggerInteraction.Ignore);
        Array.Sort(hits, CompareRaycastHitDistance);

        Transform cameraRoot = interactionCamera.transform.root;
        foreach (RaycastHit hit in hits)
        {
            if (hit.collider == null)
            {
                continue;
            }

            Transform hitTransform = hit.collider.transform;
            if (hitTransform == cameraRoot || hitTransform.IsChildOf(cameraRoot))
            {
                continue;
            }

            // 最初の他オブジェクトで遮られている場合、壁越しには操作しない。
            return colliderToDoor.TryGetValue(hit.collider, out DoorMotion door) ? door : null;
        }

        return null;
    }

    bool ShouldReserveClickForAnotherInteraction()
    {
        // 消火器の準備・放射中は、同じトリガー入力でドアを誤操作しない。
        if (interactionCamera == null)
        {
            interactionCamera = Camera.main;
        }

        if (extinguisherController == null && interactionCamera != null)
        {
            extinguisherController =
                interactionCamera.transform.root.GetComponentInChildren<PlayerExtinguisherController>(true);
        }

        return extinguisherController != null && extinguisherController.HeldExtinguisher != null;
    }

    static bool IsDoorRoot(Transform candidate)
    {
        return candidate != null &&
               candidate.name.StartsWith("Door_", StringComparison.Ordinal) &&
               !candidate.name.EndsWith("_LeafL", StringComparison.Ordinal) &&
               !candidate.name.EndsWith("_LeafR", StringComparison.Ordinal);
    }

    static Transform FindDirectChild(Transform parent, string childName)
    {
        for (int index = 0; index < parent.childCount; index++)
        {
            Transform child = parent.GetChild(index);
            if (child.name.Equals(childName, StringComparison.Ordinal))
            {
                return child;
            }
        }

        return null;
    }

    static int CompareRaycastHitDistance(RaycastHit left, RaycastHit right)
    {
        return left.distance.CompareTo(right.distance);
    }

    static bool WasLeftClickPressed()
    {
        if (MetaQuestInput.IsActive)
        {
            return MetaQuestInput.TriggerPressedThisFrame &&
                   !MetaQuestUIInput.ShouldBlockWorldTrigger;
        }

#if ENABLE_INPUT_SYSTEM
        if (Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame)
        {
            return true;
        }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetMouseButtonDown(0);
#else
        return false;
#endif
    }

    sealed class DoorMotion
    {
        readonly Transform doorRoot;
        readonly LeafMotion[] leaves;
        readonly bool isSliding;

        bool wantsOpen;
        float openAmount;

        public DoorMotion(
            Transform root,
            Transform leftLeaf,
            Transform rightLeaf,
            bool sliding)
        {
            doorRoot = root;
            isSliding = sliding;

            List<LeafMotion> foundLeaves = new List<LeafMotion>(2);
            if (leftLeaf != null) foundLeaves.Add(new LeafMotion(leftLeaf));
            if (rightLeaf != null) foundLeaves.Add(new LeafMotion(rightLeaf));
            leaves = foundLeaves.ToArray();

            if (isSliding)
            {
                ConfigureSlidingTargets();
            }
        }

        public void Toggle(Vector3 observerPosition, float openAngle)
        {
            wantsOpen = !wantsOpen;
            if (wantsOpen && !isSliding && openAmount <= 0.001f)
            {
                ConfigureSwingTargets(observerPosition, openAngle);
            }
        }

        public void UpdateMotion(float deltaTime, float duration)
        {
            float target = wantsOpen ? 1f : 0f;
            openAmount = Mathf.MoveTowards(
                openAmount,
                target,
                deltaTime / Mathf.Max(0.05f, duration));

            float easedAmount = openAmount * openAmount * (3f - 2f * openAmount);
            foreach (LeafMotion leaf in leaves)
            {
                leaf.Apply(easedAmount);
            }
        }

        void ConfigureSlidingTargets()
        {
            Vector3 center = Vector3.zero;
            foreach (LeafMotion leaf in leaves)
            {
                center += leaf.ClosedPosition;
            }
            center /= Mathf.Max(1, leaves.Length);

            float slideDistance = 0.85f;
            if (leaves.Length == 2)
            {
                slideDistance = Vector3.Distance(
                    leaves[0].ClosedPosition,
                    leaves[1].ClosedPosition) * 0.5f + 0.05f;
            }

            foreach (LeafMotion leaf in leaves)
            {
                Vector3 away = leaf.ClosedPosition - center;
                if (away.sqrMagnitude < 0.0001f)
                {
                    away = Vector3.right;
                }

                leaf.SetOpenPose(
                    leaf.ClosedPosition + away.normalized * slideDistance,
                    leaf.ClosedRotation);
            }
        }

        void ConfigureSwingTargets(Vector3 observerPosition, float openAngle)
        {
            Vector3 awayFromObserver = doorRoot.position - observerPosition;
            awayFromObserver.y = 0f;
            if (awayFromObserver.sqrMagnitude < 0.0001f)
            {
                awayFromObserver = doorRoot.forward;
            }
            awayFromObserver.Normalize();

            foreach (LeafMotion leaf in leaves)
            {
                Quaternion positive =
                    leaf.ClosedRotation * Quaternion.Euler(0f, openAngle, 0f);
                Quaternion negative =
                    leaf.ClosedRotation * Quaternion.Euler(0f, -openAngle, 0f);

                Vector3 positiveCenter = leaf.GetWorldCenterAt(positive);
                Vector3 negativeCenter = leaf.GetWorldCenterAt(negative);
                float positiveScore = Vector3.Dot(
                    positiveCenter - doorRoot.position,
                    awayFromObserver);
                float negativeScore = Vector3.Dot(
                    negativeCenter - doorRoot.position,
                    awayFromObserver);

                leaf.SetOpenPose(
                    leaf.ClosedPosition,
                    positiveScore >= negativeScore ? positive : negative);
            }
        }
    }

    sealed class LeafMotion
    {
        readonly Transform leaf;
        readonly Vector3 rendererCenterInLeafSpace;

        Vector3 openPosition;
        Quaternion openRotation;

        public Vector3 ClosedPosition { get; }
        public Quaternion ClosedRotation { get; }

        public LeafMotion(Transform leafTransform)
        {
            leaf = leafTransform;
            ClosedPosition = leaf.localPosition;
            ClosedRotation = leaf.localRotation;
            openPosition = ClosedPosition;
            openRotation = ClosedRotation;

            Renderer renderer = leaf.GetComponent<Renderer>();
            rendererCenterInLeafSpace = renderer != null
                ? leaf.InverseTransformPoint(renderer.bounds.center)
                : Vector3.right * 0.25f;
        }

        public void SetOpenPose(Vector3 position, Quaternion rotation)
        {
            openPosition = position;
            openRotation = rotation;
        }

        public Vector3 GetWorldCenterAt(Quaternion candidateLocalRotation)
        {
            Vector3 scaledCenter = Vector3.Scale(rendererCenterInLeafSpace, leaf.localScale);
            Vector3 centerInParent = ClosedPosition + candidateLocalRotation * scaledCenter;
            return leaf.parent != null
                ? leaf.parent.TransformPoint(centerInParent)
                : centerInParent;
        }

        public void Apply(float amount)
        {
            leaf.localPosition = Vector3.LerpUnclamped(ClosedPosition, openPosition, amount);
            leaf.localRotation = Quaternion.SlerpUnclamped(ClosedRotation, openRotation, amount);
        }
    }
}
