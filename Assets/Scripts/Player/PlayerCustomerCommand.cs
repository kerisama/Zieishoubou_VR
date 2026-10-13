using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

public class PlayerCustomerCommand : MonoBehaviour
{
    const string ReporterFireWarningSuffix =
        "で火災が発生しています。落ち着いて従業員の指示に従ってください。";

    public static string ReporterFireWarningMessage
    {
        get
        {
            string location = TrainingCommunicationState.ReporterFireLocation;
            if (string.IsNullOrWhiteSpace(location) || location == "不明")
            {
                // 日本語フォントに「〇」（U+3007）が無く □ になるので、「○」（U+25CB）を使う。
                location = "○○";
            }
            return location + ReporterFireWarningSuffix;
        }
    }

    public Camera aimCamera;
    public float commandRadius = 5f;
    public KeyCode commandKey = KeyCode.E;
    public KeyCode leadKey = KeyCode.Q;
    public Color crosshairColor = Color.white;
    public float crosshairLength = 10f;
    public float crosshairGap = 4f;
    public float crosshairThickness = 2f;
    public Color commandDirectionColor = Color.green;
    public Color leadDirectionColor = Color.cyan;
    public float commandIndicatorLength = 5f;
    public float commandIndicatorDuration = 0.6f;
    public float commandIndicatorWidth = 0.08f;

    LineRenderer commandIndicator;
    float commandIndicatorEndTime;
    bool isLeading;
    public bool HasReceivedFireAlert { get; private set; }

    void Awake()
    {
        if (aimCamera == null)
        {
            aimCamera = GetComponentInChildren<Camera>();
        }

        if (aimCamera == null)
        {
            aimCamera = Camera.main;
        }
    }

    void Update()
    {
        if (WasCommandPressed())
        {
            SendCustomerCommand();
        }

        if (WasLeadPressed())
        {
            LeadNearbyCustomers();
        }

        UpdateCommandIndicator();
    }

    public void OnEmployeeFireAlert(EmployeeAgentMove caller)
    {
        HasReceivedFireAlert = true;
        OfficialTrainingSessionTracker.TryRecordFireAlertReceived(transform);
        string callerName = caller != null ? caller.name : "従業員";
        Debug.Log($"プレイヤーが{callerName}から火災発生の連絡を受けました", this);
    }

    void SendCustomerCommand()
    {
        if (!TryGetCommandDirection(out Vector3 indicatorStart, out Vector3 aimDirection))
        {
            return;
        }

        int nearbyCustomers = CountNearbyCustomers();
        int affectedCustomers;
        if (GameMultiplayerController.TrySubmitCustomerCommand(aimDirection, false))
        {
            affectedCustomers = nearbyCustomers;
        }
        else
        {
            affectedCustomers = SendCommandToNearbyCustomers(aimDirection);
        }
        OfficialTrainingSessionTracker.TryRecordCustomerGuidance(
            transform,
            nearbyCustomers,
            affectedCustomers,
            aimDirection);
        LogReporterFireWarning(nearbyCustomers);
        ShowCommandIndicator(indicatorStart, aimDirection);
    }

    /// <summary>
    /// 客を向かわせる方向。VR では右手で示した方向（右肩から右手へ。指示線は右手から出す）、
    /// デスクトップや右手を追跡できないときは視線の方向。
    /// </summary>
    bool TryGetCommandDirection(out Vector3 indicatorStart, out Vector3 aimDirection)
    {
        VRPlayerRig rig = VRInput.IsActive ? GetComponent<VRPlayerRig>() : null;
        if (rig != null && rig.TryGetRightHandPointing(out indicatorStart, out aimDirection))
        {
            return true;
        }

        indicatorStart = transform.position + Vector3.up * 0.2f;
        aimDirection = Vector3.zero;
        if (aimCamera == null)
        {
            return false;
        }

        aimDirection = aimCamera.transform.forward;
        aimDirection.y = 0f;

        if (aimDirection.sqrMagnitude <= 0.001f)
        {
            aimDirection = transform.forward;
            aimDirection.y = 0f;
        }

        return true;
    }

    int SendCommandToNearbyCustomers(Vector3 aimDirection)
    {
        CustomerAgentMove[] customerActions = FindObjectsByType<CustomerAgentMove>();
        int affectedCustomers = 0;

        foreach (CustomerAgentMove action in customerActions)
        {
            if (action == null)
            {
                continue;
            }

            float distance = Vector3.Distance(transform.position, action.transform.position);

            if (distance <= commandRadius)
            {
                if (action.MoveInDirection(aimDirection)) affectedCustomers++;
            }
        }

        return affectedCustomers;
    }

    void LeadNearbyCustomers()
    {
        Vector3 leadDirection = transform.forward;
        leadDirection.y = 0f;
        if (GameMultiplayerController.TrySubmitCustomerCommand(leadDirection, true))
        {
            int nearbyCustomerCount = CountNearbyCustomers();
            OfficialTrainingSessionTracker.TryRecordCustomerGuidance(
                transform,
                nearbyCustomerCount,
                nearbyCustomerCount,
                leadDirection);
            LogReporterFireWarning(nearbyCustomerCount);
            ShowLeadIndicator();
            return;
        }

        CustomerAgentMove[] customerActions = FindObjectsByType<CustomerAgentMove>();

        if (isLeading)
        {
            StopLeadingFollowers(customerActions);
            isLeading = false;
            return;
        }

        CustomerAgentMove[] nearbyCustomers = GetNearbyCustomers(customerActions);

        if (nearbyCustomers.Length == 0)
        {
            return;
        }

        int affectedCustomers = StartLeadingCustomers(nearbyCustomers);
        OfficialTrainingSessionTracker.TryRecordCustomerGuidance(
            transform,
            nearbyCustomers.Length,
            affectedCustomers,
            leadDirection);
        LogReporterFireWarning(nearbyCustomers.Length);
        ShowLeadIndicator();
    }

    void LogReporterFireWarning(int notifiedCustomers)
    {
        if (notifiedCustomers <= 0 ||
            TitleSceneController.SelectedRole != TitleSceneController.TrainingRole.Report)
        {
            return;
        }

        Debug.Log("【通報係→客】" + ReporterFireWarningMessage, this);
    }

    int CountNearbyCustomers()
    {
        CustomerAgentMove[] customers = FindObjectsByType<CustomerAgentMove>();
        int count = 0;
        for (int i = 0; i < customers.Length; i++)
        {
            if (IsCustomerInCommandRange(customers[i])) count++;
        }
        return count;
    }

    CustomerAgentMove[] GetNearbyCustomers(CustomerAgentMove[] customerActions)
    {
        int nearbyCount = 0;

        foreach (CustomerAgentMove action in customerActions)
        {
            if (IsCustomerInCommandRange(action))
            {
                nearbyCount++;
            }
        }

        CustomerAgentMove[] nearbyCustomers = new CustomerAgentMove[nearbyCount];
        int index = 0;

        foreach (CustomerAgentMove action in customerActions)
        {
            if (IsCustomerInCommandRange(action))
            {
                nearbyCustomers[index] = action;
                index++;
            }
        }

        return nearbyCustomers;
    }

    bool IsCustomerInCommandRange(CustomerAgentMove action)
    {
        // マルチプレイのクライアントでは客の制御がホスト側にあるため
        // CustomerAgentMove が無効化されている。ここで弾くと指示人数が
        // 常に0人になり、誘導の記録も火災案内も行われなくなる。
        if (action == null || !action.CanReceiveInstruction)
        {
            return false;
        }

        float distance = Vector3.Distance(transform.position, action.transform.position);
        return distance <= commandRadius;
    }

    int StartLeadingCustomers(CustomerAgentMove[] customers)
    {
        int followSlot = 0;

        foreach (CustomerAgentMove action in customers)
        {
            if (action != null && action.FollowTarget(transform, followSlot))
            {
                followSlot++;
            }
        }

        isLeading = followSlot > 0;
        return followSlot;
    }

    void StopLeadingFollowers(CustomerAgentMove[] customers)
    {
        foreach (CustomerAgentMove action in customers)
        {
            if (action != null && action.IsFollowing(transform))
            {
                action.StopFollowing();
            }
        }
    }

    void ShowLeadIndicator()
    {
        if (commandIndicator == null)
        {
            CreateCommandIndicator();
        }

        Vector3 start = transform.position + Vector3.up * 0.2f;
        Vector3 end = start - transform.forward.normalized * commandIndicatorLength;

        commandIndicator.startColor = leadDirectionColor;
        commandIndicator.endColor = leadDirectionColor;

        if (commandIndicator.material != null)
        {
            commandIndicator.material.color = leadDirectionColor;
            commandIndicator.material.SetColor("_EmissionColor", leadDirectionColor);
        }

        commandIndicator.SetPosition(0, start);
        commandIndicator.SetPosition(1, end);
        commandIndicator.enabled = true;
        commandIndicatorEndTime = Time.time + commandIndicatorDuration;
    }

    void ShowCommandIndicator(Vector3 start, Vector3 aimDirection)
    {
        if (commandIndicator == null)
        {
            CreateCommandIndicator();
        }

        Vector3 end = start + aimDirection.normalized * commandIndicatorLength;

        commandIndicator.startColor = commandDirectionColor;
        commandIndicator.endColor = commandDirectionColor;

        if (commandIndicator.material != null)
        {
            commandIndicator.material.color = commandDirectionColor;
            commandIndicator.material.SetColor("_EmissionColor", commandDirectionColor);
        }

        commandIndicator.SetPosition(0, start);
        commandIndicator.SetPosition(1, end);
        commandIndicator.enabled = true;
        commandIndicatorEndTime = Time.time + commandIndicatorDuration;
    }

    void UpdateCommandIndicator()
    {
        if (commandIndicator != null && commandIndicator.enabled && Time.time >= commandIndicatorEndTime)
        {
            commandIndicator.enabled = false;
        }
    }

    void CreateCommandIndicator()
    {
        GameObject indicatorObject = new GameObject("Command Direction Indicator");
        indicatorObject.transform.SetParent(transform);

        commandIndicator = indicatorObject.AddComponent<LineRenderer>();
        commandIndicator.positionCount = 2;
        commandIndicator.useWorldSpace = true;
        commandIndicator.startWidth = commandIndicatorWidth;
        commandIndicator.endWidth = commandIndicatorWidth;
        commandIndicator.startColor = commandDirectionColor;
        commandIndicator.endColor = commandDirectionColor;
        commandIndicator.enabled = false;

        Shader shader = Shader.Find("Unlit/Color");
        if (shader == null)
        {
            shader = Shader.Find("Sprites/Default");
        }

        if (shader != null)
        {
            commandIndicator.material = new Material(shader);
            commandIndicator.material.color = commandDirectionColor;
            commandIndicator.material.EnableKeyword("_EMISSION");
            commandIndicator.material.SetColor("_EmissionColor", commandDirectionColor);
        }
    }

    bool WasCommandPressed()
    {
        // A は UI の決定にも使うので、UI を操作できる間は客への指示にしない。
        if (VRInput.IsActive)
        {
            return VRInput.APressedThisFrame &&
                   !VRInput.IsPointerOverInteractiveUI &&
                   !VRUINavigator.HasNavigableUI;
        }

#if ENABLE_INPUT_SYSTEM
        if (Keyboard.current != null)
        {
            return Keyboard.current.eKey.wasPressedThisFrame;
        }
#endif

#if ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetKeyDown(commandKey);
#else
        return false;
#endif
    }

    bool WasLeadPressed()
    {
        if (VRInput.BPressedThisFrame)
        {
            return true;
        }

#if ENABLE_INPUT_SYSTEM
        if (Keyboard.current != null)
        {
            return Keyboard.current.qKey.wasPressedThisFrame;
        }
#endif

#if ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetKeyDown(leadKey);
#else
        return false;
#endif
    }

    void OnGUI()
    {
        if (VRInput.IsActive)
        {
            return;
        }

        DrawCrosshair();
    }

    void DrawCrosshair()
    {
        Color previousColor = GUI.color;
        GUI.color = crosshairColor;

        float centerX = Screen.width * 0.5f;
        float centerY = Screen.height * 0.5f;

        GUI.DrawTexture(new Rect(centerX - crosshairGap - crosshairLength, centerY - crosshairThickness * 0.5f, crosshairLength, crosshairThickness), Texture2D.whiteTexture);
        GUI.DrawTexture(new Rect(centerX + crosshairGap, centerY - crosshairThickness * 0.5f, crosshairLength, crosshairThickness), Texture2D.whiteTexture);
        GUI.DrawTexture(new Rect(centerX - crosshairThickness * 0.5f, centerY - crosshairGap - crosshairLength, crosshairThickness, crosshairLength), Texture2D.whiteTexture);
        GUI.DrawTexture(new Rect(centerX - crosshairThickness * 0.5f, centerY + crosshairGap, crosshairThickness, crosshairLength), Texture2D.whiteTexture);

        GUI.color = previousColor;
    }
}
