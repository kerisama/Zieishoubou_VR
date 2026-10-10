using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

/// <summary>
/// PC の画面だけで操作するモード（シナリオ作成）の間、ヘッドセットには「PC画面を見てください」と
/// 大きく表示し、シーンのカメラは PC の画面にだけ映す。
/// </summary>
/// <remarks>
/// <para>
/// XR の動作中は、Unity がシーンのカメラを HMD の解像度（ほぼ正方形）のカメラとして扱うため、
/// そのまま PC の画面へ描くと横長に引き伸ばされ、画面 UI の大きさやクリック判定までずれる。
/// そこでシーンのカメラは PC 画面と同じ大きさのテクスチャへ描き、それを画面 UI の一番奥に全面表示する。
/// </para>
/// <para>
/// XRI の Interactor を持つリグは使わない。Interactor は EventSystem の入力を XR 用に切り替え、
/// PC 画面のマウス操作を効かなくしてしまうため、ここでは頭の追従だけを行うカメラを使う。
/// </para>
/// </remarks>
[DisallowMultipleComponent]
public sealed class VRDesktopOnlyNotice : MonoBehaviour
{
    const string Message = "PC画面を見てください";
    const string Detail = "シナリオ作成モードは、PCの画面でマウスとキーボードを使って操作します。";
    // シーンのカメラに映り込まないよう、案内はシーンから離れた場所に置く。
    static readonly Vector3 NoticeOrigin = new Vector3(0f, -1000f, 0f);
    // 1.3m 先の正面。パネル幅 1.0m（視野角 約 42°）で、見出しの文字は高さ約 4°。
    static readonly Vector3 PanelOffset = new Vector3(0f, 0f, 1.3f);
    const float PanelWidthMeters = 1.0f;
    const float PanelWidthPixels = 1000f;
    const float MessageFontSize = 110f;
    const float DetailFontSize = 40f;
    // PC 画面の映像は、シナリオ作成の UI など他の画面 UI より奥に表示する。
    const int DesktopViewSortingOrder = -32000;
    static readonly Color SkyColor = new Color(0.02f, 0.02f, 0.03f, 1f);
    static readonly Color CardColor = new Color(0.1f, 0.13f, 0.18f, 1f);
    static readonly Color AccentColor = new Color(1f, 0.82f, 0.1f, 1f);
    static readonly Color DetailColor = new Color(0.85f, 0.88f, 0.93f, 1f);

    readonly Camera[] cameraBuffer = new Camera[32];
    readonly List<Camera> desktopCameras = new List<Camera>();

    GameObject root;
    Camera noticeCamera;
    TextMeshProUGUI messageText;
    TextMeshProUGUI detailText;
    LazyFollow follow;
    int noticeLayer;
    bool hasJapaneseFont;

    RenderTexture desktopTexture;
    Canvas desktopCanvas;
    RawImage desktopImage;

    void LateUpdate()
    {
        bool show = VRRuntime.IsXRActive && VRRuntime.IsDesktopOnlyMode;
        if (!show)
        {
            if (root != null && root.activeSelf)
            {
                root.SetActive(false);
                ReleaseDesktopView();
            }

            return;
        }

        bool created = EnsureNotice();
        bool entering = created || !root.activeSelf;
        if (entering)
        {
            root.SetActive(true);
            follow.enabled = false;
            follow.enabled = true;
            Debug.Log("[VR] シナリオ作成モードは PC の画面で操作します。ヘッドセットには「" + Message + "」と表示します。");
        }

        UpdateDesktopView();
        if (!hasJapaneseFont)
        {
            ApplyJapaneseFont();
        }
    }

    void OnDestroy()
    {
        ReleaseDesktopView();
    }

    /// <summary>案内をまだ作っていなければ作る。作ったときは true を返す。</summary>
    bool EnsureNotice()
    {
        if (root != null)
        {
            return false;
        }

        noticeLayer = FindUnusedLayer();
        root = new GameObject("VR Desktop Notice");
        root.transform.SetParent(transform, false);
        root.transform.position = NoticeOrigin;

        CreateNoticeCamera();
        CreateNoticePanel();
        return true;
    }

    void CreateNoticeCamera()
    {
        GameObject cameraObject = new GameObject("Notice Camera");
        cameraObject.transform.SetParent(root.transform, false);
        noticeCamera = cameraObject.AddComponent<Camera>();
        noticeCamera.clearFlags = CameraClearFlags.SolidColor;
        noticeCamera.backgroundColor = SkyColor;
        noticeCamera.cullingMask = 1 << noticeLayer;
        noticeCamera.nearClipPlane = 0.05f;
        noticeCamera.farClipPlane = 20f;

        TrackedPoseDriver driver = cameraObject.AddComponent<TrackedPoseDriver>();
        driver.trackingType = TrackedPoseDriver.TrackingType.RotationAndPosition;
        driver.positionInput = new InputActionProperty(new InputAction(
            "Notice Head Position", InputActionType.Value, "<XRHMD>/centerEyePosition",
            expectedControlType: "Vector3"));
        driver.rotationInput = new InputActionProperty(new InputAction(
            "Notice Head Rotation", InputActionType.Value, "<XRHMD>/centerEyeRotation",
            expectedControlType: "Quaternion"));
    }

    void CreateNoticePanel()
    {
        GameObject canvasObject = new GameObject("Notice Canvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
        canvasObject.transform.SetParent(root.transform, false);
        Canvas canvas = canvasObject.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.worldCamera = noticeCamera;
        canvasObject.GetComponent<CanvasScaler>().dynamicPixelsPerUnit = 3f;
        RectTransform canvasRect = (RectTransform)canvasObject.transform;
        canvasRect.sizeDelta = new Vector2(PanelWidthPixels, 10f);
        canvasRect.localScale = Vector3.one * (PanelWidthMeters / PanelWidthPixels);

        // 黄色い縁取りのある濃い色のカード。高さは文字量に合わせて伸びる。
        GameObject card = new GameObject(
            "Card",
            typeof(RectTransform),
            typeof(Image),
            typeof(Outline),
            typeof(VerticalLayoutGroup),
            typeof(ContentSizeFitter));
        card.transform.SetParent(canvasObject.transform, false);
        RectTransform cardRect = (RectTransform)card.transform;
        cardRect.anchorMin = new Vector2(0f, 0.5f);
        cardRect.anchorMax = new Vector2(1f, 0.5f);
        cardRect.pivot = new Vector2(0.5f, 0.5f);
        card.GetComponent<Image>().color = CardColor;
        Outline outline = card.GetComponent<Outline>();
        outline.effectColor = AccentColor;
        outline.effectDistance = new Vector2(8f, -8f);

        VerticalLayoutGroup layout = card.GetComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(60, 60, 70, 70);
        layout.spacing = 36f;
        layout.childAlignment = TextAnchor.MiddleCenter;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        card.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        messageText = CreateText(card.transform, Message, MessageFontSize, AccentColor, FontStyles.Bold);
        detailText = CreateText(card.transform, Detail, DetailFontSize, DetailColor, FontStyles.Normal);
        SetLayerRecursively(canvasObject, noticeLayer);

        follow = canvasObject.AddComponent<LazyFollow>();
        follow.target = noticeCamera.transform;
        follow.targetOffset = PanelOffset;
        follow.positionFollowMode = LazyFollow.PositionFollowMode.Follow;
        follow.rotationFollowMode = LazyFollow.RotationFollowMode.LookAtWithWorldUp;
    }

    static TextMeshProUGUI CreateText(Transform parent, string value, float size, Color color, FontStyles style)
    {
        GameObject textObject = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
        textObject.transform.SetParent(parent, false);
        TextMeshProUGUI text = textObject.GetComponent<TextMeshProUGUI>();
        text.text = value;
        text.fontSize = size;
        text.fontStyle = style;
        text.color = color;
        text.alignment = TextAlignmentOptions.Center;
        text.textWrappingMode = TextWrappingModes.Normal;
        text.raycastTarget = false;
        return text;
    }

    /// <summary>
    /// シーンのカメラ（シナリオ作成の見下ろしカメラなど）を HMD 対象外にし、PC 画面と同じ大きさの
    /// テクスチャへ描いて、画面 UI の一番奥に全面表示する。
    /// </summary>
    void UpdateDesktopView()
    {
        EnsureDesktopTexture();
        int count = Camera.GetAllCameras(cameraBuffer);
        for (int index = 0; index < count; index++)
        {
            Camera sceneCamera = cameraBuffer[index];
            cameraBuffer[index] = null;
            if (sceneCamera == null || sceneCamera == noticeCamera)
            {
                continue;
            }

            // 別のテクスチャへ描くカメラ（ミニマップなど）はそのままにする。
            if (sceneCamera.targetTexture != null && sceneCamera.targetTexture != desktopTexture)
            {
                continue;
            }

            UniversalAdditionalCameraData cameraData = sceneCamera.GetUniversalAdditionalCameraData();
            if (cameraData != null && cameraData.allowXRRendering)
            {
                cameraData.allowXRRendering = false;
            }

            if (sceneCamera.targetTexture != desktopTexture)
            {
                sceneCamera.targetTexture = desktopTexture;
                sceneCamera.ResetAspect();
                desktopCameras.Add(sceneCamera);
            }

            if (noticeLayer != 0)
            {
                sceneCamera.cullingMask &= ~(1 << noticeLayer);
            }
        }

        EnsureDesktopCanvas();
        desktopImage.texture = desktopTexture;
    }

    void EnsureDesktopTexture()
    {
        int width = Mathf.Max(1, Screen.width);
        int height = Mathf.Max(1, Screen.height);
        if (desktopTexture != null && desktopTexture.width == width && desktopTexture.height == height)
        {
            return;
        }

        // ウィンドウ（Game ビュー）の大きさが変わったら作り直す。
        RenderTexture previous = desktopTexture;
        desktopTexture = new RenderTexture(width, height, 24) { name = "VR Desktop View" };
        desktopTexture.Create();
        foreach (Camera desktopCamera in desktopCameras)
        {
            if (desktopCamera != null)
            {
                desktopCamera.targetTexture = desktopTexture;
                desktopCamera.ResetAspect();
            }
        }

        if (previous != null)
        {
            previous.Release();
            Destroy(previous);
        }
    }

    void EnsureDesktopCanvas()
    {
        if (desktopCanvas != null)
        {
            desktopCanvas.gameObject.SetActive(true);
            return;
        }

        GameObject canvasObject = new GameObject("VR Desktop View", typeof(RectTransform), typeof(Canvas));
        canvasObject.transform.SetParent(transform, false);
        desktopCanvas = canvasObject.GetComponent<Canvas>();
        desktopCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
        desktopCanvas.sortingOrder = DesktopViewSortingOrder;

        GameObject imageObject = new GameObject("View", typeof(RectTransform), typeof(RawImage));
        imageObject.transform.SetParent(canvasObject.transform, false);
        RectTransform imageRect = (RectTransform)imageObject.transform;
        imageRect.anchorMin = Vector2.zero;
        imageRect.anchorMax = Vector2.one;
        imageRect.offsetMin = Vector2.zero;
        imageRect.offsetMax = Vector2.zero;
        desktopImage = imageObject.GetComponent<RawImage>();
        desktopImage.raycastTarget = false;
    }

    void ReleaseDesktopView()
    {
        foreach (Camera desktopCamera in desktopCameras)
        {
            if (desktopCamera != null && desktopCamera.targetTexture == desktopTexture)
            {
                desktopCamera.targetTexture = null;
                desktopCamera.ResetAspect();
            }
        }

        desktopCameras.Clear();
        if (desktopCanvas != null)
        {
            desktopCanvas.gameObject.SetActive(false);
        }

        if (desktopTexture != null)
        {
            desktopTexture.Release();
            Destroy(desktopTexture);
            desktopTexture = null;
        }
    }

    /// <summary>
    /// TMP の既定フォントは日本語を含まないので、読み込み済みのフォントから案内文を表示できるものを使う。
    /// </summary>
    void ApplyJapaneseFont()
    {
        foreach (TMP_FontAsset font in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
        {
            if (font == null || !font.HasCharacters(Message, out _, true))
            {
                continue;
            }

            messageText.font = font;
            detailText.font = font;
            hasJapaneseFont = true;
            return;
        }
    }

    static int FindUnusedLayer()
    {
        for (int layer = 31; layer >= 8; layer--)
        {
            if (string.IsNullOrEmpty(LayerMask.LayerToName(layer)))
            {
                return layer;
            }
        }

        return 0;
    }

    static void SetLayerRecursively(GameObject target, int layer)
    {
        target.layer = layer;
        foreach (Transform child in target.transform)
        {
            SetLayerRecursively(child.gameObject, layer);
        }
    }
}
