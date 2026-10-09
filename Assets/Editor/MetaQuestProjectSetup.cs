using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEditor.XR.OpenXR.Features;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;
using UnityEngine.XR.OpenXR.Features.Interactions;
using UnityEngine.XR.OpenXR.Features.MetaQuestSupport;

/// <summary>
/// Creates the serialized XR loader/settings assets required for an Android Meta Quest build.
/// It is intentionally idempotent so package resolution or a domain reload can safely retry it.
/// </summary>
public static class MetaQuestProjectSetup
{
    const string XrFolder = "Assets/XR";
    const string GeneralSettingsPath = XrFolder + "/XRGeneralSettingsPerBuildTarget.asset";
    const string OpenXrLoaderType = "UnityEngine.XR.OpenXR.OpenXRLoader";

    [MenuItem("Tools/Meta Quest/Configure Project")]
    public static void ConfigureProject()
    {
        try
        {
            EnsureFolders();
            ConfigureAndroidPlayer();
            ConfigureXrManagement();
            ConfigureOpenXrFeatures();
            AssetDatabase.SaveAssets();
            Debug.Log("Meta Quest project setup completed: Android + OpenXR + Quest controllers.");
        }
        catch (Exception exception)
        {
            Debug.LogError("Meta Quest project setup failed: " + exception);
        }
    }

    static void EnsureFolders()
    {
        if (!AssetDatabase.IsValidFolder(XrFolder))
        {
            AssetDatabase.CreateFolder("Assets", "XR");
        }
    }

    static void ConfigureAndroidPlayer()
    {
        PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel29;
        PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevelAuto;
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        PlayerSettings.Android.applicationEntry = AndroidApplicationEntry.GameActivity;
        PlayerSettings.SetScriptingBackend(
            NamedBuildTarget.Android,
            ScriptingImplementation.IL2CPP);

        if (string.IsNullOrWhiteSpace(
                PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android)))
        {
            PlayerSettings.SetApplicationIdentifier(
                NamedBuildTarget.Android,
                "com.vrtraining.fireevacuation");
        }

        PlayerSettings.colorSpace = ColorSpace.Linear;
        PlayerSettings.SetGraphicsAPIs(
            BuildTarget.Android,
            new[] { GraphicsDeviceType.Vulkan, GraphicsDeviceType.OpenGLES3 });
    }

    static void ConfigureXrManagement()
    {
        XRGeneralSettingsPerBuildTarget perTarget = null;
        EditorBuildSettings.TryGetConfigObject(XRGeneralSettings.settingsKey, out perTarget);
        if (perTarget == null)
        {
            perTarget = AssetDatabase.LoadAssetAtPath<XRGeneralSettingsPerBuildTarget>(
                GeneralSettingsPath);
        }
        if (perTarget == null)
        {
            perTarget = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
            perTarget.name = "XRGeneralSettingsPerBuildTarget";
            AssetDatabase.CreateAsset(perTarget, GeneralSettingsPath);
        }

        EditorBuildSettings.AddConfigObject(
            XRGeneralSettings.settingsKey,
            perTarget,
            true);

        if (!perTarget.HasSettingsForBuildTarget(BuildTargetGroup.Android))
        {
            perTarget.CreateDefaultSettingsForBuildTarget(BuildTargetGroup.Android);
        }
        if (!perTarget.HasManagerSettingsForBuildTarget(BuildTargetGroup.Android))
        {
            perTarget.CreateDefaultManagerSettingsForBuildTarget(BuildTargetGroup.Android);
        }

        XRGeneralSettings general = perTarget.SettingsForBuildTarget(BuildTargetGroup.Android);
        general.InitManagerOnStart = true;
        XRManagerSettings manager = general.Manager;
        if (!XRPackageMetadataStore.IsLoaderAssigned(
                OpenXrLoaderType,
                BuildTargetGroup.Android))
        {
            XRPackageMetadataStore.AssignLoader(
                manager,
                OpenXrLoaderType,
                BuildTargetGroup.Android);
        }

        EditorUtility.SetDirty(general);
        EditorUtility.SetDirty(manager);
        EditorUtility.SetDirty(perTarget);
    }

    static void ConfigureOpenXrFeatures()
    {
        FeatureHelpers.RefreshFeatures(BuildTargetGroup.Android);
        OpenXRSettings settings = OpenXRSettings.GetSettingsForBuildTargetGroup(
            BuildTargetGroup.Android);
        if (settings == null)
        {
            throw new InvalidOperationException("Android OpenXR settings could not be created.");
        }

        EnableFeature(
            settings.GetFeature<MetaQuestFeature>(),
            MetaQuestFeature.featureId);
        EnableFeature(
            settings.GetFeature<OculusTouchControllerProfile>(),
            OculusTouchControllerProfile.featureId);

        // Enable the Meta lifecycle hook and newer controller profiles when the
        // installed packages provide those feature types.
        string[] optionalFeatures =
        {
            "OpenXRLifeCycleFeature",
            "MetaQuestTouchPlusControllerProfile",
            "MetaQuestTouchProControllerProfile"
        };
        foreach (OpenXRFeature feature in settings.GetFeatures())
        {
            if (feature != null && optionalFeatures.Contains(feature.GetType().Name))
            {
                feature.enabled = true;
                EditorUtility.SetDirty(feature);
            }
        }

        settings.renderMode = OpenXRSettings.RenderMode.SinglePassInstanced;
        settings.latencyOptimization =
            OpenXRSettings.LatencyOptimization.PrioritizeInputPolling;
        EditorUtility.SetDirty(settings);
    }

    static void EnableFeature(OpenXRFeature feature, string featureId)
    {
        if (feature == null)
        {
            throw new InvalidOperationException(
                "Required OpenXR feature was not found: " + featureId);
        }

        feature.enabled = true;
        EditorUtility.SetDirty(feature);
    }
}
