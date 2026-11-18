using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR;

/// <summary>
/// Quest 実機で起動したとき、機種に合わせて品質レベル（URP アセット）と固定中心窩レンダリングの強さを切り替える。
/// </summary>
/// <remarks>
/// Quest 3 / 3S は「Quest3_High」（URP_Quest3: MSAA 4x、影あり）と中心窩 Low、
/// それ以外（Quest 2 や判定できない機種）は「Quest2_Low」（URP_Quest2: MSAA 2x、影なし）と中心窩 Medium にする。
/// Quest 用ビルドプロファイルの既定品質レベルも Quest2_Low なので、判定に失敗しても軽い設定で動く。
/// </remarks>
public sealed class QuestQualitySelector : MonoBehaviour
{
    const string LogPrefix = "[QUEST_QUALITY] ";
    const string Quest3QualityName = "Quest3_High";
    const string Quest2QualityName = "Quest2_Low";

    // XRDisplaySubsystem.foveatedRenderingLevel は 0（無効）〜1（最大）。Quest では 0.5 が Medium に相当する。
    const float Quest3FoveationLevel = 0.25f;
    const float Quest2FoveationLevel = 0.5f;

    static readonly List<XRDisplaySubsystem> displays = new List<XRDisplaySubsystem>();

    float foveationLevel;

#if UNITY_ANDROID && !UNITY_EDITOR
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Apply()
    {
        string model = SystemInfo.deviceModel ?? string.Empty;
        bool isQuest3Family = model.IndexOf("Quest 3", StringComparison.OrdinalIgnoreCase) >= 0;
        string qualityName = isQuest3Family ? Quest3QualityName : Quest2QualityName;

        int qualityIndex = Array.IndexOf(QualitySettings.names, qualityName);
        if (qualityIndex >= 0)
        {
            QualitySettings.SetQualityLevel(qualityIndex, true);
        }
        else
        {
            Debug.LogWarning(LogPrefix + "Quality level not found: " + qualityName +
                             " (available: " + string.Join(", ", QualitySettings.names) + ")");
        }

        Debug.Log(LogPrefix + "device=" + model + " quality=" + QualitySettings.names[QualitySettings.GetQualityLevel()] +
                  " pipeline=" + (QualitySettings.renderPipeline != null ? QualitySettings.renderPipeline.name : "none"));

        var host = new GameObject(nameof(QuestQualitySelector));
        DontDestroyOnLoad(host);
        host.AddComponent<QuestQualitySelector>().foveationLevel =
            isQuest3Family ? Quest3FoveationLevel : Quest2FoveationLevel;
    }
#endif

    // Update を止めている間もシーン読み込みを受け取れるよう、OnEnable ではなく Awake で登録する。
    void Awake()
    {
        SceneManager.sceneLoaded += HandleSceneLoaded;
    }

    void OnDestroy()
    {
        SceneManager.sceneLoaded -= HandleSceneLoaded;
    }

    // XR の表示サブシステムが起動するまで毎フレーム待ち、起動したら強さを設定して止まる。
    void Update()
    {
        displays.Clear();
        SubsystemManager.GetSubsystems(displays);
        foreach (XRDisplaySubsystem display in displays)
        {
            if (!display.running)
            {
                continue;
            }

            display.foveatedRenderingLevel = foveationLevel;
            Debug.Log(LogPrefix + "foveatedRenderingLevel=" + foveationLevel);
            enabled = false;
            return;
        }
    }

    // XR が再初期化された場合に備えて、シーンを読み込むたびに設定し直す。
    void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        enabled = true;
    }
}
