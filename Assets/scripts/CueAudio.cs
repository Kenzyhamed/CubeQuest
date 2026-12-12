using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>What a networked cue refers to. Clips cannot cross the network; these name them.</summary>
public enum CueKind : byte
{
    TargetPrompt,      // PromptPool slot          key = goal TargetId, index = slot 0-5
    NotLookingPrompt,  // ProgressGate's bank    index = clip
    BreakClip,         // InterventionLadder's RandomGrab break clip
    CutSpeech,         // progress: stop the prompt being spoken (never feedback)
    HoverPrompt,       // HoverPrompts bank      key = goal TargetId (its kind), index = clip
    SilenceSpeech,     // state switch: stop the previous state's audio   index bit 1 = feedback too, bit 2 = suspend (NotLooking / break)
    ActionCut,         // grab, release or hit: stops a protected clip too (not other feedback)
    ResumeProtected    // back from NotLooking / a break: replay the protected clip that was cut
}

/// <summary>
/// The one speech channel (spec 3b, "One sound at a time"). Every spoken clip
/// goes through here, on one 2D AudioSource per machine:
///
///   TryPlay(clip)        plays only when nothing is playing and 0.5 s have
///                        passed since the last clip ended; otherwise it does
///                        nothing and returns false. Dropped, never queued.
///   TryPlaySequence      the same, for clips that belong together (none at
///                        present) - one claim, with
///                        the gap between them.
///   Interrupt(clip)      task feedback: stops whatever is playing and plays.
///   progress cut         a satisfied requirement stops a prompt mid-sentence
///                        (InterventionLadder sends it); feedback is never cut.
///
/// Per-response cooldown: the start of a prompt cycle and the
/// break each speak at most once per ResponseCooldownSeconds, so a flickering
/// concern cannot re-trigger the same response. NotLooking has no cooldown:
/// ProgressGate repeats its clip on a fixed schedule while the hand is shown,
/// and that schedule survives glances back, so flicker cannot speed it up.
///
/// Networked cues are decided once, on whichever machine triggers them, and
/// played on EVERY machine via CQSessionState's Rpc(SendTo.ClientsAndHost).
/// The sender checks its own channel first, so a cue it would drop is never
/// sent (nor logged, nor counted against no-repeat or the cooldown). The
/// sender picks the clip, so both machines play the same one. Offline, cues
/// just play locally. All of SpeechGate's decisions are per machine.
/// </summary>
public class CueAudio : MonoBehaviour
{
    static CueAudio _instance;
    AudioSource _source;
    Coroutine _sequence;

    static readonly SpeechGate Gate = new SpeechGate();

    /// <summary>Same response, same speech, at most this often.</summary>
    public static float ResponseCooldownSeconds
    {
        get => Gate.CooldownSeconds;
        set => Gate.CooldownSeconds = value;
    }

    /// <summary>Silence required after a clip ends before the next may start.</summary>
    public static float GapSeconds
    {
        get => Gate.GapSeconds;
        set => Gate.GapSeconds = value;
    }

    // Last clip index per bank, on the sending machine.
    static readonly Dictionary<string, int> _last = new Dictionary<string, int>();
    const string NotLookingBank = "<not looking>";

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void EnsureExists() => _ = Instance;

    static CueAudio Instance
    {
        get
        {
            if (_instance == null)
            {
                _instance = FindFirstObjectByType<CueAudio>();
                if (_instance == null) _instance = new GameObject("CueAudio (auto)").AddComponent<CueAudio>();
            }
            return _instance;
        }
    }

    void Awake()
    {
        _source = GetComponent<AudioSource>();
        if (_source == null) _source = gameObject.AddComponent<AudioSource>();
        _source.playOnAwake = false;
        _source.spatialBlend = 0f;   // 2D: heard the same wherever the head is
    }

    // ── the channel, this machine ─────────────────────────────────────────

    /// <summary>Playing, or inside the gap after the last clip.</summary>
    public static bool Busy => Gate.Busy(Time.time);

    /// <summary>
    /// The single entry point for spoken clips. Plays when the channel is free;
    /// otherwise does nothing and returns false.
    /// </summary>
    public static bool TryPlay(AudioClip clip)
    {
        if (clip == null || !Gate.TryStart(Time.time, clip.length)) return false;
        Instance.StartLocal(clip);
        return true;
    }

    /// <summary>
    /// Clips that belong together, as one claim on the channel: each plays
    /// after the previous one ends and the gap passes. Nulls are skipped.
    /// False - nothing plays - when the channel is busy.
    /// </summary>
    public static bool TryPlaySequence(params AudioClip[] clips)
    {
        var list = new List<AudioClip>();
        foreach (AudioClip c in clips) if (c != null) list.Add(c);
        if (list.Count == 0) return false;

        float total = 0f;
        for (int i = 0; i < list.Count; i++) total += list[i].length + (i > 0 ? Gate.GapSeconds : 0f);
        if (!Gate.TryStart(Time.time, total)) return false;

        Instance.StopLocal();
        Instance._sequence = Instance.StartCoroutine(Instance.SequenceRoutine(list));
        return true;
    }

    /// <summary>Task feedback: stops whatever is playing and plays this.</summary>
    public static void Interrupt(AudioClip clip) => InterruptLocal(clip, feedback: true);

    static void InterruptLocal(AudioClip clip, bool feedback)
    {
        if (clip == null) return;
        Gate.Interrupt(Time.time, clip.length, feedback);
        Instance.StopLocal();
        Instance.StartLocal(clip);
    }

    /// <summary>
    /// Everything off on THIS machine, feedback included, and the channel free:
    /// what was running has been abandoned (PhaseDirector.AbandonEverything).
    /// </summary>
    public static void StopAllLocal()
    {
        if (Instance == null) return;
        Gate.Interrupt(Time.time, 0f, false);
        Instance.StopLocal();
        _protected = null;
        _pending = null;
    }

    static void CutLocal()
    {
        _pending = null;
        // The required action ends a protected clip too (it is feedback, so
        // Gate.Cut alone would leave it) - unless that same action just started it.
        if (ProtectedPlaying)
        {
            // (The grace is for the milestone clips, started BY the action. The
            // level instruction has none: the action cuts it at once.)
            if (_protectedFeedback && Time.time - _protectedStarted < ActionGraceSeconds) return;
            string name = _protected.name;
            _protected = null;
            Gate.Silence(Time.time, includeFeedback: true);
            Instance.StopLocal();
            CubeQuestDebug.Log($"[CubeQuest/Audio] {name} cut - the required action was performed");
            return;
        }
        if (Gate.Cut(Time.time))
        {
            Instance.StopLocal();
            CubeQuestDebug.Log("[CubeQuest/Audio] speech cut - a requirement was satisfied");
        }
    }

    void StartLocal(AudioClip clip)
    {
        _current = clip;
        _source.PlayOneShot(clip);
    }

    // The single clip last started on this machine (sequences not included).
    static AudioClip _current;

    /// <summary>
    /// This machine only: stop `clip` if it is the one still playing, feedback
    /// or not, and free the channel - its state has ended (the
    /// communication-partner signal when the partner state switches off).
    /// </summary>
    public static void StopIfPlaying(AudioClip clip)
    {
        if (Instance == null || clip == null || _current != clip || !Gate.Speaking(Time.time)) return;
        Gate.Silence(Time.time, includeFeedback: true);
        Instance.StopLocal();
        _current = null;
        CubeQuestDebug.Log($"[CubeQuest/Audio] {clip.name} stopped - its state ended");
    }

    void StopLocal()
    {
        if (_sequence != null) { StopCoroutine(_sequence); _sequence = null; }
        _source.Stop();
    }

    IEnumerator SequenceRoutine(List<AudioClip> clips)
    {
        for (int i = 0; i < clips.Count; i++)
        {
            if (i > 0) yield return new WaitForSeconds(Gate.GapSeconds);
            _source.PlayOneShot(clips[i]);
            yield return new WaitForSeconds(clips[i].length);
        }
        _sequence = null;
    }

    // ── senders: decided here, played on every machine ────────────────────

    /// <summary>
    /// Progress: stop the prompt being spoken, on every machine. Feedback,
    /// which is the response to that progress, is never cut.
    /// </summary>
    public static void CutSpeech()
    {
        CQSessionState state = CQSessionState.Instance;
        if (state != null && state.IsSpawned) state.BroadcastCue(CueKind.CutSpeech, "", 0);
        else CutLocal();
    }

    /// <summary>
    /// A state switch (InterventionLadder): the previous state's audio stops,
    /// on every machine, and the channel is free at once. Feedback survives
    /// unless includeFeedback (leaving the break silences its clip).
    ///
    /// A protected clip (the level instruction, the first-grab / colour /
    /// shape clips) is NOT silenced by an ordinary switch - Hover, a concern
    /// or rung change - and plays to the end. suspend (NotLooking, the random
    /// grab break) does cut it, and ResumeProtected says it again once the
    /// participant is back in any other state.
    /// </summary>
    public static void SilenceForStateChange(bool includeFeedback, bool suspend = false)
    {
        int flags = (includeFeedback ? 1 : 0) | (suspend ? 2 : 0);
        CQSessionState state = CQSessionState.Instance;
        if (state != null && state.IsSpawned) state.BroadcastCue(CueKind.SilenceSpeech, "", flags);
        else SilenceLocal(includeFeedback, suspend);
    }

    static void SilenceLocal(bool includeFeedback, bool suspend)
    {
        if (Instance == null) return;
        if (ProtectedPlaying)
        {
            if (suspend) SuspendProtected("state changed");
            else CubeQuestDebug.Log($"[CubeQuest/Audio] {_protected.name} kept playing - protected through a state change");
            return;
        }
        if (Gate.Silence(Time.time, includeFeedback))
        {
            Instance.StopLocal();
            CubeQuestDebug.Log("[CubeQuest/Audio] speech silenced - state changed");
        }
    }

    // ── protected clips ───────────────────────────────────────────────────
    // In a trial, the level instruction and the first clip after the grab,
    // the colour change and the shape change finish even through a hover or
    // other switch. Only an action (grab, release, hit, a requirement met)
    // cuts them for good. NotLooking or a break cuts them, and they are said
    // again from the start when the participant returns to any other state.

    static AudioClip _protected;
    static bool _protectedFeedback;
    static float _protectedStarted, _protectedEnds;
    static AudioClip _pending;
    static bool _pendingFeedback;

    // An action this soon after a protected clip starts does not cut it: the
    // first-grab clip is started BY the grab, which arrives a frame later.
    const float ActionGraceSeconds = 0.75f;

    public static bool ProtectedPlaying => _protected != null && Time.time < _protectedEnds;

    /// <summary>A clip cut by NotLooking / a break, waiting to be said again.</summary>
    public static bool ProtectedPending => _pending != null;

    static void Protect(AudioClip clip, bool feedback)
    {
        _protected = clip;
        _protectedFeedback = feedback;
        _protectedStarted = Time.time;
        _protectedEnds = Time.time + clip.length;
        _pending = null;
    }

    /// <summary>TryPlay, and protect the clip (the level instruction).</summary>
    public static bool TryPlayProtected(AudioClip clip)
    {
        if (!TryPlay(clip)) return false;
        Protect(clip, feedback: false);
        return true;
    }

    /// <summary>Interrupt, and protect the clip (first grab / colour / shape).</summary>
    public static void InterruptProtected(AudioClip clip)
    {
        if (clip == null) return;
        Interrupt(clip);
        Protect(clip, feedback: true);
    }

    static void SuspendProtected(string why)
    {
        _pending = _protected;
        _pendingFeedback = _protectedFeedback;
        _protected = null;
        Gate.Silence(Time.time, includeFeedback: true);
        Instance.StopLocal();
        CubeQuestDebug.Log($"[CubeQuest/Audio] {_pending.name} cut - {why}; replayed on return");
    }

    /// <summary>
    /// The participant grabbed, released or hit something: a protected clip
    /// stops (other feedback is left alone) and nothing waits to be replayed.
    /// </summary>
    public static void CutForAction(string what)
    {
        CQSessionState state = CQSessionState.Instance;
        if (state != null && state.IsSpawned) state.BroadcastCue(CueKind.ActionCut, what ?? "", 0);
        else ActionCutLocal(what);
    }

    static void ActionCutLocal(string what)
    {
        if (Instance == null) return;
        _pending = null;
        if (what == "forget") return;   // trial over: drop the replay, leave what plays
        if (!ProtectedPlaying || Time.time - _protectedStarted < ActionGraceSeconds) return;
        string name = _protected.name;
        _protected = null;
        Gate.Silence(Time.time, includeFeedback: true);
        Instance.StopLocal();
        CubeQuestDebug.Log($"[CubeQuest/Audio] {name} cut - action ({what})");
    }

    /// <summary>
    /// Back from NotLooking / a break: the protected clip that was cut is said
    /// again from the start, taking the channel. Nothing pending: nothing.
    /// </summary>
    public static void ResumeProtected()
    {
        CQSessionState state = CQSessionState.Instance;
        if (state != null && state.IsSpawned) state.BroadcastCue(CueKind.ResumeProtected, "", 0);
        else ResumeProtectedLocal();
    }

    static void ResumeProtectedLocal()
    {
        if (Instance == null || _pending == null) return;
        AudioClip clip = _pending;
        bool feedback = _pendingFeedback;
        _pending = null;
        InterruptLocal(clip, feedback);
        Protect(clip, feedback);
        CubeQuestDebug.Log($"[CubeQuest/Audio] {clip.name} replayed - back from NotLooking / a break");
    }

    /// <summary>
    /// A Hover / NoIntentionalInitiation prompt for this goal (spec 3b). The
    /// pool: the object's specific clips, plus its kind's Generalization A
    /// pair while A is on, plus its B1 clip at the B1 stage or its B2 clip at
    /// the B2 stage (never both). With onlyTier set - a rung has just started -
    /// the pick is from that tier alone, so its clip plays first.
    ///
    /// startsCycle: this is the first prompt of a new inactivity spell, and so
    /// subject to the response cooldown. Repeats within a running cycle and
    /// rung-start clips are already spaced and are not.
    ///
    /// Never the same clip twice in a row, across every goal. False if nothing
    /// played - pool empty, channel busy or cooling down; clip is what played.
    /// </summary>
    public static bool PlayTargetPrompt(HoverTarget target, bool conditionA, bool conditionB1, bool conditionB2,
                                        PromptPool.Tier? onlyTier, bool startsCycle, out AudioClip clip)
    {
        clip = null;
        if (target == null) return false;
        string response = startsCycle ? "TargetPrompt" : null;
        if (!SenderMayPlay(CueKind.TargetPrompt, response)) return false;

        string bankKey = target.TargetId;

        // The slot holding the last clip played, if this goal's pool has it.
        System.Func<PromptPool.Tier, int> countOf = t => PromptBank(target, t)?.Length ?? 0;
        int last = -1;
        if (_lastPromptClip != null)
            foreach (PromptPool.Tier t in (PromptPool.Tier[])System.Enum.GetValues(typeof(PromptPool.Tier)))
            {
                int i = System.Array.IndexOf(PromptBank(target, t) ?? new AudioClip[0], _lastPromptClip);
                if (i >= 0) { last = PromptPool.Encode(t, i); break; }
            }

        System.Func<int, bool> hasClip = s => PromptClip(target, s) != null;
        int slot = onlyTier.HasValue
            ? PromptPool.PickFromTier(onlyTier.Value, countOf, hasClip, last, n => Random.Range(0, n))
            : PromptPool.Pick(countOf, hasClip, conditionA, conditionB1, conditionB2, last, n => Random.Range(0, n));
        if (slot < 0)
        {
            Debug.LogWarning($"[CubeQuest/Audio] '{bankKey}' is the goal but " +
                             (onlyTier.HasValue ? $"its kind has no {onlyTier.Value} clip" :
                              $"its prompt pool is empty (A {(conditionA ? "on" : "off")}, " +
                              $"B1 {(conditionB1 ? "on" : "off")}, B2 {(conditionB2 ? "on" : "off")})") +
                             " - check its TargetPrompts and GeneralizationPrompts.", target);
            return false;
        }
        clip = PromptClip(target, slot);
        _lastPromptClip = clip;
        // Every prompt refreshes the cooldown, so a cycle that stops and
        // restarts within 10 s of its last clip does not speak straight away.
        Gate.MarkResponse("TargetPrompt", Time.time);
        Send(CueKind.TargetPrompt, bankKey, slot, null, checkedAlready: true);
        return true;
    }

    // The last prompt clip played from this machine, whatever goal it was for.
    static AudioClip _lastPromptClip;

    /// <summary>
    /// A Hover prompt (spec 3b): from HoverPrompts, for the kind of the current
    /// goal - the action that goal needs. Random, never the clip played last;
    /// same busy check and cooldown as the goal prompts (it is the same cycle).
    /// False if nothing played - bank empty, channel busy or cooling down.
    /// </summary>
    public static bool PlayHoverPrompt(HoverTarget goal, bool startsCycle, out AudioClip clip)
    {
        clip = null;
        if (goal == null) return false;
        AudioClip[] bank = HoverPrompts.Instance != null ? HoverPrompts.Instance.For(goal.Kind) : null;
        if (bank == null) return false;

        int last = _lastPromptClip != null ? System.Array.IndexOf(bank, _lastPromptClip) : -1;
        int index = NoRepeatPicker.Pick(bank.Length, i => bank[i] != null, last, n => Random.Range(0, n));
        if (index < 0) return false;
        if (!SenderMayPlay(CueKind.HoverPrompt, startsCycle ? "TargetPrompt" : null)) return false;

        clip = bank[index];
        _lastPromptClip = clip;
        Gate.MarkResponse("TargetPrompt", Time.time);
        Send(CueKind.HoverPrompt, goal.TargetId, index, null, checkedAlready: true);
        return true;
    }

    /// <summary>The bank behind a tier for this goal (generalization tiers fall back to the Default's).</summary>
    public static AudioClip[] PromptBank(HoverTarget target, PromptPool.Tier tier)
    {
        if (target == null) return null;
        if (tier == PromptPool.Tier.Specific)
        {
            TargetPrompts own = TargetPrompts.On(target.transform);
            return own != null ? own.specific : null;
        }
        GeneralizationPrompts shared = GeneralizationPrompts.Instance;
        return shared != null ? shared.BankFor(target.Kind, tier) : null;
    }

    /// <summary>The clip in a goal's PromptPool slot, or null.</summary>
    public static AudioClip PromptClip(HoverTarget target, int slot)
    {
        if (target == null || !PromptPool.IsValid(slot)) return null;
        return ClipAt(PromptBank(target, PromptPool.TierOf(slot)), PromptPool.IndexInTier(slot));
    }

    /// <summary>
    /// The RandomGrab break clip, on every machine. It takes over: a prompt
    /// still playing is stopped (Receive interrupts) rather than the break
    /// clip being dropped. Cooled down like any response.
    /// </summary>
    public static void PlayBreakClip()
    {
        if (Gate.CoolingDown("Break", Time.time))
        {
            CubeQuestDebug.Log("[CubeQuest/Audio] BreakClip dropped - Break cooling down");
            return;
        }
        Send(CueKind.BreakClip, "", 0, "Break", checkedAlready: true);
    }

    /// <summary>
    /// One of the NotLooking clips, alongside the pointing hand. ProgressGate
    /// repeats it every few seconds after the previous one ends, for as long as
    /// the hand is shown - that schedule, not a cooldown, is what stops a
    /// flickering look-away from speaking faster. Dropped when the channel is
    /// busy. False if nothing played; clip is what played.
    /// </summary>
    public static bool PlayNotLookingPrompt(AudioClip[] bank, out AudioClip clip)
    {
        clip = null;
        if (!SenderMayPlay(CueKind.NotLookingPrompt, null)) return false;

        int index = PickFrom(bank, NotLookingBank);
        if (index < 0)
        {
            Debug.LogWarning("[CubeQuest/Audio] NotLooking has no prompt clips (ProgressGate).");
            return false;
        }
        if (!Send(CueKind.NotLookingPrompt, "", index, null, checkedAlready: true)) return false;
        clip = bank[index];
        return true;
    }

    static int PickFrom(AudioClip[] bank, string bankKey)
    {
        if (bank == null) return -1;
        int last = _last.TryGetValue(bankKey, out int l) ? l : -1;
        int index = NoRepeatPicker.Pick(bank.Length, i => bank[i] != null, last, n => Random.Range(0, n));
        if (index >= 0) _last[bankKey] = index;
        return index;
    }

    // The sender's own channel decides: a cue it would drop is not sent.
    static bool SenderMayPlay(CueKind kind, string response)
    {
        float now = Time.time;
        if (response != null && Gate.CoolingDown(response, now))
        {
            CubeQuestDebug.Log($"[CubeQuest/Audio] {kind} dropped - {response} cooling down");
            return false;
        }
        if (Gate.Busy(now))
        {
            CubeQuestDebug.Log($"[CubeQuest/Audio] {kind} dropped - something is already playing");
            return false;
        }
        return true;
    }

    static bool Send(CueKind kind, string key, int index, string response, bool checkedAlready = false)
    {
        // Communication partner: the partner has taken over - no prompts, hover
        // or NotLooking clips (the one-off partner signal is not sent from here).
        CQSessionState session = CQSessionState.Instance;
        if (session != null && session.IsPartnerShown &&
            (kind == CueKind.TargetPrompt || kind == CueKind.HoverPrompt || kind == CueKind.NotLookingPrompt))
        {
            CubeQuestDebug.Log($"[CubeQuest/Audio] {kind} dropped - communication partner");
            return false;
        }
        if (!checkedAlready && !SenderMayPlay(kind, response)) return false;

        AudioClip clip = Resolve(kind, key, index);
        if (clip == null)
        {
            Debug.LogWarning($"[CubeQuest/Audio] Cue {kind} '{key}' #{index} has no clip.");
            return false;
        }
        if (response != null) Gate.MarkResponse(response, Time.time);

        EngineLog.Event("audio_cue", kind == CueKind.TargetPrompt || kind == CueKind.HoverPrompt ? key : kind.ToString(), clip.name, index);

        CQSessionState state = CQSessionState.Instance;
        if (state != null && state.IsSpawned) state.BroadcastCue(kind, key, index);
        else Receive(kind, key, index);
        return true;
    }

    // ── receiver: runs on every machine ───────────────────────────────────

    public static void Receive(CueKind kind, string key, int index)
    {
        if (kind == CueKind.CutSpeech) { CutLocal(); return; }
        if (kind == CueKind.SilenceSpeech) { SilenceLocal((index & 1) != 0, (index & 2) != 0); return; }
        if (kind == CueKind.ActionCut) { ActionCutLocal(key); return; }
        if (kind == CueKind.ResumeProtected) { ResumeProtectedLocal(); return; }

        AudioClip clip = Resolve(kind, key, index);
        if (clip == null)
        {
            Debug.LogWarning($"[CubeQuest/Audio] Cue {kind} '{key}' #{index} has no clip on this machine.");
            return;
        }

        if (kind == CueKind.BreakClip)
        {
            // The break takes over whatever prompt is playing; a protected
            // clip it stops is said again when the break ends.
            if (ProtectedPlaying) SuspendProtected("random grab break");
            InterruptLocal(clip, feedback: true);
            CubeQuestDebug.Log($"[CubeQuest/Audio] {kind} - {clip.name} (interrupting)");
            return;
        }

        if (!TryPlay(clip))
        {
            // The sender found the channel free; this machine may be a few
            // frames behind. Dropped here too, never queued.
            CubeQuestDebug.Log($"[CubeQuest/Audio] {kind} {clip.name} dropped on this machine - busy");
            return;
        }
        CubeQuestDebug.Log($"[CubeQuest/Audio] {kind} {(key.Length > 0 ? key + " " : "")}- {clip.name}");
    }

    static AudioClip Resolve(CueKind kind, string key, int index)
    {
        switch (kind)
        {
            case CueKind.TargetPrompt:
                HoverTarget target = HoverTarget.Find(key);
                return PromptClip(target, index);

            case CueKind.NotLookingPrompt:
                ProgressGate gate = FindFirstObjectByType<ProgressGate>();
                return gate != null ? ClipAt(gate.NotLookingPrompts, index) : null;

            case CueKind.HoverPrompt:
                HoverTarget hovered = HoverTarget.Find(key);
                AudioClip[] hoverBank = hovered != null && HoverPrompts.Instance != null
                    ? HoverPrompts.Instance.For(hovered.Kind) : null;
                return ClipAt(hoverBank, index);

            case CueKind.BreakClip:
                InterventionLadder ladder = FindFirstObjectByType<InterventionLadder>();
                return ladder != null ? ladder.BreakClip : null;

            default:
                return null;
        }
    }

    static AudioClip ClipAt(AudioClip[] bank, int index) =>
        bank != null && index >= 0 && index < bank.Length ? bank[index] : null;
}
