using System;

/// <summary>
/// Diagnoses WHY a stalled participant is stalled. Runs only behind
/// ProgressGate - it never decides whether there is a problem, only what kind.
///
/// Pure static, like TaskRules: no Unity state, no references, time-free.
/// Every input is a number the caller measured. Unit-tested in
/// Editor/StallClassifierTests.cs.
///
/// Checked in this order, first match wins (engine spec section 3):
///
///   (NotLooking is not a concern. It gates the whole engine before anything
///    reaches here - ProgressGate's NotLooking state, spec section 3 "Not
///    looking pre-empts the ladder". The head angle is not an input.)
///
///   2. hand still - distance alone decides:
///        a. at the learned rest pose, near-rigid   -> AtRest
///        b. inside an eligible target's own radius -> Hover
///        c. anything else                          -> NoIntentionalInitiation
///   3. hand moving, enough aimless releases        -> RandomGrab
///   4. hand drifting slowly (dwell under the hover
///      dwell radius) inside a target's radius      -> Hover
///   5. otherwise                                   -> NoIntentionalInitiation
///
/// A hovering hand is not held still: in VR it drifts a couple of cm in half
/// a second. Needing the strict still radius for Hover made a real hover
/// flicker to NoIntentionalInitiation every second, so a hand near a target
/// counts as hovering up to the looser hoverDwellRadiusCm.
///
/// NoIntentionalInitiation is the fallback: every path the other checks do
/// not catch ends there, still or moving.
///
/// Stillness is the DWELL RADIUS, never speed. Instantaneous speed crosses any
/// threshold several times a second on a hand held still - tremor alone does
/// it - which flipped the branch frame to frame. The dwell radius is windowed
/// (~0.5s in ReachAnalyzer) and cannot. Speed takes no part in any decision;
/// a speed term would need hysteresis, and a pure function has no memory to
/// hold it.
///
/// The answer can still change from frame to frame as the inputs move.
/// Nothing downstream should consume it raw - run it through ConcernLatch.
///
/// Direction (cos theta) takes no part: there is no meaningful direction when
/// the hand is still, and nothing on the moving side needs it yet.
///
/// NaN inputs never match a branch by accident. Comparisons against NaN are
/// false in C#, so an unlearned rest pose cannot read as "at rest", no
/// eligible target cannot read as "near one", and an unknown dwell radius
/// cannot read as "still" - each falls through to the next check, exactly as
/// if the thing were far away or the hand were moving.
/// </summary>
public static class StallClassifier
{
    /// <summary>
    /// Every threshold the classifier uses. Starting points to pilot against
    /// (spec section 4), not settled values. Serializable so a host component
    /// can expose it in the Inspector.
    ///
    /// The section 4 table is written in cm/s. Over ReachAnalyzer's 0.5s dwell
    /// window a hand moving steadily at v cm/s sweeps v * 0.5 cm, a sphere of
    /// radius v * 0.25 cm - so 2 cm/s is about 0.5 cm and 1 cm/s about
    /// 0.25 cm. Retune these if the dwell window changes.
    /// </summary>
    [Serializable]
    public struct Thresholds
    {
        /// <summary>
        /// Dwell radius at or under this is "still", and distance decides.
        /// About 2 cm/s over the 0.5s window.
        /// </summary>
        public float stillDwellRadiusCm;

        /// <summary>Within this of the learned rest pose counts as at it.</summary>
        public float restPoseRadiusCm;

        /// <summary>
        /// AtRest also needs the dwell radius at most this - STRICTER than
        /// stillDwellRadiusCm on purpose. A hand resting on a surface goes
        /// near-rigid; one held in mid-air has tremor and drift. About
        /// 1 cm/s over the 0.5s window. Easy to get backwards.
        /// </summary>
        public float restDwellRadiusCm;

        /// <summary>This many aimless releases in the window, while moving, is RandomGrab.</summary>
        public int releaseCount;

        /// <summary>
        /// A hand inside a target's radius counts as hovering while its dwell
        /// radius is at most this - looser than still, because a hovering hand
        /// drifts. About 8 cm/s over the 0.5s window.
        /// </summary>
        public float hoverDwellRadiusCm;

        /// <summary>The section 4 starting points, converted to dwell radius.</summary>
        public static Thresholds Default => new Thresholds
        {
            stillDwellRadiusCm = 0.5f,
            restPoseRadiusCm = 5f,
            restDwellRadiusCm = 0.25f,
            // 6 releases inside ParticipantStateTracker's 7 s window: fast,
            // repeated grab-and-drop, not a task done step by step.
            releaseCount = 6,
            hoverDwellRadiusCm = 2f
        };

        /// <summary>
        /// A copy safe to classify with, and what was corrected (null if
        /// nothing). Guards the two ways a saved value goes wrong:
        ///   - a field added after the host was saved loads as 0, and a still
        ///     threshold of 0 would mean nothing is ever still;
        ///   - restDwell at or above stillDwell would make AtRest no stricter
        ///     than still, the inversion section 4 warns about.
        /// </summary>
        public Thresholds Sanitized(out string correction)
        {
            Thresholds d = Default;
            Thresholds s = this;
            correction = null;

            if (!(s.stillDwellRadiusCm > 0f))
            {
                s.stillDwellRadiusCm = d.stillDwellRadiusCm;
                correction = $"stillDwellRadiusCm was unset, now {s.stillDwellRadiusCm}";
            }

            if (!(s.restDwellRadiusCm > 0f) || s.restDwellRadiusCm >= s.stillDwellRadiusCm)
            {
                float was = s.restDwellRadiusCm;
                s.restDwellRadiusCm = Math.Min(d.restDwellRadiusCm, s.stillDwellRadiusCm * 0.5f);
                correction = (correction != null ? correction + "; " : "") +
                             $"restDwellRadiusCm {was} must be under stillDwellRadiusCm " +
                             $"{s.stillDwellRadiusCm}, now {s.restDwellRadiusCm}";
            }

            // A field added after the scene was saved loads as 0; and hover can
            // never be stricter than still.
            if (!(s.hoverDwellRadiusCm >= s.stillDwellRadiusCm))
            {
                float was = s.hoverDwellRadiusCm;
                s.hoverDwellRadiusCm = Math.Max(d.hoverDwellRadiusCm, s.stillDwellRadiusCm);
                correction = (correction != null ? correction + "; " : "") +
                             $"hoverDwellRadiusCm {was} must be at least stillDwellRadiusCm " +
                             $"{s.stillDwellRadiusCm}, now {s.hoverDwellRadiusCm}";
            }

            if (s.releaseCount < 1)
            {
                s.releaseCount = d.releaseCount;
                correction = (correction != null ? correction + "; " : "") +
                             $"releaseCount was unset, now {s.releaseCount}";
            }

            return s;
        }
    }

    /// <summary>
    /// Classify a stall. The engine spec section 3 signature, plus
    /// targetHoverRadiusCm: the hover radius is not a classifier threshold
    /// but the per-kind value tuned on HoverTracker, passed in with the
    /// target it belongs to, so there is one place to set it.
    /// </summary>
    /// <param name="speedCmPerSec">
    /// Active hand speed. Kept for the specified signature and for logging;
    /// decides nothing - stillness is the dwell radius.
    /// </param>
    /// <param name="dwellRadiusCm">
    /// Smallest sphere around the last ~0.5s of the active hand. The
    /// stillness test. NaN reads as not still.
    /// </param>
    /// <param name="distanceToNearestTargetCm">
    /// To the ELIGIBLE hover target (cubes when empty-handed; disks, pads and
    /// slot when holding) the hand is furthest inside its own radius -
    /// HoverTracker.HoverCandidateCm. NaN or infinity when none.
    /// </param>
    /// <param name="targetHoverRadiusCm">
    /// That target's kind enter radius - HoverTracker.HoverCandidateRadiusCm.
    /// NaN when there is no target.
    /// </param>
    /// <param name="distanceToShelvesCm">
    /// Accepted for the specified signature and for logging, but decides
    /// nothing: NoIntentionalInitiation is the fallback, reached by elimination, not by a
    /// "far from the shelves" test (spec section 3).
    /// </param>
    /// <param name="distanceToRestPoseCm">NaN until a rest pose has been learned.</param>
    /// <param name="aimlessReleasesInWindow">Releases that did not carry the cube toward the goal.</param>
    public static Concern Classify(
        float speedCmPerSec,
        float dwellRadiusCm,
        float distanceToNearestTargetCm,
        float targetHoverRadiusCm,
        float distanceToShelvesCm,
        float distanceToRestPoseCm,
        int aimlessReleasesInWindow,
        Thresholds t)
    {
        // 2. Still - by dwell radius - so distance alone decides. Rest pose,
        // then target, then fallback.
        if (dwellRadiusCm <= t.stillDwellRadiusCm)
        {
            if (distanceToRestPoseCm <= t.restPoseRadiusCm &&
                dwellRadiusCm <= t.restDwellRadiusCm)
                return Concern.AtRest;

            // The target's own per-kind radius. NaN on either side (no
            // target) compares false and falls through to the fallback.
            if (distanceToNearestTargetCm <= targetHoverRadiusCm)
                return Concern.Hover;

            return Concern.NoIntentionalInitiation;
        }

        // 3. Moving, and the cube keeps getting dropped without going anywhere.
        // Cube identity is irrelevant: aimlessly grabbing the CORRECT cube
        // still counts (spec section 3). That judgement is made upstream in
        // what gets counted, not here.
        if (aimlessReleasesInWindow >= t.releaseCount)
            return Concern.RandomGrab;

        // 4. Drifting slowly inside a target's radius: still a hover.
        if (dwellRadiusCm <= t.hoverDwellRadiusCm &&
            distanceToNearestTargetCm <= targetHoverRadiusCm)
            return Concern.Hover;

        // 5. The fallback: moving, not progressing, not dropping things.
        return Concern.NoIntentionalInitiation;
    }
}
