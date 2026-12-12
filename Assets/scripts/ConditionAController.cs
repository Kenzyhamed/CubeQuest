using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;

/// <summary>
/// Condition A: the objects the participant's current stage calls for pulse
/// on and off. Nothing else - no shake, no audio.
///
///   Cube          the target cube
///   Color/Shape   every colour disk and shape pad still needed - in S3 the
///                 disk and the pad pulse together, since either may be done
///                 first; once one is done only the other pulses
///   Slot          the task slot's visible plate (slotVisual)
///
/// It follows the stage: let go of the cube and the stage goes back to Cube,
/// so the cube pulses instead. Same timing as before - nothing pulses until
/// the participant has been in the stage for the threshold (TrialRunner's
/// guideThresholdSeconds), and a stage change stops the pulse and restarts
/// that wait.
///
/// "Pulse" blinks the objects' renderers, never the GameObjects: switching a
/// disk or cube off would also switch off its collider, and a hit or a grab
/// during the off half would be lost.
///
/// Visuals only, and local: both machines run it from their own TrialRunner.
/// </summary>
public class ConditionAController : MonoBehaviour
{
    [Header("References")]
    [Tooltip("The task slot's visible plate, pulsed at the Slot stage. The Slot " +
             "transform itself has no renderer. Blank = the Slot transform.")]
    [FormerlySerializedAs("colorslot")]
    [SerializeField] private GameObject slotVisual;

    [Header("Pulse")]
    [SerializeField] private float pulseOnSeconds = 0.2f;
    [SerializeField] private float pulseOffSeconds = 0.2f;

    [Header("Status (read only)")]
    [SerializeField] private string debugPulsing = "-";

    private readonly List<Transform> _targets = new List<Transform>(2);
    private readonly List<Renderer> _pulsed = new List<Renderer>();
    private Coroutine _pulseRoutine;

    // ── called by TrialRunner ─────────────────────────────────────────────

    public void OnTrialStart() => StopAll();

    public void OnTrialEnd() => StopAll();

    /// <summary>Called on the frame A is toggled on or off.</summary>
    public void OnConditionToggled(bool on)
    {
        if (!on) StopAll();
    }

    /// <summary>
    /// Called every frame while A is on. targets are what the current stage
    /// calls for (TrialRunner builds them with ConditionBController.TargetFor).
    /// </summary>
    public void Tick(GuideStage stage, IReadOnlyList<Transform> targets,
                     float timeInStage, float thresholdSeconds)
    {
        if (timeInStage < thresholdSeconds) return;

        if (SameTargets(targets, stage)) return;

        StopAll();
        for (int i = 0; i < targets.Count; i++)
        {
            Transform t = Visual(targets[i], stage);
            if (t != null && !_targets.Contains(t)) _targets.Add(t);
        }
        if (_targets.Count == 0) return;

        _pulseRoutine = StartCoroutine(PulseLoop());

        debugPulsing = $"{Names(_targets)} ({stage})";
        CubeQuestDebug.Log($"[CubeQuest/ConditionA] pulsing {Names(_targets)} ({stage} stage)", this);
        // In the session CSV, so "did the slot pulse in this set" is a filter.
        CQSessionState state = CQSessionState.Instance;
        string set = state != null && state.ActiveSet != null ? state.ActiveSet.setName : "";
        SessionLogger.Instance?.LogEvent("condition_a_pulse", stage.ToString(), $"{Names(_targets)} | {set}");
    }

    /// <summary>
    /// The stage changed: stop pulsing. The new stage's objects start once the
    /// participant has been in it for the threshold.
    /// </summary>
    public void OnStageChanged() => StopAll();

    /// <summary>Stop pulsing and leave every object visible, as it was found.</summary>
    public void StopAll()
    {
        if (_pulseRoutine != null) StopCoroutine(_pulseRoutine);
        _pulseRoutine = null;

        SetPulsed(true);
        _pulsed.Clear();
        _targets.Clear();
        debugPulsing = "-";
    }

    private void OnDisable() => StopAll();

    // ── pulse ─────────────────────────────────────────────────────────────

    // The Slot transform has no renderer; its visible plate is a sibling.
    private Transform Visual(Transform target, GuideStage stage)
    {
        if (stage == GuideStage.Slot && slotVisual != null) return slotVisual.transform;
        return target;
    }

    private bool SameTargets(IReadOnlyList<Transform> targets, GuideStage stage)
    {
        int count = 0;
        for (int i = 0; i < targets.Count; i++)
        {
            Transform t = Visual(targets[i], stage);
            if (t == null) continue;
            if (!_targets.Contains(t)) return false;
            count++;
        }
        return count == _targets.Count;
    }

    private IEnumerator PulseLoop()
    {
        // Only renderers that were visible to begin with - a hidden child stays
        // hidden, and is not switched on by the restore.
        _pulsed.Clear();
        foreach (Transform t in _targets)
            foreach (Renderer r in t.GetComponentsInChildren<Renderer>())
                if (r.enabled && !_pulsed.Contains(r)) _pulsed.Add(r);

        while (true)
        {
            SetPulsed(false);
            yield return new WaitForSeconds(pulseOffSeconds);
            SetPulsed(true);
            yield return new WaitForSeconds(pulseOnSeconds);
        }
    }

    private void SetPulsed(bool visible)
    {
        foreach (Renderer r in _pulsed)
            if (r != null) r.enabled = visible;
    }

    private static string Names(List<Transform> targets)
    {
        var names = new string[targets.Count];
        for (int i = 0; i < targets.Count; i++) names[i] = targets[i].name;
        return string.Join(" + ", names);
    }
}
