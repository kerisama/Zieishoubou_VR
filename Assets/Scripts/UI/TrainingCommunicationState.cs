using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Holds the information shared between the three training roles.
/// Reporter information and the later extinguishing result are stored as
/// snapshots so recipients only see updates after an explicit R-key report.
/// </summary>
public sealed class TrainingCommunicationState : MonoBehaviour
{
    const string GameSceneName = "Game";
    const float ExitDangerClearance = 3f;

    static TrainingCommunicationState instance;

    public static bool IsReporterSituationShared =>
        instance != null && instance.reporterSituationShared;
    public static bool IsFireOutcomeReported =>
        instance != null && instance.fireOutcomeReported;
    public static bool WasExtinguishingSuccessful =>
        instance != null && instance.extinguishingSuccessful;
    public static string ReporterFireLocation =>
        instance != null ? instance.reporterFireLocation : string.Empty;
    public static string ReporterUnavailableExits =>
        instance != null ? instance.reporterUnavailableExits : string.Empty;
    public static string OutcomeFireLocation =>
        instance != null ? instance.outcomeFireLocation : string.Empty;
    public static string OutcomeUnavailableExits =>
        instance != null ? instance.outcomeUnavailableExits : string.Empty;

    bool reporterSituationShared;
    bool fireOutcomeReported;
    bool extinguishingSuccessful;
    string reporterFireLocation = string.Empty;
    string reporterUnavailableExits = string.Empty;
    string outcomeFireLocation = string.Empty;
    string outcomeUnavailableExits = string.Empty;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        instance = null;
    }

    public static TrainingCommunicationState EnsureForScene(Scene scene)
    {
        if (!scene.IsValid() || !scene.isLoaded || scene.name != GameSceneName)
        {
            return null;
        }
        if (instance != null && instance.gameObject.scene == scene)
        {
            return instance;
        }

        foreach (GameObject root in scene.GetRootGameObjects())
        {
            TrainingCommunicationState existing =
                root.GetComponentInChildren<TrainingCommunicationState>(true);
            if (existing != null)
            {
                instance = existing;
                return existing;
            }
        }

        GameObject host = new GameObject(nameof(TrainingCommunicationState));
        SceneManager.MoveGameObjectToScene(host, scene);
        return host.AddComponent<TrainingCommunicationState>();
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

    void OnEnable()
    {
        EmployeeAgentMove.FireAlertBroadcast += HandleNpcReporterSituation;
        EmployeeAgentMove.FireOutcomeBroadcast += HandleNpcFireOutcome;
    }

    void OnDisable()
    {
        EmployeeAgentMove.FireAlertBroadcast -= HandleNpcReporterSituation;
        EmployeeAgentMove.FireOutcomeBroadcast -= HandleNpcFireOutcome;
    }

    void OnDestroy()
    {
        if (instance == this)
        {
            instance = null;
        }
    }

    void HandleNpcReporterSituation(EmployeeAgentMove caller)
    {
        if (GameMultiplayerController.IsActive || reporterSituationShared ||
            TitleSceneController.SelectedRole == TitleSceneController.TrainingRole.Report)
        {
            return;
        }
        CaptureSituation(gameObject.scene, out string fireLocation, out string unavailableExits);
        ApplyReporterSituation(fireLocation, unavailableExits);
    }

    void HandleNpcFireOutcome(EmployeeAgentMove caller, bool succeeded)
    {
        if (GameMultiplayerController.IsActive || fireOutcomeReported ||
            TitleSceneController.SelectedRole == TitleSceneController.TrainingRole.Fireman)
        {
            return;
        }
        CaptureSituation(gameObject.scene, out string fireLocation, out string unavailableExits);
        ApplyFireOutcome(succeeded, fireLocation, unavailableExits);
    }

    public static bool TryShareReporterSituation()
    {
        Scene scene = SceneManager.GetActiveScene();
        TrainingCommunicationState state = EnsureForScene(scene);
        if (state == null || state.reporterSituationShared)
        {
            return state != null && state.reporterSituationShared;
        }
        if (OfficialTrainingSessionTracker.Instance != null &&
            !OfficialTrainingSessionTracker.Instance.IsFireDiscovered)
        {
            return false;
        }

        if (GameMultiplayerController.IsActive)
        {
            if (!GameMultiplayerController.TryNotifyReporterSituationShared())
            {
                return false;
            }
        }
        else
        {
            CaptureSituation(scene, out string fireLocation, out string unavailableExits);
            ApplyReporterSituation(fireLocation, unavailableExits);
        }

        OfficialTrainingSessionTracker.TryRecordReporterSituationShared();
        Debug.Log("通報係が他の従業員へ火災位置と使えない出口を伝えました。");
        return true;
    }

    public static bool TryReportFireOutcome()
    {
        Scene scene = SceneManager.GetActiveScene();
        TrainingCommunicationState state = EnsureForScene(scene);
        if (state == null || state.fireOutcomeReported ||
            !TryGetCurrentFireOutcome(scene, out bool succeeded))
        {
            return state != null && state.fireOutcomeReported;
        }

        if (GameMultiplayerController.IsActive)
        {
            if (!GameMultiplayerController.TryNotifyFireOutcomeReported())
            {
                return false;
            }
        }
        else
        {
            CaptureSituation(scene, out string fireLocation, out string unavailableExits);
            ApplyFireOutcome(succeeded, fireLocation, unavailableExits);
        }

        OfficialTrainingSessionTracker.TryRecordExtinguishingResultReported();
        Debug.Log(succeeded
            ? "消火係が他の従業員へ火災状況と消火完了を伝えました。"
            : "消火係が他の従業員へ火災状況と消火失敗を伝えました。");
        return true;
    }

    public static void ApplyReporterSituation(string fireLocation, string unavailableExits)
    {
        TrainingCommunicationState state = EnsureForScene(SceneManager.GetActiveScene());
        if (state == null)
        {
            return;
        }
        state.reporterSituationShared = true;
        state.reporterFireLocation = NormalizeSnapshot(fireLocation, "不明");
        state.reporterUnavailableExits = NormalizeSnapshot(unavailableExits, "なし");
        if (TitleSceneController.SelectedRole != TitleSceneController.TrainingRole.Report)
        {
            OfficialTrainingSessionTracker.TryRecordReporterSituationReceived();
        }
    }

    public static void ApplyFireOutcome(
        bool succeeded,
        string fireLocation,
        string unavailableExits)
    {
        TrainingCommunicationState state = EnsureForScene(SceneManager.GetActiveScene());
        if (state == null)
        {
            return;
        }
        state.fireOutcomeReported = true;
        state.extinguishingSuccessful = succeeded;
        state.outcomeFireLocation = NormalizeSnapshot(fireLocation, "不明");
        state.outcomeUnavailableExits = succeeded
            ? "なし"
            : NormalizeSnapshot(unavailableExits, "なし");
        if (TitleSceneController.SelectedRole != TitleSceneController.TrainingRole.Fireman)
        {
            OfficialTrainingSessionTracker.TryRecordFireOutcomeReceived();
        }
    }

    public static bool TryGetCurrentFireOutcome(Scene scene, out bool succeeded)
    {
        succeeded = false;
        bool observedFire = false;
        bool activeFire = false;
        FireExtinguishable[] fires = Object.FindObjectsByType<FireExtinguishable>(
            FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        for (int i = 0; i < fires.Length; i++)
        {
            FireExtinguishable fire = fires[i];
            if (fire == null || fire.gameObject.scene != scene)
            {
                continue;
            }
            observedFire = true;
            if (fire.IsUnextinguishable)
            {
                return true;
            }
            if (!fire.IsExtinguished && fire.gameObject.activeInHierarchy)
            {
                activeFire = true;
            }
        }

        if (observedFire && !activeFire)
        {
            succeeded = true;
            return true;
        }
        return false;
    }

    public static void CaptureSituation(
        Scene scene,
        out string fireLocation,
        out string unavailableExits)
    {
        var allFires = new List<FireExtinguishable>();
        var relevantFires = new List<FireExtinguishable>();
        FireExtinguishable[] fires = Object.FindObjectsByType<FireExtinguishable>(
            FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        for (int i = 0; i < fires.Length; i++)
        {
            FireExtinguishable fire = fires[i];
            if (fire == null || fire.gameObject.scene != scene)
            {
                continue;
            }
            allFires.Add(fire);
            if (!fire.IsExtinguished && fire.gameObject.activeInHierarchy)
            {
                relevantFires.Add(fire);
            }
        }
        if (relevantFires.Count == 0)
        {
            relevantFires.AddRange(allFires);
        }
        relevantFires.Sort((left, right) =>
            ComparePosition(left.transform.position, right.transform.position));

        var locationBuilder = new StringBuilder();
        for (int i = 0; i < relevantFires.Count; i++)
        {
            if (i > 0)
            {
                locationBuilder.Append(" / ");
            }
            Vector3 position = relevantFires[i].transform.position;
            locationBuilder.Append("火元").Append(i + 1)
                .Append("（X:").Append(position.x.ToString("0.0"))
                .Append("、Z:").Append(position.z.ToString("0.0")).Append("）");
        }
        fireLocation = locationBuilder.Length > 0 ? locationBuilder.ToString() : "不明";

        var exits = new List<Transform>();
        try
        {
            TrainingExitUtility.CollectExitTriggers(scene, exits);
        }
        catch (UnityException)
        {
            exits.Clear();
        }
        exits.Sort((left, right) => ComparePosition(left.position, right.position));

        var unavailable = new StringBuilder();
        for (int exitIndex = 0; exitIndex < exits.Count; exitIndex++)
        {
            Transform exit = exits[exitIndex];
            bool blocked = false;
            for (int fireIndex = 0; fireIndex < relevantFires.Count; fireIndex++)
            {
                FireExtinguishable fire = relevantFires[fireIndex];
                if (fire == null || fire.IsExtinguished)
                {
                    continue;
                }
                FireSpreadController spread = fire.GetComponent<FireSpreadController>();
                float dangerRadius = spread != null
                    ? spread.CurrentRadius + Mathf.Max(0f, spread.blockedMargin)
                    : 0.5f;
                Vector3 offset = exit.position - fire.transform.position;
                offset.y = 0f;
                if (offset.sqrMagnitude <=
                    Mathf.Pow(dangerRadius + ExitDangerClearance, 2f))
                {
                    blocked = true;
                    break;
                }
            }
            if (!blocked)
            {
                continue;
            }
            if (unavailable.Length > 0)
            {
                unavailable.Append(" / ");
            }
            Vector3 position = exit.position;
            unavailable.Append("出口").Append(exitIndex + 1)
                .Append("（X:").Append(position.x.ToString("0.0"))
                .Append("、Z:").Append(position.z.ToString("0.0")).Append("）");
        }
        unavailableExits = unavailable.Length > 0 ? unavailable.ToString() : "なし";
    }

    static int ComparePosition(Vector3 left, Vector3 right)
    {
        int x = left.x.CompareTo(right.x);
        return x != 0 ? x : left.z.CompareTo(right.z);
    }

    static string NormalizeSnapshot(string value, string fallback)
    {
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }
}
