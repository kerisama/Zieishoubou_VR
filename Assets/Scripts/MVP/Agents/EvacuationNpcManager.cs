using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRTraining.MVP
{
    public enum AttributeLevel
    {
        Low,
        Medium,
        High
    }

    public enum ExitKnowledge
    {
        None,
        Partial,
        All
    }

    public enum RoutePreference
    {
        MainEntrance,
        CameWay,
        NearestExit,
        BrightArea
    }

    public sealed class PrototypeCustomerAgent : MonoBehaviour
    {
        TrainingPrototypeController session;
        EvacuationNpcManager manager;
        TrainingWorld world;
        Renderer bodyRenderer;
        Vector3[] waypoints = Array.Empty<Vector3>();
        int waypointIndex;
        bool alarmApplied;
        bool smokeApplied;
        bool broadcastApplied;
        bool guidanceApplied;
        bool crowdCueApplied;
        string selectedRoute = "West";
        float urgency;
        float speed;
        float panicDuration;
        float panicUntil;
        Vector3 lastPosition;

        public string AgentId { get; private set; }
        public bool IsSecondFloor { get; private set; }
        public bool IsStraggler { get; private set; }
        public ExitKnowledge Knowledge { get; private set; }
        public AttributeLevel NormalcyBias { get; private set; }
        public AttributeLevel InstructionResponse { get; private set; }
        public AttributeLevel Conformity { get; private set; }
        public AttributeLevel SmokeFamiliarity { get; private set; }
        public RoutePreference RoutePreference { get; private set; }
        public CustomerState State { get; private set; } = CustomerState.Normal;
        public CustomerSubState SubState { get; private set; } = CustomerSubState.None;
        public float CumulativeDistance { get; private set; }
        public bool UsedMainExit { get; private set; }

        public void Initialize(
            TrainingPrototypeController owner,
            EvacuationNpcManager npcManager,
            TrainingWorld trainingWorld,
            int index,
            bool secondFloor,
            bool straggler,
            ExitKnowledge knowledge,
            AttributeLevel normalcyBias,
            AttributeLevel response,
            AttributeLevel conformity,
            AttributeLevel smokeFamiliarity,
            RoutePreference routePreference,
            float movementSpeed,
            float deterministicPanicDuration)
        {
            session = owner;
            manager = npcManager;
            world = trainingWorld;
            AgentId = "C" + (index + 1).ToString("00");
            IsSecondFloor = secondFloor;
            IsStraggler = straggler;
            Knowledge = knowledge;
            NormalcyBias = normalcyBias;
            InstructionResponse = response;
            Conformity = conformity;
            SmokeFamiliarity = smokeFamiliarity;
            RoutePreference = routePreference;
            speed = movementSpeed;
            panicDuration = deterministicPanicDuration;
            bodyRenderer = GetComponentInChildren<Renderer>();
            lastPosition = transform.position;
            SetColor(new Color(0.95f, 0.76f, 0.2f));
            session.Logger?.LogEvent(
                session.State != null ? session.State.ElapsedTime : 0f,
                "NPC",
                AgentId,
                TrainingRole.None,
                "CustomerSpawned",
                AgentId,
                transform.position,
                new Dictionary<string, object>
                {
                    { "secondFloor", IsSecondFloor },
                    { "straggler", IsStraggler },
                    { "exitKnowledge", Knowledge.ToString() },
                    { "normalcyBias", NormalcyBias.ToString() },
                    { "instructionResponse", InstructionResponse.ToString() },
                    { "conformity", Conformity.ToString() },
                    { "routePreference", RoutePreference.ToString() },
                    { "movementSpeed", speed },
                    { "smokeFamiliarity", SmokeFamiliarity.ToString() }
                },
                true);
            InvokeRepeating(nameof(Tick), 0.05f + index * 0.035f, 0.5f);
        }

        public void ApplyBroadcast(int elementCount)
        {
            if (broadcastApplied || HasStartedEvacuating()) return;
            broadcastApplied = true;
            urgency += 15f + Mathf.Clamp(elementCount, 0, 3) * (10f / 3f);
            EvaluateEvacuationThreshold();
        }

        public void ApplyGuidance(string route, bool ledDirectly)
        {
            if (IsStraggler && !session.State.StragglerFound) return;
            if (!guidanceApplied)
            {
                guidanceApplied = true;
                urgency += InstructionResponse == AttributeLevel.High
                    ? 40f
                    : InstructionResponse == AttributeLevel.Medium ? 30f : 20f;
            }

            selectedRoute = string.IsNullOrEmpty(route) ? "West" : route;
            if (ledDirectly || urgency >= 35f)
            {
                BeginEvacuation(selectedRoute, ledDirectly ? CustomerSubState.Following : CustomerSubState.Wandering);
            }
        }

        public void RevealStraggler()
        {
            if (!IsStraggler) return;
            SetColor(new Color(1f, 0.38f, 0.18f));
        }

        void Tick()
        {
            if (session == null || !session.IsSessionRunning || session.State == null) return;

            if (!alarmApplied && session.State.AlarmActive)
            {
                alarmApplied = true;
                urgency += 10f - BiasPenalty();
                if (State == CustomerState.Normal)
                {
                    ChangeState(CustomerState.Alerted, CustomerSubState.None);
                }
            }

            if (!smokeApplied && session.State.Fire.SmokeLevel >= SmokeLevel.Ceiling &&
                Vector3.Distance(transform.position, world.FireRoot.position) <= 12f)
            {
                smokeApplied = true;
                urgency += 15f;
                EvaluateEvacuationThreshold();
            }

            if (State == CustomerState.Alerted && !IsStraggler)
            {
                ChangeState(NormalcyBias == AttributeLevel.High
                    ? CustomerState.Watching
                    : CustomerState.Seeking, CustomerSubState.None);
            }

            if (State == CustomerState.Watching || State == CustomerState.Seeking)
            {
                ApplyNearbyEvacuationCue();
                EvaluateEvacuationThreshold();
            }

            if (State == CustomerState.Evacuating)
            {
                MoveAlongRoute();
            }

            if (State != CustomerState.Evacuated &&
                State != CustomerState.Incapacitated &&
                session.State.Fire.SmokeLevel == SmokeLevel.Full &&
                Vector3.Distance(transform.position, world.FireRoot.position) < session.State.Fire.Radius + 1.5f)
            {
                BecomeIncapacitated("Fire_Backyard_2F", "fullSmokeNearFire");
            }
        }

        void EvaluateEvacuationThreshold()
        {
            if (HasStartedEvacuating() || IsStraggler && !session.State.StragglerFound) return;
            if (urgency >= 35f)
            {
                string route = !guidanceApplied && PrefersMainEntrance()
                    ? "Front"
                    : selectedRoute;
                BeginEvacuation(route, CustomerSubState.Wandering);
            }
        }

        void BeginEvacuation(string route, CustomerSubState subState)
        {
            if (HasStartedEvacuating()) return;
            selectedRoute = route;
            SubState = subState;
            if (urgency >= 70f && panicUntil <= 0f)
            {
                panicUntil = session.State.ElapsedTime + panicDuration;
            }

            if (!IsSecondFloor)
            {
                UsedMainExit = true;
                waypoints = new[] { world.FrontExit };
            }
            else if (route == "East")
            {
                UsedMainExit = false;
                waypoints = new[]
                {
                    world.EastStairTop,
                    new Vector3(14f, 0.1f, -12f),
                    new Vector3(16f, 0.1f, -15f)
                };
            }
            else if (route == "Front")
            {
                UsedMainExit = true;
                waypoints = new[] { world.WestStairTop, world.WestStairBottom, world.FrontExit };
            }
            else
            {
                UsedMainExit = false;
                waypoints = new[] { world.WestStairTop, world.WestStairBottom, world.WestAssembly };
            }

            waypointIndex = 0;
            ChangeState(CustomerState.Evacuating, subState);
            SetColor(new Color(0.22f, 0.72f, 0.92f));
        }

        void MoveAlongRoute()
        {
            if (IsSecondFloor && selectedRoute == "East" && session.State.Fire.EastRouteBlocked)
            {
                BecomeIncapacitated("stair_east", "routeBlockedBySmoke");
                return;
            }

            if (session.State.ElapsedTime < panicUntil)
            {
                ChangeState(CustomerState.Evacuating, CustomerSubState.Congested);
                return;
            }

            if (SubState == CustomerSubState.Congested)
            {
                ChangeState(
                    CustomerState.Evacuating,
                    guidanceApplied ? CustomerSubState.Following : CustomerSubState.Wandering);
            }

            if (waypoints == null || waypointIndex >= waypoints.Length)
            {
                CompleteEvacuation();
                return;
            }

            Vector3 target = waypoints[waypointIndex];
            Vector3 before = transform.position;
            float smokeMultiplier = SmokeMovementMultiplier(session.State.Fire.SmokeLevel);
            transform.position = Vector3.MoveTowards(before, target, speed * smokeMultiplier * 0.5f);
            Vector3 direction = target - transform.position;
            direction.y = 0f;
            if (direction.sqrMagnitude > 0.01f)
            {
                transform.rotation = Quaternion.LookRotation(direction.normalized, Vector3.up);
            }

            CumulativeDistance += Vector3.Distance(before, transform.position);
            lastPosition = transform.position;
            if (Vector3.Distance(transform.position, target) <= 0.15f)
            {
                waypointIndex++;
                if (waypointIndex >= waypoints.Length) CompleteEvacuation();
            }
        }

        void CompleteEvacuation()
        {
            ChangeState(CustomerState.Evacuated, CustomerSubState.None);
            SetColor(new Color(0.18f, 0.82f, 0.3f));
            session.Logger?.LogEvent(
                session.State.ElapsedTime,
                "NPC",
                AgentId,
                TrainingRole.None,
                "CustomerEvacuated",
                UsedMainExit ? "exit_front" : selectedRoute == "East" ? "stair_east" : "stair_west",
                transform.position,
                new Dictionary<string, object> { { "route", selectedRoute } },
                true);
            manager.RefreshCounts();
        }

        void BecomeIncapacitated(string targetId, string reason)
        {
            if (State == CustomerState.Incapacitated || State == CustomerState.Evacuated) return;
            ChangeState(CustomerState.Incapacitated, CustomerSubState.None);
            SetColor(new Color(0.3f, 0.3f, 0.3f));
            session.Logger?.LogEvent(
                session.State.ElapsedTime,
                "NPC",
                AgentId,
                TrainingRole.None,
                "CustomerIncapacitated",
                targetId,
                transform.position,
                new Dictionary<string, object> { { "reason", reason } },
                false);
            manager.RefreshCounts();
        }

        void ChangeState(CustomerState next, CustomerSubState subState)
        {
            if (State == next && SubState == subState) return;
            CustomerState previous = State;
            State = next;
            SubState = subState;
            session.Logger?.LogEvent(
                session.State != null ? session.State.ElapsedTime : 0f,
                "NPC",
                AgentId,
                TrainingRole.None,
                "CustomerStateChanged",
                AgentId,
                transform.position,
                new Dictionary<string, object>
                {
                    { "from", previous.ToString() },
                    { "to", next.ToString() },
                    { "subState", subState.ToString() },
                    { "urgency", urgency }
                },
                true);
        }

        float BiasPenalty()
        {
            return NormalcyBias == AttributeLevel.High ? 25f :
                NormalcyBias == AttributeLevel.Medium ? 10f : 0f;
        }

        void ApplyNearbyEvacuationCue()
        {
            if (crowdCueApplied || IsStraggler && !session.State.StragglerFound) return;
            int nearby = manager.CountEvacuatingNear(this, 5f);
            if (nearby <= 0) return;

            crowdCueApplied = true;
            float conformityMultiplier = Conformity == AttributeLevel.High ? 1f :
                Conformity == AttributeLevel.Medium ? 0.75f : 0.5f;
            urgency += Mathf.Min(3, nearby) * 10f * conformityMultiplier;
        }

        bool PrefersMainEntrance()
        {
            if (Knowledge == ExitKnowledge.None) return true;
            return RoutePreference == RoutePreference.MainEntrance ||
                   RoutePreference == RoutePreference.CameWay && Knowledge != ExitKnowledge.All;
        }

        float SmokeMovementMultiplier(SmokeLevel smokeLevel)
        {
            float baseline = smokeLevel >= SmokeLevel.Lower ? 0.4f :
                smokeLevel >= SmokeLevel.Upper ? 0.7f : 1f;
            if (baseline >= 1f) return baseline;
            if (SmokeFamiliarity == AttributeLevel.High) return Mathf.Lerp(baseline, 1f, 0.25f);
            if (SmokeFamiliarity == AttributeLevel.Low) return baseline * 0.85f;
            return baseline;
        }

        bool HasStartedEvacuating()
        {
            return State == CustomerState.Evacuating ||
                   State == CustomerState.Evacuated ||
                   State == CustomerState.Incapacitated;
        }

        void SetColor(Color color)
        {
            if (bodyRenderer != null && bodyRenderer.material != null)
            {
                bodyRenderer.material.color = color;
            }
        }
    }

    public sealed class EvacuationNpcManager : MonoBehaviour
    {
        readonly List<PrototypeCustomerAgent> customers = new List<PrototypeCustomerAgent>();
        TrainingPrototypeController session;
        TrainingWorld world;

        public IReadOnlyList<PrototypeCustomerAgent> Customers => customers;

        public void Initialize(
            TrainingPrototypeController owner,
            TrainingWorld trainingWorld,
            ScenarioData scenario)
        {
            session = owner;
            world = trainingWorld;
            ScenarioData activeScenario = scenario ?? ScenarioData.CreateDefault();
            SpawnCustomers(activeScenario);
            InvokeRepeating(nameof(RefreshCounts), 0.5f, 0.5f);
        }

        public void ApplyBroadcast(int elementCount)
        {
            for (int i = 0; i < customers.Count; i++) customers[i].ApplyBroadcast(elementCount);
        }

        public void GuideMain(string route)
        {
            int led = 0;
            for (int i = 0; i < customers.Count; i++)
            {
                PrototypeCustomerAgent customer = customers[i];
                if (customer.IsStraggler) continue;
                customer.ApplyGuidance(route, led < 6);
                led++;
            }
        }

        public void RevealStraggler()
        {
            for (int i = 0; i < customers.Count; i++)
            {
                if (customers[i].IsStraggler) customers[i].RevealStraggler();
            }
        }

        public void GuideStraggler(string route)
        {
            for (int i = 0; i < customers.Count; i++)
            {
                if (customers[i].IsStraggler) customers[i].ApplyGuidance(route, true);
            }
        }

        public void RefreshCounts()
        {
            if (session == null || session.State == null) return;
            int evacuated = 0;
            int incapacitated = 0;
            int mainExit = 0;
            for (int i = 0; i < customers.Count; i++)
            {
                if (customers[i].State == CustomerState.Evacuated)
                {
                    evacuated++;
                    if (customers[i].UsedMainExit) mainExit++;
                }
                else if (customers[i].State == CustomerState.Incapacitated)
                {
                    incapacitated++;
                }
            }

            session.State.UpdateCustomerCounts(evacuated, incapacitated, mainExit);
        }

        public int CountEvacuatingNear(PrototypeCustomerAgent source, float radius)
        {
            if (source == null) return 0;
            float radiusSquared = radius * radius;
            int count = 0;
            for (int i = 0; i < customers.Count; i++)
            {
                PrototypeCustomerAgent candidate = customers[i];
                if (candidate == null || candidate == source) continue;
                if (candidate.State != CustomerState.Evacuating &&
                    candidate.State != CustomerState.Evacuated) continue;
                if ((candidate.transform.position - source.transform.position).sqrMagnitude <= radiusSquared)
                {
                    count++;
                }
            }

            return count;
        }

        void SpawnCustomers(ScenarioData scenario)
        {
            var random = new System.Random(scenario.randomSeed);
            CustomerScenarioData customerData = scenario.customers ?? CustomerScenarioData.CreateDefault();
            var knowledge = new List<ExitKnowledge>(customerData.total);
            AddRepeated(knowledge, ExitKnowledge.All, customerData.knowledge.all);
            AddRepeated(knowledge, ExitKnowledge.Partial, customerData.knowledge.partial);
            AddRepeated(knowledge, ExitKnowledge.None, customerData.knowledge.none);

            var bias = new List<AttributeLevel>(customerData.total);
            AddRepeated(bias, AttributeLevel.Low, customerData.normalcyBias.low);
            AddRepeated(bias, AttributeLevel.Medium, customerData.normalcyBias.mid);
            AddRepeated(bias, AttributeLevel.High, customerData.normalcyBias.high);
            Shuffle(knowledge, random);
            Shuffle(bias, random);
            MoveValueToEnd(knowledge, ExitKnowledge.None);
            MoveValueToEnd(bias, AttributeLevel.High);

            List<Vector3> positions = BuildSpawnPositions(customerData.total);
            for (int i = 0; i < positions.Count; i++)
            {
                bool isSecondFloor = positions[i].y >= 2f;
                bool straggler = i == positions.Count - 1;
                GameObject customerObject = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                customerObject.name = "Customer_" + (i + 1).ToString("00") + (straggler ? "_Straggler" : string.Empty);
                customerObject.transform.SetParent(world.CustomerRoot, false);
                customerObject.transform.position = positions[i];
                customerObject.transform.localScale = new Vector3(0.55f, 0.85f, 0.55f);
                var agent = customerObject.AddComponent<PrototypeCustomerAgent>();
                AttributeLevel response = (AttributeLevel)random.Next(0, 3);
                AttributeLevel conformity = (AttributeLevel)random.Next(0, 3);
                AttributeLevel smokeFamiliarity = (AttributeLevel)random.Next(0, 3);
                RoutePreference routePreference = (RoutePreference)random.Next(0, 4);
                float movementSpeed = random.Next(0, 3) == 0 ? 0.9f : random.Next(0, 2) == 0 ? 1.25f : 1.05f;
                agent.Initialize(
                    session,
                    this,
                    world,
                    i,
                    isSecondFloor,
                    straggler,
                    knowledge[i],
                    bias[i],
                    response,
                    conformity,
                    smokeFamiliarity,
                    routePreference,
                    movementSpeed,
                    3f + (float)random.NextDouble() * 2f);
                customers.Add(agent);
            }
        }

        List<Vector3> BuildSpawnPositions(int total)
        {
            int regularCount = Mathf.Max(0, total - 1);
            var pool = new List<Vector3>(world.CustomerSpawns1F);
            int stragglerIndex = Mathf.Max(0, world.CustomerSpawns2F.Count - 1);
            for (int i = 0; i < world.CustomerSpawns2F.Count; i++)
            {
                if (i != stragglerIndex) pool.Add(world.CustomerSpawns2F[i]);
            }

            int generatedStart = pool.Count;
            for (int i = generatedStart; i < regularCount; i++)
            {
                int offset = i - generatedStart;
                pool.Add(new Vector3(-7f + offset * 2.4f, 4.1f, 6f - (offset % 2) * 3f));
            }

            if (pool.Count > regularCount)
            {
                pool.RemoveRange(regularCount, pool.Count - regularCount);
            }

            Vector3 stragglerPosition = world.CustomerSpawns2F.Count > 0
                ? world.CustomerSpawns2F[stragglerIndex]
                : new Vector3(-11f, 4.1f, -8f);
            pool.Add(stragglerPosition);
            return pool;
        }

        static void AddRepeated<T>(ICollection<T> values, T value, int count)
        {
            for (int i = 0; i < Mathf.Max(0, count); i++) values.Add(value);
        }

        static void Shuffle<T>(IList<T> values, System.Random random)
        {
            for (int i = values.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                T temp = values[i];
                values[i] = values[j];
                values[j] = temp;
            }
        }

        static void MoveValueToEnd<T>(IList<T> values, T value)
        {
            EqualityComparer<T> comparer = EqualityComparer<T>.Default;
            for (int i = 0; i < values.Count; i++)
            {
                if (!comparer.Equals(values[i], value)) continue;
                T temp = values[values.Count - 1];
                values[values.Count - 1] = values[i];
                values[i] = temp;
                return;
            }
        }
    }
}
