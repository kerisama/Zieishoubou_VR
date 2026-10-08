using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace VRTraining.MVP.Tests
{
    public sealed class TrainingDomainTests
    {
        [Test]
        public void ReporterToFirefighterGate_FollowsDependencyChain()
        {
            var state = NewState(TrainingRole.Reporter);

            Assert.That(state.CanExecute(RoleActionId.CheckPanel), Is.True);
            Assert.That(state.CanExecute(RoleActionId.CheckZoneMap), Is.False);

            Complete(state, RoleActionId.CheckPanel);
            Assert.That(state.CanExecute(RoleActionId.CheckZoneMap), Is.True);
            Complete(state, RoleActionId.CheckZoneMap);
            Complete(state, RoleActionId.RequestInspection);

            Assert.That(state.CanExecute(RoleActionId.InspectFire), Is.True);
            Assert.That(state.CanExecute(RoleActionId.Call119), Is.False);
            Complete(state, RoleActionId.InspectFire);
            Complete(state, RoleActionId.ShoutFire);
            Complete(state, RoleActionId.ReportFire);
            Assert.That(state.CanExecute(RoleActionId.Call119), Is.True);
        }

        [Test]
        public void Handover_RequiresAllThreeRoleReports()
        {
            var state = NewState(TrainingRole.Reporter);
            CompleteThroughFireReport(state);
            Complete(state, RoleActionId.Call119);
            Assert.That(state.CanExecute(RoleActionId.HandoverToFireDept), Is.False);

            Complete(state, RoleActionId.SecureEscapeRoute);
            Complete(state, RoleActionId.UseExtinguisher);
            Complete(state, RoleActionId.AbortAndReport);
            Complete(state, RoleActionId.SelectRoute, "West");
            Complete(state, RoleActionId.BlockElevator);
            Complete(state, RoleActionId.GuideCustomers);
            Complete(state, RoleActionId.SearchRemaining);
            Complete(state, RoleActionId.GuideStraggler);
            Assert.That(state.CanExecute(RoleActionId.ReportEvacComplete), Is.False);
            state.UpdateCustomerCounts(state.CustomerTotal, 0, 0);
            Complete(state, RoleActionId.ReportEvacComplete);

            Assert.That(state.CanExecute(RoleActionId.HandoverToFireDept), Is.True);
        }

        [Test]
        public void Prototype_UnsafeGuidanceMarksSafetyRetrainingWithoutCappingTheScore()
        {
            var state = NewState(TrainingRole.EvacuationGuide);
            state.Fire.EastRouteBlocked = true;
            CompleteThroughFireReport(state);
            Complete(state, RoleActionId.SelectRoute, "East", "Player");
            Complete(state, RoleActionId.BlockElevator);
            Complete(state, RoleActionId.GuideCustomers, null, "Player");
            Complete(state, RoleActionId.SearchRemaining, null, "Player");
            Complete(state, RoleActionId.GuideStraggler, null, "Player");
            state.UpdateCustomerCounts(state.CustomerTotal, 0, 0);
            Complete(state, RoleActionId.ReportEvacComplete, null, "Player");
            state.ElapsedTime = 100f;

            OfficialTrainingResult result = OfficialTrainingEvaluator.Evaluate(
                PrototypeObservationBuilder.Build(state));

            // 旧方式の59点上限は廃止し、安全は独立した判定として表示する。
            Assert.That(result.SafetyVerdict,
                Is.EqualTo(OfficialSafetyVerdict.RetrainingRequired));
            Assert.That(result.SafetyRetrainingItems.Exists(item => item.Code == "SG-01"),
                Is.True);
        }

        [Test]
        public void Prototype_SafeGuidanceKeepsSafetyConfirmedPaths()
        {
            var state = NewState(TrainingRole.EvacuationGuide);
            state.Fire.EastRouteBlocked = true;
            CompleteThroughFireReport(state);
            Complete(state, RoleActionId.SelectRoute, "West", "Player");
            Complete(state, RoleActionId.BlockElevator);
            Complete(state, RoleActionId.GuideCustomers, null, "Player");
            Complete(state, RoleActionId.SearchRemaining, null, "Player");
            Complete(state, RoleActionId.GuideStraggler, null, "Player");
            state.UpdateCustomerCounts(state.CustomerTotal, 0, 0);
            Complete(state, RoleActionId.ReportEvacComplete, null, "Player");
            state.ElapsedTime = 100f;

            OfficialTrainingResult result = OfficialTrainingEvaluator.Evaluate(
                PrototypeObservationBuilder.Build(state));

            Assert.That(result.SafetyRetrainingItems.Count, Is.EqualTo(0));
            // 本人の避難到達などが未計測のため、安全は評価未完了となる。
            Assert.That(result.SafetyVerdict,
                Is.EqualTo(OfficialSafetyVerdict.EvaluationIncomplete));
        }

        [Test]
        public void ActionPointTotals_MatchDesignDocument()
        {
            int accuracy = ActionCatalog.AccuracyMaximum(TrainingRole.Reporter) +
                           ActionCatalog.AccuracyMaximum(TrainingRole.Firefighter) +
                           ActionCatalog.AccuracyMaximum(TrainingRole.EvacuationGuide);
            int coordination = ActionCatalog.CoordinationMaximum(TrainingRole.Reporter) +
                               ActionCatalog.CoordinationMaximum(TrainingRole.Firefighter) +
                               ActionCatalog.CoordinationMaximum(TrainingRole.EvacuationGuide);

            Assert.That(ActionCatalog.All.Count, Is.EqualTo(18));
            Assert.That(accuracy, Is.EqualTo(16));
            Assert.That(coordination, Is.EqualTo(10));
        }

        [Test]
        public void ScenarioJson_ParsesValidatedS01Configuration()
        {
            string path = Path.Combine(
                Application.streamingAssetsPath,
                "Scenarios",
                ScenarioLoader.S01FileName);

            ScenarioData scenario = ScenarioLoader.FromJson(File.ReadAllText(path));

            Assert.That(scenario.scenarioId, Is.EqualTo("S-01"));
            Assert.That(scenario.randomSeed, Is.EqualTo(20260816));
            Assert.That(scenario.timeLimitSeconds, Is.EqualTo(600f));
            Assert.That(scenario.customers.total, Is.EqualTo(12));
            Assert.That(scenario.customers.knowledge.all, Is.EqualTo(3));
            Assert.That(scenario.customers.knowledge.partial, Is.EqualTo(5));
            Assert.That(scenario.customers.knowledge.none, Is.EqualTo(4));
            Assert.That(scenario.customers.stragglers, Has.Length.EqualTo(1));
            Assert.That(scenario.fire.forceExtinguishFailure, Is.True);
        }

        [Test]
        public void ScenarioJson_RejectsCustomerCountsThatDoNotMatchTotal()
        {
            const string invalidJson =
                "{\"scenarioId\":\"S-01\",\"randomSeed\":1,\"timeLimitSeconds\":600," +
                "\"fire\":{\"origin\":[0,0,0],\"initialArea\":0.6}," +
                "\"customers\":{\"total\":12," +
                "\"knowledge\":{\"all\":1,\"partial\":1,\"none\":1}," +
                "\"normalcyBias\":{\"high\":3,\"mid\":6,\"low\":3}," +
                "\"stragglers\":[{\"spawn\":\"restroom_2f\"}]}}";

            Assert.Throws<InvalidDataException>(() => ScenarioLoader.FromJson(invalidJson));
        }

        [Test]
        public void IdenticalNonTimeInputs_ProduceIdenticalResearchScores()
        {
            TrainingSessionState first = NewState(TrainingRole.Reporter);
            TrainingSessionState second = NewState(TrainingRole.Reporter);
            CompleteThroughFireReport(first);
            CompleteThroughFireReport(second);
            Complete(first, RoleActionId.Call119, null, "Player");
            Complete(second, RoleActionId.Call119, null, "Player");
            Complete(first, RoleActionId.Broadcast, null, "Player");
            Complete(second, RoleActionId.Broadcast, null, "Player");
            first.ElapsedTime = 190f;
            second.ElapsedTime = 390f;

            OfficialTrainingResult firstScore = OfficialTrainingEvaluator.Evaluate(
                PrototypeObservationBuilder.Build(first));
            OfficialTrainingResult secondScore = OfficialTrainingEvaluator.Evaluate(
                PrototypeObservationBuilder.Build(second));

            // 所要時間は学習点へ加算しないため、同じ行動なら同じ結果になる。
            Assert.That(firstScore.HasLearningScore, Is.EqualTo(secondScore.HasLearningScore));
            Assert.That(firstScore.LearningScore, Is.EqualTo(secondScore.LearningScore));
            Assert.That(firstScore.SafetyVerdict, Is.EqualTo(secondScore.SafetyVerdict));
            Assert.That(firstScore.TimeVerdict, Is.EqualTo(secondScore.TimeVerdict));
        }

        [Test]
        public void OfficialTraining_UnmeasuredCriteriaAreExcludedFromMeasuredCount()
        {
            var observation = new OfficialTrainingObservation
            {
                Role = OfficialTrainingRole.Reporter
            };
            observation.Record("R-02", true);
            observation.NotMeasured("R-01", "場所確認の記録が未実装");
            observation.NotMeasured("R-03", "回答内容の照合が未実装");

            OfficialTrainingResult result = OfficialTrainingEvaluator.Evaluate(observation);
            OfficialScoreSection procedure = result.GetSection(
                OfficialScoreDimension.Procedure);

            Assert.That(procedure.ApplicableCount, Is.EqualTo(3));
            Assert.That(procedure.MeasuredCount, Is.EqualTo(1));
            Assert.That(procedure.AchievedCount, Is.EqualTo(1));
            Assert.That(procedure.ObservedAchievementRate, Is.EqualTo(100f));
            Assert.That(procedure.MeasurementCoverage, Is.EqualTo(33.3f).Within(0.05f));
            Assert.That(procedure.IsConfirmed, Is.False);
        }

        [Test]
        public void OfficialTraining_NotApplicableCriteriaLeaveTheDenominator()
        {
            var observation = new OfficialTrainingObservation
            {
                Role = OfficialTrainingRole.Firefighter
            };
            observation.NotApplicable("F-07S", "消火失敗のため適用なし");

            OfficialScoreSection coordination = OfficialTrainingEvaluator
                .Evaluate(observation)
                .GetSection(OfficialScoreDimension.Coordination);
            OfficialCriterionResult excluded = coordination.Criteria.Find(
                item => item.Code == "F-07S");

            Assert.That(excluded.State,
                Is.EqualTo(OfficialCriterionState.NotApplicable));
            Assert.That(
                coordination.Criteria.FindAll(item =>
                    item.Aggregated &&
                    item.State != OfficialCriterionState.NotApplicable).Count,
                Is.EqualTo(coordination.ApplicableCount));
        }

        [Test]
        public void OfficialTraining_UnknownApplicabilityBecomesNotMeasured()
        {
            var observation = new OfficialTrainingObservation
            {
                Role = OfficialTrainingRole.Reporter
            };
            observation.Set("RC-03", null, null, "放送設備の有無が未設定");

            OfficialScoreSection coordination = OfficialTrainingEvaluator
                .Evaluate(observation)
                .GetSection(OfficialScoreDimension.Coordination);

            Assert.That(coordination.Criteria.Find(item => item.Code == "RC-03").State,
                Is.EqualTo(OfficialCriterionState.NotMeasured));
        }

        [Test]
        public void OfficialTraining_LearningScoreNeedsEveryApplicableSectionMeasured()
        {
            var observation = new OfficialTrainingObservation
            {
                Role = OfficialTrainingRole.Reporter
            };
            observation.Record("R-01", true);
            observation.Record("R-02", true);
            observation.Record("R-03", true);
            observation.NotMeasured("RC-02", "受領の記録が未実装");

            OfficialTrainingResult result = OfficialTrainingEvaluator.Evaluate(observation);

            // 情報連携が計測数0のため、学習点は算出しない。
            Assert.That(
                result.GetSection(OfficialScoreDimension.Procedure).IsConfirmed,
                Is.True);
            Assert.That(result.HasLearningScore, Is.False);
        }

        [Test]
        public void OfficialTraining_LearningScoreWeightsProcedureAndCoordinationEqually()
        {
            var observation = new OfficialTrainingObservation
            {
                Role = OfficialTrainingRole.Reporter
            };
            observation.Record("R-01", true);
            observation.Record("R-02", true);
            observation.Record("R-03", true);
            observation.Record("RC-02", false);
            observation.NotApplicable("RC-01", "自火報覚知ではない");
            observation.NotApplicable("RC-03", "放送設備なし");
            observation.NotApplicable("RC-04", "引継ぎ担当ではない");

            OfficialTrainingResult result = OfficialTrainingEvaluator.Evaluate(observation);

            Assert.That(result.HasLearningScore, Is.True);
            Assert.That(result.IsLearningScoreConfirmed, Is.True);
            Assert.That(result.LearningScore, Is.EqualTo(50f));
        }

        [Test]
        public void OfficialTraining_SafetyAndTimeDoNotChangeTheLearningScore()
        {
            var observation = new OfficialTrainingObservation
            {
                Role = OfficialTrainingRole.Firefighter
            };
            observation.Record("F-01", true);
            observation.Record("F-03", true);
            observation.Record("F-05", true);
            observation.Record("F-06", true);
            observation.Record("F-07S", true);
            observation.NotApplicable("F-07F", "消火成功のため適用なし");
            observation.NotApplicable("FC-01", "依頼元なし");
            observation.NotApplicable("FC-02", "指示担当ではない");
            observation.NotApplicable("FC-04", "対象の扉なし");
            observation.NotApplicable("FC-05", "応援任務なし");
            // 安全必須項目を未達成にしても学習点は変わらない。
            observation.Record("S-01", false, "危険な火勢で放射を継続");

            OfficialTrainingResult result = OfficialTrainingEvaluator.Evaluate(observation);

            Assert.That(result.LearningScore, Is.EqualTo(100f));
            Assert.That(result.IsLearningScoreConfirmed, Is.True);
            Assert.That(result.SafetyVerdict,
                Is.EqualTo(OfficialSafetyVerdict.RetrainingRequired));
        }

        [Test]
        public void OfficialTraining_SafetyVerdictPrefersRetrainingOverIncomplete()
        {
            var observation = new OfficialTrainingObservation
            {
                Role = OfficialTrainingRole.Firefighter
            };
            observation.Record("S-01", false, "危険な火勢で放射を継続");
            observation.NotMeasured("S-02", "射程・熱煙・姿勢が未観測");
            observation.Record("S-04", true, "安全区域への到達を確認");

            OfficialTrainingResult result = OfficialTrainingEvaluator.Evaluate(observation);

            Assert.That(result.SafetyVerdict,
                Is.EqualTo(OfficialSafetyVerdict.RetrainingRequired));
            Assert.That(result.SafetyRetrainingItems.Count, Is.EqualTo(1));
            // 要再訓練と未計測は併記できるよう、どちらも保持する。
            Assert.That(result.SafetyUnmeasuredItems.Count, Is.GreaterThan(0));
        }

        [Test]
        public void OfficialTraining_SafetyVerdictIsConfirmedOnlyWhenEveryItemAchieved()
        {
            var observation = new OfficialTrainingObservation
            {
                Role = OfficialTrainingRole.Reporter
            };
            observation.Record("S-01", true, "安全区域への到達を確認");
            observation.NotApplicable("SG-01", "危険区域の設定なし");
            observation.NotApplicable("SG-02", "避難後の場面なし");

            OfficialTrainingResult result = OfficialTrainingEvaluator.Evaluate(observation);

            Assert.That(result.SafetyVerdict,
                Is.EqualTo(OfficialSafetyVerdict.Confirmed));
        }

        [Test]
        public void OfficialTraining_TimeIsNotEvaluatedWithoutApprovedTargets()
        {
            var observation = new OfficialTrainingObservation
            {
                Role = OfficialTrainingRole.Reporter,
                ElapsedSeconds = 600f
            };

            OfficialTrainingResult result = OfficialTrainingEvaluator.Evaluate(observation);

            // 180秒の一律採点は廃止したため、目標未設定なら時間は未評価。
            Assert.That(result.TimeVerdict, Is.EqualTo(OfficialTimeVerdict.NotEvaluated));
            Assert.That(result.HasLearningScore, Is.False);
        }

        [Test]
        public void OfficialTraining_TimeUsesApprovedActivityTargets()
        {
            var observation = new OfficialTrainingObservation
            {
                Role = OfficialTrainingRole.Reporter,
                ElapsedSeconds = 240f
            };
            observation.ActivityTargets.Add(new OfficialActivityTimeTarget
            {
                ActivityName = "通報完了",
                TargetMethod = "施設消防計画の算定値",
                Origin = "覚知",
                ApprovedLimitSeconds = 120f,
                MeasuredSeconds = 150f
            });
            observation.ActivityTargets.Add(new OfficialActivityTimeTarget
            {
                ActivityName = "避難完了",
                Origin = "避難開始",
                MeasuredSeconds = 200f
            });

            OfficialTrainingResult result = OfficialTrainingEvaluator.Evaluate(observation);

            Assert.That(result.TimeVerdict,
                Is.EqualTo(OfficialTimeVerdict.ImprovementRequired));
            Assert.That(result.ExceededTargets.Count, Is.EqualTo(1));
            // 算定根拠と上限が揃わない目標は比較しない。
            Assert.That(result.UncomparableTargets.Count, Is.EqualTo(1));
        }

        [TestCase(true, "F-07S", "F-07F")]
        [TestCase(false, "F-07F", "F-07S")]
        public void OfficialTraining_FirefighterScoresTheReportedOutcome(
            bool extinguished,
            string applicableCode,
            string notApplicableCode)
        {
            var observation = new OfficialTrainingObservation
            {
                Role = OfficialTrainingRole.Firefighter
            };
            observation.Record(applicableCode, true, "報告の受領を確認");
            observation.NotApplicable(
                notApplicableCode,
                extinguished ? "消火成功のため適用なし" : "消火不能のため適用なし");

            OfficialScoreSection coordination = OfficialTrainingEvaluator
                .Evaluate(observation)
                .GetSection(OfficialScoreDimension.Coordination);

            Assert.That(coordination.Criteria.Find(item => item.Code == applicableCode).State,
                Is.EqualTo(OfficialCriterionState.Achieved));
            Assert.That(
                coordination.Criteria.Find(item => item.Code == notApplicableCode).State,
                Is.EqualTo(OfficialCriterionState.NotApplicable));
        }

        [Test]
        public void OfficialTraining_CatalogMatchesTheSpecifiedAggregationFlags()
        {
            // 安全必須の項目は集計対象から外し、学習点と二重に評価しない。
            for (int i = 0; i < OfficialCriterionCatalog.All.Count; i++)
            {
                OfficialCriterionDefinition definition = OfficialCriterionCatalog.All[i];
                if (!definition.SafetyCritical) continue;

                Assert.That(definition.Aggregated, Is.False, definition.Code);
            }

            // 集計対象は行動手順と情報連携だけに存在する。
            for (int i = 0; i < OfficialCriterionCatalog.All.Count; i++)
            {
                OfficialCriterionDefinition definition = OfficialCriterionCatalog.All[i];
                if (!definition.Aggregated) continue;

                Assert.That(
                    definition.Dimension == OfficialScoreDimension.Procedure ||
                    definition.Dimension == OfficialScoreDimension.Coordination,
                    Is.True,
                    definition.Code);
            }
        }
        [Test]
        public void GameTodo_ReporterSharesSituationBeforeCalling119()
        {
            System.Type controllerType = System.Type.GetType(
                "GameSceneUIController, Assembly-CSharp");
            Assert.That(controllerType, Is.Not.Null);

            System.Reflection.MethodInfo buildToDo = controllerType.GetMethod(
                "BuildToDoText",
                System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.NonPublic);
            Assert.That(buildToDo, Is.Not.Null);

            System.Type roleType = controllerType.Assembly.GetType(
                "TitleSceneController+TrainingRole");
            Assert.That(roleType, Is.Not.Null);
            object reportRole = System.Enum.Parse(roleType, "Report");

            string beforeDiscovery = (string)buildToDo.Invoke(
                null,
                new[] { reportRole, (object)1, 0, false, false, false, false, false, false, false });
            string afterDiscovery = (string)buildToDo.Invoke(
                null,
                new[] { reportRole, (object)1, 0, false, false, true, false, false, false, false });
            string afterSituationShare = (string)buildToDo.Invoke(
                null,
                new[] { reportRole, (object)1, 0, false, false, true, false, true, false, false });

            Assert.That(beforeDiscovery, Does.Contain("Gキーで確認"));
            Assert.That(beforeDiscovery, Does.Not.Contain("119番通報してください"));
            Assert.That(afterDiscovery, Does.Contain("Rキーで他の従業員"));
            Assert.That(afterDiscovery, Does.Not.Contain("119番通報してください"));
            Assert.That(afterSituationShare, Does.Contain("119番通報してください"));
        }

        [Test]
        public void GameTodo_ReporterSwitchesToEvacuationAfter119Call()
        {
            System.Type controllerType = System.Type.GetType(
                "GameSceneUIController, Assembly-CSharp");
            Assert.That(controllerType, Is.Not.Null);

            System.Reflection.MethodInfo buildToDo = controllerType.GetMethod(
                "BuildToDoText",
                System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.NonPublic);
            Assert.That(buildToDo, Is.Not.Null);

            System.Type roleType = controllerType.Assembly.GetType(
                "TitleSceneController+TrainingRole");
            Assert.That(roleType, Is.Not.Null);
            object reportRole = System.Enum.Parse(roleType, "Report");

            string beforeCustomerWarning = (string)buildToDo.Invoke(
                null,
                new[] { reportRole, (object)1, 0, false, true, true, false, true, false, false });
            string afterCall = (string)buildToDo.Invoke(
                null,
                new[] { reportRole, (object)1, 0, false, true, true, false, true, false, true });

            Assert.That(beforeCustomerWarning, Does.Contain("Eキーで周りの客"));
            Assert.That(beforeCustomerWarning, Does.Contain(
                "火災が発生しています。落ち着いて従業員の指示に従ってください。"));
            Assert.That(afterCall, Does.Contain("消防への通報が完了しました"));
            Assert.That(afterCall, Does.Contain("避難してください"));
        }

        [Test]
        public void GameTodo_FirefighterAdvancesToRetreatWhenFireIsUnextinguishable()
        {
            System.Type controllerType = System.Type.GetType(
                "GameSceneUIController, Assembly-CSharp");
            Assert.That(controllerType, Is.Not.Null);

            System.Reflection.MethodInfo buildToDo = controllerType.GetMethod(
                "BuildToDoText",
                System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.NonPublic);
            Assert.That(buildToDo, Is.Not.Null);

            System.Type roleType = controllerType.Assembly.GetType(
                "TitleSceneController+TrainingRole");
            Assert.That(roleType, Is.Not.Null);
            object firefighterRole = System.Enum.Parse(roleType, "Fireman");

            string whileExtinguishable = (string)buildToDo.Invoke(
                null,
                new[] { firefighterRole, (object)1, 0, false, false, true, false, false, false, false });
            string afterUnextinguishable = (string)buildToDo.Invoke(
                null,
                new[] { firefighterRole, (object)1, 1, false, false, true, false, false, false, false });
            string afterFailureReport = (string)buildToDo.Invoke(
                null,
                new[] { firefighterRole, (object)1, 1, false, false, true, false, false, true, false });

            Assert.That(whileExtinguishable, Does.Contain("火元へ放射してください"));
            Assert.That(afterUnextinguishable, Does.Contain("消火を中止"));
            Assert.That(afterUnextinguishable, Does.Contain("火災状況と消火失敗を報告してください"));
            Assert.That(afterUnextinguishable, Does.Not.Contain("火元へ放射してください"));
            Assert.That(afterFailureReport, Does.Contain("避難誘導を開始してください"));
        }

        [Test]
        public void GameTodo_FirefighterShowsReadyStatusAfterSafetyPinIsPulled()
        {
            System.Type controllerType = System.Type.GetType(
                "GameSceneUIController, Assembly-CSharp");
            Assert.That(controllerType, Is.Not.Null);

            System.Reflection.MethodInfo buildToDo = controllerType.GetMethod(
                "BuildToDoText",
                System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.NonPublic);
            Assert.That(buildToDo, Is.Not.Null);

            System.Type roleType = controllerType.Assembly.GetType(
                "TitleSceneController+TrainingRole");
            Assert.That(roleType, Is.Not.Null);
            object firefighterRole = System.Enum.Parse(roleType, "Fireman");

            string beforePinPull = (string)buildToDo.Invoke(
                null,
                new[] { firefighterRole, (object)1, 0, false, false, true, false, false, false, false });
            string afterPinPull = (string)buildToDo.Invoke(
                null,
                new[] { firefighterRole, (object)1, 0, false, false, true, true, false, false, false });

            Assert.That(beforePinPull, Does.Not.Contain("消火器：使用可能です"));
            Assert.That(afterPinPull, Does.Contain("消火器：使用可能です"));
        }

        [Test]
        public void GameTodo_FirefighterReportsSuccessfulExtinguishing()
        {
            System.Type controllerType = System.Type.GetType(
                "GameSceneUIController, Assembly-CSharp");
            Assert.That(controllerType, Is.Not.Null);
            System.Reflection.MethodInfo buildToDo = controllerType.GetMethod(
                "BuildToDoText",
                System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.NonPublic);
            System.Type roleType = controllerType.Assembly.GetType(
                "TitleSceneController+TrainingRole");
            object firefighterRole = System.Enum.Parse(roleType, "Fireman");

            string afterExtinguishing = (string)buildToDo.Invoke(
                null,
                new[] { firefighterRole, (object)0, 0, true, false, true, false, true, false, false });
            string afterSuccessReport = (string)buildToDo.Invoke(
                null,
                new[] { firefighterRole, (object)0, 0, true, false, true, false, true, true, false });

            Assert.That(afterExtinguishing,
                Does.Contain("火元を確認し、消火完了を報告してください"));
            Assert.That(afterSuccessReport,
                Does.Contain("避難誘導を開始してください"));
        }

        [Test]
        public void GameTodo_SharedSituationAndOutcomeAreShownToRecipientRoles()
        {
            System.Type controllerType = System.Type.GetType(
                "GameSceneUIController, Assembly-CSharp");
            Assert.That(controllerType, Is.Not.Null);
            System.Reflection.MethodInfo buildShared = controllerType.GetMethod(
                "BuildSharedSituationText",
                System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.NonPublic);
            Assert.That(buildShared, Is.Not.Null);
            System.Type roleType = controllerType.Assembly.GetType(
                "TitleSceneController+TrainingRole");
            object reporterRole = System.Enum.Parse(roleType, "Report");
            object firefighterRole = System.Enum.Parse(roleType, "Fireman");
            object escortRole = System.Enum.Parse(roleType, "Escort");

            string firefighterInfo = (string)buildShared.Invoke(
                null,
                new[] { firefighterRole, (object)true, false, false,
                    "火元1", "出口1", "更新火元", "なし" });
            string escortUpdatedInfo = (string)buildShared.Invoke(
                null,
                new[] { escortRole, (object)true, true, false,
                    "火元1", "出口1", "更新火元", "出口2" });
            string reporterOutcomeInfo = (string)buildShared.Invoke(
                null,
                new[] { reporterRole, (object)true, true, true,
                    "火元1", "出口1", "更新火元", "なし" });

            Assert.That(firefighterInfo, Does.Contain("火災位置：火元1"));
            Assert.That(escortUpdatedInfo, Does.Contain("消火結果：消火失敗"));
            Assert.That(escortUpdatedInfo, Does.Contain("火災位置：更新火元"));
            Assert.That(escortUpdatedInfo, Does.Contain("使えない出口：出口2"));
            Assert.That(reporterOutcomeInfo, Does.Contain("消火結果：消火完了"));
        }


        [Test]
        public void BuildSettings_StartAtTitleAndContainEveryRuntimeScene()
        {
            string[] expectedPaths =
            {
                "Assets/Scenes/Title.unity",
                "Assets/Scenes/Game.unity",
                "Assets/Scenes/SampleScene/VRTrainingMVP.unity"
            };
            EditorBuildSettingsScene[] scenes = EditorBuildSettings.scenes;

            Assert.That(scenes, Has.Length.EqualTo(expectedPaths.Length));
            for (int i = 0; i < expectedPaths.Length; i++)
            {
                Assert.That(scenes[i].enabled, Is.True,
                    expectedPaths[i] + " must be enabled");
                Assert.That(scenes[i].path, Is.EqualTo(expectedPaths[i]));
                Assert.That(AssetDatabase.LoadAssetAtPath<SceneAsset>(expectedPaths[i]),
                    Is.Not.Null,
                    expectedPaths[i] + " must resolve to a scene asset");
            }
        }

        [Test]
        public void GameScene_ContainsUiRequiredByGameSceneController()
        {
            const string scenePath = "Assets/Scenes/Game.unity";
            string sceneYaml = File.ReadAllText(scenePath);
            string[] panelNames =
            {
                "UIforPractice",
                "UIforRecon",
                "UIforResult"
            };
            foreach (string panelName in panelNames)
            {
                Assert.That(sceneYaml, Does.Contain("  m_Name: " + panelName),
                    panelName + " is required by GameSceneUIController");
            }
        }

        static TrainingSessionState NewState(TrainingRole playerRole)
        {
            return new TrainingSessionState
            {
                SessionId = "test",
                PlayerRole = playerRole,
                AlarmActive = true
            };
        }

        static void CompleteThroughFireReport(TrainingSessionState state)
        {
            Complete(state, RoleActionId.CheckPanel);
            Complete(state, RoleActionId.CheckZoneMap);
            Complete(state, RoleActionId.RequestInspection);
            Complete(state, RoleActionId.InspectFire);
            Complete(state, RoleActionId.ShoutFire);
            Complete(state, RoleActionId.ReportFire);
        }

        static void Complete(
            TrainingSessionState state,
            RoleActionId id,
            string route = null,
            string actorType = "NPC")
        {
            Assert.That(state.CanExecute(id), Is.True, id + " should be executable");
            state.CompleteAction(id, state.CompletedActions.Count + 1, actorType, actorType + "_1", route);
        }
    }
}
