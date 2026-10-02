using System.Collections;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace VRTraining.MVP.Tests
{
    public sealed class TrainingPrototypeSmokeTests
    {
        static readonly RoleActionId[] StandardActionSequence =
        {
            RoleActionId.CheckPanel,
            RoleActionId.CheckZoneMap,
            RoleActionId.RequestInspection,
            RoleActionId.InspectFire,
            RoleActionId.ShoutFire,
            RoleActionId.ReportFire,
            RoleActionId.Call119,
            RoleActionId.Broadcast,
            RoleActionId.SecureEscapeRoute,
            RoleActionId.UseExtinguisher,
            RoleActionId.AbortAndReport,
            RoleActionId.SelectRoute,
            RoleActionId.BlockElevator,
            RoleActionId.GuideCustomers,
            RoleActionId.SearchRemaining,
            RoleActionId.GuideStraggler,
            RoleActionId.ReportEvacComplete,
            RoleActionId.HandoverToFireDept
        };

        [UnityTest]
        public IEnumerator PrototypeScene_BootstrapsAndStartsSinglePlayerSession()
        {
            SceneManager.LoadScene("VRTrainingMVP");
            yield return null;

            TrainingPrototypeController controller =
                Object.FindFirstObjectByType<TrainingPrototypeController>();
            Assert.That(controller, Is.Not.Null);
            Assert.That(GameObject.Find("S01_Supermarket"), Is.Not.Null);
            Assert.That(GameObject.Find("MVP_Player"), Is.Not.Null);
            Assert.That(Camera.main, Is.Not.Null);
            Assert.That(Object.FindObjectsByType<TrainingStation>(FindObjectsSortMode.None).Length,
                Is.GreaterThanOrEqualTo(12));

            MethodInfo startSession = typeof(TrainingPrototypeController).GetMethod(
                "StartSession",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(startSession, Is.Not.Null);
            startSession.Invoke(controller, new object[] { TrainingRole.Reporter });
            yield return new WaitForSeconds(1.1f);

            Assert.That(controller.State, Is.Not.Null);
            Assert.That(controller.State.AlarmActive, Is.True);
            Assert.That(controller.State.PlayerRole, Is.EqualTo(TrainingRole.Reporter));
            Assert.That(controller.State.RandomSeed, Is.EqualTo(20260816));
            Assert.That(controller.State.TimeLimitSeconds, Is.EqualTo(600f));
            Assert.That(controller.State.VignetteStrength, Is.EqualTo(VignetteStrength.Weak));
            Assert.That(controller.Scenario.customers.total, Is.EqualTo(12));
            Assert.That(Object.FindObjectsByType<PrototypeCustomerAgent>(FindObjectsSortMode.None).Length,
                Is.EqualTo(12));

            EmployeeNpcManager employees = Object.FindFirstObjectByType<EmployeeNpcManager>();
            Assert.That(employees, Is.Not.Null);
            Assert.That(employees.Avatars.Count, Is.EqualTo(2));
            Assert.That(ActionLogger.I, Is.Not.Null);
        }

        [UnityTest]
        public IEnumerator AllThreePlayerRoles_ReachHandoverAndWriteRequiredLogs()
        {
            TrainingRole[] roles =
            {
                TrainingRole.Reporter,
                TrainingRole.Firefighter,
                TrainingRole.EvacuationGuide
            };

            for (int roleIndex = 0; roleIndex < roles.Length; roleIndex++)
            {
                SceneManager.LoadScene("VRTrainingMVP");
                yield return null;

                TrainingRole playerRole = roles[roleIndex];
                TrainingPrototypeController controller =
                    Object.FindFirstObjectByType<TrainingPrototypeController>();
                Assert.That(controller, Is.Not.Null);

                InvokeStartSession(controller, playerRole);
                string sessionId = controller.State.SessionId;
                MethodInfo executePlayerAction = typeof(TrainingPrototypeController).GetMethod(
                    "ExecuteAction",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(executePlayerAction, Is.Not.Null);

                for (int actionIndex = 0; actionIndex < StandardActionSequence.Length; actionIndex++)
                {
                    RoleActionId actionId = StandardActionSequence[actionIndex];
                    if (actionId == RoleActionId.ReportEvacComplete)
                    {
                        controller.State.UpdateCustomerCounts(
                            controller.State.CustomerTotal,
                            0,
                            0);
                    }
                    RoleActionDefinition definition = ActionCatalog.Get(actionId);
                    if (definition.Role == playerRole)
                    {
                        object completed = executePlayerAction.Invoke(controller, new object[]
                        {
                            playerRole,
                            actionId,
                            "Player",
                            "P1",
                            controller.transform.position,
                            actionId == RoleActionId.SelectRoute ? "West" : null,
                            true,
                            3
                        });
                        Assert.That(completed, Is.EqualTo(true), actionId + " did not execute for " + playerRole);
                    }
                    else
                    {
                        controller.ExecuteNpcAction(
                            definition.Role,
                            actionId,
                            controller.transform.position);
                    }
                }

                Assert.That(controller.State.HandedOver, Is.True, playerRole.ToString());
                Assert.That(controller.State.EndReason, Is.EqualTo(SessionEndReason.Completed), playerRole.ToString());
                OfficialTrainingResult score = OfficialTrainingEvaluator.Evaluate(
                    PrototypeObservationBuilder.Build(controller.State));
                Assert.That(score.SafetyRetrainingItems.Count, Is.EqualTo(0),
                    playerRole.ToString());
                OfficialScoreSection procedure = score.GetSection(
                    OfficialScoreDimension.Procedure);
                Assert.That(procedure.MeasuredCount, Is.GreaterThan(0),
                    playerRole.ToString());
                Assert.That(procedure.AchievedCount, Is.EqualTo(procedure.MeasuredCount),
                    playerRole.ToString());

                string logDirectory = Path.GetFullPath(Path.Combine(
                    Application.dataPath, "..", "Data", "Logs", sessionId));
                Assert.That(File.Exists(Path.Combine(logDirectory, "events.jsonl")), Is.True);
                Assert.That(File.Exists(Path.Combine(logDirectory, "snapshots.csv")), Is.True);
                Assert.That(File.Exists(Path.Combine(logDirectory, "session_summary.csv")), Is.True);
                Assert.That(File.Exists(Path.Combine(logDirectory, "score_detail.csv")), Is.True);
                Assert.That(File.Exists(Path.Combine(logDirectory, "outcome.csv")), Is.True);
                string events = File.ReadAllText(Path.Combine(logDirectory, "events.jsonl"));
                StringAssert.Contains("\"eventType\":\"CommMessageSent\"", events);
                StringAssert.Contains("\"eventType\":\"CommMessageReceived\"", events);
                string summary = File.ReadAllText(Path.Combine(logDirectory, "session_summary.csv"));
                StringAssert.Contains("movementSpeed,vignetteStrength,turnMode,randomSeed", summary);
                StringAssert.Contains(",Weak,Snap45,20260816", summary);
                string outcome = File.ReadAllText(Path.Combine(logDirectory, "outcome.csv"));
                StringAssert.Contains("guided,evacuated,remaining,unknown,injured,dead", outcome);
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator EmployeeGuidance_MovesAllCustomersToEvacuationCompletion()
        {
            SceneManager.LoadScene("VRTrainingMVP");
            yield return null;

            TrainingPrototypeController controller =
                Object.FindFirstObjectByType<TrainingPrototypeController>();
            Assert.That(controller, Is.Not.Null);
            InvokeStartSession(controller, TrainingRole.Reporter);

            FireScenarioController fire = Object.FindFirstObjectByType<FireScenarioController>();
            Assert.That(fire, Is.Not.Null);
            fire.CancelInvoke();
            controller.State.Fire.SmokeLevel = SmokeLevel.None;

            MethodInfo executePlayerAction = typeof(TrainingPrototypeController).GetMethod(
                "ExecuteAction",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(executePlayerAction, Is.Not.Null);

            for (int actionIndex = 0; actionIndex < StandardActionSequence.Length; actionIndex++)
            {
                RoleActionId actionId = StandardActionSequence[actionIndex];
                if (actionId == RoleActionId.ReportEvacComplete ||
                    actionId == RoleActionId.HandoverToFireDept)
                {
                    continue;
                }

                RoleActionDefinition definition = ActionCatalog.Get(actionId);
                if (definition.Role == TrainingRole.Reporter)
                {
                    executePlayerAction.Invoke(controller, new object[]
                    {
                        TrainingRole.Reporter,
                        actionId,
                        "Player",
                        "P1",
                        controller.transform.position,
                        actionId == RoleActionId.SelectRoute ? "West" : null,
                        true,
                        3
                    });
                }
                else
                {
                    controller.ExecuteNpcAction(
                        definition.Role,
                        actionId,
                        controller.transform.position);
                }
            }

            float previousTimeScale = Time.timeScale;
            Time.timeScale = 10f;
            float deadline = Time.realtimeSinceStartup + 12f;
            while (controller.State.Remaining > 0 && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }
            Time.timeScale = previousTimeScale;

            Assert.That(controller.State.Incapacitated, Is.EqualTo(0));
            Assert.That(controller.State.Evacuated, Is.EqualTo(controller.State.CustomerTotal));
            Assert.That(controller.State.Remaining, Is.EqualTo(0));
        }

        static void InvokeStartSession(
            TrainingPrototypeController controller,
            TrainingRole role)
        {
            MethodInfo startSession = typeof(TrainingPrototypeController).GetMethod(
                "StartSession",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(startSession, Is.Not.Null);
            startSession.Invoke(controller, new object[] { role });
        }
    }
}
