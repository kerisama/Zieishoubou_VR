using UnityEngine;

/// <summary>
/// Applies OpenXR head/controller poses to the existing player without replacing its
/// Rigidbody movement, training state, or multiplayer components.
/// </summary>
[DefaultExecutionOrder(-9000)]
[DisallowMultipleComponent]
public sealed class MetaQuestPlayerRig : MonoBehaviour
{
    Camera playerCamera;
    Transform leftHand;
    Transform rightHand;
    Transform rightRay;
    Transform extinguisherHoldPoint;
    Collider bodyCollider;
    MouseLook mouseLook;
    PlayerMovement movement;
    PlayerExtinguisherController extinguisher;

    Vector3 initialHeadPosition;
    bool hasInitialHeadPosition;
    bool configured;

    void Awake()
    {
        movement = GetComponent<PlayerMovement>();
        mouseLook = GetComponentInChildren<MouseLook>(true);
        extinguisher = GetComponentInChildren<PlayerExtinguisherController>(true);
        playerCamera = GetComponentInChildren<Camera>(true);
        bodyCollider = GetComponent<Collider>();

        leftHand = CreateAnchor("Left Quest Controller");
        rightHand = CreateAnchor("Right Quest Controller");
        rightRay = CreateAnchor("Right Controller Ray", rightHand);
        extinguisherHoldPoint = CreateAnchor("Extinguisher Hold Point", rightHand);
        extinguisherHoldPoint.localPosition = new Vector3(0f, -0.04f, 0.08f);
        extinguisherHoldPoint.localRotation = Quaternion.Euler(10f, 0f, 0f);
    }

    void OnEnable()
    {
        Application.onBeforeRender += UpdateTrackedPoses;
    }

    void OnDisable()
    {
        Application.onBeforeRender -= UpdateTrackedPoses;
    }

    void Update()
    {
        if (!MetaQuestInput.IsActive)
        {
            return;
        }

        if (!configured)
        {
            ConfigureForQuest();
        }

        UpdateTrackedPoses();
    }

    void ConfigureForQuest()
    {
        configured = true;

        if (mouseLook != null)
        {
            mouseLook.enabled = false;
        }

        MeshRenderer bodyRenderer = GetComponent<MeshRenderer>();
        if (bodyRenderer != null)
        {
            bodyRenderer.enabled = false;
        }

        if (movement != null)
        {
            movement.movementOrientation = playerCamera != null
                ? playerCamera.transform
                : transform;
        }

        if (extinguisher != null)
        {
            extinguisher.aimTransform = rightRay;
            extinguisher.holdPoint = extinguisherHoldPoint;
        }

        MetaQuestInput.SetInteractionRayOrigin(rightRay);
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = false;
    }

    void UpdateTrackedPoses()
    {
        if (!MetaQuestInput.IsActive || playerCamera == null)
        {
            return;
        }

        if (MetaQuestInput.TryGetHeadPose(out Vector3 headPosition, out Quaternion headRotation))
        {
            if (!hasInitialHeadPosition)
            {
                initialHeadPosition = headPosition;
                hasInitialHeadPosition = true;
            }

            Vector3 trackingOrigin = GetTrackingOrigin();
            Vector3 centeredHead = headPosition;
            centeredHead.x -= initialHeadPosition.x;
            centeredHead.z -= initialHeadPosition.z;
            playerCamera.transform.SetPositionAndRotation(
                trackingOrigin + transform.rotation * centeredHead,
                transform.rotation * headRotation);

            UpdateHandPose(leftHand, trackingOrigin, initialHeadPosition, true);
            UpdateHandPose(rightHand, trackingOrigin, initialHeadPosition, false);
        }
    }

    void UpdateHandPose(
        Transform hand,
        Vector3 trackingOrigin,
        Vector3 headCenter,
        bool isLeft)
    {
        bool hasPose = isLeft
            ? MetaQuestInput.TryGetLeftHandPose(out Vector3 position, out Quaternion rotation)
            : MetaQuestInput.TryGetRightHandPose(out position, out rotation);
        if (!hasPose)
        {
            return;
        }

        position.x -= headCenter.x;
        position.z -= headCenter.z;
        hand.SetPositionAndRotation(
            trackingOrigin + transform.rotation * position,
            transform.rotation * rotation);
    }

    Vector3 GetTrackingOrigin()
    {
        float floorY = transform.position.y;
        if (bodyCollider != null)
        {
            floorY = bodyCollider.bounds.min.y;
        }
        return new Vector3(transform.position.x, floorY, transform.position.z);
    }

    Transform CreateAnchor(string objectName, Transform parent = null)
    {
        GameObject anchor = new GameObject(objectName);
        Transform anchorTransform = anchor.transform;
        anchorTransform.SetParent(parent != null ? parent : transform, false);
        return anchorTransform;
    }
}

/// <summary>Tracks the HMD in non-gameplay scenes such as the title screen.</summary>
[DefaultExecutionOrder(-9000)]
[DisallowMultipleComponent]
public sealed class MetaQuestStandaloneCameraRig : MonoBehaviour
{
    Vector3 anchorPosition;
    Quaternion anchorRotation;
    Vector3 initialHeadPosition;
    bool initialized;

    void Awake()
    {
        anchorPosition = transform.position;
        anchorRotation = transform.rotation;
    }

    void OnEnable()
    {
        Application.onBeforeRender += UpdatePose;
    }

    void OnDisable()
    {
        Application.onBeforeRender -= UpdatePose;
    }

    void Update()
    {
        UpdatePose();
    }

    void UpdatePose()
    {
        if (!MetaQuestInput.IsActive ||
            !MetaQuestInput.TryGetHeadPose(out Vector3 position, out Quaternion rotation))
        {
            return;
        }

        if (!initialized)
        {
            initialHeadPosition = position;
            initialized = true;
        }

        transform.SetPositionAndRotation(
            anchorPosition + anchorRotation * (position - initialHeadPosition),
            anchorRotation * rotation);
    }
}
