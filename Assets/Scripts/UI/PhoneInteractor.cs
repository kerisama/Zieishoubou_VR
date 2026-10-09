using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Opens the emergency keypad when this phone prefab is clicked while aimed at.
/// </summary>
public sealed class PhoneInteractor : MonoBehaviour
{
    [SerializeField] float interactionRange = 3f;

    Camera interactionCamera;
    KeypadController keypadController;

    void Start()
    {
        interactionCamera = Camera.main;
        keypadController = KeypadController.EnsureForScene(gameObject.scene);
    }

    void Update()
    {
        if (keypadController != null && (keypadController.IsOpen || keypadController.IsCallActive))
        {
            return;
        }

        if (!WasPhoneUsePressed() || !IsAimedAtThisPhone())
        {
            return;
        }

        if (keypadController == null)
        {
            keypadController = KeypadController.EnsureForScene(gameObject.scene);
        }

        if (keypadController != null)
        {
            keypadController.Open();
        }
    }

    bool IsAimedAtThisPhone()
    {
        if (interactionCamera == null)
        {
            interactionCamera = Camera.main;
        }

        if (interactionCamera == null)
        {
            return false;
        }

        Ray ray = MetaQuestInput.GetInteractionRay(interactionCamera);
        RaycastHit[] hits = Physics.RaycastAll(
            ray,
            interactionRange,
            Physics.DefaultRaycastLayers,
            QueryTriggerInteraction.Ignore);
        System.Array.Sort(hits, CompareRaycastHitDistance);

        Transform cameraRoot = interactionCamera.transform.root;
        foreach (RaycastHit hit in hits)
        {
            if (hit.collider == null)
            {
                continue;
            }

            Transform hitTransform = hit.collider.transform;
            if (hitTransform == cameraRoot || hitTransform.IsChildOf(cameraRoot))
            {
                // The camera can start inside the player's own colliders.
                continue;
            }

            PhoneInteractor hitPhone =
                hitTransform.GetComponentInParent<PhoneInteractor>(true);
            return hitPhone == this;
        }

        return false;
    }

    static int CompareRaycastHitDistance(RaycastHit left, RaycastHit right)
    {
        return left.distance.CompareTo(right.distance);
    }

    static bool WasPhoneUsePressed()
    {
        if (MetaQuestInput.IsActive)
        {
            return MetaQuestInput.YPressedThisFrame;
        }

#if ENABLE_INPUT_SYSTEM
        if (Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame)
        {
            return true;
        }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetMouseButtonDown(0);
#else
        return false;
#endif
    }
}
