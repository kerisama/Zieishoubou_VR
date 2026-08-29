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

    public void ResetToStowed()
    {
        phase = OperationPhase.Stowed;
        currentClipTime = 0f;
        segmentElapsed = 0f;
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
