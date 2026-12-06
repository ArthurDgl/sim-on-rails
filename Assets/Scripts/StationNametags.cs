using UnityEngine;

// Draws a nametag above each station on the map.
public class StationNametags : MonoBehaviour
{
    [SerializeField] private float tagHeight = 8f;

    private PointPlacer placer;
    private SplineManager splines;
    private GUIStyle style;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void EnsureExists()
    {
        if (FindFirstObjectByType<StationNametags>() != null) return;
        new GameObject("StationNametags").AddComponent<StationNametags>();
    }

    private void OnGUI()
    {
        if (placer == null) placer = FindFirstObjectByType<PointPlacer>();
        if (splines == null) splines = FindFirstObjectByType<SplineManager>();

        Camera cam = Camera.main;
        if (cam == null || placer == null || splines == null) return;

        style ??= new GUIStyle(GUI.skin.box) { alignment = TextAnchor.MiddleCenter };

        foreach (StationTrack track in placer.Stations)
        {
            TrainStation station = track.station;
            if (station.splineIndex < 0 || station.splineIndex >= splines.SplineCount()) continue;

            Vector3 world = splines.ComputePoint(station.splineIndex, station.stationT) + Vector3.up * tagHeight;
            Vector3 screen = cam.WorldToScreenPoint(world);
            if (screen.z <= 0f) continue;

            GUIContent content = new GUIContent(station.name);
            Vector2 size = style.CalcSize(content);
            GUI.Box(new Rect(screen.x - size.x * 0.5f, Screen.height - screen.y - size.y * 0.5f, size.x, size.y), content, style);
        }
    }
}
