# Intervention engine — implementation brief

Rewrite of the detection layer around one question: **is the hand making progress
toward the current goal?** Everything else is a diagnosis of why the answer is no.

This replaces four independent latched detectors racing each other with a gate
followed by a classifier. The safety property that matters: **no intervention can
fire while the participant is making progress**, by construction rather than by
tuning four detectors not to false-positive.

Read these before writing anything: `ParticipantStateTracker`, `HoverTracker`,
`HoverTarget`, `CubeReleaseReporter`, `TrialSensingReset`, `TrialRunner`,
`CQSessionState`, `PhaseDirector`, `SessionLogger`, `LatchedDetector`, `Concern`.

---

## 1. The three measured terms

One hand at a time. All distances in cm, speeds in cm/s.

- **`d`** — distance from the active hand to the current goal.
- **`v`** — the hand's velocity vector. `|v|` is speed.
- **direction** — `cosTheta = Vector3.Dot(vHat, gHat)` where `gHat` points from
  hand to goal.

One derived quantity: **closing speed** = `Vector3.Dot(v, gHat)` = `|v| * cosTheta`.
Signed; positive means approaching.

Two windowed quantities:

- **net progress** — `d(t - window) - d(t)` over ~3s. This is what the gate uses.
  Instantaneous closing speed passes through zero at every pause and every
  mid-reach correction, so it cannot gate on its own.
- **dwell radius** — radius of the smallest sphere containing the last ~0.5s of
  hand positions. Separates "stopped" from "moving but not progressing", and is
  robust to tracking jitter in a way instantaneous speed is not.

---

## 2. The goal changes several times per trial

A trial is a chain of stages, and the goal is whatever the *current* stage points
at. The chain depends on the level spec, not on which protocol is running:

| Protocol | Chain |
|---|---|
| S1 — letter only | cube → slot |
| S2 — letter and colour | cube → colour disc → slot |
| S3 — letter, colour and shape | cube → (colour disc and shape pad, either order) → slot |

**Colour and shape are unordered.** In S3 the participant may hit the shape pad
before the colour disc or the other way round; both are required, neither comes
first. So the chain is not a single sequence — at any moment there is a *set* of
outstanding requirements, and the slot joins that set only once the others are
satisfied.

`GuideStage { None, Cube, Color, Shape, Slot }` already encodes this, and
`TaskRules.NeedsColorStage` / `NeedsShapeStage` already decide which stages apply
to a given `LevelSpec`. Derive the chain from the spec — never hardcode it per
protocol, or a grey-colour level inside S2 will ask for a disc that isn't wanted.

```csharp
// TrialRunner
public Transform CurrentGoal { get; }   // null when no trial is active
public bool TrialActive { get; }
public GuideStage Stage { get; }
public event Action<GuideStage, GuideStage> StageChanged;
```

`CurrentGoal` resolves to **the nearest outstanding requirement**, not to a fixed
next step. Before a grab that is the correct cube; while holding, it is whichever
of the remaining requirements is closest — colour disc, shape pad, or the slot once
those are done. Progress toward any outstanding requirement counts as progress.

`ConditionBController` already owns the discs and pads and knows which one this
level wants, so `TrialRunner` reads the transforms from it. The discs and pads
exist in the scene regardless of condition — Condition B only guides the
participant to them — so this works in every condition.

### What counts as hovering

Hover is **"stopped at something task-relevant"**, not "stopped at the right
thing". Correctness is irrelevant here: hovering the wrong cube is just as much a
hover as hovering the right one, and is arguably more interesting. Do not filter
hover targets by whether they match the spec.

Eligibility turns on one thing only — whether a cube is in hand:

| Holding a cube? | Eligible hover targets |
|---|---|
| No | any cube |
| Yes | any disc, any shape pad, the slot |

That is the whole rule. Nothing is filtered by whether it is the *correct* cube,
the *wanted* disc, or an *outstanding* requirement. Before a grab the participant
is choosing a cube, so cubes are what they can stall at; once something is in hand
the cubes are behind them and the places left to go are the panels and the slot.

Note this is a different question from `CurrentGoal`, and the two are allowed to
disagree: the goal is the one thing progress is measured against, while hover
eligibility is a set. `HoverTracker` already resolves the nearest target without
regard to correctness, which is right — filter its registry by the table above,
and by nothing else.

This is the one new coupling the design needs, and it is a read, not a call. The
sensing layer must not call into the task layer.

### Flush the windows on every stage change

**This is mandatory and easy to miss.** When the stage advances, `d` jumps
discontinuously — from "2cm from the colour disc" to "40cm from the slot". A
windowed `NetProgressCm` spanning that jump reads as a large *negative* progress,
so the participant would be marked stalled at the exact moment they just succeeded.

On `StageChanged`: clear `ReachAnalyzer`'s ring buffer, zero `NetProgressCm`, and
reset the `ProgressGate` stall clock. Treat the stage advance itself as progress.

A stage completing is the strongest possible evidence that the participant is
engaged. The gate must never fire on the back of one.

### But only a satisfied requirement resets the clock

The outstanding set and the stage label are two different things, and conflating
them breaks the gate.

**The outstanding set shrinks only when a requirement is actually satisfied**, and
never grows back within a trial. Whether a cube is currently in hand does not
change what the trial still requires: a participant who sets a cube down still
needs the colour, the shape and the slot. Recomputing the set from the holding
state means every hand-tracking dropout rewrites the trial's requirements.

**The stage label is derived from whichever outstanding goal is nearest**, so it
changes freely as the hand moves, and as grab tracking wobbles. That is fine and
expected — but it must not reset anything.

So: reset the ring buffer and the stall clock when the outstanding set **shrinks**.
Do not reset on a stage relabel, and do not reset when the set is merely
recomputed with identical contents.

Grab tracking should also be debounced — require about 0.5s of continuous no-grab
before treating a cube as released — but that is a second line of defence. With
the rule above, a dropout costs a stage label and nothing else.

---

## 3. New components

### `Handedness` (enum)
`Left`, `Right`, `Auto`. Default `Auto`.

### `HandSelector`
Picks the one hand everything else measures. Order:

1. If a hand is currently holding a cube, that hand — regardless of the setting.
2. Else the dominant hand, if `Handedness` is `Left` or `Right`.
3. Else whichever hand has more motion energy over the last ~2s.

Hysteresis of ~0.5s so it cannot flap between hands. Exposes
`Transform ActiveHand` and `bool IsLeft`.

Log both hands' numbers regardless — hand selection drives detection only, never
what can be reanalysed later.

### `ReachAnalyzer`
Ring buffer of the active hand's recent positions. Exposes:

```csharp
float DistanceToGoalCm { get; }
float SpeedCmPerSec { get; }
float CosThetaToGoal { get; }        // 0 when speed is ~0
float ClosingSpeedCmPerSec { get; }
float NetProgressCm { get; }         // over progressWindowSeconds
float DwellRadiusCm { get; }         // over dwellWindowSeconds
```

Serialized: `progressWindowSeconds` (3), `dwellWindowSeconds` (0.5),
`sampleHz` (keep it frame-rate independent — sample on a timer, not per frame).

With no goal, `DistanceToGoalCm` and the direction terms are undefined — return
`float.NaN` rather than zero, so a missing goal can never read as "at the goal".

### `RestPoseLearner`
Records the active hand's pose whenever it has been still (`DwellRadiusCm` below
the at-rest threshold) for more than a few seconds with no grab and no progress.
Keeps a running average and a count. After 3–4 observations that pose is this
participant's rest position.

```csharp
bool HasRestPose { get; }
float DistanceToRestPoseCm { get; }   // NaN until HasRestPose
void Reset();                         // between participants
```

Also provide an explicit calibration path — one dashboard button that records the
pose for 10s — so a session can opt out of learning during the run. That version
is easier to defend in a methods section.

### `EngineState` (enum)
`Idle`, `Progressing`, `Stalled`.

`Idle` means the engine is not armed. Keep this distinct from `Concern.AtRest`,
which means the participant is resting their hand *during* an armed trial. The
second is a finding; the first is not. Conflating them loses the distinction in
the data.

### `ProgressGate`
Armed only when `TrialRunner.Instance.TrialActive`. That single check covers the
three protocol sets and the three tutorials (both run levels through
`TrialRunner`) and excludes lobby, free play, the gap between levels, and after a
set ends.

- `armingDelaySeconds` (~1.5) after `StartTrial` before the stall clock begins,
  so the participant has time to see the target.
- Wraps one `LatchedDetector` over `NetProgressCm < progressThresholdCm`.
- `progressThresholdCm` near zero (2cm). Any closure counts as progress — this is
  not asking for speed.

Exposes `EngineState State { get; }` and `event Action<EngineState, EngineState> StateChanged`.

### `StallClassifier`
Pure static, like `TaskRules`. No Unity state, no references — unit-testable.

```csharp
public static Concern Classify(
    float headAngleDeg,
    float speedCmPerSec,
    float dwellRadiusCm,
    float distanceToNearestTargetCm,
    float distanceToShelvesCm,
    float distanceToRestPoseCm,
    int aimlessReleasesInWindow,
    Thresholds t);
```

Checked in this order:

1. `headAngleDeg > t.headAngleDeg` → **NotLooking**. Checked first because when
   head and hand disagree the head is the stronger signal: a hand stalled near a
   cube while they look elsewhere is an attention problem, not a motor one.
2. Hand still → distance alone decides:
   - `distanceToRestPoseCm` small and `dwellRadiusCm` very small → **AtRest**
   - `distanceToNearestTargetCm` small → **Hover**
   - otherwise → **NoMovement**

   **Test stillness with `dwellRadiusCm`, not `speedCmPerSec`.** Instantaneous
   speed crosses any threshold several times a second on a hand held still —
   tremor alone does it — so a bare comparison flips the branch frame to frame and
   the concern alternates between Hover and the default. The dwell radius is a
   windowed measure and cannot do that. If a speed term is kept anywhere, give it
   hysteresis: a lower threshold to become still than to stop being still.

3. Hand moving and `aimlessReleasesInWindow >= t.releaseCount` → **RandomGrab**
4. Otherwise → the default (see open item below).

**RandomGrab ignores which cube.** Repeatedly grabbing and dropping the *correct*
cube is still random grabbing — cube identity exempts nothing, the same principle
as hover. What distinguishes a random grab from a genuine attempt is whether the
cube travelled toward the goal while held, which is what `CubeReleaseReporter`
already measures. Correct-but-aimless counts; wrong-but-purposeful does not.

**NoMovement is the fallback.** It is what the classifier reaches when the hand is
still and nothing eligible is near. Nothing should be routed to it deliberately.

Note that `cosTheta` contributes nothing to branch 2 — there is no meaningful
velocity direction when the hand is still. Direction only earns its keep on the
moving side.

#### Latch the classifier's output

The classifier is a pure function evaluated every frame, so its answer can change
every frame. Nothing downstream should see that. Hold the current concern until a
different one has been returned continuously for about half a second, the same way
`HoverTracker` holds a target through its dwell.

This matters more than it looks: a ladder driven by an unlatched concern would
restart its escalation each time the answer flickered, and the participant would
get the first rung over and over instead of progressing through the rungs.

### `InterventionLadder`

Takes a latched concern and escalates through rungs until the participant makes
progress or the ladder runs out.

Rungs are **cumulative**, not replacements. Each one adds support on top of what is
already showing:

| Rung | A | B1 | B2 | What the participant sees |
|---|---|---|---|---|
| 1 | on | off | off | Condition A visuals |
| 2 | on | **on** | off | A, with B1 alongside |
| 3 | on | off | **on** | A, with B1 swapped for B2 |
| 4 | off | off | off | "communication partner", nothing else |

A comes on at rung 1 and stays on through rung 3. B1 joins it at rung 2. At rung 3
B1 gives way to B2 while A continues. This maps exactly onto `CQSessionState`,
where B1 and B2 are already mutually exclusive and A is independent:
`SetConditions(true, true, false)` is rung 2, `SetConditions(true, false, true)` is
rung 3.

Default interval: **10s per rung**, matching the stall threshold.

Audio is deliberately out of scope for now. It will be rung 0, playing in every
condition, but leave it out until the visual ladder works.

**The partner rung is a reset, not an addition.** On reaching it: switch A, B1 and
B2 all off, and display "communication partner" in the participant's view in place
of whatever the conditions were showing. Nothing else is left running — the system
has handed over to a person, and it should not be competing with them.

The ladder freezes the concern while it runs, so a flickering classifier cannot
switch the ladder mid-escalation. It logs every rung entered, with the concern, the
rung, and the elapsed time since the stall began.

Conditions are owned by `CQSessionState` and written server-side, so the ladder
asks for a condition change rather than setting flags itself.

#### Not looking pre-empts the ladder entirely

NotLooking is not another concern competing for the ladder. It is a **gate on the
whole engine**: while the participant is looking away, every rung of the normal
ladder is pointless, because A, B1 and B2 are all visuals anchored to things they
cannot see. Running them wastes the escalation and teaches the participant nothing.

So:

**While NotLooking is active, the normal ladder is suspended.** Nothing escalates.
If a ladder was already running it is held, not advanced.

**NotLooking runs one response of its own: a pointing hand, 5s in.** Head-relative,
not world-anchored — a cue at the shelves is invisible to someone facing away,
which is the whole problem. Place it roughly 50-70cm in front of the head and a
little below the eye line so it does not cover what they are looking at. Orient it
along the vector from head to shelf-volume centre, recomputed each frame, so as
they turn it keeps pointing and the cue stays continuous rather than one-shot.
Smooth the follow; a rigidly head-locked object is uncomfortable to wear.

**Recovery requires 4s of sustained looking.** When the head comes back within
threshold, the pointing hand clears immediately, but the normal engine does not
resume until they have held their gaze on the shelves for four continuous seconds.
A glance back does not count. Only after that does the stall clock start again,
from zero.

The stall clock does not run during NotLooking, and the ladder restarts from rung 1
on resumption rather than continuing where it left off. A participant who looks
away and returns gets a fresh start, not an escalation they did not earn.

##### Still open

**What if they never look back?** The pointing hand is currently the only response.
Escalating to the communication partner after some further interval is the obvious
next step — B2 would be as pointless as A and B1 for the same reason — but the
interval is not decided.

**Does the ladder restart or resume** if a concern clears and returns inside the
same trial? Restarting is kinder and risks a participant cycling rung 1 repeatedly;
resuming escalates faster on repeat stalls. Default to restarting until pilot data
says otherwise.

Note the ladder is the thing that *sets* the conditions, so there is no question of
a rung being skipped because its condition is off. `LoadLevel` already clears all
three at the start of every trial; the dashboard's toggles remain for manual
override and testing.

---

## 3b. Audio inventory

**Audio plays in every condition, always.** It is never gated on A, B1 or B2 —
that gate was removed from all nine `SoundStateMachine` methods during the
rewrite, and must not come back. Audio is the floor of support that every
participant gets regardless of which condition they are in.

### Task audio — exists, in `SoundStateMachine`

| Event | Method | Fires when |
|---|---|---|
| Correct placement | `OnCorrectPlaced` | `TaskRules.Judge` returns all-true |
| Wrong letter | `OnWrongPlaced` | letter mismatch on the slot |
| Wrong colour | `OnWrongColorHit` | wrong disc struck |
| Wrong shape | `OnWrongShapeHit` | wrong pad struck |
| Trial instruction | `LevelSet.trialInstruction` | every trial start |
The trial instruction is the only level-start clip: it lives on the `LevelSet`, so it
differs by protocol automatically, and it is the same clip at the start of every
trial. (A per-protocol start cue and a per-level intro were tried and removed -
unused.)

### Intervention audio — rung 0, per concern

Plays when a concern first latches, before Condition A. Each concern draws from a
bank and picks at random, never repeating the clip it played last, so repetition
does not turn the prompt into wallpaper.

#### Not looking — one bank of 3

Three clips directing the participant to look at the shelves. Plays alongside the
pointing hand, not with the suspended ladder.

#### Hover and no movement — per-target banks, in two tiers

These are the no-independent-initiation states, and the right prompt depends on
**what the participant is supposed to be reaching for right now**. "Find the M" is
only useful on a level whose target is M; "put it on the red one" only once the
cube is in hand and colour is outstanding.

So the clips live on the targets, not on the concern, and they come in three tiers.
The pool **grows** as the ladder climbs — each tier is added to the previous ones,
never replacing them.

| Tier | Clips | Scope | Added when |
|---|---|---|---|
| Specific | 2 | per object | rung 0, always |
| Generalization A | 2 | per kind | Condition A is on |
| Generalization B | 2 | per kind | B1 or B2 is on |

**Specific clips are per object** and name the thing: "find the M", "put it on the
red one". Each of the 8 cubes, 3 discs, 2 pads and the slot has its own pair.

**Generalization clips are shared across a kind.** All eight cubes draw from the
same pair at Condition A, and the same further pair at B1/B2. They speak about the
category rather than the instance — the cube, the disc, the shape — so the more
supported the prompt becomes, the more it generalises beyond this particular trial.

So the pool at each rung, for a goal of kind K:

- rung 0: that object's 2 specific
- rung 1: + K's 2 Generalization A clips = 4
- rungs 2–3: + K's 2 Generalization B clips = 6

Never repeat the clip played last.

#### Hover — its own bank

Hover has its own clips, separate from the goal prompts NoIntentionalInitiation
uses: the hand has stopped at something, so the prompt asks for the action rather
than naming the target — "pick it up", "touch it".

**`HoverPrompts`** — one component on the InterventionEngine object, holding one
**General** bank used for every hover, whatever the goal. It starts at 2 clips and
takes any number. Optionally a kind (Cube, Disk, Shape, Slot — the current goal's)
can have its own clips, which then replace General for that kind; empty kinds use
General.

While the latched concern is Hover — the concern now, not the one the ladder froze
when it started — the prompt cycle draws from this bank instead of the goal pool.
Rung-start clips are the ladder's and still play first. If the kind's bank is
empty, the goal prompts are used instead.

#### Where the clips live

**`TargetPrompts`** — one per object, holding `AudioClip[] specific` (exactly 2).
Not on `HoverTarget`: the bank is selected by `TrialRunner.CurrentGoal`, not by
hovering, and putting it there would imply a connection that does not exist.

**`GeneralizationPrompts`** — one component on the InterventionEngine object,
holding four entries keyed by `HoverKind` (Cube, Disk, Shape, Slot), each with
`AudioClip[] conditionA` and `AudioClip[] conditionB`, both exactly 2.

`OnValidate` should warn on any bank that is not exactly 2 — a half-filled bank
would otherwise fail silently at the moment it is needed.

**Generalization banks may hold any number of clips** — 2 / 1 / 1 are the starting
sizes, not limits.

#### Recording count

| Kind | Specific | Generalization A | Generalization B | Total |
|---|---|---|---|---|
| Cubes (8) | 16 | 2 | 2 | 20 |
| Discs (3) | 6 | 2 | 2 | 10 |
| Shapes (2) | 4 | 2 | 2 | 8 |
| Slot (1) | 2 | 2 | 2 | 6 |

**44 clips**, plus the not-looking bank of 3, the random-grab break clip, and three
per-protocol trial instructions.

#### Random grab — a break, not a prompt

Random grab is not a cue, it is a reset, and like NotLooking it **pre-empts the
ladder entirely**. A, B1 and B2 do not run for this concern.

When it latches:

1. **All cubes disappear.** The shelves, discs, pads and slot stay where they are —
   only the cubes go.
2. A clip plays telling the participant to take a break.
3. **After 10 seconds, the target cube alone returns.** The other seven stay absent
   for the remainder of the trial.

The point is to remove the opportunity for aimless grabbing rather than talk
someone out of it, and to make the next correct action the only action available.

On the cube's return, re-arm the engine with the stall clock zeroed, the same way
NotLooking resumes. If the participant then stalls normally, the ordinary ladder
runs as usual — the break has ended, and whatever happens next is a fresh concern.

`CubeLetterFilter` already owns cube visibility, so the break asks it to hide and
show rather than touching renderers itself.

Open: the other seven presumably return with the next level, since `LoadLevel`
rebuilds visibility. Worth confirming rather than assuming.

#### Which concerns use the ladder

Two of the four pre-empt it, which narrows what the ladder is for:

| Concern | Response |
|---|---|
| Hover | the A → B1 → B2 → partner ladder |
| NoMovement | the same ladder |
| AtRest | the same ladder, if it earns one at all |
| NotLooking | pointing hand, ladder suspended |
| RandomGrab | break and reset, ladder suspended |

#### Other

| Concern | Bank |
|---|---|
| AtRest | — (only if AtRest gets its own ladder) |
| Communication partner | — (optional announcement at the final rung) |

### One sound at a time

Nothing currently arbitrates audio: every trigger plays immediately, so two can
overlap and be heard as noise rather than as either instruction.

**All spoken audio goes through one entry point.** A single `TryPlay(clip)` that
returns false and does nothing when a clip is already playing. Dropped, not queued
— a prompt that arrives late is worse than no prompt, because by the time the queue
reaches it the situation has moved on.

Add a short gap after a clip ends, around 0.5s, before another may start. Two clips
back to back with no pause read as one long confusing one.

**Per-response cooldown.** The busy check alone is not enough when a concern
flickers. Looking away, back, and away again re-latches NotLooking each time, and
each latch asks for a clip. Give each response a cooldown — roughly 10s — so the
same prompt cannot repeat while the participant is oscillating. The pointing hand
can reappear immediately; it is the speech that should not.

**Progress interrupts speech.** When the participant does the next required thing,
whatever is being said stops and the task feedback plays over it. A prompt asking
for an action that has just happened is worse than silence, and a correct action
that makes no sound reads as a failure.

The trigger is the one the gate already uses: **the outstanding set shrinking**.
Hitting the right disc, the right pad, or placing in the slot all qualify, not just
the final placement. Any requirement satisfied cuts the current clip.

Wrong-placement sounds interrupt too — they are also a response to something the
participant just did, and arrive while a prompt may well be running.

Three tutorials, each with its own narration driven by the existing timelines.
These predate the rewrite and were not touched by it.

### Host-only audio

The old protocol start cue played only on the host-only dashboard, so the
participant never heard it (it has since been removed).

Every cue that the participant is meant to hear must be triggered through an RPC
the way `SnapToPoint`'s placement sounds are — `[Rpc(SendTo.ClientsAndHost)]`, so
each machine plays it on its own `AudioSource`. Worth auditing all of the above for
the same mistake while setting them up.

### Still open

- **Does audio repeat as the ladder escalates**, or play once when the concern
  latches? Repeating risks becoming noise; playing once risks being missed.
- **Does each rung get its own audio**, or is rung 0 the only sound?

---

## 4. Thresholds

Starting points to pilot against, not settled values. Put them in a
`[Serializable] Thresholds` struct so they are tunable in the Inspector.

| State | Velocity | Distance | Direction |
|---|---|---|---|
| Making progress | any | closed 2cm+ over 3s | toward the goal |
| Not looking | any | any | head >45° off the shelves |
| Hover | under 2 cm/s | under 8cm to a target | none |
| At rest | under 1 cm/s | at the learned rest pose | none |
| No movement | under 2 cm/s | over 30cm from the shelves | none |
| Random grab | over 2 cm/s | no net change | scattered |

The 1 versus 2 cm/s line between At rest and Hover is doing the most work on the
least evidence. A resting hand is *more* still than a stalled one — supported on a
surface it goes near-rigid, while a hand held in mid-air has tremor and postural
drift. That inversion is easy to get backwards.

---

## 5. Changes to existing files

### `ParticipantStateTracker`
Currently takes `Mathf.Min(leftCm, rightCm)` for distance and `Mathf.Max` for
speed, so a resting hand supplies "near the shelves" while the working hand
supplies "moving fast" — two different hands, one incoherent picture. Change it to
compute from `HandSelector.ActiveHand`, and expose per-hand values alongside for
logging.

### `HoverTracker`
Demoted. It answers *which* thing the hand is stopped at, for the classifier's
near-a-target test and for logging. It no longer decides anything on its own —
remove its gating responsibility, keep the sticky resolution and dwell.

### `InterventionArbiter`
Does not exist yet, and mostly should not. With mutually exclusive classifier
branches there is nothing to arbitrate. Build only the ladder runner: take a
`Concern`, run its escalation rungs, freeze while running, log each rung.

### `SessionLogger`
New events: `engine_state` on every `EngineState` transition, `concern` on every
classification change, `rest_pose_learned` when `RestPoseLearner` settles.

Also: placements currently log identically whether the participant did it or the
Condition B arm guide did. Add the assist level to the placement event —
`correct_independent` versus `correct_assisted` — set from whether the ladder had
escalated past audio. For a study about independent initiation this is the
distinction that matters most, and right now it has to be reconstructed by joining
against the concern events on timestamp.

---

## 6. Open items

- **Does resting earn an intervention?** Resting between trials should never
  prompt; resting 20s into an armed trial is exactly the initiation failure under
  study. Suggested: give `AtRest` its own ladder with a longer first rung, rather
  than suppressing it.
- **Moving with no progress and no grab-releases** currently falls through
  branch 4 with nowhere to land. Decide the default.
- **`isBeingControlled` latches true** in `SnapToPoint` if `JumpSpinRoutine` or
  `ShakeRoutine` is interrupted — the cube then goes permanently inert because
  `Update` returns on its first line. Add `OnEnable`/`OnDisable` resets. Same
  hazard applies to whatever drives the Condition B arm guide.

---

## 7. Build order

1. `HandSelector` + per-hand values in `ParticipantStateTracker`. Verify in the
   Inspector that the active hand switches on grab and holds steady otherwise.
2. `ReachAnalyzer`, with the numbers mirrored into the Inspector. Watch them
   while reaching before trusting anything downstream.
3. `ProgressGate`. At this point nothing should fire during a normal reach.
4. `StallClassifier` + its unit tests.
5. `RestPoseLearner`.
6. Ladder runner and logging.

Unity cannot be driven from the CLI here, so each step needs a compile and a
play-mode check by hand before the next. Keep the verbose logging flags on
(`[CubeQuest/...]` prefixes) until the pipeline is confirmed end to end.
