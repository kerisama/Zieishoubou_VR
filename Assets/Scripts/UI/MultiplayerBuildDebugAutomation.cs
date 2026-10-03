using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// Standalone-player smoke test used only when the process is launched with
/// -lan-build-debug=host, -lan-build-debug=fireman, or -lan-build-debug=escort.
/// The Host loads the scenario given with -lan-build-debug-scenario=&lt;path&gt;;
/// otherwise Scenario/test.json is searched upward from the player folder.
/// Slaves run without a local scenario and receive the Host's one.
/// A normal Editor or player launch is unaffected.
/// </summary>
public sealed class MultiplayerBuildDebugAutomation : MonoBehaviour
{
    enum DebugParticipant
    {
        None,
        Host,
        Fireman,
        Escort
    }

    const string ArgumentPrefix = "-lan-build-debug=";
    const string ScenarioArgumentPrefix = "-lan-build-debug-scenario=";
    const string DefaultScenarioRelativePath = "Scenario/test.json";
    const int DefaultScenarioSearchDepth = 5;
    const string LogPrefix = "[LAN_BUILD_DEBUG]";
    const float HardTimeoutSeconds = 180f;
    const float PositionHoldSeconds = 6f;

    static bool created;

    readonly HashSet<string> playerCommandSenders = new HashSet<string>();
    readonly HashSet<string> exitCommandSenders = new HashSet<string>();

    DebugParticipant participant;
    LanMultiplayerSession session;
    bool failed;
    bool quitting;
    bool roleRejected;
    bool sawCustomerCommand;
    bool sawExtinguishCommand;
    bool sawSprayCommand;
    bool sawReturnTitleState;
    int playerStateCount;
    int worldStateCount;
    int fireStateCount;
    int itemStateCount;
    int sprayStateCount;
    float hardDeadline;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void CreateForDebugArgument()
    {
        if (created)
        {
            return;
        }

        DebugParticipant selected = ParseParticipant(Environment.GetCommandLineArgs());
        if (selected == DebugParticipant.None)
        {
            return;
        }

        created = true;
        GameObject host = new GameObject(nameof(MultiplayerBuildDebugAutomation));
        DontDestroyOnLoad(host);
        MultiplayerBuildDebugAutomation automation =
            host.AddComponent<MultiplayerBuildDebugAutomation>();
        automation.participant = selected;
    }

    static DebugParticipant ParseParticipant(string[] arguments)
    {
        if (arguments == null)
        {
            return DebugParticipant.None;
        }

        for (int i = 0; i < arguments.Length; i++)
        {
            string argument = arguments[i] ?? string.Empty;
            if (!argument.StartsWith(ArgumentPrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string value = argument.Substring(ArgumentPrefix.Length);
            if (string.Equals(value, "host", StringComparison.OrdinalIgnoreCase))
            {
                return DebugParticipant.Host;
            }
            if (string.Equals(value, "fireman", StringComparison.OrdinalIgnoreCase))
            {
                return DebugParticipant.Fireman;
            }
            if (string.Equals(value, "escort", StringComparison.OrdinalIgnoreCase))
            {
                return DebugParticipant.Escort;
            }
        }

        return DebugParticipant.None;
    }

    void Start()
    {
        Application.runInBackground = true;
        hardDeadline = Time.realtimeSinceStartup + HardTimeoutSeconds;
        session = LanMultiplayerSession.Instance;
        session.RoleRequestRejected += HandleRoleRejected;
        session.GameCommandReceived += HandleGameCommand;
        session.GameStateReceived += HandleGameState;
        Log("BEGIN participant=" + participant);
        StartCoroutine(Run());
    }

    void Update()
    {
        if (!quitting && Time.realtimeSinceStartup >= hardDeadline)
        {
            Fail("hard timeout after " + HardTimeoutSeconds + " seconds");
        }
    }

    void OnDestroy()
    {
        if (session == null)
        {
            return;
        }

        session.RoleRequestRejected -= HandleRoleRejected;
        session.GameCommandReceived -= HandleGameCommand;
        session.GameStateReceived -= HandleGameState;
    }

    IEnumerator Run()
    {
        yield return WaitFor(
            () => SceneManager.GetActiveScene().name == "Title",
            20f,
            "Title scene load");
        if (failed)
        {
            yield break;
        }

        TitleSceneController title = null;
        yield return WaitFor(
            () =>
            {
                title = FindFirstObjectByType<TitleSceneController>();
                return title != null && title.TitlePanel != null && title.ModeSelect != null &&
                       title.MultiPlay != null && title.HostRoom != null &&
                       title.SlaveRoom != null && title.RoleSelect != null &&
                       title.RoleInfo != null;
            },
            20f,
            "Title UI initialization");
        if (failed)
        {
            yield break;
        }

        yield return VerifyReturnNavigation(title);
        if (failed)
        {
            yield break;
        }

        if (participant == DebugParticipant.Host)
        {
            yield return CreateHostedRoom(title);
        }
        else
        {
            yield return JoinHostedRoom(title);
        }
        if (failed)
        {
            yield break;
        }

        yield return WaitFor(
            () => title.RoleSelect.activeSelf && session.IsSessionActive,
            35f,
            "RoleSelect synchronized transition");
        if (failed)
        {
            yield break;
        }
        Log("LOBBY_START_OK members=" + session.GetMembers().Count);

        yield return SelectRoleAndReady(title);
        if (failed)
        {
            yield break;
        }

        yield return WaitFor(
            () => SceneManager.GetActiveScene().name == "Game" &&
                  GameMultiplayerController.IsActive,
            45f,
            "synchronized Game scene load");
        if (failed)
        {
            yield break;
        }

        yield return VerifyGameSynchronization();
        if (failed)
        {
            yield break;
        }

        yield return VerifySynchronizedReturnToTitle();
        if (failed)
        {
            yield break;
        }

        Log("PASS participant=" + participant);
        StartCoroutine(QuitAfterDelay(0));
    }

    IEnumerator VerifyReturnNavigation(TitleSceneController title)
    {
        if (!title.TitlePanel.activeSelf)
        {
            Fail("TitlePanel was not the initial panel");
            yield break;
        }

        yield return VerifyScenarioRequired(title);
        if (failed)
        {
            yield break;
        }

        if (!ClickButton(title.TitlePanel, "Start"))
        {
            yield break;
        }
        yield return WaitFor(() => title.ModeSelect.activeSelf, 3f, "Title -> ModeSelect");
        if (!ClickButton(title.ModeSelect, "Return"))
        {
            yield break;
        }
        yield return WaitFor(() => title.TitlePanel.activeSelf, 3f, "ModeSelect Return");

        if (!ClickButton(title.TitlePanel, "Start"))
        {
            yield break;
        }
        yield return WaitFor(() => title.ModeSelect.activeSelf, 3f, "ModeSelect reopen");
        // Single requires a scenario loaded on the Title screen, which only the Host has.
        if (participant == DebugParticipant.Host)
        {
            if (!ClickButton(title.ModeSelect, "Single"))
            {
                yield break;
            }
            yield return WaitFor(() => title.RoleSelect.activeSelf, 3f, "Single -> RoleSelect");
            if (!ClickButton(title.RoleSelect, "Report"))
            {
                yield break;
            }
            yield return WaitFor(() => title.RoleInfo.activeSelf, 3f, "RoleSelect -> RoleInfo");
            if (!ClickButton(title.RoleInfo, "Return"))
            {
                yield break;
            }
            yield return WaitFor(() => title.RoleSelect.activeSelf, 3f, "RoleInfo Return");
            if (!ClickButton(title.RoleSelect, "Return"))
            {
                yield break;
            }
            yield return WaitFor(() => title.ModeSelect.activeSelf, 3f, "RoleSelect Return");
        }

        if (!ClickButton(title.ModeSelect, "Multi"))
        {
            yield break;
        }
        yield return WaitFor(() => title.MultiPlay.activeSelf, 3f, "ModeSelect -> MultiPlay");
        if (!ClickButton(title.MultiPlay, "Return"))
        {
            yield break;
        }
        yield return WaitFor(() => title.ModeSelect.activeSelf, 3f, "MultiPlay Return");
        if (!ClickButton(title.ModeSelect, "Multi"))
        {
            yield break;
        }
        yield return WaitFor(() => title.MultiPlay.activeSelf, 3f, "MultiPlay reopen");

        string routeButton = participant == DebugParticipant.Host ? "Host" : "Slave";
        GameObject routePanel = participant == DebugParticipant.Host
            ? title.HostRoom
            : title.SlaveRoom;
        if (!ClickButton(title.MultiPlay, routeButton))
        {
            yield break;
        }
        yield return WaitFor(() => routePanel.activeSelf, 3f, routeButton + " screen open");
        if (!ClickButton(routePanel, "Return"))
        {
            yield break;
        }
        yield return WaitFor(() => title.MultiPlay.activeSelf, 5f, routeButton + " Return");
        yield return new WaitForSecondsRealtime(0.5f);
        Log("RETURN_NAVIGATION_OK route=" + routeButton);
    }

    IEnumerator CreateHostedRoom(TitleSceneController title)
    {
        if (!ClickButton(title.MultiPlay, "Host"))
        {
            yield break;
        }
        yield return WaitFor(
            () => title.HostRoom.activeSelf && session.RoomService.IsHost,
            10f,
            "Host room creation");
        if (failed)
        {
            yield break;
        }
        Log("HOST_ROOM_CREATED room=" + session.RoomService.HostedRoomName);

        yield return WaitFor(
            () => session.RoomService.GetMembers().Count == 3,
            40f,
            "two Slave participants");
        if (failed)
        {
            yield break;
        }

        if (!ClickButton(title.HostRoom, "StartMembers"))
        {
            yield break;
        }
        Log("HOST_CLOSED_RECRUITMENT members=3");
    }

    IEnumerator JoinHostedRoom(TitleSceneController title)
    {
        // Give the Host enough time to finish its Return-button preflight and reopen the room.
        yield return new WaitForSecondsRealtime(1f);
        if (!ClickButton(title.MultiPlay, "Slave"))
        {
            yield break;
        }
        yield return WaitFor(() => title.SlaveRoom.activeSelf, 5f, "Slave room browser");
        if (failed)
        {
            yield break;
        }

        float deadline = Time.realtimeSinceStartup + 40f;
        while (!session.RoomService.IsClient && Time.realtimeSinceStartup < deadline)
        {
            Button roomButton = FindJoinableRoomButton(title.SlaveRoom);
            if (roomButton == null)
            {
                yield return new WaitForSecondsRealtime(0.25f);
                continue;
            }

            Log("SLAVE_JOIN_CLICK roomButton=" + roomButton.gameObject.name);
            roomButton.onClick.Invoke();
            float attemptDeadline = Time.realtimeSinceStartup + 5f;
            while (!session.RoomService.IsClient &&
                   Time.realtimeSinceStartup < attemptDeadline)
            {
                yield return new WaitForSecondsRealtime(0.1f);
            }

            if (!session.RoomService.IsClient)
            {
                title.ShowMultiPlay();
                yield return new WaitForSecondsRealtime(0.3f);
                title.ShowSlaveRoom();
            }
        }

        if (!session.RoomService.IsClient)
        {
            Fail("Slave could not join a discovered room");
            yield break;
        }
        Log("SLAVE_JOINED peer=" + session.RoomService.LocalPeerId);
    }

    IEnumerator SelectRoleAndReady(TitleSceneController title)
    {
        TitleSceneController.TrainingRole expectedRole;
        string roleButton;
        switch (participant)
        {
            case DebugParticipant.Host:
                expectedRole = TitleSceneController.TrainingRole.Report;
                roleButton = "Report";
                break;
            case DebugParticipant.Fireman:
                expectedRole = TitleSceneController.TrainingRole.Fireman;
                roleButton = "Fireman";
                break;
            default:
                expectedRole = TitleSceneController.TrainingRole.Escort;
                roleButton = "Escort";
                break;
        }

        if (participant == DebugParticipant.Escort)
        {
            yield return WaitFor(
                () => !session.IsRoleAvailable(TitleSceneController.TrainingRole.Fireman),
                15f,
                "Fireman reservation propagation");
            if (failed)
            {
                yield break;
            }

            Button firemanButton = FindButton(title.RoleSelect, "Fireman");
            if (firemanButton == null || firemanButton.interactable)
            {
                Fail("occupied Fireman UI button was not disabled");
                yield break;
            }

            roleRejected = false;
            if (!session.RequestRole(TitleSceneController.TrainingRole.Fireman))
            {
                Fail("duplicate-role validation request could not be sent");
                yield break;
            }
            yield return WaitFor(() => roleRejected, 8f, "duplicate role rejection");
            if (failed)
            {
                yield break;
            }
            if (session.LocalRole != TitleSceneController.TrainingRole.None)
            {
                Fail("duplicate Fireman role was assigned");
                yield break;
            }
            Log("ROLE_COLLISION_REJECTED_OK");
        }

        if (!ClickButton(title.RoleSelect, roleButton))
        {
            yield break;
        }
        yield return WaitFor(
            () => session.LocalRole == expectedRole && title.RoleInfo.activeSelf,
            12f,
            roleButton + " assignment");
        if (failed)
        {
            yield break;
        }
        Log("ROLE_ASSIGNED role=" + expectedRole);

        if (!ClickButton(title.RoleInfo, "Start"))
        {
            yield break;
        }
        yield return WaitFor(() => session.IsLocalReady, 10f, "ready-state propagation");
        if (!failed)
        {
            Log("READY_OK role=" + expectedRole);
        }
    }

    IEnumerator VerifyGameSynchronization()
    {
        if (!session.IsSessionActive || session.GetMembers().Count != 3)
        {
            Fail("Game loaded without an active three-member session");
            yield break;
        }

        TitleSceneController.TrainingRole expectedRole = ParticipantRole(participant);
        if (session.LocalRole != expectedRole || TitleSceneController.SelectedRole != expectedRole)
        {
            Fail("local role was not preserved into Game");
            yield break;
        }

        GameObject localPlayerObject =
            ScenarioSceneCatalog.FindPlayerObject(SceneManager.GetActiveScene());
        if (localPlayerObject == null)
        {
            Fail("Game Player object was not found");
            yield break;
        }
        Transform localPlayer = localPlayerObject.transform;
        foreach (PlayerMovement movement in
                 localPlayerObject.GetComponentsInChildren<PlayerMovement>(true))
        {
            movement.enabled = false;
        }
        foreach (MouseLook look in localPlayerObject.GetComponentsInChildren<MouseLook>(true))
        {
            look.enabled = false;
        }

        Vector3 spawn = localPlayer.position;
        Vector3 syncTarget = spawn + Vector3.right * (RoleSlot(expectedRole) * 2f);
        localPlayer.position = syncTarget;

        // Gameシーンの同期ロードを共通アンカーとして、全参加者が自分のスロットを
        // PositionHoldSecondsのあいだ保持する。先に判定を終えた参加者が役割別の移動を
        // 始めてしまい、後から判定する参加者が移動中の座標を観測するのを防ぐ。
        float holdUntil = Time.realtimeSinceStartup + PositionHoldSeconds;
        bool converged = false;
        string convergenceFailure = "remote convergence was never evaluated";
        while (Time.realtimeSinceStartup < holdUntil)
        {
            // 物理やコントローラによるドリフトを打ち消し、スロット位置を維持する。
            localPlayer.position = syncTarget;
            if (!converged)
            {
                converged = TryEvaluateRemoteConvergence(spawn, out convergenceFailure);
            }
            yield return new WaitForSecondsRealtime(0.05f);
        }
        localPlayer.position = syncTarget;

        if (!converged)
        {
            Fail(convergenceFailure);
            yield break;
        }
        Log("PLAYER_SYNC_OK remotes=2");

        if (participant == DebugParticipant.Host)
        {
            if (!GameMultiplayerController.TryNotifyReporterSituationShared())
            {
                Fail("Situation share command could not be submitted");
                yield break;
            }
            yield return WaitFor(
                () => TrainingCommunicationState.IsReporterSituationShared,
                10f,
                "Reporter situation sharing");
            if (failed)
            {
                yield break;
            }
            if (!GameMultiplayerController.TryNotifyEmergencyCallCompleted())
            {
                Fail("Report command could not be submitted");
                yield break;
            }
            Log("REPORT_COMMAND_SENT");
        }
        else if (participant == DebugParticipant.Fireman)
        {
            yield return ExerciseExtinguisher(localPlayerObject);
        }
        else
        {
            yield return ExerciseCustomerCommand(localPlayer);
        }
        if (failed)
        {
            yield break;
        }

        yield return WaitFor(
            () => GameMultiplayerController.Instance != null &&
                  GameMultiplayerController.Instance.IsReportCompleted,
            25f,
            "Report completion synchronization");
        yield return WaitFor(AnyFireExtinguished, 30f, "fire state synchronization");
        if (failed)
        {
            yield break;
        }

        if (participant == DebugParticipant.Host)
        {
            yield return WaitFor(
                () => playerCommandSenders.Count == 3 && sawCustomerCommand &&
                      sawExtinguishCommand && sawSprayCommand,
                20f,
                "Host receipt of player/customer/extinguish/spray commands");
        }
        else
        {
            yield return WaitFor(
                () => playerStateCount >= 3 && worldStateCount >= 3 &&
                      fireStateCount >= 1 && itemStateCount >= 1 &&
                      sprayStateCount >= 1,
                20f,
                "Slave receipt of player/world/fire/item/spray states");
        }
        if (failed)
        {
            yield break;
        }
        Log("GAME_STATE_SYNC_OK player=" + playerStateCount +
            " world=" + worldStateCount + " fire=" + fireStateCount +
            " item=" + itemStateCount + " spray=" + sprayStateCount);

        GameObject exit = null;
        try
        {
            exit = TrainingExitUtility.FindFirstExitTrigger(SceneManager.GetActiveScene());
        }
        catch (UnityException exception)
        {
            Fail("Exit tag lookup failed: " + exception.Message);
        }
        if (failed || exit == null)
        {
            if (!failed)
            {
                Fail("Exit object was not found");
            }
            yield break;
        }

        yield return MovePlayerNear(localPlayer, exit.transform.position, 0f);
        if (failed)
        {
            yield break;
        }

        float exitDeadline = Time.realtimeSinceStartup + 35f;
        while (GameMultiplayerController.Instance != null &&
               !GameMultiplayerController.Instance.IsTrainingFinished &&
               Time.realtimeSinceStartup < exitDeadline)
        {
            GameMultiplayerController.TryNotifyLocalExit();
            yield return new WaitForSecondsRealtime(0.2f);
        }

        if (GameMultiplayerController.Instance == null ||
            !GameMultiplayerController.Instance.IsTrainingFinished)
        {
            Fail("all-member Exit completion did not synchronize");
            yield break;
        }
        if (participant == DebugParticipant.Host && exitCommandSenders.Count != 3)
        {
            Fail("Host did not receive Exit commands from all three members");
            yield break;
        }
        Log("ALL_MEMBER_EXIT_OK");
    }

    /// <summary>
    /// 全リモートが役割スロットへ収束していればtrue。まだならfalseと理由を返す。
    /// 保持窓のあいだ繰り返し呼ばれるため、クローン未生成のような一時的な状態は
    /// 即失敗にせず「まだ収束していない」として扱う。
    /// </summary>
    bool TryEvaluateRemoteConvergence(Vector3 spawn, out string failure)
    {
        List<LanMultiplayerSession.SessionMember> members = session.GetMembers();
        if (members.Count != 3)
        {
            failure = "member list changed during Game synchronization test: count=" + members.Count;
            return false;
        }

        int remoteCount = 0;
        for (int i = 0; i < members.Count; i++)
        {
            LanMultiplayerSession.SessionMember member = members[i];
            TitleSceneController.TrainingRole memberRole = session.GetRole(member.Id);
            if (memberRole == TitleSceneController.TrainingRole.None)
            {
                failure = "a Game member has no role: " + member.Id;
                return false;
            }
            if (member.Id == session.LocalPeerId)
            {
                continue;
            }

            GameObject remote = GameObject.Find("RemotePlayer_" + member.Id);
            if (remote == null)
            {
                failure = "remote player clone was not created: " + member.Id;
                return false;
            }
            remoteCount++;
            Vector3 expected = spawn + Vector3.right * (RoleSlot(memberRole) * 2f);
            Vector2 actualHorizontal = new Vector2(remote.transform.position.x, remote.transform.position.z);
            Vector2 expectedHorizontal = new Vector2(expected.x, expected.z);
            if (Vector2.Distance(actualHorizontal, expectedHorizontal) > 0.8f)
            {
                failure = "remote player position did not converge for role " + memberRole +
                          ": actual=" + remote.transform.position + " expected=" + expected;
                return false;
            }
        }

        if (remoteCount != 2)
        {
            failure = "expected two remote player clones, got " + remoteCount;
            return false;
        }

        failure = string.Empty;
        return true;
    }

    IEnumerator ExerciseExtinguisher(GameObject localPlayerObject)
    {
        PlayerExtinguisherController controller =
            localPlayerObject.GetComponentInChildren<PlayerExtinguisherController>(true);
        if (controller == null)
        {
            Fail("PlayerExtinguisherController was not found");
            yield break;
        }

        GameObject extinguisher = FindExtinguisherObject();
        if (extinguisher == null)
        {
            Fail("fire_extinguisher object was not found");
            yield break;
        }

        yield return MovePlayerNear(localPlayerObject.transform, extinguisher.transform.position, 1f);
        if (failed)
        {
            yield break;
        }
        if (!GameMultiplayerController.TryRequestExtinguisherPickup(controller, extinguisher))
        {
            Fail("extinguisher pickup request could not be submitted");
            yield break;
        }
        yield return WaitFor(() => controller.HeldExtinguisher != null, 10f, "extinguisher ownership");
        if (failed)
        {
            yield break;
        }
        Log("EXTINGUISHER_PICKUP_OK");

        yield return ExercisePreparationSync(controller, extinguisher);
        if (failed)
        {
            yield break;
        }

        FireExtinguishable fire = FindExtinguishableFire();
        if (fire == null)
        {
            Fail("no extinguishable fire remained for the smoke test");
            yield break;
        }
        FireSpreadController spread = fire.GetComponent<FireSpreadController>();
        Log("FIRE_TARGET_READY radius=" +
            (spread != null ? spread.CurrentRadius.ToString("F3") : "none") +
            " requiredSpray=" + fire.requiredSprayTime.ToString("F3"));
        yield return MovePlayerNear(localPlayerObject.transform, fire.transform.position, 2f);
        if (failed)
        {
            yield break;
        }

        for (int i = 0; i < 30 && !fire.IsExtinguished; i++)
        {
            if (!GameMultiplayerController.TrySubmitExtinguisherHit(
                    fire,
                    fire.transform.position,
                    0.1f))
            {
                Fail("extinguisher hit request could not be submitted");
                yield break;
            }
            // 噴射演出の配信は送信間隔で間引かれるので、放射中は毎回要求する。
            if (!GameMultiplayerController.TrySubmitExtinguisherSpray(
                    controller,
                    extinguisher,
                    fire.transform.position))
            {
                Fail("extinguisher spray effect could not be submitted");
                yield break;
            }
            yield return new WaitForSecondsRealtime(0.08f);
        }
        yield return WaitFor(() => fire.IsExtinguished, 10f, "authoritative fire extinguish");
        if (!failed)
        {
            Log("FIRE_EXTINGUISH_OK");
        }
    }

    /// <summary>
    /// 安全ピン抜きとホース抜きがHost経由で確定し、消火器の実体へ反映されるかを確認する。
    /// 段階が配信されないと他プレイヤーの画面で収納ポーズのままになる。
    /// </summary>
    IEnumerator ExercisePreparationSync(
        PlayerExtinguisherController controller,
        GameObject extinguisher)
    {
        ExtinguisherAnimationController animation =
            extinguisher.GetComponentInChildren<ExtinguisherAnimationController>(true);
        if (animation == null)
        {
            Fail("ExtinguisherAnimationController was not found on the extinguisher");
            yield break;
        }

        if (!controller.TryAdvanceHeldExtinguisherPreparation())
        {
            Fail("safety pin request could not be submitted");
            yield break;
        }
        yield return WaitFor(
            () => animation.IsPinPulled,
            10f,
            "networked safety pin pull");
        if (failed)
        {
            yield break;
        }

        if (!controller.TryAdvanceHeldExtinguisherPreparation())
        {
            Fail("hose pull request could not be submitted");
            yield break;
        }
        yield return WaitFor(
            () => controller.IsReadyToDischarge,
            10f,
            "networked hose pull");
        if (!failed)
        {
            Log("EXTINGUISHER_PREPARATION_OK");
        }
    }

    IEnumerator ExerciseCustomerCommand(Transform localPlayer)
    {
        CustomerAgentMove[] customers = FindObjectsByType<CustomerAgentMove>(
            FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        CustomerAgentMove customer = null;
        for (int i = 0; i < customers.Length; i++)
        {
            if (customers[i].gameObject.scene == SceneManager.GetActiveScene())
            {
                customer = customers[i];
                break;
            }
        }
        if (customer == null)
        {
            Fail("CustomerAgentMove was not found");
            yield break;
        }

        yield return MovePlayerNear(localPlayer, customer.transform.position, 2f);
        if (failed)
        {
            yield break;
        }
        if (!GameMultiplayerController.TrySubmitCustomerCommand(Vector3.right, false) ||
            !GameMultiplayerController.TrySubmitCustomerCommand(Vector3.forward, true))
        {
            Fail("customer commands could not be submitted");
            yield break;
        }
        Log("CUSTOMER_COMMANDS_SENT");
    }

    IEnumerator MovePlayerNear(Transform player, Vector3 worldTarget, float horizontalOffset)
    {
        if (player == null)
        {
            Fail("cannot move a missing local player");
            yield break;
        }

        Vector3 target = worldTarget;
        target.y = player.position.y;
        target.z += horizontalOffset;
        int stepCount = 0;
        while (HorizontalDistance(player.position, target) > 0.15f && stepCount < 80)
        {
            Vector3 delta = target - player.position;
            delta.y = 0f;
            player.position += Vector3.ClampMagnitude(delta, 7f);
            stepCount++;
            yield return new WaitForSecondsRealtime(0.09f);
        }

        if (HorizontalDistance(player.position, target) > 0.5f)
        {
            Fail("local player could not reach debug target " + target);
            yield break;
        }
        yield return new WaitForSecondsRealtime(0.2f);
    }

    IEnumerator VerifySynchronizedReturnToTitle()
    {
        if (participant == DebugParticipant.Host)
        {
            yield return new WaitForSecondsRealtime(1f);
            if (!GameMultiplayerController.TryRequestReturnToTitle())
            {
                Fail("Host could not request return to Title");
                yield break;
            }
        }

        yield return WaitFor(
            () => SceneManager.GetActiveScene().name == "Title",
            20f,
            "synchronized return to Title");
        if (failed)
        {
            yield break;
        }
        if (participant != DebugParticipant.Host && !sawReturnTitleState)
        {
            Fail("Slave returned to Title without receiving RETURN_TITLE state");
            yield break;
        }
        yield return new WaitForSecondsRealtime(0.5f);
        if (session.IsSessionActive)
        {
            Fail("LAN session remained active after Title return");
            yield break;
        }
        Log("RETURN_TITLE_SYNC_OK");
    }

    IEnumerator VerifyScenarioRequired(TitleSceneController title)
    {
        if (!ClickButton(title.TitlePanel, "Start"))
        {
            yield break;
        }
        yield return WaitFor(() => title.ModeSelect.activeSelf, 3f, "Title -> ModeSelect");
        if (!ClickButton(title.ModeSelect, "Single"))
        {
            yield break;
        }
        yield return null;
        if (!IsScenarioRequiredShown(title, "Single"))
        {
            yield break;
        }

        if (!ClickButton(title.TitlePanel, "Start"))
        {
            yield break;
        }
        yield return WaitFor(() => title.ModeSelect.activeSelf, 3f, "Title -> ModeSelect");
        if (!ClickButton(title.ModeSelect, "Multi"))
        {
            yield break;
        }
        yield return WaitFor(() => title.MultiPlay.activeSelf, 3f, "ModeSelect -> MultiPlay");
        if (!ClickButton(title.MultiPlay, "Host"))
        {
            yield break;
        }
        yield return null;
        if (!IsScenarioRequiredShown(title, "Host"))
        {
            yield break;
        }
        Log("SCENARIO_REQUIRED_OK");

        if (participant != DebugParticipant.Host)
        {
            yield break;
        }

        string scenarioPath = ResolveScenarioPath(Environment.GetCommandLineArgs());
        if (string.IsNullOrEmpty(scenarioPath))
        {
            Fail("scenario file not found; pass " + ScenarioArgumentPrefix + "<path>");
            yield break;
        }
        if (!ScenarioFileSystem.TryLoadFromPath(
                scenarioPath,
                out ScenarioDefinition scenario,
                out string loadedPath,
                out string error))
        {
            Fail("scenario load failed: " + error);
            yield break;
        }

        title.UseTitleScenario(scenario, loadedPath);
        yield return null;
        Log("SCENARIO_LOADED path=" + loadedPath);
    }

    bool IsScenarioRequiredShown(TitleSceneController title, string route)
    {
        if (!title.TitlePanel.activeSelf || title.RoleSelect.activeSelf || title.HostRoom.activeSelf)
        {
            Fail(route + " proceeded without a loaded scenario");
            return false;
        }

        TMP_Text message = title.LoadedScenarioText;
        if (message == null || !message.gameObject.activeInHierarchy ||
            message.text != TitleSceneController.ScenarioRequiredMessage)
        {
            Fail(route + " did not show the scenario required message");
            return false;
        }
        return true;
    }

    static string ResolveScenarioPath(string[] arguments)
    {
        if (arguments != null)
        {
            for (int i = 0; i < arguments.Length; i++)
            {
                string argument = arguments[i] ?? string.Empty;
                if (argument.StartsWith(ScenarioArgumentPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    string requested = argument.Substring(ScenarioArgumentPrefix.Length).Trim('"');
                    return string.IsNullOrWhiteSpace(requested)
                        ? string.Empty
                        : Path.GetFullPath(requested);
                }
            }
        }

        DirectoryInfo directory = Directory.GetParent(Application.dataPath);
        for (int depth = 0; directory != null && depth <= DefaultScenarioSearchDepth; depth++)
        {
            string candidate = Path.Combine(directory.FullName, DefaultScenarioRelativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }
            directory = directory.Parent;
        }

        return string.Empty;
    }

    IEnumerator WaitFor(Func<bool> condition, float timeoutSeconds, string operation)
    {
        float deadline = Time.realtimeSinceStartup + timeoutSeconds;
        while (!failed && Time.realtimeSinceStartup < deadline)
        {
            bool complete = false;
            try
            {
                complete = condition != null && condition();
            }
            catch (Exception exception)
            {
                Fail(operation + " threw " + exception.GetType().Name + ": " + exception.Message);
                yield break;
            }
            if (complete)
            {
                yield break;
            }
            yield return new WaitForSecondsRealtime(0.05f);
        }

        if (!failed)
        {
            Fail(operation + " timed out after " + timeoutSeconds + " seconds");
        }
    }

    bool ClickButton(GameObject panel, string buttonName)
    {
        Button button = FindButton(panel, buttonName);
        if (button == null)
        {
            Fail("button was not found: " + buttonName);
            return false;
        }
        if (!button.interactable)
        {
            Fail("button was not interactable: " + buttonName);
            return false;
        }

        Log("CLICK panel=" + panel.name + " button=" + buttonName);
        button.onClick.Invoke();
        return true;
    }

    static Button FindButton(GameObject panel, string buttonName)
    {
        if (panel == null)
        {
            return null;
        }
        Button[] buttons = panel.GetComponentsInChildren<Button>(true);
        for (int i = 0; i < buttons.Length; i++)
        {
            if (buttons[i].gameObject.name == buttonName)
            {
                return buttons[i];
            }
        }
        return null;
    }

    static Button FindJoinableRoomButton(GameObject slaveRoom)
    {
        if (slaveRoom == null)
        {
            return null;
        }
        Button[] buttons = slaveRoom.GetComponentsInChildren<Button>(true);
        for (int i = 0; i < buttons.Length; i++)
        {
            if (buttons[i].gameObject.activeInHierarchy && buttons[i].interactable &&
                buttons[i].gameObject.name.StartsWith("Room_", StringComparison.Ordinal))
            {
                return buttons[i];
            }
        }
        return null;
    }

    static GameObject FindExtinguisherObject()
    {
        Scene activeScene = SceneManager.GetActiveScene();
        ScenarioObjectMarker[] markers = FindObjectsByType<ScenarioObjectMarker>(
            FindObjectsInactive.Exclude,
            FindObjectsSortMode.None);
        for (int i = 0; i < markers.Length; i++)
        {
            ScenarioObjectMarker marker = markers[i];
            if (marker.gameObject.scene == activeScene &&
                marker.gameObject.activeInHierarchy &&
                marker.Record != null &&
                marker.Record.kind == ScenarioObjectKind.Extinguisher)
            {
                return marker.gameObject;
            }
        }

        Transform[] transforms = FindObjectsByType<Transform>(
            FindObjectsInactive.Exclude,
            FindObjectsSortMode.None);
        for (int i = 0; i < transforms.Length; i++)
        {
            Transform candidate = transforms[i];
            GameObject root =
                PlayerExtinguisherController.ResolveExtinguisherRoot(candidate);
            if (root == null)
            {
                bool candidateNameMatches =
                    candidate.name.IndexOf(
                        "fire_extinguisher",
                        StringComparison.OrdinalIgnoreCase) >= 0 ||
                    candidate.name.IndexOf(
                        "Extinguisher",
                        StringComparison.OrdinalIgnoreCase) >= 0;
                bool candidateTagged = false;
                try
                {
                    candidateTagged = candidate.CompareTag("Extinguisher");
                }
                catch (UnityException)
                {
                    candidateTagged = false;
                }

                if ((candidateNameMatches || candidateTagged) &&
                    candidate.gameObject.scene == activeScene &&
                    candidate.GetComponentInParent<Canvas>(true) == null &&
                    candidate.GetComponentInParent<PlayerExtinguisherController>(true) == null)
                {
                    return candidate.gameObject;
                }
            }

            if (root == null ||
                root.scene != activeScene ||
                root.GetComponentInParent<Canvas>(true) != null ||
                root.GetComponentInParent<PlayerExtinguisherController>(true) != null)
            {
                continue;
            }

            bool nameMatches =
                candidate.name.IndexOf(
                    "fire_extinguisher",
                    StringComparison.OrdinalIgnoreCase) >= 0 ||
                root.name.IndexOf(
                    "Extinguisher",
                    StringComparison.OrdinalIgnoreCase) >= 0;
            bool tagged = false;
            try
            {
                tagged = root.CompareTag("Extinguisher") ||
                         candidate.CompareTag("Extinguisher");
            }
            catch (UnityException)
            {
                tagged = false;
            }

            if (nameMatches || tagged)
            {
                return root;
            }
        }
        return null;
    }

    static FireExtinguishable FindExtinguishableFire()
    {
        Scene activeScene = SceneManager.GetActiveScene();
        FireExtinguishable[] fires = FindObjectsByType<FireExtinguishable>(
            FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        for (int i = 0; i < fires.Length; i++)
        {
            if (fires[i].gameObject.scene == activeScene && fires[i].CanBeExtinguished)
            {
                return fires[i];
            }
        }
        return null;
    }

    static bool AnyFireExtinguished()
    {
        Scene activeScene = SceneManager.GetActiveScene();
        FireExtinguishable[] fires = FindObjectsByType<FireExtinguishable>(
            FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        for (int i = 0; i < fires.Length; i++)
        {
            if (fires[i].gameObject.scene == activeScene && fires[i].IsExtinguished)
            {
                return true;
            }
        }
        return false;
    }

    void HandleRoleRejected(string reason)
    {
        roleRejected = true;
        Log("ROLE_REJECT_EVENT reason=" + reason);
    }

    void HandleGameCommand(string senderId, string command)
    {
        if (string.IsNullOrEmpty(command))
        {
            return;
        }
        if (command.StartsWith("PLAYER|", StringComparison.Ordinal))
        {
            playerCommandSenders.Add(senderId);
        }
        else if (command.StartsWith("CUSTOMER|", StringComparison.Ordinal))
        {
            sawCustomerCommand = true;
        }
        else if (command.StartsWith("SPRAY|", StringComparison.Ordinal))
        {
            sawSprayCommand = true;
        }
        else if (command.StartsWith("EXTINGUISH|", StringComparison.Ordinal))
        {
            sawExtinguishCommand = true;
        }
        else if (command == "EXIT")
        {
            exitCommandSenders.Add(senderId);
        }
    }

    void HandleGameState(string sourceId, string state)
    {
        if (string.IsNullOrEmpty(state))
        {
            return;
        }
        if (state.StartsWith("PLAYER|", StringComparison.Ordinal))
        {
            playerStateCount++;
        }
        else if (state.StartsWith("WORLD|", StringComparison.Ordinal))
        {
            worldStateCount++;
        }
        else if (state.StartsWith("FIRE|", StringComparison.Ordinal) || state == "FIRE")
        {
            fireStateCount++;
        }
        else if (state.StartsWith("ITEM|", StringComparison.Ordinal))
        {
            itemStateCount++;
        }
        else if (state.StartsWith("SPRAY|", StringComparison.Ordinal))
        {
            sprayStateCount++;
        }
        else if (state == "RETURN_TITLE")
        {
            sawReturnTitleState = true;
        }
    }

    static TitleSceneController.TrainingRole ParticipantRole(DebugParticipant value)
    {
        switch (value)
        {
            case DebugParticipant.Host:
                return TitleSceneController.TrainingRole.Report;
            case DebugParticipant.Fireman:
                return TitleSceneController.TrainingRole.Fireman;
            case DebugParticipant.Escort:
                return TitleSceneController.TrainingRole.Escort;
            default:
                return TitleSceneController.TrainingRole.None;
        }
    }

    static int RoleSlot(TitleSceneController.TrainingRole role)
    {
        switch (role)
        {
            case TitleSceneController.TrainingRole.Report:
                return 0;
            case TitleSceneController.TrainingRole.Fireman:
                return 1;
            case TitleSceneController.TrainingRole.Escort:
                return 2;
            default:
                return 0;
        }
    }

    static float HorizontalDistance(Vector3 left, Vector3 right)
    {
        return Vector2.Distance(
            new Vector2(left.x, left.z),
            new Vector2(right.x, right.z));
    }

    void Log(string message)
    {
        Debug.Log(LogPrefix + " " + message);
    }

    void Fail(string reason)
    {
        if (failed || quitting)
        {
            return;
        }
        failed = true;
        Debug.LogError(LogPrefix + " FAIL participant=" + participant + " reason=" + reason);
        StartCoroutine(QuitAfterDelay(2));
    }

    IEnumerator QuitAfterDelay(int exitCode)
    {
        if (quitting)
        {
            yield break;
        }
        quitting = true;
        yield return new WaitForSecondsRealtime(0.5f);
        Application.Quit(exitCode);
    }
}
