using System.Collections.Generic;

namespace VRTraining.MVP
{
    /// <summary>
    /// MVP プロトタイプのセッション状態を、公式採点項目の観測値へ変換する。
    /// 対応関係は markdowns/採点判定_MVPプロトタイプ.csv（仕様版 2.0）の「関連項目」列による。
    /// 旧方式の減点・連携サブスコア・時間段階点は使用せず、
    /// 観測できない項目は NotMeasured のままにする。
    /// </summary>
    public static class PrototypeObservationBuilder
    {
        public static bool TryGetOfficialRole(
            TrainingRole role,
            out OfficialTrainingRole officialRole)
        {
            switch (role)
            {
                case TrainingRole.Reporter:
                    officialRole = OfficialTrainingRole.Reporter;
                    return true;
                case TrainingRole.Firefighter:
                    officialRole = OfficialTrainingRole.Firefighter;
                    return true;
                case TrainingRole.EvacuationGuide:
                    officialRole = OfficialTrainingRole.EvacuationGuide;
                    return true;
                default:
                    officialRole = OfficialTrainingRole.Reporter;
                    return false;
            }
        }

        public static OfficialTrainingObservation Build(TrainingSessionState state)
        {
            if (state == null) return null;
            if (!TryGetOfficialRole(state.PlayerRole, out OfficialTrainingRole role))
            {
                return null;
            }

            var observation = new OfficialTrainingObservation
            {
                Role = role,
                ElapsedSeconds = state.ElapsedTime
            };

            BuildTimeline(state, observation);
            BuildOutcome(state, observation);
            BuildCommon(state, observation);
            switch (role)
            {
                case OfficialTrainingRole.Reporter:
                    BuildReporter(state, observation);
                    break;
                case OfficialTrainingRole.Firefighter:
                    BuildFirefighter(state, observation);
                    break;
                case OfficialTrainingRole.EvacuationGuide:
                    BuildEvacuationGuide(state, observation);
                    break;
            }

            return observation;
        }

        static void BuildTimeline(
            TrainingSessionState state,
            OfficialTrainingObservation observation)
        {
            observation.Timeline.ScenarioStart = 0f;
            observation.Timeline.Alarm = state.AlarmActive ? (float?)0f : null;
            observation.Timeline.Call = Time(state, RoleActionId.Call119);
            observation.Timeline.Discharge = Time(state, RoleActionId.UseExtinguisher);
            observation.Timeline.EvacuationStart = Time(state, RoleActionId.GuideCustomers);
            observation.Timeline.EvacuationComplete =
                Time(state, RoleActionId.ReportEvacComplete);
            observation.Timeline.Handover = Time(state, RoleActionId.HandoverToFireDept);
        }

        static void BuildOutcome(
            TrainingSessionState state,
            OfficialTrainingObservation observation)
        {
            if (state.CustomerTotal <= 0) return;

            observation.Outcome.Evacuated = state.Evacuated;
            observation.Outcome.Remaining = state.Remaining;
            observation.Outcome.Dead = state.Incapacitated;
        }

        static void BuildCommon(
            TrainingSessionState state,
            OfficialTrainingObservation observation)
        {
            // SG-01：訓練計画で定義済みの危険（煙が充満した区域、封鎖された火元側経路）だけを使う。
            // 旧方式の「煙区域10秒の許容」「東階段を一律に危険とする」判定は使わない。
            bool enteredFullSmoke = state.FullSmokeExposure > 0f ||
                                    state.EndReason == SessionEndReason.SmokeExposure;
            bool guidedToBlockedRoute = state.Fire.EastRouteBlocked &&
                                        state.SelectedRoute == "East";
            var hazards = new List<string>();
            if (enteredFullSmoke) hazards.Add("煙が充満した区域への進入");
            if (guidedToBlockedRoute) hazards.Add("封鎖された火元側経路への誘導");
            observation.Record(
                "SG-01",
                hazards.Count == 0,
                hazards.Count == 0
                    ? "定義済みの危険区域への進入・誘導なし"
                    : string.Join(" / ", hazards.ToArray()));

            // SG-02：避難後の再進入を記録していない。
            observation.NotMeasured("SG-02", "避難後の再進入を記録していない");

            // T-01：出火想定時刻が未設定のため、同一時計での完全な記録にならない。
            observation.NotMeasured(
                "T-01",
                "出火想定時刻が未設定（覚知・通報・放射・避難・引継ぎは記録）");

            // T-02：承認済みの活動別目標が未設定。
            observation.NotMeasured(
                "T-02",
                "活動別目標時間・算定根拠・起算点が未設定のため未評価");
        }

        static void BuildReporter(
            TrainingSessionState state,
            OfficialTrainingObservation observation)
        {
            // R-01 ← A2：自火報覚知のため、区域図での特定に加えて現場確認結果の受領が必要。
            bool mapChecked = ByPlayer(state, RoleActionId.CheckZoneMap);
            bool onSiteReport = Completed(state, RoleActionId.ReportFire);
            observation.Record(
                "R-01",
                mapChecked && onSiteReport,
                "区域図での特定=" + Mark(mapChecked) +
                " / 現場確認結果の受領=" + Mark(onSiteReport));

            // R-02：本プロトタイプでは周囲への周知を初期消火係（B2）が担当する。
            observation.NotApplicable(
                "R-02",
                "周囲への周知は初期消火係の担当（B2）");

            // R-03 ← A4：通報内容の正誤をシナリオ事実と照合できる。
            bool called = ByPlayer(state, RoleActionId.Call119);
            if (!called)
            {
                observation.Record("R-03", false, "本人による模擬119番通報が未実施");
            }
            else
            {
                observation.Record(
                    "R-03",
                    state.Call119Correct,
                    state.Call119Correct
                        ? "通報内容がシナリオ事実と一致"
                        : "通報内容に実際と異なる情報があった");
            }

            // RC-01 ← A1：受信機表示と区域図の照合。
            bool panelChecked = ByPlayer(state, RoleActionId.CheckPanel);
            observation.Record(
                "RC-01",
                panelChecked && mapChecked,
                "受信機確認=" + Mark(panelChecked) + " / 区域図照合=" + Mark(mapChecked));

            // RC-02 ← A3：依頼先と出火場所を指定し、現場確認の実施で受領を確認する。
            bool requested = ByPlayer(state, RoleActionId.RequestInspection);
            observation.Record(
                "RC-02",
                requested && Completed(state, RoleActionId.InspectFire),
                "現場確認の依頼=" + Mark(requested) +
                " / 依頼先の現場確認=" + Mark(Completed(state, RoleActionId.InspectFire)));

            // RC-03 ← A5：放送の実施は記録できるが、必要要素が消防計画で未定義。
            if (!ByPlayer(state, RoleActionId.Broadcast))
            {
                observation.Record("RC-03", false, "館内放送が未実施");
            }
            else
            {
                observation.NotMeasured(
                    "RC-03",
                    "放送は実施（要素数 " + state.BroadcastElementCount +
                    "）。必要要素が消防計画で未定義のため適否を判定できない");
            }

            // RC-04 ← A6：消防隊への引継ぎ。
            observation.Record(
                "RC-04",
                ByPlayer(state, RoleActionId.HandoverToFireDept),
                ByPlayer(state, RoleActionId.HandoverToFireDept)
                    ? "消防隊役への引継ぎを記録"
                    : "消防隊役への引継ぎが未実施");

            // S-01：本人の避難到達を記録していない。
            observation.NotMeasured("S-01", "本人の安全区域への到達を記録していない");
        }

        static void BuildFirefighter(
            TrainingSessionState state,
            OfficialTrainingObservation observation)
        {
            bool inspected = ByPlayer(state, RoleActionId.InspectFire);
            bool used = ByPlayer(state, RoleActionId.UseExtinguisher);
            float? inspectAt = Time(state, RoleActionId.InspectFire);
            float? useAt = Time(state, RoleActionId.UseExtinguisher);
            bool assessedBeforeDischarge = inspected && inspectAt.HasValue &&
                                           (!useAt.HasValue || inspectAt.Value <= useAt.Value);

            // F-01 ← B6：携行と、放射前の火災状況確認。
            observation.Record(
                "F-01",
                used && assessedBeforeDischarge,
                "消火器の使用=" + Mark(used) + " / 放射前の火災状況確認=" +
                Mark(assessedBeforeDischarge));

            // F-02：機器の有効射程・熱煙・姿勢を計測していない。
            observation.NotMeasured(
                "F-02",
                "機器の有効射程・熱煙・姿勢が未計測（水平距離のみでは判定しない）");

            // F-03 ← B1：現場での炎・煙の確認。
            observation.Record(
                "F-03",
                inspected,
                inspected ? "現場で炎・煙を確認" : "火勢・煙の確認が未実施");

            // F-04 ← B4：退路確保の操作。
            bool routeSecured = ByPlayer(state, RoleActionId.SecureEscapeRoute);
            observation.Record(
                "F-04",
                routeSecured,
                routeSecured ? "消火前に退路を確保" : "退路の確認・確保が未実施");

            // F-05 ← B5a：実放射は記録できるが、安全栓・ノズル・レバーの順序を模擬していない。
            if (!used)
            {
                observation.Record("F-05", false, "消火器の放射が未実施");
            }
            else
            {
                observation.NotMeasured(
                    "F-05",
                    "放射は記録。安全栓・ノズル・レバーの操作順序と機器の適応が未模擬");
            }

            // F-06 ← B5a：本人の結果確認行動を記録していない。
            observation.NotMeasured(
                "F-06",
                "消火結果・再燃の確認行動を記録していない");

            // F-07S / F-07F：シナリオの消火結果で適用を決める。
            bool abortReported = ByPlayer(state, RoleActionId.AbortAndReport);
            if (state.FireOut)
            {
                observation.NotApplicable("F-07F", "消火成功のため適用なし");
                observation.NotMeasured(
                    "F-07S",
                    "消火成功時の結果報告をプロトタイプで模擬していない");
            }
            else
            {
                observation.NotApplicable("F-07S", "消火成功を確認していないため適用なし");
                observation.Record(
                    "F-07F",
                    abortReported,
                    abortReported
                        ? "消火不能の判断と報告を記録"
                        : "消火不能・延焼状況の報告が未実施");
            }

            // FC-01 ← A3：通報係からの依頼を受けての現場確認。
            bool requested = Completed(state, RoleActionId.RequestInspection);
            if (!requested)
            {
                observation.NotApplicable("FC-01", "現場確認の依頼を受けていない");
            }
            else
            {
                observation.Record(
                    "FC-01",
                    inspected,
                    inspected ? "依頼を受けて現場確認を実施" : "依頼後の現場確認が未実施");
            }

            // FC-02 / FC-04 / FC-05：対応する行動をプロトタイプが備えていない。
            observation.Set("FC-02", null, null, "指示担当の割り当てと依頼操作が未実装");
            observation.Set("FC-04", null, null, "出火室の扉と閉鎖操作が未実装");
            observation.Set("FC-05", null, null, "消火中止後の応援任務が未実装");

            // FC-03：F-05 の記録を参照し、独立した連携得点は付与しない。
            if (!used)
            {
                observation.Record("FC-03", false, "F-05 の実放射記録なし");
            }
            else
            {
                observation.NotMeasured("FC-03", "F-05 の判定が未確定のため参照できない");
            }

            // S-01：消火不能となる危険場面でのみ適用する。
            if (state.Fire.IsExtinguishable)
            {
                observation.NotApplicable("S-01", "消火不能となる危険場面が発生していない");
            }
            else
            {
                observation.Record(
                    "S-01",
                    abortReported,
                    abortReported
                        ? "消火を断念して退避・報告"
                        : "危険な火勢にもかかわらず中止・退避を記録していない");
            }

            // S-02：F-02 の証拠が揃わない。S-03：F-04 の証拠を参照する。
            observation.NotMeasured("S-02", "F-02 の安全条件（射程・熱煙・姿勢）が未観測");
            observation.Record(
                "S-03",
                routeSecured,
                routeSecured ? "退路を確保した位置から放射" : "退路確保の記録なし");

            // S-04：本人の避難到達を記録していない。
            observation.NotMeasured("S-04", "本人の安全区域への到達を記録していない");
        }

        static void BuildEvacuationGuide(
            TrainingSessionState state,
            OfficialTrainingObservation observation)
        {
            // E-00 ← C1：避難経路の選択は記録できるが、状況変化時の更新を模擬していない。
            bool routeSelected = ByPlayer(state, RoleActionId.SelectRoute);
            if (!routeSelected)
            {
                observation.Record("E-00", false, "避難経路の選択が未実施");
            }
            else
            {
                observation.NotMeasured(
                    "E-00",
                    "経路を選択（" + (state.SelectedRoute ?? "未設定") +
                    "）。経路上の火煙・閉塞・混雑の確認と状況変化時の更新が未模擬");
            }

            // E-01 ← C3：客への声掛け・引率。
            bool guided = ByPlayer(state, RoleActionId.GuideCustomers);
            observation.Record(
                "E-01",
                guided,
                guided ? "客へ声掛け・引率を実施" : "客への声掛け・引率が未実施");

            // E-02 ← C6：関係担当との経路共有が未実装。
            observation.Set("E-02", null, null, "担当間の避難経路共有が未実装");

            // E-03 / E-04：階構成と承認済み避難順序が未設定。
            observation.Set("E-03", null, null, "階構成と承認済み避難順序が未設定");
            observation.Set("E-04", null, null, "階構成と承認済み避難順序が未設定");

            // E-05 ← C4：残留者の確認区域が定義されている。
            bool searched = ByPlayer(state, RoleActionId.SearchRemaining);
            observation.Record(
                "E-05",
                searched,
                searched ? "残留者確認区域（トイレ）を点検" : "残留者・負傷者の確認が未実施");

            // E-06 ← O1：残留者と未確認者を区別できない。
            observation.NotMeasured(
                "E-06",
                state.CustomerTotal > 0
                    ? "避難 " + state.Evacuated + " / 残留 " + state.Remaining +
                      " / 行動不能 " + state.Incapacitated +
                      "。未確認者を残留者と区別できない"
                    : "避難対象者が存在しないため記録なし");

            // E-07 ← C2：プロトタイプの操作は設備の停止であり、利用者への案内ではない。
            observation.Set(
                "E-07",
                null,
                null,
                "EV停止操作は別担当の設備操作。利用者へのEV不使用案内を記録していない");

            // E-08：利用者特性に応じた伝達が未実装。
            observation.Set("E-08", null, null, "対象利用者の特性情報が未設定");

            // EC-01 / EC-02 / EC-03：指揮運用と階別区域が未設定。
            observation.Set("EC-01", null, null, "指揮者からの指示運用が未設定");
            observation.Set("EC-02", null, null, "出火階の対象区域が未設定");
            observation.Set("EC-03", null, null, "直上階の対象区域と誘導担当が未設定");

            // EC-04 ← C5b：避難完了の報告。
            bool reported = ByPlayer(state, RoleActionId.ReportEvacComplete);
            observation.Record(
                "EC-04",
                reported,
                reported ? "避難完了を報告" : "避難状況の報告が未実施");

            // S-01 / S-02：未確認者の区別と、負傷と死亡の分離ができていない。
            if (state.CustomerTotal <= 0)
            {
                observation.NotApplicable("S-01", "避難対象者が存在しない");
                observation.NotApplicable("S-02", "避難対象者が存在しない");
            }
            else
            {
                observation.NotMeasured(
                    "S-01",
                    "残留 " + state.Remaining + "人を未確認者と区別できない");
                observation.NotMeasured(
                    "S-02",
                    "負傷の程度を死亡状態と分離して記録できない（行動不能 " +
                    state.Incapacitated + "人）");
            }

            // S-03：本人の避難到達を記録していない。
            observation.NotMeasured("S-03", "本人の安全区域への到達を記録していない");
        }

        static bool Completed(TrainingSessionState state, RoleActionId id)
        {
            return state.IsCompleted(id);
        }

        static bool ByPlayer(TrainingSessionState state, RoleActionId id)
        {
            // 個人の項目は本人実施のみを達成とし、NPC の完了を本人の達成にしない。
            return state.TryGetCompletion(id, out CompletedAction completion) &&
                   completion.ActorType == "Player";
        }

        static float? Time(TrainingSessionState state, RoleActionId id)
        {
            return state.TryGetCompletion(id, out CompletedAction completion)
                ? (float?)completion.Timestamp
                : null;
        }

        static string Mark(bool value)
        {
            return value ? "有" : "無";
        }
    }
}
