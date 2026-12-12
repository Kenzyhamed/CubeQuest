using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

/// <summary>
/// Three-stream session logger for CubeQuest. All three share one session clock,
/// so any row in any file lines up with any other by timestamp.
///
///   <session>_motion.csv   fixed-rate head/hand kinematics plus the derived
///                          numbers the intervention engine decides on
///   <session>_events.csv   discrete events (hovers, grabs, trials, concerns)
///   <session>_objects.csv  positions of cubes, disks, shapes, slot, shelves
///                          and the intervention hand
///
/// The object stream is CHANGE-BASED: an object writes a row only when it has
/// actually moved, rotated, or been shown/hidden since its last row. A shelf
/// that never moves writes one row at session start and nothing more, while a
/// cube being carried writes continuously. Long format (one row per object per
/// sample) rather than wide, so adding or removing a tracked object never
/// changes the schema.
///
/// Logging does not start automatically - call StartSession() from the admin
/// dashboard when free play is over, and StopSession() at the end.
///
/// Reliability notes, since these are what usually go wrong:
///   - Lines buffer in memory and flush periodically; writing to disk every
///     frame on a Quest will cost you frames.
///   - Flushes happen on pause, focus loss, quit and destroy. On Android an app
///     is paused far more often than cleanly quit, so OnApplicationPause is the
///     one that actually saves your data.
///   - All numbers use InvariantCulture. Without it a comma-decimal locale
///     writes "0,43" into a comma-separated file and silently destroys it.
/// </summary>
public class SessionLogger : MonoBehaviour
{
    public static SessionLogger Instance { get; private set; }

    [Serializable]
    public class TrackedExtra
    {
        [Tooltip("Stable id for the logs: shelf_1, shelf_2, intervention_hand.")]
        public string id;
        public Transform transform;
        [Tooltip("Free-text category, e.g. Shelf or Guide. Goes in the kind column.")]
        public string kind = "Scene";
    }

    [Header("session identity")]
    [Tooltip("Goes in the filename. Keep it anonymous - P01, P02 - not a name.")]
    [SerializeField] private string participantId = "P00";

    [Tooltip("Optional extra label, e.g. 'pilot' or 'conditionA'.")]
    [SerializeField] private string sessionLabel = "";

    [Tooltip("Begin logging the moment Play starts. Off by default - a real " +
             "session should begin from the dashboard once the participant is " +
             "settled, so warm-up stays out of the data and every Play press in " +
             "the editor does not leave a session file behind. Turn it on while " +
             "developing, off before you collect anything real.")]
    [SerializeField] private bool autoStartOnPlay = false;

    [Header("sampling")]
    [Tooltip("Head/hand samples per second. 30 is plenty for reach kinematics.")]
    [SerializeField, Range(10f, 90f)] private float sampleRateHz = 30f;

    [Tooltip("How often tracked objects are checked for movement. They only " +
             "write a row when something actually changed, so this can be lower " +
             "than the motion rate without losing anything.")]
    [SerializeField, Range(5f, 60f)] private float objectSampleRateHz = 20f;

    [Header("sources")]
    [SerializeField] private ParticipantStateTracker state;
    [SerializeField] private HoverTracker hover;
    [SerializeField] private Transform head;
    [SerializeField] private Transform leftHand;
    [SerializeField] private Transform rightHand;

    // Level and condition flags are stamped on every motion sample from
    // CQSessionState, so the trace can be sliced by condition.

    [Header("tracked objects")]
    [Tooltip("Pull in every HoverTarget in the scene - the cubes, disks, shapes " +
             "and slot - including ones currently hidden. Their ids and kinds " +
             "come straight from the HoverTarget component.")]
    [SerializeField] private bool includeHoverTargets = true;

    [Tooltip("Anything else worth a position trace: the two shelves, the slot " +
             "parent, and the intervention hand model.")]
    [SerializeField] private List<TrackedExtra> extraObjects = new List<TrackedExtra>();

    [Tooltip("An object writes a new row once it has moved this far since its " +
             "last row. 5 mm keeps hand tremor out without losing real motion.")]
    [SerializeField] private float minMoveMeters = 0.005f;

    [Tooltip("Or rotated this far since its last row.")]
    [SerializeField] private float minRotateDegrees = 2f;

    [Header("buffering")]
    [SerializeField] private int flushEveryLines = 400;
    [SerializeField] private float flushEverySeconds = 5f;

    [Header("status (read only)")]
    [SerializeField] private bool isLogging;
    [SerializeField] private string currentSessionName = "-";
    [SerializeField] private int motionLinesWritten;
    [SerializeField] private int eventLinesWritten;
    [SerializeField] private int objectLinesWritten;
    [SerializeField] private int trackedObjectCount;

    public bool IsLogging => isLogging;
    public float SessionTime => isLogging ? Time.realtimeSinceStartup - _sessionStart : 0f;

    private class TrackedEntry
    {
        public string Id;
        public string Kind;
        public Transform Transform;
        public Vector3 LastPos;
        public Quaternion LastRot;
        public bool LastActive;
        public bool HasWritten;
    }

    private readonly List<TrackedEntry> _tracked = new List<TrackedEntry>();

    private StreamWriter _motionWriter;
    private StreamWriter _eventWriter;
    private StreamWriter _objectWriter;

    private readonly List<string> _motionBuffer = new List<string>();
    private readonly List<string> _eventBuffer = new List<string>();
    private readonly List<string> _objectBuffer = new List<string>();
    private readonly StringBuilder _sb = new StringBuilder(512);

    private float _sessionStart;
    private float _sampleAccumulator;
    private float _objectAccumulator;
    private float _flushTimer;
    private bool _recenterSubscribed;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private const string MotionHeader =
        "t," +
        "head_x,head_y,head_z,head_qx,head_qy,head_qz,head_qw," +
        "lhand_x,lhand_y,lhand_z,rhand_x,rhand_y,rhand_z," +
        "lhand_rel_x,lhand_rel_y,lhand_rel_z,rhand_rel_x,rhand_rel_y,rhand_rel_z," +
        "gaze_dx,gaze_dy,gaze_dz," +
        "head_angle_deg,hand_dist_cm,hand_speed_cms,releases_window," +
        "hover_id,hover_kind," +
        "level,is_a,is_b1,is_b2";

    private const string EventHeader = "t,event,target,detail,value";

    private const string ObjectHeader = "t,id,kind,active,x,y,z,qx,qy,qz,qw";

    // ── lifecycle ────────────────────────────────────────────────────────────

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Debug.LogWarning("[SessionLogger] A second instance exists. Destroying this one.", this);
            Destroy(this);
            return;
        }
        Instance = this;
    }

    private void OnEnable()
    {
        if (hover != null) hover.HoverChanged += OnHoverChanged;
        SubscribeRecenter();
    }

    private void Start()
    {
        if (autoStartOnPlay) StartSession();
    }

    private void OnDisable()
    {
        if (hover != null) hover.HoverChanged -= OnHoverChanged;
        UnsubscribeRecenter();
    }

    private void OnApplicationPause(bool paused)
    {
        if (paused) Flush();
    }

    private void OnApplicationFocus(bool focused)
    {
        if (!focused) Flush();
    }

    private void OnApplicationQuit()
    {
        StopSession();
    }

    private void OnDestroy()
    {
        StopSession();
        if (Instance == this) Instance = null;
    }

    // ── recenter ─────────────────────────────────────────────────────────────
    // A recenter shifts every world coordinate under the participant. Without a
    // marker in the file, that jump is indistinguishable from the participant
    // teleporting across the room. Head-relative columns are unaffected, which
    // is why they exist - but you still want to know when it happened.
    //
    // If this does not compile on your SDK version, delete these two methods
    // and their calls in OnEnable/OnDisable; nothing else depends on them.

    private void SubscribeRecenter()
    {
        if (_recenterSubscribed) return;
        if (OVRManager.display == null) return;
        OVRManager.display.RecenteredPose += OnRecentered;
        _recenterSubscribed = true;
    }

    private void UnsubscribeRecenter()
    {
        if (!_recenterSubscribed) return;
        if (OVRManager.display != null) OVRManager.display.RecenteredPose -= OnRecentered;
        _recenterSubscribed = false;
    }

    private void OnRecentered()
    {
        LogEvent("recenter", "", "world coordinates shifted");
        ForceObjectSnapshot();
    }

    // ── session control ──────────────────────────────────────────────────────

    /// <summary>Call from the admin dashboard when the real session begins.</summary>
    [ContextMenu("Start session")]
    public void StartSession()
    {
        if (isLogging)
        {
            Debug.LogWarning("[SessionLogger] Already logging - ignoring StartSession.", this);
            return;
        }

        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", Inv);
        string label = string.IsNullOrWhiteSpace(sessionLabel) ? "" : "_" + sessionLabel.Trim();
        currentSessionName = $"{participantId}{label}_{stamp}";

        string dir = Path.Combine(Application.persistentDataPath, "sessions");

        try
        {
            Directory.CreateDirectory(dir);

            _motionWriter = new StreamWriter(
                Path.Combine(dir, currentSessionName + "_motion.csv"), false, Encoding.UTF8);
            _eventWriter = new StreamWriter(
                Path.Combine(dir, currentSessionName + "_events.csv"), false, Encoding.UTF8);
            _objectWriter = new StreamWriter(
                Path.Combine(dir, currentSessionName + "_objects.csv"), false, Encoding.UTF8);

            _motionWriter.AutoFlush = false;
            _eventWriter.AutoFlush = false;
            _objectWriter.AutoFlush = false;

            _motionWriter.WriteLine(MotionHeader);
            _eventWriter.WriteLine(EventHeader);
            _objectWriter.WriteLine(ObjectHeader);
        }
        catch (Exception e)
        {
            Debug.LogError($"[SessionLogger] Could not open log files: {e.Message}", this);
            CloseWriters();
            return;
        }

        _sessionStart = Time.realtimeSinceStartup;
        _sampleAccumulator = 0f;
        _objectAccumulator = 0f;
        _flushTimer = 0f;
        motionLinesWritten = 0;
        eventLinesWritten = 0;
        objectLinesWritten = 0;
        isLogging = true;

        BuildTrackedList();
        ForceObjectSnapshot();

        Debug.Log($"[SessionLogger] Logging to {dir}  ({currentSessionName}), " +
                  $"{trackedObjectCount} tracked objects.", this);
        LogEvent("session_start", participantId, sessionLabel);
    }

    /// <summary>Call at the end of the session. Safe to call twice.</summary>
    [ContextMenu("Stop session")]
    public void StopSession()
    {
        if (!isLogging) return;

        ForceObjectSnapshot();
        LogEvent("session_end", participantId, "", SessionTime);
        isLogging = false;
        Flush();
        CloseWriters();

        Debug.Log($"[SessionLogger] Stopped. {motionLinesWritten} motion rows, " +
                  $"{eventLinesWritten} events, {objectLinesWritten} object rows.", this);
    }

    // ── tracked objects ──────────────────────────────────────────────────────

    private void BuildTrackedList()
    {
        _tracked.Clear();

        if (includeHoverTargets)
        {
            // Inactive included deliberately: CubeLetterFilter hides cubes, and a
            // hidden cube leaving the registry would silently drop it from the data.
            HoverTarget[] targets = FindObjectsByType<HoverTarget>(
                FindObjectsInactive.Include, FindObjectsSortMode.None);

            foreach (HoverTarget t in targets)
            {
                if (t == null) continue;
                _tracked.Add(new TrackedEntry
                {
                    Id = t.TargetId,
                    Kind = t.Kind.ToString(),
                    Transform = t.transform
                });
            }
        }

        foreach (TrackedExtra extra in extraObjects)
        {
            if (extra == null || extra.transform == null) continue;
            _tracked.Add(new TrackedEntry
            {
                Id = string.IsNullOrEmpty(extra.id) ? extra.transform.name : extra.id,
                Kind = string.IsNullOrEmpty(extra.kind) ? "Scene" : extra.kind,
                Transform = extra.transform
            });
        }

        trackedObjectCount = _tracked.Count;
    }

    /// <summary>
    /// Write a row for every tracked object regardless of whether it moved.
    /// Called at session start and stop and on recenter; also worth calling from
    /// TrialManager.StartTrial so every trial begins from a known layout.
    /// </summary>
    public void ForceObjectSnapshot()
    {
        if (!isLogging) return;
        for (int i = 0; i < _tracked.Count; i++) WriteObjectRow(_tracked[i]);
    }

    private void SampleObjects()
    {
        for (int i = 0; i < _tracked.Count; i++)
        {
            TrackedEntry e = _tracked[i];
            if (e.Transform == null) continue;

            bool active = e.Transform.gameObject.activeInHierarchy;
            Vector3 pos = e.Transform.position;
            Quaternion rot = e.Transform.rotation;

            bool changed =
                !e.HasWritten ||
                active != e.LastActive ||
                (pos - e.LastPos).sqrMagnitude >= minMoveMeters * minMoveMeters ||
                Quaternion.Angle(rot, e.LastRot) >= minRotateDegrees;

            if (changed) WriteObjectRow(e);
        }
    }

    private void WriteObjectRow(TrackedEntry e)
    {
        if (e.Transform == null) return;

        Vector3 pos = e.Transform.position;
        Quaternion rot = e.Transform.rotation;
        bool active = e.Transform.gameObject.activeInHierarchy;

        _sb.Clear();
        _sb.Append(SessionTime.ToString("F4", Inv)).Append(',');
        _sb.Append(Csv(e.Id)).Append(',');
        _sb.Append(Csv(e.Kind)).Append(',');
        _sb.Append(active ? "1," : "0,");
        Append(pos);
        AppendNoTrailing(rot);

        _objectBuffer.Add(_sb.ToString());
        objectLinesWritten++;

        e.LastPos = pos;
        e.LastRot = rot;
        e.LastActive = active;
        e.HasWritten = true;
    }

    // ── discrete events ──────────────────────────────────────────────────────

    /// <summary>
    /// Record one discrete event. Keep event names stable - they become the
    /// column you filter on in analysis.
    /// </summary>
    public void LogEvent(string eventName, string target = "", string detail = "", float value = 0f)
    {
        if (!isLogging) return;

        _sb.Clear();
        _sb.Append(SessionTime.ToString("F4", Inv)).Append(',');
        _sb.Append(Csv(eventName)).Append(',');
        _sb.Append(Csv(target)).Append(',');
        _sb.Append(Csv(detail)).Append(',');
        _sb.Append(value.ToString("F4", Inv));

        _eventBuffer.Add(_sb.ToString());
        eventLinesWritten++;
    }

    private void OnHoverChanged(HoverTarget previous, HoverTarget next, float previousDuration)
    {
        if (ObserverHere) return;   // the observer's own hand
        if (previous != null)
            LogEvent("hover_exit", previous.TargetId, previous.Kind.ToString(), previousDuration);

        if (next != null)
            LogEvent("hover_enter", next.TargetId,
                     $"{next.Kind}, {GoalRelation(next)}, {(hover != null && hover.HoldingNow ? "holding" : "empty-handed")}");
    }

    // Is the hovered thing what the trial wants now? "goal" - the target cube
    // before it is picked up, or a disk/pad/slot still outstanding once it is;
    // "not goal" - anything else (cube E when the level calls for L); "no
    // trial" outside a running trial.
    private static string GoalRelation(HoverTarget t)
    {
        TrialRunner runner = TrialRunner.Instance;
        if (runner == null || runner.OutstandingGoals.Count == 0) return "no trial";

        if (runner.GuidanceStage == GuideStage.Cube || runner.GuidanceStage == GuideStage.None)
            return HoverTarget.On(runner.PromptGoal) == t ? "goal" : "not goal";

        var goals = runner.OutstandingGoals;
        for (int i = 0; i < goals.Count; i++)
            if (HoverTarget.On(goals[i]) == t) return "goal";
        return "not goal";
    }

    // ── continuous stream ────────────────────────────────────────────────────

    // LateUpdate so the trackers have already run this frame and the values
    // written are current rather than one frame stale.
    private void LateUpdate()
    {
        if (!isLogging) return;

        float dt = Time.unscaledDeltaTime;
        _flushTimer += dt;
        _sampleAccumulator += dt;
        _objectAccumulator += dt;

        float motionInterval = 1f / Mathf.Max(sampleRateHz, 1f);
        if (_sampleAccumulator >= motionInterval)
        {
            // Subtract rather than zero so the rate doesn't drift low on long frames.
            _sampleAccumulator -= motionInterval;
            if (_sampleAccumulator > motionInterval) _sampleAccumulator = 0f; // caught a hitch
            WriteMotionSample();
        }

        float objectInterval = 1f / Mathf.Max(objectSampleRateHz, 1f);
        if (_objectAccumulator >= objectInterval)
        {
            _objectAccumulator -= objectInterval;
            if (_objectAccumulator > objectInterval) _objectAccumulator = 0f;
            SampleObjects();
        }

        if (_motionBuffer.Count + _eventBuffer.Count + _objectBuffer.Count >= flushEveryLines ||
            _flushTimer >= flushEverySeconds)
        {
            Flush();
        }
    }

    /// <summary>
    /// Multiplayer, on the researcher's (host's) headset: this person only
    /// observes. Nothing about them is logged - no motion of their own head or
    /// hands, no hovers, no grabs. The participant's events still arrive here
    /// (EngineLog forwards them), and the shared session events (phase,
    /// protocol, trials) and object positions are still written.
    /// </summary>
    public static bool ObserverHere => !ParticipantMachine.IsThisOne();

    private void WriteMotionSample()
    {
        if (head == null || ObserverHere) return;

        Vector3 headPos = head.position;
        Quaternion headRot = head.rotation;
        Quaternion invHead = Quaternion.Inverse(headRot);

        Vector3 lPos = leftHand != null ? leftHand.position : Vector3.zero;
        Vector3 rPos = rightHand != null ? rightHand.position : Vector3.zero;
        Vector3 lRel = invHead * (lPos - headPos);
        Vector3 rRel = invHead * (rPos - headPos);
        Vector3 gaze = head.forward;

        _sb.Clear();
        _sb.Append(SessionTime.ToString("F4", Inv)).Append(',');

        Append(headPos);
        Append(headRot);
        Append(lPos);
        Append(rPos);
        Append(lRel);
        Append(rRel);
        Append(gaze);

        if (state != null)
        {
            _sb.Append(state.HeadAngleFromShelvesDeg.ToString("F2", Inv)).Append(',');
            _sb.Append(state.HandDistanceToShelvesCm.ToString("F2", Inv)).Append(',');
            _sb.Append(state.HandSpeedCmPerSec.ToString("F2", Inv)).Append(',');
            _sb.Append(state.GrabReleasesInWindow.ToString(Inv)).Append(',');
        }
        else
        {
            _sb.Append(",,,,");
        }

        if (hover != null)
        {
            _sb.Append(Csv(hover.CurrentId ?? "")).Append(',');
            _sb.Append(hover.CurrentKind.ToString()).Append(',');
        }
        else
        {
            _sb.Append(",,");
        }

        AppendGameState();

        _motionBuffer.Add(_sb.ToString());
        motionLinesWritten++;
    }

    private void AppendGameState()
    {
        CQSessionState state = CQSessionState.Instance;
        if (state == null || !state.IsSpawned)
        {
            _sb.Append(",,,");
            return;
        }

        // Wrapped: NetworkVariables throw if read before the object is spawned,
        // and a logger must never be the thing that breaks a session.
        try
        {
            _sb.Append(state.LevelIndex.ToString(Inv)).Append(',');
            _sb.Append(state.IsA ? "1," : "0,");
            _sb.Append(state.IsB1 ? "1," : "0,");
            _sb.Append(state.IsB2 ? "1" : "0");
        }
        catch
        {
            _sb.Append(",,,");
        }
    }

    private void Append(Vector3 v)
    {
        _sb.Append(v.x.ToString("F4", Inv)).Append(',');
        _sb.Append(v.y.ToString("F4", Inv)).Append(',');
        _sb.Append(v.z.ToString("F4", Inv)).Append(',');
    }

    private void Append(Quaternion q)
    {
        _sb.Append(q.x.ToString("F4", Inv)).Append(',');
        _sb.Append(q.y.ToString("F4", Inv)).Append(',');
        _sb.Append(q.z.ToString("F4", Inv)).Append(',');
        _sb.Append(q.w.ToString("F4", Inv)).Append(',');
    }

    private void AppendNoTrailing(Quaternion q)
    {
        _sb.Append(q.x.ToString("F4", Inv)).Append(',');
        _sb.Append(q.y.ToString("F4", Inv)).Append(',');
        _sb.Append(q.z.ToString("F4", Inv)).Append(',');
        _sb.Append(q.w.ToString("F4", Inv));
    }

    // ── disk ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Write everything buffered to disk now - e.g. when a part is abandoned,
    /// so it is safely saved before the next one starts.
    /// </summary>
    public void FlushNow() { if (isLogging) Flush(); }

    private void Flush()
    {
        _flushTimer = 0f;

        try
        {
            WriteAll(_motionWriter, _motionBuffer);
            WriteAll(_eventWriter, _eventBuffer);
            WriteAll(_objectWriter, _objectBuffer);
        }
        catch (Exception e)
        {
            Debug.LogError($"[SessionLogger] Flush failed: {e.Message}", this);
        }
        finally
        {
            _motionBuffer.Clear();
            _eventBuffer.Clear();
            _objectBuffer.Clear();
        }
    }

    private static void WriteAll(StreamWriter writer, List<string> buffer)
    {
        if (writer == null) return;
        for (int i = 0; i < buffer.Count; i++) writer.WriteLine(buffer[i]);
        writer.Flush();
    }

    private void CloseWriters()
    {
        try { _motionWriter?.Dispose(); } catch { }
        try { _eventWriter?.Dispose(); } catch { }
        try { _objectWriter?.Dispose(); } catch { }
        _motionWriter = null;
        _eventWriter = null;
        _objectWriter = null;
    }

    // Quote only when needed, and escape embedded quotes.
    private static string Csv(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        bool needsQuotes = s.IndexOf(',') >= 0 || s.IndexOf('"') >= 0 || s.IndexOf('\n') >= 0;
        if (!needsQuotes) return s;
        return "\"" + s.Replace("\"", "\"\"") + "\"";
    }
}