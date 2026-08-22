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

        public void WriteReports(TrainingSessionState state, ScoreResult score)
        {
            if (disposed || state == null || score == null) return;

            var utf8 = new UTF8Encoding(false);
            using (var writer = new StreamWriter(
                       Path.Combine(SessionDirectory, "session_summary.csv"), false, utf8))
            {
                writer.WriteLine(
                    "sessionId,scenario,mode,playerRole,endReason,duration,evacuated,remaining,incapacitated,overallScore,movementSpeed,vignetteStrength,turnMode,randomSeed");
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
                    Number(score.Overall),
                    Number(state.MovementSpeed),
                    Csv(state.VignetteStrength.ToString()),
                    Csv(state.TurnMode.ToString()),
                    state.RandomSeed.ToString(Invariant)
                }));
            }

            using (var writer = new StreamWriter(
                       Path.Combine(SessionDirectory, "score_detail.csv"), false, utf8))
            {
                writer.WriteLine("rowType,id,label,raw,max,normalized,completed,timestamp,actorType");
                WriteCategory(writer, "Accuracy", "行動正確性", score.AccuracyRaw, score.AccuracyMax, score.Accuracy);
                WriteCategory(writer, "Coordination", "情報連携", score.CoordinationRaw, score.CoordinationMax, score.Coordination);
                WriteCategory(writer, "Safety", "安全性", score.SafetyRaw, score.SafetyMax, score.Safety);
                WriteCategory(writer, "Time", "対応時間", score.ResponseTime, 100f, score.ResponseTime);
                for (int i = 0; i < score.Checklist.Count; i++)
                {
                    ChecklistResult item = score.Checklist[i];
                    writer.WriteLine(string.Join(",", new[]
                    {
                        "action",
                        Csv(item.Definition.Id.ToString()),
                        Csv(item.Definition.Step + " " + item.Definition.Label),
                        string.Empty,
                        string.Empty,
                        string.Empty,
                        item.Completed ? "1" : "0",
                        item.Completed ? Number(item.Timestamp) : string.Empty,
                        Csv(item.ActorType)
                    }));
                }
            }

            using (var writer = new StreamWriter(
                       Path.Combine(SessionDirectory, "coordination.csv"), false, utf8))
            {
                writer.WriteLine(
                    "inspectionReportDelay,broadcastDelay,abortReportDelay,shareScore,missingActions,missingScore,duplicateActions,duplicateScore,waitTime,waitScore,coordinationScore");
                writer.WriteLine(string.Join(",", new[]
                {
                    Number(score.ShareDelayInspection),
                    Number(score.ShareDelayBroadcast),
                    Number(score.ShareDelayAbort),
                    Number(score.ShareScore * 100f),
                    score.MissingActions.ToString(Invariant),
                    Number(score.MissingScore * 100f),
                    score.DuplicateActions.ToString(Invariant),
                    Number(score.DuplicateScore * 100f),
                    Number(state.WaitTime),
                    Number(score.WaitScore * 100f),
                    Number(score.CoordinationScore)
                }));
            }
        }

        static void WriteCategory(
            StreamWriter writer,
            string id,
            string label,
            float raw,
            float maximum,
            float normalized)
        {
            writer.WriteLine(string.Join(",", new[]
            {
                "category",
                id,
                Csv(label),
                Number(raw),
                Number(maximum),
                Number(normalized),
                string.Empty,
                string.Empty,
                string.Empty
            }));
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
