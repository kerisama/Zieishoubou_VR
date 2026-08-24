using System.Collections.Generic;
using UnityEngine;

namespace VRTraining.MVP
{
    public sealed class EmployeeNpcManager : MonoBehaviour
    {
        sealed class PendingAction
        {
            public RoleActionId Id;
            public float ExecuteAt;
        }

        readonly Dictionary<TrainingRole, Transform> avatars = new Dictionary<TrainingRole, Transform>();
        readonly Dictionary<TrainingRole, float> cumulativeDistances = new Dictionary<TrainingRole, float>();
        readonly Dictionary<TrainingRole, PendingAction> pending = new Dictionary<TrainingRole, PendingAction>();
        readonly HashSet<TrainingRole> preparedExtinguishers = new HashSet<TrainingRole>();
        TrainingPrototypeController session;
        TrainingWorld world;
        System.Random random;

        public IReadOnlyDictionary<TrainingRole, Transform> Avatars => avatars;

        public float GetCumulativeDistance(TrainingRole role)
        {
            return cumulativeDistances.TryGetValue(role, out float distance) ? distance : 0f;
        }

        public void Initialize(
            TrainingPrototypeController owner,
            TrainingWorld trainingWorld,
            TrainingRole playerRole,
            int seed)
        {
            session = owner;
            world = trainingWorld;
            random = new System.Random(seed + 91);
            CreateNpcIfNeeded(TrainingRole.Reporter, playerRole, new Vector3(-9f, 4.1f, 7f), new Color(0.2f, 0.62f, 0.95f));
            CreateNpcIfNeeded(TrainingRole.Firefighter, playerRole, new Vector3(4f, 4.1f, 7f), new Color(0.95f, 0.28f, 0.16f));
            CreateNpcIfNeeded(TrainingRole.EvacuationGuide, playerRole, new Vector3(2f, 4.1f, 1f), new Color(0.18f, 0.82f, 0.42f));
            InvokeRepeating(nameof(Tick), 0.5f, 0.5f);
        }

        void Tick()
        {
            if (session == null || !session.IsSessionRunning || session.State == null) return;

            AdvanceRole(TrainingRole.Reporter);
            AdvanceRole(TrainingRole.Firefighter);
            AdvanceRole(TrainingRole.EvacuationGuide);
        }

        void AdvanceRole(TrainingRole role)
        {
            if (!avatars.TryGetValue(role, out Transform avatar)) return;
            RoleActionDefinition next = FindNext(role);
            if (next == null)
            {
                pending.Remove(role);
                return;
            }

            if (!session.State.CanExecute(next.Id))
            {
                pending.Remove(role);
                return;
            }

            bool collectingExtinguisher =
                next.Id == RoleActionId.UseExtinguisher && !preparedExtinguishers.Contains(role);
            string targetKey = collectingExtinguisher ? "Extinguisher" : GetTargetKey(next.Id);
            TrainingStation station = world.GetStation(targetKey);
            if (station != null)
            {
                Vector3 destination = GetDestination(avatar, station);
                Vector3 direction = destination - avatar.position;
                if (direction.sqrMagnitude > 0.04f)
                {
                    Vector3 before = avatar.position;
                    avatar.position = Vector3.MoveTowards(avatar.position, destination, 1.8f * 0.5f);
                    cumulativeDistances[role] = GetCumulativeDistance(role) +
                                                Vector3.Distance(before, avatar.position);
                    avatar.rotation = Quaternion.LookRotation(direction.normalized, Vector3.up);
                    pending.Remove(role);
                    return;
                }

                if (collectingExtinguisher)
                {
                    preparedExtinguishers.Add(role);
                    session.PrepareNpcExtinguisher(role, avatar.position);
                    pending.Remove(role);
                    return;
                }
            }

            if (!pending.TryGetValue(role, out PendingAction scheduled) || scheduled.Id != next.Id)
            {
                float baseDelay = next.Id == RoleActionId.UseExtinguisher ? 3.5f : 1.7f;
                float variation = 0.8f + (float)random.NextDouble() * 0.4f;
                pending[role] = new PendingAction
                {
                    Id = next.Id,
                    ExecuteAt = session.State.ElapsedTime + baseDelay * variation
                };
                return;
            }

            if (session.State.ElapsedTime < scheduled.ExecuteAt) return;
            pending.Remove(role);
            session.ExecuteNpcAction(role, next.Id, avatar.position);
        }

        Vector3 GetDestination(Transform avatar, TrainingStation station)
        {
            if (station.Key != "FireDepartment")
            {
                Vector3 sameFloor = station.InteractionPoint;
                sameFloor.y = avatar.position.y;
                return sameFloor;
            }

            if (avatar.position.y > 3.8f)
            {
                Vector3 toStairTop = world.WestStairTop - avatar.position;
                toStairTop.y = 0f;
                if (toStairTop.sqrMagnitude > 0.16f) return world.WestStairTop;
                return world.WestStairBottom;
            }

            if (avatar.position.y > 0.35f) return world.WestStairBottom;

            return station.InteractionPoint;
        }

        RoleActionDefinition FindNext(TrainingRole role)
        {
            List<RoleActionDefinition> actions = ActionCatalog.ForRole(role);
            for (int i = 0; i < actions.Count; i++)
            {
                if (!session.State.IsCompleted(actions[i].Id)) return actions[i];
            }

            return null;
        }

        static string GetTargetKey(RoleActionId id)
        {
            if (id == RoleActionId.UseExtinguisher) return "Fire";
            return ActionCatalog.Get(id).TargetKey;
        }

        void CreateNpcIfNeeded(
            TrainingRole role,
            TrainingRole playerRole,
            Vector3 position,
            Color color)
        {
            if (role == playerRole) return;
            GameObject npc = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            npc.name = "EmployeeNPC_" + role;
            npc.transform.SetParent(world.EmployeeRoot, false);
            npc.transform.position = position;
            npc.transform.localScale = new Vector3(0.7f, 0.95f, 0.7f);
            Renderer renderer = npc.GetComponent<Renderer>();
            if (renderer != null && renderer.material != null) renderer.material.color = color;
            avatars[role] = npc.transform;
            cumulativeDistances[role] = 0f;
        }
    }
}
