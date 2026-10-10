using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR;

/// <summary>
/// プレイヤーのいないシーン（タイトルなど）で、シーンのメインカメラを XR リグの頭にする。
/// 配置済みカメラの位置と向きが、立った状態の目線になるように合わせる。
/// </summary>
[DefaultExecutionOrder(-9000)]
[DisallowMultipleComponent]
public sealed class VRCameraRig : MonoBehaviour
{
    const float AssumedEyeHeight = 1.6f;

    readonly VRRigUtility.RecenterRequest recenter = new VRRigUtility.RecenterRequest();

    XROrigin origin;
    Vector3 viewPoint;
    Vector3 viewForward;

    void Awake()
    {
        Camera headCamera = GetComponent<Camera>();
        viewPoint = transform.position;
        viewForward = transform.forward;
        viewForward.y = 0f;
        if (viewForward.sqrMagnitude < 0.0001f)
        {
            viewForward = Vector3.forward;
        }

        Transform anchor = new GameObject("XR Rig Anchor").transform;
        if (transform.parent != null)
        {
            anchor.SetParent(transform.parent, false);
        }
        else if (anchor.gameObject.scene != gameObject.scene)
        {
            SceneManager.MoveGameObjectToScene(anchor.gameObject, gameObject.scene);
        }

        anchor.SetPositionAndRotation(
            viewPoint - Vector3.up * AssumedEyeHeight,
            Quaternion.LookRotation(viewForward.normalized, Vector3.up));
        origin = VRRigUtility.CreateRig(anchor, headCamera);
    }

    void OnEnable()
    {
        VRRigUtility.SetTrackingOriginListener(HandleTrackingOriginUpdated, true);
    }

    void OnDisable()
    {
        VRRigUtility.SetTrackingOriginListener(HandleTrackingOriginUpdated, false);
    }

    void LateUpdate()
    {
        if (origin != null && recenter.ConsumeWhenReady())
        {
            VRRigUtility.AlignHead(origin, viewPoint, viewForward);
        }
    }

    void HandleTrackingOriginUpdated(XRInputSubsystem _)
    {
        recenter.Request();
    }
}
