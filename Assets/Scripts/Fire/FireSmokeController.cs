using System.Collections.Generic;
using UnityEngine;

[DefaultExecutionOrder(-100)]
[RequireComponent(typeof(FireExtinguishable))]
public class FireSmokeController : MonoBehaviour
{
    public const int DescentStageCount = 4;
    const float DesktopSimulationInterval = 1f / 30f;
    const float MobileSimulationInterval = 1f / 20f;

    [Header("炎中央から立ち上がる煙")]
    public Transform smokeOrigin;
    public GameObject smokePrefab;
    [Min(0.01f)] public float smokeRiseSpeed = 0.6f;
    [Tooltip("1本の煙柱が上昇できる最大距離です。")]
    [Min(0.5f)] public float maxSmokeHeight = 20f;

    [Header("天井に沿う煙")]
    public GameObject groundFogPrefab;
    [Min(0.01f)] public float horizontalSpreadSpeed = 0.8f;
    [Min(0.5f)] public float maxHorizontalRadius = 12f;
    [Range(4, 32)] public int horizontalDirections = 12;

    [Header("下方向への4段階拡散")]
    [Tooltip("次の下降段階を開始するまでの秒数です。")]
    [Min(0.05f)] public float descentStageInterval = 5f;
    [Tooltip("各段階で煙層が下がる距離です。")]
    [Min(0.05f)] public float descentDistancePerStage = 0.75f;
    [Tooltip("新しい煙層が1段下へ移動する時間です。")]
    [Min(0.05f)] public float descentTransitionDuration = 3f;

    [Header("天井・開口部の検出")]
    public LayerMask obstructionMask = ~0;
    [Min(0.01f)] public float ceilingSkin = 0.1f;
    [Tooltip("天井煙の直上に天井があるかを調べる距離です。")]
    [Min(0.1f)] public float openingProbeHeight = 0.6f;
    [Tooltip("開口部を検査する間隔です。小さいほど正確ですが生成負荷が増えます。")]
    [Min(0.25f)] public float openingSampleSpacing = 1.5f;
    [Min(1)] public int maxVerticalColumns = 24;
    [Min(1)] public int maxCeilingLayers = 12;

    [Header("Quest（Android 単体）向けの負荷制限")]
    [Tooltip("Android で実行しているときの煙柱の上限です。PC では maxVerticalColumns を使います。")]
    [Min(1)] public int mobileMaxVerticalColumns = 8;
    [Tooltip("Android で実行しているときの天井煙の上限です。PC では maxCeilingLayers を使います。")]
    [Min(1)] public int mobileMaxCeilingLayers = 4;
    [Tooltip("Android で実行しているときに、煙の放出量へ掛ける倍率です。")]
    [Range(0.1f, 1f)] public float mobileEmissionScale = 0.5f;

    public float CurrentSmokeHeight { get; private set; }

    public Vector3 SmokeSourcePosition { get; private set; }
    public bool HasSpreadHorizontally => ceilingClouds.Count > 0;

    sealed class SmokeColumn
    {
        public Vector3 Origin;
        public float Height;
        public Transform Visual;
        public bool Finished;
    }
    public bool HasReachedCeiling { get; private set; }

    sealed class SmokeStage
    {
        public int Number;
        public Vector3 StartPosition;
        public Vector3 TargetPosition;
        public float Radius;
        public float Age;
        public Transform Visual;
        public Vector3 InitialScale;
        public float InitialVisualRadius;
    }
    public int CurrentDescentStage { get; private set; }
    public float CurrentLowestSmokeY { get; private set; } = Mathf.Infinity;

    readonly List<SmokeColumn> columns = new List<SmokeColumn>();

    sealed class CeilingCloud
    {
        public Vector3 CeilingPosition;
        public float StageTimer;
        public float LastSampledRadius;
        public readonly List<SmokeStage> Stages = new List<SmokeStage>();
    }
    readonly HashSet<Vector3Int> spawnedOpeningCells = new HashSet<Vector3Int>();
    readonly List<CeilingCloud> ceilingClouds = new List<CeilingCloud>();
    readonly RaycastHit[] raycastHits = new RaycastHit[32];

    FireExtinguishable extinguishable;
    readonly HashSet<Vector3Int> spawnedCeilingCells = new HashSet<Vector3Int>();
    Vector3 basePosition;
    float simulationAccumulator;
    // 煙のプレハブは Play On Awake なので、設定を変える前に再生が始まらないよう
    // 非アクティブな置き場で生成してから炎の子へ移す。
    Transform inactiveSpawnRoot;

    static bool UseMobileSmokeBudget => Application.platform == RuntimePlatform.Android;

    int VerticalColumnLimit => Mathf.Max(
        1,
        UseMobileSmokeBudget
            ? Mathf.Min(maxVerticalColumns, mobileMaxVerticalColumns)
            : maxVerticalColumns);

    int CeilingLayerLimit => Mathf.Max(
        1,
        UseMobileSmokeBudget
            ? Mathf.Min(maxCeilingLayers, mobileMaxCeilingLayers)
            : maxCeilingLayers);

    void Awake()
    {
        extinguishable = GetComponent<FireExtinguishable>();
        fireSpread = GetComponent<FireSpreadController>();
        if (UseMobileSmokeBudget)
        {
            QuestEffectCatalog catalog = QuestEffectCatalog.Load();
            if (catalog != null)
            {
                if (smokePrefab == null)
                {
                    smokePrefab = catalog.smokePrefab;
                }
                if (groundFogPrefab == null)
                {
                    groundFogPrefab = catalog.groundFogPrefab;
                }
            }
        }
        basePosition = ResolveSmokeSourcePosition();
        SmokeSourcePosition = basePosition;
        CreateSmokeColumn(basePosition);
    }

    void Update()
    {
        if (extinguishable == null || extinguishable.IsExtinguished)
        {
            StopAllSmoke();
            enabled = false;
            return;
        }

        simulationAccumulator += Time.deltaTime;
        float interval = UseMobileSmokeBudget
            ? MobileSimulationInterval
            : DesktopSimulationInterval;
        if (simulationAccumulator < interval)
        {
            return;
        }

        float simulationDelta = Mathf.Min(simulationAccumulator, 0.25f);
        simulationAccumulator = 0f;
        UpdateVerticalColumns(simulationDelta);
        UpdateCeilingClouds(simulationDelta);
        CurrentSmokeHeight = Mathf.Max(0f, GetHighestSmokePoint() - basePosition.y);
        UpdateStageProperties();
    }

    void UpdateVerticalColumns(float deltaTime)
    {
        float riseThisFrame = Mathf.Max(smokeRiseSpeed, 0f) * deltaTime;
        for (int i = 0; i < columns.Count; i++)
        {
            SmokeColumn column = columns[i];
            if (column.Finished)
            {
                continue;
            }

            float remainingHeight = Mathf.Max(0f, maxSmokeHeight - column.Height);
            float travel = Mathf.Min(riseThisFrame, remainingHeight);
            const float rayOriginOffset = 0.01f;
            Vector3 rayOrigin = column.Origin +
                                Vector3.up * (column.Height + rayOriginOffset);

            if (travel > 0f &&
                TryRaycastEnvironment(
                    rayOrigin,
                    Vector3.up,
                    travel + Mathf.Max(ceilingSkin, 0.01f),
                    out RaycastHit ceilingHit))
            {
                column.Height = Mathf.Max(
                    0f,
                    ceilingHit.point.y - column.Origin.y - Mathf.Max(ceilingSkin, 0f));
                column.Finished = true;
                HasReachedCeiling = true;
                CreateCeilingCloud(
                    ceilingHit.point - Vector3.up * Mathf.Max(ceilingSkin, 0f));
                continue;
            }

            column.Height += travel;
            if (column.Height >= maxSmokeHeight)
            {
                column.Finished = true;
            }
        }
    }
    FireSpreadController fireSpread;

    void SampleLayerFrontForOpenings(CeilingCloud cloud, float radius)
    {
        int directionCount = Mathf.Max(horizontalDirections, 4);
        for (int directionIndex = 0; directionIndex < directionCount; directionIndex++)
        {
            float angle = directionIndex * Mathf.PI * 2f / directionCount;
            Vector3 direction = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
            Vector3 samplePosition = cloud.CeilingPosition + direction * radius;

            if (IsBlockedHorizontally(cloud.CeilingPosition, samplePosition))
            {
                continue;
            }

            Vector3 belowCeiling = samplePosition -
                                   Vector3.up * Mathf.Max(ceilingSkin, 0.01f);
            bool stillUnderCeiling = TryRaycastEnvironment(
                belowCeiling,
                Vector3.up,
                Mathf.Max(openingProbeHeight, 0.1f),
                out _);
            if (stillUnderCeiling)
            {
                continue;
            }

            Vector3Int openingCell = QuantizePosition(samplePosition, openingSampleSpacing);
            if (spawnedOpeningCells.Add(openingCell))
            {
                CreateSmokeColumn(
                    samplePosition + Vector3.up * Mathf.Max(ceilingSkin, 0.01f));
            }
        }
    }

    void CreateSmokeColumn(Vector3 origin)
    {
        if (columns.Count >= VerticalColumnLimit)
        {
            return;
        }

        Transform visual = null;
        if (smokePrefab != null)
        {
            GameObject smokeObject = SpawnSmokeVisual(
                smokePrefab,
                origin,
                $"Smoke Column {columns.Count + 1}");
            visual = smokeObject.transform;
        }

        columns.Add(new SmokeColumn
        {
            Origin = origin,
            Height = 0f,
            Visual = visual
        });
    }

    Vector3 ResolveSmokeSourcePosition()
    {
        if (smokeOrigin != null)
        {
            return smokeOrigin.position;
        }

        if (fireSpread != null)
        {
            float fireHeight = fireSpread.CurrentHeight > 0f
                ? fireSpread.CurrentHeight
                : Mathf.Max(fireSpread.initialHeight, 0.01f);
            return transform.position + Vector3.up * fireHeight * 0.5f;
        }

        return transform.position;
    }

    void UpdateCeilingClouds(float deltaTime)
    {
        float interval = Mathf.Max(descentStageInterval, 0.05f);
        for (int cloudIndex = 0; cloudIndex < ceilingClouds.Count; cloudIndex++)
        {
            CeilingCloud cloud = ceilingClouds[cloudIndex];
            cloud.StageTimer += deltaTime;

            while (cloud.Stages.Count < DescentStageCount &&
                   cloud.StageTimer >= interval)
            {
                cloud.StageTimer -= interval;
                CreateSmokeStage(cloud, cloud.Stages.Count + 1);
            }

            for (int stageIndex = 0; stageIndex < cloud.Stages.Count; stageIndex++)
            {
                SmokeStage stage = cloud.Stages[stageIndex];
                stage.Age += deltaTime;
                stage.Radius = Mathf.Min(
                    stage.Radius + Mathf.Max(horizontalSpreadSpeed, 0f) * deltaTime,
                    Mathf.Max(maxHorizontalRadius, 0.01f));
                UpdateStageVisual(stage);
            }

            SmokeStage ceilingStage = cloud.Stages[0];
            float samplingInterval = Mathf.Max(openingSampleSpacing, 0.25f);
            bool reachedFinalRadius =
                ceilingStage.Radius >= maxHorizontalRadius &&
                cloud.LastSampledRadius < maxHorizontalRadius;
            if (ceilingStage.Radius - cloud.LastSampledRadius >= samplingInterval ||
                reachedFinalRadius)
            {
                SampleLayerFrontForOpenings(cloud, ceilingStage.Radius);
                cloud.LastSampledRadius = ceilingStage.Radius;
            }
        }
    }

    bool IsBlockedHorizontally(Vector3 from, Vector3 to)
    {
        Vector3 offset = Vector3.down * Mathf.Max(ceilingSkin * 2f, 0.02f);
        Vector3 direction = to - from;
        float distance = direction.magnitude;
        return distance > 0.01f &&
               TryRaycastEnvironment(
                   from + offset,
                   direction / distance,
                   distance,
                   out _);
    }

    bool TryRaycastEnvironment(
        Vector3 origin,
        Vector3 direction,
        float distance,
        out RaycastHit nearestHit)
    {
        nearestHit = default;
        int hitCount = Physics.RaycastNonAlloc(
            origin,
            direction,
            raycastHits,
            distance,
            obstructionMask,
            QueryTriggerInteraction.Ignore);
        float nearestDistance = Mathf.Infinity;
        bool found = false;

        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit hit = raycastHits[i];
            if (hit.collider == null ||
                hit.collider.transform == transform ||
                hit.collider.transform.IsChildOf(transform) ||
                (fireSpread != null && fireSpread.IsFireCollider(hit.collider)))
            {
                continue;
            }

            if (hit.distance >= nearestDistance)
            {
                continue;
            }

            nearestDistance = hit.distance;
            nearestHit = hit;
            found = true;
        }

        return found;
    }

    void CreateCeilingCloud(Vector3 position)
    {
        if (ceilingClouds.Count >= CeilingLayerLimit)
        {
            return;
        }

        Vector3Int ceilingCell = QuantizePosition(position, openingSampleSpacing);
        if (!spawnedCeilingCells.Add(ceilingCell))
        {
            return;
        }

        var cloud = new CeilingCloud
        {
            CeilingPosition = position,
            StageTimer = 0f,
            LastSampledRadius = -Mathf.Max(openingSampleSpacing, 0.25f)
        };
        ceilingClouds.Add(cloud);
        CreateSmokeStage(cloud, 1);
    }

    void CreateSmokeStage(CeilingCloud cloud, int stageNumber)
    {
        float descent = Mathf.Max(descentDistancePerStage, 0.05f);
        Vector3 startPosition = cloud.CeilingPosition -
                                Vector3.up * descent * Mathf.Max(0, stageNumber - 2);
        Vector3 targetPosition = cloud.CeilingPosition -
                                 Vector3.up * descent * (stageNumber - 1);

        Transform visual = null;
        Vector3 initialScale = Vector3.one;
        float initialVisualRadius = 1f;
        if (groundFogPrefab != null)
        {
            GameObject fogObject = SpawnSmokeVisual(
                groundFogPrefab,
                startPosition,
                $"Ceiling Smoke Stage {stageNumber}");
            visual = fogObject.transform;
            initialScale = visual.localScale;
            initialVisualRadius = GetVisualRadius(visual);
        }

        cloud.Stages.Add(new SmokeStage
        {
            Number = stageNumber,
            StartPosition = startPosition,
            TargetPosition = targetPosition,
            Radius = 0f,
            Age = 0f,
            Visual = visual,
            InitialScale = initialScale,
            InitialVisualRadius = initialVisualRadius
        });
    }

    void UpdateStageVisual(SmokeStage stage)
    {
        if (stage.Visual == null)
        {
            return;
        }

        float transitionProgress = Mathf.Clamp01(
            stage.Age / Mathf.Max(descentTransitionDuration, 0.05f));
        stage.Visual.position = Vector3.Lerp(
            stage.StartPosition,
            stage.TargetPosition,
            transitionProgress);

        float scaleRate = stage.Radius / Mathf.Max(stage.InitialVisualRadius, 0.01f);
        scaleRate = Mathf.Max(scaleRate, 0.02f);
        stage.Visual.localScale = Vector3.Scale(
            stage.InitialScale,
            new Vector3(scaleRate, scaleRate, 1f));
    }

    /// <summary>
    /// 煙の見た目を生成する。再生が始まる前に負荷の高い設定を外すため、
    /// 非アクティブな置き場で生成・設定してから炎の子へ移す。
    /// </summary>
    GameObject SpawnSmokeVisual(GameObject prefab, Vector3 position, string objectName)
    {
        if (inactiveSpawnRoot == null)
        {
            var spawnRoot = new GameObject("Smoke Spawn Staging");
            spawnRoot.SetActive(false);
            inactiveSpawnRoot = spawnRoot.transform;
            inactiveSpawnRoot.SetParent(transform, false);
        }

        GameObject instance = Instantiate(
            prefab,
            position,
            prefab.transform.rotation,
            inactiveSpawnRoot);
        instance.name = objectName;
        bool isGroundFog = prefab == groundFogPrefab;
        ConfigureSmokeParticles(instance, isGroundFog);
        // 置き場は炎の直下で Transform が単位行列なので、ローカル値のまま移せば
        // これまでどおり炎の子として生成した場合と同じ位置・大きさになる。
        instance.transform.SetParent(transform, false);
        QuestParticleEffectSupport.EnsurePlaying(instance);
        return instance;
    }

    void ConfigureSmokeParticles(GameObject instance, bool isGroundFog)
    {
        float emissionScale = UseMobileSmokeBudget
            ? Mathf.Clamp(mobileEmissionScale, 0.1f, 1f)
            : 1f;
        ParticleSystem[] particleSystems =
            instance.GetComponentsInChildren<ParticleSystem>(true);
        for (int i = 0; i < particleSystems.Length; i++)
        {
            ParticleSystem particle = particleSystems[i];

            // 実行中に生成した煙で prewarm すると、1サイクル分（煙柱 10 秒・天井煙 5 秒）の
            // シミュレーションを生成したフレームでまとめて行うため処理落ちする。
            // 新しい煙は空の状態から広がり始める。
            ParticleSystem.MainModule main = particle.main;
            main.prewarm = false;

            // 天井で煙を受け止める衝突は、毎フレーム物理エンジンへ問い合わせる High をやめ、
            // 静的コライダー（天井・壁）の結果をキャッシュする Medium にする。
            ParticleSystem.CollisionModule collision = particle.collision;
            if (collision.enabled &&
                collision.type == ParticleSystemCollisionType.World &&
                collision.quality == ParticleSystemCollisionQuality.High)
            {
                collision.quality = ParticleSystemCollisionQuality.Medium;
            }

            ParticleSystem.NoiseModule noise = particle.noise;
            if (noise.enabled && noise.quality == ParticleSystemNoiseQuality.High)
            {
                noise.quality = ParticleSystemNoiseQuality.Medium;
            }

            if (emissionScale < 1f)
            {
                ParticleSystem.EmissionModule emission = particle.emission;
                emission.rateOverTimeMultiplier *= emissionScale;
            }
        }

        QuestParticleEffectSupport.ConfigureSmoke(instance, isGroundFog);
    }

    static float GetVisualRadius(Transform visual)
    {
        ParticleSystem particle = visual.GetComponentInChildren<ParticleSystem>();
        if (particle == null)
        {
            return 1f;
        }

        ParticleSystem.ShapeModule shape = particle.shape;
        return shape.enabled ? Mathf.Max(shape.radius, 0.01f) : 1f;
    }

    static Vector3Int QuantizePosition(Vector3 position, float requestedSpacing)
    {
        float spacing = Mathf.Max(requestedSpacing, 0.25f);
        return new Vector3Int(
            Mathf.RoundToInt(position.x / spacing),
            Mathf.RoundToInt(position.y / spacing),
            Mathf.RoundToInt(position.z / spacing));
    }

    float GetHighestSmokePoint()
    {
        float highestPoint = basePosition.y;
        for (int i = 0; i < columns.Count; i++)
        {
            highestPoint = Mathf.Max(
                highestPoint,
                columns[i].Origin.y + columns[i].Height);
        }

        return highestPoint;
    }

    static void StopParticles(Transform root)
    {
        if (root == null)
        {
            return;
        }

        ParticleSystem[] particleSystems = root.GetComponentsInChildren<ParticleSystem>();
        for (int i = 0; i < particleSystems.Length; i++)
        {
            particleSystems[i].Stop(
                true,
                ParticleSystemStopBehavior.StopEmittingAndClear);
        }
    }

    void UpdateStageProperties()
    {
        int highestStage = 0;
        float lowestY = Mathf.Infinity;
        for (int cloudIndex = 0; cloudIndex < ceilingClouds.Count; cloudIndex++)
        {
            List<SmokeStage> stages = ceilingClouds[cloudIndex].Stages;
            for (int stageIndex = 0; stageIndex < stages.Count; stageIndex++)
            {
                SmokeStage stage = stages[stageIndex];
                highestStage = Mathf.Max(highestStage, stage.Number);
                float transitionProgress = Mathf.Clamp01(
                    stage.Age / Mathf.Max(descentTransitionDuration, 0.05f));
                float currentY = Mathf.Lerp(
                    stage.StartPosition.y,
                    stage.TargetPosition.y,
                    transitionProgress);
                lowestY = Mathf.Min(lowestY, currentY);
            }
        }

        CurrentDescentStage = highestStage;
        CurrentLowestSmokeY = lowestY;
    }

    void StopAllSmoke()
    {
        for (int i = 0; i < columns.Count; i++)
        {
            StopParticles(columns[i].Visual);
        }

        for (int cloudIndex = 0; cloudIndex < ceilingClouds.Count; cloudIndex++)
        {
            List<SmokeStage> stages = ceilingClouds[cloudIndex].Stages;
            for (int stageIndex = 0; stageIndex < stages.Count; stageIndex++)
            {
                StopParticles(stages[stageIndex].Visual);
            }
        }
    }

    void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.gray;
        for (int i = 0; i < columns.Count; i++)
        {
            SmokeColumn column = columns[i];
            Gizmos.DrawLine(
                column.Origin,
                column.Origin + Vector3.up * column.Height);
        }

        for (int cloudIndex = 0; cloudIndex < ceilingClouds.Count; cloudIndex++)
        {
            List<SmokeStage> stages = ceilingClouds[cloudIndex].Stages;
            for (int stageIndex = 0; stageIndex < stages.Count; stageIndex++)
            {
                SmokeStage stage = stages[stageIndex];
                float progress = Mathf.Clamp01(
                    stage.Age / Mathf.Max(descentTransitionDuration, 0.05f));
                Vector3 position = Vector3.Lerp(
                    stage.StartPosition,
                    stage.TargetPosition,
                    progress);
                Gizmos.color = new Color(0.35f, 0.35f, 0.35f, 0.2f + stage.Number * 0.1f);
                Gizmos.DrawWireSphere(position, stage.Radius);
            }
        }
    }
}
