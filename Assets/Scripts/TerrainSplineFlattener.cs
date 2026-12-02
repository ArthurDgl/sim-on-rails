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
    [Tooltip("Distance (meters) between two spline samples. Smaller = more accurate but slower.")]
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
        if (baseHeights != null && terrain != null && terrain.terrainData != null && terrain.terrainData.heightmapResolution == baseHeights.GetLength(0))
        {
            terrain.terrainData.SetHeights(0, 0, baseHeights);
        }
    }

    public void CaptureBaseHeights()
    {
        if (terrain == null) terrain = GetComponent<Terrain>();
        TerrainData data = terrain.terrainData;
        if (data == null) return;

        int res = data.heightmapResolution;
        baseHeights = data.GetHeights(0, 0, res, res);

        pathBounds.Clear();
        foreach (KeyValuePair<int, Vector3[]> kv in paths) pathBounds[kv.Key] = ComputeBounds(kv.Value);

        if (paths.Count > 0) Apply(new RectInt(0, 0, res, res));
    }

    public void SetPath(int id, SplineManager splineManager, int splineIndex)
    {
        if (splineManager == null || splineIndex < 0 || splineIndex >= splineManager.SplineCount()) return;

        float length = splineManager.ApproximateSplineLength(splineIndex);
        int count = Mathf.Clamp(Mathf.CeilToInt(length / sampleSpacing) + 1, 2, 20000);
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
        RectInt region = pathBounds.TryGetValue(id, out RectInt oldBounds) ? Union(oldBounds, newBounds) : newBounds;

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

        if (baseHeights != null && EnsureBase()) terrain.terrainData.SetHeights(0, 0, baseHeights);
    }

    private bool EnsureBase()
    {
        if (terrain == null) terrain = GetComponent<Terrain>();
        if (terrain == null || terrain.terrainData == null) return false;

        int res = terrain.terrainData.heightmapResolution;
        if (baseHeights == null || baseHeights.GetLength(0) != res || baseHeights.GetLength(1) != res) baseHeights = terrain.terrainData.GetHeights(0, 0, res, res);
        return true;
    }

    private void Apply(RectInt region)
    {
        TerrainData data = terrain.terrainData;
        int res = data.heightmapResolution;

        region = Clamp(region, res);
        if (region.width <= 0 || region.height <= 0) return;

        int w = region.width;
        int h = region.height;

        Vector3 origin = terrain.transform.position;
        Vector3 size = data.size;
        float cellX = size.x / (res - 1);
        float cellZ = size.z / (res - 1);

        float radius = Radius;
        float halfFlat = flatWidth * 0.5f;

        float[,] bestDist = new float[h, w];
        float[,] bestY = new float[h, w];
        for (int z = 0; z < h; z++)
        {
            for (int x = 0; x < w; x++)
            {
                bestDist[z, x] = float.MaxValue;
            }
        }
            

        foreach (KeyValuePair<int, Vector3[]> kv in paths)
        {
            if (!pathBounds[kv.Key].Overlaps(region)) continue;

            Vector3[] s = kv.Value;
            for (int i = 0; i < s.Length - 1; i++)
            {
                Vector3 a = s[i];
                Vector3 b = s[i + 1];

                int minX = Mathf.Max(region.xMin, Mathf.FloorToInt((Mathf.Min(a.x, b.x) - radius - origin.x) / cellX));
                int maxX = Mathf.Min(region.xMax - 1, Mathf.CeilToInt((Mathf.Max(a.x, b.x) + radius - origin.x) / cellX));
                int minZ = Mathf.Max(region.yMin, Mathf.FloorToInt((Mathf.Min(a.z, b.z) - radius - origin.z) / cellZ));
                int maxZ = Mathf.Min(region.yMax - 1, Mathf.CeilToInt((Mathf.Max(a.z, b.z) + radius - origin.z) / cellZ));
                if (minX > maxX || minZ > maxZ) continue;

                float abx = b.x - a.x;
                float abz = b.z - a.z;
                float abLenSq = abx * abx + abz * abz;

                for (int gz = minZ; gz <= maxZ; gz++)
                {
                    float wz = origin.z + gz * cellZ;
                    for (int gx = minX; gx <= maxX; gx++)
                    {
                        float wx = origin.x + gx * cellX;

                        float t = abLenSq > 1e-8f ? Mathf.Clamp01(((wx - a.x) * abx + (wz - a.z) * abz) / abLenSq) : 0f;

                        float dx = wx - (a.x + abx * t);
                        float dz = wz - (a.z + abz * t);
                        float d = Mathf.Sqrt(dx * dx + dz * dz);

                        int lx = gx - region.xMin;
                        int lz = gz - region.yMin;
                        if (d < bestDist[lz, lx])
                        {
                            bestDist[lz, lx] = d;
                            bestY[lz, lx] = Mathf.Lerp(a.y, b.y, t);
                        }
                    }
                }
            }
        }

        float[,] result = new float[h, w];
        for (int z = 0; z < h; z++)
        {
            for (int x = 0; x < w; x++)
            {
                float natural = baseHeights[region.yMin + z, region.xMin + x];
                float d = bestDist[z, x];

                if (d >= radius)
                {
                    result[z, x] = natural;
                    continue;
                }

                float weight = 1f;
                if (d > halfFlat && falloffWidth > 0f)
                {
                    float f = (d - halfFlat) / falloffWidth;
                    weight = 1f - f * f * (3f - 2f * f);   // smoothstep
                }

                float target = (bestY[z, x] - heightOffset - origin.y) / size.y;
                result[z, x] = Mathf.Clamp01(Mathf.Lerp(natural, target, weight));
            }
        }

        data.SetHeights(region.xMin, region.yMin, result);
    }

    private RectInt ComputeBounds(Vector3[] samples)
    {
        TerrainData data = terrain.terrainData;
        int res = data.heightmapResolution;
        Vector3 origin = terrain.transform.position;
        Vector3 size = data.size;

        float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
        foreach (Vector3 p in samples)
        {
            minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x);
            minZ = Mathf.Min(minZ, p.z); maxZ = Mathf.Max(maxZ, p.z);
        }

        float r = Radius;
        int x0 = Mathf.FloorToInt((minX - r - origin.x) / size.x * (res - 1));
        int x1 = Mathf.CeilToInt((maxX + r - origin.x) / size.x * (res - 1));
        int z0 = Mathf.FloorToInt((minZ - r - origin.z) / size.z * (res - 1));
        int z1 = Mathf.CeilToInt((maxZ + r - origin.z) / size.z * (res - 1));

        return Clamp(new RectInt(x0, z0, x1 - x0 + 1, z1 - z0 + 1), res);
    }

    private static RectInt Clamp(RectInt r, int res)
    {
        int xMin = Mathf.Clamp(r.xMin, 0, res);
        int yMin = Mathf.Clamp(r.yMin, 0, res);
        int xMax = Mathf.Clamp(r.xMax, 0, res);
        int yMax = Mathf.Clamp(r.yMax, 0, res);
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