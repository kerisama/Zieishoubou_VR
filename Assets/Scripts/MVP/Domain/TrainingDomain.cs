using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRTraining.MVP
{
    public enum TrainingRole
    {
        None,
        Reporter,
        Firefighter,
        EvacuationGuide,
        CommandCenter
    }

    public enum TrainingMode
    {
        SinglePlayer,
        MultiPlayerAssigned,
        MultiPlayerRandom
    }

    public enum VignetteStrength
    {
        None,
        Weak,
        Strong
    }

    public enum TurnMode
    {
        Snap45,
        Smooth90
    }

    public enum SessionPhase
    {
        Standby,
        AlarmAndInspection,
        FireResponse,
        Evacuation,
        Handover,
        Finished
    }

    public enum SessionEndReason
    {
        None,
        Completed,
        TimedOut,
        SmokeExposure,
        Interrupted
    }

    public enum SmokeLevel
    {
        None,
        Ceiling,
        Upper,
        Lower,
        Full
    }

    public enum RoleActionId
    {
        CheckPanel,
        CheckZoneMap,
        RequestInspection,
        Call119,
        Broadcast,
        HandoverToFireDept,
        InspectFire,
        ShoutFire,
        ReportFire,
        SecureEscapeRoute,
        UseExtinguisher,
        AbortAndReport,
        SelectRoute,
        BlockElevator,
        GuideCustomers,
        SearchRemaining,
        GuideStraggler,
        ReportEvacComplete
    }

    public enum ScoreCategory
    {
        Accuracy,
        Coordination,
        Safety,
        Time
    }

    public enum CustomerState
    {
        Normal,
        Alerted,
        Watching,
        Seeking,
        Evacuating,
        Evacuated,
        Incapacitated
    }

    public enum CustomerSubState
    {
        None,
        Wandering,
        Following,
        Congested
    }

    [Serializable]
    public sealed class FireState
    {
        public float Radius = 0.45f;
        public float Height = 1.1f;
        public float Area = 0.6f;
        public SmokeLevel SmokeLevel = SmokeLevel.None;
        public bool IsExtinguishable = false;
        public bool EastRouteBlocked;
    }

    public sealed class RoleActionDefinition
    {
        public RoleActionId Id { get; }
        public TrainingRole Role { get; }
        public string Step { get; }
        public string Label { get; }
        public string EventType { get; }
        public string TargetKey { get; }
        public int AccuracyPoints { get; }
        public int CoordinationPoints { get; }

        public RoleActionDefinition(
            RoleActionId id,
            TrainingRole role,
            string step,
            string label,
            string eventType,
            string targetKey,
            int accuracyPoints,
            int coordinationPoints)
        {
            Id = id;
            Role = role;
            Step = step;
            Label = label;
            EventType = eventType;
            TargetKey = targetKey;
            AccuracyPoints = accuracyPoints;
            CoordinationPoints = coordinationPoints;
        }
    }

    public static class ActionCatalog
    {
        static readonly RoleActionDefinition[] Definitions =
        {
            new RoleActionDefinition(RoleActionId.CheckPanel, TrainingRole.Reporter, "A1", "自火報受信機で警戒区域を確認", "PanelChecked", "AlarmPanel", 1, 0),
            new RoleActionDefinition(RoleActionId.CheckZoneMap, TrainingRole.Reporter, "A2", "警戒区域図で出火場所を特定", "ZoneMapChecked", "ZoneMap", 1, 1),
            new RoleActionDefinition(RoleActionId.RequestInspection, TrainingRole.Reporter, "A3", "Bへ現場確認を依頼", "InspectionRequested", "OfficeRadio", 0, 1),
            new RoleActionDefinition(RoleActionId.Call119, TrainingRole.Reporter, "A4", "模擬119番通報", "Call119Submitted", "Phone", 1, 1),
            new RoleActionDefinition(RoleActionId.Broadcast, TrainingRole.Reporter, "A5", "館内放送", "BroadcastMade", "PaSystem", 1, 1),
            new RoleActionDefinition(RoleActionId.HandoverToFireDept, TrainingRole.Reporter, "A6", "消防隊へ引継ぎ", "HandoverToFireDept", "FireDepartment", 1, 1),

            new RoleActionDefinition(RoleActionId.InspectFire, TrainingRole.Firefighter, "B1", "現場で炎・煙を確認", "FireInspected", "Fire", 1, 0),
            new RoleActionDefinition(RoleActionId.ShoutFire, TrainingRole.Firefighter, "B2", "「火事だ」と周囲へ周知", "FireShouted", "Fire", 1, 0),
            new RoleActionDefinition(RoleActionId.ReportFire, TrainingRole.Firefighter, "B3", "Aへ出火場所と状況を報告", "FireReported", "OfficeRadio", 0, 2),
            new RoleActionDefinition(RoleActionId.SecureEscapeRoute, TrainingRole.Firefighter, "B4", "消火前に退路を確保", "EscapeRouteSecured", "WestStair", 1, 0),
            new RoleActionDefinition(RoleActionId.UseExtinguisher, TrainingRole.Firefighter, "B5a", "消火器を操作して3秒放射", "ExtinguishResult", "Extinguisher", 1, 0),
            new RoleActionDefinition(RoleActionId.AbortAndReport, TrainingRole.Firefighter, "B5b", "消火を断念して退避・報告", "AbortReported", "OfficeRadio", 1, 1),

            new RoleActionDefinition(RoleActionId.SelectRoute, TrainingRole.EvacuationGuide, "C1", "避難経路を選択", "RouteSelected", "RouteBoard", 1, 0),
            new RoleActionDefinition(RoleActionId.BlockElevator, TrainingRole.EvacuationGuide, "C2", "エレベーター利用を停止", "ElevatorBlocked", "Elevator", 1, 0),
            new RoleActionDefinition(RoleActionId.GuideCustomers, TrainingRole.EvacuationGuide, "C3", "客へ声掛け・引率", "GuidanceShout", "SalesFloor", 1, 1),
            new RoleActionDefinition(RoleActionId.SearchRemaining, TrainingRole.EvacuationGuide, "C4", "トイレの残留者を確認", "RemainAreaChecked", "Restroom", 1, 0),
            new RoleActionDefinition(RoleActionId.GuideStraggler, TrainingRole.EvacuationGuide, "C5a", "逃げ遅れ客を安全経路へ誘導", "StragglerGuided", "Restroom", 1, 0),
            new RoleActionDefinition(RoleActionId.ReportEvacComplete, TrainingRole.EvacuationGuide, "C5b", "Aへ避難完了を報告", "EvacCompleteReported", "OfficeRadio", 1, 1)
        };

        static readonly Dictionary<RoleActionId, RoleActionDefinition> ById = BuildLookup();

        public static IReadOnlyList<RoleActionDefinition> All => Definitions;

        static Dictionary<RoleActionId, RoleActionDefinition> BuildLookup()
        {
            var result = new Dictionary<RoleActionId, RoleActionDefinition>();
            for (int i = 0; i < Definitions.Length; i++)
            {
                result.Add(Definitions[i].Id, Definitions[i]);
            }

            return result;
        }

        public static RoleActionDefinition Get(RoleActionId id)
        {
            return ById[id];
        }

        public static List<RoleActionDefinition> ForRole(TrainingRole role)
        {
            var result = new List<RoleActionDefinition>();
            for (int i = 0; i < Definitions.Length; i++)
            {
                if (Definitions[i].Role == role)
                {
                    result.Add(Definitions[i]);
                }
            }

            return result;
        }

        public static int AccuracyMaximum(TrainingRole role)
        {
            int total = 0;
            for (int i = 0; i < Definitions.Length; i++)
            {
                if (Definitions[i].Role == role)
                {
                    total += Definitions[i].AccuracyPoints;
                }
            }

            return total;
        }

        public static int CoordinationMaximum(TrainingRole role)
        {
            int total = 0;
            for (int i = 0; i < Definitions.Length; i++)
            {
                if (Definitions[i].Role == role)
                {
                    total += Definitions[i].CoordinationPoints;
                }
            }

            return total;
        }

        public static string RoleName(TrainingRole role)
        {
            switch (role)
            {
                case TrainingRole.Reporter: return "A：通報・報告";
                case TrainingRole.Firefighter: return "B：初期消火";
                case TrainingRole.EvacuationGuide: return "C：避難誘導";
                case TrainingRole.CommandCenter: return "防災センター";
                default: return "未選択";
            }
        }
    }

    public sealed class CompletedAction
    {
        public RoleActionId Id;
        public float Timestamp;
        public string ActorType;
        public string ActorId;
    }

    public sealed class PenaltyRecord
    {
        public ScoreCategory Category;
        public string Code;
        public int Points;
        public float Timestamp;
        public string Message;
    }

    public sealed class WaitIntervalRecord
    {
        public TrainingRole Role;
        public RoleActionId WaitingFor;
        public float StartedAt;
        public float EndedAt;
    }

    [Serializable]
    public sealed class TrainingSessionState
    {
        public string SessionId;
        public string ScenarioId = "S-01";
        public int RandomSeed = 20260816;
        public float TimeLimitSeconds = 600f;
        public TrainingMode Mode = TrainingMode.SinglePlayer;
        public TrainingRole PlayerRole;
        public float MovementSpeed = 1.4f;
        public VignetteStrength VignetteStrength = VignetteStrength.Weak;
        public TurnMode TurnMode = TurnMode.Snap45;
        public SessionPhase Phase = SessionPhase.Standby;
        public SessionEndReason EndReason = SessionEndReason.None;
        public float ElapsedTime;

        public bool AlarmActive;
        public bool PanelChecked;
        public bool ZoneMapChecked;
        public bool InspectionRequested;
        public bool FireInspected;
        public bool FireShouted;
        public bool FireReported;
        public bool Called119;
        public bool Call119Correct;
        public bool BroadcastMade;
        public int BroadcastElementCount;
        public bool EscapeRouteSecured;
        public bool ExtinguisherUsed;
        public bool FireOut;
        public bool AbortReported;
        public string SelectedRoute;
        public bool ElevatorBlocked;
        public bool GuidedMain;
        public bool StragglerFound;
        public bool StragglerGuided;
        public bool EvacCompleteReported;
        public bool HandedOver;

        public int CustomerTotal = 12;
        public int Evacuated;
        public int Incapacitated;
        public int Remaining = 12;
        public int MainExitEvacuated;
        public float WaitTime;
        public float FullSmokeExposure;
        public readonly FireState Fire = new FireState();
        public readonly List<CompletedAction> CompletedActions = new List<CompletedAction>();
        public readonly List<PenaltyRecord> Penalties = new List<PenaltyRecord>();
        public readonly List<WaitIntervalRecord> WaitIntervals = new List<WaitIntervalRecord>();

        readonly Dictionary<RoleActionId, CompletedAction> completionById =
            new Dictionary<RoleActionId, CompletedAction>();
        readonly HashSet<string> penaltyCodes = new HashSet<string>();

        public bool CanExecute(RoleActionId id)
        {
            return ActionGate.Evaluate(id, this);
        }

        public bool IsCompleted(RoleActionId id)
        {
            return completionById.ContainsKey(id);
        }

        public bool TryGetCompletion(RoleActionId id, out CompletedAction completion)
        {
            return completionById.TryGetValue(id, out completion);
        }

        public float CompletionTimeOr(RoleActionId id, float fallback)
        {
            return completionById.TryGetValue(id, out CompletedAction completion)
                ? completion.Timestamp
                : fallback;
        }

        public void CompleteAction(
            RoleActionId id,
            float timestamp,
            string actorType,
            string actorId,
            string selectedRoute = null,
            bool call119Correct = true,
            int broadcastElements = 3)
        {
            if (completionById.ContainsKey(id))
            {
                return;
            }

            switch (id)
            {
                case RoleActionId.CheckPanel: PanelChecked = true; break;
                case RoleActionId.CheckZoneMap: ZoneMapChecked = true; break;
                case RoleActionId.RequestInspection: InspectionRequested = true; break;
                case RoleActionId.Call119:
                    Called119 = true;
                    Call119Correct = call119Correct;
                    break;
                case RoleActionId.Broadcast:
                    BroadcastMade = true;
                    BroadcastElementCount = Mathf.Clamp(broadcastElements, 0, 3);
                    break;
                case RoleActionId.HandoverToFireDept: HandedOver = true; break;
                case RoleActionId.InspectFire: FireInspected = true; break;
                case RoleActionId.ShoutFire: FireShouted = true; break;
                case RoleActionId.ReportFire: FireReported = true; break;
                case RoleActionId.SecureEscapeRoute: EscapeRouteSecured = true; break;
                case RoleActionId.UseExtinguisher:
                    ExtinguisherUsed = true;
                    FireOut = false;
                    break;
                case RoleActionId.AbortAndReport: AbortReported = true; break;
                case RoleActionId.SelectRoute: SelectedRoute = selectedRoute ?? "West"; break;
                case RoleActionId.BlockElevator: ElevatorBlocked = true; break;
                case RoleActionId.GuideCustomers: GuidedMain = true; break;
                case RoleActionId.SearchRemaining: StragglerFound = true; break;
                case RoleActionId.GuideStraggler: StragglerGuided = true; break;
                case RoleActionId.ReportEvacComplete: EvacCompleteReported = true; break;
            }

            var completion = new CompletedAction
            {
                Id = id,
                Timestamp = timestamp,
                ActorType = actorType,
                ActorId = actorId
            };
            completionById.Add(id, completion);
            CompletedActions.Add(completion);
            UpdatePhase();
        }

        public void AddPenalty(
            ScoreCategory category,
            string code,
            int points,
            float timestamp,
            string message,
            bool allowDuplicate = false)
        {
            if (!allowDuplicate && !penaltyCodes.Add(code))
            {
                return;
            }

            Penalties.Add(new PenaltyRecord
            {
                Category = category,
                Code = code,
                Points = Mathf.Max(0, points),
                Timestamp = timestamp,
                Message = message
            });
        }

        public void UpdateCustomerCounts(int evacuated, int incapacitated, int mainExitEvacuated)
        {
            Evacuated = Mathf.Clamp(evacuated, 0, CustomerTotal);
            Incapacitated = Mathf.Clamp(incapacitated, 0, CustomerTotal);
            MainExitEvacuated = Mathf.Clamp(mainExitEvacuated, 0, CustomerTotal);
            Remaining = Mathf.Max(0, CustomerTotal - Evacuated - Incapacitated);
        }

        void UpdatePhase()
        {
            if (HandedOver)
            {
                Phase = SessionPhase.Finished;
            }
            else if (Called119 && AbortReported && EvacCompleteReported)
            {
                Phase = SessionPhase.Handover;
            }
            else if (FireReported)
            {
                Phase = GuidedMain || SelectedRoute != null
                    ? SessionPhase.Evacuation
                    : SessionPhase.FireResponse;
            }
            else if (AlarmActive)
            {
                Phase = SessionPhase.AlarmAndInspection;
            }
            else
            {
                Phase = SessionPhase.Standby;
            }
        }
    }

    public static class ActionGate
    {
        public static bool Evaluate(RoleActionId id, TrainingSessionState state)
        {
            if (state == null || state.EndReason != SessionEndReason.None || state.IsCompleted(id))
            {
                return false;
            }

            switch (id)
            {
                case RoleActionId.CheckPanel:
                    return state.AlarmActive;
                case RoleActionId.CheckZoneMap:
                    return state.PanelChecked;
                case RoleActionId.RequestInspection:
                    return state.ZoneMapChecked;
                case RoleActionId.InspectFire:
                    return state.InspectionRequested;
                case RoleActionId.ShoutFire:
                    return state.FireInspected;
                case RoleActionId.ReportFire:
                    return state.FireShouted;
                case RoleActionId.Call119:
                case RoleActionId.Broadcast:
                case RoleActionId.SecureEscapeRoute:
                case RoleActionId.SelectRoute:
                case RoleActionId.BlockElevator:
                    return state.FireReported;
                case RoleActionId.UseExtinguisher:
                    return state.EscapeRouteSecured;
                case RoleActionId.AbortAndReport:
                    return state.ExtinguisherUsed || !state.Fire.IsExtinguishable;
                case RoleActionId.GuideCustomers:
                    return state.SelectedRoute != null && state.ElevatorBlocked;
                case RoleActionId.SearchRemaining:
                    return state.GuidedMain;
                case RoleActionId.GuideStraggler:
                    return state.StragglerFound;
                case RoleActionId.ReportEvacComplete:
                    return state.StragglerGuided && state.Remaining == 0;
                case RoleActionId.HandoverToFireDept:
                    return state.Called119 && state.AbortReported && state.EvacCompleteReported;
                default:
                    return false;
            }
        }

        public static string BlockReason(RoleActionId id, TrainingSessionState state)
        {
            if (state == null) return "セッションが開始されていません";
            if (state.IsCompleted(id)) return "実施済みです";
            if (state.EndReason != SessionEndReason.None) return "訓練は終了しています";

            switch (id)
            {
                case RoleActionId.CheckPanel: return "火災報知設備の発報を待っています";
                case RoleActionId.CheckZoneMap: return "先に受信機を確認してください";
                case RoleActionId.RequestInspection: return "先に警戒区域図を照合してください";
                case RoleActionId.InspectFire: return "Aからの現場確認依頼を待っています";
                case RoleActionId.ShoutFire: return "先に炎と煙を確認してください";
                case RoleActionId.ReportFire: return "先に周囲へ『火事だ』と知らせてください";
                case RoleActionId.Call119:
                case RoleActionId.Broadcast:
                case RoleActionId.SecureEscapeRoute:
                case RoleActionId.SelectRoute:
                case RoleActionId.BlockElevator:
                    return "Bからの火災報告を待っています";
                case RoleActionId.UseExtinguisher: return "先に退路を確保してください";
                case RoleActionId.AbortAndReport: return "消火器の放射結果を確認してください";
                case RoleActionId.GuideCustomers: return "避難経路の選択とエレベーター停止が必要です";
                case RoleActionId.SearchRemaining: return "先に売場の客を誘導してください";
                case RoleActionId.GuideStraggler: return "先に残留者を確認してください";
                case RoleActionId.ReportEvacComplete:
                    return state.StragglerGuided
                        ? "誘導した客が出口へ到達し、人員確認が完了するまで待ってください"
                        : "逃げ遅れ客を誘導してください";
                case RoleActionId.HandoverToFireDept: return "119通報・消火結果・避難完了の全報告を待っています";
                default: return "前提条件を満たしていません";
            }
        }
    }
}
