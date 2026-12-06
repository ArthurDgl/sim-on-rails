using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// Places the starting stations: short straight tracks at random spots, each with a TrainStation.
public class StationGenerator : MonoBehaviour
{
    [SerializeField] private int stationCount = 3;
    [SerializeField] private float trackLength = 60f;
    [SerializeField] private float minSeparation = 120f;
    [Tooltip("Steepest allowed grade along the station track (rise over run).")]
    [SerializeField] private float maxGrade = 0.25f;
    [SerializeField] private float minHeightAboveWater = 2f;
    [SerializeField] private int maxAttempts = 400;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void EnsureExists()
    {
        if (FindFirstObjectByType<StationGenerator>() != null) return;
        new GameObject("StationGenerator").AddComponent<StationGenerator>();
    }

    // Waits a frame so the terrain and the point placer have finished their own setup.
    private IEnumerator Start()
    {
        yield return null;
        Generate();
    }

    private void Generate()
    {
        PointPlacer placer = FindFirstObjectByType<PointPlacer>();
        Terrain terrain = Terrain.activeTerrain;
        if (placer == null || terrain == null)
        {
            Debug.LogWarning("StationGenerator: needs a PointPlacer and a terrain in the scene.");
            return;
        }

        ProceduralTerrainGenerator generator = terrain.GetComponent<ProceduralTerrainGenerator>();
        float minHeight = generator != null && generator.waterPlane != null
            ? generator.waterPlane.position.y + minHeightAboveWater
            : float.NegativeInfinity;

        Vector3 origin = terrain.transform.position;
        Vector3 size = terrain.terrainData.size;

        List<Vector3> centers = new List<Vector3>();

        for (int attempt = 0; attempt < maxAttempts && centers.Count < stationCount; attempt++)
        {
            float x = Random.Range(origin.x, origin.x + size.x);
            float z = Random.Range(origin.z, origin.z + size.z);
            float angle = Random.Range(0f, Mathf.PI);
            Vector3 direction = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));

            if (!placer.TryProjectToTerrain(x - direction.x * trackLength * 0.5f, z - direction.z * trackLength * 0.5f, out Vector3 start) ||
                !placer.TryProjectToTerrain(x + direction.x * trackLength * 0.5f, z + direction.z * trackLength * 0.5f, out Vector3 end))
                continue;

            if (!placer.IsInsidePlayableArea(start) || !placer.IsInsidePlayableArea(end)) continue;
            if (start.y < minHeight || end.y < minHeight) continue;
            if (Mathf.Abs(end.y - start.y) / trackLength > maxGrade) continue;

            Vector3 center = (start + end) * 0.5f;
            if (centers.Exists(other => Vector3.Distance(other, center) < minSeparation)) continue;

            placer.AddStation($"Station {centers.Count + 1}", start, end);
            centers.Add(center);
        }

        if (centers.Count < stationCount)
            Debug.LogWarning($"StationGenerator: placed {centers.Count} of {stationCount} stations.");
    }
}
