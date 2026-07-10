using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

public class PlayerCustomerCommand : MonoBehaviour
{
    public Camera aimCamera;
    public float commandRadius = 5f;
    public KeyCode commandKey = KeyCode.E;
    public Color crosshairColor = Color.white;
    public float crosshairLength = 10f;
    public float crosshairGap = 4f;
    public float crosshairThickness = 2f;

    void Awake()
    {
        if (aimCamera == null)
        {
            aimCamera = GetComponentInChildren<Camera>();
        }

        if (aimCamera == null)
        {
            aimCamera = Camera.main;
        }
    }

    void Update()
    {
        if (WasCommandPressed())
        {
            SendCustomerCommand();
        }
    }

    void SendCustomerCommand()
    {
        if (aimCamera == null)
        {
            return;
        }

        Vector3 aimDirection = aimCamera.transform.forward;
        aimDirection.y = 0f;

        if (aimDirection.sqrMagnitude <= 0.001f)
        {
            aimDirection = transform.forward;
            aimDirection.y = 0f;
        }

        SendCommandToNearbyCustomers(aimDirection);
    }

    void SendCommandToNearbyCustomers(Vector3 aimDirection)
    {
        CustomerMoveAction[] customerActions = FindObjectsOfType<CustomerMoveAction>();

        foreach (CustomerMoveAction action in customerActions)
        {
            if (action == null)
            {
                continue;
            }

            float distance = Vector3.Distance(transform.position, action.transform.position);

            if (distance <= commandRadius)
            {
                action.MoveInDirection(aimDirection);
            }
        }
    }

    bool WasCommandPressed()
    {
#if ENABLE_INPUT_SYSTEM
        if (Keyboard.current != null)
        {
            return Keyboard.current.eKey.wasPressedThisFrame;
        }
#endif

#if ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetKeyDown(commandKey);
#else
        return false;
#endif
    }

    void OnGUI()
    {
        DrawCrosshair();
    }

    void DrawCrosshair()
    {
        Color previousColor = GUI.color;
        GUI.color = crosshairColor;

        float centerX = Screen.width * 0.5f;
        float centerY = Screen.height * 0.5f;

        GUI.DrawTexture(new Rect(centerX - crosshairGap - crosshairLength, centerY - crosshairThickness * 0.5f, crosshairLength, crosshairThickness), Texture2D.whiteTexture);
        GUI.DrawTexture(new Rect(centerX + crosshairGap, centerY - crosshairThickness * 0.5f, crosshairLength, crosshairThickness), Texture2D.whiteTexture);
        GUI.DrawTexture(new Rect(centerX - crosshairThickness * 0.5f, centerY - crosshairGap - crosshairLength, crosshairThickness, crosshairLength), Texture2D.whiteTexture);
        GUI.DrawTexture(new Rect(centerX - crosshairThickness * 0.5f, centerY + crosshairGap, crosshairThickness, crosshairLength), Texture2D.whiteTexture);

        GUI.color = previousColor;
    }
}
