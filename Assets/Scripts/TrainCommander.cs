using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

// Holding Ctrl previews a path from the selected train to the track under the cursor; clicking drives there.
public class TrainCommander : MonoBehaviour
{
    private const int SamplesPerPoint = 12;
    private const int PreviewSamplesPerSpline = 24;

    [SerializeField] private float pickRadiusPixels = 30f;
    [SerializeField] private float lineWidth = 0.5f;
    [SerializeField] private float lineLift = 0.6f;
    [SerializeField] private Color lineColor = new Color(0.2f, 1f, 0.4f);

    private Camera cam;
    private PointPlacer pointPlacer;
    private LineRenderer line;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void EnsureExists()
    {
        if (FindFirstObjectByType<TrainCommander>() != null) return;
        new GameObject("TrainCommander").AddComponent<TrainCommander>();
    }

    private void Awake()
    {
        line = gameObject.AddComponent<LineRenderer>();
        line.useWorldSpace = true;
        line.widthMultiplier = lineWidth;
        line.numCornerVertices = 4;
        line.numCapVertices = 4;
        line.sharedMaterial = new Material(Shader.Find("Sprites/Default"));
        line.startColor = lineColor;
        line.endColor = lineColor;
        line.positionCount = 0;
    }

    private void Update()
    {
        Keyboard keyboard = Keyboard.current;
        Mouse mouse = Mouse.current;
        if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame)
            TrainVisuals.Deselect();

        Train train = TrainVisuals.Selected != null ? TrainVisuals.Selected.Train : null;
        bool ctrlHeld = keyboard != null && keyboard.ctrlKey.isPressed;
        if (mouse == null || !ctrlHeld || !CanCommand(train) || WorldInput.PointerOverUI ||
            !TryPickTrack(train.splineManager, mouse.position.ReadValue(), out int spline, out float t))
        {
            line.positionCount = 0;
            return;
        }

        bool reverse = keyboard.xKey.isPressed;
        if (!TryPlan(train, spline, t, reverse, out List<PathPosition> path, out bool forward))
        {
            line.positionCount = 0;
            return;
        }

        DrawPath(train, path, t);

        if (mouse.leftButton.wasPressedThisFrame && !mouse.rightButton.isPressed)
            train.DriveTo(new PathStop(new PathPosition(spline, forward), t));
    }

    private bool CanCommand(Train train)
    {
        if (pointPlacer == null) pointPlacer = FindFirstObjectByType<PointPlacer>();
        if (cam == null) cam = Camera.main;

        return train != null && cam != null && train.attached && train.splineManager != null &&
            train.history != null && train.history.splineIndices.Count > 0 &&
            train.history.isReversed.Count > 0 &&
            (pointPlacer == null || !pointPlacer.EditingEnabled);
    }

    private bool TryPickTrack(SplineManager splines, Vector2 screenPos, out int bestSpline, out float bestT)
    {
        bestSpline = -1;
        bestT = 0f;

        float best = pickRadiusPixels * Mathf.Max(1f, Screen.height / 1080f);

        for (int index = 0; index < splines.SplineCount(); index++)
        {
            int count = splines.GetSpline(index).points.Count;
            if (count < 2) continue;

            int sampleCount = (count - 1) * SamplesPerPoint + 1;
            Vector3[] samples = splines.SamplePoints(index, sampleCount);

            for (int i = 0; i < sampleCount - 1; i++)
            {
                Vector3 a = cam.WorldToScreenPoint(samples[i]);
                Vector3 b = cam.WorldToScreenPoint(samples[i + 1]);
                if (a.z < 0f || b.z < 0f) continue;

                Vector2 ab = (Vector2)b - (Vector2)a;
                float lengthSqr = ab.sqrMagnitude;
                float along = lengthSqr > 0f ? Mathf.Clamp01(Vector2.Dot(screenPos - (Vector2)a, ab) / lengthSqr) : 0f;
                float distance = Vector2.Distance(screenPos, (Vector2)a + ab * along);
                if (distance >= best) continue;

                best = distance;
                bestSpline = index;
                bestT = (i + along) / (sampleCount - 1);
            }
        }

        return bestSpline >= 0;
    }

    // Picks the goal direction with the shortest path; holding reverse picks the other one.
    private static bool TryPlan(Train train, int spline, float t, bool reverse, out List<PathPosition> path, out bool forward)
    {
        List<PathPosition> forwardPath = FindPath(train, spline, true, t, out float forwardCost);
        List<PathPosition> backwardPath = FindPath(train, spline, false, t, out float backwardCost);

        bool forwardIsShorter = forwardCost <= backwardCost;
        bool useForward = forwardIsShorter ^ reverse;

        // Fall back to the only reachable direction.
        if (useForward && forwardPath == null) useForward = false;
        else if (!useForward && backwardPath == null) useForward = true;

        path = useForward ? forwardPath : backwardPath;
        forward = useForward;
        return path != null;
    }

    private static List<PathPosition> FindPath(Train train, int spline, bool forward, float t, out float cost)
    {
        cost = float.PositiveInfinity;

        SplineManager splines = train.splineManager;
        PathPosition start = train.GetCurrentPathPosition();
        PathPosition goal = new PathPosition(spline, forward);

        if (start.Equals(goal) && (forward ? t < train.currentT : t > train.currentT))
            return null;

        List<PathPosition> path = splines.Pathfind(start, goal);
        if (path == null || path.Count == 0) return null;

        cost = splines.GetDistanceAlongPath(path, train.currentT, t);
        return path;
    }

    private void DrawPath(Train train, List<PathPosition> path, float goalT)
    {
        List<Vector3> points = new List<Vector3>();
        SplineManager splines = train.splineManager;

        for (int i = 0; i < path.Count; i++)
        {
            bool forward = path[i].isGoingForward;
            float startT = i == 0 ? train.currentT : (forward ? 0f : 1f);
            float endT = i == path.Count - 1 ? goalT : (forward ? 1f : 0f);

            for (int step = 0; step <= PreviewSamplesPerSpline; step++)
            {
                float t = Mathf.Lerp(startT, endT, step / (float)PreviewSamplesPerSpline);
                points.Add(splines.ComputePoint(path[i].splineIndex, t) + Vector3.up * lineLift);
            }
        }

        line.positionCount = points.Count;
        line.SetPositions(points.ToArray());
    }
}
