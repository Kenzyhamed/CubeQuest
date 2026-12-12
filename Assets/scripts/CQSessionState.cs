using System;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// The single writer for everything networked: what phase the session is in,
/// which protocol is loaded, which level, and which conditions are on.
///
/// Replaces GameManager's NetworkVariables, TutorialModeController's
/// _tutorialActive and FreePlayController's IsFreePlay.
///
/// Holds state and announces changes. Decides nothing, loads nothing, draws
/// nothing. PhaseDirector decides; the presenters react.
///
/// Every setter works from either machine - clients route through an Rpc - so
/// no caller has to know whether it is the host.
/// </summary>
public class CQSessionState : NetworkBehaviour
{
    public static CQSessionState Instance { get; private set; }

    [Header("Protocols")]
    [Tooltip("Every LevelSet this build can run. Replicated by index, since a " +
             "ScriptableObject reference cannot cross the network.")]
    [SerializeField] private LevelSet[] availableSets = Array.Empty<LevelSet>();

    private readonly NetworkVariable<SessionPhase> _phase = new NetworkVariable<SessionPhase>(
        SessionPhase.Lobby,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    private readonly NetworkVariable<int> _setIndex = new NetworkVariable<int>(
        -1,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    private readonly NetworkVariable<int> _level = new NetworkVariable<int>(
        -1,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    private readonly NetworkVariable<bool> _isA = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private readonly NetworkVariable<bool> _isB1 = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private readonly NetworkVariable<bool> _isB2 = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    // The ladder's last rung: show "communication partner" in the participant's view.
    private readonly NetworkVariable<bool> _partner = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    // Why the last load happened. Written with _loadGeneration, declared before it.
    private readonly NetworkVariable<LevelLoadKind> _loadKind = new NetworkVariable<LevelLoadKind>(
        LevelLoadKind.Advance, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    // Bumped by every protocol start and level jump, even to the level already
    // showing (S1 at level 0, then S2, is still level 0). Declared LAST, so
    // when it arrives the set and level written with it have already landed.
    private readonly NetworkVariable<int> _loadGeneration = new NetworkVariable<int>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    // ── reads ─────────────────────────────────────────────────────────────

    public SessionPhase Phase => _phase.Value;
    public int LevelIndex => _level.Value;
    public bool IsA => _isA.Value;
    public bool IsB1 => _isB1.Value;
    public bool IsB2 => _isB2.Value;

    /// <summary>The "communication partner" display is up (InterventionLadder rung 4).</summary>
    public bool IsPartnerShown => _partner.Value;

    public LevelSet ActiveSet =>
        _setIndex.Value >= 0 && _setIndex.Value < availableSets.Length
            ? availableSets[_setIndex.Value]
            : null;

    /// <summary>The spec for the current level, if there is one.</summary>
    public bool TryGetCurrentSpec(out LevelSpec spec)
    {
        LevelSet set = ActiveSet;
        if (set == null)
        {
            spec = default;
            return false;
        }

        return set.TryGet(_level.Value, out spec);
    }

    /// <summary>True once the level index has run past the end of the set.</summary>
    public bool SetFinished => ActiveSet != null && _level.Value >= ActiveSet.Count;

    /// <summary>For the logger and the dashboard: "A", "A+B1", or "" for none.</summary>
    public string ConditionLabel
    {
        get
        {
            if (!_isA.Value && !_isB1.Value && !_isB2.Value) return "";

            string s = _isA.Value ? "A" : "";
            if (_isB1.Value) s = s.Length > 0 ? s + "+B1" : "B1";
            if (_isB2.Value) s = s.Length > 0 ? s + "+B2" : "B2";
            return s;
        }
    }

    // ── change announcements ──────────────────────────────────────────────
    // Fire on EVERY machine once the value has synced, so local effects run
    // on host and client alike without anyone sending a second Rpc.

    public event Action<SessionPhase, SessionPhase> PhaseChanged;
    public event Action<int, int> LevelChanged;

    /// <summary>
    /// A level must be (re)loaded: a protocol was started or a level chosen -
    /// raised even when the level index did not change. Every machine.
    /// </summary>
    public event Action<int, LevelLoadKind> LevelLoadRequested;
    public event Action ConditionsChanged;
    public event Action LevelSetChanged;
    public event Action<bool> PartnerChanged;

    // ── status (read only) ────────────────────────────────────────────────
    // The NetworkVariables above are private, so nothing would show in the
    // Inspector without these. Mirrored on change, not per frame.

    [Tooltip("Log every phase, level and condition change to the console. " +
             "Tagged [CubeQuest/State] - Meta's OpenXR layer logs its own " +
             "unrelated 'SessionStateChange' lines, so searching for the class " +
             "name finds theirs, not yours. Turn this off for real sessions.")]
    [SerializeField] private bool verboseLogging = true;

    [Header("Status (read only)")]
    [SerializeField] private SessionPhase debugPhase;
    [SerializeField] private int debugLevel = -1;
    [SerializeField] private string debugSet = "-";
    [SerializeField] private string debugConditions = "-";

    private void MirrorStatus()
    {
        debugPhase = _phase.Value;
        debugLevel = _level.Value;
        debugSet = ActiveSet != null ? ActiveSet.setName : "-";

        string c = ConditionLabel;
        debugConditions = string.IsNullOrEmpty(c) ? "none" : c;
    }

    // ── lifecycle ─────────────────────────────────────────────────────────

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Debug.LogWarning("[SessionState] A second instance exists.", this);
            return;
        }
        Instance = this;
    }

    public override void OnNetworkSpawn()
    {
        _phase.OnValueChanged += OnPhaseValueChanged;
        _level.OnValueChanged += OnLevelValueChanged;
        _setIndex.OnValueChanged += OnSetValueChanged;
        _isA.OnValueChanged += OnConditionValueChanged;
        _isB1.OnValueChanged += OnConditionValueChanged;
        _isB2.OnValueChanged += OnConditionValueChanged;
        _partner.OnValueChanged += OnPartnerValueChanged;
        _loadGeneration.OnValueChanged += OnLoadGenerationChanged;

        MirrorStatus();
    }

    public override void OnNetworkDespawn()
    {
        _phase.OnValueChanged -= OnPhaseValueChanged;
        _level.OnValueChanged -= OnLevelValueChanged;
        _setIndex.OnValueChanged -= OnSetValueChanged;
        _isA.OnValueChanged -= OnConditionValueChanged;
        _isB1.OnValueChanged -= OnConditionValueChanged;
        _isB2.OnValueChanged -= OnConditionValueChanged;
        _partner.OnValueChanged -= OnPartnerValueChanged;
        _loadGeneration.OnValueChanged -= OnLoadGenerationChanged;
    }

    // NetworkBehaviour declares OnDestroy as virtual, so this has to override
    // it and call through - hiding it would skip Netcode's own cleanup.
    public override void OnDestroy()
    {
        if (Instance == this) Instance = null;
        base.OnDestroy();
    }

    private void OnPhaseValueChanged(SessionPhase previous, SessionPhase current)
    {
        MirrorStatus();
        Say($"phase {previous} -> {current}");
        SessionLogger.Instance?.LogEvent("phase", current.ToString(), previous.ToString());
        PhaseChanged?.Invoke(previous, current);
    }

    private void OnLevelValueChanged(int previous, int current)
    {
        MirrorStatus();
        Say($"level {previous} -> {current}  (set {debugSet})");
        LevelChanged?.Invoke(previous, current);
    }

    private void OnLoadGenerationChanged(int previous, int current)
    {
        Say($"load {current} ({_loadKind.Value}): level {_level.Value} (set {debugSet})");
        LevelLoadRequested?.Invoke(_level.Value, _loadKind.Value);
    }

    private void OnSetValueChanged(int previous, int current)
    {
        MirrorStatus();
        Say($"protocol -> {debugSet}");
        LevelSetChanged?.Invoke();
    }

    private void OnConditionValueChanged(bool previous, bool current)
    {
        MirrorStatus();
        Say($"conditions -> {debugConditions}");
        ConditionsChanged?.Invoke();
    }

    private void OnPartnerValueChanged(bool previous, bool current)
    {
        Say($"communication partner -> {(current ? "shown" : "hidden")}");
        PartnerChanged?.Invoke(current);
    }

    private void Say(string message)
    {
        if (verboseLogging) CubeQuestDebug.Log($"[CubeQuest/State] {message}", this);
    }

    // ── writes ────────────────────────────────────────────────────────────
    // Each one: do it directly on the server, ask the server from a client.
    // Callers never branch on IsServer.

    public void SetPhase(SessionPhase phase)
    {
        if (IsServer) _phase.Value = phase;
        else SetPhaseRpc(phase);
    }

    [Rpc(SendTo.Server)]
    private void SetPhaseRpc(SessionPhase phase) => _phase.Value = phase;

    /// <summary>
    /// Go to a level. jump: the dashboard chose it - whatever is running is
    /// abandoned. Otherwise an advance after a correct placement.
    /// </summary>
    public void SetLevel(int index, bool jump = false)
    {
        if (IsServer) ApplyLevel(index, jump);
        else SetLevelRpc(index, jump);
    }

    [Rpc(SendTo.Server)]
    private void SetLevelRpc(int index, bool jump) => ApplyLevel(index, jump);

    private void ApplyLevel(int index, bool jump)
    {
        _level.Value = index;
        _loadKind.Value = jump ? LevelLoadKind.Jump : LevelLoadKind.Advance;
        _loadGeneration.Value++;
    }

    /// <summary>Load a protocol and start it at level 0.</summary>
    public void SetLevelSet(int setIndex)
    {
        if (setIndex < 0 || setIndex >= availableSets.Length)
        {
            Debug.LogWarning($"[SessionState] No LevelSet at index {setIndex}.", this);
            return;
        }

        if (IsServer) ApplyLevelSet(setIndex);
        else SetLevelSetRpc(setIndex);
    }

    [Rpc(SendTo.Server)]
    private void SetLevelSetRpc(int setIndex) => ApplyLevelSet(setIndex);

    private void ApplyLevelSet(int setIndex)
    {
        _setIndex.Value = setIndex;
        _level.Value = 0;
        _loadKind.Value = LevelLoadKind.ProtocolStart;
        _loadGeneration.Value++;
    }

    /// <summary>
    /// Find a protocol by the asset itself. This is the one to use - callers
    /// hold a LevelSet reference dragged in from the Inspector, so there is no
    /// string to mistype and no index to go stale when the array is reordered.
    /// Returns -1 if the asset is not in Available Sets.
    /// </summary>
    public int IndexOf(LevelSet set)
    {
        if (set == null) return -1;

        for (int i = 0; i < availableSets.Length; i++)
        {
            if (availableSets[i] == set) return i;
        }
        return -1;
    }

    /// <summary>By name, for anything that only has a string. Prefer IndexOf.</summary>
    public int IndexOfSet(string setName)
    {
        for (int i = 0; i < availableSets.Length; i++)
        {
            if (availableSets[i] != null && availableSets[i].setName == setName) return i;
        }
        return -1;
    }

    /// <summary>The LevelSet at this index in Available Sets, or null.</summary>
    public LevelSet SetAt(int index) =>
        index >= 0 && index < availableSets.Length ? availableSets[index] : null;

    /// <summary>
    /// Raised on every machine when a RandomGrab break starts (true: hide every
    /// cube) or ends (false: the target cube alone returns). CubeLetterFilter
    /// listens.
    /// </summary>
    public static event Action<bool> CubeBreakChanged;

    public void SetCubeBreak(bool onBreak)
    {
        if (IsSpawned) CubeBreakRpc(onBreak);
        else CubeBreakChanged?.Invoke(onBreak);
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void CubeBreakRpc(bool onBreak) => CubeBreakChanged?.Invoke(onBreak);

    /// <summary>
    /// Raised on every OTHER machine when the participant's machine has placed
    /// its camera rig in front of the shelves (ShelfPlacer): (rig position,
    /// rig rotation). The researcher's headset takes the same rig pose, so
    /// both share one world.
    /// </summary>
    public static event Action<Vector3, Quaternion> RigPoseShared;

    public void ShareRigPose(Vector3 position, Quaternion rotation)
    {
        if (IsSpawned) RigPoseRpc(position, rotation);
    }

    [Rpc(SendTo.NotMe)]
    private void RigPoseRpc(Vector3 position, Quaternion rotation) => RigPoseShared?.Invoke(position, rotation);

    // ── cues and tutorials, played on every machine ───────────────────────
    // Triggered once, by whichever machine decides; run on each machine
    // locally. Use CueAudio rather than BroadcastCue directly.

    public void BroadcastCue(CueKind kind, string key, int index) => PlayCueRpc(kind, key ?? "", index);

    [Rpc(SendTo.ClientsAndHost)]
    private void PlayCueRpc(CueKind kind, string key, int index) => CueAudio.Receive(kind, key, index);

    /// <summary>
    /// Raised on every machine when a tutorial is started (1-3). PhaseDirector
    /// runs the tutorial's timeline locally on each, so the participant sees
    /// and hears it - the dashboard that starts it is host-only.
    /// </summary>
    public static event Action<int> TutorialStartRequested;

    public void RequestTutorial(int number)
    {
        if (IsSpawned) PlayTutorialRpc(number);
        else TutorialStartRequested?.Invoke(number);
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void PlayTutorialRpc(int number) => TutorialStartRequested?.Invoke(number);

    public void SetConditions(bool a, bool b1, bool b2)
    {
        if (IsServer) ApplyConditions(a, b1, b2);
        else SetConditionsRpc(a, b1, b2);
    }

    [Rpc(SendTo.Server)]
    private void SetConditionsRpc(bool a, bool b1, bool b2) => ApplyConditions(a, b1, b2);

    private void ApplyConditions(bool a, bool b1, bool b2)
    {
        _isA.Value = a;
        _isB1.Value = b1;
        _isB2.Value = b2;
    }

    public void SetPartnerShown(bool shown)
    {
        if (IsServer) _partner.Value = shown;
        else SetPartnerShownRpc(shown);
    }

    [Rpc(SendTo.Server)]
    private void SetPartnerShownRpc(bool shown) => _partner.Value = shown;

    /// <summary>
    /// A client's engine event, written into the server's session CSV.
    /// Use EngineLog.Event rather than calling this directly.
    /// </summary>
    public void ForwardEventToServer(string eventName, string target, string detail, float value)
        => ForwardEventRpc(eventName, target ?? "", detail ?? "", value);

    [Rpc(SendTo.Server)]
    private void ForwardEventRpc(string eventName, string target, string detail, float value)
        => SessionLogger.Instance?.LogEvent(eventName, target, detail, value);

    // Convenience for the dashboard toggles. B1 and B2 are mutually exclusive.

    public void ToggleA() => SetConditions(!IsA, IsB1, IsB2);
    public void ToggleB1() => SetConditions(IsA, !IsB1, false);
    public void ToggleB2() => SetConditions(IsA, false, !IsB2);
}
/// <summary>Why a level is being loaded.</summary>
public enum LevelLoadKind : byte
{
    /// <summary>The next level, after a correct placement.</summary>
    Advance,
    /// <summary>The dashboard chose a level: abandon what was running.</summary>
    Jump,
    /// <summary>A protocol (S1/S2/S3, a tutorial's practice) started at level 0: abandon what was running.</summary>
    ProtocolStart
}
