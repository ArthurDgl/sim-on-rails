using System.Collections.Generic;
using UnityEngine;

[System.Serializable]
public class TerrainPoint
{
    public int index;
    public Vector3 position;
    public GameObject marker;

    [System.NonSerialized] public PointChain chain;
    [System.NonSerialized] public PointJunction junction;

    public TerrainPoint(int index, Vector3 position, GameObject marker)
    {
        this.index = index;
        this.position = position;
        this.marker = marker;
    }
}

public class PointChain
{
    public readonly int id;
    public readonly List<TerrainPoint> points = new List<TerrainPoint>();
    public int splineIndex = -1;
    public LineRenderer line;

    // Station and hangar tracks are never merged into another chain, only joined through junctions.
    public bool keepSeparate;

    public PointChain(int id)
    {
        this.id = id;
    }
}

public class StationTrack
{
    public TrainStation station;
    public PointChain chain;
}

public class PointJunction
{
    public TerrainPoint source;
    public TerrainPoint main;
    public TerrainPoint branch;

    public IEnumerable<TerrainPoint> Members()
    {
        if (source != null) yield return source;
        if (main != null) yield return main;
        if (branch != null) yield return branch;
    }
}