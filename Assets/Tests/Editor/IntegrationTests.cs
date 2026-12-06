using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public class IntegrationTests
{
    private GameObject gameObject;
    private Component manager;
    private Type managerType;

    [SetUp]
    public void SetUp()
    {
        managerType = Type.GetType("SplineManager, Assembly-CSharp");
        Assert.That(managerType, Is.Not.Null);
        gameObject = new GameObject("Spline test");
        manager = gameObject.AddComponent(managerType);
    }

    [TearDown]
    public void TearDown()
    {
        UnityEngine.Object.DestroyImmediate(gameObject);
    }

    private object Call(string method, params object[] arguments)
    {
        return managerType.GetMethod(method).Invoke(manager, arguments);
    }

    private int AddSpline(float start, float end)
    {
        return (int)Call("FromPoints", new Vector3[] { new Vector3(start, 0f, 0f), new Vector3(end, 0f, 0f) });
    }

    [TestCase(0.9f, 100f, 1f)]
    [TestCase(0.1f, -100f, 0f)]
    public void OpenEndStopsAtBoundary(float start, float distance, float boundary)
    {
        AddSpline(0f, 10f);
        object result = Call("StepDistance", 0, start, distance, 10, true, false, -1, -1);
        Type resultType = result.GetType();
        Assert.That(resultType.GetField("reachedEnd").GetValue(result), Is.True);
        Assert.That(resultType.GetField("newSplineIndex").GetValue(result), Is.EqualTo(-1));
        Assert.That((float)resultType.GetField("newT").GetValue(result), Is.EqualTo(boundary).Within(0.001f));
    }

    [Test]
    public void ClearingSplinesAlsoClearsSwitches()
    {
        AddSpline(0f, 10f);
        AddSpline(10f, 20f);
        Call("ConnectSplines", 0, false, 1, true, -1, false);
        Call("ClearSplines");
        AddSpline(0f, 10f);

        IList switches = (IList)managerType.GetField("switches", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(manager);
        Assert.That(switches, Is.Empty);
        Type positionType = Type.GetType("PathPosition, Assembly-CSharp");
        object position = Activator.CreateInstance(positionType, 0, true);
        Assert.That((IList)Call("GetNeighbors", position), Is.Empty);
    }

    [Test]
    public void SceneUsesOneManagerAndControllerOnCamera()
    {
        const string scenePath = "Assets/Scenes/SampleScene.unity";
        Scene scene = SceneManager.GetSceneByPath(scenePath);
        bool opened = !scene.isLoaded;
        if (opened) scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);

        try
        {
            Component[] components = scene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<Component>(true))
                .Where(component => component != null).ToArray();
            Component sceneManager = components.Single(component => component.GetType() == managerType);
            Component placer = components.Single(component => component.GetType().Name == "PointPlacer");
            Component controller = components.Single(component => component.GetType().Name == "RTSCameraController");

            Assert.That(new SerializedObject(placer).FindProperty("splineManager").objectReferenceValue, Is.EqualTo(sceneManager));
            Assert.That(controller.GetComponent<Camera>(), Is.Not.Null);
            foreach (Component train in components.Where(component => component.GetType().IsSubclassOf(Type.GetType("Train, Assembly-CSharp"))))
                Assert.That(new SerializedObject(train).FindProperty("splineManager").objectReferenceValue, Is.EqualTo(sceneManager));
        }
        finally
        {
            if (opened) EditorSceneManager.CloseScene(scene, true);
        }
    }
}

public class CameraControllerTests
{
    [TestCase(0f, 1.777778f)]
    [TestCase(45f, 0.75f)]
    public void StartFitsTerrainAndAllowsPanningAtOverview(float yaw, float aspect)
    {
        TerrainData data = new TerrainData { heightmapResolution = 33, size = new Vector3(600f, 80f, 400f) };
        GameObject terrainObject = Terrain.CreateTerrainGameObject(data);
        GameObject cameraObject = new GameObject("Camera test");

        try
        {
            terrainObject.transform.position = new Vector3(100f, 20f, -200f);
            Camera camera = cameraObject.AddComponent<Camera>();
            camera.aspect = aspect;
            cameraObject.transform.rotation = Quaternion.Euler(45f, yaw, 0f);
            Type controllerType = Type.GetType("RTSCameraController, Assembly-CSharp");
            Assert.That(controllerType, Is.Not.Null);
            Component controller = cameraObject.AddComponent(controllerType);
            controllerType.GetField("terrain").SetValue(controller, terrainObject.GetComponent<Terrain>());
            controllerType.GetMethod("Start", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(controller, null);
            controllerType.GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(controller, null);

            Vector3 origin = terrainObject.transform.position;
            Vector3 size = data.size;
            for (int x = 0; x <= 1; x++)
                for (int y = 0; y <= 1; y++)
                    for (int z = 0; z <= 1; z++)
                    {
                        Vector3 point = origin + Vector3.Scale(size, new Vector3(x, y, z));
                        Vector3 viewport = camera.WorldToViewportPoint(point);
                        Assert.That(viewport.z, Is.GreaterThan(camera.nearClipPlane));
                        Assert.That(viewport.x, Is.InRange(0f, 1f));
                        Assert.That(viewport.y, Is.InRange(0f, 1f));
                    }

            FieldInfo targetField = controllerType.GetField("focusTarget", BindingFlags.Instance | BindingFlags.NonPublic);
            Vector3 target = (Vector3)targetField.GetValue(controller);
            target.x += 50f;
            targetField.SetValue(controller, target);
            controllerType.GetMethod("ClampFocus", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(controller, null);
            Assert.That(((Vector3)targetField.GetValue(controller)).x, Is.EqualTo(target.x).Within(0.001f));
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(cameraObject);
            UnityEngine.Object.DestroyImmediate(terrainObject);
            UnityEngine.Object.DestroyImmediate(data);
        }
    }
}