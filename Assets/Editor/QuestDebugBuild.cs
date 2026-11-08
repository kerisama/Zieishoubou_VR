using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

public static class QuestDebugBuild
{
    const string OutputArgumentPrefix = "-quest-debug-build-output=";

    public static void Build()
    {
        string outputPath = GetOutputPath(Environment.GetCommandLineArgs());
        string outputDirectory = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrEmpty(outputDirectory))
        {
            throw new InvalidOperationException("The Quest debug build path has no directory.");
        }

        Directory.CreateDirectory(outputDirectory);
        EditorUserBuildSettings.buildAppBundle = false;
        EditorUserBuildSettings.exportAsGoogleAndroidProject = false;

        // ビルド中のガードでも有効にするが、ここで保存して直した設定をプロジェクトに残す。
        QuestOpenXRFeatureGuard.EnsureAndroidFeaturesEnabled();
        AssetDatabase.SaveAssets();

        var options = new BuildPlayerOptions
        {
            scenes = new[]
            {
                "Assets/Scenes/Title.unity",
                "Assets/Scenes/Game.unity"
            },
            locationPathName = outputPath,
            target = BuildTarget.Android,
            options = BuildOptions.Development | BuildOptions.AllowDebugging
        };

        Debug.Log("[QUEST_DEBUG_BUILD] BUILD_BEGIN output=" + outputPath);
        BuildReport report = BuildPipeline.BuildPlayer(options);
        BuildSummary summary = report.summary;
        Debug.Log("[QUEST_DEBUG_BUILD] BUILD_RESULT result=" + summary.result +
                  " errors=" + summary.totalErrors +
                  " warnings=" + summary.totalWarnings +
                  " size=" + summary.totalSize);

        if (summary.result != BuildResult.Succeeded)
        {
            throw new InvalidOperationException(
                "Quest debug build failed: " + summary.result +
                " (errors=" + summary.totalErrors + ")");
        }
    }

    static string GetOutputPath(string[] arguments)
    {
        foreach (string rawArgument in arguments)
        {
            string argument = rawArgument ?? string.Empty;
            if (!argument.StartsWith(OutputArgumentPrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string requested = argument.Substring(OutputArgumentPrefix.Length).Trim('"');
            if (!string.IsNullOrWhiteSpace(requested))
            {
                return Path.GetFullPath(requested);
            }
        }

        string projectRoot = Directory.GetParent(Application.dataPath).FullName;
        return Path.Combine(projectRoot, "Builds", "QuestDebug", "VRTrainingQuestDebug.apk");
    }
}
