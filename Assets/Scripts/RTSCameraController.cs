using UnityEngine;
using System.Collections.Generic;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

public static class WorldInput
{
    private static readonly Dictionary<object, Rect> GuiRects = new Dictionary<object, Rect>();

    // Rects are in IMGUI coordinates (origin top-left).
    public static void SetGuiRect(object owner, Rect? rect)
    {
        if (rect.HasValue) GuiRects[owner] = rect.Value;
        else GuiRects.Remove(owner);
    }

    private static bool PointerOverGui()
    {
        Mouse mouse = Mouse.current;
        if (mouse == null || GuiRects.Count == 0) return false;

        Vector2 position = mouse.position.ReadValue();
        position.y = Screen.height - position.y;
        foreach (Rect rect in GuiRects.Values)
        {
            if (rect.Contains(position)) return true;
        }
        return false;
    }

    public static bool PointerOverUI => PointerOverGui() ||
        (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject());

    public static bool EditingText => GUIUtility.keyboardControl != 0 || (EventSystem.current != null &&
        EventSystem.current.currentSelectedGameObject != null &&
        EventSystem.current.currentSelectedGameObject.GetComponent<IUpdateSelectedHandler>() != null);
}

public class RTSCameraController : MonoBehaviour
{
    [Header("Movement (arrow keys)")]
    public float moveSpeed = 40f;
    [Tooltip("Speed multiplier while Shift (left or right) is held.")]
    public float sprintMultiplier = 3f;
    public float movementSmoothing = 8f;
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
    public float minZoom = 5f;
    [Tooltip("Ignored when 'Auto Max Zoom' is on and a Terrain is assigned.")]
    public float maxZoom = 200f;
    [Tooltip("Max zoom is computed so the whole terrain fits on screen.")]
    public bool autoMaxZoom = true;
    [Tooltip("Press Home to jump to the global view with this pitch.")]
    [Range(20f, 90f)] public float overviewPitch = 60f;

    [Header("Rotation (hold right mouse button and drag)")]
    public float rotationSpeed = 15f;
    public float minPitch = 2f;
    public float maxPitch = 90f;

    private Vector3 focusTarget;
    private Vector3 focus;
    private float groundY;
    private float targetZoom;
    private float zoom;
    private float yaw;
    private float pitch;
    private bool rotating;
    private bool panning;
    private Plane panPlane;
    private Vector3 panAnchor;

    void Start()
    {
        Camera cam = GetComponent<Camera>();
        Vector3 euler = transform.eulerAngles;
        yaw = euler.y;
        pitch = Mathf.Clamp(NormalizeAngle(euler.x), minPitch, maxPitch);

        if (terrain != null && terrain.terrainData != null && cam != null)
        {
            Vector3 origin = terrain.transform.position;
            Vector3 size = terrain.terrainData.size;
            focus = new Vector3(origin.x + size.x * 0.5f, 0f, origin.z + size.z * 0.5f);
            focus.y = GroundHeightAt(focus);
            pitch = Mathf.Clamp(overviewPitch, minPitch, maxPitch);
            float overviewZoom = Mathf.Max(minZoom * 2f, ComputeOverviewZoom(cam, focus));
            maxZoom = autoMaxZoom ? overviewZoom : Mathf.Max(maxZoom, overviewZoom);
            zoom = overviewZoom;
        }
        else
        {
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
        }

        if (cam != null)
            cam.farClipPlane = Mathf.Max(cam.farClipPlane, maxZoom * 3f);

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

        if (!WorldInput.EditingText) HandleMovement();
        HandleZoom();
        HandlePan();
        HandleRotation();
        if (!WorldInput.EditingText) HandleOverviewShortcut();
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
            pitch = Mathf.Clamp(overviewPitch, minPitch, maxPitch);
            Camera cam = GetComponent<Camera>();
            if (cam != null)
            {
                Vector3 center = focusTarget;
                center.y = GroundHeightAt(center);
                float overviewZoom = Mathf.Max(minZoom * 2f, ComputeOverviewZoom(cam, center));
                maxZoom = autoMaxZoom ? overviewZoom : Mathf.Max(maxZoom, overviewZoom);
                cam.farClipPlane = Mathf.Max(cam.farClipPlane, maxZoom * 3f);
            }
        }

        targetZoom = maxZoom;
        pitch = Mathf.Clamp(overviewPitch, minPitch, maxPitch);
        ClampFocus();
    }

    float ComputeOverviewZoom(Camera cam, Vector3 center)
    {
        Vector3 origin = terrain.transform.position;
        Vector3 size = terrain.terrainData.size;
        Quaternion inverseRotation = Quaternion.Inverse(Quaternion.Euler(pitch, yaw, 0f));
        float verticalTangent = Mathf.Tan(cam.fieldOfView * Mathf.Deg2Rad * 0.5f);
        float horizontalTangent = verticalTangent * cam.aspect;
        float distance = 0f;

        for (int x = 0; x <= 1; x++)
            for (int y = 0; y <= 1; y++)
                for (int z = 0; z <= 1; z++)
                {
                    Vector3 corner = origin + Vector3.Scale(size, new Vector3(x, y, z));
                    Vector3 local = inverseRotation * (corner - center);
                    distance = Mathf.Max(distance, Mathf.Abs(local.x) / horizontalTangent - local.z,
                        Mathf.Abs(local.y) / verticalTangent - local.z, cam.nearClipPlane - local.z);
                }

        return distance * 1.05f;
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

        if (edgeScrolling && mouse != null && !WorldInput.PointerOverUI)
        {
            Vector2 mousePosition = mouse.position.ReadValue();

            if (mousePosition.x <= edgeSize) direction -= right;
            if (mousePosition.x >= Screen.width - edgeSize) direction += right;
            if (mousePosition.y <= edgeSize) direction -= forward;
            if (mousePosition.y >= Screen.height - edgeSize) direction += forward;
        }

        if (direction.sqrMagnitude > 1f)
            direction.Normalize();

        float speed = moveSpeed * zoom / 60f;

        if (keyboard != null && keyboard.shiftKey.isPressed)
            speed *= sprintMultiplier;

        focusTarget += direction * speed * Time.deltaTime;

        ClampFocus();
    }

    void HandleZoom()
    {
        if (Mouse.current == null || WorldInput.PointerOverUI) return;

        float scroll = Mouse.current.scroll.ReadValue().y;
        if (Mathf.Approximately(scroll, 0f)) return;

        if (Mathf.Abs(scroll) >= 100f)
            scroll /= 120f;

        targetZoom = Mathf.Clamp(targetZoom * (1f - scroll * zoomPercent), minZoom, maxZoom);
    }

    void HandlePan()
    {
        Mouse mouse = Mouse.current;
        Camera cam = GetComponent<Camera>();
        if (mouse == null || cam == null) return;

        Keyboard keyboard = Keyboard.current;
        bool altHeld = keyboard != null && keyboard.altKey.isPressed;
        bool panHeld = mouse.middleButton.isPressed || (altHeld && mouse.leftButton.isPressed);
        bool panStarted = mouse.middleButton.wasPressedThisFrame ||
            (altHeld && mouse.leftButton.wasPressedThisFrame);

        if (!panHeld) panning = false;
        if (panStarted && !WorldInput.PointerOverUI && !mouse.rightButton.isPressed)
        {
            focusTarget = focus;
            Ray ray = cam.ScreenPointToRay(mouse.position.ReadValue());
            float height = focus.y;
            TerrainCollider terrainCollider = terrain != null ? terrain.GetComponent<TerrainCollider>() : null;
            if (terrainCollider != null && terrainCollider.Raycast(ray, out RaycastHit hit, cam.farClipPlane))
                height = hit.point.y;
            panPlane = new Plane(Vector3.up, new Vector3(0f, height, 0f));
            panning = panPlane.Raycast(ray, out float distance);
            if (panning) panAnchor = ray.GetPoint(distance);
        }

        if (panning && panHeld)
        {
            Ray ray = cam.ScreenPointToRay(mouse.position.ReadValue());
            if (panPlane.Raycast(ray, out float distance))
            {
                Vector3 previousTarget = focusTarget;
                focusTarget += panAnchor - ray.GetPoint(distance);
                ClampFocus();
                focus += focusTarget - previousTarget;
            }
        }
    }

    void HandleRotation()
    {
        Mouse mouse = Mouse.current;
        if (mouse == null) return;

        if (mouse.rightButton.wasPressedThisFrame)
            rotating = !WorldInput.PointerOverUI && !mouse.leftButton.isPressed;
        if (mouse.rightButton.wasReleasedThisFrame)
            rotating = false;

        if (rotating && mouse.rightButton.isPressed)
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

        float marginX = Mathf.Clamp(boundsMargin, 0f, size.x * 0.5f);
        float marginZ = Mathf.Clamp(boundsMargin, 0f, size.z * 0.5f);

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