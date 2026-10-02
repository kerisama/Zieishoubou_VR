using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace VRTraining.MVP
{
    public sealed class ActionLogger : IDisposable
    {
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        StreamWriter eventWriter;
        StreamWriter snapshotWriter;
        bool disposed;

        public static ActionLogger I { get; private set; }
        public string SessionId { get; }
        public string SessionDirectory { get; }

        ActionLogger(string sessionId)
        {
            SessionId = sessionId;
            string logRoot = Path.GetFullPath(
                Path.Combine(Application.dataPath, "..", "Data", "Logs"));
            SessionDirectory = Path.Combine(logRoot, sessionId);
            Directory.CreateDirectory(SessionDirectory);

            var utf8 = new UTF8Encoding(false);
            eventWriter = new StreamWriter(
                Path.Combine(SessionDirectory, "events.jsonl"), false, utf8)
            {
                AutoFlush = true
            };
            snapshotWriter = new StreamWriter(
                Path.Combine(SessionDirectory, "snapshots.csv"), false, utf8)
            {
                AutoFlush = true
            };
            snapshotWriter.WriteLine(
                "t,agentId,agentType,role,x,y,z,yaw,state,subState,smokeLevel,cumulativeDistance");
        }

        public static ActionLogger StartSession(string sessionId)
        {
            I?.Dispose();
            I = new ActionLogger(sessionId);
            return I;
        }

        public static string CreateSessionId(DateTime localNow)
        {
            return CreateSessionId(localNow, "S-01", TrainingMode.SinglePlayer);
        }

        public static string CreateSessionId(
            DateTime localNow,
            string scenarioId,
            TrainingMode mode)
        {
            string safeScenario = string.IsNullOrWhiteSpace(scenarioId)
                ? "scenario"
                : scenarioId.Replace("-", string.Empty).Replace(" ", string.Empty);
            string modeCode = mode == TrainingMode.SinglePlayer ? "single" : "multi";
            return localNow.ToString("yyyy-MM-dd'T'HH-mm-ss-fff", Invariant) +
                   "_" + safeScenario + "_" + modeCode;
        }

        public void LogEvent(
            float timestamp,
            string actorType,
            string actorId,
            TrainingRole role,
            string eventType,
            string targetId,
            Vector3 position,
            IDictionary<string, object> payload,
            bool resultOk)
        {
            if (disposed || eventWriter == null) return;

            var line = new StringBuilder(384);
            line.Append('{');
            AppendProperty(line, "t", timestamp, false);
            AppendProperty(line, "sessionId", SessionId, true);
            AppendProperty(line, "actorType", actorType, true);
            AppendProperty(line, "actorId", actorId, true);
            AppendProperty(line, "role", RoleCode(role), true);
            AppendProperty(line, "eventType", eventType, true);
            AppendProperty(line, "targetId", targetId ?? string.Empty, true);
            line.Append(",\"pos\":[")
                .Append(Number(position.x)).Append(',')
                .Append(Number(position.y)).Append(',')
                .Append(Number(position.z)).Append(']');
            line.Append(",\"payload\":");
            AppendPayload(line, payload);
            line.Append(",\"resultOk\":").Append(resultOk ? "true" : "false");
            line.Append('}');
            eventWriter.WriteLine(line.ToString());
        }

        public void LogSnapshot(
            float timestamp,
            string agentId,
            string agentType,
            TrainingRole role,
            Vector3 position,
            float yaw,
            string state,
            string subState,
            SmokeLevel smokeLevel,
            float cumulativeDistance)
        {
            if (disposed || snapshotWriter == null) return;

            snapshotWriter.WriteLine(string.Join(",", new[]
            {
                Number(timestamp),
                Csv(agentId),
                Csv(agentType),
                Csv(RoleCode(role)),
                Number(position.x),
                Number(position.y),
                Number(position.z),
                Number(yaw),
                Csv(state),
                Csv(subState),
                Csv(smokeLevel.ToString()),
                Number(cumulativeDistance)
            }));
        }

        public void WriteReports(
            TrainingSessionState state,
            OfficialTrainingResult result)
        {
            if (disposed || state == null || result == null) return;

            var utf8 = new UTF8Encoding(false);
            using (var writer = new StreamWriter(
                       Path.Combine(SessionDirectory, "session_summary.csv"), false, utf8))
            {
                writer.WriteLine(
                    "sessionId,scenario,mode,playerRole,endReason,duration,evacuated,remaining,incapacitated,learningScore,learningScoreConfirmed,safetyVerdict,timeVerdict,movementSpeed,vignetteStrength,turnMode,randomSeed");
                writer.WriteLine(string.Join(",", new[]
                {
                    Csv(state.SessionId),
                    Csv(state.ScenarioId),
                    Csv(state.Mode.ToString()),
                    Csv(ActionCatalog.RoleName(state.PlayerRole)),
                    Csv(state.EndReason.ToString()),
                    Number(state.ElapsedTime),
                    state.Evacuated.ToString(Invariant),
                    state.Remaining.ToString(Invariant),
                    state.Incapacitated.ToString(Invariant),
                    result.HasLearningScore ? Number(result.LearningScore) : string.Empty,
                    result.IsLearningScoreConfirmed ? "1" : "0",
                    Csv(result.SafetyVerdict.ToString()),
                    Csv(result.TimeVerdict.ToString()),
                    Number(state.MovementSpeed),
                    Csv(state.VignetteStrength.ToString()),
                    Csv(state.TurnMode.ToString()),
                    state.RandomSeed.ToString(Invariant)
                }));
            }

            using (var writer = new StreamWriter(
                       Path.Combine(SessionDirectory, "score_detail.csv"), false, utf8))
            {
                writer.WriteLine(
                    "rowType,dimension,code,label,state,aggregated,safetyCritical,applicableCount,measuredCount,achievedCount,observedAchievementRate,measurementCoverage,confirmed,evidence");
                for (int s = 0; s < result.Sections.Count; s++)
                {
                    OfficialScoreSection section = result.Sections[s];
                    writer.WriteLine(string.Join(",", new[]
                    {
                        "section",
                        Csv(section.Dimension.ToString()),
                        string.Empty,
                        Csv(section.DisplayName),
                        string.Empty,
                        string.Empty,
                        string.Empty,
                        section.ApplicableCount.ToString(Invariant),
                        section.MeasuredCount.ToString(Invariant),
                        section.AchievedCount.ToString(Invariant),
                        section.HasObservedRate
                            ? Number(section.ObservedAchievementRate)
                            : string.Empty,
                        section.IsApplicable
                            ? Number(section.MeasurementCoverage)
                            : string.Empty,
                        section.IsConfirmed ? "1" : "0",
                        string.Empty
                    }));

                    for (int i = 0; i < section.Criteria.Count; i++)
                    {
                        OfficialCriterionResult criterion = section.Criteria[i];
                        writer.WriteLine(string.Join(",", new[]
                        {
                            "criterion",
                            Csv(section.Dimension.ToString()),
                            Csv(criterion.Code),
                            Csv(criterion.Label),
                            Csv(criterion.State.ToString()),
                            criterion.Aggregated ? "1" : "0",
                            criterion.SafetyCritical ? "1" : "0",
                            string.Empty,
                            string.Empty,
                            string.Empty,
                            string.Empty,
                            string.Empty,
                            string.Empty,
                            Csv(criterion.Evidence)
                        }));
                    }
                }
            }

            using (var writer = new StreamWriter(
                       Path.Combine(SessionDirectory, "outcome.csv"), false, utf8))
            {
                // 行動評価とは別の結果記録。不明は空欄のままにし、0人として記録しない。
                writer.WriteLine(
                    "scenarioStart,alarm,call,discharge,evacuationStart,evacuationComplete,handover,guided,evacuated,remaining,unknown,injured,dead");
                OfficialTrainingTimeline timeline = result.Timeline;
                OfficialOutcomeRecord outcome = result.Outcome;
                writer.WriteLine(string.Join(",", new[]
                {
                    Optional(timeline?.ScenarioStart),
                    Optional(timeline?.Alarm),
                    Optional(timeline?.Call),
                    Optional(timeline?.Discharge),
                    Optional(timeline?.EvacuationStart),
                    Optional(timeline?.EvacuationComplete),
                    Optional(timeline?.Handover),
                    Optional(outcome?.Guided),
                    Optional(outcome?.Evacuated),
                    Optional(outcome?.Remaining),
                    Optional(outcome?.Unknown),
                    Optional(outcome?.Injured),
                    Optional(outcome?.Dead)
                }));
            }
        }

        static string Optional(float? value)
        {
            return value.HasValue ? Number(value.Value) : string.Empty;
        }

        static string Optional(int? value)
        {
            return value.HasValue ? value.Value.ToString(Invariant) : string.Empty;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            eventWriter?.Flush();
            snapshotWriter?.Flush();
            eventWriter?.Dispose();
            snapshotWriter?.Dispose();
            eventWriter = null;
            snapshotWriter = null;
            if (ReferenceEquals(I, this)) I = null;
        }

        static string RoleCode(TrainingRole role)
        {
            switch (role)
            {
                case TrainingRole.Reporter: return "A";
                case TrainingRole.Firefighter: return "B";
                case TrainingRole.EvacuationGuide: return "C";
                case TrainingRole.CommandCenter: return "CommandCenter";
                default: return "None";
            }
        }

        static void AppendProperty(StringBuilder builder, string name, object value, bool comma)
        {
            if (comma) builder.Append(',');
            builder.Append('"').Append(Escape(name)).Append("\":");
            AppendValue(builder, value);
        }

        static void AppendPayload(StringBuilder builder, IDictionary<string, object> payload)
        {
            builder.Append('{');
            if (payload != null)
            {
                bool comma = false;
                foreach (KeyValuePair<string, object> pair in payload)
                {
                    if (comma) builder.Append(',');
                    builder.Append('"').Append(Escape(pair.Key)).Append("\":");
                    AppendValue(builder, pair.Value);
                    comma = true;
                }
            }

            builder.Append('}');
        }

        static void AppendValue(StringBuilder builder, object value)
        {
            if (value == null)
            {
                builder.Append("null");
                return;
            }

            if (value is bool boolean)
            {
                builder.Append(boolean ? "true" : "false");
            }
            else if (value is float single)
            {
                builder.Append(Number(single));
            }
            else if (value is double doubleValue)
            {
                builder.Append(doubleValue.ToString("0.###", Invariant));
            }
            else if (value is int integer)
            {
                builder.Append(integer.ToString(Invariant));
            }
            else if (value is long longValue)
            {
                builder.Append(longValue.ToString(Invariant));
            }
            else
            {
                builder.Append('"').Append(Escape(value.ToString())).Append('"');
            }
        }

        static string Number(float value)
        {
            return value.ToString("0.###", Invariant);
        }

        static string Csv(string value)
        {
            value = value ?? string.Empty;
            if (value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0) return value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        static string Escape(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            return value
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\r", "\\r")
                .Replace("\n", "\\n")
                .Replace("\t", "\\t");
        }
    }
}
