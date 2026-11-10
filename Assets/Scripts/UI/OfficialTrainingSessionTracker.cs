using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
using VRTraining.MVP;

/// <summary>
/// Gameシーンで発生したプレイヤー操作と訓練結果を収集し、
/// 公的資料に沿った採点用の観測値へ変換する。
/// </summary>
[DefaultExecutionOrder(-450)]
public sealed class OfficialTrainingSessionTracker : MonoBehaviour
{
    const float MinimumSafeExtinguishingDistance = 5f;
    /// <summary>消火結果の確認とみなす注視時間（秒）。訓練上の設定値で、安全基準ではない。</summary>
    const float OutcomeInspectionSeconds = 3f;
    const float OutcomeInspectionInterval = 0.1f;
    const float GuidanceDirectionDangerDistance = 12f;
    const float GuidanceProbeDistance = 2f;

    static OfficialTrainingSessionTracker instance;

    readonly List<GameObject> initialCustomers = new List<GameObject>();
    readonly List<FireExtinguishable> initialFires = new List<FireExtinguishable>();
    readonly HashSet<EntityId> evacuatedCustomerIds = new HashSet<EntityId>();
    readonly Dictionary<EntityId, FireOutcomeInspection> outcomeInspections =
        new Dictionary<EntityId, FireOutcomeInspection>();

    Scene trainingScene;
    Transform localPlayer;
    bool initialized;
    bool fireDiscovered;
    bool fireWarningGiven;
    bool emergencyCallCompleted;
    bool extinguisherPickedUp;
    bool fireKnownBeforeExtinguisherPickup;
    bool extinguisherDischarged;
    bool fireTargeted;
    bool safePositionForEveryTarget = true;
    bool escapeRouteForEveryTarget = true;
    bool unsafeFireTargeted;
    bool guidanceGiven;
    bool safeGuidanceEvaluated;
    bool safeGuidanceForEveryCommand = true;
    bool fireAlertReceived;
    bool reporterSituationShared;
    bool reporterSituationReceived;
    bool fireOutcomeReceived;
    bool extinguishingResultReported;
    bool pinPulled;
    bool nozzleReady;
    int customerWarningCount;
    int guidedCustomerCount;
    float sessionStartTime;
    float? callCompletedAt;
    float? firstDischargeAt;
    float? firstGuidanceAt;
    float? lastCustomerEvacuatedAt;
    Camera playerCamera;
    float lastOutcomeInspectionTime;
    float nextOutcomeInspectionTime;

    public static OfficialTrainingSessionTracker Instance => instance;
    public bool IsFireDiscovered => fireDiscovered;
    public bool IsEmergencyCallCompleted => emergencyCallCompleted;
    public bool HasWarnedCustomers => fireWarningGiven;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        instance = null;
    }

    void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(this);
            return;
        }

        instance = this;
    }

    void OnDestroy()
    {
        if (instance == this) instance = null;
    }

    public void Initialize(Scene scene, Transform player)
    {
        trainingScene = scene;
        localPlayer = player;

        initialCustomers.Clear();
        CustomerAgentMove[] customers = Object.FindObjectsByType<CustomerAgentMove>(
            FindObjectsInactive.Include);
        for (int i = 0; i < customers.Length; i++)
        {
            CustomerAgentMove customer = customers[i];
            if (customer != null && customer.gameObject.scene == trainingScene &&
                customer.gameObject.activeInHierarchy)
            {
                initialCustomers.Add(customer.gameObject);
            }
        }

        initialFires.Clear();
        FireExtinguishable[] fires = Object.FindObjectsByType<FireExtinguishable>(
            FindObjectsInactive.Include);
        for (int i = 0; i < fires.Length; i++)
        {
            FireExtinguishable fire = fires[i];
            if (fire != null && fire.gameObject.scene == trainingScene &&
                fire.gameObject.activeInHierarchy)
            {
                initialFires.Add(fire);
            }
        }

        sessionStartTime = Time.time;
        lastOutcomeInspectionTime = Time.time;
        nextOutcomeInspectionTime = Time.time;
        initialized = true;
    }

    /// <summary>訓練開始からの経過秒。時刻記録を同一時計で揃えるために使う。</summary>
    float Now => Mathf.Max(0f, Time.time - sessionStartTime);

    public static void TryRecordEmergencyCallCompleted()
    {
        if (instance == null || !instance.initialized) return;
        instance.emergencyCallCompleted = true;
        instance.callCompletedAt = instance.callCompletedAt ?? instance.Now;
    }

    public static void TryRecordReporterSituationShared()
    {
        if (instance == null || !instance.initialized) return;
        instance.reporterSituationShared = true;
    }

    public static void TryRecordReporterSituationReceived()
    {
        if (instance == null || !instance.initialized) return;
        instance.reporterSituationReceived = true;
        instance.fireAlertReceived = true;
    }

    public static void TryRecordFireOutcomeReceived()
    {
        if (instance == null || !instance.initialized) return;
        instance.fireOutcomeReceived = true;
    }

    public static void TryRecordExtinguishingResultReported()
    {
        if (instance == null || !instance.initialized) return;
        instance.extinguishingResultReported = true;
    }

    public static void TryRecordFireDiscovered(
        Transform actor,
        FireExtinguishable fire)
    {
        if (!CanRecordActor(actor) || fire == null ||
            fire.gameObject.scene != instance.trainingScene)
        {
            return;
        }

        instance.fireDiscovered = true;
    }

    public static void TryRecordExtinguisherPickup(Transform actor)
    {
        if (!CanRecordActor(actor)) return;
        instance.extinguisherPickedUp = true;
        instance.fireKnownBeforeExtinguisherPickup =
            instance.fireDiscovered ||
            instance.reporterSituationReceived ||
            TrainingCommunicationState.IsReporterSituationShared;
    }

    public static void TryRecordExtinguisherDischarge(Transform actor)
    {
        if (!CanRecordActor(actor)) return;
        instance.extinguisherDischarged = true;
        instance.firstDischargeAt = instance.firstDischargeAt ?? instance.Now;
    }

    /// <summary>安全栓・ノズルの準備段階を記録する。F-05 の操作順序判定に使う。</summary>
    public static void TryRecordExtinguisherPreparation(
        Transform actor,
        bool safetyPinPulled,
        bool readyToDischarge)
    {
        if (!CanRecordActor(actor)) return;
        instance.pinPulled |= safetyPinPulled || readyToDischarge;
        instance.nozzleReady |= readyToDischarge;
    }

    public static void TryRecordFireTarget(Transform actor, FireExtinguishable fire)
    {
        if (!CanRecordActor(actor) || fire == null ||
            fire.gameObject.scene != instance.trainingScene)
        {
            return;
        }

        bool isFirstTarget = !instance.fireTargeted;
        instance.extinguisherDischarged = true;
        instance.fireTargeted = true;
        Vector3 fireOffset = fire.transform.position - actor.position;
        fireOffset.y = 0f;
        float distance = fireOffset.magnitude;
        instance.safePositionForEveryTarget &=
            distance >= MinimumSafeExtinguishingDistance;
        if (isFirstTarget)
        {
            instance.escapeRouteForEveryTarget =
                instance.HasReachableExit(actor.position);
        }
        instance.unsafeFireTargeted |= fire.IsUnextinguishable;
        instance.RegisterOutcomeInspection(fire);
    }

    public static void TryRecordCustomerGuidance(
        Transform actor,
        int notifiedCustomers,
        int guidedCustomers,
        Vector3 guidanceDirection)
    {
        if (!CanRecordActor(actor)) return;
        if (notifiedCustomers > 0)
        {
            // R-02 は119番通報の前後を問わないため、通報完了による制限は設けない。
            instance.fireWarningGiven = true;
            instance.customerWarningCount += notifiedCustomers;
        }
        if (guidedCustomers > 0)
        {
            instance.guidanceGiven = true;
            instance.guidedCustomerCount += guidedCustomers;
            instance.firstGuidanceAt = instance.firstGuidanceAt ?? instance.Now;
            instance.safeGuidanceEvaluated = true;
            instance.safeGuidanceForEveryCommand &=
                instance.IsGuidanceDirectionSafe(actor.position, guidanceDirection);
        }
    }

    public static void TryRecordFireAlertReceived(Transform actor)
    {
        if (!CanRecordActor(actor)) return;
        instance.fireAlertReceived = true;
    }

    public static void TryRecordCustomerEvacuated(CustomerAgentMove customer)
    {
        if (instance == null || !instance.initialized || customer == null ||
            customer.gameObject.scene != instance.trainingScene)
        {
            return;
        }

        if (instance.evacuatedCustomerIds.Add(customer.GetEntityId()))
        {
            instance.lastCustomerEvacuatedAt = instance.Now;
        }
    }

    /// <summary>
    /// 観測できた事実だけを採点項目へ渡す。計測できない項目は NotMeasured のままにし、
    /// 不明を達成・未達成へ変換しない（markdowns/採点_集計ルール.csv 仕様版 2.0）。
    /// </summary>
    public OfficialTrainingObservation Capture(
        OfficialTrainingRole role,
        float elapsedSeconds,
        bool playerEvacuated,
        bool synchronizedCallCompleted)
    {
        bool fireObserved = initialFires.Count > 0;
        bool allFiresExtinguished = fireObserved;
        bool anyFireUnextinguishable = false;
        for (int i = 0; i < initialFires.Count; i++)
        {
            FireExtinguishable fire = initialFires[i];
            if (fire == null || !fire.IsExtinguished)
            {
                allFiresExtinguished = false;
            }

            if (fire != null && fire.IsUnextinguishable)
            {
                anyFireUnextinguishable = true;
            }
        }

        int remainingCustomers = 0;
        int incapacitatedCustomers = 0;
        for (int i = 0; i < initialCustomers.Count; i++)
        {
            GameObject customerObject = initialCustomers[i];
            if (customerObject == null || !customerObject.activeInHierarchy)
            {
                continue;
            }

            AgentDeathState death = customerObject.GetComponent<AgentDeathState>();
            if (death != null && death.IsDead)
            {
                incapacitatedCustomers++;
            }
            else
            {
                remainingCustomers++;
            }
        }

        int customerTotal = initialCustomers.Count;
        int derivedEvacuated = Mathf.Max(
            evacuatedCustomerIds.Count,
            customerTotal - remainingCustomers - incapacitatedCustomers);

        var observation = new OfficialTrainingObservation
        {
            Role = role,
            ElapsedSeconds = Mathf.Max(0f, elapsedSeconds)
        };

        // T-01：同一時計の秒数。取得できない時刻は null のままにする。
        observation.Timeline.ScenarioStart = 0f;
        observation.Timeline.Call = callCompletedAt;
        observation.Timeline.Discharge = firstDischargeAt;
        observation.Timeline.EvacuationStart = firstGuidanceAt;
        observation.Timeline.EvacuationComplete = customerTotal > 0 &&
                                                  derivedEvacuated >= customerTotal
            ? lastCustomerEvacuatedAt
            : null;

        // 結果記録：行動評価とは別に残す。未確認者は区別できないため null のままとする。
        if (customerTotal > 0)
        {
            observation.Outcome.Guided = guidedCustomerCount;
            observation.Outcome.Evacuated = derivedEvacuated;
            observation.Outcome.Remaining = remainingCustomers;
            observation.Outcome.Dead = incapacitatedCustomers;
        }

        BuildCommonObservation(observation, playerEvacuated);
        switch (role)
        {
            case OfficialTrainingRole.Reporter:
                BuildReporterObservation(observation, playerEvacuated);
                break;
            case OfficialTrainingRole.Firefighter:
                BuildFirefighterObservation(
                    observation, playerEvacuated, fireObserved, allFiresExtinguished,
                    anyFireUnextinguishable);
                break;
            case OfficialTrainingRole.EvacuationGuide:
                BuildEvacuationObservation(
                    observation, playerEvacuated, customerTotal, remainingCustomers,
                    incapacitatedCustomers);
                break;
        }

        return observation;
    }

    void BuildCommonObservation(
        OfficialTrainingObservation observation,
        bool playerEvacuated)
    {
        // SG-01：危険区域が訓練計画で未定義のため判定できない。
        observation.NotMeasured(
            "SG-01",
            "危険区域の定義（HazardMap）が未設定のため判定不可");

        // SG-02：避難後の場面がある場合のみ適用。再進入監視は未実装。
        if (playerEvacuated)
        {
            observation.NotMeasured("SG-02", "避難後の再進入監視が未実装");
        }
        else
        {
            observation.NotApplicable("SG-02", "安全区域への退避が成立していないため適用なし");
        }

        // T-01：同一時計での記録が一部に限られる。
        observation.NotMeasured(
            "T-01",
            "出火想定・覚知・引継ぎの時刻が未記録（通報・放射・避難の一部のみ記録）");

        // T-02：承認済みの活動別目標が未設定。
        observation.NotMeasured(
            "T-02",
            "活動別目標時間・算定根拠・起算点が未設定のため未評価");
    }

    void BuildReporterObservation(
        OfficialTrainingObservation observation,
        bool playerEvacuated)
    {
        // R-01：炎への照準だけでは不可。場所・火災状況の確認内容を記録していない。
        observation.NotMeasured(
            "R-01",
            fireDiscovered
                ? "照準による火災確認操作のみ記録。場所・火災状況の確認内容は未計測"
                : "覚知経路と場所確認の記録が未実装");

        // R-02：通知が成立した相手を記録できる。119番通報の前後を問わない。
        observation.Record(
            "R-02",
            customerWarningCount > 0,
            "周知が成立した相手: " + customerWarningCount + "人");

        // R-03：本人の通報完了は記録できるが、回答内容の正誤は照合していない。
        if (!emergencyCallCompleted)
        {
            observation.Record("R-03", false, "本人による模擬119番通報が未完了");
        }
        else
        {
            observation.NotMeasured(
                "R-03",
                "本人の通報完了は記録。回答内容とシナリオ事実の照合が未実装");
        }

        // RC-01：自火報設備の有無が開始前設定として未登録。
        observation.Set("RC-01", null, null, "覚知経路と自火報設備の有無が未設定");

        // RC-02：送信は記録できるが受領（Ack）を記録していない。
        if (!reporterSituationShared)
        {
            observation.Record("RC-02", false, "他担当への火災場所・状況の伝達が未実施");
        }
        else
        {
            observation.NotMeasured("RC-02", "伝達は記録。受領（Ack）の記録が未実装");
        }

        // RC-03：放送設備と放送担当の割り当てが未設定。
        observation.Set("RC-03", null, null, "放送設備の有無・放送担当の割り当てが未設定");

        // RC-04：消防隊の到着と引継ぎ担当が未設定。
        observation.Set("RC-04", null, null, "消防隊到着・引継ぎ担当が未設定");

        // S-01：実際の安全区域到達で判定する。
        observation.Record(
            "S-01",
            playerEvacuated,
            playerEvacuated ? "安全区域（出口）への到達を確認" : "安全区域への到達を確認できず");
    }

    void BuildFirefighterObservation(
        OfficialTrainingObservation observation,
        bool playerEvacuated,
        bool fireObserved,
        bool allFiresExtinguished,
        bool anyFireUnextinguishable)
    {
        // F-01：携行は記録できるが、放射前の火災状況確認を記録していない。
        if (!extinguisherPickedUp)
        {
            observation.Record("F-01", false, "消火器の携行が未実施");
        }
        else
        {
            observation.NotMeasured(
                "F-01",
                "携行は記録。放射前の火災状況確認（AssessmentTime）が未実装");
        }

        // F-02：機器の有効射程・熱煙・姿勢を計測していない。距離だけでは判定しない。
        observation.NotMeasured(
            "F-02",
            "機器の有効射程・熱煙・姿勢が未計測（水平距離のみでは判定しない）");

        // F-03：観察操作と消火可否判断の記録が未実装。
        observation.NotMeasured(
            "F-03",
            "火勢・煙・天井延焼の観察操作と判断の記録が未実装");

        // F-04：経路の火煙・閉塞と放射中の退路維持を確認していない。
        observation.NotMeasured(
            "F-04",
            "経路の火煙・閉塞確認と放射中の退路維持が未計測（NavMesh到達のみでは判定しない）");

        // F-05：安全栓・ノズル・レバーの操作順序と燃焼物への有効な放射を記録できる。
        bool properSequence = pinPulled && nozzleReady && fireTargeted;
        observation.Record(
            "F-05",
            properSequence,
            "安全栓=" + (pinPulled ? "抜" : "未") +
            " / ノズル=" + (nozzleReady ? "準備" : "未") +
            " / 燃焼物への放射=" + (fireTargeted ? "有" : "無") +
            "（機器の適応判定は単一機種のため未検証）");

        // F-06：放射した火元を規定時間（3秒）注視したかと、その観測が実状と一致するかで判定する。
        BuildOutcomeInspectionObservation(observation);

        // F-07S / F-07F：適用はシナリオの消火結果で決まる。受領（Ack）は未記録。
        if (!fireObserved)
        {
            observation.NotApplicable("F-07S", "対象の火災が存在しない");
            observation.NotApplicable("F-07F", "対象の火災が存在しない");
        }
        else if (allFiresExtinguished)
        {
            observation.NotApplicable("F-07F", "消火成功のため適用なし");
            ApplyResultReport(observation, "F-07S", "消火成功の報告");
        }
        else
        {
            observation.NotApplicable("F-07S", "消火成功を確認していないため適用なし");
            ApplyResultReport(observation, "F-07F", "消火不能・延焼状況の報告");
        }

        // FC-01：単独訓練では依頼元の担当が存在しない。
        if (GameMultiplayerController.IsActive)
        {
            observation.NotMeasured(
                "FC-01",
                "指示の送信者・受領・現場確認の記録が未実装（警報のみでは達成としない）");
        }
        else
        {
            observation.NotApplicable("FC-01", "単独訓練のため現場確認の依頼元が存在しない");
        }

        // FC-02：消防計画上の指示担当かどうかが未設定。
        observation.Set("FC-02", null, null, "消防計画上の指示担当の割り当てが未設定");

        // FC-03：F-05 の記録を参照し、独立した連携得点は付与しない。
        observation.Record(
            "FC-03",
            pinPulled && nozzleReady && fireTargeted,
            "F-05 の実放射記録を参照");

        // FC-04：対象の扉と閉鎖担当が未設定。
        observation.Set("FC-04", null, null, "対象の扉・閉鎖担当の割り当てが未設定");

        // FC-05：消火中止後の応援任務が未設定。
        observation.Set("FC-05", null, null, "消火中止後の応援任務の割り当てが未設定");

        // S-01：危険な火勢が発生した場面でのみ適用する。
        if (!anyFireUnextinguishable)
        {
            observation.NotApplicable("S-01", "消火不能となる危険場面が発生していない");
        }
        else
        {
            observation.Record(
                "S-01",
                !unsafeFireTargeted,
                unsafeFireTargeted
                    ? "消火不能状態の炎へ放射した記録あり（退避は S-04 で判定）"
                    : "消火不能状態の炎への放射なし（退避は S-04 で判定）");
        }

        // S-02 / S-03：F-02・F-04 の証拠が揃わないため判定できない。
        observation.NotMeasured("S-02", "F-02 の安全条件（射程・熱煙・姿勢）が未観測");
        observation.NotMeasured("S-03", "F-04 の退路確保の証拠が未観測");

        // S-04：実際の安全区域到達で判定する。
        observation.Record(
            "S-04",
            playerEvacuated,
            playerEvacuated ? "安全区域（出口）への到達を確認" : "安全区域への到達を確認できず");
    }

    /// <summary>
    /// F-06。放射対象の火元を規定時間注視して結果を確認し、その観測が
    /// 訓練終了時の実状（鎮火・燃焼継続・消火不能）と一致していれば達成とする。
    /// 全炎の鎮火は条件にしない。なお現在の火災モデルは再燃を発生させない。
    /// </summary>
    void BuildOutcomeInspectionObservation(OfficialTrainingObservation observation)
    {
        if (!extinguisherDischarged && !extinguishingResultReported)
        {
            observation.NotApplicable(
                "F-06",
                "消火の実施も断念の判断もないため適用なし");
            return;
        }

        if (outcomeInspections.Count == 0)
        {
            observation.Record(
                "F-06",
                false,
                "放射対象の火元を特定できていないため、結果確認を実施できていない");
            return;
        }

        int total = 0;
        int inspected = 0;
        int matched = 0;
        foreach (FireOutcomeInspection entry in outcomeInspections.Values)
        {
            total++;
            if (!entry.Inspected) continue;

            inspected++;
            bool actualExtinguished = entry.Fire != null && entry.Fire.IsExtinguished;
            bool actualUnextinguishable = entry.Fire != null && entry.Fire.IsUnextinguishable;
            if (entry.ObservedExtinguished == actualExtinguished &&
                entry.ObservedUnextinguishable == actualUnextinguishable)
            {
                matched++;
            }
        }

        string evidence =
            "放射対象 " + total + "件 / " + OutcomeInspectionSeconds.ToString("0") +
            "秒の確認済み " + inspected + "件 / 実状と一致 " + matched + "件";
        if (inspected < total)
        {
            observation.Record("F-06", false, evidence + "（未確認の火元あり）");
            return;
        }

        if (matched < total)
        {
            observation.Record(
                "F-06",
                false,
                evidence + "（確認後に実状が変化し、再確認していない）");
            return;
        }

        observation.Record("F-06", true, evidence);
    }

    void ApplyResultReport(
        OfficialTrainingObservation observation,
        string code,
        string label)
    {
        if (!extinguishingResultReported)
        {
            observation.Record(code, false, label + "が未実施");
            return;
        }

        observation.NotMeasured(code, label + "の送信は記録。受領（Ack）の記録が未実装");
    }

    void BuildEvacuationObservation(
        OfficialTrainingObservation observation,
        bool playerEvacuated,
        int customerTotal,
        int remainingCustomers,
        int incapacitatedCustomers)
    {
        // E-00：経路上の火煙・閉塞・混雑の確認と経路更新を記録していない。
        observation.NotMeasured(
            "E-00",
            "経路上の火煙・閉塞・混雑の確認と経路更新が未計測（方向と距離のみでは判定しない）");

        // E-01：伝達内容と相手への到達を確認していない。
        observation.NotMeasured(
            "E-01",
            "伝達内容・合図・到達確認が未計測（範囲内の操作のみでは達成としない）");

        // E-02：経路共有の送受信と認識合わせを記録していない。
        observation.NotMeasured("E-02", "避難経路の共有・受領（Ack）の記録が未実装");

        // E-03 / E-04：建物の階構成と承認済み優先順が未設定。
        observation.Set("E-03", null, null, "階構成と承認済み避難順序が未設定");
        observation.Set("E-04", null, null, "階構成と承認済み避難順序が未設定");

        // E-05：確認対象区域の点検記録と負傷状況の評価が未実装。
        observation.NotMeasured(
            "E-05",
            "確認対象区域の点検記録・人数照合・負傷状況の評価が未実装");

        // E-06：残留者と未確認者を区別して記録できない。
        observation.NotMeasured(
            "E-06",
            customerTotal > 0
                ? "避難・残留・負傷は記録。未確認者を残留者と区別できない"
                : "避難対象者が存在しないため記録なし");

        // E-07 / E-08：設備と利用者特性が未設定。
        observation.Set("E-07", null, null, "エレベーター設備の有無が未設定");
        observation.Set("E-08", null, null, "対象利用者の特性情報が未設定");

        // EC-01：指揮者から指示する運用かどうかが未設定。
        observation.Set("EC-01", null, null, "指揮者からの指示運用が未設定");

        // EC-02 / EC-03：出火階・直上階の区域定義が未設定。
        observation.Set("EC-02", null, null, "出火階の対象区域が未設定（誘導1回では達成としない）");
        observation.Set("EC-03", null, null, "直上階の対象区域と誘導担当が未設定");

        // EC-04：避難状況の報告操作が未実装。
        observation.NotMeasured("EC-04", "区域別の避難・残留・未確認の報告操作が未実装");

        // S-01 / S-02：未確認者の区別と、負傷と死亡の分離ができていない。
        if (customerTotal <= 0)
        {
            observation.NotApplicable("S-01", "避難対象者が存在しない");
            observation.NotApplicable("S-02", "避難対象者が存在しない");
        }
        else
        {
            observation.NotMeasured(
                "S-01",
                "残留 " + remainingCustomers + "人を未確認者と区別できない");
            observation.NotMeasured(
                "S-02",
                "負傷の程度を死亡状態と分離して記録できない（行動不能 " +
                incapacitatedCustomers + "人）");
        }

        // S-03：実際の安全区域到達で判定する。
        observation.Record(
            "S-03",
            playerEvacuated,
            playerEvacuated ? "安全区域（出口）への到達を確認" : "安全区域への到達を確認できず");
    }

    /// <summary>
    /// 放射対象とした炎ごとの、消火結果の確認状況。
    /// 鎮火後に炎のオブジェクトが無効化されても判定できるよう、最後の観測点を保持する。
    /// </summary>
    sealed class FireOutcomeInspection
    {
        public FireExtinguishable Fire;
        public Vector3 ObservationPoint;
        public float GazeSeconds;
        public bool Inspected;
        public bool ObservedExtinguished;
        public bool ObservedUnextinguishable;
    }

    void Update()
    {
        if (!initialized || outcomeInspections.Count == 0) return;

        float now = Time.time;
        if (now < nextOutcomeInspectionTime) return;
        float delta = Mathf.Max(0f, now - lastOutcomeInspectionTime);
        lastOutcomeInspectionTime = now;
        nextOutcomeInspectionTime = now + OutcomeInspectionInterval;

        Camera camera = ResolvePlayerCamera();
        if (camera == null) return;

        foreach (FireOutcomeInspection entry in outcomeInspections.Values)
        {
            // 燃えている間は観測点を追従させ、鎮火後は最後の位置を見続ける。
            if (entry.Fire != null && entry.Fire.gameObject.activeInHierarchy &&
                !entry.Fire.IsExtinguished)
            {
                entry.ObservationPoint = entry.Fire.transform.position + Vector3.up * 0.5f;
            }

            bool visible = FireVisibilityUtility.IsWorldPointVisible(
                camera,
                entry.ObservationPoint,
                entry.Fire != null ? entry.Fire.transform : null,
                localPlayer);
            if (!visible)
            {
                entry.GazeSeconds = 0f;
                continue;
            }

            entry.GazeSeconds += delta;
            if (entry.GazeSeconds < OutcomeInspectionSeconds) continue;

            // 規定時間を満たした後も、見続けている間は観測結果を更新する。
            entry.Inspected = true;
            entry.ObservedExtinguished = entry.Fire != null && entry.Fire.IsExtinguished;
            entry.ObservedUnextinguishable =
                entry.Fire != null && entry.Fire.IsUnextinguishable;
        }
    }

    Camera ResolvePlayerCamera()
    {
        if (playerCamera != null && playerCamera.isActiveAndEnabled) return playerCamera;
        if (localPlayer == null) return null;

        playerCamera = localPlayer.GetComponentInChildren<Camera>(true);
        if (playerCamera == null || !playerCamera.isActiveAndEnabled)
        {
            playerCamera = Camera.main;
        }

        return playerCamera;
    }

    void RegisterOutcomeInspection(FireExtinguishable fire)
    {
        EntityId id = fire.GetEntityId();
        if (outcomeInspections.ContainsKey(id)) return;

        outcomeInspections.Add(id, new FireOutcomeInspection
        {
            Fire = fire,
            ObservationPoint = fire.transform.position + Vector3.up * 0.5f
        });
    }

    static bool CanRecordActor(Transform actor)
    {
        if (instance == null || !instance.initialized || actor == null ||
            instance.localPlayer == null)
        {
            return false;
        }

        return actor == instance.localPlayer ||
               actor.IsChildOf(instance.localPlayer) ||
               instance.localPlayer.IsChildOf(actor);
    }

    bool IsGuidanceDirectionSafe(Vector3 position, Vector3 direction)
    {
        if (!reporterSituationReceived && !fireOutcomeReceived)
        {
            return false;
        }

        direction.y = 0f;
        if (direction.sqrMagnitude <= 0.001f)
        {
            return false;
        }
        direction.Normalize();

        for (int i = 0; i < initialFires.Count; i++)
        {
            FireExtinguishable fire = initialFires[i];
            if (fire == null || fire.IsExtinguished ||
                !fire.gameObject.activeInHierarchy)
            {
                continue;
            }

            Vector3 toFire = fire.transform.position - position;
            toFire.y = 0f;
            float distance = toFire.magnitude;
            if (distance <= 0.001f || distance > GuidanceDirectionDangerDistance)
            {
                continue;
            }
            if (Vector3.Dot(direction, toFire / distance) > 0.35f)
            {
                return false;
            }
        }

        return HasReachableExit(position + direction * GuidanceProbeDistance);
    }

    bool HasReachableExit(Vector3 position)
    {
        GameObject[] exits;
        try
        {
            exits = GameObject.FindGameObjectsWithTag("Exit");
        }
        catch (UnityException)
        {
            return false;
        }

        if (!NavMesh.SamplePosition(position, out NavMeshHit start, 3f, NavMesh.AllAreas))
        {
            return false;
        }

        for (int i = 0; i < exits.Length; i++)
        {
            GameObject exit = exits[i];
            if (!TrainingExitUtility.IsConcreteExitTrigger(exit, trainingScene) ||
                !NavMesh.SamplePosition(exit.transform.position, out NavMeshHit destination,
                    3f, NavMesh.AllAreas))
            {
                continue;
            }

            var path = new NavMeshPath();
            if (NavMesh.CalculatePath(
                    start.position,
                    destination.position,
                    NavMesh.AllAreas,
                    path) &&
                path.status == NavMeshPathStatus.PathComplete)
            {
                return true;
            }
        }

        return false;
    }
}
