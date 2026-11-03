using AutoOverlay.Overlay;
using AutoOverlay;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework.Internal;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Reflection;

namespace AutoOverlayTests
{
    [TestFixture]
    public class OverlayTest
    {
        [TestCase(false)]
        [TestCase(true)]
        public void CanvasStabilizationUsesSpareSpaceWithoutCroppingStableAxis(bool horizontal)
        {
            var size = horizontal ? new Size(120, 100) : new Size(100, 120);
            var input = new OverlayInput { SourceSize = size, OverlaySize = size,
                TargetSize = new Size(100, 100), OverlayBalance = Space.Empty };
            var frames = Enumerable.Range(0, 3).Select(n => new OverlayInfo
            {
                FrameNumber = n, SourceSize = size, OverlaySize = size,
                Placement = horizontal ? new Space((n - 1) * 2, 0) : new Space(0, (n - 1) * 2), Diff = 1
            }).ToList();
            foreach (var n in Enumerable.Range(0, 3))
            {
                var mapper = OverlayMapper.For(n, input, frames, new OverlayStabilization(2, 1, 0.2));
                var canvas = mapper.GetStabilizedCanvas();
                Assert.That(canvas.X, Is.EqualTo(horizontal ? 10 : 0).Within(1e-7));
                Assert.That(canvas.Y, Is.EqualTo(horizontal ? 0 : 10).Within(1e-7));
                Assert.That(canvas.Width, Is.EqualTo(100).Within(1e-7));
                Assert.That(canvas.Height, Is.EqualTo(100).Within(1e-7));
            }
        }

        [Test]
        public void CanvasStabilizationKeepsAspectAndMainAnchorWhenExtraLayerReachesEdge()
        {
            var size = new Size(100, 120);
            var input = new OverlayInput { SourceSize = size, OverlaySize = size,
                TargetSize = new Size(200, 100), ExtraClips = new List<ExtraClip> { new ExtraClip() } };
            var frames = Enumerable.Range(0, 3).Select(n => new OverlayInfo
            {
                FrameNumber = n, SourceSize = size, OverlaySize = size, Placement = Space.Empty, Diff = 1
            }).ToList();
            var extra = frames.Select((p, n) => new OverlayInfo
            {
                FrameNumber = n, SourceSize = size, OverlaySize = new Size(100, 124),
                Placement = new Space(100, n - 2), Diff = 1
            }).ToList();
            foreach (var n in Enumerable.Range(0, 3))
            {
                var mapper = OverlayMapper.For(n, input, frames, new OverlayStabilization(2, 1, 0.2), extra);
                var canvas = mapper.GetStabilizedCanvas();
                Assert.That(canvas.X, Is.EqualTo(0).Within(1e-7));
                Assert.That(canvas.Y, Is.EqualTo(10).Within(1e-7));
                Assert.That(canvas.Width, Is.EqualTo(200).Within(1e-7));
                Assert.That(canvas.Height, Is.EqualTo(100).Within(1e-7));
                Assert.That(input.TargetSize.Width / canvas.Width,
                    Is.EqualTo(input.TargetSize.Height / canvas.Height).Within(1e-7));
                Assert.That(extra[n].OverlayRectangle.Top, Is.LessThanOrEqualTo(canvas.Top));
                Assert.That(extra[n].OverlayRectangle.Bottom, Is.GreaterThanOrEqualTo(canvas.Bottom));
            }
        }

        [Test]
        public void CanvasStabilizationWithoutSpareSpaceCropsBothAxes()
        {
            var size = new Size(100, 100);
            var input = new OverlayInput { SourceSize = size, OverlaySize = size,
                TargetSize = size, InnerBounds = RectangleD.One, OuterBounds = RectangleD.One };
            var frames = Enumerable.Range(0, 3).Select(n => new OverlayInfo
            {
                FrameNumber = n, SourceSize = size, OverlaySize = size,
                Placement = new Space((n - 1) * 2, (n - 1) * 2), Diff = 1
            }).ToList();
            foreach (var n in new[] { 0, 2 })
            {
                var mapper = OverlayMapper.For(n, input, frames, new OverlayStabilization(2, 1, 0.2));
                var canvas = mapper.GetStabilizedCanvas();
                Assert.That(canvas.X, Is.EqualTo(0).Within(1e-7));
                Assert.That(canvas.Y, Is.EqualTo(0).Within(1e-7));
                Assert.That(canvas.Width, Is.EqualTo(100).Within(1e-7));
                Assert.That(canvas.Height, Is.EqualTo(100).Within(1e-7));
                Assert.That(canvas.Area, Is.LessThan(mapper.GetCanvas().Area));
            }
        }

        [Test]
        public void CanvasStabilizationKeepsCropAlternativesSeparateToAvoidEmptyCorners()
        {
            var size = new Size(100, 120);
            var input = new OverlayInput { SourceSize = size, OverlaySize = size,
                TargetSize = new Size(100, 100) };
            var frames = Enumerable.Range(0, 3).Select(n => new OverlayInfo
            {
                FrameNumber = n, SourceSize = size, OverlaySize = size,
                Placement = new Space(20 + n, 20 - n), Diff = 1
            }).ToList();
            var canvas = OverlayMapper.For(1, input, frames, new OverlayStabilization(2, 1, 0.2)).GetStabilizedCanvas();
            Assert.That(canvas.Width, Is.GreaterThan(0));
            Assert.That(canvas.AspectRatio, Is.EqualTo(1).Within(1e-7));
            foreach (var info in frames)
                for (var y = 0; y <= 10; y++)
                    for (var x = 0; x <= 10; x++)
                    {
                        var point = new Space(canvas.Left + canvas.Width * x / 10, canvas.Top + canvas.Height * y / 10);
                        Assert.That(info.SourceRectangle.Contains(point) || info.OverlayRectangle.Contains(point),
                            Is.True, $"Empty point {point} on frame {info.FrameNumber}");
                    }
        }

        [TestCase(true, 1, false)]
        [TestCase(true, -1, false)]
        [TestCase(false, 1, false)]
        [TestCase(false, -1, false)]
        [TestCase(true, 1, true)]
        [TestCase(false, -1, true)]
        public void FitScreenStabilizationCoversEveryBorderPixel(bool horizontal, int direction, bool nextDiffOutlier)
        {
            var size = new Size(100, 100);
            var input = new OverlayInput
            {
                SourceSize = size, OverlaySize = size, InnerBounds = RectangleD.One,
                TargetSize = horizontal ? new Size(1920, 1080) : new Size(1080, 1920)
            };
            var frames = Enumerable.Range(0, 3).Select(n =>
            {
                var shift = direction * (48.125 + n * 0.25);
                return new OverlayInfo
                {
                    FrameNumber = n, SourceSize = size, OverlaySize = size,
                    Placement = horizontal ? new Space(shift, 0) : new Space(0, shift),
                    Diff = nextDiffOutlier && n == 2 ? 10 : 1
                };
            }).ToList();
            var stabilization = new OverlayStabilization(2, 0.1, 0.02);
            var mapper = OverlayMapper.For(1, input, frames, stabilization);
            var stabilized = mapper.GetStabilizedCanvas();
            Assert.That(stabilized.Area, Is.LessThan(mapper.GetCanvas().Area));
            if (nextDiffOutlier)
            {
                var matchingFrames = frames.Take(2).ToList();
                var expected = OverlayMapper.For(1, input, matchingFrames, stabilization).GetStabilizedCanvas();
                Assert.That(stabilized, Is.EqualTo(expected));
            }

            var regions = frames.Select(p => mapper.ForFrame(p.FrameNumber).GetOverlayRegions()[0].Bounds).ToArray();
            for (var n = 0; n < frames.Count; n++)
            {
                var data = mapper.ForFrame(n).GetOverlayData();
                AssertBorderPixelsCovered(data, input.TargetSize, n);
                var bounds = OverlayRender.StableBounds(regions, new[] { true, true, true }, n, 4);
                data.Overlay = OverlayRender.GetStableCropRegion(data.Overlay, bounds, input.TargetSize);
                AssertBorderPixelsCovered(data, input.TargetSize, n);
            }
        }

        [Test]
        public void CropStabilizationDoesNotAmplifyStepsFromStaticToScan(
            [Values(true, false)] bool horizontal, [Values(1, -1)] int direction,
            [Values(1, 2, 5, 10)] int step, [Values(false, true)] bool resize)
        {
            const int scanStart = 40;
            const int frameCount = 90;
            const int tolerance = 4;
            const int radius = OverlayConst.ENGINE_HISTORY_LENGTH;
            var frameSize = new Size(1600, 1600);
            var regions = Enumerable.Range(0, frameCount).Select(n =>
            {
                var elapsed = direction * Math.Max(0, n - scanStart);
                var move = step * elapsed;
                var radiusChange = resize ? elapsed : 0;
                var edge = 600.25 - radiusChange;
                var size = 350 + 2 * radiusChange;
                return new RectangleD(edge + (horizontal ? move : 0), edge + (horizontal ? 0 : move), size, size);
            }).ToArray();
            var originalRegions = regions.Select(p => p.Floor()).ToArray();
            int MaxStep(Func<Rectangle, int> edge) => originalRegions.Zip(originalRegions.Skip(1),
                (a, b) => Math.Abs(edge(a) - edge(b))).Max();
            var leftStep = MaxStep(p => p.Left);
            var topStep = MaxStep(p => p.Top);
            var rightStep = MaxStep(p => p.Right);
            var bottomStep = MaxStep(p => p.Bottom);

            var previous = Rectangle.Empty;
            var croppedDuringScan = false;
            for (var n = scanStart - tolerance * 2; n <= scanStart + tolerance * 2; n++)
            {
                var window = regions.Skip(n - radius).Take(radius * 2 + 1).ToArray();
                var bounds = OverlayRender.StableBounds(window, window.Select(_ => true).ToArray(), radius, tolerance);
                var original = originalRegions[n];
                var stable = OverlayRender.GetStableCropRegion(original, bounds, frameSize);
                Assert.That(original.Contains(stable), Is.True, $"Frame {n}");
                Assert.That(stable.Left - original.Left, Is.LessThanOrEqualTo(tolerance), $"Frame {n}, left crop");
                Assert.That(stable.Top - original.Top, Is.LessThanOrEqualTo(tolerance), $"Frame {n}, top crop");
                Assert.That(original.Right - stable.Right, Is.LessThanOrEqualTo(tolerance), $"Frame {n}, right crop");
                Assert.That(original.Bottom - stable.Bottom, Is.LessThanOrEqualTo(tolerance), $"Frame {n}, bottom crop");
                if (n >= scanStart && stable != original) croppedDuringScan = true;
                if (!previous.IsEmpty)
                {
                    Assert.That(Math.Abs(stable.Left - previous.Left), Is.LessThanOrEqualTo(leftStep), $"Frame {n}, left step");
                    Assert.That(Math.Abs(stable.Top - previous.Top), Is.LessThanOrEqualTo(topStep), $"Frame {n}, top step");
                    Assert.That(Math.Abs(stable.Right - previous.Right), Is.LessThanOrEqualTo(rightStep), $"Frame {n}, right step");
                    Assert.That(Math.Abs(stable.Bottom - previous.Bottom), Is.LessThanOrEqualTo(bottomStep), $"Frame {n}, bottom step");
                }
                previous = stable;
            }
            Assert.That(croppedDuringScan, Is.True);
        }

        [Test]
        public void CropStabilizationStopsAtUnsupportedGeometry()
        {
            RectangleD[] regions = [new(14, 14, 80, 80), new(12, 12, 80, 80), new(10, 10, 80, 80), new(11, 11, 80, 80)];
            bool[] supported = [true, false, true, true];
            Assert.That(OverlayRender.StableBounds(regions, supported, 1, 4), Is.EqualTo(regions[1]));
            Assert.That(OverlayRender.StableBounds(regions, supported, 2, 4), Is.EqualTo(new RectangleD(11, 11, 79, 79)));
        }

        private static void AssertBorderPixelsCovered(OverlayData data, Size size, int frame)
        {
            void AssertCovered(int x, int y)
            {
                if (!data.Source.Contains(x, y) && !data.Overlay.Contains(x, y))
                    Assert.Fail($"Frame {frame}: output pixel ({x}, {y}) is uncovered. Source: {data.Source}, overlay: {data.Overlay}.");
            }

            for (var x = 0; x < size.Width; x++)
            {
                AssertCovered(x, 0);
                AssertCovered(x, size.Height - 1);
            }
            for (var y = 0; y < size.Height; y++)
            {
                AssertCovered(0, y);
                AssertCovered(size.Width - 1, y);
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void CanvasStabilizationPreservesDisabledAndFixedSourceModes(bool fixedSource)
        {
            var size = new Size(100, 120);
            var input = new OverlayInput { SourceSize = size, OverlaySize = size,
                TargetSize = new Size(100, 100), FixedSource = fixedSource };
            var frames = Enumerable.Range(0, 3).Select(n => new OverlayInfo
            {
                FrameNumber = n, SourceSize = size, OverlaySize = size,
                Placement = new Space(n, n), Diff = 1
            }).ToList();
            var mapper = OverlayMapper.For(1, input, frames, new OverlayStabilization(fixedSource ? 2 : 0, 1, 0.2));
            Assert.That(mapper.GetStabilizedCanvas(), Is.EqualTo(mapper.GetCanvas()));
        }

        [Test]
        public void SubpixelSearchPreservesEmptyCandidateSet()
        {
            var method = typeof(OverlayEngine).GetMethod("AutoAlignSubpixel", BindingFlags.Instance | BindingFlags.NonPublic);
            // Empty refinement must not require an initialized AviSynth graph.
            var engine = (OverlayEngine)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(OverlayEngine));
            var result = (SortedSet<OverlayData>)method.Invoke(engine,
                new object[] { 388, Array.Empty<OverlayData>(), null, null, null });
            Assert.That(result, Is.Empty);
        }

        [Test]
        public void EquivalentSearchCropsAreDeduplicatedByHashSet()
        {
            var type = typeof(OverlayEngine).GetNestedType("TestOverlay", BindingFlags.NonPublic);
            object Candidate(double left)
            {
                var candidate = Activator.CreateInstance(type, true);
                type.GetProperty("Crop").SetValue(candidate, RectangleD.FromLTRB(left, 0, left + 1, 1));
                return candidate;
            }
            var first = Candidate(0.0001);
            var sameCell = Candidate(0.0004);
            var nextCell = Candidate(0.0006);
            Assert.That(first.Equals(sameCell), Is.True);
            Assert.That(first.GetHashCode(), Is.EqualTo(sameCell.GetHashCode()));
            Assert.That(sameCell.Equals(nextCell), Is.False);
            Assert.That(new HashSet<object> { first, sameCell, nextCell }.Count, Is.EqualTo(2));
        }

        [Test]
        public void RectangleRepresentationIsPartOfEqualityAndHash()
        {
            var rectangle = new RectangleD(2, 3, 5, 8);
            var margins = RectangleD.FromLTRB(2, 3, 7, 11);
            Assert.That(rectangle.Equals(margins), Is.False);
            Assert.That(margins.Equals(rectangle), Is.False);
            Assert.That(rectangle.GetHashCode(), Is.Not.EqualTo(margins.GetHashCode()));
            Assert.That(margins, Is.EqualTo(RectangleD.FromLTRB(2, 3, 7, 11)));
            Assert.That(margins.GetHashCode(), Is.EqualTo(RectangleD.FromLTRB(2, 3, 7, 11).GetHashCode()));
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr LoadLibrary(string dllToLoad);

        [Test]
        public void TestOverlayWithoutRotation()
        {
            var srcSize = new Size(1920, 1080);
            var overSize = new Size(1920, 800);
            var data = new OverlayData
            {
                Source = new Rectangle(Point.Empty, srcSize),
                Overlay = new Rectangle(new Point(20,50), (Size)BilinearRotate.CalculateSize(1600, 666, 2)),
                SourceBaseSize = srcSize,
                OverlayBaseSize = overSize,
                OverlayAngle = 2,
                OverlayWarp = Warp.Empty,
                Coef = 1
            };
            var info = data.GetOverlayInfo();
            Assert.AreEqual(data.Overlay.Size, (Size)info.OverlayRectangle.Size);
            var input = new OverlayInput
            {
                SourceSize = srcSize,
                OverlaySize = overSize,
                TargetSize = srcSize,
                InnerBounds = RectangleD.Empty,
                OuterBounds = RectangleD.Empty,
                FixedSource = false,
                OverlayBalance = Space.Empty,
                ExtraClips = new List<ExtraClip>()
            };
            var data2 = OverlayMapper.For(input, info, new OverlayStabilization(0, 0, 0)).GetOverlayData();
            Assert.AreEqual(data, data2);
        }
    }
}
