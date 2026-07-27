using UnityEngine;
using UnityEngine.AI;

public class FireExtinguishable : MonoBehaviour
{
    public float requiredSprayTime = 0.15f;
    public bool disableWholeObject = false;
    public bool disableColliders = true;
    public float minimumScaleRate = 0.1f;
    [Tooltip("炎ルートの最大スケールがこの大きさ以下になると消火完了")]
    public float extinguishedSizeThreshold = 0.1f;
    [Tooltip("デバッグ用。消火不能化を無視し、消火器1本（30秒）以内で必ず消火する")]
    public bool absolutelyExtinguishable = false;
    [Tooltip("絶対消火可能時に必要な最大連続噴射時間")]
    public float guaranteedExtinguishTime = 25f;

    Vector3 initialScale;
    float sprayedTime;
    bool extinguished;
    bool unextinguishable;

    public bool IsExtinguished => extinguished;
    public bool IsUnextinguishable => unextinguishable;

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
        if (extinguished || (unextinguishable && !absolutelyExtinguishable))
        {
            return;
        }

        sprayedTime += Time.deltaTime;
        float currentSize = UpdateScale();

        if (currentSize <= Mathf.Max(extinguishedSizeThreshold, 0.001f))
        {
            ExtinguishNow();
        }
    }

    public void SetUnextinguishable()
    {
        if (absolutelyExtinguishable)
        {
            return;
        }
        if (unextinguishable || extinguished)
        {
            return;
        }

        unextinguishable = true;
        Debug.Log($"{gameObject.name}は消火不能になりました", this);
    }

    float UpdateScale()
    {
        float duration = absolutelyExtinguishable
            ? Mathf.Min(requiredSprayTime, Mathf.Max(guaranteedExtinguishTime, 0.001f))
            : requiredSprayTime;
        duration = Mathf.Max(duration, 0.001f);
        float progress = Mathf.Clamp01(sprayedTime / duration);
        float initialMaxSize = Mathf.Max(
            Mathf.Abs(initialScale.x),
            Mathf.Abs(initialScale.y),
            Mathf.Abs(initialScale.z),
            0.001f);
        float thresholdRate = Mathf.Max(extinguishedSizeThreshold, 0.001f) / initialMaxSize;
        float finalScaleRate = Mathf.Min(minimumScaleRate, thresholdRate);
        float scaleRate = Mathf.Lerp(1f, finalScaleRate, progress);
        transform.localScale = initialScale * scaleRate;
        return initialMaxSize * scaleRate;
    }

    void ExtinguishNow()
    {
        extinguished = true;
        float initialMaxSize = Mathf.Max(
            Mathf.Abs(initialScale.x),
            Mathf.Abs(initialScale.y),
            Mathf.Abs(initialScale.z),
            0.001f);
        float finalScaleRate = Mathf.Min(
            minimumScaleRate,
            Mathf.Max(extinguishedSizeThreshold, 0.001f) / initialMaxSize);
        transform.localScale = initialScale * finalScaleRate;
        Debug.Log("炎が消えました", this);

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
}
