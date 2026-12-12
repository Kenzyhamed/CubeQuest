using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Multiplayer: the first person (the host, the researcher) only observes.
/// While someone else is connected, this machine's grab interactors are
/// switched off, so the observer cannot pick up or move a cube and nothing
/// they do reaches the trial or the engine. Poking (the dashboard buttons)
/// still works. Back on as soon as they are alone again (single player).
///
/// The engine already acts only on the participant's machine
/// (ParticipantMachine), and SessionLogger.ObserverHere keeps the observer's
/// own motion, hovers and grabs out of the logs.
///
/// If the scene has none, one is created at load.
/// </summary>
public class ObserverMode : MonoBehaviour
{
    [SerializeField] bool verboseLogging = true;

    [Header("status (read only)")]
    [SerializeField] bool debugObserving;

    readonly List<Behaviour> _disabled = new List<Behaviour>();
    bool _observing;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void EnsureExists()
    {
        if (FindFirstObjectByType<ObserverMode>(FindObjectsInactive.Include) == null)
            new GameObject("ObserverMode (auto)").AddComponent<ObserverMode>();
    }

    void Update()
    {
        bool observing = SessionLogger.ObserverHere;
        if (observing == _observing) return;
        _observing = observing;
        debugObserving = observing;

        if (observing) DisableGrabbing();
        else RestoreGrabbing();
    }

    void OnDisable() => RestoreGrabbing();

    // Every grab interactor on this machine - hand grab, distance grab,
    // controller grab, touch grab. Poke interactors are left alone.
    void DisableGrabbing()
    {
        _disabled.Clear();
        foreach (MonoBehaviour b in FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (b == null || !b.enabled) continue;
            if (!b.GetType().Name.EndsWith("GrabInteractor")) continue;
            b.enabled = false;
            _disabled.Add(b);
        }
        if (verboseLogging)
            CubeQuestDebug.Log($"[CubeQuest/Observer] observing - {_disabled.Count} grab interactors off, nothing about this person is logged", this);
    }

    void RestoreGrabbing()
    {
        foreach (Behaviour b in _disabled) if (b != null) b.enabled = true;
        if (_disabled.Count > 0 && verboseLogging)
            CubeQuestDebug.Log("[CubeQuest/Observer] alone again - grabbing back on", this);
        _disabled.Clear();
    }
}
