using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

public static class MultiplayerDebugBuild
{
    const string OutputArgumentPrefix = "-lan-debug-build-output=";

    public static void Build()
    {
        string outputPath = GetOutputPath(Environment.GetCommandLineArgs());
        string outputDirectory = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrEmpty(outputDirectory))
        {
            throw new InvalidOperationException("The multiplayer debug build path has no directory.");
        }
        Directory.CreateDirectory(outputDirectory);

        var options = new BuildPlayerOptions
        {
            scenes = new[]
            {
                "Assets/Scenes/Title.unity",
                "Assets/Scenes/Game.unity"
            },
            locationPathName = outputPath,
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.Development | BuildOptions.AllowDebugging
        };

        Debug.Log("[LAN_BUILD_DEBUG] BUILD_BEGIN output=" + outputPath);
        BuildReport report = BuildPipeline.BuildPlayer(options);
        BuildSummary summary = report.summary;
        Debug.Log("[LAN_BUILD_DEBUG] BUILD_RESULT result=" + summary.result +
                  " errors=" + summary.totalErrors +
                  " warnings=" + summary.totalWarnings +
                  " size=" + summary.totalSize);
        if (summary.result != BuildResult.Succeeded)
        {
            throw new InvalidOperationException(
                "Multiplayer debug build failed: " + summary.result +
                " (errors=" + summary.totalErrors + ")");
        }
    }

    static string GetOutputPath(string[] arguments)
    {
        for (int i = 0; i < arguments.Length; i++)
        {
            string argument = arguments[i] ?? string.Empty;
            if (argument.StartsWith(OutputArgumentPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string requested = argument.Substring(OutputArgumentPrefix.Length).Trim('"');
                if (!string.IsNullOrWhiteSpace(requested))
                {
                    return Path.GetFullPath(requested);
                }
            }
        }

        string projectRoot = Directory.GetParent(Application.dataPath).FullName;
        return Path.Combine(
            projectRoot,
            "Builds",
            "MultiplayerDebug",
            "VRTrainingMultiplayerDebug.exe");
    }
}
