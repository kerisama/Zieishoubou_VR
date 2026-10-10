using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Unity.XR.CoreUtils;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.PackageManager.UI;
using UnityEditor.SceneManagement;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEditor.XR.OpenXR;
using UnityEditor.XR.OpenXR.Features;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.XR.Interaction.Toolkit.Inputs;
using UnityEngine.XR.Interaction.Toolkit.Locomotion;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;
using UnityEngine.XR.OpenXR.Features.Interactions;
using UnityEngine.XR.OpenXR.Features.MetaQuestSupport;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

/// <summary>
/// Unity の VR テンプレート（XR Interaction Toolkit + OpenXR）と同じ構成にプロジェクトを設定する。
/// 対象は Meta Quest 2 / 3（Android 単体動作）と、Quest Link などの PC VR（Windows）。
/// 何度実行しても同じ結果になるので、パッケージ更新後などに再実行してよい。
/// </summary>
/// <remarks>
/// 初回はエディタ起動時（スクリプトのコンパイル後）に自動で一度だけ実行される。
/// 手動で実行する場合はメニュー「Tools/XR/Apply XR Template Settings」。
/// </remarks>
[InitializeOnLoad]
public static class XRTemplateProjectSetup
{
    const int SetupVersion = 4;
    const string MenuPath = "Tools/XR/Apply XR Template Settings";
    const string StateFilePath = "ProjectSettings/XRTemplateSetupVersion.txt";
    const string ResumeKey = "XRTemplateProjectSetup.ResumeAfterImport";
    // 設定内容を変えたときに同じエディタセッション内でも一度だけ再実行されるよう、バージョンを含める。
    const string AutoRunKey = "XRTemplateProjectSetup.AutoRunAttempted.v4";
    const string OpenXRPackageSettingsKey = "com.unity.xr.openxr.settings4";
    const string LogPrefix = "[XR Setup] ";

    const string XriPackageName = "com.unity.xr.interaction.toolkit";
    const string StarterAssetsSampleName = "Starter Assets";
    // XRI Starter Assets の「XR Origin (XR Rig).prefab」（サンプルの GUID はバージョン間で共通）
    const string StarterRigGuid = "f6336ac4ac8b4d34bc5072418cdc62a0";
    const string RigFolder = "Assets/XR/Resources";
    const string RigPrefabPath = RigFolder + "/" + VRRigUtility.RigResourceName + ".prefab";

    const string OpenXRLoaderType = "UnityEngine.XR.OpenXR.OpenXRLoader";
    const string DefaultAndroidApplicationId = "com.vrtraining.fireevacuation";
    static readonly string[] OpenXRScriptingDefines =
    {
        "USE_INPUT_SYSTEM_POSE_CONTROL",
        "USE_STICK_CONTROL_THUMBSTICKS"
    };
    static readonly Regex AndroidPackageNamePattern =
        new Regex(@"^[a-zA-Z][a-zA-Z0-9_]*(\.[a-zA-Z][a-zA-Z0-9_]*)+$");

    static XRTemplateProjectSetup()
    {
        EditorApplication.delayCall += AutoRun;
    }

    static void AutoRun()
    {
        if (Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
        {
            return;
        }

        bool resumeAfterImport = SessionState.GetBool(ResumeKey, false);
        if (!resumeAfterImport &&
            (ReadAppliedVersion() >= SetupVersion || SessionState.GetBool(AutoRunKey, false)))
        {
            return;
        }

        SessionState.SetBool(AutoRunKey, true);
        Apply();
    }

    [MenuItem(MenuPath)]
    public static void Apply()
    {
        SessionState.SetBool(ResumeKey, false);
        try
        {
            if (!EnsureStarterAssetsImported())
            {
                return;
            }

            ConfigureXRManagement(BuildTargetGroup.Standalone);
            ConfigureXRManagement(BuildTargetGroup.Android);
            ConfigurePlayerSettings();
            RegenerateOpenXRSettingsIfDuplicated();
            ConfigureOpenXR(BuildTargetGroup.Android);
            ConfigureOpenXR(BuildTargetGroup.Standalone);
            FixOpenXRValidationIssues(BuildTargetGroup.Android);
            FixOpenXRValidationIssues(BuildTargetGroup.Standalone);
            MarkOpenXRPackageSettingsDirty();
            CreateOrUpdateRigPrefab();
            AssetDatabase.SaveAssets();

            File.WriteAllText(StateFilePath, SetupVersion + "\n");
            Debug.Log(LogPrefix + "XR テンプレート構成の設定が完了しました（OpenXR: Android / Windows、" +
                      "XRI Starter Assets リグ: " + RigPrefabPath + "）。");
            LogRemainingValidationIssues(BuildTargetGroup.Android);
            LogRemainingValidationIssues(BuildTargetGroup.Standalone);
        }
        catch (Exception exception)
        {
            Debug.LogError(LogPrefix + "設定に失敗しました: " + exception);
        }
    }

    static int ReadAppliedVersion()
    {
        return File.Exists(StateFilePath) &&
               int.TryParse(File.ReadAllText(StateFilePath).Trim(), out int version)
            ? version
            : 0;
    }

    // ---- XRI Starter Assets -------------------------------------------------------------

    /// <summary>
    /// Starter Assets サンプルがなければインポートする。インポート直後はサンプルの
    /// スクリプトがまだコンパイルされていないので false を返し、コンパイル後に続きを実行する。
    /// </summary>
    static bool EnsureStarterAssetsImported()
    {
        if (FindStarterRigPrefab() != null)
        {
            return true;
        }

        PackageInfo package = PackageInfo.FindForAssetPath("Packages/" + XriPackageName);
        if (package == null)
        {
            throw new InvalidOperationException(
                "XR Interaction Toolkit がインストールされていません（Packages/manifest.json を確認してください）。");
        }

        Sample sample = Sample.FindByPackage(XriPackageName, package.version)
            .FirstOrDefault(candidate => candidate.displayName == StarterAssetsSampleName);
        if (string.IsNullOrEmpty(sample.displayName))
        {
            throw new InvalidOperationException(
                "XR Interaction Toolkit " + package.version + " に Starter Assets サンプルが見つかりません。");
        }

        SessionState.SetBool(ResumeKey, true);
        if (!sample.Import(Sample.ImportOptions.OverridePreviousImports))
        {
            SessionState.SetBool(ResumeKey, false);
            throw new InvalidOperationException("Starter Assets サンプルのインポートに失敗しました。");
        }

        Debug.Log(LogPrefix + "XRI Starter Assets " + package.version +
                  " をインポートしました。スクリプトのコンパイル後に設定を続行します。");
        EditorApplication.update += ResumeWhenImportCompiled;
        return false;
    }

    static void ResumeWhenImportCompiled()
    {
        // 通常はドメインリロード後に AutoRun から再開する。リロードが起きなかった場合の保険。
        if (EditorApplication.isCompiling || EditorApplication.isUpdating ||
            FindStarterRigPrefab() == null)
        {
            return;
        }

        EditorApplication.update -= ResumeWhenImportCompiled;
        if (SessionState.GetBool(ResumeKey, false))
        {
            Apply();
        }
    }

    static GameObject FindStarterRigPrefab()
    {
        string path = AssetDatabase.GUIDToAssetPath(StarterRigGuid);
        GameObject prefab = string.IsNullOrEmpty(path)
            ? null
            : AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (prefab != null && prefab.GetComponent<XROrigin>() != null)
        {
            return prefab;
        }

        if (!AssetDatabase.IsValidFolder("Assets/Samples"))
        {
            return null;
        }

        foreach (string guid in AssetDatabase.FindAssets("\"XR Origin (XR Rig)\" t:Prefab",
                     new[] { "Assets/Samples" }))
        {
            GameObject candidate =
                AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid));
            if (candidate != null && candidate.GetComponent<XROrigin>() != null)
            {
                return candidate;
            }
        }

        return null;
    }

    // ---- XR Plug-in Management ------------------------------------------------------------

    static void ConfigureXRManagement(BuildTargetGroup group)
    {
        if (!EditorBuildSettings.TryGetConfigObject(
                XRGeneralSettings.settingsKey,
                out XRGeneralSettingsPerBuildTarget perTarget) || perTarget == null)
        {
            throw new InvalidOperationException(
                "XR Plug-in Management の設定（Assets/XR/XRGeneralSettingsPerBuildTarget.asset）が見つかりません。");
        }

        if (!perTarget.HasSettingsForBuildTarget(group))
        {
            perTarget.CreateDefaultSettingsForBuildTarget(group);
        }

        if (!perTarget.HasManagerSettingsForBuildTarget(group))
        {
            perTarget.CreateDefaultManagerSettingsForBuildTarget(group);
        }

        XRGeneralSettings general = perTarget.SettingsForBuildTarget(group);
        general.InitManagerOnStart = true;
        XRManagerSettings manager = general.Manager;
        if (!XRPackageMetadataStore.IsLoaderAssigned(OpenXRLoaderType, group) &&
            !XRPackageMetadataStore.AssignLoader(manager, OpenXRLoaderType, group))
        {
            throw new InvalidOperationException("OpenXR ローダーを " + group + " に設定できませんでした。");
        }

        EditorUtility.SetDirty(general);
        EditorUtility.SetDirty(manager);
        EditorUtility.SetDirty(perTarget);
    }

    // ---- OpenXR -------------------------------------------------------------------------

    static void ConfigureOpenXR(BuildTargetGroup group)
    {
        FeatureHelpers.RefreshFeatures(group);
        OpenXRSettings settings = OpenXRSettings.GetSettingsForBuildTargetGroup(group);
        if (settings == null)
        {
            throw new InvalidOperationException("OpenXR の設定（" + group + "）が見つかりません。");
        }

        // テンプレートと同じく Quest のコントローラー（Touch / Touch Plus / Touch Pro）を有効にする。
        EnableFeature(settings.GetFeature<OculusTouchControllerProfile>());
        EnableFeature(settings.GetFeature<MetaQuestTouchPlusControllerProfile>());
        EnableFeature(settings.GetFeature<MetaQuestTouchProControllerProfile>());
        EnableFeatureByTypeName(settings, "DisplayUtilitiesFeature");

        if (group == BuildTargetGroup.Android)
        {
            EnableFeature(settings.GetFeature<MetaQuestFeature>());
            settings.latencyOptimization = OpenXRSettings.LatencyOptimization.PrioritizeInputPolling;
        }

        settings.renderMode = OpenXRSettings.RenderMode.SinglePassInstanced;
        EditorUtility.SetDirty(settings);
    }

    /// <summary>
    /// OpenXR Package Settings に同じ機能が重複して保存されていると、エディタが参照する設定と
    /// 保存される設定が食い違う。OpenXR の Project Validation の「Fix」と同じ再生成処理で作り直す。
    /// </summary>
    static void RegenerateOpenXRSettingsIfDuplicated()
    {
        const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Static;
        MethodInfo hasNoDuplicates = typeof(OpenXRProjectValidation).GetMethod("AssetHasNoDuplicates", Flags);
        MethodInfo regenerate = typeof(OpenXRProjectValidation).GetMethod("RegenerateXRPackageSettingsAsset", Flags);
        if (hasNoDuplicates == null || regenerate == null)
        {
            Debug.LogWarning(LogPrefix + "OpenXR 設定の重複チェックを実行できませんでした。" +
                             "Project Validation に重複の警告が出た場合は Fix を押してください。");
            return;
        }

        if ((bool)hasNoDuplicates.Invoke(null, null))
        {
            return;
        }

        regenerate.Invoke(null, null);
        Debug.Log(LogPrefix + "重複していた OpenXR Package Settings を再生成しました。");
    }

    static void MarkOpenXRPackageSettingsDirty()
    {
        // ビルドターゲットと設定の対応表はパッケージ設定本体に保存されるので、本体も保存対象にする。
        if (EditorBuildSettings.TryGetConfigObject(OpenXRPackageSettingsKey, out UnityEngine.Object packageSettings) &&
            packageSettings != null)
        {
            EditorUtility.SetDirty(packageSettings);
        }
    }

    static void EnableFeature(OpenXRFeature feature)
    {
        if (feature == null)
        {
            throw new InvalidOperationException("必要な OpenXR 機能が見つかりません。");
        }

        feature.enabled = true;
        EditorUtility.SetDirty(feature);
    }

    static void EnableFeatureByTypeName(OpenXRSettings settings, string typeName)
    {
        OpenXRFeature feature = settings.GetFeatures()
            .FirstOrDefault(candidate => candidate != null && candidate.GetType().Name == typeName);
        if (feature != null)
        {
            feature.enabled = true;
            EditorUtility.SetDirty(feature);
        }
    }

    /// <summary>
    /// OpenXR の Project Validation のうち、自動修正できる必須項目を修正する
    /// （例: Meta Quest は Landscape Left のみ対応）。[Optional] とエディタ再起動を伴う項目は対象外。
    /// </summary>
    static void FixOpenXRValidationIssues(BuildTargetGroup group)
    {
        var issues = new List<OpenXRFeature.ValidationRule>();
        for (int pass = 0; pass < 3; pass++)
        {
            OpenXRProjectValidation.GetCurrentValidationIssues(issues, group);
            List<OpenXRFeature.ValidationRule> fixable = issues
                .Where(issue => issue.fixIt != null && issue.fixItAutomatic &&
                                !issue.message.StartsWith("[Optional]", StringComparison.Ordinal) &&
                                issue.message.IndexOf("restart", StringComparison.OrdinalIgnoreCase) < 0)
                .ToList();
            if (fixable.Count == 0)
            {
                return;
            }

            foreach (OpenXRFeature.ValidationRule issue in fixable)
            {
                try
                {
                    issue.fixIt();
                    Debug.Log(LogPrefix + group + ": 自動修正 - " + issue.message);
                }
                catch (Exception exception)
                {
                    Debug.LogWarning(LogPrefix + group + ": 自動修正に失敗 - " + issue.message + "\n" + exception);
                }
            }
        }
    }

    static void LogRemainingValidationIssues(BuildTargetGroup group)
    {
        var issues = new List<OpenXRFeature.ValidationRule>();
        OpenXRProjectValidation.GetCurrentValidationIssues(issues, group);
        foreach (OpenXRFeature.ValidationRule issue in issues)
        {
            string message = LogPrefix + group + ": 未解決の Project Validation 項目 - " + issue.message;
            if (issue.error)
            {
                Debug.LogWarning(message);
            }
            else
            {
                Debug.Log(message);
            }
        }
    }

    // ---- Player Settings ------------------------------------------------------------------

    static void ConfigurePlayerSettings()
    {
        // Meta Quest 2 / 3（Android 単体動作）
        PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel32;
        PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevel34;
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        PlayerSettings.Android.applicationEntry = AndroidApplicationEntry.GameActivity;
        PlayerSettings.Android.textureCompressionFormats = new[] { TextureCompressionFormat.ASTC };
        PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan });
        PlayerSettings.defaultInterfaceOrientation = UIOrientation.LandscapeLeft;
        PlayerSettings.colorSpace = ColorSpace.Linear;
        // LAN マルチプレイは TCP/UDP ソケットを直接使うので INTERNET 権限を必ず付ける。
        PlayerSettings.Android.forceInternetPermission = true;
        EnsureAndroidApplicationIdentifier();

        // ビルド中断などで残った、削除済みアセットへの Preloaded Assets 参照を取り除く。
        UnityEngine.Object[] preloadedAssets = PlayerSettings.GetPreloadedAssets();
        UnityEngine.Object[] validPreloadedAssets = preloadedAssets.Where(asset => asset != null).ToArray();
        if (validPreloadedAssets.Length != preloadedAssets.Length)
        {
            PlayerSettings.SetPreloadedAssets(validPreloadedAssets);
        }

        // Quest Link などの PC VR では、ヘッドセット装着中にデスクトップのウィンドウが
        // フォーカスを失っても止まらないようにする（テンプレートと同じ）。
        PlayerSettings.runInBackground = true;

        // スキンメッシュ（ピンやホースが動く消火器）は CPU スキニングのままだと、VR の
        // Single Pass Instanced 描画で表示されない。テンプレートと同じく GPU で処理する。
        PlayerSettings.meshDeformation = MeshDeformation.GPUBatched;

        AddScriptingDefines(NamedBuildTarget.Android);
        AddScriptingDefines(NamedBuildTarget.Standalone);
    }

    static void EnsureAndroidApplicationIdentifier()
    {
        // 既定値（com.DefaultCompany.～）のままだと、端末上の別アプリと衝突しやすい。
        string identifier = PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android);
        if (string.IsNullOrEmpty(identifier) || !AndroidPackageNamePattern.IsMatch(identifier) ||
            identifier.StartsWith("com.DefaultCompany.", StringComparison.Ordinal))
        {
            identifier = DefaultAndroidApplicationId;
        }

        PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, identifier);

        // 製品名が日本語のため、既定のパッケージ名（com.会社名.製品名）は Android で使えない。
        UnityEngine.Object playerSettings = AssetDatabase
            .LoadAllAssetsAtPath("ProjectSettings/ProjectSettings.asset")
            .FirstOrDefault(asset => asset is PlayerSettings);
        if (playerSettings == null)
        {
            return;
        }

        var serialized = new SerializedObject(playerSettings);
        SerializedProperty overrideIdentifier =
            serialized.FindProperty("overrideDefaultApplicationIdentifier");
        if (overrideIdentifier != null && !overrideIdentifier.boolValue)
        {
            overrideIdentifier.boolValue = true;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }
    }

    static void AddScriptingDefines(NamedBuildTarget target)
    {
        PlayerSettings.GetScriptingDefineSymbols(target, out string[] defines);
        string[] merged = defines.Union(OpenXRScriptingDefines).ToArray();
        if (merged.Length != defines.Length)
        {
            PlayerSettings.SetScriptingDefineSymbols(target, merged);
        }
    }

    // ---- XR Origin リグ -------------------------------------------------------------------

    /// <summary>
    /// Starter Assets の「XR Origin (XR Rig)」のプレハブバリアントを作り、このプロジェクト用に調整する。
    /// 実行時は VRRigUtility が Resources から読み込み、プレイヤー（またはカメラ）に取り付ける。
    /// </summary>
    static void CreateOrUpdateRigPrefab()
    {
        if (AssetDatabase.LoadAssetAtPath<GameObject>(RigPrefabPath) != null)
        {
            GameObject contents = PrefabUtility.LoadPrefabContents(RigPrefabPath);
            try
            {
                ConfigureRig(contents);
                PrefabUtility.SaveAsPrefabAsset(contents, RigPrefabPath);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }

            return;
        }

        GameObject source = FindStarterRigPrefab();
        if (source == null)
        {
            throw new InvalidOperationException("Starter Assets の XR Origin (XR Rig) が見つかりません。");
        }

        EnsureFolder(RigFolder);
        Scene previewScene = EditorSceneManager.NewPreviewScene();
        try
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(source, previewScene);
            instance.name = VRRigUtility.RigResourceName;
            ConfigureRig(instance);
            PrefabUtility.SaveAsPrefabAsset(instance, RigPrefabPath, out bool saved);
            if (!saved)
            {
                throw new InvalidOperationException(RigPrefabPath + " を保存できませんでした。");
            }
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(previewScene);
        }
    }

    static void ConfigureRig(GameObject rig)
    {
        // 立って行う訓練なので、実際の床を基準に目の高さを決める。
        XROrigin origin = rig.GetComponent<XROrigin>();
        if (origin != null)
        {
            origin.RequestedTrackingOriginMode = XROrigin.TrackingOriginMode.Floor;
        }

        // 移動と衝突はプレイヤーの Rigidbody（PlayerMovement）が担当する。
        foreach (CharacterController controller in rig.GetComponentsInChildren<CharacterController>(true))
        {
            controller.enabled = false;
        }

        // 移動・旋回・テレポートの Locomotion は使わない（スナップターンは VRPlayerRig が行う）。
        foreach (LocomotionMediator mediator in rig.GetComponentsInChildren<LocomotionMediator>(true))
        {
            mediator.gameObject.SetActive(false);
        }

        // 入力アクションの有効化は VRRigUtility が行う（複製の破棄で共有アクションが止まらないように）。
        foreach (InputActionManager manager in rig.GetComponentsInChildren<InputActionManager>(true))
        {
            manager.enabled = false;
        }

        foreach (Transform child in rig.GetComponentsInChildren<Transform>(true))
        {
            // テレポート用レイと視線（アイトラッキング）用の Interactor は使わない。
            if (child != rig.transform &&
                (child.name.Contains("Teleport") || child.name.StartsWith("Gaze", StringComparison.Ordinal)))
            {
                child.gameObject.SetActive(false);
            }
        }

        foreach (MonoBehaviour behaviour in rig.GetComponentsInChildren<MonoBehaviour>(true))
        {
            // ControllerInputActionManager はスティック前倒しでテレポートに切り替え、
            // ゲーム用のレイ（Near-Far Interactor）を無効化してしまうので止める。
            string typeName = behaviour != null ? behaviour.GetType().Name : string.Empty;
            if (typeName == "ControllerInputActionManager" || typeName == "XRGazeAssistance")
            {
                behaviour.enabled = false;
            }
        }
    }

    static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path))
        {
            return;
        }

        string parent = Path.GetDirectoryName(path)?.Replace('\\', '/');
        if (!string.IsNullOrEmpty(parent))
        {
            EnsureFolder(parent);
        }

        AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
    }
}
