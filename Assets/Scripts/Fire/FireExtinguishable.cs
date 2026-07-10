using UnityEngine;

public class FireExtinguishable : MonoBehaviour
{
    public float requiredSprayTime = 0.3f;
    public bool disableWholeObject = false;
    public bool disableColliders = true;

    float sprayedTime;
    bool extinguished;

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
        if (extinguished)
        {
            return;
        }

        sprayedTime += Time.deltaTime;

        if (sprayedTime >= requiredSprayTime)
        {
            ExtinguishNow();
        }
    }

    void ExtinguishNow()
    {
        extinguished = true;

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

        if (disableWholeObject)
        {
            gameObject.SetActive(false);
        }
    }
}
