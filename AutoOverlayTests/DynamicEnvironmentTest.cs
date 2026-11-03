using AutoOverlay;
using AutoOverlay.AviSynth;
using AutoOverlay.Filters;
using AvsFilterNet;
using NUnit.Framework;
using System.Linq;
using System.Threading.Tasks;

namespace AutoOverlayTests
{
    [TestFixture, NonParallelizable]
    public class DynamicEnvironmentTest
    {
        [Test]
        public void TestSimpleCacheKey()
        {
            var a = new DynamicEnvironment.Key("Resize", new object[] { 1920, 1080 }, new string[] { null, null });
            var b = new DynamicEnvironment.Key("Resize", new object[] { 1920, 1080 }, new string[] { null, null });
            Assert.IsTrue(a.Equals(b));
        }

        [Test]
        public void TestComplexCacheKey()
        {
            var a = new DynamicEnvironment.Key("Warp", new object[] { new[] { 0.0, 0.0, 1.0, 1.5, 1000.0, 0.0, -1.0, -2.3 }, true }, new[] { null, "relative" });
            var b = new DynamicEnvironment.Key("Warp", new object[] { new[] { 0.0, 0.0, 1.0, 1.5, 1000.0, 0.0, -1.0, -2.3 }, true }, new[] { null, "relative" });
            Assert.IsTrue(a.Equals(b));
        }

        [Test]
        public void EmptyContextAndOwnerWithoutCachedClipsCanBeDisposed()
        {
            using (new DynamicEnvironment((ScriptEnvironment)null, false))
            {
                Assert.That(DynamicEnvironment.Owners, Is.Empty);
                DynamicEnvironment.SetOwner(null);
                DynamicEnvironment.OwnerExpired(new object());
                var owner = new object();
                DynamicEnvironment.SetOwner(owner);
                Assert.That(DynamicEnvironment.Owners.Single(), Is.SameAs(owner));
                DynamicEnvironment.OwnerExpired(owner);
                Assert.That(DynamicEnvironment.Owners, Is.Empty);
            }
            Assert.That(DynamicEnvironment.Env, Is.Null);
        }

        [Test]
        public void NestedContextsRestoreOuterOwner()
        {
            using var outer = new DynamicEnvironment((ScriptEnvironment)null, false);
            var owner = new object();
            DynamicEnvironment.SetOwner(owner);
            using (new DynamicEnvironment((ScriptEnvironment)null, false))
                Assert.That(DynamicEnvironment.Owners, Is.Empty);
            Assert.That(DynamicEnvironment.Env, Is.SameAs(outer));
            Assert.That(DynamicEnvironment.Owners.Single(), Is.SameAs(owner));
        }

        [Test]
        public void DifferentThreadsKeepIndependentOwners()
        {
            Parallel.For(0, 64, _ =>
            {
                using (new DynamicEnvironment((ScriptEnvironment)null, false))
                {
                    var owner = new object();
                    DynamicEnvironment.SetOwner(owner);
                    Assert.That(DynamicEnvironment.Owners.Single(), Is.SameAs(owner));
                    DynamicEnvironment.OwnerExpired(owner);
                    Assert.That(DynamicEnvironment.Owners, Is.Empty);
                }
                Assert.That(DynamicEnvironment.Env, Is.Null);
            });
        }

        [Test]
        public void CachedClipsAreReusedAndExpiredWithTheirOwner()
        {
            using var environment = ScriptEnvironment.Create();
            using var context = new DynamicEnvironment(environment);
            var owner = new object();
            DynamicEnvironment.SetOwner(owner);
            dynamic env = context;
            Clip first = env.BlankClip(width: 64, height: 48, length: 3, pixel_type: "RGB32");
            Clip repeated = env.BlankClip(width: 64, height: 48, length: 3, pixel_type: "RGB32");
            Assert.That(repeated, Is.SameAs(first));
            using (var frame = first.GetFrame(1, environment))
                Assert.That(frame.GetHeight(), Is.EqualTo(48));
            DynamicEnvironment.OwnerExpired(owner);
            DynamicEnvironment.SetOwner(null);
            Clip replacement = env.BlankClip(width: 64, height: 48, length: 3, pixel_type: "RGB32");
            Assert.That(replacement, Is.Not.SameAs(first));
            using (var frame = replacement.GetFrame(1, environment))
                Assert.That(frame.GetHeight(), Is.EqualTo(48));
        }
    }
}
