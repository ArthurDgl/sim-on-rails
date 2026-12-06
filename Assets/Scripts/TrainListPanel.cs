using System.Collections.Generic;
using UnityEngine;

public class TrainListPanel : MonoBehaviour
{
    private const float Margin = 10f;
    private const float Width = 180f;
    private const float Top = 52f;
    private const float HeaderHeight = 28f;
    private const float CollapsedRowHeight = 28f;
    private const float ExpandedRowHeightBase = 146f;
    private const float MaxListHeight = 320f;
    private const float ScheduleRowHeight = 24f;
    private const float DropdownItemHeight = 22f;

    public List<ScheduledTrain> Trains { get; } = new List<ScheduledTrain>();

    private readonly HashSet<ScheduledTrain> expandedTrains = new HashSet<ScheduledTrain>();
    private readonly Dictionary<ScheduledTrain, string> carsText = new Dictionary<ScheduledTrain, string>();
    private PointPlacer placer;
    private ScheduledTrain openTrain;
    private int openStop = -1;
    private bool expanded;
    private Vector2 scroll;
    private int nextNumber = 1;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void EnsureExists()
    {
        if (FindFirstObjectByType<TrainListPanel>() != null) return;
        new GameObject("TrainListPanel").AddComponent<TrainListPanel>();
    }

    private void OnDisable()
    {
        WorldInput.SetGuiRect(this, null);
    }

    private Rect PanelRect()
    {
        float height = HeaderHeight;
        if (expanded)
            height += ListHeight() + 8f;

        return new Rect(Screen.width - Width - Margin, Top, Width, height);
    }

    private float ListHeight()
    {
        if (Trains.Count == 0) return 24f;

        float total = 0f;
        foreach (ScheduledTrain train in Trains)
            total += expandedTrains.Contains(train) ? ExpandedRowHeight(train) : CollapsedRowHeight;

        return Mathf.Min(total, MaxListHeight);
    }

    private float ExpandedRowHeight(ScheduledTrain train)
    {
        float height = ExpandedRowHeightBase + ScheduleRowHeight * (1 + train.schedule.Count);
        if (openTrain == train && openStop >= 0)
            height += DropdownItemHeight * Stations().Count;

        return height;
    }

    private List<StationTrack> Stations()
    {
        if (placer == null) placer = FindFirstObjectByType<PointPlacer>();
        return placer != null ? placer.Stations : new List<StationTrack>();
    }

    private void OnGUI()
    {
        Rect panel = PanelRect();
        WorldInput.SetGuiRect(this, panel);

        // Typing focus would otherwise stay on a text field after clicking the world.
        if (Event.current.type == EventType.MouseDown && !panel.Contains(Event.current.mousePosition))
            GUI.FocusControl(null);

        GUI.Box(panel, GUIContent.none);

        GUILayout.BeginArea(new Rect(panel.x + 4f, panel.y + 4f, panel.width - 8f, panel.height - 8f));

        GUILayout.BeginHorizontal();
        if (GUILayout.Button(expanded ? $"v Trains ({Trains.Count})" : $"> Trains ({Trains.Count})", GUILayout.Height(20f)))
            expanded = !expanded;
        if (GUILayout.Button("+", GUILayout.Width(26f), GUILayout.Height(20f)))
        {
            AddTrain();
            expanded = true;
        }
        GUILayout.EndHorizontal();

        if (expanded)
            DrawList();

        GUILayout.EndArea();
    }

    private void DrawList()
    {
        if (Trains.Count == 0)
        {
            GUILayout.Label("No trains");
            return;
        }

        scroll = GUILayout.BeginScrollView(scroll, GUILayout.Height(ListHeight()));

        ScheduledTrain toDelete = null;
        System.Action pending = null;
        foreach (ScheduledTrain train in Trains)
        {
            bool open = expandedTrains.Contains(train);

            if (!open)
            {
                if (GUILayout.Button($"> {train.gameObject.name}", GUILayout.Height(CollapsedRowHeight - 4f)))
                    expandedTrains.Add(train);
                continue;
            }

            GUILayout.BeginVertical(GUI.skin.box);

            if (GUILayout.Button($"v {train.gameObject.name}", GUILayout.Height(20f)))
                expandedTrains.Remove(train);

            train.gameObject.name = GUILayout.TextField(train.gameObject.name);

            GUILayout.BeginHorizontal();
            GUILayout.Label("Cars", GUILayout.Width(75f));
            if (!carsText.TryGetValue(train, out string current))
                current = train.numberOfCars.ToString();

            string text = GUILayout.TextField(current, 3);
            carsText[train] = text;
            if (int.TryParse(text, out int cars))
                train.numberOfCars = Mathf.Max(1, cars);
            GUILayout.EndHorizontal();

            DrawSchedule(train, ref pending);

            if (GUILayout.Button(train.IsDriving ? "Stop" : "Drive", GUILayout.Height(20f)))
            {
                bool driving = train.IsDriving;
                pending = () => { if (driving) train.StopSchedule(); else train.StartSchedule(); };
            }

            if (GUILayout.Button("Delete", GUILayout.Height(20f)))
                toDelete = train;

            GUILayout.EndVertical();
        }

        GUILayout.EndScrollView();

        // Applied after drawing so the number of controls stays stable within an event.
        pending?.Invoke();

        if (toDelete != null)
            DeleteTrain(toDelete);
    }

    private void DrawSchedule(ScheduledTrain train, ref System.Action pending)
    {
        List<StationTrack> stations = Stations();

        GUILayout.BeginHorizontal();
        GUILayout.Label("Schedule");
        if (GUILayout.Button("+", GUILayout.Width(22f)) && stations.Count > 0)
            pending = () => SetSchedule(train, () => train.schedule.Add(stations[0].station));
        GUILayout.EndHorizontal();

        for (int i = 0; i < train.schedule.Count; i++)
        {
            int index = i;
            bool isOpen = openTrain == train && openStop == index;
            string label = train.schedule[index] != null ? train.schedule[index].name : "-";

            GUILayout.BeginHorizontal();
            if (GUILayout.Button(isOpen ? $"v {label}" : $"> {label}"))
                pending = () => { openTrain = isOpen ? null : train; openStop = isOpen ? -1 : index; };
            if (GUILayout.Button("-", GUILayout.Width(22f)))
                pending = () => SetSchedule(train, () => train.schedule.RemoveAt(index));
            GUILayout.EndHorizontal();

            if (!isOpen) continue;

            foreach (StationTrack track in stations)
            {
                TrainStation choice = track.station;
                if (GUILayout.Button(choice.name, GUILayout.Height(DropdownItemHeight - 2f)))
                    pending = () => SetSchedule(train, () => train.schedule[index] = choice);
            }
        }
    }

    private void SetSchedule(ScheduledTrain train, System.Action change)
    {
        change();
        openTrain = null;
        openStop = -1;
        train.RebuildLogicalTrain();
    }

    private void AddTrain()
    {
        GameObject prefab = Resources.Load<GameObject>("FinalTrain");
        if (prefab == null)
        {
            Debug.LogError("TrainListPanel: Resources/FinalTrain prefab not found.");
            return;
        }

        GameObject holder = Instantiate(prefab, transform);
        holder.name = $"Train {nextNumber++}";
        // Deactivated before Start runs so the train stays inert until the hangar places it on the track.
        holder.SetActive(false);

        ScheduledTrain train = holder.GetComponent<ScheduledTrain>();
        train.splineManager = FindFirstObjectByType<SplineManager>();
        train.schedule ??= new List<TrainStation>();

        Trains.Add(train);

        TrainHangar hangar = FindFirstObjectByType<TrainHangar>();
        if (hangar != null) hangar.Spawn(train);
    }

    private void DeleteTrain(ScheduledTrain train)
    {
        Trains.Remove(train);
        expandedTrains.Remove(train);
        carsText.Remove(train);
        Destroy(train.gameObject);
    }
}
