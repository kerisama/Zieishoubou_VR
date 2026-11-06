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
    GameMultiplayerController controller;
    Vector2 scroll;
    bool visible = true;
    Camera observerCamera;
    string observedMemberId = string.Empty;
    Vector3 overviewPosition;
    Quaternion overviewRotation;

    void Update()
    {
        if (Input.GetKeyDown(KeyCode.F9))
        {
            visible = !visible;
        }
    }

    void Start()
    {
        if (controller == null)
        {
            controller = FindAnyObjectByType<GameMultiplayerController>();
        }
        PrepareObserverCamera();
    }

    void LateUpdate()
    {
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
            observerCamera.transform.SetPositionAndRotation(overviewPosition, overviewRotation);
            return;
        }

        Transform target = controller.GetObservedMember(observedMemberId);
        if (target == null)
        {
            observedMemberId = string.Empty;
            return;
        }
        observerCamera.transform.position = target.position + Vector3.up * 1.65f;
        observerCamera.transform.rotation = target.rotation;
    }

    void OnGUI()
    {
        if (!visible || controller == null || !controller.IsHost)
        {
            return;
        }

        float width = Mathf.Min(620f, Screen.width - 32f);
        float height = Mathf.Min(560f, Screen.height - 32f);
        GUILayout.BeginArea(new Rect(16f, 16f, width, height), GUI.skin.box);
        scroll = GUILayout.BeginScrollView(scroll);
        GUILayout.Label("PC管理サーバー（F9で表示切替）");
        GUILayout.Label("訓練時間: " + FormatTime(controller.SynchronizedElapsedTime));
        GUILayout.Label("マップ: " + TrainingSessionSettings.MapName +
                        " / 制限時間: " + TrainingSessionSettings.MaximumTrainingMinutes + "分");
        string phase = controller.IsTrainingFinished
            ? "終了: " + controller.FinishReason
            : controller.IsTrainingPaused
                ? "一時停止: " + controller.PauseReason
                : "訓練中";
        GUILayout.Label("状態: " + phase);

        LanMultiplayerSession session = LanMultiplayerSession.Instance;
        List<LanMultiplayerSession.SessionMember> members = session.GetMembers();
        GUILayout.Space(8f);
        GUILayout.Label("VR参加者 " + members.Count + "/" + TrainingSessionSettings.MaximumPlayers);
        if (GUILayout.Button("マップ全体", GUILayout.Height(32f)))
        {
            observedMemberId = string.Empty;
        }
        for (int i = 0; i < members.Count; i++)
        {
            LanMultiplayerSession.SessionMember member = members[i];
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label(member.DisplayName + "  [" + member.Id + "]");
            GUILayout.Label("役割: " + RoleName(session.GetRole(member.Id)) + " / 接続中");
            if (GUILayout.Button("このプレイヤーの視点を見る", GUILayout.Height(30f)))
            {
                observedMemberId = member.Id;
            }
            GUILayout.EndVertical();
        }

        if (controller.IsTrainingFinished)
        {
            GUILayout.Label(
                "再訓練の同意: " + controller.ReplayReadyCount + "/" + controller.ParticipantCount);
        }

        GUILayout.Space(8f);
        GUILayout.BeginHorizontal();
        GUI.enabled = !controller.IsTrainingFinished && !controller.IsTrainingPaused;
        if (GUILayout.Button("一時停止", GUILayout.Height(34f))) controller.AdminPause();
        GUI.enabled = !controller.IsTrainingFinished && controller.IsTrainingPaused;
        if (GUILayout.Button("再開", GUILayout.Height(34f))) controller.AdminResume();
        GUI.enabled = !controller.IsTrainingFinished;
        if (GUILayout.Button("管理者終了", GUILayout.Height(34f))) controller.AdminFinish();
        if (GUILayout.Button("中断", GUILayout.Height(34f))) controller.AdminAbort();
        GUI.enabled = true;
        GUILayout.EndHorizontal();
        GUILayout.EndScrollView();
        GUILayout.EndArea();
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
        bool hasBounds = false;
        Bounds bounds = default;
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (renderer == null || !renderer.enabled || renderer is LineRenderer)
            {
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
        float height = hasBounds ? Mathf.Max(18f, bounds.extents.magnitude * 1.5f) : 30f;
        overviewPosition = center + Vector3.up * height;
        overviewRotation = Quaternion.Euler(90f, 0f, 0f);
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
