using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;

public sealed class ScenarioObjectMarker : MonoBehaviour
{
    public ScenarioObjectRecord Record { get; private set; }
    public GameObject GoalIndicator { get; set; }

    public void Initialize(ScenarioObjectRecord record)
    {
        Record = record;
    }

    public void CaptureTransform()
    {
        if (Record == null)
        {
            return;
        }

        Record.position = new ScenarioVector3(transform.position);
        Record.eulerAngles = new ScenarioVector3(transform.eulerAngles);
    }
}

/// <summary>
/// Game シーン内に既に置かれている実物を、シナリオ用複製元として収集する。
/// </summary>
public sealed class ScenarioSceneCatalog
{
    const float FloorProbeHeight = 0.5f;

    readonly Dictionary<ScenarioObjectKind, GameObject> templates =
        new Dictionary<ScenarioObjectKind, GameObject>();
    readonly HashSet<GameObject> originalObjects = new HashSet<GameObject>();
    readonly List<Vector3> boundsSamples = new List<Vector3>();

    public Scene Scene { get; private set; }
    public Bounds PlacementBounds { get; private set; }
    public float GroundPlaneY { get; private set; }
    public GameObject PlayerTemplate => GetTemplate(ScenarioObjectKind.Player);

    public static ScenarioSceneCatalog Capture(Scene scene)
    {
        ScenarioSceneCatalog catalog = new ScenarioSceneCatalog { Scene = scene };
        catalog.CaptureComponents();
        catalog.CalculatePlacementBounds();
        return catalog;
    }

    public GameObject GetTemplate(ScenarioObjectKind kind)
    {
        templates.TryGetValue(kind, out GameObject template);
        return template;
    }

    public bool HasTemplate(ScenarioObjectKind kind)
    {
        return GetTemplate(kind) != null;
    }

    /// <summary>
    /// Opens the authored building for the top-down scenario editor. This only
    /// changes the loaded scene instance, so normal training scenes retain their
    /// ceiling and its collision.
    /// </summary>
    public void HideCeilingsForScenarioEditing()
    {
        foreach (Transform transform in
                 UnityEngine.Object.FindObjectsByType<Transform>(
                     FindObjectsInactive.Include))
        {
            if (transform.gameObject.scene != Scene || !IsCeilingName(transform.name))
            {
                continue;
            }

            // Disabling the hierarchy removes both rendering and collision. Do
            // not process nested ceiling meshes after their parent is disabled.
            Transform parent = transform.parent;
            bool hasCeilingParent = false;
            while (parent != null)
            {
                if (IsCeilingName(parent.name))
                {
                    hasCeilingParent = true;
                    break;
                }
                parent = parent.parent;
            }

            if (!hasCeilingParent)
            {
                transform.gameObject.SetActive(false);
            }
        }
    }

    static bool IsCeilingName(string objectName)
    {
        if (string.IsNullOrWhiteSpace(objectName))
        {
            return false;
        }

        string normalized = objectName.Trim();
        return normalized.StartsWith("Ceiling", StringComparison.OrdinalIgnoreCase) ||
               normalized.StartsWith("Roof", StringComparison.OrdinalIgnoreCase) ||
               normalized.StartsWith("天井", StringComparison.Ordinal);
    }

    public float GetTemplateHeight(ScenarioObjectKind kind)
    {
        // Scenario objects are all authored from floor level. Spawn performs the
        // final renderer-bottom correction against the real floor collider.
        return GroundPlaneY;
    }

    public void DisableOriginals(bool keepPlayer)
    {
        foreach (GameObject original in originalObjects)
        {
            if (original == null || (keepPlayer && original == PlayerTemplate))
            {
                continue;
            }
            original.SetActive(false);
        }
    }

    public GameObject Spawn(
        ScenarioObjectRecord record,
        bool editorPreview,
        Transform generatedGoalRoot = null)
    {
        if (record == null)
        {
            return null;
        }

        GameObject template = GetTemplate(record.kind);
        if (template == null)
        {
            Debug.LogError("シナリオ配置用の複製元がありません: " + record.kind);
            return null;
        }

        GameObject instance = UnityEngine.Object.Instantiate(template);
        instance.name = "Scenario_" + record.kind + "_" + record.id;
        if (instance.scene != Scene)
        {
            SceneManager.MoveGameObjectToScene(instance, Scene);
        }

        instance.transform.SetPositionAndRotation(
            record.position.ToVector3(),
            Quaternion.Euler(record.eulerAngles.ToVector3()));

        ScenarioObjectMarker marker = instance.GetComponent<ScenarioObjectMarker>();
        if (marker == null)
        {
            marker = instance.AddComponent<ScenarioObjectMarker>();
        }
        marker.Initialize(record);

        ConfigureInstance(instance, record, marker, generatedGoalRoot);
        if (editorPreview)
        {
            PrepareEditorPreview(instance);
        }
        PlaceOnFloor(instance);
        EnsureClickableCollider(instance);
        instance.SetActive(true);
        return instance;
    }

    /// <summary>
    /// 見た目の底面がその地点の床に接する高さへ置き直す。
    /// 複製元や古いシナリオに保存された高さに依存せず、全種類を床置きにする。
    /// </summary>
    void PlaceOnFloor(GameObject instance)
    {
        Vector3 position = instance.transform.position;
        float bottomOffset = 0f;
        if (TryGetWorldRenderBounds(instance, out Bounds bounds))
        {
            bottomOffset = position.y - bounds.min.y;
        }

        position.y = FindFloorHeight(position, instance.transform) + bottomOffset;
        instance.transform.position = position;
    }

    static bool TryGetWorldRenderBounds(GameObject instance, out Bounds worldBounds)
    {
        worldBounds = default;
        bool hasBounds = false;
        foreach (Renderer renderer in instance.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer is ParticleSystemRenderer || renderer is LineRenderer ||
                renderer is TrailRenderer)
            {
                continue;
            }

            Bounds localBounds = renderer.localBounds;
            Vector3 min = localBounds.min;
            Vector3 max = localBounds.max;
            for (int x = 0; x < 2; x++)
            {
                for (int y = 0; y < 2; y++)
                {
                    for (int z = 0; z < 2; z++)
                    {
                        Vector3 localCorner = new Vector3(
                            x == 0 ? min.x : max.x,
                            y == 0 ? min.y : max.y,
                            z == 0 ? min.z : max.z);
                        Vector3 worldCorner = renderer.transform.TransformPoint(localCorner);
                        if (hasBounds)
                        {
                            worldBounds.Encapsulate(worldCorner);
                        }
                        else
                        {
                            worldBounds = new Bounds(worldCorner, Vector3.zero);
                            hasBounds = true;
                        }
                    }
                }
            }
        }
        return hasBounds;
    }

    /// <summary>配置面（GroundPlaneY）付近で、実際の床の表面の高さを探す。</summary>
    float FindFloorHeight(Vector3 point, Transform ignoredRoot)
    {
        Vector3 origin = new Vector3(point.x, GroundPlaneY + FloorProbeHeight, point.z);
        RaycastHit[] hits = Physics.RaycastAll(
            origin, Vector3.down, FloorProbeHeight * 2f,
            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        Array.Sort(hits, (left, right) => left.distance.CompareTo(right.distance));
        foreach (RaycastHit hit in hits)
        {
            Transform hitTransform = hit.collider.transform;
            if (hitTransform.IsChildOf(ignoredRoot) ||
                hit.collider is CharacterController ||
                hit.collider.GetComponentInParent<ScenarioObjectMarker>() != null)
            {
                continue;
            }
            return hit.point.y;
        }
        return GroundPlaneY;
    }

    public static EmployeeAgentMove.EmployeeBehavior ToEmployeeBehavior(
        TitleSceneController.TrainingRole role)
    {
        switch (role)
        {
            case TitleSceneController.TrainingRole.Report:
                return EmployeeAgentMove.EmployeeBehavior.EmergencyCallMode;
            case TitleSceneController.TrainingRole.Fireman:
                return EmployeeAgentMove.EmployeeBehavior.FireFighterMode;
            case TitleSceneController.TrainingRole.Escort:
            default:
                return EmployeeAgentMove.EmployeeBehavior.LeadGroup;
        }
    }

    public static void ConfigureInstance(
        GameObject instance,
        ScenarioObjectRecord record,
        ScenarioObjectMarker marker,
        Transform generatedGoalRoot)
    {
        CustomerAgentMove[] customers = instance.GetComponentsInChildren<CustomerAgentMove>(true);
        foreach (CustomerAgentMove customer in customers)
        {
            customer.stayInPlaceUntilInstructed =
                record.customerWaitMode == ScenarioCustomerWaitMode.StayInPlace;

            switch (record.customerKnowledge)
            {
                case ScenarioCustomerKnowledge.None:
                    customer.knowledgeMode = CustomerAgentMove.KnowledgeMode.NoneKnownSearch;
                    customer.findGoalsByTagOnStart = false;
                    customer.knownGoalsManual = Array.Empty<Transform>();
                    customer.autoPickRandomSubset = false;
                    break;
                case ScenarioCustomerKnowledge.Partial:
                    customer.knowledgeMode = CustomerAgentMove.KnowledgeMode.PartialKnown;
                    customer.findGoalsByTagOnStart = false;
                    customer.autoPickRandomSubset = false;
                    if (record.hasKnownGoalPosition)
                    {
                        Transform goal = CreateKnownGoal(record, generatedGoalRoot);
                        customer.knownGoalsManual = new[] { goal };
                        if (marker != null && goal != null)
                        {
                            marker.GoalIndicator = goal.gameObject;
                        }
                    }
                    else
                    {
                        customer.knownGoalsManual = Array.Empty<Transform>();
                    }
                    break;
                case ScenarioCustomerKnowledge.All:
                default:
                    customer.knowledgeMode = CustomerAgentMove.KnowledgeMode.AllKnown;
                    customer.findGoalsByTagOnStart = true;
                    customer.knownGoalsManual = Array.Empty<Transform>();
                    customer.autoPickRandomSubset = false;
                    break;
            }
        }

        EmployeeAgentMove[] employees = instance.GetComponentsInChildren<EmployeeAgentMove>(true);
        foreach (EmployeeAgentMove employee in employees)
        {
            employee.behaviorMode = ToEmployeeBehavior(record.role);
        }

        FireSpreadController[] fires = instance.GetComponentsInChildren<FireSpreadController>(true);
        foreach (FireSpreadController fire in fires)
        {
            fire.spreadInterval = Mathf.Max(0.1f, record.fireSpreadInterval);
            fire.SpreadEnabled = record.fireSpreadMode != ScenarioFireSpreadMode.None;
        }
    }

    public static void PrepareEditorPreview(GameObject instance)
    {
        foreach (NavMeshAgent agent in instance.GetComponentsInChildren<NavMeshAgent>(true))
        {
            agent.enabled = false;
        }
        foreach (CharacterController controller in instance.GetComponentsInChildren<CharacterController>(true))
        {
            controller.enabled = false;
        }
        foreach (Rigidbody body in instance.GetComponentsInChildren<Rigidbody>(true))
        {
            body.isKinematic = true;
            body.useGravity = false;
        }
        foreach (Animator animator in instance.GetComponentsInChildren<Animator>(true))
        {
            animator.enabled = false;
        }
        foreach (AudioSource audioSource in instance.GetComponentsInChildren<AudioSource>(true))
        {
            audioSource.enabled = false;
        }
        foreach (Camera camera in instance.GetComponentsInChildren<Camera>(true))
        {
            camera.enabled = false;
        }
        foreach (AudioListener listener in instance.GetComponentsInChildren<AudioListener>(true))
        {
            listener.enabled = false;
        }

        DisableBehaviours<CustomerAgentMove>(instance);
        DisableBehaviours<EmployeeAgentMove>(instance);
        DisableBehaviours<PlayerMovement>(instance);
        DisableBehaviours<MouseLook>(instance);
        DisableBehaviours<PlayerExtinguisherController>(instance);
        DisableBehaviours<PlayerCustomerCommand>(instance);
        DisableBehaviours<PhoneInteractor>(instance);
        DisableBehaviours<FireSpreadController>(instance);
    }

    static void DisableBehaviours<T>(GameObject instance) where T : Behaviour
    {
        foreach (T behaviour in instance.GetComponentsInChildren<T>(true))
        {
            behaviour.enabled = false;
        }
    }

    static Transform CreateKnownGoal(ScenarioObjectRecord record, Transform root)
    {
        GameObject goalObject = new GameObject("KnownGoal_" + record.id);
        if (root != null)
        {
            goalObject.transform.SetParent(root, false);
        }
        goalObject.transform.position = record.knownGoalPosition.ToVector3();
        return goalObject.transform;
    }

    static void EnsureClickableCollider(GameObject instance)
    {
        Collider[] existingColliders = instance.GetComponentsInChildren<Collider>(true);
        foreach (Collider existing in existingColliders)
        {
            if (existing.enabled)
            {
                return;
            }
        }

        Renderer[] renderers = instance.GetComponentsInChildren<Renderer>(true);
        BoxCollider collider = instance.AddComponent<BoxCollider>();
        if (renderers.Length == 0)
        {
            collider.center = Vector3.up;
            collider.size = new Vector3(1f, 2f, 1f);
            return;
        }

        Bounds bounds = renderers[0].bounds;
        for (int index = 1; index < renderers.Length; index++)
        {
            bounds.Encapsulate(renderers[index].bounds);
        }

        Vector3 localMin = instance.transform.InverseTransformPoint(bounds.min);
        Vector3 localMax = instance.transform.InverseTransformPoint(bounds.max);
        collider.center = (localMin + localMax) * 0.5f;
        collider.size = new Vector3(
            Mathf.Max(0.25f, Mathf.Abs(localMax.x - localMin.x)),
            Mathf.Max(0.25f, Mathf.Abs(localMax.y - localMin.y)),
            Mathf.Max(0.25f, Mathf.Abs(localMax.z - localMin.z)));
    }

    void CaptureComponents()
    {
        GameObject player = FindPlayerObject(Scene);
        AddTemplate(ScenarioObjectKind.Player, player);

        foreach (CustomerAgentMove customer in
                 UnityEngine.Object.FindObjectsByType<CustomerAgentMove>(
                     FindObjectsInactive.Include))
        {
            if (IsUsableSceneObject(customer.gameObject))
            {
                AddOriginal(ScenarioObjectKind.Customer, customer.gameObject);
            }
        }

        foreach (EmployeeAgentMove employee in
                 UnityEngine.Object.FindObjectsByType<EmployeeAgentMove>(
                     FindObjectsInactive.Include))
        {
            if (IsUsableSceneObject(employee.gameObject))
            {
                AddOriginal(ScenarioObjectKind.Employee, employee.gameObject);
            }
        }

        foreach (FireExtinguishable fire in
                 UnityEngine.Object.FindObjectsByType<FireExtinguishable>(
                     FindObjectsInactive.Include))
        {
            if (IsUsableSceneObject(fire.gameObject))
            {
                AddOriginal(ScenarioObjectKind.Fire, fire.gameObject);
            }
        }

        foreach (PhoneInteractor phone in
                 UnityEngine.Object.FindObjectsByType<PhoneInteractor>(
                     FindObjectsInactive.Include))
        {
            if (IsUsableSceneObject(phone.gameObject))
            {
                AddOriginal(ScenarioObjectKind.Telephone, phone.gameObject);
            }
        }

        foreach (Transform transform in
                 UnityEngine.Object.FindObjectsByType<Transform>(
                     FindObjectsInactive.Include))
        {
            if (!IsUsableSceneObject(transform.gameObject) ||
                transform.GetComponentInParent<Canvas>(true) != null ||
                IsUnderPlayer(transform))
            {
                continue;
            }

            string normalized = transform.name.ToLowerInvariant().Replace(" ", "_");
            bool nameMatches = normalized == "fire_extinguisher" ||
                               normalized.StartsWith("fire_extinguisher_(") ||
                               normalized.StartsWith("fire_extinguisher (") ||
                               normalized == "extinguisher";
            bool tagged = false;
            try
            {
                tagged = transform.CompareTag("Extinguisher");
            }
            catch (UnityException)
            {
                // The tag is optional in older versions of the scene.
            }

            if (nameMatches || tagged)
            {
                // The animated FBX has a child named "fire_extinguisher" below
                // the tagged wrapper. FindObjectsByType has no stable hierarchy
                // order, so using the matching child directly can strip the
                // wrapper's collider and ExtinguisherAnimationController from
                // scenario-created copies. Always register the resolved root.
                GameObject extinguisherRoot =
                    PlayerExtinguisherController.ResolveExtinguisherRoot(transform);
                if (extinguisherRoot != null &&
                    IsUsableSceneObject(extinguisherRoot) &&
                    extinguisherRoot.GetComponentInParent<Canvas>(true) == null &&
                    !IsUnderPlayer(extinguisherRoot.transform))
                {
                    AddOriginal(ScenarioObjectKind.Extinguisher, extinguisherRoot);
                }
            }
        }

        GroundPlaneY = player != null ? player.transform.position.y : 0f;
    }

    void AddTemplate(ScenarioObjectKind kind, GameObject value)
    {
        if (value == null)
        {
            return;
        }
        if (!templates.ContainsKey(kind))
        {
            templates.Add(kind, value);
        }
        originalObjects.Add(value);
        boundsSamples.Add(value.transform.position);
    }

    void AddOriginal(ScenarioObjectKind kind, GameObject value)
    {
        if (value == null || value.GetComponentInParent<ScenarioObjectMarker>(true) != null)
        {
            return;
        }
        AddTemplate(kind, value);
    }

    bool IsUsableSceneObject(GameObject value)
    {
        return value != null && value.scene == Scene &&
               value.GetComponentInParent<ScenarioObjectMarker>(true) == null;
    }

    static bool IsUnderPlayer(Transform value)
    {
        Transform current = value;
        while (current != null)
        {
            if (current.name == "Player")
            {
                return true;
            }
            current = current.parent;
        }
        return false;
    }

    void CalculatePlacementBounds()
    {
        float exitHeightTotal = 0f;
        int exitHeightCount = 0;
        foreach (Transform transform in
                 UnityEngine.Object.FindObjectsByType<Transform>(
                     FindObjectsInactive.Include))
        {
            if (transform.gameObject.scene == Scene && transform.CompareTag("Exit"))
            {
                boundsSamples.Add(transform.position);
                exitHeightTotal += transform.position.y;
                exitHeightCount++;
            }
        }

        if (exitHeightCount > 0)
        {
            GroundPlaneY = exitHeightTotal / exitHeightCount;
        }

        if (boundsSamples.Count == 0)
        {
            PlacementBounds = new Bounds(Vector3.zero, new Vector3(40f, 1f, 40f));
            return;
        }

        Bounds bounds = new Bounds(boundsSamples[0], Vector3.zero);
        for (int index = 1; index < boundsSamples.Count; index++)
        {
            Vector3 sample = boundsSamples[index];
            if (Mathf.Abs(sample.x) < 5000f && Mathf.Abs(sample.z) < 5000f)
            {
                bounds.Encapsulate(sample);
            }
        }

        Vector3 size = bounds.size;
        size.x = Mathf.Max(25f, size.x + 16f);
        size.y = Mathf.Max(1f, size.y);
        size.z = Mathf.Max(25f, size.z + 16f);
        bounds.size = size;
        PlacementBounds = bounds;
    }

    static GameObject FindNamedObject(Scene scene, string objectName)
    {
        foreach (GameObject root in scene.GetRootGameObjects())
        {
            Transform[] transforms = root.GetComponentsInChildren<Transform>(true);
            foreach (Transform transform in transforms)
            {
                if (transform.name == objectName)
                {
                    return transform.gameObject;
                }
            }
        }
        return null;
    }

    public static GameObject FindPlayerObject(Scene scene)
    {
        // Prefer the authored local-player root. Remote multiplayer avatars are
        // cloned from this object and still contain a disabled PlayerMovement,
        // so a component-first search can otherwise return a RemotePlayer_* clone.
        foreach (GameObject root in scene.GetRootGameObjects())
        {
            if (root.name == "Player" && root.GetComponent<RectTransform>() == null)
            {
                return root;
            }
        }

        foreach (PlayerMovement movement in
                 UnityEngine.Object.FindObjectsByType<PlayerMovement>(
                     FindObjectsInactive.Include))
        {
            if (movement.gameObject.scene != scene)
            {
                continue;
            }

            Transform hierarchyRoot = movement.transform.root;
            if (hierarchyRoot.name.StartsWith("RemotePlayer_", StringComparison.Ordinal))
            {
                continue;
            }

            Transform current = movement.transform;
            while (current.parent != null && current.name != "Player")
            {
                current = current.parent;
            }
            return current.gameObject;
        }

        return FindNamedObject(scene, "Player");
    }
}

/// <summary>
/// 保存済みシナリオを Practice 開始直前に実体化する。
/// </summary>
public static class ScenarioPracticeLoader
{
    const string GameSceneName = "Game";
    static SceneHandle appliedSceneHandle = SceneHandle.None;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Reset()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        appliedSceneHandle = SceneHandle.None;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Register()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        ApplyIfNeeded(scene);
    }

    public static void ApplyIfNeeded(Scene scene)
    {
        if (!scene.IsValid() || scene.name != GameSceneName ||
            appliedSceneHandle == scene.handle ||
            TitleSceneController.SelectedGameMode != TitleSceneController.GameMode.Practice ||
            !ScenarioRuntimeState.HasActiveScenario)
        {
            return;
        }

        ScenarioDefinition scenario = ScenarioRuntimeState.GetActiveCopy();
        if (scenario == null)
        {
            return;
        }

        ScenarioSceneCatalog catalog = ScenarioSceneCatalog.Capture(scene);
        catalog.DisableOriginals(true);

        GameObject goalsObject = new GameObject("ScenarioRuntimeGoals");
        SceneManager.MoveGameObjectToScene(goalsObject, scene);

        ScenarioObjectRecord selectedPlayer = SelectPlayerRecord(scenario.objects);
        GameObject player = catalog.PlayerTemplate;
        if (player != null && selectedPlayer != null)
        {
            ApplyPlayerStart(player, selectedPlayer);
        }

        bool singlePlayer =
            TitleSceneController.SelectedMultiplayerRole ==
            TitleSceneController.MultiplayerRole.None;

        foreach (ScenarioObjectRecord record in scenario.objects)
        {
            if (record == null)
            {
                continue;
            }

            if (record.kind == ScenarioObjectKind.Player)
            {
                if (ReferenceEquals(record, selectedPlayer) || !singlePlayer)
                {
                    continue;
                }

                ScenarioObjectRecord employeeRecord = record.Clone();
                employeeRecord.kind = ScenarioObjectKind.Employee;
                catalog.Spawn(employeeRecord, false, goalsObject.transform);
                continue;
            }

            catalog.Spawn(record, false, goalsObject.transform);
        }

        appliedSceneHandle = scene.handle;
        Debug.Log(
            "シナリオを Practice に適用しました: " + scenario.scenarioName +
            " (" + scenario.objects.Count + " objects)");
    }

    static void ApplyPlayerStart(GameObject player, ScenarioObjectRecord record)
    {
        CharacterController[] controllers =
            player.GetComponentsInChildren<CharacterController>(true);
        bool[] enabledStates = new bool[controllers.Length];
        for (int index = 0; index < controllers.Length; index++)
        {
            enabledStates[index] = controllers[index].enabled;
            controllers[index].enabled = false;
        }

        player.transform.SetPositionAndRotation(
            record.position.ToVector3(),
            Quaternion.Euler(record.eulerAngles.ToVector3()));
        Physics.SyncTransforms();

        for (int index = 0; index < controllers.Length; index++)
        {
            controllers[index].enabled = enabledStates[index];
        }
    }

    static ScenarioObjectRecord SelectPlayerRecord(List<ScenarioObjectRecord> records)
    {
        if (records == null)
        {
            return null;
        }

        ScenarioObjectRecord first = null;
        foreach (ScenarioObjectRecord record in records)
        {
            if (record == null || record.kind != ScenarioObjectKind.Player)
            {
                continue;
            }

            if (first == null)
            {
                first = record;
            }
            if (record.role == TitleSceneController.SelectedRole)
            {
                return record;
            }
        }
        return first;
    }
}
