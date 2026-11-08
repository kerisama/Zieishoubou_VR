using System;
using UnityEngine;
using UnityEngine.AI;

[Flags]
public enum FireUnextinguishableReason
{
    None = 0,
    BurningAreaReachedLimit = 1 << 0,
    FlameReachedCeiling = 1 << 1,
    OtherSafetyCondition = 1 << 2
}

public class FireExtinguishable : MonoBehaviour
{
    [Header("消火")]
    [Min(0.001f)] public float requiredSprayTime = 0.15f;
    public bool disableWholeObject;
    public bool disableColliders = true;
    [Range(0f, 1f)] public float minimumScaleRate = 0.1f;
    [Tooltip("炎ルートの最大ローカルスケールがこの値以下になると消火完了です。")]
    [Min(0.001f)] public float extinguishedSizeThreshold = 0.1f;

    Vector3 initialScale;
    float sprayedTime;
    bool extinguished;

    public bool IsExtinguished => extinguished;
    public float SprayedTime => sprayedTime;
    public float SprayProgress => Mathf.Clamp01(
        sprayedTime / Mathf.Max(requiredSprayTime, 0.001f));
    public bool CanBeExtinguished => !extinguished && !IsUnextinguishable;
    public bool IsUnextinguishable => UnextinguishableReasons != FireUnextinguishableReason.None;
    public FireUnextinguishableReason UnextinguishableReasons { get; private set; }

    void Awake()
    {
        initialScale = transform.localScale;
    }

    public void Extinguish()
    {
        ReceiveExtinguisherSpray();
    }

    public void TakeExtinguisherHit()
    {
        ReceiveExtinguisherSpray();
    }

    public void ReceiveExtinguisherSpray()
    {
        ReceiveExtinguisherSpray(Time.deltaTime);
    }

    public void ReceiveExtinguisherSpray(float sprayDeltaTime)
    {
        if (!CanBeExtinguished)
        {
            return;
        }

        sprayedTime += Mathf.Max(0f, sprayDeltaTime);
        float currentSize = UpdateScale();

        if (currentSize <= Mathf.Max(extinguishedSizeThreshold, 0.001f))
        {
            ExtinguishNow();
        }
    }

    public void SetUnextinguishable()
    {
        SetUnextinguishable(FireUnextinguishableReason.OtherSafetyCondition);
    }

    public void SetUnextinguishable(FireUnextinguishableReason reason)
    {
        if (extinguished)
        {
            return;
        }

        if (reason == FireUnextinguishableReason.None)
        {
            reason = FireUnextinguishableReason.OtherSafetyCondition;
        }

        FireUnextinguishableReason previousReasons = UnextinguishableReasons;
        UnextinguishableReasons |= reason;
        if (previousReasons == FireUnextinguishableReason.None)
        {
            Debug.Log($"{gameObject.name} は安全条件を超えたため消火できません。", this);
        }
    }

    /// <summary>
    /// Hostが確定した火災状態をSlave側へ反映する。
    /// TCP上で順序保証されたスナップショットからのみ呼び出す。
    /// </summary>
    public void ApplyNetworkState(
        float authoritativeSprayedTime,
        bool authoritativeExtinguished,
        FireUnextinguishableReason authoritativeReasons)
    {
        if (extinguished)
        {
            return;
        }

        float clampedSprayedTime = Mathf.Clamp(
            authoritativeSprayedTime,
            0f,
            Mathf.Max(requiredSprayTime, 0.001f));
        // スナップショットは状態が変わらなくても定期的に届く。炎の Transform には煙などの
        // 子オブジェクトがぶら下がっているので、放射量が変わったときだけ拡大率を書き換える。
        bool sprayChanged = clampedSprayedTime != sprayedTime;
        sprayedTime = clampedSprayedTime;
        UnextinguishableReasons = authoritativeReasons;
        if (sprayChanged)
        {
            UpdateScale();
        }

        if (authoritativeExtinguished)
        {
            ExtinguishNow();
        }
    }

    float UpdateScale()
    {
        float duration = Mathf.Max(requiredSprayTime, 0.001f);
        float progress = Mathf.Clamp01(sprayedTime / duration);
        float initialMaxSize = GetMaximumAxis(initialScale);
        float thresholdRate = Mathf.Max(extinguishedSizeThreshold, 0.001f) / initialMaxSize;
        float finalScaleRate = Mathf.Min(minimumScaleRate, thresholdRate);
        float scaleRate = Mathf.Lerp(1f, finalScaleRate, progress);
        transform.localScale = initialScale * scaleRate;
        return initialMaxSize * scaleRate;
    }

    void ExtinguishNow()
    {
        if (extinguished)
        {
            return;
        }

        extinguished = true;
        float finalScaleRate = Mathf.Min(
            minimumScaleRate,
            Mathf.Max(extinguishedSizeThreshold, 0.001f) / GetMaximumAxis(initialScale));
        transform.localScale = initialScale * finalScaleRate;
        Debug.Log("炎が消えました。", this);

        ParticleSystem[] particles = GetComponentsInChildren<ParticleSystem>();
        foreach (ParticleSystem particle in particles)
        {
            particle.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        Renderer[] renderers = GetComponentsInChildren<Renderer>();
        foreach (Renderer item in renderers)
        {
            item.enabled = false;
        }

        if (disableColliders)
        {
            Collider[] colliders = GetComponentsInChildren<Collider>();
            foreach (Collider item in colliders)
            {
                item.enabled = false;
            }
        }

        NavMeshObstacle[] obstacles = GetComponentsInChildren<NavMeshObstacle>();
        foreach (NavMeshObstacle obstacle in obstacles)
        {
            obstacle.enabled = false;
        }

        if (disableWholeObject)
        {
            gameObject.SetActive(false);
        }
    }

    static float GetMaximumAxis(Vector3 value)
    {
        return Mathf.Max(
            Mathf.Abs(value.x),
            Mathf.Abs(value.y),
            Mathf.Abs(value.z),
            0.001f);
    }
}
