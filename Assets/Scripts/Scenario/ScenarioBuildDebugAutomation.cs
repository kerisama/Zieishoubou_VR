using System;
using System.Collections;
using System.IO;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// Development build smoke test. It is inert unless the player is launched with
/// -scenario-build-debug.
/// </summary>
public sealed class ScenarioBuildDebugAutomation : MonoBehaviour
{
    const string DebugArgument = "-scenario-build-debug";
    const string LogPrefix = "[SCENARIO_BUILD_DEBUG]";
    const float HardTimeoutSeconds = 150f;

    static bool created;
    bool failed;
    bool quitting;
    float deadline;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void CreateForDebugArgument()
    {
        if (created || !HasDebugArgument(Environment.GetCommandLineArgs()))
        {
            return;
        }

        created = true;
        GameObject host = new GameObject(nameof(ScenarioBuildDebugAutomation));
        DontDestroyOnLoad(host);
        host.AddComponent<ScenarioBuildDebugAutomation>();
    }

    static bool HasDebugArgument(string[] arguments)
    {
        if (arguments == null)
        {
            return false;
        }
        foreach (string argument in arguments)
        {
            if (string.Equals(argument, DebugArgument, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    void Start()
    {
        Application.runInBackground = true;
        deadline = Time.realtimeSinceStartup + HardTimeoutSeconds;
        Log("BEGIN");
        StartCoroutine(Run());
    }

    void Update()
    {
        if (!quitting && Time.realtimeSinceStartup >= deadline)
        {
            Fail("hard timeout after " + HardTimeoutSeconds + " seconds");
        }
    }

    IEnumerator Run()
    {
        yield return WaitFor(
            () => SceneManager.GetActiveScene().name == "Title",
            20f,
            "Title scene");
        if (failed) yield break;

        TitleSceneController title = null;
        yield return WaitFor(
            () =>
            {
                title = FindFirstObjectByType<TitleSceneController>();
                return title != null && title.TitlePanel != null;
            },
            20f,
            "Title controller");
        if (failed) yield break;

        if (!ClickButton(title.TitlePanel, "ScenarioBuild")) yield break;
        yield return WaitFor(
            () => SceneManager.GetActiveScene().name == "Game" &&
                  FindFirstObjectByType<ScenarioBuildController>() != null,
            30f,
            "Title -> ScenarioBuild");
        if (failed) yield break;

        ScenarioBuildController editor = FindFirstObjectByType<ScenarioBuildController>();
        GameObject editorUi = FindSceneObject("UIforScenarioBuild");
        if (editor == null || editorUi == null || !editorUi.activeInHierarchy)
        {
            Fail("UIforScenarioBuild is not active");
            yield break;
        }
        if (!Mathf.Approximately(Time.timeScale, 0f))
        {
            Fail("simulation is not paused");
            yield break;
        }

        Camera camera = Camera.main;
        if (camera == null)
        {
            camera = FindFirstObjectByType<Camera>();
        }
        if (camera == null || !camera.orthographic || Vector3.Dot(camera.transform.forward, Vector3.down) < 0.99f)
        {
            Fail("top-down orthographic camera was not configured");
            yield break;
        }

        GameObject sourcePlayer = ScenarioSceneCatalog.FindPlayerObject(SceneManager.GetActiveScene());
        if (sourcePlayer == null || sourcePlayer.activeInHierarchy)
        {
            Fail("source player was not disabled in editor mode");
            yield break;
        }

        string initialCount = GetText(editorUi, "InstalledObjects");
        if (initialCount != "客0/従業員0/プレイヤー0/炎0/消火器0/電話機0")
        {
            Fail("unexpected initial count: " + initialCount);
            yield break;
        }

        ScenarioSceneCatalog catalog = ScenarioSceneCatalog.Capture(SceneManager.GetActiveScene());
        Bounds bounds = catalog.PlacementBounds;
        float xStep = Mathf.Min(4f, bounds.extents.x * 0.25f);
        float zStep = Mathf.Min(4f, bounds.extents.z * 0.25f);
        Vector3 center = new Vector3(bounds.center.x, catalog.GroundPlaneY, bounds.center.z);

        if (!PlaceAndChoose(editor, ScenarioObjectKind.Player,
                center + new Vector3(-xStep, 0f, -zStep), 0) ||
            !PlaceAndChoose(editor, ScenarioObjectKind.Player,
                center + new Vector3(0f, 0f, -zStep), 1) ||
            !PlaceAndChoose(editor, ScenarioObjectKind.Player,
                center + new Vector3(xStep, 0f, -zStep), 2) ||
            !PlaceAndChoose(editor, ScenarioObjectKind.Customer,
                center + new Vector3(-xStep, 0f, zStep), 1))
        {
            yield break;
        }

        if (!InvokePrivate(editor, "SetSelectedCustomerGoal",
                center + new Vector3(-xStep, 0f, zStep * 1.5f)))
        {
            yield break;
        }

        // 「待機：その場でじっとする」客がシナリオに保存され、実行時まで届くかを確認する。
        if (!InvokePrivate(editor, "ToggleCustomerWaitMode"))
        {
            yield break;
        }

        if (!PlaceAndChoose(editor, ScenarioObjectKind.Employee,
                center + new Vector3(0f, 0f, zStep), 0) ||
            !PlaceAndChoose(editor, ScenarioObjectKind.Fire,
                center + new Vector3(xStep, 0f, zStep), 3) ||
            !Place(editor, ScenarioObjectKind.Extinguisher,
                center + new Vector3(-xStep * 1.5f, 0f, 0f)) ||
            !Place(editor, ScenarioObjectKind.Telephone,
                center + new Vector3(xStep * 1.5f, 0f, 0f)))
        {
            yield break;
        }

        string placedCount = GetText(editorUi, "InstalledObjects");
        if (placedCount != "客1/従業員1/プレイヤー3/炎1/消火器1/電話機1")
        {
            Fail("unexpected placed count: " + placedCount);
            yield break;
        }

        ScenarioDefinition definition = InvokePrivate<ScenarioDefinition>(editor, "BuildDefinition");
        if (definition == null || definition.objects == null || definition.objects.Count != 8 ||
            !ValidateDefinition(definition))
        {
            Fail("editor definition validation failed");
            yield break;
        }

        string testPath = Path.Combine(
            Application.temporaryCachePath,
            "ScenarioBuildSmoke_" + System.Diagnostics.Process.GetCurrentProcess().Id + ".json");
        if (!ScenarioFileSystem.TrySaveToPath(
                definition, testPath, out string savedPath, out string saveError))
        {
            Fail("save failed: " + saveError);
            yield break;
        }
        if (!ScenarioFileSystem.TryLoadFromPath(
                savedPath, out ScenarioDefinition loaded, out string loadedPath, out string loadError))
        {
            Fail("load failed: " + loadError);
            yield break;
        }
        try
        {
            File.Delete(savedPath);
        }
        catch (Exception exception)
        {
            Debug.LogWarning(LogPrefix + " temporary file cleanup: " + exception.Message);
        }

        if (!ClickButton(editorUi, "Reset")) yield break;
        yield return null;
        if (GetText(editorUi, "InstalledObjects") !=
            "客0/従業員0/プレイヤー0/炎0/消火器0/電話機0")
        {
            Fail("Reset did not clear the editor");
            yield break;
        }

        int loadedCount = editor.LoadDefinitionForEditing(loaded, loadedPath);
        if (loadedCount != 8 || GetText(editorUi, "InstalledObjects") != placedCount)
        {
            Fail("LoadDefinitionForEditing did not restore all objects");
            yield break;
        }
        Log("EDITOR_FLOW_OK count=" + loadedCount);

        if (!ClickButton(editorUi, "Quit")) yield break;
        yield return WaitFor(
            () => SceneManager.GetActiveScene().name == "Title" &&
                  FindFirstObjectByType<TitleSceneController>() != null,
            20f,
            "ScenarioBuild -> Title");
        if (failed) yield break;
        if (!Mathf.Approximately(Time.timeScale, 1f))
        {
            Fail("timeScale was not restored on Quit");
            yield break;
        }

        title = FindFirstObjectByType<TitleSceneController>();
        if (!ClickButton(title.TitlePanel, "Start")) yield break;
        yield return WaitFor(() => title.ModeSelect.activeSelf, 5f, "ModeSelect");
        if (failed || !ClickButton(title.ModeSelect, "Single")) yield break;
        yield return WaitFor(() => title.RoleSelect.activeSelf, 5f, "RoleSelect");
        if (failed || !ClickButton(title.RoleSelect, "Report")) yield break;
        yield return WaitFor(() => title.RoleInfo.activeSelf, 5f, "RoleInfo");
        if (failed || !ClickButton(title.RoleInfo, "Start")) yield break;

        yield return WaitFor(
            () => SceneManager.GetActiveScene().name == "Game" &&
                  FindActiveMarkers().Length >= 7,
            35f,
            "Practice scenario application");
        if (failed) yield break;

        if (!VerifyPractice(definition))
        {
            yield break;
        }

        Log("PRACTICE_FLOW_OK");
        Log("PASS");
        quitting = true;
        yield return new WaitForSecondsRealtime(0.5f);
        Application.Quit(0);
    }

    bool PlaceAndChoose(
        ScenarioBuildController editor,
        ScenarioObjectKind kind,
        Vector3 point,
        int propertyIndex)
    {
        if (!Place(editor, kind, point))
        {
            return false;
        }
        GameObject panel = FindSceneObject("ScenarioProperties");
        return panel != null && ClickButton(panel, "Property" + (propertyIndex + 1));
    }

    bool Place(ScenarioBuildController editor, ScenarioObjectKind kind, Vector3 point)
    {
        return InvokePrivate(editor, "PlaceObject", kind, point);
    }

    bool ValidateDefinition(ScenarioDefinition definition)
    {
        int reportPlayers = 0;
        int firemanPlayers = 0;
        int escortPlayers = 0;
        foreach (ScenarioObjectRecord record in definition.objects)
        {
            if (record.kind == ScenarioObjectKind.Player)
            {
                if (record.role == TitleSceneController.TrainingRole.Report) reportPlayers++;
                if (record.role == TitleSceneController.TrainingRole.Fireman) firemanPlayers++;
                if (record.role == TitleSceneController.TrainingRole.Escort) escortPlayers++;
            }
            if (record.kind == ScenarioObjectKind.Customer &&
                (record.customerKnowledge != ScenarioCustomerKnowledge.Partial ||
                 !record.hasKnownGoalPosition ||
                 record.customerWaitMode != ScenarioCustomerWaitMode.StayInPlace))
            {
                return false;
            }
            if (record.kind == ScenarioObjectKind.Fire &&
                record.fireSpreadMode != ScenarioFireSpreadMode.None)
            {
                return false;
            }
            if (record.kind == ScenarioObjectKind.Employee &&
                record.role != TitleSceneController.TrainingRole.Report)
            {
                return false;
            }
        }
        return reportPlayers == 1 && firemanPlayers == 1 && escortPlayers == 1;
    }

    bool VerifyPractice(ScenarioDefinition definition)
    {
        ScenarioObjectRecord reportStart = definition.objects.Find(
            record => record.kind == ScenarioObjectKind.Player &&
                      record.role == TitleSceneController.TrainingRole.Report);
        GameObject player = ScenarioSceneCatalog.FindPlayerObject(SceneManager.GetActiveScene());
        Vector3 expectedPosition = reportStart != null
            ? reportStart.position.ToVector3()
            : Vector3.zero;
        Vector3 actualPosition = player != null ? player.transform.position : Vector3.zero;
        float horizontalDistance = Vector2.Distance(
            new Vector2(actualPosition.x, actualPosition.z),
            new Vector2(expectedPosition.x, expectedPosition.z));
        if (reportStart == null || player == null ||
            TitleSceneController.SelectedRole != TitleSceneController.TrainingRole.Report ||
            horizontalDistance > 0.2f)
        {
            Fail("selected role did not use the saved start position: expected=" +
                 expectedPosition + " actual=" + actualPosition +
                 " horizontalDistance=" + horizontalDistance +
                 " role=" + TitleSceneController.SelectedRole);
            return false;
        }

        ScenarioObjectMarker[] markers = FindActiveMarkers();
        int customers = 0;
        int employees = 0;
        int fires = 0;
        int extinguishers = 0;
        int telephones = 0;
        foreach (ScenarioObjectMarker marker in markers)
        {
            switch (marker.Record.kind)
            {
                case ScenarioObjectKind.Customer: customers++; break;
                case ScenarioObjectKind.Employee: employees++; break;
                case ScenarioObjectKind.Fire: fires++; break;
                case ScenarioObjectKind.Extinguisher: extinguishers++; break;
                case ScenarioObjectKind.Telephone: telephones++; break;
            }
        }
        if (customers != 1 || employees != 3 || fires != 1 ||
            extinguishers != 1 || telephones != 1)
        {
            Fail("Practice object conversion mismatch: customer=" + customers +
                 " employee=" + employees + " fire=" + fires +
                 " extinguisher=" + extinguishers + " telephone=" + telephones);
            return false;
        }

        CustomerAgentMove customer = FindFirstObjectByType<CustomerAgentMove>();
        if (customer == null || customer.knowledgeMode != CustomerAgentMove.KnowledgeMode.PartialKnown ||
            customer.knownGoalsManual == null || customer.knownGoalsManual.Length != 1)
        {
            Fail("customer goal knowledge was not applied");
            return false;
        }

        if (!customer.stayInPlaceUntilInstructed)
        {
            Fail("customer wait mode was not applied");
            return false;
        }

        bool foundReportEmployee = false;
        bool foundFiremanEmployee = false;
        bool foundEscortEmployee = false;
        foreach (EmployeeAgentMove employee in FindObjectsByType<EmployeeAgentMove>(
                     FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            foundReportEmployee |= employee.behaviorMode ==
                                   EmployeeAgentMove.EmployeeBehavior.EmergencyCallMode;
            foundFiremanEmployee |= employee.behaviorMode ==
                                    EmployeeAgentMove.EmployeeBehavior.FireFighterMode;
            foundEscortEmployee |= employee.behaviorMode ==
                                   EmployeeAgentMove.EmployeeBehavior.LeadGroup;
        }
        if (!foundReportEmployee || !foundFiremanEmployee || !foundEscortEmployee)
        {
            Fail("employee role conversion was not applied");
            return false;
        }

        FireSpreadController fire = FindFirstObjectByType<FireSpreadController>();
        if (fire == null || fire.SpreadEnabled)
        {
            Fail("no-spread fire setting was not applied");
            return false;
        }

        GameObject scenarioUi = FindSceneObject("UIforScenarioBuild");
        if (scenarioUi != null && scenarioUi.activeInHierarchy)
        {
            Fail("ScenarioBuild UI is visible during Practice");
            return false;
        }
        return true;
    }

    static ScenarioObjectMarker[] FindActiveMarkers()
    {
        return FindObjectsByType<ScenarioObjectMarker>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None);
    }

    bool InvokePrivate(object target, string methodName, params object[] arguments)
    {
        try
        {
            MethodInfo method = target.GetType().GetMethod(
                methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            if (method == null)
            {
                Fail("missing method: " + methodName);
                return false;
            }
            method.Invoke(target, arguments);
            return true;
        }
        catch (Exception exception)
        {
            Fail(methodName + " threw: " + exception.GetBaseException().Message);
            return false;
        }
    }

    T InvokePrivate<T>(object target, string methodName)
    {
        try
        {
            MethodInfo method = target.GetType().GetMethod(
                methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            if (method == null)
            {
                Fail("missing method: " + methodName);
                return default;
            }
            return (T)method.Invoke(target, null);
        }
        catch (Exception exception)
        {
            Fail(methodName + " threw: " + exception.GetBaseException().Message);
            return default;
        }
    }

    bool ClickButton(GameObject root, string objectName)
    {
        Button button = FindButton(root, objectName);
        if (button == null || !button.interactable)
        {
            Fail("button is unavailable: " + objectName);
            return false;
        }
        button.onClick.Invoke();
        return true;
    }

    IEnumerator WaitFor(Func<bool> predicate, float timeout, string description)
    {
        float localDeadline = Time.realtimeSinceStartup + timeout;
        while (!predicate() && Time.realtimeSinceStartup < localDeadline)
        {
            yield return null;
        }
        if (!predicate())
        {
            Fail("timeout: " + description);
        }
    }

    void Fail(string reason)
    {
        if (failed)
        {
            return;
        }
        failed = true;
        quitting = true;
        Debug.LogError(LogPrefix + " FAIL " + reason);
        StartCoroutine(QuitFailed());
    }

    IEnumerator QuitFailed()
    {
        yield return new WaitForSecondsRealtime(0.5f);
        Application.Quit(2);
    }

    static void Log(string message)
    {
        Debug.Log(LogPrefix + " " + message);
    }

    static string GetText(GameObject root, string objectName)
    {
        Transform transform = FindTransform(root.transform, objectName);
        TMP_Text text = transform != null ? transform.GetComponent<TMP_Text>() : null;
        return text != null ? text.text : string.Empty;
    }

    static Button FindButton(GameObject root, string objectName)
    {
        if (root == null)
        {
            return null;
        }
        Transform transform = FindTransform(root.transform, objectName);
        return transform != null ? transform.GetComponent<Button>() : null;
    }

    static Transform FindTransform(Transform root, string objectName)
    {
        foreach (Transform transform in root.GetComponentsInChildren<Transform>(true))
        {
            if (transform.name == objectName)
            {
                return transform;
            }
        }
        return null;
    }

    static GameObject FindSceneObject(string objectName)
    {
        Scene scene = SceneManager.GetActiveScene();
        foreach (GameObject root in scene.GetRootGameObjects())
        {
            Transform transform = FindTransform(root.transform, objectName);
            if (transform != null)
            {
                return transform.gameObject;
            }
        }
        return null;
    }
}
