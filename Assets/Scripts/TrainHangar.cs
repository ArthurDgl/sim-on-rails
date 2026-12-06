using System.Collections;
using UnityEngine;

// Where trains spawn: a small box and a short rail segment at the edge of the map, pointing inwards.
public class TrainHangar : MonoBehaviour
{
    [SerializeField] private float railLength = 30f;
    [SerializeField] private Vector3 boxSize = new Vector3(10f, 6f, 14f);
    [SerializeField] private Color boxColor = new Color(0.45f, 0.45f, 0.5f);
    [Range(0f, 1f)]
    [SerializeField] private float spawnT = 0.9f;

    private PointPlacer placer;
    private PointChain chain;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void EnsureExists()
    {
        if (FindFirstObjectByType<TrainHangar>() != null) return;
        new GameObject("TrainHangar").AddComponent<TrainHangar>();
    }

    // Waits a frame so the terrain and the point placer have finished their own setup.
    private IEnumerator Start()
    {
        yield return null;
        Build();
    }

    private void Build()
    {
        placer = FindFirstObjectByType<PointPlacer>();
        Terrain terrain = Terrain.activeTerrain;
        if (placer == null || terrain == null)
        {
            Debug.LogWarning("TrainHangar: needs a PointPlacer and a terrain in the scene.");
            return;
        }

        Vector3 origin = terrain.transform.position;
        Vector3 size = terrain.terrainData.size;

        // Random edge, random spot along it; direction points into the map.
        float along = Random.Range(0.25f, 0.75f);
        Vector3 edgePoint;
        Vector3 inward;
        switch (Random.Range(0, 4))
        {
            case 0: edgePoint = new Vector3(origin.x + size.x * along, 0f, origin.z); inward = Vector3.forward; break;
            case 1: edgePoint = new Vector3(origin.x + size.x * along, 0f, origin.z + size.z); inward = Vector3.back; break;
            case 2: edgePoint = new Vector3(origin.x, 0f, origin.z + size.z * along); inward = Vector3.right; break;
            default: edgePoint = new Vector3(origin.x + size.x, 0f, origin.z + size.z * along); inward = Vector3.left; break;
        }

        Vector3 rearXZ = edgePoint + inward * (placer.EdgeMargin + 2f);
        Vector3 frontXZ = rearXZ + inward * railLength;
        if (!placer.TryProjectToTerrain(rearXZ.x, rearXZ.z, out Vector3 rear) ||
            !placer.TryProjectToTerrain(frontXZ.x, frontXZ.z, out Vector3 front))
            return;

        chain = placer.AddTrack(rear, front, keepSeparate: true);
        BuildBox(rearXZ - inward * (boxSize.z * 0.5f + 1f), inward, terrain);
    }

    private void BuildBox(Vector3 centerXZ, Vector3 inward, Terrain terrain)
    {
        GameObject box = GameObject.CreatePrimitive(PrimitiveType.Cube);
        box.name = "Train Hangar Building";
        box.transform.SetParent(transform, false);
        box.transform.localScale = boxSize;

        float ground = terrain.SampleHeight(centerXZ) + terrain.transform.position.y;
        box.transform.SetPositionAndRotation(
            new Vector3(centerXZ.x, ground + boxSize.y * 0.5f, centerXZ.z),
            Quaternion.LookRotation(inward));

        Destroy(box.GetComponent<Collider>());
        box.GetComponent<Renderer>().material.color = boxColor;
    }

    public bool Spawn(Train train)
    {
        if (chain == null || placer == null || !placer.Chains.Contains(chain) || chain.splineIndex < 0)
        {
            Debug.LogWarning("TrainHangar: the hangar rail does not exist, the train cannot spawn.");
            return false;
        }

        StartCoroutine(SpawnRoutine(train));
        return true;
    }

    private IEnumerator SpawnRoutine(Train train)
    {
        train.gameObject.SetActive(true);
        // Train.Start creates the spline history, so the train can only be attached after it ran.
        yield return null;
        if (train == null) yield break;

        int spline = chain.splineIndex;
        train.currentT = spawnT;
        train.velocity = 0f;
        train.throttle = 0f;
        train.brake = 1f;
        train.InitializeHistory(spline, false);
        train.transform.position = train.splineManager.ComputePoint(spline, spawnT);
        train.attached = true;
    }
}
