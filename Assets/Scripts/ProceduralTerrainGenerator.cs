#if UNITY_EDITOR
using UnityEditor;
#endif

using System;
using System.Collections.Generic;
using UnityEngine;

public enum BorderStyle { None, Island, MountainRing }

[Serializable]
public class Biome
{
    public string name = "Biome";

    [Header("Climate")]
    [Range(0f, 1f)] public float temperature = 0.5f;
    [Range(0f, 1f)] public float moisture = 0.5f;

    [Header("Shape")]
    [Range(0f, 1f)] public float baseHeight = 0.2f;
    [Range(0f, 1f)] public float heightVariation = 0.3f;
    [Range(0.1f, 0.9f)] public float persistence = 0.5f;
    [Range(0f, 1f)] public float mountainInfluence = 0f;

    [Header("Look")]
    public TerrainLayer layer;
}

[RequireComponent(typeof(Terrain))]
public class ProceduralTerrainGenerator : MonoBehaviour
{
    private const float MaxNoiseOffset = 10000f;
    private const float MountainHeightFactor = 0.65f;
    private const float MinBiomeWeight = 0.0001f;

    private struct NoiseOffsets
    {
        public Vector2 terrain;
        public Vector2 temperature;
        public Vector2 moisture;
    }

    [Header("Map Size")]
    [Min(33)] public int heightmapResolution = 513;
    public float mapWidth = 500f;
    public float mapLength = 500f;
    public float maxHeight = 120f;

    [Header("Noise Settings")]
    public int seed = 42;
    [Min(0.001f)] public float noiseScale = 0.008f;
    [Range(1, 8)] public int octaves = 5;
    [Range(1.5f, 3f)] public float lacunarity = 2f;

    [Header("Mountain Settings")]
    [Range(0f, 1f)] public float mountainStrength = 0.65f;
    public float mountainScale = 0.003f;

    [Header("Biomes")]
    [Tooltip("Size of biome regions. Smaller = bigger biomes.")]
    [Min(0.0001f)] public float climateScale = 0.0025f;

    [Tooltip("Pushes climate values toward the extremes so all biomes appear.")]
    [Range(1f, 4f)] public float climateContrast = 2f;

    [Tooltip("Higher = sharper borders between biomes, lower = softer blending.")]
    [Range(1f, 12f)] public float blendSharpness = 4f;

    public List<Biome> biomes = new List<Biome>
    {
        new Biome { name = "Desert",    temperature = 0.9f, moisture = 0.1f, baseHeight = 0.12f, heightVariation = 0.10f, persistence = 0.40f, mountainInfluence = 0.1f },
        new Biome { name = "Plains",    temperature = 0.6f, moisture = 0.4f, baseHeight = 0.18f, heightVariation = 0.12f, persistence = 0.45f, mountainInfluence = 0.2f },
        new Biome { name = "Forest",    temperature = 0.5f, moisture = 0.8f, baseHeight = 0.22f, heightVariation = 0.25f, persistence = 0.50f, mountainInfluence = 0.4f },
        new Biome { name = "Tundra",    temperature = 0.1f, moisture = 0.3f, baseHeight = 0.25f, heightVariation = 0.20f, persistence = 0.50f, mountainInfluence = 0.7f },
        new Biome { name = "Highlands", temperature = 0.2f, moisture = 0.8f, baseHeight = 0.30f, heightVariation = 0.35f, persistence = 0.55f, mountainInfluence = 1.0f },
    };

    [Header("Borders")]
    public BorderStyle borderStyle = BorderStyle.Island;
    [Tooltip("Width of the transition zone, as a fraction of the map size.")]
    [Range(0.02f, 0.4f)] public float borderWidth = 0.15f;
    [Tooltip("Island: normalized height reached at the very edge (below water level).")]
    [Range(0f, 1f)] public float borderHeight = 0.03f;
    [Tooltip("Mountain ring: normalized height of the wall at the edge.")]
    [Range(0f, 1f)] public float ringHeight = 0.7f;
    [Tooltip("Makes the shoreline / ring inner edge irregular.")]
    [Range(0f, 0.3f)] public float borderNoise = 0.08f;
    public float borderNoiseScale = 0.02f;
    [Tooltip("Optional layer (sand / rock) painted in the border zone.")]
    public TerrainLayer borderLayer;

    [Header("Water (optional)")]
    public Transform waterPlane;
    public float waterOffset = 0.5f;

    private Terrain terrain;

    private void Awake()
    {
        terrain = GetComponent<Terrain>();
        GenerateTerrain();
    }

    [ContextMenu("Generate Terrain")]
    public void GenerateTerrain()
    {
        if (terrain == null)
            terrain = GetComponent<Terrain>();

        if (biomes == null || biomes.Count == 0)
        {
            Debug.LogWarning("ProceduralTerrainGenerator: add at least one biome.");
            return;
        }

        TerrainData data = EnsureTerrainData();

        data.heightmapResolution = Mathf.ClosestPowerOfTwo(
            Mathf.Clamp(heightmapResolution - 1, 32, 4096)) + 1;
        data.size = new Vector3(mapWidth, maxHeight, mapLength);

        NoiseOffsets offsets = CreateOffsets();

        data.SetHeights(0, 0, ComputeHeights(data.heightmapResolution, offsets));
        PaintBiomes(data, offsets);

        if (waterPlane != null && borderStyle == BorderStyle.Island)
        {
            waterPlane.position = new Vector3(
                transform.position.x + mapWidth * 0.5f,
                transform.position.y + borderHeight * maxHeight + waterOffset,
                transform.position.z + mapLength * 0.5f);
            // Unity's default Plane is 10x10 units. 3x the map hides the terrain edge.
            waterPlane.localScale = new Vector3(mapWidth * 3f / 10f, 1f, mapLength * 3f / 10f);
        }
    }

    private TerrainData EnsureTerrainData()
    {
        if (terrain.terrainData != null)
            return terrain.terrainData;

        Debug.LogWarning("ProceduralTerrainGenerator: the Terrain has no TerrainData, creating a temporary one. Assign a TerrainData asset to keep it saved.");

        TerrainData created = new TerrainData();
        terrain.terrainData = created;

        TerrainCollider terrainCollider = GetComponent<TerrainCollider>();
        if (terrainCollider != null)
            terrainCollider.terrainData = created;

        return created;
    }

    private NoiseOffsets CreateOffsets()
    {
        System.Random random = new System.Random(seed);

        Vector2 NextOffset() => new Vector2(
            (float)random.NextDouble() * MaxNoiseOffset,
            (float)random.NextDouble() * MaxNoiseOffset);

        return new NoiseOffsets
        {
            terrain = NextOffset(),
            temperature = NextOffset(),
            moisture = NextOffset()
        };
    }

    private float[,] ComputeHeights(int resolution, NoiseOffsets offsets)
    {
        float[,] heights = new float[resolution, resolution];
        float[] weights = new float[biomes.Count];

        for (int z = 0; z < resolution; z++)
        {
            for (int x = 0; x < resolution; x++)
            {
                float worldX = (float)x / (resolution - 1) * mapWidth;
                float worldZ = (float)z / (resolution - 1) * mapLength;

                ComputeBiomeWeights(worldX, worldZ, offsets, weights);

                float mountainNoise = Mathf.PerlinNoise(
                    (worldX + offsets.terrain.x) * mountainScale,
                    (worldZ + offsets.terrain.y) * mountainScale);
                float mountains = Mathf.SmoothStep(0.35f, 0.8f, mountainNoise);

                float height = 0f;
                for (int b = 0; b < biomes.Count; b++)
                {
                    if (weights[b] <= MinBiomeWeight) continue;

                    Biome biome = biomes[b];
                    float noise = Fbm(worldX + offsets.terrain.x, worldZ + offsets.terrain.y,
                        noiseScale, octaves, biome.persistence, lacunarity);

                    float biomeHeight = biome.baseHeight
                                        + (noise - 0.5f) * 2f * biome.heightVariation
                                        + mountains * mountainStrength * MountainHeightFactor * biome.mountainInfluence;

                    height += biomeHeight * weights[b];
                }

                float mask = BorderMask(worldX, worldZ, offsets);
                heights[z, x] = Mathf.Clamp01(ApplyBorder(height, mask));
            }
        }

        return heights;
    }

    // 1 inside the playable area, 0 at the very edge of the map.
    private float BorderMask(float worldX, float worldZ, NoiseOffsets offsets)
    {
        if (borderStyle == BorderStyle.None) return 1f;

        float u = worldX / mapWidth;
        float v = worldZ / mapLength;
        float d = Mathf.Min(Mathf.Min(u, 1f - u), Mathf.Min(v, 1f - v));

        float noise = Fbm(worldX + offsets.moisture.x, worldZ + offsets.moisture.y,
            borderNoiseScale, 3, 0.5f, 2f);
        d += (noise - 0.5f) * borderNoise;

        return Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(d / borderWidth));
    }

    private float ApplyBorder(float height, float mask)
    {
        switch (borderStyle)
        {
            case BorderStyle.Island:
                return Mathf.Lerp(borderHeight, height, mask);
            case BorderStyle.MountainRing:
                return Mathf.Lerp(Mathf.Max(height, ringHeight), height, mask);
            default:
                return height;
        }
    }

    private void ComputeBiomeWeights(float worldX, float worldZ, NoiseOffsets offsets, float[] weights)
    {
        float temperature = Climate(worldX + offsets.temperature.x, worldZ + offsets.temperature.y);
        float moisture = Climate(worldX + offsets.moisture.x, worldZ + offsets.moisture.y);

        float sum = 0f;
        for (int i = 0; i < biomes.Count; i++)
        {
            float deltaTemperature = temperature - biomes[i].temperature;
            float deltaMoisture = moisture - biomes[i].moisture;
            float distance = Mathf.Sqrt(deltaTemperature * deltaTemperature + deltaMoisture * deltaMoisture);

            weights[i] = Mathf.Pow(1f / (distance + 0.02f), blendSharpness);
            sum += weights[i];
        }

        for (int i = 0; i < weights.Length; i++)
            weights[i] /= sum;
    }

    private float Climate(float x, float z)
    {
        float value = Fbm(x, z, climateScale, 3, 0.5f, 2f);
        return Mathf.Clamp01((value - 0.5f) * climateContrast + 0.5f);
    }

    private void PaintBiomes(TerrainData data, NoiseOffsets offsets)
    {
        List<TerrainLayer> layers = new List<TerrainLayer>();
        int[] layerIndices = new int[biomes.Count];

        for (int i = 0; i < biomes.Count; i++)
        {
            layerIndices[i] = -1;
            if (biomes[i].layer == null) continue;

            int index = layers.IndexOf(biomes[i].layer);
            if (index < 0)
            {
                layers.Add(biomes[i].layer);
                index = layers.Count - 1;
            }
            layerIndices[i] = index;
        }

        int borderIndex = -1;
        if (borderStyle != BorderStyle.None && borderLayer != null)
        {
            borderIndex = layers.IndexOf(borderLayer);
            if (borderIndex < 0)
            {
                layers.Add(borderLayer);
                borderIndex = layers.Count - 1;
            }
        }

        if (layers.Count == 0)
        {
            Debug.LogWarning("ProceduralTerrainGenerator: no Terrain Layer assigned to any biome, nothing was painted.");
            return;
        }

        for (int i = 0; i < biomes.Count; i++)
        {
            if (layerIndices[i] >= 0) continue;

            layerIndices[i] = 0;
            Debug.LogWarning($"ProceduralTerrainGenerator: biome '{biomes[i].name}' has no Terrain Layer, using '{layers[0].name}'.");
        }

        data.terrainLayers = layers.ToArray();

        int resolution = data.alphamapResolution;
        float[,,] alphamaps = new float[resolution, resolution, layers.Count];
        float[] weights = new float[biomes.Count];

        for (int z = 0; z < resolution; z++)
        {
            for (int x = 0; x < resolution; x++)
            {
                float worldX = (float)x / (resolution - 1) * mapWidth;
                float worldZ = (float)z / (resolution - 1) * mapLength;

                ComputeBiomeWeights(worldX, worldZ, offsets, weights);

                float edge = borderIndex >= 0 ? 1f - BorderMask(worldX, worldZ, offsets) : 0f;

                for (int b = 0; b < biomes.Count; b++)
                    alphamaps[z, x, layerIndices[b]] += weights[b] * (1f - edge);

                if (borderIndex >= 0)
                    alphamaps[z, x, borderIndex] += edge;
            }
        }

        data.SetAlphamaps(0, 0, alphamaps);
    }

    private static float Fbm(float x, float z, float scale, int octaves, float persistence, float lacunarity)
    {
        float amplitude = 1f;
        float frequency = 1f;
        float value = 0f;
        float sum = 0f;

        for (int i = 0; i < octaves; i++)
        {
            value += Mathf.PerlinNoise(x * scale * frequency, z * scale * frequency) * amplitude;
            sum += amplitude;
            amplitude *= persistence;
            frequency *= lacunarity;
        }

        return value / sum;
    }
}

#if UNITY_EDITOR
[CustomEditor(typeof(ProceduralTerrainGenerator))]
public class ProceduralTerrainGeneratorEditor : Editor
{
    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();

        if (GUILayout.Button("Generate Terrain"))
            ((ProceduralTerrainGenerator)target).GenerateTerrain();
    }
}
#endif