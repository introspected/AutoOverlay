using System;
using System.Collections.Generic;
using System.Linq;
using AutoOverlay;
using AutoOverlay.Overlay;
using NUnit.Framework;

namespace AutoOverlayTests
{
    [TestFixture]
    public class OverlayPredictorTest
    {
        [TestCase(2)]
        [TestCase(5)]
        [TestCase(31)]
        [TestCase(61)]
        public void PrefixTrendsMatchIndependentPairMedians(int length)
        {
            var random = new Random(731);
            // Flat/quantized jitter, reversals, slow drift, and a moving head
            // followed by a static tail exercise duplicates and both median sizes.
            var sequences = new[]
            {
                Enumerable.Repeat(3.0, length).ToArray(),
                Enumerable.Range(0, length).Select(_ => random.Next(-3, 4) * 0.25).ToArray(),
                Enumerable.Range(0, length).Select(i => Math.Sin(i) + i * 0.00001).ToArray(),
                Enumerable.Range(0, length).Select(i => Math.Min(i, 4) * 0.125).ToArray(),
                Enumerable.Range(0, length).Select(i => -i * 0.00001).ToArray()
            };
            foreach (var coordinates in sequences)
            {
                var actual = OverlayPredictor.GeometryPrefixTrends(coordinates).ToArray();
                for (var count = 2; count <= length; count++)
                {
                    var slopes = new List<double>();
                    for (var i = 0; i < count; i++)
                    for (var j = i + 1; j < count; j++)
                        slopes.Add((coordinates[j] - coordinates[i]) / (j - i));
                    Assert.That(actual[count - 1], Is.EqualTo(OverlayPredictor.ResidualHistory.Median(slopes)),
                        "prefix " + count);
                }
            }
        }

        private sealed class Surface
        {
            public readonly Dictionary<int, OverlayInfo> Stat = new();
            public readonly HashSet<int> Cuts = new();
            public Func<int, double> Position = _ => 0;
            public Func<int, double> Width = _ => 640;
            public Func<int, double> Background = _ => 2;
            public Func<int, double> ErrorWeight = _ => 1;
            public int Repeats, Scans, Aligns, Drafts;
            public readonly List<int> ScanFrames = new();
            public readonly List<int> AlignmentFrames = new();
            public readonly List<int> DraftFrames = new();
            public Func<int, double> DraftOffset = _ => 0;
            public Func<int, double> DraftVerticalOffset = _ => 0;
            public Func<int, double> AlignmentOffset = _ => 0;
            public readonly List<string> Log = new();
            public double ScanRadius = double.PositiveInfinity;
            public Func<int, double> ScanDiffOffset = _ => 0;
            public Func<int, double> ScanOffset = _ => 0;
            public Func<int, double> ScanHeightOffset = _ => 0;
            public readonly OverlayPredictor.Settings Settings = new() { Frames = 200, SelfCheck = 0 };
            public OverlayPredictor Predictor;

            public Surface()
            {
                Predictor = new OverlayPredictor(Settings,
                    n => Stat.TryGetValue(n, out var info) ? info : null,
                    (n, info) => Stat[n] = info,
                    n => { Aligns++; AlignmentFrames.Add(n); return At(n, Position(n) + AlignmentOffset(n)); },
                    (info, n) =>
                    {
                        Repeats++;
                        var measured = At(n, info.Placement.X);
                        measured.Diff += Math.Pow(info.OverlaySize.Width - measured.OverlaySize.Width, 2);
                        measured.Placement = info.Placement;
                        measured.OverlaySize = info.OverlaySize;
                        return measured;
                    },
                    (info, n) =>
                    {
                        Scans++;
                        ScanFrames.Add(n);
                        var found = At(n, Math.Max(info.Placement.X - ScanRadius,
                            Math.Min(info.Placement.X + ScanRadius, Position(n))) + ScanOffset(n));
                        found.OverlaySize = new SizeD(found.OverlaySize.Width, found.OverlaySize.Height + ScanHeightOffset(n));
                        found.Diff += ScanDiffOffset(n);
                        return found;
                    }, Cuts.Contains,
                    n =>
                    {
                        Drafts++;
                        DraftFrames.Add(n);
                        var info = At(n, Position(n) + DraftOffset(n));
                        info.Placement = new Space(info.Placement.X, DraftVerticalOffset(n));
                        return info;
                    });
            }

            private OverlayInfo At(int n, double x)
            {
                Assert.That(n, Is.InRange(0, Settings.Frames - 1));
                return new OverlayInfo
                {
                    FrameNumber = n, SourceSize = new SizeD(640, 360), OverlaySize = new SizeD(Width(n), Width(n) * 9 / 16),
                    Placement = new Space(x, 0), Diff = Background(n) + ErrorWeight(n) * Math.Pow(x - Position(n), 2)
                };
            }

            public OverlayInfo Get(int n) => Predictor.GetOverlayInfo(n, message => Log.Add(n + ": " + message()));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void BetterStablePoseCorrectsBiasedSceneHeadOutsideFrameAreaTolerance(bool correction)
        {
            var surface = new Surface
            {
                Position = n => n < 20 ? 0 : 20,
                AlignmentOffset = n => n == 20 ? 0.8 : 0,
                Background = n => n > 20 ? 1 : 2,
                ErrorWeight = _ => 0.05
            };
            surface.Settings.Correction = correction;
            surface.Settings.SelfCheck = 1;
            for (var n = 0; n < 20; n++) surface.Get(n);
            var issued = surface.Get(20);
            for (var n = 21; n < 30; n++) surface.Get(n);
            Assert.That(issued.Placement.X, Is.EqualTo(20.8));
            Assert.That(surface.Stat[19].Placement.X, Is.Zero);
            Assert.That(surface.Stat[20].Placement.X, Is.EqualTo(correction ? 20 : 20.8));
            Assert.That(surface.Stat[21].Placement.X, Is.EqualTo(20));
        }

        [Test]
        public void SceneHeadWithNormalResidualDoesNotMaskTheFollowingPose()
        {
            var surface = new Surface
            {
                Position = n => n < 20 ? 0 : n == 20 ? 5 : 6,
                Background = n => n > 20 ? 1 : 2
            };
            for (var n = 0; n < 20; n++) surface.Get(n);
            Assert.That(surface.Get(20).Placement.X, Is.EqualTo(5));
            Assert.That(surface.Get(21).Placement.X, Is.EqualTo(6));
            Assert.That(surface.Stat[20].Placement.X, Is.EqualTo(5));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void LateReacquisitionRestoresOnlyTheNewScene(bool correction)
        {
            var surface = new Surface { Position = n => n < 20 ? 0 : 6 };
            surface.Settings.Correction = correction;
            for (var n = 0; n < 20; n++) surface.Get(n);
            var held = surface.Stat[19].Clone();
            held.FrameNumber = 20;
            held.Diff = 38;
            surface.Stat[20] = held;
            for (var n = 21; n < 30; n++) surface.Get(n);
            Assert.That(surface.Stat[19].Placement.X, Is.Zero);
            Assert.That(surface.Stat[20].Placement.X, Is.EqualTo(correction ? 6 : 0));
            Assert.That(surface.Stat[20].Diff, Is.EqualTo(correction ? 2 : 38));
            Assert.That(held.Placement.X, Is.Zero);
        }

        [Test]
        public void StationaryOffsetWithHeightJitterDoesNotExtendALaterHorizontalScan()
        {
            var surface = new Surface
            {
                Position = n => n < 20 ? 0 : 0.25 + Math.Max(0, n - 70),
                ScanHeightOffset = n => n < 70 && n % 3 == 0 ? 0.125 : 0
            };
            surface.Settings.FileBacked = true;
            for (var n = 0; n < 85; n++) surface.Get(n);
            Assert.That(surface.Stat[40].Placement.X, Is.Zero);
            Assert.That(surface.Stat[75].Placement.X, Is.EqualTo(5.25));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FallingResidualReacquiresDistantPoseWithGainJustBelowFrameTolerance(bool reverse)
        {
            int Frame(int time) => reverse ? 199 - time : time;
            // The old pose improves at the cut, yet the new one wins by only 6.8%.
            const double shift = 90;
            var surface = new Surface
            {
                Position = n => Frame(n) < 30 ? 0 : shift,
                Background = n => Frame(n) < 30 ? 2.04637 : 1.36999,
                ErrorWeight = _ => (1.56543 - 1.36999) / (shift * shift),
                ScanRadius = 3
            };
            for (var time = 0; time < 65; time++)
            {
                var frame = Frame(time);
                var issued = surface.Get(frame);
                Assert.That(issued.Placement.X, Is.EqualTo(surface.Position(frame)), "issued " + frame);
                Assert.That(issued.Diff, Is.EqualTo(surface.Background(frame)).Within(1e-9));
            }
            foreach (var pair in surface.Stat)
                Assert.That(pair.Value.Placement.X, Is.EqualTo(surface.Position(pair.Key)), "saved " + pair.Key);
        }

        [Test]
        public void CloseScenesRequireSustainedSupportEvenInsideBothTolerances(
            [Values] bool reverse, [Values] bool isolated, [Values] bool knownCut)
        {
            int Time(int n) => reverse ? 199 - n : n;
            var surface = new Surface
            {
                Position = n => Time(n) == 30 || !isolated && Time(n) > 30 ? 0.375 : 0,
                Background = n => !knownCut && Time(n) < 30 ? 2.5 : 2,
                // The coarse estimate is rounded. Only the refined pose should be saved.
                DraftOffset = n => Time(n) == 30 ? 0.125 : 0
            };
            if (knownCut) surface.Cuts.Add(reverse ? 170 : 30);
            for (var time = 0; time < 70; time++)
            {
                var frame = reverse ? 199 - time : time;
                var expected = isolated ? 0 : surface.Position(frame);
                Assert.That(surface.Get(frame).Placement.X, Is.EqualTo(expected), "issued " + time);
            }
            foreach (var pair in surface.Stat)
                Assert.That(pair.Value.Placement.X, Is.EqualTo(isolated ? 0 : surface.Position(pair.Key)), "saved " + pair.Key);
            Assert.That(surface.Aligns, Is.LessThanOrEqualTo(3), "bootstrap and one boundary refinement");
            Assert.That(surface.Scans, Is.Zero, "a static change needs no trajectory search");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SmallStepAtCutCanBeTheStartOfAnAcceleratingScan(bool reverse)
        {
            int Time(int n) => reverse ? 199 - n : n;
            var surface = new Surface
            {
                Position = n => 0.125 * Math.Min(16, Math.Max(0, Time(n) - 29))
                    + 2 * Math.Max(0, Math.Min(15, Time(n) - 45))
            };
            surface.Settings.GeometryResolution = 0.0625;
            surface.Cuts.Add(reverse ? 170 : 30);
            for (var time = 0; time < 80; time++)
            {
                var frame = reverse ? 199 - time : time;
                Assert.That(surface.Get(frame).Placement.X, Is.EqualTo(surface.Position(frame)), "issued " + time);
            }
            foreach (var pair in surface.Stat)
                Assert.That(pair.Value.Placement.X, Is.EqualTo(surface.Position(pair.Key)), "saved " + pair.Key);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SmoothScanRecoversWeakOnsetAndTracksDecelerationToRest(bool reverse)
        {
            int Frame(int time) => reverse ? 199 - time : time;
            var surface = new Surface
            {
                Position = n =>
                {
                    var t = Math.Max(0, Math.Min(1, (Frame(n) - 20) / 140.0));
                    return 4 * t * t * (3 - 2 * t);
                }
            };
            surface.Settings.FileBacked = true;
            var issued = Enumerable.Range(0, 200).Select(time => surface.Get(Frame(time))).ToArray();
            for (var time = 0; time < issued.Length; time++)
            {
                var frame = Frame(time);
                var expected = surface.Position(frame);
                if (time <= 20 || time >= 90)
                    Assert.That(issued[time].Placement.X, Is.EqualTo(expected).Within(1e-9), "issued " + time);
                Assert.That(surface.Stat[frame].Placement.X, Is.EqualTo(expected).Within(1e-9), "saved " + time);
                Assert.That(surface.Stat[frame].Diff, Is.EqualTo(2).Within(1e-9), "saved Diff " + time);
            }
        }

        [TestCase(0)]
        [TestCase(2)]
        [TestCase(5)]
        [TestCase(10)]
        public void ZoomWithOrWithoutPanStopsAtTheFinalScale(int step)
        {
            var surface = new Surface
            {
                Position = n => step * Math.Min(n, 20),
                Width = n => 640 + Math.Min(n, 20)
            };
            for (var n = 0; n < 60; n++)
            {
                var issued = surface.Get(n);
                Assert.That(issued.Placement.X, Is.EqualTo(surface.Position(n)), "issued " + n);
                Assert.That(issued.OverlaySize.Width, Is.EqualTo(surface.Width(n)), "issued width " + n);
            }
            var searches = surface.Scans + surface.Aligns + surface.Drafts;
            for (var n = 60; n < 80; n++) surface.Get(n);
            Assert.That(surface.Scans + surface.Aligns + surface.Drafts, Is.EqualTo(searches), "stationary tail");
            foreach (var pair in surface.Stat)
            {
                Assert.That(pair.Value.Placement.X, Is.EqualTo(surface.Position(pair.Key)), "saved " + pair.Key);
                Assert.That(pair.Value.OverlaySize.Width, Is.EqualTo(surface.Width(pair.Key)), "saved width " + pair.Key);
            }
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void FutureScanDoesNotClaimAnOrthogonalFitImprovementAsItsOnset(bool reverse, bool fileBacked)
        {
            int Time(int n) => reverse ? 199 - n : n;
            var surface = new Surface
            {
                Position = n => Time(n) < 61 ? 0 : 2 + (Math.Min(Time(n), 90) - 61) * 0.5,
                ScanOffset = n => Time(n) > 31 && Time(n) < 61 ? (Time(n) - 31) * 0.00001 : 0,
                ScanHeightOffset = n => Time(n) > 31 && Time(n) < 61 ? 0.25 : 0,
                ScanDiffOffset = n => Time(n) > 31 && Time(n) < 61 ? -0.01 : 0
            };
            surface.Settings.Window = 50;
            surface.Settings.SelfCheck = 30;
            surface.Settings.GeometryResolution = 0.125;
            surface.Settings.FileBacked = fileBacked;
            for (var time = 0; time < 105; time++)
            {
                var frame = reverse ? 199 - time : time;
                var current = surface.Get(frame);
                if (time < 61)
                {
                    Assert.That(current.Placement.X, Is.Zero, "issued time " + time);
                    Assert.That(current.OverlaySize.Height, Is.EqualTo(360), "issued time " + time);
                }
                else if (time <= 90)
                    Assert.That(current.Placement.X, Is.EqualTo(surface.Position(frame)).Within(1e-8), "time " + time);
            }
            for (var time = 0; time < 61; time++)
            {
                var saved = surface.Stat[reverse ? 199 - time : time];
                Assert.That(saved.Placement.X, Is.Zero, "saved time " + time);
                Assert.That(saved.OverlaySize.Height, Is.EqualTo(360), "saved time " + time);
            }
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void BackwardCorrectionDoesNotCrossAFailedLocalSearchIntoAStableScene(bool reverse, bool fileBacked)
        {
            int Time(int n) => reverse ? 199 - n : n;
            var surface = new Surface
            {
                Position = n => Time(n) < 70 ? 0 : 10 + (Math.Min(Time(n), 100) - 70) * 0.1,
                ScanRadius = 0.25,
                ScanOffset = n => Time(n) < 70 && Time(n) % 2 == 0 ? 0.0002 : 0,
                ScanDiffOffset = n => Time(n) < 70 ? -0.01 : 0
            };
            surface.Settings.FileBacked = fileBacked;
            surface.Settings.GeometryResolution = 0.125;
            for (var time = 0; time < 130; time++) surface.Get(reverse ? 199 - time : time);
            for (var time = 0; time < 70; time++)
            {
                var saved = surface.Stat[reverse ? 199 - time : time];
                Assert.That(saved.Placement.X, Is.Zero, "time " + time);
                Assert.That(saved.Diff, Is.EqualTo(2), "time " + time);
            }
            Assert.That(surface.Log.Any(message => message.Contains("scanning=True")), Is.True);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void StaticPauseBeforeANewSceneStopsScanWithoutChangingTheHeldPose(bool reverse)
        {
            int Time(int n) => reverse ? 199 - n : n;
            var surface = new Surface
            {
                Position = n => Time(n) < 20 ? 0 : Time(n) < 40 ? 4 + Time(n) - 20 : Time(n) < 61 ? 24 : 80,
                ScanOffset = n => Time(n) >= 40 && Time(n) < 61 ? 0.1 * Math.Sin(Time(n)) : 0,
                ScanDiffOffset = n => Time(n) >= 40 && Time(n) < 61 ? -0.01 : 0
            };
            surface.Settings.Window = 50;
            surface.Settings.GeometryResolution = 0.125;
            // The last moving frame is exact; later searches jitter around it.
            surface.ScanOffset = n => Time(n) > 40 && Time(n) < 61 ? 0.1 * Math.Sin(Time(n)) : 0;
            for (var time = 0; time < 90; time++)
            {
                var frame = reverse ? 199 - time : time;
                var current = surface.Get(frame);
                if (time >= 40 && time < 61)
                    Assert.That(current.Placement.X, Is.EqualTo(24), "issued time " + time + "\n" + string.Join("\n", surface.Log));
            }
            for (var time = 40; time < 61; time++)
                Assert.That(surface.Stat[reverse ? 199 - time : time].Placement.X, Is.EqualTo(24), "saved time " + time);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AnIsolatedSceneHeadUsesItsOwnFitWithoutStartingScanOnTheStableTail(bool reverse)
        {
            int Time(int n) => reverse ? 199 - n : n;
            var surface = new Surface
            {
                Position = n => Time(n) < 30 ? 0 : Time(n) == 30 ? 10.75 : 10,
                // Two ordered search errors after the exceptional head must
                // not establish a trajectory through the stationary scene.
                AlignmentOffset = n => Time(n) >= 34 && Time(n) <= 35 ? -0.25 : 0,
                ScanOffset = n => Time(n) >= 34 && Time(n) <= 35 ? -0.25 : 0
            };
            surface.Settings.Window = 50;
            for (var time = 0; time < 80; time++)
            {
                var frame = reverse ? 199 - time : time;
                Assert.That(surface.Get(frame).Placement.X, Is.EqualTo(surface.Position(frame)), "issued time " + time);
            }
            for (var time = 31; time < 80; time++)
                Assert.That(surface.Stat[reverse ? 199 - time : time].Placement.X, Is.EqualTo(10), "saved time " + time);
            Assert.That(surface.Log.Any(message => message.Contains("scanning=True")), Is.False);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void NearbyStableScenesDoNotBecomeAnOrderedScan(bool reverse)
        {
            int Time(int n) => reverse ? 199 - n : n;
            var surface = new Surface
            {
                Position = n => Time(n) < 30 ? 0 : Time(n) < 75 ? 10 : Time(n) < 120 ? 10.5 : 11,
                ErrorWeight = _ => 4
            };
            surface.Settings.Window = 50;
            surface.Settings.SceneTolerance = 0.25;
            for (var time = 0; time < 170; time++)
            {
                var frame = reverse ? 199 - time : time;
                Assert.That(surface.Get(frame).Placement.X, Is.EqualTo(surface.Position(frame)), "issued time " + time);
            }
            foreach (var pair in surface.Stat)
                Assert.That(pair.Value.Placement.X, Is.EqualTo(surface.Position(pair.Key)), "saved time " + Time(pair.Key));
            Assert.That(surface.Log.Any(message => message.Contains("scanning=True")), Is.False);
        }

        [TestCase(0.004, true)]
        [TestCase(0.0001, false)]
        public void IndependentSubpixelJitterChoosesOneCompatibleStablePose(double areaTolerance, bool stabilize)
        {
            var jitter = new[] { 0.75, 0, 0.25, 0, 0.25, 0.75, 0.5, 0.25, 0.25, 0.75 };
            var surface = new Surface
            {
                Position = n => n < 30 ? 0 : 10 + (n < 40 ? jitter[n - 30] : 0.25),
                ErrorWeight = _ => 0.5
            };
            surface.Settings.AreaTolerance = areaTolerance;
            surface.Settings.Tolerance = 0.05;
            surface.Get(29);
            var stable = surface.Get(30).Clone();
            var unchanged = true;
            for (var n = 31; n < 60; n++)
                unchanged &= surface.Get(n).Equals(stable);
            Assert.That(unchanged, Is.EqualTo(stabilize));
            Assert.That(surface.Stat.Where(p => p.Key >= 30).All(p => p.Value.Equals(stable)), Is.EqualTo(stabilize));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void UpcomingIndependentFitDetectsASmallCutWithoutAResidualAlarm(bool reverse)
        {
            int Time(int frame) => reverse ? 129 - frame : frame;
            var surface = new Surface
            {
                Position = n => Time(n) < 40 ? 0 : Time(n) < 56 ? 2 : 7,
                Background = n => Time(n) < 40 ? 4 : Time(n) < 56 ? 2.8 : 2,
                ErrorWeight = _ => 0.3,
                ScanRadius = 0.25
            };
            surface.Settings.Frames = 130;
            surface.Settings.Window = 50;
            surface.Settings.SelfCheck = 20;
            for (var step = 15; step < 56; step++)
            {
                var n = reverse ? 129 - step : step;
                var result = surface.Get(n);
                Assert.That(result.Placement.X, Is.EqualTo(step < 40 ? 0 : 2),
                    "frame " + n + "\n" + string.Join("\n", surface.Log));
                Assert.That(surface.Stat.Count, Is.EqualTo(step - 14), "lookahead must not save future statistics");
            }
        }

        [TestCase(3)]
        [TestCase(5)]
        public void SettlingIndependentOptimaDoNotStartScanInAStableScene(int settling)
        {
            var surface = new Surface
            {
                Position = n => n < 30 ? 0 : n < 60 ? 10 : 30,
                AlignmentOffset = n => n >= 30 && n < 30 + settling ? 0.25 : 0,
                ScanOffset = n => n >= 30 && n < 30 + settling ? 0.25 : 0,
                ErrorWeight = _ => 0.5
            };
            surface.Settings.GeometryResolution = 0.125;
            surface.Settings.Window = 50;
            surface.Get(29);
            var pose = surface.Get(30).Clone();
            for (var n = 31; n < 60; n++)
                Assert.That(surface.Get(n).Equals(pose), Is.True, "frame " + n);
            Assert.That(surface.Stat.Where(p => p.Key >= 30).All(p => p.Value.Equals(pose)), Is.True);
        }

        [TestCase(false, 1, false)]
        [TestCase(false, 2, false)]
        [TestCase(true, 1, false)]
        [TestCase(true, 2, false)]
        [TestCase(false, 1, true)]
        [TestCase(false, 2, true)]
        [TestCase(true, 1, true)]
        [TestCase(true, 2, true)]
        public void TransientSceneHeadDoesNotKeepAStationaryTailInScan(bool cold, int transientFrames, bool shortScene)
        {
            var surface = new Surface
            {
                Position = n => n < 30 ? 0 : shortScene && n >= 50 ? 25 : n < 30 + transientFrames ? 12 - (n - 30) : 10 + ((n % 4 == 0) ? 0.25 : 0),
                ErrorWeight = _ => 0.5
            };
            surface.Settings.AreaTolerance = 0.004;
            surface.Settings.Tolerance = 0.05;
            if (!cold) surface.Get(29);
            for (var n = 30; n < 30 + transientFrames; n++) surface.Get(n);
            var transient = surface.Stat[30].Clone();
            var stable = surface.Get(30 + transientFrames).Clone();
            for (var n = 31 + transientFrames; n < (shortScene ? 50 : 65); n++)
            {
                Assert.That(surface.Get(n).Equals(stable), Is.True, "stable tail " + n);
                Assert.That(surface.Stat[n].Diff, Is.LessThanOrEqualTo(2 + 3.5 * surface.Settings.Tolerance));
            }
            Assert.That(surface.Stat[30].Equals(transient), Is.True, "incompatible head must retain its useful fit");
            Assert.That(surface.Stat.Where(p => p.Key >= 30 + transientFrames).All(p => p.Value.Equals(stable)), Is.True);
        }

        [TestCase(0.2)]
        [TestCase(0.5)]
        public void DirectedNewSceneHeadIsNotDiscardedAsSettling(double step)
        {
            var surface = new Surface { Position = n => n < 30 ? 0 : 10 + step * Math.Min(n - 30, 8) };
            surface.Settings.FileBacked = true;
            surface.Get(29);
            for (var n = 30; n < 65; n++) surface.Get(n);
            for (var n = 30; n < 39; n++)
                Assert.That(surface.Stat[n].Placement.X, Is.EqualTo(surface.Position(n)).Within(1e-8), "motion " + n + "\n" + string.Join("\n", surface.Log));
        }

        [TestCase(3, true)]
        [TestCase(2, false)]
        public void ShortScanNeedsEnoughStepsBeforeTheNextCut(int steps, bool canConfirm)
        {
            var nextCut = 31 + steps;
            var surface = new Surface { Position = n => n >= 30 && n < nextCut ? 2 * (n - 30) : 0 };
            surface.Cuts.Add(30);
            surface.Cuts.Add(nextCut);
            for (var n = 0; n <= 30; n++)
                Assert.That(surface.Get(n).Placement.X, Is.Zero);

            Assert.That(surface.ScanFrames.Any(), Is.EqualTo(canConfirm));
            Assert.That(surface.AlignmentFrames, Is.All.LessThan(nextCut));
            Assert.That(surface.DraftFrames, Is.All.LessThan(nextCut));
            Assert.That(surface.ScanFrames, Is.All.LessThan(nextCut));
            if (canConfirm)
                for (var n = 31; n < nextCut; n++)
                    Assert.That(surface.Get(n).Placement.X, Is.EqualTo(surface.Position(n)));
        }

        [TestCase(5, true)]
        [TestCase(4, false)]
        public void ShortStationaryTailOnlyStopsScanWithEnoughObservations(int observations, bool canStop)
        {
            var surface = new Surface { Position = n => Math.Min(n, 10) };
            surface.Settings.Frames = 11 + observations;
            for (var n = 0; n < 12; n++)
                Assert.That(surface.Get(n).Placement.X, Is.EqualTo(surface.Position(n)));
            var searches = surface.Scans + surface.Aligns + surface.Drafts;
            for (var n = 12; n < surface.Settings.Frames; n++)
                Assert.That(surface.Get(n).Placement.X, Is.EqualTo(10));
            var extraSearches = surface.Scans + surface.Aligns + surface.Drafts - searches;
            if (canStop) Assert.That(extraSearches, Is.Zero);
            else Assert.That(extraSearches, Is.Positive);
        }

        [TestCase(false, 200)]
        [TestCase(true, 200)]
        [TestCase(false, 4)]
        [TestCase(true, 4)]
        public void ColdStartMotionIsIndependentlyConfirmedBeforeTheNextOutput(bool reverse, int frames)
        {
            var surface = new Surface { Position = n => n * 2, ScanRadius = 3 };
            surface.Settings.Frames = frames;
            for (var i = 0; i < Math.Min(20, frames); i++)
            {
                var n = reverse ? frames - 1 - i : i;
                Assert.That(surface.Get(n).Placement.X, Is.EqualTo(surface.Position(n)), "issued " + n);
                Assert.That(surface.Stat.Count, Is.EqualTo(i + 1), "bootstrap must not save future frames");
            }
            foreach (var pair in surface.Stat)
                Assert.That(pair.Value.Placement.X, Is.EqualTo(surface.Position(pair.Key)), "saved " + pair.Key);
        }

        [TestCase(0.25, 10, true)]
        [TestCase(1000000, 0.004, true)]
        [TestCase(1000000, 10, false)]
        public void SceneBoundsWorkIndependentlyBeforeStatisticalWarmup(
            double diffTolerance, double areaTolerance, bool reacquire)
        {
            var surface = new Surface { Position = n => n < 5 ? 0 : 100, ScanRadius = 3 };
            surface.Settings.Stabilize = false;
            surface.Settings.MaxDiff = 100000000;
            surface.Settings.SceneTolerance = diffTolerance;
            surface.Settings.SceneAreaTolerance = areaTolerance;
            for (var n = 0; n < 5; n++) surface.Get(n);
            Assert.That(surface.Get(5).Placement.X == 100, Is.EqualTo(reacquire));
            Assert.That(surface.AlignmentFrames.Contains(5), Is.EqualTo(reacquire));
        }

        [Test]
        public void ZeroResidualAndZeroBiasDoNotForceSceneReacquisition()
        {
            var surface = new Surface { Background = _ => 0 };
            surface.Settings.Bias = 0;
            surface.Settings.Stabilize = false;
            for (var n = 0; n < 30; n++) surface.Get(n);
            Assert.That(surface.Aligns, Is.EqualTo(2));
        }

        [TestCase(0.02, true)]
        [TestCase(0.2, false)]
        public void SignificantSmallResidualDropProbesButFrameToleranceDecides(double frameTolerance, bool change)
        {
            var surface = new Surface
            {
                Position = n => n < 30 ? 0 : 10,
                Background = n => n < 30 ? 2 : 1.6,
                ErrorWeight = _ => 0.001
            };
            surface.Settings.MaxDiff = 1000000;
            surface.Settings.SceneTolerance = 0.5;
            surface.Settings.Tolerance = frameTolerance;
            surface.Settings.Frames = 32;
            for (var n = 0; n < 30; n++) surface.Get(n);
            Assert.That(surface.Get(30).Placement.X, Is.EqualTo(change ? 10 : 0));
        }

        [TestCase(0.25, 10, true)]
        [TestCase(1000000, 0.004, true)]
        [TestCase(1000000, 10, true)]
        public void SceneSequenceDiagnosticsTriggerReacquisitionBelowMaxDiff(
            double diffTolerance, double areaTolerance, bool reacquire)
        {
            var surface = new Surface { Position = n => n < 30 ? n : 100, ScanRadius = 3 };
            surface.Settings.MaxDiff = 100000000;
            surface.Settings.SceneTolerance = diffTolerance;
            surface.Settings.SceneAreaTolerance = areaTolerance;
            // Relaxed scene limits must still allow an empirical anomaly probe.
            for (var n = 0; n < 30; n++) surface.Get(n);
            var result = surface.Get(30);
            Assert.That(result.Placement.X == 100, Is.EqualTo(reacquire));
            Assert.That(surface.AlignmentFrames.Contains(30), Is.EqualTo(reacquire));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SceneJumpDuringScanReacquiresAnIndependentAdmissibleFit(bool moving)
        {
            var surface = new Surface
            {
                Position = n => n < 30 ? n : 100 + (moving ? n - 30 : 0),
                ScanRadius = 3
            };
            for (var n = 0; n < 70; n++)
            {
                var info = surface.Get(n);
                if (n >= 30) Assert.That(info.Placement.X, Is.EqualTo(surface.Position(n)).Within(1e-9), "issued " + n);
            }
            for (var n = 30; n < 70; n++)
                Assert.That(surface.Stat[n].Placement.X, Is.EqualTo(surface.Position(n)).Within(1e-9), "saved " + n);
        }

        [TestCase(10, 1)]
        [TestCase(10, 3)]
        [TestCase(20, 3)]
        public void BufferedShortStableScenesAreSeparatedWithoutTrajectorySearch(int length, int shake)
        {
            var surface = new Surface { Position = n => n < 30 ? 0 : 10 + 10 * ((n - 30) / length) };
            surface.Settings.Window = 50;
            surface.Settings.Shake = shake;
            for (var n = 29; n < 30 + length * 3; n++)
                Assert.That(surface.Get(n).Placement.X, Is.EqualTo(surface.Position(n)), "frame " + n);
            Assert.That(surface.Scans, Is.EqualTo(3), "one refinement per verified transition, no trajectory chain");
            Assert.That(surface.Stat.Keys, Is.EquivalentTo(Enumerable.Range(29, length * 3 + 1)),
                "buffer analysis must not write future statistics");
        }

        [Test]
        public void BufferedBoundaryRetainsWeakMovementBeforeTheNewStablePose()
        {
            var surface = new Surface
            {
                // Strong motion establishes Scan before its weak ending and
                // the separate jump to another stationary scene.
                Position = n => n < 30 ? 0 : n < 34 ? 10 + .5 * (n - 30)
                    : n < 40 ? 11.5 + .02 * (n - 33) : 20
            };
            surface.Settings.Window = 50;
            surface.Settings.Shake = 3;
            for (var n = 29; n < 60; n++)
                Assert.That(surface.Get(n).Placement.X, Is.EqualTo(surface.Position(n)).Within(1e-9), "frame " + n);
        }

        [Test]
        public void UnconfirmedWeakDriftBeforeACutDoesNotStartTrajectorySearch()
        {
            var surface = new Surface
            {
                Position = n => n < 30 ? 0 : n < 40 ? 10 + .02 * Math.Max(0, n - 33) : 20
            };
            surface.Settings.Window = 50;
            surface.Settings.Shake = 3;
            for (var n = 29; n < 60; n++)
                Assert.That(surface.Get(n).Placement.X, Is.EqualTo(n < 30 ? 0 : n < 40 ? 10 : 20), "frame " + n);
            Assert.That(surface.ScanFrames.Any(n => n >= 30 && n < 40), Is.False,
                "a strong cut to another scene does not confirm the preceding weak drift as Scan");
        }

        [Test]
        public void BufferedMovingNextSegmentRetainsDetailedTrajectorySearch()
        {
            var surface = new Surface
            {
                Position = n => n < 30 ? 0 : n < 40 ? 10 : 20 + .5 * Math.Min(10, n - 40)
            };
            surface.Settings.Window = 50;
            surface.Settings.Shake = 3;
            for (var n = 29; n < 70; n++)
                Assert.That(surface.Get(n).Placement.X, Is.EqualTo(surface.Position(n)).Within(1e-9), "frame " + n);
            Assert.That(surface.Scans, Is.GreaterThan(0));
        }

        [Test]
        public void BufferedLowResidualReturningScenesReuseTheirVerifiedTransitions()
        {
            var surface = new Surface
            {
                Position = n => n < 30 ? 0 : n < 40 ? 10 : n < 50 ? 20 : n < 80 ? 10 : 20,
                ErrorWeight = _ => .002
            };
            surface.Settings.Window = 50;
            surface.Settings.Shake = 3;
            surface.Settings.Tolerance = .05;
            surface.Cuts.Add(30);
            for (var n = 29; n < 100; n++)
                Assert.That(surface.Get(n).Placement.X, Is.EqualTo(surface.Position(n)), "frame " + n);
            Assert.That(surface.Scans, Is.EqualTo(3), "one refinement per verified transition");
        }

        [Test]
        public void BufferedBoundaryVerificationDoesNotCrossAKnownCut()
        {
            var surface = new Surface { Position = n => n < 30 ? 0 : n < 38 ? 10 : n < 40 ? 20 : 30 };
            surface.Settings.Window = 50;
            surface.Settings.Shake = 3;
            surface.Cuts.Add(40);
            surface.Get(29);
            Assert.That(surface.Get(30).Placement.X, Is.EqualTo(10));
            Assert.That(surface.AlignmentFrames, Is.All.LessThan(40));
            Assert.That(surface.DraftFrames, Is.All.LessThan(40));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void UnobservableCutDefersIndependentAcquisitionUntilFadeBecomesInformative(bool correction)
        {
            var fade = new[] { 0.686, 0.806, 1.009, 1.19, 1.403, 1.603, 1.813 };
            var surface = new Surface
            {
                Position = n => n < 30 ? 0 : 10,
                Background = n => n < 33 ? 0 : n < 40 ? fade[n - 33] : 1.724,
                ErrorWeight = n => n < 40 ? 0 : n == 40 ? 0.004 : 0.02,
                ScanRadius = 5
            };
            surface.Settings.Correction = correction;
            surface.Settings.SceneTolerance = 0.25;
            surface.Settings.Tolerance = 0.05;
            surface.Settings.Window = 50;
            surface.Settings.Shake = 3;
            surface.Cuts.Add(30);
            OverlayInfo returned = null;
            for (var n = 0; n <= 45; n++)
            {
                var info = surface.Get(n);
                if (n == 35) returned = info;
                if (n == 40) Assert.That(info.Placement.X, Is.EqualTo(10), "partial local reacquisition must not escape");
            }
            Assert.That(returned.Placement.X, Is.Zero, "returned objects are immutable");
            for (var n = 30; n < 40; n++)
                Assert.That(surface.Stat[n].Placement.X, Is.EqualTo(correction ? 10 : 0), "frame " + n);
            Assert.That(surface.Stat[29].Placement.X, Is.Zero, "do not cross the known scene boundary");
        }

        [Test]
        public void ReacquisitionAfterAnUnobservableCutDoesNotFlattenConfirmedMotionBehind()
        {
            var fade = new[] { 0.686, 0.806, 1.009, 1.19, 1.403, 1.603, 1.813 };
            var surface = new Surface
            {
                Position = n => n < 30 ? 0 : 10 + n - 30,
                Background = n => n < 33 ? 0 : n < 40 ? fade[n - 33] : 1.724,
                ErrorWeight = n => n < 40 ? 0 : 1
            };
            surface.Settings.SceneTolerance = 0.25;
            surface.Settings.Tolerance = 0.05;
            surface.Cuts.Add(30);
            for (var n = 0; n <= 45; n++) surface.Get(n);
            for (var n = 30; n < 40; n++)
                Assert.That(surface.Stat[n].Placement.X, Is.EqualTo(surface.Position(n)), "frame " + n);
        }

        [Test]
        public void NoisyStationaryTailReturnsToStableGeometry()
        {
            var surface = new Surface
            {
                Position = n => n < 30 ? 0 : Math.Min(14, 4 + n - 30),
                ScanOffset = n => n >= 44 ? 0.25 * Math.Sin(n * 0.7) : 0
            };
            for (var n = 0; n < 90; n++) surface.Get(n);
            var anchor = surface.Get(90).Placement.X;
            var searches = surface.Scans;
            for (var n = 91; n < 120; n++)
                Assert.That(surface.Get(n).Placement.X, Is.EqualTo(anchor), "frame " + n);
            Assert.That(surface.Scans, Is.EqualTo(searches));
        }

        [TestCase(false, 0, 0)]
        [TestCase(true, 0, 0)]
        [TestCase(false, 31, 20)]
        [TestCase(true, 31, 20)]
        [TestCase(false, 31, 29)]
        [TestCase(true, 31, 29)]
        public void FutureMotionDoesNotEnableScanOnItsNoisyStationaryPrefix(bool reverse, int first, int interval)
        {
            int Time(int frame) => reverse ? 129 - frame : frame;
            var surface = new Surface
            {
                Position = n => Time(n) < 30 ? 0 : Time(n) < 65 ? 10 : 10 + (Time(n) - 65) * 0.5,
                ScanOffset = n => Time(n) > 30 && Time(n) < 65 ? 0.25 * Math.Sin(Time(n) * 0.7) : 0
            };
            surface.Settings.Frames = 130;
            surface.Settings.Window = 50;
            surface.Settings.SelfCheck = interval;
            for (var step = first; step < 100; step++)
            {
                var n = reverse ? 129 - step : step;
                var info = surface.Get(n);
                if (step >= 31 && step < 65) Assert.That(info.Placement.X, Is.EqualTo(10), "frame " + n + "\n" + string.Join("\n", surface.Log));
                if (step >= 70) Assert.That(info.Placement.X, Is.EqualTo(surface.Position(n)), "frame " + n);
            }
            for (var step = Math.Max(first, 31); step < 65; step++)
            {
                var frame = reverse ? 129 - step : step;
                Assert.That(surface.Stat[frame].Placement.X, Is.EqualTo(10),
                    "confirmed future motion must preserve the stationary prefix in stat; frame " + frame);
            }
        }

        [TestCase(0.000001)]
        [TestCase(0.125)]
        public void SlowDirectedMotionWithSearchJitterMustNotBecomeStationary(double resolution)
        {
            var surface = new Surface
            {
                Position = n => n < 30 ? 0 : n < 40 ? 4 + n - 30 : 14 + (n - 40) * 0.02,
                ScanOffset = n => n >= 44 ? 0.3 * Math.Sin(n * 0.7) : 0
            };
            surface.Settings.GeometryResolution = resolution;
            for (var n = 0; n < 100; n++)
            {
                surface.Get(n);
                if (n > 44) Assert.That(surface.Log.Last(), Does.Not.Contain("confirmed Scan stop"), "frame " + n);
            }
        }

        [Test]
        public void NewHardFailureAfterBlankCutCheckBypassesBackoff()
        {
            var surface = new Surface
            {
                Position = n => n < 30 ? 0 : 10,
                Background = n => n == 30 || n == 32 ? 0.25 : 2,
                ErrorWeight = n => n == 30 || n == 32 ? 0 : 1,
                ScanRadius = 1
            };
            surface.Cuts.Add(30);
            for (var n = 0; n <= 33; n++)
            {
                var info = surface.Get(n);
                if (n == 31) Assert.That(info.Placement.X, Is.EqualTo(10));
            }
        }

        [Test]
        public void SlowMotionUsesCumulativeEvidenceInsteadOfStrongGainOnEveryStep()
        {
            var surface = new Surface { Position = n => n < 20 ? 0 : Math.Min(12, 2 + (n - 20) * 0.15) };
            for (var n = 0; n < 100; n++)
            {
                var info = surface.Get(n);
                if (n >= 24 && n < 80)
                    Assert.That(info.Placement.X, Is.EqualTo(surface.Position(n)).Within(1e-8), "frame " + n);
            }
            Assert.That(surface.Log.Any(p => p.Contains("scanning=True")), Is.True);
        }

        [TestCase(0.02)]
        [TestCase(1.0)]
        public void ConfirmedScanDoesNotHoldFramesWhoseSearchedFitHasHigherResidual(double residualOffset)
        {
            var surface = new Surface
            {
                Position = n => n < 20 ? 0 : n < 40 ? 5 + n - 20 : Math.Min(28, 25 + (n - 40) * 0.05),
                ScanDiffOffset = n => n >= 40 && n < 100 ? residualOffset : 0
            };
            surface.Settings.SelfCheck = 12;
            for (var n = 0; n < 130; n++)
            {
                var info = surface.Get(n);
                if (n >= 40 && n < 100)
                    Assert.That(info.Placement.X, Is.EqualTo(surface.Position(n)).Within(1e-8), "frame " + n);
            }
            var searches = surface.Scans;
            for (var n = 130; n < 150; n++) surface.Get(n);
            Assert.That(surface.Scans, Is.EqualTo(searches), "confirmed stationary tail must stabilize");
        }

        [Test]
        public void LongStationaryTailDoesNotHideTheStillMovingBeginningOfTheStopProbe()
        {
            var surface = new Surface
            {
                Position = n => n < 20 ? 0 : n < 40 ? 5 + n - 20 : 25 + Math.Min(4, n - 40) * 0.25,
                ScanDiffOffset = n => n >= 40 && n < 50 ? 0.2 : 0,
                ScanOffset = n => n >= 44 && n % 2 != 0 ? 0.0002 : 0
            };
            for (var n = 0; n < 70; n++)
            {
                var info = surface.Get(n);
                if (n >= 40 && n <= 44)
                    Assert.That(info.Placement.X, Is.EqualTo(surface.Position(n)).Within(0.001), "frame " + n);
            }
        }

        [TestCase(0.000001)]
        [TestCase(0.125)]
        public void QuantizedPlateausInsideConfirmedScanDoNotConfirmAStop(double resolution)
        {
            var surface = new Surface
            {
                Position = n => n < 20 ? 0 : n < 40 ? 5 + n - 20
                    : 25 + Math.Round((Math.Min(n, 130) - 40) * 0.025 * 4) / 4
            };
            surface.Settings.GeometryResolution = resolution;
            for (var n = 0; n < 100; n++)
            {
                surface.Get(n);
                if (n > 40)
                    Assert.That(surface.Log.Last(), Does.Not.Contain("confirmed Scan stop"), "frame " + n);
            }
            Assert.That(surface.Log.Any(p => p.Contains("scanning=True")), Is.True);
        }

        [Test]
        public void CorrectionRestoresSlowQuantizedBeginningThroughNumericalReverseSteps()
        {
            var surface = new Surface
            {
                Position = n => n < 20 ? 0 : Math.Floor((n - 20) / 2.0) * 0.25,
                ScanOffset = n => n % 2 == 0 ? 0.0002 : 0
            };
            for (var n = 0; n < 100; n++) surface.Get(n);
            for (var n = 24; n < 40; n++)
                Assert.That(surface.Stat[n].Placement.X, Is.EqualTo(surface.Position(n)).Within(0.001), "frame " + n + "\n" + string.Join("\n", surface.Log));
        }

        [TestCase(false, true)]
        [TestCase(true, true)]
        [TestCase(false, false)]
        [TestCase(true, false)]
        public void ConfirmedScanRecoversQuantizedOnsetAcrossLongEqualPosePlateaus(bool reverse, bool correction)
        {
            int Time(int n) => reverse ? 199 - n : n;
            var surface = new Surface
            {
                Position = n => Time(n) < 30 ? 0 : Time(n) < 90
                    ? Math.Floor((Time(n) - 30) / 7.0) * 0.25
                    : 2 + (Math.Min(Time(n), 110) - 90) * 0.5,
                ScanOffset = n => Time(n) >= 30 && Time(n) < 90 && Time(n) % 2 == 0 ? 0.0002 : 0
            };
            surface.Settings.Window = 50;
            surface.Settings.FileBacked = true;
            surface.Settings.Correction = correction;
            surface.Cuts.Add(reverse ? 170 : 30);
            // Resume from held historical statistics. This isolates recovery of
            // a weak staircase after strong motion is confirmed from scheduling
            // a future Scan across an already verified stationary prefix.
            for (var time = 0; time < 90; time++)
            {
                var frame = reverse ? 199 - time : time;
                surface.Stat[frame] = new OverlayInfo
                {
                    FrameNumber = frame, SourceSize = new SizeD(640, 360), OverlaySize = new SizeD(640, 360),
                    Placement = new Space(0, 0), Diff = 2 + Math.Pow(surface.Position(frame), 2)
                };
            }
            var history = surface.Stat.ToDictionary(pair => pair.Key, pair => pair.Value.Clone());
            var issued = new Dictionary<int, OverlayInfo>();
            var snapshots = new Dictionary<int, OverlayInfo>();
            for (var time = 90; time < 140; time++)
            {
                var frame = reverse ? 199 - time : time;
                var result = surface.Get(frame);
                issued[frame] = result;
                snapshots[frame] = result.Clone();
            }
            Assert.That(surface.Log.Any(message => message.Contains("scanning=True")), Is.True);
            foreach (var frame in snapshots.Keys)
            {
                Assert.That(issued[frame].Equals(snapshots[frame]), Is.True, "issued geometry must stay immutable");
                Assert.That(issued[frame].Diff, Is.EqualTo(snapshots[frame].Diff));
                if (!correction)
                {
                    Assert.That(surface.Stat[frame].Equals(snapshots[frame]), Is.True, "Correction=false frame " + frame);
                    Assert.That(surface.Stat[frame].Diff, Is.EqualTo(snapshots[frame].Diff));
                }
            }
            foreach (var frame in history.Keys)
            {
                if (!correction)
                {
                    Assert.That(surface.Stat[frame].Equals(history[frame]), Is.True, "historical frame " + frame);
                    Assert.That(surface.Stat[frame].Diff, Is.EqualTo(history[frame].Diff));
                }
                else if (Time(frame) >= 37)
                    Assert.That(surface.Stat[frame].Placement.X, Is.EqualTo(surface.Position(frame)).Within(0.001),
                        "quantized weak onset time " + Time(frame) + "\n" + string.Join("\n", surface.Log));
                if (Time(frame) < 30)
                    Assert.That(surface.Stat[frame].Placement.X, Is.Zero, "do not cross the preceding scene");
            }
        }

        [Test]
        public void BadIndependentSelfCheckDuringScanFallsBackToTheLocalTracker()
        {
            var surface = new Surface
            {
                Position = n => n < 20 ? 0 : 4 + n - 20,
                AlignmentOffset = n => n == 51 ? 100 : 0,
                ScanRadius = 3
            };
            surface.Settings.SelfCheck = 10;
            for (var n = 0; n < 60; n++)
            {
                var info = surface.Get(n);
                if (n >= 24) Assert.That(info.Placement.X, Is.EqualTo(surface.Position(n)), "frame " + n);
            }
            Assert.That(surface.AlignmentFrames, Does.Contain(51));
        }

        [TestCase(1)]
        [TestCase(2)]
        public void ConfirmedTrajectoryCanRestoreOnlyOneOrTwoEarlierWeakFrames(int weakFrames)
        {
            var surface = new Surface
            {
                Position = n => n < 30 ? 0 : n < 30 + weakFrames ? (n - 29) * 0.1
                    : weakFrames * 0.1 + 2 + n - 30 - weakFrames
            };
            for (var n = 0; n < 45; n++) surface.Get(n);
            for (var n = 30; n < 30 + weakFrames; n++)
                Assert.That(surface.Stat[n].Placement.X, Is.EqualTo(surface.Position(n)).Within(1e-8), "frame " + n);
        }

        [Test]
        public void CorrectionCanRestoreMotionWhoseIntrinsicResidualExceedsMaxDiff()
        {
            var surface = new Surface
            {
                Position = n => n < 30 ? 0 : (n - 30) * 0.1,
                Background = _ => 7
            };
            surface.Settings.MaxDiff = 6;
            for (var n = 0; n < 90; n++) surface.Get(n);
            for (var n = 33; n < 50; n++)
                Assert.That(surface.Stat[n].Placement.X, Is.EqualTo(surface.Position(n)).Within(1e-8), "frame " + n);
        }

        [Test]
        public void QuantizedSlowMotionDoesNotRequireDifferentGeometryOnEveryAdjacentFrame()
        {
            var surface = new Surface
            {
                Position = n => n < 20 ? 0 : Math.Round((2 + (n - 20) * 0.025) * 4) / 4
            };
            for (var n = 0; n < 120; n++) surface.Get(n);
            Assert.That(surface.Log.Any(p => p.Contains("scanning=True")), Is.True);
            for (var n = 55; n < 120; n++)
                Assert.That(surface.Stat[n].Placement.X, Is.EqualTo(surface.Position(n)), "frame " + n);
        }

        [Test]
        public void SubpixelLocalWalkRequiresIndependentlyMovingEndpoints()
        {
            var surface = new Surface
            {
                Position = n => n < 20 ? 0 : 4,
                ScanOffset = n => n <= 20 ? 0 : Math.Min(1, (n - 20) * 0.1),
                ScanDiffOffset = n => n > 20 ? -0.5 : 0
            };
            for (var n = 0; n < 60; n++)
                Assert.That(surface.Get(n).Placement.X, Is.EqualTo(surface.Position(n)), "frame " + n);
            Assert.That(surface.Log.Any(p => p.Contains("scanning=True")), Is.False);
        }

        [Test]
        public void PeriodicCheckDoesNotDelayStrongJumpAtClipEnd()
        {
            var surface = new Surface { Position = n => n < 30 ? 0 : 10, ScanRadius = 1 };
            surface.Settings.Frames = 34;
            surface.Settings.SelfCheck = 30;
            for (var n = 0; n < 34; n++)
                Assert.That(surface.Get(n).Placement.X, Is.EqualTo(surface.Position(n)), "frame " + n);
        }

        [Test]
        public void PeriodicCheckDoesNotDelayStrongJumpBeforeKnownCut()
        {
            var surface = new Surface { Position = n => n < 30 || n >= 34 ? 0 : 10, ScanRadius = 1 };
            surface.Settings.SelfCheck = 30;
            surface.Cuts.Add(34);
            for (var n = 0; n < 34; n++)
                Assert.That(surface.Get(n).Placement.X, Is.EqualTo(surface.Position(n)), "frame " + n);
        }

        [Test]
        public void StableCostsExactlyOneRepeatPerNewFrame()
        {
            var surface = new Surface { Background = n => 2 + 0.01 * Math.Sin(n) };
            for (var n = 0; n < 100; n++) Assert.That(surface.Get(n).Placement.X, Is.Zero);
            Assert.That(surface.Aligns, Is.EqualTo(2));
            Assert.That(surface.Scans, Is.Zero);
            Assert.That(surface.Repeats, Is.EqualTo(100));
        }

        [Test]
        public void IsolatedOutlierDoesNotTriggerSearch()
        {
            var surface = new Surface { Background = n => n == 25 ? 10 : 2 };
            for (var n = 0; n < 60; n++) surface.Get(n);
            Assert.That(surface.Scans, Is.Zero);
            Assert.That(surface.Aligns, Is.EqualTo(2));
        }

        [Test]
        public void TemporaryGeometryRunsAreCorrectedWithoutContaminatingFollowingFrames()
        {
            foreach (var length in new[] { 1, 2, 4, 25, 65 })
            foreach (var varying in new[] { false, true })
            foreach (var knownCut in new[] { false, true })
            {
                var surface = new Surface
                {
                    Position = n => n >= 30 && n < 30 + length ? 5 + (varying ? 4 * ((n - 30) % 2) : 0) : 0,
                    Background = n => n < 30 ? 2 : 3
                };
                surface.Settings.Shake = 3;
                surface.Settings.SceneTolerance = 0.25;
                if (knownCut) surface.Cuts.Add(30);
                for (var n = 29; n <= 30 + length + 5; n++)
                    Assert.That(surface.Get(n).Placement.X, Is.EqualTo(surface.Position(n)),
                        $"length={length}, varying={varying}, knownCut={knownCut}, frame={n}");
                if (length == 1) Assert.That(surface.AlignmentFrames.Count(p => p == 31), Is.LessThanOrEqualTo(1));
                Assert.That(surface.Stat[29].Placement.X, Is.Zero);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void StaticReacquisitionChecksRepeatSupportBeforeSearchingMotion(bool knownCut)
        {
            var surface = new Surface
            {
                Position = n => n < 30 ? 0 : 10,
                Background = n => n == 31 ? 6 : 2
            };
            surface.Settings.Shake = 3;
            surface.Settings.SceneTolerance = 0.25;
            if (knownCut) surface.Cuts.Add(30);
            surface.Get(29);
            Assert.That(surface.Get(30).Placement.X, Is.EqualTo(10));
            Assert.That(surface.Scans, Is.Zero, "stable next scene needs no local trajectory");
            for (var n = 31; n <= 40; n++)
                Assert.That(surface.Get(n).Placement.X, Is.EqualTo(10));
            Assert.That(surface.Scans, Is.Zero);
        }
        [TestCase(false)]
        [TestCase(true)]
        public void TemporaryRunCanUseItsPrecedingFitAtTheForwardBoundary(bool knownCut)
        {
            var surface = new Surface
            {
                Position = n => n == 30 ? 2 : n == 31 ? -1.1 : 0,
                Background = n => n < 30 ? 2.9 : n == 30 ? 3.65 : n == 31 ? 4.37 : 2.8
            };
            surface.Settings.MaxDiff = 8;
            surface.Settings.Tolerance = 0.05;
            surface.Settings.SceneTolerance = 0.25;
            surface.Settings.Shake = 3;
            if (knownCut) surface.Cuts.Add(32);
            else surface.Settings.Frames = 32;
            surface.Get(29);
            Assert.That(surface.Get(30).Placement.X, Is.EqualTo(2));
            Assert.That(surface.Get(31).Placement.X, Is.EqualTo(-1.1));
            if (knownCut) Assert.That(surface.Get(32).Placement.X, Is.Zero);
        }
        [TestCase(0.05, 0.25, true)]
        [TestCase(0.3, 0.25, false)]
        [TestCase(0.05, 0.1, false)]
        public void TemporaryIndependentImprovementsBelowMaxDiffUseFrameTolerance(double tolerance, double sceneTolerance, bool secondCorrected)
        {
            const int length = 2;
            var surface = new Surface
            {
                Position = n => n >= 30 && n < 30 + length ? ((n - 30) % 2 == 0 ? 2 : 1.1) : 0,
                Background = n => n < 30 ? 2.9 : n < 30 + length ? ((n - 30) % 2 == 0 ? 3.65 : 4.37) : 2.8
            };
            surface.Settings.MaxDiff = 8;
            surface.Settings.Tolerance = tolerance;
            surface.Settings.SceneTolerance = sceneTolerance;
            surface.Settings.Shake = 3;
            for (var n = 29; n < 35 + length; n++)
                Assert.That(surface.Get(n).Placement.X, Is.EqualTo(n == 31 && !secondCorrected ? 0 : surface.Position(n)), $"frame={n}");
            Assert.That(surface.Stat[29].Placement.X, Is.Zero);
            Assert.That(surface.Log, Has.None.Contains("scanning=True"));
        }
        [Test]
        public void PoorIndependentFitOnMismatchedContentDoesNotReplaceStableGeometry()
        {
            var surface = new Surface
            {
                Position = n => n == 30 ? 4 : 0,
                Background = n => n < 30 ? 2 : n == 30 ? 10 : 3
            };
            surface.Settings.SceneTolerance = 0.25;
            for (var n = 29; n <= 35; n++) Assert.That(surface.Get(n).Placement.X, Is.Zero);
        }

        [Test]
        public void SlowDriftIsDetectedAndPauseReturnsToCheapRepeat()
        {
            var surface = new Surface { Position = n => n < 30 ? 0 : Math.Min(4, (n - 30) * 0.1) };
            var first = -1;
            for (var n = 0; n < 110; n++)
            {
                var info = surface.Get(n);
                if (info.Placement.X != 0 && first < 0) first = n;
            }
            Assert.That(first, Is.InRange(31, 45));
            var probes = surface.Scans;
            for (var n = 110; n < 150; n++) surface.Get(n);
            Assert.That(surface.Scans, Is.EqualTo(probes));
            Assert.That(surface.Aligns, Is.LessThanOrEqualTo(7)); // independent boundary-check budget
        }

        [Test]
        public void ReturnMovementIsDetectedAfterPause()
        {
            var surface = new Surface
            {
                Position = n => n < 30 ? 0 : n < 60 ? (n - 30) * 0.15 :
                    n < 90 ? 4.5 : Math.Max(0, 4.5 - (n - 90) * 0.15)
            };
            for (var n = 0; n < 140; n++) surface.Get(n);
            Assert.That(surface.Stat[80].Placement.X, Is.GreaterThan(3.5));
            Assert.That(surface.Stat[139].Placement.X, Is.LessThan(1));
        }

        [Test]
        public void CutKeepsExactSubpixelGeometry()
        {
            var surface = new Surface { Position = _ => 0.125, Background = n => n < 30 ? 2 : 4 };
            surface.Cuts.Add(30);
            for (var n = 0; n < 70; n++) Assert.That(surface.Get(n).Placement.X, Is.EqualTo(0.125));
            Assert.That(surface.Aligns, Is.LessThanOrEqualTo(3));
        }

        [Test]
        public void ReverseAndRandomAccessStayInsideClip()
        {
            var surface = new Surface();
            for (var n = 199; n >= 180; n--) surface.Get(n);
            surface.Get(0);
            surface.Get(100);
            surface.Get(99);
            Assert.That(surface.Stat[99].FrameNumber, Is.EqualTo(99));
        }

        [Test]
        public void PeriodicChecksAreExplicitlyBudgeted()
        {
            var surface = new Surface();
            surface.Settings.SelfCheck = 20;
            for (var n = 0; n < 61; n++) surface.Get(n);
            Assert.That(surface.Aligns, Is.EqualTo(2));
            Assert.That(surface.DraftFrames, Is.EqualTo(new[] { 21, 51 }));
            Assert.That(surface.Repeats, Is.EqualTo(61)); // equal geometry needs no endpoint Repeat
            Assert.That(surface.Scans, Is.Zero);
        }

        [Test]
        public void IndependentLookaheadSuppressesPeriodicChecksInReverse()
        {
            var surface = new Surface();
            surface.Settings.SelfCheck = 20;
            for (var n = 199; n >= 139; n--) surface.Get(n);
            Assert.That(surface.DraftFrames, Is.EqualTo(new[] { 178, 148 }));
            Assert.That(surface.Aligns, Is.EqualTo(2));
        }

        [Test]
        public void IndependentObservationOutlivesTheGeometryCacheWindow()
        {
            var surface = new Surface();
            surface.Settings.Window = 5;
            surface.Settings.SelfCheck = 20;
            for (var n = 0; n <= 60; n++) surface.Get(n);
            Assert.That(surface.DraftFrames, Is.EqualTo(new[] { 21, 26, 46, 51 }));
        }

        [Test]
        public void IndependentMotionEndpointsPostponePeriodicChecks()
        {
            var surface = new Surface { Position = n => n < 10 ? 0 : 4 + Math.Min(3, n - 10) };
            surface.Settings.SelfCheck = 20;
            for (var n = 0; n <= 33; n++) surface.Get(n);
            Assert.That(surface.AlignmentFrames, Does.Contain(13));
            // The cheap continuation endpoint at 40 is independent too, so
            // it suppresses the otherwise eligible periodic check at 33.
            Assert.That(surface.DraftFrames, Is.EqualTo(new[] { 40 }));
        }

        [Test]
        public void LocalScansDoNotPostponeIndependentChecks()
        {
            var surface = new Surface { Position = n => Math.Min(5, n * 0.2) };
            surface.Settings.Stabilize = false;
            surface.Settings.SelfCheck = 20;
            for (var n = 0; n <= 21; n++) surface.Get(n);
            Assert.That(surface.Scans, Is.GreaterThan(0));
            Assert.That(surface.AlignmentFrames, Does.Contain(21));
        }

        [Test]
        public void KnownCutChecksGeometryWithoutLosingSubpixelStabilization()
        {
            var surface = new Surface { AlignmentOffset = _ => 0.25 };
            surface.Cuts.Add(30);
            for (var n = 0; n < 60; n++)
                Assert.That(surface.Get(n).Placement.X, Is.EqualTo(0.25), "frame " + n);
            Assert.That(surface.DraftFrames, Does.Contain(30));
            Assert.That(surface.Aligns, Is.EqualTo(2));
        }

        [TestCase(2, 0.5)]
        [TestCase(3, 0.5)]
        public void KnownCutChecksSmallChangesWithPeriodicChecksDisabled(double background, double expected)
        {
            var surface = new Surface { Position = n => n < 30 ? 0 : 0.5, Background = _ => background };
            surface.Settings.AreaTolerance = 0.0005;
            surface.Cuts.Add(30);
            for (var n = 0; n <= 30; n++) surface.Get(n);
            Assert.That(surface.Stat[29].Placement.X, Is.Zero);
            Assert.That(surface.Stat[30].Placement.X, Is.EqualTo(expected));
            Assert.That(surface.DraftFrames, Does.Contain(30));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void KnownCutCanConfirmMotionWhenAFixedSelfCheckPoseCannotFitTheWholeWindow(bool reverse)
        {
            int Time(int frame) => reverse ? 199 - frame : frame;
            var surface = new Surface
            {
                Position = n => Time(n) < 30 ? 0 : 0.5 + (Time(n) - 30) * 0.5
            };
            surface.Settings.Window = 50;
            surface.Settings.AreaTolerance = 0.0005;
            surface.Cuts.Add(reverse ? 170 : 30);
            for (var time = 0; time < 80; time++)
            {
                var frame = reverse ? 199 - time : time;
                Assert.That(surface.Get(frame).Placement.X, Is.EqualTo(surface.Position(frame)),
                    "time " + time + "\n" + string.Join("\n", surface.Log));
            }
        }

        [Test]
        public void CheckBeforeKnownCutDoesNotReplaceCheckingTheNewScene()
        {
            var surface = new Surface();
            surface.Settings.SelfCheck = 20;
            surface.Cuts.Add(30);
            for (var n = 0; n <= 30; n++) surface.Get(n);
            Assert.That(surface.DraftFrames, Does.Contain(29));
            Assert.That(surface.DraftFrames, Does.Contain(30));
            Assert.That(surface.Aligns, Is.EqualTo(2));
        }

        [Test]
        public void DisablingPredictionUsesIndependentAlignment()
        {
            var surface = new Surface();
            surface.Settings.Shake = 0;
            for (var n = 0; n < 10; n++) surface.Get(n);
            Assert.That(surface.Aligns, Is.EqualTo(10));
            Assert.That(surface.Repeats, Is.Zero);
        }

        [Test]
        public void PersistentBadMatchDoesNotSearchOnEveryFrame()
        {
            var surface = new Surface { Background = n => n < 20 ? 2 : 25 };
            for (var n = 0; n < 120; n++)
                Assert.That(surface.Get(n).Placement.X, Is.Zero);
            Assert.That(surface.Scans, Is.LessThan(15));
            Assert.That(surface.Repeats, Is.LessThanOrEqualTo(121));
        }

        [Test]
        public void AbruptGeometryChangeReacquiresInsteadOfWalkingLocalSearch()
        {
            var surface = new Surface { Position = n => n < 30 ? 0 : 10, ScanRadius = 1 };
            for (var n = 0; n < 30; n++) surface.Get(n);
            Assert.That(surface.Get(30).Placement.X, Is.EqualTo(10));
            Assert.That(surface.Aligns, Is.EqualTo(3));
            Assert.That(surface.Scans, Is.Zero); // fixed-transform support excludes motion
            for (var n = 31; n < 60; n++) Assert.That(surface.Get(n).Placement.X, Is.EqualTo(10));
            Assert.That(surface.Aligns, Is.EqualTo(3));
            Assert.That(surface.Scans, Is.Zero); // no tracking after a static jump
        }

        [Test]
        public void ResidualLevelChangeDoesNotChangeExactGeometry()
        {
            var surface = new Surface { Position = _ => 0.125, Background = n => n < 30 ? 2 : 6 };
            for (var n = 0; n < 60; n++) Assert.That(surface.Get(n).Placement.X, Is.EqualTo(0.125));
            Assert.That(surface.Aligns, Is.EqualTo(3));
        }

        [Test]
        public void ConstantZeroResidualWithZeroBiasIsFinite()
        {
            var history = new OverlayPredictor.ResidualHistory(30, 0);
            for (var n = 0; n < 100; n++) Assert.That(history.Observe(0), Is.False);
            Assert.That(history.Evidence, Is.Zero);
        }

        [Test]
        public void LowerResidualCanConcealANewTransform()
        {
            var surface = new Surface
            {
                Background = n => n < 30 ? 10 : 1,
                Position = n => n < 30 ? 0 : 2,
                ScanRadius = 0.1
            };
            for (var n = 0; n < 30; n++) surface.Get(n);
            Assert.That(surface.Get(30).Placement.X, Is.EqualTo(2));
            Assert.That(surface.Aligns, Is.EqualTo(3));
            Assert.That(surface.Scans, Is.Zero); // independent candidate stays static
            for (var n = 31; n < 60; n++) Assert.That(surface.Get(n).Placement.X, Is.EqualTo(2));
            Assert.That(surface.Aligns, Is.EqualTo(3));
        }

        [Test]
        public void IsolatedResidualDropDoesNotTriggerSearch()
        {
            var surface = new Surface { Background = n => n == 30 ? 1 : 10 };
            for (var n = 0; n < 60; n++) surface.Get(n);
            Assert.That(surface.Aligns, Is.EqualTo(2));
            Assert.That(surface.Scans, Is.Zero);
        }

        [Test]
        public void ConfirmationUsesConfiguredSequenceBeyondThreeFrames()
        {
            var surface = new Surface { Position = n => n < 30 ? 0 : 2 };
            surface.Settings.Shake = 6;
            for (var n = 0; n < 30; n++) surface.Get(n);
            surface.Get(30);
            // 29 ordinary repeats + current + jump confirmation + backward
            // boundary check + 5 forward pairs.
            Assert.That(surface.Repeats, Is.EqualTo(87)); // verify the whole fixed buffer before trajectory search
            Assert.That(surface.Stat[30].Placement.X, Is.EqualTo(2));
        }

        [Test]
        public void JumpDuringBaselineWarmupStillReacquires()
        {
            var surface = new Surface { Position = n => n < 23 ? 0 : 10, ScanRadius = 1 };
            surface.Settings.SelfCheck = 20;
            for (var n = 0; n < 23; n++) surface.Get(n);
            Assert.That(surface.Get(23).Placement.X, Is.EqualTo(10));
            Assert.That(surface.Aligns, Is.EqualTo(3)); // initial alignment and the actual jump
            Assert.That(surface.Drafts, Is.LessThanOrEqualTo(3 + (int)Math.Ceiling(Math.Log(surface.Settings.Window, 2))));
            Assert.That(surface.Scans, Is.Zero); // Repeat/Draft already support a static scene
        }

        [Test]
        public void TransientTransformDoesNotTurnLocalRecoveryIntoMotion()
        {
            var surface = new Surface
            {
                Position = n => n < 30 ? 0 : n == 30 ? 10 : 20,
                ScanRadius = 1
            };
            for (var n = 0; n < 70; n++)
                Assert.That(surface.Get(n).Placement.X, Is.EqualTo(surface.Position(n)), "frame " + n);
        }

        [Test]
        public void AbruptStartOfMotionEntersTrackingAndStopsAfterPause()
        {
            var surface = new Surface
            {
                Position = n => n < 30 ? 0 : Math.Min(14, 4 + n - 30),
                ScanRadius = 1
            };
            for (var n = 0; n < 60; n++)
                Assert.That(surface.Get(n).Placement.X, Is.EqualTo(surface.Position(n)), "frame " + n);
            Assert.That(surface.Aligns, Is.EqualTo(8)); // endpoint/boundary checks plus one independent stop measurement
            var scans = surface.Scans;
            for (var n = 60; n < 100; n++) surface.Get(n);
            Assert.That(surface.Scans, Is.EqualTo(scans));
        }

        [Test]
        public void CorrectionIsEnabledByDefault()
        {
            var surface = new Surface();
            Assert.That(surface.Settings.Correction, Is.True);
            surface.Get(0);
            surface.Position = _ => 2;
            Assert.That(surface.Get(0).Placement.X, Is.EqualTo(2));
            Assert.That(surface.Stat[0].Placement.X, Is.EqualTo(2));
        }

        [Test]
        public void DisabledCorrectionPreservesExistingGeometryAndDiff()
        {
            var surface = new Surface();
            surface.Settings.Correction = false;
            var saved = surface.Get(0);
            surface.Position = _ => 2;
            surface.Background = _ => 3;
            var result = surface.Get(0);
            Assert.That(surface.Stat[0], Is.SameAs(saved));
            Assert.That(result.Placement.X, Is.EqualTo(saved.Placement.X));
            Assert.That(result.Diff, Is.EqualTo(saved.Diff));
        }

        [Test]
        public void DisabledCorrectionStillSavesMissingFrames()
        {
            var surface = new Surface();
            surface.Settings.Correction = false;
            surface.Get(0);
            surface.Get(1);
            Assert.That(surface.Stat.Count, Is.EqualTo(2));
            Assert.That(surface.Stat[1].FrameNumber, Is.EqualTo(1));
        }

        [Test]
        public void ConfirmedMotionRestoresItsPreviouslyHeldWeakBeginning()
        {
            var surface = new Surface { Position = n => 0.02 * Math.Pow(Math.Max(0, Math.Min(n, 55) - 30), 2) };
            for (var n = 0; n <= 31; n++) surface.Get(n);
            var firstPass = surface.Stat[31];
            Assert.That(firstPass.Placement.X, Is.Zero);
            for (var n = 32; n <= 65; n++) surface.Get(n);
            Assert.That(surface.Stat[31].Placement.X, Is.EqualTo(surface.Position(31)).Within(1e-9));
            Assert.That(surface.Stat[31].Diff, Is.EqualTo(2).Within(1e-9));
            Assert.That(surface.Stat[31].FrameNumber, Is.EqualTo(31));
            Assert.That(firstPass.Placement.X, Is.Zero, "Already returned values must not be mutated");
            for (var n = 0; n <= 30; n++) Assert.That(surface.Stat[n].Placement.X, Is.Zero);
        }

        [Test]
        public void DisabledCorrectionDoesNotRestoreEarlierMotionFrames()
        {
            var surface = new Surface { Position = n => 0.02 * Math.Pow(Math.Max(0, Math.Min(n, 55) - 30), 2) };
            surface.Settings.Correction = false;
            for (var n = 0; n <= 65; n++) surface.Get(n);
            Assert.That(surface.Stat[31].Placement.X, Is.Zero);
        }

        [Test]
        public void BackwardCorrectionPreservesASubpixelStaticAnchorDespiteLocalGain()
        {
            var surface = new Surface
            {
                Position = n => 0.02 * Math.Pow(Math.Max(0, Math.Min(n, 55) - 30), 2),
                AlignmentOffset = n => n == 0 ? 0.25 : 0
            };
            surface.Settings.FileBacked = true;
            for (var n = 0; n <= 65; n++) surface.Get(n);
            for (var n = 0; n <= 30; n++)
                Assert.That(surface.Stat[n].Placement.X, Is.EqualTo(0.25), "static frame " + n);
            Assert.That(surface.Stat[31].Placement.X, Is.EqualTo(surface.Position(31)).Within(1e-9));
        }

        [Test]
        public void FileBackedCorrectionCanRecoverBeyondTheBuffer()
        {
            foreach (var fileBacked in new[] { false, true })
            {
                var surface = new Surface { Position = n => 0.002 * Math.Pow(Math.Max(0, Math.Min(n, 170) - 20), 2) };
                surface.Settings.Window = 6;
                surface.Settings.FileBacked = fileBacked;
                for (var n = 0; n <= 185; n++) surface.Get(n);
                Assert.That(surface.Stat[21].Placement.X,
                    Is.EqualTo(fileBacked ? surface.Position(21) : 0).Within(1e-9), "fileBacked=" + fileBacked);
            }
        }

        [Test]
        public void ReverseCorrectionRestoresEarlierRequestedFrames()
        {
            var surface = new Surface { Position = n => 0.02 * Math.Pow(Math.Max(0, 169 - n), 2) };
            for (var n = 199; n >= 135; n--) surface.Get(n);
            Assert.That(surface.Stat[168].Placement.X, Is.EqualTo(surface.Position(168)).Within(1e-9));
            Assert.That(surface.Stat[168].FrameNumber, Is.EqualTo(168));
            for (var n = 169; n < 200; n++) Assert.That(surface.Stat[n].Placement.X, Is.Zero);
        }

        [Test]
        public void FileBackedCorrectionStopsAtKnownSceneBoundary()
        {
            var surface = new Surface { Position = n => 0.02 * Math.Pow(Math.Max(0, Math.Min(n, 55) - 20), 2) };
            surface.Settings.FileBacked = true;
            surface.Cuts.Add(25);
            for (var n = 0; n <= 65; n++) surface.Get(n);
            Assert.That(surface.Stat[21].Placement.X, Is.Zero);
            Assert.That(surface.Stat[26].Placement.X, Is.EqualTo(surface.Position(26)).Within(1e-9));
        }

        [Test]
        public void FileBackedMotionCorrectionSurvivesReload()
        {
            var path = System.IO.Path.GetTempFileName();
            try
            {
                using (var stat = new FileOverlayStat(path, new System.Drawing.Size(640, 360), new System.Drawing.Size(640, 360)))
                {
                    double Position(int n) => 0.002 * Math.Pow(Math.Max(0, Math.Min(n, 170) - 20), 2);
                    OverlayInfo At(int n, double x) => new()
                    {
                        FrameNumber = n, SourceSize = new SizeD(640, 360), OverlaySize = new SizeD(640, 360),
                        Placement = new Space(x, 0), Diff = 2 + Math.Pow(x - Position(n), 2)
                    };
                    var predictor = new OverlayPredictor(new OverlayPredictor.Settings { Frames = 200, Window = 6, FileBacked = true },
                        n => stat[n], (n, info) => stat[n] = info, n => At(n, Position(n)),
                        (info, n) => At(n, info.Placement.X), (info, n) => At(n, Position(n)), _ => false);
                    for (var n = 0; n <= 185; n++) predictor.GetOverlayInfo(n, _ => { });
                }
                using var reopened = new FileOverlayStat(path);
                Assert.That(reopened[21].Placement.X, Is.EqualTo(0.002).Within(1e-9));
                Assert.That(reopened[21].Diff, Is.EqualTo(2).Within(1e-9));
                Assert.That(reopened[20].Placement.X, Is.Zero);
            }
            finally { System.IO.File.Delete(path); }
        }

        [Test]
        public void FutureTrajectoryRecoversSubThresholdStartOnFirstPass()
        {
            var surface = new Surface
            {
                Position = n => n <= 60 ? 0 : 0.01 * Math.Pow(n - 60, 2),
                Background = _ => 2
            };
            surface.Settings.SelfCheck = 60;
            for (var n = 0; n <= 70; n++)
            {
                var info = surface.Get(n);
                Assert.That(info.Placement.X, Is.EqualTo(surface.Position(n)).Within(1e-9), "frame " + n);
            }
            // The current Draft passed at 60. Only independently validate the
            // future trajectory's endpoints, without a redundant full Align(60).
            Assert.That(surface.AlignmentFrames, Does.Not.Contain(60));
            Assert.That(surface.Aligns, Is.EqualTo(4));
        }

        [Test]
        public void FutureTrajectoryRecoversCurrentWeakMotionWithoutFullAlignment()
        {
            var surface = new Surface
            {
                Position = n => n <= 58 ? 0 : 0.01 * Math.Pow(n - 58, 2)
            };
            surface.Settings.SelfCheck = 59;
            for (var n = 0; n < 60; n++) surface.Get(n);
            Assert.That(surface.Get(60).Placement.X, Is.EqualTo(surface.Position(60)).Within(1e-9));
            Assert.That(surface.AlignmentFrames, Does.Not.Contain(60));
            Assert.That(surface.Aligns, Is.EqualTo(5)); // initial, two forward endpoints and one earlier weak frame
        }

        [Test]
        public void MotionLookaheadDoesNotCrossKnownCut()
        {
            var surface = new Surface
            {
                Position = n => n < 61 ? 0 : 0.01 * Math.Pow(n - 60, 2),
                Background = n => n < 57 ? 2 : 2.5
            };
            surface.Settings.SelfCheck = 30;
            surface.Cuts.Add(61);
            for (var n = 0; n <= 60; n++) Assert.That(surface.Get(n).Placement.X, Is.Zero);
            Assert.That(surface.Stat.Keys, Is.All.LessThan(61));
        }

        [Test]
        public void MotionLookaheadRejectsArtificialLocalWalkAfterUnmarkedCut()
        {
            foreach (var jump in new[] { 3.0, 10.0 })
            {
                var surface = new Surface
                {
                    Position = n => n < 61 ? 0 : jump, ScanRadius = 1,
                    Background = n => n < 57 ? 2 : 2.5
                };
                surface.Settings.SelfCheck = 30;
                for (var n = 0; n <= 60; n++) Assert.That(surface.Get(n).Placement.X, Is.Zero);
                Assert.That(surface.Get(61).Placement.X, Is.EqualTo(jump));
                for (var n = 62; n <= 80; n++) Assert.That(surface.Get(n).Placement.X, Is.EqualTo(jump));
            }
        }

        [Test]
        public void FutureTrajectoryRecoversSubThresholdStartInReverse()
        {
            var surface = new Surface
            {
                Position = n => n >= 139 ? 0 : 0.01 * Math.Pow(139 - n, 2),
                Background = _ => 2
            };
            surface.Settings.SelfCheck = 60;
            for (var n = 199; n >= 129; n--)
                Assert.That(surface.Get(n).Placement.X, Is.EqualTo(surface.Position(n)).Within(1e-9), "frame " + n);
        }

        [Test]
        public void HistoryUsesTheConfiguredWindowWithoutHiddenLimits()
        {
            foreach (var window in new[] { 0, 1, 5, 30, 100 })
            {
                var history = new OverlayPredictor.ResidualHistory(window, 1.5);
                Assert.That(history.Capacity, Is.EqualTo(window));
                for (var i = 0; i < 150; i++) Assert.That(history.Observe(2), Is.False);
                Assert.That(history.Ready, Is.EqualTo(window >= 6));
            }
        }

        [TestCase(2)]
        [TestCase(20)]
        public void AccumulatedEvidenceDoesNotMakeAnInlierSupportAnotherSearch(double baseline)
        {
            var history = new OverlayPredictor.ResidualHistory(30, 1.5);
            for (var n = 0; n < 6; n++) history.Observe(baseline);
            for (var n = 0; n < 4; n++) history.Observe(baseline + 0.3);
            Assert.That(history.AccumulatedShift, Is.True);
            var evidence = history.Evidence;
            Assert.That(history.SupportsRise(baseline), Is.False);
            Assert.That(history.SupportsRise(baseline + 0.3), Is.True);
            Assert.That(history.Evidence, Is.EqualTo(evidence), "confirmation must not consume a sample twice");
        }

        [Test]
        public void StaticJumpWithShakeOneDoesNotBecomeAScan()
        {
            var surface = new Surface { Position = n => n < 30 ? 0 : 10, ScanRadius = 1 };
            surface.Settings.Shake = 1;
            for (var n = 0; n < 60; n++)
                Assert.That(surface.Get(n).Placement.X, Is.EqualTo(surface.Position(n)));
            var scans = surface.Scans;
            for (var n = 60; n < 90; n++) surface.Get(n);
            Assert.That(surface.Scans, Is.EqualTo(scans));
            Assert.That(surface.Aligns, Is.EqualTo(3));
        }

        [Test]
        public void ResidualRiseWithoutGeometryChangeRetainsStabilization()
        {
            var surface = new Surface { Position = _ => 0.125, Background = n => n < 30 ? 2 : 6 };
            for (var n = 0; n < 60; n++) Assert.That(surface.Get(n).Placement.X, Is.EqualTo(0.125));
            var searches = surface.Scans + surface.Aligns;
            for (var n = 60; n < 100; n++) surface.Get(n);
            Assert.That(surface.Scans + surface.Aligns, Is.EqualTo(searches));
        }

        [Test]
        public void ConfirmedJumpBypassesBackoff()
        {
            var surface = new Surface
            {
                Background = n => n < 20 ? 2 : 25,
                Position = n => n < 23 ? 0 : 10, ScanRadius = 1
            };
            for (var n = 0; n < 23; n++) surface.Get(n);
            Assert.That(surface.Get(23).Placement.X, Is.EqualTo(10));
        }

        [TestCase(1e-9)]
        [TestCase(0.125)]
        public void SlowEndingIsTrackedBelowTheOrdinaryGainThreshold(double resolution)
        {
            var surface = new Surface
            {
                Position = n => n < 30 ? 0 : n < 40 ? 4 + n - 30 : 14 + Math.Min(10, n - 40) * 0.01,
                ScanRadius = 1
            };
            surface.Settings.GeometryResolution = resolution;
            for (var n = 0; n < 80; n++)
                Assert.That(surface.Get(n).Placement.X, Is.EqualTo(surface.Position(n)).Within(1e-9), "frame " + n + "\n" + string.Join("\n", surface.Log));
            var scans = surface.Scans;
            for (var n = 80; n < 100; n++) surface.Get(n);
            Assert.That(surface.Scans, Is.EqualTo(scans));
        }

        [TestCase(2, 0.5)]
        [TestCase(3, 0.5)]
        public void SelfCheckConfirmsPersistentFrameAreaDiscrepancyWithSmallDiffGain(double background, double expected)
        {
            var surface = new Surface { Position = n => n < 31 ? 0 : 0.5, Background = _ => background };
            surface.Settings.SelfCheck = 10;
            // Deliberately stricter than half a pixel. The default area tolerance
            // accepts this displacement as ordinary search jitter.
            surface.Settings.AreaTolerance = 0.0005;
            for (var n = 0; n <= 40; n++) surface.Get(n);
            Assert.That(surface.Stat[40].Placement.X, Is.EqualTo(expected), string.Join("\n", surface.Log));
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void FrameAreaDiscrepancyRequiresPersistentGainInEitherDirection(bool reverse, bool isolated)
        {
            int Time(int frame) => reverse ? 199 - frame : frame;
            var surface = new Surface
            {
                Position = n => Time(n) >= 30 && (!isolated || Time(n) == 30) ? 0.5 : 0,
                Background = _ => 10
            };
            surface.Settings.AreaTolerance = 0.0005;
            surface.Cuts.Add(reverse ? 170 : 30);
            for (var time = 0; time <= 31; time++)
            {
                var frame = reverse ? 199 - time : time;
                Assert.That(surface.Get(frame).Placement.X,
                    Is.EqualTo(!isolated && time >= 30 ? 0.5 : 0), "time " + time);
            }
        }

        [Test]
        public void SelfCheckRejectsAnIsolatedSmallChange()
        {
            var surface = new Surface { Position = n => n == 40 ? 0.5 : 0 };
            surface.Settings.SelfCheck = 10;
            for (var n = 0; n <= 40; n++) surface.Get(n);
            Assert.That(surface.Stat[40].Placement.X, Is.Zero);
        }

        [Test]
        public void SelfCheckExaminesTheWholeWindowInsteadOfAcceptingFiveFrames()
        {
            foreach (var shift in new[] { 0.5, 2.0 })
            {
                // Keep this a self-check-only case. A separately confirmed large
                // residual jump must use ordinary reacquisition, even on this tick.
                var surface = new Surface { Position = n => n >= 40 && n < 45 ? shift : 0, Background = _ => 10 };
                // No conflicting independent lookahead: this exercises only
                // the scheduled check, not an independently supported cut.
                surface.Settings.Scan = false;
                surface.Settings.SelfCheck = 13;
                for (var n = 0; n <= 40; n++) surface.Get(n);
                Assert.That(surface.Stat[40].Placement.X, Is.Zero);
            }
        }

        [Test]
        public void UnproductiveSelfCheckDoesNotBlindTheResidualDropDetector()
        {
            var surface = new Surface
            {
                Position = n => n < 34 ? 0 : 2,
                Background = n => n < 34 ? 10 : 1, ScanRadius = 0.1
            };
            surface.Settings.SelfCheck = 30;
            for (var n = 0; n < 34; n++) surface.Get(n);
            Assert.That(surface.Get(34).Placement.X, Is.EqualTo(2));
        }

        [TestCase(1e-9)]
        [TestCase(0.125)]
        public void BriefPauseDoesNotHideSubThresholdResumption(double resolution)
        {
            var surface = new Surface
            {
                Position = n => n < 30 ? 0 : n < 40 ? 4 + n - 30
                    : 14 + Math.Max(0, Math.Min(10, n - 43)) * 0.01,
                ScanRadius = 1
            };
            surface.Settings.Shake = 1;
            surface.Settings.GeometryResolution = resolution;
            for (var n = 0; n < 80; n++)
                Assert.That(surface.Get(n).Placement.X, Is.EqualTo(surface.Position(n)).Within(1e-9), "frame " + n + "\n" + string.Join("\n", surface.Log));
        }

        [Test]
        public void CoarseSelfChecksWithinToleranceNeverLaunchScanLookahead()
        {
            // The held estimate is slightly worse than coarse per-frame optima.
            // Both the optimum and its diff vary on this stabilized sequence.
            var surface = new Surface
            {
                Position = n => 0.04 * Math.Sin(n),
                DraftOffset = n => -0.04 * Math.Sin(n),
                AlignmentOffset = n => n == 0 ? 0.25 : 0
            };
            surface.Settings.SelfCheck = 20;
            for (var n = 0; n < 120; n++) Assert.That(surface.Get(n).Placement.X, Is.EqualTo(0.25));
            Assert.That(surface.DraftFrames, Is.EqualTo(new[] { 21, 51, 71, 101 }));
            Assert.That(surface.Aligns, Is.EqualTo(2));
            Assert.That(surface.Scans, Is.Zero);
            Assert.That(surface.Repeats, Is.EqualTo(120));
        }

        [Test]
        public void CoarseOutlierDisprovedByRefinementPreservesStabilization()
        {
            var surface = new Surface { DraftOffset = _ => 2 };
            surface.Settings.SelfCheck = 20;
            for (var n = 0; n < 61; n++) Assert.That(surface.Get(n).Placement.X, Is.Zero);
            Assert.That(surface.DraftFrames, Is.EqualTo(new[] { 21, 51 }));
            Assert.That(surface.Aligns, Is.EqualTo(3));
            Assert.That(surface.Scans, Is.Zero);
            Assert.That(surface.Repeats, Is.EqualTo(62)); // coarse endpoint disproved by Repeat
        }

        [Test]
        public void UnmatchedFrameCannotReplaceTheFollowingStableSceneGeometry()
        {
            var surface = new Surface
            {
                Position = n => n < 30 ? 0 : n == 31 ? 9 : 4,
                Background = n => n == 31 ? 8 : 2,
                ScanRadius = 1
            };
            for (var n = 0; n < 90; n++)
            {
                var info = surface.Get(n);
                // Frame 31 has a spurious local optimum due to mismatched sources.
                // Its lower diff must not install a new anchor for ordinary frames.
                Assert.That(info.Placement.X, Is.EqualTo(n < 30 ? 0 : 4), "frame " + n);
            }
            var searches = surface.Aligns + surface.Scans;
            for (var n = 90; n < 120; n++) surface.Get(n);
            Assert.That(surface.Aligns + surface.Scans, Is.EqualTo(searches));
        }

        [Test]
        public void UnmatchedFrameDuringScanDoesNotDerailFollowingFrames()
        {
            var surface = new Surface
            {
                Position = n => n < 30 ? 0 : n == 40 ? 25 : Math.Min(18, 4 + n - 30),
                Background = n => n == 40 ? 25 : 2,
                ScanRadius = 3
            };
            for (var n = 0; n < 110; n++)
            {
                var info = surface.Get(n);
                if (n != 40) Assert.That(info.Placement.X, Is.EqualTo(surface.Position(n)).Within(1e-9), "frame " + n);
            }
        }

        [Test]
        public void SelfCheckFindsScanThatStopsBeforeTheWindowEndpoint()
        {
            foreach (var window in new[] { 12, 30, 50 })
            foreach (var sign in new[] { -1, 1 })
            {
                var surface = new Surface
                {
                    Position = n => sign * 8 * Math.Pow(Math.Max(0, Math.Min(1, (n - window) / (window / 2.0))), 2)
                };
                surface.Settings.Window = window;
                surface.Settings.SelfCheck = window;
                for (var n = 0; n < 3 * window + 10; n++)
                    Assert.That(surface.Get(n).Placement.X, Is.EqualTo(surface.Position(n)).Within(1e-9),
                        $"window={window}, direction={sign}, frame={n}");
            }
        }

        [Test]
        public void StaticCutInLookaheadNeedsOnlyLogarithmicDrafts()
        {
            foreach (var window in new[] { 12, 30, 50 })
            {
                var cut = window + window / 2;
                var surface = new Surface { Position = n => n < cut ? 0 : 8, ScanRadius = 1 };
                surface.Settings.Window = window;
                surface.Settings.SelfCheck = window;
                for (var n = 0; n <= window; n++) Assert.That(surface.Get(n).Placement.X, Is.Zero);
                Assert.That(surface.Scans, Is.Zero);
                Assert.That(surface.Aligns, Is.EqualTo(2));
                Assert.That(surface.Drafts, Is.LessThanOrEqualTo(2 + (int)Math.Ceiling(Math.Log(window, 2))));
                Assert.That(surface.Stat.Count, Is.EqualTo(window + 1));
                for (var n = window + 1; n <= cut + 6; n++)
                    Assert.That(surface.Get(n).Placement.X, Is.EqualTo(surface.Position(n)), "frame " + n);
            }
        }

        [TestCase(false, 0)]
        [TestCase(true, 0)]
        [TestCase(false, 0.02)]
        [TestCase(true, 0.02)]
        public void IndependentJitterBeforeACutDoesNotImplyATrajectory(bool reverse, double drift)
        {
            int Time(int n) => reverse ? 199 - n : n;
            var surface = new Surface
            {
                Position = n => Time(n) < 30 ? 0 : Time(n) < 70 ? 10 + drift * (Time(n) - 30) : 30,
                Background = n => Time(n) >= 30 && Time(n) % 3 == 0 ? 2.3 : 2,
                AlignmentOffset = n => Time(n) >= 30 && Time(n) % 4 < 2 ? 0.25 : 0,
                ScanRadius = 1
            };
            surface.Settings.Window = 50;
            surface.Settings.GeometryResolution = 0.125;
            for (var time = 0; time <= 30; time++) surface.Get(reverse ? 199 - time : time);
            Assert.That(surface.Stat[reverse ? 169 : 30].Placement.X, Is.EqualTo(10));
            if (drift == 0)
                Assert.That(surface.ScanFrames.Any(n => Time(n) < 70), Is.False,
                    "static independent jitter needs no trajectory; refinement of the next scene is allowed");
            else
                Assert.That(surface.Scans, Is.GreaterThan(0), "a directed trend must retain trajectory verification");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void BufferedIsolatedResidualPeaksAreCheckedBeforeIndependentSearch(bool reverse)
        {
            int Time(int n) => reverse ? 199 - n : n;
            var surface = new Surface
            {
                Position = n => Time(n) < 30 ? 0 : Time(n) < 70 ? 10 : 30,
                Background = n => Time(n) > 30 && Time(n) < 70 && Time(n) % 3 == 0 ? 2.3 : 2,
                ScanRadius = 1
            };
            surface.Settings.Window = 50;
            surface.Settings.Shake = 3;
            for (var time = 0; time <= 30; time++) surface.Get(reverse ? 199 - time : time);
            Assert.That(surface.AlignmentFrames.Any(n => Time(n) > 30 && Time(n) < 69), Is.False,
                "isolated content peaks need no independent fit inside the stationary scene");
            Assert.That(surface.ScanFrames.Any(n => Time(n) > 30 && Time(n) < 70), Is.False);
            for (var time = 31; time < 75; time++)
                Assert.That(surface.Get(reverse ? 199 - time : time).Placement.X,
                    Is.EqualTo(time < 70 ? 10 : 30), "frame " + time);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void BufferedContentLevelUsesDraftAndRefinesDisagreement(bool coarseMismatch)
        {
            var surface = new Surface
            {
                Position = n => n < 30 ? 0 : n < 70 ? 10 : 30,
                Background = n => n >= 38 && n < 60 ? 2.3 : 2,
                DraftOffset = n => coarseMismatch && n >= 38 && n < 60 ? 2 : 0,
                ScanRadius = 1
            };
            surface.Settings.Window = 50;
            for (var n = 0; n <= 30; n++) surface.Get(n);
            Assert.That(surface.DraftFrames.Any(n => n >= 38 && n < 60), Is.True);
            Assert.That(surface.AlignmentFrames.Any(n => n >= 38 && n < 60), Is.EqualTo(coarseMismatch),
                "agreement needs no refinement; a coarse discrepancy must reach independent Align");
            for (var n = 31; n < 75; n++)
                Assert.That(surface.Get(n).Placement.X, Is.EqualTo(n < 70 ? 10 : 30), "frame " + n);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void BufferedDarkCutIsNotMaskedByEvidenceFromEarlierPeaks(bool reverse)
        {
            int Time(int n) => reverse ? 199 - n : n;
            var surface = new Surface
            {
                Position = n => Time(n) < 30 ? 0 : Time(n) >= 70 && Time(n) < 72 ? 10.8 : 10,
                Background = n => Time(n) >= 70 && Time(n) < 72 ? 1.5
                    : Time(n) > 30 && Time(n) < 70 && Time(n) % 3 == 0 ? 2.3 : 2,
                ErrorWeight = _ => 0.5,
                ScanRadius = 1
            };
            surface.Settings.Window = 50;
            for (var time = 0; time <= 30; time++) surface.Get(reverse ? 199 - time : time);
            Assert.That(surface.AlignmentFrames.Any(n => Time(n) == 70), Is.True,
                "the two-frame dark scene must be independently checked despite the retained positive evidence");
            // Include the return while the short scene's baseline is still
            // warming up, then verify the stable tail in the issued results.
            for (var time = 31; time < 100; time++)
            {
                var frame = reverse ? 199 - time : time;
                Assert.That(surface.Get(frame).Placement.X, Is.EqualTo(surface.Position(frame)), "frame " + frame);
            }
        }

        [TestCase(false, 2, 1.5)]
        [TestCase(true, 2, 1.5)]
        [TestCase(false, 3, 3)]
        [TestCase(true, 3, 3)]
        [TestCase(false, 5, 1.5)]
        [TestCase(true, 5, 1.5)]
        public void ShortSceneReturnDoesNotWaitForAFullResidualBaseline(bool reverse, int length, double background)
        {
            int Time(int n) => reverse ? 199 - n : n;
            var surface = new Surface
            {
                Position = n => Time(n) >= 30 && Time(n) < 30 + length ? 0.8 : 0,
                Background = n => Time(n) >= 30 && Time(n) < 30 + length ? background : 2,
                ErrorWeight = _ => 0.5
            };
            // Cold start inside the short scene: its own fit is known, but
            // the return occurs before a six-observation baseline exists.
            for (var time = 30; time < 65; time++)
            {
                var frame = reverse ? 199 - time : time;
                Assert.That(surface.Get(frame).Placement.X, Is.EqualTo(surface.Position(frame)), "time " + time);
            }
        }

        [Test]
        public void ProvisionalResidualChecksDoNotAdvanceOrContaminateTheBaseline()
        {
            var residuals = new OverlayPredictor.ResidualHistory(30, 1.5);
            residuals.Observe(1.5);
            residuals.Observe(1.5);
            for (var i = 0; i < 10; i++)
            {
                Assert.That(residuals.ProvisionalLevelShift(2.32), Is.EqualTo(1));
                Assert.That(residuals.ProvisionalLevelShift(1.0), Is.EqualTo(-1));
                Assert.That(residuals.ProvisionalLevelShift(1.5), Is.Zero);
            }
            Assert.That(residuals.Ready, Is.False);
            Assert.That(residuals.Evidence, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RejectedResidualAlarmRetainsIndependentLookaheadForTheNextSmallCut(bool reverse)
        {
            int Time(int n) => reverse ? 199 - n : n;
            var surface = new Surface
            {
                Position = n => Time(n) < 43 ? 0 : 0.8 + (Time(n) - 43) * 0.25,
                Background = n => Time(n) >= 31 && Time(n) <= 34 ? 2.3 : 2
            };
            surface.Settings.Window = 10;
            for (var time = 0; time < 43; time++)
            {
                var frame = reverse ? 199 - time : time;
                Assert.That(surface.Get(frame).Placement.X, Is.EqualTo(surface.Position(frame)), "time " + time);
            }
            Assert.That(surface.DraftFrames.Any(n => Time(n) >= 43), Is.True,
                "a rejected statistical alarm must retain its independent future observations");
            Assert.That(surface.ScanFrames.Any(n => Time(n) < 43), Is.False,
                "the earlier content excursion needs no local trajectory");
            var cut = reverse ? 156 : 43;
            Assert.That(surface.Get(cut).Placement.X, Is.EqualTo(surface.Position(cut)));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MovingStopProbeRejectsItsHeadBeforeSearchingTheWholeWindow(bool reverse)
        {
            int Time(int n) => reverse ? 199 - n : n;
            var surface = new Surface
            {
                Position = n => Time(n) < 20 ? 0 : Time(n) < 40 ? 5 + Time(n) - 20
                    : 25 + (Time(n) - 40) * 0.25,
                ScanDiffOffset = n => Time(n) >= 40 ? 0.2 : 0
            };
            for (var time = 0; time <= 40; time++) surface.Get(reverse ? 199 - time : time);
            surface.ScanFrames.Clear();
            var current = reverse ? 158 : 41;
            Assert.That(surface.Get(current).Placement.X, Is.EqualTo(surface.Position(current)));
            Assert.That(surface.ScanFrames.Select(Time).Max(),
                Is.LessThanOrEqualTo(45));
            Assert.That(surface.ScanFrames.Select(Time).Max(), Is.GreaterThan(41),
                "the stop probe must actually inspect the moving head");
            Assert.That(surface.Log.Last(), Does.Not.Contain("confirmed Scan stop"));
        }

        [Test]
        public void CoarseLookaheadDoesNotCrossKnownBoundary()
        {
            var drafts = new List<int>();
            var surface = new Surface
            {
                Position = n => n < 35 ? 0 : n - 35,
                DraftOffset = n => { drafts.Add(n); return 0; }
            };
            surface.Settings.SelfCheck = 20;
            surface.Cuts.Add(35);
            for (var n = 0; n <= 21; n++) Assert.That(surface.Get(n).Placement.X, Is.Zero);
            Assert.That(drafts, Is.Not.Empty);
            Assert.That(drafts, Is.All.LessThan(35));
            Assert.That(surface.Scans, Is.Zero);
        }

        [Test]
        public void OrthogonalCoarseNoiseDoesNotHideDirectedScan()
        {
            var surface = new Surface
            {
                Position = n => n <= 60 ? 0 : 0.01 * Math.Pow(n - 60, 2),
                DraftOffset = _ => -0.25,
                DraftVerticalOffset = n => n % 2 == 0 ? 1 : -1
            };
            surface.Settings.SelfCheck = 60;
            for (var n = 0; n <= 75; n++)
                Assert.That(surface.Get(n).Placement.X, Is.EqualTo(surface.Position(n)).Within(1e-9), "frame " + n);
        }

        [Test]
        public void ContentResidualChangesDoNotLaunchHiddenScanChains()
        {
            foreach (var background in new Func<int, double>[]
            {
                n => 2 + 0.8 * Math.Sin(n * 0.07),
                n => 2 + n % 40 * 0.03,
                n => n < 20 ? 2 : 3 + 0.05 * Math.Sin(n)
            })
            {
                var surface = new Surface { Position = _ => 0.125, Background = background };
                for (var n = 0; n < 150; n++) Assert.That(surface.Get(n).Placement.X, Is.EqualTo(0.125));
                var decisions = surface.Log.Count(message => message.Contains("Predictor: scan;")
                    || message.Contains("Predictor: align;"));
                Assert.That(decisions, Is.GreaterThan(0), "the content must actually trigger diagnostic probes");
                // Each current-frame probe may scan once, possibly escalating to
                // Align. Static geometry must never add a hidden future Scan chain.
                Assert.That(surface.Scans, Is.LessThanOrEqualTo(decisions));
            }
        }
    }
}
