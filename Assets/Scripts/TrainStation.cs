using System.Collections.Generic;

[System.Serializable]
public class TrainStation
{
    public string name;
    public List<Passenger> passengers = new List<Passenger>();
    public List<Container> containers = new List<Container>();
    public int splineIndex;
    public bool isReversed;
    public float stationT;

    public TrainStation(string name = "Station", int splineIndex = -1, bool isReversed = false, float stationT = 0f)
    {
        this.name = name;
        this.splineIndex = splineIndex;
        this.isReversed = isReversed;
        this.stationT = stationT;
    }
}
