using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Windows管理PC専用の訓練監視オーバーレイ。PCは参加者として扱わず、
/// 全体／参加者視点、サーバー時計、接続者、停止／再開／終了を管理する。
/// </summary>
[DisallowMultipleComponent]
public sealed class DedicatedServerMonitor : MonoBehaviour
{
    const float PanelMargin = 20f;
    const float PanelWidth = 560f;
    const float OverviewPadding = 1.12f;
    const float ZoomStep = 0.14f;
    const float MinimumZoomSize = 3f;

    GameMultiplayerController controller;
    readonly List<Renderer> ceilingRenderers = new List<Renderer>();
    Vector2 scroll;
    bool visible = true;
    Camera observerCamera;
    string observedMemberId = string.Empty;
    Vector3 overviewPosition;
    Quaternion overviewRotation;
    Bounds overviewBounds;
    float defaultOverviewSize;
    float minimumOverviewSize;
    float maximumOverviewSize;
    bool hasOverviewBounds;
    bool panningOverview;
    Vector3 previousMousePosition;
    GUIStyle panelStyle;
    GUIStyle titleStyle;
    GUIStyle headingStyle;
    GUIStyle labelStyle;
    GUIStyle statusStyle;
    GUIStyle memberStyle;
    GUIStyle buttonStyle;
    GUIStyle destructiveButtonStyle;
    Texture2D panelTexture;
    Texture2D memberTexture;
    Texture2D buttonTexture;
    Texture2D buttonHoverTexture;
    Texture2D destructiveTexture;
    Texture2D destructiveHoverTexture;

    void Update()
    {
        if (Input.GetKeyDown(KeyCode.F9))
        {
            visible = !visible;
        }

        KeepCursorAvailable();
        UpdateOverviewNavigation();
    }

    void Start()
    {
        if (controller == null)
        {
            controller = FindAnyObjectByType<GameMultiplayerController>();
        }
        HideTraineeUi();
        KeepCursorAvailable();
        PrepareObserverCamera();
    }

    void OnEnable()
    {
        KeepCursorAvailable();
    }

    void OnApplicationFocus(bool hasFocus)
    {
        if (hasFocus)
        {
            KeepCursorAvailable();
        }
    }

    void LateUpdate()
    {
        // MouseLook などが同じフレームでカーソルをロックしても、管理画面を
        // 常に操作できる状態を最後に復元する。
        KeepCursorAvailable();

        if (observerCamera == null)
        {
            PrepareObserverCamera();
        }
        if (observerCamera == null)
        {
            return;
        }

        if (string.IsNullOrEmpty(observedMemberId))
        {
            SetCeilingsVisible(false);
            observerCamera.orthographic = true;
            observerCamera.orthographicSize = Mathf.Clamp(
                observerCamera.orthographicSize,
                minimumOverviewSize,
                maximumOverviewSize);
            observerCamera.transform.SetPositionAndRotation(overviewPosition, overviewRotation);
            return;
        }

        Transform target = controller.GetObservedMember(observedMemberId);
        if (target == null)
        {
            observedMemberId = string.Empty;
            ResetOverviewView();
            return;
        }
        SetCeilingsVisible(true);
        observerCamera.orthographic = false;
        observerCamera.transform.position = target.position + Vector3.up * 1.65f;
        observerCamera.transform.rotation = target.rotation;
    }

    void OnGUI()
    {
        if (!visible || controller == null || !controller.IsHost)
        {
            return;
        }

        EnsureStyles();
        KeepCursorAvailable();

        float width = Mathf.Min(PanelWidth, Mathf.Max(320f, Screen.width - PanelMargin * 2f));
        float height = Mathf.Max(240f, Screen.height - PanelMargin * 2f);
        GUILayout.BeginArea(
            new Rect(PanelMargin, PanelMargin, width, height),
            GUIContent.none,
            panelStyle);
        scroll = GUILayout.BeginScrollView(scroll, false, true);
        GUILayout.Label("PC管理サーバー", titleStyle);
        GUILayout.Label("F9 で管理画面の表示／非表示", statusStyle);
        GUILayout.Label("俯瞰操作：右ドラッグで移動／ホイールで拡大・縮小", labelStyle);
        GUILayout.Space(14f);

        GUILayout.Label("訓練状況", headingStyle);
        GUILayout.Label("訓練時間　" + FormatTime(controller.SynchronizedElapsedTime), labelStyle);
        GUILayout.Label("マップ　　" + TrainingSessionSettings.MapName, labelStyle);
        GUILayout.Label(
            "制限時間　" + TrainingSessionSettings.MaximumTrainingMinutes + "分",
            labelStyle);
        string phase = controller.IsTrainingFinished
            ? "終了: " + controller.FinishReason
            : controller.IsTrainingPaused
                ? "一時停止: " + controller.PauseReason
                : "訓練中";
        GUILayout.Label("状態　　　" + phase, statusStyle);

        LanMultiplayerSession session = LanMultiplayerSession.Instance;
        List<LanMultiplayerSession.SessionMember> members = session.GetMembers();
        GUILayout.Space(18f);
        GUILayout.Label(
            "VR参加者　" + members.Count + "/" + TrainingSessionSettings.MaximumPlayers,
            headingStyle);
        if (GUILayout.Button("マップ全体を表示", buttonStyle, GUILayout.Height(44f)))
        {
            observedMemberId = string.Empty;
            ResetOverviewView();
        }
        for (int i = 0; i < members.Count; i++)
        {
            LanMultiplayerSession.SessionMember member = members[i];
            GUILayout.BeginVertical(memberStyle);
            GUILayout.Label(member.DisplayName, headingStyle);
            string connection = session.IsMemberCommunicationLost(member.Id)
                ? "通信途絶"
                : session.IsMemberLoadingGame(member.Id)
                    ? "読み込み中"
                    : "接続中";
            GUILayout.Label(
                "役割　" + RoleName(session.GetRole(member.Id)) + "　／　" + connection,
                labelStyle);
            if (GUILayout.Button("この参加者の視点を表示", buttonStyle, GUILayout.Height(40f)))
            {
                observedMemberId = member.Id;
            }
            GUILayout.EndVertical();
        }

        if (controller.IsTrainingFinished)
        {
            GUILayout.Label(
                "再訓練の同意　" + controller.ReplayReadyCount + "/" + controller.ParticipantCount,
                statusStyle);
        }

        GUILayout.Space(18f);
        GUILayout.Label("管理操作", headingStyle);
        GUILayout.BeginHorizontal();
        GUI.enabled = !controller.IsTrainingFinished && !controller.IsTrainingPaused;
        if (GUILayout.Button("一時停止", buttonStyle, GUILayout.Height(44f))) controller.AdminPause();
        GUI.enabled = !controller.IsTrainingFinished && controller.IsTrainingPaused;
        if (GUILayout.Button("再開", buttonStyle, GUILayout.Height(44f))) controller.AdminResume();
        GUILayout.EndHorizontal();
        GUILayout.BeginHorizontal();
        GUI.enabled = !controller.IsTrainingFinished;
        if (GUILayout.Button("訓練を終了", buttonStyle, GUILayout.Height(44f))) controller.AdminFinish();
        if (GUILayout.Button("訓練を中断", destructiveButtonStyle, GUILayout.Height(44f)))
        {
            controller.AdminAbort();
        }
        GUI.enabled = true;
        GUILayout.EndHorizontal();
        GUILayout.EndScrollView();
        GUILayout.EndArea();
    }

    void OnDestroy()
    {
        SetCeilingsVisible(true);
        DestroyTexture(panelTexture);
        DestroyTexture(memberTexture);
        DestroyTexture(buttonTexture);
        DestroyTexture(buttonHoverTexture);
        DestroyTexture(destructiveTexture);
        DestroyTexture(destructiveHoverTexture);
    }

    void HideTraineeUi()
    {
        GameSceneUIController traineeUi =
            FindAnyObjectByType<GameSceneUIController>(FindObjectsInactive.Include);
        if (traineeUi == null)
        {
            return;
        }

        traineeUi.HideTraineeUiForDedicatedServer();
        traineeUi.enabled = false;
    }

    static void KeepCursorAvailable()
    {
        if (Cursor.lockState != CursorLockMode.None)
        {
            Cursor.lockState = CursorLockMode.None;
        }
        if (!Cursor.visible)
        {
            Cursor.visible = true;
        }
    }

    void UpdateOverviewNavigation()
    {
        if (observerCamera == null || !string.IsNullOrEmpty(observedMemberId))
        {
            panningOverview = false;
            return;
        }

        Vector3 mousePosition = Input.mousePosition;
        if (Input.GetMouseButtonDown(1))
        {
            panningOverview = !IsPointerOverMonitorPanel(mousePosition);
            previousMousePosition = mousePosition;
        }

        if (Input.GetMouseButtonUp(1))
        {
            panningOverview = false;
        }

        if (panningOverview && Input.GetMouseButton(1))
        {
            Vector3 mouseDelta = mousePosition - previousMousePosition;
            float worldUnitsPerPixel =
                observerCamera.orthographicSize * 2f / Mathf.Max(1f, Screen.height);
            overviewPosition += new Vector3(-mouseDelta.x, 0f, -mouseDelta.y) *
                                worldUnitsPerPixel;
            ClampOverviewPosition();
            previousMousePosition = mousePosition;
        }

        float wheel = Input.mouseScrollDelta.y;
        if (Mathf.Abs(wheel) > 0.01f && !IsPointerOverMonitorPanel(mousePosition))
        {
            float zoomFactor = Mathf.Exp(-wheel * ZoomStep);
            observerCamera.orthographicSize = Mathf.Clamp(
                observerCamera.orthographicSize * zoomFactor,
                minimumOverviewSize,
                maximumOverviewSize);
            ClampOverviewPosition();
        }
    }

    bool IsPointerOverMonitorPanel(Vector3 mousePosition)
    {
        if (!visible)
        {
            return false;
        }

        float width = Mathf.Min(PanelWidth, Mathf.Max(320f, Screen.width - PanelMargin * 2f));
        float height = Mathf.Max(240f, Screen.height - PanelMargin * 2f);
        return mousePosition.x >= PanelMargin &&
               mousePosition.x <= PanelMargin + width &&
               mousePosition.y >= Screen.height - PanelMargin - height &&
               mousePosition.y <= Screen.height - PanelMargin;
    }

    void ResetOverviewView()
    {
        if (observerCamera == null)
        {
            return;
        }

        observerCamera.orthographic = true;
        observerCamera.orthographicSize = defaultOverviewSize;
        overviewPosition.x = overviewBounds.center.x;
        overviewPosition.z = overviewBounds.center.z;
        ClampOverviewPosition();
    }

    void ClampOverviewPosition()
    {
        if (!hasOverviewBounds || observerCamera == null)
        {
            return;
        }

        float verticalHalfSize = observerCamera.orthographicSize;
        float horizontalHalfSize = verticalHalfSize * Mathf.Max(0.01f, observerCamera.aspect);
        overviewPosition.x = ClampViewAxis(
            overviewPosition.x,
            overviewBounds.min.x,
            overviewBounds.max.x,
            horizontalHalfSize);
        overviewPosition.z = ClampViewAxis(
            overviewPosition.z,
            overviewBounds.min.z,
            overviewBounds.max.z,
            verticalHalfSize);
    }

    static float ClampViewAxis(float value, float minimum, float maximum, float viewHalfSize)
    {
        if (maximum - minimum <= viewHalfSize * 2f)
        {
            return (minimum + maximum) * 0.5f;
        }

        return Mathf.Clamp(value, minimum + viewHalfSize, maximum - viewHalfSize);
    }

    void SetCeilingsVisible(bool value)
    {
        for (int i = ceilingRenderers.Count - 1; i >= 0; i--)
        {
            Renderer ceiling = ceilingRenderers[i];
            if (ceiling == null)
            {
                ceilingRenderers.RemoveAt(i);
                continue;
            }

            ceiling.enabled = value;
        }
    }

    static bool IsCeilingRenderer(Renderer renderer)
    {
        Transform current = renderer != null ? renderer.transform : null;
        while (current != null)
        {
            string objectName = current.name;
            if (objectName.Equals("Ceiling", StringComparison.OrdinalIgnoreCase) ||
                objectName.StartsWith("Ceiling.", StringComparison.OrdinalIgnoreCase) ||
                objectName.Equals("Roof", StringComparison.OrdinalIgnoreCase) ||
                objectName.StartsWith("Roof.", StringComparison.OrdinalIgnoreCase) ||
                objectName.Contains("天井") || objectName.Contains("屋根"))
            {
                return true;
            }
            current = current.parent;
        }

        return false;
    }

    void EnsureStyles()
    {
        if (panelStyle != null)
        {
            return;
        }

        // 旧リザルトUI（黒70%の背景と白文字）に合わせた管理画面用スキン。
        panelTexture = CreateTexture(new Color(0f, 0f, 0f, 0.78f));
        memberTexture = CreateTexture(new Color(0.08f, 0.08f, 0.08f, 0.88f));
        buttonTexture = CreateTexture(new Color(0.18f, 0.18f, 0.18f, 0.96f));
        buttonHoverTexture = CreateTexture(new Color(0.30f, 0.30f, 0.30f, 1f));
        destructiveTexture = CreateTexture(new Color(0.40f, 0.10f, 0.10f, 0.96f));
        destructiveHoverTexture = CreateTexture(new Color(0.58f, 0.14f, 0.14f, 1f));

        panelStyle = new GUIStyle(GUI.skin.box)
        {
            padding = new RectOffset(24, 18, 22, 22),
            normal = { background = panelTexture }
        };
        titleStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 30,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleLeft,
            normal = { textColor = Color.white }
        };
        headingStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 20,
            fontStyle = FontStyle.Bold,
            wordWrap = true,
            normal = { textColor = Color.white }
        };
        labelStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 17,
            wordWrap = true,
            normal = { textColor = new Color(0.92f, 0.92f, 0.92f, 1f) }
        };
        statusStyle = new GUIStyle(labelStyle)
        {
            fontStyle = FontStyle.Bold,
            normal = { textColor = new Color(1f, 0.82f, 0.25f, 1f) }
        };
        memberStyle = new GUIStyle(GUI.skin.box)
        {
            margin = new RectOffset(0, 8, 8, 2),
            padding = new RectOffset(14, 14, 10, 12),
            normal = { background = memberTexture }
        };
        buttonStyle = CreateButtonStyle(buttonTexture, buttonHoverTexture);
        destructiveButtonStyle = CreateButtonStyle(destructiveTexture, destructiveHoverTexture);
    }

    static GUIStyle CreateButtonStyle(Texture2D normal, Texture2D hover)
    {
        return new GUIStyle(GUI.skin.button)
        {
            fontSize = 17,
            fontStyle = FontStyle.Bold,
            margin = new RectOffset(4, 4, 5, 5),
            normal = { background = normal, textColor = Color.white },
            hover = { background = hover, textColor = Color.white },
            active = { background = hover, textColor = Color.white },
            focused = { background = hover, textColor = Color.white }
        };
    }

    static Texture2D CreateTexture(Color color)
    {
        var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false)
        {
            hideFlags = HideFlags.HideAndDontSave
        };
        texture.SetPixel(0, 0, color);
        texture.Apply();
        return texture;
    }

    static void DestroyTexture(Texture2D texture)
    {
        if (texture != null)
        {
            Destroy(texture);
        }
    }

    void PrepareObserverCamera()
    {
        observerCamera = controller != null ? controller.GetObserverCamera() : null;
        if (observerCamera == null)
        {
            return;
        }

        observerCamera.transform.SetParent(null, true);
        observerCamera.enabled = true;

        Renderer[] renderers = FindObjectsByType<Renderer>(FindObjectsInactive.Exclude);
        ceilingRenderers.Clear();
        bool hasBounds = false;
        Bounds bounds = default;
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (renderer == null || !renderer.enabled || renderer is LineRenderer)
            {
                continue;
            }
            if (IsCeilingRenderer(renderer))
            {
                ceilingRenderers.Add(renderer);
                continue;
            }
            if (!hasBounds)
            {
                bounds = renderer.bounds;
                hasBounds = true;
            }
            else
            {
                bounds.Encapsulate(renderer.bounds);
            }
        }

        Vector3 center = hasBounds ? bounds.center : Vector3.zero;
        overviewBounds = hasBounds ? bounds : new Bounds(Vector3.zero, new Vector3(40f, 1f, 40f));
        hasOverviewBounds = true;
        float aspect = Mathf.Max(0.01f, observerCamera.aspect);
        defaultOverviewSize = Mathf.Max(
            overviewBounds.extents.z,
            overviewBounds.extents.x / aspect) * OverviewPadding;
        defaultOverviewSize = Mathf.Max(MinimumZoomSize, defaultOverviewSize);
        minimumOverviewSize = Mathf.Max(MinimumZoomSize, defaultOverviewSize * 0.12f);
        maximumOverviewSize = Mathf.Max(defaultOverviewSize, defaultOverviewSize * 2.5f);

        float height = hasBounds
            ? Mathf.Max(18f, overviewBounds.max.y - overviewBounds.min.y + 12f)
            : 30f;
        overviewPosition = center + Vector3.up * height;
        overviewRotation = Quaternion.Euler(90f, 0f, 0f);
        observerCamera.orthographic = true;
        observerCamera.orthographicSize = defaultOverviewSize;
        SetCeilingsVisible(false);
        observerCamera.transform.SetPositionAndRotation(overviewPosition, overviewRotation);
    }

    static string FormatTime(float seconds)
    {
        return TimeSpan.FromSeconds(Mathf.Max(0f, seconds)).ToString(@"mm\:ss");
    }

    static string RoleName(TitleSceneController.TrainingRole role)
    {
        switch (role)
        {
            case TitleSceneController.TrainingRole.Report: return "通報・報告";
            case TitleSceneController.TrainingRole.Fireman: return "初期消火";
            case TitleSceneController.TrainingRole.Escort: return "避難誘導";
            default: return "未割当";
        }
    }
}
