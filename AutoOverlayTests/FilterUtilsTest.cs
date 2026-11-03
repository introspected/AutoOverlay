using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading.Tasks;
using AutoOverlay;
using AutoOverlay.AviSynth;
using AvsFilterNet;
using NUnit.Framework;

namespace AutoOverlayTests
{
    [TestFixture]
    public class FilterUtilsTest
    {
        private enum Choice { First, Second }

        private class AccessorBase : OverlayFilter
        {
            [AvsArgument]
            public virtual double Amount { get; protected set; }
        }

        private sealed class AccessorFilter : AccessorBase
        {
            public int GetterCalls;
            public int SetterCalls;
            public int ClipGetterCalls;
            public int ClipsGetterCalls;
            private double amount;

            [AvsArgument]
            public override double Amount
            {
                get { GetterCalls++; return amount; }
                protected set { SetterCalls++; amount = value; }
            }

            [AvsArgument] public int Number { get; private set; }
            [AvsArgument] public int? Optional { get; private set; }
            [AvsArgument] public Choice Mode { get; private set; }
            [AvsArgument] public bool Enabled { get; private set; }
            [AvsArgument] public int[] Numbers { get; private set; }
            [AvsArgument] public Space Position { get; private set; }
            [AvsArgument] public Clip Input { get { ClipGetterCalls++; return null; } private set { } }
            [AvsArgument] public Clip[] Inputs { get { ClipsGetterCalls++; return null; } private set { } }
            [AvsArgument] public int ThrowRead { get { throw new InvalidOperationException("read"); } private set { } }
            [AvsArgument] public int ThrowWrite { get { return 0; } private set { throw new InvalidOperationException("write"); } }
        }

        private static AccessorFilter NewFilter()
        {
            // Accessors require no native host. Avoid constructing an unowned native filter stub.
            return (AccessorFilter)FormatterServices.GetUninitializedObject(typeof(AccessorFilter));
        }

        private static FilterUtils.PropertyMetadata Property(string name) =>
            FilterUtils.GetFilterMetadata(typeof(AccessorFilter)).Properties.Single(p => p.Name == name);

        [TestCase("Amount", 7)]
        [TestCase("Amount", 1.25)]
        [TestCase("Amount", 2.5f)]
        [TestCase("Amount", (short)3)]
        [TestCase("Number", 42)]
        [TestCase("Number", null)]
        [TestCase("Optional", 17)]
        [TestCase("Optional", null)]
        [TestCase("Mode", 1)]
        [TestCase("Enabled", true)]
        public void SetterAndGetterMatchReflection(string name, object value)
        {
            var property = Property(name);
            var expected = NewFilter();
            var actual = NewFilter();
            property.Setter.Invoke(expected, new[] { value });
            property.SetValue(actual, value);
            Assert.That(property.GetValue(actual), Is.EqualTo(property.Getter.Invoke(expected, null)));
            Assert.That(actual.SetterCalls, Is.EqualTo(expected.SetterCalls));
            Assert.That(actual.GetterCalls, Is.EqualTo(expected.GetterCalls));
        }

        [Test]
        public void ArraysAndStructsMatchReflection()
        {
            var filter = NewFilter();
            var numbers = new[] { 2, 5, 9 };
            Property("Numbers").SetValue(filter, numbers);
            Assert.That(Property("Numbers").GetValue(filter), Is.SameAs(numbers));
            var position = new Space(1.25, -3.5);
            Property("Position").SetValue(filter, position);
            Assert.That(Property("Position").GetValue(filter), Is.EqualTo(position));
        }

        [Test]
        public void AccessorExceptionsRemainWrapped()
        {
            var filter = NewFilter();
            var read = Assert.Throws<TargetInvocationException>(() => Property("ThrowRead").GetValue(filter));
            var write = Assert.Throws<TargetInvocationException>(() => Property("ThrowWrite").SetValue(filter, 0));
            Assert.That(read.InnerException, Is.TypeOf<InvalidOperationException>());
            Assert.That(read.InnerException.Message, Is.EqualTo("read"));
            Assert.That(write.InnerException, Is.TypeOf<InvalidOperationException>());
            Assert.That(write.InnerException.Message, Is.EqualTo("write"));
        }

        [Test]
        public void InvalidConversionMatchesReflection()
        {
            var filter = NewFilter();
            var property = Property("Number");
            Assert.Throws<ArgumentException>(() => property.Setter.Invoke(filter, new object[] { "invalid" }));
            Assert.Throws<ArgumentException>(() => property.SetValue(filter, "invalid"));
        }

        [Test]
        public void DisposeReadsEachClipPropertyOnce()
        {
            var filter = NewFilter();
            FilterUtils.Dispose(filter);
            Assert.That(filter.ClipGetterCalls, Is.EqualTo(1));
            Assert.That(filter.ClipsGetterCalls, Is.EqualTo(1));
        }

        [Test]
        public void CachedDelegatesDoNotShareInstanceStateAcrossThreads()
        {
            var property = Property("Amount");
            Parallel.For(0, 128, i =>
            {
                var filter = NewFilter();
                property.SetValue(filter, i);
                Assert.That(property.GetValue(filter), Is.EqualTo((double)i));
                Assert.That(FilterUtils.GetFilterMetadata(typeof(AccessorFilter)),
                    Is.SameAs(FilterUtils.GetFilterMetadata(typeof(AccessorFilter))));
            });
        }

        [Test, NonParallelizable]
        public void InitArgsPreservesConversionsAndUndefinedDefaults()
        {
            using var environment = ScriptEnvironment.Create();
            using var context = new DynamicEnvironment(environment);
            var filter = NewFilter();
            var arguments = new List<AVSValue>();
            foreach (var property in FilterUtils.GetFilterMetadata(typeof(AccessorFilter)).Properties)
            {
                if (property.Type == typeof(Space))
                {
                    arguments.Add(new AVSValue(4));
                    arguments.Add(new AVSValue());
                }
                else arguments.Add(property.Name switch
                {
                    "Amount" => new AVSValue(7),
                    "Optional" => new AVSValue(23),
                    "Mode" => new AVSValue("Second"),
                    "Enabled" => new AVSValue(true),
                    _ => new AVSValue()
                });
            }
            using var args = new AVSValue(arguments.ToArray());
            FilterUtils.InitArgs(filter, args);
            Assert.That(filter.Amount, Is.EqualTo(7.0));
            Assert.That(filter.Optional, Is.EqualTo(23));
            Assert.That(filter.Mode, Is.EqualTo(Choice.Second));
            Assert.That(filter.Enabled, Is.True);
            Assert.That(filter.Position, Is.EqualTo(new Space(4, 4)));
            Assert.That(filter.Numbers, Is.Empty);
        }
    }
}
