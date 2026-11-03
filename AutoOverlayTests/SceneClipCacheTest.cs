using System;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using AutoOverlay;
using AutoOverlay.Overlay;
using NUnit.Framework;

namespace AutoOverlayTests
{
    [TestFixture]
    public class SceneClipCacheTest
    {
        private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        private static OverlayEngine CreateEngine()
        {
            // All per-frame ranges are prepared, so these tests need no native filter stub.
            var engine = (OverlayEngine)FormatterServices.GetUninitializedObject(typeof(OverlayEngine));
            var frames = new[]
            {
                new[] { new MinMax(10, 20), new MinMax(20, 30) },
                new[] { new MinMax(9, 19), new MinMax(21, 40) },
                new[] { new MinMax(11, 30), new MinMax(19, 25) },
                new[] { new MinMax(5, 15), new MinMax(10, 20) },
                new[] { new MinMax(4, 14), new MinMax(11, 30) },
                new[] { new MinMax(6, 25), new MinMax(9, 15) }
            };
            typeof(OverlayEngine).GetField("sceneClipRanges", Private).SetValue(engine,
                new[] { frames, frames.Reverse().ToArray() });
            typeof(OverlayEngine).GetField("planeChannels", Private).SetValue(engine, new PlaneChannel[2]);
            typeof(OverlayEngine).GetField("sceneClipFrames", Private).SetValue(engine,
                new (int First, int Last, int[] Frames)[2]);
            return engine;
        }

        private static int[] Select(OverlayEngine engine, int clip, int first, int last) =>
            (int[])typeof(OverlayEngine).GetMethod("GetSceneClipFrames", Private)
                .Invoke(engine, new object[] { clip, first, last });

        [Test]
        public void ReusesSelectionWithinSceneAndPreservesOrderAndDuplicates()
        {
            var engine = CreateEngine();
            var first = Select(engine, 0, 0, 2);
            Assert.That(first, Is.EqualTo(new[] { 1, 2, 2, 1, 1 }));
            Assert.That(Select(engine, 0, 0, 2), Is.SameAs(first));
        }

        [Test]
        public void EachSceneClipKeepsItsOwnSelection()
        {
            var engine = CreateEngine();
            var first = Select(engine, 0, 0, 2);
            var second = Select(engine, 1, 0, 2);
            Assert.That(second, Is.Not.SameAs(first));
            Assert.That(Select(engine, 0, 0, 2), Is.SameAs(first));
            Assert.That(Select(engine, 1, 0, 2), Is.SameAs(second));
        }

        [Test]
        public void MovingToAnotherSceneAndBackKeepsOnlyLastSelection()
        {
            var engine = CreateEngine();
            var first = Select(engine, 0, 0, 2);
            var second = Select(engine, 0, 3, 5);
            Assert.That(Select(engine, 0, 3, 5), Is.SameAs(second));
            var returned = Select(engine, 0, 0, 2);
            Assert.That(returned, Is.Not.SameAs(first));
            Assert.That(returned, Is.EqualTo(first));
        }

        [Test]
        public void EitherBoundaryChangeInvalidatesSelection()
        {
            var engine = CreateEngine();
            var original = Select(engine, 0, 0, 2);
            var expanded = Select(engine, 0, 0, 3);
            Assert.That(expanded, Is.Not.SameAs(original));
            var shortened = Select(engine, 0, 1, 3);
            Assert.That(shortened, Is.Not.SameAs(expanded));
            Assert.That(Select(engine, 0, 1, 3), Is.SameAs(shortened));
        }
    }
}
