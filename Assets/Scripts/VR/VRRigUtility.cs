using System;
using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.XR;
using UnityEngine.XR.Interaction.Toolkit.Inputs;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Readers;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Locomotion;
using Object = UnityEngine.Object;

/// <summary>
/// XRI Starter Assets の「XR Origin (XR Rig)」を元にしたリグ（Resources/TrainingXROrigin）を生成し、
/// シーンにある既存のカメラを、そのリグの頭（Tracked Pose Driver で HMD に追従するカメラ）として使う。
/// </summary>
public static class VRRigUtility
{
    public const string RigResourceName = "TrainingXROrigin";

    const float MaxNearClipPlane = 0.05f;
    const int StableTrackingFrames = 3;

    static readonly List<XRInputSubsystem> inputSubsystems = new List<XRInputSubsystem>();

    public static XROrigin CreateRig(Transform parent, Camera headCamera)
    {
        GameObject prefab = Resources.Load<GameObject>(RigResourceName);
        if (prefab == null)
        {
            Debug.LogError(
                "VRRigUtility: Resources/" + RigResourceName + " が見つかりません。" +
                "Unity メニューの Tools > XR > Apply XR Template Settings を実行してください。");
            return null;
        }

        // XROrigin.Awake が Camera.main を拾ってしまわないよう、非アクティブな仮親の下で
        // 生成してカメラを差し替えてから有効化する。
        GameObject holder = new GameObject("XR Rig (initializing)");
        holder.SetActive(false);
        holder.transform.SetParent(parent, false);

        GameObject rigObject = Object.Instantiate(prefab, holder.transform, false);
        rigObject.name = prefab.name;
        XROrigin origin = rigObject.GetComponent<XROrigin>();
        if (origin == null)
        {
            Debug.LogError("VRRigUtility: " + RigResourceName + " に XROrigin がありません。", prefab);
            Object.Destroy(holder);
            return null;
        }

        DisableRigPhysicsAndLocomotion(rigObject);
        EnableRigInputActions(rigObject);
        ConfigureRightHandUIPress(rigObject);
        if (headCamera != null)
        {
            ReplaceRigCamera(origin, headCamera);
        }

        rigObject.transform.SetParent(parent, false);
        rigObject.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
        rigObject.transform.localScale = Vector3.one;
        Object.Destroy(holder);
        Debug.Log("[VR] XR リグを作成しました（親: " + parent.name +
                  "、頭のカメラ: " + (origin.Camera != null ? origin.Camera.name : "なし") + "）。", rigObject);
        return origin;
    }

    /// <summary>
    /// 頭の向きと水平位置を、指定した位置・向きに合わせる（起動時やシステムのリセンター後）。
    /// 頭の高さは実際の身長のまま変えない。
    /// </summary>
    public static void AlignHead(XROrigin origin, Vector3 worldPosition, Vector3 forward)
    {
        if (origin == null || origin.Camera == null)
        {
            return;
        }

        forward.y = 0f;
        if (forward.sqrMagnitude > 0.0001f)
        {
            origin.MatchOriginUpCameraForward(Vector3.up, forward.normalized);
        }

        Vector3 head = origin.Camera.transform.position;
        origin.MoveCameraToWorldLocation(new Vector3(worldPosition.x, head.y, worldPosition.z));
    }

    /// <summary>リグの指定した手の Near-Far Interactor（コントローラーのレイ）。見つからなければ null。</summary>
    public static NearFarInteractor FindHandInteractor(XROrigin origin, InteractorHandedness handedness)
    {
        if (origin == null)
        {
            return null;
        }

        foreach (NearFarInteractor interactor in origin.GetComponentsInChildren<NearFarInteractor>(true))
        {
            if (interactor.handedness == handedness)
            {
                return interactor;
            }
        }

        return null;
    }

    public static bool IsHeadTracked()
    {
        UnityEngine.XR.InputDevice head = InputDevices.GetDeviceAtXRNode(XRNode.Head);
        return head.isValid &&
               head.TryGetFeatureValue(UnityEngine.XR.CommonUsages.isTracked, out bool tracked) &&
               tracked;
    }

    public static void SetTrackingOriginListener(Action<XRInputSubsystem> listener, bool subscribe)
    {
        SubsystemManager.GetSubsystems(inputSubsystems);
        foreach (XRInputSubsystem subsystem in inputSubsystems)
        {
            subsystem.trackingOriginUpdated -= listener;
            if (subscribe)
            {
                subsystem.trackingOriginUpdated += listener;
            }
        }
    }

    /// <summary>
    /// 移動と衝突はプレイヤー側の Rigidbody が担当するので、リグ側の CharacterController・
    /// 当たり判定・Locomotion（移動／旋回／テレポート）は止めておく。
    /// </summary>
    static void DisableRigPhysicsAndLocomotion(GameObject rigObject)
    {
        foreach (Collider collider in rigObject.GetComponentsInChildren<Collider>(true))
        {
            if (collider is CharacterController || !collider.isTrigger)
            {
                collider.enabled = false;
            }
        }

        foreach (LocomotionMediator mediator in
                 rigObject.GetComponentsInChildren<LocomotionMediator>(true))
        {
            mediator.gameObject.SetActive(false);
        }
    }

    /// <summary>
    /// InputActionManager は無効化時にアクションを全て止めてしまう。プレイヤーの複製
    /// （リモート表示など）を破棄したときに本体の頭や手の追従まで止まらないよう、
    /// コンポーネント自体は止めてアクションの有効化だけをここで行う。
    /// </summary>
    static void EnableRigInputActions(GameObject rigObject)
    {
        foreach (InputActionManager manager in
                 rigObject.GetComponentsInChildren<InputActionManager>(true))
        {
            manager.enabled = false;
            if (manager.actionAssets == null)
            {
                continue;
            }

            foreach (InputActionAsset asset in manager.actionAssets)
            {
                if (asset != null)
                {
                    asset.Enable();
                }
            }
        }
    }

    /// <summary>
    /// 右手のレイを UI に合わせて A ボタンで決定できるようにする（XRI 既定のトリガーでも決定できる）。
    /// </summary>
    static void ConfigureRightHandUIPress(GameObject rigObject)
    {
        foreach (NearFarInteractor interactor in rigObject.GetComponentsInChildren<NearFarInteractor>(true))
        {
            if (interactor.handedness != InteractorHandedness.Right)
            {
                continue;
            }

            var uiPress = new XRInputButtonReader(
                "VR UI Press",
                "VR UI Press Value",
                false,
                XRInputButtonReader.InputSourceMode.InputAction);
            uiPress.inputActionPerformed.AddBinding(VRInput.RightPrimaryButtonBinding);
            uiPress.inputActionPerformed.AddBinding(VRInput.RightTriggerButtonBinding);
            uiPress.inputActionValue.AddBinding(VRInput.RightPrimaryButtonBinding);
            uiPress.inputActionValue.AddBinding(VRInput.RightTriggerValueBinding);
            interactor.uiPressInput = uiPress;
        }
    }

    static void ReplaceRigCamera(XROrigin origin, Camera headCamera)
    {
        Camera rigCamera = origin.Camera;
        if (rigCamera == headCamera)
        {
            return;
        }

        Transform cameraOffset = origin.CameraFloorOffsetObject != null
            ? origin.CameraFloorOffsetObject.transform
            : origin.transform;
        TrackedPoseDriver template = rigCamera != null
            ? rigCamera.GetComponent<TrackedPoseDriver>()
            : null;

        headCamera.transform.SetParent(cameraOffset, false);
        headCamera.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
        headCamera.nearClipPlane = Mathf.Min(headCamera.nearClipPlane, MaxNearClipPlane);

        TrackedPoseDriver driver = headCamera.GetComponent<TrackedPoseDriver>();
        if (driver == null)
        {
            driver = headCamera.gameObject.AddComponent<TrackedPoseDriver>();
        }

        if (template != null)
        {
            driver.trackingType = template.trackingType;
            driver.updateType = template.updateType;
            driver.ignoreTrackingState = template.ignoreTrackingState;
            driver.positionInput = template.positionInput;
            driver.rotationInput = template.rotationInput;
            driver.trackingStateInput = template.trackingStateInput;
        }
        else
        {
            driver.trackingType = TrackedPoseDriver.TrackingType.RotationAndPosition;
            driver.positionInput = new InputActionProperty(new InputAction(
                "Head Position", InputActionType.Value, "<XRHMD>/centerEyePosition",
                expectedControlType: "Vector3"));
            driver.rotationInput = new InputActionProperty(new InputAction(
                "Head Rotation", InputActionType.Value, "<XRHMD>/centerEyeRotation",
                expectedControlType: "Quaternion"));
        }

        origin.Camera = headCamera;
        if (rigCamera != null)
        {
            Object.DestroyImmediate(rigCamera.gameObject);
        }
    }

    /// <summary>頭の追従が安定してから一度だけ位置合わせを行うための小さな状態機械。</summary>
    public sealed class RecenterRequest
    {
        int trackedFrames;

        public bool Pending { get; private set; } = true;

        public void Request()
        {
            Pending = true;
            trackedFrames = 0;
        }

        /// <summary>位置合わせを実行すべきフレームなら true を返し、要求を消化する。</summary>
        public bool ConsumeWhenReady()
        {
            if (!Pending)
            {
                return false;
            }

            if (!IsHeadTracked())
            {
                trackedFrames = 0;
                return false;
            }

            if (++trackedFrames < StableTrackingFrames)
            {
                return false;
            }

            Pending = false;
            return true;
        }
    }
}
