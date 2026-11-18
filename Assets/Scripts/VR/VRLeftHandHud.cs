using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;

/// <summary>
/// XR 動作中、訓練中の HUD（経過時間・火災状況・今やること）や、マップ確認（下見）中の案内を、
/// 左手コントローラーのすぐ上に浮かぶ小さなパネルへ表示する。パネルは左手に追従し、常に顔の方を向くので、
/// 左手を持ち上げればいつでも状況と次の行動を確かめられる。
/// デバッグ用の設定（VRDebugSettings.ShowFrameRate）がオンなら、パネルの一番上に現在のフレームレートも出す。
/// 表示している間、VRHud（視野内のパネル）は HUD を出さない。左手の追跡が途切れている間などは
/// VRHud 側に表示される。キーパッドなど選んで押す UI が出ている間は、その UI に重ならないよう隠す。
/// </summary>
[DisallowMultipleComponent]
public sealed class VRLeftHandHud : MonoBehaviour
{
    // 持ち上げた左手（目から 0.4m 前後）で見る想定。幅 0.24m で、やることの文字の高さは約 1.7°。
    const float PanelWidthMeters = 0.24f;
    const float PanelWidthPixels = 720f;
    const float FontSize = 40f;
    // 経過時間と火災状況は、やることより一回り小さくして上にまとめる。
    const float StatusFontSize = 32f;
    const float Padding = 20f;
    const float RowSpacing = 8f;
    // コントローラー（グリップの位置）から見た目で上へ離す距離。リングに重ならないようにする。
    const float GapAboveHand = 0.1f;
    const string ElapsedTimeLabel = "経過時間 ";
    const string ReconMenuHint =
        "<size=80%><color=#C8CDD3>左手のメニューボタン：一時停止（タイトルへ戻る）</color></size>";
    static readonly Color BackgroundColor = new Color(0f, 0f, 0f, 0.62f);
    static readonly Color DividerColor = new Color(1f, 1f, 1f, 0.3f);

    // フレームレート（デバッグ表示）。この間隔で数えたフレーム数から平均を出し、表示を書き換える。
    const float FrameRateFontSize = 28f;
    const float FrameRateSampleSeconds = 0.5f;
    // ディスプレイのリフレッシュレートに対して、95% 以上なら緑、80% 以上なら黄、それより下なら赤。
    const float FrameRateGoodRatio = 0.95f;
    const float FrameRateWarnRatio = 0.8f;
    static readonly Color FrameRateGoodColor = new Color(0.55f, 1f, 0.55f);
    static readonly Color FrameRateWarnColor = new Color(1f, 0.85f, 0.3f);
    static readonly Color FrameRateBadColor = new Color(1f, 0.45f, 0.4f);
    static readonly List<XRDisplaySubsystem> displays = new List<XRDisplaySubsystem>();

    static VRLeftHandHud instance;

    GameSceneUIController controller;
    Canvas canvas;
    TextMeshProUGUI frameRateRow;
    int frameRateSampleFrames;
    float frameRateSampleSeconds;
    string frameRateText;
    Color frameRateColor = Color.white;
    TextMeshProUGUI timeRow;
    TextMeshProUGUI situationRow;
    GameObject divider;
    TextMeshProUGUI toDoRow;
    readonly List<TMP_Text> reconTexts = new List<TMP_Text>();

    /// <summary>左手のパネルに HUD を表示しているなら true。</summary>
    public static bool IsShowing =>
        instance != null && instance.canvas != null && instance.canvas.gameObject.activeInHierarchy;

    /// <summary>
    /// 左手のパネルの Canvas なら true。左手に追従させるため常駐オブジェクトの外（XR リグ）に
    /// 置いているので、VRUIAdapter が既存の UI と間違えないよう判別に使う。
    /// </summary>
    public static bool IsHandPanel(Canvas candidate) =>
        instance != null && instance.canvas != null && instance.canvas == candidate;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        instance = null;
    }

    void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(this);
            return;
        }

        instance = this;
    }

    void OnDestroy()
    {
        if (instance == this)
        {
            instance = null;
        }
    }

    void LateUpdate()
    {
        // パネルを隠している間も数えておき、左手を上げたらすぐ正しい値を出せるようにする。
        SampleFrameRate();

        VRPlayerRig rig = VRPlayerRig.Active;
        Transform hand = rig != null ? rig.LeftController : null;
        Camera head = rig != null ? rig.HeadCamera : null;
        if (!VRInput.IsActive || hand == null || !hand.gameObject.activeInHierarchy || head == null ||
            VRUINavigator.HasNavigableUI)
        {
            SetVisible(false);
            return;
        }

        GameObject hudPanel = FindActiveHudPanel();
        if (hudPanel == null)
        {
            SetVisible(false);
            return;
        }

        EnsurePanel(hand);
        SetVisible(true);
        MirrorTexts(hudPanel);
        PlaceAboveHand(hand, head.transform);
    }

    /// <summary>
    /// 表示中の HUD（訓練中は UIforPractice、マップ確認中は UIforRecon）。リザルトの間などは null。
    /// </summary>
    GameObject FindActiveHudPanel()
    {
        if (controller == null)
        {
            controller = FindAnyObjectByType<GameSceneUIController>();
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

    void EnsurePanel(Transform hand)
    {
        // パネルは XR リグと一緒に破棄されるので、シーンが変わったら作り直す。
        if (canvas == null)
        {
            CreatePanel();
        }

        // 左手の子にして、描画直前に更新されるコントローラーの姿勢へそのまま追従させる。
        if (canvas.transform.parent != hand)
        {
            canvas.transform.SetParent(hand, false);
            canvas.transform.localScale = Vector3.one *
                (PanelWidthMeters / PanelWidthPixels / Mathf.Max(hand.lossyScale.x, 0.0001f));
        }
    }

    void CreatePanel()
    {
        GameObject root = new GameObject("VR Left Hand HUD", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
        canvas = root.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.sortingOrder = VRUIOverlay.SortingOrder;
        root.GetComponent<CanvasScaler>().dynamicPixelsPerUnit = 2f;

        // 下端を手の上に置き、行数が増えたら上へ伸ばす。
        RectTransform rootRect = (RectTransform)root.transform;
        rootRect.sizeDelta = new Vector2(PanelWidthPixels, 10f);
        rootRect.pivot = new Vector2(0.5f, 0f);

        GameObject panelObject = new GameObject(
            "Panel",
            typeof(RectTransform),
            typeof(Image),
            typeof(VerticalLayoutGroup),
            typeof(ContentSizeFitter));
        panelObject.transform.SetParent(root.transform, false);
        RectTransform panel = (RectTransform)panelObject.transform;
        panel.anchorMin = new Vector2(0f, 0f);
        panel.anchorMax = new Vector2(1f, 0f);
        panel.pivot = new Vector2(0.5f, 0f);
        panel.anchoredPosition = Vector2.zero;
        panelObject.GetComponent<Image>().color = BackgroundColor;
        panelObject.GetComponent<Image>().raycastTarget = false;

        VerticalLayoutGroup layout = panelObject.GetComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset((int)Padding, (int)Padding, (int)Padding, (int)Padding);
        layout.spacing = RowSpacing;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        panelObject.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        // 上からフレームレート（デバッグ表示）、経過時間・火災状況、区切り線、やること。
        frameRateRow = CreateRow(panel, "FrameRate", FrameRateFontSize);
        timeRow = CreateRow(panel, "Time", StatusFontSize);
        situationRow = CreateRow(panel, "Situation", StatusFontSize);
        divider = CreateDivider(panel);
        toDoRow = CreateRow(panel, "ToDo", FontSize);

        // レイ（XRI）が当たらないよう GraphicRaycaster は付けない。
        VRUIOverlay.Apply(root.transform);
        Debug.Log("[VR] 訓練中・マップ確認中の HUD を左手のパネルに表示します。", root);
    }

    static TextMeshProUGUI CreateRow(Transform panel, string name, float fontSize)
    {
        GameObject rowObject = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
        rowObject.transform.SetParent(panel, false);
        TextMeshProUGUI row = rowObject.GetComponent<TextMeshProUGUI>();
        row.fontSize = fontSize;
        row.enableAutoSizing = false;
        row.alignment = TextAlignmentOptions.TopLeft;
        row.textWrappingMode = TextWrappingModes.Normal;
        row.overflowMode = TextOverflowModes.Overflow;
        row.raycastTarget = false;
        row.richText = true;
        return row;
    }

    static GameObject CreateDivider(Transform panel)
    {
        GameObject dividerObject = new GameObject("Divider", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
        dividerObject.transform.SetParent(panel, false);
        Image image = dividerObject.GetComponent<Image>();
        image.color = DividerColor;
        image.raycastTarget = false;
        dividerObject.GetComponent<LayoutElement>().preferredHeight = 2f;
        return dividerObject;
    }

    void MirrorTexts(GameObject hudPanel)
    {
        bool fontChanged = false;
        if (hudPanel == controller.UIforPractice)
        {
            MirrorPracticeTexts(ref fontChanged);
        }
        else
        {
            MirrorReconTexts(hudPanel, ref fontChanged);
        }

        ShowFrameRate(ref fontChanged);

        if (fontChanged)
        {
            // フォントを替えるとマテリアルも戻るので、最前面描画をかけ直す。
            VRUIOverlay.Apply(canvas.transform);
        }
    }

    void MirrorPracticeTexts(ref bool fontChanged)
    {
        TMP_Text time = controller.TimeDisplay;
        bool hasTime = Mirror(
            timeRow, time, HasText(time) ? ElapsedTimeLabel + time.text : null, ref fontChanged);
        bool hasSituation = Mirror(
            situationRow, controller.Situation, TextOf(controller.Situation), ref fontChanged);
        bool hasToDo = Mirror(toDoRow, controller.ToDo, TextOf(controller.ToDo), ref fontChanged);
        SetActive(divider, hasToDo && (hasTime || hasSituation));
    }

    /// <summary>マップ確認（下見）中の HUD は案内文だけなので、上から順にやることの行へまとめて写す。</summary>
    void MirrorReconTexts(GameObject hudPanel, ref bool fontChanged)
    {
        SetActive(timeRow.gameObject, false);
        SetActive(situationRow.gameObject, false);
        SetActive(divider, false);

        hudPanel.GetComponentsInChildren(reconTexts);
        reconTexts.RemoveAll(text => !HasText(text));
        reconTexts.Sort((a, b) => b.rectTransform.position.y.CompareTo(a.rectTransform.position.y));

        string joined = null;
        foreach (TMP_Text text in reconTexts)
        {
            joined = joined == null ? text.text : joined + "\n" + text.text;
        }

        // 一時停止メニュー（タイトルへ戻る）は VR では左手のメニューボタンで開く。
        joined = joined == null ? ReconMenuHint : joined + "\n" + ReconMenuHint;
        Mirror(toDoRow, reconTexts.Count > 0 ? reconTexts[0] : null, joined, ref fontChanged);
    }

    /// <summary>
    /// 文字を行へ写す。フォントと色は style（元の HUD の文字）に合わせる。
    /// 写す文字がなければ行を隠し、false を返す。
    /// </summary>
    static bool Mirror(TextMeshProUGUI row, TMP_Text style, string text, ref bool fontChanged)
    {
        bool used = style != null && !string.IsNullOrWhiteSpace(text);
        SetActive(row.gameObject, used);
        if (!used)
        {
            return false;
        }

        if (row.font != style.font)
        {
            row.font = style.font;
            fontChanged = true;
        }

        if (row.text != text)
        {
            row.text = text;
        }

        row.color = style.color;
        return true;
    }

    /// <summary>
    /// フレーム数と経過時間（実時間）を数え、FrameRateSampleSeconds ごとに平均のフレームレートと
    /// 1 フレームの時間を表示用の文字にする。設定がオフの間は数えない。
    /// </summary>
    void SampleFrameRate()
    {
        if (!VRDebugSettings.ShowFrameRate)
        {
            frameRateSampleFrames = 0;
            frameRateSampleSeconds = 0f;
            frameRateText = null;
            return;
        }

        frameRateSampleFrames++;
        frameRateSampleSeconds += Time.unscaledDeltaTime;
        if (frameRateSampleSeconds < FrameRateSampleSeconds)
        {
            return;
        }

        float fps = frameRateSampleFrames / frameRateSampleSeconds;
        float frameMilliseconds = frameRateSampleSeconds * 1000f / frameRateSampleFrames;
        frameRateSampleFrames = 0;
        frameRateSampleSeconds = 0f;

        float refreshRate = GetDisplayRefreshRate();
        if (refreshRate > 0f)
        {
            frameRateText = "FPS " + fps.ToString("F0") + " / " + refreshRate.ToString("F0") + "Hz  " +
                            frameMilliseconds.ToString("F1") + "ms";
            frameRateColor = fps >= refreshRate * FrameRateGoodRatio ? FrameRateGoodColor
                : fps >= refreshRate * FrameRateWarnRatio ? FrameRateWarnColor
                : FrameRateBadColor;
        }
        else
        {
            frameRateText = "FPS " + fps.ToString("F0") + "  " + frameMilliseconds.ToString("F1") + "ms";
            frameRateColor = Color.white;
        }
    }

    /// <summary>動作中の XR ディスプレイのリフレッシュレート（Hz）。取得できなければ 0。</summary>
    static float GetDisplayRefreshRate()
    {
        displays.Clear();
        SubsystemManager.GetSubsystems(displays);
        foreach (XRDisplaySubsystem display in displays)
        {
            if (display.running && display.TryGetDisplayRefreshRate(out float refreshRate) && refreshRate > 0f)
            {
                return refreshRate;
            }
        }

        return 0f;
    }

    /// <summary>フレームレートの行を表示する。フォントは HUD の文字に合わせ、色はフレームレートの良し悪しで変える。</summary>
    void ShowFrameRate(ref bool fontChanged)
    {
        bool show = VRDebugSettings.ShowFrameRate && frameRateText != null;
        SetActive(frameRateRow.gameObject, show);
        if (!show)
        {
            return;
        }

        TMP_Text style = controller.TimeDisplay != null ? controller.TimeDisplay : controller.ToDo;
        if (style != null && frameRateRow.font != style.font)
        {
            frameRateRow.font = style.font;
            fontChanged = true;
        }

        if (frameRateRow.text != frameRateText)
        {
            frameRateRow.text = frameRateText;
        }

        frameRateRow.color = frameRateColor;
    }

    static bool HasText(TMP_Text text) => text != null && !string.IsNullOrWhiteSpace(text.text);

    static string TextOf(TMP_Text text) => text != null ? text.text : null;

    static void SetActive(GameObject target, bool active)
    {
        if (target.activeSelf != active)
        {
            target.SetActive(active);
        }
    }

    /// <summary>見た目で手のすぐ上に置き、文字が読めるよう顔の方へ向ける（頭の傾きに合わせて立てる）。</summary>
    void PlaceAboveHand(Transform hand, Transform head)
    {
        Vector3 position = hand.position + head.up * GapAboveHand;
        Vector3 forward = position - head.position;
        canvas.transform.position = position;
        if (forward.sqrMagnitude > 0.0001f)
        {
            canvas.transform.rotation = Quaternion.LookRotation(forward, head.up);
        }
    }

    void SetVisible(bool visible)
    {
        if (canvas != null)
        {
            SetActive(canvas.gameObject, visible);
        }
    }
}
