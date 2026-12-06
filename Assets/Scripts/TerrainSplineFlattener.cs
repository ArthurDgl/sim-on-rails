using System.Collections.Generic;
using UnityEngine;

[RequireComponent(typeof(Terrain))]
public class TerrainSplineFlattener : MonoBehaviour
{
    [Header("Shape")]
    [Tooltip("Vertical distance between the spline and the ground right under it.")]
    public float heightOffset = 0.3f;

    [Tooltip("Width (meters) of the band that is set exactly to the spline height.")]
    [Min(0f)] public float flatWidth = 4f;

    [Tooltip("Distance (meters) on each side over which the terrain blends back to its natural shape.")]
    [Min(0f)] public float falloffWidth = 8f;

    [Header("Sampling")]
    [Tooltip("Distance (meters) between spline samples. Smaller values are more accurate but slower.")]
    [Min(0.05f)] public float sampleSpacing = 0.5f;

    private Terrain terrain;
    private float[,] baseHeights;
    private readonly Dictionary<int, Vector3[]> paths = new Dictionary<int, Vector3[]>();
    private readonly Dictionary<int, RectInt> pathBounds = new Dictionary<int, RectInt>();

    private float Radius => flatWidth * 0.5f + falloffWidth;

    private void Awake()
    {
        terrain = GetComponent<Terrain>();
    }

    private void OnDestroy()
    {
        if (baseHeights != null && terrain != null && terrain.terrainData != null &&
            terrain.terrainData.heightmapResolution == baseHeights.GetLength(0))
            terrain.terrainData.SetHeights(0, 0, baseHeights);
    }

    public void CaptureBaseHeights()
    {
        if (terrain == null) terrain = GetComponent<Terrain>();
        if (terrain == null || terrain.terrainData == null) return;

        TerrainData data = terrain.terrainData;
        int resolution = data.heightmapResolution;
        baseHeights = data.GetHeights(0, 0, resolution, resolution);

        pathBounds.Clear();
        foreach (KeyValuePair<int, Vector3[]> path in paths)
            pathBounds[path.Key] = ComputeBounds(path.Value);

        if (paths.Count > 0)
            Apply(new RectInt(0, 0, resolution, resolution));
    }

    public void SetPath(int id, SplineManager splineManager, int splineIndex)
    {
        if (splineManager == null || splineIndex < 0 || splineIndex >= splineManager.SplineCount())
        {
            RemovePath(id);
            return;
        }

        float length = splineManager.ApproximateSplineLength(splineIndex);
        int count = Mathf.Clamp(Mathf.CeilToInt(length / Mathf.Max(sampleSpacing, 0.05f)) + 1, 2, 20000);
        SetPath(id, splineManager.SamplePoints(splineIndex, count));
    }

    public void SetPath(int id, Vector3[] samples)
    {
        if (!EnsureBase()) return;

        if (samples == null || samples.Length < 2)
        {
            RemovePath(id);
            return;
        }

        RectInt newBounds = ComputeBounds(samples);
        RectInt region = pathBounds.TryGetValue(id, out RectInt oldBounds)
            ? Union(oldBounds, newBounds)
            : newBounds;

        paths[id] = samples;
        pathBounds[id] = newBounds;
        Apply(region);
    }

    public void RemovePath(int id)
    {
        if (!pathBounds.TryGetValue(id, out RectInt bounds)) return;

        paths.Remove(id);
        pathBounds.Remove(id);
        if (EnsureBase()) Apply(bounds);
    }

    public void ClearPaths()
    {
        paths.Clear();
        pathBounds.Clear();

        if (baseHeights != null && EnsureBase())
            terrain.terrainData.SetHeights(0, 0, baseHeights);
    }

    private bool EnsureBase()
    {
        if (terrain == null) terrain = GetComponent<Terrain>();
        if (terrain == null || terrain.terrainData == null) return false;

        int resolution = terrain.terrainData.heightmapResolution;
        if (baseHeights == null || baseHeights.GetLength(0) != resolution || baseHeights.GetLength(1) != resolution)
            baseHeights = terrain.terrainData.GetHeights(0, 0, resolution, resolution);
        return true;
    }

    private void Apply(RectInt region)
    {
        TerrainData data = terrain.terrainData;
        int resolution = data.heightmapResolution;
        region = Clamp(region, resolution);
        if (region.width <= 0 || region.height <= 0) return;

        int width = region.width;
        int height = region.height;
        Vector3 origin = terrain.transform.position;
        Vector3 size = data.size;
        float cellX = size.x / (resolution - 1);
        float cellZ = size.z / (resolution - 1);
        float radius = Radius;
        float halfFlat = flatWidth * 0.5f;

        float[,] bestDistance = new float[height, width];
        float[,] bestHeight = new float[height, width];
        for (int z = 0; z < height; z++)
            for (int x = 0; x < width; x++)
                bestDistance[z, x] = float.MaxValue;

        foreach (KeyValuePair<int, Vector3[]> path in paths)
        {
            if (!pathBounds[path.Key].Overlaps(region)) continue;

            Vector3[] samples = path.Value;
            for (int i = 0; i < samples.Length - 1; i++)
            {
                Vector3 a = samples[i];
                Vector3 b = samples[i + 1];
                int minX = Mathf.Max(region.xMin, Mathf.FloorToInt((Mathf.Min(a.x, b.x) - radius - origin.x) / cellX));
                int maxX = Mathf.Min(region.xMax - 1, Mathf.CeilToInt((Mathf.Max(a.x, b.x) + radius - origin.x) / cellX));
                int minZ = Mathf.Max(region.yMin, Mathf.FloorToInt((Mathf.Min(a.z, b.z) - radius - origin.z) / cellZ));
                int maxZ = Mathf.Min(region.yMax - 1, Mathf.CeilToInt((Mathf.Max(a.z, b.z) + radius - origin.z) / cellZ));
                if (minX > maxX || minZ > maxZ) continue;

                float abX = b.x - a.x;
                float abZ = b.z - a.z;
                float abLengthSquared = abX * abX + abZ * abZ;

                for (int gridZ = minZ; gridZ <= maxZ; gridZ++)
                {
                    float worldZ = origin.z + gridZ * cellZ;
                    for (int gridX = minX; gridX <= maxX; gridX++)
                    {
                        float worldX = origin.x + gridX * cellX;
                        float t = abLengthSquared > 1e-8f
                            ? Mathf.Clamp01(((worldX - a.x) * abX + (worldZ - a.z) * abZ) / abLengthSquared)
                            : 0f;
                        float dx = worldX - (a.x + abX * t);
                        float dz = worldZ - (a.z + abZ * t);
                        float distance = Mathf.Sqrt(dx * dx + dz * dz);
                        int localX = gridX - region.xMin;
                        int localZ = gridZ - region.yMin;

                        if (distance < bestDistance[localZ, localX])
                        {
                            bestDistance[localZ, localX] = distance;
                            bestHeight[localZ, localX] = Mathf.Lerp(a.y, b.y, t);
                        }
                    }
                }
            }
        }

        float[,] result = new float[height, width];
        for (int z = 0; z < height; z++)
        {
            for (int x = 0; x < width; x++)
            {
                float natural = baseHeights[region.yMin + z, region.xMin + x];
                float distance = bestDistance[z, x];
                if (distance >= radius)
                {
                    result[z, x] = natural;
                    continue;
                }

                float weight = 1f;
                if (distance > halfFlat && falloffWidth > 0f)
                {
                    float t = (distance - halfFlat) / falloffWidth;
                    weight = 1f - t * t * (3f - 2f * t);
                }

                float target = (bestHeight[z, x] - heightOffset - origin.y) / size.y;
                result[z, x] = Mathf.Clamp01(Mathf.Lerp(natural, target, weight));
            }
        }

        data.SetHeights(region.xMin, region.yMin, result);
    }

    private RectInt ComputeBounds(Vector3[] samples)
    {
        TerrainData data = terrain.terrainData;
        int resolution = data.heightmapResolution;
        Vector3 origin = terrain.transform.position;
        Vector3 size = data.size;

        float minX = float.MaxValue;
        float maxX = float.MinValue;
        float minZ = float.MaxValue;
        float maxZ = float.MinValue;
        foreach (Vector3 point in samples)
        {
            minX = Mathf.Min(minX, point.x);
            maxX = Mathf.Max(maxX, point.x);
            minZ = Mathf.Min(minZ, point.z);
            maxZ = Mathf.Max(maxZ, point.z);
        }

        int xMin = Mathf.FloorToInt((minX - Radius - origin.x) / size.x * (resolution - 1));
        int xMax = Mathf.CeilToInt((maxX + Radius - origin.x) / size.x * (resolution - 1));
        int zMin = Mathf.FloorToInt((minZ - Radius - origin.z) / size.z * (resolution - 1));
        int zMax = Mathf.CeilToInt((maxZ + Radius - origin.z) / size.z * (resolution - 1));
        return Clamp(new RectInt(xMin, zMin, xMax - xMin + 1, zMax - zMin + 1), resolution);
    }

    private static RectInt Clamp(RectInt rect, int resolution)
    {
        int xMin = Mathf.Clamp(rect.xMin, 0, resolution);
        int yMin = Mathf.Clamp(rect.yMin, 0, resolution);
        int xMax = Mathf.Clamp(rect.xMax, 0, resolution);
        int yMax = Mathf.Clamp(rect.yMax, 0, resolution);
        return new RectInt(xMin, yMin, Mathf.Max(0, xMax - xMin), Mathf.Max(0, yMax - yMin));
    }

    private static RectInt Union(RectInt a, RectInt b)
    {
        if (a.width <= 0 || a.height <= 0) return b;
        if (b.width <= 0 || b.height <= 0) return a;

        int xMin = Mathf.Min(a.xMin, b.xMin);
        int yMin = Mathf.Min(a.yMin, b.yMin);
        int xMax = Mathf.Max(a.xMax, b.xMax);
        int yMax = Mathf.Max(a.yMax, b.yMax);
        return new RectInt(xMin, yMin, xMax - xMin, yMax - yMin);
    }
}