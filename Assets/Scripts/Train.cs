using System.Collections.Generic;
using UnityEngine;

[System.Serializable]
public class SplineHistory
{
    public List<int> splineIndices = new List<int>();
    public List<bool> isReversed = new List<bool>();

    public void pruneOldest()
    {
        if (splineIndices.Count > 0 && isReversed.Count > 0)
        {
            splineIndices.RemoveAt(0);
            isReversed.RemoveAt(0);
        }
    }
}

public struct TrainGraphics
{
    public Vector3 frontOffset;
    public Vector3 rearOffset;
    public Vector3 centerOffset; // Real center offset from logical position on spline
    public Vector3 tangent;
    public Vector3 normal;
    public Vector3 localUp;
}

[System.Serializable]
public struct PathStop
{
    public PathPosition position;
    public float stopT;

    public PathStop(PathPosition position, float stopT)
    {
        this.position = position;
        this.stopT = stopT;
    }

    public PathStop(TrainStation station)
    {
        this.position = new PathPosition(station.splineIndex, !station.isReversed);
        this.stopT = station.stationT;
    }

    public PathStop Default()
    {
        return new PathStop(new PathPosition().Default(), 0f);
    }
}

[System.Serializable]
public class PathFollowing
{
    public List<PathPosition> path = new List<PathPosition>();

    public List<PathStop> pathStops = new List<PathStop>();

    public PathPosition CurrentPosition
    {
        get { return path.Count > 0 ? path[0] : new PathPosition().Default(); }
    }

    public PathPosition NextPosition
    {
        get { return path.Count > 1 ? path[1] : new PathPosition().Default(); }
    }

    public PathStop NextStop
    {
        get { return pathStops.Count > 0 ? pathStops[0] : new PathStop().Default(); }
    }

    public PathFollowing()
    {
        path = new List<PathPosition>();
        pathStops = new List<PathStop>();
    }

    public PathFollowing(List<PathPosition> initialPath)
    {
        path = initialPath ?? new List<PathPosition>();
        pathStops = new List<PathStop>();
    }

    public bool HasNextStop()
    {
        return pathStops.Count > 0;
    }

    public List<PathPosition> GetPathToNextStop()
    {
        List<PathPosition> pathToNextStop = new List<PathPosition>();
        foreach (PathPosition pos in path)
        {
            pathToNextStop.Add(pos);
            if (pos.Equals(NextStop.position))
            {
                break;
            }
        }
        return pathToNextStop;
    }

    public bool AdvancePathIsDone()
    {
        if (path.Count > 0)
        {
            path.RemoveAt(0);

            if (path.Count == 0)
            {
                Debug.Log("Path has been fully advanced.");
                return true;
            }
        }
        return false;
    }
}

public class Train : MonoBehaviour
{
    private const int BogeyPositionIterations = 10;
    private const float ProfileStep = 4f;
    private const float MaxLookAhead = 300f;
    private const float StopSimulationStep = 0.1f;
    private const float MaxStopSimulationTime = 60f;
    private const float BrakeHoldMaxVelocity = 3f;
    private const float BrakeHoldAcceleration = 0.05f;

    private bool brakeLocked;

    public SplineManager splineManager;

    public bool attached = false;

    public SplineHistory history;

    public int attachedTo
    {
        get { return getSplineIndex(); }
        set { history.splineIndices.Add(value); }
    }

    public int getSplineIndex(int historyDepth = 0)
    {
        return history.splineIndices[history.splineIndices.Count - 1 - historyDepth];
    }

    public bool isReversed
    {
        get { return getIsReversed(); }
        set { history.isReversed.Add(value); }
    }

    public bool getIsReversed(int historyDepth = 0)
    {
        return history.isReversed[history.isReversed.Count - 1 - historyDepth];
    }

    public float currentT = 0f;

    public float velocity = 0f;

    public float acceleration = 0f;

    public float mass = 1000f;

    public float damping = 0.05f;

    public bool autoDrive = false;

    [Range(0f, 1f)]
    public float throttle = 0f;

    public float maxThrottle = 1000f;
    
    [Range(0f, 1f)]
    public float brake = 0f;

    public float maxBrake = 5000f;

    public float brakeStoppingVelocity = 0.1f;

    public float maxStoppingDistanceMargin = 25f;

    public float minStoppingDistanceMargin = 0.2f;

    public float carLength = 8f;
    
    protected int maxUsedHistoryDepth = 0;

    public PathFollowing pathFollowing = new PathFollowing();

    public PathPosition goal;

    public PathStop realGoal;

    // True while driving to a player-chosen goal, so schedules do not take over on arrival.
    [System.NonSerialized] public bool manualGoal;

    public bool DriveTo(PathStop stop)
    {
        realGoal = stop;
        pathFollowing = null;
        StartDriveToGoal();
        autoDrive = pathFollowing != null;
        manualGoal = autoDrive;
        return autoDrive;
    }

    void Awake()
    {
        Time.fixedDeltaTime = 0.02f;
    }

    void Start()
    {
        history = new SplineHistory();

        pathFollowing = null;

        if (splineManager == null)
        {
            Debug.LogWarning("SplineManager not assigned.");
            return;
        }
    }

    void OnValidate()
    {
        if (!Application.isPlaying) return;

        if (attached && history.splineIndices.Count == 0)
        {
            InitializeHistory(0, false);
        }
    }

    public PathPosition GetCurrentPathPosition()
    {
        return new PathPosition
        {
            splineIndex = attachedTo,
            isGoingForward = !isReversed
        };
    }

    void SetPathFollowing(PathFollowing newPathFollowing)
    {
        if (newPathFollowing == null)
        {
            Debug.LogWarning("Attempted to set a null PathFollowing instance.");
            return;
        }

        if (!newPathFollowing.CurrentPosition.Equals(GetCurrentPathPosition()))
        {
            Debug.LogWarning("New PathFollowing instance does not match the current path position.");
            return;
        }

        pathFollowing = newPathFollowing;
    }

    public void StartDriveToGoal()
    {
        if (splineManager == null) return;
        if (!attached) return;

        List<PathPosition> pathToGoal = splineManager.Pathfind(GetCurrentPathPosition(), realGoal.position);

        if (pathToGoal == null || pathToGoal.Count == 0)
        {
            Debug.LogWarning("No path found to goal.");
            return;
        }
        else
        {
            SetPathFollowing(new PathFollowing(pathToGoal));
            pathFollowing.pathStops.Add(realGoal);
        }
    }

    public void PathfindToGoal()
    {
        if (splineManager == null) return;
        if (!attached) return;

        List<PathPosition> pathToGoal = splineManager.Pathfind(GetCurrentPathPosition(), goal);

        if (pathToGoal == null || pathToGoal.Count == 0)
        {
            Debug.LogWarning("No path found to goal.");
            return;
        }
        else
        {
            SetPathFollowing(new PathFollowing(pathToGoal));
        }
    }

    public void InitializeHistory(int currentSplineIndex, bool reversed = false)
    {
        history.splineIndices.Clear();
        history.isReversed.Clear();
        
        List<int> defaultHistory = GetDefaultHistoryFor(currentSplineIndex, reversed);
        defaultHistory.Reverse();
        foreach (int entry in defaultHistory)
        {
            if (entry < 0)
            {
                history.splineIndices.Add(-entry);
                history.isReversed.Add(true);
            }
            else
            {
                history.splineIndices.Add(entry);
                history.isReversed.Add(false);
            }
        }
        
    }

    public virtual List<int> GetDefaultHistoryFor(int currentSplineIndex, bool reversed = false)
    {
        return new List<int> { reversed ? -currentSplineIndex : currentSplineIndex };
    }

    void FixedUpdate()
    {
        if (splineManager == null) return;
        if (!attached) return;

        AutoDrive();

        maxUsedHistoryDepth = 0;

        ApplyForces();

        ApplyStopCondition();

        if (maxUsedHistoryDepth < history.splineIndices.Count - 1)
        {
            history.pruneOldest();
        }

        velocity += acceleration * Time.fixedDeltaTime;
        velocity *= Mathf.Exp(-damping * Time.fixedDeltaTime);

        int preferedSplineIndex = pathFollowing != null ? pathFollowing.NextPosition.splineIndex : -1;
        int preferedDirection = pathFollowing != null ? (pathFollowing.NextPosition.isGoingForward ? 1 : 0) : -1;
        StepResult step = splineManager.StepDistance(attachedTo, currentT, velocity * Time.fixedDeltaTime * (isReversed ? -1f : 1f), preferSplineIndex: preferedSplineIndex, preferDirection: preferedDirection);

        currentT = step.newT;
        transform.position = step.position;
        if (step.reachedEnd)
        {
            if (step.newSplineIndex >= 0)
            {
                attachedTo = step.newSplineIndex;
                isReversed = step.reverseDirection ? !isReversed : isReversed;
                if (pathFollowing != null) {
                    if (pathFollowing.AdvancePathIsDone())
                    {
                        pathFollowing = null;
                    }
                }
            }
            else
            {
                velocity = 0f;
            }
        }
        acceleration = 0f;
    }

    public void AutoDrive()
    {
        if (!autoDrive) return;

        // The path ran out before the goal (overshoot): stop instead of coasting on the last throttle.
        if (pathFollowing == null)
        {
            Debug.LogWarning("Train overshot its goal; stopping.", this);
            throttle = 0f;
            brake = 1f;
            autoDrive = false;
            manualGoal = false;
            return;
        }

        if (!pathFollowing.HasNextStop()) return;

        float distanceToTarget = GetDistanceToNextStop();
        (throttle, brake) = AutoDriveTo(distanceToTarget);
    }

    public (float throttle, float brake) AutoDriveTo(float distanceToTarget)
    {
        float stoppingDistance = EstimateStoppingDistance() + GetStoppingDistanceMargin();
        if (distanceToTarget <= stoppingDistance)
        {
            return (0f, 1f);
        }
        else
        {
            return (1f, 0f);
        }
    }

    public float GetDistanceToNextStop()
    {
        if (!pathFollowing.HasNextStop()) return 0f;

        return splineManager.GetDistanceAlongPath(pathFollowing.GetPathToNextStop(), currentT, pathFollowing.NextStop.stopT);
    }

    public virtual float GetEffectiveMass()
    {
        return mass;
    }

    public void ApplyForce(Vector3 force, int splineIndex, float t)
    {
        Vector3 tangent = splineManager.ComputeTangent(splineIndex, t, isReversed);
        acceleration += Vector3.Dot(force, tangent) / GetEffectiveMass();
    }

    public void ApplyGravity(int splineIndex, float t)
    {
        ApplyForce(new Vector3(0f, -9.81f * mass, 0f), splineIndex, t);
    }

    public void ApplyThrottle(int splineIndex, float t) {
        Vector3 tangent = splineManager.ComputeTangent(splineIndex, t, isReversed);
        float force = throttle * maxThrottle;
        ApplyForce(tangent * force, splineIndex, t);
    }

    public void ApplyBrake(int splineIndex, float t) {
        Vector3 tangent = splineManager.ComputeTangent(splineIndex, t, isReversed);
        float force = velocity * brake * maxBrake;
        ApplyForce(-tangent * force, splineIndex, t);
    }
    public virtual void ApplyForces()
    {
        ApplyGravity(attachedTo, currentT);
        ApplyThrottle(attachedTo, currentT);
        ApplyBrake(attachedTo, currentT);
    }

    public void ApplyStopCondition()
    {
        bool holding = brake > 0f && throttle <= 0f;

        // On a slope the brakes can settle at a slow constant speed instead of reaching a standstill; lock that too.
        bool stalled = Mathf.Abs(velocity) < brakeStoppingVelocity ||
            (Mathf.Abs(velocity) < BrakeHoldMaxVelocity && Mathf.Abs(acceleration) < BrakeHoldAcceleration);

        if (!holding) brakeLocked = false;
        else if (stalled) brakeLocked = true;

        if (brakeLocked)
        {
            velocity = 0f;
            acceleration = 0f;
        }

        if (brake > 0f && Mathf.Abs(velocity) < brakeStoppingVelocity)
        {
            velocity = 0f;

            if (autoDrive)
            {
                throttle = 0f;
                brake = 1f;
                autoDrive = false;
                OnArrive();
            }
        }
    }

    public virtual void OnArrive()
    {
        
    }

    public float GetStoppingDistanceMargin()
    {
        return (-Mathf.Exp(-Mathf.Abs(velocity)) + 1) * (maxStoppingDistanceMargin - minStoppingDistanceMargin) + minStoppingDistanceMargin;
    }

    public virtual float GetEffectiveMaxBrake()
    {
        return maxBrake;
    }

    // Simulates braking along the planned route: drag from brake and damping, plus gravity averaged over the whole train.
    public float EstimateStoppingDistance()
    {
        float speed = Mathf.Abs(velocity);
        if (speed <= brakeStoppingVelocity) return 0f;

        float k = GetEffectiveMaxBrake() / GetEffectiveMass() + damping;
        float levelDistance = (speed - brakeStoppingVelocity) / k;

        float[] ahead = SampleHeightsAhead(Mathf.Min(MaxLookAhead, levelDistance * 2f + 4f * ProfileStep));
        float[] carHeights = GetCarHeights(out float carGap);
        float trainLength = (carHeights.Length - 1) * carGap;
        float window = trainLength >= 1f ? trainLength : ProfileStep;

        float HeightAt(float x)
        {
            if (x >= 0f || ahead.Length < 2)
            {
                float u = Mathf.Max(x, 0f) / ProfileStep;
                if (u >= ahead.Length - 1) return ahead[ahead.Length - 1];
                int i = (int)u;
                return Mathf.Lerp(ahead[i], ahead[i + 1], u - i);
            }

            if (trainLength < 1f)
                return ahead[0] + (ahead[1] - ahead[0]) / ProfileStep * x;

            float behind = Mathf.Min(-x / carGap, carHeights.Length - 1);
            int car = Mathf.Min((int)behind, carHeights.Length - 2);
            return ahead[0] + Mathf.Lerp(carHeights[car], carHeights[car + 1], behind - car) - carHeights[0];
        }

        float position = 0f;
        float v = speed;
        for (float time = 0f; v > brakeStoppingVelocity; time += StopSimulationStep)
        {
            // Brakes cannot hold this slope: fall back to the level-track estimate so the train can still move.
            if (time > MaxStopSimulationTime) return levelDistance;

            float slope = (HeightAt(position) - HeightAt(position - window)) / window;
            v += (-k * v - 9.81f * slope) * StopSimulationStep;
            position += Mathf.Max(v, 0f) * StopSimulationStep;
        }

        return position;
    }

    // Heights of the track under the head, sampled every ProfileStep along the planned route.
    private float[] SampleHeightsAhead(float length)
    {
        int count = Mathf.CeilToInt(length / ProfileStep) + 1;
        float[] heights = new float[count];
        heights[0] = transform.position.y;

        int spline = attachedTo;
        float t = currentT;
        bool reversed = isReversed;
        int pathIndex = 0;

        for (int i = 1; i < count; i++)
        {
            int preferSpline = -1;
            int preferDirection = -1;
            if (pathFollowing != null && pathIndex + 1 < pathFollowing.path.Count)
            {
                preferSpline = pathFollowing.path[pathIndex + 1].splineIndex;
                preferDirection = pathFollowing.path[pathIndex + 1].isGoingForward ? 1 : 0;
            }

            StepResult step = splineManager.StepDistance(spline, t, ProfileStep * (reversed ? -1f : 1f), preferSplineIndex: preferSpline, preferDirection: preferDirection);

            if (step.reachedEnd && step.newSplineIndex < 0)
            {
                for (int j = i; j < count; j++) heights[j] = step.position.y;
                break;
            }

            if (step.reachedEnd)
            {
                if (step.newSplineIndex != spline) pathIndex++;
                spline = step.newSplineIndex;
                reversed ^= step.reverseDirection;
            }

            t = step.newT;
            heights[i] = step.position.y;
        }

        return heights;
    }

    // Heights of each car from the head backwards, and the gap between consecutive cars.
    protected virtual float[] GetCarHeights(out float gap)
    {
        gap = 0f;
        return new[] { transform.position.y };
    }

    protected virtual void OnDrawGizmos()
    {
        // show bogey positions with a straight line between them
        if (splineManager != null && attached)
        {
            Gizmos.color = Color.green;
            DrawBogey(attachedTo, currentT);
        }
    }

    public void DrawBogey(int splineIndex, float t)
    {
        (Vector3 frontBogey, Vector3 rearBogey) = GetBogeyPositions(splineIndex, t);
        Gizmos.DrawSphere(frontBogey, 1f);
        Gizmos.DrawSphere(rearBogey, 1f);
        Gizmos.DrawLine(frontBogey, rearBogey);
    }

    public (Vector3, Vector3) GetBogeyPositions(int splineIndex, float t, int plusSpline = -1, int plusDirection = -1, int minusSpline = -1, int minusDirection = -1)
    {
        float optimalDistance = carLength / 2f;
        StepResult frontStep = splineManager.StepDistance(splineIndex, t, optimalDistance, useStraightLineDistance: true, preferSplineIndex: plusSpline, preferDirection: plusDirection);
        StepResult rearStep = splineManager.StepDistance(splineIndex, t, -optimalDistance, useStraightLineDistance: true, preferSplineIndex: minusSpline, preferDirection: minusDirection);
        for (int i = 0; i < BogeyPositionIterations; i++)
        {
            float currentDistance = (frontStep.position - rearStep.position).magnitude;
            float error = currentDistance - carLength;
            if (Mathf.Abs(error) < 0.01f) break;
            float adjustment = error / 2f;
            frontStep = splineManager.StepDistance(splineIndex, t, optimalDistance - adjustment, useStraightLineDistance: true, preferSplineIndex: plusSpline, preferDirection: plusDirection);
            rearStep = splineManager.StepDistance(splineIndex, t, -optimalDistance - adjustment, useStraightLineDistance: true, preferSplineIndex: minusSpline, preferDirection: minusDirection);
        }
        return (frontStep.position, rearStep.position);
    }

    public (Vector3, Vector3, Vector3) GetGraphicsPosition(int splineIndex, float t, int plusSpline = -1, int plusDirection = -1, int minusSpline = -1, int minusDirection = -1)
    {
        (Vector3 front, Vector3 rear) = GetBogeyPositions(splineIndex, t, plusSpline, plusDirection, minusSpline, minusDirection);
        return (front, rear, (front + rear) / 2f);
    }

    // Bogeys that cross a switch must take the branch the train actually travels, not the switch's current setting.
    private void GetBogeyPreferences(int historyDepth, bool reversed, out int plusSpline, out int plusDirection, out int minusSpline, out int minusDirection)
    {
        int aheadSpline = -1, aheadDirection = -1, behindSpline = -1, behindDirection = -1;

        if (historyDepth > 0)
        {
            aheadSpline = getSplineIndex(historyDepth - 1);
            aheadDirection = getIsReversed(historyDepth - 1) ? 0 : 1;
        }
        else if (pathFollowing != null && pathFollowing.path.Count > 1)
        {
            aheadSpline = pathFollowing.NextPosition.splineIndex;
            aheadDirection = pathFollowing.NextPosition.isGoingForward ? 1 : 0;
        }

        if (historyDepth + 1 < history.splineIndices.Count)
        {
            behindSpline = getSplineIndex(historyDepth + 1);
            behindDirection = getIsReversed(historyDepth + 1) ? 1 : 0;
        }

        plusSpline = reversed ? behindSpline : aheadSpline;
        plusDirection = reversed ? behindDirection : aheadDirection;
        minusSpline = reversed ? aheadSpline : behindSpline;
        minusDirection = reversed ? aheadDirection : behindDirection;
    }

    public TrainGraphics ComputeTrainGraphics(int attachedTo = -1, float currentT = 0f, bool isReversed = false, int historyDepth = 0)
    {
        if (attachedTo == -1)
        {
            attachedTo = this.attachedTo;
            currentT = this.currentT;
            isReversed = this.isReversed;
        }
        GetBogeyPreferences(historyDepth, isReversed, out int plusSpline, out int plusDirection, out int minusSpline, out int minusDirection);
        (Vector3 front, Vector3 rear, Vector3 center) = GetGraphicsPosition(attachedTo, currentT, plusSpline, plusDirection, minusSpline, minusDirection);
        Vector3 tangent = splineManager.ComputeTangent(attachedTo, currentT, isReversed);
        Vector3 normal = Vector3.Cross(tangent, Vector3.up).normalized;
        TrainGraphics graphics = new TrainGraphics
        {
            frontOffset = front - center,
            rearOffset = rear - center,
            centerOffset = center - transform.position,
            tangent = tangent,
            normal = normal,
            localUp = Vector3.up
        };
        return graphics;
    }

    public virtual TrainGraphics[] GetTrainGraphics()
    {
        return new TrainGraphics[] { ComputeTrainGraphics() };
    }
}
