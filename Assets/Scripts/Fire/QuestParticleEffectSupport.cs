using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

public static class QuestParticleEffectSupport
{
    const string QuestParticleShader = "Universal Render Pipeline/Particles/Unlit";
    static readonly Dictionary<Material, Material> LightweightMaterials =
        new Dictionary<Material, Material>();
    static readonly HashSet<GameObject> ConfiguredRoots = new HashSet<GameObject>();
    static bool missingShaderLogged;

    public static void ConfigureFire(GameObject root)
    {
        if (Application.platform != RuntimePlatform.Android)
        {
            return;
        }

        QuestEffectCatalog catalog = QuestEffectCatalog.Load();
        Configure(
            root,
            catalog != null ? catalog.fireMaterial : null,
            0.6f,
            192);
    }

    public static void ConfigureSmoke(GameObject root, bool groundFog)
    {
        if (Application.platform != RuntimePlatform.Android)
        {
            return;
        }

        QuestEffectCatalog catalog = QuestEffectCatalog.Load();
        Material fallback = null;
        if (catalog != null)
        {
            fallback = groundFog ? catalog.groundFogMaterial : catalog.smokeMaterial;
        }

        Configure(root, fallback, 1f, groundFog ? 96 : 128);
    }

    public static void EnsurePlaying(GameObject root)
    {
        if (Application.platform != RuntimePlatform.Android || root == null)
        {
            return;
        }

        ParticleSystem[] particles = root.GetComponentsInChildren<ParticleSystem>(true);
        for (int i = 0; i < particles.Length; i++)
        {
            ParticleSystem particle = particles[i];
            if (particle != null && particle.gameObject.activeInHierarchy && !particle.isPlaying)
            {
                particle.Play(true);
            }
        }
    }

    static void Configure(
        GameObject root,
        Material fallbackMaterial,
        float emissionScale,
        int maximumParticles)
    {
        if (Application.platform != RuntimePlatform.Android || root == null ||
            !ConfiguredRoots.Add(root))
        {
            return;
        }

        Shader unlitShader = Shader.Find(QuestParticleShader);
        if (unlitShader == null && !missingShaderLogged)
        {
            missingShaderLogged = true;
            Debug.LogError("Quest particle shader was not included in the build: " +
                           QuestParticleShader);
        }

        ParticleSystem[] particles = root.GetComponentsInChildren<ParticleSystem>(true);
        for (int i = 0; i < particles.Length; i++)
        {
            ParticleSystem particle = particles[i];
            if (particle == null)
            {
                continue;
            }

            ParticleSystem.MainModule main = particle.main;
            main.prewarm = false;
            main.playOnAwake = true;
            main.maxParticles = Mathf.Min(main.maxParticles, maximumParticles);

            if (emissionScale < 1f)
            {
                ParticleSystem.EmissionModule emission = particle.emission;
                emission.rateOverTimeMultiplier *= emissionScale;
                emission.rateOverDistanceMultiplier *= emissionScale;
            }

            ParticleSystem.CollisionModule collision = particle.collision;
            if (collision.enabled)
            {
                collision.enabled = false;
            }

            ParticleSystem.NoiseModule noise = particle.noise;
            if (noise.enabled)
            {
                noise.quality = ParticleSystemNoiseQuality.Low;
                noise.frequency = Mathf.Min(noise.frequency, 0.35f);
            }

            ParticleSystem.LightsModule lights = particle.lights;
            if (lights.enabled)
            {
                lights.enabled = false;
            }

            ParticleSystem.TrailModule trails = particle.trails;
            if (trails.enabled)
            {
                trails.enabled = false;
            }
        }

        ParticleSystemRenderer[] renderers =
            root.GetComponentsInChildren<ParticleSystemRenderer>(true);
        for (int i = 0; i < renderers.Length; i++)
        {
            ParticleSystemRenderer renderer = renderers[i];
            if (renderer == null)
            {
                continue;
            }

            renderer.enabled = true;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;

            Material source = renderer.sharedMaterial != null
                ? renderer.sharedMaterial
                : fallbackMaterial;
            if (source != null)
            {
                renderer.sharedMaterial = GetLightweightMaterial(source, unlitShader);
            }
        }

        EnsurePlaying(root);
    }

    static Material GetLightweightMaterial(Material source, Shader unlitShader)
    {
        if (LightweightMaterials.TryGetValue(source, out Material cached) && cached != null)
        {
            return cached;
        }

        var material = new Material(source)
        {
            name = source.name + " (Quest Lightweight)",
            hideFlags = HideFlags.DontSave
        };
        if (unlitShader != null)
        {
            material.shader = unlitShader;
        }

        material.DisableKeyword("_SOFTPARTICLES_ON");
        material.DisableKeyword("_NORMALMAP");
        material.DisableKeyword("_DISTORTION_ON");
        material.DisableKeyword("_FLIPBOOKBLENDING_ON");
        SetFloatIfPresent(material, "_SoftParticlesEnabled", 0f);
        SetFloatIfPresent(material, "_DistortionEnabled", 0f);
        SetFloatIfPresent(material, "_LightingEnabled", 0f);
        SetFloatIfPresent(material, "_FlipbookBlending", 0f);
        LightweightMaterials[source] = material;
        return material;
    }

    static void SetFloatIfPresent(Material material, string propertyName, float value)
    {
        if (material.HasProperty(propertyName))
        {
            material.SetFloat(propertyName, value);
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        LightweightMaterials.Clear();
        ConfiguredRoots.Clear();
        missingShaderLogged = false;
    }
}
