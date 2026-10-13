using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// XR 動作中、訓練中の HUD（経過時間・火災状況・今やること）を、左手コントローラーのすぐ上に浮かぶ
/// 小さなパネルへ表示する。パネルは左手に追従し、常に顔の方を向くので、左手を持ち上げれば
/// いつでも状況と次の行動を確かめられる。
/// 表示している間、VRHud（視野内のパネル）は訓練中の HUD を出さない。左手の追跡が途切れている間などは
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
    static readonly Color BackgroundColor = new Color(0f, 0f, 0f, 0.62f);
    static readonly Color DividerColor = new Color(1f, 1f, 1f, 0.3f);

    static VRLeftHandHud instance;

    GameSceneUIController controller;
    Canvas canvas;
    TextMeshProUGUI timeRow;
    TextMeshProUGUI situationRow;
    GameObject divider;
    TextMeshProUGUI toDoRow;

    /// <summary>左手のパネルに訓練中の HUD を表示しているなら true。</summary>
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
        VRPlayerRig rig = VRPlayerRig.Active;
        Transform hand = rig != null ? rig.LeftController : null;
        Camera head = rig != null ? rig.HeadCamera : null;
        if (!VRInput.IsActive || hand == null || !hand.gameObject.activeInHierarchy || head == null ||
            VRUINavigator.HasNavigableUI || !IsPracticeHudShown())
        {
            SetVisible(false);
            return;
        }

        EnsurePanel(hand);
        SetVisible(true);
        MirrorTexts();
        PlaceAboveHand(hand, head.transform);
    }

    /// <summary>訓練中（UIforPractice の表示中）なら true。下見モードやリザルトの間は false。</summary>
    bool IsPracticeHudShown()
    {
        if (controller == null)
        {
            controller = FindAnyObjectByType<GameSceneUIController>();
            if (controller == null)
            {
                return false;
            }
        }

        return controller.UIforPractice != null && controller.UIforPractice.activeInHierarchy;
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

        // 上から経過時間・火災状況、区切り線、やること。
        timeRow = CreateRow(panel, "Time", StatusFontSize);
        situationRow = CreateRow(panel, "Situation", StatusFontSize);
        divider = CreateDivider(panel);
        toDoRow = CreateRow(panel, "ToDo", FontSize);

        // レイ（XRI）が当たらないよう GraphicRaycaster は付けない。
        VRUIOverlay.Apply(root.transform);
        Debug.Log("[VR] 訓練中の経過時間・火災状況・今やることを左手のパネルに表示します。", root);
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

    void MirrorTexts()
    {
        bool fontChanged = false;
        bool hasTime = Mirror(timeRow, controller.TimeDisplay, ElapsedTimeLabel, ref fontChanged);
        bool hasSituation = Mirror(situationRow, controller.Situation, string.Empty, ref fontChanged);
        bool hasToDo = Mirror(toDoRow, controller.ToDo, string.Empty, ref fontChanged);
        SetActive(divider, hasToDo && (hasTime || hasSituation));

        if (fontChanged)
        {
            // フォントを替えるとマテリアルも戻るので、最前面描画をかけ直す。
            VRUIOverlay.Apply(canvas.transform);
        }
    }

    /// <summary>元の HUD の文字を、頭に prefix を付けて行へ写す。写す文字がなければ行を隠し、false を返す。</summary>
    static bool Mirror(TextMeshProUGUI row, TMP_Text source, string prefix, ref bool fontChanged)
    {
        bool used = source != null && !string.IsNullOrWhiteSpace(source.text);
        SetActive(row.gameObject, used);
        if (!used)
        {
            return false;
        }

        if (row.font != source.font)
        {
            row.font = source.font;
            fontChanged = true;
        }

        string text = prefix + source.text;
        if (row.text != text)
        {
            row.text = text;
        }

        row.color = source.color;
        return true;
    }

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
