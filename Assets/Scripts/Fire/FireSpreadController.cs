using UnityEngine;
using UnityEngine.AI;

[DefaultExecutionOrder(-200)]
[RequireComponent(typeof(FireExtinguishable))]
public class FireSpreadController : MonoBehaviour
{
    const int HazardCylinderSegments = 24;
    const float DefaultGrowthPerStep = 0.35f * 0.4f;
    const float EnvironmentProbeInterval = 0.1f;

    [Header("延焼")]
    [Min(0.1f)] public float spreadInterval = 5f;
    [Min(0.01f)] public float initialRadius = 0.5f;
    [Min(0f)] public float radiusGrowthPerStep = DefaultGrowthPerStep;
    [Min(0.01f)] public float initialHeight = 1f;
    [Min(0f)] public float heightGrowthPerStep = DefaultGrowthPerStep;

    [Header("天井の検出")]
    public bool stopVerticalAtCeiling = true;
    public LayerMask ceilingMask = ~0;
    [Min(0.001f)] public float ceilingClearance = 0.05f;

    [Header("通行禁止")]
    [Min(0f)] public float blockedMargin = 2f;

    [Header("当たり判定")]
    [Tooltip("炎の当たり判定（プレイヤーが通れない範囲。消火器の噴射や照準もここに当たる）の大きさ。" +
             "通行禁止の範囲（半径＋blockedMargin、炎の高さ）に対する倍率で、底は床に付けたまま縮める。" +
             "NPC が避ける範囲（NavMeshObstacle）には影響しない。")]
    [Range(0.1f, 1f)] public float colliderScale = 0.9f;

    [Header("消火不能条件")]
    [Tooltip("燃焼面積がこの値以上になると消火不能になります。")]
    [Min(0.01f)] public float unextinguishableArea = 1f;

    public float CurrentRadius { get; private set; }
    public float CurrentHeight { get; private set; }
    public float CurrentArea => Mathf.PI * CurrentRadius * CurrentRadius;
    public bool SpreadEnabled { get; set; } = true;
    public bool HasReachedCeiling { get; private set; }
    public float DetectedCeilingHeight { get; private set; } = Mathf.Infinity;
    public bool IsUnextinguishable => extinguishable != null &&
                                      extinguishable.IsUnextinguishable;
    public Vector3 FireCenter => transform.position + Vector3.up * CurrentHeight * 0.5f;

    FireExtinguishable extinguishable;
    GameObject hazardVolume;
    MeshCollider hazardCollider;
    Mesh hazardColliderMesh;
    NavMeshObstacle hazardObstacle;
    ParticleSystem[] particles;
    float[] initialParticleSizes;
    float[] initialEmissionRates;
    float nextSpreadTime;
    float nextEnvironmentProbeTime;
    bool initialized;
    readonly RaycastHit[] ceilingHits = new RaycastHit[32];

    // 当たり判定（静的な MeshCollider）と NavMeshObstacle は、Transform を書き換えるたびに
    // 物理エンジン側の更新が走る。毎フレーム同じ値を書かないよう、最後に反映した値を覚えておく。
    bool hazardTransformApplied;
    Vector3 appliedHazardCenter;
    Vector3 appliedHazardScale;
    float appliedParticleRadius = float.NaN;
    float appliedParticleHeight = float.NaN;

    void Awake()
    {
        InitializeState(true);
    }

    void InitializeState(bool evaluateLocalConditions)
    {
        if (initialized)
        {
            return;
        }

        initialized = true;
        extinguishable = GetComponent<FireExtinguishable>();
        CurrentRadius = Mathf.Max(initialRadius, 0.01f);
        CurrentHeight = Mathf.Max(initialHeight, 0.01f);

        DisableLegacyHazardComponents();
        CreateHazardVolume();
        CacheParticleSettings();
        QuestParticleEffectSupport.ConfigureFire(gameObject);
        if (evaluateLocalConditions)
        {
            ApplyHeightAndCeilingContact(CurrentHeight);
            EvaluateUnextinguishableConditions();
        }
        UpdateHazardVolume();
        float now = Time.time;
        nextSpreadTime = now + Mathf.Max(spreadInterval, 0.1f);
        nextEnvironmentProbeTime = now + EnvironmentProbeInterval;
    }

    void Update()
    {
        if (extinguishable == null || extinguishable.IsExtinguished)
        {
            SetHazardEnabled(false);
            return;
        }

        float now = Time.time;
        if (now >= nextEnvironmentProbeTime)
        {
            // Moving overhead objects are still detected promptly without running
            // a physics query for every fire on every rendered frame.
            ApplyHeightAndCeilingContact(CurrentHeight);
            EvaluateUnextinguishableConditions();
            UpdateHazardVolume();
            nextEnvironmentProbeTime = now + EnvironmentProbeInterval;
        }

        if (!SpreadEnabled)
        {
            return;
        }

        if (now < nextSpreadTime)
        {
            return;
        }

        nextSpreadTime = now + Mathf.Max(spreadInterval, 0.1f);
        nextEnvironmentProbeTime = now + EnvironmentProbeInterval;
        Spread();
    }

    void Spread()
    {
        CurrentRadius += Mathf.Max(radiusGrowthPerStep, 0f);
        float proposedHeight = CurrentHeight + Mathf.Max(heightGrowthPerStep, 0f);
        ApplyHeightAndCeilingContact(proposedHeight);
        EvaluateUnextinguishableConditions();
        UpdateHazardVolume();
        UpdateParticleScale();
    }

    void ApplyHeightAndCeilingContact(float proposedHeight)
    {
        proposedHeight = Mathf.Max(proposedHeight, 0.01f);
        if (!TryFindCeiling(proposedHeight + Mathf.Max(ceilingClearance, 0f),
                out float ceilingHeight))
        {
            CurrentHeight = proposedHeight;
            return;
        }

        DetectedCeilingHeight = Mathf.Min(DetectedCeilingHeight, ceilingHeight);
        float maximumFlameHeight = Mathf.Max(
            0.01f,
            ceilingHeight - Mathf.Max(ceilingClearance, 0f));

        if (proposedHeight >= maximumFlameHeight)
        {
            HasReachedCeiling = true;
            extinguishable.SetUnextinguishable(
                FireUnextinguishableReason.FlameReachedCeiling);
        }

        CurrentHeight = stopVerticalAtCeiling
            ? Mathf.Min(proposedHeight, maximumFlameHeight)
            : proposedHeight;
    }

    bool TryFindCeiling(float probeHeight, out float ceilingHeight)
    {
        ceilingHeight = Mathf.Infinity;
        const float originOffset = 0.01f;
        Vector3 origin = transform.position + Vector3.up * originOffset;
        float rayDistance = Mathf.Max(0.01f, probeHeight - originOffset);
        int hitCount = Physics.RaycastNonAlloc(
            origin,
            Vector3.up,
            ceilingHits,
            rayDistance,
            ceilingMask,
            QueryTriggerInteraction.Ignore);

        bool found = false;
        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit hit = ceilingHits[i];
            if (IsFireCollider(hit.collider))
            {
                continue;
            }

            float height = originOffset + hit.distance;
            if (height >= ceilingHeight)
            {
                continue;
            }

            ceilingHeight = height;
            found = true;
        }

        return found;
    }

    void EvaluateUnextinguishableConditions()
    {
        if (CurrentArea >= Mathf.Max(unextinguishableArea, 0.01f))
        {
            extinguishable.SetUnextinguishable(
                FireUnextinguishableReason.BurningAreaReachedLimit);
        }

        if (HasReachedCeiling)
        {
            extinguishable.SetUnextinguishable(
                FireUnextinguishableReason.FlameReachedCeiling);
        }
    }

    public bool IsFireCollider(Collider candidate)
    {
        return candidate == null ||
               candidate == hazardCollider ||
               candidate.transform == transform ||
               candidate.transform.IsChildOf(transform);
    }

    /// <summary>Hostで確定した延焼サイズをSlaveの表示・通行判定へ反映する。</summary>
    public void ApplyNetworkState(
        float radius,
        float height,
        bool hasReachedCeiling,
        float detectedCeilingHeight)
    {
        // GameMultiplayerController disables Slave-side simulation before this
        // component's scheduled Awake. Initialize the visual/collision state on
        // first snapshot without evaluating local authority conditions.
        InitializeState(false);

        CurrentRadius = Mathf.Max(radius, 0.01f);
        CurrentHeight = Mathf.Max(height, 0.01f);
        HasReachedCeiling = hasReachedCeiling;
        DetectedCeilingHeight = float.IsNaN(detectedCeilingHeight)
            ? Mathf.Infinity
            : detectedCeilingHeight;

        bool fireActive = extinguishable == null || !extinguishable.IsExtinguished;
        if (fireActive)
        {
            UpdateHazardVolume();
            UpdateParticleScale();
        }
        SetHazardEnabled(fireActive);
    }

    void DisableLegacyHazardComponents()
    {
        Collider ownCollider = GetComponent<Collider>();
        if (ownCollider != null)
        {
            ownCollider.enabled = false;
        }

        NavMeshObstacle ownObstacle = GetComponent<NavMeshObstacle>();
        if (ownObstacle != null)
        {
            ownObstacle.enabled = false;
        }
    }

    void CreateHazardVolume()
    {
        hazardVolume = new GameObject($"{gameObject.name} Hazard Volume");
        hazardVolume.layer = gameObject.layer;

        hazardColliderMesh = CreateCylinderMesh(HazardCylinderSegments, colliderScale);
        hazardCollider = hazardVolume.AddComponent<MeshCollider>();
        hazardCollider.sharedMesh = hazardColliderMesh;
        hazardCollider.isTrigger = false;

        // NavMeshObstacle の大きさはこのオブジェクトのローカル空間で測られ、UpdateHazardVolume の拡大がかかる。
        // メッシュと同じ半径 1・高さ 1 にしておくと、拡大後に通行禁止の範囲（半径＋blockedMargin、炎の高さ）と一致する。
        // （実寸の値を入れると拡大が二重にかかり、半径が（半径＋blockedMargin）の 2 乗になっていた）
        hazardObstacle = hazardVolume.AddComponent<NavMeshObstacle>();
        hazardObstacle.shape = NavMeshObstacleShape.Capsule;
        hazardObstacle.radius = 1f;
        hazardObstacle.height = 1f;
        hazardObstacle.center = Vector3.zero;
        hazardObstacle.carving = true;
        hazardObstacle.carveOnlyStationary = true;
    }

    void UpdateHazardVolume()
    {
        if (hazardVolume == null)
        {
            return;
        }

        float blockedRadius = CurrentRadius + Mathf.Max(blockedMargin, 0f);
        Vector3 center = transform.position + Vector3.up * CurrentHeight * 0.5f;
        // The generated mesh (times colliderScale) and the NavMeshObstacle both have
        // radius 1 and height 1 in local space. Scaling it this way produces a
        // flat-ended cylinder that follows the fire dimensions.
        Vector3 scale = new Vector3(blockedRadius, CurrentHeight, blockedRadius);

        if (!hazardTransformApplied ||
            center != appliedHazardCenter ||
            scale != appliedHazardScale)
        {
            hazardVolume.transform.SetPositionAndRotation(center, Quaternion.identity);
            hazardVolume.transform.localScale = scale;
            appliedHazardCenter = center;
            appliedHazardScale = scale;
            hazardTransformApplied = true;
        }
        SetHazardEnabled(true);
    }

    /// <summary>
    /// 底面の中心が (0, -0.5, 0) の円柱。scale が 1 なら半径 1・高さ 1 で、
    /// それより小さいときは底面の高さを保ったまま半径と高さを縮める。
    /// </summary>
    static Mesh CreateCylinderMesh(int segmentCount, float scale)
    {
        int segments = Mathf.Max(8, segmentCount);
        float extent = Mathf.Clamp(scale, 0.01f, 1f);
        float bottomY = -0.5f;
        float topY = bottomY + extent;
        int sideVertexCount = segments * 2;
        int bottomRingStart = sideVertexCount;
        int topRingStart = bottomRingStart + segments;
        int bottomCenterIndex = topRingStart + segments;
        int topCenterIndex = bottomCenterIndex + 1;

        var vertices = new Vector3[topCenterIndex + 1];
        var triangles = new int[segments * 12];

        for (int i = 0; i < segments; i++)
        {
            float angle = Mathf.PI * 2f * i / segments;
            float x = Mathf.Cos(angle) * extent;
            float z = Mathf.Sin(angle) * extent;
            Vector3 bottom = new Vector3(x, bottomY, z);
            Vector3 top = new Vector3(x, topY, z);

            vertices[i * 2] = bottom;
            vertices[i * 2 + 1] = top;
            vertices[bottomRingStart + i] = bottom;
            vertices[topRingStart + i] = top;
        }

        vertices[bottomCenterIndex] = new Vector3(0f, bottomY, 0f);
        vertices[topCenterIndex] = new Vector3(0f, topY, 0f);

        int triangleIndex = 0;
        for (int i = 0; i < segments; i++)
        {
            int next = (i + 1) % segments;
            int sideBottom = i * 2;
            int sideTop = sideBottom + 1;
            int nextSideBottom = next * 2;
            int nextSideTop = nextSideBottom + 1;

            triangles[triangleIndex++] = sideBottom;
            triangles[triangleIndex++] = sideTop;
            triangles[triangleIndex++] = nextSideTop;
            triangles[triangleIndex++] = sideBottom;
            triangles[triangleIndex++] = nextSideTop;
            triangles[triangleIndex++] = nextSideBottom;

            triangles[triangleIndex++] = bottomCenterIndex;
            triangles[triangleIndex++] = bottomRingStart + i;
            triangles[triangleIndex++] = bottomRingStart + next;

            triangles[triangleIndex++] = topCenterIndex;
            triangles[triangleIndex++] = topRingStart + next;
            triangles[triangleIndex++] = topRingStart + i;
        }

        var mesh = new Mesh { name = "Fire Hazard Cylinder" };
        mesh.vertices = vertices;
        mesh.triangles = triangles;
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    void CacheParticleSettings()
    {
        particles = GetComponentsInChildren<ParticleSystem>();
        initialParticleSizes = new float[particles.Length];
        initialEmissionRates = new float[particles.Length];

        for (int i = 0; i < particles.Length; i++)
        {
            ParticleSystem.MainModule main = particles[i].main;
            ParticleSystem.EmissionModule emission = particles[i].emission;
            initialParticleSizes[i] = main.startSizeMultiplier;
            initialEmissionRates[i] = emission.rateOverTimeMultiplier;
        }
    }

    void UpdateParticleScale()
    {
        if (particles == null || initialParticleSizes == null ||
            initialEmissionRates == null)
        {
            CacheParticleSettings();
        }

        // Slave では火災スナップショットを受けるたびに呼ばれるので、大きさが変わったときだけ反映する。
        if (CurrentRadius == appliedParticleRadius &&
            CurrentHeight == appliedParticleHeight)
        {
            return;
        }
        appliedParticleRadius = CurrentRadius;
        appliedParticleHeight = CurrentHeight;

        float radiusScale = CurrentRadius / Mathf.Max(initialRadius, 0.01f);
        float heightScale = CurrentHeight / Mathf.Max(initialHeight, 0.01f);

        for (int i = 0; i < particles.Length; i++)
        {
            if (particles[i] == null)
            {
                continue;
            }

            ParticleSystem.MainModule main = particles[i].main;
            ParticleSystem.EmissionModule emission = particles[i].emission;
            main.startSizeMultiplier = initialParticleSizes[i] * heightScale;
            emission.rateOverTimeMultiplier = initialEmissionRates[i] * radiusScale;
        }
    }

    void SetHazardEnabled(bool value)
    {
        if (hazardCollider != null && hazardCollider.enabled != value)
        {
            hazardCollider.enabled = value;
        }

        if (hazardObstacle != null && hazardObstacle.enabled != value)
        {
            hazardObstacle.enabled = value;
        }
    }

    void OnDisable()
    {
        SetHazardEnabled(false);
    }

    void OnDestroy()
    {
        if (hazardVolume != null)
        {
            Destroy(hazardVolume);
        }

        if (hazardColliderMesh != null)
        {
            Destroy(hazardColliderMesh);
        }
    }
}
