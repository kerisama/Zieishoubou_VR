using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// Opt-in physical-device LAN smoke test. It is created only when the player is
/// launched with -lan-physical-test=host, fireman, or escort.
/// </summary>
public sealed class PhysicalLanSmokeAutomation : MonoBehaviour
{
    enum Participant
    {
        None,
        Host,
        Fireman,
        Escort
    }

    const string ParticipantArgumentPrefix = "-lan-physical-test=";
    const string ScenarioArgumentPrefix = "-lan-physical-test-scenario=";
    const string LogPrefix = "[LAN_PHYSICAL_TEST]";
    const float HardTimeoutSeconds = 150f;

    static bool created;

    readonly HashSet<string> playerStateSenders = new HashSet<string>();
    Participant participant;
    LanMultiplayerSession session;
    float deadline;
    bool finished;
    bool passed;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void CreateForArgument()
    {
        if (created)
        {
            return;
        }

        Participant selected = ParseParticipant(Environment.GetCommandLineArgs());
        if (selected == Participant.None)
        {
            return;
        }

        created = true;
        GameObject host = new GameObject(nameof(PhysicalLanSmokeAutomation));
        DontDestroyOnLoad(host);
        PhysicalLanSmokeAutomation automation =
            host.AddComponent<PhysicalLanSmokeAutomation>();
        automation.participant = selected;
    }

    static Participant ParseParticipant(string[] arguments)
    {
        if (arguments == null)
        {
            return Participant.None;
        }

        foreach (string raw in arguments)
        {
            string argument = raw ?? string.Empty;
            if (!argument.StartsWith(
                    ParticipantArgumentPrefix,
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string value = argument.Substring(ParticipantArgumentPrefix.Length);
            if (string.Equals(value, "host", StringComparison.OrdinalIgnoreCase))
            {
                return Participant.Host;
            }
            if (string.Equals(value, "fireman", StringComparison.OrdinalIgnoreCase))
            {
                return Participant.Fireman;
            }
            if (string.Equals(value, "escort", StringComparison.OrdinalIgnoreCase))
            {
                return Participant.Escort;
            }
        }
        return Participant.None;
    }

    void Start()
    {
        Application.runInBackground = true;
        deadline = Time.realtimeSinceStartup + HardTimeoutSeconds;
        session = LanMultiplayerSession.Instance;
        session.GameCommandReceived += HandleGameCommand;
        Log("BEGIN participant=" + participant +
            " args=" + string.Join(" ", Environment.GetCommandLineArgs()));
        StartCoroutine(Run());
    }

    void Update()
    {
        if (!finished && Time.realtimeSinceStartup >= deadline)
        {
            Finish(false, "hard timeout after " + HardTimeoutSeconds + " seconds");
        }
    }

    void OnDestroy()
    {
        if (session != null)
        {
            session.GameCommandReceived -= HandleGameCommand;
        }
    }

    IEnumerator Run()
    {
        yield return WaitFor(
            () => SceneManager.GetActiveScene().name == "Title",
            20f,
            "Title scene");

        TitleSceneController title = null;
        yield return WaitFor(
            () =>
            {
                title = FindAnyObjectByType<TitleSceneController>();
                return title != null && title.ServerSetup != null &&
                       title.SlaveRoom != null && title.RoleSelect != null &&
                       title.RoleInfo != null;
            },
            20f,
            "Title UI initialization");
        if (finished)
        {
            yield break;
        }

        if (participant == Participant.Host)
        {
            yield return RunHost(title);
        }
        else
        {
            yield return RunQuest(title);
        }
    }

    IEnumerator RunHost(TitleSceneController title)
    {
        string scenarioPath = GetArgumentValue(
            Environment.GetCommandLineArgs(),
            ScenarioArgumentPrefix);
        if (string.IsNullOrWhiteSpace(scenarioPath))
        {
            Finish(false, "missing scenario argument");
            yield break;
        }

        if (!ScenarioFileSystem.TryLoadFromPath(
                scenarioPath,
                out ScenarioDefinition scenario,
                out string loadedPath,
                out string error))
        {
            Finish(false, "scenario load failed: " + error);
            yield break;
        }

        title.UseTitleScenario(scenario, loadedPath);
        TrainingSessionSettings.Configure(
            TrainingSessionSettings.MapName,
            5,
            2);
        yield return null;
        title.ShowHostRoom();

        yield return WaitFor(
            () => session.RoomService != null && session.RoomService.IsHost,
            15f,
            "PC server publication");
        if (finished)
        {
            yield break;
        }
        Log("SERVER_PUBLISHED scenario=" + loadedPath + " capacity=2");

        yield return WaitFor(
            () => session.RoomService.GetMembers().Count == 2,
            60f,
            "two Quest connections");
        if (finished)
        {
            yield break;
        }
        Log("QUESTS_CONNECTED count=2");

        title.StartWithCurrentMembers();
        yield return WaitFor(
            () => session.IsSessionActive,
            15f,
            "hosted session start");
        yield return WaitFor(
            () => session.CanStartGame,
            45f,
            "Quest role selection and ready state");
        if (finished)
        {
            yield break;
        }
        Log("QUESTS_READY roles=" + DescribeMembers());

        title.StartWithCurrentMembers();
        yield return WaitFor(
            () => SceneManager.GetActiveScene().name == "Game" &&
                  GameMultiplayerController.IsActive,
            45f,
            "synchronized Game load");
        yield return WaitFor(
            () => playerStateSenders.Count == 2,
            30f,
            "player-state packets from both Quest devices");
        if (finished)
        {
            yield break;
        }

        Finish(true, "PC received live PLAYER packets from both Quest devices; senders=" +
                     string.Join(",", playerStateSenders));
    }

    IEnumerator RunQuest(TitleSceneController title)
    {
        title.ShowSlaveRoom();
        yield return WaitFor(() => title.SlaveRoom.activeSelf, 10f, "server browser");
        if (finished)
        {
            yield break;
        }

        float joinDeadline = Time.realtimeSinceStartup + 60f;
        while (!finished && !session.RoomService.IsClient &&
               Time.realtimeSinceStartup < joinDeadline)
        {
            Button roomButton = FindJoinableRoomButton(title.SlaveRoom);
            if (roomButton != null)
            {
                Log("JOIN_CLICK button=" + roomButton.gameObject.name);
                roomButton.onClick.Invoke();
            }
            yield return new WaitForSecondsRealtime(0.5f);
        }
        if (!session.RoomService.IsClient)
        {
            Finish(false, "Quest could not join the discovered PC server");
            yield break;
        }
        Log("JOINED peer=" + session.LocalPeerId);

        yield return WaitFor(
            () => session.IsSessionActive && title.RoleSelect.activeSelf,
            45f,
            "PC training lobby start");
        if (finished)
        {
            yield break;
        }

        TitleSceneController.TrainingRole expectedRole =
            participant == Participant.Fireman
                ? TitleSceneController.TrainingRole.Fireman
                : TitleSceneController.TrainingRole.Escort;
        if (expectedRole == TitleSceneController.TrainingRole.Fireman)
        {
            title.SelectFireman();
        }
        else
        {
            title.SelectEscort();
        }

        yield return WaitFor(
            () => session.LocalRole == expectedRole && title.RoleInfo.activeSelf,
            20f,
            "role assignment " + expectedRole);
        if (finished)
        {
            yield break;
        }
        Log("ROLE_ASSIGNED role=" + expectedRole);

        title.StartTraining();
        yield return WaitFor(() => session.IsLocalReady, 15f, "ready state");
        yield return WaitFor(
            () => SceneManager.GetActiveScene().name == "Game" &&
                  GameMultiplayerController.IsActive,
            45f,
            "synchronized Game load");
        if (finished)
        {
            yield break;
        }

        Log("GAME_ACTIVE role=" + expectedRole + " peer=" + session.LocalPeerId);
        yield return new WaitForSecondsRealtime(8f);
        Finish(true, "Quest remained connected and synchronized in Game as " + expectedRole);
    }

    void HandleGameCommand(string senderId, string command)
    {
        if (participant != Participant.Host || string.IsNullOrEmpty(senderId) ||
            string.IsNullOrEmpty(command) ||
            !command.StartsWith("PLAYER|", StringComparison.Ordinal))
        {
            return;
        }

        if (playerStateSenders.Add(senderId))
        {
            Log("PLAYER_PACKET sender=" + senderId +
                " count=" + playerStateSenders.Count);
        }
    }

    string DescribeMembers()
    {
        List<LanMultiplayerSession.SessionMember> members = session.GetMembers();
        var descriptions = new List<string>();
        foreach (LanMultiplayerSession.SessionMember member in members)
        {
            descriptions.Add(member.Id + ":" + session.GetRole(member.Id));
        }
        return string.Join(",", descriptions);
    }

    IEnumerator WaitFor(Func<bool> condition, float timeout, string operation)
    {
        float operationDeadline = Time.realtimeSinceStartup + timeout;
        while (!finished && Time.realtimeSinceStartup < operationDeadline)
        {
            bool complete = false;
            try
            {
                complete = condition != null && condition();
            }
            catch (Exception exception)
            {
                Finish(false, operation + " threw " + exception.GetType().Name +
                              ": " + exception.Message);
                yield break;
            }
            if (complete)
            {
                yield break;
            }
            yield return new WaitForSecondsRealtime(0.1f);
        }

        if (!finished)
        {
            Finish(false, operation + " timed out after " + timeout + " seconds");
        }
    }

    void Finish(bool passed, string detail)
    {
        if (finished)
        {
            return;
        }
        finished = true;
        this.passed = passed;
        if (passed)
        {
            Log("PASS participant=" + participant + " detail=" + detail);
        }
        else
        {
            Debug.LogError(LogPrefix + " FAIL participant=" + participant +
                           " detail=" + detail);
        }
        StartCoroutine(QuitAfterDelay());
    }

    IEnumerator QuitAfterDelay()
    {
        yield return new WaitForSecondsRealtime(2f);
        Application.Quit(passed ? 0 : 1);
    }

    static string GetArgumentValue(string[] arguments, string prefix)
    {
        if (arguments == null)
        {
            return string.Empty;
        }
        foreach (string raw in arguments)
        {
            string argument = raw ?? string.Empty;
            if (argument.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return argument.Substring(prefix.Length).Trim('"');
            }
        }
        return string.Empty;
    }

    static Button FindJoinableRoomButton(GameObject panel)
    {
        if (panel == null)
        {
            return null;
        }
        foreach (Button button in panel.GetComponentsInChildren<Button>(true))
        {
            if (button.gameObject.activeInHierarchy && button.interactable &&
                button.gameObject.name.StartsWith("Room_", StringComparison.Ordinal))
            {
                return button;
            }
        }
        return null;
    }

    void Log(string message)
    {
        Debug.Log(LogPrefix + " " + message);
    }
}
