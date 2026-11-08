using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.XR.OpenXR.Features;
using UnityEngine;
using UnityEngine.XR.OpenXR.Features;
using UnityEngine.XR.OpenXR.Features.Interactions;
using UnityEngine.XR.OpenXR.Features.MetaQuestSupport;

/// <summary>
/// Quest（Android）向けのビルド前に、Quest のコントローラー（Touch / Touch Plus / Touch Pro）と
/// Meta Quest Support の OpenXR 機能が有効になっていることを保証する。
/// </summary>
/// <remarks>
/// OpenXR パッケージは、アクティブなビルドプロファイルが「Meta Quest」以外の状態でエディタを読み込み直すと、
/// Android のこれらの機能を自動で無効にする（BuildProfileUtilityOpenXR）。無効のままビルドすると
/// Quest でコントローラーが認識されず、レイ（カーソル）が出ないためメニューを操作できなくなる。
/// </remarks>
public sealed class QuestOpenXRFeatureGuard : IPreprocessBuildWithReport
{
    const string LogPrefix = "[XR Setup] ";

    static readonly string[] RequiredAndroidFeatureIds =
    {
        OculusTouchControllerProfile.featureId,
        MetaQuestTouchPlusControllerProfile.featureId,
        MetaQuestTouchProControllerProfile.featureId,
        MetaQuestFeature.featureId
    };

    // OpenXR 自身のビルド処理（機能ごとのビルドフックやマニフェスト生成）より先に実行する。
    public int callbackOrder => -1000;

    public void OnPreprocessBuild(BuildReport report)
    {
        if (report.summary.platformGroup == BuildTargetGroup.Android)
        {
            EnsureAndroidFeaturesEnabled();
        }
    }

    /// <summary>無効になっている機能を有効にする。保存はしないので、必要なら呼び出し側で保存する。</summary>
    public static void EnsureAndroidFeaturesEnabled()
    {
        FeatureHelpers.RefreshFeatures(BuildTargetGroup.Android);

        var reenabled = new List<string>();
        foreach (string featureId in RequiredAndroidFeatureIds)
        {
            OpenXRFeature feature =
                FeatureHelpers.GetFeatureWithIdForBuildTarget(BuildTargetGroup.Android, featureId);
            if (feature == null)
            {
                throw new BuildFailedException(
                    "必要な OpenXR 機能（" + featureId + "）が見つかりません。" +
                    "メニューの Tools > XR > Apply XR Template Settings を実行してください。");
            }

            if (feature.enabled)
            {
                continue;
            }

            feature.enabled = true;
            EditorUtility.SetDirty(feature);
            reenabled.Add(feature.name);
        }

        if (reenabled.Count > 0)
        {
            Debug.LogWarning(LogPrefix + "Quest 用の OpenXR 機能が無効になっていたため有効にしました: " +
                             string.Join(", ", reenabled) +
                             "（ビルドプロファイルを Meta Quest 以外に切り替えると OpenXR パッケージが無効にします）");
        }
    }
}
