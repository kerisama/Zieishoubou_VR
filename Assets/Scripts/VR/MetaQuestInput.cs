using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR;

/// <summary>
/// Small, package-independent input bridge for Meta Quest/OpenXR controllers.
/// Desktop input remains available in the existing gameplay scripts when no HMD is active.
/// </summary>
[DefaultExecutionOrder(-10000)]
[DisallowMultipleComponent]
public sealed class MetaQuestInput : MonoBehaviour
{
    static MetaQuestInput instance;

    InputDevice headDevice;
    InputDevice leftDevice;
    InputDevice rightDevice;

    bool trigger;
    bool previousTrigger;
    bool buttonA;
    bool previousButtonA;
    bool buttonB;
    bool previousButtonB;
    bool buttonX;
    bool previousButtonX;
    bool buttonY;
    bool previousButtonY;
    Vector2 leftStick;
    bool floorTrackingOriginRequested;

    Transform interactionRayOrigin;

    public static bool IsActive =>
        instance != null &&
        (instance.headDevice.isValid || XRSettings.isDeviceActive);

    public static bool TriggerPressedThisFrame =>
        IsActive && instance.trigger && !instance.previousTrigger;
    public static bool TriggerReleasedThisFrame =>
        IsActive && !instance.trigger && instance.previousTrigger;
    public static bool TriggerHeld => IsActive && instance.trigger;
    public static bool APressedThisFrame =>
        IsActive && instance.buttonA && !instance.previousButtonA;
    public static bool BPressedThisFrame =>
        IsActive && instance.buttonB && !instance.previousButtonB;
    public static bool XPressedThisFrame =>
        IsActive && instance.buttonX && !instance.previousButtonX;
    public static bool YPressedThisFrame =>
        IsActive && instance.buttonY && !instance.previousButtonY;
    public static Vector2 LeftStick => IsActive ? instance.leftStick : Vector2.zero;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        instance = null;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void CreateRuntime()
    {
        EnsureRuntime();
        SceneManager.sceneLoaded -= HandleSceneLoaded;
        SceneManager.sceneLoaded += HandleSceneLoaded;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void ConfigureInitialScene()
    {
        EnsureRuntime();
        ConfigureScene(SceneManager.GetActiveScene());
    }

    static void HandleSceneLoaded(Scene scene, LoadSceneMode _)
    {
        ConfigureScene(scene);
    }

    static MetaQuestInput EnsureRuntime()
    {
        if (instance != null)
        {
            return instance;
        }

        GameObject host = new GameObject("Meta Quest Runtime");
        DontDestroyOnLoad(host);
        instance = host.AddComponent<MetaQuestInput>();
        host.AddComponent<MetaQuestUIInput>();
        return instance;
    }

    static void ConfigureScene(Scene scene)
    {
        if (!scene.IsValid() || !scene.isLoaded)
        {
            return;
        }

        PlayerMovement[] players = FindObjectsByType<PlayerMovement>(
            FindObjectsInactive.Exclude);
        for (int index = 0; index < players.Length; index++)
        {
            PlayerMovement player = players[index];
            if (player != null && player.gameObject.scene == scene &&
                player.GetComponent<MetaQuestPlayerRig>() == null)
            {
                player.gameObject.AddComponent<MetaQuestPlayerRig>();
            }
        }

        Camera[] cameras = FindObjectsByType<Camera>(
            FindObjectsInactive.Exclude);
        for (int index = 0; index < cameras.Length; index++)
        {
            Camera camera = cameras[index];
            if (camera == null || camera.gameObject.scene != scene ||
                camera.GetComponentInParent<MetaQuestPlayerRig>() != null)
            {
                continue;
            }

            if (camera.CompareTag("MainCamera") &&
                camera.GetComponent<MetaQuestStandaloneCameraRig>() == null)
            {
                camera.gameObject.AddComponent<MetaQuestStandaloneCameraRig>();
            }
        }
    }

    void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(gameObject);
            return;
        }

        instance = this;
        DontDestroyOnLoad(gameObject);
        RefreshDevices();
        floorTrackingOriginRequested = RequestFloorTrackingOrigin();
    }

    void Update()
    {
        previousTrigger = trigger;
        previousButtonA = buttonA;
        previousButtonB = buttonB;
        previousButtonX = buttonX;
        previousButtonY = buttonY;

        if (!headDevice.isValid || !leftDevice.isValid || !rightDevice.isValid)
        {
            RefreshDevices();
        }

        if (!floorTrackingOriginRequested && headDevice.isValid)
        {
            floorTrackingOriginRequested = RequestFloorTrackingOrigin();
        }

        trigger = ReadButton(rightDevice, CommonUsages.triggerButton) ||
                  ReadAxis(rightDevice, CommonUsages.trigger) >= 0.65f;
        buttonA = ReadButton(rightDevice, CommonUsages.primaryButton);
        buttonB = ReadButton(rightDevice, CommonUsages.secondaryButton);
        buttonX = ReadButton(leftDevice, CommonUsages.primaryButton);
        buttonY = ReadButton(leftDevice, CommonUsages.secondaryButton);
        leftStick = ReadAxis(leftDevice, CommonUsages.primary2DAxis);
    }

    void RefreshDevices()
    {
        headDevice = InputDevices.GetDeviceAtXRNode(XRNode.Head);
        leftDevice = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
        rightDevice = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
    }

    static bool RequestFloorTrackingOrigin()
    {
        bool requested = false;
        var subsystems = new List<XRInputSubsystem>();
        SubsystemManager.GetSubsystems(subsystems);
        for (int index = 0; index < subsystems.Count; index++)
        {
            XRInputSubsystem subsystem = subsystems[index];
            if (subsystem != null && subsystem.running)
            {
                requested |= subsystem.TrySetTrackingOriginMode(
                    TrackingOriginModeFlags.Floor);
            }
        }

        return requested;
    }

    static bool ReadButton(InputDevice device, InputFeatureUsage<bool> usage)
    {
        return device.isValid && device.TryGetFeatureValue(usage, out bool value) && value;
    }

    static float ReadAxis(InputDevice device, InputFeatureUsage<float> usage)
    {
        return device.isValid && device.TryGetFeatureValue(usage, out float value)
            ? value
            : 0f;
    }

    static Vector2 ReadAxis(InputDevice device, InputFeatureUsage<Vector2> usage)
    {
        return device.isValid && device.TryGetFeatureValue(usage, out Vector2 value)
            ? value
            : Vector2.zero;
    }

    public static bool TryGetHeadPose(out Vector3 position, out Quaternion rotation)
    {
        return TryGetPose(instance != null ? instance.headDevice : default, out position, out rotation);
    }

    public static bool TryGetLeftHandPose(out Vector3 position, out Quaternion rotation)
    {
        return TryGetPose(instance != null ? instance.leftDevice : default, out position, out rotation);
    }

    public static bool TryGetRightHandPose(out Vector3 position, out Quaternion rotation)
    {
        return TryGetPose(instance != null ? instance.rightDevice : default, out position, out rotation);
    }

    static bool TryGetPose(InputDevice device, out Vector3 position, out Quaternion rotation)
    {
        position = Vector3.zero;
        rotation = Quaternion.identity;
        if (!device.isValid)
        {
            return false;
        }

        bool hasPosition = device.TryGetFeatureValue(CommonUsages.devicePosition, out position);
        bool hasRotation = device.TryGetFeatureValue(CommonUsages.deviceRotation, out rotation);
        return hasPosition && hasRotation;
    }

    public static void SetInteractionRayOrigin(Transform rayOrigin)
    {
        EnsureRuntime().interactionRayOrigin = rayOrigin;
    }

    public static Ray GetInteractionRay(Camera fallbackCamera)
    {
        if (IsActive && instance.interactionRayOrigin != null)
        {
            Transform origin = instance.interactionRayOrigin;
            return new Ray(origin.position, origin.forward);
        }

        if (fallbackCamera != null)
        {
            return fallbackCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
        }

        return new Ray(Vector3.zero, Vector3.forward);
    }

    public static void PulseRightController(float amplitude = 0.25f, float duration = 0.04f)
    {
        if (instance == null || !instance.rightDevice.isValid)
        {
            return;
        }

        instance.rightDevice.SendHapticImpulse(0u, Mathf.Clamp01(amplitude), duration);
    }
}
