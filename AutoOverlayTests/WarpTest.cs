using System.Collections.Generic;
using System.Linq;
using AutoOverlay;
using AutoOverlay.Filters;
using AutoOverlay.Overlay;
using AvsFilterNet;
using NUnit.Framework;

namespace AutoOverlayTests
{
    [TestFixture]
    public class WarpTest
    {
        [Test]
        public void TestEquality()
        {
            var a = new Warp(1)
            {
                [0] = new RectangleD(0, 0, 0, 0)
            };
            var b = (Warp) a.Clone();
            b[0] = new RectangleD(0, 0, -0.15, -0.15); 
            Assert.AreEqual(a, a);
            Assert.AreEqual(b, b);
            Assert.AreNotEqual(a, b);
            Assert.AreNotEqual(a.GetHashCode(), b.GetHashCode());

            var warps = new HashSet<Warp> { a, b };
            Assert.AreNotEqual(warps.First(), warps.Last());
        }

        [Test]
        public void TestParseSuccess()
        {
            var warp = new Warp(3)
            {
                [0] = new RectangleD(0, 0, -3, 0),
                [1] = new RectangleD(1000, 500, 3, 4.4),
                [2] = new RectangleD(0, 500, 0, -0.125)
            };
            Assert.IsTrue(Warp.TryParse(warp.ToString(), out var parsed));
            Assert.AreEqual(warp, parsed);
        }

        [TestCase("1,2 [3,3]; 3,1 [1,2]")]
        [TestCase("1,2 [3,3], 3,1 [1,2]; 5,6 [0,1]")]
        public void TestParseFail(string text)
        {
            Assert.IsFalse(Warp.TryParse(text, out _));
        }
    }
}
