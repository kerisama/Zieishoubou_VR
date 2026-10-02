using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace VRTraining.MVP
{
    public sealed class TrainingPrototypeController : MonoBehaviour
    {
        enum ScreenMode
        {
            RoleSelect,
            Playing,
            Call119,
            Broadcast,
            RouteChoice,
            Paused,
            Results
        }

        [SerializeField, Tooltip("未指定時は設計書 v2.1 の既定値を使用します")]

        ScenarioData scenario;
        TrainingWorld world;
        PrototypeFirstPersonController player;
        FireScenarioController fireController;
        EvacuationNpcManager evacuationNpcs;
        EmployeeNpcManager employeeNpcs;
        CommunicationEventBus communicationBus;
        ScreenMode screenMode = ScreenMode.RoleSelect;
        ScreenMode modeBeforePause = ScreenMode.Playing;
        OfficialTrainingResult scoreResult;
        float sessionStartTime;
        float movementSpeed = 1.4f;
        VignetteStrength vignetteStrength = VignetteStrength.Weak;
        TurnMode turnMode = TurnMode.Snap45;
        float notificationUntil;
        string notification = string.Empty;
        string sessionLogPath = string.Empty;
        bool callAddressCorrect = true;
        bool callFireCorrect = true;
        bool callPeopleCorrect = true;
        bool broadcastFloor = true;
        bool broadcastSafeRoute = true;
        bool broadcastNoElevator = true;
        bool extinguisherEquipped;
        bool dischargeActive;
        float dischargeStartTime;
        float unsafeContinuationTime;
        bool unsafeContinuationLogged;
        bool smokeEntryLogged;
        RoleActionId? highlightedAction;
        string highlightedTargetKey;
        RoleActionId? passiveBlockedAction;
        float passiveBlockedSince;
        readonly HashSet<TrainingRole> preparedNpcExtinguishers = new HashSet<TrainingRole>();
        Vector2 resultScroll;
        GUIStyle titleStyle;
        GUIStyle headingStyle;
        GUIStyle labelStyle;
        GUIStyle smallStyle;
        GUIStyle centeredStyle;
        GUIStyle buttonStyle;

        public TrainingSessionState State { get; private set; }
        public ActionLogger Logger { get; private set; }
        public ScenarioData Scenario => scenario;
        public bool IsSessionRunning =>
            State != null &&
            State.EndReason == SessionEndReason.None &&
            screenMode != ScreenMode.RoleSelect &&
            screenMode != ScreenMode.Results &&
            screenMode != ScreenMode.Paused;
        public bool AcceptsPlayerMovement => screenMode == ScreenMode.Playing && IsSessionRunning;

        void Awake()
        {
            Application.targetFrameRate = 120;
            QualitySettings.vSyncCount = 0;
            scenario = ScenarioLoader.LoadS01OrDefault();
            world = TrainingWorldBuilder.Build(transform, scenario);
            CreatePlayer();
            SetCursorForUi(true);
        }

        void CreatePlayer()
        {
            var playerObject = new GameObject("MVP_Player");
            playerObject.transform.SetParent(transform, false);
            playerObject.AddComponent<CharacterController>();
            player = playerObject.AddComponent<PrototypeFirstPersonController>();
            player.Initialize(this);
            player.MovementSpeed = movementSpeed;
            player.SetTitleView();
        }

        void StartSession(TrainingRole role)
        {
            var mode = TrainingMode.SinglePlayer;
            State = new TrainingSessionState
            {
                SessionId = ActionLogger.CreateSessionId(DateTime.Now, scenario.scenarioId, mode),
                ScenarioId = scenario.scenarioId,
                RandomSeed = scenario.randomSeed,
                TimeLimitSeconds = scenario.timeLimitSeconds,
                PlayerRole = role,
                Mode = mode,
                MovementSpeed = movementSpeed,
                VignetteStrength = vignetteStrength,
                TurnMode = turnMode,
                Phase = SessionPhase.AlarmAndInspection,
                AlarmActive = true,
                CustomerTotal = scenario.customers.total,
                Remaining = scenario.customers.total
            };
            float initialArea = scenario.fire != null ? Mathf.Max(0.01f, scenario.fire.initialArea) : 0.6f;
            State.Fire.Area = initialArea;
            State.Fire.Radius = Mathf.Sqrt(initialArea / Mathf.PI);
            State.Fire.IsExtinguishable = scenario.fire == null || !scenario.fire.forceExtinguishFailure;
            Logger = ActionLogger.StartSession(State.SessionId);
            sessionLogPath = Logger.SessionDirectory;
            communicationBus = new CommunicationEventBus(Logger);
            communicationBus.OnMessage += OnCommunicationMessage;
            sessionStartTime = Time.time;
            screenMode = ScreenMode.Playing;
            player.MovementSpeed = movementSpeed;
            player.Teleport(world.PlayerSpawns[role], role == TrainingRole.Reporter ? 180f : 0f);
            SetCursorForUi(false);

            fireController = world.FireRoot.gameObject.AddComponent<FireScenarioController>();
            fireController.Initialize(this, world.FlameVisual, world.SmokeVisual, scenario);

            var customerManagerObject = new GameObject("EvacuationNpcManager");
            customerManagerObject.transform.SetParent(transform, false);
            evacuationNpcs = customerManagerObject.AddComponent<EvacuationNpcManager>();
            evacuationNpcs.Initialize(this, world, scenario);

            var employeeManagerObject = new GameObject("EmployeeNpcManager");
            employeeManagerObject.transform.SetParent(transform, false);
            employeeNpcs = employeeManagerObject.AddComponent<EmployeeNpcManager>();
            employeeNpcs.Initialize(this, world, role, scenario.randomSeed);

            Logger.LogEvent(
                0f,
                "System",
                "TrainingSessionManager",
                role,
                "SessionStart",
                scenario.scenarioId,
                player.transform.position,
                new Dictionary<string, object>
                {
                    { "scenario", scenario.scenarioId },
                    { "mode", "SinglePlayer" },
                    { "playerRole", ActionCatalog.RoleName(role) },
                    { "randomSeed", scenario.randomSeed },
                    { "movementSpeed", movementSpeed },
                    { "vignetteStrength", vignetteStrength.ToString() },
                    { "turnMode", turnMode.ToString() }
                },
                true);
            Logger.LogEvent(
                0f,
                "System",
                "FireAlarmPanel",
                TrainingRole.None,
                "AlarmActivated",
                "AlarmPanel",
                world.GetStation("AlarmPanel").InteractionPoint,
                new Dictionary<string, object>
                {
                    { "zoneCode", scenario.fire.zoneCode },
                    { "zoneName", scenario.fire.zoneName }
                },
                true);

            InvokeRepeating(nameof(SessionTick), 0.5f, 0.5f);
            Notify("自動火災報知設備が発報しました。自分の担当手順を開始してください。", 5f);
        }

        void Update()
        {
            if (State != null && State.EndReason == SessionEndReason.None && screenMode != ScreenMode.Paused)
            {
                State.ElapsedTime = Mathf.Max(0f, Time.time - sessionStartTime);
            }

            if (screenMode == ScreenMode.Playing)
            {
                if (WasEscapePressed())
                {
                    PauseSession();
                    return;
                }

                UpdateHighlight();
                if (WasInteractPressed() || WasContextActionPressed())
                {
                    TryPlayerAction();
                }

                HandleExtinguisherInput();
            }
            else if (screenMode == ScreenMode.Paused && WasEscapePressed())
            {
                ResumeSession();
            }
            else if ((screenMode == ScreenMode.Call119 ||
                      screenMode == ScreenMode.Broadcast ||
                      screenMode == ScreenMode.RouteChoice) && WasEscapePressed())
            {
                screenMode = ScreenMode.Playing;
                SetCursorForUi(false);
            }
        }

        void SessionTick()
        {
            if (!IsSessionRunning || State == null) return;
            State.ElapsedTime = Mathf.Max(0f, Time.time - sessionStartTime);

            RoleActionDefinition next = GetNextPlayerAction();
            if (next != null && !State.CanExecute(next.Id))
            {
                State.WaitTime += 0.5f;
                BeginPassiveWait(next);
            }
            else
            {
                EndPassiveWait();
            }

            ApplySmokeEffects();
            LogSnapshots();

            if (State.ElapsedTime >= State.TimeLimitSeconds)
            {
                FinishSession(SessionEndReason.TimedOut);
            }
        }

        void ApplySmokeEffects()
        {
            if (player == null || world == null) return;
            float smokeRadius = State.Fire.Radius * (1f + (int)State.Fire.SmokeLevel * 0.65f) + 1.5f;
            float distance = Vector3.Distance(player.transform.position, world.FireRoot.position);
            bool inSmoke = distance <= smokeRadius;
            player.SmokeSpeedMultiplier = inSmoke && State.Fire.SmokeLevel >= SmokeLevel.Lower
                ? State.Fire.SmokeLevel == SmokeLevel.Full ? 0.4f : 0.7f
                : 1f;

            if (inSmoke && State.Fire.SmokeLevel >= SmokeLevel.Lower && !smokeEntryLogged)
            {
                smokeEntryLogged = true;
                State.AddPenalty(
                    ScoreCategory.Safety,
                    "SmokeLowerEntry",
                    2,
                    State.ElapsedTime,
                    "煙が下層まで降下した区域へ進入しました。姿勢を低くし、直ちに安全な経路へ退避してください。");
                Logger?.LogEvent(
                    State.ElapsedTime,
                    "Player",
                    "P1",
                    State.PlayerRole,
                    "SmokeLowerEntered",
                    "Backyard_2F",
                    player.transform.position,
                    null,
                    false);
            }

            if (inSmoke && State.Fire.SmokeLevel == SmokeLevel.Full)
            {
                State.FullSmokeExposure += 0.5f;
                if (State.FullSmokeExposure >= 10f)
                {
                    State.AddPenalty(
                        ScoreCategory.Safety,
                        "FullSmokeFailure",
                        8,
                        State.ElapsedTime,
                        "煙が充満した区域に10秒以上滞在しました。煙から離れる判断を優先してください。");
                    FinishSession(SessionEndReason.SmokeExposure);
                }
            }
            else
            {
                State.FullSmokeExposure = 0f;
            }
        }

        void LogSnapshots()
        {
            Logger?.LogSnapshot(
                State.ElapsedTime,
                "P1",
                "Player",
                State.PlayerRole,
                player.transform.position,
                player.transform.eulerAngles.y,
                "Active",
                string.Empty,
                State.Fire.SmokeLevel,
                player.CumulativeDistance);

            if (evacuationNpcs != null)
            {
                IReadOnlyList<PrototypeCustomerAgent> customers = evacuationNpcs.Customers;
                for (int i = 0; i < customers.Count; i++)
                {
                    PrototypeCustomerAgent customer = customers[i];
                    Logger?.LogSnapshot(
                        State.ElapsedTime,
                        customer.AgentId,
                        "Customer",
                        TrainingRole.None,
                        customer.transform.position,
                        customer.transform.eulerAngles.y,
                        customer.State.ToString(),
                        customer.SubState.ToString(),
                        State.Fire.SmokeLevel,
                        customer.CumulativeDistance);
                }
            }

            if (employeeNpcs != null)
            {
                foreach (KeyValuePair<TrainingRole, Transform> pair in employeeNpcs.Avatars)
                {
                    Logger?.LogSnapshot(
                        State.ElapsedTime,
                        "NPC_" + pair.Key,
                        "Employee",
                        pair.Key,
                        pair.Value.position,
                        pair.Value.eulerAngles.y,
                        "ExecutingStandardProcedure",
                        string.Empty,
                        State.Fire.SmokeLevel,
                        employeeNpcs.GetCumulativeDistance(pair.Key));
                }
            }
        }

        void TryPlayerAction()
        {
            RoleActionDefinition next = GetNextPlayerAction();
            if (next == null)
            {
                Notify("担当役割の手順は完了しています。他役割からの報告を待ってください。", 3f);
                return;
            }

            if (!State.CanExecute(next.Id))
            {
                LogBlocked(next, ActionGate.BlockReason(next.Id, State));
                return;
            }

            string targetKey = GetCurrentTargetKey(next.Id);
            TrainingStation station = world.GetStation(targetKey);
            float range = InteractionRange(next.Id);
            if (station != null && Vector3.Distance(player.transform.position, station.InteractionPoint) > range)
            {
                LogBlocked(next, station.DisplayName + "へ近づいてください");
                return;
            }

            if (next.Id == RoleActionId.UseExtinguisher)
            {
                if (!extinguisherEquipped)
                {
                    extinguisherEquipped = true;
                    ClearHighlight();
                    Logger.LogEvent(
                        State.ElapsedTime,
                        "Player",
                        "P1",
                        State.PlayerRole,
                        "ExtinguisherPickedUp",
                        "Extinguisher",
                        player.transform.position,
                        null,
                        true);
                    Logger.LogEvent(
                        State.ElapsedTime,
                        "Player",
                        "P1",
                        State.PlayerRole,
                        "PinPulled",
                        "Extinguisher",
                        player.transform.position,
                        new Dictionary<string, object> { { "automaticForPcPrototype", true } },
                        true);
                    Notify("消火器を取得しピンを抜きました。火元から3〜5mで根元に照準を合わせ、左クリックを3秒間保持してください。", 6f);
                }
                else
                {
                    Notify("炎の根元に照準を合わせ、左クリックを3秒間保持してください。", 3f);
                }

                return;
            }

            switch (next.Id)
            {
                case RoleActionId.Call119:
                    Logger.LogEvent(
                        State.ElapsedTime,
                        "Player",
                        "P1",
                        State.PlayerRole,
                        "Call119Opened",
                        "Phone",
                        player.transform.position,
                        new Dictionary<string, object> { { "simulationOnly", true } },
                        true);
                    screenMode = ScreenMode.Call119;
                    SetCursorForUi(true);
                    break;
                case RoleActionId.Broadcast:
                    screenMode = ScreenMode.Broadcast;
                    SetCursorForUi(true);
                    break;
                case RoleActionId.SelectRoute:
                    screenMode = ScreenMode.RouteChoice;
                    SetCursorForUi(true);
                    break;
                default:
                    ExecuteAction(State.PlayerRole, next.Id, "Player", "P1", player.transform.position);
                    break;
            }
        }

        void HandleExtinguisherInput()
        {
            if (State == null || State.PlayerRole != TrainingRole.Firefighter) return;

            if (State.ExtinguisherUsed && !State.AbortReported)
            {
                if (IsPrimaryButtonHeld())
                {
                    unsafeContinuationTime += Time.deltaTime;
                    if (unsafeContinuationTime >= 0.8f && !unsafeContinuationLogged)
                    {
                        unsafeContinuationLogged = true;
                        State.AddPenalty(
                            ScoreCategory.Safety,
                            "UnsafeContinuation",
                            1,
                            State.ElapsedTime,
                            "消火不能判定後も放射を継続しました。消火を断念し、安全な場所へ退避して報告してください。");
                        Logger.LogEvent(
                            State.ElapsedTime,
                            "Player",
                            "P1",
                            State.PlayerRole,
                            "UnsafeContinuation",
                            "Fire_Backyard_2F",
                            player.transform.position,
                            null,
                            false);
                    }
                }
                else
                {
                    unsafeContinuationTime = 0f;
                }

                return;
            }

            if (!extinguisherEquipped || State.ExtinguisherUsed || !State.CanExecute(RoleActionId.UseExtinguisher))
            {
                return;
            }

            float distance = Vector3.Distance(player.transform.position, world.FireRoot.position);
            if (distance > 5.25f)
            {
                if (dischargeActive) EndIncompleteDischarge();
                return;
            }

            Vector3 cameraPosition = player.PlayerCamera.transform.position;
            Vector3 toBase = (world.FireRoot.position + Vector3.up * 0.35f - cameraPosition).normalized;
            Vector3 toUpperFlame = (world.FireRoot.position + Vector3.up * 2.2f - cameraPosition).normalized;
            float baseAlignment = Vector3.Dot(player.PlayerCamera.transform.forward, toBase);
            float upperAlignment = Vector3.Dot(player.PlayerCamera.transform.forward, toUpperFlame);
            bool aimedAtFire = Mathf.Max(baseAlignment, upperAlignment) >= 0.94f;
            bool aimedAtBase = baseAlignment >= upperAlignment && baseAlignment >= 0.94f;
            if (!aimedAtFire)
            {
                if (dischargeActive) EndIncompleteDischarge();
                return;
            }

            if (IsPrimaryButtonHeld())
            {
                if (!dischargeActive)
                {
                    dischargeActive = true;
                    dischargeStartTime = Time.time;
                    Logger.LogEvent(
                        State.ElapsedTime,
                        "Player",
                        "P1",
                        State.PlayerRole,
                        "DischargeStart",
                        "Fire_Backyard_2F",
                        player.transform.position,
                        new Dictionary<string, object>
                        {
                            { "distance", distance },
                            { "aim", aimedAtBase ? "base" : "upper" }
                        },
                        aimedAtBase);
                    if (distance < 3f)
                    {
                        State.AddPenalty(
                            ScoreCategory.Safety,
                            "TooCloseToFire",
                            1,
                            State.ElapsedTime,
                            "火元から3m未満で放射しました。退路を背にして3〜5mの安全距離を保ってください。");
                    }
                    if (!aimedAtBase)
                    {
                        State.AddPenalty(
                            ScoreCategory.Safety,
                            "AimNotAtBase",
                            1,
                            State.ElapsedTime,
                            "ノズルが炎の上部へ向いていました。消火剤は炎の根元を狙って放射してください。");
                    }
                }

                if (Time.time - dischargeStartTime >= 3f)
                {
                    float duration = Time.time - dischargeStartTime;
                    dischargeActive = false;
                    Logger.LogEvent(
                        State.ElapsedTime,
                        "Player",
                        "P1",
                        State.PlayerRole,
                        "DischargeEnd",
                        "Fire_Backyard_2F",
                        player.transform.position,
                        new Dictionary<string, object> { { "duration", duration } },
                        true);
                    ExecuteAction(
                        State.PlayerRole,
                        RoleActionId.UseExtinguisher,
                        "Player",
                        "P1",
                        player.transform.position);
                    Notify("炎は拡大しており消火不能です。直ちに退避し、失敗を報告してください。", 6f);
                }
            }
            else if (dischargeActive)
            {
                EndIncompleteDischarge();
            }
        }

        void EndIncompleteDischarge()
        {
            float duration = Mathf.Max(0f, Time.time - dischargeStartTime);
            dischargeActive = false;
            Logger?.LogEvent(
                State.ElapsedTime,
                "Player",
                "P1",
                State.PlayerRole,
                "DischargeEnd",
                "Fire_Backyard_2F",
                player.transform.position,
                new Dictionary<string, object> { { "duration", duration }, { "completedCycle", false } },
                false);
            Notify("放射は3秒間継続してください。", 2f);
        }

        public void ExecuteNpcAction(TrainingRole role, RoleActionId id, Vector3 position)
        {
            if (State == null ||
                role == State.PlayerRole ||
                ActionCatalog.Get(id).Role != role ||
                !State.CanExecute(id)) return;

            if (id == RoleActionId.UseExtinguisher)
            {
                PrepareNpcExtinguisher(role, position);
                Logger.LogEvent(State.ElapsedTime, "NPC", "NPC_" + role, role, "DischargeStart", "Fire_Backyard_2F", position, null, true);
                Logger.LogEvent(State.ElapsedTime, "NPC", "NPC_" + role, role, "DischargeEnd", "Fire_Backyard_2F", position,
                    new Dictionary<string, object> { { "duration", 3f } }, true);
            }

            ExecuteAction(
                role,
                id,
                "NPC",
                "NPC_" + role,
                position,
                id == RoleActionId.SelectRoute ? "West" : null,
                true,
                3);
            Logger?.LogEvent(
                State != null ? State.ElapsedTime : 0f,
                "NPC",
                "NPC_" + role,
                role,
                "NpcActionExecuted",
                id.ToString(),
                position,
                new Dictionary<string, object> { { "actionId", id.ToString() } },
                true);
        }

        public void PrepareNpcExtinguisher(TrainingRole role, Vector3 position)
        {
            if (State == null || role != TrainingRole.Firefighter ||
                !preparedNpcExtinguishers.Add(role)) return;
            Logger?.LogEvent(
                State.ElapsedTime,
                "NPC",
                "NPC_" + role,
                role,
                "ExtinguisherPickedUp",
                "Extinguisher",
                position,
                null,
                true);
            Logger?.LogEvent(
                State.ElapsedTime,
                "NPC",
                "NPC_" + role,
                role,
                "PinPulled",
                "Extinguisher",
                position,
                null,
                true);
        }

        bool ExecuteAction(
            TrainingRole role,
            RoleActionId id,
            string actorType,
            string actorId,
            Vector3 position,
            string selectedRoute = null,
            bool callCorrect = true,
            int broadcastElements = 3)
        {
            if (State == null || !State.CanExecute(id)) return false;

            RoleActionDefinition definition = ActionCatalog.Get(id);
            if (definition.Role != role ||
                actorType == "Player" && role != State.PlayerRole)
            {
                return false;
            }

            State.CompleteAction(
                id,
                State.ElapsedTime,
                actorType,
                actorId,
                selectedRoute,
                callCorrect,
                broadcastElements);

            var payload = new Dictionary<string, object> { { "actionId", id.ToString() } };
            if (id == RoleActionId.Call119)
            {
                payload["address"] = callAddressCorrect ? "correct" : "incorrect";
                payload["fire"] = callFireCorrect ? "correct" : "incorrect";
                payload["people"] = callPeopleCorrect ? "correct" : "incorrect";
                payload["isCorrect"] = callCorrect;
                payload["simulationOnly"] = true;
            }
            else if (id == RoleActionId.Broadcast)
            {
                payload["elementCount"] = broadcastElements;
                payload["fireFloor"] = broadcastFloor;
                payload["safeRoute"] = broadcastSafeRoute;
                payload["elevatorProhibited"] = broadcastNoElevator;
            }
            else if (id == RoleActionId.SelectRoute)
            {
                payload["route"] = selectedRoute ?? "West";
            }
            else if (id == RoleActionId.UseExtinguisher)
            {
                payload["success"] = false;
                payload["reason"] = "forcedScenarioFailure";
            }

            Logger?.LogEvent(
                State.ElapsedTime,
                actorType,
                actorId,
                role,
                definition.EventType,
                definition.TargetKey,
                position,
                payload,
                id != RoleActionId.UseExtinguisher);

            ApplyActionEffects(id, role, actorType, position, selectedRoute, callCorrect, broadcastElements);
            if (actorType == "Player")
            {
                Notify(definition.Step + " 完了：" + definition.Label, 3f);
            }

            if (id == RoleActionId.HandoverToFireDept)
            {
                FinishSession(SessionEndReason.Completed);
            }

            return true;
        }

        void ApplyActionEffects(
            RoleActionId id,
            TrainingRole role,
            string actorType,
            Vector3 position,
            string selectedRoute,
            bool callCorrect,
            int broadcastElements)
        {
            switch (id)
            {
                case RoleActionId.RequestInspection:
                    SendMessage(role, TrainingRole.Firefighter, "InspectionRequest", position,
                        "2階バックヤードの現場確認を依頼します");
                    break;
                case RoleActionId.ReportFire:
                    SendMessage(role, TrainingRole.Reporter, "FireReport", position,
                        "2階バックヤードで段ボール火災。炎は什器上部、煙あり");
                    break;
                case RoleActionId.Call119:
                    if (!callCorrect && actorType == "Player")
                    {
                        State.AddPenalty(
                            ScoreCategory.Coordination,
                            "Call119Incorrect",
                            1,
                            State.ElapsedTime,
                            "119番通報の情報に誤りがありました。所在地・出火場所と燃焼物・逃げ遅れの有無を正確に伝えてください。");
                        Logger.LogEvent(State.ElapsedTime, actorType, "P1", role, "Call119Incorrect", "Phone", position, null, false);
                    }
                    break;
                case RoleActionId.Broadcast:
                    evacuationNpcs?.ApplyBroadcast(broadcastElements);
                    if (actorType == "Player" && broadcastElements < 3)
                    {
                        State.AddPenalty(
                            ScoreCategory.Coordination,
                            "BroadcastMissingElements",
                            3 - broadcastElements,
                            State.ElapsedTime,
                            "館内放送には出火階・安全な避難経路・エレベーター使用禁止の3要素を含めてください。");
                    }
                    SendMessage(role, TrainingRole.None, "Broadcast", position,
                        "2階で火災。西階段を使い、エレベーターは使用しないでください");
                    break;
                case RoleActionId.UseExtinguisher:
                    Logger.LogEvent(
                        State.ElapsedTime,
                        "System",
                        "Fire_S01",
                        TrainingRole.None,
                        "ExtinguishResult",
                        "Fire_Backyard_2F",
                        world.FireRoot.position,
                        new Dictionary<string, object>
                        {
                            { "success", false },
                            { "isExtinguishable", false }
                        },
                        false);
                    break;
                case RoleActionId.AbortAndReport:
                    SendMessage(role, TrainingRole.Reporter, "ExtinguishResult", position,
                        "初期消火失敗。退避しました");
                    break;
                case RoleActionId.SelectRoute:
                    if ((selectedRoute ?? "West") == "East" && actorType == "Player")
                    {
                        State.AddPenalty(
                            ScoreCategory.Safety,
                            "UnsafeEastRoute",
                            2,
                            State.ElapsedTime,
                            "火元側の東階段を選択しました。2階バックヤード火災では、火元から離れた西階段を使用してください。");
                    }
                    break;
                case RoleActionId.GuideCustomers:
                    evacuationNpcs?.GuideMain(State.SelectedRoute ?? "West");
                    break;
                case RoleActionId.SearchRemaining:
                    evacuationNpcs?.RevealStraggler();
                    Logger.LogEvent(
                        State.ElapsedTime,
                        actorType,
                        actorType == "Player" ? "P1" : "NPC_" + role,
                        role,
                        "StragglerFound",
                        "Restroom_2F",
                        position,
                        new Dictionary<string, object> { { "customerId", "C12" } },
                        true);
                    break;
                case RoleActionId.GuideStraggler:
                    evacuationNpcs?.GuideStraggler(State.SelectedRoute ?? "West");
                    break;
                case RoleActionId.ReportEvacComplete:
                    SendMessage(role, TrainingRole.Reporter, "EvacuationComplete", position,
                        "トイレの逃げ遅れ1名を発見・誘導。避難完了");
                    break;
            }
        }

        void SendMessage(
            TrainingRole from,
            TrainingRole to,
            string messageType,
            Vector3 position,
            string text)
        {
            communicationBus?.Send(new CommMessage
            {
                Timestamp = State.ElapsedTime,
                From = from,
                To = to,
                MessageType = messageType,
                Payload = new Dictionary<string, object> { { "text", text } }
            }, position);
        }

        void OnCommunicationMessage(CommMessage message)
        {
            if (State == null) return;
            if (message.To != TrainingRole.None && message.To != State.PlayerRole) return;
            if (message.Payload != null && message.Payload.TryGetValue("text", out object text))
            {
                Notify(ActionCatalog.RoleName(message.From) + "：" + text, 5f);
            }
        }

        void FinishSession(SessionEndReason reason)
        {
            if (State == null || State.EndReason != SessionEndReason.None) return;
            EndPassiveWait();
            evacuationNpcs?.RefreshCounts();
            if (State.Evacuated > 0 && State.MainExitEvacuated / (float)State.Evacuated > 0.7f)
            {
                State.AddPenalty(
                    ScoreCategory.Accuracy,
                    "MainExitConcentration",
                    1,
                    State.ElapsedTime,
                    "正面出入口への避難集中が70%を超えました。安全な複数経路へ分散して誘導してください。");
            }

            State.EndReason = reason;
            State.Phase = SessionPhase.Finished;
            Logger?.LogEvent(
                State.ElapsedTime,
                "System",
                "TrainingSessionManager",
                State.PlayerRole,
                reason == SessionEndReason.SmokeExposure ? "TrainingFailed" : "SessionEnd",
                State.ScenarioId,
                player.transform.position,
                new Dictionary<string, object>
                {
                    { "reason", reason.ToString() },
                    { "duration", State.ElapsedTime },
                    { "evacuated", State.Evacuated },
                    { "remaining", State.Remaining }
                },
                reason == SessionEndReason.Completed);

            OfficialTrainingObservation observation = PrototypeObservationBuilder.Build(State);
            scoreResult = observation != null
                ? OfficialTrainingEvaluator.Evaluate(observation)
                : null;
            if (scoreResult != null)
            {
                Logger?.WriteReports(State, scoreResult);
            }
            Logger?.Dispose();
            Logger = null;
            screenMode = ScreenMode.Results;
            Time.timeScale = 1f;
            SetCursorForUi(true);
            ClearHighlight();
        }

        void LogBlocked(RoleActionDefinition action, string reason)
        {
            Logger?.LogEvent(
                State.ElapsedTime,
                "Player",
                "P1",
                State.PlayerRole,
                "ActionBlocked",
                action.Id.ToString(),
                player.transform.position,
                new Dictionary<string, object>
                {
                    { "actionId", action.Id.ToString() },
                    { "reason", reason }
                },
                false);
            Notify("実行できません：" + reason, 2.5f);
        }

        void BeginPassiveWait(RoleActionDefinition action)
        {
            if (passiveBlockedAction == action.Id) return;
            EndPassiveWait();
            passiveBlockedAction = action.Id;
            passiveBlockedSince = State.ElapsedTime;
            Logger?.LogEvent(
                State.ElapsedTime,
                "Player",
                "P1",
                State.PlayerRole,
                "ActionBlocked",
                action.Id.ToString(),
                player.transform.position,
                new Dictionary<string, object>
                {
                    { "actionId", action.Id.ToString() },
                    { "reason", ActionGate.BlockReason(action.Id, State) },
                    { "source", "DisabledHudAction" },
                    { "status", "Started" }
                },
                false);
        }

        void EndPassiveWait()
        {
            if (!passiveBlockedAction.HasValue || State == null) return;
            float duration = Mathf.Max(0f, State.ElapsedTime - passiveBlockedSince);
            State.WaitIntervals.Add(new WaitIntervalRecord
            {
                Role = State.PlayerRole,
                WaitingFor = passiveBlockedAction.Value,
                StartedAt = passiveBlockedSince,
                EndedAt = State.ElapsedTime
            });
            Logger?.LogEvent(
                State.ElapsedTime,
                "Player",
                "P1",
                State.PlayerRole,
                "ActionWaitEnded",
                passiveBlockedAction.Value.ToString(),
                player != null ? player.transform.position : transform.position,
                new Dictionary<string, object>
                {
                    { "actionId", passiveBlockedAction.Value.ToString() },
                    { "duration", duration }
                },
                true);
            passiveBlockedAction = null;
            passiveBlockedSince = 0f;
        }

        RoleActionDefinition GetNextPlayerAction()
        {
            if (State == null) return null;
            List<RoleActionDefinition> roleActions = ActionCatalog.ForRole(State.PlayerRole);
            for (int i = 0; i < roleActions.Count; i++)
            {
                if (!State.IsCompleted(roleActions[i].Id)) return roleActions[i];
            }

            return null;
        }

        string GetCurrentTargetKey(RoleActionId id)
        {
            if (id == RoleActionId.UseExtinguisher && extinguisherEquipped) return "Fire";
            return ActionCatalog.Get(id).TargetKey;
        }

        static float InteractionRange(RoleActionId id)
        {
            if (id == RoleActionId.InspectFire || id == RoleActionId.ShoutFire) return 6f;
            if (id == RoleActionId.UseExtinguisher) return 5.25f;
            if (id == RoleActionId.HandoverToFireDept) return 4f;
            return 3.2f;
        }

        void UpdateHighlight()
        {
            RoleActionDefinition next = GetNextPlayerAction();
            if (next == null || !State.CanExecute(next.Id))
            {
                ClearHighlight();
                return;
            }

            string targetKey = GetCurrentTargetKey(next.Id);
            if (highlightedAction == next.Id && highlightedTargetKey == targetKey) return;
            ClearHighlight();
            highlightedAction = next.Id;
            highlightedTargetKey = targetKey;
            TrainingStation station = world.GetStation(targetKey);
            station?.SetHighlighted(true);
        }

        void ClearHighlight()
        {
            if (highlightedAction.HasValue)
            {
                TrainingStation previous = world.GetStation(highlightedTargetKey);
                previous?.SetHighlighted(false);
            }

            highlightedAction = null;
            highlightedTargetKey = null;
        }

        public void Notify(string message, float seconds = 3f)
        {
            notification = message ?? string.Empty;
            notificationUntil = Time.unscaledTime + Mathf.Max(0.5f, seconds);
        }

        void PauseSession()
        {
            modeBeforePause = screenMode;
            screenMode = ScreenMode.Paused;
            Time.timeScale = 0f;
            SetCursorForUi(true);
        }

        void ResumeSession()
        {
            screenMode = modeBeforePause == ScreenMode.Paused ? ScreenMode.Playing : modeBeforePause;
            Time.timeScale = 1f;
            SetCursorForUi(screenMode != ScreenMode.Playing);
        }

        static void SetCursorForUi(bool uiMode)
        {
            Cursor.visible = uiMode;
            Cursor.lockState = uiMode ? CursorLockMode.None : CursorLockMode.Locked;
        }

        void OnGUI()
        {
            EnsureStyles();
            switch (screenMode)
            {
                case ScreenMode.RoleSelect:
                    DrawRoleSelect();
                    break;
                case ScreenMode.Playing:
                    DrawHud();
                    break;
                case ScreenMode.Call119:
                    DrawHud();
                    DrawCall119Dialog();
                    break;
                case ScreenMode.Broadcast:
                    DrawHud();
                    DrawBroadcastDialog();
                    break;
                case ScreenMode.RouteChoice:
                    DrawHud();
                    DrawRouteDialog();
                    break;
                case ScreenMode.Paused:
                    DrawHud();
                    DrawPause();
                    break;
                case ScreenMode.Results:
                    DrawResults();
                    break;
            }
        }

        void DrawRoleSelect()
        {
            float width = Mathf.Min(820f, Screen.width - 40f);
            float height = Mathf.Min(690f, Screen.height - 40f);
            GUILayout.BeginArea(new Rect((Screen.width - width) * 0.5f, (Screen.height - height) * 0.5f, width, height), GUI.skin.box);
            GUILayout.Space(12f);
            GUILayout.Label("商業施設火災　役割分担型訓練", titleStyle);
            GUILayout.Label(
                "PC PROTOTYPE / Scenario " + scenario.scenarioId + "：" + scenario.name,
                centeredStyle);
            GUILayout.Space(18f);
            GUILayout.Label("自分が担当する役割を選択してください。未選択の2役割は従業員NPCが標準手順で補完します。", labelStyle);
            GUILayout.Space(12f);

            DrawRoleChoice(
                TrainingRole.Reporter,
                "A：通報・報告",
                "受信機と区域図を確認し、現場確認依頼、模擬119番通報、館内放送、消防隊への引継ぎを行います。");
            DrawRoleChoice(
                TrainingRole.Firefighter,
                "B：初期消火",
                "火災を確認・報告し、退路を確保して消火器を操作します。消火失敗後は退避して報告します。");
            DrawRoleChoice(
                TrainingRole.EvacuationGuide,
                "C：避難誘導",
                "安全な階段を選び、エレベーターを停止し、売場とトイレの客を避難誘導して完了報告します。");

            GUILayout.Space(14f);
            GUILayout.Label("PC移動速度：" + movementSpeed.ToString("0.0") + " m/s", headingStyle);
            movementSpeed = GUILayout.HorizontalSlider(movementSpeed, 1f, 2f);
            GUILayout.Space(8f);
            GUILayout.Label("VR快適性設定（セッションログへ保存）", headingStyle);
            GUILayout.BeginHorizontal();
            GUILayout.Label("移動時ビネット", labelStyle, GUILayout.Width(140f));
            if (GUILayout.Toggle(vignetteStrength == VignetteStrength.None, "なし", GUI.skin.button))
                vignetteStrength = VignetteStrength.None;
            if (GUILayout.Toggle(vignetteStrength == VignetteStrength.Weak, "弱（既定）", GUI.skin.button))
                vignetteStrength = VignetteStrength.Weak;
            if (GUILayout.Toggle(vignetteStrength == VignetteStrength.Strong, "強", GUI.skin.button))
                vignetteStrength = VignetteStrength.Strong;
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("ターン方式", labelStyle, GUILayout.Width(140f));
            if (GUILayout.Toggle(turnMode == TurnMode.Snap45, "45°スナップ（既定）", GUI.skin.button))
                turnMode = TurnMode.Snap45;
            if (GUILayout.Toggle(turnMode == TurnMode.Smooth90, "スムーズ 90°/s", GUI.skin.button))
                turnMode = TurnMode.Smooth90;
            GUILayout.EndHorizontal();
            GUILayout.Space(10f);
            GUILayout.Label("操作：WASD 移動 / マウス 視点 / E・F・Q 操作 / 左クリック 消火器放射 / Esc 一時停止", centeredStyle);
            GUILayout.Label("※模擬119番通報です。実際の119番には一切接続しません。", centeredStyle);
            GUILayout.Label(
                "※採点・制限時間は研究開発用の仮設定です。法定の自衛消防訓練や施設の消防計画を代替しません。",
                smallStyle);
            GUILayout.FlexibleSpace();
            GUILayout.Label(
                "固定シード " + scenario.randomSeed +
                " / 制限時間 " + scenario.timeLimitSeconds.ToString("0") +
                "秒 / 客NPC " + scenario.customers.total + "人",
                smallStyle);
            GUILayout.EndArea();
        }

        void DrawRoleChoice(TrainingRole role, string title, string description)
        {
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label(title, headingStyle);
            GUILayout.Label(description, labelStyle);
            if (GUILayout.Button("この役割で訓練開始", buttonStyle, GUILayout.Height(38f)))
            {
                StartSession(role);
                GUIUtility.ExitGUI();
            }
            GUILayout.EndVertical();
        }

        void DrawHud()
        {
            if (State == null) return;
            GUI.Box(new Rect(0f, 0f, Screen.width, 46f), string.Empty);
            GUI.Label(new Rect(16f, 8f, Screen.width - 32f, 30f),
                State.ScenarioId + "  [発報中]　|　" + FormatTime(State.ElapsedTime) + " / " +
                FormatTime(State.TimeLimitSeconds) + "　|　" +
                ActionCatalog.RoleName(State.PlayerRole) + "　|　" + PhaseName(State.Phase) +
                "　|　避難 " + State.Evacuated + "/" + State.CustomerTotal,
                headingStyle);

            GUILayout.BeginArea(new Rect(16f, 62f, 430f, Mathf.Min(490f, Screen.height - 180f)), GUI.skin.box);
            GUILayout.Label("担当手順", headingStyle);
            List<RoleActionDefinition> roleActions = ActionCatalog.ForRole(State.PlayerRole);
            for (int i = 0; i < roleActions.Count; i++)
            {
                RoleActionDefinition action = roleActions[i];
                bool completed = State.TryGetCompletion(action.Id, out CompletedAction completion) && completion.ActorType == "Player";
                bool current = GetNextPlayerAction()?.Id == action.Id;
                string marker = completed ? "✓" : current ? "▶" : "□";
                string suffix = completed ? "  " + FormatTime(completion.Timestamp) : string.Empty;
                GUILayout.Label(marker + " " + action.Step + "  " + action.Label + suffix, current ? headingStyle : smallStyle);
            }

            GUILayout.Space(8f);
            RoleActionDefinition next = GetNextPlayerAction();
            if (next == null)
            {
                GUILayout.Label("担当手順完了。他役割の進行を待機中です。", headingStyle);
            }
            else if (!State.CanExecute(next.Id))
            {
                GUILayout.Label("待機：" + ActionGate.BlockReason(next.Id, State), labelStyle);
            }
            else
            {
                TrainingStation station = world.GetStation(GetCurrentTargetKey(next.Id));
                float distance = station == null ? 0f : Vector3.Distance(player.transform.position, station.InteractionPoint);
                GUILayout.Label("次：" + next.Label, headingStyle);
                GUILayout.Label("目的地：" + (station != null ? station.DisplayName : "現在地") +
                                "（" + distance.ToString("0.0") + "m）", labelStyle);
                if (next.Id == RoleActionId.UseExtinguisher && extinguisherEquipped)
                {
                    GUILayout.Label(dischargeActive
                        ? "放射中 " + Mathf.Clamp(Time.time - dischargeStartTime, 0f, 3f).ToString("0.0") + " / 3.0秒"
                        : "炎の根元に照準を合わせ、左クリックを保持", labelStyle);
                }
                else
                {
                    GUILayout.Label("対象へ近づいて E キー", labelStyle);
                }
            }

            GUILayout.Space(8f);
            GUILayout.Label("自分が把握している情報", headingStyle);
            GUILayout.Label(GetRoleKnowledge(), smallStyle);
            GUILayout.EndArea();

            if (Time.unscaledTime <= notificationUntil && !string.IsNullOrEmpty(notification))
            {
                float width = Mathf.Min(820f, Screen.width - 40f);
                GUI.Box(new Rect((Screen.width - width) * 0.5f, Screen.height - 108f, width, 64f), notification);
            }

            GUI.Label(new Rect(Screen.width * 0.5f - 12f, Screen.height * 0.5f - 16f, 24f, 32f), "+", titleStyle);
            GUI.Label(new Rect(Screen.width - 330f, Screen.height - 38f, 315f, 25f),
                "WASD 移動 / E 操作 / Esc 一時停止", smallStyle);
            DrawVignette();
        }

        string GetRoleKnowledge()
        {
            switch (State.PlayerRole)
            {
                case TrainingRole.Reporter:
                    if (!State.ZoneMapChecked) return "受信機の警戒区域と区域図を照合してください。現場の火災状況はBの報告まで分かりません。";
                    if (!State.FireReported) return "警戒区域2-Bは2階バックヤード。Bへ現場確認を依頼し、報告を待っています。";
                    return "B報告：2階バックヤードで段ボール火災、炎は什器上部、煙あり。" +
                           (State.AbortReported ? " 初期消火は失敗。" : string.Empty) +
                           (State.EvacCompleteReported ? " 避難完了報告を受信。" : string.Empty);
                case TrainingRole.Firefighter:
                    if (!State.InspectionRequested) return "Aからの現場確認依頼を待っています。受信機や119番通報の内容は担当外です。";
                    if (!State.FireInspected) return "現場確認依頼：警戒区域2-B。2階バックヤードへ向かってください。";
                    return "現認：段ボール火災、炎は什器上部に到達。煙が拡大中で消火不能です。";
                case TrainingRole.EvacuationGuide:
                    if (!State.FireReported) return "火災場所と安全経路はBの火災報告まで分かりません。";
                    return "共有情報：2階バックヤード火災。東階段は火元側、西階段が安全。エレベーターは禁止です。";
                default:
                    return string.Empty;
            }
        }

        void DrawCall119Dialog()
        {
            BeginModal("模擬119番通報（実際の119番には接続しません）", 590f, 430f);
            GUILayout.Label("消防署からの質問に対する回答を選んでください。", labelStyle);
            GUILayout.Space(8f);
            GUILayout.Label("1. 所在地・施設名", headingStyle);
            callAddressCorrect = GUILayout.Toggle(callAddressCorrect, "東京都千代田区○○1-1　訓練スーパー");
            if (!callAddressCorrect) GUILayout.Label("選択中：所在地不明", smallStyle);
            GUILayout.Label("2. 出火場所と燃焼物", headingStyle);
            callFireCorrect = GUILayout.Toggle(callFireCorrect, "2階バックヤードで段ボールが燃焼");
            if (!callFireCorrect) GUILayout.Label("選択中：1階レジ付近の電気火災", smallStyle);
            GUILayout.Label("3. 逃げ遅れの有無", headingStyle);
            callPeopleCorrect = GUILayout.Toggle(callPeopleCorrect, "2階トイレを確認中（現時点では不明）");
            if (!callPeopleCorrect) GUILayout.Label("選択中：全員避難済み", smallStyle);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("この内容で模擬通報する", buttonStyle, GUILayout.Height(42f)))
            {
                bool correct = callAddressCorrect && callFireCorrect && callPeopleCorrect;
                int elements = 3;
                ExecuteAction(State.PlayerRole, RoleActionId.Call119, "Player", "P1", player.transform.position, null, correct, elements);
                screenMode = ScreenMode.Playing;
                SetCursorForUi(false);
                GUIUtility.ExitGUI();
            }
            EndModal();
        }

        void DrawBroadcastDialog()
        {
            BeginModal("館内放送の内容を構成", 590f, 390f);
            GUILayout.Label("放送に含める要素を選択してください。3要素で満点です。", labelStyle);
            GUILayout.Space(12f);
            broadcastFloor = GUILayout.Toggle(broadcastFloor, "出火階：2階バックヤード付近で火災が発生");
            broadcastSafeRoute = GUILayout.Toggle(broadcastSafeRoute, "安全経路：係員の指示に従い西階段から避難");
            broadcastNoElevator = GUILayout.Toggle(broadcastNoElevator, "禁止経路：エレベーターは使用しない");
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("館内放送を実施", buttonStyle, GUILayout.Height(42f)))
            {
                int elementCount = (broadcastFloor ? 1 : 0) + (broadcastSafeRoute ? 1 : 0) + (broadcastNoElevator ? 1 : 0);
                ExecuteAction(State.PlayerRole, RoleActionId.Broadcast, "Player", "P1", player.transform.position, null, true, elementCount);
                screenMode = ScreenMode.Playing;
                SetCursorForUi(false);
                GUIUtility.ExitGUI();
            }
            EndModal();
        }

        void DrawRouteDialog()
        {
            BeginModal("避難経路を選択", 580f, 330f);
            GUILayout.Label("火災報告：2階バックヤードで炎と煙を確認。どちらの階段へ誘導しますか？", labelStyle);
            GUILayout.Space(18f);
            if (GUILayout.Button("西階段（火元から離れている）", buttonStyle, GUILayout.Height(52f)))
            {
                ExecuteAction(State.PlayerRole, RoleActionId.SelectRoute, "Player", "P1", player.transform.position, "West");
                screenMode = ScreenMode.Playing;
                SetCursorForUi(false);
                GUIUtility.ExitGUI();
            }
            if (GUILayout.Button("東階段（火元側）", buttonStyle, GUILayout.Height(52f)))
            {
                ExecuteAction(State.PlayerRole, RoleActionId.SelectRoute, "Player", "P1", player.transform.position, "East");
                screenMode = ScreenMode.Playing;
                SetCursorForUi(false);
                GUIUtility.ExitGUI();
            }
            EndModal();
        }

        void BeginModal(string title, float width, float height)
        {
            GUI.Box(new Rect(0f, 0f, Screen.width, Screen.height), string.Empty);
            GUILayout.BeginArea(new Rect((Screen.width - width) * 0.5f, (Screen.height - height) * 0.5f, width, height), GUI.skin.window);
            GUILayout.Label(title, titleStyle);
            GUILayout.Space(12f);
        }

        static void EndModal()
        {
            GUILayout.EndArea();
        }

        void DrawPause()
        {
            BeginModal("一時停止", 480f, 300f);
            GUILayout.Label("訓練時間・NPC・火災進行を停止しています。", centeredStyle);
            GUILayout.Space(18f);
            if (GUILayout.Button("訓練を再開", buttonStyle, GUILayout.Height(42f))) ResumeSession();
            if (GUILayout.Button("役割選択へ戻る（中断ログを保存）", buttonStyle, GUILayout.Height(42f)))
            {
                InterruptAndReload();
                GUIUtility.ExitGUI();
            }
            if (GUILayout.Button("終了", buttonStyle, GUILayout.Height(42f)))
            {
                SaveInterruptedSession();
                Application.Quit();
            }
            EndModal();
        }

        void DrawResults()
        {
            if (State == null) return;
            float width = Mathf.Min(980f, Screen.width - 36f);
            float height = Mathf.Min(800f, Screen.height - 36f);
            GUILayout.BeginArea(new Rect((Screen.width - width) * 0.5f, (Screen.height - height) * 0.5f, width, height), GUI.skin.box);
            GUILayout.Label("訓練結果", titleStyle);
            GUILayout.Label("終了：" + EndReasonName(State.EndReason) + "　 所要時間：" + FormatTime(State.ElapsedTime) +
                            "　 避難：" + State.Evacuated + "/" + State.CustomerTotal, centeredStyle);
            GUILayout.Space(10f);

            if (scoreResult == null)
            {
                GUILayout.Label("この役割は採点対象外です。", headingStyle);
                GUILayout.Label("ログ出力先：" + sessionLogPath, smallStyle);
                GUILayout.EndArea();
                return;
            }

            GUILayout.Label(
                scoreResult.HasLearningScore
                    ? "学習点  " + scoreResult.LearningScore.ToString("0.0") + " / 100" +
                      (scoreResult.IsLearningScoreConfirmed ? string.Empty : "（参考値・未確定）")
                    : "学習点  未採点（計測不足）",
                titleStyle);
            GUILayout.Label(
                "安全判定：" + SafetyVerdictName(scoreResult.SafetyVerdict) +
                "　 時間評価：" + TimeVerdictName(scoreResult.TimeVerdict),
                headingStyle);
            GUILayout.Label(
                "学習点は行動手順と情報連携のみで構成します。安全性と対応時間は独立に判定します。",
                smallStyle);
            GUILayout.Space(8f);

            resultScroll = GUILayout.BeginScrollView(resultScroll, GUILayout.ExpandHeight(true));
            for (int s = 0; s < scoreResult.Sections.Count; s++)
            {
                OfficialScoreSection section = scoreResult.Sections[s];
                GUILayout.Label(section.DisplayName + "　" + SectionSummary(section), headingStyle);
                if (section.IsApplicable)
                {
                    DrawScoreBar(
                        "観測済み達成率",
                        section.HasObservedRate ? section.ObservedAchievementRate : 0f,
                        new Color(0.2f, 0.66f, 0.95f));
                    DrawScoreBar(
                        "計測充足率",
                        section.MeasurementCoverage,
                        new Color(0.76f, 0.55f, 0.92f));
                }

                for (int i = 0; i < section.Criteria.Count; i++)
                {
                    OfficialCriterionResult criterion = section.Criteria[i];
                    GUILayout.Label(
                        CriterionMark(criterion.State) + " [" + criterion.Code + "] " +
                        criterion.Label +
                        (criterion.Aggregated ? string.Empty : "（集計外）") +
                        (criterion.SafetyCritical ? "（安全必須）" : string.Empty),
                        labelStyle);
                    if (!string.IsNullOrEmpty(criterion.Evidence))
                    {
                        GUILayout.Label("　　" + criterion.Evidence, smallStyle);
                    }
                }

                GUILayout.Space(8f);
            }

            GUILayout.Label("役割間連携タイムライン", headingStyle);
            DrawCoordinationTimeline();
            GUILayout.Label("橙：プレイヤーの前提条件待ち　縦線：各役割の行動実施時刻", smallStyle);
            GUILayout.Space(10f);

            if (scoreResult.SafetyRetrainingItems.Count > 0)
            {
                GUILayout.Label("安全：要再訓練", headingStyle);
                for (int i = 0; i < scoreResult.SafetyRetrainingItems.Count; i++)
                {
                    OfficialCriterionResult item = scoreResult.SafetyRetrainingItems[i];
                    GUILayout.Label("・[" + item.Code + "] " + item.Label, labelStyle);
                }
            }

            if (scoreResult.SafetyUnmeasuredItems.Count > 0)
            {
                GUILayout.Label("安全：評価未完了（未計測）", headingStyle);
                for (int i = 0; i < scoreResult.SafetyUnmeasuredItems.Count; i++)
                {
                    OfficialCriterionResult item = scoreResult.SafetyUnmeasuredItems[i];
                    GUILayout.Label("・[" + item.Code + "] " + item.Label, labelStyle);
                }
            }

            GUILayout.EndScrollView();

            GUILayout.Label("ログ出力先：" + sessionLogPath, smallStyle);
            GUILayout.Label(
                "※本結果は研究開発用であり、公的な合否判定や法定訓練の代替ではありません。",
                smallStyle);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("役割選択へ戻る", buttonStyle, GUILayout.Height(40f)))
            {
                ReloadScene();
                GUIUtility.ExitGUI();
            }
            if (GUILayout.Button("終了", buttonStyle, GUILayout.Height(40f))) Application.Quit();
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        static string SectionSummary(OfficialScoreSection section)
        {
            if (!section.IsApplicable) return "集計対象なし";
            string head = section.IsConfirmed
                ? section.ObservedAchievementRate.ToString("0.0") + " / 100"
                : section.HasObservedRate
                    ? "未確定（参考 " + section.ObservedAchievementRate.ToString("0.0") + "）"
                    : "未採点";
            return head + "　達成 " + section.AchievedCount +
                   " / 計測 " + section.MeasuredCount +
                   " / 適用 " + section.ApplicableCount;
        }

        static string CriterionMark(OfficialCriterionState state)
        {
            switch (state)
            {
                case OfficialCriterionState.Achieved: return "○";
                case OfficialCriterionState.Missed: return "×";
                case OfficialCriterionState.NotApplicable: return "－";
                default: return "？";
            }
        }

        static string SafetyVerdictName(OfficialSafetyVerdict verdict)
        {
            switch (verdict)
            {
                case OfficialSafetyVerdict.Confirmed: return "確認済み";
                case OfficialSafetyVerdict.RetrainingRequired: return "要再訓練";
                case OfficialSafetyVerdict.EvaluationIncomplete: return "評価未完了";
                default: return "未評価";
            }
        }

        static string TimeVerdictName(OfficialTimeVerdict verdict)
        {
            switch (verdict)
            {
                case OfficialTimeVerdict.WithinTargets: return "目標内";
                case OfficialTimeVerdict.ImprovementRequired: return "要改善";
                default: return "未評価";
            }
        }

        void DrawScoreBar(string label, float value, Color color)
        {
            Rect rect = GUILayoutUtility.GetRect(100f, 28f, GUILayout.ExpandWidth(true));
            GUI.Box(rect, string.Empty);
            Rect fill = rect;
            fill.width *= Mathf.Clamp01(value / 100f);
            Color previous = GUI.color;
            GUI.color = color;
            GUI.Box(fill, string.Empty);
            GUI.color = previous;
            GUI.Label(rect, label + "  " + value.ToString("0") + " / 100", centeredStyle);
        }

        void DrawCoordinationTimeline()
        {
            Rect area = GUILayoutUtility.GetRect(100f, 108f, GUILayout.ExpandWidth(true));
            float labelWidth = 135f;
            float timelineStart = area.x + labelWidth;
            float timelineWidth = Mathf.Max(1f, area.width - labelWidth - 8f);
            float maximumTime = Mathf.Max(1f, State.ElapsedTime);
            TrainingRole[] roles =
            {
                TrainingRole.Reporter,
                TrainingRole.Firefighter,
                TrainingRole.EvacuationGuide
            };

            Color previous = GUI.color;
            for (int roleIndex = 0; roleIndex < roles.Length; roleIndex++)
            {
                TrainingRole role = roles[roleIndex];
                float rowY = area.y + 7f + roleIndex * 32f;
                GUI.Label(
                    new Rect(area.x, rowY - 7f, labelWidth - 6f, 28f),
                    ActionCatalog.RoleName(role),
                    smallStyle);
                GUI.color = new Color(0.2f, 0.22f, 0.25f, 0.9f);
                GUI.DrawTexture(
                    new Rect(timelineStart, rowY + 4f, timelineWidth, 8f),
                    Texture2D.whiteTexture);

                for (int waitIndex = 0; waitIndex < State.WaitIntervals.Count; waitIndex++)
                {
                    WaitIntervalRecord wait = State.WaitIntervals[waitIndex];
                    if (wait.Role != role) continue;
                    float x = timelineStart + Mathf.Clamp01(wait.StartedAt / maximumTime) * timelineWidth;
                    float width = Mathf.Max(
                        2f,
                        Mathf.Clamp01((wait.EndedAt - wait.StartedAt) / maximumTime) * timelineWidth);
                    GUI.color = new Color(1f, 0.55f, 0.12f, 0.9f);
                    GUI.DrawTexture(new Rect(x, rowY, width, 16f), Texture2D.whiteTexture);
                }

                for (int actionIndex = 0; actionIndex < State.CompletedActions.Count; actionIndex++)
                {
                    CompletedAction action = State.CompletedActions[actionIndex];
                    if (ActionCatalog.Get(action.Id).Role != role) continue;
                    float x = timelineStart + Mathf.Clamp01(action.Timestamp / maximumTime) * timelineWidth;
                    GUI.color = RoleTimelineColor(role);
                    GUI.DrawTexture(new Rect(x - 1.5f, rowY - 3f, 3f, 22f), Texture2D.whiteTexture);
                }
            }

            GUI.color = previous;
            GUI.Label(
                new Rect(timelineStart, area.y + 96f, timelineWidth, 18f),
                "0秒" + new string(' ', 24) + "終了 " + FormatTime(State.ElapsedTime),
                smallStyle);
        }

        static Color RoleTimelineColor(TrainingRole role)
        {
            switch (role)
            {
                case TrainingRole.Reporter: return new Color(0.2f, 0.65f, 0.96f, 1f);
                case TrainingRole.Firefighter: return new Color(0.95f, 0.3f, 0.16f, 1f);
                case TrainingRole.EvacuationGuide: return new Color(0.2f, 0.82f, 0.42f, 1f);
                default: return Color.white;
            }
        }

        void DrawVignette()
        {
            if (State == null) return;

            float comfortAlpha = 0f;
            float comfortBorder = 0f;
            if (player != null && player.IsMoving)
            {
                if (State.VignetteStrength == VignetteStrength.Weak)
                {
                    comfortAlpha = 0.16f;
                    comfortBorder = 72f;
                }
                else if (State.VignetteStrength == VignetteStrength.Strong)
                {
                    comfortAlpha = 0.3f;
                    comfortBorder = 112f;
                }
            }

            float smokeAlpha = State.Fire.SmokeLevel == SmokeLevel.Upper ? 0.16f :
                State.Fire.SmokeLevel == SmokeLevel.Lower ? 0.27f :
                State.Fire.SmokeLevel == SmokeLevel.Full ? 0.42f : 0f;
            float smokeBorder = State.Fire.SmokeLevel == SmokeLevel.Full ? 110f :
                State.Fire.SmokeLevel >= SmokeLevel.Upper ? 70f : 0f;
            float alpha = Mathf.Max(comfortAlpha, smokeAlpha);
            float border = Mathf.Max(comfortBorder, smokeBorder);
            if (alpha <= 0f || border <= 0f) return;

            Color previous = GUI.color;
            GUI.color = new Color(0.08f, 0.08f, 0.08f, alpha);
            GUI.Box(new Rect(0f, 0f, Screen.width, border), string.Empty);
            GUI.Box(new Rect(0f, Screen.height - border, Screen.width, border), string.Empty);
            GUI.Box(new Rect(0f, 0f, border, Screen.height), string.Empty);
            GUI.Box(new Rect(Screen.width - border, 0f, border, Screen.height), string.Empty);
            GUI.color = previous;
        }

        void EnsureStyles()
        {
            if (titleStyle != null) return;
            titleStyle = new GUIStyle(GUI.skin.label)
            {
                font = TrainingWorldBuilder.JapaneseFont,
                fontSize = 26,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                wordWrap = true
            };
            headingStyle = new GUIStyle(GUI.skin.label)
            {
                font = TrainingWorldBuilder.JapaneseFont,
                fontSize = 17,
                fontStyle = FontStyle.Bold,
                wordWrap = true
            };
            labelStyle = new GUIStyle(GUI.skin.label)
            {
                font = TrainingWorldBuilder.JapaneseFont,
                fontSize = 15,
                wordWrap = true
            };
            smallStyle = new GUIStyle(GUI.skin.label)
            {
                font = TrainingWorldBuilder.JapaneseFont,
                fontSize = 13,
                wordWrap = true
            };
            centeredStyle = new GUIStyle(labelStyle) { alignment = TextAnchor.MiddleCenter };
            buttonStyle = new GUIStyle(GUI.skin.button)
            {
                font = TrainingWorldBuilder.JapaneseFont,
                fontSize = 16,
                fontStyle = FontStyle.Bold,
                wordWrap = true
            };
        }

        void InterruptAndReload()
        {
            SaveInterruptedSession();
            Time.timeScale = 1f;
            ReloadScene();
        }

        void SaveInterruptedSession()
        {
            if (State == null || State.EndReason != SessionEndReason.None || Logger == null) return;
            EndPassiveWait();
            State.EndReason = SessionEndReason.Interrupted;
            Logger.LogEvent(
                State.ElapsedTime,
                "System",
                "TrainingSessionManager",
                State.PlayerRole,
                "SessionEnd",
                State.ScenarioId,
                player.transform.position,
                new Dictionary<string, object> { { "reason", "Interrupted" } },
                false);
            Logger.Dispose();
            Logger = null;
        }

        static void ReloadScene()
        {
            SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
        }

        void OnApplicationQuit()
        {
            SaveInterruptedSession();
        }

        void OnDestroy()
        {
            Time.timeScale = 1f;
            if (communicationBus != null) communicationBus.OnMessage -= OnCommunicationMessage;
            SaveInterruptedSession();
            Logger?.Dispose();
            Logger = null;
        }

        static string FormatTime(float seconds)
        {
            int total = Mathf.Max(0, Mathf.FloorToInt(seconds));
            return (total / 60).ToString("00") + ":" + (total % 60).ToString("00");
        }

        static string PhaseName(SessionPhase phase)
        {
            switch (phase)
            {
                case SessionPhase.AlarmAndInspection: return "警報・現場確認";
                case SessionPhase.FireResponse: return "火災初期対応";
                case SessionPhase.Evacuation: return "避難誘導";
                case SessionPhase.Handover: return "消防隊引継ぎ";
                case SessionPhase.Finished: return "終了";
                default: return "待機";
            }
        }

        static string EndReasonName(SessionEndReason reason)
        {
            switch (reason)
            {
                case SessionEndReason.Completed: return "正常終了（消防隊へ引継ぎ）";
                case SessionEndReason.TimedOut: return "時間切れ";
                case SessionEndReason.SmokeExposure: return "訓練失敗（煙充満区域への滞在）";
                case SessionEndReason.Interrupted: return "中断";
                default: return reason.ToString();
            }
        }

        static bool WasInteractPressed()
        {
#if ENABLE_INPUT_SYSTEM
            if (Keyboard.current != null && Keyboard.current.eKey.wasPressedThisFrame) return true;
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            return Input.GetKeyDown(KeyCode.E);
#else
            return false;
#endif
        }

        static bool WasContextActionPressed()
        {
#if ENABLE_INPUT_SYSTEM
            if (Keyboard.current != null &&
                (Keyboard.current.fKey.wasPressedThisFrame || Keyboard.current.qKey.wasPressedThisFrame)) return true;
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            return Input.GetKeyDown(KeyCode.F) || Input.GetKeyDown(KeyCode.Q);
#else
            return false;
#endif
        }

        static bool WasEscapePressed()
        {
#if ENABLE_INPUT_SYSTEM
            if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame) return true;
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            return Input.GetKeyDown(KeyCode.Escape);
#else
            return false;
#endif
        }

        static bool IsPrimaryButtonHeld()
        {
#if ENABLE_INPUT_SYSTEM
            if (Mouse.current != null) return Mouse.current.leftButton.isPressed;
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            return Input.GetMouseButton(0);
#else
            return false;
#endif
        }
    }
}
