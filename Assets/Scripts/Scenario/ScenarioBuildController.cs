using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

[DefaultExecutionOrder(-900)]
public sealed class ScenarioBuildController : MonoBehaviour
{
    enum EditTool
    {
        Select,
        PlacePlayer,
        PlaceCustomer,
        PlaceEmployee,
        PlaceFire,
        PlaceExtinguisher,
        PlaceTelephone,
        Remove,
        SetKnownGoal
    }

    const string GameSceneName = "Game";
    const string TitleSceneName = "Title";

    readonly List<ScenarioObjectMarker> placedObjects =
        new List<ScenarioObjectMarker>();

    ScenarioSceneCatalog catalog;
    Transform generatedGoalsRoot;
    GameObject scenarioPanel;
    GameObject propertyPanel;
    TMP_Text objectsText;
    TMP_Text installedObjectsText;
    TMP_Text propertyTitleText;
    readonly Button[] propertyButtons = new Button[3];
    Button buttonTemplate;
    TMP_Text textTemplate;
    Camera editCamera;
    ScenarioObjectMarker selectedObject;
    EditTool currentTool;
    float previousTimeScale = 1f;
    float cameraMinimumSize = 8f;
    float cameraMaximumSize = 80f;
    bool pausedSimulation;
    bool initialized;
    bool leavingScene;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetSceneHook()
    {
        SceneManager.sceneLoaded -= EnsureForScene;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void RegisterSceneHook()
    {
        SceneManager.sceneLoaded -= EnsureForScene;
        SceneManager.sceneLoaded += EnsureForScene;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void EnsureForInitialScene()
    {
        EnsureForScene(SceneManager.GetActiveScene(), LoadSceneMode.Single);
    }

    public static void EnsureForScene(Scene scene, LoadSceneMode loadMode = LoadSceneMode.Single)
    {
        if (!scene.IsValid() || scene.name != GameSceneName ||
            TitleSceneController.SelectedGameMode != TitleSceneController.GameMode.ScenarioBuild)
        {
            return;
        }

        foreach (GameObject root in scene.GetRootGameObjects())
        {
            ScenarioBuildController existing =
                root.GetComponentInChildren<ScenarioBuildController>(true);
            if (existing != null)
            {
                existing.Initialize();
                return;
            }
        }

        GameObject controllerObject = new GameObject(nameof(ScenarioBuildController));
        SceneManager.MoveGameObjectToScene(controllerObject, scene);
        controllerObject.AddComponent<ScenarioBuildController>();
    }

    void Awake()
    {
        Initialize();
    }

    public void Initialize()
    {
        if (initialized || gameObject.scene.name != GameSceneName ||
            TitleSceneController.SelectedGameMode != TitleSceneController.GameMode.ScenarioBuild)
        {
            return;
        }
        initialized = true;

        Canvas canvas = FindBestCanvas(gameObject.scene);
        if (canvas == null)
        {
            Debug.LogError("ScenarioBuildController: GameシーンにCanvasがありません。", this);
            enabled = false;
            return;
        }
        canvas.gameObject.SetActive(true);
        canvas.enabled = true;
        canvas.transform.localScale = Vector3.one;

        buttonTemplate = FindButtonTemplate(canvas);
        textTemplate = canvas.GetComponentInChildren<TMP_Text>(true);
        catalog = ScenarioSceneCatalog.Capture(gameObject.scene);

        editCamera = FindSceneCamera(gameObject.scene);
        if (editCamera != null)
        {
            editCamera.transform.SetParent(null, true);
        }

        HideNormalGameUi(gameObject.scene);
        catalog.DisableOriginals(false);
        CreateGeneratedGoalsRoot();
        ConfigureTopDownCamera();
        BuildOrConnectUi(canvas);

        previousTimeScale = Time.timeScale;
        Time.timeScale = 0f;
        pausedSimulation = true;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;

        SetTool(EditTool.Select);
        RefreshInstalledObjects();
        ValidateTemplates();
    }

    void Update()
    {
        if (!initialized || leavingScene)
        {
            return;
        }

        UpdateTopDownCamera();
        if (!WasLeftClickPressed() || IsPointerOverScenarioUi())
        {
            return;
        }

        if (currentTool == EditTool.Remove)
        {
            RemoveClickedObject();
            return;
        }

        if (currentTool == EditTool.Select)
        {
            SelectClickedObject();
            return;
        }

        if (!TryGetPointerGroundPosition(out Vector3 point))
        {
            return;
        }

        if (currentTool == EditTool.SetKnownGoal)
        {
            SetSelectedCustomerGoal(point);
            return;
        }

        if (!IsInsidePlacementBounds(point))
        {
            SetStatus("店内の範囲内をクリックしてください。\nマウスホイール: 拡大縮小 / WASD・矢印: 移動");
            return;
        }

        ScenarioObjectKind kind;
        if (TryGetPlacementKind(currentTool, out kind))
        {
            PlaceObject(kind, point);
        }
    }

    void OnDestroy()
    {
        RestoreTimeScale();
    }

    void BuildOrConnectUi(Canvas canvas)
    {
        scenarioPanel = FindSceneObject(gameObject.scene, "UIforScenarioBuild");
        bool createdPanel = scenarioPanel == null;
        if (createdPanel)
        {
            scenarioPanel = CreateUiObject("UIforScenarioBuild", canvas.transform);
        }
        foreach (LayoutGroup layoutGroup in scenarioPanel.GetComponents<LayoutGroup>())
        {
            layoutGroup.enabled = false;
        }
        foreach (ContentSizeFitter fitter in scenarioPanel.GetComponents<ContentSizeFitter>())
        {
            fitter.enabled = false;
        }
        Stretch(scenarioPanel.GetComponent<RectTransform>());
        Canvas nestedCanvas = scenarioPanel.GetComponent<Canvas>();
        if (nestedCanvas != null)
        {
            nestedCanvas.enabled = true;
        }
        if (nestedCanvas != null &&
            scenarioPanel.GetComponent<GraphicRaycaster>() == null)
        {
            scenarioPanel.AddComponent<GraphicRaycaster>();
        }
        scenarioPanel.SetActive(true);
        scenarioPanel.transform.SetAsLastSibling();

        Button directScenarioButton = scenarioPanel.GetComponentInChildren<Button>(true);
        if (directScenarioButton != null)
        {
            buttonTemplate = directScenarioButton;
        }

        Transform controlsRoot = scenarioPanel.transform;
        Transform existingBackdrop = FindDirectOrNested(
            scenarioPanel.transform, "ScenarioBuildToolbarBackdrop");
        if (existingBackdrop == null)
        {
            GameObject sideBar = CreatePanel(
                "ScenarioBuildToolbarBackdrop",
                scenarioPanel.transform,
                new Color(0.035f, 0.055f, 0.075f, 0.94f));
            RectTransform sideRect = sideBar.GetComponent<RectTransform>();
            sideRect.anchorMin = new Vector2(0f, 0f);
            sideRect.anchorMax = new Vector2(0f, 1f);
            sideRect.pivot = new Vector2(0f, 0.5f);
            sideRect.anchoredPosition = Vector2.zero;
            sideRect.sizeDelta = new Vector2(310f, 0f);
            sideBar.transform.SetAsFirstSibling();
        }

        objectsText = FindText(scenarioPanel.transform, "Objects");
        if (objectsText == null)
        {
            objectsText = CreateText(
                controlsRoot, "Objects", new Vector2(15f, -16f),
                new Vector2(280f, 72f), 21f, TextAlignmentOptions.TopLeft);
        }
        textTemplate = objectsText;
        LayoutRect(objectsText.rectTransform, new Vector2(15f, -16f), new Vector2(280f, 72f));
        ConfigureToolbarText(objectsText, 21f, 12f);

        installedObjectsText = FindText(scenarioPanel.transform, "InstalledObjects");
        if (installedObjectsText == null)
        {
            installedObjectsText = CreateText(
                controlsRoot, "InstalledObjects", new Vector2(15f, -94f),
                new Vector2(280f, 58f), 19f, TextAlignmentOptions.TopLeft);
        }
        LayoutRect(
            installedObjectsText.rectTransform,
            new Vector2(15f, -94f),
            new Vector2(280f, 58f));
        ConfigureToolbarText(installedObjectsText, 19f, 11f);

        ConnectOrCreateButton(controlsRoot, "Player", "プレイヤー", 15f, -166f,
            () => SetTool(EditTool.PlacePlayer));
        ConnectOrCreateButton(controlsRoot, "Customer", "客", 158f, -166f,
            () => SetTool(EditTool.PlaceCustomer));
        ConnectOrCreateButton(controlsRoot, "Employee", "従業員", 15f, -214f,
            () => SetTool(EditTool.PlaceEmployee));
        ConnectOrCreateButton(controlsRoot, "Fire", "炎", 158f, -214f,
            () => SetTool(EditTool.PlaceFire));
        ConnectOrCreateButton(controlsRoot, "Extinguisher", "消火器", 15f, -262f,
            () => SetTool(EditTool.PlaceExtinguisher));
        ConnectOrCreateButton(controlsRoot, "Telephone", "電話機", 158f, -262f,
            () => SetTool(EditTool.PlaceTelephone));
        ConnectOrCreateButton(controlsRoot, "Remove", "削除", 15f, -318f,
            () => SetTool(EditTool.Remove));
        ConnectOrCreateButton(controlsRoot, "Reset", "リセット", 158f, -318f,
            ResetScenario);
        ConnectOrCreateButton(controlsRoot, "Save", "保存", 15f, -374f,
            SaveScenario);
        ConnectOrCreateButton(controlsRoot, "Load", "読込", 158f, -374f,
            LoadScenario);
        Button quit = FindButton(scenarioPanel.transform, "Quit");
        if (quit == null)
        {
            quit = CreateButton(controlsRoot, "Quit", "終了",
                new Vector2(15f, -430f), new Vector2(280f, 42f));
        }
        LayoutRect(
            quit.transform as RectTransform,
            new Vector2(15f, -430f),
            new Vector2(280f, 42f));
        SetButtonLabel(quit, "終了");
        SetButtonAction(quit, QuitScenarioBuild);

        BuildPropertyPanel(scenarioPanel.transform);
    }

    void BuildPropertyPanel(Transform parent)
    {
        propertyPanel = FindDirectOrNested(parent, "ScenarioProperties")?.gameObject;
        if (propertyPanel == null)
        {
            propertyPanel = CreatePanel(
                "ScenarioProperties", parent,
                new Color(0.035f, 0.055f, 0.075f, 0.94f));
            RectTransform rect = propertyPanel.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(1f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(1f, 1f);
            rect.anchoredPosition = new Vector2(-18f, -18f);
            rect.sizeDelta = new Vector2(300f, 230f);
        }

        propertyTitleText = FindText(propertyPanel.transform, "PropertyTitle");
        if (propertyTitleText == null)
        {
            propertyTitleText = CreateText(
                propertyPanel.transform, "PropertyTitle", new Vector2(14f, -14f),
                new Vector2(272f, 66f), 21f, TextAlignmentOptions.TopLeft);
        }

        for (int index = 0; index < propertyButtons.Length; index++)
        {
            string buttonName = "Property" + (index + 1);
            propertyButtons[index] = FindButton(propertyPanel.transform, buttonName);
            if (propertyButtons[index] == null)
            {
                propertyButtons[index] = CreateButton(
                    propertyPanel.transform,
                    buttonName,
                    buttonName,
                    new Vector2(14f, -86f - 46f * index),
                    new Vector2(272f, 38f));
            }
        }
        propertyPanel.SetActive(false);
    }

    void ConnectOrCreateButton(
        Transform parent,
        string objectName,
        string label,
        float x,
        float y,
        UnityEngine.Events.UnityAction action)
    {
        Button button = FindButton(scenarioPanel.transform, objectName);
        if (button == null)
        {
            button = CreateButton(
                parent, objectName, label,
                new Vector2(x, y), new Vector2(137f, 40f));
        }
        LayoutRect(
            button.transform as RectTransform,
            new Vector2(x, y),
            new Vector2(137f, 40f));
        SetButtonLabel(button, label);
        SetButtonAction(button, action);
    }

    void ConfigureTopDownCamera()
    {
        if (editCamera == null)
        {
            GameObject cameraObject = new GameObject("ScenarioBuildCamera");
            SceneManager.MoveGameObjectToScene(cameraObject, gameObject.scene);
            editCamera = cameraObject.AddComponent<Camera>();
            cameraObject.AddComponent<AudioListener>();
        }

        foreach (Camera camera in UnityEngine.Object.FindObjectsByType<Camera>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (camera.gameObject.scene == gameObject.scene && camera != editCamera)
            {
                camera.enabled = false;
            }
        }
        foreach (MouseLook mouseLook in editCamera.GetComponents<MouseLook>())
        {
            mouseLook.enabled = false;
        }

        editCamera.gameObject.SetActive(true);
        editCamera.enabled = true;
        editCamera.orthographic = true;
        editCamera.nearClipPlane = 0.1f;
        editCamera.farClipPlane = 500f;
        editCamera.transform.rotation = Quaternion.Euler(90f, 0f, 0f);

        Bounds bounds = catalog.PlacementBounds;
        float aspect = Mathf.Max(0.5f, editCamera.aspect);
        float desiredSize = Mathf.Max(bounds.extents.z, bounds.extents.x / aspect) + 3f;
        cameraMinimumSize = Mathf.Max(5f, Mathf.Min(bounds.extents.x, bounds.extents.z) * 0.25f);
        cameraMaximumSize = Mathf.Max(desiredSize * 1.75f, cameraMinimumSize + 5f);
        editCamera.orthographicSize = Mathf.Clamp(desiredSize, cameraMinimumSize, cameraMaximumSize);
        editCamera.transform.position = new Vector3(
            bounds.center.x,
            Mathf.Max(bounds.max.y + 50f, catalog.GroundPlaneY + 60f),
            bounds.center.z);
    }

    void UpdateTopDownCamera()
    {
        if (editCamera == null)
        {
            return;
        }

        Vector2 pan = ReadPanInput();
        if (pan.sqrMagnitude > 1f)
        {
            pan.Normalize();
        }
        float speed = Mathf.Max(8f, editCamera.orthographicSize * 0.8f);
        Vector3 movement = new Vector3(pan.x, 0f, pan.y) * speed * Time.unscaledDeltaTime;
        editCamera.transform.position += movement;

        float scroll = ReadScrollInput();
        if (Mathf.Abs(scroll) > 0.001f)
        {
            editCamera.orthographicSize = Mathf.Clamp(
                editCamera.orthographicSize - scroll * editCamera.orthographicSize * 0.12f,
                cameraMinimumSize,
                cameraMaximumSize);
        }

        Bounds bounds = catalog.PlacementBounds;
        Vector3 position = editCamera.transform.position;
        position.x = Mathf.Clamp(position.x, bounds.min.x, bounds.max.x);
        position.z = Mathf.Clamp(position.z, bounds.min.z, bounds.max.z);
        editCamera.transform.position = position;
    }

    void PlaceObject(ScenarioObjectKind kind, Vector3 groundPoint)
    {
        if (!catalog.HasTemplate(kind))
        {
            SetStatus("配置元となる「" + JapaneseKind(kind) + "」がGameシーンにありません。");
            return;
        }

        GameObject template = catalog.GetTemplate(kind);
        Vector3 position = groundPoint;
        position.y = catalog.GetTemplateHeight(kind);
        ScenarioObjectRecord record = new ScenarioObjectRecord
        {
            id = Guid.NewGuid().ToString("N"),
            kind = kind,
            position = new ScenarioVector3(position),
            eulerAngles = new ScenarioVector3(template.transform.eulerAngles),
            role = kind == ScenarioObjectKind.Employee
                ? TitleSceneController.TrainingRole.Escort
                : TitleSceneController.TrainingRole.None,
            customerKnowledge = ScenarioCustomerKnowledge.All,
            fireSpreadInterval = 5f
        };

        GameObject instance = catalog.Spawn(record, true, generatedGoalsRoot);
        if (instance == null)
        {
            return;
        }

        ScenarioObjectMarker marker = instance.GetComponent<ScenarioObjectMarker>();
        placedObjects.Add(marker);
        selectedObject = marker;
        RefreshInstalledObjects();

        if (HasEditableProperties(kind))
        {
            currentTool = EditTool.Select;
            ShowProperties(marker);
            SetStatus(JapaneseKind(kind) + "を配置しました。右上で属性を設定してください。");
        }
        else
        {
            SetStatus(JapaneseKind(kind) + "を配置しました。続けて店内をクリックして配置できます。");
        }
    }

    void SelectClickedObject()
    {
        ScenarioObjectMarker marker = FindMarkerAtPointer();
        selectedObject = marker;
        if (marker == null)
        {
            propertyPanel.SetActive(false);
            SetStatus("配置する種類を選ぶか、設置済みオブジェクトをクリックしてください。");
            return;
        }

        if (HasEditableProperties(marker.Record.kind))
        {
            ShowProperties(marker);
            SetStatus(JapaneseKind(marker.Record.kind) + "を選択中です。属性を変更できます。");
        }
        else
        {
            propertyPanel.SetActive(false);
            SetStatus(JapaneseKind(marker.Record.kind) + "を選択中です。");
        }
    }

    void RemoveClickedObject()
    {
        ScenarioObjectMarker marker = FindMarkerAtPointer();
        if (marker == null)
        {
            SetStatus("削除するオブジェクトを選択してください");
            return;
        }

        placedObjects.Remove(marker);
        if (marker.GoalIndicator != null)
        {
            Destroy(marker.GoalIndicator);
        }
        if (selectedObject == marker)
        {
            selectedObject = null;
            propertyPanel.SetActive(false);
        }
        Destroy(marker.gameObject);
        RefreshInstalledObjects();
        SetStatus("削除しました。続けて削除するオブジェクトを選択してください。");
    }

    void SetSelectedCustomerGoal(Vector3 point)
    {
        if (selectedObject == null || selectedObject.Record == null ||
            selectedObject.Record.kind != ScenarioObjectKind.Customer)
        {
            SetTool(EditTool.Select);
            return;
        }
        if (!IsInsidePlacementBounds(point))
        {
            SetStatus("客が知っているゴールを店内範囲内でクリックしてください。");
            return;
        }

        ScenarioObjectRecord record = selectedObject.Record;
        record.customerKnowledge = ScenarioCustomerKnowledge.Partial;
        record.hasKnownGoalPosition = true;
        record.knownGoalPosition = new ScenarioVector3(point);
        ApplyRecordToPreview(selectedObject);
        AddGoalVisual(selectedObject);
        currentTool = EditTool.Select;
        ShowProperties(selectedObject);
        SetStatus("客が知っているゴール位置を設定しました。");
    }

    void ShowProperties(ScenarioObjectMarker marker)
    {
        if (marker == null || marker.Record == null)
        {
            propertyPanel.SetActive(false);
            return;
        }

        selectedObject = marker;
        ScenarioObjectRecord record = marker.Record;
        propertyPanel.SetActive(true);
        switch (record.kind)
        {
            case ScenarioObjectKind.Player:
                propertyTitleText.text = "プレイヤーの役割\n現在: " + JapaneseRole(record.role);
                ConfigurePropertyButton(0, "通報・報告", () => SetSelectedRole(
                    TitleSceneController.TrainingRole.Report));
                ConfigurePropertyButton(1, "初期消火", () => SetSelectedRole(
                    TitleSceneController.TrainingRole.Fireman));
                ConfigurePropertyButton(2, "避難誘導", () => SetSelectedRole(
                    TitleSceneController.TrainingRole.Escort));
                break;
            case ScenarioObjectKind.Employee:
                propertyTitleText.text = "従業員の役割\n現在: " + JapaneseRole(record.role);
                ConfigurePropertyButton(0, "通報・報告", () => SetSelectedRole(
                    TitleSceneController.TrainingRole.Report));
                ConfigurePropertyButton(1, "初期消火", () => SetSelectedRole(
                    TitleSceneController.TrainingRole.Fireman));
                ConfigurePropertyButton(2, "避難誘導", () => SetSelectedRole(
                    TitleSceneController.TrainingRole.Escort));
                break;
            case ScenarioObjectKind.Customer:
                propertyTitleText.text = "客のゴール知識\n現在: " + JapaneseKnowledge(record.customerKnowledge);
                ConfigurePropertyButton(0, "全て知っている", () => SetCustomerKnowledge(
                    ScenarioCustomerKnowledge.All));
                ConfigurePropertyButton(1, "一部だけ知っている", BeginSetPartialKnowledge);
                ConfigurePropertyButton(2, "知らない", () => SetCustomerKnowledge(
                    ScenarioCustomerKnowledge.None));
                break;
            case ScenarioObjectKind.Fire:
                propertyTitleText.text = "炎の延焼速度\n現在: " + JapaneseFireSpeed(record.fireSpreadInterval);
                ConfigurePropertyButton(0, "遅い（8秒）", () => SetFireInterval(8f));
                ConfigurePropertyButton(1, "普通（5秒）", () => SetFireInterval(5f));
                ConfigurePropertyButton(2, "速い（2.5秒）", () => SetFireInterval(2.5f));
                break;
            default:
                propertyPanel.SetActive(false);
                break;
        }
    }

    void ConfigurePropertyButton(
        int index,
        string label,
        UnityEngine.Events.UnityAction action)
    {
        Button button = propertyButtons[index];
        button.gameObject.SetActive(true);
        SetButtonLabel(button, label);
        SetButtonAction(button, action);
    }

    void SetSelectedRole(TitleSceneController.TrainingRole role)
    {
        if (selectedObject == null || selectedObject.Record == null)
        {
            return;
        }
        selectedObject.Record.role = role;
        ApplyRecordToPreview(selectedObject);
        ShowProperties(selectedObject);
        SetStatus(JapaneseKind(selectedObject.Record.kind) + "の役割を「" +
                  JapaneseRole(role) + "」に設定しました。");
    }

    void SetCustomerKnowledge(ScenarioCustomerKnowledge knowledge)
    {
        if (selectedObject == null || selectedObject.Record == null)
        {
            return;
        }
        selectedObject.Record.customerKnowledge = knowledge;
        selectedObject.Record.hasKnownGoalPosition = false;
        ApplyRecordToPreview(selectedObject);
        ShowProperties(selectedObject);
        SetStatus("客のゴール知識を「" + JapaneseKnowledge(knowledge) + "」に設定しました。");
    }

    void BeginSetPartialKnowledge()
    {
        if (selectedObject == null || selectedObject.Record == null)
        {
            return;
        }
        selectedObject.Record.customerKnowledge = ScenarioCustomerKnowledge.Partial;
        selectedObject.Record.hasKnownGoalPosition = false;
        ApplyRecordToPreview(selectedObject);
        propertyPanel.SetActive(false);
        currentTool = EditTool.SetKnownGoal;
        SetStatus("客が知っているゴールの位置をクリックしてください。");
    }

    void SetFireInterval(float seconds)
    {
        if (selectedObject == null || selectedObject.Record == null)
        {
            return;
        }
        selectedObject.Record.fireSpreadInterval = seconds;
        ApplyRecordToPreview(selectedObject);
        ShowProperties(selectedObject);
        SetStatus("延焼速度を「" + JapaneseFireSpeed(seconds) + "」に設定しました。");
    }

    void ApplyRecordToPreview(ScenarioObjectMarker marker)
    {
        if (marker == null || marker.Record == null)
        {
            return;
        }
        if (marker.GoalIndicator != null)
        {
            Destroy(marker.GoalIndicator);
            marker.GoalIndicator = null;
        }
        ScenarioSceneCatalog.ConfigureInstance(
            marker.gameObject, marker.Record, marker, generatedGoalsRoot);
        ScenarioSceneCatalog.PrepareEditorPreview(marker.gameObject);
    }

    void AddGoalVisual(ScenarioObjectMarker marker)
    {
        if (marker == null || marker.GoalIndicator == null)
        {
            return;
        }
        GameObject visual = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        visual.name = "GoalPositionVisual";
        visual.transform.SetParent(marker.GoalIndicator.transform, false);
        visual.transform.localPosition = new Vector3(0f, 0.08f, 0f);
        visual.transform.localScale = new Vector3(0.8f, 0.05f, 0.8f);
        visual.layer = LayerMask.NameToLayer("Ignore Raycast");
        Collider collider = visual.GetComponent<Collider>();
        if (collider != null)
        {
            Destroy(collider);
        }
        Renderer renderer = visual.GetComponent<Renderer>();
        if (renderer != null)
        {
            renderer.material.color = new Color(0.1f, 0.9f, 1f, 1f);
        }
    }

    public void SaveScenario()
    {
        if (!ValidateDraft(out string validationError))
        {
            SetStatus(validationError);
            return;
        }

        ScenarioDefinition definition = BuildDefinition();
        if (ScenarioFileSystem.TrySaveWithDialog(
                definition, out string path, out string error))
        {
            ScenarioRuntimeState.SetActive(definition, path);
            SetStatus("保存しました: " + path);
        }
        else if (!string.IsNullOrEmpty(error))
        {
            SetStatus(error);
            Debug.LogError(error, this);
        }
    }

    public void LoadScenario()
    {
        if (!ScenarioFileSystem.TryLoadWithDialog(
                out ScenarioDefinition definition,
                out string path,
                out string error))
        {
            if (!string.IsNullOrEmpty(error))
            {
                SetStatus(error);
                Debug.LogError(error, this);
            }
            return;
        }

        int loadedCount = LoadDefinitionForEditing(definition, path);
        SetStatus("読み込みました: " + path + "（" + loadedCount + "個）");
    }

    public int LoadDefinitionForEditing(ScenarioDefinition definition, string sourcePath)
    {
        if (definition == null)
        {
            SetStatus("読み込むシナリオがありません。");
            return 0;
        }
        ClearPlacedObjects();
        int loadedCount = 0;
        List<ScenarioObjectRecord> records = definition.objects ??
                                             new List<ScenarioObjectRecord>();
        foreach (ScenarioObjectRecord record in records)
        {
            if (record == null || !catalog.HasTemplate(record.kind))
            {
                continue;
            }
            GameObject instance = catalog.Spawn(record.Clone(), true, generatedGoalsRoot);
            if (instance == null)
            {
                continue;
            }
            ScenarioObjectMarker marker = instance.GetComponent<ScenarioObjectMarker>();
            placedObjects.Add(marker);
            if (marker.Record.kind == ScenarioObjectKind.Customer &&
                marker.Record.customerKnowledge == ScenarioCustomerKnowledge.Partial &&
                marker.Record.hasKnownGoalPosition)
            {
                AddGoalVisual(marker);
            }
            loadedCount++;
        }

        ScenarioRuntimeState.SetActive(definition, sourcePath);
        selectedObject = null;
        propertyPanel.SetActive(false);
        SetTool(EditTool.Select);
        RefreshInstalledObjects();
        return loadedCount;
    }

    public void ResetScenario()
    {
        ClearPlacedObjects();
        selectedObject = null;
        propertyPanel.SetActive(false);
        SetTool(EditTool.Select);
        RefreshInstalledObjects();
        SetStatus("編集内容を全て消去しました。配置する種類を選んでください。");
    }

    public void QuitScenarioBuild()
    {
        if (leavingScene)
        {
            return;
        }
        leavingScene = true;
        RestoreTimeScale();
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        SceneManager.LoadScene(TitleSceneName);
    }

    void ClearPlacedObjects()
    {
        foreach (ScenarioObjectMarker marker in placedObjects)
        {
            if (marker == null)
            {
                continue;
            }
            if (marker.GoalIndicator != null)
            {
                Destroy(marker.GoalIndicator);
            }
            Destroy(marker.gameObject);
        }
        placedObjects.Clear();

        if (generatedGoalsRoot != null)
        {
            for (int index = generatedGoalsRoot.childCount - 1; index >= 0; index--)
            {
                Destroy(generatedGoalsRoot.GetChild(index).gameObject);
            }
        }
    }

    ScenarioDefinition BuildDefinition()
    {
        ScenarioDefinition definition = new ScenarioDefinition();
        if (!string.IsNullOrEmpty(ScenarioRuntimeState.ActiveFilePath))
        {
            definition.scenarioName =
                System.IO.Path.GetFileNameWithoutExtension(ScenarioRuntimeState.ActiveFilePath);
        }

        foreach (ScenarioObjectMarker marker in placedObjects)
        {
            if (marker == null || marker.Record == null)
            {
                continue;
            }
            marker.CaptureTransform();
            definition.objects.Add(marker.Record.Clone());
        }
        return definition;
    }

    bool ValidateDraft(out string error)
    {
        foreach (ScenarioObjectMarker marker in placedObjects)
        {
            if (marker == null || marker.Record == null)
            {
                continue;
            }
            ScenarioObjectRecord record = marker.Record;
            if (record.kind == ScenarioObjectKind.Player &&
                record.role == TitleSceneController.TrainingRole.None)
            {
                error = "役割が未設定のプレイヤーがあります。プレイヤーを選択して役割を設定してください。";
                return false;
            }
            if (record.kind == ScenarioObjectKind.Customer &&
                record.customerKnowledge == ScenarioCustomerKnowledge.Partial &&
                !record.hasKnownGoalPosition)
            {
                error = "「一部だけゴールを知っている」客のゴール位置が未設定です。";
                return false;
            }
        }
        error = string.Empty;
        return true;
    }

    void SetTool(EditTool tool)
    {
        currentTool = tool;
        selectedObject = null;
        if (propertyPanel != null)
        {
            propertyPanel.SetActive(false);
        }

        switch (tool)
        {
            case EditTool.PlacePlayer:
                SetStatus("プレイヤーを配置する位置をクリックしてください。");
                break;
            case EditTool.PlaceCustomer:
                SetStatus("客を配置する位置をクリックしてください。");
                break;
            case EditTool.PlaceEmployee:
                SetStatus("従業員を配置する位置をクリックしてください。");
                break;
            case EditTool.PlaceFire:
                SetStatus("炎を配置する位置をクリックしてください。");
                break;
            case EditTool.PlaceExtinguisher:
                SetStatus("消火器を配置する位置をクリックしてください。");
                break;
            case EditTool.PlaceTelephone:
                SetStatus("電話機を配置する位置をクリックしてください。");
                break;
            case EditTool.Remove:
                SetStatus("削除するオブジェクトを選択してください");
                break;
            case EditTool.Select:
                SetStatus("配置する種類を選ぶか、設置済みオブジェクトをクリックしてください。");
                break;
        }
    }

    void RefreshInstalledObjects()
    {
        int customers = 0;
        int employees = 0;
        int players = 0;
        int fires = 0;
        int extinguishers = 0;
        int telephones = 0;
        foreach (ScenarioObjectMarker marker in placedObjects)
        {
            if (marker == null || marker.Record == null)
            {
                continue;
            }
            switch (marker.Record.kind)
            {
                case ScenarioObjectKind.Customer: customers++; break;
                case ScenarioObjectKind.Employee: employees++; break;
                case ScenarioObjectKind.Player: players++; break;
                case ScenarioObjectKind.Fire: fires++; break;
                case ScenarioObjectKind.Extinguisher: extinguishers++; break;
                case ScenarioObjectKind.Telephone: telephones++; break;
            }
        }

        if (installedObjectsText != null)
        {
            installedObjectsText.text =
                "客" + customers + "/従業員" + employees + "/プレイヤー" + players +
                "/炎" + fires + "/消火器" + extinguishers + "/電話機" + telephones;
        }
    }

    void ValidateTemplates()
    {
        List<string> missing = new List<string>();
        foreach (ScenarioObjectKind kind in Enum.GetValues(typeof(ScenarioObjectKind)))
        {
            if (!catalog.HasTemplate(kind))
            {
                missing.Add(JapaneseKind(kind));
            }
        }
        if (missing.Count > 0)
        {
            SetStatus("Gameシーンに配置元がないため使用できません: " + string.Join("、", missing));
            Debug.LogError("ScenarioBuildController: missing templates: " + string.Join(", ", missing), this);
        }
    }

    void SetStatus(string message)
    {
        if (objectsText != null)
        {
            objectsText.text = message;
        }
    }

    bool IsPointerOverScenarioUi()
    {
        if (EventSystem.current == null || scenarioPanel == null ||
            !TryGetPointerPosition(out Vector2 pointer))
        {
            return false;
        }

        PointerEventData eventData = new PointerEventData(EventSystem.current)
        {
            position = pointer
        };
        List<RaycastResult> results = new List<RaycastResult>();
        EventSystem.current.RaycastAll(eventData, results);
        foreach (RaycastResult result in results)
        {
            if (result.gameObject != null &&
                result.gameObject.transform.IsChildOf(scenarioPanel.transform))
            {
                return true;
            }
        }
        return false;
    }

    ScenarioObjectMarker FindMarkerAtPointer()
    {
        if (editCamera == null || !TryGetPointerPosition(out Vector2 pointer))
        {
            return null;
        }

        Ray ray = editCamera.ScreenPointToRay(pointer);
        RaycastHit[] hits = Physics.RaycastAll(
            ray, 500f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Collide);
        Array.Sort(hits, (left, right) => left.distance.CompareTo(right.distance));
        foreach (RaycastHit hit in hits)
        {
            ScenarioObjectMarker marker = hit.collider.GetComponentInParent<ScenarioObjectMarker>();
            if (marker != null && placedObjects.Contains(marker))
            {
                return marker;
            }
        }

        ScenarioObjectMarker nearest = null;
        float nearestDistance = 34f;
        foreach (ScenarioObjectMarker marker in placedObjects)
        {
            if (marker == null)
            {
                continue;
            }
            Vector3 screen = editCamera.WorldToScreenPoint(marker.transform.position);
            if (screen.z <= 0f)
            {
                continue;
            }
            float distance = Vector2.Distance(pointer, new Vector2(screen.x, screen.y));
            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                nearest = marker;
            }
        }
        return nearest;
    }

    bool TryGetPointerGroundPosition(out Vector3 position)
    {
        position = default;
        if (editCamera == null || !TryGetPointerPosition(out Vector2 pointer))
        {
            return false;
        }
        Ray ray = editCamera.ScreenPointToRay(pointer);
        Plane plane = new Plane(Vector3.up, new Vector3(0f, catalog.GroundPlaneY, 0f));
        if (!plane.Raycast(ray, out float distance))
        {
            return false;
        }
        position = ray.GetPoint(distance);
        return true;
    }

    bool IsInsidePlacementBounds(Vector3 point)
    {
        Bounds bounds = catalog.PlacementBounds;
        return point.x >= bounds.min.x && point.x <= bounds.max.x &&
               point.z >= bounds.min.z && point.z <= bounds.max.z;
    }

    static bool TryGetPlacementKind(EditTool tool, out ScenarioObjectKind kind)
    {
        switch (tool)
        {
            case EditTool.PlacePlayer: kind = ScenarioObjectKind.Player; return true;
            case EditTool.PlaceCustomer: kind = ScenarioObjectKind.Customer; return true;
            case EditTool.PlaceEmployee: kind = ScenarioObjectKind.Employee; return true;
            case EditTool.PlaceFire: kind = ScenarioObjectKind.Fire; return true;
            case EditTool.PlaceExtinguisher: kind = ScenarioObjectKind.Extinguisher; return true;
            case EditTool.PlaceTelephone: kind = ScenarioObjectKind.Telephone; return true;
            default: kind = default; return false;
        }
    }

    static bool HasEditableProperties(ScenarioObjectKind kind)
    {
        return kind == ScenarioObjectKind.Player ||
               kind == ScenarioObjectKind.Customer ||
               kind == ScenarioObjectKind.Employee ||
               kind == ScenarioObjectKind.Fire;
    }

    void CreateGeneratedGoalsRoot()
    {
        GameObject root = new GameObject("ScenarioEditorGoals");
        SceneManager.MoveGameObjectToScene(root, gameObject.scene);
        generatedGoalsRoot = root.transform;
    }

    void RestoreTimeScale()
    {
        if (!pausedSimulation)
        {
            return;
        }
        Time.timeScale = previousTimeScale;
        pausedSimulation = false;
    }

    static Canvas FindBestCanvas(Scene scene)
    {
        GameObject practice = FindSceneObject(scene, "UIforPractice");
        Canvas preferred = practice != null ? practice.GetComponentInParent<Canvas>(true) : null;
        if (preferred != null)
        {
            return preferred;
        }

        foreach (Canvas canvas in UnityEngine.Object.FindObjectsByType<Canvas>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (canvas.gameObject.scene == scene)
            {
                return canvas;
            }
        }
        return null;
    }

    static Camera FindSceneCamera(Scene scene)
    {
        Camera main = Camera.main;
        if (main != null && main.gameObject.scene == scene)
        {
            return main;
        }
        foreach (Camera camera in UnityEngine.Object.FindObjectsByType<Camera>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (camera.gameObject.scene == scene)
            {
                return camera;
            }
        }
        return null;
    }

    static void HideNormalGameUi(Scene scene)
    {
        string[] names =
        {
            "UIforPractice", "UIforRecon", "UIforResult", "KeypadPanel", "DialogueRoot"
        };
        foreach (string objectName in names)
        {
            GameObject value = FindSceneObject(scene, objectName);
            if (value != null)
            {
                value.SetActive(false);
            }
        }
    }

    Button FindButtonTemplate(Canvas canvas)
    {
        foreach (Button button in canvas.GetComponentsInChildren<Button>(true))
        {
            if (button.GetComponentInChildren<TMP_Text>(true) != null)
            {
                return button;
            }
        }
        return null;
    }

    Button CreateButton(
        Transform parent,
        string objectName,
        string label,
        Vector2 anchoredPosition,
        Vector2 size)
    {
        Button button;
        if (buttonTemplate != null)
        {
            button = Instantiate(buttonTemplate, parent);
            button.gameObject.name = objectName;
            button.gameObject.SetActive(true);
        }
        else
        {
            GameObject buttonObject = CreateUiObject(objectName, parent);
            Image image = buttonObject.AddComponent<Image>();
            image.color = new Color(0.15f, 0.28f, 0.38f, 1f);
            button = buttonObject.AddComponent<Button>();
            TMP_Text labelText = CreateText(
                buttonObject.transform, "Text", Vector2.zero, size, 18f,
                TextAlignmentOptions.Center);
            Stretch(labelText.rectTransform);
        }

        RectTransform rect = button.transform as RectTransform;
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = anchoredPosition;
        rect.sizeDelta = size;
        rect.localScale = Vector3.one;
        SetButtonLabel(button, label);
        return button;
    }

    TMP_Text CreateText(
        Transform parent,
        string objectName,
        Vector2 anchoredPosition,
        Vector2 size,
        float fontSize,
        TextAlignmentOptions alignment)
    {
        GameObject textObject = CreateUiObject(objectName, parent);
        TextMeshProUGUI text = textObject.AddComponent<TextMeshProUGUI>();
        if (textTemplate != null)
        {
            text.font = textTemplate.font;
            text.fontSharedMaterial = textTemplate.fontSharedMaterial;
        }
        text.color = Color.white;
        text.fontSize = fontSize;
        text.alignment = alignment;
        text.textWrappingMode = TextWrappingModes.Normal;
        text.raycastTarget = false;
        RectTransform rect = text.rectTransform;
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = anchoredPosition;
        rect.sizeDelta = size;
        return text;
    }

    static GameObject CreatePanel(string name, Transform parent, Color color)
    {
        GameObject panel = CreateUiObject(name, parent);
        Image image = panel.AddComponent<Image>();
        image.color = color;
        return panel;
    }

    static GameObject CreateUiObject(string name, Transform parent)
    {
        GameObject value = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer));
        value.transform.SetParent(parent, false);
        return value;
    }

    static void Stretch(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        rect.localScale = Vector3.one;
    }

    static void LayoutRect(RectTransform rect, Vector2 anchoredPosition, Vector2 size)
    {
        if (rect == null)
        {
            return;
        }
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = anchoredPosition;
        rect.sizeDelta = size;
        rect.localScale = Vector3.one;
        rect.localRotation = Quaternion.identity;
    }

    static void SetButtonAction(Button button, UnityEngine.Events.UnityAction action)
    {
        button.onClick.RemoveAllListeners();
        button.onClick.AddListener(action);
    }

    static void SetButtonLabel(Button button, string label)
    {
        TMP_Text text = button.GetComponentInChildren<TMP_Text>(true);
        if (text != null)
        {
            text.text = label;
            text.enableAutoSizing = true;
            text.fontSizeMax = 21f;
            text.fontSizeMin = 12f;
        }
    }

    static void ConfigureToolbarText(TMP_Text text, float maximumSize, float minimumSize)
    {
        text.color = Color.white;
        text.alignment = TextAlignmentOptions.TopLeft;
        text.enableAutoSizing = true;
        text.fontSizeMax = maximumSize;
        text.fontSizeMin = minimumSize;
        text.textWrappingMode = TextWrappingModes.Normal;
        text.raycastTarget = false;
    }

    static Button FindButton(Transform root, string objectName)
    {
        Transform child = FindDirectOrNested(root, objectName);
        return child != null ? child.GetComponent<Button>() : null;
    }

    static TMP_Text FindText(Transform root, string objectName)
    {
        Transform child = FindDirectOrNested(root, objectName);
        return child != null ? child.GetComponent<TMP_Text>() : null;
    }

    static Transform FindDirectOrNested(Transform root, string objectName)
    {
        if (root == null)
        {
            return null;
        }
        Transform[] transforms = root.GetComponentsInChildren<Transform>(true);
        foreach (Transform transform in transforms)
        {
            if (transform.name == objectName)
            {
                return transform;
            }
        }
        return null;
    }

    static GameObject FindSceneObject(Scene scene, string objectName)
    {
        foreach (GameObject root in scene.GetRootGameObjects())
        {
            Transform match = FindDirectOrNested(root.transform, objectName);
            if (match != null)
            {
                return match.gameObject;
            }
        }
        return null;
    }

    static string JapaneseKind(ScenarioObjectKind kind)
    {
        switch (kind)
        {
            case ScenarioObjectKind.Customer: return "客";
            case ScenarioObjectKind.Employee: return "従業員";
            case ScenarioObjectKind.Player: return "プレイヤー";
            case ScenarioObjectKind.Fire: return "炎";
            case ScenarioObjectKind.Extinguisher: return "消火器";
            case ScenarioObjectKind.Telephone: return "電話機";
            default: return kind.ToString();
        }
    }

    static string JapaneseRole(TitleSceneController.TrainingRole role)
    {
        switch (role)
        {
            case TitleSceneController.TrainingRole.Report: return "通報・報告";
            case TitleSceneController.TrainingRole.Fireman: return "初期消火";
            case TitleSceneController.TrainingRole.Escort: return "避難誘導";
            default: return "未設定";
        }
    }

    static string JapaneseKnowledge(ScenarioCustomerKnowledge knowledge)
    {
        switch (knowledge)
        {
            case ScenarioCustomerKnowledge.All: return "全て知っている";
            case ScenarioCustomerKnowledge.Partial: return "一部だけ知っている";
            default: return "知らない";
        }
    }

    static string JapaneseFireSpeed(float interval)
    {
        if (interval <= 3f) return "速い";
        if (interval >= 7f) return "遅い";
        return "普通";
    }

    static bool WasLeftClickPressed()
    {
#if ENABLE_INPUT_SYSTEM
        if (Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame)
        {
            return true;
        }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetMouseButtonDown(0);
#else
        return false;
#endif
    }

    static bool TryGetPointerPosition(out Vector2 position)
    {
#if ENABLE_INPUT_SYSTEM
        if (Mouse.current != null)
        {
            position = Mouse.current.position.ReadValue();
            return true;
        }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        position = Input.mousePosition;
        return true;
#else
        position = default;
        return false;
#endif
    }

    static Vector2 ReadPanInput()
    {
        Vector2 result = Vector2.zero;
#if ENABLE_INPUT_SYSTEM
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null)
        {
            if (keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed) result.x -= 1f;
            if (keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed) result.x += 1f;
            if (keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed) result.y -= 1f;
            if (keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed) result.y += 1f;
            return result;
        }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        result.x = Input.GetAxisRaw("Horizontal");
        result.y = Input.GetAxisRaw("Vertical");
#endif
        return result;
    }

    static float ReadScrollInput()
    {
#if ENABLE_INPUT_SYSTEM
        if (Mouse.current != null)
        {
            return Mouse.current.scroll.ReadValue().y / 120f;
        }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        return Input.mouseScrollDelta.y;
#else
        return 0f;
#endif
    }
}
