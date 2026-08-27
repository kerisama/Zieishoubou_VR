using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace VRTraining.MVP.Editor
{
    public static class MvpBuildTools
    {
        public const string ScenePath =
            "Assets/Scenes/SampleScene/VRTrainingMVP.unity";
        public const string ScoreCriteriaPath =
            "Assets/Resources/ScoreCriteria/S01ScoreCriteria.asset";

        [InitializeOnLoadMethod]
        static void EnsureDefaultAssetsAfterReload()
        {
            EnsureScoreCriteriaAsset();
        }

        [MenuItem("VR Training MVP/Create Prototype Scene")]
        public static void CreatePrototypeScene()
        {
            EnsureScoreCriteriaAsset();
            string sceneDirectory = Path.GetDirectoryName(ScenePath);
            if (!string.IsNullOrEmpty(sceneDirectory))
            {
                Directory.CreateDirectory(sceneDirectory);
            }
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var root = new GameObject("VRTrainingMVP");
            root.AddComponent<TrainingPrototypeController>();
            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene, ScenePath))
            {
                throw new InvalidOperationException("Failed to save prototype scene: " + ScenePath);
            }

            EnsureSceneInBuildSettings(ScenePath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("Created PC prototype scene: " + ScenePath);
        }

        static void EnsureSceneInBuildSettings(string scenePath)
        {
            var scenes = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            for (int i = 0; i < scenes.Count; i++)
            {
                if (!string.Equals(scenes[i].path, scenePath, StringComparison.Ordinal))
                {
                    continue;
                }

                scenes[i] = new EditorBuildSettingsScene(scenePath, true);
                EditorBuildSettings.scenes = scenes.ToArray();
                return;
            }

            scenes.Add(new EditorBuildSettingsScene(scenePath, true));
            EditorBuildSettings.scenes = scenes.ToArray();
        }

        static void EnsureScoreCriteriaAsset()
        {
            if (AssetDatabase.LoadAssetAtPath<ScoreCriteria>(ScoreCriteriaPath) != null)
            {
                return;
            }

            string directory = Path.GetDirectoryName(ScoreCriteriaPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var criteria = ScriptableObject.CreateInstance<ScoreCriteria>();
            AssetDatabase.CreateAsset(criteria, ScoreCriteriaPath);
            AssetDatabase.SaveAssets();
        }

        [MenuItem("VR Training MVP/Build Windows Prototype")]
        public static void CreateAndBuildWindows()
        {
            CreatePrototypeScene();

            PlayerSettings.companyName = "Tokyo Denki University IoE M2M Lab";
            PlayerSettings.productName = "VR Training System MVP";
            PlayerSettings.defaultScreenWidth = 1600;
            PlayerSettings.defaultScreenHeight = 900;
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.resizableWindow = true;
            PlayerSettings.runInBackground = true;

            string buildDirectory = Path.GetFullPath(Path.Combine("Builds", "VRTrainingMVP_Windows"));
            Directory.CreateDirectory(buildDirectory);
            string executablePath = Path.Combine(buildDirectory, "VRTrainingMVP.exe");
            var options = new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = executablePath,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.Development
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            if (report.summary.result != BuildResult.Succeeded)
            {
                throw new InvalidOperationException(
                    "Windows prototype build failed: " + report.summary.result +
                    " (errors=" + report.summary.totalErrors + ")");
            }

            Debug.Log(
                "Windows prototype build completed: " + executablePath +
                " (size=" + report.summary.totalSize + " bytes)");
        }
    }
}
