using System.Collections.Generic;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

public class ScheduledTrain : MultiTrain
{
    public List<TrainStation> schedule;
    public LogicalTrain logicalTrain;

    void Start()
    {
        logicalTrain = new LogicalTrain(schedule);
        logicalTrain.onTrainLaunched = Unpause;
    }

    public void StartSchedule()
    {
        SetNextGoal();
        Unpause();
    }

    void SetNextGoal()
    {
        int nextStationIndex = logicalTrain.getNextStationIndex();
        TrainStation nextStation = logicalTrain.schedule[nextStationIndex];

        realGoal = new PathStop(nextStation);
        StartDriveToGoal();
    }

    public void Unpause()
    {
        SetNextGoal();
        autoDrive = true;
    }

    public override void OnArrive()
    {
        Debug.Log("Arrived at station.");
        StartCoroutine(logicalTrain.goToNextStation());
    }
}


#if UNITY_EDITOR
[CustomEditor(typeof(ScheduledTrain))]
public class ScheduledTrainEditor : Editor
{
    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();

        ScheduledTrain scheduledTrain = (ScheduledTrain)target;
        if (GUILayout.Button("Start Schedule"))
        {
            scheduledTrain.StartSchedule();
        }
    }
}
#endif