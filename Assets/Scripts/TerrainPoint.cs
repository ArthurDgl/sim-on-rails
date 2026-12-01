using System.Collections.Generic;
using UnityEngine;

[System.Serializable]
public class TerrainPoint
{
    public int index;            // position inside its chain (0..n-1)
    public Vector3 position;
    public GameObject marker;    // the visual in the scene (null for the hidden twin of a switch)

    [System.NonSerialized] public PointChain chain;        // the spline this point belongs to
    [System.NonSerialized] public PointJunction junction;  // the junction this point is a member of (null if none)

    public TerrainPoint(int index, Vector3 position, GameObject marker)
    {
        this.index = index;
        this.position = position;
        this.marker = marker;
    }
}

/// <summary>An ordered list of points that forms one spline.</summary>
public class PointChain
{
    public readonly int id;
    public readonly List<TerrainPoint> points = new List<TerrainPoint>();
    public int splineIndex = -1;     // index in SplineManager, -1 while the chain has fewer than 2 points
    public LineRenderer line;

    public PointChain(int id)
    {
        this.id = id;
    }
}

/// <summary>
/// Points sitting at the same spot and joined by one Switch.
/// Maps to ConnectSplines(source spline, main spline, alternate spline).
/// </summary>
public class PointJunction
{
    public TerrainPoint source;   // end of the incoming spline: where the Switch is
    public TerrainPoint main;     // start of the default (main) spline
    public TerrainPoint branch;   // end of the alternate spline (null for a closed loop)

    public IEnumerable<TerrainPoint> Members()
    {
        if (source != null) yield return source;
        if (main != null) yield return main;
        if (branch != null) yield return branch;
    }
}