using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
using VRTraining.MVP;

/// <summary>
/// Gameシーンで発生したプレイヤー操作と訓練結果を収集し、
/// 公的資料に沿った採点用の観測値へ変換する。
/// </summary>
[DefaultExecutionOrder(-450)]
public sealed class OfficialTrainingSessionTracker : MonoBehaviour
{
    const float MinimumSafeExtinguishingDistance = 5f;
    const float GuidanceDirectionDangerDistance = 12f;
    const float GuidanceProbeDistance = 2f;

    static OfficialTrainingSessionTracker instance;

    readonly List<GameObject> initialCustomers = new List<GameObject>();
    readonly List<FireExtinguishable> initialFires = new List<FireExtinguishable>();
    readonly HashSet<int> evacuatedCustomerIds = new HashSet<int>();

    Scene trainingScene;
    Transform localPlayer;
    bool initialized;
    bool fireDiscovered;
    bool fireWarningGiven;
    bool emergencyCallCompleted;
    bool extinguisherPickedUp;
    bool fireKnownBeforeExtinguisherPickup;
    bool extinguisherDischarged;
    bool fireTargeted;
    bool safePositionForEveryTarget = true;
    bool escapeRouteForEveryTarget = true;
    bool unsafeFireTargeted;
    bool guidanceGiven;
    bool safeGuidanceEvaluated;
    bool safeGuidanceForEveryCommand = true;
    bool fireAlertReceived;
    bool reporterSituationShared;
    bool reporterSituationReceived;
    bool fireOutcomeReceived;
    bool extinguishingResultReported;

    public static OfficialTrainingSessionTracker Instance => instance;
    public bool IsFireDiscovered => fireDiscovered;
    public bool IsEmergencyCallCompleted => emergencyCallCompleted;
    public bool HasWarnedCustomers => fireWarningGiven;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        instance = null;
    }

    void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(this);
            return;
        }

        instance = this;
    }

    void OnDestroy()
    {
        if (instance == this) instance = null;
    }

    public void Initialize(Scene scene, Transform player)
    {
        trainingScene = scene;
        localPlayer = player;

        initialCustomers.Clear();
        CustomerAgentMove[] customers = Object.FindObjectsByType<CustomerAgentMove>(
            FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        for (int i = 0; i < customers.Length; i++)
        {
            CustomerAgentMove customer = customers[i];
            if (customer != null && customer.gameObject.scene == trainingScene &&
                customer.gameObject.activeInHierarchy)
            {
                initialCustomers.Add(customer.gameObject);
            }
        }

        initialFires.Clear();
        FireExtinguishable[] fires = Object.FindObjectsByType<FireExtinguishable>(
            FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        for (int i = 0; i < fires.Length; i++)
        {
            FireExtinguishable fire = fires[i];
            if (fire != null && fire.gameObject.scene == trainingScene &&
                fire.gameObject.activeInHierarchy)
            {
                initialFires.Add(fire);
            }
        }

        initialized = true;
    }

    public static void TryRecordEmergencyCallCompleted()
    {
        if (instance == null || !instance.initialized) return;
        instance.emergencyCallCompleted = true;
    }

    public static void TryRecordReporterSituationShared()
    {
        if (instance == null || !instance.initialized) return;
        instance.reporterSituationShared = true;
    }

    public static void TryRecordReporterSituationReceived()
    {
        if (instance == null || !instance.initialized) return;
        instance.reporterSituationReceived = true;
        instance.fireAlertReceived = true;
    }

    public static void TryRecordFireOutcomeReceived()
    {
        if (instance == null || !instance.initialized) return;
        instance.fireOutcomeReceived = true;
    }

    public static void TryRecordExtinguishingResultReported()
    {
        if (instance == null || !instance.initialized) return;
        instance.extinguishingResultReported = true;
    }

    public static void TryRecordFireDiscovered(
        Transform actor,
        FireExtinguishable fire)
    {
        if (!CanRecordActor(actor) || fire == null ||
            fire.gameObject.scene != instance.trainingScene)
        {
            return;
        }

        instance.fireDiscovered = true;
    }

    public static void TryRecordExtinguisherPickup(Transform actor)
    {
        if (!CanRecordActor(actor)) return;
        instance.extinguisherPickedUp = true;
        instance.fireKnownBeforeExtinguisherPickup =
            instance.fireDiscovered ||
            instance.reporterSituationReceived ||
            TrainingCommunicationState.IsReporterSituationShared;
    }

    public static void TryRecordExtinguisherDischarge(Transform actor)
    {
        if (!CanRecordActor(actor)) return;
        instance.extinguisherDischarged = true;
    }

    public static void TryRecordFireTarget(Transform actor, FireExtinguishable fire)
    {
        if (!CanRecordActor(actor) || fire == null ||
            fire.gameObject.scene != instance.trainingScene)
        {
            return;
        }

        bool isFirstTarget = !instance.fireTargeted;
        instance.extinguisherDischarged = true;
        instance.fireTargeted = true;
        Vector3 fireOffset = fire.transform.position - actor.position;
        fireOffset.y = 0f;
        float distance = fireOffset.magnitude;
        instance.safePositionForEveryTarget &=
            distance >= MinimumSafeExtinguishingDistance;
        if (isFirstTarget)
        {
            instance.escapeRouteForEveryTarget =
                instance.HasReachableExit(actor.position);
        }
        instance.unsafeFireTargeted |= fire.IsUnextinguishable;
    }

    public static void TryRecordCustomerGuidance(
        Transform actor,
        int notifiedCustomers,
        int guidedCustomers,
        Vector3 guidanceDirection)
    {
        if (!CanRecordActor(actor)) return;
        if (notifiedCustomers > 0)
        {
            bool isReporter = TitleSceneController.SelectedRole ==
                              TitleSceneController.TrainingRole.Report;
            bool callCompleted = instance.emergencyCallCompleted ||
                                 (GameMultiplayerController.IsActive &&
                                  GameMultiplayerController.Instance.IsReportCompleted);
            if (!isReporter || callCompleted)
            {
                instance.fireWarningGiven = true;
            }
        }
        if (guidedCustomers > 0)
        {
            instance.guidanceGiven = true;
            instance.safeGuidanceEvaluated = true;
            instance.safeGuidanceForEveryCommand &=
                instance.IsGuidanceDirectionSafe(actor.position, guidanceDirection);
        }
    }

    public static void TryRecordFireAlertReceived(Transform actor)
    {
        if (!CanRecordActor(actor)) return;
        instance.fireAlertReceived = true;
    }

    public static void TryRecordCustomerEvacuated(CustomerAgentMove customer)
    {
        if (instance == null || !instance.initialized || customer == null ||
            customer.gameObject.scene != instance.trainingScene)
        {
            return;
        }

        instance.evacuatedCustomerIds.Add(customer.GetInstanceID());
    }

    public OfficialTrainingObservation Capture(
        OfficialTrainingRole role,
        float elapsedSeconds,
        bool playerEvacuated,
        bool synchronizedCallCompleted)
    {
        bool fireObserved = initialFires.Count > 0;
        bool allFiresExtinguished = fireObserved;
        for (int i = 0; i < initialFires.Count; i++)
        {
            FireExtinguishable fire = initialFires[i];
            if (fire == null || !fire.IsExtinguished)
            {
                allFiresExtinguished = false;
            }
        }

        int remainingCustomers = 0;
        int incapacitatedCustomers = 0;
        for (int i = 0; i < initialCustomers.Count; i++)
        {
            GameObject customerObject = initialCustomers[i];
            if (customerObject == null || !customerObject.activeInHierarchy)
            {
                continue;
            }

            AgentDeathState death = customerObject.GetComponent<AgentDeathState>();
            if (death != null && death.IsDead)
            {
                incapacitatedCustomers++;
            }
            else
            {
                remainingCustomers++;
            }
        }

        int customerTotal = initialCustomers.Count;
        int derivedEvacuated = Mathf.Max(
            evacuatedCustomerIds.Count,
            customerTotal - remainingCustomers - incapacitatedCustomers);
        bool? customersAccountedFor = customerTotal > 0
            ? (bool?)(remainingCustomers == 0)
            : null;
        bool? allCustomersEvacuated = customerTotal > 0
            ? (bool?)(derivedEvacuated >= customerTotal && incapacitatedCustomers == 0)
            : null;
        bool? noCustomerIncapacitated = customerTotal > 0
            ? (bool?)(incapacitatedCustomers == 0)
            : null;

        bool? safeExtinguishingPosition = fireTargeted
            ? (bool?)safePositionForEveryTarget
            : false;
        bool? fireSpreadAssessed = fireTargeted
            ? (bool?)!unsafeFireTargeted
            : false;
        bool? escapeRouteSecured = fireTargeted
            ? (bool?)escapeRouteForEveryTarget
            : false;

        return new OfficialTrainingObservation
        {
            Role = role,
            ElapsedSeconds = Mathf.Max(0f, elapsedSeconds),
            FireFailure = fireObserved ? (bool?)!allFiresExtinguished : null,

            FireDiscovered = fireDiscovered,
            FireWarningGiven = fireWarningGiven,
            Call119Completed = emergencyCallCompleted || synchronizedCallCompleted,

            FireKnownBeforeExtinguisherPickup = extinguisherPickedUp
                ? (bool?)fireKnownBeforeExtinguisherPickup
                : false,
            ExtinguisherPickedUp = extinguisherPickedUp,
            SafeExtinguishingPosition = safeExtinguishingPosition,
            FireSpreadAssessed = fireSpreadAssessed,
            EscapeRouteSecured = escapeRouteSecured,
            SafetyPinPulled = null,
            NozzleAimed = null,
            ExtinguisherDischarged = extinguisherDischarged,
            ExtinguishingOutcomeConfirmed = fireObserved
                ? (bool?)allFiresExtinguished
                : null,
            ExtinguishingResultReported = extinguishingResultReported,

            EvacuationRouteConfirmed = guidanceGiven
                ? (bool?)(safeGuidanceEvaluated && safeGuidanceForEveryCommand)
                : false,
            FireFloorAndAbovePrioritized = null,
            UpperFloorsThenLowerFloors = null,
            StragglersAndInjuriesChecked = customersAccountedFor,
            FireInformationUsedForSafeGuidance = guidanceGiven
                ? (bool?)(safeGuidanceEvaluated && safeGuidanceForEveryCommand)
                : false,
            CustomersSafelyEvacuatedAfterDirection = customerTotal > 0
                ? (bool?)(guidanceGiven &&
                          allCustomersEvacuated == true &&
                          noCustomerIncapacitated == true)
                : null,

            // 火災警報と火災場所の確認はR-01で一体評価する。
            AlarmLocationChecked = null,
            FireLocationShared = reporterSituationShared,
            FailureBroadcastMade = null,

            FirefighterInstructionReceived =
                fireDiscovered || reporterSituationReceived || fireAlertReceived,
            TeamsInstructed = reporterSituationShared,
            InitialExtinguishingPerformed = extinguisherDischarged,
            FireRoomDoorClosedAfterFailure = null,
            CooperatedWithEvacuationAfterFailure = null,

            EvacuationInstructionReceived =
                reporterSituationReceived || fireOutcomeReceived || fireAlertReceived,
            FireFloorEvacuationStarted = guidanceGiven,
            AboveFloorEvacuatedAfterFailure = null,

            NoUnsafeExtinguishing = fireTargeted
                ? (bool?)!unsafeFireTargeted
                : null,
            AllCustomersEvacuated = allCustomersEvacuated,
            NoCustomerIncapacitated = noCustomerIncapacitated,
            PlayerEvacuated = playerEvacuated
        };
    }

    static bool CanRecordActor(Transform actor)
    {
        if (instance == null || !instance.initialized || actor == null ||
            instance.localPlayer == null)
        {
            return false;
        }

        return actor == instance.localPlayer ||
               actor.IsChildOf(instance.localPlayer) ||
               instance.localPlayer.IsChildOf(actor);
    }

    bool IsGuidanceDirectionSafe(Vector3 position, Vector3 direction)
    {
        if (!reporterSituationReceived && !fireOutcomeReceived)
        {
            return false;
        }

        direction.y = 0f;
        if (direction.sqrMagnitude <= 0.001f)
        {
            return false;
        }
        direction.Normalize();

        for (int i = 0; i < initialFires.Count; i++)
        {
            FireExtinguishable fire = initialFires[i];
            if (fire == null || fire.IsExtinguished ||
                !fire.gameObject.activeInHierarchy)
            {
                continue;
            }

            Vector3 toFire = fire.transform.position - position;
            toFire.y = 0f;
            float distance = toFire.magnitude;
            if (distance <= 0.001f || distance > GuidanceDirectionDangerDistance)
            {
                continue;
            }
            if (Vector3.Dot(direction, toFire / distance) > 0.35f)
            {
                return false;
            }
        }

        return HasReachableExit(position + direction * GuidanceProbeDistance);
    }

    bool HasReachableExit(Vector3 position)
    {
        GameObject[] exits;
        try
        {
            exits = GameObject.FindGameObjectsWithTag("Exit");
        }
        catch (UnityException)
        {
            return false;
        }

        if (!NavMesh.SamplePosition(position, out NavMeshHit start, 3f, NavMesh.AllAreas))
        {
            return false;
        }

        for (int i = 0; i < exits.Length; i++)
        {
            GameObject exit = exits[i];
            if (!TrainingExitUtility.IsConcreteExitTrigger(exit, trainingScene) ||
                !NavMesh.SamplePosition(exit.transform.position, out NavMeshHit destination,
                    3f, NavMesh.AllAreas))
            {
                continue;
            }

            var path = new NavMeshPath();
            if (NavMesh.CalculatePath(
                    start.position,
                    destination.position,
                    NavMesh.AllAreas,
                    path) &&
                path.status == NavMeshPathStatus.PathComplete)
            {
                return true;
            }
        }

        return false;
    }
}
