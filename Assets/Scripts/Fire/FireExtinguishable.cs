using UnityEngine;
using UnityEngine.AI;

public class FireExtinguishable : MonoBehaviour
{
    public float requiredSprayTime = 0.15f;
    public bool disableWholeObject = false;
    public bool disableColliders = true;
    public float minimumScaleRate = 0.1f;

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
        if (extinguished || unextinguishable)
        {
            return;
        }

        sprayedTime += Time.deltaTime;
        float currentScaleRate = UpdateScale();

        if (currentScaleRate <= minimumScaleRate)
        {
            ExtinguishNow();
        }
    }

    public void SetUnextinguishable()
    {
        if (unextinguishable || extinguished)
        {
            return;
        }

        unextinguishable = true;
        Debug.Log($"{gameObject.name}は消火不能になりました", this);
    }

    float UpdateScale()
    {
        float duration = Mathf.Max(requiredSprayTime, 0.001f);
        float progress = Mathf.Clamp01(sprayedTime / duration);
        float scaleRate = Mathf.Lerp(1f, minimumScaleRate, progress);
        transform.localScale = initialScale * scaleRate;
        return scaleRate;
    }

    void ExtinguishNow()
    {
        extinguished = true;
        transform.localScale = initialScale * minimumScaleRate;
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
