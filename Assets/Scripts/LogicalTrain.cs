using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

[System.Serializable]
public class LogicalTrain
{
    public List<TrainStation> schedule;
    public TrainStation currentStation;
    private int currentStationIndex = 0;

    public List<Ressource> ressources = new List<Ressource>();
    public int passengerCapacity = 3;
    public int containerCapacity = 2;

    public Action onTrainLaunched;

    public LogicalTrain(List<TrainStation> stations)
    {
        schedule = stations;

        if (schedule == null || schedule.Count == 0)
        {
            Debug.LogError("No stations!");
            return;
        }

        currentStation = schedule[0];
    }

    public IEnumerator initialize()
    {
        yield return takeOnRessources();
        launchTrain();
    }

    public IEnumerator goToNextStation()
    {
        if (schedule == null || schedule.Count == 0) yield break;

        Debug.Log("Changed station");
        next();
        yield return dropOffRessources();
        yield return takeOnRessources();
        launchTrain();
    }

    IEnumerator dropOffRessources()
    {
        yield return dropOff(currentStation.passengers);
        yield return dropOff(currentStation.containers);
    }

    IEnumerator dropOff<T>(List<T> ressourceList) where T : Ressource
    {
        for (int i = ressources.Count - 1; i >= 0; i--)
        {
            if (ressources[i] is not T r) continue;
            if (r.route.Count < 2)
                continue;

            if (r.route[1] == currentStation)
            {
                yield return r.wait();
                r.changeStation();
                ressourceList.Add(r);
                ressources.RemoveAt(i);

                r.onDelivered();
            }
        }
    }

    IEnumerator takeOnRessources()
    {
        yield return takeOn(currentStation.passengers, passengerCapacity);
        yield return takeOn(currentStation.containers, containerCapacity);
    }

    IEnumerator takeOn<T>(List<T> ressourceList, int ressourceCapacity) where T : Ressource
    {
        if (ressourceList == null) yield break;

        int loadedCount = 0;
        foreach (Ressource r in ressources)
        {
            if (r is T) loadedCount++;
        }

        for (int i = ressourceList.Count - 1; i >= 0; i--)
        {
            if (loadedCount >= ressourceCapacity) break;

            T r = ressourceList[i];

            if (r.route.Count < 2) continue;

            if (r.route[1] == currentStation) continue;

            if (schedule.Contains(r.route[1]))
            {
                yield return r.wait();
                ressources.Add(r);
                ressourceList.RemoveAt(i);
                loadedCount++;

                r.onTaken();
            }
        }
    }

    public int getNextStationIndex()
    {
        return (currentStationIndex + 1) % schedule.Count;
    }

    void next()
    {
        currentStationIndex = getNextStationIndex();
        currentStation = schedule[currentStationIndex];
    }

    void launchTrain()
    {
        Debug.Log("Train launched from " + currentStation.name + " to " + schedule[getNextStationIndex()].name);
        onTrainLaunched?.Invoke();
    }
}