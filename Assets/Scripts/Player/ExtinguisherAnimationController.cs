using UnityEngine;

/// <summary>
/// Samples the operation animation embedded in fire_extinguisher.fbx in two
/// user-controlled stages: aiming the hose, then pulling the safety pin and
/// squeezing the lever.
/// </summary>
[DisallowMultipleComponent]
public sealed class ExtinguisherAnimationController : MonoBehaviour
{
    public enum OperationPhase
    {
        Stowed,
        AimingHose,
        HoseAimed,
        PullingPin,
        ReadyToDischarge
    }

    [SerializeField] GameObject animationTarget;
    [SerializeField] AnimationClip operationClip;
    [SerializeField, Min(0f)] float hoseAimEndTime = 3.267f;
    [SerializeField, Min(0f)] float operationEndTime = 4.633f;
    [SerializeField, Min(0.01f)] float hoseAimDuration = 1.1f;
    [SerializeField, Min(0.01f)] float pinPullDuration = 0.7f;

    OperationPhase phase = OperationPhase.Stowed;
    float currentClipTime;
    float segmentStartTime;
    float segmentEndTime;
    float segmentDuration;
    float segmentElapsed;
    Transform nozzle;

    public OperationPhase Phase => phase;
    public bool IsHoseAimed => phase == OperationPhase.HoseAimed ||
                               phase == OperationPhase.PullingPin ||
                               phase == OperationPhase.ReadyToDischarge;
    public bool IsReadyToDischarge => phase == OperationPhase.ReadyToDischarge;
    public Transform Nozzle => nozzle;
    public float CurrentClipTime => currentClipTime;

    void Awake()
    {
        CacheModelParts();
        ResetToStowed();
    }

    void Update()
    {
        AdvanceAnimation(Time.deltaTime);
    }

    /// <summary>
    /// Advances the current operation segment. Kept explicit so network replay
    /// and automated validation can reproduce the same pose deterministically.
    /// </summary>
    public void AdvanceAnimation(float deltaTime)
    {
        if (phase != OperationPhase.AimingHose &&
            phase != OperationPhase.PullingPin)
        {
            return;
        }

        segmentElapsed += Mathf.Max(0f, deltaTime);
        float progress = Mathf.Clamp01(segmentElapsed / Mathf.Max(segmentDuration, 0.01f));
        currentClipTime = Mathf.Lerp(segmentStartTime, segmentEndTime, progress);
        SampleCurrentPose();

        if (progress < 1f)
        {
            return;
        }

        phase = phase == OperationPhase.AimingHose
            ? OperationPhase.HoseAimed
            : OperationPhase.ReadyToDischarge;
    }

    public bool BeginHoseAim()
    {
        if (phase != OperationPhase.Stowed || operationClip == null)
        {
            return false;
        }

        BeginSegment(
            0f,
            Mathf.Min(hoseAimEndTime, ClipEndTime),
            hoseAimDuration,
            OperationPhase.AimingHose);
        return true;
    }

    public bool BeginPinPull()
    {
        if (phase != OperationPhase.HoseAimed || operationClip == null)
        {
            return false;
        }

        BeginSegment(
            Mathf.Min(hoseAimEndTime, ClipEndTime),
            ClipEndTime,
            pinPullDuration,
            OperationPhase.PullingPin);
        return true;
    }

    /// <summary>
    /// 指定した段階の再生を開始する。開始できる段階でなければ false。
    /// マルチプレイでは Host がこの結果を権威として全員へ配信する。
    /// </summary>
    public bool BeginPhase(OperationPhase requestedPhase)
    {
        switch (requestedPhase)
        {
            case OperationPhase.AimingHose:
                return BeginHoseAim();

            case OperationPhase.PullingPin:
                return BeginPinPull();

            default:
                return false;
        }
    }

    /// <summary>
    /// ネットワークで受け取った段階を適用する。段階ごとのクリップ位置は一意に決まるので、
    /// 再生中の段階は各端末が同じ尺で進める。既に同じ段階なら進行中の補間を壊さない。
    /// </summary>
    public void ApplyNetworkPhase(OperationPhase networkPhase)
    {
        if (phase == networkPhase)
        {
            return;
        }

        switch (networkPhase)
        {
            case OperationPhase.AimingHose:
                BeginSegment(
                    0f,
                    Mathf.Min(hoseAimEndTime, ClipEndTime),
                    hoseAimDuration,
                    OperationPhase.AimingHose);
                break;

            case OperationPhase.PullingPin:
                BeginSegment(
                    Mathf.Min(hoseAimEndTime, ClipEndTime),
                    ClipEndTime,
                    pinPullDuration,
                    OperationPhase.PullingPin);
                break;

            case OperationPhase.HoseAimed:
                SettleAt(Mathf.Min(hoseAimEndTime, ClipEndTime), OperationPhase.HoseAimed);
                break;

            case OperationPhase.ReadyToDischarge:
                SettleAt(ClipEndTime, OperationPhase.ReadyToDischarge);
                break;

            default:
                ResetToStowed();
                break;
        }
    }

    public void ResetToStowed()
    {
        phase = OperationPhase.Stowed;
        currentClipTime = 0f;
        segmentElapsed = 0f;
        SampleCurrentPose();
    }

    /// <summary>
    /// 再生を伴わずに、段階の完了ポーズへ直接合わせる。
    /// 途中参加や取りこぼしからの復帰に使う。
    /// </summary>
    void SettleAt(float clipTime, OperationPhase settledPhase)
    {
        segmentStartTime = Mathf.Max(0f, clipTime);
        segmentEndTime = segmentStartTime;
        segmentDuration = 0.01f;
        segmentElapsed = 0f;
        currentClipTime = segmentStartTime;
        phase = settledPhase;
        SampleCurrentPose();
    }

    void BeginSegment(
        float startTime,
        float endTime,
        float duration,
        OperationPhase playingPhase)
    {
        segmentStartTime = Mathf.Max(0f, startTime);
        segmentEndTime = Mathf.Max(segmentStartTime, endTime);
        segmentDuration = Mathf.Max(0.01f, duration);
        segmentElapsed = 0f;
        currentClipTime = segmentStartTime;
        phase = playingPhase;
        SampleCurrentPose();
    }

    void CacheModelParts()
    {
        if (animationTarget == null)
        {
            animationTarget = FindAnimationTarget();
        }

        if (animationTarget == null)
        {
            return;
        }

        foreach (Animator animator in animationTarget.GetComponentsInChildren<Animator>(true))
        {
            // The embedded clip is sampled directly so it can be paused between
            // the two clicks without requiring an AnimatorController asset.
            animator.enabled = false;
        }

        foreach (Transform item in animationTarget.GetComponentsInChildren<Transform>(true))
        {
            if (item.name.Equals("nozzle", System.StringComparison.OrdinalIgnoreCase))
            {
                nozzle = item;
                break;
            }
        }
    }

    GameObject FindAnimationTarget()
    {
        foreach (Transform item in GetComponentsInChildren<Transform>(true))
        {
            if (item.name.Equals("fire_extinguisher", System.StringComparison.OrdinalIgnoreCase) &&
                item.Find("FireExtinguisher_Rig") != null)
            {
                return item.gameObject;
            }
        }

        return gameObject;
    }

    void SampleCurrentPose()
    {
        if (operationClip == null || animationTarget == null)
        {
            return;
        }

        operationClip.SampleAnimation(animationTarget, currentClipTime);
    }

    float ClipEndTime => operationClip == null
        ? 0f
        : Mathf.Min(Mathf.Max(operationEndTime, 0f), operationClip.length);
}
