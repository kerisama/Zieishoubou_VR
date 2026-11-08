using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.XR;

/// <summary>
/// 一時的な調査用: XR 動作中、シーン読み込み後 30 秒間、カメラと描画の状態を 2 秒ごとにログへ出す。
/// </summary>
public sealed class VRRenderDiagnostics : MonoBehaviour
{
    const string LogPrefix = "[VR_DIAG] ";
    const float Interval = 2f;
    const float Duration = 30f;

    static VRRenderDiagnostics instance;

    readonly Dictionary<string, int> renderedCameras = new Dictionary<string, int>();
    float sceneLoadedAt;
    float nextLogTime;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Create()
    {
        if (instance != null)
        {
            return;
        }

        GameObject host = new GameObject(nameof(VRRenderDiagnostics));
        DontDestroyOnLoad(host);
        instance = host.AddComponent<VRRenderDiagnostics>();
    }

    void OnEnable()
    {
        SceneManager.sceneLoaded += HandleSceneLoaded;
        RenderPipelineManager.beginCameraRendering += HandleBeginCameraRendering;
        sceneLoadedAt = Time.unscaledTime;
    }

    void OnDisable()
    {
        SceneManager.sceneLoaded -= HandleSceneLoaded;
        RenderPipelineManager.beginCameraRendering -= HandleBeginCameraRendering;
    }

    void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        sceneLoadedAt = Time.unscaledTime;
        nextLogTime = 0f;
        Debug.Log(LogPrefix + "sceneLoaded name=" + scene.name + " mode=" + mode);
    }

    void HandleBeginCameraRendering(ScriptableRenderContext context, Camera camera)
    {
        string key = camera != null
            ? camera.name + "(" + camera.gameObject.scene.name + ",xr=" + camera.stereoEnabled + ")"
            : "null";
        renderedCameras.TryGetValue(key, out int count);
        renderedCameras[key] = count + 1;
    }

    void LateUpdate()
    {
        float now = Time.unscaledTime;
        if (!VRRuntime.IsXRActive || now - sceneLoadedAt > Duration || now < nextLogTime)
        {
            return;
        }

        nextLogTime = now + Interval;
        var builder = new StringBuilder(LogPrefix);
        builder.Append("t=").Append((now - sceneLoadedAt).ToString("F1"))
            .Append(" active=").Append(SceneManager.GetActiveScene().name)
            .Append(" scenes=");
        for (int index = 0; index < SceneManager.sceneCount; index++)
        {
            Scene scene = SceneManager.GetSceneAt(index);
            builder.Append(scene.name).Append(scene.isLoaded ? "" : "(unloaded)").Append(',');
        }

        builder.Append(" timeScale=").Append(Time.timeScale)
            .Append(" xrDevice=").Append(XRSettings.isDeviceActive)
            .Append(" useVR=").Append(VRRuntime.UseVRControls);

        builder.Append("\n rendered:");
        foreach (KeyValuePair<string, int> entry in renderedCameras)
        {
            builder.Append(' ').Append(entry.Key).Append('x').Append(entry.Value);
        }
        renderedCameras.Clear();

        builder.Append("\n cameras:");
        foreach (Camera camera in FindObjectsByType<Camera>(FindObjectsInactive.Include))
        {
            builder.Append("\n  ").Append(GetPath(camera.transform))
                .Append(" scene=").Append(camera.gameObject.scene.name)
                .Append(" enabled=").Append(camera.enabled)
                .Append(" activeInHierarchy=").Append(camera.gameObject.activeInHierarchy)
                .Append(" eye=").Append(camera.stereoTargetEye)
                .Append(" target=").Append(camera.targetTexture != null ? camera.targetTexture.name : "none")
                .Append(" depth=").Append(camera.depth)
                .Append(" mask=").Append(camera.cullingMask)
                .Append(" pos=").Append(camera.transform.position.ToString("F1"));
        }

        VRPlayerRig rig = VRPlayerRig.Active;
        builder.Append("\n rig=");
        if (rig == null)
        {
            builder.Append("none");
        }
        else
        {
            builder.Append("origin=").Append(rig.Origin != null ? GetPath(rig.Origin.transform) : "null")
                .Append(" originActive=").Append(rig.Origin != null && rig.Origin.gameObject.activeInHierarchy)
                .Append(" head=").Append(rig.HeadCamera != null ? GetPath(rig.HeadCamera.transform) : "null")
                .Append(" detached=").Append(rig.IsDetached);
        }

        builder.Append("\n worldCanvases:");
        foreach (Canvas canvas in FindObjectsByType<Canvas>(FindObjectsInactive.Exclude))
        {
            if (canvas.isRootCanvas && canvas.renderMode == RenderMode.WorldSpace)
            {
                builder.Append(' ').Append(canvas.name).Append('(').Append(canvas.gameObject.scene.name).Append(')');
            }
        }

        Debug.Log(builder.ToString());
    }

    static string GetPath(Transform transform)
    {
        var parts = new List<string>();
        for (Transform current = transform; current != null; current = current.parent)
        {
            parts.Add(current.name + (current.gameObject.activeSelf ? "" : "[off]"));
        }
        parts.Reverse();
        return string.Join("/", parts);
    }
}
