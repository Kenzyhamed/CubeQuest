using UnityEngine;

/// <summary>
/// Conditions B1 and B2: the arm guide. Owns the targets it can point at and
/// picks the one the current stage calls for.
///
/// A presenter. The stage is resolved by TrialRunner, which knows nothing about
/// disks, shape pads or hand poses. Everything B1/B2 does lives here, so the
/// guide can be retargeted or restyled without touching trial logic.
///
/// B1 and B2 differ only in the hand pose, which ArmGuideCubeToItsSlot handles.
/// This component treats them identically.
/// </summary>
public class ConditionBController : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private CQSessionState state;
    [SerializeField] private ArmGuideCubeToItsSlot armGuide;

    [Tooltip("The task slot. The Slot stage points here.")]
    [SerializeField] private Transform slot;

    [Header("Colour disks")]
    [SerializeField] private Transform redDisk;
    [SerializeField] private Transform greenDisk;
    [SerializeField] private Transform blueDisk;

    [Header("Shape pads")]
    [SerializeField] private Transform sphereShape;
    [SerializeField] private Transform cylinderShape;

    private bool _isShowing;

    private void OnEnable()
    {
        if (state == null) state = CQSessionState.Instance;
    }

    // Disabled while showing: hide, so nothing is left on screen or latched.
    private void OnDisable() => Hide();

    /// <summary>
    /// Called every frame by TrialRunner. Shows the guide once the participant
    /// has been in the same stage past the threshold, and hides it the moment
    /// both B toggles go off.
    /// </summary>
    public void Tick(GuideStage stage, LevelSpec spec, SnapToPoint targetBlock,
                     float timeInStage, float thresholdSeconds)
    {
        if (state == null || armGuide == null) return;

        bool isB1 = state.IsB1;
        bool isB2 = state.IsB2;

        if (!isB1 && !isB2)
        {
            if (_isShowing) Hide();
            return;
        }

        // The guide can be hidden behind our back (its object disabled and
        // re-enabled). Trust it over our own flag, or it is never shown again.
        if (_isShowing && !armGuide.IsShowing) _isShowing = false;

        if (_isShowing || timeInStage < thresholdSeconds) return;

        Transform target = TargetFor(stage, spec, targetBlock);
        if (target == null) return;

        bool atColorOrShape = stage == GuideStage.Color || stage == GuideStage.Shape;
        ShowAt(target.position, atColorOrShape, isB1, isB2);
    }

    /// <summary>
    /// The object the given stage calls for: the target cube, the wanted disk,
    /// the wanted pad, or the slot. Null for None, or when not assigned.
    /// Shared with Condition A, so A pulses exactly what B points at.
    /// </summary>
    public Transform TargetFor(GuideStage stage, LevelSpec spec, SnapToPoint targetBlock)
    {
        switch (stage)
        {
            case GuideStage.Cube: return targetBlock != null ? targetBlock.transform : null;
            case GuideStage.Color: return DiskFor(spec.Color);
            case GuideStage.Shape: return PadFor(spec.Mesh);
            case GuideStage.Slot: return slot;
            default: return null;
        }
    }

    /// <summary>
    /// Hide and allow it to be shown again. Called on stage changes, trial
    /// boundaries, and whenever the B toggles flip.
    ///
    /// This is the only place "is the guide showing" is tracked. It used to be
    /// held here AND inside ArmGuideCubeToItsSlot, which is how they could
    /// disagree.
    /// </summary>
    public void Hide()
    {
        _isShowing = false;
        if (armGuide != null) armGuide.Hide();
    }

    private void ShowAt(Vector3 position, bool isAtColorOrShape, bool isB1, bool isB2)
    {
        armGuide.Show(position, isAtColorOrShape, isB1, isB2);
        _isShowing = true;
    }

    // Public as reads for TrialRunner.CurrentGoal. The disks and pads are in
    // the scene in every condition; B only guides the participant to them.
    // Null means "no disk for this colour" (grey) or not assigned.

    public Transform DiskFor(string color)
    {
        switch (color)
        {
            case "red": return redDisk;
            case "green": return greenDisk;
            case "blue": return blueDisk;
            default: return null;
        }
    }

    public Transform PadFor(string mesh)
    {
        switch (mesh)
        {
            case "sphere": return sphereShape;
            case "cylinder": return cylinderShape;
            default: return null;   // "cube" and "none" have no pad to point at
        }
    }
}
