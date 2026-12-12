using TMPro;
using UnityEngine;

/// <summary>
/// Shows "communication partner" in the participant's view while
/// CQSessionState.IsPartnerShown - InterventionLadder's last rung.
///
/// Presenter only: follows the synced flag, decides nothing. Shown on the
/// participant's machine only (ParticipantMachine), since that is the view
/// the spec puts it in. Polled every frame, because who the participant is
/// can change when a client connects or leaves.
///
/// Assign your own panel to `display` to style it. Left blank, a plain
/// head-locked text is created in front of the main camera. If the scene has
/// no PartnerDisplay at all, one is created at load.
/// </summary>
public class PartnerDisplay : MonoBehaviour
{
    [Tooltip("Your own panel to show. Blank = a head-locked text is created.")]
    [SerializeField] GameObject display;

    [SerializeField] string message = "communication partner";

    [Tooltip("Show the \"communication partner\" text. Off: nothing is shown; the state is still logged and its signal still plays.")]
    [SerializeField] bool showText = false;

    [Tooltip("Distance in front of the eyes, metres, for the created text.")]
    [SerializeField] float distance = 0.8f;

    [SerializeField] ParticipantMachine.Mode showOn = ParticipantMachine.Mode.Auto;

    public enum SignalOn { Everyone, ResearcherOnly, ParticipantOnly }

    [Header("signal")]
    [Tooltip("Played once each time the session enters the communication partner state - " +
             "the cue for the partner to step in. Blank = no sound.")]
    [SerializeField] AudioClip partnerSignal;

    [Tooltip("Which headsets play the signal. Single player: the one headset always does.")]
    [SerializeField] SignalOn signalOn = SignalOn.Everyone;

    bool _shown;
    bool _wasPartner;
    bool _signalDue;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void EnsureExists()
    {
        if (FindFirstObjectByType<PartnerDisplay>(FindObjectsInactive.Include) == null)
            new GameObject("PartnerDisplay (auto)").AddComponent<PartnerDisplay>();
    }

    void Update()
    {
        CQSessionState state = CQSessionState.Instance;

        // The signal: once, on the edge into the partner state, on each
        // machine from the synced flag (nothing extra crosses the network).
        bool partner = state != null && state.IsPartnerShown;
        // It waits for whatever is being said to finish - a state switch never
        // cuts speech - then plays.
        if (partner && !_wasPartner) _signalDue = true;
        if (!partner) _signalDue = false;
        if (_signalDue && !CueAudio.Busy) { _signalDue = false; PlaySignal(); }
        // Left the partner state: its signal halts, even mid-clip.
        if (!partner && _wasPartner) CueAudio.StopIfPlaying(partnerSignal);
        _wasPartner = partner;

        bool want = showText && partner && ParticipantMachine.IsThisOne(showOn);
        if (want == _shown) return;

        _shown = want;
        if (want && display == null) display = CreateDefault();
        if (display != null) display.SetActive(want);
        CubeQuestDebug.Log($"[CubeQuest/Partner] {(want ? "shown" : "hidden")}", this);
    }

    void PlaySignal()
    {
        if (partnerSignal == null)
        {
            Debug.LogWarning("[CubeQuest/Partner] communication partner - no Partner Signal clip assigned on PartnerDisplay.", this);
            return;
        }

        bool participantHere = ParticipantMachine.IsThisOne();
        bool alone = SoloSessionRunner.HidesResearcherUI || participantHere && !Networked2Players();
        bool play = alone || signalOn == SignalOn.Everyone ||
                    (signalOn == SignalOn.ResearcherOnly && !participantHere) ||
                    (signalOn == SignalOn.ParticipantOnly && participantHere);
        if (!play) return;

        // The channel is free by now; played as feedback so progress does not cut it.
        CueAudio.Interrupt(partnerSignal);
        CubeQuestDebug.Log($"[CubeQuest/Partner] signal played - {partnerSignal.name}", this);
        if (ParticipantMachine.IsThisOne())
            SessionLogger.Instance?.LogEvent("partner_signal", partnerSignal.name, signalOn.ToString());
    }

    static bool Networked2Players()
    {
        Unity.Netcode.NetworkManager nm = Unity.Netcode.NetworkManager.Singleton;
        return nm != null && nm.IsListening && (!nm.IsServer || nm.ConnectedClientsIds.Count > 1);
    }

    void OnDisable()
    {
        if (display != null) display.SetActive(false);
        _shown = false;
    }

    GameObject CreateDefault()
    {
        Camera cam = Camera.main;
        if (cam == null)
        {
            Debug.LogWarning("[CubeQuest/Partner] No main camera to attach the display to.", this);
            return null;
        }

        var go = new GameObject("CommunicationPartnerText");
        go.transform.SetParent(cam.transform, false);
        go.transform.localPosition = new Vector3(0f, 0f, distance);
        go.transform.localRotation = Quaternion.identity;

        TextMeshPro tmp = go.AddComponent<TextMeshPro>();
        tmp.text = message;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.color = Color.white;
        tmp.rectTransform.sizeDelta = new Vector2(0.5f, 0.15f);
        tmp.enableAutoSizing = true;
        tmp.fontSizeMin = 0.05f;
        tmp.fontSizeMax = 1f;
        tmp.outlineWidth = 0.2f;
        tmp.outlineColor = Color.black;

        go.SetActive(false);
        return go;
    }
}
