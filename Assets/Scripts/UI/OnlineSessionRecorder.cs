using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

/// <summary>PC権威サーバーでオンライン訓練の操作要求・確定イベント・結果を保存する。</summary>
[DisallowMultipleComponent]
public sealed class OnlineSessionRecorder : MonoBehaviour
{
    [Serializable]
    sealed class SessionFile
    {
        public string sessionId;
        public string startedUtc;
        public string applicationVersion;
        public string protocolVersion = "3";
        public string participants;
    }

    [Serializable]
    sealed class EventFile
    {
        public string eventId;
        public long eventSeq;
        public string commandId;
        public string participantId;
        public string action;
        public string targetId;
        public string payload;
        public string outcome;
        public string reasonCode;
        public string serverUtc;
        public float trainingElapsed;
    }

    [Serializable]
    sealed class ResultFile
    {
        public string sessionId;
        public string finishedUtc;
        public string finishReason;
        public float trainingElapsed;
        public bool aborted;
    }

    static OnlineSessionRecorder instance;
    GameMultiplayerController controller;
    string sessionId;
    string directoryPath;
    StreamWriter eventWriter;
    long eventSequence;

    public static OnlineSessionRecorder Ensure(GameMultiplayerController owner)
    {
        if (instance == null)
        {
            instance = owner.GetComponent<OnlineSessionRecorder>();
            if (instance == null) instance = owner.gameObject.AddComponent<OnlineSessionRecorder>();
        }
        instance.controller = owner;
        instance.BeginIfNeeded();
        return instance;
    }

    public static void RecordRequest(string participantId, string commandId, string action, string payload)
    {
        instance?.Append(participantId, commandId, action, string.Empty, payload, "received", string.Empty);
    }

    public static void RecordAccepted(string participantId, string commandId, string action, string targetId, string payload = "")
    {
        instance?.Append(participantId, commandId, action, targetId, payload, "accepted", "None");
    }

    public static void RecordSystem(string action, string reason)
    {
        instance?.Append("PC", string.Empty, action, string.Empty, string.Empty, "confirmed", reason);
    }

    public static void Finish(string reason, bool aborted)
    {
        if (instance == null) return;
        instance.WriteResult(reason, aborted);
    }

    void BeginIfNeeded()
    {
        if (eventWriter != null) return;
        sessionId = Guid.NewGuid().ToString("N");
        string root = Path.Combine(Application.persistentDataPath, "TrainingSessions");
        directoryPath = Path.Combine(
            root,
            DateTime.UtcNow.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture) + "_" + sessionId);
        Directory.CreateDirectory(directoryPath);
        eventWriter = new StreamWriter(
            new FileStream(Path.Combine(directoryPath, "events.jsonl"), FileMode.Append, FileAccess.Write, FileShare.Read),
            new UTF8Encoding(false)) { AutoFlush = true };

        LanMultiplayerSession session = LanMultiplayerSession.Instance;
        var participantText = new StringBuilder();
        var members = session.GetMembers();
        for (int i = 0; i < members.Count; i++)
        {
            if (i > 0) participantText.Append(';');
            participantText.Append(members[i].Id).Append(':')
                .Append(members[i].DisplayName).Append(':')
                .Append(session.GetRole(members[i].Id));
        }
        AtomicWrite(
            Path.Combine(directoryPath, "session.json"),
            JsonUtility.ToJson(new SessionFile
            {
                sessionId = sessionId,
                startedUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                applicationVersion = Application.version,
                participants = participantText.ToString()
            }, true));
    }

    void Append(
        string participantId,
        string commandId,
        string action,
        string targetId,
        string payload,
        string outcome,
        string reason)
    {
        try
        {
            BeginIfNeeded();
            eventWriter.WriteLine(JsonUtility.ToJson(new EventFile
            {
                eventId = Guid.NewGuid().ToString("N"),
                eventSeq = ++eventSequence,
                commandId = commandId,
                participantId = participantId,
                action = action,
                targetId = targetId,
                payload = payload,
                outcome = outcome,
                reasonCode = reason,
                serverUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                trainingElapsed = controller != null ? controller.SynchronizedElapsedTime : 0f
            }));
        }
        catch (Exception exception)
        {
            Debug.LogError("OnlineSessionRecorder: イベント保存に失敗しました: " + exception.Message, this);
            controller?.AdminPause("ログ保存失敗");
        }
    }

    void WriteResult(string reason, bool aborted)
    {
        try
        {
            BeginIfNeeded();
            var result = new ResultFile
            {
                sessionId = sessionId,
                finishedUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                finishReason = reason,
                trainingElapsed = controller != null ? controller.SynchronizedElapsedTime : 0f,
                aborted = aborted
            };
            AtomicWrite(Path.Combine(directoryPath, "result.json"), JsonUtility.ToJson(result, true));
            string csv = "sessionId,finishReason,trainingElapsed,aborted\r\n" +
                         Csv(sessionId) + "," + Csv(reason) + "," +
                         result.trainingElapsed.ToString("0.000", CultureInfo.InvariantCulture) + "," +
                         (aborted ? "1" : "0") + "\r\n";
            AtomicWrite(Path.Combine(directoryPath, "summary.csv"), csv);
        }
        catch (Exception exception)
        {
            Debug.LogError("OnlineSessionRecorder: 結果保存に失敗しました: " + exception.Message, this);
        }
    }

    static string Csv(string value) { return "\"" + (value ?? string.Empty).Replace("\"", "\"\"") + "\""; }

    static void AtomicWrite(string path, string contents)
    {
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, contents, new UTF8Encoding(false));
        if (File.Exists(path)) File.Replace(temporary, path, null);
        else File.Move(temporary, path);
    }

    void OnDestroy()
    {
        eventWriter?.Dispose();
        eventWriter = null;
        if (instance == this) instance = null;
    }
}
