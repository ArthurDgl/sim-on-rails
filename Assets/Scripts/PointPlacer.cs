using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

public class PointPlacer : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private Camera cam;
    [SerializeField] private GameObject pointPrefab;      // a small sphere, for example
    [SerializeField] private LayerMask terrainLayer;      // set to the layer of your terrain

    [Header("Settings")]
    [SerializeField] private float heightOffset = 0.3f;   // how far above the terrain
    [SerializeField] private float maxRayDistance = 2000f;

    [Header("Selection")]
    [SerializeField] private float pickRadiusPixels = 40f;   // click this close to a point to select it
    [SerializeField] private Color selectedColor = Color.red;
    [SerializeField] private float selectedScale = 1.5f;
    [SerializeField] private Color junctionColor = Color.cyan;   // points that are part of a switch
    [SerializeField] private float junctionScale = 1.25f;
    [SerializeField] private Color branchColor = new Color(1f, 0.55f, 0f);   // alternate branch end of a switch
    [SerializeField] private float branchMarkerLift = 1f;   // the branch marker floats above the switch so both can be clicked
    [SerializeField] private bool selectNewPointAfterLink = true;   // lets you keep extending a chain by clicking

    [Header("Dragging")]
    [SerializeField] private float dragThresholdPixels = 5f;   // movement needed before a press becomes a drag

    [Header("Spline")]
    [SerializeField] private SplineManager splineManager;
    [SerializeField] private int samplesPerSegment = 20;
    [SerializeField] private float lineWidth = 0.3f;
    [SerializeField] private Color lineColor = Color.yellow;

    public List<TerrainPoint> Points { get; } = new List<TerrainPoint>();      // every point, all chains
    public List<PointChain> Chains { get; } = new List<PointChain>();
    public List<PointJunction> Junctions { get; } = new List<PointJunction>();
    public TerrainPoint Selected { get; private set; }

    private TerrainPoint dragged;
    private Vector2 pressScreenPos;
    private bool dragMoved;

    private int nextChainId;
    private Material lineMaterial;

    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor"); // URP / HDRP
    private static readonly int ColorId = Shader.PropertyToID("_Color");         // Built-in
    private MaterialPropertyBlock propertyBlock;

    private void Awake()
    {
        if (cam == null) cam = Camera.main;
        propertyBlock = new MaterialPropertyBlock();
    }

    private void Update()
    {
        Mouse mouse = Mouse.current;
        if (mouse == null) return;

        Vector2 screenPos = mouse.position.ReadValue();

        if (mouse.rightButton.wasPressedThisFrame)
            Select(null);

        if (mouse.leftButton.wasPressedThisFrame)
        {
            // Alt + left mouse is used by the camera to rotate
            if (Keyboard.current != null && Keyboard.current.leftAltKey.isPressed)
                return;

            // Ignore clicks on UI elements
            if (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject())
                return;

            TerrainPoint picked = PickPoint(screenPos);
            if (picked != null)
            {
                // Two points of the same junction sit at the same spot: clicking one then the other is not a link
                bool sameJunction = Selected != null && Selected.junction != null && picked.junction == Selected.junction;
                bool linkClick = Selected != null && picked != Selected && !sameJunction;

                if (linkClick && TryLinkPoints(Selected, picked))
                {
                    dragged = null;
                    Select(null);
                }
                else
                {
                    Select(picked);
                    dragged = picked;
                    pressScreenPos = screenPos;
                    dragMoved = false;
                }
            }
            else
            {
                dragged = null;
                TryPlacePoint(screenPos);
            }
        }
        else if (dragged != null && mouse.leftButton.isPressed)
        {
            if (dragMoved || Vector2.Distance(screenPos, pressScreenPos) >= dragThresholdPixels)
            {
                dragMoved = true;
                DragPoint(dragged, screenPos);
            }
        }

        if (mouse.leftButton.wasReleasedThisFrame)
            dragged = null;
    }

    private void LateUpdate()
    {
        Keyboard kb = Keyboard.current;
        if (kb == null) return;

        if (kb.backspaceKey.wasPressedThisFrame) ClearAll();
        if (kb.deleteKey.wasPressedThisFrame) DeleteSelected();
        if (kb.escapeKey.wasPressedThisFrame) Select(null);
    }

    // ---------- Placement ----------

    private void TryPlacePoint(Vector2 screenPos)
    {
        if (cam == null) { Debug.LogError("PointPlacer: no camera"); return; }
        if (pointPrefab == null) { Debug.LogError("PointPlacer: no point prefab"); return; }

        // Extending past a junction point would move the spline end away from its Switch
        if (Selected != null && Selected.junction != null)
        {
            Debug.LogWarning("PointPlacer: the selected point is part of a junction. Extend a spline from another point instead.");
            return;
        }

        Ray ray = cam.ScreenPointToRay(screenPos);

        if (Physics.Raycast(ray, out RaycastHit hit, maxRayDistance, terrainLayer))
        {
            // Offset along the surface normal, so it also works on steep slopes
            Vector3 pos = hit.point + hit.normal * heightOffset;

            bool linkToSelected = Selected != null;
            PointChain chain;
            int insertAt;

            if (linkToSelected)
            {
                // Extend the selected point's chain
                chain = Selected.chain;
                int i = chain.points.IndexOf(Selected);

                // First point of a longer chain: extend backwards. Otherwise insert right after it.
                insertAt = (i == 0 && chain.points.Count > 1) ? 0 : i + 1;
            }
            else
            {
                // Standalone point: starts its own chain, no spline yet
                chain = CreateChain();
                insertAt = 0;
            }

            TerrainPoint newPoint = CreatePoint(pos, chain, insertAt);
            RefreshChain(chain);

            if (linkToSelected && selectNewPointAfterLink)
                Select(newPoint);
        }
        else
        {
            // Diagnostic: tells you what is under the cursor, ignoring the layer mask
            if (Physics.Raycast(ray, out RaycastHit anyHit, maxRayDistance))
                Debug.LogWarning($"PointPlacer: ray hit '{anyHit.collider.name}' on layer '{LayerMask.LayerToName(anyHit.collider.gameObject.layer)}', which is not in the Terrain Layer mask.");
            else
                Debug.LogWarning("PointPlacer: ray hit no collider at all. Check the terrain has a Terrain Collider with its Terrain Data assigned.");
        }
    }

    private TerrainPoint CreatePoint(Vector3 pos, PointChain chain, int insertAt)
    {
        GameObject marker = Instantiate(pointPrefab, pos, Quaternion.identity, transform);

        TerrainPoint point = new TerrainPoint(0, pos, marker) { chain = chain };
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

        GameObject go = new GameObject($"SplineLine_{chainId}");
        go.transform.SetParent(transform, false);

        LineRenderer lr = go.AddComponent<LineRenderer>();
        lr.useWorldSpace = true;
        lr.positionCount = 0;
        lr.widthMultiplier = lineWidth;
        lr.numCornerVertices = 4;
        lr.numCapVertices = 4;
        lr.sharedMaterial = lineMaterial;
        lr.startColor = lineColor;
        lr.endColor = lineColor;
        return lr;
    }

    /// <summary>Gives a hidden point (the twin of a switch) a visible marker.</summary>
    private void EnsureMarker(TerrainPoint p)
    {
        if (p.marker != null || pointPrefab == null) return;

        p.marker = Instantiate(pointPrefab, p.position, Quaternion.identity, transform);
        Reindex(p.chain);
    }

    // ---------- Selection ----------

    /// <summary>Returns the point closest to the cursor (in screen pixels), or null if none is close enough.</summary>
    private TerrainPoint PickPoint(Vector2 screenPos)
    {
        if (cam == null) return null;

        // Minimum radius: defined for 1080p, grows on bigger screens but never shrinks on small windows
        float minRadius = pickRadiusPixels * Mathf.Max(1f, Screen.height / 1080f);

        // Every point under the cursor, with its distance in pixels
        var hits = new List<(TerrainPoint point, float dist)>();

        foreach (TerrainPoint p in Points)
        {
            if (p.marker == null) continue;   // hidden twin

            Vector3 sp = cam.WorldToScreenPoint(p.marker.transform.position);
            if (sp.z < 0f) continue; // behind the camera

            // Never smaller than the marker itself as it appears on screen
            float radius = Mathf.Max(minRadius, ScreenRadiusOf(p.marker));

            float d = Vector2.Distance(screenPos, new Vector2(sp.x, sp.y));
            if (d <= radius) hits.Add((p, d));
        }

        if (hits.Count == 0) return null;

        float nearest = hits.Min(h => h.dist);

        // Points at the same spot form a stack: switch first, then main, then branch
        List<TerrainPoint> stack = hits
            .Where(h => h.dist <= nearest + 0.5f)
            .Select(h => h.point)
            .OrderBy(StackPriority)
            .ToList();

        // Clicking again on a stack selects the next point in it
        int current = stack.IndexOf(Selected);
        return current >= 0 ? stack[(current + 1) % stack.Count] : stack[0];
    }

    /// <summary>Radius in pixels of a marker as it currently appears on screen.</summary>
    private float ScreenRadiusOf(GameObject marker)
    {
        Renderer r = marker.GetComponentInChildren<Renderer>();
        if (r == null) return 0f;

        Bounds b = r.bounds;
        float worldRadius = Mathf.Max(b.extents.x, b.extents.y, b.extents.z);

        Vector3 center = cam.WorldToScreenPoint(b.center);
        Vector3 edge = cam.WorldToScreenPoint(b.center + cam.transform.right * worldRadius);

        return Mathf.Abs(edge.x - center.x) * 1.15f;   // small margin around the visible edge
    }

    private static int StackPriority(TerrainPoint p)
    {
        if (p.junction == null || p.junction.source == p) return 0;   // the switch comes first
        return p.junction.main == p ? 1 : 2;
    }

    public void Select(TerrainPoint point)
    {
        if (Selected == point) return;

        TerrainPoint old = Selected;
        Selected = point;
        ApplyVisual(old, false);
        ApplyVisual(Selected, true);

        if (point != null && point.junction != null)
            Debug.Log($"PointPlacer: selected the {RoleOf(point)} of a junction.");
    }

    private static string RoleOf(TerrainPoint p)
    {
        PointJunction j = p.junction;
        if (j.source == p) return "switch";
        if (j.main == p) return "main spline";
        return "alternate branch";
    }

    private void ApplyVisual(TerrainPoint p, bool selected)
    {
        if (p == null || p.marker == null) return;


        bool isJunction = p.junction != null;
        bool isBranch = isJunction && p.junction.branch == p;
        float scale = selected ? selectedScale : (isJunction ? junctionScale : 1f);
        p.marker.transform.localScale = pointPrefab.transform.localScale * scale;

        Renderer r = p.marker.GetComponentInChildren<Renderer>();
        if (r == null) return;

        if (selected || isJunction)
        {
            Color c = selected ? selectedColor : (isBranch ? branchColor : junctionColor);
            r.GetPropertyBlock(propertyBlock);
            propertyBlock.SetColor(BaseColorId, c);
            propertyBlock.SetColor(ColorId, c);
            r.SetPropertyBlock(propertyBlock);
        }
        else
        {
            r.SetPropertyBlock(null); // back to the prefab's own material
        }
    }

    // ---------- Linking two existing points ----------

    /// <summary>
    /// Links a (the point that was selected first) and b (the point just clicked).
    /// Returns false, after logging why, when the link is not possible.
    /// </summary>
    private bool TryLinkPoints(TerrainPoint a, TerrainPoint b)
    {
        if (splineManager == null)
        {
            Debug.LogError("PointPlacer: no SplineManager assigned.");
            return false;
        }

        if (a.junction != null || b.junction != null)
        {
            Debug.LogWarning("PointPlacer: one of these points is already part of a junction.");
            return false;
        }

        PointChain ca = a.chain;
        PointChain cb = b.chain;
        bool aHasSpline = ca.points.Count >= 2;
        bool bHasSpline = cb.points.Count >= 2;

        // Neither point has a spline: create one between them
        if (!aHasSpline && !bHasSpline)
        {
            cb.points.Clear();
            RemoveEmptyChain(cb);

            b.chain = ca;
            ca.points.Add(b);

            Reindex(ca);
            RefreshChain(ca);
            return true;
        }

        // Only one point has a spline: add the other point to it
        if (aHasSpline != bHasSpline)
        {
            TerrainPoint anchor = aHasSpline ? a : b;
            TerrainPoint lone = aHasSpline ? b : a;

            PointChain target = anchor.chain;
            PointChain from = lone.chain;

            int i = target.points.IndexOf(anchor);
            int insertAt = (i == 0 && target.points.Count > 1) ? 0 : i + 1;

            from.points.Clear();
            RemoveEmptyChain(from);

            lone.chain = target;
            target.points.Insert(insertAt, lone);

            Reindex(target);
            RefreshChain(target);
            return true;
        }

        // Both points have a spline
        return TryJoinSplines(a, b);
    }

    private bool TryJoinSplines(TerrainPoint a, TerrainPoint b)
    {
        bool aEnd = TryGetEnd(a, out _);
        bool bEnd = TryGetEnd(b, out _);

        // Both are the start or end of their spline: merge into one clean spline (no Switch needed)
        if (aEnd && bEnd)
            return a.chain == b.chain ? CloseLoop(a, b) : MergeChains(a, b);

        // At least one point is in the middle of its spline: that point becomes the Switch.
        // B (the clicked point) is the switch when it is in the middle, otherwise A is.
        TerrainPoint host = !bEnd ? b : a;
        TerrainPoint branch = !bEnd ? a : b;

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

    /// <summary>Joins two splines end to end into one spline. The two points stay distinct points.</summary>
    private bool MergeChains(TerrainPoint a, TerrainPoint b)
    {
        PointChain ca = a.chain;
        PointChain cb = b.chain;

        // Orient both chains so that a is the last point of ca and b the first point of cb
        if (ca.points[0] == a) ca.points.Reverse();
        if (cb.points[cb.points.Count - 1] == b) cb.points.Reverse();

        foreach (TerrainPoint p in cb.points) p.chain = ca;
        ca.points.AddRange(cb.points);
        cb.points.Clear();
        RemoveEmptyChain(cb);

        Reindex(ca);
        RebuildAllSplines();   // cb's spline is gone: indices shift

        Debug.Log($"PointPlacer: merged into one spline of {ca.points.Count} points.");
        return true;
    }

    /// <summary>The two ends of one spline are joined: b is snapped onto a and a Switch closes the loop.</summary>
    private bool CloseLoop(TerrainPoint a, TerrainPoint b)
    {
        if (a.chain.points.Count < 3)
        {
            Debug.LogWarning("PointPlacer: a spline needs at least 3 points to be closed into a loop.");
            return false;
        }

        SetPointPosition(b, a.position);

        PointJunction j = new PointJunction { source = a, main = b };
        AddJunction(j);
        RebuildAllSplines();
        FinishJunction(j);
        return true;
    }

    /// <summary>
    /// host is in the middle of its spline and becomes the Switch: its spline is cut in two at host,
    /// the second half is the default (main) destination and branch's spline is the alternate one.
    /// </summary>
    private bool CreateSwitch(TerrainPoint host, TerrainPoint branch)
    {
        PointChain main = host.chain;
        int k = main.points.IndexOf(host);

        // Second half of the main spline, starting with a hidden twin of host at the same position
        PointChain second = CreateChain();
        TerrainPoint twin = new TerrainPoint(0, host.position, null) { chain = second };

        List<TerrainPoint> tail = main.points.GetRange(k + 1, main.points.Count - (k + 1));
        main.points.RemoveRange(k + 1, tail.Count);

        second.points.Add(twin);
        second.points.AddRange(tail);
        foreach (TerrainPoint p in tail) p.chain = second;
        Points.Add(twin);

        Reindex(main);
        Reindex(second);

        // The branch end is snapped onto the switch
        SetPointPosition(branch, host.position);

        PointJunction j = new PointJunction { source = host, main = twin, branch = branch };
        AddJunction(j);
        RebuildAllSplines();
        FinishJunction(j);
        return true;
    }

    private void AddJunction(PointJunction j)
    {
        foreach (TerrainPoint m in j.Members())
        {
            m.junction = j;
            if (m.marker != null) m.marker.transform.position = MarkerPosition(m);   // lifts the branch marker
        }
        Junctions.Add(j);
    }

    /// <summary>Dissolves a junction. Hidden points get a marker, so every point stays editable.</summary>
    private void DissolveJunction(PointJunction j)
    {
        Junctions.Remove(j);

        foreach (TerrainPoint m in j.Members())
        {
            m.junction = null;
            EnsureMarker(m);
            if (m.marker != null) m.marker.transform.position = MarkerPosition(m);   // back to the real position
            ApplyVisual(m, m == Selected);
        }
    }

    private void FinishJunction(PointJunction j)
    {
        if (j.source.junction != j) return;   // it was dissolved during the rebuild

        foreach (TerrainPoint m in j.Members())
            ApplyVisual(m, m == Selected);

        // Ask SplineManager what a train leaving the source spline can reach
        TryGetEnd(j.source, out bool sourceIsStart);
        int sourceSpline = j.source.chain.splineIndex;
        List<PathPosition> next = splineManager.GetNeighbors(new PathPosition(sourceSpline, !sourceIsStart));
        string destinations = string.Join(", ", next.Select(n =>
            $"spline {n.splineIndex} (entered at its {(n.isGoingForward ? "start" : "end")})"));

        Debug.Log($"PointPlacer: switch on spline {sourceSpline}, reachable from it: {destinations}");
    }

    /// <summary>True when the point is the first or last point of a spline (isStart tells which one).</summary>
    private static bool TryGetEnd(TerrainPoint p, out bool isStart)
    {
        isStart = false;
        List<TerrainPoint> pts = p.chain.points;
        if (pts.Count < 2) return false;

        if (pts[0] == p) { isStart = true; return true; }
        if (pts[pts.Count - 1] == p) { isStart = false; return true; }
        return false;
    }

    // ---------- Edit ----------

    public void DeleteSelected()
    {
        if (Selected == null) return;

        dragged = null;

        TerrainPoint p = Selected;
        Select(null);

        PointChain chain = p.chain;
        bool wasJunction = p.junction != null;
        if (wasJunction) DissolveJunction(p.junction);

        if (p.marker != null) Destroy(p.marker);
        chain.points.Remove(p);
        Points.Remove(p);

        if (chain.points.Count == 0)
        {
            RemoveEmptyChain(chain);
            return;
        }

        Reindex(chain);

        // A Switch cannot be removed from SplineManager, so a deleted junction point forces a full rebuild
        if (wasJunction) RebuildAllSplines();
        else RefreshChain(chain);
    }

    private void DragPoint(TerrainPoint p, Vector2 screenPos)
    {
        if (p.marker == null || cam == null) return;

        Ray ray = cam.ScreenPointToRay(screenPos);
        if (!Physics.Raycast(ray, out RaycastHit hit, maxRayDistance, terrainLayer))
            return; // cursor is off the terrain: keep the last valid position

        Vector3 pos = hit.point + hit.normal * heightOffset;

        SetPointPosition(p, pos);

        // The points of a junction are at the same spot: they move together
        PointJunction j = p.junction;
        if (j != null)
            foreach (TerrainPoint m in j.Members())
                SetPointPosition(m, pos);

        RefreshChain(p.chain);
        if (j != null)
            foreach (TerrainPoint m in j.Members())
                if (m.chain != p.chain) RefreshChain(m.chain);
    }

    private Vector3 MarkerPosition(TerrainPoint p)
    {
        bool isBranch = p.junction != null && p.junction.branch == p;
        return isBranch ? p.position + Vector3.up * branchMarkerLift : p.position;
    }

    private void SetPointPosition(TerrainPoint p, Vector3 pos)
    {
        p.position = pos;                                                          // data used by the spline
        if (p.marker != null) p.marker.transform.position = MarkerPosition(p);    // visual
    }

    /// <summary>Keeps index values contiguous (0..n-1) inside a chain and in sync with its order.</summary>
    private void Reindex(PointChain chain)
    {
        for (int i = 0; i < chain.points.Count; i++)
        {
            chain.points[i].index = i;
            if (chain.points[i].marker != null)
                chain.points[i].marker.name = $"Chain{chain.id}_Point{i}";
        }
    }

    // ---------- Splines ----------

    /// <summary>Creates or updates the spline of a chain, and redraws its line.</summary>
    private void RefreshChain(PointChain chain)
    {
        if (splineManager == null)
        {
            Debug.LogError("PointPlacer: no SplineManager assigned.");
            return;
        }

        // A spline needs at least 2 points
        if (chain.points.Count < 2)
        {
            if (chain.splineIndex >= 0) RebuildAllSplines();   // its spline has to disappear
            else if (chain.line != null) chain.line.positionCount = 0;
            return;
        }

        Vector3[] positions = PositionsOf(chain);

        if (chain.splineIndex < 0)
        {
            chain.splineIndex = splineManager.FromPoints(positions);
        }
        else
        {
            // Spline is a struct, but its points list is a reference: editing it updates the real spline.
            // This keeps the spline index and its Switches unchanged.
            List<Vector3> splinePoints = splineManager.GetSpline(chain.splineIndex).points;
            splinePoints.Clear();
            splinePoints.AddRange(positions);
        }

        RedrawChainAndNeighbors(chain);
    }

    private static Vector3[] PositionsOf(PointChain chain)
    {
        return chain.points.Select(p => p.position).ToArray();
    }

    private void RedrawLine(PointChain chain)
    {
        if (chain.line == null) return;

        if (splineManager == null || chain.splineIndex < 0 || chain.points.Count < 2)
        {
            chain.line.positionCount = 0;
            return;
        }

        int count = (chain.points.Count - 1) * samplesPerSegment + 1;
        Vector3[] samples = splineManager.SamplePoints(chain.splineIndex, count);
        chain.line.positionCount = samples.Length;
        chain.line.SetPositions(samples);
    }

    /// <summary>A spline joined through a Switch uses its neighbor's tangent, so the neighbors' lines change too.</summary>
    private void RedrawChainAndNeighbors(PointChain chain)
    {
        RedrawLine(chain);

        foreach (PointJunction j in Junctions)
        {
            bool touches = false;
            foreach (TerrainPoint m in j.Members())
                if (m.chain == chain) { touches = true; break; }

            if (!touches) continue;

            foreach (TerrainPoint m in j.Members())
                RedrawLine(m.chain);
        }
    }

    private bool IsJunctionValid(PointJunction j)
    {
        if (j.source == null || j.main == null) return false;

        foreach (TerrainPoint m in j.Members())
            if (!TryGetEnd(m, out _) || m.chain.splineIndex < 0)
                return false;

        return true;
    }

    private void ConnectJunction(PointJunction j)
    {
        TryGetEnd(j.source, out bool sourceIsStart);
        TryGetEnd(j.main, out bool mainIsStart);

        int branchSpline = -1;
        bool branchIsStart = false;
        if (j.branch != null)
        {
            TryGetEnd(j.branch, out branchIsStart);
            branchSpline = j.branch.chain.splineIndex;
        }

        // source = the switch, main = default destination, branch = alternate destination
        splineManager.ConnectSplines(
            j.source.chain.splineIndex, sourceIsStart,
            j.main.chain.splineIndex, mainIsStart,
            branchSpline, branchIsStart);
    }

    /// <summary>
    /// SplineManager can neither remove a Switch nor remove a spline without shifting the indices stored in
    /// the Switches. So whenever the structure changes, every spline and every junction is created again.
    /// </summary>
    private void RebuildAllSplines()
    {
        if (splineManager == null) return;

        splineManager.ClearSplines();

        foreach (PointChain chain in Chains)
            chain.splineIndex = chain.points.Count >= 2 ? splineManager.FromPoints(PositionsOf(chain)) : -1;

        // Dissolve junctions that are no longer valid (point deleted, no longer an end point, spline gone)
        for (int i = Junctions.Count - 1; i >= 0; i--)
            if (!IsJunctionValid(Junctions[i]))
                DissolveJunction(Junctions[i]);

        foreach (PointJunction j in Junctions)
            ConnectJunction(j);

        foreach (PointChain chain in Chains)
            RedrawLine(chain);
    }

    private void RemoveEmptyChain(PointChain chain)
    {
        if (chain.line != null) Destroy(chain.line.gameObject);
        Chains.Remove(chain);
    }

    /// <summary>Deletes every point, chain, junction and spline.</summary>
    public void ClearAll()
    {
        Select(null);
        dragged = null;

        foreach (TerrainPoint p in Points)
            if (p.marker != null) Destroy(p.marker);

        foreach (PointChain chain in Chains)
            if (chain.line != null) Destroy(chain.line.gameObject);

        Points.Clear();
        Chains.Clear();
        Junctions.Clear();

        if (splineManager != null) splineManager.ClearSplines();
    }
}