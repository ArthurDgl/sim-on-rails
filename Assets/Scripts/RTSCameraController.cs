using UnityEngine;
using UnityEngine.InputSystem;

// Put this script directly on the Camera. No pivot or rig needed.
// The camera orbits around a "focus" point on the ground:
//  - arrow keys move the focus point
//  - mouse wheel / trackpad scroll changes the distance to the focus point
//  - holding the right mouse button and dragging changes yaw and pitch
public class RTSCameraController : MonoBehaviour
{
    [Header("Movement (arrow keys)")]
    public float moveSpeed = 40f;
    [Tooltip("Speed multiplier while Shift (left or right) is held.")]
    public float sprintMultiplier = 3f;
    public float movementSmoothing = 10f;
    public bool edgeScrolling = false;
    public float edgeSize = 15f;

    [Header("Bounds")]
    public Terrain terrain;
    [Tooltip("Keep at least as wide as the terrain border zone.")]
    public float boundsMargin = 40f;

    [Header("Zoom (mouse wheel / trackpad scroll)")]
    [Tooltip("Fraction of the current distance changed per mouse wheel notch (0.12 = 12%).")]
    [Range(0.02f, 0.4f)] public float zoomPercent = 0.12f;
    public float zoomSmoothing = 10f;
    public float minZoom = 10f;
    [Tooltip("Ignored when 'Auto Max Zoom' is on and a Terrain is assigned.")]
    public float maxZoom = 150f;
    [Tooltip("Max zoom is computed so the whole terrain fits on screen.")]
    public bool autoMaxZoom = true;
    [Tooltip("Press Home to jump to the global view with this pitch.")]
    [Range(20f, 90f)] public float overviewPitch = 60f;

    [Header("Rotation (hold right mouse button and drag)")]
    public float rotationSpeed = 15f;
    public float minPitch = 30f;
    public float maxPitch = 85f;

    private Vector3 focusTarget;
    private Vector3 focus;
    private float groundY;
    private float targetZoom;
    private float zoom;
    private float yaw;
    private float pitch;

    void Start()
    {
        Camera cam = GetComponent<Camera>();
        if (autoMaxZoom && terrain != null && terrain.terrainData != null && cam != null)
            maxZoom = Mathf.Max(minZoom * 2f, ComputeOverviewZoom(cam));

        // Make sure the far plane does not cut the terrain when zoomed out.
        if (cam != null)
            cam.farClipPlane = Mathf.Max(cam.farClipPlane, maxZoom * 3f);

        Vector3 euler = transform.eulerAngles;
        yaw = euler.y;
        pitch = Mathf.Clamp(NormalizeAngle(euler.x), minPitch, maxPitch);

        // Find the ground point the camera is currently looking at.
        float planeY = terrain != null ? terrain.transform.position.y : 0f;
        Plane ground = new Plane(Vector3.up, new Vector3(0f, planeY, 0f));
        Ray ray = new Ray(transform.position, transform.forward);

        if (ground.Raycast(ray, out float distance) && distance > 0.1f)
        {
            focus = ray.GetPoint(distance);
            zoom = distance;
        }
        else
        {
            zoom = 60f;
            focus = transform.position + transform.forward * zoom;
        }

        zoom = Mathf.Clamp(zoom, minZoom, maxZoom);
        targetZoom = zoom;

        focusTarget = focus;
        ClampFocus();
        focus = focusTarget;
        groundY = GroundHeightAt(focus);
        focus.y = groundY;
        focusTarget.y = groundY;
    }

    void Update()
    {
        if (Keyboard.current == null && Mouse.current == null)
        {
            Debug.LogWarning("RTSCameraController: no keyboard or mouse found. Check Project Settings > Player > Active Input Handling is 'Input System Package' or 'Both', and that the Game view has focus.");
            return;
        }

        HandleMovement();
        HandleZoom();
        HandleRotation();
        HandleOverviewShortcut();
    }

    void HandleOverviewShortcut()
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard == null || !keyboard.homeKey.wasPressedThisFrame) return;

        if (terrain != null && terrain.terrainData != null)
        {
            Vector3 origin = terrain.transform.position;
            Vector3 size = terrain.terrainData.size;
            focusTarget = new Vector3(origin.x + size.x * 0.5f, focusTarget.y, origin.z + size.z * 0.5f);
        }

        targetZoom = maxZoom;
        pitch = Mathf.Clamp(overviewPitch, minPitch, maxPitch);
        ClampFocus();
    }

    // Distance at which the whole terrain fits in the view (with a margin for the tilt).
    float ComputeOverviewZoom(Camera cam)
    {
        Vector3 size = terrain.terrainData.size;
        float vFov = cam.fieldOfView * Mathf.Deg2Rad;
        float hFov = 2f * Mathf.Atan(Mathf.Tan(vFov * 0.5f) * cam.aspect);

        float fitWidth = size.x * 0.5f / Mathf.Tan(hFov * 0.5f);
        float fitLength = size.z * 0.5f / Mathf.Tan(vFov * 0.5f);

        return Mathf.Max(fitWidth, fitLength) * 1.25f;
    }

    void LateUpdate()
    {
        float moveBlend = 1f - Mathf.Exp(-movementSmoothing * Time.deltaTime);
        float zoomBlend = 1f - Mathf.Exp(-zoomSmoothing * Time.deltaTime);

        focus.x = Mathf.Lerp(focus.x, focusTarget.x, moveBlend);
        focus.z = Mathf.Lerp(focus.z, focusTarget.z, moveBlend);
        groundY = Mathf.Lerp(groundY, GroundHeightAt(focus), moveBlend);
        focus.y = groundY;

        zoom = Mathf.Lerp(zoom, targetZoom, zoomBlend);

        Quaternion rotation = Quaternion.Euler(pitch, yaw, 0f);
        transform.rotation = rotation;
        transform.position = focus + rotation * new Vector3(0f, 0f, -zoom);
    }

    void HandleMovement()
    {
        Keyboard keyboard = Keyboard.current;
        Mouse mouse = Mouse.current;

        float horizontal = 0f;
        float vertical = 0f;

        if (keyboard != null)
        {
            if (keyboard.leftArrowKey.isPressed) horizontal -= 1f;
            if (keyboard.rightArrowKey.isPressed) horizontal += 1f;
            if (keyboard.downArrowKey.isPressed) vertical -= 1f;
            if (keyboard.upArrowKey.isPressed) vertical += 1f;
        }

        Quaternion yawRotation = Quaternion.Euler(0f, yaw, 0f);
        Vector3 forward = yawRotation * Vector3.forward;
        Vector3 right = yawRotation * Vector3.right;

        Vector3 direction = forward * vertical + right * horizontal;

        if (edgeScrolling && mouse != null)
        {
            Vector2 mousePosition = mouse.position.ReadValue();

            if (mousePosition.x <= edgeSize) direction -= right;
            if (mousePosition.x >= Screen.width - edgeSize) direction += right;
            if (mousePosition.y <= edgeSize) direction -= forward;
            if (mousePosition.y >= Screen.height - edgeSize) direction += forward;
        }

        if (direction.sqrMagnitude > 1f)
            direction.Normalize();

        float speed = moveSpeed;

        // Move faster when zoomed out, slower when zoomed in.
        speed *= Mathf.Lerp(0.5f, 1.5f, Mathf.InverseLerp(minZoom, maxZoom, targetZoom));

        if (keyboard != null && keyboard.shiftKey.isPressed)
            speed *= sprintMultiplier;

        focusTarget += direction * speed * Time.deltaTime;

        ClampFocus();
    }

    void HandleZoom()
    {
        if (Mouse.current == null) return;

        float scroll = Mouse.current.scroll.ReadValue().y;
        if (Mathf.Approximately(scroll, 0f)) return;

        // A mouse wheel notch reports about 120 (Windows) or 1 (other platforms);
        // laptop trackpads report small continuous values. Normalize to "notches".
        if (Mathf.Abs(scroll) >= 100f)
            scroll /= 120f;

        // Proportional zoom: fine control up close, fast when far away.
        targetZoom = Mathf.Clamp(targetZoom * (1f - scroll * zoomPercent), minZoom, maxZoom);
    }

    void HandleRotation()
    {
        Mouse mouse = Mouse.current;
        if (mouse == null) return;

        if (mouse.rightButton.isPressed)
        {
            Vector2 delta = mouse.delta.ReadValue();

            yaw += delta.x * rotationSpeed * 0.02f;
            pitch -= delta.y * rotationSpeed * 0.02f;
            pitch = Mathf.Clamp(pitch, minPitch, maxPitch);
        }
    }

    void ClampFocus()
    {
        if (terrain == null || terrain.terrainData == null) return;

        Vector3 origin = terrain.transform.position;
        Vector3 size = terrain.terrainData.size;

        // The further out we are, the less the focus may leave the center,
        // so the global view is centered on the map instead of off to a side.
        float farT = Mathf.InverseLerp(maxZoom * 0.4f, maxZoom, targetZoom);
        float marginX = Mathf.Lerp(boundsMargin, size.x * 0.5f, farT);
        float marginZ = Mathf.Lerp(boundsMargin, size.z * 0.5f, farT);

        focusTarget.x = Mathf.Clamp(focusTarget.x, origin.x + marginX, origin.x + size.x - marginX);
        focusTarget.z = Mathf.Clamp(focusTarget.z, origin.z + marginZ, origin.z + size.z - marginZ);
    }

    float GroundHeightAt(Vector3 position)
    {
        if (terrain == null) return focus.y;
        return terrain.SampleHeight(position) + terrain.transform.position.y;
    }

    static float NormalizeAngle(float angle)
    {
        return angle > 180f ? angle - 360f : angle;
    }
}