using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Windows管理PC専用の訓練監視オーバーレイ。PCは参加者として扱わず、
/// サーバー時計、接続者、役割、停止／再開／終了を管理する。
/// </summary>
[DisallowMultipleComponent]
public sealed class DedicatedServerMonitor : MonoBehaviour
{
    GameMultiplayerController controller;
    Vector2 scroll;
    bool visible = true;

    public static void Ensure(GameMultiplayerController owner)
    {
        if (owner == null || !owner.IsHost)
        {
            return;
        }
        DedicatedServerMonitor monitor = owner.GetComponent<DedicatedServerMonitor>();
        if (monitor == null)
        {
            monitor = owner.gameObject.AddComponent<DedicatedServerMonitor>();
        }
        monitor.controller = owner;
    }

    void Update()
    {
        if (Input.GetKeyDown(KeyCode.F9))
        {
            visible = !visible;
        }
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
        string phase = controller.IsTrainingFinished
            ? "終了: " + controller.FinishReason
            : controller.IsTrainingPaused
                ? "一時停止: " + controller.PauseReason
                : "訓練中";
        GUILayout.Label("状態: " + phase);

        LanMultiplayerSession session = LanMultiplayerSession.Instance;
        List<LanMultiplayerSession.SessionMember> members = session.GetMembers();
        GUILayout.Space(8f);
        GUILayout.Label("Quest参加者 " + members.Count + "/3");
        for (int i = 0; i < members.Count; i++)
        {
            LanMultiplayerSession.SessionMember member = members[i];
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label(member.DisplayName + "  [" + member.Id + "]");
            GUILayout.Label("役割: " + RoleName(session.GetRole(member.Id)) + " / 接続中");
            GUILayout.EndVertical();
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
