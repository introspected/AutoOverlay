using System.Threading;
using System.IO;
using System.Runtime.InteropServices;
using AvsFilterNet;
using NUnit.Framework;

[assembly: AvisynthFilterClass(typeof(AutoOverlayTests.LifetimeProbe), "LifetimeProbe", "[Dummy]b", MtMode.SERIALIZED)]
[assembly: AvisynthFilterClass(typeof(AutoOverlayTests.RectLifetimeProbe), "RectLifetimeProbe", "[Dummy]b", MtMode.SERIALIZED)]

namespace AutoOverlayTests
{
    // Minimal filter: no frames, caches, statistics, or AutoOverlay code in its lifetime.
    public class LifetimeProbe : AvisynthFilter
    {
        public static int DisposeCount;

        public override void Initialize(AVSValue args, ScriptEnvironment env)
        {
            var vi = new VideoInfo
            {
                width = 64, height = 48, num_frames = 1,
                fps_numerator = 25, fps_denominator = 1, pixel_type = ColorSpaces.CS_BGR32
            };
            SetVideoInfo(ref vi);
        }

        protected override void Dispose(bool disposing)
        {
            Interlocked.Increment(ref DisposeCount);
            base.Dispose(disposing);
        }
    }

    public class RectLifetimeProbe : LifetimeProbe
    {
        public static int RectDisposeCount;
        public static int FramesRead;

        public override VideoFrame GetFrame(int n, ScriptEnvironment env)
        {
            Interlocked.Increment(ref FramesRead);
            var frame = NewVideoFrame(env);
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write("Rect");
                writer.Write(0.0); writer.Write(0.0); writer.Write(64.0); writer.Write(48.0);
                var data = stream.ToArray();
                Marshal.Copy(data, 0, frame.GetWritePtr(), data.Length);
            }
            return frame;
        }

        protected override void Dispose(bool disposing)
        {
            Interlocked.Increment(ref RectDisposeCount);
            base.Dispose(disposing);
        }
    }

    [TestFixture, NonParallelizable]
    public class AviSynthLifetimeTest
    {
        [Test]
        public void ParsedRectangleClipIsReleasedWithFilter()
        {
            RectLifetimeProbe.RectDisposeCount = 0;
            RectLifetimeProbe.FramesRead = 0;
            using (var environment = ScriptEnvironment.Create())
            {
                using (var path = new AVSValue(typeof(ScriptEnvironment).Assembly.Location))
                using (var loaded = environment.Invoke("LoadPlugin", path)) { }
                using (var path = new AVSValue(typeof(AutoOverlay.OverlayEngine).Assembly.Location))
                using (var loaded = environment.Invoke("LoadNetPlugin", path)) { }
                using (var path = new AVSValue(typeof(RectLifetimeProbe).Assembly.Location))
                using (var loaded = environment.Invoke("LoadNetPlugin", path)) { }
                using (var text = new AVSValue("src=BlankClip(width=64,height=48,length=1,pixel_type=\"Y8\")\nreturn LayerMask(src,layers=RectLifetimeProbe(false))"))
                using (var value = environment.Invoke("Eval", text))
                using (var clip = value.AsClip())
                {
                    Assert.That(clip.GetVideoInfo().width, Is.EqualTo(64));
                    Assert.That(RectLifetimeProbe.RectDisposeCount, Is.EqualTo(1),
                        "The geometry source must be released during initialization, while the filter is alive.");
                }
            }
            Assert.That(RectLifetimeProbe.FramesRead, Is.GreaterThan(0));
            Assert.That(RectLifetimeProbe.RectDisposeCount, Is.EqualTo(1),
                "A clip converted into rectangles must not remain alive until GC.");
        }

        [Test]
        public void ClosingEnvironmentDisposesFilterWithoutGarbageCollection()
        {
            LifetimeProbe.DisposeCount = 0;
            for (var cycle = 0; cycle < 32; cycle++)
            {
                using (var environment = ScriptEnvironment.Create())
                {
                    using (var path = new AVSValue(typeof(ScriptEnvironment).Assembly.Location))
                    using (var loaded = environment.Invoke("LoadPlugin", path)) { }
                    using (var path = new AVSValue(typeof(LifetimeProbe).Assembly.Location))
                    using (var loaded = environment.Invoke("LoadNetPlugin", path)) { }
                    using (var args = new AVSValue(false))
                    using (var value = environment.Invoke("LifetimeProbe", args))
                    using (var clip = value.AsClip())
                        Assert.That(clip.GetVideoInfo().num_frames, Is.EqualTo(1));
                }
                Assert.That(LifetimeProbe.DisposeCount, Is.EqualTo(cycle + 1),
                    "The native graph must release the filter without waiting for a managed Clip finalizer, cycle " + cycle);
            }
        }
    }
}
