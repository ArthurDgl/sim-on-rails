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
    public TerrainPoint Selected { get; private set; }

    private TerrainPoint dragged;
    private TerrainPoint pendingLink;
    private Vector2 pressScreenPos;
    private Vector2 rightPressScreenPos;
    private bool dragMoved;
    private bool rightClickCandidate;
    private bool meshesDirty;
    private readonly HashSet<PointChain> pendingTerrainSculpt = new HashSet<PointChain>();

    private int nextChainId;
    private Material lineMaterial;
    private MaterialPropertyBlock propertyBlock;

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

    private void Update()
    {
        Mouse mouse = Mouse.current;
        if (mouse == null) return;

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
        else if (dragged != null && mouse.leftButton.isPressed)
            HandleDrag(screenPos);

        if (mouse.leftButton.wasReleasedThisFrame)
        {
            CompletePendingLink();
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
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && !WorldInput.EditingText)
        {
            if (keyboard.backspaceKey.wasPressedThisFrame) ClearAll();
            if (keyboard.deleteKey.wasPressedThisFrame) DeleteSelected();
            if (keyboard.escapeKey.wasPressedThisFrame) Select(null);
        }

        if (meshesDirty && dragged == null)
            RefreshTrackMeshes();
    }

    private void HandleLeftPress(Vector2 screenPos)
    {
        if (WorldInput.PointerOverUI)
            return;

        TerrainPoint picked = PickPoint(screenPos);
        if (HasAttachedTrain())
        {
            dragged = null;
            if (picked != null) Select(picked);
            Debug.LogWarning("PointPlacer: detach trains before editing the track.");
            return;
        }
        if (picked == null)
        {
            dragged = null;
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

    private void HandleDrag(Vector2 screenPos)
    {
        if (HasAttachedTrain())
        {
            dragged = null;
            return;
        }
        if (!dragMoved && Vector2.Distance(screenPos, pressScreenPos) < dragThresholdPixels)
            return;

        dragMoved = true;
        if (pendingLink != null)
        {
            Select(pendingLink);
            pendingLink = null;
        }
        DragPoint(dragged, screenPos);
    }

    #region Bounds

    private bool IsInsidePlayableArea(Vector3 position)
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

        if (extendsSelected && IsMiddlePoint(Selected))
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

        TerrainPoint point = new TerrainPoint(0, position, marker) { chain = chain };
        chain.points.Insert(insertAt, point);
        Points.Add(point);

        Reindex(chain);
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
        return line;
    }

    private void EnsureMarker(TerrainPoint point)
    {
        if (point.marker != null || pointPrefab == null) return;

        point.marker = Instantiate(pointPrefab, point.position, Quaternion.identity, transform);
        Reindex(point.chain);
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

        float scale = selected ? selectedScale : (isJunction ? junctionScale : 1f);
        point.marker.transform.localScale = pointPrefab.transform.localScale * scale;

        Renderer markerRenderer = point.marker.GetComponentInChildren<Renderer>();
        if (markerRenderer == null) return;

        if (selected || isJunction)
        {
            Color color = selected ? selectedColor : (isBranch ? branchColor : junctionColor);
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
            return a.chain == b.chain ? CloseLoop(a, b) : MergeChains(a, b);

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

    private bool CreateSwitch(TerrainPoint host, TerrainPoint branch)
    {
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
        if (member.marker != null)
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
        if (HasAttachedTrain())
        {
            Debug.LogWarning("PointPlacer: detach trains before editing the track.");
            return;
        }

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
        InvalidateTrainRoutes();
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
        if (HasAttachedTrain())
        {
            Debug.LogWarning("PointPlacer: detach trains before editing the track.");
            return;
        }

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

    private bool HasAttachedTrain()
    {
        foreach (Train train in FindObjectsByType<Train>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (train.splineManager == splineManager && train.attached) return true;
        return false;
    }

    private void InvalidateTrainRoutes()
    {
        foreach (Train train in FindObjectsByType<Train>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (train.splineManager != splineManager) continue;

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