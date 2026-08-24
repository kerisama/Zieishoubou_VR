using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRTraining.MVP
{
    public sealed class ChecklistResult
    {
        public RoleActionDefinition Definition;
        public bool Completed;
        public float Timestamp;
        public string ActorType;
    }

    public sealed class ScoreResult
    {
        public float AccuracyRaw;
        public float AccuracyMax;
        public float Accuracy;
        public float CoordinationRaw;
        public float CoordinationMax;
        public float Coordination;
        public float SafetyRaw;
        public float SafetyMax;
        public float Safety;
        public float ResponseTime;
        public float Overall;
        public float CoordinationScore;
        public float ShareScore;
        public float MissingScore;
        public float DuplicateScore;
        public float WaitScore;
        public float ShareDelayInspection;
        public float ShareDelayBroadcast;
        public float ShareDelayAbort;
        public int MissingActions;
        public int DuplicateActions;
        public readonly List<ChecklistResult> Checklist = new List<ChecklistResult>();
        public readonly List<string> Improvements = new List<string>();
    }

    public static class EvaluationEngine
    {
        public static ScoreResult Evaluate(TrainingSessionState state)
        {
            return Evaluate(state, null);
        }

        public static ScoreResult Evaluate(TrainingSessionState state, ScoreCriteria criteriaAsset)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));

            var criteria = new ScoreCriteriaSnapshot(criteriaAsset);

            var result = new ScoreResult
            {
                AccuracyMax = Mathf.Max(1, ActionCatalog.AccuracyMaximum(state.PlayerRole)),
                CoordinationMax = Mathf.Max(1, ActionCatalog.CoordinationMaximum(state.PlayerRole)),
                SafetyMax = criteria.SafetyMaximum,
                ResponseTime = TimeScore(state.ElapsedTime, criteria)
            };

            IReadOnlyList<RoleActionDefinition> all = ActionCatalog.All;
            int globalCompleted = 0;
            for (int i = 0; i < all.Count; i++)
            {
                RoleActionDefinition definition = all[i];
                bool completed = state.TryGetCompletion(definition.Id, out CompletedAction completion);
                if (completed) globalCompleted++;

                if (definition.Role != state.PlayerRole)
                {
                    continue;
                }

                bool playerCompleted = completed && completion.ActorType == "Player";
                if (playerCompleted)
                {
                    result.AccuracyRaw += definition.AccuracyPoints;
                    result.CoordinationRaw += definition.CoordinationPoints;
                }

                result.Checklist.Add(new ChecklistResult
                {
                    Definition = definition,
                    Completed = playerCompleted,
                    Timestamp = playerCompleted ? completion.Timestamp : -1f,
                    ActorType = completed ? completion.ActorType : string.Empty
                });
            }

            int safetyPenalty = 0;
            for (int i = 0; i < state.Penalties.Count; i++)
            {
                PenaltyRecord penalty = state.Penalties[i];
                switch (penalty.Category)
                {
                    case ScoreCategory.Accuracy:
                        result.AccuracyRaw -= penalty.Points;
                        break;
                    case ScoreCategory.Coordination:
                        result.CoordinationRaw -= penalty.Points;
                        break;
                    case ScoreCategory.Safety:
                        safetyPenalty += penalty.Points;
                        break;
                }
            }

            result.AccuracyRaw = Mathf.Clamp(result.AccuracyRaw, 0f, result.AccuracyMax);
            result.CoordinationRaw = Mathf.Clamp(result.CoordinationRaw, 0f, result.CoordinationMax);
            result.SafetyRaw = Mathf.Clamp(criteria.SafetyMaximum - safetyPenalty, 0f, criteria.SafetyMaximum);
            result.Accuracy = Normalize(result.AccuracyRaw, result.AccuracyMax);
            result.Coordination = Normalize(result.CoordinationRaw, result.CoordinationMax);
            result.Safety = Normalize(result.SafetyRaw, result.SafetyMax);

            result.Overall =
                criteria.AccuracyWeight * result.Accuracy +
                criteria.CoordinationWeight * result.Coordination +
                criteria.SafetyWeight * result.Safety +
                criteria.TimeWeight * result.ResponseTime;
            if (result.Safety < criteria.SafetyGateThreshold)
            {
                result.Overall = Mathf.Min(result.Overall, criteria.SafetyGateOverallCap);
            }

            result.Overall = Mathf.Round(result.Overall * 10f) / 10f;
            CalculateCoordination(state, result, globalCompleted, all.Count, criteria);
            BuildImprovements(state, result, criteria);
            return result;
        }

        public static float TimeScore(float elapsedSeconds)
        {
            return TimeScore(elapsedSeconds, new ScoreCriteriaSnapshot(null));
        }

        public static float TimeScore(float elapsedSeconds, ScoreCriteria criteriaAsset)
        {
            return TimeScore(elapsedSeconds, new ScoreCriteriaSnapshot(criteriaAsset));
        }

        static float TimeScore(float elapsedSeconds, ScoreCriteriaSnapshot criteria)
        {
            if (elapsedSeconds <= criteria.Time100Seconds) return 100f;
            if (elapsedSeconds <= criteria.Time88Seconds) return 88f;
            if (elapsedSeconds <= criteria.Time75Seconds) return 75f;
            if (elapsedSeconds <= criteria.Time60Seconds) return 60f;
            return 40f;
        }

        static void CalculateCoordination(
            TrainingSessionState state,
            ScoreResult result,
            int globalCompleted,
            int requiredCount,
            ScoreCriteriaSnapshot criteria)
        {
            result.ShareDelayInspection = Delay(
                state, RoleActionId.InspectFire, RoleActionId.ReportFire);
            result.ShareDelayBroadcast = Delay(
                state, RoleActionId.ReportFire, RoleActionId.Broadcast);
            result.ShareDelayAbort = Delay(
                state, RoleActionId.UseExtinguisher, RoleActionId.AbortAndReport);

            float d1 = DelayScore(
                result.ShareDelayInspection,
                criteria.InspectionReportTarget,
                criteria.InspectionReportMaximum);
            float d2 = DelayScore(
                result.ShareDelayBroadcast,
                criteria.BroadcastTarget,
                criteria.BroadcastMaximum);
            float d3 = DelayScore(
                result.ShareDelayAbort,
                criteria.AbortReportTarget,
                criteria.AbortReportMaximum);
            result.ShareScore = (d1 + d2 + d3) / 3f;

            result.MissingActions = Mathf.Max(0, requiredCount - globalCompleted);
            result.MissingScore = 1f - result.MissingActions / (float)Mathf.Max(1, requiredCount);
            result.DuplicateActions = 0;
            result.DuplicateScore = 1f;
            result.WaitScore = Mathf.Clamp01(
                (criteria.WaitMaximum - state.WaitTime) / criteria.WaitMaximum);

            if (state.Mode == TrainingMode.SinglePlayer)
            {
                result.CoordinationScore = 100f * (
                    0.40f * result.ShareScore +
                    0.30f * result.MissingScore +
                    0.30f * result.WaitScore);
            }
            else
            {
                result.CoordinationScore = 100f * (
                    0.35f * result.ShareScore +
                    0.25f * result.MissingScore +
                    0.15f * result.DuplicateScore +
                    0.25f * result.WaitScore);
            }
            result.CoordinationScore = Mathf.Round(result.CoordinationScore * 10f) / 10f;
        }

        static float Delay(TrainingSessionState state, RoleActionId from, RoleActionId to)
        {
            if (!state.TryGetCompletion(from, out CompletedAction fromAction) ||
                !state.TryGetCompletion(to, out CompletedAction toAction))
            {
                return -1f;
            }

            return Mathf.Max(0f, toAction.Timestamp - fromAction.Timestamp);
        }

        static float DelayScore(float delay, float target, float maximum)
        {
            if (delay < 0f) return 0f;
            return Mathf.Clamp01((maximum - delay) / Mathf.Max(0.001f, maximum - target));
        }

        static float Normalize(float raw, float maximum)
        {
            return Mathf.Clamp(raw / Mathf.Max(0.001f, maximum) * 100f, 0f, 100f);
        }

        static void BuildImprovements(
            TrainingSessionState state,
            ScoreResult result,
            ScoreCriteriaSnapshot criteria)
        {
            for (int i = 0; i < result.Checklist.Count; i++)
            {
                ChecklistResult item = result.Checklist[i];
                if (!item.Completed)
                {
                    result.Improvements.Add(
                        item.Definition.Step + "「" + item.Definition.Label + "」を実施してください。");
                }
            }

            for (int i = 0; i < state.Penalties.Count; i++)
            {
                result.Improvements.Add(state.Penalties[i].Message);
            }

            if (result.ShareDelayInspection > criteria.InspectionReportTarget)
            {
                result.Improvements.Add(
                    "現場確認後は" + criteria.InspectionReportTarget.ToString("0") +
                    "秒以内を目安に、出火場所と火災状況を通報係へ報告してください。");
            }

            if (result.ShareDelayBroadcast > criteria.BroadcastTarget)
            {
                result.Improvements.Add("火災報告を受けたら、119番通報と並行して速やかに館内放送を行ってください。");
            }

            if (result.ShareDelayAbort > criteria.AbortReportTarget)
            {
                result.Improvements.Add("消火不能と判断したら直ちに退避し、消火失敗を通報係へ伝えてください。");
            }

            if (result.Improvements.Count == 0)
            {
                result.Improvements.Add("標準手順を安全に完了しました。役割間の報告タイミングも良好です。");
            }
        }
    }
}
