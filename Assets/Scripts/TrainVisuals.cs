using System.Collections.Generic;
using UnityEngine;

[RequireComponent(typeof(Train))]
public class TrainVisuals : MonoBehaviour
{
    [SerializeField] private GameObject locomotivePrefab;
    [SerializeField] private GameObject carPrefab;
    [SerializeField] private float nameTagHeight = 6f;

    private Train train;
    private GUIStyle nameTagStyle;
    private readonly List<Transform> cars = new List<Transform>();

    public static TrainVisuals Selected { get; private set; }
    public Train Train => train;

    public static void Deselect()
    {
        Selected = null;
    }

    private void OnDisable()
    {
        WorldInput.SetGuiRect(this, null);
        if (Selected == this) Selected = null;
    }

    private void Awake()
    {
        train = GetComponent<Train>();
    }

    private void LateUpdate()
    {
        if (locomotivePrefab == null || !train.attached || train.splineManager == null ||
            train.history == null || train.history.splineIndices.Count == 0 ||
            train.history.isReversed.Count == 0 ||
            (train is MultiTrain multiTrain && multiTrain.numberOfCars <= 0))
        {
            HideCars();
            return;
        }

        TrainGraphics[] graphics = train.GetTrainGraphics();

        while (cars.Count < graphics.Length)
        {
            GameObject prefab = cars.Count == 0 ? locomotivePrefab : carPrefab;
            if (prefab == null) break;

            GameObject holder = new GameObject("Car Visual");
            holder.transform.SetParent(transform, false);
            Instantiate(prefab, holder.transform, false);
            cars.Add(holder.transform);
        }

        for (int index = 0; index < cars.Count; index++)
        {
            bool visible = index < graphics.Length &&
                graphics[index].tangent.sqrMagnitude > 0.0001f &&
                Vector3.Cross(graphics[index].tangent, graphics[index].localUp).sqrMagnitude > 0.0001f;

            cars[index].gameObject.SetActive(visible);
            if (!visible) continue;

            cars[index].position = transform.position + graphics[index].centerOffset;
            cars[index].rotation = Quaternion.LookRotation(
                graphics[index].tangent,
                graphics[index].localUp
            );
        }
    }

    private void OnGUI()
    {
        Camera cam = Camera.main;
        if (cam == null || cars.Count == 0 || !cars[0].gameObject.activeInHierarchy)
        {
            WorldInput.SetGuiRect(this, null);
            return;
        }

        Vector3 screen = cam.WorldToScreenPoint(cars[0].position + Vector3.up * nameTagHeight);
        if (screen.z <= 0f)
        {
            WorldInput.SetGuiRect(this, null);
            return;
        }

        nameTagStyle ??= new GUIStyle(GUI.skin.button) { alignment = TextAnchor.MiddleCenter };

        bool selected = Selected == this;
        nameTagStyle.fontStyle = selected ? FontStyle.Bold : FontStyle.Normal;

        GUIContent content = new GUIContent(gameObject.name);
        Vector2 size = nameTagStyle.CalcSize(content);
        Rect rect = new Rect(screen.x - size.x * 0.5f, Screen.height - screen.y - size.y * 0.5f, size.x, size.y);
        WorldInput.SetGuiRect(this, rect);

        Color previous = GUI.backgroundColor;
        if (selected) GUI.backgroundColor = new Color(1f, 0.85f, 0.2f);
        if (GUI.Button(rect, content, nameTagStyle))
            Selected = selected ? null : this;
        GUI.backgroundColor = previous;
    }

    private void HideCars()
    {
        foreach (Transform car in cars)
        {
            car.gameObject.SetActive(false);
        }
    }
}