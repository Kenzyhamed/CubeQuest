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

        if (_isShowing || timeInStage < thresholdSeconds) return;

        switch (stage)
        {
            case GuideStage.Cube:
                if (targetBlock != null)
                    ShowAt(targetBlock.transform.position, false, isB1, isB2);
                break;

            case GuideStage.Color:
                ShowAtOptional(DiskFor(spec.Color), true, isB1, isB2);
                break;

            case GuideStage.Shape:
                ShowAtOptional(PadFor(spec.Mesh), true, isB1, isB2);
                break;

            case GuideStage.Slot:
                if (slot != null) ShowAt(slot.position, false, isB1, isB2);
                break;

            case GuideStage.None:
            default:
                break;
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

    private void ShowAtOptional(Transform target, bool isAtColorOrShape, bool isB1, bool isB2)
    {
        if (target == null) return;
        ShowAt(target.position, isAtColorOrShape, isB1, isB2);
    }

    private void ShowAt(Vector3 position, bool isAtColorOrShape, bool isB1, bool isB2)
    {
        armGuide.Show(position, isAtColorOrShape, isB1, isB2);
        _isShowing = true;
    }

    private Transform DiskFor(string color)
    {
        switch (color)
        {
            case "red": return redDisk;
            case "green": return greenDisk;
            case "blue": return blueDisk;
            default: return null;
        }
    }

    private Transform PadFor(string mesh)
    {
        switch (mesh)
        {
            case "sphere": return sphereShape;
            case "cylinder": return cylinderShape;
            default: return null;   // "cube" and "none" have no pad to point at
        }
    }
}
