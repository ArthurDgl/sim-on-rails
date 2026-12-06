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
        RebuildLogicalTrain();
    }

    // A train without a schedule (e.g. spawned from the train list) has no logical train.
    public void RebuildLogicalTrain()
    {
        if (schedule == null || schedule.Count == 0)
        {
            logicalTrain = null;
            return;
        }

        logicalTrain = new LogicalTrain(schedule);
        logicalTrain.onTrainLaunched = Unpause;
    }

    public void StartSchedule()
    {
        Unpause();
    }

    // True from the schedule start until it is stopped, including while waiting at a station.
    private bool scheduleRunning;

    public bool IsDriving => scheduleRunning || autoDrive;

    public void StopSchedule()
    {
        scheduleRunning = false;
        StopAllCoroutines();
        autoDrive = false;
        manualGoal = false;
        pathFollowing = null;
        throttle = 0f;
        brake = 1f;
    }

    bool SetNextGoal()
    {
        manualGoal = false;

        if (!attached || splineManager == null || logicalTrain == null ||
            logicalTrain.schedule == null || logicalTrain.schedule.Count == 0)
        {
            Debug.LogWarning("Attach the train and assign a schedule before starting it.", this);
            return false;
        }

        int nextStationIndex = logicalTrain.getNextStationIndex();
        TrainStation nextStation = logicalTrain.schedule[nextStationIndex];
        if (nextStation == null || nextStation.splineIndex < 0 || nextStation.splineIndex >= splineManager.SplineCount())
        {
            Debug.LogWarning("The next station must reference a valid spline.", this);
            return false;
        }

        realGoal = new PathStop(nextStation);
        pathFollowing = null;
        StartDriveToGoal();
        return pathFollowing != null;
    }

    public void Unpause()
    {
        autoDrive = SetNextGoal();
        scheduleRunning = autoDrive;
    }

    public override void OnArrive()
    {
        if (manualGoal)
        {
            manualGoal = false;
            scheduleRunning = false;
            return;
        }

        if (logicalTrain == null) return;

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