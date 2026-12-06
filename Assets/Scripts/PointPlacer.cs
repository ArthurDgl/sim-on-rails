using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;

public class PointPlacer : MonoBehaviour
{
    private const float StackDistanceTolerance = 0.5f;

    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorId = Shader.PropertyToID("_Color");

    [Header("References")]
    [SerializeField] private Camera cam;
    [SerializeField] private GameObject pointPrefab;
    [SerializeField] private LayerMask terrainLayer;

    [Header("Placement")]
    [SerializeField] private float heightOffset = 0.3f;
    [SerializeField] private float maxRayDistance = 2000f;

    [Header("Bounds")]
    [SerializeField] private Terrain terrain;
    [Tooltip("Points cannot be placed or dragged closer than this to the terrain edge.")]
    [SerializeField] private float edgeMargin = 20f;

    [Header("Selection")]
    [SerializeField] private float pickRadiusPixels = 25f;
    [SerializeField] private Color selectedColor = Color.red;
    [SerializeField] private float selectedScale = 1.5f;
    [SerializeField] private Color junctionColor = Color.cyan;
    [SerializeField] private float junctionScale = 1.25f;
    [SerializeField] private Color branchColor = new Color(1f, 0.55f, 0f);
    [SerializeField] private float branchMarkerLift = 1f;
    [Range(0f, 1f)]
    [SerializeField] private float markerAlpha = 0.5f;
    [Tooltip("Camera distance at which markers have their prefab size.")]
    [SerializeField] private float markerReferenceDistance = 60f;
    [SerializeField] private float markerMinScale = 0.4f;
    [SerializeField] private float markerMaxScale = 25f;
    private bool editingEnabled;

    public bool EditingEnabled => editingEnabled;
    [Header("Terrain Shade")]
    [Range(0f, 1f)]
    [SerializeField] private float vignetteStrength = 0.55f;
    [Tooltip("Radius of the clear centre, as a fraction of the half screen size. Smaller values darken more of the screen.")]
    [Range(0f, 1.2f)]
    [SerializeField] private float vignetteSize = 0.5f;
    [Tooltip("Multiplies the terrain albedo while editing; the terrain keeps its normal shade otherwise.")]
    [SerializeField] private Color editingTerrainTint = new Color(0.78f, 0.88f, 1f);
    [SerializeField] private float terrainTintSpeed = 5f;

    [Header("Dragging")]
    [SerializeField] private float dragThresholdPixels = 5f;

    [Header("Spline")]
    [SerializeField] private SplineManager splineManager;
    [SerializeField] private int samplesPerSegment = 20;
    [SerializeField] private float lineWidth = 0.3f;
    [SerializeField] private Color lineColor = Color.yellow;

    [Header("Terrain")]
    [SerializeField] private TerrainSplineFlattener terrainFlattener;
    [SerializeField] private bool sculptTerrain = true;
    [SerializeField] private bool sculptWhileDragging;

    public List<TerrainPoint> Points { get; } = new List<TerrainPoint>();
    public List<PointChain> Chains { get; } = new List<PointChain>();
    public List<PointJunction> Junctions { get; } = new List<PointJunction>();
    public List<StationTrack> Stations { get; } = new List<StationTrack>();
    public TerrainPoint Selected { get; private set; }

    private TerrainPoint dragged;
    private TerrainPoint pendingLink;
    private static Rect ToggleButtonRect => new Rect(Screen.width - 190f, 10f, 180f, 36f);
    private PointChain insertChain;
    private int insertIndex;
    private Vector3 insertPosition;
    private Vector2 pendingPlaceScreenPos;
    private Vector2 pressScreenPos;
    private Vector2 rightPressScreenPos;
    private bool dragMoved;
    private bool rightClickCandidate;
    private bool meshesDirty;
    private readonly HashSet<PointChain> pendingTerrainSculpt = new HashSet<PointChain>();

    private int nextChainId;
    private Material lineMaterial;
    private MaterialPropertyBlock propertyBlock;
    private Material markerMaterial;
    private float terrainTintBlend = -1f;
    private Texture2D vignetteTexture;
    private float vignetteTextureSize = -1f;
    private readonly Dictionary<TerrainLayer, (Vector4 min, Vector4 max)> originalRemaps = new Dictionary<TerrainLayer, (Vector4, Vector4)>();

    private void Awake()
    {
        if (cam == null) cam = Camera.main;
        propertyBlock = new MaterialPropertyBlock();
    }

    private void Start()
    {
        if (!sculptTerrain || terrainFlattener != null) return;

        if (terrain != null)
        {
            terrainFlattener = terrain.GetComponent<TerrainSplineFlattener>();
            if (terrainFlattener == null)
            {
                terrainFlattener = terrain.gameObject.AddComponent<TerrainSplineFlattener>();
                terrainFlattener.heightOffset = heightOffset;
            }
        }

        if (terrainFlattener == null)
            terrainFlattener = FindFirstObjectByType<TerrainSplineFlattener>();

        if (terrainFlattener == null && Terrain.activeTerrain != null)
        {
            terrainFlattener = Terrain.activeTerrain.gameObject.AddComponent<TerrainSplineFlattener>();
            terrainFlattener.heightOffset = heightOffset;
        }
    }

    public bool TryProjectToTerrain(float x, float z, out Vector3 position)
    {
        Terrain target = terrain != null ? terrain : Terrain.activeTerrain;
        if (target == null)
        {
            position = default;
            return false;
        }

        float height = target.SampleHeight(new Vector3(x, 0f, z)) + target.transform.position.y;
        position = new Vector3(x, height + heightOffset, z);
        return true;
    }

    public float EdgeMargin => edgeMargin;

    public PointChain AddTrack(Vector3 start, Vector3 end, bool keepSeparate = false)
    {
        if (splineManager == null || pointPrefab == null)
        {
            Debug.LogError("PointPlacer: spline manager or point prefab is not assigned.");
            return null;
        }

        PointChain chain = CreateChain();
        chain.keepSeparate = keepSeparate;
        CreatePoint(start, chain, 0);
        CreatePoint(end, chain, 1);
        RefreshChain(chain);
        return chain;
    }

    public TrainStation AddStation(string stationName, Vector3 start, Vector3 end)
    {
        PointChain chain = AddTrack(start, end, keepSeparate: true);
        if (chain == null) return null;

        TrainStation station = new TrainStation(stationName, -1, false, 0.5f);
        Stations.Add(new StationTrack { station = station, chain = chain });
        SyncStations();
        return station;
    }

    // Spline indices change on every rebuild, so station references are refreshed from their chains.
    private void SyncStations()
    {
        foreach (StationTrack track in Stations)
            track.station.splineIndex = track.chain != null && Chains.Contains(track.chain) ? track.chain.splineIndex : -1;
    }

    private void Update()
    {
        Mouse mouse = Mouse.current;
        if (mouse == null || !editingEnabled) return;

        Vector2 screenPos = mouse.position.ReadValue();

        if (mouse.rightButton.wasPressedThisFrame)
        {
            rightPressScreenPos = screenPos;
            rightClickCandidate = !WorldInput.PointerOverUI && !mouse.leftButton.isPressed;
        }
        if (mouse.rightButton.isPressed && Vector2.Distance(screenPos, rightPressScreenPos) >= dragThresholdPixels)
            rightClickCandidate = false;
        if (mouse.rightButton.wasReleasedThisFrame)
        {
            if (rightClickCandidate && !WorldInput.PointerOverUI &&
                Vector2.Distance(screenPos, rightPressScreenPos) < dragThresholdPixels)
                Select(null);
            rightClickCandidate = false;
        }

        Keyboard keyboard = Keyboard.current;
        bool altHeld = keyboard != null && keyboard.altKey.isPressed;
        if (mouse.leftButton.wasPressedThisFrame && !mouse.rightButton.isPressed && !altHeld)
            HandleLeftPress(screenPos);
        else if ((dragged != null || insertChain != null) && mouse.leftButton.isPressed)
            HandleDrag(screenPos);

        if (mouse.leftButton.wasReleasedThisFrame)
        {
            CompletePendingLink();
            CompletePendingInsert();
            if (!sculptWhileDragging)
            {
                foreach (PointChain chain in pendingTerrainSculpt)
                    SculptTerrain(chain);
                pendingTerrainSculpt.Clear();
            }
            dragged = null;
        }
    }

    private void LateUpdate()
    {
        UpdateTerrainTint();

        Keyboard keyboard = Keyboard.current;
        if (editingEnabled && keyboard != null && !WorldInput.EditingText)
        {
            if (keyboard.backspaceKey.wasPressedThisFrame) ClearAll();
            if (keyboard.deleteKey.wasPressedThisFrame) DeleteSelected();
            if (keyboard.escapeKey.wasPressedThisFrame) Select(null);
        }

        if (meshesDirty && dragged == null)
            RefreshTrackMeshes();

        UpdateMarkerScales();
    }

    private void OnDestroy()
    {
        foreach (KeyValuePair<TerrainLayer, (Vector4 min, Vector4 max)> entry in originalRemaps)
        {
            if (entry.Key == null) continue;
            entry.Key.diffuseRemapMin = entry.Value.min;
            entry.Key.diffuseRemapMax = entry.Value.max;
        }
    }

    private void UpdateTerrainTint()
    {
        if (terrain == null || terrain.terrainData == null) return;

        float target = editingEnabled ? 1f : 0f;
        float blend = terrainTintBlend < 0f
            ? target
            : Mathf.MoveTowards(terrainTintBlend, target, Time.unscaledDeltaTime * terrainTintSpeed);
        if (Mathf.Approximately(blend, terrainTintBlend)) return;
        terrainTintBlend = blend;

        Color tint = Color.Lerp(Color.white, editingTerrainTint, blend);
        TerrainLayer[] layers = terrain.terrainData.terrainLayers;

        foreach (TerrainLayer layer in layers)
        {
            if (layer == null) continue;
            if (!originalRemaps.TryGetValue(layer, out (Vector4 min, Vector4 max) original))
            {
                original = (layer.diffuseRemapMin, layer.diffuseRemapMax);
                originalRemaps[layer] = original;
            }

            // URP scales layer albedo by (max - min).
            Vector4 scale = original.max - original.min;
            layer.diffuseRemapMin = original.min;
            layer.diffuseRemapMax = original.min + new Vector4(scale.x * tint.r, scale.y * tint.g, scale.z * tint.b, scale.w);
        }

        terrain.terrainData.terrainLayers = layers;
    }

    private void UpdateMarkerScales()
    {
        if (cam == null || pointPrefab == null) return;

        foreach (TerrainPoint point in Points)
        {
            if (point.marker != null)
                point.marker.transform.localScale = MarkerScale(point, point == Selected);
        }
    }

    private Vector3 MarkerScale(TerrainPoint point, bool selected)
    {
        float stateScale = selected ? selectedScale : (point.junction != null ? junctionScale : 1f);

        float distance = cam.orthographic
            ? cam.orthographicSize * 2f
            : Vector3.Distance(cam.transform.position, point.position);
        float distanceScale = Mathf.Clamp(distance / Mathf.Max(0.01f, markerReferenceDistance), markerMinScale, markerMaxScale);

        return pointPrefab.transform.localScale * (stateScale * distanceScale);
    }

    private Material GetMarkerMaterial()
    {
        if (markerMaterial != null) return markerMaterial;

        Renderer prefabRenderer = pointPrefab.GetComponentInChildren<Renderer>();
        if (prefabRenderer == null) return null;

        // Copy so the shared prefab material (also used by trains) stays opaque. URP Lit property names.
        markerMaterial = new Material(prefabRenderer.sharedMaterial);
        markerMaterial.SetFloat("_Surface", 1f);
        markerMaterial.SetFloat("_Blend", 0f);
        markerMaterial.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
        markerMaterial.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        markerMaterial.SetFloat("_ZWrite", 0f);
        markerMaterial.SetOverrideTag("RenderType", "Transparent");
        markerMaterial.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        markerMaterial.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;

        Color baseColor = markerMaterial.HasProperty(BaseColorId) ? markerMaterial.GetColor(BaseColorId) : Color.white;
        baseColor.a = markerAlpha;
        markerMaterial.SetColor(BaseColorId, baseColor);
        return markerMaterial;
    }

    private void OnGUI()
    {
        DrawVignette();

        string label = editingEnabled ? "Track Editing: On" : "Track Editing: Off";
        if (GUI.Button(ToggleButtonRect, label))
            SetEditing(!editingEnabled);
    }

    private void DrawVignette()
    {
        if (Event.current.type != EventType.Repaint || terrainTintBlend <= 0f) return;

        if (vignetteTexture == null || !Mathf.Approximately(vignetteTextureSize, vignetteSize))
        {
            if (vignetteTexture != null) Destroy(vignetteTexture);
            vignetteTexture = CreateVignetteTexture(vignetteSize);
            vignetteTextureSize = vignetteSize;
        }

        Color previous = GUI.color;
        GUI.color = new Color(0f, 0f, 0f, terrainTintBlend * vignetteStrength);
        GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), vignetteTexture, ScaleMode.StretchToFill, true);
        GUI.color = previous;
    }

    private static Texture2D CreateVignetteTexture(float clearRadius)
    {
        const int size = 128;
        Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            wrapMode = TextureWrapMode.Clamp,
            hideFlags = HideFlags.HideAndDontSave
        };

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                Vector2 offset = new Vector2((x + 0.5f) / size - 0.5f, (y + 0.5f) / size - 0.5f) * 2f;
                float alpha = Mathf.SmoothStep(clearRadius, clearRadius + 0.85f, offset.magnitude);
                texture.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
            }
        }

        texture.Apply();
        return texture;
    }

    public void SetEditing(bool enabled)
    {
        editingEnabled = enabled;

        if (!enabled)
        {
            Select(null);
            dragged = null;
            pendingLink = null;
            insertChain = null;
        }

        foreach (TerrainPoint point in Points)
        {
            if (point.marker != null)
                point.marker.SetActive(enabled);
        }

        foreach (PointChain chain in Chains)
        {
            if (chain.line != null)
                chain.line.enabled = enabled;
        }
    }

    private void HandleLeftPress(Vector2 screenPos)
    {
        if (WorldInput.PointerOverUI || ToggleButtonRect.Contains(new Vector2(screenPos.x, Screen.height - screenPos.y)))
            return;

        TerrainPoint picked = PickPoint(screenPos);
        if (picked == null)
        {
            dragged = null;
            if (TryHitSpline(screenPos, out insertChain, out insertIndex, out insertPosition))
            {
                pendingPlaceScreenPos = screenPos;
                pressScreenPos = screenPos;
                dragMoved = false;
                return;
            }
            TryPlacePoint(screenPos);
            return;
        }

        bool sameJunction = Selected != null && Selected.junction != null && picked.junction == Selected.junction;
        bool isLinkClick = Selected != null && picked != Selected && !sameJunction;

        pendingLink = isLinkClick ? picked : null;
        if (!isLinkClick)
            Select(picked);

        dragged = picked;
        pressScreenPos = screenPos;
        dragMoved = false;
    }

    // A press on another point only links on release, so it can still become a drag.
    private void CompletePendingLink()
    {
        TerrainPoint target = pendingLink;
        pendingLink = null;
        if (target == null || dragMoved || Selected == null) return;

        if (TryLinkPoints(Selected, target))
            Select(null);
        else
            Select(target);
    }

    // Pressing on a spline only places a point on release, so it can still become an insert-and-drag.
    private void CompletePendingInsert()
    {
        if (insertChain == null) return;

        insertChain = null;
        if (!dragMoved)
            TryPlacePoint(pendingPlaceScreenPos);
    }

    private bool TryHitSpline(Vector2 screenPos, out PointChain hitChain, out int hitIndex, out Vector3 hitPosition)
    {
        hitChain = null;
        hitIndex = 0;
        hitPosition = default;
        if (cam == null || splineManager == null) return false;

        float best = pickRadiusPixels * Mathf.Max(1f, Screen.height / 1080f);

        foreach (PointChain chain in Chains)
        {
            if (chain.splineIndex < 0 || chain.points.Count < 2 || chain.keepSeparate) continue;

            Vector3[] samples = splineManager.SamplePoints(chain.splineIndex, (chain.points.Count - 1) * samplesPerSegment + 1);
            for (int i = 0; i < samples.Length - 1; i++)
            {
                Vector3 a = cam.WorldToScreenPoint(samples[i]);
                Vector3 b = cam.WorldToScreenPoint(samples[i + 1]);
                if (a.z < 0f || b.z < 0f) continue;

                Vector2 ab = (Vector2)b - (Vector2)a;
                float lengthSqr = ab.sqrMagnitude;
                float t = lengthSqr > 0f ? Mathf.Clamp01(Vector2.Dot(screenPos - (Vector2)a, ab) / lengthSqr) : 0f;
                float distance = Vector2.Distance(screenPos, (Vector2)a + ab * t);
                if (distance >= best) continue;

                best = distance;
                hitChain = chain;
                hitIndex = Mathf.Min(i / samplesPerSegment, chain.points.Count - 2) + 1;
                hitPosition = Vector3.Lerp(samples[i], samples[i + 1], t);
            }
        }

        return hitChain != null;
    }

    private void HandleDrag(Vector2 screenPos)
    {
        if (!dragMoved && Vector2.Distance(screenPos, pressScreenPos) < dragThresholdPixels)
            return;

        dragMoved = true;
        if (insertChain != null)
        {
            dragged = CreatePoint(insertPosition, insertChain, insertIndex);
            insertChain = null;
            Select(dragged);
        }
        if (pendingLink != null)
        {
            Select(pendingLink);
            pendingLink = null;
        }
        DragPoint(dragged, screenPos);
    }

    #region Bounds

    public bool IsInsidePlayableArea(Vector3 position)
    {
        if (terrain == null || terrain.terrainData == null) return true;

        Vector3 origin = terrain.transform.position;
        Vector3 size = terrain.terrainData.size;

        return position.x >= origin.x + edgeMargin && position.x <= origin.x + size.x - edgeMargin
            && position.z >= origin.z + edgeMargin && position.z <= origin.z + size.z - edgeMargin;
    }

    #endregion

    #region Placement

    private void TryPlacePoint(Vector2 screenPos)
    {
        if (cam == null || pointPrefab == null)
        {
            Debug.LogError("PointPlacer: camera or point prefab is not assigned.");
            return;
        }

        if (Selected != null && Selected.junction != null)
        {
            Debug.LogWarning("PointPlacer: the selected point is part of a junction. Extend a spline from another point instead.");
            return;
        }

        Ray ray = cam.ScreenPointToRay(screenPos);
        if (!Physics.Raycast(ray, out RaycastHit hit, maxRayDistance, terrainLayer))
        {
            Debug.LogWarning("PointPlacer: no terrain under the cursor. Check the Terrain Layer mask and the Terrain Collider.");
            return;
        }

        Vector3 position = hit.point + hit.normal * heightOffset;

        if (!IsInsidePlayableArea(position))
        {
            Debug.LogWarning("PointPlacer: point is outside the playable area.");
            return;
        }

        bool extendsSelected = Selected != null;

        if (extendsSelected && Selected.chain.keepSeparate && TryGetEnd(Selected, out _))
        {
            ExtendSpecialTrack(Selected, position);
            return;
        }

        if (extendsSelected && IsMiddlePoint(Selected) && !Selected.chain.keepSeparate)
        {
            TerrainPoint branchStart = CreatePoint(position, CreateChain(), 0);
            CreateSwitch(Selected, branchStart);
            Select(branchStart);
            return;
        }

        PointChain chain;
        int insertAt;

        if (extendsSelected)
        {
            chain = Selected.chain;
            insertAt = GetInsertIndexNextTo(Selected);
        }
        else
        {
            chain = CreateChain();
            insertAt = 0;
        }

        TerrainPoint newPoint = CreatePoint(position, chain, insertAt);
        RefreshChain(chain);

        Select(newPoint);
    }

    private static bool IsMiddlePoint(TerrainPoint point)
    {
        List<TerrainPoint> points = point.chain.points;
        int index = points.IndexOf(point);
        return index > 0 && index < points.Count - 1;
    }

    private static int GetInsertIndexNextTo(TerrainPoint anchor)
    {
        List<TerrainPoint> points = anchor.chain.points;
        int index = points.IndexOf(anchor);
        return index == 0 && points.Count > 1 ? 0 : index + 1;
    }

    private TerrainPoint CreatePoint(Vector3 position, PointChain chain, int insertAt)
    {
        GameObject marker = Instantiate(pointPrefab, position, Quaternion.identity, transform);
        marker.SetActive(editingEnabled);

        TerrainPoint point = new TerrainPoint(0, position, marker) { chain = chain };
        chain.points.Insert(insertAt, point);
        Points.Add(point);

        Reindex(chain);
        ApplyVisual(point, false);
        return point;
    }

    private PointChain CreateChain()
    {
        PointChain chain = new PointChain(nextChainId++);
        chain.line = CreateLineRenderer(chain.id);
        Chains.Add(chain);
        return chain;
    }

    private LineRenderer CreateLineRenderer(int chainId)
    {
        if (lineMaterial == null)
            lineMaterial = new Material(Shader.Find("Sprites/Default"));

        GameObject lineObject = new GameObject($"SplineLine_{chainId}");
        lineObject.transform.SetParent(transform, false);

        LineRenderer line = lineObject.AddComponent<LineRenderer>();
        line.useWorldSpace = true;
        line.positionCount = 0;
        line.widthMultiplier = lineWidth;
        line.numCornerVertices = 4;
        line.numCapVertices = 4;
        line.sharedMaterial = lineMaterial;
        line.startColor = lineColor;
        line.endColor = lineColor;
        line.enabled = editingEnabled;
        return line;
    }

    private void EnsureMarker(TerrainPoint point)
    {
        if (point.marker != null || pointPrefab == null) return;

        point.marker = Instantiate(pointPrefab, point.position, Quaternion.identity, transform);
        Reindex(point.chain);
        ApplyVisual(point, false);
    }

    #endregion

    #region Selection

    private TerrainPoint PickPoint(Vector2 screenPos)
    {
        if (cam == null) return null;

        float minRadius = pickRadiusPixels * Mathf.Max(1f, Screen.height / 1080f);
        List<(TerrainPoint point, float distance)> hits = new List<(TerrainPoint, float)>();

        foreach (TerrainPoint point in Points)
        {
            if (point.marker == null) continue;

            Vector3 markerScreenPos = cam.WorldToScreenPoint(point.marker.transform.position);
            if (markerScreenPos.z < 0f) continue;

            float radius = Mathf.Max(minRadius, ScreenRadiusOf(point.marker));
            float distance = Vector2.Distance(screenPos, new Vector2(markerScreenPos.x, markerScreenPos.y));

            if (distance <= radius)
                hits.Add((point, distance));
        }

        if (hits.Count == 0) return null;

        float nearest = hits.Min(hit => hit.distance);

        List<TerrainPoint> stack = hits
            .Where(hit => hit.distance <= nearest + StackDistanceTolerance)
            .Select(hit => hit.point)
            .OrderBy(StackPriority)
            .ToList();

        int currentIndex = stack.IndexOf(Selected);
        return currentIndex >= 0 ? stack[(currentIndex + 1) % stack.Count] : stack[0];
    }

    private float ScreenRadiusOf(GameObject marker)
    {
        Renderer markerRenderer = marker.GetComponentInChildren<Renderer>();
        if (markerRenderer == null) return 0f;

        Bounds bounds = markerRenderer.bounds;
        float worldRadius = Mathf.Max(bounds.extents.x, bounds.extents.y, bounds.extents.z);

        Vector3 center = cam.WorldToScreenPoint(bounds.center);
        Vector3 edge = cam.WorldToScreenPoint(bounds.center + cam.transform.right * worldRadius);

        return Mathf.Abs(edge.x - center.x) * 1.15f;
    }

    private static int StackPriority(TerrainPoint point)
    {
        if (point.junction == null || point.junction.source == point) return 0;
        return point.junction.main == point ? 1 : 2;
    }

    public void Select(TerrainPoint point)
    {
        if (Selected == point) return;

        TerrainPoint previous = Selected;
        Selected = point;

        ApplyVisual(previous, false);
        ApplyVisual(Selected, true);
    }

    private void ApplyVisual(TerrainPoint point, bool selected)
    {
        if (point == null || point.marker == null) return;

        bool isJunction = point.junction != null;
        bool isBranch = isJunction && point.junction.branch == point;

        if (cam != null) point.marker.transform.localScale = MarkerScale(point, selected);

        Renderer markerRenderer = point.marker.GetComponentInChildren<Renderer>();
        if (markerRenderer == null) return;

        Material transparent = GetMarkerMaterial();
        if (transparent != null) markerRenderer.sharedMaterial = transparent;

        if (selected || isJunction)
        {
            Color color = selected ? selectedColor : (isBranch ? branchColor : junctionColor);
            color.a = markerAlpha;
            markerRenderer.GetPropertyBlock(propertyBlock);
            propertyBlock.SetColor(BaseColorId, color);
            propertyBlock.SetColor(ColorId, color);
            markerRenderer.SetPropertyBlock(propertyBlock);
        }
        else
        {
            markerRenderer.SetPropertyBlock(null);
        }
    }

    #endregion

    #region Linking

    private bool TryLinkPoints(TerrainPoint a, TerrainPoint b)
    {
        if (splineManager == null)
        {
            Debug.LogError("PointPlacer: no SplineManager assigned.");
            return false;
        }

        if (TryAddBranch(a, b) || TryAddBranch(b, a))
            return true;

        if (a.junction != null || b.junction != null)
        {
            Debug.LogWarning("PointPlacer: one of these points is already part of a junction.");
            return false;
        }

        if (a.chain.keepSeparate || b.chain.keepSeparate)
            return LinkSpecialTrack(a, b);

        bool aHasSpline = a.chain.points.Count >= 2;
        bool bHasSpline = b.chain.points.Count >= 2;

        if (!aHasSpline && !bHasSpline)
        {
            PointChain target = a.chain;
            AbsorbPoint(b, target, target.points.Count);
            RefreshChain(target);
            return true;
        }

        if (aHasSpline != bHasSpline)
        {
            TerrainPoint anchor = aHasSpline ? a : b;
            TerrainPoint lone = aHasSpline ? b : a;

            AbsorbPoint(lone, anchor.chain, GetInsertIndexNextTo(anchor));
            RefreshChain(anchor.chain);
            return true;
        }

        return TryJoinSplines(a, b);
    }

    // Attaches a free spline end as the alternative route of a junction that only joins two ends.
    private bool TryAddBranch(TerrainPoint member, TerrainPoint end)
    {
        PointJunction junction = member.junction;
        if (junction == null || junction.branch != null || end.junction != null) return false;
        if (!TryGetEnd(end, out _)) return false;
        if (junction.Members().Any(m => m.chain == end.chain)) return false;

        junction.branch = AddJunctionEndPoint(end, junction.source.position);
        AddJunctionMember(junction.branch, junction);
        RebuildAllSplines();
        RefreshJunctionVisuals(junction);
        return true;
    }

    private void AbsorbPoint(TerrainPoint point, PointChain target, int insertAt)
    {
        PointChain source = point.chain;
        source.points.Clear();
        RemoveEmptyChain(source);

        point.chain = target;
        target.points.Insert(insertAt, point);
        Reindex(target);
    }

    private bool TryJoinSplines(TerrainPoint a, TerrainPoint b)
    {
        bool aIsEnd = TryGetEnd(a, out _);
        bool bIsEnd = TryGetEnd(b, out _);

        if (aIsEnd && bIsEnd)
        {
            if (a.chain == b.chain) return CloseLoop(a, b);
            if (a.chain.keepSeparate || b.chain.keepSeparate) return CreateEmptyJunction(a, b);
            return MergeChains(a, b);
        }

        TerrainPoint host = bIsEnd ? a : b;
        TerrainPoint branch = bIsEnd ? b : a;

        if (!TryGetEnd(branch, out _))
        {
            Debug.LogWarning("PointPlacer: when one point is in the middle of its spline, the other one must be the first or last point of its spline.");
            return false;
        }

        if (host.chain == branch.chain)
        {
            Debug.LogWarning("PointPlacer: cannot branch a spline onto itself.");
            return false;
        }

        return CreateSwitch(host, branch);
    }

    private bool MergeChains(TerrainPoint a, TerrainPoint b)
    {
        PointChain first = a.chain;
        PointChain second = b.chain;

        if (first.points[0] == a) first.points.Reverse();
        if (second.points[second.points.Count - 1] == b) second.points.Reverse();

        foreach (TerrainPoint point in second.points)
            point.chain = first;

        first.points.AddRange(second.points);
        second.points.Clear();
        RemoveEmptyChain(second);

        Reindex(first);
        RebuildAllSplines();
        return true;
    }

    private bool CloseLoop(TerrainPoint a, TerrainPoint b)
    {
        if (a.chain.points.Count < 3)
        {
            Debug.LogWarning("PointPlacer: a spline needs at least 3 points to be closed into a loop.");
            return false;
        }

        TerrainPoint closing = AddJunctionEndPoint(a, b.position);

        PointJunction junction = new PointJunction { source = b, main = closing };
        AddJunction(junction);
        RebuildAllSplines();
        RefreshJunctionVisuals(junction);
        return true;
    }

    // Station and hangar tracks are never modified: any link to them goes through a junction at their end.
    private bool LinkSpecialTrack(TerrainPoint a, TerrainPoint b)
    {
        if (a.chain.keepSeparate && b.chain.keepSeparate)
        {
            Debug.LogWarning("PointPlacer: connect stations and hangars through a regular track.");
            return false;
        }

        TerrainPoint special = a.chain.keepSeparate ? a : b;
        TerrainPoint other = special == a ? b : a;

        if (!TryGetEnd(special, out _))
        {
            Debug.LogWarning("PointPlacer: connect from the first or last point of the station or hangar track.");
            return false;
        }

        if (other.chain.points.Count <= 1 || TryGetEnd(other, out _))
            return CreateEmptyJunction(special, other);

        // The other point is in the middle of a spline: branch it to the special end through a connector track.
        TerrainPoint connectorStart = CreatePoint(special.position, CreateChain(), 0);
        CreateSwitch(other, connectorStart);

        PointJunction junction = new PointJunction { source = special, main = connectorStart };
        AddJunction(junction);
        RebuildAllSplines();
        RefreshJunctionVisuals(junction);
        return true;
    }

    private void ExtendSpecialTrack(TerrainPoint special, Vector3 position)
    {
        PointChain chain = CreateChain();
        TerrainPoint closing = CreatePoint(special.position, chain, 0);
        TerrainPoint newPoint = CreatePoint(position, chain, 1);

        PointJunction junction = new PointJunction { source = special, main = closing };
        AddJunction(junction);
        RebuildAllSplines();
        RefreshJunctionVisuals(junction);
        Select(newPoint);
    }

    // Joins a station/hangar end to another track without altering the special track, so its spline and stop position stay valid.
    private bool CreateEmptyJunction(TerrainPoint a, TerrainPoint b)
    {
        if (a.chain.keepSeparate && b.chain.keepSeparate)
        {
            Debug.LogWarning("PointPlacer: connect stations and hangars through a regular track.");
            return false;
        }

        TerrainPoint fixedEnd = a.chain.keepSeparate ? a : b;
        TerrainPoint other = fixedEnd == a ? b : a;

        TerrainPoint closing = AddJunctionEndPoint(other, fixedEnd.position);

        PointJunction junction = new PointJunction { source = fixedEnd, main = closing };
        AddJunction(junction);
        RebuildAllSplines();
        RefreshJunctionVisuals(junction);
        return true;
    }

    private bool CreateSwitch(TerrainPoint host, TerrainPoint branch)
    {
        if (host.chain.keepSeparate || branch.chain.keepSeparate)
        {
            Debug.LogWarning("PointPlacer: stations and hangars can only be joined end to end with another track.");
            return false;
        }

        PointChain mainChain = host.chain;
        int hostIndex = mainChain.points.IndexOf(host);

        PointChain secondChain = CreateChain();
        TerrainPoint twin = new TerrainPoint(0, host.position, null) { chain = secondChain };

        // The branch leaves along the side it is best aligned with; the host stays on the opposite (source) side.
        Vector3 toBranch = branch.position - host.position;
        Vector3 toPrevious = mainChain.points[hostIndex - 1].position - host.position;
        Vector3 toNext = mainChain.points[hostIndex + 1].position - host.position;
        bool branchFollowsNext = Vector3.Dot(toBranch, toNext) >= Vector3.Dot(toBranch, toPrevious);

        if (branchFollowsNext)
        {
            List<TerrainPoint> tail = mainChain.points.GetRange(hostIndex + 1, mainChain.points.Count - (hostIndex + 1));
            mainChain.points.RemoveRange(hostIndex + 1, tail.Count);

            secondChain.points.Add(twin);
            secondChain.points.AddRange(tail);
            foreach (TerrainPoint point in tail)
                point.chain = secondChain;
        }
        else
        {
            List<TerrainPoint> head = mainChain.points.GetRange(0, hostIndex);
            mainChain.points.RemoveRange(0, hostIndex);

            secondChain.points.AddRange(head);
            secondChain.points.Add(twin);
            foreach (TerrainPoint point in head)
                point.chain = secondChain;
        }
        Points.Add(twin);

        Reindex(mainChain);
        Reindex(secondChain);

        TerrainPoint branchEnd = AddJunctionEndPoint(branch, host.position);

        PointJunction junction = new PointJunction { source = host, main = twin, branch = branchEnd };
        AddJunction(junction);
        RebuildAllSplines();
        RefreshJunctionVisuals(junction);
        return true;
    }

    // Keeps the existing end point in place and extends its chain with a new point at the junction.
    private TerrainPoint AddJunctionEndPoint(TerrainPoint end, Vector3 position)
    {
        TryGetEnd(end, out bool isStart);
        return CreatePoint(position, end.chain, isStart ? 0 : end.chain.points.Count);
    }

    private void AddJunction(PointJunction junction)
    {
        foreach (TerrainPoint member in junction.Members())
            AddJunctionMember(member, junction);
        Junctions.Add(junction);
    }

    private void AddJunctionMember(TerrainPoint member, PointJunction junction)
    {
        member.junction = junction;
        if (member.marker == null) return;

        // One marker per junction: only the source stays visible and pickable.
        if (member != junction.source)
        {
            Destroy(member.marker);
            member.marker = null;
            return;
        }

        member.marker.transform.position = MarkerPosition(member);
    }

    private void DissolveJunction(PointJunction junction)
    {
        Junctions.Remove(junction);

        foreach (TerrainPoint member in junction.Members())
        {
            member.junction = null;
            EnsureMarker(member);
            if (member.marker != null)
                member.marker.transform.position = MarkerPosition(member);
            ApplyVisual(member, member == Selected);
        }
    }

    private void RefreshJunctionVisuals(PointJunction junction)
    {
        if (junction.source.junction != junction) return;

        foreach (TerrainPoint member in junction.Members())
            ApplyVisual(member, member == Selected);
    }

    private static bool TryGetEnd(TerrainPoint point, out bool isStart)
    {
        isStart = false;
        List<TerrainPoint> points = point.chain.points;
        if (points.Count < 2) return false;

        if (points[0] == point)
        {
            isStart = true;
            return true;
        }

        return points[points.Count - 1] == point;
    }

    #endregion

    #region Editing

    public void DeleteSelected()
    {
        if (Selected == null) return;

        dragged = null;

        TerrainPoint point = Selected;
        Select(null);

        PointChain chain = point.chain;
        bool wasJunction = point.junction != null;
        if (wasJunction)
            DissolveJunction(point.junction);

        if (point.marker != null)
            Destroy(point.marker);
        chain.points.Remove(point);
        Points.Remove(point);

        if (chain.points.Count == 0)
        {
            RemoveEmptyChain(chain);
            return;
        }

        Reindex(chain);

        if (wasJunction) RebuildAllSplines();
        else RefreshChain(chain);
    }

    private void DragPoint(TerrainPoint point, Vector2 screenPos)
    {
        if (point.marker == null || cam == null) return;

        Ray ray = cam.ScreenPointToRay(screenPos);
        if (!Physics.Raycast(ray, out RaycastHit hit, maxRayDistance, terrainLayer))
            return;

        Vector3 position = hit.point + hit.normal * heightOffset;
        if (!IsInsidePlayableArea(position))
            return;

        PointJunction junction = point.junction;

        SetPointPosition(point, position);
        if (junction != null)
        {
            foreach (TerrainPoint member in junction.Members())
                SetPointPosition(member, position);
        }

        RefreshChain(point.chain, sculptWhileDragging);
        if (junction != null)
        {
            foreach (TerrainPoint member in junction.Members())
                if (member.chain != point.chain)
                    RefreshChain(member.chain, sculptWhileDragging);
        }
    }

    private Vector3 MarkerPosition(TerrainPoint point)
    {
        bool isBranch = point.junction != null && point.junction.branch == point;
        return isBranch ? point.position + Vector3.up * branchMarkerLift : point.position;
    }

    private void SetPointPosition(TerrainPoint point, Vector3 position)
    {
        point.position = position;
        if (point.marker != null)
            point.marker.transform.position = MarkerPosition(point);
    }

    private void Reindex(PointChain chain)
    {
        for (int i = 0; i < chain.points.Count; i++)
        {
            TerrainPoint point = chain.points[i];
            point.index = i;
            if (point.marker != null)
                point.marker.name = $"Chain{chain.id}_Point{i}";
        }
    }

    #endregion

    #region Splines

    private void RefreshChain(PointChain chain, bool sculpt = true)
    {
        if (splineManager == null)
        {
            Debug.LogError("PointPlacer: no SplineManager assigned.");
            return;
        }

        meshesDirty = true;

        if (chain.points.Count < 2)
        {
            if (chain.splineIndex >= 0) RebuildAllSplines();
            else if (chain.line != null) chain.line.positionCount = 0;
            UpdateTerrainPath(chain, sculpt);
            return;
        }

        Vector3[] positions = PositionsOf(chain);

        if (chain.splineIndex < 0)
        {
            chain.splineIndex = splineManager.FromPoints(positions);
        }
        else
        {
            List<Vector3> splinePoints = splineManager.GetSpline(chain.splineIndex).points;
            splinePoints.Clear();
            splinePoints.AddRange(positions);
        }

        RedrawChainAndNeighbors(chain);
        SyncStations();
        UpdateTerrainPath(chain, sculpt);
    }

    private void UpdateTerrainPath(PointChain chain, bool sculpt)
    {
        if (!sculptTerrain || terrainFlattener == null || chain == null) return;

        if (sculpt)
        {
            pendingTerrainSculpt.Remove(chain);
            SculptTerrain(chain);
        }
        else
        {
            pendingTerrainSculpt.Add(chain);
        }
    }

    private void SculptTerrain(PointChain chain)
    {
        if (!sculptTerrain || terrainFlattener == null || chain == null) return;

        if (splineManager == null || chain.splineIndex < 0 || chain.splineIndex >= splineManager.SplineCount())
            terrainFlattener.RemovePath(chain.id);
        else
            terrainFlattener.SetPath(chain.id, splineManager, chain.splineIndex);
    }

    private static Vector3[] PositionsOf(PointChain chain)
    {
        return chain.points.Select(point => point.position).ToArray();
    }

    private void RedrawLine(PointChain chain)
    {
        if (chain.line == null) return;

        if (splineManager == null || chain.splineIndex < 0 || chain.points.Count < 2)
        {
            chain.line.positionCount = 0;
            return;
        }

        int sampleCount = (chain.points.Count - 1) * samplesPerSegment + 1;
        Vector3[] samples = splineManager.SamplePoints(chain.splineIndex, sampleCount);
        chain.line.positionCount = samples.Length;
        chain.line.SetPositions(samples);
    }

    private void RedrawChainAndNeighbors(PointChain chain)
    {
        RedrawLine(chain);

        foreach (PointJunction junction in Junctions)
        {
            if (!junction.Members().Any(member => member.chain == chain)) continue;

            foreach (TerrainPoint member in junction.Members())
                RedrawLine(member.chain);
        }
    }

    private bool IsJunctionValid(PointJunction junction)
    {
        if (junction.source == null || junction.main == null) return false;

        return junction.Members().All(member => TryGetEnd(member, out _) && member.chain.splineIndex >= 0);
    }

    private void ConnectJunction(PointJunction junction)
    {
        TryGetEnd(junction.source, out bool sourceIsStart);
        TryGetEnd(junction.main, out bool mainIsStart);

        int branchSpline = -1;
        bool branchIsStart = false;
        if (junction.branch != null)
        {
            TryGetEnd(junction.branch, out branchIsStart);
            branchSpline = junction.branch.chain.splineIndex;
        }

        splineManager.ConnectSplines(
            junction.source.chain.splineIndex, sourceIsStart,
            junction.main.chain.splineIndex, mainIsStart,
            branchSpline, branchIsStart);
    }

    // SplineManager cannot remove a spline or a switch without invalidating stored indices,
    // so any structural change recreates every spline and junction.
    private void RebuildAllSplines()
    {
        if (splineManager == null) return;

        meshesDirty = true;
        List<Train> detachedTrains = InvalidateTrainRoutes();
        splineManager.ClearSplines();

        foreach (PointChain chain in Chains)
            chain.splineIndex = chain.points.Count >= 2 ? splineManager.FromPoints(PositionsOf(chain)) : -1;

        for (int i = Junctions.Count - 1; i >= 0; i--)
        {
            if (!IsJunctionValid(Junctions[i]))
                DissolveJunction(Junctions[i]);
        }

        foreach (PointJunction junction in Junctions)
            ConnectJunction(junction);

        SyncStations();

        foreach (Train train in detachedTrains)
            ReattachTrain(train);

        foreach (PointChain chain in Chains)
            RedrawLine(chain);

        foreach (PointChain chain in Chains)
            UpdateTerrainPath(chain, true);
    }

    private void RemoveEmptyChain(PointChain chain)
    {
        if (terrainFlattener != null)
            terrainFlattener.RemovePath(chain.id);
        if (chain.line != null)
            Destroy(chain.line.gameObject);
        Chains.Remove(chain);
    }

    public void ClearAll()
    {
        Select(null);
        dragged = null;

        foreach (TerrainPoint point in Points)
        {
            if (point.marker != null)
                Destroy(point.marker);
        }

        foreach (PointChain chain in Chains)
        {
            if (chain.line != null)
                Destroy(chain.line.gameObject);
        }

        Points.Clear();
        Chains.Clear();
        Junctions.Clear();
        Stations.Clear();
        pendingTerrainSculpt.Clear();
        if (terrainFlattener != null)
            terrainFlattener.ClearPaths();

        if (splineManager != null)
        {
            InvalidateTrainRoutes();
            splineManager.ClearSplines();
        }
        meshesDirty = true;
    }

    private List<Train> InvalidateTrainRoutes()
    {
        List<Train> detached = new List<Train>();

        foreach (Train train in FindObjectsByType<Train>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (train.splineManager != splineManager) continue;

            if (train.attached)
            {
                detached.Add(train);
                train.attached = false;
            }

            train.history?.splineIndices.Clear();
            train.history?.isReversed.Clear();
            train.pathFollowing = null;
            train.autoDrive = false;
            train.velocity = 0f;
            train.goal = new PathPosition(-1, true);
            train.realGoal = new PathStop(new PathPosition(-1, true), 0f);

            if (train is ScheduledTrain scheduled && scheduled.schedule != null)
                foreach (TrainStation station in scheduled.schedule)
                    if (station != null) station.splineIndex = -1;
        }

        return detached;
    }

    // Puts a train back on the closest point of the rebuilt track.
    private void ReattachTrain(Train train)
    {
        Vector3 position = train.transform.position;
        float best = float.PositiveInfinity;
        int bestSpline = -1;
        float bestT = 0f;

        for (int index = 0; index < splineManager.SplineCount(); index++)
        {
            int count = splineManager.GetSpline(index).points.Count;
            if (count < 2) continue;

            int sampleCount = (count - 1) * samplesPerSegment + 1;
            Vector3[] samples = splineManager.SamplePoints(index, sampleCount);
            for (int i = 0; i < sampleCount; i++)
            {
                float distance = (samples[i] - position).sqrMagnitude;
                if (distance >= best) continue;

                best = distance;
                bestSpline = index;
                bestT = i / (float)(sampleCount - 1);
            }
        }

        if (bestSpline < 0) return;

        train.currentT = bestT;
        train.InitializeHistory(bestSpline, false);
        train.transform.position = splineManager.ComputePoint(bestSpline, bestT);
        train.attached = true;
    }

    private void RefreshTrackMeshes()
    {
        meshesDirty = false;
        if (splineManager == null) return;

        RailsGenerator rails = splineManager.GetComponent<RailsGenerator>();
        TiesGenerator ties = splineManager.GetComponent<TiesGenerator>();
        RailwayMeshManager meshes = splineManager.GetComponent<RailwayMeshManager>();
        if (splineManager.SplineCount() == 0)
        {
            if (meshes != null)
            {
                meshes.SetRails(null);
                meshes.SetTies(null);
            }
            return;
        }

        if (meshes == null) return;
        if (rails != null) rails.GenerateAllRails();
        if (ties != null) ties.GenerateAllTies();
    }

    #endregion
}