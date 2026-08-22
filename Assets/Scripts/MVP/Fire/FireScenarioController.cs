using System.Collections.Generic;
using UnityEngine;

namespace VRTraining.MVP
{
    public sealed class FireScenarioController : MonoBehaviour
    {
        TrainingPrototypeController session;
        Transform flameVisual;
        Transform smokeVisual;
        ScenarioData scenario;
        SmokeLevel lastSmokeLevel;
        bool eastRouteBlockLogged;
        float nextSpreadAt;

        public void Initialize(
            TrainingPrototypeController owner,
            Transform flame,
            Transform smoke,
            ScenarioData scenarioData)
        {
            session = owner;
            flameVisual = flame;
            smokeVisual = smoke;
            scenario = scenarioData ?? ScenarioData.CreateDefault();
            lastSmokeLevel = SmokeLevel.None;
            nextSpreadAt = (session.State != null ? session.State.ElapsedTime : 0f) + 2f;
            if (session.State != null)
            {
                UpdateVisuals(session.State.Fire);
            }
            InvokeRepeating(nameof(Tick), 0.5f, 0.5f);
        }

        void Tick()
        {
            if (session == null || !session.IsSessionRunning || session.State == null) return;

            FireState fire = session.State.Fire;
            float elapsed = session.State.ElapsedTime;
            if (elapsed >= nextSpreadAt)
            {
                nextSpreadAt += 2f;
                float modifier = scenario.fire != null
                    ? Mathf.Max(0f, scenario.fire.spreadModifier)
                    : 1f;
                fire.Radius += (fire.Height >= 3f ? 0.6f : 0.3f) * modifier;
                fire.Height = Mathf.Min(3f, fire.Height + 1f * modifier);
                fire.Area = Mathf.PI * fire.Radius * fire.Radius;
                fire.IsExtinguishable = scenario.fire == null ||
                                         !scenario.fire.forceExtinguishFailure &&
                                         fire.Height < 3f &&
                                         fire.Area < 1f;
                UpdateVisuals(fire);
                session.Logger?.LogEvent(
                    elapsed,
                    "System",
                    "Fire_" + scenario.scenarioId,
                    TrainingRole.None,
                    "FireSpread",
                    "Fire_Backyard_2F",
                    transform.position,
                    new Dictionary<string, object>
                    {
                        { "radius", fire.Radius },
                        { "height", fire.Height },
                        { "area", fire.Area },
                        { "isExtinguishable", fire.IsExtinguishable }
                    },
                    true);
            }

            SmokeLevel current = CalculateSmokeLevel(elapsed);
            if (current != fire.SmokeLevel)
            {
                fire.SmokeLevel = current;
                fire.EastRouteBlocked = current >= SmokeLevel.Upper;
                UpdateVisuals(fire);

                if (fire.EastRouteBlocked && !eastRouteBlockLogged)
                {
                    eastRouteBlockLogged = true;
                    session.Logger?.LogEvent(
                        elapsed,
                        "System",
                        "Fire_" + scenario.scenarioId,
                        TrainingRole.None,
                        "ExitBlocked",
                        "stair_east",
                        transform.position,
                        new Dictionary<string, object>
                        {
                            { "reason", "smoke" },
                            { "smokeLevel", current.ToString() }
                        },
                        true);
                }
            }

            if (current != lastSmokeLevel)
            {
                lastSmokeLevel = current;
                session.Logger?.LogEvent(
                    elapsed,
                    "System",
                    "Smoke_" + scenario.scenarioId,
                    TrainingRole.None,
                    "SmokeLevelChanged",
                    "Backyard_2F",
                    transform.position,
                    new Dictionary<string, object>
                    {
                        { "smokeLevel", current.ToString() },
                        { "eastRouteBlocked", fire.EastRouteBlocked }
                    },
                    true);
                session.Notify("煙レベルが " + current + " に変化しました。", 3.5f);
            }
        }

        static SmokeLevel CalculateSmokeLevel(float elapsed)
        {
            if (elapsed >= 50f) return SmokeLevel.Full;
            if (elapsed >= 35f) return SmokeLevel.Lower;
            if (elapsed >= 20f) return SmokeLevel.Upper;
            if (elapsed >= 5f) return SmokeLevel.Ceiling;
            return SmokeLevel.None;
        }

        void UpdateVisuals(FireState fire)
        {
            if (flameVisual != null)
            {
                flameVisual.localScale = new Vector3(
                    Mathf.Max(0.7f, fire.Radius * 1.2f),
                    Mathf.Max(1.2f, fire.Height),
                    Mathf.Max(0.7f, fire.Radius * 1.2f));
            }

            if (smokeVisual != null)
            {
                float levelScale = 1f + (int)fire.SmokeLevel * 0.65f;
                smokeVisual.localScale = new Vector3(
                    Mathf.Max(1.2f, fire.Radius * levelScale),
                    1.4f + (int)fire.SmokeLevel * 0.7f,
                    Mathf.Max(1.2f, fire.Radius * levelScale));
                smokeVisual.localPosition = new Vector3(0f, 1.8f + fire.Height * 0.45f, 0f);
            }
        }
    }
}
