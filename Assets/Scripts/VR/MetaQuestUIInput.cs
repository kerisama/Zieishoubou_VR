using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Drives existing screen-space UI with a Quest controller ray and the right trigger.
/// This keeps the title screen and telephone keypad usable inside the headset.
/// </summary>
[DefaultExecutionOrder(-8000)]
[DisallowMultipleComponent]
public sealed class MetaQuestUIInput : MonoBehaviour
{
    static MetaQuestUIInput instance;

    readonly List<RaycastResult> raycastResults = new List<RaycastResult>();
    PointerEventData pointerData;
    EventSystem pointerEventSystem;
    GameObject currentTarget;
    GameObject pressedTarget;
    RectTransform cursorRect;
    Canvas cursorCanvas;
    Camera boundCamera;
    Vector2 previousPosition;
    float nextCanvasRefresh;

    public static bool ShouldBlockWorldTrigger =>
        instance != null && instance.IsOverInteractiveUi();

    void Awake()
    {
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
        if (!MetaQuestInput.IsActive)
        {
            SetCursorVisible(false);
            return;
        }

        Camera camera = Camera.main;
        if (camera == null)
        {
            return;
        }

        if (boundCamera != camera || Time.unscaledTime >= nextCanvasRefresh)
        {
            boundCamera = camera;
            BindOverlayCanvases(camera);
            EnsureCursor(camera);
            nextCanvasRefresh = Time.unscaledTime + 1f;
        }

        EnsureEventSystem();
        if (EventSystem.current == null)
        {
            return;
        }

        Vector2 screenPosition = GetControllerScreenPosition(camera);
        MoveCursor(screenPosition);
        UpdatePointer(screenPosition);
    }

    static void EnsureEventSystem()
    {
        if (EventSystem.current != null)
        {
            return;
        }

        new GameObject("EventSystem", typeof(EventSystem));
    }

    void BindOverlayCanvases(Camera camera)
    {
        Canvas[] canvases = FindObjectsByType<Canvas>(
            FindObjectsInactive.Include);
        for (int index = 0; index < canvases.Length; index++)
        {
            Canvas canvas = canvases[index];
            if (canvas == null || canvas == cursorCanvas)
            {
                continue;
            }

            if (canvas.renderMode == RenderMode.ScreenSpaceOverlay)
            {
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = camera;
                canvas.planeDistance = 1f;
            }
            else if (canvas.renderMode == RenderMode.ScreenSpaceCamera &&
                     canvas.worldCamera == null)
            {
                canvas.worldCamera = camera;
            }
        }
    }

    void EnsureCursor(Camera camera)
    {
        if (cursorCanvas != null)
        {
            cursorCanvas.worldCamera = camera;
            return;
        }

        GameObject canvasObject = new GameObject(
            "Quest Controller Cursor",
            typeof(RectTransform),
            typeof(Canvas),
            typeof(CanvasScaler),
            typeof(GraphicRaycaster));
        canvasObject.transform.SetParent(transform, false);
        cursorCanvas = canvasObject.GetComponent<Canvas>();
        cursorCanvas.renderMode = RenderMode.ScreenSpaceCamera;
        cursorCanvas.worldCamera = camera;
        cursorCanvas.planeDistance = 0.5f;
        cursorCanvas.sortingOrder = short.MaxValue;

        CanvasScaler scaler = canvasObject.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        GameObject cursorObject = new GameObject(
            "Pointer",
            typeof(RectTransform),
            typeof(CanvasRenderer),
            typeof(Image));
        cursorObject.transform.SetParent(canvasObject.transform, false);
        cursorRect = cursorObject.GetComponent<RectTransform>();
        cursorRect.anchorMin = Vector2.zero;
        cursorRect.anchorMax = Vector2.zero;
        cursorRect.pivot = new Vector2(0.5f, 0.5f);
        cursorRect.sizeDelta = new Vector2(18f, 18f);

        Image image = cursorObject.GetComponent<Image>();
        image.color = new Color(0.1f, 0.9f, 1f, 0.95f);
        image.raycastTarget = false;
    }

    Vector2 GetControllerScreenPosition(Camera camera)
    {
        Ray ray = MetaQuestInput.GetInteractionRay(camera);
        Vector3 screenPoint = camera.WorldToScreenPoint(ray.origin + ray.direction * 5f);
        if (screenPoint.z <= 0f)
        {
            return new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
        }

        return new Vector2(
            Mathf.Clamp(screenPoint.x, 0f, Screen.width),
            Mathf.Clamp(screenPoint.y, 0f, Screen.height));
    }

    void MoveCursor(Vector2 screenPosition)
    {
        if (cursorRect == null)
        {
            return;
        }

        RectTransform canvasRect = cursorCanvas.transform as RectTransform;
        RectTransformUtility.ScreenPointToLocalPointInRectangle(
            canvasRect,
            screenPosition,
            cursorCanvas.worldCamera,
            out Vector2 localPoint);
        cursorRect.anchoredPosition = localPoint;
        SetCursorVisible(true);
    }

    void UpdatePointer(Vector2 screenPosition)
    {
        if (pointerData == null || pointerEventSystem != EventSystem.current)
        {
            pointerEventSystem = EventSystem.current;
            pointerData = new PointerEventData(pointerEventSystem)
            {
                pointerId = -101,
                button = PointerEventData.InputButton.Left
            };
        }

        pointerData.Reset();
        pointerData.pointerId = -101;
        pointerData.button = PointerEventData.InputButton.Left;
        pointerData.position = screenPosition;
        pointerData.delta = screenPosition - previousPosition;
        previousPosition = screenPosition;

        raycastResults.Clear();
        EventSystem.current.RaycastAll(pointerData, raycastResults);
        pointerData.pointerCurrentRaycast = raycastResults.Count > 0
            ? raycastResults[0]
            : default;

        GameObject nextTarget = pointerData.pointerCurrentRaycast.gameObject;
        HandlePointerExitAndEnter(nextTarget);

        if (MetaQuestInput.TriggerPressedThisFrame)
        {
            Press(nextTarget);
        }

        if (MetaQuestInput.TriggerReleasedThisFrame)
        {
            Release(nextTarget);
        }
    }

    void HandlePointerExitAndEnter(GameObject nextTarget)
    {
        if (nextTarget == currentTarget)
        {
            return;
        }

        if (currentTarget != null)
        {
            ExecuteEvents.Execute(currentTarget, pointerData, ExecuteEvents.pointerExitHandler);
        }

        currentTarget = nextTarget;
        pointerData.pointerEnter = currentTarget;
        if (currentTarget != null)
        {
            ExecuteEvents.Execute(currentTarget, pointerData, ExecuteEvents.pointerEnterHandler);
        }
    }

    void Press(GameObject target)
    {
        if (target == null)
        {
            return;
        }

        pointerData.pressPosition = pointerData.position;
        pointerData.pointerPressRaycast = pointerData.pointerCurrentRaycast;
        pressedTarget = ExecuteEvents.ExecuteHierarchy(
            target,
            pointerData,
            ExecuteEvents.pointerDownHandler);
        if (pressedTarget == null)
        {
            pressedTarget = ExecuteEvents.GetEventHandler<IPointerClickHandler>(target);
        }

        pointerData.pointerPress = pressedTarget;
        pointerData.rawPointerPress = target;
        if (pressedTarget != null)
        {
            EventSystem.current.SetSelectedGameObject(pressedTarget, pointerData);
            MetaQuestInput.PulseRightController();
        }
    }

    void Release(GameObject target)
    {
        if (pressedTarget == null)
        {
            return;
        }

        ExecuteEvents.Execute(pressedTarget, pointerData, ExecuteEvents.pointerUpHandler);
        GameObject clickTarget = ExecuteEvents.GetEventHandler<IPointerClickHandler>(target);
        if (clickTarget == pressedTarget)
        {
            ExecuteEvents.Execute(pressedTarget, pointerData, ExecuteEvents.pointerClickHandler);
        }

        pressedTarget = null;
        pointerData.pointerPress = null;
        pointerData.rawPointerPress = null;
    }

    bool IsOverInteractiveUi()
    {
        return MetaQuestInput.IsActive &&
               currentTarget != null &&
               currentTarget.GetComponentInParent<Selectable>() != null;
    }

    void SetCursorVisible(bool visible)
    {
        if (cursorRect != null && cursorRect.gameObject.activeSelf != visible)
        {
            cursorRect.gameObject.SetActive(visible);
        }
    }
}
