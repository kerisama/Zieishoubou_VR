using UnityEngine;

/// <summary>
/// Samples the operation animation embedded in fire_extinguisher.fbx in two
/// user-controlled stages: pulling the safety pin, then pulling the hose out
/// and aiming it.
///
/// クリップの収録順は「ホースを抜く(0〜3.267秒)」→「安全ピンを抜く(3.267秒〜)」だが、
/// 実際の操作手順はピンが先なので、安全ピンのボーンだけ後半区間から姿勢を借りて
/// 2トラックで合成する。<see cref="SampleCurrentPose"/> を参照。
/// </summary>
[DisallowMultipleComponent]
public sealed class ExtinguisherAnimationController : MonoBehaviour
{
    public enum OperationPhase
    {
        Stowed,
        PullingPin,
        PinPulled,
        PullingHose,
        ReadyToDischarge
    }

    const string SafetyPinBoneName = "safety_pin";
    const string NozzleBoneName = "nozzle";
    // fire_extinguisher.fbx の操作クリップを参照するだけのプレハブ。FBX をそのまま置いた消火器に
    // 後からこのコンポーネントを付けたとき、クリップをここから取る。
    const string DefaultClipResourcePath = "Extinguisher/ExtinguisherOperation";

    [SerializeField] GameObject animationTarget;
    [SerializeField] AnimationClip operationClip;
    [SerializeField, Min(0f)] float pinPullStartTime = 3.267f;
    [SerializeField, Min(0f)] float pinPullEndTime = 3.7f;
    [SerializeField, Min(0f)] float hosePullStartTime = 0f;
    [SerializeField, Min(0f)] float hosePullEndTime = 3.267f;
    [SerializeField, Min(0.01f)] float pinPullDuration = 0.7f;
    [SerializeField, Min(0.01f)] float hosePullDuration = 1.1f;

    OperationPhase phase = OperationPhase.Stowed;
    float pinClipTime;
    float hoseClipTime;
    bool pinTrackActive;
    float segmentElapsed;
    Transform nozzle;
    Transform safetyPin;
    bool missingClipWarningLogged;

    public OperationPhase Phase => phase;

    /// <summary>安全ピンを抜き終えたか。ToDo表示の「消火器：使用可能です」に対応する。</summary>
    public bool IsPinPulled => phase == OperationPhase.PinPulled ||
                               phase == OperationPhase.PullingHose ||
                               phase == OperationPhase.ReadyToDischarge;

    public bool IsReadyToDischarge => phase == OperationPhase.ReadyToDischarge;
    public Transform Nozzle => nozzle;

    /// <summary>
    /// 消火器の操作コンポーネントを返す。Game シーンの消火器は FBX をそのまま置いたもので
    /// このコンポーネントが付いていないため、無ければ付ける（付けないと拾っても放射できない）。
    /// </summary>
    public static ExtinguisherAnimationController EnsureOn(GameObject extinguisher)
    {
        if (extinguisher == null)
        {
            return null;
        }

        ExtinguisherAnimationController controller =
            extinguisher.GetComponentInChildren<ExtinguisherAnimationController>(true);
        return controller != null
            ? controller
            : extinguisher.AddComponent<ExtinguisherAnimationController>();
    }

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
        if (phase != OperationPhase.PullingPin &&
            phase != OperationPhase.PullingHose)
        {
            return;
        }

        bool pullingPin = phase == OperationPhase.PullingPin;
        segmentElapsed += Mathf.Max(0f, deltaTime);
        float duration = pullingPin ? pinPullDuration : hosePullDuration;
        float progress = Mathf.Clamp01(segmentElapsed / Mathf.Max(duration, 0.01f));

        if (pullingPin)
        {
            pinClipTime = Mathf.Lerp(PinStartTime, PinEndTime, progress);
        }
        else
        {
            hoseClipTime = Mathf.Lerp(HoseStartTime, HoseEndTime, progress);
        }

        SampleCurrentPose();

        if (progress < 1f)
        {
            return;
        }

        phase = pullingPin
            ? OperationPhase.PinPulled
            : OperationPhase.ReadyToDischarge;
    }

    /// <summary>左クリック1回目。安全ピンを抜く。</summary>
    public bool BeginPinPull()
    {
        if (phase != OperationPhase.Stowed || !HasUsableClip())
        {
            return false;
        }

        pinTrackActive = true;
        pinClipTime = PinStartTime;
        hoseClipTime = HoseStartTime;
        BeginSegment(OperationPhase.PullingPin);
        return true;
    }

    /// <summary>左クリック2回目。ホースを抜いて火元へ向ける。</summary>
    public bool BeginHosePull()
    {
        if (phase != OperationPhase.PinPulled || !HasUsableClip())
        {
            return false;
        }

        hoseClipTime = HoseStartTime;
        BeginSegment(OperationPhase.PullingHose);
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
            case OperationPhase.PullingPin:
                return BeginPinPull();

            case OperationPhase.PullingHose:
                return BeginHosePull();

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
            case OperationPhase.PullingPin:
                pinTrackActive = true;
                pinClipTime = PinStartTime;
                hoseClipTime = HoseStartTime;
                BeginSegment(OperationPhase.PullingPin);
                break;

            case OperationPhase.PullingHose:
                pinTrackActive = true;
                pinClipTime = PinEndTime;
                hoseClipTime = HoseStartTime;
                BeginSegment(OperationPhase.PullingHose);
                break;

            case OperationPhase.PinPulled:
                SettleAt(PinEndTime, HoseStartTime, OperationPhase.PinPulled);
                break;

            case OperationPhase.ReadyToDischarge:
                SettleAt(PinEndTime, HoseEndTime, OperationPhase.ReadyToDischarge);
                break;

            default:
                ResetToStowed();
                break;
        }
    }

    public void ResetToStowed()
    {
        phase = OperationPhase.Stowed;
        pinTrackActive = false;
        pinClipTime = PinStartTime;
        hoseClipTime = HoseStartTime;
        segmentElapsed = 0f;
        SampleCurrentPose();
    }

    /// <summary>
    /// 再生を伴わずに、段階の完了ポーズへ直接合わせる。
    /// 途中参加や取りこぼしからの復帰に使う。
    /// </summary>
    void SettleAt(float pinTime, float hoseTime, OperationPhase settledPhase)
    {
        pinTrackActive = true;
        pinClipTime = pinTime;
        hoseClipTime = hoseTime;
        segmentElapsed = 0f;
        phase = settledPhase;
        SampleCurrentPose();
    }

    void BeginSegment(OperationPhase playingPhase)
    {
        segmentElapsed = 0f;
        phase = playingPhase;
        SampleCurrentPose();
    }

    void CacheModelParts()
    {
        if (operationClip == null)
        {
            ExtinguisherAnimationController defaults =
                Resources.Load<ExtinguisherAnimationController>(DefaultClipResourcePath);
            if (defaults != null)
            {
                operationClip = defaults.operationClip;
            }
        }

        if (animationTarget == null)
        {
            animationTarget = FindAnimationTarget();
        }

        if (animationTarget == null)
        {
            return;
        }

        // ビルド版では、Animator を持たないオブジェクトに対して
        // AnimationClip.SampleAnimation が何も書き込まない（エディタ上だけ動く）。
        // fire_extinguisher.fbx は Avatar なしの Generic 設定で読み込まれ Animator が
        // 付かないため、ここで必ず用意する。AnimatorController も Avatar も不要で、
        // ポーズは直接サンプリングするので Animator 自体は無効のままでよい。
        if (animationTarget.GetComponent<Animator>() == null)
        {
            animationTarget.AddComponent<Animator>();
        }

        foreach (Animator animator in animationTarget.GetComponentsInChildren<Animator>(true))
        {
            // The embedded clip is sampled directly so it can be paused between
            // the two clicks without requiring an AnimatorController asset.
            animator.enabled = false;
        }

        foreach (Transform item in animationTarget.GetComponentsInChildren<Transform>(true))
        {
            if (nozzle == null &&
                item.name.Equals(NozzleBoneName, System.StringComparison.OrdinalIgnoreCase))
            {
                nozzle = item;
            }
            else if (safetyPin == null &&
                     item.name.Equals(SafetyPinBoneName, System.StringComparison.OrdinalIgnoreCase))
            {
                safetyPin = item;
            }

            if (nozzle != null && safetyPin != null)
            {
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

    /// <summary>
    /// クリップを2回サンプリングし、安全ピンだけ「ピンを抜く」区間の姿勢へ差し替える。
    /// クリップ上はホースが先に動くため、こうしないとピンを抜いた時点でホースまで
    /// 飛び出してしまう。
    /// </summary>
    void SampleCurrentPose()
    {
        if (!HasUsableClip())
        {
            return;
        }

        if (pinTrackActive && safetyPin != null)
        {
            SampleClip(pinClipTime);
            Vector3 pinPosition = safetyPin.localPosition;
            Quaternion pinRotation = safetyPin.localRotation;
            Vector3 pinScale = safetyPin.localScale;

            SampleClip(hoseClipTime);

            safetyPin.localPosition = pinPosition;
            safetyPin.localRotation = pinRotation;
            safetyPin.localScale = pinScale;
            return;
        }

        SampleClip(hoseClipTime);
    }

    /// <summary>
    /// FBX をそのまま置いた消火器では、サンプリング対象が持ち手に付けた本体そのものになる。
    /// クリップがルートの位置を書き換えても持つ位置からずれないよう、ルートの姿勢は元に戻す。
    /// </summary>
    void SampleClip(float time)
    {
        Transform root = animationTarget.transform;
        root.GetLocalPositionAndRotation(out Vector3 position, out Quaternion rotation);
        Vector3 scale = root.localScale;

        operationClip.SampleAnimation(animationTarget, time);

        root.SetLocalPositionAndRotation(position, rotation);
        root.localScale = scale;
    }

    /// <summary>
    /// 参照が外れていると操作が無言で失敗するため、一度だけ原因を報告する。
    /// </summary>
    bool HasUsableClip()
    {
        if (operationClip == null || animationTarget == null)
        {
            // 非アクティブな消火器に後から付けた場合は、Awake より先に呼ばれることがある。
            CacheModelParts();
        }

        if (operationClip != null && animationTarget != null)
        {
            return true;
        }

        if (!missingClipWarningLogged)
        {
            missingClipWarningLogged = true;
            Debug.LogWarning(
                "ExtinguisherAnimationController: " +
                (operationClip == null ? "operationClip" : "animationTarget") +
                " が設定されていないため、消火器のアニメーションを再生できません。",
                this);
        }

        return false;
    }

    float ClipLength => operationClip == null ? 0f : operationClip.length;

    float PinStartTime => Mathf.Clamp(pinPullStartTime, 0f, ClipLength);

    float PinEndTime =>
        Mathf.Clamp(Mathf.Max(pinPullEndTime, pinPullStartTime), 0f, ClipLength);

    float HoseStartTime => Mathf.Clamp(hosePullStartTime, 0f, ClipLength);

    float HoseEndTime =>
        Mathf.Clamp(Mathf.Max(hosePullEndTime, hosePullStartTime), 0f, ClipLength);
}
