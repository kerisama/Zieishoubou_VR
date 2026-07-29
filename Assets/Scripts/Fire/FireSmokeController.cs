using System.Collections.Generic;
using UnityEngine;

[RequireComponent(typeof(FireExtinguishable))]
public class FireSmokeController : MonoBehaviour
{
    [Header("縦方向の煙")]
    public GameObject smokePrefab;
    [Min(0.01f)] public float smokeRiseSpeed = 0.6f;
    [Tooltip("1本の煙柱が上昇できる最大距離")]
    [Min(0.5f)] public float maxSmokeHeight = 20f;

    [Header("天井に沿って広がる煙")]
    public GameObject groundFogPrefab;
    [Min(0.01f)] public float horizontalSpreadSpeed = 0.8f;
    [Min(0.5f)] public float maxHorizontalRadius = 12f;
    [Range(4, 32)] public int horizontalDirections = 12;

    [Header("天井・開口部の検出")]
    public LayerMask obstructionMask = ~0;
    [Min(0.05f)] public float ceilingSkin = 0.1f;
    [Tooltip("天井煙の直上に天井があるかを調べる距離")]
    [Min(0.1f)] public float openingProbeHeight = 0.6f;
    [Tooltip("開口部を検査する間隔。小さいほど正確ですが生成負荷が増えます")]
    [Min(0.25f)] public float openingSampleSpacing = 1.5f;
    [Min(1)] public int maxVerticalColumns = 24;
    [Min(1)] public int maxCeilingLayers = 12;

    public float CurrentSmokeHeight { get; private set; }
    public bool HasSpreadHorizontally { get; private set; }

    sealed class SmokeColumn
    {
        public Vector3 Origin;
        public float Height;
        public Transform Visual;
        public bool Finished;
    }

    sealed class CeilingLayer
    {
        public Vector3 Position;
        public float Radius;
        public float LastSampledRadius;
        public Transform Visual;
        public Vector3 InitialScale;
    }

    readonly List<SmokeColumn> columns = new List<SmokeColumn>();
    readonly List<CeilingLayer> ceilingLayers = new List<CeilingLayer>();
    readonly HashSet<Vector3Int> spawnedOpeningCells = new HashSet<Vector3Int>();
    readonly RaycastHit[] raycastHits = new RaycastHit[32];

    FireExtinguishable extinguishable;
    Vector3 basePosition;

    void Awake()
    {
        extinguishable = GetComponent<FireExtinguishable>();
        basePosition = transform.position;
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

        UpdateVerticalColumns();
        UpdateCeilingLayers();
        CurrentSmokeHeight = GetHighestSmokePoint() - basePosition.y;
        HasSpreadHorizontally = ceilingLayers.Count > 0;
    }

    void UpdateVerticalColumns()
    {
        float riseThisFrame = smokeRiseSpeed * Time.deltaTime;
        for (int i = 0; i < columns.Count; i++)
        {
            SmokeColumn column = columns[i];
            if (column.Finished) continue;

            float remainingHeight = Mathf.Max(0f, maxSmokeHeight - column.Height);
            float travel = Mathf.Min(riseThisFrame, remainingHeight);
            Vector3 rayOrigin = column.Origin + Vector3.up * (column.Height + ceilingSkin);

            if (travel > 0f &&
                TryRaycastEnvironment(rayOrigin, Vector3.up, travel + ceilingSkin,
                    out RaycastHit ceilingHit))
            {
                column.Height = Mathf.Max(0f, ceilingHit.point.y - column.Origin.y - ceilingSkin);
                MoveColumnVisual(column);
                column.Finished = true;
                CreateCeilingLayer(ceilingHit.point - Vector3.up * ceilingSkin);
                continue;
            }

            column.Height += travel;
            MoveColumnVisual(column);
            if (column.Height >= maxSmokeHeight)
                column.Finished = true;
        }
    }

    void UpdateCeilingLayers()
    {
        for (int i = 0; i < ceilingLayers.Count; i++)
        {
            CeilingLayer layer = ceilingLayers[i];
            layer.Radius = Mathf.Min(
                layer.Radius + horizontalSpreadSpeed * Time.deltaTime,
                maxHorizontalRadius);
            UpdateLayerVisual(layer);

            if (layer.Radius - layer.LastSampledRadius < openingSampleSpacing &&
                layer.Radius < maxHorizontalRadius)
                continue;

            float sampleRadius = layer.Radius;
            SampleLayerFrontForOpenings(layer, sampleRadius);
            layer.LastSampledRadius = sampleRadius;
        }
    }

    void SampleLayerFrontForOpenings(CeilingLayer layer, float radius)
    {
        for (int directionIndex = 0; directionIndex < horizontalDirections; directionIndex++)
        {
            float angle = directionIndex * Mathf.PI * 2f / horizontalDirections;
            Vector3 direction = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
            Vector3 samplePosition = layer.Position + direction * radius;

            if (IsBlockedHorizontally(layer.Position, samplePosition))
                continue;

            Vector3 belowCeiling = samplePosition - Vector3.up * ceilingSkin;
            bool stillUnderCeiling = TryRaycastEnvironment(
                belowCeiling, Vector3.up, openingProbeHeight, out _);
            if (stillUnderCeiling)
                continue;

            Vector3Int openingCell = QuantizeOpening(samplePosition);
            if (spawnedOpeningCells.Add(openingCell))
                CreateSmokeColumn(samplePosition + Vector3.up * ceilingSkin);
        }
    }

    void CreateSmokeColumn(Vector3 origin)
    {
        if (columns.Count >= maxVerticalColumns)
            return;

        Transform visual = null;
        if (smokePrefab != null)
        {
            GameObject smokeObject = Instantiate(
                smokePrefab, origin, smokePrefab.transform.rotation, transform);
            visual = smokeObject.transform;
        }

        columns.Add(new SmokeColumn
        {
            Origin = origin,
            Height = 0f,
            Visual = visual
        });
    }

    void CreateCeilingLayer(Vector3 position)
    {
        if (ceilingLayers.Count >= maxCeilingLayers)
            return;

        Transform visual = null;
        Vector3 initialScale = Vector3.one;
        if (groundFogPrefab != null)
        {
            GameObject fogObject = Instantiate(
                groundFogPrefab, position, groundFogPrefab.transform.rotation, transform);
            visual = fogObject.transform;
            initialScale = visual.localScale;
        }

        ceilingLayers.Add(new CeilingLayer
        {
            Position = position,
            Radius = 0f,
            LastSampledRadius = -openingSampleSpacing,
            Visual = visual,
            InitialScale = initialScale
        });
    }

    void MoveColumnVisual(SmokeColumn column)
    {
        if (column.Visual != null)
            column.Visual.position = column.Origin + Vector3.up * column.Height;
    }

    void UpdateLayerVisual(CeilingLayer layer)
    {
        if (layer.Visual == null) return;
        float scaleRate = Mathf.Clamp01(layer.Radius / Mathf.Max(maxHorizontalRadius, 0.01f));
        layer.Visual.localScale = layer.InitialScale * Mathf.Max(0.05f, scaleRate);
    }

    bool IsBlockedHorizontally(Vector3 from, Vector3 to)
    {
        Vector3 offset = Vector3.down * (ceilingSkin * 2f);
        Vector3 direction = to - from;
        float distance = direction.magnitude;
        return distance > 0.01f &&
               TryRaycastEnvironment(from + offset, direction / distance, distance, out _);
    }

    bool TryRaycastEnvironment(
        Vector3 origin, Vector3 direction, float distance, out RaycastHit nearestHit)
    {
        nearestHit = default;
        int hitCount = Physics.RaycastNonAlloc(
            origin, direction, raycastHits, distance, obstructionMask,
            QueryTriggerInteraction.Ignore);
        float nearestDistance = Mathf.Infinity;
        bool found = false;

        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit hit = raycastHits[i];
            if (hit.collider == null || hit.collider.transform.IsChildOf(transform))
                continue;
            if (hit.distance >= nearestDistance)
                continue;

            nearestDistance = hit.distance;
            nearestHit = hit;
            found = true;
        }

        return found;
    }

    Vector3Int QuantizeOpening(Vector3 position)
    {
        float spacing = Mathf.Max(openingSampleSpacing, 0.25f);
        return new Vector3Int(
            Mathf.RoundToInt(position.x / spacing),
            Mathf.RoundToInt(position.y / spacing),
            Mathf.RoundToInt(position.z / spacing));
    }

    float GetHighestSmokePoint()
    {
        float highestPoint = basePosition.y;
        for (int i = 0; i < columns.Count; i++)
            highestPoint = Mathf.Max(
                highestPoint, columns[i].Origin.y + columns[i].Height);
        return highestPoint;
    }

    void StopAllSmoke()
    {
        ParticleSystem[] particleSystems = GetComponentsInChildren<ParticleSystem>();
        for (int i = 0; i < particleSystems.Length; i++)
        {
            particleSystems[i].Stop(
                true, ParticleSystemStopBehavior.StopEmittingAndClear);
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

        Gizmos.color = new Color(0.35f, 0.35f, 0.35f, 0.35f);
        for (int i = 0; i < ceilingLayers.Count; i++)
        {
            CeilingLayer layer = ceilingLayers[i];
            Gizmos.DrawWireSphere(layer.Position, layer.Radius);
        }
    }
}
