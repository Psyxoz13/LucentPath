using UnityEngine;
using UnityEngine.InputSystem;

public class CameraControl : MonoBehaviour
{
    [SerializeField] private float _moveSpeed = 10f;
    [SerializeField] private float _sprintMultiplier = 3f;
    [SerializeField] private float _slowMultiplier = .25f;
    [SerializeField] private float _lookSensitivity = .15f;
    [SerializeField] private bool _isLookOnlyWhileRightMousePressed = true;

    private float _yaw;
    private float _pitch;

    private void Awake()
    {
        Vector3 euler = transform.eulerAngles;

        _yaw = euler.y;
        _pitch = euler.x;
    }

    private void Update()
    {
        Keyboard keyboard = Keyboard.current;
        Mouse mouse = Mouse.current;

        if (keyboard == null || mouse == null)
        {
            return;
        }

        bool canLook = _isLookOnlyWhileRightMousePressed == false || mouse.rightButton.isPressed;

        if (canLook)
        {
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;

            Vector2 delta = mouse.delta.ReadValue();

            _yaw += delta.x * _lookSensitivity;
            _pitch -= delta.y * _lookSensitivity;

            _pitch = Mathf.Clamp(_pitch, -89f, 89f);

            transform.rotation = Quaternion.Euler(_pitch, _yaw, 0f);
        }
        else
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        Vector3 move = Vector3.zero;

        if (keyboard.wKey.isPressed)
        {
            move += transform.forward;
        }

        if (keyboard.sKey.isPressed)
        {
            move -= transform.forward;
        }

        if (keyboard.dKey.isPressed)
        {
            move += transform.right;
        }

        if (keyboard.aKey.isPressed)
        {
            move -= transform.right;
        }

        if (keyboard.eKey.isPressed)
        {
            move += transform.up;
        }

        if (keyboard.qKey.isPressed)
        {
            move -= transform.up;
        }

        float speed = _moveSpeed;

        if (keyboard.leftShiftKey.isPressed)
        {
            speed *= _sprintMultiplier;
        }

        if (keyboard.leftCtrlKey.isPressed)
        {
            speed *= _slowMultiplier;
        }

        if (move.sqrMagnitude > 1f)
        {
            move.Normalize();
        }

        transform.position += move * speed * Time.deltaTime;
    }

    private void OnDisable()
    {
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }
}