using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

public enum ScenarioObjectKind
{
    Customer,
    Employee,
    Player,
    Fire,
    Extinguisher,
    Telephone
}

public enum ScenarioCustomerKnowledge
{
    None,
    All,
    Partial
}

public enum ScenarioFireSpreadMode
{
    Spread,
    None
}

[Serializable]
public struct ScenarioVector3
{
    public float x;
    public float y;
    public float z;

    public ScenarioVector3(Vector3 value)
    {
        x = value.x;
        y = value.y;
        z = value.z;
    }

    public Vector3 ToVector3()
    {
        return new Vector3(x, y, z);
    }
}

[Serializable]
public sealed class ScenarioObjectRecord
{
    public string id;
    public ScenarioObjectKind kind;
    public ScenarioVector3 position;
    public ScenarioVector3 eulerAngles;
    public TitleSceneController.TrainingRole role;
    public ScenarioCustomerKnowledge customerKnowledge = ScenarioCustomerKnowledge.All;
    public bool hasKnownGoalPosition;
    public ScenarioVector3 knownGoalPosition;
    public ScenarioFireSpreadMode fireSpreadMode = ScenarioFireSpreadMode.Spread;
    public float fireSpreadInterval = 5f;

    public ScenarioObjectRecord Clone()
    {
        return JsonUtility.FromJson<ScenarioObjectRecord>(JsonUtility.ToJson(this));
    }
}

[Serializable]
public sealed class ScenarioDefinition
{
    public int formatVersion = 1;
    public string scenarioName = "Scenario";
    public string savedAtUtc = string.Empty;
    public List<ScenarioObjectRecord> objects = new List<ScenarioObjectRecord>();

    public ScenarioDefinition Clone()
    {
        ScenarioDefinition clone = JsonUtility.FromJson<ScenarioDefinition>(JsonUtility.ToJson(this));
        if (clone.objects == null)
        {
            clone.objects = new List<ScenarioObjectRecord>();
        }
        return clone;
    }
}

/// <summary>
/// Title と Game のシーン遷移を越えて、現在選択中のシナリオを保持する。
/// </summary>
public static class ScenarioRuntimeState
{
    static ScenarioDefinition activeScenario;

    public static ScenarioDefinition ActiveScenario => activeScenario;
    public static string ActiveFilePath { get; private set; } = string.Empty;

    public static bool HasActiveScenario =>
        activeScenario != null && activeScenario.objects != null;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Reset()
    {
        activeScenario = null;
        ActiveFilePath = string.Empty;
    }

    public static void SetActive(ScenarioDefinition scenario, string path)
    {
        activeScenario = scenario != null ? scenario.Clone() : null;
        ActiveFilePath = path ?? string.Empty;
    }

    public static ScenarioDefinition GetActiveCopy()
    {
        return activeScenario != null ? activeScenario.Clone() : null;
    }

    public static string CreateNetworkPayload()
    {
        return activeScenario != null
            ? JsonUtility.ToJson(activeScenario, false)
            : string.Empty;
    }

    public static bool TryApplyNetworkPayload(string json, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrEmpty(json))
        {
            SetActive(null, string.Empty);
            return true;
        }
        if (json.Length > 4 * 1024 * 1024)
        {
            error = "受信したシナリオデータが大きすぎます。";
            return false;
        }

        try
        {
            ScenarioDefinition scenario = JsonUtility.FromJson<ScenarioDefinition>(json);
            if (scenario == null || scenario.formatVersion != 1)
            {
                error = "Hostから受信したシナリオ形式に対応していません。";
                return false;
            }
            if (scenario.objects == null)
            {
                scenario.objects = new List<ScenarioObjectRecord>();
            }
            if (scenario.objects.Count > 10000)
            {
                error = "受信したシナリオのオブジェクト数が上限を超えています。";
                return false;
            }

            foreach (ScenarioObjectRecord record in scenario.objects)
            {
                if (record == null)
                {
                    error = "受信したシナリオに空のオブジェクトがあります。";
                    return false;
                }
                if (string.IsNullOrWhiteSpace(record.id))
                {
                    record.id = Guid.NewGuid().ToString("N");
                }
                if (!Enum.IsDefined(typeof(ScenarioFireSpreadMode), record.fireSpreadMode))
                {
                    record.fireSpreadMode = ScenarioFireSpreadMode.Spread;
                }
                record.fireSpreadInterval = Mathf.Max(0.1f, record.fireSpreadInterval);
            }

            SetActive(scenario, string.Empty);
            return true;
        }
        catch (Exception exception)
        {
            error = "Hostから受信したシナリオを読み込めませんでした: " + exception.Message;
            return false;
        }
    }
}

/// <summary>
/// シナリオ JSON の保存・読込と、OS のファイル選択ダイアログを提供する。
/// </summary>
public static class ScenarioFileSystem
{
    const string JsonExtension = "json";
    const string FileFilter = "Scenario JSON\0*.json\0All Files\0*.*\0\0";

    public static bool TrySaveWithDialog(
        ScenarioDefinition scenario,
        out string selectedPath,
        out string error)
    {
        selectedPath = string.Empty;
        error = string.Empty;
        if (scenario == null)
        {
            error = "保存するシナリオがありません。";
            return false;
        }

        string directory = EnsureScenarioDirectory();
        string defaultName = SanitizeFileName(
            string.IsNullOrWhiteSpace(scenario.scenarioName) ? "Scenario" : scenario.scenarioName);

        string path = ShowSaveDialog(directory, defaultName + ".json");
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        return TrySaveToPath(scenario, path, out selectedPath, out error);
    }

    public static bool TrySaveToPath(
        ScenarioDefinition scenario,
        string path,
        out string savedPath,
        out string error)
    {
        savedPath = string.Empty;
        error = string.Empty;
        if (scenario == null)
        {
            error = "保存するシナリオがありません。";
            return false;
        }
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "保存先が指定されていません。";
            return false;
        }

        if (string.IsNullOrEmpty(Path.GetExtension(path)))
        {
            path += ".json";
        }

        try
        {
            string parent = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            scenario.formatVersion = 1;
            scenario.scenarioName = Path.GetFileNameWithoutExtension(path);
            scenario.savedAtUtc = DateTime.UtcNow.ToString("O");
            File.WriteAllText(path, JsonUtility.ToJson(scenario, true), new UTF8Encoding(false));
            savedPath = Path.GetFullPath(path);
            return true;
        }
        catch (Exception exception)
        {
            error = "シナリオを保存できませんでした: " + exception.Message;
            return false;
        }
    }

    public static bool TryLoadWithDialog(
        out ScenarioDefinition scenario,
        out string selectedPath,
        out string error)
    {
        scenario = null;
        selectedPath = string.Empty;
        error = string.Empty;

        string path = ShowOpenDialog(EnsureScenarioDirectory());
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        return TryLoadFromPath(path, out scenario, out selectedPath, out error);
    }

    public static bool TryLoadFromPath(
        string path,
        out ScenarioDefinition scenario,
        out string loadedPath,
        out string error)
    {
        scenario = null;
        loadedPath = string.Empty;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "読込元が指定されていません。";
            return false;
        }

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            ScenarioDefinition loaded = JsonUtility.FromJson<ScenarioDefinition>(json);
            if (loaded == null)
            {
                throw new InvalidDataException("JSON の内容がシナリオ形式ではありません。");
            }

            if (loaded.formatVersion != 1)
            {
                throw new InvalidDataException(
                    "未対応のシナリオ形式です (version " + loaded.formatVersion + ")。");
            }

            if (loaded.objects == null)
            {
                loaded.objects = new List<ScenarioObjectRecord>();
            }

            for (int index = 0; index < loaded.objects.Count; index++)
            {
                ScenarioObjectRecord record = loaded.objects[index];
                if (record == null)
                {
                    throw new InvalidDataException("objects[" + index + "] が空です。");
                }

                if (string.IsNullOrWhiteSpace(record.id))
                {
                    record.id = Guid.NewGuid().ToString("N");
                }

                if (!Enum.IsDefined(typeof(ScenarioFireSpreadMode), record.fireSpreadMode))
                {
                    record.fireSpreadMode = ScenarioFireSpreadMode.Spread;
                }
                record.fireSpreadInterval = Mathf.Max(0.1f, record.fireSpreadInterval);
            }

            if (string.IsNullOrWhiteSpace(loaded.scenarioName))
            {
                loaded.scenarioName = Path.GetFileNameWithoutExtension(path);
            }

            scenario = loaded;
            loadedPath = Path.GetFullPath(path);
            return true;
        }
        catch (Exception exception)
        {
            error = "シナリオを読み込めませんでした: " + exception.Message;
            return false;
        }
    }

    static string EnsureScenarioDirectory()
    {
        string directory = Path.Combine(Application.persistentDataPath, "Scenarios");
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception exception)
        {
            Debug.LogWarning("シナリオ保存フォルダーを作成できませんでした: " + exception.Message);
        }
        return directory;
    }

    static string SanitizeFileName(string value)
    {
        foreach (char invalid in Path.GetInvalidFileNameChars())
        {
            value = value.Replace(invalid, '_');
        }
        return string.IsNullOrWhiteSpace(value) ? "Scenario" : value.Trim();
    }

    static string ShowSaveDialog(string directory, string defaultName)
    {
#if UNITY_EDITOR
        return EditorUtility.SaveFilePanel(
            "シナリオを保存",
            directory,
            Path.GetFileNameWithoutExtension(defaultName),
            JsonExtension);
#elif UNITY_STANDALONE_WIN
        return ShowWindowsDialog(true, directory, defaultName);
#else
        Debug.LogWarning("このプラットフォームではOSファイルダイアログを利用できません。");
        return string.Empty;
#endif
    }

    static string ShowOpenDialog(string directory)
    {
#if UNITY_EDITOR
        return EditorUtility.OpenFilePanel("シナリオを読み込む", directory, JsonExtension);
#elif UNITY_STANDALONE_WIN
        return ShowWindowsDialog(false, directory, string.Empty);
#else
        Debug.LogWarning("このプラットフォームではOSファイルダイアログを利用できません。");
        return string.Empty;
#endif
    }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
    const int OfnExplorer = 0x00080000;
    const int OfnPathMustExist = 0x00000800;
    const int OfnFileMustExist = 0x00001000;
    const int OfnOverwritePrompt = 0x00000002;
    const int OfnNoChangeDir = 0x00000008;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    sealed class OpenFileName
    {
        public int structSize;
        public IntPtr owner;
        public IntPtr instance;
        public string filter;
        public string customFilter;
        public int maxCustomFilter;
        public int filterIndex;
        public StringBuilder file;
        public int maxFile;
        public StringBuilder fileTitle;
        public int maxFileTitle;
        public string initialDirectory;
        public string title;
        public int flags;
        public short fileOffset;
        public short fileExtension;
        public string defaultExtension;
        public IntPtr customData;
        public IntPtr hook;
        public string templateName;
        public IntPtr reserved;
        public int reservedValue;
        public int flagsEx;
    }

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetOpenFileName([In, Out] OpenFileName openFileName);

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetSaveFileName([In, Out] OpenFileName openFileName);

    [DllImport("comdlg32.dll")]
    static extern int CommDlgExtendedError();

    [DllImport("user32.dll")]
    static extern IntPtr GetActiveWindow();

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr window);

    /// <summary>
    /// コモンダイアログはシェル拡張を読み込むため、Unity のメインスレッドのスタックでは足りず
    /// StackOverflowException になる。8MB 確保した専用スレッドを使う。
    /// </summary>
    const int DialogThreadStackSize = 8 * 1024 * 1024;

    static readonly object DialogGate = new object();

    /// <summary>
    /// OS のファイル選択ウィンドウを、STA かつ十分なスタックを持つ専用スレッドから開く。
    /// メインスレッドから直接 comdlg32 を呼ぶとビルド版で落ちるため。
    /// </summary>
    static string ShowWindowsDialog(bool save, string directory, string defaultName)
    {
        // 連打などでダイアログが多重に開かないようにする。
        if (!Monitor.TryEnter(DialogGate))
        {
            return string.Empty;
        }

        try
        {
            // ダイアログを閉じた後にゲームウィンドウへフォーカスを戻すため、先に控えておく。
            IntPtr gameWindow = GetActiveWindow();

            string result = string.Empty;
            Exception failure = null;

            Thread worker = new Thread(
                () =>
                {
                    try
                    {
                        result = InvokeCommonDialog(save, directory, defaultName);
                    }
                    catch (Exception exception)
                    {
                        failure = exception;
                    }
                },
                DialogThreadStackSize);
            worker.IsBackground = true;

            try
            {
                // エクスプローラー形式のダイアログは STA でなければ動作しない。
                worker.SetApartmentState(ApartmentState.STA);
            }
            catch (Exception exception)
            {
                Debug.LogWarning("ファイル選択ウィンドウをSTAで開始できませんでした: " + exception.Message);
            }

            worker.Start();
            worker.Join();

            if (gameWindow != IntPtr.Zero)
            {
                SetForegroundWindow(gameWindow);
            }

            if (failure != null)
            {
                Debug.LogError("ファイル選択ウィンドウを開けませんでした: " + failure);
                return string.Empty;
            }

            return result;
        }
        finally
        {
            Monitor.Exit(DialogGate);
        }
    }

    static string InvokeCommonDialog(bool save, string directory, string defaultName)
    {
        OpenFileName dialog = new OpenFileName
        {
            file = new StringBuilder(defaultName ?? string.Empty, 4096),
            maxFile = 4096,
            filter = FileFilter,
            filterIndex = 1,
            initialDirectory = directory,
            title = save ? "シナリオを保存" : "シナリオを読み込む",
            defaultExtension = JsonExtension,
            flags = OfnExplorer | OfnPathMustExist | OfnNoChangeDir |
                    (save ? OfnOverwritePrompt : OfnFileMustExist)
        };
        // owner はメインスレッドのウィンドウなので渡さない。
        // メインスレッドは Join で停止しており、モーダル化のメッセージ送信で固まるため。
        dialog.structSize = Marshal.SizeOf(dialog);
        bool accepted = save ? GetSaveFileName(dialog) : GetOpenFileName(dialog);
        if (accepted)
        {
            return dialog.file.ToString();
        }

        // 0 はユーザーによるキャンセル。それ以外は失敗。
        int dialogError = CommDlgExtendedError();
        if (dialogError != 0)
        {
            Debug.LogError("ファイル選択ウィンドウでエラーが発生しました (コード " + dialogError + ")。");
        }
        return string.Empty;
    }
#endif
}
