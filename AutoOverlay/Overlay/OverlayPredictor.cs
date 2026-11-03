using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("AutoOverlayTests")]

namespace AutoOverlay.Overlay
{
    /// <summary>
    /// Holds an exact transform until residuals justify a diagnostic search.
    /// Diff statistics are evidence for a probe, not a calibrated probability of motion.
    /// All state belongs to this engine instance (OverlayEngine uses MT_SERIALIZED).
    /// </summary>
    public sealed partial class OverlayPredictor
    {
        internal sealed class Settings
        {
            public int Frames, Window = 30, Shake = 2, SelfCheck;
            public bool Stabilize = true, Scan = true, Correction = true, FileBacked;
            public double Tolerance = 0.07, SceneTolerance = 0.5, Bias = 1.5, MaxDiff = 15;
            public double AreaTolerance = 0.002, SceneAreaTolerance = 0.01, GeometryResolution = GeometryEpsilon;
        }

        private readonly Settings settings;
        private readonly Func<int, OverlayInfo> read, align;
        private readonly Func<int, OverlayInfo> draft;
        private readonly Action<int, OverlayInfo> write;
        private readonly Func<OverlayInfo, int, OverlayInfo> repeat, scan;
        private readonly Func<int, bool> boundary;
        private readonly OverlayCache cache;
        private readonly ResidualHistory history;
        private readonly ResidualHistory sceneHistory;
        private OverlayInfo anchor;
        private OverlayInfo temporaryOutput;
        private double? lastResidual;
        private int last = -1, direction = 1, cooldown, failedProbes;
        private readonly Dictionary<int, (OverlayInfo Info, bool Full)> independentFrames = new();
        // Independent fits found during bootstrap or scene lookahead need the
        // same ordinary confirmation when their frame becomes current.
        private readonly HashSet<(int Frame, int Direction)> pendingConfirmations = new();
        private readonly HashSet<int> alternativeFrames = new();
        private const double GeometryEpsilon = 1e-6;
        private const double GainEpsilon = 1e-9;
        private const int SelfCheckMinFrames = 5;
        private const int MinScanSteps = 3;
        private const int MinStopObservations = 5;
        private const int GeometryComponents = 5;
        private const int LocalProbeFailureLimit = 2;
        private const int MaxBackoffExponent = 4; // 2^4 = 16 frames before capacity limiting
        private bool scanning, unverifiedScene;
        private readonly Dictionary<int, OverlayInfo> motionFrames = new();
        private int? lastMotionProbe;
        private int? scanStart;
        private int motionComponent, motionSign;

        public OverlayPredictor(OverlayEngine engine)
        {
            // Constructed lazily, after AfterInitialize converts percentages to fractions.
            settings = new Settings
            {
                Frames = engine.framesTotal, Window = engine.SceneBuffer, Shake = engine.ShakeBuffer,
                SelfCheck = engine.SelfCheckInterval, Stabilize = engine.Stabilize, Scan = engine.Scan,
                Correction = engine.Correction,
                FileBacked = !string.IsNullOrEmpty(engine.StatFile),
                Tolerance = engine.FrameDiffTolerance, SceneTolerance = engine.SceneDiffTolerance,
                Bias = engine.FrameDiffBias, MaxDiff = engine.MaxDiff,
                AreaTolerance = engine.FrameAreaTolerance,
                SceneAreaTolerance = engine.SceneAreaTolerance,
                // Half a search-grid step: sub-grid float drift is not motion.
                GeometryResolution = Math.Pow(0.5, engine.GetConfigs().Max(p => p.Subpixel) + 1)
            };
            cache = new OverlayCache(engine);
            read = n => engine.OverlayStat[n];
            write = (n, info) => engine.OverlayStat[n] = info;
            align = TrackIndependent(n => cache.Align(n), true);
            draft = TrackIndependent(n => cache.Draft(n));
            repeat = (info, n) => cache.Repeat(info, n);
            scan = (info, n) => cache.Scan(info, n);
            boundary = engine.KeyFrames.Contains;
            // Temporal noise is measured from the sequence, not inferred from
            // the allowed loss between two fits on a single frame.
            history = new ResidualHistory(settings.Window, settings.Bias);
            sceneHistory = new ResidualHistory(settings.Window, settings.Bias);
        }

        // Test seam: exercise the identical scheduler with deterministic residual surfaces.
        internal OverlayPredictor(Settings settings, Func<int, OverlayInfo> read,
            Action<int, OverlayInfo> write, Func<int, OverlayInfo> align,
            Func<OverlayInfo, int, OverlayInfo> repeat, Func<OverlayInfo, int, OverlayInfo> scan,
            Func<int, bool> boundary, Func<int, OverlayInfo> draft = null)
        {
            this.settings = settings;
            this.read = read;
            this.write = write;
            this.align = TrackIndependent(align, true);
            this.draft = TrackIndependent(draft ?? align);
            this.repeat = repeat;
            this.scan = scan;
            this.boundary = boundary;
            history = new ResidualHistory(settings.Window, settings.Bias);
            sceneHistory = new ResidualHistory(settings.Window, settings.Bias);
        }

        private Func<int, OverlayInfo> TrackIndependent(Func<int, OverlayInfo> search, bool full = false) => frame =>
        {
            var info = search(frame);
            if (full || !independentFrames.TryGetValue(frame, out var previous) || !previous.Full)
                independentFrames[frame] = (info.Clone(), full);
            return info;
        };

        public OverlayInfo GetOverlayInfo(int n, Action<Func<string>> log)
        {
            if (n < 0 || n >= settings.Frames) throw new ArgumentOutOfRangeException(nameof(n));
            // Retain only bounded search metadata, never VideoFrames. Independent
            // observations must remain visible even after the search cache evicts
            // them when SelfCheckInterval exceeds SceneBuffer.
            var radius = Math.Max(settings.Window + Math.Max(1, settings.Shake - 1), settings.SelfCheck);
            foreach (var frame in independentFrames.Keys.Where(frame => Math.Abs(frame - n) > radius).ToArray())
                independentFrames.Remove(frame);
            alternativeFrames.RemoveWhere(frame => !independentFrames.ContainsKey(frame));
            pendingConfirmations.RemoveWhere(key => Math.Abs(key.Frame - n) > radius);
            cache?.NextFrame(n, settings.Window + Math.Max(1, settings.Shake - 1));
            if (settings.Shake == 0 || !settings.Stabilize && !settings.Scan)
                return Save(n, align(n));

            var previous = n > 0 ? read(n - 1) : null;
            var next = n + 1 < settings.Frames ? read(n + 1) : null;
            var neighbor = direction == 1 ? previous : next;
            var continuous = anchor != null && n == last + direction
                && (anchor.Equals(neighbor) || temporaryOutput != null && temporaryOutput.FrameNumber == last && temporaryOutput.Equals(neighbor));
            var continuingTemporary = continuous && temporaryOutput != null;
            temporaryOutput = null;
            if (!continuous)
            {
                RestoreState(n, previous, next);
                if (anchor != null) BootstrapSequence(n - direction, anchor, log);
            }

            if (anchor == null)
            {
                var initial = align(n);
                ResetAnchor(initial);
                BootstrapSequence(n, initial, log);
                log(() => "Predictor: initial alignment");
                return Save(n, initial);
            }

            var cut = CrossesBoundary(n - direction, n);
            if (cut)
            {
                // A montage cut invalidates the residual distribution, NOT the transform.
                ResetSceneState();
            }
            var predicted = repeat(anchor, n);
            foreach (var frame in motionFrames.Keys.Where(frame => (frame - n) * direction < 0).ToArray())
                motionFrames.Remove(frame);
            var tracking = motionFrames.TryGetValue(n, out var planned);
            // A discontinuous residual jump is not a slowly moving local optimum.
            // Confirm it with ONE cheap neighboring Repeat before paying for a global
            // search. A solitary impulse must not trigger independent alignment.
            var jump = lastResidual.HasValue && Valid(lastResidual.Value)
                && Gain(lastResidual.Value, predicted.Diff) > settings.SceneTolerance
                && (cut || !history.Ready || history.UnexpectedRise(predicted.Diff, settings.SceneTolerance));
            var abrupt = jump && ConfirmJump(n, predicted.Diff);
            // A new shot can LOWER the residual of the wrong transform. Compare
            // against the retained interval, not just the immediately preceding
            // frame: gradual transitions need not contain a single large jump.
            var changed = !abrupt && ConfirmLevelChange(n, predicted.Diff);
            var provisionalChange = changed && !history.Ready;
            var suspect = history.Observe(predicted.Diff);
            bool? scanAhead = null;
            bool MotionAhead() => scanAhead ??= HasScanAhead(n);
            if (suspect && !tracking && !scanning && Valid(predicted.Diff) && predicted.Diff <= settings.MaxDiff)
            {
                // Old positive evidence alone must not restart a failed probe.
                // Require support at the current frame and, when available, its
                // contiguous successor. Neither check advances the baseline.
                var following = n + direction;
                var supported = history.SupportsRise(predicted.Diff)
                    && (!InRange(following) || settings.Window == 0 || CrossesBoundary(n, following)
                        || history.SupportsRise(repeat(anchor, following).Diff));
                // Rejecting a residual alarm must not also discard its useful
                // independent lookahead. Keep coarse future observations visible
                // at their own frames; search a trajectory only if geometry agrees.
                if (!supported)
                {
                    // Use the same bounded retry interval as a failed local
                    // trajectory. A sliding endpoint on every alarm frame would
                    // merely replace repeated Scan with repeated Draft searches.
                    var canProbe = !lastMotionProbe.HasValue
                        || Math.Abs(n - lastMotionProbe.Value) >= settings.Window;
                    suspect = canProbe && MotionAhead();
                    if (canProbe && !suspect) lastMotionProbe = n;
                }
            }
            if (cooldown > 0) cooldown--;
            // A nearby independent observation already serves as a self-check,
            // whether it was made on demand or while searching ahead/backward.
            // Local Scan and Repeat do not count as independent observations.
            var periodic = settings.SelfCheck > 0
                && !independentFrames.Keys.Any(frame => Math.Abs(frame - n) < settings.SelfCheck);
            var observed = independentFrames.TryGetValue(n, out var observation);
            var upcoming = !tracking && !scanning && HasUpcomingDiscrepancy(n, predicted);
            var buffered = (pendingConfirmations.Remove((n, direction)) && observed && observation.Full
                && Improves(predicted, observation.Info)) || upcoming;
            // A previously searched current frame needs no new scheduled probe,
            // but its discrepancy must still be considered when the frame arrives.
            var observedDiscrepancy = !tracking && !scanning && observed
                && Improves(predicted, observation.Info);

            // A known cut requests the same check on the new scene, retaining
            // the old transform until a discrepancy has actually been confirmed.
            var selfCheck = periodic || cut || observedDiscrepancy;
            var hard = !Valid(predicted.Diff) || predicted.Diff > settings.MaxDiff;
            var cutJump = cut && Gain(anchor.Diff, predicted.Diff) > settings.SceneTolerance;
            if (tracking || scanning || selfCheck || upcoming || abrupt || changed || suspect || hard || cutJump)
                log(() => $"Predictor: trigger; periodic={periodic}, cut={cut}, observed={observedDiscrepancy}, upcoming={upcoming}, rise={abrupt}, fall={changed}, suspect={suspect}, hard={hard}, scanning={scanning}, tracking={tracking}, cooldown={cooldown}");
            // Backoff suppresses weak repeated probes, not a newly accumulated
            // change in the residual distribution since the last rebase.
            var backoff = cooldown > 0 && !history.AccumulatedShift && (!hard || lastResidual > settings.MaxDiff);
            var requiresCheck = tracking || scanning || selfCheck || buffered || abrupt || changed;
            if (!requiresCheck && (backoff || !suspect && !hard))
            {
                log(() => $"Predictor: repeat; evidence={history.Evidence:F2}");
                return Save(n, predicted);
            }

            // One local probe; escalate only when the local search cannot explain a large
            // residual, or on an explicitly requested independent self-check.
            // Once motion is confirmed, a sharp residual increase may simply be
            // the next movement step. Give the local tracker a chance to explain it.
            var selfCheckOnly = selfCheck && !buffered && !tracking && !scanning && !suspect
                && !abrupt && !changed && !hard && !cutJump;
            if (provisionalChange && !selfCheck && !buffered && !tracking && !scanning && !abrupt && !hard)
            {
                var probe = observed ? observation.Info : draft(n);
                if (SelfCheckPassed(predicted, probe))
                {
                    // The provisional level belongs to the content. Retain the
                    // observations: clearing them would restart warmup and its
                    // diagnostics indefinitely on a noisy stationary scene.
                    history.Rebase();
                    log(() => "Predictor: provisional level draft passed");
                    return Save(n, predicted);
                }
            }
            var draftPassed = false;
            if (selfCheckOnly)
            {
                // Use a cheap independent Draft before refining a self-check:
                // coarse per-frame optima naturally jitter around a stable transform.
                // Agreement alone never justifies a chain of local searches.
                var probe = observed ? observation.Info : draft(n);
                if (SelfCheckPassed(predicted, probe))
                {
                    draftPassed = MotionAhead();
                    if (!draftPassed && !(cut && PrefersNewPoseAtBoundary(n, predicted, probe)))
                    {
                        log(() => $"Predictor: self-check draft passed; repeat={predicted.Diff:F5}, draft={probe.Diff:F5}");
                        return Save(n, predicted);
                    }
                }
            }
            // A passed current-frame Draft needs no full Align just because
            // neighboring geometry suggests motion. Start its local trajectory
            // from the held transform; independent endpoints still validate it.
            var global = !tracking && !draftPassed && (selfCheck || buffered || unverifiedScene || !scanning && (abrupt || changed) || !settings.Scan);
            var candidate = tracking ? repeat(planned, n)
                : global ? (observed && observation.Full ? observation.Info : align(n))
                : scan(anchor, n);
            // Across frames, test scene continuity. Within this frame, compare
            // the local hypothesis with an independent fit using frame tolerances.
            // A residual alarm alone cannot distinguish changed content from a cut.
            if ((scanning || tracking) && !global && SceneSequenceChanged(anchor, candidate))
            {
                var own = IndependentAlignment(n);
                if (!SelfCheckPassed(candidate, own) && Improves(candidate, own)
                    && HasComparableNeighborFit(n, own))
                {
                    candidate = own;
                    global = true;
                    scanning = tracking = false;
                    motionFrames.Clear();
                    motionSign = 0;
                    lastMotionProbe = null;
                    log(() => "Predictor: scene sequence rejected local fit; independent reacquisition");
                }
                // Independent agreement verifies a content change, not motion.
                // Start a new residual baseline without replacing the geometry.
                sceneHistory.Clear();
            }
            var smallCut = global && !scanning && (cut || changed || abrupt) && SelfCheckPassed(predicted, candidate)
                && PrefersNewPoseAtBoundary(n, predicted, candidate);
            if (selfCheckOnly && !draftPassed && !smallCut && SelfCheckPassed(predicted, candidate))
            {
                // A coarse outlier did not survive refinement. Keep stabilization;
                // only an independently observed directed run can justify lookahead.
                if (!MotionAhead())
                {
                    log(() => "Predictor: self-check refinement passed");
                    return Save(n, predicted);
                }
            }
            if (!tracking && !global && (!Valid(candidate.Diff) || candidate.Diff > settings.MaxDiff || failedProbes >= LocalProbeFailureLimit)
                && (!Improves(predicted, candidate) || candidate.Diff > settings.MaxDiff))
            {
                candidate = align(n);
                global = true;
            }
            if (scanning && global && !FitsMotion(predicted, candidate))
            {
                candidate = scan(anchor, n);
                global = false;
            }
            OverlayInfo previousProbe = null;
            bool accepted;
            if (tracking || scanning)
                accepted = Usable(candidate);
            else if (selfCheckOnly || global && !Improves(predicted, candidate))
                accepted = ConfirmSelfCheck(n, predicted, candidate, smallCut);
            else
                accepted = Improves(predicted, candidate) && Confirm(n, predicted, candidate, out previousProbe);
            // Equal residuals at incompatible transforms do not verify a cut
            // (black frames and fades are typical). Reacquire independently when
            // the ordinary diagnostics next find useful evidence.
            if (cut && !accepted && Usable(candidate) && !CloseGeometry(predicted, candidate)
                && Math.Abs(Gain(candidate.Diff, predicted.Diff)) <= GainEpsilon) unverifiedScene = true;
            if (global && SelfCheckPassed(predicted, candidate)) unverifiedScene = false;
            if (!accepted && !tracking && !scanning
                && (hard || global && (!selfCheckOnly || continuingTemporary) && Improves(predicted, candidate)))
            {
                // A local search can improve an unusual frame without finding
                // its true optimum. Independently reacquire before retaining a
                // transform which is already above the diagnostic limit. A useful
                // independent fit below that limit can also serve this frame
                // without becoming the scene anchor. Routine self-checks still
                // need their full interval confirmation.
                if (!global)
                {
                    candidate = align(n);
                    global = true;
                    accepted = Improves(predicted, candidate) && Confirm(n, predicted, candidate, out previousProbe);
                }
                if (!accepted && Improves(predicted, candidate) && HasComparableNeighborFit(n, candidate))
                {
                    // The measured geometry is useful on this frame even when
                    // it cannot represent the surrounding scene. Keep the stable
                    // anchor; repeat this decision for any length of deviations.
                    history.Clear();
                    history.Observe(candidate.Diff);
                    cooldown = failedProbes = 0;
                    log(() => $"Predictor: temporary alignment; repeat={predicted.Diff:F5}, candidate={candidate.Diff:F5}");
                    var saved = Save(n, candidate);
                    temporaryOutput = saved.Clone();
                    return saved;
                }
            }
            // A failed fixed-pose check may be the start of Scan, including
            // at a known cut. Confirm its trajectory before keeping the old pose.
            if (!accepted && !scanning && !abrupt && !changed
                && settings.Scan && settings.Stabilize && predicted.Diff <= settings.MaxDiff
                && MotionAhead()
                && FindMotionAhead(n, candidate) && motionFrames.TryGetValue(n, out planned))
            {
                candidate = repeat(planned, n);
                tracking = true;
                global = false;
                accepted = Usable(candidate);
            }
            log(() => $"Predictor: {(global ? "align" : "scan")}; repeat={predicted.Diff:F5}, " +
                      $"candidate={candidate.Diff:F5}, evidence={history.Evidence:F2}, jump={abrupt}, changed={changed}, tracking={tracking}, accepted={accepted}");

            if (accepted)
            {
                var stablePose = false;
                if ((global || tracking || scanning) && settings.Stabilize && !selfCheckOnly)
                {
                    var independent = candidate;
                    var shared = StabilizeIndependentFits(n, candidate, out stablePose);
                    if (stablePose) candidate = shared;
                    if (!candidate.Equals(independent))
                        log(() => $"Predictor: shared stable pose; own={independent.Diff:F5}, shared={candidate.Diff:F5}");
                }
                // A validated trajectory already proves motion. Other accepted
                // geometry needs adjacent observations to distinguish a static
                // reacquisition from a continuing scan.
                var wasScanning = scanning;
                var continues = settings.Stabilize && settings.Scan && !tracking && !wasScanning && !stablePose
                    && ContinuesMoving(n, candidate);
                if (continues)
                {
                    // Endpoint verification may have supplied independent fits
                    // which were absent from the first stability check. Resolve
                    // their common-pose hypothesis before committing to Scan.
                    var shared = StabilizeIndependentFits(n, candidate, out stablePose);
                    if (stablePose)
                    {
                        candidate = shared;
                        log(() => "Predictor: independent trajectory checks support a shared stable pose");
                    }
                }
                if (continues && global && !stablePose
                    && TrySceneHeadAnchor(n, candidate, out var sceneAnchor))
                {
                    // A useful exceptional first frame is not the scene model.
                    // Reuse the independent trajectory checks before querying
                    // the following common pose; ordinary static cuts stay cheap.
                    ResetSceneState();
                    ResetAnchor(sceneAnchor);
                    var saved = Save(n, candidate);
                    temporaryOutput = saved.Clone();
                    log(() => "Predictor: isolated scene head; common pose retained for following frames");
                    return saved;
                }
                var stopped = (scanning || tracking) && settings.Stabilize && (stablePose
                    || SelfCheckPassed(predicted, candidate) && ScanHasStopped(n, candidate));
                scanning = settings.Scan && (!settings.Stabilize || !stopped && (tracking || wasScanning
                    || !stablePose && continues));
                if (stopped)
                {
                    if (SelfCheckPassed(predicted, candidate))
                    {
                        // Resolve the stop on this frame independently. Keep an
                        // already correct held pose instead of adopting local
                        // jitter, but retain a real final weak movement step.
                        var own = IndependentAlignment(n);
                        if (SelfCheckPassed(predicted, own) && !ImprovesMotion(predicted, own))
                            candidate = predicted;
                        else if (SelfCheckPassed(candidate, own)) candidate = own;
                    }
                    log(() => "Predictor: confirmed Scan stop");
                    RestoreSceneBoundary(n, candidate, true);
                    scanStart = null;
                    motionFrames.Clear();
                    motionSign = 0;
                    lastMotionProbe = null;
                    ResetAnchor(candidate);
                    return Save(n, candidate);
                }
                if (scanning && !wasScanning)
                {
                    scanStart = n;
                    CorrectMotionBehind(n, candidate, log);
                }
                else if (!scanning && !CloseGeometry(anchor, candidate))
                    RestoreSceneBoundary(n, candidate, false, previousProbe);
                if (unverifiedScene)
                {
                    if (!scanning) RestoreUnobservableOnset(n, candidate);
                    unverifiedScene = false;
                }
                ResetAnchor(candidate);
                failedProbes = cooldown = 0;
                return Save(n, candidate);
            }

            // Never CopyFrom a candidate: geometry and its measured Diff stay paired.
            // Rebase after an unproductive probe, then back off to avoid repeated searches
            // on grain, fades, and intrinsically mismatched scenes.
            if (global && (abrupt || changed || hard || cut))
            {
                // A confirmed residual change without a geometry change belongs
                // to the content. Do not keep testing it
                // against a baseline dominated by the preceding shot.
                history.Clear();
                history.Observe(predicted.Diff);
            }
            // A routine self-check must not open a new baseline warmup blind spot.
            else history.Rebase();
            if (!scanning)
            {
                failedProbes = Math.Min(failedProbes + 1, MaxBackoffExponent);
                cooldown = Math.Min(history.Capacity, 1 << failedProbes);
            }
            return Save(n, predicted);
        }

        private void RestoreState(int n, OverlayInfo previous, OverlayInfo next)
        {
            ResetSceneState();
            direction = previous != null || next == null ? 1 : -1;
            anchor = (direction == 1 ? previous : next)?.Clone();
            lastResidual = anchor?.Diff;
            // Rehydrate only contiguous observations of precisely the same transform.
            var seed = new List<double>();
            foreach (var i in NeighborFrames(n, -direction, history.Capacity))
            {
                var info = read(i);
                if (info == null || !info.Equals(anchor) || !Valid(info.Diff)) break;
                seed.Add(info.Diff);
            }
            seed.Reverse();
            foreach (var diff in seed) history.Observe(diff);
        }

        private void ResetSceneState()
        {
            scanStart = null;
            sceneHistory.Clear();
            unverifiedScene = false;
            motionFrames.Clear();
            lastMotionProbe = null;
            motionSign = 0;
            history.Clear();
            cooldown = failedProbes = 0;
            scanning = !settings.Stabilize;
        }

        private void RestoreUnobservableOnset(int n, OverlayInfo reference)
        {
            if (!settings.Correction) return;
            foreach (var frame in NeighborFrames(n, -direction, settings.Window))
            {
                var original = read(frame);
                if (!Usable(original)) break;
                var measured = repeat(reference, frame);
                // Recover ambiguous or worse old fits, but do not impose a
                // static pose where local search provides evidence for motion.
                if (!Usable(measured) || Gain(measured.Diff, original.Diff) < -GainEpsilon
                    || measured.Diff > 0 && Improves(measured, scan(reference, frame))) break;
                measured = measured.Clone();
                measured.FrameNumber = frame;
                measured.Message = "Predictor: restored scene onset";
                write(frame, measured);
            }
        }

        private bool ConfirmJump(int n, double current)
        {
            if (!Valid(current)) return true;
            var frame = n + direction;
            if (settings.Window == 0 || !InRange(frame) || CrossesBoundary(n, frame)) return false;
            var following = repeat(anchor, frame);
            return Valid(following.Diff)
                && Gain(lastResidual.Value, following.Diff) > settings.SceneTolerance;
        }

        private bool HasComparableNeighborFit(int n, OverlayInfo candidate)
        {
            if (settings.Window == 0 || !Usable(candidate) || candidate.Diff > settings.MaxDiff) return false;
            var frame = n + direction;
            if (InRange(frame) && !CrossesBoundary(n, frame))
            {
                var adjacent = repeat(anchor, frame);
                // The next frame may also be displaced. Its independent optimum
                // supplies a residual reference and is reused when that frame arrives.
                if (!Usable(adjacent) || adjacent.Diff > settings.MaxDiff
                    || Gain(candidate.Diff, adjacent.Diff) > settings.SceneTolerance) adjacent = align(frame);
                if (ComparableResidual(adjacent, candidate)) return true;
            }
            // A completed temporary fit can support the next one, including at
            // clip end or immediately before a known boundary. Do not borrow a
            // residual from the old stable shot when forward support is absent.
            var previous = n - direction;
            if (!InRange(previous) || CrossesBoundary(previous, n)) return false;
            var preceding = read(previous);
            return !anchor.Equals(preceding) && ComparableResidual(preceding, candidate);
        }

        // Different images may have different intrinsic residuals. Use the
        // scene-level tolerance here; Improves applies FrameDiffTolerance to
        // competing geometry measured on the SAME image.
        private bool ComparableResidual(OverlayInfo reference, OverlayInfo candidate) =>
            Usable(reference) && reference.Diff <= settings.MaxDiff
            && Gain(reference.Diff, candidate.Diff) <= settings.SceneTolerance;

        private bool TrySceneHeadAnchor(int n, OverlayInfo current, out OverlayInfo common)
        {
            common = null;
            var next = n + direction;
            if (!InRange(next) || settings.Window == 0 || CrossesBoundary(n, next)) return false;
            var own = IndependentAlignment(next);
            if (SelfCheckPassed(repeat(current, next), own)) return false;
            var shared = StabilizeIndependentFits(next, own, out var stable);
            if (!stable || !ComparableResidual(own, current)) return false;
            var measured = repeat(shared, n);
            if (!Usable(measured) || !Improves(measured, current)) return false;
            common = measured;
            return true;
        }

        private OverlayInfo StabilizeIndependentFits(int n, OverlayInfo reference, out bool stable)
        {
            stable = false;
            // A first independent optimum need not be the best common pose.
            // Reuse independently measured neighbors before starting a trajectory.
            // Two stop intervals separate a biased first optimum from search
            // jitter without interpreting a short monotone fragment as motion.
            var inMotion = scanning || motionFrames.ContainsKey(n);
            var context = MinStopObservations * 2;
            var frames = NeighborFrames(n, direction, settings.Window).ToArray();
            if ((!inMotion && frames.Length + 1 < context)
                || !frames.Any(frame => independentFrames.TryGetValue(frame, out var own)
                    && own.Full && !own.Info.Equals(reference) && CloseGeometry(reference, own.Info))) return reference;
            // Existing motion must first have a stationary local tail. Do not
            // independently align a whole window on every moving frame.
            if (inMotion)
            {
                frames = StationaryMotionFrames(n, reference);
                if (frames == null) return reference;
            }
            var ownFits = new List<OverlayInfo> { inMotion ? IndependentAlignment(n) : reference };
            // Judge the distribution over this interval, not every short
            // prefix: one biased initial fit must not establish a trajectory.
            // Every frame is still checked against its own optimum below.
            bool Stationary(int start)
            {
                var tail = ownFits.Skip(start).ToArray();
                for (var component = 0; component < GeometryComponents; component++)
                {
                    var trend = GeometryTrend(tail, component, 0, tail.Length - 1);
                    var residuals = tail.Select((p, i) => Coordinate(p, component) - trend * i).ToArray();
                    var center = ResidualHistory.Median(residuals);
                    var noise = Math.Max(settings.GeometryResolution,
                        3 * ResidualHistory.Median(residuals.Select(p => Math.Abs(p - center))));
                    if (Math.Abs(trend) * (tail.Length - 1) > noise) return false;
                }
                return true;
            }
            bool StationaryTail() => Enumerable.Range(0, Math.Min(inMotion ? 1 : MinScanSteps,
                ownFits.Count - MinStopObservations + 1)).Any(Stationary);

            // A short settling head can dominate the first confirmation interval.
            // Extend that same hypothesis while the independent fits remain close,
            // instead of declaring Scan from an inconclusive short distribution.
            foreach (var frame in frames)
            {
                var own = IndependentAlignment(frame);
                if (!Usable(own) || !CloseGeometry(reference, own)) return reference;
                ownFits.Add(own);
                if (!inMotion && ownFits.Count >= context && StationaryTail()) break;
            }
            // A few settling frames at a cut do not establish a scan. They
            // still have to accept the SAME pose under both frame tolerances.
            // Never discard enough observations to conceal a confirmed run.
            if (inMotion && !GeometryHasStopped(ownFits[0], ownFits, allowJitter: true)) return reference;
            if (!StationaryTail()) return reference;

            var best = reference;
            var bestCost = double.PositiveInfinity;
            // An admissible existing static model has priority over a slightly
            // cheaper independent optimum; otherwise stabilization would drift.
            var poses = !inMotion && Usable(anchor) ? new[] { anchor }.Concat(ownFits) : ownFits;
            foreach (var pose in poses.Distinct())
            {
                var cost = 0.0;
                OverlayInfo current = null;
                foreach (var own in ownFits)
                {
                    var measured = repeat(pose, own.FrameNumber);
                    if (!Usable(measured) || !CloseGeometry(measured, own)
                        || Gain(own.Diff, measured.Diff) > settings.Tolerance)
                    { cost = double.PositiveInfinity; break; }
                    cost += Gain(own.Diff, measured.Diff);
                    if (own.FrameNumber == n) current = measured;
                }
                if (current != null && cost < bestCost - GainEpsilon)
                {
                    bestCost = cost;
                    best = current;
                    if (!inMotion && pose.Equals(anchor)) break;
                    // For a confirmed stop, an admissible pose is sufficient.
                    // Optimizing all pairs over the full motion window is
                    // quadratic and adds no evidence for stabilization.
                    if (inMotion) break;
                }
            }
            stable = !double.IsPositiveInfinity(bestCost);
            return best;
        }

        private bool ContinuesMoving(int n, OverlayInfo reference)
        {
            if (settings.Window < MinScanSteps) return false;
            var bufferedMotion = false;
            // Check whether one transform fits the neighboring frames before
            // searching for a trajectory. Independent fits can still confirm
            // weak motion after a quiet Repeat prefix.
            if (HasStableSupport(n, reference))
            {
                var end = NeighborFrames(n, direction, settings.Window).Last();
                var endpoint = draft(end);
                if (BufferHasOnlyStableScenes(n, end, reference, endpoint, out bufferedMotion)) return false;
                if (!bufferedMotion && (!Usable(endpoint) || endpoint.Equals(reference)
                    || !Improves(repeat(reference, end), endpoint))) return false;
            }
            var samples = new List<OverlayInfo> { reference };
            foreach (var frame in NeighborFrames(n, direction, settings.Window))
            {
                var fixedInfo = repeat(reference, frame);
                var moving = scan(samples.Last(), frame);
                if (!Usable(moving)) return false;
                // A cut can start with one exceptional fit. Keep the next
                // discrepancy visible even if no directed run follows.
                if (samples.Count == 1 && Improves(fixedInfo, moving)
                    && !SelfCheckPassed(fixedInfo, IndependentAlignment(frame)))
                    pendingConfirmations.Add((frame, direction));
                samples.Add(moving);
                // A static reacquisition needs no trajectory search. Once a
                // changing optimum appears, allow weak steps to accumulate.
                if (!bufferedMotion && samples.Count == 2 && moving.Equals(reference))
                {
                    // Very slow motion can share a quantized optimum for several
                    // frames. One independent endpoint gates a longer local search.
                    var end = NeighborFrames(n, direction, settings.Window).Last();
                    var endpoint = draft(end);
                    if (!Usable(endpoint) || endpoint.Equals(reference)
                        || !Improves(repeat(reference, end), endpoint)) return false;
                }
                if (samples.Count <= MinScanSteps
                    || !Improves(fixedInfo, moving)
                    || !DirectedTail(samples, out var begin, out var component, out var sign)) continue;
                var first = samples[begin + 1];
                if (!MatchesMotionEndpoints(first, moving, component, sign)) return false;
                var onset = begin + 1;
                for (var i = begin; i > 0; i--)
                {
                    var delta = sign * (Coordinate(samples[i], component) - Coordinate(samples[i - 1], component));
                    if (delta < -settings.GeometryResolution) break;
                    if (delta > settings.GeometryResolution) onset = i;
                }
                if (HasStationaryPrefix(n, samples, onset, reference))
                {
                    onset = VerifyMotionOnset(samples, onset, reference, component, sign);
                    // A trajectory in the future does not turn its stationary
                    // prefix into Scan. Reuse the measured path when it arrives.
                    for (var i = onset; i < samples.Count; i++)
                        motionFrames[samples[i].FrameNumber] = samples[i].Clone();
                    motionSign = 0; // No evidence for motion behind this onset.
                    return false;
                }
                motionComponent = component;
                motionSign = sign;
                return true;
            }
            return false;
        }

        private void RestoreSceneBoundary(int n, OverlayInfo pose, bool afterScan, OverlayInfo previousProbe = null)
        {
            if (!settings.Correction || !settings.Stabilize) return;
            foreach (var frame in NeighborFrames(n, -direction, settings.Window))
            {
                var saved = read(frame);
                if (!Usable(saved)) break;
                if (CloseGeometry(saved, pose))
                {
                    if (!afterScan || !SelfCheckPassed(repeat(pose, frame), saved)) break;
                    continue;
                }
                var measured = previousProbe?.FrameNumber == frame && pose.Equals(previousProbe)
                    ? previousProbe : repeat(pose, frame);
                if (!(afterScan ? Improves(saved, measured) : ImprovesMotion(saved, measured)))
                {
                    if (afterScan && !saved.NearlyEquals(pose, settings.SceneAreaTolerance))
                        RestorePreCutTail(n, frame);
                    break;
                }
                var restored = measured.Clone();
                restored.FrameNumber = frame;
                restored.Message = "Predictor: restored scene boundary";
                write(frame, restored);
                afterScan = false;
            }
        }

        // A short noisy tail followed by a single jump can look like the
        // beginning of Scan. Only reconsider it once the far side has stopped.
        private void RestorePreCutTail(int n, int lastFrame)
        {
            if (!scanStart.HasValue) return;
            var first = scanStart.Value;
            var beforeScan = read(first - direction);
            var count = (lastFrame - first) * direction + 1;
            if (!Usable(beforeScan) || count < 1 || count >= MinScanSteps || Math.Abs(n - first) > settings.Window
                || !independentFrames.TryGetValue(first, out var own) || !own.Full
                || !own.Info.Equals(beforeScan)) return;
            var tail = new List<OverlayInfo>();
            foreach (var frame in NeighborFrames(first - direction, direction, count))
            {
                var saved = read(frame);
                if (!Usable(saved) || !CloseGeometry(beforeScan, saved)) return;
                var held = repeat(beforeScan, frame);
                if (!Usable(held) || !SelfCheckPassed(held, saved)) return;
                tail.Add(held);
            }
            if (tail.Count != count) return;
            foreach (var held in tail) write(held.FrameNumber, held.Clone());
        }

        private void CorrectMotionBehind(int n, OverlayInfo reference, Action<Func<string>> log)
        {
            if (!settings.Correction || !settings.Stabilize || settings.Window == 0 || motionSign == 0)
            {
                log(() => $"Predictor: correction skipped; enabled={settings.Correction}, " +
                          $"stabilize={settings.Stabilize}, window={settings.Window}, sign={motionSign}");
                return;
            }
            var candidates = new List<(OverlayInfo Original, OverlayInfo Moving)>();
            var previous = reference;
            var directedSteps = 0;
            var reverseSteps = 0;
            var limit = settings.FileBacked ? settings.Frames : settings.Window;
            // As in forward stop detection, a short quantized plateau cannot
            // close a confirmed trajectory. Tiny reverse rounding steps can
            // otherwise make a real staircase look stationary over five fits.
            var stopFrames = Math.Max(MinStopObservations, settings.Window);
            var stopReason = "boundary or limit";
            foreach (var frame in NeighborFrames(n, -direction, limit))
            {
                var original = read(frame);
                // Earlier accepted steps may belong to this same motion. Walk
                // through saved observations, but never invent missing history.
                if (original == null || !Usable(original)) { stopReason = "missing history"; break; }
                var searched = scan(previous, frame);
                if (!Usable(searched)) { stopReason = "unusable Scan"; break; }
                // A failed local trajectory is a boundary, not permission to
                // jump to an unrelated saved pose and continue through a cut.
                if (!FitsMotion(original, searched)) { stopReason = "trajectory rejected by history"; break; }
                var moving = searched;
                var delta = motionSign * (Coordinate(previous, motionComponent) - Coordinate(moving, motionComponent));
                reverseSteps = delta < -GeometryEpsilon ? reverseSteps + 1 : 0;
                if (reverseSteps >= MinScanSteps)
                {
                    candidates.RemoveRange(candidates.Count - reverseSteps + 1, reverseSteps - 1);
                    stopReason = "reversal";
                    break;
                }
                if (delta > GeometryEpsilon) directedSteps++;
                candidates.Add((original, moving));
                previous = moving;
                // Orthogonal search jitter must not extend a trajectory
                // through a held scene with no drift along the motion axis.
                const int support = MinStopObservations * 2;
                if (candidates.Count >= support)
                {
                    var interval = candidates.Skip(candidates.Count - support).ToArray();
                    var axis = interval.Select(p => Coordinate(p.Moving, motionComponent)).ToArray();
                    if (Math.Abs(axis[0] - axis[support - 1]) <= settings.GeometryResolution
                        && interval.All(p => p.Original.Equals(original) && SelfCheckPassed(p.Original, p.Moving))
                        && Math.Abs(GeometryTrend(interval.Select(p => p.Moving).ToArray(),
                            motionComponent, 0, support - 1)) * (support - 1) <= settings.GeometryResolution)
                    {
                        candidates.RemoveRange(candidates.Count - support, support);
                        stopReason = "stationary motion axis";
                        break;
                    }
                }
                if (candidates.Count >= MinStopObservations)
                {
                    var heldTail = candidates.Skip(candidates.Count - MinStopObservations).ToArray();
                    if (heldTail.All(p => p.Original.Equals(heldTail[0].Original)
                        && Math.Abs(Coordinate(p.Moving, motionComponent) - Coordinate(p.Original, motionComponent))
                            <= settings.GeometryResolution
                        && SelfCheckPassed(p.Original, p.Moving)))
                    {
                        candidates.RemoveRange(candidates.Count - MinStopObservations, MinStopObservations);
                        stopReason = "held stationary interval";
                        break;
                    }
                }
                if (candidates.Count < stopFrames) continue;
                var tail = candidates.Skip(candidates.Count - stopFrames).Select(p => p.Moving).ToList();
                if (!tail.All(p => CloseGeometry(tail[0], p)) || !GeometryHasStopped(tail[0], tail)) continue;
                // A compact stationary tail belongs to stabilization, even if
                // its local optimum offers a tiny positive gain on every frame.
                candidates.RemoveRange(candidates.Count - stopFrames, stopFrames);
                stopReason = "stationary tail";
                break;
            }
            // The forward trajectory is already independently confirmed. Even
            // one earlier weak frame can be restored; endpoints are checked below.
            if (candidates.Count == 0 || directedSteps == 0)
            {
                log(() => $"Predictor: correction empty; samples={candidates.Count}, " +
                          $"directed={directedSteps}, component={motionComponent}, sign={motionSign}, stop={stopReason}");
                return;
            }
            // Keep every measured step for trajectory analysis, including a fit
            // marginally worse than the old one. Only replace saved statistics
            // when that frame does not get worse; search jitter on a correctly
            // held static prefix is not a correction. Equal residuals remain
            // admissible on unobservable frames of the confirmed trajectory.
            var corrections = candidates.Where(p => !p.Original.Equals(p.Moving)
                && Math.Abs(Coordinate(p.Moving, motionComponent) - Coordinate(p.Original, motionComponent))
                    > settings.GeometryResolution
                && Gain(p.Moving.Diff, p.Original.Diff) >= -GainEpsilon).ToArray();
            if (corrections.Length == 0)
            {
                log(() => $"Predictor: correction unchanged; samples={candidates.Count}, stop={stopReason}");
                return;
            }
            // A limited reverse search must not walk toward a static optimum
            // after a cut. Validate both ends before writing any past statistics.
            var first = corrections.First().Moving;
            var last = corrections.Last().Moving;
            if (!MatchesIndependent(first, first.FrameNumber)
                || last.FrameNumber != first.FrameNumber && !MatchesIndependent(last, last.FrameNumber))
            {
                log(() => $"Predictor: correction rejected endpoints; from={last.FrameNumber}, " +
                          $"to={first.FrameNumber}, samples={corrections.Length}, stop={stopReason}");
                return;
            }
            foreach (var correction in corrections)
            {
                var info = correction.Moving.Clone();
                info.FrameNumber = correction.Original.FrameNumber;
                info.Message = "Predictor: restored confirmed Scan";
                write(info.FrameNumber, info);
            }
            log(() => $"Predictor: correction; frames={corrections.Length}, " +
                      $"from={corrections.Last().Original.FrameNumber}, to={corrections.First().Original.FrameNumber}");
        }

        private void BootstrapSequence(int n, OverlayInfo initial, Action<Func<string>> log)
        {
            // An isolated first fit is not evidence for a stationary scene.
            // Independently verify the Shake interval before retaining its pose.
            var samples = new List<OverlayInfo> { initial };
            var shake = Math.Max(2, settings.Shake);
            var conflicting = false;
            void Observe(int frame)
            {
                var held = repeat(initial, frame);
                var own = IndependentAlignment(frame);
                samples.Add(own);
                if (!Improves(held, own)) return;
                conflicting = true;
                // There was no established stable scene before this interval.
                // Its useful independent fits need ordinary confirmation, not
                // the long periodic SelfCheck rule for an established scene.
                pendingConfirmations.Add((frame, direction));
            }
            foreach (var frame in NeighborFrames(n, direction, Math.Min(settings.Window, shake - 1)))
                Observe(frame);
            if (!settings.Scan || !conflicting) return;

            // Only conflicting fits justify the longer motion confirmation.
            var required = Math.Max(shake - 1, Math.Max(MinScanSteps, MinStopObservations - 1));
            foreach (var frame in NeighborFrames(n, direction, Math.Min(settings.Window, required)).Skip(samples.Count - 1))
                Observe(frame);
            if (samples.Count <= MinScanSteps || samples.Any(p => !Usable(p))
                || samples.Skip(1).Where((p, i) => SceneSequenceChanged(samples[i], p)).Any()
                || !DirectedRun(samples, 0, samples.Count - 1, out var component, out var sign)
                || GeometryHasStopped(initial, samples, allowJitter: true)) return;

            scanning = true;
            motionComponent = component;
            motionSign = sign;
            CorrectMotionBehind(samples[1].FrameNumber, samples[1], log);
            foreach (var sample in samples.Skip(1)) motionFrames[sample.FrameNumber] = sample.Clone();
            log(() => "Predictor: independently confirmed initial Scan");
        }

        private bool HasStableSupport(int n, OverlayInfo reference)
        {
            var required = Math.Max(2, settings.Shake);
            var observations = 1;
            foreach (var frame in NeighborFrames(n, direction, Math.Min(settings.Window, required - 1)))
            {
                var fixedInfo = repeat(reference, frame);
                if (!Usable(fixedInfo) || fixedInfo.Diff > settings.MaxDiff
                    || Improves(fixedInfo, repeat(anchor, frame))
                    || independentFrames.TryGetValue(frame, out var own) && Improves(fixedInfo, own.Info)) return false;
                observations++;
            }
            return observations >= required;
        }

        private OverlayInfo IndependentAlignment(int frame) =>
            independentFrames.TryGetValue(frame, out var found) && found.Full ? found.Info : align(frame);

        private bool BufferHasOnlyStableScenes(int n, int end, OverlayInfo reference,
            OverlayInfo endpoint, out bool motionEvidence)
        {
            motionEvidence = false;
            // A different far endpoint is only a hint. Walk the buffered fixed
            // hypothesis and investigate its first unexplained residual change.
            var residuals = new ResidualHistory(settings.Window, settings.Bias);
            residuals.Observe(reference.Diff);
            var previousDiff = reference.Diff;
            foreach (var frame in NeighborFrames(n, direction, Math.Abs(end - n)))
            {
                var held = repeat(reference, frame);
                var shift = residuals.LevelShift(held.Diff, 0);
                var alarm = residuals.Observe(held.Diff);
                var stepChange = Valid(previousDiff) ? Gain(previousDiff, held.Diff) : 0;
                var rise = stepChange > settings.SceneTolerance;
                previousDiff = held.Diff;
                var suspect = !Usable(held) || held.Diff > settings.MaxDiff || alarm || shift != 0 || rise
                    || residuals.UnexpectedRise(held.Diff, 0);
                var weak = Usable(held) && held.Diff <= settings.MaxDiff
                    && Math.Abs(stepChange) <= settings.SceneTolerance;
                if (suspect && weak && frame != end)
                {
                    // Before paying for an independent search, require a weak
                    // statistical alarm to be supported now and on the next
                    // contiguous sample, not only by earlier accumulated peaks.
                    // Keep the baseline frozen and reuse this Repeat on arrival.
                    var levelShift = shift != 0 ? shift : residuals.LevelShift(held.Diff, 0);
                    // A retained positive CUSUM must not mask a new dark cut.
                    var risingAlarm = alarm && levelShift >= 0;
                    if (risingAlarm && !residuals.SupportsRise(held.Diff)) continue;
                    var following = repeat(reference, frame + direction);
                    if (Usable(following) && following.Diff <= settings.MaxDiff
                        && !(risingAlarm ? residuals.SupportsRise(following.Diff)
                            : levelShift != 0 && residuals.LevelShift(following.Diff, 0) == levelShift)) continue;
                }
                if (!suspect)
                {
                    if (frame != end) continue;
                    // Preserve the old endpoint decision after checking the
                    // interior: A -> B -> A must not disappear from the buffer.
                    if (Usable(endpoint) && (endpoint.Equals(reference) || !Improves(held, endpoint))) return true;
                }
                OverlayInfo next;
                if (weak && !(independentFrames.TryGetValue(frame, out var known) && known.Full))
                {
                    next = known.Info ?? draft(frame);
                    if (!SelfCheckPassed(held, next)) next = IndependentAlignment(frame);
                }
                else next = IndependentAlignment(frame);
                if (SelfCheckPassed(held, next))
                {
                    residuals.Rebase(); // content changed, not the fixed transform
                    continue;
                }
                if (!Improves(held, next)) return false;
                motionEvidence = true;

                // The last frame before the proposed boundary must independently
                // accept the held pose under the frame tolerances. Subpixel search
                // jitter is not a trajectory. The next pose must also lose on
                // this frame: a gradual drift alone cannot establish a cut.
                var preceding = frame - direction;
                var own = IndependentAlignment(preceding);
                var oldFit = repeat(reference, preceding);
                if (!Usable(oldFit) || oldFit.Diff <= 0 || oldFit.Diff > settings.MaxDiff
                    || !SelfCheckPassed(oldFit, own)
                    || !Improves(repeat(next, preceding), own)) return false;

                // Distinguish two stable poses from a trajectory through them.
                // Only this small confirmation halo may extend beyond the search
                // window; keep its observations cached for the sequential pass.
                var required = Math.Max(2, settings.Shake);
                for (var step = 0; step < required; step++)
                {
                    var neighbor = frame + direction * step;
                    if (!InRange(neighbor) || step > 0 && CrossesBoundary(neighbor - direction, neighbor)) return false;
                    var measured = repeat(next, neighbor);
                    var independent = step == 0 ? next : IndependentAlignment(neighbor);
                    if (!Usable(measured) || measured.Diff <= 0 || measured.Diff > settings.MaxDiff
                        || !SelfCheckPassed(measured, independent)) return false;
                }
                // Refine the independently acquired first pose on its own frame;
                // do not replace a stable scene with a merely coarser global fit.
                var refined = scan(next, frame);
                if (Usable(refined) && refined.Diff < next.Diff)
                {
                    if (!CloseGeometry(next, refined)) return false;
                    for (var step = 1; step < required; step++)
                    {
                        var neighbor = frame + direction * step;
                        if (!SelfCheckPassed(repeat(refined, neighbor), IndependentAlignment(neighbor))) return false;
                    }
                    independentFrames[frame] = (refined.Clone(), true);
                }
                // This is an admission shortcut, not a permanent scene cut:
                // later motion/correction may revisit an initially weak onset.
                pendingConfirmations.Add((frame, direction));
                motionEvidence = false;
                return true;
            }
            return true;
        }

        private bool HasUpcomingDiscrepancy(int n, OverlayInfo predicted)
        {
            if (alternativeFrames.Count == 0) return false;
            // Independent lookahead postpones periodic self-checks. Its useful
            // alternative must therefore remain observable before its own frame
            // arrives: a small cut may leave the held residual level unchanged.
            var end = NeighborFrames(n, direction, settings.Window).DefaultIfEmpty(n).Last();
            foreach (var observation in independentFrames
                .Where(p => alternativeFrames.Contains(p.Key)
                    && (p.Key - n) * direction >= 0 && (end - p.Key) * direction >= 0)
                .OrderBy(p => (p.Key - n) * direction))
            {
                var own = observation.Value.Info;
                if (!Usable(own) || own.Equals(anchor)
                    || own.NearlyEquals(anchor, settings.AreaTolerance)
                    || !own.NearlyEquals(anchor, settings.SceneAreaTolerance)
                    || !Improves(repeat(anchor, observation.Key), own)) continue;
                // Monitor one nearest supported alternative. More distant fits
                // can belong to another scene and need no extra current-frame work.
                return Improves(predicted, repeat(own, n));
            }
            return false;
        }

        private bool HasScanAhead(int n)
        {
            if (!settings.Scan || settings.Window < MinScanSteps || motionFrames.Count != 0
                || lastMotionProbe.HasValue && Math.Abs(n - lastMotionProbe.Value) < settings.Window) return false;
            var end = NeighborFrames(n, direction, settings.Window).DefaultIfEmpty(n).Last();
            if (Math.Abs(end - n) < MinScanSteps) return false;
            // One independent coarse endpoint can reject a static interval cheaply.
            // No local searches, extrapolation, or future statistics are involved.
            var endpoint = draft(end);
            if (!Usable(endpoint) || endpoint.Diff > settings.MaxDiff
                || CloseGeometry(anchor, endpoint)
                || !Improves(repeat(anchor, end), endpoint)) return false;
            alternativeFrames.Add(end);
            var left = anchor;
            var right = endpoint;
            var component = DominantComponent(left, right);
            var resolution = settings.AreaTolerance * Math.Max(anchor.OverlaySize.Width, anchor.OverlaySize.Height);
            var leftStep = 0;
            var rightStep = Math.Abs(end - n);
            // Locate an intermediate geometric state. A static cut has only two
            // plateaus; a scan has ordered states between them, even if it has
            // already stopped at the endpoint. Bisection costs O(log Window) Drafts.
            while (rightStep - leftStep > 1)
            {
                var step = (leftStep + rightStep) / 2;
                var frame = n + direction * step;
                var info = draft(frame);
                if (!Usable(info) || info.Diff > settings.MaxDiff) return false;
                alternativeFrames.Add(frame);
                // Coarse optima jitter in unrelated components. Resolve plateaus
                // along the dominant displacement with geometric uncertainty,
                // not with the numerical epsilon used for a refined trajectory.
                if (Math.Abs(Coordinate(left, component) - Coordinate(info, component)) <= resolution)
                { left = info; leftStep = step; }
                else if (Math.Abs(Coordinate(right, component) - Coordinate(info, component)) <= resolution)
                { right = info; rightStep = step; }
                else return DirectedRun(new[] { left, info, right }, 0, 2, out _, out _);
            }
            return false;
        }

        private bool CloseGeometry(OverlayInfo first, OverlayInfo other) =>
            first.NearlyEquals(other, settings.AreaTolerance)
            && Math.Abs(Coordinate(first, 4) - Coordinate(other, 4))
               <= settings.AreaTolerance * Math.Max(first.OverlaySize.Width, first.OverlaySize.Height);

        private bool FindMotionAhead(int n, OverlayInfo first)
        {
            if (settings.Window < MinScanSteps || !Usable(first) || motionFrames.Count != 0
                || lastMotionProbe.HasValue && Math.Abs(n - lastMotionProbe.Value) < settings.Window) return false;
            lastMotionProbe = n;
            var samples = new List<OverlayInfo> { first };
            foreach (var frame in NeighborFrames(n, direction, settings.Window))
            {
                var moving = scan(samples.Last(), frame);
                if (!Usable(moving)) break;
                samples.Add(moving);
                var gain = Gain(moving.Diff, repeat(anchor, frame).Diff);
                if (samples.Count <= MinScanSteps || gain <= settings.Tolerance) continue;

                // Use the dominant geometric component to confirm a directed
                // run. Small incidental changes in scale/Y must not obscure X.
                if (!DirectedTail(samples, out var begin, out var component, out var sign)) continue;
                begin++;

                // A restricted local search can walk toward a distant optimum
                // after a cut. Verify against independent alignment before
                // treating that artificial walk as a scan trajectory.
                var firstStrong = samples[begin];
                if (!MatchesMotionEndpoints(firstStrong, moving, component, sign)) return false;

                // Restore the weak beginning of this same directed run. Keep
                // flat samples unchanged and stop at a reversal, not Window's
                // arbitrary acceptance threshold. These are provisional search
                // results, not writes to statistics or extrapolated geometry.
                for (var i = begin; i >= 0; i--)
                {
                    var previous = i == 0 ? anchor : samples[i - 1];
                    var delta = sign * (Coordinate(samples[i], component) - Coordinate(previous, component));
                    if (delta < -GeometryEpsilon) break;
                    if (delta > GeometryEpsilon) begin = i;
                }
                if (HasStationaryPrefix(n, samples, begin, anchor))
                    begin = VerifyMotionOnset(samples, begin, anchor, component, sign);
                for (var i = begin; i < samples.Count; i++)
                    motionFrames[samples[i].FrameNumber] = samples[i].Clone();
                motionComponent = component;
                motionSign = sign;
                return true;
            }
            return false;
        }

        private bool HasStationaryPrefix(int n, IReadOnlyList<OverlayInfo> samples, int onset, OverlayInfo reference)
        {
            // Prefer an independent agreement over a noisy local probe at the
            // same frame when deciding whether the prefix was stationary.
            var prefix = samples.Take(onset).Select(sample =>
                independentFrames.TryGetValue(sample.FrameNumber, out var own) && own.Info.Equals(reference)
                    ? own.Info : sample).ToList();
            // A late probe may leave fewer than MinStopObservations ahead of motion.
            // Contiguous saved frames of this exact pose support that same prefix;
            // never borrow evidence across a cut or from the preceding scene.
            foreach (var frame in NeighborFrames(n, -direction, Math.Min(settings.Window, MinStopObservations)))
            {
                var previous = read(frame);
                if (!Usable(previous) || !reference.Equals(previous)) break;
                prefix.Insert(0, previous);
            }
            return prefix.Count >= MinStopObservations && prefix.All(p => CloseGeometry(reference, p))
                && GeometryHasStopped(reference, prefix, allowJitter: true);
        }

        private int VerifyMotionOnset(IReadOnlyList<OverlayInfo> samples, int onset,
            OverlayInfo stable, int component, int sign)
        {
            // Backtracking local steps can include search jitter from the
            // stationary scene. Its independently measured optimum must leave
            // the stable pose before the planned Scan starts.
            while (onset < samples.Count - 1)
            {
                var sample = samples[onset];
                // A useful weak fit already supports onset, even below the
                // ordinary frame tolerance. An unchanged pose needs no search.
                if (sign * (Coordinate(sample, component) - Coordinate(stable, component))
                    > settings.GeometryResolution && ImprovesMotion(repeat(stable, sample.FrameNumber), sample)) break;
                if (Math.Abs(Coordinate(sample, component) - Coordinate(stable, component))
                    <= settings.GeometryResolution) { onset++; continue; }
                var own = IndependentAlignment(samples[onset].FrameNumber);
                if (Usable(own) && sign * (Coordinate(own, component)
                    - Coordinate(stable, component)) > settings.GeometryResolution) break;
                onset++;
            }
            return onset;
        }

        private static bool DirectedTail(IReadOnlyList<OverlayInfo> samples,
            out int begin, out int component, out int sign)
        {
            component = sign = 0;
            for (begin = samples.Count - MinScanSteps - 1; begin >= 0; begin--)
                if (DirectedRun(samples, begin, samples.Count - 1, out component, out sign)) return true;
            return false;
        }

        private static bool DirectedRun(IReadOnlyList<OverlayInfo> samples, int first, int last,
            out int component, out int sign)
        {
            component = DominantComponent(samples[first], samples[last]);
            sign = Math.Sign(Coordinate(samples[last], component) - Coordinate(samples[first], component));
            if (sign == 0) return false;
            var steps = 0;
            for (var i = first + 1; i <= last; i++)
            {
                var delta = sign * (Coordinate(samples[i], component) - Coordinate(samples[i - 1], component));
                if (delta > GeometryEpsilon) steps++;
            }
            return steps >= Math.Min(2, last - first)
                && sign * GeometryTrend(samples, component, first, last) > GeometryEpsilon;
        }

        private static double GeometryTrend(IReadOnlyList<OverlayInfo> samples, int component, int first, int last)
        {
            var slopes = new List<double>();
            for (var i = first; i <= last; i++)
            for (var j = i + 1; j <= last; j++)
                slopes.Add((Coordinate(samples[j], component) - Coordinate(samples[i], component)) / (j - i));
            return ResidualHistory.Median(slopes);
        }

        // All prefixes use the same Theil-Sen estimator. Add each pair once.
        // Two local heaps retain the median; enumerate only as far as needed
        // so a moving prefix can reject a stop without analysing the whole tail.
        internal static IEnumerable<double> GeometryPrefixTrends(IReadOnlyList<double> coordinates)
        {
            var lower = new List<double>(); // negated slopes: max-heap via min-heap
            var upper = new List<double>();
            void Push(List<double> heap, double value)
            {
                var index = heap.Count;
                heap.Add(value);
                while (index > 0)
                {
                    var parent = (index - 1) / 2;
                    if (heap[parent] <= value) break;
                    heap[index] = heap[parent];
                    index = parent;
                }
                heap[index] = value;
            }
            double Pop(List<double> heap)
            {
                var result = heap[0];
                var value = heap[heap.Count - 1];
                heap.RemoveAt(heap.Count - 1);
                if (heap.Count == 0) return result;
                var index = 0;
                while (index * 2 + 1 < heap.Count)
                {
                    var child = index * 2 + 1;
                    if (child + 1 < heap.Count && heap[child + 1] < heap[child]) child++;
                    if (value <= heap[child]) break;
                    heap[index] = heap[child];
                    index = child;
                }
                heap[index] = value;
                return result;
            }
            yield return 0; // no slope for a single observation
            for (var last = 1; last < coordinates.Count; last++)
            {
                for (var first = 0; first < last; first++)
                {
                    var slope = (coordinates[last] - coordinates[first]) / (last - first);
                    if (lower.Count == 0 || slope <= -lower[0]) Push(lower, -slope);
                    else Push(upper, slope);
                    if (lower.Count > upper.Count + 1) Push(upper, -Pop(lower));
                    else if (upper.Count > lower.Count) Push(lower, -Pop(upper));
                }
                yield return lower.Count == upper.Count ? (-lower[0] + upper[0]) / 2 : -lower[0];
            }
        }

        private static int DominantComponent(OverlayInfo first, OverlayInfo last) =>
            Enumerable.Range(0, GeometryComponents).OrderByDescending(i =>
                Math.Abs(Coordinate(last, i) - Coordinate(first, i))).First();

        private static double Coordinate(OverlayInfo info, int component)
        {
            switch (component)
            {
                case 0: return info.Placement.X;
                case 1: return info.Placement.Y;
                case 2: return info.OverlaySize.Width;
                case 3: return info.OverlaySize.Height;
                default: return info.Angle * Math.PI / 180 * Math.Max(info.OverlaySize.Width, info.OverlaySize.Height);
            }
        }

        private bool FitsMotion(OverlayInfo original, OverlayInfo candidate) =>
            Usable(candidate) && (!Valid(original.Diff)
                || Gain(original.Diff, candidate.Diff) <= settings.Tolerance);

        private bool SceneSequenceChanged(OverlayInfo previous, OverlayInfo current) =>
            !Usable(current) || !previous.NearlyEquals(current, settings.SceneAreaTolerance)
            || Valid(previous.Diff) && Math.Abs(Math.Log(Math.Max(1e-9, current.Diff + settings.Bias)
                / Math.Max(1e-9, previous.Diff + settings.Bias))) > Math.Log(1 + settings.SceneTolerance)
            || sceneHistory.LevelShift(current.Diff, 0) != 0;

        private bool ImprovesMotion(OverlayInfo original, OverlayInfo candidate) =>
            Usable(candidate) && !candidate.Equals(original)
            && (!Valid(original.Diff) || Gain(candidate.Diff, original.Diff) > GainEpsilon);

        private bool ScanHasStopped(int n, OverlayInfo first)
            => StationaryMotionFrames(n, first) != null;

        private int[] StationaryMotionFrames(int n, OverlayInfo first)
        {
            // A rejected gain is not evidence of a stop. Inspect searched geometry,
            // including changes too weak to pass FrameDiffTolerance.
            if (!Usable(first) || settings.Window < MinStopObservations - 1) return null;
            var samples = new List<OverlayInfo> { first };
            // Quantized slow motion can have several equal optima in a row.
            // Require the whole available window to support a stationary tail.
            foreach (var frame in NeighborFrames(n, direction, settings.Window))
            {
                var info = scan(samples.Last(), frame);
                if (!Usable(info)) return null;
                if (!CloseGeometry(first, info) || Improves(repeat(first, frame), info))
                {
                    if (samples.Count < MinStopObservations) return null;
                    var next = IndependentAlignment(frame);
                    var preceding = frame - direction;
                    var own = IndependentAlignment(preceding);
                    // A cut separates two fits which work on opposite sides.
                    // A local tracker walking toward a distant optimum does
                    // not establish this boundary by itself.
                    if (!SelfCheckPassed(repeat(first, preceding), own)
                        || !Improves(repeat(first, frame), next)
                        || !Improves(repeat(next, preceding), own)) return null;
                    var required = Math.Max(2, settings.Shake);
                    for (var step = 0; step < required; step++)
                    {
                        var neighbor = frame + direction * step;
                        if (!InRange(neighbor) || step > 0 && CrossesBoundary(neighbor - direction, neighbor)
                            || !SelfCheckPassed(repeat(next, neighbor), IndependentAlignment(neighbor))) return null;
                    }
                    pendingConfirmations.Add((frame, direction));
                    break;
                }
                samples.Add(info);
                // Reject resolved motion early. A short sub-grid oscillation
                // needs the remaining interval to distinguish noise from drift.
                if (samples.Count == MinStopObservations
                    && Enumerable.Range(0, GeometryComponents).Any(component =>
                        Enumerable.Range(1, samples.Count - 1).Any(i =>
                            Math.Abs(Coordinate(samples[i], component) - Coordinate(samples[i - 1], component))
                                > settings.GeometryResolution))
                    && !GeometryHasStopped(first, samples, allowJitter: true)) return null;
            }
            return samples.Count >= MinStopObservations && GeometryHasStopped(first, samples, allowJitter: true)
                ? samples.Skip(1).Select(p => p.FrameNumber).ToArray() : null;
        }

        private bool GeometryHasStopped(OverlayInfo first, List<OverlayInfo> samples, bool allowJitter = false)
        {
            for (var component = 0; component < GeometryComponents; component++)
            {
                if (!allowJitter)
                {
                    // Backward recovery has no established stationary interval:
                    // retain even its weakest directed onset. A long quiet tail
                    // must not hide the moving head in the full-window median.
                    var values = samples.Select(p => Coordinate(p, component)).ToArray();
                    var prefixCount = 0;
                    var positive = false;
                    var negative = false;
                    foreach (var prefixTrend in GeometryPrefixTrends(values))
                    {
                        if (++prefixCount > 1)
                        {
                            var step = values[prefixCount - 1] - values[prefixCount - 2];
                            positive |= step > GeometryEpsilon;
                            negative |= step < -GeometryEpsilon;
                        }
                        if (prefixCount < MinStopObservations) continue;
                        var displacement = values[prefixCount - 1] - Coordinate(first, component);
                        if (positive != negative || Math.Abs(prefixTrend) > GeometryEpsilon
                            && prefixTrend * displacement > GeometryEpsilon * GeometryEpsilon) return false;
                    }
                    continue;
                }
                var trend = GeometryTrend(samples, component, 0, samples.Count - 1);
                var coordinates = samples.Select(p => Coordinate(p, component)).ToArray();
                var forwardStep = false;
                var backwardStep = false;
                var resolvedStep = false;
                for (var i = 1; i < coordinates.Length; i++)
                {
                    var step = coordinates[i] - coordinates[i - 1];
                    forwardStep |= step > GeometryEpsilon;
                    backwardStep |= step < -GeometryEpsilon;
                    resolvedStep |= Math.Abs(step) > settings.GeometryResolution;
                }
                // A single last directed step followed by a long plateau has
                // zero median slope. It still belongs to Scan at this frame.
                if (forwardStep != backwardStep) return false;
                var residuals = coordinates.Select((p, i) => p - trend * i).ToArray();
                var center = ResidualHistory.Median(residuals);
                // Estimate stationary search jitter after removing a possible
                // slow trajectory. This is an engineering noise envelope, not
                // an IID significance test or an absolute subpixel threshold.
                var noise = Math.Max(settings.GeometryResolution,
                    3 * ResidualHistory.Median(residuals.Select(p => Math.Abs(p - center))));
                var count = 0;
                foreach (var prefixTrend in GeometryPrefixTrends(coordinates))
                {
                    if (++count < MinStopObservations) continue;
                    // Sub-grid oscillation can form a short monotone fragment.
                    // Without resolved steps judge its accumulated trend over
                    // the whole interval, rather than this accidental fragment.
                    if (!resolvedStep && count < coordinates.Length) continue;
                    var displacement = Coordinate(samples[count - 1], component) - Coordinate(first, component);
                    // A long static future tail must not hide a moving prefix.
                    if (Math.Abs(prefixTrend) * (count - 1) > noise
                        && prefixTrend * displacement > GeometryEpsilon * GeometryEpsilon) return false;
                }
            }
            return true;
        }

        private bool PrefersNewPoseAtBoundary(int n, OverlayInfo original, OverlayInfo candidate)
        {
            if (!ImprovesMotion(original, candidate)) return false;
            // Compare the two sides of the cut. A pose that also improves the old
            // scene is a refinement of the anchor, not evidence of a transition.
            var previous = read(n - direction);
            if (!Usable(previous) || !previous.Equals(anchor)) return false;
            var alternative = repeat(candidate, previous.FrameNumber);
            return Usable(alternative) && ImprovesMotion(alternative, previous);
        }

        private bool ConfirmSelfCheck(int n, OverlayInfo original, OverlayInfo candidate, bool smallCut)
        {
            var geometryChanged = smallCut || Usable(original) && Usable(candidate)
                && !candidate.NearlyEquals(original, settings.AreaTolerance);
            if (!ImprovesMotion(original, candidate) || !geometryChanged && !Improves(original, candidate)
                || settings.Window + 1 < SelfCheckMinFrames) return false;
            // Self-checks can reveal a small static change invisible to residual
            // alarms. Inspect the entire available window with the SAME transform,
            // not just enough observations to pass ordinary confirmation.
            var observations = 1;
            var requiredGain = geometryChanged ? GainEpsilon : settings.Tolerance;
            foreach (var frame in NeighborFrames(n, direction, settings.Window))
            {
                var old = repeat(original, frame);
                var proposed = repeat(candidate, frame);
                // A geometric discrepancy has its own frame tolerance. A weak
                // gain must persist for this same pose throughout the interval;
                // it is not sufficient evidence for starting a Scan.
                if (!Usable(old) || !Usable(proposed) || Gain(proposed.Diff, old.Diff) <= requiredGain)
                    return false;
                observations++;
            }
            return observations >= SelfCheckMinFrames;
        }

        private bool SelfCheckPassed(OverlayInfo predicted, OverlayInfo probe) =>
            Usable(probe) && probe.NearlyEquals(predicted, settings.AreaTolerance)
            && Gain(probe.Diff, predicted.Diff) <= settings.Tolerance;

        private bool ConfirmLevelChange(int n, double current)
        {
            if (settings.Window == 0) return false;
            // This is an empirical level-shift probe, independent of the hard
            // scene tolerance. A small drop can conceal a different optimum.
            var shift = history.ProvisionalLevelShift(current);
            // Rising residuals already have the trend/local-search path. A fall
            // has no such path and can conceal a completely different optimum.
            if (shift == 0 || history.Ready && shift > 0) return false;
            var frame = n + direction;
            if (!InRange(frame) || CrossesBoundary(n, frame)) return false;
            // A solitary impulse does not justify an independent search. Both
            // observations must depart from the old interval in the same direction.
            return history.ProvisionalLevelShift(repeat(anchor, frame).Diff) == shift;
        }

        private bool Confirm(int n, OverlayInfo original, OverlayInfo candidate, out OverlayInfo previousProbe)
        {
            previousProbe = null;
            if (!Valid(original.Diff)) return true;
            // Compare the competing transforms over a contiguous interval, not
            // independent per-frame optima. Stop the backward walk where support
            // ends; frames from the previous shot must not veto the new shot.
            // Defer any correction until the scene pose is confirmed.
            var gains = new List<double> { Gain(candidate.Diff, original.Diff) };
            foreach (var frame in NeighborFrames(n, -direction, settings.Window))
            {
                var old = read(frame);
                if (old == null || !anchor.Equals(old) || !Valid(old.Diff)) break;
                var proposed = repeat(candidate, frame);
                if (frame == n - direction) previousProbe = proposed;
                if (!Valid(proposed.Diff)) break;
                var gain = Gain(proposed.Diff, old.Diff);
                if (gain <= settings.Tolerance) break;
                gains.Add(gain);
            }
            // Search as far as the configured interval when short evidence is
            // inconclusive. Cached future observations are reused on later calls.
            var required = Math.Min(settings.Window + 1, Math.Max(1, settings.Shake));
            for (var step = 1; step <= settings.Window; step++)
            {
                if (gains.Count >= required && ResidualHistory.Median(gains) > settings.Tolerance) break;
                var frame = n + direction * step;
                if (!InRange(frame) || CrossesBoundary(frame - direction, frame)) break;
                var old = repeat(anchor, frame);
                var proposed = repeat(candidate, frame);
                if (!Valid(old.Diff) || !Valid(proposed.Diff)) return false;
                var gain = Gain(proposed.Diff, old.Diff);
                if (gain < -settings.Tolerance) return false;
                gains.Add(gain);
            }
            return ResidualHistory.Median(gains) > settings.Tolerance;
        }

        private bool Improves(OverlayInfo original, OverlayInfo proposed) =>
            Usable(proposed) && !proposed.Equals(original)
            && (!Valid(original.Diff) || Gain(proposed.Diff, original.Diff) > settings.Tolerance);

        private double Gain(double best, double other) =>
            (other - best) / Math.Max(1e-9, best + settings.Bias);

        private static bool Valid(double value) => value >= 0 && value < double.MaxValue && !double.IsNaN(value);
        private static bool Usable(OverlayInfo info) => info != null && Valid(info.Diff)
            && info.SourceSize.Width > 0 && info.SourceSize.Height > 0
            && info.OverlaySize.Width > 0 && info.OverlaySize.Height > 0;
        private bool MatchesIndependent(OverlayInfo endpoint, int frame)
        {
            var own = align(frame);
            return Usable(own) && endpoint.NearlyEquals(own, settings.AreaTolerance)
                && !(Gain(own.Diff, endpoint.Diff) > settings.Tolerance);
        }

        private bool MatchesMotionEndpoints(OverlayInfo first, OverlayInfo last, int component, int sign) =>
            MatchesIndependent(first, first.FrameNumber) && MatchesIndependent(last, last.FrameNumber)
            // Agreement within a tolerance alone can hide a subpixel artificial
            // walk: the independent optima must also move in the same direction.
            && sign * (Coordinate(independentFrames[last.FrameNumber].Info, component)
                - Coordinate(independentFrames[first.FrameNumber].Info, component)) > GeometryEpsilon;

        private IEnumerable<int> NeighborFrames(int n, int travel, int length)
        {
            for (var step = 1; step <= length; step++)
            {
                var frame = n + travel * step;
                if (!InRange(frame) || CrossesBoundary(frame - travel, frame)) yield break;
                yield return frame;
            }
        }

        private bool InRange(int n) => n >= 0 && n < settings.Frames;
        private bool CrossesBoundary(int a, int b) => InRange(a) && InRange(b) && boundary(Math.Max(a, b));

        private void ResetAnchor(OverlayInfo info)
        {
            if (!Usable(info)) throw new InvalidOperationException("OverlayPredictor: alignment returned no valid geometry");
            anchor = info.Clone(); // immutable in practice: never mutate a cache key's geometry
            history.Clear();
            history.Observe(info.Diff);
        }

        private OverlayInfo Save(int n, OverlayInfo info)
        {
            // The same policy applies to in-memory and file-backed statistics.
            // Keep this check at the write boundary for future interval recovery.
            var existing = settings.Correction ? null : read(n);
            if (existing != null) info = existing;
            if (!Usable(info)) throw new InvalidOperationException($"OverlayPredictor: no valid alignment at frame {n}");
            info = info.Clone();
            info.FrameNumber = n;
            last = n;
            lastResidual = info.Diff;
            sceneHistory.Observe(info.Diff);
            if (existing == null) write(n, info);
            return info;
        }
    }
}
