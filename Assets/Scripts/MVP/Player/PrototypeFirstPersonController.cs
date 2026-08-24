using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace VRTraining.MVP
{
    [RequireComponent(typeof(CharacterController))]
    public sealed class PrototypeFirstPersonController : MonoBehaviour
    {
        CharacterController characterController;
        Camera playerCamera;
        TrainingPrototypeController session;
        float pitch;
        float verticalVelocity;
        Vector3 lastPosition;

        public float MovementSpeed { get; set; } = 1.4f;
        public float LookSensitivity { get; set; } = 0.12f;
        public float SmokeSpeedMultiplier { get; set; } = 1f;
        public float CumulativeDistance { get; private set; }
        public bool IsMoving { get; private set; }
        public Camera PlayerCamera => playerCamera;

        public void Initialize(TrainingPrototypeController owner)
        {
            session = owner;
            characterController = GetComponent<CharacterController>();
            characterController.height = 1.8f;
            characterController.radius = 0.32f;
            characterController.center = new Vector3(0f, 0.9f, 0f);
            characterController.stepOffset = 0.32f;
            characterController.slopeLimit = 58f;

            var cameraObject = new GameObject("Main Camera");
            cameraObject.tag = "MainCamera";
            cameraObject.transform.SetParent(transform, false);
            cameraObject.transform.localPosition = new Vector3(0f, 1.62f, 0f);
            playerCamera = cameraObject.AddComponent<Camera>();
            playerCamera.fieldOfView = 72f;
            playerCamera.nearClipPlane = 0.05f;
            cameraObject.AddComponent<AudioListener>();
            lastPosition = transform.position;
        }

        public void Teleport(Vector3 position, float yaw)
        {
            if (characterController != null) characterController.enabled = false;
            transform.position = position;
            transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            pitch = 0f;
            if (playerCamera != null) playerCamera.transform.localRotation = Quaternion.identity;
            if (characterController != null) characterController.enabled = true;
            verticalVelocity = 0f;
            lastPosition = position;
        }

        public void SetTitleView()
        {
            Teleport(new Vector3(0f, 15f, -21f), 0f);
            if (playerCamera != null)
            {
                pitch = 24f;
                playerCamera.transform.localRotation = Quaternion.Euler(pitch, 0f, 0f);
            }
        }

        void Update()
        {
            if (session == null || !session.AcceptsPlayerMovement)
            {
                IsMoving = false;
                return;
            }

            Vector2 look = ReadLook();
            transform.Rotate(0f, look.x * LookSensitivity, 0f);
            pitch = Mathf.Clamp(pitch - look.y * LookSensitivity, -82f, 82f);
            playerCamera.transform.localRotation = Quaternion.Euler(pitch, 0f, 0f);

            Vector2 input = ReadMovement();
            Vector3 planar = transform.right * input.x + transform.forward * input.y;
            planar = Vector3.ClampMagnitude(planar, 1f);
            IsMoving = planar.sqrMagnitude > 0.001f;

            if (characterController.isGrounded && verticalVelocity < 0f)
            {
                verticalVelocity = -1.5f;
            }
            else
            {
                verticalVelocity += Physics.gravity.y * Time.deltaTime;
            }

            Vector3 movement = planar * MovementSpeed * SmokeSpeedMultiplier;
            movement.y = verticalVelocity;
            characterController.Move(movement * Time.deltaTime);

            Vector3 current = transform.position;
            Vector3 delta = current - lastPosition;
            delta.y = 0f;
            CumulativeDistance += delta.magnitude;
            lastPosition = current;
        }

        static Vector2 ReadMovement()
        {
#if ENABLE_INPUT_SYSTEM
            if (Keyboard.current != null)
            {
                Vector2 value = Vector2.zero;
                if (Keyboard.current.aKey.isPressed || Keyboard.current.leftArrowKey.isPressed) value.x -= 1f;
                if (Keyboard.current.dKey.isPressed || Keyboard.current.rightArrowKey.isPressed) value.x += 1f;
                if (Keyboard.current.sKey.isPressed || Keyboard.current.downArrowKey.isPressed) value.y -= 1f;
                if (Keyboard.current.wKey.isPressed || Keyboard.current.upArrowKey.isPressed) value.y += 1f;
                return Vector2.ClampMagnitude(value, 1f);
            }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            return Vector2.ClampMagnitude(
                new Vector2(Input.GetAxisRaw("Horizontal"), Input.GetAxisRaw("Vertical")), 1f);
#else
            return Vector2.zero;
#endif
        }

        static Vector2 ReadLook()
        {
#if ENABLE_INPUT_SYSTEM
            if (Mouse.current != null) return Mouse.current.delta.ReadValue();
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            return new Vector2(Input.GetAxis("Mouse X") * 10f, Input.GetAxis("Mouse Y") * 10f);
#else
            return Vector2.zero;
#endif
        }
    }
}
