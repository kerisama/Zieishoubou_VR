using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

[RequireComponent(typeof(Rigidbody))]
public class PlayerMovement : MonoBehaviour
{
    // 既存シーン／Prefabとの参照互換性のため残す。移動はRigidbodyへ一本化する。
    public CharacterController controller;
    public Rigidbody body;
    public float speed = 12f;
    [Tooltip("Comfort-oriented movement speed used while a headset is active.")]
    public float vrSpeed = 2.5f;
    [Tooltip("Movement is relative to this transform. The XR rig assigns the HMD camera.")]
    public Transform movementOrientation;

    Vector2 moveInput;

    void Awake()
    {
        if (body == null)
        {
            body = GetComponent<Rigidbody>();
        }

        if (body == null)
        {
            body = gameObject.AddComponent<Rigidbody>();
        }

        body.useGravity = true;
        body.isKinematic = false;
        body.interpolation = RigidbodyInterpolation.Interpolate;
        body.constraints |= RigidbodyConstraints.FreezeRotation;

        if (controller == null)
        {
            controller = GetComponent<CharacterController>();
        }

        // CharacterController.Moveと物理演算が同時に座標を更新しないようにする。
        if (controller != null)
        {
            controller.enabled = false;
        }
    }

    void Update()
    {
        moveInput = GetMoveInput();
    }

    void FixedUpdate()
    {
        if (body == null || body.isKinematic)
        {
            return;
        }

        Transform orientation = movementOrientation != null ? movementOrientation : transform;
        Vector3 forward = orientation.forward;
        Vector3 right = orientation.right;
        forward.y = 0f;
        right.y = 0f;
        forward.Normalize();
        right.Normalize();

        Vector3 move = right * moveInput.x + forward * moveInput.y;
        move.y = 0f;
        float movementSpeed = VRInput.IsActive ? vrSpeed : speed;
        move = Vector3.ClampMagnitude(move, 1f) * movementSpeed;

        // 水平移動だけを操作し、Y速度は重力と衝突応答に任せる。
        Vector3 velocity = body.linearVelocity;
        velocity.x = move.x;
        velocity.z = move.z;
        body.linearVelocity = velocity;
    }

    void OnDisable()
    {
        moveInput = Vector2.zero;
        if (body == null || body.isKinematic)
        {
            return;
        }

        Vector3 velocity = body.linearVelocity;
        velocity.x = 0f;
        velocity.z = 0f;
        body.linearVelocity = velocity;
    }

    Vector2 GetMoveInput()
    {
        if (VRInput.IsActive)
        {
            // UI の項目を選べる間は、スティックを UI の選択に使う。
            return VRUINavigator.HasNavigableUI
                ? Vector2.zero
                : Vector2.ClampMagnitude(VRInput.LeftStick, 1f);
        }

#if ENABLE_INPUT_SYSTEM
        if (Keyboard.current != null)
        {
            Vector2 input = Vector2.zero;

            if (Keyboard.current.aKey.isPressed || Keyboard.current.leftArrowKey.isPressed)
            {
                input.x -= 1f;
            }

            if (Keyboard.current.dKey.isPressed || Keyboard.current.rightArrowKey.isPressed)
            {
                input.x += 1f;
            }

            if (Keyboard.current.sKey.isPressed || Keyboard.current.downArrowKey.isPressed)
            {
                input.y -= 1f;
            }

            if (Keyboard.current.wKey.isPressed || Keyboard.current.upArrowKey.isPressed)
            {
                input.y += 1f;
            }

            return Vector2.ClampMagnitude(input, 1f);
        }
#endif

#if ENABLE_LEGACY_INPUT_MANAGER
        return Vector2.ClampMagnitude(new Vector2(Input.GetAxis("Horizontal"), Input.GetAxis("Vertical")), 1f);
#else
        return Vector2.zero;
#endif
    }
}
