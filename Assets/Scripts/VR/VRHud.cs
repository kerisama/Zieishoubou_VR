using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

/// <summary>
/// XR 動作中、訓練中や下見モードの HUD（状況・やること・経過時間など）を、視野の内側に浮かぶ小さなパネルへ
/// 大きめの文字で表示する。元の HUD は画面の左上隅に小さく並ぶレイアウトのため、VR では
/// 視野の端（レンズでぼやける位置）になってしまう。元の HUD は VR 中だけ透明にし、文字は毎フレーム写す。
/// 訓練中の HUD は、VRLeftHandHud が左手に表示している間は出さない（左手の追跡が途切れたときはここに出す）。
/// キーパッドなど選んで押す UI が出ている間は、その UI に重ならないよう一時的に隠す。
/// </summary>
[DisallowMultipleComponent]
public sealed class VRHud : MonoBehaviour
{
    // 1.4m 先、視線のやや左下（およそ左 11°・下 9°）。幅 0.62m（視野角 約 25°）。
    static readonly Vector3 PanelOffset = new Vector3(-0.27f, -0.22f, 1.4f);
    const float PanelWidthMeters = 0.62f;
    const float PanelWidthPixels = 900f;
    // 1.4m 先で文字の高さが約 1.3°（Quest 2/3 でも潰れずに読める大きさ）。
    const float FontSize = 44f;
    const float Padding = 24f;
    static readonly Color BackgroundColor = new Color(0f, 0f, 0f, 0.62f);

    readonly List<TMP_Text> sourceTexts = new List<TMP_Text>();
    readonly List<TextMeshProUGUI> rows = new List<TextMeshProUGUI>();
    readonly List<CanvasGroup> hiddenPanels = new List<CanvasGroup>();

    GameSceneUIController controller;
    Canvas canvas;
    RectTransform panel;
    LazyFollow follow;

    void LateUpdate()
    {
        // キーパッドや通報種別のボタンなど、選んで押す UI が出ている間は重ならないよう隠す。
        GameObject hudPanel = FindActiveHudPanel();
        if (!VRInput.IsActive || hudPanel == null || Camera.main == null || VRUINavigator.HasNavigableUI)
        {
            SetVisible(false);
            return;
        }

        // 訓練中の HUD は、VRLeftHandHud が左手に出している間はここには出さない。
        if (hudPanel == controller.UIforPractice && VRLeftHandHud.IsShowing)
        {
            HideDesktopHud();
            SetVisible(false);
            return;
        }

        EnsureCanvas();
        HideDesktopHud();
        SetVisible(true);
        if (follow.target != Camera.main.transform)
        {
            follow.target = Camera.main.transform;
            follow.enabled = false;
            follow.enabled = true;
        }

        MirrorTexts(hudPanel);
    }

    GameObject FindActiveHudPanel()
    {
        if (controller == null)
        {
            controller = FindAnyObjectByType<GameSceneUIController>();
            hiddenPanels.Clear();
            if (controller == null)
            {
                return null;
            }
        }

        if (controller.UIforPractice != null && controller.UIforPractice.activeInHierarchy)
        {
            return controller.UIforPractice;
        }

        return controller.UIforRecon != null && controller.UIforRecon.activeInHierarchy
            ? controller.UIforRecon
            : null;
    }

    void EnsureCanvas()
    {
        if (canvas != null)
        {
            return;
        }

        GameObject root = new GameObject("VR HUD", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
        root.transform.SetParent(transform, false);
        canvas = root.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.sortingOrder = VRUIOverlay.SortingOrder;
        root.GetComponent<CanvasScaler>().dynamicPixelsPerUnit = 2f;

        RectTransform rootRect = (RectTransform)root.transform;
        rootRect.sizeDelta = new Vector2(PanelWidthPixels, 10f);
        rootRect.pivot = new Vector2(0.5f, 1f);
        rootRect.localScale = Vector3.one * (PanelWidthMeters / PanelWidthPixels);

        // 背景付きの縦並びパネル。高さは表示する行数に合わせて伸びる。
        GameObject panelObject = new GameObject(
            "Panel",
            typeof(RectTransform),
            typeof(Image),
            typeof(VerticalLayoutGroup),
            typeof(ContentSizeFitter));
        panelObject.transform.SetParent(root.transform, false);
        panel = (RectTransform)panelObject.transform;
        panel.anchorMin = new Vector2(0f, 1f);
        panel.anchorMax = new Vector2(1f, 1f);
        panel.pivot = new Vector2(0.5f, 1f);
        panel.anchoredPosition = Vector2.zero;
        panelObject.GetComponent<Image>().color = BackgroundColor;
        panelObject.GetComponent<Image>().raycastTarget = false;

        VerticalLayoutGroup layout = panelObject.GetComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset((int)Padding, (int)Padding, (int)Padding, (int)Padding);
        layout.spacing = 12f;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        panelObject.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        // レイ（XRI）が当たらないよう GraphicRaycaster は付けない。
        follow = root.AddComponent<LazyFollow>();
        follow.target = Camera.main.transform;
        follow.targetOffset = PanelOffset;
        follow.positionFollowMode = LazyFollow.PositionFollowMode.Follow;
        follow.rotationFollowMode = LazyFollow.RotationFollowMode.LookAtWithWorldUp;
        follow.enabled = false;
        follow.enabled = true;
        Debug.Log("[VR] 訓練中の情報（状況・やること・経過時間）を視野内のパネルに表示します。", root);
    }

    void HideDesktopHud()
    {
        if (hiddenPanels.Count > 0)
        {
            return;
        }

        foreach (GameObject hud in new[] { controller.UIforPractice, controller.UIforRecon })
        {
            if (hud == null)
            {
                continue;
            }

            CanvasGroup group = hud.GetComponent<CanvasGroup>();
            if (group == null)
            {
                group = hud.AddComponent<CanvasGroup>();
            }

            group.alpha = 0f;
            group.blocksRaycasts = false;
            hiddenPanels.Add(group);
        }
    }

    void MirrorTexts(GameObject hudPanel)
    {
        sourceTexts.Clear();
        foreach (TMP_Text text in hudPanel.GetComponentsInChildren<TMP_Text>())
        {
            if (!string.IsNullOrWhiteSpace(text.text))
            {
                sourceTexts.Add(text);
            }
        }

        // 元の HUD と同じく上から順に並べる。
        sourceTexts.Sort((a, b) => b.rectTransform.position.y.CompareTo(a.rectTransform.position.y));

        while (rows.Count < sourceTexts.Count)
        {
            rows.Add(CreateRow());
        }

        for (int index = 0; index < rows.Count; index++)
        {
            bool used = index < sourceTexts.Count;
            if (rows[index].gameObject.activeSelf != used)
            {
                rows[index].gameObject.SetActive(used);
            }

            if (!used)
            {
                continue;
            }

            TMP_Text source = sourceTexts[index];
            TextMeshProUGUI row = rows[index];
            if (row.font != source.font)
            {
                row.font = source.font;
            }

            if (row.text != source.text)
            {
                row.text = source.text;
            }

            row.color = source.color;
        }

        VRUIOverlay.Apply(canvas.transform);
    }

    TextMeshProUGUI CreateRow()
    {
        GameObject rowObject = new GameObject("Row", typeof(RectTransform), typeof(TextMeshProUGUI));
        rowObject.transform.SetParent(panel, false);
        TextMeshProUGUI row = rowObject.GetComponent<TextMeshProUGUI>();
        row.fontSize = FontSize;
        row.enableAutoSizing = false;
        row.alignment = TextAlignmentOptions.TopLeft;
        row.textWrappingMode = TextWrappingModes.Normal;
        row.overflowMode = TextOverflowModes.Overflow;
        row.raycastTarget = false;
        row.richText = true;
        return row;
    }

    void SetVisible(bool visible)
    {
        if (canvas != null && canvas.gameObject.activeSelf != visible)
        {
            canvas.gameObject.SetActive(visible);
        }
    }
}
