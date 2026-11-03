using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using AutoOverlay;
using AutoOverlay.AviSynth;
using AvsFilterNet;
using NUnit.Framework;

namespace AutoOverlayTests
{
    [TestFixture, Category("AviSynthIntegration"), NonParallelizable]
    public class AviSynthIntegrationTest
    {
        private static AVSValue Eval(ScriptEnvironment environment, string script)
        {
            using var text = new AVSValue(script);
            return environment.Invoke("Eval", text);
        }

        [Test]
        public void EnvironmentsCanBeCreatedRenderedAndClosedRepeatedly()
        {
            for (var cycle = 0; cycle < 3; cycle++)
            {
                using var environment = ScriptEnvironment.Create();
                using var value = Eval(environment, "BlankClip(width=64,height=48,length=4,pixel_type=\"RGB32\")");
                using var clip = value.AsClip();
                Assert.That(clip.GetVideoInfo().num_frames, Is.EqualTo(4));
                for (var n = 0; n < 4; n++)
                {
                    using var frame = clip.GetFrame(n, environment);
                    Assert.That(frame.GetRowSize(), Is.EqualTo(64 * 4));
                    Assert.That(frame.GetHeight(), Is.EqualTo(48));
                }
            }
        }

        [Test]
        public void DynamicContextCanBeDisposedTwice()
        {
            using var environment = ScriptEnvironment.Create();
            var context = new DynamicEnvironment(environment);
            context.Dispose();
            Assert.DoesNotThrow(context.Dispose);
        }

        [Test]
        public void UnwoundNestedDynamicContextCanBeDisposedAgain()
        {
            using var environment = ScriptEnvironment.Create();
            var outer = new DynamicEnvironment(environment);
            var inner = new DynamicEnvironment(environment);
            outer.Dispose();
            Assert.DoesNotThrow(inner.Dispose);
            Assert.DoesNotThrow(outer.Dispose);
            Assert.That(DynamicEnvironment.Env, Is.Null);
        }

        [Test]
        public void DisposedEnvironmentRejectsUseAndCanBeDisposedTwice()
        {
            var environment = ScriptEnvironment.Create();
            environment.Dispose();
            environment.Dispose();
            Assert.Throws<ObjectDisposedException>(() => environment.FunctionExists("BlankClip"));
        }

        [Test]
        public void ExtendedEnvironmentRejectsUseAfterOwnerIsDisposed()
        {
            using var environment = ScriptEnvironment.Create();
            var extended = environment.GetEnv2();
            Assert.That(extended, Is.Not.Null);
            Assert.That(extended.InternalFunctionExists("BlankClip"), Is.True);

            environment.Dispose();

            Assert.Throws<ObjectDisposedException>(() => extended.InternalFunctionExists("BlankClip"));
            Assert.Throws<ObjectDisposedException>(() => extended.ClearAutoloadDirs());
        }

        [Test]
        public void ScriptErrorsDoNotDestroyTheEnvironment()
        {
            using var environment = ScriptEnvironment.Create();
            Assert.Throws<AvisynthException>(() =>
            {
                using var value = Eval(environment, "ThisFunctionDoesNotExist()");
            });
            using var valid = Eval(environment, "BlankClip(width=64,height=48,length=1)");
            Assert.That(valid.IsClip(), Is.True);
        }

        [Test]
        public void StaticRendererFollowsExtraClipGeometry()
        {
            var path = Path.GetTempFileName();
            try
            {
                using (var stat = new FileOverlayStat(path, new Size(64, 48), new Size(16, 16)))
                    for (var n = 0; n < 2; n++)
                        stat[n] = new OverlayInfo
                        {
                            SourceSize = new SizeD(64, 48), OverlaySize = new SizeD(16, 16),
                            Placement = new Space(n * 24, 0), Diff = 0
                        };

                using var environment = ScriptEnvironment.Create();
                using (var bridge = new AVSValue(typeof(ScriptEnvironment).Assembly.Location))
                using (var loaded = environment.Invoke("LoadPlugin", bridge)) { }
                using (var plugin = new AVSValue(typeof(OverlayEngine).Assembly.Location))
                using (var loaded = environment.Invoke("LoadNetPlugin", plugin)) { }
                using var value = Eval(environment, $@"
src=BlankClip(width=64,height=48,length=2,pixel_type=""YV24"",color_yuv=$108080)
over=BlankClip(src,width=16,height=16,color_yuv=$EB8080)
engine=OverlayEngine(src,over,statFile=""{path}"",mode=""readonly"")
extra=OverlayClip(engine,over)
return StaticOverlayRender(src,src,X=0,Y=0,ExtraClips=extra,Opacity=0,ColorAdjust=-1,FixedSource=true,Gradient=0)
");
                using var clip = value.AsClip();
                for (var n = 0; n < 2; n++)
                {
                    using var frame = clip.GetFrame(n, environment);
                    var row = 4 * frame.GetPitch();
                    Assert.That(Marshal.ReadByte(frame.GetReadPtr(), row + n * 24 + 4), Is.EqualTo(235));
                    Assert.That(Marshal.ReadByte(frame.GetReadPtr(), row + (1 - n) * 24 + 4), Is.EqualTo(16));
                }
            }
            finally { File.Delete(path); }
        }

        [Test]
        public void SceneClipsPreserveKeyFramesAcrossSceneChangesAndSeeking()
        {
            var statPath = Path.GetTempFileName();
            var scenePath = Path.GetTempFileName();
            try
            {
                File.WriteAllText(scenePath, "4\n");
                using (var stat = new FileOverlayStat(statPath, new Size(64, 48), new Size(64, 48)))
                    for (var n = 0; n < 8; n++)
                        stat[n] = new OverlayInfo
                        {
                            SourceSize = new SizeD(64, 48), OverlaySize = new SizeD(64, 48),
                            Placement = new Space(n, 0), Diff = 0
                        };

                using var environment = ScriptEnvironment.Create();
                using (var bridge = new AVSValue(typeof(ScriptEnvironment).Assembly.Location))
                using (var loaded = environment.Invoke("LoadPlugin", bridge)) { }
                using (var plugin = new AVSValue(typeof(OverlayEngine).Assembly.Location))
                using (var loaded = environment.Invoke("LoadNetPlugin", plugin)) { }

                string SceneClip(int[] levels) => string.Join(" + ", levels.Select(y =>
                    $"BlankClip(width=64,height=48,length=1,pixel_type=\"YV24\",color_yuv={y * 65536 + 0x8080})"));
                using var value = Eval(environment, $@"
src=BlankClip(width=64,height=48,length=8,pixel_type=""YV24"")
a={SceneClip(new[] { 30, 10, 50, 20, 60, 40, 80, 50 })}
b={SceneClip(new[] { 70, 60, 50, 80, 50, 70, 60, 90 })}
return OverlayEngine(src,src,statFile=""{statPath}"",sceneFile=""{scenePath}"",sceneClips=[a,b],mode=""readonly"")
");
                using var clip = value.AsClip();
                Assert.That(typeof(OverlayEngine).Assembly.Location,
                    Does.StartWith(AppDomain.CurrentDomain.BaseDirectory));
                foreach (var n in new[] { 0, 1, 2, 3, 4, 5, 6, 7, 2, 6, 0 })
                {
                    using var frame = clip.GetFrame(n, environment);
                    var info = OverlayEngineFrame.FromFrame(frame);
                    Assert.That(info.Sequence[0].Placement.X, Is.EqualTo(n));
                    // Preserve the existing zero-range/default-frame behavior as well.
                    Assert.That(info.KeyFrames.Select(p => p.FrameNumber),
                        Is.EqualTo(n < 4 ? new[] { 0, 1, 2, 3 } : new[] { 0, 4, 5, 6, 7 }), "frame " + n);
                    foreach (var key in info.KeyFrames)
                        Assert.That(key.Placement.X, Is.EqualTo(key.FrameNumber));
                }
            }
            finally
            {
                File.Delete(statPath);
                File.Delete(scenePath);
            }
        }

        [TestCase(0, 1, 0)]
        [TestCase(1, 1, 1)]
        [TestCase(0, 2, 1)]
        public void SelfCheckOnlyRepeatsIndependentSearchWhenRefinementIsNeeded(
            int subpixel, int branches, int expectedAligns)
        {
            var log = Path.GetTempFileName();
            try
            {
                using var environment = ScriptEnvironment.Create();
                using (var bridge = new AVSValue(typeof(ScriptEnvironment).Assembly.Location))
                using (var loaded = environment.Invoke("LoadPlugin", bridge)) { }
                using (var plugin = new AVSValue(typeof(OverlayEngine).Assembly.Location))
                using (var loaded = environment.Invoke("LoadNetPlugin", plugin)) { }

                // The first periodic check coincides with a change of crop.
                using var value = Eval(environment, $@"
src = ColorBars(width=160,height=120,pixel_type=""YV24"").Trim(0,15).KillAudio()
over = src.Trim(0,7).Crop(0,0,-8,0) + src.Trim(8,15).Crop(4,0,-4,0)
cfg = OverlayConfig(preset=""fixed"",MinX=0,MaxX=8,MinY=0,MaxY=0,Subpixel={subpixel},Branches={branches})
return OverlayEngine(src,over,configs=cfg,SceneBuffer=7,ShakeBuffer=2,SelfCheckInterval=7,
\ Scan=false,SceneDiffTolerance=100000,MaxDiff=255,ColorAdjust=-1,DebugLog=""{log}"")
");
                using var clip = value.AsClip();
                for (var n = 0; n < 16; n++)
                {
                    using var frame = clip.GetFrame(n, environment);
                    var info = OverlayEngineFrame.FromFrame(frame).Sequence[0];
                    Assert.That(info.Placement.X, Is.EqualTo(n < 8 ? 0 : 4), "frame " + n);
                    Assert.That(info.Diff, Is.LessThan(0.001), "frame " + n);
                }
                var operations = File.ReadAllLines(log);
                Assert.That(operations.Count(line => line.StartsWith("DraftKey\t8\t")), Is.EqualTo(1));
                Assert.That(operations.Count(line => line.StartsWith("AlignKey\t8\t")), Is.EqualTo(expectedAligns));
            }
            finally { File.Delete(log); }
        }

        [Test]
        public void ActualPluginPreservesStaticIdentity()
        {
            using var environment = ScriptEnvironment.Create();
            // Explicit paths bind this test to its built assemblies, not a media
            // workstation's autoload configuration or a separately installed copy.
            using (var bridge = new AVSValue(typeof(ScriptEnvironment).Assembly.Location))
            using (var loaded = environment.Invoke("LoadPlugin", bridge)) { }
            using (var plugin = new AVSValue(typeof(OverlayEngine).Assembly.Location))
            using (var loaded = environment.Invoke("LoadNetPlugin", plugin)) { }

            using var value = Eval(environment, @"
src = ColorBars(width=160,height=120,pixel_type=""YV24"").Trim(0,23).KillAudio()
over = src
cfg = OverlayConfig(preset=""fixed"",MinX=-4,MaxX=4,MinY=-4,MaxY=4)
return OverlayEngine(src,over,configs=cfg,SceneBuffer=8,ShakeBuffer=2,SelfCheckInterval=0,ColorAdjust=-1,Debug=true)
");
            using var clip = value.AsClip();
            OverlayInfo first = null;
            for (var n = 0; n < 24; n++)
            {
                using var frame = clip.GetFrame(n, environment);
                var info = OverlayEngineFrame.FromFrame(frame).Sequence[0];
                Assert.That(info.FrameNumber, Is.EqualTo(n));
                Assert.That(info.Placement.X, Is.EqualTo(0), "X at frame " + n);
                Assert.That(info.Placement.Y, Is.EqualTo(0), "Y at frame " + n);
                Assert.That(info.OverlaySize.Width, Is.EqualTo(160));
                Assert.That(info.OverlaySize.Height, Is.EqualTo(120));
                Assert.That(info.Diff, Is.LessThan(0.001));
                if (first == null) first = info;
                else Assert.That(info.Equals(first), Is.True, "stabilized geometry at frame " + n);
            }
        }
    }
}
