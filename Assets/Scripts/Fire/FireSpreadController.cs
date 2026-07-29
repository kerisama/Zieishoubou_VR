using UnityEngine;
using UnityEngine.AI;

[RequireComponent(typeof(FireExtinguishable))]
public class FireSpreadController : MonoBehaviour
{
    [Header("燃焼拡大")]
    public float spreadInterval = 5f;
    public float initialRadius = 0.5f;
    public float radiusGrowthPerStep = 0.35f;
    public float initialHeight = 1f;
    public float heightGrowthPerStep = 0.35f;

    [Header("天井による縦方向の延焼制限")]
    public bool stopVerticalAtCeiling = false;
    public LayerMask ceilingMask = ~0;
    [Min(0.01f)] public float ceilingClearance = 0.05f;

    [Header("通行禁止")]
    public float blockedMargin = 2f;

    [Header("消火不能条件")]
    public float unextinguishableArea = 12f;
    public float unextinguishableHeight = 3f;

    public float CurrentRadius { get; private set; }
    public float CurrentHeight { get; private set; }
    public float CurrentArea => Mathf.PI * CurrentRadius * CurrentRadius;
    public bool IsUnextinguishable => extinguishable != null &&
                                      extinguishable.IsUnextinguishable;

    FireExtinguishable extinguishable;
    GameObject hazardVolume;
    BoxCollider hazardCollider;
    NavMeshObstacle hazardObstacle;
    ParticleSystem[] particles;
    float[] initialParticleSizes;
    float[] initialEmissionRates;
    float nextSpreadTime;
    readonly RaycastHit[] ceilingHits = new RaycastHit[32];

    void Awake()
    {
        extinguishable = GetComponent<FireExtinguishable>();
        CurrentRadius = Mathf.Max(initialRadius, 0.1f);
        CurrentHeight = Mathf.Max(initialHeight, 0.1f);

        DisableLegacyHazardComponents();
        CreateHazardVolume();
        CacheParticleSettings();
        UpdateHazardVolume();
        nextSpreadTime = Time.time + Mathf.Max(spreadInterval, 0.1f);
    }

    void Update()
    {
        if (extinguishable == null || extinguishable.IsExtinguished)
        {
            SetHazardEnabled(false);
            return;
        }

        UpdateHazardVolume();

        if (Time.time < nextSpreadTime)
        {
            return;
        }

        nextSpreadTime = Time.time + Mathf.Max(spreadInterval, 0.1f);
        Spread();
    }

    void Spread()
    {
        CurrentRadius += Mathf.Max(radiusGrowthPerStep, 0f);
        float proposedHeight = CurrentHeight + Mathf.Max(heightGrowthPerStep, 0f);
        CurrentHeight = GetCeilingLimitedHeight(proposedHeight);
        UpdateHazardVolume();
        UpdateParticleScale();

        if (CurrentArea >= unextinguishableArea ||
            CurrentHeight >= unextinguishableHeight)
        {
            extinguishable.SetUnextinguishable();
        }
    }

    float GetCeilingLimitedHeight(float proposedHeight)
    {
        if (!stopVerticalAtCeiling)
            return proposedHeight;

        float skin = Mathf.Max(ceilingClearance, 0.01f);
        Vector3 origin = transform.position + Vector3.up * skin;
        float rayDistance = Mathf.Max(0f, proposedHeight - skin);
        int hitCount = Physics.RaycastNonAlloc(
            origin, Vector3.up, ceilingHits, rayDistance, ceilingMask,
            QueryTriggerInteraction.Ignore);
        float limitedHeight = proposedHeight;

        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit hit = ceilingHits[i];
            if (hit.collider == null ||
                hit.collider == hazardCollider ||
                hit.collider.transform.IsChildOf(transform))
                continue;

            float availableHeight = Mathf.Max(0.1f, hit.distance);
            limitedHeight = Mathf.Min(limitedHeight, availableHeight);
        }

        return limitedHeight;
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

        hazardCollider = hazardVolume.AddComponent<BoxCollider>();
        hazardCollider.isTrigger = false;

        hazardObstacle = hazardVolume.AddComponent<NavMeshObstacle>();
        hazardObstacle.shape = NavMeshObstacleShape.Box;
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
        Vector3 size = new Vector3(blockedRadius * 2f, CurrentHeight, blockedRadius * 2f);
        Vector3 center = transform.position + Vector3.up * CurrentHeight * 0.5f;

        hazardVolume.transform.SetPositionAndRotation(center, Quaternion.identity);
        hazardVolume.transform.localScale = Vector3.one;
        hazardCollider.size = size;
        hazardCollider.center = Vector3.zero;
        hazardObstacle.size = size;
        hazardObstacle.center = Vector3.zero;
        SetHazardEnabled(true);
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
        float radiusScale = CurrentRadius / Mathf.Max(initialRadius, 0.1f);
        float heightScale = CurrentHeight / Mathf.Max(initialHeight, 0.1f);
        // 横方向の拡大で炎が天井を突き抜けて見えないよう、高さだけに連動させる。
        float visualScale = heightScale;

        for (int i = 0; i < particles.Length; i++)
        {
            if (particles[i] == null)
            {
                continue;
            }

            ParticleSystem.MainModule main = particles[i].main;
            ParticleSystem.EmissionModule emission = particles[i].emission;
            main.startSizeMultiplier = initialParticleSizes[i] * visualScale;
            emission.rateOverTimeMultiplier = initialEmissionRates[i] * radiusScale;
        }
    }

    void SetHazardEnabled(bool enabled)
    {
        if (hazardCollider != null)
        {
            hazardCollider.enabled = enabled;
        }

        if (hazardObstacle != null)
        {
            hazardObstacle.enabled = enabled;
        }
    }

    void OnDestroy()
    {
        if (hazardVolume != null)
        {
            Destroy(hazardVolume);
        }
    }
}
