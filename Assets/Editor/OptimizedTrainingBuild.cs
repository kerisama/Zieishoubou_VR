using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.XR.Management;
using UnityEngine;
using UnityEngine.XR.Management;

public static class OptimizedTrainingBuild
{
    static readonly string[] Scenes =
    {
        "Assets/Scenes/Title.unity",
        "Assets/Scenes/Game.unity"
    };

    public static void BuildPc()
    {
        if (!EditorUserBuildSettings.SwitchActiveBuildTarget(
                BuildTargetGroup.Standalone,
                BuildTarget.StandaloneWindows64))
        {
            throw new InvalidOperationException("Failed to switch the active build target to Windows.");
        }

        int restoreQualityLevel = QualitySettings.GetQualityLevel();
        SelectQuality("PC");
        string outputPath = GetOutputPath(
            "-pc-build-output=",
            "PC",
            "VRTrainingPC.exe");

        XRGeneralSettings standaloneXr =
            XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(
                BuildTargetGroup.Standalone);
        bool restoreXrInitialization = standaloneXr != null && standaloneXr.InitManagerOnStart;
        try
        {
            if (standaloneXr != null)
            {
                standaloneXr.InitManagerOnStart = false;
                EditorUtility.SetDirty(standaloneXr);
            }

            AssetDatabase.SaveAssets();
            Build(outputPath, BuildTarget.StandaloneWindows64, "PC");
        }
        finally
        {
            QualitySettings.SetQualityLevel(restoreQualityLevel, true);
            if (standaloneXr != null)
            {
                standaloneXr.InitManagerOnStart = restoreXrInitialization;
                EditorUtility.SetDirty(standaloneXr);
            }

            AssetDatabase.SaveAssets();
        }
    }

    public static void BuildQuest()
    {
        if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android &&
            !EditorUserBuildSettings.SwitchActiveBuildTarget(
                BuildTargetGroup.Android,
                BuildTarget.Android))
        {
            throw new InvalidOperationException("Failed to switch the active build target to Android.");
        }

        int restoreQualityLevel = QualitySettings.GetQualityLevel();
        try
        {
            // 実機では QuestQualitySelector が機種ごとに Quest3_High / Quest2_Low を選ぶ。ここは軽い方を既定にする。
            SelectQuality("Quest2_Low", "Mobile");
            EditorUserBuildSettings.buildAppBundle = false;
            EditorUserBuildSettings.exportAsGoogleAndroidProject = false;
            QuestOpenXRFeatureGuard.EnsureAndroidFeaturesEnabled();
            AssetDatabase.SaveAssets();

            string outputPath = GetOutputPath(
                "-quest-build-output=",
                "Quest",
                "VRTrainingQuest.apk");
            Build(outputPath, BuildTarget.Android, "QUEST");
        }
        finally
        {
            QualitySettings.SetQualityLevel(restoreQualityLevel, true);
            AssetDatabase.SaveAssets();
        }
    }

    static void Build(string outputPath, BuildTarget target, string label)
    {
        string outputDirectory = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrEmpty(outputDirectory))
        {
            throw new InvalidOperationException(label + " build path has no directory.");
        }

        Directory.CreateDirectory(outputDirectory);
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        Debug.Log("[OPTIMIZED_BUILD] BUILD_BEGIN target=" + label + " output=" + outputPath);
        BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = Scenes,
            locationPathName = outputPath,
            target = target,
            options = BuildOptions.None
        });
        BuildSummary summary = report.summary;
        Debug.Log("[OPTIMIZED_BUILD] BUILD_RESULT target=" + label +
                  " result=" + summary.result +
                  " errors=" + summary.totalErrors +
                  " warnings=" + summary.totalWarnings +
                  " size=" + summary.totalSize);
        if (summary.result != BuildResult.Succeeded)
        {
            throw new InvalidOperationException(
                label + " build failed: " + summary.result +
                " (errors=" + summary.totalErrors + ")");
        }
    }

    static void SelectQuality(params string[] preferredNames)
    {
        string[] qualityNames = QualitySettings.names;
        for (int preferredIndex = 0; preferredIndex < preferredNames.Length; preferredIndex++)
        {
            for (int qualityIndex = 0; qualityIndex < qualityNames.Length; qualityIndex++)
            {
                if (string.Equals(
                        qualityNames[qualityIndex],
                        preferredNames[preferredIndex],
                        StringComparison.OrdinalIgnoreCase))
                {
                    QualitySettings.SetQualityLevel(qualityIndex, true);
                    return;
                }
            }
        }

        throw new InvalidOperationException(
            "Required quality level is missing: " + string.Join(", ", preferredNames));
    }

    static string GetOutputPath(string argumentPrefix, string directory, string fileName)
    {
        string[] arguments = Environment.GetCommandLineArgs();
        for (int i = 0; i < arguments.Length; i++)
        {
            string argument = arguments[i] ?? string.Empty;
            if (!argument.StartsWith(argumentPrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string requested = argument.Substring(argumentPrefix.Length).Trim('"');
            if (!string.IsNullOrWhiteSpace(requested))
            {
                return Path.GetFullPath(requested);
            }
        }

        string projectRoot = Directory.GetParent(Application.dataPath).FullName;
        return Path.Combine(projectRoot, "Builds", directory, fileName);
    }
}
