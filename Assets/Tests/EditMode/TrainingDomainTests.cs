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
        public void SafetyGate_CapsOverallScoreAt59()
        {
            var state = NewState(TrainingRole.EvacuationGuide);
            CompleteThroughFireReport(state);
            Complete(state, RoleActionId.SelectRoute, "East", "Player");
            Complete(state, RoleActionId.BlockElevator, null, "Player");
            Complete(state, RoleActionId.GuideCustomers, null, "Player");
            Complete(state, RoleActionId.SearchRemaining, null, "Player");
            Complete(state, RoleActionId.GuideStraggler, null, "Player");
            state.UpdateCustomerCounts(state.CustomerTotal, 0, 0);
            Complete(state, RoleActionId.ReportEvacComplete, null, "Player");
            state.AddPenalty(ScoreCategory.Safety, "major", 4, 10f, "major safety issue");
            state.ElapsedTime = 100f;

            ScoreResult result = EvaluationEngine.Evaluate(state);

            Assert.That(result.Safety, Is.LessThan(60f));
            Assert.That(result.Overall, Is.LessThanOrEqualTo(59f));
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

            ScoreResult firstScore = EvaluationEngine.Evaluate(first);
            ScoreResult secondScore = EvaluationEngine.Evaluate(second);

            Assert.That(firstScore.Accuracy, Is.EqualTo(secondScore.Accuracy));
            Assert.That(firstScore.Coordination, Is.EqualTo(secondScore.Coordination));
            Assert.That(firstScore.Safety, Is.EqualTo(secondScore.Safety));
            Assert.That(firstScore.ResponseTime, Is.Not.EqualTo(secondScore.ResponseTime));
        }

        [Test]
        public void OfficialTraining_UnmeasuredCriteriaAreExcludedFromScore()
        {
            var observation = new OfficialTrainingObservation
            {
                Role = OfficialTrainingRole.Reporter,
                ElapsedSeconds = 120f,
                FireFailure = false,
                FireWarningGiven = true,
                Call119Completed = true,
                AlarmLocationChecked = null,
                FireLocationShared = null,
                FailureBroadcastMade = null,
                PlayerEvacuated = true
            };

            OfficialTrainingResult result = OfficialTrainingEvaluator.Evaluate(observation);
            OfficialScoreSection procedure = result.GetSection(
                OfficialScoreDimension.Procedure);
            OfficialScoreSection coordination = result.GetSection(
                OfficialScoreDimension.Coordination);

            Assert.That(procedure.Score, Is.EqualTo(100f));
            Assert.That(procedure.MeasuredCount, Is.EqualTo(2));
            Assert.That(coordination.IsScored, Is.False);
            Assert.That(coordination.Criteria[2].State,
                Is.EqualTo(OfficialCriterionState.NotApplicable));
            Assert.That(result.Overall, Is.EqualTo(100f));
        }

        [Test]
        public void OfficialTraining_BroadcastOrReceiverConfirmsFireLocation()
        {
            var observation = new OfficialTrainingObservation
            {
                Role = OfficialTrainingRole.Reporter,
                ElapsedSeconds = 120f,
                AlarmLocationChecked = true
            };

            OfficialScoreSection coordination = OfficialTrainingEvaluator
                .Evaluate(observation)
                .GetSection(OfficialScoreDimension.Coordination);

            Assert.That(coordination.Criteria[0].Label,
                Is.EqualTo("放送・受信機から火災場所を確認する"));
            Assert.That(coordination.Criteria[0].State,
                Is.EqualTo(OfficialCriterionState.Achieved));
        }

        [Test]
        public void OfficialTraining_FireDiscoveryIsScoredSeparatelyFromLocation()
        {
            var observation = new OfficialTrainingObservation
            {
                Role = OfficialTrainingRole.Reporter,
                ElapsedSeconds = 120f,
                Call119Completed = true,
                AlarmLocationChecked = false
            };

            OfficialTrainingResult result = OfficialTrainingEvaluator.Evaluate(observation);
            OfficialScoreSection procedure = result.GetSection(
                OfficialScoreDimension.Procedure);
            OfficialScoreSection coordination = result.GetSection(
                OfficialScoreDimension.Coordination);

            Assert.That(procedure.Criteria[0].Label,
                Is.EqualTo("火災警報を確認し、火災場所を確認する"));
            Assert.That(procedure.Criteria[0].State,
                Is.EqualTo(OfficialCriterionState.Missed));
            Assert.That(coordination.Criteria[0].State,
                Is.EqualTo(OfficialCriterionState.Missed));
        }

        [Test]
        public void OfficialTraining_ExplicitFireDiscoveryIsScoredWithoutLaterActions()
        {
            var observation = new OfficialTrainingObservation
            {
                Role = OfficialTrainingRole.Reporter,
                ElapsedSeconds = 30f,
                FireDiscovered = true,
                FireWarningGiven = false,
                Call119Completed = false,
                AlarmLocationChecked = false
            };

            OfficialScoreSection procedure = OfficialTrainingEvaluator
                .Evaluate(observation)
                .GetSection(OfficialScoreDimension.Procedure);

            Assert.That(procedure.Criteria[0].Label,
                Is.EqualTo("火災警報を確認し、火災場所を確認する"));
            Assert.That(procedure.Criteria[0].State,
                Is.EqualTo(OfficialCriterionState.Achieved));
        }

        [Test]
        public void OfficialTraining_ReporterScoresEmployeeAndCustomerWarningsSeparately()
        {
            var observation = new OfficialTrainingObservation
            {
                Role = OfficialTrainingRole.Reporter,
                ElapsedSeconds = 90f,
                FireDiscovered = true,
                FireWarningGiven = false,
                Call119Completed = true,
                FireLocationShared = true
            };

            OfficialTrainingResult result = OfficialTrainingEvaluator.Evaluate(observation);
            OfficialScoreSection procedure = result.GetSection(
                OfficialScoreDimension.Procedure);
            OfficialScoreSection coordination = result.GetSection(
                OfficialScoreDimension.Coordination);

            Assert.That(procedure.Criteria.Find(item => item.Code == "R-02").State,
                Is.EqualTo(OfficialCriterionState.Missed));
            Assert.That(coordination.Criteria.Find(item => item.Code == "RC-02").State,
                Is.EqualTo(OfficialCriterionState.Achieved));
        }

        [TestCase(false, "F-07S", "F-07F")]
        [TestCase(true, "F-07F", "F-07S")]
        public void OfficialTraining_FirefighterScoresTheReportedOutcome(
            bool fireFailure,
            string achievedCode,
            string notApplicableCode)
        {
            var observation = new OfficialTrainingObservation
            {
                Role = OfficialTrainingRole.Firefighter,
                ElapsedSeconds = 120f,
                FireFailure = fireFailure,
                FireKnownBeforeExtinguisherPickup = true,
                SafeExtinguishingPosition = true,
                ExtinguishingResultReported = true
            };

            OfficialScoreSection procedure = OfficialTrainingEvaluator
                .Evaluate(observation)
                .GetSection(OfficialScoreDimension.Procedure);

            Assert.That(procedure.Criteria.Find(item => item.Code == "F-01").State,
                Is.EqualTo(OfficialCriterionState.Achieved));
            Assert.That(procedure.Criteria.Find(item => item.Code == "F-02").Detail,
                Does.Contain("5m"));
            Assert.That(procedure.Criteria.Find(item => item.Code == achievedCode).State,
                Is.EqualTo(OfficialCriterionState.Achieved));
            Assert.That(procedure.Criteria.Find(item => item.Code == notApplicableCode).State,
                Is.EqualTo(OfficialCriterionState.NotApplicable));
        }

        [Test]
        public void OfficialTraining_EvacuationScoresInformationSafetyAndCompletion()
        {
            var observation = new OfficialTrainingObservation
            {
                Role = OfficialTrainingRole.EvacuationGuide,
                ElapsedSeconds = 180f,
                FireInformationUsedForSafeGuidance = true,
                CustomersSafelyEvacuatedAfterDirection = true,
                StragglersAndInjuriesChecked = true
            };

            OfficialScoreSection procedure = OfficialTrainingEvaluator
                .Evaluate(observation)
                .GetSection(OfficialScoreDimension.Procedure);

            Assert.That(procedure.Criteria.Find(item => item.Code == "E-00").State,
                Is.EqualTo(OfficialCriterionState.Achieved));
            Assert.That(procedure.Criteria.Find(item => item.Code == "E-05").State,
                Is.EqualTo(OfficialCriterionState.Achieved));
            Assert.That(procedure.Criteria.Find(item => item.Code == "E-06").State,
                Is.EqualTo(OfficialCriterionState.Achieved));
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
        public void OfficialTraining_UnsafeExtinguishingCapsOverallAt59()
        {
            var observation = new OfficialTrainingObservation
            {
                Role = OfficialTrainingRole.Firefighter,
                ElapsedSeconds = 100f,
                FireFailure = true,
                ExtinguisherPickedUp = true,
                SafeExtinguishingPosition = false,
                FireSpreadAssessed = false,
                EscapeRouteSecured = false,
                ExtinguisherDischarged = true,
                ExtinguishingOutcomeConfirmed = false,
                FirefighterInstructionReceived = true,
                InitialExtinguishingPerformed = true,
                NoUnsafeExtinguishing = false,
                PlayerEvacuated = true
            };

            OfficialTrainingResult result = OfficialTrainingEvaluator.Evaluate(observation);

            Assert.That(result.SafetyGateApplied, Is.True);
            Assert.That(result.GetSection(OfficialScoreDimension.Safety).Score,
                Is.LessThan(60f));
            Assert.That(result.Overall,
                Is.LessThanOrEqualTo(OfficialTrainingEvaluator.SafetyGateOverallCap));
        }

        [TestCase(180f, 100f)]
        [TestCase(240f, 88f)]
        [TestCase(300f, 75f)]
        [TestCase(420f, 60f)]
        [TestCase(421f, 40f)]
        public void OfficialTraining_ResponseTimeUsesSimulationThresholds(
            float elapsedSeconds,
            float expected)
        {
            Assert.That(
                OfficialTrainingEvaluator.CalculateResponseTimeScore(elapsedSeconds),
                Is.EqualTo(expected));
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
