using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR;

/// <summary>
/// OpenXR（Meta Quest 単体 / Quest Link などの PC VR）が動作しているときだけ、
/// シーンのプレイヤーやカメラへ XR リグを取り付ける常駐オブジェクト。
/// XR が起動していない場合（ヘッドセット未接続の PC 版など）は何もせず、
/// 従来のキーボード／マウス操作のまま動く。
/// シナリオ作成モードは PC の画面専用で、HMD には VRDesktopOnlyNotice が案内を表示する。
/// </summary>
[DefaultExecutionOrder(-10000)]
[DisallowMultipleComponent]
public sealed class VRRuntime : MonoBehaviour
{
    static readonly List<XRDisplaySubsystem> displaySubsystems = new List<XRDisplaySubsystem>();

    static VRRuntime instance;
    static int cachedFrame = -1;
    static bool cachedXRActive;
    static bool cachedDesktopOnly;

    bool wasUsingVRControls;

    /// <summary>HMD への描画（XR Display Subsystem）が動作中なら true。</summary>
    public static bool IsXRActive
    {
        get
        {
            RefreshCache();
            return cachedXRActive;
        }
    }

    /// <summary>PC の画面だけで操作するモード（シナリオ作成）なら true。</summary>
    public static bool IsDesktopOnlyMode
    {
        get
        {
            RefreshCache();
            return cachedDesktopOnly;
        }
    }

    /// <summary>VR のリグ・コントローラー操作・VR 用 UI を使うなら true。</summary>
    public static bool UseVRControls => IsXRActive && !IsDesktopOnlyMode;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        instance = null;
        cachedFrame = -1;
        cachedXRActive = false;
        cachedDesktopOnly = false;
    }

    static void RefreshCache()
    {
        if (cachedFrame == Time.frameCount)
        {
            return;
        }

        cachedFrame = Time.frameCount;
        cachedXRActive = IsDisplayRunning();
        cachedDesktopOnly = ScenarioBuildController.IsScenarioBuildScene(SceneManager.GetActiveScene());
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Bootstrap()
    {
        EnsureInstance();
        SceneManager.sceneLoaded -= HandleSceneLoaded;
        SceneManager.sceneLoaded += HandleSceneLoaded;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void ConfigureInitialScene()
    {
        ConfigureScene(SceneManager.GetActiveScene());
    }

    static void HandleSceneLoaded(Scene scene, LoadSceneMode _)
    {
        ConfigureScene(scene);
    }

    static void EnsureInstance()
    {
        if (instance != null)
        {
            return;
        }

        GameObject host = new GameObject("XR Runtime");
        DontDestroyOnLoad(host);
        instance = host.AddComponent<VRRuntime>();
        host.AddComponent<VRInput>();
        host.AddComponent<VRUIAdapter>();
        host.AddComponent<VRUINavigator>();
        host.AddComponent<VRHud>();
        host.AddComponent<VRLeftHandToDo>();
        host.AddComponent<VRDesktopOnlyNotice>();
    }

    void Update()
    {
        // OpenXR はセッションの準備が整ってからディスプレイを開始するので、シーン読み込みの
        // 時点ではまだ XR が動いていないことが多い。動き出したフレームで改めて構成する。
        bool useVRControls = UseVRControls;
        if (useVRControls && !wasUsingVRControls)
        {
            for (int index = 0; index < SceneManager.sceneCount; index++)
            {
                ConfigureScene(SceneManager.GetSceneAt(index));
            }
        }

        wasUsingVRControls = useVRControls;
    }

    static void ConfigureScene(Scene scene)
    {
        // シナリオ作成モードは PC の画面とマウス・キーボードだけで操作するので、VR 用には構成しない。
        if (!scene.IsValid() || !scene.isLoaded || !IsXRActive ||
            ScenarioBuildController.IsScenarioBuildScene(scene))
        {
            return;
        }

        EnsureInstance();
        VRUIAdapter.PrepareEventSystem();

        // 非アクティブなプレイヤーにも付けておき、有効化された時点でリグを作る。
        GameObject player = ScenarioSceneCatalog.FindPlayerObject(scene);
        if (player != null && player.GetComponent<PlayerMovement>() != null)
        {
            if (player.GetComponent<VRPlayerRig>() == null)
            {
                player.AddComponent<VRPlayerRig>();
            }

            return;
        }

        // プレイヤーのいないシーン（タイトルなど）は、メインカメラを頭として使う。
        Camera sceneCamera = FindSceneMainCamera(scene);
        if (sceneCamera != null &&
            sceneCamera.GetComponentInParent<XROrigin>() == null &&
            sceneCamera.GetComponent<VRCameraRig>() == null)
        {
            sceneCamera.gameObject.AddComponent<VRCameraRig>();
        }
    }

    static Camera FindSceneMainCamera(Scene scene)
    {
        Camera mainCamera = Camera.main;
        if (mainCamera != null && mainCamera.gameObject.scene == scene)
        {
            return mainCamera;
        }

        foreach (GameObject root in scene.GetRootGameObjects())
        {
            foreach (Camera candidate in root.GetComponentsInChildren<Camera>())
            {
                if (candidate.CompareTag("MainCamera"))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    static bool IsDisplayRunning()
    {
        SubsystemManager.GetSubsystems(displaySubsystems);
        for (int index = 0; index < displaySubsystems.Count; index++)
        {
            XRDisplaySubsystem display = displaySubsystems[index];
            if (display != null && display.running)
            {
                return true;
            }
        }

        return false;
    }
}
