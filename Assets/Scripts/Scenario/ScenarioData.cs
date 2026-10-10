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

/// <summary>
/// 客の待機設定。StayInPlace の客は、従業員かプレイヤーの指示を受けるまでその場を動かない。
/// </summary>
public enum ScenarioCustomerWaitMode
{
    None,
    StayInPlace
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
    // 旧シナリオのJSONにはこの項目が無いため、読み込み時は None（自律行動）になる。
    public ScenarioCustomerWaitMode customerWaitMode = ScenarioCustomerWaitMode.None;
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
        return PickNextScenarioFile(directory);
#endif
    }

#if !UNITY_EDITOR && !UNITY_STANDALONE_WIN
    static int nextScenarioFileIndex;

    /// <summary>
    /// OS のファイルダイアログがない環境（Meta Quest など）では、保存フォルダー内の
    /// シナリオを、読込を実行するたびに名前順で 1 つずつ切り替えて選ぶ。
    /// </summary>
    static string PickNextScenarioFile(string directory)
    {
        string[] files;
        try
        {
            files = Directory.GetFiles(directory, "*." + JsonExtension);
        }
        catch (Exception exception)
        {
            Debug.LogWarning("シナリオ保存フォルダーを読めませんでした: " + exception.Message);
            return string.Empty;
        }

        if (files.Length == 0)
        {
            Debug.LogWarning("シナリオがありません。次のフォルダーに JSON を配置してください: " + directory);
            return string.Empty;
        }

        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        string selected = files[nextScenarioFileIndex % files.Length];
        nextScenarioFileIndex = (nextScenarioFileIndex + 1) % files.Length;
        return selected;
    }
#endif

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
    const int OfnExplorer = 0x00080000;
    const int OfnPathMustExist = 0x00000800;
    const int OfnFileMustExist = 0x00001000;
    const int OfnOverwritePrompt = 0x00000002;
    const int OfnNoChangeDir = 0x00000008;

    const int MaxPathChars = 4096;

    [DllImport("comdlg32.dll", EntryPoint = "GetOpenFileNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetOpenFileNameW(IntPtr openFileName);

    [DllImport("comdlg32.dll", EntryPoint = "GetSaveFileNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetSaveFileNameW(IntPtr openFileName);

    [DllImport("comdlg32.dll")]
    static extern int CommDlgExtendedError();

    [DllImport("user32.dll")]
    static extern IntPtr GetActiveWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetForegroundWindow(IntPtr window);

    /// <summary>
    /// エクスプローラー形式のダイアログはシェル拡張を読み込むため、STA かつ
    /// 十分なスタックを持つ専用スレッドから呼ぶ。
    /// </summary>
    const int DialogThreadStackSize = 8 * 1024 * 1024;

    static readonly object DialogGate = new object();

    /// <summary>
    /// OS のファイル選択ウィンドウを専用スレッドから開く。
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

    /// <summary>
    /// OPENFILENAMEW をアンマネージドメモリ上へ自前で組み立てて呼び出す。
    /// StringBuilder を含むクラスをそのまま渡すと、Mono がレイアウトを計算できず
    /// StackOverflowException になるため、ランタイムのマーシャラーを一切通さない。
    /// </summary>
    static string InvokeCommonDialog(bool save, string directory, string defaultName)
    {
        int pointerSize = IntPtr.Size;
        int cursor = 0;
        int structSizeOffset = ReserveField(ref cursor, 4, 4);
        ReserveField(ref cursor, pointerSize, pointerSize);              // hwndOwner
        ReserveField(ref cursor, pointerSize, pointerSize);              // hInstance
        int filterOffset = ReserveField(ref cursor, pointerSize, pointerSize);
        ReserveField(ref cursor, pointerSize, pointerSize);              // lpstrCustomFilter
        ReserveField(ref cursor, 4, 4);                                  // nMaxCustFilter
        int filterIndexOffset = ReserveField(ref cursor, 4, 4);
        int fileOffset = ReserveField(ref cursor, pointerSize, pointerSize);
        int maxFileOffset = ReserveField(ref cursor, 4, 4);
        ReserveField(ref cursor, pointerSize, pointerSize);              // lpstrFileTitle
        ReserveField(ref cursor, 4, 4);                                  // nMaxFileTitle
        int initialDirectoryOffset = ReserveField(ref cursor, pointerSize, pointerSize);
        int titleOffset = ReserveField(ref cursor, pointerSize, pointerSize);
        int flagsOffset = ReserveField(ref cursor, 4, 4);
        ReserveField(ref cursor, 2, 2);                                  // nFileOffset
        ReserveField(ref cursor, 2, 2);                                  // nFileExtension
        int defaultExtensionOffset = ReserveField(ref cursor, pointerSize, pointerSize);
        ReserveField(ref cursor, pointerSize, pointerSize);              // lCustData
        ReserveField(ref cursor, pointerSize, pointerSize);              // lpfnHook
        ReserveField(ref cursor, pointerSize, pointerSize);              // lpTemplateName
        ReserveField(ref cursor, pointerSize, pointerSize);              // pvReserved
        ReserveField(ref cursor, 4, 4);                                  // dwReserved
        ReserveField(ref cursor, 4, 4);                                  // FlagsEx
        int structSize = AlignOffset(cursor, pointerSize);

        int flags = OfnExplorer | OfnPathMustExist | OfnNoChangeDir |
                    (save ? OfnOverwritePrompt : OfnFileMustExist);

        IntPtr dialog = IntPtr.Zero;
        IntPtr fileBuffer = IntPtr.Zero;
        IntPtr filterBuffer = IntPtr.Zero;
        IntPtr directoryBuffer = IntPtr.Zero;
        IntPtr titleBuffer = IntPtr.Zero;
        IntPtr extensionBuffer = IntPtr.Zero;

        try
        {
            dialog = Marshal.AllocHGlobal(structSize);
            for (int index = 0; index < structSize; index++)
            {
                Marshal.WriteByte(dialog, index, 0);
            }

            fileBuffer = Marshal.AllocHGlobal(MaxPathChars * 2);
            WriteUnicodeBuffer(fileBuffer, defaultName ?? string.Empty, MaxPathChars);

            // フィルターは区切りに null を含む文字列なので、1文字ずつそのまま書き込む。
            filterBuffer = AllocateUnicode(FileFilter);
            directoryBuffer = AllocateUnicode(directory ?? string.Empty);
            titleBuffer = AllocateUnicode(save ? "シナリオを保存" : "シナリオを読み込む");
            extensionBuffer = AllocateUnicode(JsonExtension);

            Marshal.WriteInt32(dialog, structSizeOffset, structSize);
            Marshal.WriteIntPtr(dialog, filterOffset, filterBuffer);
            Marshal.WriteInt32(dialog, filterIndexOffset, 1);
            Marshal.WriteIntPtr(dialog, fileOffset, fileBuffer);
            Marshal.WriteInt32(dialog, maxFileOffset, MaxPathChars);
            Marshal.WriteIntPtr(dialog, initialDirectoryOffset, directoryBuffer);
            Marshal.WriteIntPtr(dialog, titleOffset, titleBuffer);
            Marshal.WriteInt32(dialog, flagsOffset, flags);
            Marshal.WriteIntPtr(dialog, defaultExtensionOffset, extensionBuffer);

            // hwndOwner は渡さない。メインスレッドは Join で停止しているため、
            // そのウィンドウをオーナーにするとモーダル化のメッセージ送信で固まる。
            bool accepted = save ? GetSaveFileNameW(dialog) : GetOpenFileNameW(dialog);
            if (accepted)
            {
                return Marshal.PtrToStringUni(fileBuffer) ?? string.Empty;
            }

            // 0 はユーザーによるキャンセル。それ以外は失敗。
            int dialogError = CommDlgExtendedError();
            if (dialogError != 0)
            {
                Debug.LogError("ファイル選択ウィンドウでエラーが発生しました (コード " + dialogError + ")。");
            }
            return string.Empty;
        }
        finally
        {
            FreeIfAllocated(dialog);
            FreeIfAllocated(fileBuffer);
            FreeIfAllocated(filterBuffer);
            FreeIfAllocated(directoryBuffer);
            FreeIfAllocated(titleBuffer);
            FreeIfAllocated(extensionBuffer);
        }
    }

    static int AlignOffset(int offset, int alignment)
    {
        int remainder = offset % alignment;
        return remainder == 0 ? offset : offset + (alignment - remainder);
    }

    static int ReserveField(ref int cursor, int size, int alignment)
    {
        cursor = AlignOffset(cursor, alignment);
        int fieldOffset = cursor;
        cursor += size;
        return fieldOffset;
    }

    static IntPtr AllocateUnicode(string value)
    {
        IntPtr buffer = Marshal.AllocHGlobal((value.Length + 1) * 2);
        WriteUnicodeBuffer(buffer, value, value.Length + 1);
        return buffer;
    }

    static void WriteUnicodeBuffer(IntPtr buffer, string value, int capacityChars)
    {
        int length = Mathf.Min(value.Length, capacityChars - 1);
        for (int index = 0; index < length; index++)
        {
            // サロゲートなど 0x7FFF を超える符号単位もビット列のまま書き込む。
            Marshal.WriteInt16(buffer, index * 2, unchecked((short)value[index]));
        }
        for (int index = length; index < capacityChars; index++)
        {
            Marshal.WriteInt16(buffer, index * 2, 0);
        }
    }

    static void FreeIfAllocated(IntPtr buffer)
    {
        if (buffer != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
#endif
}
