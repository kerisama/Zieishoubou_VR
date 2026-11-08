using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

/// <summary>
/// XR 動作中、既存のスクリーンスペース UI を「目の前に浮かぶワールドスペースのパネル」へ変換し、
/// XRI テンプレートと同じ構成（XR UI Input Module + Tracked Device Graphic Raycaster）で
/// コントローラーのレイから操作できるようにする。デスクトップ動作時は何もしない。
/// </summary>
/// <remarks>
/// 訓練中・マップ確認中の HUD は VRLeftHandHud が左手に表示する（左手が使えない間は VRHud が視野内の
/// 小さなパネルに表示する）。
/// </remarks>
[DisallowMultipleComponent]
public sealed class VRUIAdapter : MonoBehaviour
{
    const float PanelDistance = 1.6f;
    const float PanelHeightOffset = -0.1f;
    // 1.6m 先で幅 1.5m（視野角およそ 50 度）。パネルの端まで Quest のレンズのはっきり見える範囲に収まる。
    const float PanelWidth = 1.5f;
    const float ScanInterval = 0.5f;
    static readonly Vector2 FallbackCanvasSize = new Vector2(1920f, 1080f);

    readonly HashSet<Canvas> adaptedCanvases = new HashSet<Canvas>();
    readonly Dictionary<Canvas, Vector2> floatingPanelSizes = new Dictionary<Canvas, Vector2>();
    float nextScanTime;

    void Update()
    {
        if (!VRRuntime.UseVRControls || Time.unscaledTime < nextScanTime)
        {
            return;
        }

        nextScanTime = Time.unscaledTime + ScanInterval;
        PrepareEventSystem();
        AdaptCanvases();
    }

    /// <summary>
    /// EventSystem の入力モジュールを XR UI Input Module に切り替える。
    /// （XRI の Interactor も自動で同じことを行うが、警告を出さないよう先に済ませておく）
    /// </summary>
    public static void PrepareEventSystem()
    {
        EventSystem eventSystem = EventSystem.current != null
            ? EventSystem.current
            : FindAnyObjectByType<EventSystem>();
        if (eventSystem == null)
        {
            eventSystem = new GameObject("EventSystem", typeof(EventSystem)).GetComponent<EventSystem>();
        }

        eventSystem.enabled = true;
        XRUIInputModule xrModule = eventSystem.GetComponent<XRUIInputModule>();
        foreach (BaseInputModule module in eventSystem.GetComponents<BaseInputModule>())
        {
            module.enabled = module == xrModule;
        }

        if (xrModule == null)
        {
            xrModule = eventSystem.gameObject.AddComponent<XRUIInputModule>();
            Debug.Log("[VR] EventSystem の入力を XR UI Input Module に切り替えました。", eventSystem);
        }

        xrModule.enabled = true;
    }

    void AdaptCanvases()
    {
        adaptedCanvases.RemoveWhere(canvas => canvas == null);
        Camera headCamera = Camera.main;
        if (headCamera == null)
        {
            return;
        }

        foreach (Canvas canvas in FindObjectsByType<Canvas>(FindObjectsInactive.Include))
        {
            // VRHud や左手の HUD など、この常駐オブジェクトが作った VR 専用の UI は対象外。
            if (canvas == null || adaptedCanvases.Contains(canvas) || !IsRootCanvas(canvas) ||
                canvas.transform.IsChildOf(transform) || VRLeftHandHud.IsHandPanel(canvas))
            {
                continue;
            }

            if (canvas.renderMode != RenderMode.WorldSpace)
            {
                floatingPanelSizes[canvas] = ConvertToFloatingPanel(canvas, headCamera);
                Debug.Log("[VR] UI「" + canvas.name + "」を目の前のパネル（ワールドスペース）に変換しました。", canvas);
            }

            AddTrackedDeviceRaycasters(canvas);
            adaptedCanvases.Add(canvas);
        }

        RefreshFloatingPanels();
    }

    /// <summary>
    /// 変換したパネルの大きさを保ち、後から追加された UI も最前面描画にする。
    /// （ゲーム側が Canvas の拡大率を戻すことがあるため、毎回確認する）
    /// </summary>
    void RefreshFloatingPanels()
    {
        List<Canvas> destroyed = null;
        foreach (KeyValuePair<Canvas, Vector2> entry in floatingPanelSizes)
        {
            Canvas canvas = entry.Key;
            if (canvas == null)
            {
                (destroyed ??= new List<Canvas>()).Add(canvas);
                continue;
            }

            RectTransform rect = (RectTransform)canvas.transform;
            Vector3 scale = Vector3.one * (PanelWidth / entry.Value.x);
            if (canvas.renderMode != RenderMode.WorldSpace || rect.localScale != scale ||
                rect.sizeDelta != entry.Value)
            {
                canvas.renderMode = RenderMode.WorldSpace;
                rect.sizeDelta = entry.Value;
                rect.localScale = scale;
            }

            VRUIOverlay.Apply(canvas.transform);
        }

        if (destroyed != null)
        {
            foreach (Canvas canvas in destroyed)
            {
                floatingPanelSizes.Remove(canvas);
            }
        }
    }

    static bool IsRootCanvas(Canvas canvas)
    {
        Transform parent = canvas.transform.parent;
        return parent == null || parent.GetComponentInParent<Canvas>(true) == null;
    }

    static Vector2 ConvertToFloatingPanel(Canvas canvas, Camera headCamera)
    {
        RectTransform rect = (RectTransform)canvas.transform;
        CanvasScaler scaler = canvas.GetComponent<CanvasScaler>();
        Vector2 size = scaler != null &&
                       scaler.uiScaleMode == CanvasScaler.ScaleMode.ScaleWithScreenSize
            ? scaler.referenceResolution
            : FallbackCanvasSize;

        canvas.renderMode = RenderMode.WorldSpace;
        canvas.worldCamera = headCamera;
        canvas.sortingOrder = VRUIOverlay.SortingOrder;
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = size;
        rect.localScale = Vector3.one * (PanelWidth / size.x);

        // XRI テンプレートの UI と同じく、視線を大きく外したときだけゆっくり正面へ戻ってくる。
        LazyFollow follow = canvas.GetComponent<LazyFollow>();
        if (follow == null)
        {
            follow = canvas.gameObject.AddComponent<LazyFollow>();
        }

        follow.target = headCamera.transform;
        follow.targetOffset = new Vector3(0f, PanelHeightOffset, PanelDistance);
        follow.positionFollowMode = LazyFollow.PositionFollowMode.Follow;
        follow.rotationFollowMode = LazyFollow.RotationFollowMode.LookAtWithWorldUp;

        // 追加直後の OnEnable は既定のオフセットで吸着しているので、設定後の位置へ吸着し直す。
        follow.enabled = false;
        follow.enabled = true;
        return size;
    }

    static void AddTrackedDeviceRaycasters(Canvas rootCanvas)
    {
        foreach (Canvas canvas in rootCanvas.GetComponentsInChildren<Canvas>(true))
        {
            bool receivesPointerEvents = canvas == rootCanvas ||
                                         canvas.GetComponent<GraphicRaycaster>() != null;
            if (receivesPointerEvents && canvas.GetComponent<TrackedDeviceGraphicRaycaster>() == null)
            {
                canvas.gameObject.AddComponent<TrackedDeviceGraphicRaycaster>();
            }
        }
    }
}
