using NUnit.Framework;

/// <summary>
/// EditMode tests for StallClassifier. Window > General > Test Runner > EditMode.
///
/// Each test starts from a baseline that matches nothing in particular -
/// looking, moving, no rest pose, no target, no releases - and changes only
/// the inputs it is about, so a failure names one rule.
///
/// Defaults: still at dwell radius <= 0.5 cm, rest-rigid at <= 0.25 cm.
/// </summary>
public class StallClassifierTests
{
    static readonly StallClassifier.Thresholds T = StallClassifier.Thresholds.Default;

    const float NaN = float.NaN;
    const float Inf = float.PositiveInfinity;

    const float Moving = 3f;      // dwell radius well over still
    const float Still = 0.4f;     // still, but not rest-rigid (mid-air tremor)
    const float Rigid = 0.1f;     // rest-rigid

    // Baseline: looking at the shelves, moving, far from everything, rest pose
    // not learned, nothing eligible, no releases. Lands on the branch-4 default.
    // radius is the hover target's own per-kind radius.
    static Concern Classify(
        float speed = 10f,
        float dwell = Moving,
        float target = Inf,
        float radius = 8f,
        float shelves = 20f,
        float rest = NaN,
        int releases = 0)
    {
        return StallClassifier.Classify(speed, dwell, target, radius, shelves, rest, releases, T);
    }

    // ── baseline and the default ──────────────────────────────────────────

    [Test]
    public void MovingWithNothingElse_IsNoIntentionalInitiation()
    {
        Assert.AreEqual(Concern.NoIntentionalInitiation, Classify());
    }

    [Test]
    public void MovingFastNearATarget_IsNotHover()
    {
        Assert.AreEqual(Concern.NoIntentionalInitiation, Classify(target: 1f));
    }

    // ── hover while drifting ──────────────────────────────────────────────

    const float Drifting = 1.5f;   // over still, under the hover dwell radius

    [Test]
    public void DriftingNearATarget_IsHover()
    {
        Assert.AreEqual(Concern.Hover, Classify(dwell: Drifting, target: 3f));
    }

    [Test]
    public void DriftingAwayFromTargets_IsNoIntentionalInitiation()
    {
        Assert.AreEqual(Concern.NoIntentionalInitiation, Classify(dwell: Drifting, target: Inf));
    }

    [Test]
    public void DriftingWithAimlessReleases_IsRandomGrab_NotHover()
    {
        Assert.AreEqual(Concern.RandomGrab, Classify(dwell: Drifting, target: 3f, releases: T.releaseCount));
    }

    [Test]
    public void Sanitized_FillsAZeroHoverDwell()
    {
        StallClassifier.Thresholds t = T;
        t.hoverDwellRadiusCm = 0f;
        StallClassifier.Thresholds s = t.Sanitized(out string correction);
        Assert.IsNotNull(correction);
        Assert.AreEqual(T.hoverDwellRadiusCm, s.hoverDwellRadiusCm);
    }

    // ── stillness is dwell radius, never speed ────────────────────────────

    [Test]
    public void SpeedDecidesNothing_StillDwellWithHighSpeed_IsStill()
    {
        // Tremor can push instantaneous speed past any threshold; the hand
        // has not gone anywhere, and the dwell radius says so.
        Assert.AreEqual(Concern.Hover, Classify(speed: 50f, dwell: Still, target: 3f));
    }

    [Test]
    public void SpeedDecidesNothing_MovingDwellWithZeroSpeed_IsMoving()
    {
        Assert.AreEqual(Concern.NoIntentionalInitiation, Classify(speed: 0f, dwell: Moving, target: 3f));
    }

    [Test]
    public void SpeedFlickering_DoesNotChangeTheAnswer()
    {
        // The bug this replaces: speed crossing the threshold frame to frame
        // alternated Hover and the default. Same dwell, any speed, same answer.
        foreach (float speed in new[] { 0f, 1.9f, 2f, 2.1f, 6f, 0.5f })
            Assert.AreEqual(Concern.Hover, Classify(speed: speed, dwell: Still, target: 3f));
    }

    [Test]
    public void DwellExactlyAtStillThreshold_IsStill()
    {
        Assert.AreEqual(Concern.NoIntentionalInitiation, Classify(dwell: 0.5f));
    }

    [Test]
    public void DwellJustOverStillThreshold_IsMoving()
    {
        Assert.AreEqual(Concern.NoIntentionalInitiation, Classify(dwell: 0.51f));
    }

    [Test]
    public void UnknownDwell_ReadsAsMoving_NeverAsStill()
    {
        Assert.AreEqual(Concern.NoIntentionalInitiation, Classify(dwell: NaN, target: 1f));
    }

    // ── 2a. at rest ───────────────────────────────────────────────────────

    [Test]
    public void RigidAtRestPose_IsAtRest()
    {
        Assert.AreEqual(Concern.AtRest, Classify(dwell: Rigid, rest: 2f));
    }

    [Test]
    public void AtRest_BeatsHover_WhenRestPoseIsNearATarget()
    {
        Assert.AreEqual(Concern.AtRest, Classify(dwell: Rigid, rest: 2f, target: 3f));
    }

    [Test]
    public void AtRestPose_StillButNotRigid_IsNotAtRest()
    {
        // Still enough to be "still", not rigid enough to be resting: a hand
        // held in mid-air has tremor. Nothing eligible near, so the fallback.
        Assert.AreEqual(Concern.NoIntentionalInitiation, Classify(dwell: Still, rest: 2f));
    }

    [Test]
    public void AwayFromRestPose_IsNotAtRest()
    {
        Assert.AreEqual(Concern.NoIntentionalInitiation, Classify(dwell: Rigid, rest: 20f));
    }

    [Test]
    public void UnlearnedRestPose_NeverReadsAsAtRest()
    {
        Assert.AreEqual(Concern.NoIntentionalInitiation, Classify(dwell: 0.01f, rest: NaN));
    }

    // ── 2b. hover ─────────────────────────────────────────────────────────

    [Test]
    public void StillNearATarget_IsHover()
    {
        Assert.AreEqual(Concern.Hover, Classify(dwell: Still, target: 5f));
    }

    [Test]
    public void StillExactlyAtTargetRadius_IsHover()
    {
        Assert.AreEqual(Concern.Hover, Classify(dwell: Still, target: 8f));
    }

    [Test]
    public void StillJustOutsideTargetRadius_IsNoIntentionalInitiation()
    {
        Assert.AreEqual(Concern.NoIntentionalInitiation, Classify(dwell: Still, target: 8.01f));
    }

    [Test]
    public void HoverUsesTheTargetsOwnRadius_NotAFixedOne()
    {
        // A cube held over the slot keeps the hand ~14cm above it. With the
        // slot tuned to 20cm that is a hover; with 9cm it is not.
        Assert.AreEqual(Concern.Hover, Classify(dwell: Still, target: 14f, radius: 20f));
        Assert.AreEqual(Concern.NoIntentionalInitiation, Classify(dwell: Still, target: 14f, radius: 9f));
    }

    [Test]
    public void NoRadius_NeverReadsAsHover()
    {
        Assert.AreEqual(Concern.NoIntentionalInitiation, Classify(dwell: Still, target: 1f, radius: NaN));
    }

    [Test]
    public void Hover_AtRestPoseButNotRigid_IsHover()
    {
        // At the rest pose but drifting: not resting, so the target decides.
        Assert.AreEqual(Concern.Hover, Classify(dwell: Still, rest: 2f, target: 4f));
    }

    // ── 2c. no movement: the fallback only ────────────────────────────────

    [Test]
    public void StillWithNothingEligible_IsNoIntentionalInitiation()
    {
        Assert.AreEqual(Concern.NoIntentionalInitiation, Classify(dwell: Still, target: Inf));
    }

    [Test]
    public void StillWithNaNTarget_IsNoIntentionalInitiation()
    {
        Assert.AreEqual(Concern.NoIntentionalInitiation, Classify(dwell: Still, target: NaN));
    }

    [Test]
    public void ShelfDistance_DecidesNothing()
    {
        Assert.AreEqual(Concern.NoIntentionalInitiation, Classify(dwell: Still, shelves: 0f));
        Assert.AreEqual(Concern.NoIntentionalInitiation, Classify(dwell: Still, shelves: 100f));
        Assert.AreEqual(Concern.Hover, Classify(dwell: Still, target: 3f, shelves: 100f));
    }

    [Test]
    public void Moving_IsRandomGrabOrTheFallback_NeverHoverOrRest()
    {
        foreach (int releases in new[] { 0, 1, 5 })
        foreach (float target in new[] { 0f, 5f, Inf })
        {
            Concern c = Classify(dwell: Moving, target: target, releases: releases);
            Assert.IsTrue(c == Concern.RandomGrab || c == Concern.NoIntentionalInitiation, c.ToString());
        }
    }

    // ── 3. random grab ────────────────────────────────────────────────────

    [Test]
    public void MovingWithEnoughAimlessReleases_IsRandomGrab()
    {
        Assert.AreEqual(Concern.RandomGrab, Classify(releases: T.releaseCount));
    }

    [Test]
    public void MovingWithTooFewAimlessReleases_IsNoIntentionalInitiation()
    {
        Assert.AreEqual(Concern.NoIntentionalInitiation, Classify(releases: T.releaseCount - 1));
    }

    [Test]
    public void StillWithManyReleases_IsNotRandomGrab_StillnessDecidesFirst()
    {
        Assert.AreEqual(Concern.NoIntentionalInitiation, Classify(dwell: Still, releases: 10));
        Assert.AreEqual(Concern.Hover, Classify(dwell: Still, target: 3f, releases: 10));
    }

    // ── thresholds ────────────────────────────────────────────────────────

    [Test]
    public void CustomThresholds_AreUsed()
    {
        StallClassifier.Thresholds t = T;
        t.stillDwellRadiusCm = 2f;
        t.releaseCount = 1;

        Assert.AreEqual(Concern.Hover,   // 1.5 cm dwell is still under the raised threshold
            StallClassifier.Classify(10f, 1.5f, 6f, 8f, 20f, NaN, 0, t));
        Assert.AreEqual(Concern.RandomGrab,
            StallClassifier.Classify(10f, Moving, Inf, NaN, 20f, NaN, 1, t));
    }

    [Test]
    public void Defaults_RestIsStricterThanStill()
    {
        Assert.Less(T.restDwellRadiusCm, T.stillDwellRadiusCm);
    }

    [Test]
    public void Sanitized_LeavesGoodThresholdsAlone()
    {
        StallClassifier.Thresholds s = T.Sanitized(out string correction);
        Assert.IsNull(correction);
        Assert.AreEqual(T, s);
    }

    [Test]
    public void Sanitized_FillsAZeroStillThreshold()
    {
        // What a scene saved before the field existed loads as.
        StallClassifier.Thresholds t = T;
        t.stillDwellRadiusCm = 0f;

        StallClassifier.Thresholds s = t.Sanitized(out string correction);
        Assert.IsNotNull(correction);
        Assert.AreEqual(T.stillDwellRadiusCm, s.stillDwellRadiusCm);
    }

    [Test]
    public void Sanitized_FixesRestNotStricterThanStill()
    {
        StallClassifier.Thresholds t = T;
        t.restDwellRadiusCm = t.stillDwellRadiusCm;

        StallClassifier.Thresholds s = t.Sanitized(out string correction);
        Assert.IsNotNull(correction);
        Assert.Less(s.restDwellRadiusCm, s.stillDwellRadiusCm);
    }
}

/// <summary>EditMode tests for ConcernLatch.</summary>
public class ConcernLatchTests
{
    const float Dt = 0.02f;   // 50 fps

    static void Feed(ConcernLatch latch, Concern raw, float seconds)
    {
        int frames = (int)System.Math.Round(seconds / Dt);
        for (int i = 0; i < frames; i++) latch.Tick(raw, Dt);
    }

    [Test]
    public void StartsAtInitial()
    {
        Assert.AreEqual(Concern.None, new ConcernLatch(0.5f).Current);
        Assert.AreEqual(Concern.Hover, new ConcernLatch(0.5f, Concern.Hover).Current);
    }

    [Test]
    public void NewConcern_TakesOverOnlyAfterHold()
    {
        var latch = new ConcernLatch(0.5f);
        Feed(latch, Concern.Hover, 0.48f);
        Assert.AreEqual(Concern.None, latch.Current, "not yet");
        Feed(latch, Concern.Hover, 0.04f);
        Assert.AreEqual(Concern.Hover, latch.Current, "after 0.5s");
    }

    [Test]
    public void Tick_ReturnsTrueOnlyOnTheChangingFrame()
    {
        var latch = new ConcernLatch(0.1f);
        int changes = 0;
        for (int i = 0; i < 50; i++) if (latch.Tick(Concern.Hover, Dt)) changes++;
        Assert.AreEqual(1, changes);
    }

    [Test]
    public void Alternating_NeverLetsTheChallengerIn()
    {
        // The flicker the latch exists for: Hover / default every few frames.
        var latch = new ConcernLatch(0.5f, Concern.Hover);
        for (int i = 0; i < 100; i++)
        {
            Feed(latch, Concern.NoIntentionalInitiation, 0.1f);
            Feed(latch, Concern.Hover, 0.04f);
        }
        Assert.AreEqual(Concern.Hover, latch.Current);
    }

    [Test]
    public void ReturnToCurrent_RestartsTheClock()
    {
        var latch = new ConcernLatch(0.5f, Concern.Hover);
        Feed(latch, Concern.NoIntentionalInitiation, 0.4f);
        latch.Tick(Concern.Hover, Dt);                 // one frame back
        Feed(latch, Concern.NoIntentionalInitiation, 0.4f);
        Assert.AreEqual(Concern.Hover, latch.Current, "0.4 + 0.4 is not continuous");
        Feed(latch, Concern.NoIntentionalInitiation, 0.12f);
        Assert.AreEqual(Concern.NoIntentionalInitiation, latch.Current);
    }

    [Test]
    public void ThirdValue_RestartsThePending()
    {
        var latch = new ConcernLatch(0.5f, Concern.Hover);
        Feed(latch, Concern.NoIntentionalInitiation, 0.4f);
        Feed(latch, Concern.RandomGrab, 0.4f);
        Assert.AreEqual(Concern.Hover, latch.Current);
        Assert.AreEqual(Concern.RandomGrab, latch.Pending);
        Feed(latch, Concern.RandomGrab, 0.12f);
        Assert.AreEqual(Concern.RandomGrab, latch.Current);
    }

    [Test]
    public void Reset_ClearsPending()
    {
        var latch = new ConcernLatch(0.5f, Concern.Hover);
        Feed(latch, Concern.NoIntentionalInitiation, 0.4f);
        latch.Reset(Concern.None);
        Assert.AreEqual(Concern.None, latch.Current);
        Assert.AreEqual(Concern.None, latch.Pending);
        Assert.AreEqual(0f, latch.PendingSeconds);
    }
}
