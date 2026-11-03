using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using AvsFilterNet;

namespace AutoOverlay.Overlay
{
    public record OverlayMapper
    {
        private int frameNumber;
        private OverlayInput input;
        private OverlaySequence sequence;
        private OverlaySequence[] extraSequences;
        private OverlayInfo main;
        private OverlayInfo[] extra;
        private OverlayStabilization stabilization;

        public OverlayMapper(int frameNumber, OverlayInput input, OverlaySequence main, OverlaySequence[] extra, OverlayStabilization stabilization)
        {
            main = main.ScaleBySource(input.SourceSize);
            extra = extra.Select(p => p.ScaleBySource(input.SourceSize)).ToArray();
            this.frameNumber = frameNumber;
            this.input = input;
            this.sequence = main;
            this.extraSequences = extra;
            this.main = main[frameNumber];
            this.extra = extra.Select(p => p[frameNumber]).ToArray();
            this.stabilization = stabilization;
            if (input.ExtraClips.Count != extra.Length)
                throw new AvisynthException();
        }

        public static OverlayMapper For(
            int frameNumber, 
            OverlayInput input,
            List<OverlayInfo> main, 
            OverlayStabilization stabilization, 
            params List<OverlayInfo>[] extra)
        {
            return new OverlayMapper(frameNumber, input, OverlaySequence.Of(main), extra.Select(OverlaySequence.Of).ToArray(), stabilization);
        }

        public static OverlayMapper For(
            OverlayInput input, 
            OverlayInfo main,
            OverlayStabilization stabilization,
            params OverlayInfo[] extra)
        {
            return new OverlayMapper(main.FrameNumber, input, OverlaySequence.Of(main), extra.Select(OverlaySequence.Of).ToArray(), stabilization);
        }

        public OverlayMapper ForFrame(int frameNumber)
        {
            // Sequences are already scaled by the constructor; reuse them for neighbouring frames.
            return this with
            {
                frameNumber = frameNumber,
                main = sequence[frameNumber],
                extra = extraSequences.Select(p => p[frameNumber]).ToArray()
            };
        }

        public IEnumerable<OverlayMapper> GetNeighbours() => sequence
            .GetNeighbours(frameNumber, stabilization.DiffTolerance, stabilization.AreaTolerance, stabilization.Length)
            .Select(p => p.FrameNumber)
            .Where(frame => !extraSequences.Any() || extraSequences.All(p => p.HasFrame(frame)))
            .Select(ForFrame);

        public RectangleD GetCanvas()
        {
            var candidates = GetCanvasCandidates(false);
            var maxArea = candidates.Max(p => p.Area);
            return candidates
                .Where(p => Math.Abs(p.Area - maxArea) < OverlayConst.EPSILON)
                .Aggregate((acc, c) => acc.Union(c))
                .Let(rect => input.IgnoreAspectRatio || input.FixedSource
                    ? rect : rect.Crop(input.TargetSize.GetAspectRatio(), GetCenter(main.SourceRectangle, main.OverlayRectangle)));
        }

        private Space GetCenter(RectangleD source, RectangleD overlay)
        {
            var balance = (input.OverlayBalance + Space.One) / 2;
            return (source.Location + source.AsSpace() / 2) * balance.Remaining() +
                   (overlay.Location + overlay.AsSpace() / 2) * balance;
        }

        private RectangleD[] GetCanvasCandidates(bool preserveSpare)
        {
            if (input.FixedSource)
                return new[] { main.SourceRectangle.Expand(input.TargetSize.GetAspectRatio()) };
            var union = extra
                .Where((_, i) => !input.ExtraClips[i].Minor)
                .Select(p => p.Union)
                .Aggregate(main.Union, (acc, rect) => acc.Union(rect));

            var canvas = input.IgnoreAspectRatio ? union : union.Expand(input.TargetSize.GetAspectRatio());
            var center = GetCenter(main.SourceRectangle, main.OverlayRectangle);

            // Outer bounds
            var borderShares = RectangleD.Difference(canvas, union, false).BorderShares;
            var crop = borderShares.Eval(
                canvas.AsSpace().Repeat(),
                input.OuterBounds,
                (share, length, max) => max > 1 ? Math.Max(length * share - max, 0) : length * Math.Max(0, share - max));
            canvas = canvas.Crop(crop);

            var limit = input.InnerBounds.Eval(canvas.AsSpace().Repeat(), (mult, length) => mult > 1 ? mult : length * mult);
            var diff = RectangleD.Difference(main.SourceRectangle, main.OverlayRectangle, true);

            // Inner bounds
            IEnumerable<RectangleD> IterateCrop(RectangleD canvas, RectangleD limit)
            {
                var crops = new HashSet<RectangleD>();

                void ConditionalAdd(RectangleD emptyArea, params RectangleD[] variants)
                {
                    if (emptyArea.Area > 0 && emptyArea.Intersect(canvas).Area > 0)
                        foreach (var variant in variants)
                            crops.Add(variant);
                }

                ConditionalAdd(diff.LeftTop,
                    RectangleD.FromLTRB(diff.LeftTop.Right - canvas.Left - limit.Left, 0, 0, 0),
                    RectangleD.FromLTRB(0, diff.LeftTop.Bottom - canvas.Top - limit.Top, 0, 0));
                ConditionalAdd(diff.RightTop,
                    RectangleD.FromLTRB(0, 0, canvas.Right - diff.RightTop.Left - limit.Right, 0),
                    RectangleD.FromLTRB(0, diff.RightTop.Bottom - canvas.Top - limit.Top, 0, 0));
                ConditionalAdd(diff.RightBottom,
                    RectangleD.FromLTRB(0, 0, canvas.Right - diff.RightBottom.Left - limit.Right, 0),
                    RectangleD.FromLTRB(0, 0, 0, canvas.Bottom - diff.RightBottom.Top - limit.Bottom));
                ConditionalAdd(diff.LeftBottom,
                    RectangleD.FromLTRB(diff.LeftBottom.Right - canvas.Left - limit.Left, 0, 0, 0),
                    RectangleD.FromLTRB(0, 0, 0, canvas.Bottom - diff.LeftBottom.Top - limit.Bottom));

                crops.RemoveWhere(p => !p.LTRB().Any(p => p > RectangleD.EPSILON));
                if (!crops.Any())
                {
                    yield return canvas;
                }

                foreach (var c in crops
                             .Where(p => p.LTRB().Any(p => p > RectangleD.EPSILON))
                             .Select(canvas.Crop)
                             .Select(p => preserveSpare ? p : p.Crop(input.TargetSize.GetAspectRatio(), center))
                             .SelectMany(p => IterateCrop(p, limit)))
                {
                    yield return c;
                }
            }


            return IterateCrop(canvas, limit)
                .Union(IterateCrop(canvas, RectangleD.Empty))
                .ToArray();
        }

        public RectangleD GetStabilizedCanvas()
        {
            if (stabilization.Length <= 0 || input.FixedSource) return GetCanvas();
            var neighbours = GetNeighbours().ToArray();
            if (neighbours.Length == 0) return GetCanvas();

            // Keep the spare space until all neighbouring constraints have been intersected.
            // Cropping each frame to the target aspect first would discard useful space on
            // the other axis and force an unnecessary zoom.
            var candidates = GetCanvasCandidates(true);
            var shared = new List<RectangleD>();
            foreach (var candidate in candidates) AddCanvasCandidate(shared, candidate);
            var sharedSource = main.SourceRectangle;
            var sharedOverlay = main.OverlayRectangle;
            var previous = this;
            var previousCandidates = candidates;
            foreach (var neighbour in neighbours)
            {
                var neighbourCandidates = neighbour.HasSameCanvasGeometry(this) ? candidates :
                    neighbour.HasSameCanvasGeometry(previous) ? previousCandidates : neighbour.GetCanvasCandidates(true);
                if (!ReferenceEquals(neighbourCandidates, candidates) && !ReferenceEquals(neighbourCandidates, previousCandidates))
                {
                    var intersections = new List<RectangleD>();
                    foreach (var current in shared)
                        foreach (var candidate in neighbourCandidates)
                            AddCanvasCandidate(intersections, RectangleD.Intersect(current, candidate));
                    if (intersections.Count == 0) return GetCanvas();
                    shared = intersections;
                }
                sharedSource = RectangleD.Intersect(sharedSource, neighbour.main.SourceRectangle);
                sharedOverlay = RectangleD.Intersect(sharedOverlay, neighbour.main.OverlayRectangle);
                previous = neighbour;
                previousCandidates = neighbourCandidates;
            }

            // Anchor the crop to the common main-source geometry, not the current frame.
            var center = sharedSource.Width > 0 && sharedSource.Height > 0 &&
                         sharedOverlay.Width > 0 && sharedOverlay.Height > 0
                ? GetCenter(sharedSource, sharedOverlay)
                : shared[0].Location + shared[0].AsSpace() / 2;
            var best = RectangleD.Empty;
            var bestDistance = double.PositiveInfinity;
            foreach (var candidate in shared)
            {
                var fitted = input.IgnoreAspectRatio ? candidate :
                    candidate.Crop(input.TargetSize.GetAspectRatio(), center);
                var delta = fitted.Location + fitted.AsSpace() / 2 - center;
                var distance = delta.X * delta.X + delta.Y * delta.Y;
                if (fitted.Area > best.Area + OverlayConst.EPSILON ||
                    Math.Abs(fitted.Area - best.Area) < OverlayConst.EPSILON && distance < bestDistance)
                {
                    best = fitted;
                    bestDistance = distance;
                }
            }
            return best;
        }

        private static void AddCanvasCandidate(List<RectangleD> candidates, RectangleD candidate)
        {
            if (candidate.Width <= 0 || candidate.Height <= 0) return;
            static bool Contains(RectangleD outer, RectangleD inner) =>
                outer.Left <= inner.Left && outer.Top <= inner.Top &&
                outer.Right >= inner.Right && outer.Bottom >= inner.Bottom;

            // A contained alternative cannot produce a larger common viewport.
            // Keep distinct crop alternatives separate: their bounding union may contain gaps.
            for (var i = candidates.Count - 1; i >= 0; i--)
            {
                if (Contains(candidates[i], candidate)) return;
                if (Contains(candidate, candidates[i])) candidates.RemoveAt(i);
            }
            candidates.Add(candidate);
        }

        private bool HasSameCanvasGeometry(OverlayMapper other)
        {
            static bool SameRectangle(RectangleD a, RectangleD b) =>
                a.X == b.X && a.Y == b.Y && a.Width == b.Width && a.Height == b.Height;

            if (!SameRectangle(main.SourceRectangle, other.main.SourceRectangle)) return false;
            if (input.FixedSource) return true;
            if (!SameRectangle(main.OverlayRectangle, other.main.OverlayRectangle)) return false;
            for (var i = 0; i < extra.Length; i++)
                if (!input.ExtraClips[i].Minor && !SameRectangle(extra[i].Union, other.extra[i].Union))
                    return false;
            return true;
        }

        internal (RectangleD Bounds, float Angle)[] GetOverlayRegions()
        {
            var canvas = GetStabilizedCanvas();
            var coef = input.TargetSize.AsSpace() / canvas;
            var target = new RectangleD(Space.Empty, input.TargetSize);
            return new[] { main }.Concat(extra)
                .Select(info => (RectangleD.Intersect(target,
                    info.OverlayRectangle.Offset(-canvas.Location).Scale(coef)), info.Angle)).ToArray();
        }

        public OverlayData GetOverlayData()
        {
            var canvas = GetStabilizedCanvas();
            var coef = input.TargetSize.AsSpace() / canvas;
            var offset = -canvas.Location;
            canvas = new RectangleD(Space.Empty, input.TargetSize);

            (Rectangle region, RectangleD crop, Warp warp) GetRegionAndCrop(RectangleD rect, SizeD size, Warp warpIn, double angle)
            {
                var rotate = angle != 0;

                rect = rect.Offset(offset).Scale(coef);
                var targetRect = rotate ? rect.Floor() : RectangleD.Intersect(canvas, rect).Floor();
                var crop = rect.Eval(targetRect, (t, u) => Math.Abs(t - u));
                crop = crop.Scale(size.AsSpace() / rect.Size);
                return (targetRect, crop.IsEmpty ? RectangleD.Empty : crop, warpIn.Scale(coef));
            }

            var (targetSrc, srcCrop, srcWarp) = GetRegionAndCrop(main.SourceRectangle, input.SourceSize, main.SourceWarp, 0);
            var (targetOver, overCrop, overWarp) = GetRegionAndCrop(main.OverlayRectangle, input.OverlaySize, main.OverlayWarp, main.Angle);

            var extraClips = from p in input.ExtraClips.Select((p, i) => Tuple.Create(p.Info.Size, extra[i]))
                             let size = p.Item1
                             let info = p.Item2
                             let regionAndCrop = GetRegionAndCrop(info.OverlayRectangle, size, info.OverlayWarp, info.Angle)
                             select new OverlayData
                             {
                                 Diff = info.Diff,
                                 SourceBaseSize = input.SourceSize,
                                 Source = targetSrc,
                                 SourceCrop = srcCrop,
                                 SourceWarp = srcWarp,
                                 OverlayBaseSize = size,
                                 Overlay = regionAndCrop.region,
                                 OverlayCrop = regionAndCrop.crop,
                                 OverlayAngle = info.Angle,
                                 OverlayWarp = regionAndCrop.warp,
                                 Coef = coef.X,
                             };
            var extraClipList = extraClips.ToList();

            return new OverlayData
            {
                Diff = main.Diff,
                SourceBaseSize = input.SourceSize,
                Source = targetSrc,
                SourceCrop = srcCrop,
                SourceWarp = srcWarp,
                OverlayBaseSize = input.OverlaySize,
                Overlay = targetOver,
                OverlayCrop = overCrop,
                OverlayAngle = main.Angle,
                OverlayWarp = overWarp,
                Coef = coef.X,
                ExtraClips = extraClipList,
                ActiveArea = extraClipList
                    .Select(p => p.Overlay)
                    .Aggregate(Rectangle.Union(targetSrc, targetOver), Rectangle.Union)
            }.Also(data => data.ExtraClips.ForEach(p => p.ActiveArea = data.ActiveArea));
        }
    }
}
