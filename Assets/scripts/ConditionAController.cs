using System.Collections;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Condition A: the visual manipulation. The colour slot pulses and the target
/// cube shakes once the participant has been idle in the same stage past the
/// threshold.
///
/// Visuals only. Audio is not part of this condition - it plays for everyone,
/// and lives in TaskAudioController. Nothing here touches SoundStateMachine.
///
/// The shake runs in bursts rather than continuously: a cube vibrating without
/// pause for fifteen seconds stops reading as a prompt and becomes background.
/// Set Shake Pause Seconds to 0 for continuous.
///
/// NOTE: TrialManager.StopAllCoroutines() does not reach these coroutines, they
/// belong to this component. That is why OnTrialStart and OnTrialEnd exist and
/// must be called.
/// </summary>
public class ConditionAController : MonoBehaviour
{
    [Header("References")]
    [Tooltip("The colour slot object that pulses on and off.")]
    public GameObject colorslot;

    [Header("Shake")]
    [Tooltip("Sideways travel in metres. 2 cm is visible without looking broken.")]
    [SerializeField] private float shakeStrength = 0.02f;

    [Tooltip("Oscillations per second, roughly. Higher reads as more urgent.")]
    [SerializeField] private float shakeSpeed = 60f;

    [Tooltip("How long each burst of shaking lasts.")]
    [SerializeField] private float shakeBurstSeconds = 0.5f;

    [Tooltip("Quiet gap between bursts. Set to 0 for continuous shaking.")]
    [SerializeField] private float shakePauseSeconds = 1f;

    [Tooltip("Degrees of twist at the extremes of the shake. 0 for pure sideways.")]
    [SerializeField] private float shakeTwistDegrees = 6f;

    [Header("Pulse")]
    [SerializeField] private float pulseOnSeconds = 0.2f;
    [SerializeField] private float pulseOffSeconds = 0.2f;

    private SnapToPoint _target;
    private bool _pulsing;
    private bool _shaking;

    // ── called by TrialManager ───────────────────────────────────────────────

    /// <summary>The block the shake should act on. Null is fine.</summary>
    public void SetTarget(SnapToPoint block)
    {
        if (_target != block) StopAll();
        _target = block;
    }

    public void OnTrialStart() => StopAll();

    public void OnTrialEnd() => StopAll();

    /// <summary>Called on the frame A is toggled on or off from the dashboard.</summary>
    public void OnConditionToggled(bool on)
    {
        if (!on) StopAll();
    }

    /// <summary>
    /// Called every frame while A is on. Starts the idle animation once the
    /// participant has been in the same stage, hands off, past the threshold.
    /// </summary>
    public void Tick(bool isGrabbed, float timeInStage, float thresholdSeconds)
    {
        bool shouldIdle = !isGrabbed && timeInStage >= thresholdSeconds;
        if (!shouldIdle || _pulsing || _shaking) return;

        _pulsing = true;
        _shaking = true;
        StartCoroutine(PulseLoop());
        StartCoroutine(ShakeLoop());
    }

    /// <summary>Stop both animations and put the block back how it was found.</summary>
    public void StopAll()
    {
        _pulsing = false;
        _shaking = false;
        StopAllCoroutines();

        if (colorslot != null) colorslot.SetActive(true);

        if (_target != null)
        {
            _target.isBeingControlled = false;
            Rigidbody rb = _target.GetComponent<Rigidbody>();
            if (rb != null) rb.useGravity = true;
        }
    }

    // ── animations ───────────────────────────────────────────────────────────

    private IEnumerator PulseLoop()
    {
        while (_pulsing)
        {
            if (colorslot == null) yield break;

            colorslot.SetActive(false);
            yield return new WaitForSeconds(pulseOffSeconds);
            colorslot.SetActive(true);
            yield return new WaitForSeconds(pulseOnSeconds);
        }
    }

    private IEnumerator ShakeLoop()
    {
        if (_target == null) yield break;

        // Only the machine that owns this block may drive its position -
        // otherwise NetworkTransform overwrites it on the non-owning machine.
        NetworkObject netObj = _target.GetComponent<NetworkObject>();
        if (netObj != null && !netObj.IsOwner) yield break;

        Rigidbody rb = _target.GetComponent<Rigidbody>();
        Quaternion homeRot = _target.transform.rotation;

        _target.isBeingControlled = true;
        if (rb != null)
        {
            rb.useGravity = false;
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
        }

        while (_shaking)
        {
            if (IsGrabbed()) break;

            // Read the home position each burst: assignedSlot can be reassigned
            // mid-trial on colour levels.
            Vector3 home = _target.assignedSlot != null
                ? _target.assignedSlot.position
                : _target.transform.position;

            for (float e = 0f; e < shakeBurstSeconds && _shaking; e += Time.deltaTime)
            {
                if (IsGrabbed()) { Settle(rb); yield break; }

                if (rb != null)
                {
                    rb.linearVelocity = Vector3.zero;
                    rb.angularVelocity = Vector3.zero;
                }

                float side = Mathf.Sin(e * shakeSpeed) * shakeStrength;
                _target.transform.position = home + _target.transform.right * side;

                if (shakeTwistDegrees > 0f)
                {
                    float twist = Mathf.Sin(e * shakeSpeed * 1.3f) * shakeTwistDegrees;
                    _target.transform.rotation = homeRot * Quaternion.Euler(0f, 0f, twist);
                }

                yield return null;
            }

            _target.transform.position = home;
            _target.transform.rotation = homeRot;

            for (float p = 0f; p < shakePauseSeconds && _shaking; p += Time.deltaTime)
            {
                if (IsGrabbed()) { Settle(rb); yield break; }
                yield return null;
            }
        }

        Settle(rb);
    }

    private bool IsGrabbed()
    {
        return _target != null &&
               _target._grabbable != null &&
               _target._grabbable.GrabPoints != null &&
               _target._grabbable.GrabPoints.Count > 0;
    }

    private void Settle(Rigidbody rb)
    {
        if (rb != null) rb.useGravity = true;
        if (_target == null) return;

        _target.isBeingControlled = false;
        if (_target.assignedSlot != null)
            _target.transform.position = _target.assignedSlot.position;
    }
}
