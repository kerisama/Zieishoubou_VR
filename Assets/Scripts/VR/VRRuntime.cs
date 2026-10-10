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
/// </summary>
[DefaultExecutionOrder(-10000)]
[DisallowMultipleComponent]
public sealed class VRRuntime : MonoBehaviour
{
    static readonly List<XRDisplaySubsystem> displaySubsystems = new List<XRDisplaySubsystem>();

    static VRRuntime instance;
    static int cachedFrame = -1;
    static bool cachedXRActive;

    bool wasXRActive;

    /// <summary>HMD への描画（XR Display Subsystem）が動作中なら true。</summary>
    public static bool IsXRActive
    {
        get
        {
            if (cachedFrame != Time.frameCount)
            {
                cachedFrame = Time.frameCount;
                cachedXRActive = IsDisplayRunning();
            }

            return cachedXRActive;
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        instance = null;
        cachedFrame = -1;
        cachedXRActive = false;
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
    }

    void Update()
    {
        // OpenXR はセッションの準備が整ってからディスプレイを開始するので、シーン読み込みの
        // 時点ではまだ XR が動いていないことが多い。動き出したフレームで改めて構成する。
        bool xrActive = IsXRActive;
        if (xrActive && !wasXRActive)
        {
            for (int index = 0; index < SceneManager.sceneCount; index++)
            {
                ConfigureScene(SceneManager.GetSceneAt(index));
            }
        }

        wasXRActive = xrActive;
    }

    static void ConfigureScene(Scene scene)
    {
        if (!scene.IsValid() || !scene.isLoaded || !IsXRActive)
        {
            return;
        }

        EnsureInstance();
        VRUIAdapter.PrepareEventSystem();

        // 非アクティブなプレイヤー（シナリオ編集中など）にも付けておき、有効化された時点でリグを作る。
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
