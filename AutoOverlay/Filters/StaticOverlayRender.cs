using AutoOverlay;
using AutoOverlay.AviSynth;
using AutoOverlay.Overlay;
using AvsFilterNet;
using System.Drawing;
using System.Linq;

[assembly: AvisynthFilterClass(
    typeof(StaticOverlayRender),
    nameof(StaticOverlayRender),
    "cc[X]f[Y]f[Angle]f[OverlayWidth]f[OverlayHeight]f[WarpPoints]s[Diff]f[SourceMask]c[OverlayMask]c" +
    "[SourceCrop]c[OverlayCrop]c[SourceChromaLocation]s[OverlayChromaLocation]s[ExtraClips]c[Preset]s" +
    "[InnerBounds]c[OuterBounds]c[OverlayBalanceX]f[OverlayBalanceY]f[FixedSource]b[IgnoreAspectRatio]b" +
    "[OverlayMode]s[Width]i[Height]i[PixelType]s[Gradient]i[Noise]i" +
    "[BorderOffset]c[SrcColorBorderOffset]c[OverColorBorderOffset]c" +
    "[MaskMode]b[Opacity]f[ColorAdjust]f[ColorBuckets]i[ColorDither]f[ColorExclude]i[ColorFramesCount]i[ColorFramesDiff]f" +
    "[AdjustChannels]s[GradientColor]f[ColorFrames]i*[ColorMatchTarget]c[Matrix]s[SourceMatrix]s[OverlayMatrix]s" +
    "[Upsize]s[Downsize]s[ChromaResize]s[Rotate]s[Preview]b[SourceName]s[OverlayName]s[Legend]i[Debug]b[Invert]b" +
    "[Background]s[BackgroundClip]c[BlankColor]i[BackBalance]f[BackBlur]i[BackCoef]f[FullScreen]b[EdgeGradient]s[BitDepth]i" + 
    "[SkipLayers]i*[CropStabilization]f",
    OverlayConst.DEFAULT_MT_MODE)]
namespace AutoOverlay
{
    public class StaticOverlayRender : OverlayRender
    {
        [AvsArgument(Required = true)]
        public override Clip Source { get; protected set; }

        [AvsArgument(Required = true)]
        public override Clip Overlay { get; protected set; }

        [AvsArgument(Required = true)]
        public double X { get; private set; }

        [AvsArgument(Required = true)]
        public double Y { get; private set; }

        [AvsArgument(Min = -360, Max = 360)]
        public double Angle { get; private set; }

        [AvsArgument(Min = 1)]
        public double OverlayWidth { get; private set; }

        [AvsArgument(Min = 1)]
        public double OverlayHeight { get; private set; }

        [AvsArgument]
        public string WarpPoints { get; private set; }

        [AvsArgument]
        public double Diff { get; private set; }

        [AvsArgument]
        public override Clip SourceMask { get; protected set; }

        [AvsArgument]
        public override Clip OverlayMask { get; protected set; }

        [AvsArgument]
        public override RectangleD SourceCrop { get; protected set; }

        [AvsArgument]
        public override RectangleD OverlayCrop { get; protected set; }

        [AvsArgument]
        public override ChromaLocation? SourceChromaLocation { get; protected set; }

        [AvsArgument]
        public override ChromaLocation? OverlayChromaLocation { get; protected set; }

        [AvsArgument]
        public override OverlayClip[] ExtraClips { get; protected set; }

        [AvsArgument]
        public override OverlayRenderPreset Preset { get; protected set; }

        [AvsArgument(Min = 0)]
        public override RectangleD InnerBounds { get; protected set; }

        [AvsArgument(Min = 0)]
        public override RectangleD OuterBounds { get; protected set; }

        [AvsArgument(Min = -1, Max = 1)]
        public override Space OverlayBalance { get; set; }

        [AvsArgument]
        public override bool FixedSource { get; protected set; }

        [AvsArgument]
        public override bool IgnoreAspectRatio { get; protected set; }

        public override int OverlayOrder { get; protected set; }
        public override double StabilizationDiffTolerance { get; protected set; }
        public override double StabilizationAreaTolerance { get; protected set; }
        public override int StabilizationLength { get; protected set; }

        [AvsArgument]
        public override string OverlayMode { get; protected set; } = "blend";

        [AvsArgument(Min = 0)]
        public override int Width { get; protected set; }

        [AvsArgument(Min = 0)]
        public override int Height { get; protected set; }

        [AvsArgument]
        public override string PixelType { get; protected set; }

        [AvsArgument(Min = 0)]
        public override int Gradient { get; protected set; }

        [AvsArgument(Min = 0)]
        public override int Noise { get; protected set; }

        [AvsArgument(Min = 0)]
        public override Rectangle BorderOffset { get; protected set; } = Rectangle.Empty;

        [AvsArgument(Min = 0)]
        public override Rectangle SrcColorBorderOffset { get; protected set; } = Rectangle.Empty;

        [AvsArgument(Min = 0)]
        public override Rectangle OverColorBorderOffset { get; protected set; } = Rectangle.Empty;

        [AvsArgument(Min = 0)]
        public override bool MaskMode { get; protected set; }

        [AvsArgument(Min = 0, Max = 1)]
        public override double Opacity { get; protected set; } = 1;

        [AvsArgument(Min = -1, Max = 1)]
        public override double ColorAdjust { get; protected set; } = -1;

        [AvsArgument(Min = 10, Max = 1000000)]
        public override int ColorBuckets { get; protected set; } = OverlayConst.COLOR_BUCKETS_COUNT;

        [AvsArgument(Min = 0, Max = 1)]
        public override double ColorDither { get; protected set; } = OverlayConst.COLOR_DITHER;

        [AvsArgument(Min = 0, Max = 100)]
        public override int ColorExclude { get; protected set; } = 0;

        [AvsArgument(Min = 0, Max = OverlayConst.ENGINE_HISTORY_LENGTH)]
        public override int ColorFramesCount { get; protected set; } = 0;

        [AvsArgument(Min = 0)]
        public override double ColorFramesDiff { get; protected set; } = 2;

        [AvsArgument]
        public override string AdjustChannels { get; protected set; }

        [AvsArgument]
        public override double GradientColor { get; protected set; }

        [AvsArgument]
        public override int[] ColorFrames { get; protected set; }

        [AvsArgument]
        public override Clip ColorMatchTarget { get; protected set; }

        [AvsArgument]
        public override string Matrix { get; protected set; }

        [AvsArgument]
        public override string SourceMatrix { get; protected set; }

        [AvsArgument]
        public override string OverlayMatrix { get; protected set; }

        [AvsArgument]
        public override string Upsize { get; protected set; }

        [AvsArgument]
        public override string Downsize { get; protected set; }

        [AvsArgument]
        public override string ChromaResize { get; protected set; }

        [AvsArgument]
        public override string Rotate { get; protected set; } = "BilinearRotate";

        [AvsArgument]
        public override bool Preview { get; protected set; }

        [AvsArgument]
        public override string SourceName { get; protected set; }

        [AvsArgument]
        public override string OverlayName { get; protected set; }

        [AvsArgument]
        public override int Legend { get; protected set; }

        [AvsArgument]
        public override bool Debug { get; protected set; }

        [AvsArgument]
        public override bool Invert { get; protected set; }

        [AvsArgument]
        public override BackgroundMode Background { get; protected set; } = BackgroundMode.BLANK;

        [AvsArgument]
        public override Clip BackgroundClip { get; protected set; }

        [AvsArgument(Min = 0)]
        public override int BlankColor { get; protected set; } = -1;

        [AvsArgument(Min = -1, Max = 1)]
        public override double BackBalance { get; protected set; } = 0;

        [AvsArgument(Min = 0, Max = 100)]
        public override int BackBlur { get; protected set; } = 15;

        [AvsArgument(Min = 1, Max = 5)]
        public override double BackCoef { get; protected set; } = 3;

        [AvsArgument]
        public override bool FullScreen { get; protected set; }

        [AvsArgument]
        public override EdgeGradient EdgeGradient { get; protected set; } = EdgeGradient.NONE;

        [AvsArgument(Min = 8, Max = 16)]
        public override int BitDepth { get; protected set; }
        
        [AvsArgument]
        public override int[] SkipLayers { get; protected set; }

        public override int BorderControl { get; protected set; }
        public override double BorderMaxDeviation { get; protected set; }
        public override double ColorMaxDeviation { get; protected set; } = 1;

        private OverlayInfo overlaySettings;

        protected Clip hybridBase;

        protected override void Initialize(AVSValue args)
        {
            var srcInfo = Source.GetVideoInfo();
            var overInfo = Overlay.GetVideoInfo();
            overlaySettings = new OverlayInfo
            {
                Placement = new PointF((float) X, (float) Y),
                Angle = (float) Angle,
                OverlaySize = new(
                    OverlayWidth.IsNearlyZero() ? overInfo.width : (float)OverlayWidth,
                    OverlayHeight.IsNearlyZero() ? overInfo.height : (float)OverlayHeight),
                Diff = Diff,
                SourceSize = srcInfo.GetSize(),
                OverlayWarp = Warp.Parse(WarpPoints)
            };
            base.Initialize(args);
        }

        protected override void AfterInitialize()
        {
            base.AfterInitialize();
            // Only the main transform is static. Extra clips carry independent,
            // potentially changing geometry and must be rendered for their frame.
            if (ExtraClips.Length > 0) return;
            // History mode maintains its histogram window during per-frame rendering.
            if (ColorFramesCount > 0 && ColorFrames.Length == 0 && !MaskMode &&
                contexts.Any(p => p.AdjustColor)) return;
            var ctx = contexts.First();
            var frameInfo = GetOverlayInfo(0);
            frameInfo = AdaptOverlayInfo(frameInfo, ctx.OverlayInfo.Size, OverlayCrop, Invert);
            var info = frameInfo.Sequence.First();
            StaticEnv.SetVar("current_frame", info.FrameNumber.ToAvsValue());
            var extraFrames = GetExtraOverlayInfo(0);
            hybridBase = base.RenderFrame(frameInfo, extraFrames);
        }

        protected override dynamic RenderFrame(OverlayEngineFrame frameInfo, OverlayEngineFrame[] extra) =>
            hybridBase == null ? base.RenderFrame(frameInfo, extra) : hybridBase.Dynamic();

        [AvsArgument(Min = 0)]
        public override double CropStabilization { get; protected set; }

        protected override OverlayEngineFrame GetOverlayInfo(int n)
        {
            var info = overlaySettings.Clone();
            info.FrameNumber = n;
            return new OverlayEngineFrame([info], []);
        }
    }
}
