using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// XR 動作中、コントローラーのスティックで UI の項目を選び、A ボタンで決定できるようにする。
/// 選択中の項目は黄色い枠で示す。レイが UI を指しているときは、レイの指す項目を A で押す。
/// </summary>
/// <remarks>
/// 選べる項目が画面に出ている間（タイトル、キーパッド、リザルトなど）は、
/// スティックと A を UI 操作に使うため、プレイヤーの移動・旋回・客への指示は止まる。
/// </remarks>
[DefaultExecutionOrder(-8900)]
[DisallowMultipleComponent]
public sealed class VRUINavigator : MonoBehaviour
{
    const float StickPressThreshold = 0.6f;
    const float StickReleaseThreshold = 0.3f;
    const float RepeatDelay = 0.45f;
    const float RepeatInterval = 0.15f;
    static readonly Color HighlightColor = new Color(1f, 0.82f, 0.1f, 1f);
    static readonly Vector2 HighlightDistance = new Vector2(6f, -6f);

    static VRUINavigator instance;

    readonly List<Selectable> navigableSelectables = new List<Selectable>();
    Selectable[] selectableBuffer = new Selectable[64];
    bool hasNavigableUI;
    bool stickHeld;
    MoveDirection heldDirection = MoveDirection.None;
    float nextRepeatTime;
    Selectable lastPointedSelectable;
    Selectable highlightedSelectable;
    Outline highlight;

    /// <summary>XR 動作中に、スティックで選べる UI 項目が画面に出ているなら true。</summary>
    public static bool HasNavigableUI => instance != null && instance.hasNavigableUI && VRInput.IsActive;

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

    void Update()
    {
        EventSystem eventSystem = EventSystem.current;
        if (!VRInput.IsActive || eventSystem == null)
        {
            SetNavigableUI(false);
            SetHighlight(null);
            return;
        }

        CollectNavigableSelectables();
        SetNavigableUI(navigableSelectables.Count > 0);
        if (!hasNavigableUI)
        {
            SetHighlight(null);
            return;
        }

        FollowPointer(eventSystem);
        Selectable selected = EnsureSelection(eventSystem);
        UpdateStickNavigation(eventSystem, selected);
        selected = GetSelected(eventSystem);

        // A ボタンは XRI の UI Press に依存させず、選択中の項目へ直接送る。
        // レイがボタンを指している場合は FollowPointer がその項目を選択済みにしている。
        if (selected != null && VRInput.APressedThisFrame)
        {
            ExecuteEvents.Execute(
                selected.gameObject,
                new BaseEventData(eventSystem),
                ExecuteEvents.submitHandler);
        }

        SetHighlight(GetSelected(eventSystem));
    }

    void CollectNavigableSelectables()
    {
        navigableSelectables.Clear();
        if (selectableBuffer.Length < Selectable.allSelectableCount)
        {
            selectableBuffer = new Selectable[Selectable.allSelectableCount * 2];
        }

        int count = Selectable.AllSelectablesNoAlloc(selectableBuffer);
        for (int index = 0; index < count; index++)
        {
            Selectable selectable = selectableBuffer[index];
            if (IsNavigable(selectable))
            {
                navigableSelectables.Add(selectable);
            }

            selectableBuffer[index] = null;
        }
    }

    static bool IsNavigable(Selectable selectable)
    {
        if (selectable == null || !selectable.isActiveAndEnabled || !selectable.IsInteractable())
        {
            return false;
        }

        // 透明にして隠しているだけの項目は選ばない。
        Graphic graphic = selectable.targetGraphic;
        return graphic == null || graphic.canvasRenderer.GetInheritedAlpha() > 0.01f;
    }

    void SetNavigableUI(bool value)
    {
        if (hasNavigableUI == value)
        {
            return;
        }

        hasNavigableUI = value;
        stickHeld = false;
        lastPointedSelectable = null;
        Debug.Log(value
            ? "[VR] UI 操作を開始しました（スティックで選択・A で決定、選べる項目 " + navigableSelectables.Count + " 個）。"
            : "[VR] UI 操作を終了しました。");
    }

    /// <summary>レイで指した項目を選択中にして、続けてスティックで隣へ移れるようにする。</summary>
    void FollowPointer(EventSystem eventSystem)
    {
        VRInput.TryGetPointedSelectable(out Selectable pointed);
        if (pointed != null && pointed != lastPointedSelectable && navigableSelectables.Contains(pointed))
        {
            eventSystem.SetSelectedGameObject(pointed.gameObject);
        }

        lastPointedSelectable = pointed;
    }

    Selectable EnsureSelection(EventSystem eventSystem)
    {
        Selectable selected = GetSelected(eventSystem);
        if (selected != null)
        {
            return selected;
        }

        // ゲーム側が選択を指定していなければ、見た目で一番上（同じ高さなら左）の項目を選ぶ。
        Selectable best = null;
        foreach (Selectable candidate in navigableSelectables)
        {
            if (best == null || IsBefore(candidate.transform.position, best.transform.position))
            {
                best = candidate;
            }
        }

        if (best != null)
        {
            eventSystem.SetSelectedGameObject(best.gameObject);
        }

        return best;
    }

    static bool IsBefore(Vector3 candidate, Vector3 current)
    {
        Transform head = Camera.main != null ? Camera.main.transform : null;
        Vector3 right = head != null ? head.right : Vector3.right;
        const float SameRowTolerance = 0.02f;
        if (Mathf.Abs(candidate.y - current.y) > SameRowTolerance)
        {
            return candidate.y > current.y;
        }

        return Vector3.Dot(candidate - current, right) < 0f;
    }

    Selectable GetSelected(EventSystem eventSystem)
    {
        GameObject selectedObject = eventSystem.currentSelectedGameObject;
        if (selectedObject == null)
        {
            return null;
        }

        Selectable selected = selectedObject.GetComponent<Selectable>();
        return selected != null && navigableSelectables.Contains(selected) ? selected : null;
    }

    void UpdateStickNavigation(EventSystem eventSystem, Selectable selected)
    {
        Vector2 left = VRInput.LeftStick;
        Vector2 right = VRInput.RightStick;
        Vector2 stick = left.sqrMagnitude >= right.sqrMagnitude ? left : right;

        if (stick.magnitude < StickReleaseThreshold)
        {
            stickHeld = false;
            return;
        }

        if (stick.magnitude < StickPressThreshold || selected == null)
        {
            return;
        }

        MoveDirection direction = Mathf.Abs(stick.x) > Mathf.Abs(stick.y)
            ? (stick.x > 0f ? MoveDirection.Right : MoveDirection.Left)
            : (stick.y > 0f ? MoveDirection.Up : MoveDirection.Down);
        float now = Time.unscaledTime;
        if (stickHeld && direction == heldDirection && now < nextRepeatTime)
        {
            return;
        }

        nextRepeatTime = now + (stickHeld && direction == heldDirection ? RepeatInterval : RepeatDelay);
        stickHeld = true;
        heldDirection = direction;
        Move(eventSystem, selected, direction, stick);
    }

    void Move(EventSystem eventSystem, Selectable selected, MoveDirection direction, Vector2 stick)
    {
        var axisEvent = new AxisEventData(eventSystem) { moveDir = direction, moveVector = stick };
        ExecuteEvents.Execute(selected.gameObject, axisEvent, ExecuteEvents.moveHandler);

        // ナビゲーションを無効にしている項目でも、画面上の位置関係で隣へ移れるようにする。
        if (eventSystem.currentSelectedGameObject == selected.gameObject &&
            selected.navigation.mode == Navigation.Mode.None)
        {
            Selectable next = FindNearestInDirection(selected, direction);
            if (next != null)
            {
                eventSystem.SetSelectedGameObject(next.gameObject);
            }
        }
    }

    Selectable FindNearestInDirection(Selectable from, MoveDirection direction)
    {
        Transform head = Camera.main != null ? Camera.main.transform : from.transform;
        Vector3 axis = direction == MoveDirection.Up ? head.up
            : direction == MoveDirection.Down ? -head.up
            : direction == MoveDirection.Right ? head.right
            : -head.right;

        Selectable best = null;
        float bestScore = float.MaxValue;
        foreach (Selectable candidate in navigableSelectables)
        {
            if (candidate == from)
            {
                continue;
            }

            Vector3 offset = candidate.transform.position - from.transform.position;
            float along = Vector3.Dot(offset, axis);
            if (along <= 0.001f)
            {
                continue;
            }

            // 進行方向の距離に、横ずれを重く足して最も近い項目を選ぶ。
            float score = along + (offset - axis * along).magnitude * 2f;
            if (score < bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }

        return best;
    }

    void SetHighlight(Selectable selectable)
    {
        if (highlightedSelectable == selectable && (selectable == null || highlight != null))
        {
            return;
        }

        if (highlight != null)
        {
            Destroy(highlight);
            highlight = null;
        }

        highlightedSelectable = selectable;
        Graphic graphic = selectable != null ? selectable.targetGraphic : null;
        if (graphic == null)
        {
            return;
        }

        highlight = graphic.gameObject.AddComponent<Outline>();
        highlight.effectColor = HighlightColor;
        highlight.effectDistance = HighlightDistance;
        highlight.useGraphicAlpha = false;
    }
}
