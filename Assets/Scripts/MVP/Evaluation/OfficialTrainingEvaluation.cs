using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRTraining.MVP
{
    public enum OfficialTrainingRole
    {
        Reporter,
        Firefighter,
        EvacuationGuide
    }

    public enum OfficialScoreDimension
    {
        Procedure,
        Coordination,
        Safety,
        ResponseTime
    }

    public enum OfficialCriterionState
    {
        Achieved,
        Missed,
        NotMeasured,
        NotApplicable
    }

    /// <summary>
    /// 現行ゲームから観測できた事実を、公式資料の訓練項目へ渡すためのスナップショット。
    /// nullable bool の null は、現在のゲーム操作では判定できないことを表す。
    /// </summary>
    public sealed class OfficialTrainingObservation
    {
        public OfficialTrainingRole Role;
        public float ElapsedSeconds;
        public bool? FireFailure;

        // 通報
        public bool? FireDiscovered;
        public bool? FireWarningGiven;
        public bool? Call119Completed;

        // 初期消火
        public bool? FireKnownBeforeExtinguisherPickup;
        public bool? ExtinguisherPickedUp;
        public bool? SafeExtinguishingPosition;
        public bool? FireSpreadAssessed;
        public bool? EscapeRouteSecured;
        public bool? SafetyPinPulled;
        public bool? NozzleAimed;
        public bool? ExtinguisherDischarged;
        public bool? ExtinguishingOutcomeConfirmed;
        public bool? ExtinguishingResultReported;

        // 避難
        public bool? EvacuationRouteConfirmed;
        public bool? FireFloorAndAbovePrioritized;
        public bool? UpperFloorsThenLowerFloors;
        public bool? StragglersAndInjuriesChecked;
        public bool? FireInformationUsedForSafeGuidance;
        public bool? CustomersSafelyEvacuatedAfterDirection;

        // 連携（通報係）
        public bool? AlarmLocationChecked;
        public bool? FireLocationShared;
        public bool? FailureBroadcastMade;

        // 連携（初期消火係）
        public bool? FirefighterInstructionReceived;
        public bool? TeamsInstructed;
        public bool? InitialExtinguishingPerformed;
        public bool? FireRoomDoorClosedAfterFailure;
        public bool? CooperatedWithEvacuationAfterFailure;

        // 連携（避難誘導係）
        public bool? EvacuationInstructionReceived;
        public bool? FireFloorEvacuationStarted;
        public bool? AboveFloorEvacuatedAfterFailure;

        // 安全結果
        public bool? NoUnsafeExtinguishing;
        public bool? AllCustomersEvacuated;
        public bool? NoCustomerIncapacitated;
        public bool? PlayerEvacuated;
    }

    public sealed class OfficialCriterionResult
    {
        public string Code;
        public string Label;
        public string Detail;
        public OfficialCriterionState State;
    }

    public sealed class OfficialScoreSection
    {
        public OfficialScoreDimension Dimension;
        public string DisplayName;
        public float Score;
        public bool IsScored;
        public readonly List<OfficialCriterionResult> Criteria =
            new List<OfficialCriterionResult>();

        public int AchievedCount
        {
            get
            {
                int count = 0;
                for (int i = 0; i < Criteria.Count; i++)
                {
                    if (Criteria[i].State == OfficialCriterionState.Achieved) count++;
                }
                return count;
            }
        }

        public int MeasuredCount
        {
            get
            {
                int count = 0;
                for (int i = 0; i < Criteria.Count; i++)
                {
                    OfficialCriterionState state = Criteria[i].State;
                    if (state == OfficialCriterionState.Achieved ||
                        state == OfficialCriterionState.Missed)
                    {
                        count++;
                    }
                }
                return count;
            }
        }
    }

    public sealed class OfficialTrainingResult
    {
        public float Overall;
        public bool SafetyGateApplied;
        public readonly List<OfficialScoreSection> Sections =
            new List<OfficialScoreSection>();

        public OfficialScoreSection GetSection(OfficialScoreDimension dimension)
        {
            for (int i = 0; i < Sections.Count; i++)
            {
                if (Sections[i].Dimension == dimension) return Sections[i];
            }
            return null;
        }
    }

    /// <summary>
    /// 広島市の通報・消火・避難・総合訓練資料と、東京消防庁の
    /// 防火管理体制指導マニュアル／行動チェック表を項目体系として使用する。
    /// 配点と時間閾値は公的な合否基準ではなく、本シミュレーション用の評価値。
    /// </summary>
    public static class OfficialTrainingEvaluator
    {
        public const float ProcedureWeight = 0.35f;
        public const float CoordinationWeight = 0.25f;
        public const float SafetyWeight = 0.25f;
        public const float ResponseTimeWeight = 0.15f;
        public const float SafetyGateThreshold = 60f;
        public const float SafetyGateOverallCap = 59f;

        public static OfficialTrainingResult Evaluate(OfficialTrainingObservation observation)
        {
            if (observation == null) throw new ArgumentNullException(nameof(observation));

            var result = new OfficialTrainingResult();
            OfficialScoreSection procedure = NewSection(
                OfficialScoreDimension.Procedure,
                "行動手順");
            OfficialScoreSection coordination = NewSection(
                OfficialScoreDimension.Coordination,
                "情報連携");
            OfficialScoreSection safety = NewSection(
                OfficialScoreDimension.Safety,
                "安全性");
            OfficialScoreSection responseTime = NewSection(
                OfficialScoreDimension.ResponseTime,
                "対応時間");

            BuildRoleCriteria(observation, procedure, coordination, safety);
            FinalizeMeasuredSection(procedure);
            FinalizeMeasuredSection(coordination);
            FinalizeMeasuredSection(safety);
            BuildResponseTimeSection(observation.ElapsedSeconds, responseTime);

            result.Sections.Add(procedure);
            result.Sections.Add(coordination);
            result.Sections.Add(safety);
            result.Sections.Add(responseTime);
            result.Overall = CalculateOverall(result.Sections);

            if (safety.IsScored && safety.Score < SafetyGateThreshold)
            {
                result.SafetyGateApplied = true;
                result.Overall = Mathf.Min(result.Overall, SafetyGateOverallCap);
            }

            result.Overall = RoundOneDecimal(result.Overall);
            return result;
        }

        public static float CalculateResponseTimeScore(float elapsedSeconds)
        {
            elapsedSeconds = Mathf.Max(0f, elapsedSeconds);
            if (elapsedSeconds <= 180f) return 100f;
            if (elapsedSeconds <= 240f) return 88f;
            if (elapsedSeconds <= 300f) return 75f;
            if (elapsedSeconds <= 420f) return 60f;
            return 40f;
        }

        static void BuildRoleCriteria(
            OfficialTrainingObservation observation,
            OfficialScoreSection procedure,
            OfficialScoreSection coordination,
            OfficialScoreSection safety)
        {
            switch (observation.Role)
            {
                case OfficialTrainingRole.Reporter:
                    BuildReporterCriteria(observation, procedure, coordination, safety);
                    break;
                case OfficialTrainingRole.Firefighter:
                    BuildFirefighterCriteria(observation, procedure, coordination, safety);
                    break;
                case OfficialTrainingRole.EvacuationGuide:
                    BuildEvacuationCriteria(observation, procedure, coordination, safety);
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }
        }

        static void BuildReporterCriteria(
            OfficialTrainingObservation observation,
            OfficialScoreSection procedure,
            OfficialScoreSection coordination,
            OfficialScoreSection safety)
        {
            Add(procedure, "R-01", "火災警報を確認し、火災場所を確認する",
                InferFireDiscovered(observation),
                "炎に照準を合わせた火災確認操作から判定");
            Add(procedure, "R-02", "周りの客に火災発生を伝える",
                observation.FireWarningGiven,
                "客の近くで行った火災発生の声掛けから判定");
            Add(procedure, "R-03", "119番通報を行い、火災発生を伝える",
                observation.Call119Completed,
                "119番の通報会話完了から判定");

            Add(coordination, "RC-01", "放送・受信機から火災場所を確認する",
                observation.AlarmLocationChecked);
            Add(coordination, "RC-02", "他の従業員に火災発生と火災場所を伝える",
                observation.FireLocationShared);
            AddConditional(
                coordination,
                "RC-03",
                "初期消火失敗時に館内放送を実施する",
                observation.FireFailure,
                observation.FailureBroadcastMade);

            Add(safety, "S-01", "自身も安全な出口まで避難する",
                observation.PlayerEvacuated);
        }

        static bool? InferFireDiscovered(OfficialTrainingObservation observation)
        {
            bool?[] evidence =
            {
                observation.FireDiscovered,
                observation.AlarmLocationChecked
            };

            bool hasMeasuredEvidence = false;
            for (int i = 0; i < evidence.Length; i++)
            {
                if (!evidence[i].HasValue) continue;
                hasMeasuredEvidence = true;
                if (evidence[i].Value) return true;
            }

            return hasMeasuredEvidence ? (bool?)false : null;
        }

        static void BuildFirefighterCriteria(
            OfficialTrainingObservation observation,
            OfficialScoreSection procedure,
            OfficialScoreSection coordination,
            OfficialScoreSection safety)
        {
            Add(procedure, "F-01", "火災を確認してから近くの消火器を探す",
                observation.FireKnownBeforeExtinguisherPickup,
                "直接確認または通報係からの情報受信後に消火器を取得したか判定");
            Add(procedure, "F-02", "火元から約5m離れて消火器を使う",
                observation.SafeExtinguishingPosition,
                "火元から水平距離5m以上離れた放射位置から判定");
            Add(procedure, "F-03", "炎・煙の延焼状況と天井到達を確認する",
                observation.FireSpreadAssessed,
                "消火不能条件下で放射しなかったかを判定");
            Add(procedure, "F-04", "避難経路を確保してから消火する",
                observation.EscapeRouteSecured,
                "放射位置から出口へのNavMesh経路で判定");
            Add(procedure, "F-05", "安全ピンを引き抜く",
                observation.SafetyPinPulled);
            Add(procedure, "F-06", "ノズルを取り出し、炎へ向ける",
                observation.NozzleAimed);
            Add(procedure, "F-07", "レバーを握り、放射する",
                observation.ExtinguisherDischarged);
            Add(procedure, "F-08", "消火結果を確認する",
                observation.ExtinguishingOutcomeConfirmed,
                "訓練終了時の火災状態から判定");
            AddConditional(
                procedure,
                "F-09S",
                "消火成功時、消火成功を他の従業員に伝える",
                observation.FireFailure.HasValue
                    ? (bool?)!observation.FireFailure.Value
                    : null,
                observation.ExtinguishingResultReported,
                "消火失敗のため対象外");
            AddConditional(
                procedure,
                "F-09F",
                "消火失敗時、消火失敗と延焼状況を他の従業員に伝える",
                observation.FireFailure,
                observation.ExtinguishingResultReported,
                "消火成功のため対象外");

            Add(coordination, "FC-01", "通報係の指示を受け、出火場所を確認する",
                observation.FirefighterInstructionReceived);
            Add(coordination, "FC-02", "各担当へ通報・避難を指示する",
                observation.TeamsInstructed);
            Add(coordination, "FC-03", "初期消火を行う",
                observation.InitialExtinguishingPerformed);
            AddConditional(
                coordination,
                "FC-04",
                "初期消火失敗時に出火室の扉を閉鎖する",
                observation.FireFailure,
                observation.FireRoomDoorClosedAfterFailure);
            AddConditional(
                coordination,
                "FC-05",
                "初期消火失敗時に避難誘導係と協力する",
                observation.FireFailure,
                observation.CooperatedWithEvacuationAfterFailure);

            Add(safety, "S-01", "危険な火勢では消火を中止する",
                observation.NoUnsafeExtinguishing);
            Add(safety, "S-02", "安全な距離から放射する",
                observation.SafeExtinguishingPosition);
            Add(safety, "S-03", "退路を確保した位置から放射する",
                observation.EscapeRouteSecured);
            Add(safety, "S-04", "自身も安全な出口まで避難する",
                observation.PlayerEvacuated);
        }

        static void BuildEvacuationCriteria(
            OfficialTrainingObservation observation,
            OfficialScoreSection procedure,
            OfficialScoreSection coordination,
            OfficialScoreSection safety)
        {
            Add(procedure, "E-00", "共有された火災情報を基に危険箇所を避けて誘導する",
                observation.FireInformationUsedForSafeGuidance,
                "通報・消火係から情報を受けた後の誘導方向と安全な出口への経路から判定");
            Add(procedure, "E-01", "冷静に『火事です』などと火災発生を知らせる",
                observation.FireWarningGiven,
                "客への声掛け・誘導操作から判定");
            Add(procedure, "E-02", "使用可能な避難経路を通報係と確認する",
                observation.EvacuationRouteConfirmed);
            Add(procedure, "E-03", "出火階と直上階を優先して避難誘導する",
                observation.FireFloorAndAbovePrioritized);
            Add(procedure, "E-04", "上階の後に下階を避難誘導する",
                observation.UpperFloorsThenLowerFloors);
            Add(procedure, "E-05", "逃げ遅れ・けが人を確認する",
                observation.StragglersAndInjuriesChecked,
                "訓練終了時の客の残留・負傷状態から判定");
            Add(procedure, "E-06", "避難方向を示して客を安全に避難させる",
                observation.CustomersSafelyEvacuatedAfterDirection,
                "誘導操作、全員の避難完了、負傷者なしの3条件から判定");

            Add(coordination, "EC-01", "初期消火担当から指示を受ける",
                observation.EvacuationInstructionReceived);
            Add(coordination, "EC-02", "出火階の避難誘導を開始する",
                observation.FireFloorEvacuationStarted,
                "客への誘導操作から判定");
            AddConditional(
                coordination,
                "EC-03",
                "初期消火失敗時に直上階を避難誘導する",
                observation.FireFailure,
                observation.AboveFloorEvacuatedAfterFailure);

            Add(safety, "S-01", "すべての客を避難させる",
                observation.AllCustomersEvacuated);
            Add(safety, "S-02", "けが人を出さずに避難させる",
                observation.NoCustomerIncapacitated);
            Add(safety, "S-03", "自身も安全な出口まで避難する",
                observation.PlayerEvacuated);
        }

        static void Add(
            OfficialScoreSection section,
            string code,
            string label,
            bool? observed,
            string detail = "")
        {
            section.Criteria.Add(new OfficialCriterionResult
            {
                Code = code,
                Label = label,
                Detail = detail,
                State = !observed.HasValue
                    ? OfficialCriterionState.NotMeasured
                    : observed.Value
                        ? OfficialCriterionState.Achieved
                        : OfficialCriterionState.Missed
            });
        }

        static void AddConditional(
            OfficialScoreSection section,
            string code,
            string label,
            bool? condition,
            bool? observed,
            string notApplicableDetail = "初期消火成功のため対象外")
        {
            if (condition.HasValue && !condition.Value)
            {
                section.Criteria.Add(new OfficialCriterionResult
                {
                    Code = code,
                    Label = label,
                    Detail = notApplicableDetail,
                    State = OfficialCriterionState.NotApplicable
                });
                return;
            }

            Add(section, code, label, condition.HasValue ? observed : null);
        }

        static OfficialScoreSection NewSection(
            OfficialScoreDimension dimension,
            string displayName)
        {
            return new OfficialScoreSection
            {
                Dimension = dimension,
                DisplayName = displayName
            };
        }

        static void FinalizeMeasuredSection(OfficialScoreSection section)
        {
            int measured = section.MeasuredCount;
            section.IsScored = measured > 0;
            section.Score = section.IsScored
                ? RoundOneDecimal(section.AchievedCount * 100f / measured)
                : 0f;
        }

        static void BuildResponseTimeSection(
            float elapsedSeconds,
            OfficialScoreSection section)
        {
            float safeElapsed = Mathf.Max(0f, elapsedSeconds);
            section.Criteria.Add(new OfficialCriterionResult
            {
                Code = "T-01",
                Label = "訓練完了まで180秒以内",
                Detail = "所要時間 " + FormatTime(safeElapsed) +
                         "（180/240/300/420秒のシミュレーション基準）",
                State = safeElapsed <= 180f
                    ? OfficialCriterionState.Achieved
                    : OfficialCriterionState.Missed
            });
            section.IsScored = true;
            section.Score = CalculateResponseTimeScore(safeElapsed);
        }

        static float CalculateOverall(IReadOnlyList<OfficialScoreSection> sections)
        {
            float weightedScore = 0f;
            float availableWeight = 0f;
            for (int i = 0; i < sections.Count; i++)
            {
                OfficialScoreSection section = sections[i];
                if (!section.IsScored) continue;

                float weight = GetWeight(section.Dimension);
                weightedScore += section.Score * weight;
                availableWeight += weight;
            }

            return availableWeight > 0f
                ? weightedScore / availableWeight
                : 0f;
        }

        static float GetWeight(OfficialScoreDimension dimension)
        {
            switch (dimension)
            {
                case OfficialScoreDimension.Procedure: return ProcedureWeight;
                case OfficialScoreDimension.Coordination: return CoordinationWeight;
                case OfficialScoreDimension.Safety: return SafetyWeight;
                case OfficialScoreDimension.ResponseTime: return ResponseTimeWeight;
                default: return 0f;
            }
        }

        static float RoundOneDecimal(float value)
        {
            return Mathf.Round(value * 10f) / 10f;
        }

        static string FormatTime(float seconds)
        {
            int totalSeconds = Mathf.Max(0, Mathf.FloorToInt(seconds));
            return (totalSeconds / 60).ToString("00") + ":" +
                   (totalSeconds % 60).ToString("00");
        }
    }
}
