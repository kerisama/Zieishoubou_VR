using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRTraining.MVP
{
    /// <summary>安全必須項目の判定結果。学習点とは独立に表示する。</summary>
    public enum OfficialSafetyVerdict
    {
        /// <summary>適用される安全必須項目がない。</summary>
        NotEvaluated,
        /// <summary>未達成の安全必須項目がある。</summary>
        RetrainingRequired,
        /// <summary>未計測の安全必須項目があり、評価が完了していない。</summary>
        EvaluationIncomplete,
        /// <summary>適用される安全必須項目をすべて達成。</summary>
        Confirmed
    }

    /// <summary>活動別目標時間との比較結果。</summary>
    public enum OfficialTimeVerdict
    {
        /// <summary>承認済みの目標時間が設定されていない。</summary>
        NotEvaluated,
        /// <summary>比較できた目標をすべて満たした。</summary>
        WithinTargets,
        /// <summary>適用目標を超過した活動がある。</summary>
        ImprovementRequired
    }

    /// <summary>1項目ぶんの観測値。不明は null のままにし、false や true へ変換しない。</summary>
    public struct OfficialCriterionObservation
    {
        /// <summary>適用の有無。null は適用条件自体が不明であることを表す。</summary>
        public bool? Applicable;
        /// <summary>条件達成の有無。null は計測不能・未実装・証拠不足を表す。</summary>
        public bool? Observed;
        /// <summary>判定に使用した実測値や、計測できない理由。</summary>
        public string Evidence;
    }

    /// <summary>T-01 の時刻記録。すべて同一時計の秒数。未取得は null。</summary>
    public sealed class OfficialTrainingTimeline
    {
        public float? ScenarioStart;
        public float? Alarm;
        public float? Call;
        public float? Discharge;
        public float? EvacuationStart;
        public float? EvacuationComplete;
        public float? Handover;

        public bool HasAnyRecord =>
            ScenarioStart.HasValue || Alarm.HasValue || Call.HasValue ||
            Discharge.HasValue || EvacuationStart.HasValue ||
            EvacuationComplete.HasValue || Handover.HasValue;
    }

    /// <summary>
    /// T-02 の活動別目標。算定根拠・起算点・承認済み上限が揃ったものだけ比較する。
    /// </summary>
    public sealed class OfficialActivityTimeTarget
    {
        public string ActivityName;
        /// <summary>算定方法・採用資料。未記録なら比較しない。</summary>
        public string TargetMethod;
        /// <summary>起算点の説明。</summary>
        public string Origin;
        /// <summary>承認済みの上限秒数。未設定なら比較しない。</summary>
        public float? ApprovedLimitSeconds;
        /// <summary>同じ起算点での実測秒数。未計測なら比較しない。</summary>
        public float? MeasuredSeconds;
        /// <summary>安全判断による中止など、速さの失点にしない事情。</summary>
        public string Note;

        public bool IsComparable =>
            ApprovedLimitSeconds.HasValue &&
            MeasuredSeconds.HasValue &&
            !string.IsNullOrEmpty(TargetMethod);

        public bool IsExceeded =>
            IsComparable && MeasuredSeconds.Value > ApprovedLimitSeconds.Value;
    }

    /// <summary>
    /// 避難結果の記録。行動評価とは別に扱い、不明を 0 人としない。
    /// </summary>
    public sealed class OfficialOutcomeRecord
    {
        public int? Guided;
        public int? Evacuated;
        public int? Remaining;
        public int? Unknown;
        public int? Injured;
        public int? Dead;
        public readonly List<string> UncheckedAreas = new List<string>();

        public bool HasAnyRecord =>
            Guided.HasValue || Evacuated.HasValue || Remaining.HasValue ||
            Unknown.HasValue || Injured.HasValue || Dead.HasValue ||
            UncheckedAreas.Count > 0;
    }

    /// <summary>
    /// 訓練中に観測できた事実。項目コードごとに適用可否と達成可否を記録する。
    /// 観測していない項目は登録しないことで NotMeasured になる。
    /// </summary>
    public sealed class OfficialTrainingObservation
    {
        readonly Dictionary<string, OfficialCriterionObservation> entries =
            new Dictionary<string, OfficialCriterionObservation>();

        public OfficialTrainingRole Role;
        public float ElapsedSeconds;
        public readonly OfficialTrainingTimeline Timeline = new OfficialTrainingTimeline();
        public readonly List<OfficialActivityTimeTarget> ActivityTargets =
            new List<OfficialActivityTimeTarget>();
        public readonly OfficialOutcomeRecord Outcome = new OfficialOutcomeRecord();

        /// <summary>適用あり・計測済みとして記録する。</summary>
        public OfficialTrainingObservation Record(
            string code,
            bool observed,
            string evidence = null)
        {
            return Set(code, true, observed, evidence);
        }

        /// <summary>適用判定と達成判定をまとめて記録する。null は不明。</summary>
        public OfficialTrainingObservation Set(
            string code,
            bool? applicable,
            bool? observed,
            string evidence = null)
        {
            entries[code] = new OfficialCriterionObservation
            {
                Applicable = applicable,
                Observed = observed,
                Evidence = evidence
            };
            return this;
        }

        /// <summary>当該シナリオでは適用しないことを、理由付きで記録する。</summary>
        public OfficialTrainingObservation NotApplicable(string code, string reason)
        {
            return Set(code, false, null, reason);
        }

        /// <summary>適用はあるが計測できないことを、理由付きで記録する。</summary>
        public OfficialTrainingObservation NotMeasured(string code, string reason)
        {
            return Set(code, true, null, reason);
        }

        public bool TryGet(string code, out OfficialCriterionObservation observation)
        {
            return entries.TryGetValue(code, out observation);
        }
    }

    public sealed class OfficialCriterionResult
    {
        public OfficialCriterionDefinition Definition;
        public OfficialCriterionState State;
        /// <summary>判定に使用した実測値、対象外理由、または計測できない理由。</summary>
        public string Evidence;

        public string Code => Definition != null ? Definition.Code : string.Empty;
        public string Label => Definition != null ? Definition.Label : string.Empty;
        public bool Aggregated => Definition != null && Definition.Aggregated;
        public bool SafetyCritical => Definition != null && Definition.SafetyCritical;
    }

    public sealed class OfficialScoreSection
    {
        public OfficialScoreDimension Dimension;
        public string DisplayName;
        public readonly List<OfficialCriterionResult> Criteria =
            new List<OfficialCriterionResult>();

        /// <summary>適用数 N。集計対象のうち NotApplicable を除いた項目数。</summary>
        public int ApplicableCount;
        /// <summary>計測数 M。Achieved + Missed。</summary>
        public int MeasuredCount;
        /// <summary>Achieved の数。</summary>
        public int AchievedCount;
        /// <summary>観測済み達成率 100×Achieved/M。M=0 のときは未採点。</summary>
        public float ObservedAchievementRate;
        /// <summary>計測充足率 100×M/N。N=0 のときは対象外。</summary>
        public float MeasurementCoverage;

        /// <summary>適用される集計対象項目があるか。</summary>
        public bool IsApplicable => ApplicableCount > 0;
        /// <summary>観測済み達成率を算出できるか。</summary>
        public bool HasObservedRate => MeasuredCount > 0;
        /// <summary>M=N かつ N&gt;0。このときだけ区分点が正式に確定する。</summary>
        public bool IsConfirmed => ApplicableCount > 0 && MeasuredCount == ApplicableCount;
    }

    public sealed class OfficialTrainingResult
    {
        public readonly List<OfficialScoreSection> Sections =
            new List<OfficialScoreSection>();

        /// <summary>行動手順・情報連携の学習点。</summary>
        public float LearningScore;
        /// <summary>適用区分があり、学習点を算出できたか。</summary>
        public bool HasLearningScore;
        /// <summary>全適用区分が M=N で確定しているか。false なら参考値。</summary>
        public bool IsLearningScoreConfirmed;

        public OfficialSafetyVerdict SafetyVerdict = OfficialSafetyVerdict.NotEvaluated;
        /// <summary>要再訓練の根拠となった安全必須項目。</summary>
        public readonly List<OfficialCriterionResult> SafetyRetrainingItems =
            new List<OfficialCriterionResult>();
        /// <summary>評価未完了の原因となった安全必須項目。</summary>
        public readonly List<OfficialCriterionResult> SafetyUnmeasuredItems =
            new List<OfficialCriterionResult>();

        public OfficialTimeVerdict TimeVerdict = OfficialTimeVerdict.NotEvaluated;
        /// <summary>目標を超過した活動。</summary>
        public readonly List<OfficialActivityTimeTarget> ExceededTargets =
            new List<OfficialActivityTimeTarget>();
        /// <summary>目標値または実測が揃わず比較できなかった活動。</summary>
        public readonly List<OfficialActivityTimeTarget> UncomparableTargets =
            new List<OfficialActivityTimeTarget>();

        public OfficialTrainingTimeline Timeline;
        public OfficialOutcomeRecord Outcome;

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
    /// markdowns/採点_集計ルール.csv（仕様版 2.0 / 2026-10-02）に従って採点する。
    /// 学習点は行動手順と情報連携だけで構成し、安全性と対応時間は独立に判定する。
    /// 本仕様は公的資料を参考にした独自の教材評価であり、公的な合否判定ではない。
    /// </summary>
    public static class OfficialTrainingEvaluator
    {
        public const float ProcedureWeight = 0.50f;
        public const float CoordinationWeight = 0.50f;
        /// <summary>安全性は必須条件の独立検証とし、学習点には加算しない。</summary>
        public const float SafetyWeight = 0f;
        /// <summary>対応時間は活動別の実測と目標比較とし、学習点には加算しない。</summary>
        public const float ResponseTimeWeight = 0f;

        public static OfficialTrainingResult Evaluate(OfficialTrainingObservation observation)
        {
            if (observation == null) throw new ArgumentNullException(nameof(observation));

            var result = new OfficialTrainingResult
            {
                Timeline = observation.Timeline,
                Outcome = observation.Outcome
            };

            OfficialScoreSection procedure = NewSection(
                OfficialScoreDimension.Procedure, "行動手順");
            OfficialScoreSection coordination = NewSection(
                OfficialScoreDimension.Coordination, "情報連携");
            OfficialScoreSection safety = NewSection(
                OfficialScoreDimension.Safety, "安全性");
            OfficialScoreSection responseTime = NewSection(
                OfficialScoreDimension.ResponseTime, "対応時間");
            result.Sections.Add(procedure);
            result.Sections.Add(coordination);
            result.Sections.Add(safety);
            result.Sections.Add(responseTime);

            List<OfficialCriterionDefinition> definitions =
                OfficialCriterionCatalog.ForRole(observation.Role);
            for (int i = 0; i < definitions.Count; i++)
            {
                OfficialCriterionDefinition definition = definitions[i];
                OfficialCriterionResult criterion = Resolve(definition, observation);
                result.GetSection(definition.Dimension).Criteria.Add(criterion);
            }

            for (int i = 0; i < result.Sections.Count; i++)
            {
                Finalize(result.Sections[i]);
            }

            ApplyLearningScore(result, procedure, coordination);
            ApplySafetyVerdict(result);
            ApplyTimeVerdict(result, observation);
            return result;
        }

        static OfficialCriterionResult Resolve(
            OfficialCriterionDefinition definition,
            OfficialTrainingObservation observation)
        {
            var criterion = new OfficialCriterionResult { Definition = definition };
            if (!observation.TryGet(definition.Code, out OfficialCriterionObservation entry))
            {
                // 観測が登録されていない項目は証拠不足として扱い、未実装を対象外にしない。
                criterion.State = OfficialCriterionState.NotMeasured;
                criterion.Evidence = "観測未登録（証拠不足）";
                return criterion;
            }

            criterion.Evidence = entry.Evidence;
            if (entry.Applicable.HasValue && !entry.Applicable.Value)
            {
                criterion.State = OfficialCriterionState.NotApplicable;
                return criterion;
            }

            if (!entry.Applicable.HasValue)
            {
                // 適用条件自体が不明なら NotMeasured。
                criterion.State = OfficialCriterionState.NotMeasured;
                if (string.IsNullOrEmpty(criterion.Evidence))
                {
                    criterion.Evidence = "適用条件が未設定";
                }

                return criterion;
            }

            if (!entry.Observed.HasValue)
            {
                criterion.State = OfficialCriterionState.NotMeasured;
                return criterion;
            }

            criterion.State = entry.Observed.Value
                ? OfficialCriterionState.Achieved
                : OfficialCriterionState.Missed;
            return criterion;
        }

        static void Finalize(OfficialScoreSection section)
        {
            int applicable = 0;
            int measured = 0;
            int achieved = 0;
            for (int i = 0; i < section.Criteria.Count; i++)
            {
                OfficialCriterionResult criterion = section.Criteria[i];
                if (!criterion.Aggregated ||
                    criterion.State == OfficialCriterionState.NotApplicable)
                {
                    continue;
                }

                applicable++;
                if (criterion.State == OfficialCriterionState.NotMeasured) continue;

                measured++;
                if (criterion.State == OfficialCriterionState.Achieved) achieved++;
            }

            section.ApplicableCount = applicable;
            section.MeasuredCount = measured;
            section.AchievedCount = achieved;
            section.ObservedAchievementRate = measured > 0
                ? RoundOneDecimal(achieved * 100f / measured)
                : 0f;
            section.MeasurementCoverage = applicable > 0
                ? RoundOneDecimal(measured * 100f / applicable)
                : 0f;
        }

        static void ApplyLearningScore(
            OfficialTrainingResult result,
            OfficialScoreSection procedure,
            OfficialScoreSection coordination)
        {
            float weighted = 0f;
            float totalWeight = 0f;
            bool confirmed = true;
            bool rateAvailable = true;

            Accumulate(procedure, ProcedureWeight,
                ref weighted, ref totalWeight, ref confirmed, ref rateAvailable);
            Accumulate(coordination, CoordinationWeight,
                ref weighted, ref totalWeight, ref confirmed, ref rateAvailable);

            if (totalWeight <= 0f || !rateAvailable)
            {
                // 適用区分がない、または観測済み達成率を出せない区分がある。
                result.HasLearningScore = false;
                result.IsLearningScoreConfirmed = false;
                result.LearningScore = 0f;
                return;
            }

            result.HasLearningScore = true;
            result.IsLearningScoreConfirmed = confirmed;
            result.LearningScore = RoundOneDecimal(weighted / totalWeight);
        }

        static void Accumulate(
            OfficialScoreSection section,
            float weight,
            ref float weighted,
            ref float totalWeight,
            ref bool confirmed,
            ref bool rateAvailable)
        {
            // 事前適用判定で N=0 の区分だけを重みから除外し、未計測では再配分しない。
            if (!section.IsApplicable) return;

            totalWeight += weight;
            if (!section.HasObservedRate)
            {
                rateAvailable = false;
                return;
            }

            weighted += section.ObservedAchievementRate * weight;
            if (!section.IsConfirmed) confirmed = false;
        }

        static void ApplySafetyVerdict(OfficialTrainingResult result)
        {
            int applicable = 0;
            for (int s = 0; s < result.Sections.Count; s++)
            {
                List<OfficialCriterionResult> criteria = result.Sections[s].Criteria;
                for (int i = 0; i < criteria.Count; i++)
                {
                    OfficialCriterionResult criterion = criteria[i];
                    if (!criterion.SafetyCritical ||
                        criterion.State == OfficialCriterionState.NotApplicable)
                    {
                        continue;
                    }

                    applicable++;
                    if (criterion.State == OfficialCriterionState.Missed)
                    {
                        result.SafetyRetrainingItems.Add(criterion);
                    }
                    else if (criterion.State == OfficialCriterionState.NotMeasured)
                    {
                        result.SafetyUnmeasuredItems.Add(criterion);
                    }
                }
            }

            if (applicable == 0)
            {
                result.SafetyVerdict = OfficialSafetyVerdict.NotEvaluated;
                return;
            }

            if (result.SafetyRetrainingItems.Count > 0)
            {
                // 要再訓練と未計測が併存する場合は両方のリストを残して表示する。
                result.SafetyVerdict = OfficialSafetyVerdict.RetrainingRequired;
                return;
            }

            result.SafetyVerdict = result.SafetyUnmeasuredItems.Count > 0
                ? OfficialSafetyVerdict.EvaluationIncomplete
                : OfficialSafetyVerdict.Confirmed;
        }

        static void ApplyTimeVerdict(
            OfficialTrainingResult result,
            OfficialTrainingObservation observation)
        {
            int comparable = 0;
            for (int i = 0; i < observation.ActivityTargets.Count; i++)
            {
                OfficialActivityTimeTarget target = observation.ActivityTargets[i];
                if (target == null) continue;

                if (!target.IsComparable)
                {
                    result.UncomparableTargets.Add(target);
                    continue;
                }

                comparable++;
                if (target.IsExceeded) result.ExceededTargets.Add(target);
            }

            if (comparable == 0)
            {
                result.TimeVerdict = OfficialTimeVerdict.NotEvaluated;
                return;
            }

            result.TimeVerdict = result.ExceededTargets.Count > 0
                ? OfficialTimeVerdict.ImprovementRequired
                : OfficialTimeVerdict.WithinTargets;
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

        static float RoundOneDecimal(float value)
        {
            return Mathf.Round(value * 10f) / 10f;
        }
    }
}
