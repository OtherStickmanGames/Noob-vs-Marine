//===========================================================================//
//                       FreeFlyCamera (Version 1.2)                         //
//                        (c) 2019 Sergey Stafeyev                           //
//===========================================================================//

using UnityEngine;

[RequireComponent(typeof(Camera))]
public class FreeFlyCamera : MonoBehaviour
{
    #region UI

    [Space]

    [SerializeField]
    [Tooltip("The script is currently active")]
    private bool _active = true;

    [Space]

    [SerializeField]
    [Tooltip("Camera rotation by mouse movement is active")]
    private bool _enableRotation = true;

    [SerializeField]
    [Tooltip("Sensitivity of mouse rotation")]
    private float _mouseSense = 1.8f;

    [Space]

    [SerializeField]
    [Tooltip("Camera zooming in/out by 'Mouse Scroll Wheel' is active")]
    private bool _enableTranslation = true;

    [SerializeField]
    [Tooltip("Velocity of camera zooming in/out when scroll speed adjustment is disabled")]
    private float _translationSpeed = 55f;

    [SerializeField]
    [Tooltip("Adjust flight speed multiplier with the mouse scroll wheel")]
    private bool _scrollAdjustsSpeed = true;

    [SerializeField]
    [Tooltip("Multiplicative speed step per mouse wheel notch")]
    private float _speedStepFactor = 1.18f;

    [SerializeField]
    [Tooltip("Minimum flight speed multiplier")]
    private float _minSpeedScale = 0.05f;

    [SerializeField]
    [Tooltip("Maximum flight speed multiplier")]
    private float _maxSpeedScale = 8f;

    [Space]

    [SerializeField]
    [Tooltip("Camera movement by 'W','A','S','D','Q','E' keys is active")]
    private bool _enableMovement = true;

    [SerializeField]
    [Tooltip("Camera movement speed")]
    private float _movementSpeed = 10f;

    [SerializeField]
    [Tooltip("Speed of the quick camera movement when holding the 'Left Shift' key")]
    private float _boostedSpeed = 50f;

    [SerializeField]
    [Tooltip("Boost speed")]
    private KeyCode _boostSpeed = KeyCode.LeftShift;

    [SerializeField]
    [Tooltip("Move up")]
    private KeyCode _moveUp = KeyCode.E;

    [SerializeField]
    [Tooltip("Move down")]
    private KeyCode _moveDown = KeyCode.Q;

    [Space]

    [SerializeField]
    [Tooltip("Smooth acceleration and deceleration during camera movement")]
    private bool _enableSpeedAcceleration = true;

    [SerializeField]
    [Tooltip("Legacy speed factor (kept for serialized compatibility)")]
    private float _speedAccelerationFactor = 1.5f;

    [SerializeField]
    [Tooltip("Exponential acceleration response while accelerating")]
    private float _accelerationSharpness = 14f;

    [SerializeField]
    [Tooltip("Exponential damping response when releasing movement keys")]
    private float _decelerationSharpness = 16f;

    [SerializeField]
    private float _pitchMin = -89f;

    [SerializeField]
    private float _pitchMax = 89f;

    [Space]

    [SerializeField]
    [Tooltip("This keypress will move the camera to initialization position")]
    private KeyCode _initPositonButton = KeyCode.R;

    #endregion UI

    private Vector3 _initPosition;
    private Vector3 _initRotation;
    private bool _hasAnchor;

    private float _yaw;
    private float _pitch;
    private bool _rotationInitialized;
    private float _speedScale = 1f;
    private Vector3 _velocity;

    public float SpeedScale
    {
        get => _speedScale;
        set => _speedScale = Mathf.Clamp(value, _minSpeedScale, _maxSpeedScale);
    }

    public float BaseMovementSpeed => _movementSpeed;
    public float BoostedMovementSpeed => _boostedSpeed;
    public Vector3 CurrentVelocity => _velocity;

#if UNITY_EDITOR
    private void OnValidate()
    {
        if (_boostedSpeed < _movementSpeed)
            _boostedSpeed = _movementSpeed;
        if (_speedStepFactor < 1.01f)
            _speedStepFactor = 1.01f;
        if (_minSpeedScale < 0.01f)
            _minSpeedScale = 0.01f;
        if (_maxSpeedScale < _minSpeedScale)
            _maxSpeedScale = _minSpeedScale;
        if (_pitchMin < -89.9f)
            _pitchMin = -89.9f;
        if (_pitchMax > 89.9f)
            _pitchMax = 89.9f;
        if (_pitchMax < _pitchMin)
            _pitchMax = _pitchMin;
    }
#endif

    private void Start()
    {
        if (!_hasAnchor)
            CaptureAnchor();
    }

    private void OnEnable()
    {
        if (!_hasAnchor)
            CaptureAnchor();
        else
            SyncRotationFromTransform();

        _velocity = Vector3.zero;
    }

    private void OnDisable()
    {
        _velocity = Vector3.zero;
    }

    /// <summary>
    /// Stores the current transform pose as the reset anchor and syncs yaw/pitch without jumping.
    /// </summary>
    public void CaptureAnchor()
    {
        _initPosition = transform.position;
        _initRotation = transform.eulerAngles;
        _hasAnchor = true;
        _velocity = Vector3.zero;
        SyncRotationFromTransform();
    }

    public void ResetSpeedScale()
    {
        _speedScale = 1f;
    }

    public void SyncRotationFromTransform()
    {
        Vector3 euler = transform.eulerAngles;
        _yaw = euler.y;
        _pitch = Mathf.Clamp(Mathf.DeltaAngle(0f, euler.x), _pitchMin, _pitchMax);
        _rotationInitialized = true;
    }

    private void Update()
    {
        if (!_active)
            return;

        Vector3 localMove = Vector3.zero;
        if (Input.GetKey(KeyCode.W)) localMove.z += 1f;
        if (Input.GetKey(KeyCode.S)) localMove.z -= 1f;
        if (Input.GetKey(KeyCode.D)) localMove.x += 1f;
        if (Input.GetKey(KeyCode.A)) localMove.x -= 1f;
        if (Input.GetKey(_moveUp)) localMove.y += 1f;
        if (Input.GetKey(_moveDown)) localMove.y -= 1f;

        Vector2 lookDelta = new Vector2(Input.GetAxis("Mouse X"), Input.GetAxis("Mouse Y"));
        float scrollDelta = Input.mouseScrollDelta.y;
        bool boost = Input.GetKey(_boostSpeed);
        bool resetPressed = Input.GetKeyDown(_initPositonButton);
        bool resetSpeedPressed = Input.GetMouseButtonDown(2);

        Step(Time.unscaledDeltaTime, localMove, boost, lookDelta, scrollDelta, resetPressed, resetSpeedPressed);
    }

    /// <summary>
    /// Advances camera rotation, speed scaling, and unscaled-time movement for one frame.
    /// </summary>
    public void Step(
        float unscaledDeltaTime,
        Vector3 localMoveAxes,
        bool boost,
        Vector2 lookDelta,
        float scrollDelta,
        bool resetPressed,
        bool resetSpeedPressed = false)
    {
        if (!_active)
            return;

        if (!_rotationInitialized)
            SyncRotationFromTransform();

        float dt = Mathf.Clamp(unscaledDeltaTime, 0f, 0.1f);

        if (resetSpeedPressed)
            _speedScale = 1f;

        if (Mathf.Abs(scrollDelta) > 0.0001f)
        {
            if (_scrollAdjustsSpeed)
            {
                _speedScale = Mathf.Clamp(
                    _speedScale * Mathf.Pow(_speedStepFactor, scrollDelta),
                    _minSpeedScale,
                    _maxSpeedScale);
            }
            else if (_enableTranslation)
            {
                transform.position += transform.forward * (scrollDelta * dt * _translationSpeed);
            }
        }

        if (_enableRotation && lookDelta.sqrMagnitude > 0f)
        {
            _yaw += lookDelta.x * _mouseSense;
            _pitch = Mathf.Clamp(_pitch - lookDelta.y * _mouseSense, _pitchMin, _pitchMax);
            transform.rotation = Quaternion.Euler(_pitch, _yaw, 0f);
        }

        if (resetPressed)
        {
            transform.position = _initPosition;
            transform.eulerAngles = _initRotation;
            SyncRotationFromTransform();
            _velocity = Vector3.zero;
            _speedScale = 1f;
            return;
        }

        if (!_enableMovement)
            return;

        if (localMoveAxes.sqrMagnitude > 1f)
            localMoveAxes.Normalize();

        Vector3 worldDir =
            transform.right * localMoveAxes.x +
            transform.up * localMoveAxes.y +
            transform.forward * localMoveAxes.z;

        float targetSpeed = (boost ? _boostedSpeed : _movementSpeed) * _speedScale;
        Vector3 targetVelocity = worldDir * targetSpeed;

        if (_enableSpeedAcceleration && dt > 0f)
        {
            float sharpness = worldDir.sqrMagnitude > 0.0001f ? _accelerationSharpness : _decelerationSharpness;
            float alpha = 1f - Mathf.Exp(-sharpness * dt);
            _velocity = Vector3.Lerp(_velocity, targetVelocity, alpha);
            if (worldDir.sqrMagnitude <= 0.0001f && _velocity.sqrMagnitude < 1e-6f)
                _velocity = Vector3.zero;
        }
        else
        {
            _velocity = targetVelocity;
        }

        if (dt > 0f && _velocity.sqrMagnitude > 0f)
            transform.position += _velocity * dt;
    }
}
