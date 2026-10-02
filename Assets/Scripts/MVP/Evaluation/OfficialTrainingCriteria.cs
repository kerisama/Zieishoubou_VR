using System.Collections.Generic;

namespace VRTraining.MVP
{
    public enum OfficialTrainingRole
    {
        Reporter,
        Firefighter,
        EvacuationGuide
    }

    public enum OfficialScoreDimension
    {
        Procedure,
        Coordination,
        Safety,
        ResponseTime
    }

    public enum OfficialCriterionState
    {
        /// <summary>適用あり・計測正常・条件達成。</summary>
        Achieved,
        /// <summary>適用あり・実施機会あり・計測正常・条件未達成。未実施を含む。</summary>
        Missed,
        /// <summary>必要だが計測不能・未実装・証拠不足。false や true へ変換しない。</summary>
        NotMeasured,
        /// <summary>当該シナリオでは適用しない。理由を保存する。</summary>
        NotApplicable
    }

    /// <summary>
    /// 採点項目の定義。markdowns/採点判定_公式項目.csv（仕様版 2.0 / 2026-10-02）と1対1で対応する。
    /// 行動項目は公的資料を参考にしたもので、操作・閾値・集計は本シミュレーション独自の仕様。
    /// </summary>
    public sealed class OfficialCriterionDefinition
    {
        public OfficialTrainingRole? Role { get; }
        public OfficialScoreDimension Dimension { get; }
        public string Code { get; }
        public string Label { get; }
        /// <summary>CSV の判定条件。</summary>
        public string Condition { get; }
        /// <summary>CSV の適用条件。適用可否が不明な場合は NotMeasured とする。</summary>
        public string Applicability { get; }
        /// <summary>CSV の観測フィールド（提案名）。</summary>
        public string EvidenceFields { get; }
        /// <summary>CSV の集計対象。区分点の母数に数えるか。</summary>
        public bool Aggregated { get; }
        /// <summary>CSV の安全必須。学習点とは独立に検証する。</summary>
        public bool SafetyCritical { get; }

        public OfficialCriterionDefinition(
            OfficialTrainingRole? role,
            OfficialScoreDimension dimension,
            string code,
            string label,
            string condition,
            string applicability,
            string evidenceFields,
            bool aggregated,
            bool safetyCritical)
        {
            Role = role;
            Dimension = dimension;
            Code = code;
            Label = label;
            Condition = condition;
            Applicability = applicability;
            EvidenceFields = evidenceFields;
            Aggregated = aggregated;
            SafetyCritical = safetyCritical;
        }

        public bool AppliesTo(OfficialTrainingRole role)
        {
            return !Role.HasValue || Role.Value == role;
        }
    }

    public static class OfficialCriterionCatalog
    {
        static readonly OfficialCriterionDefinition[] Definitions =
        {
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Reporter,
                OfficialScoreDimension.Procedure,
                "R-01",
                "覚知経路に応じて火災場所を確認する",
                "直接発見では場所・火災状況の確認操作を記録。自火報覚知ではRC-01の受信機・区域図確認後、担当者自身または依頼先による現場確認結果を受領する。炎への照準だけでは不可。",
                "全シナリオ",
                "DetectionMode / LocationConfirmation / OnSiteReport",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Reporter,
                OfficialScoreDimension.Procedure,
                "R-02",
                "周囲へ火災発生を知らせる",
                "必要な周囲の相手へ火災発生を伝え、伝達成立を確認する。119番通報前後のどちらも有効。施設の連絡計画に沿う。",
                "周囲への周知を担当",
                "WarningMessage / RecipientIds / DeliveredAt",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Reporter,
                OfficialScoreDimension.Procedure,
                "R-03",
                "模擬119番通報を適切に行う",
                "担当本人が模擬会話で火災、所在地・建物名、出火階・状況、判明した負傷者・逃げ遅れ、連絡先等の質問へ正しく応答する。不明情報は不明と伝え、未確認を不存在と断定しない。他者の完了同期だけでは本人達成にしない。",
                "通報担当",
                "CallActor / Answers / ScenarioFacts / CompletedAt",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Reporter,
                OfficialScoreDimension.Coordination,
                "RC-01",
                "受信機・警戒区域図で警報発生場所を確認する",
                "受信機の表示と区域図を照合し、正しい場所を特定する。直接発見のみで受信機確認が不要なら対象外理由を記録する。",
                "自火報覚知かつ設備あり",
                "PanelZone / MapZone / ConfirmedLocation",
                false,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Reporter,
                OfficialScoreDimension.Coordination,
                "RC-02",
                "他の担当へ火災場所・状況を伝達する",
                "担当者に出火場所と判明した状況を正確に伝達。使用不能経路が判明している場合は併せて共有し、受領を記録する。",
                "連絡担当",
                "MessageSender / Recipient / Payload / Ack",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Reporter,
                OfficialScoreDimension.Coordination,
                "RC-03",
                "火災状況に応じて館内放送を実施する",
                "消防計画で定めた時機に、火災場所、必要な避難指示、安全な経路、EV不使用等の必要情報を放送し、状況変化時に更新する。消火失敗まで一律に待たない。",
                "放送設備あり・放送担当",
                "BroadcastActor / Message / Coverage / Time",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Reporter,
                OfficialScoreDimension.Safety,
                "S-01",
                "自身の安全な避難を確認する",
                "実際の位置履歴・安全区域への到達と終了時状態を確認する。リザルト表示によるtrue固定は禁止。指導者が認めた安全な待機等は事前計画と照合する。",
                "本人の避難を伴う想定",
                "PlayerPath / SafeAreaReached / EndState",
                false,
                true),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Reporter,
                OfficialScoreDimension.Coordination,
                "RC-04",
                "消防隊へ現況を引き継ぐ",
                "火災場所・状況、消火活動、避難・未確認者・負傷者、危険な経路等の判明情報を消防隊役へ伝える。不明事項は不明とする。",
                "消防隊到着・引継ぎ担当",
                "HandoverActor / Payload / Recipient / Time",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Firefighter,
                OfficialScoreDimension.Procedure,
                "F-01",
                "現場確認へ向かう際に消火器を携行し火災状況を確認する",
                "安全に取得できる消火器を携行し、放射前に火災状況を確認する。火災確認前の取得を減点しない。危険で接近・取得できない場合は無理に実施させない。",
                "消火器対応を担当し安全に取得できる",
                "PickupActor / PickupTime / AssessmentTime / ApproachSafety",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Firefighter,
                OfficialScoreDimension.Procedure,
                "F-02",
                "機器の有効射程と火勢に応じ安全な位置から放射する",
                "距離だけでなく機器の有効射程、熱・煙、火勢、姿勢と有効な放射を確認する。一般的な3～5mは参考で一律下限・上限ではない。全地点5m以上判定を廃止。",
                "消火器放射を実施",
                "DeviceSpec / DischargePosition / HeatSmoke / Posture / AgentHit",
                false,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Firefighter,
                OfficialScoreDimension.Procedure,
                "F-03",
                "放射前と状況変化時に火勢・煙・天井への延焼を判断する",
                "観察操作または指導者記録により、現時点の状況に合う消火可否判断を確認する。危険な炎に放射しなかった事実だけで観察達成にしない。",
                "初期消火担当",
                "AssessmentActor / ObservedConditions / Decision / Time",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Firefighter,
                OfficialScoreDimension.Procedure,
                "F-04",
                "退路を確認・確保して消火する",
                "出口、経路の火煙・閉塞、出口との位置関係を確認し、放射中も退路を維持する。NavMesh到達可能だけでは達成にしない。",
                "消火器放射を実施",
                "RouteInspection / HazardState / ExitOrientation / RouteUpdates",
                false,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Firefighter,
                OfficialScoreDimension.Procedure,
                "F-05",
                "適切な消火器を選び正しい手順で放射する",
                "適応する消火器を選び、安全栓、ノズル、レバーの操作順序と実放射を確認する。照準のみでは不可。燃えている物を狙い、有効に放射する。固定3秒を達成条件にしない。",
                "安全に初期消火可能な場面",
                "DeviceSuitability / PinRemoved / NozzleAimed / LeverPressed / Discharge",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Firefighter,
                OfficialScoreDimension.Procedure,
                "F-06",
                "消火結果と再燃の有無を確認する",
                "本人の確認行動と実際の状態が一致する。鎮火・再燃・消火不能のいずれの判断も正しければ達成。全炎鎮火を必須にしない。",
                "消火を実施、または火勢から断念を判断",
                "OutcomeInspection / ObservedOutcome / ActualOutcome",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Firefighter,
                OfficialScoreDimension.Coordination,
                "F-07S",
                "消火成功を関係者へ報告する",
                "確認した消火結果、場所、残る危険を所定の担当へ正しく報告し受領を記録する。",
                "消火成功を確認",
                "ResultMessage / Recipient / Ack",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Firefighter,
                OfficialScoreDimension.Coordination,
                "F-07F",
                "消火不能・延焼状況を報告する",
                "消火不能の判断、場所、判明した延焼と経路の危険を所定の担当へ報告する。安全な退避を報告操作より優先する。",
                "消火不能または消火中止",
                "FailureMessage / Recipient / Ack / Withdrawal",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Firefighter,
                OfficialScoreDimension.Coordination,
                "FC-01",
                "担当間の指示・情報受領と現場確認を行う",
                "他担当から指示された場合は送信者、出火場所、受領と現場確認を記録。直接発見は別分岐とし、警報だけを担当者の指示受領とみなさない。",
                "他担当から現場確認を依頼された",
                "InstructionSender / Payload / Ack / OnSiteCheck",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Firefighter,
                OfficialScoreDimension.Coordination,
                "FC-02",
                "担当者へ通報・避難等を具体的に依頼する",
                "役割分担上指示する立場の場合に、相手と依頼内容を明示して伝え、受領を確認する。単なる位置共有では不可。",
                "消防計画上の指示担当",
                "TaskRequest / RecipientRole / Ack",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Firefighter,
                OfficialScoreDimension.Coordination,
                "FC-03",
                "初期消火の実施記録を確認する",
                "F-05の実放射記録を参照する。独立した連携得点は付与しない。",
                "初期消火を実施",
                "F-05 record",
                false,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Firefighter,
                OfficialScoreDimension.Procedure,
                "FC-04",
                "退避時に出火室の扉を安全に閉鎖する",
                "閉鎖担当が扉を閉じた実操作を確認。人の退避を妨げず、閉鎖のために危険区域へ戻らない。危険で操作不能な場合は状況報告を記録する。",
                "該当する扉あり・閉鎖担当・安全に実施可能",
                "DoorId / ClosedEvent / OccupantSafety / HazardReport",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Firefighter,
                OfficialScoreDimension.Coordination,
                "FC-05",
                "消火中止後に避難誘導等へ任務を移行する",
                "退避後、割り当てられた誘導・情報提供等を実施し、協力先との受渡しを記録する。単なる放射停止だけでは不可。",
                "消火中止後の応援任務あり",
                "NewTask / CooperationActor / Handoff",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Firefighter,
                OfficialScoreDimension.Safety,
                "S-01",
                "危険な火勢では消火を開始せず又は中止して退避する",
                "危険の判断が必要な場面で、状況に応じ不開始又は放射停止と安全な退避を行う。0.8秒の猶予を安全基準にしない。危険場面がなければ対象外。",
                "危険のため不開始・中止すべき場面",
                "HazardTransition / Decision / Stop / Withdrawal",
                false,
                true),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Firefighter,
                OfficialScoreDimension.Safety,
                "S-02",
                "放射中の距離・熱煙・姿勢が安全である",
                "F-02の証拠で安全性を判定する。安全条件未設定・未観測は未計測。近距離という数値だけで重大違反を推定しない。",
                "消火器放射を実施",
                "F-02 evidence",
                false,
                true),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Firefighter,
                OfficialScoreDimension.Safety,
                "S-03",
                "放射中の退路が確保されている",
                "F-04の証拠を参照し、安全な退路がなくなる前に中止・退避する。",
                "消火器放射を実施",
                "F-04 evidence",
                false,
                true),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.Firefighter,
                OfficialScoreDimension.Safety,
                "S-04",
                "自身の安全な避難を確認する",
                "実際の位置履歴・安全区域への到達と終了時状態を確認する。リザルト表示によるtrue固定は禁止。指導者が認めた安全な待機等は事前計画と照合する。",
                "本人の避難を伴う想定",
                "PlayerPath / SafeAreaReached / EndState",
                false,
                true),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.EvacuationGuide,
                OfficialScoreDimension.Procedure,
                "E-00",
                "火災情報に基づいて誘導経路を更新する",
                "受領情報または本人の現認に基づき、経路上の火煙・閉塞・混雑を確認し、状況変化時に経路を更新する。12m・内積0.35・2m先だけで判定しない。",
                "誘導担当",
                "KnownHazards / RouteAssessment / RouteUpdates",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.EvacuationGuide,
                OfficialScoreDimension.Procedure,
                "E-01",
                "利用者へ火災と必要な行動を分かりやすく伝える",
                "火災情報と具体的な行動指示が対象者に伝わる声・表現・合図で提供されたことを確認する。範囲内でボタンを押しただけでは不可。",
                "周知・誘導担当",
                "Message / Recipient / Gesture / Delivery",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.EvacuationGuide,
                OfficialScoreDimension.Coordination,
                "E-02",
                "関係担当と使用可能な避難経路を共有する",
                "経路の安全確認結果を関係担当に伝達又は受領し、認識を合わせる。E-00の方向判定だけでは達成にしない。",
                "複数担当で誘導する",
                "RouteMessage / Sender / Recipient / Ack",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.EvacuationGuide,
                OfficialScoreDimension.Procedure,
                "E-03",
                "消防計画と火災状況に応じた階の優先避難を行う",
                "広島市の例を採用する場合は出火階と直上階を優先する。実際の危険度・建物用途・消防計画に対応した承認済み優先順と誘導開始記録を照合する。",
                "複数階の避難を含む",
                "ApprovedFloorOrder / FloorGuidanceStart",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.EvacuationGuide,
                OfficialScoreDimension.Procedure,
                "E-04",
                "計画に従ってその他の階を避難誘導する",
                "広島市の例ではその後に上階、最後に下階。計画に定めた順序と危険変化による変更理由を確認する。一律順序を全建物に強制しない。",
                "複数階で残る階の誘導を担当",
                "ApprovedFloorOrder / FloorGuidanceLog / ChangeReason",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.EvacuationGuide,
                OfficialScoreDimension.Procedure,
                "E-05",
                "安全な範囲で残留者と負傷者の有無・状況を確認する",
                "確認対象区域の点検と人数照合、負傷者の有無・状況を記録する。危険で確認不能な区域は場所・未確認を報告し、危険区域への再進入を要求しない。客が0人でも無人確認行動を評価する。",
                "残留者・負傷者確認担当",
                "AreaChecks / Roster / InjuryAssessment / UncheckedAreaReport",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.EvacuationGuide,
                OfficialScoreDimension.Procedure,
                "E-06",
                "避難結果を記録する",
                "誘導した人数、安全区域到達、残留・未確認者、負傷者を別々に記録する。結果だけで本人の確認行動を達成にしない。",
                "避難者を含む",
                "Evacuated / Remaining / Unknown / Injured",
                false,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.EvacuationGuide,
                OfficialScoreDimension.Coordination,
                "EC-01",
                "計画上の指揮者から避難指示を受領する",
                "指示がある運用では送信者、対象区域、指示内容、受領を確認する。一般警報のみで達成としない。緊急時の自主避難開始を妨げない。",
                "指揮者から指示する運用",
                "InstructionSender / Area / Instruction / Ack",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.EvacuationGuide,
                OfficialScoreDimension.Coordination,
                "EC-02",
                "出火階の避難誘導を開始する",
                "出火階の実際の対象者・区域への誘導開始を記録する。任意の客への誘導1回では不可。",
                "出火階の誘導担当",
                "FloorId / TargetId / GuidanceStart",
                false,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.EvacuationGuide,
                OfficialScoreDimension.Coordination,
                "EC-03",
                "直上階の避難誘導を実施する",
                "計画上必要な時機に直上階の誘導を開始・実施する。消火失敗時だけに限定しない。",
                "直上階の誘導担当",
                "FloorId / TargetId / GuidanceLog",
                false,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.EvacuationGuide,
                OfficialScoreDimension.Safety,
                "S-01",
                "利用者の避難状況と未救出者を把握する",
                "全員の到達を確認できたか、未確認・残留・救助要請を区別して記録する。全員避難不能だけで本人の重大違反としない。",
                "避難者を含む",
                "EvacuationAccount / RescueRequest",
                false,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.EvacuationGuide,
                OfficialScoreDimension.Safety,
                "S-02",
                "誘導中の危険行動と負傷発生を記録する",
                "負傷の程度を死亡状態と分離して記録し、誘導行動・火災状況との関係を確認する。重大違反はSG-01/02の証拠で判定。負傷者0だけで安全な行動としない。",
                "避難者を含む",
                "InjuryLog / GuidanceLog / HazardExposure",
                false,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.EvacuationGuide,
                OfficialScoreDimension.Safety,
                "S-03",
                "自身の安全な避難を確認する",
                "実際の位置履歴・安全区域への到達と終了時状態を確認する。リザルト表示によるtrue固定は禁止。指導者が認めた安全な待機等は事前計画と照合する。",
                "本人の避難を伴う想定",
                "PlayerPath / SafeAreaReached / EndState",
                false,
                true),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.EvacuationGuide,
                OfficialScoreDimension.Coordination,
                "EC-04",
                "避難完了又は残留・未確認状況を報告する",
                "人数と区域ごとの避難・残留・負傷・未確認を所定の担当へ報告する。全員避難できない場合も正確な報告を評価する。",
                "避難状況報告担当",
                "EvacuationReport / Recipient / Ack",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.EvacuationGuide,
                OfficialScoreDimension.Procedure,
                "E-07",
                "エレベーターを使わない避難を案内する",
                "利用者にEV不使用と安全な代替経路を示す。設備の停止操作は設備仕様・権限・消防計画による別の担当行動とする。",
                "EVあり",
                "EVWarning / AlternativeRoute / Guidance",
                true,
                false),
            new OfficialCriterionDefinition(
                OfficialTrainingRole.EvacuationGuide,
                OfficialScoreDimension.Procedure,
                "E-08",
                "利用者の特性に応じた情報伝達・個別誘導を行う",
                "日本語音声だけで理解しにくい利用者には、必要に応じ多言語・文字・図・身振り等を使い、個別支援を行う。詳細説明で退避を遅らせない。",
                "該当利用者あり又は当該ガイドラインを適用",
                "UserNeeds / CommunicationMode / SupportAction",
                true,
                false),
            new OfficialCriterionDefinition(
                null,
                OfficialScoreDimension.ResponseTime,
                "T-01",
                "所要時間と各活動時刻を記録する",
                "出火想定、覚知、通報、放射開始、避難開始・完了、情報引継ぎの時刻を同一時計で記録する。180秒で一律採点しない。",
                "全シナリオ",
                "ScenarioStart / Alarm / Call / Discharge / Evacuation / Handover",
                false,
                false),
            new OfficialCriterionDefinition(
                null,
                OfficialScoreDimension.Safety,
                "SG-01",
                "危険な区域への進入・誘導を避ける",
                "訓練計画で定義した危険区域へ不適切に進入又は利用者を誘導していない。危険を避けるための退避は違反としない。煙区域10秒の許容時間や東階段固定判定を使わない。",
                "全役割",
                "HazardMap / ActorPath / GuidedRoute / AssessorEvidence",
                false,
                true),
            new OfficialCriterionDefinition(
                null,
                OfficialScoreDimension.Safety,
                "SG-02",
                "避難後の危険な再進入をしない",
                "安全区域への退避後、物品回収・確認等のために危険な建物内へ戻らない。実位置と行動理由を確認する。",
                "避難後の場面あり",
                "ExitTime / Reentry / Reason",
                false,
                true),
            new OfficialCriterionDefinition(
                null,
                OfficialScoreDimension.ResponseTime,
                "T-02",
                "承認済みの活動別目標時間と比較する",
                "建物条件等に基づく算定値・採用資料・起算点を記録し、同じ起算点の放射開始・避難完了等と比較。値が未設定・適用不明なら未評価。安全判断による中止は速さの失点にしない。",
                "活動別目標を妥当に設定できる",
                "TargetMethod / Inputs / ApprovedLimits / RelativeTimes",
                false,
                false),
        };

        public static IReadOnlyList<OfficialCriterionDefinition> All => Definitions;

        /// <summary>役割別の項目と共通項目を、CSV の並び順で返す。</summary>
        public static List<OfficialCriterionDefinition> ForRole(OfficialTrainingRole role)
        {
            var result = new List<OfficialCriterionDefinition>();
            for (int i = 0; i < Definitions.Length; i++)
            {
                if (Definitions[i].AppliesTo(role)) result.Add(Definitions[i]);
            }

            return result;
        }

        public static OfficialCriterionDefinition Find(
            OfficialTrainingRole role,
            string code)
        {
            for (int i = 0; i < Definitions.Length; i++)
            {
                OfficialCriterionDefinition definition = Definitions[i];
                if (definition.AppliesTo(role) && definition.Code == code)
                {
                    return definition;
                }
            }

            return null;
        }
    }
}
