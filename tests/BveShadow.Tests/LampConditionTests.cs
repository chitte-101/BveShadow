using System;
using System.Linq;

using BveShadow.Core.Profile;
using BveShadow.Core.Vehicles;

using Xunit;

namespace BveShadow.Tests
{
    /// <summary>毎フレーム評価する条件 (LampCondition。車両の仕様 5.7・9.1) の試験です。</summary>
    public class LampConditionTests : VehicleStateTestBase
    {
        /// <summary>Lit = …; に書いた条件を、計画を通して毎フレームの形に直します。</summary>
        private static LampCondition[] Lit(string lit, string before = "")
        {
            VehicleLightPlan plan = Plan(before + "Lamp \"a\"{ Type = Marker; Position = 1, 1, 0; Lit = " + lit + "; }", out ProfileDiagnostics diag);
            NoWarnings(diag);
            return LampCondition.FromList(plan.Lamps.Single(l => l.Name == "a").Lit);
        }

        private static bool True(LampCondition[] conditions, int[] panel, ReverserSet reverser = ReverserSet.None, HeadlightMode headlight = HeadlightMode.Low, int[] switches = null)
            => LampCondition.Any(conditions, new ConditionContext { Panel = panel, Reverser = reverser, Headlight = headlight, Switches = switches });

        [Fact]
        public void PanelValueEqualsOneOfTheValues()
        {
            LampCondition[] condition = Lit("ats45, 1");
            Assert.Equal(ConditionKind.Panel, Assert.Single(condition).Kind);
            Assert.True(condition[0].ReadsPanel);
            Assert.True(True(condition, PanelValues(45, 1)));
            Assert.False(True(condition, PanelValues(45, 0)));
            Assert.False(True(condition, PanelValues(45, 2)));
        }

        [Fact]
        public void PanelIndexAloneMeansNotZero()
        {
            LampCondition[] condition = Lit("ats214");
            Assert.False(True(condition, PanelValues(214, 0)));
            Assert.True(True(condition, PanelValues(214, 1)));
            Assert.True(True(condition, PanelValues(214, 5)));
            Assert.True(True(condition, PanelValues(214, -1)));
        }

        [Fact]
        public void RangesAndNegativeValues()
        {
            LampCondition[] condition = Lit("ats29, 1-3, -1");
            foreach (int value in new[] { 1, 2, 3, -1 }) Assert.True(True(condition, PanelValues(29, value)), value.ToString());
            foreach (int value in new[] { 0, 4, -2 }) Assert.False(True(condition, PanelValues(29, value)), value.ToString());

            LampCondition[] list = Lit("ats29, 0, 2");
            Assert.True(True(list, PanelValues(29, 0)));
            Assert.True(True(list, PanelValues(29, 2)));
            Assert.False(True(list, PanelValues(29, 1)));
        }

        [Fact]
        public void IndexOutsideTheArrayIsFalse()
        {
            // 配列の外の番号は、値 0 とは扱わず偽です (ats300, 0 も偽)。
            LampCondition[] condition = Lit("ats300, 0");
            Assert.False(True(condition, PanelValues()));
            Assert.True(True(condition, new int[301]));
            Assert.False(True(Lit("ats300"), new int[256]));
        }

        [Fact]
        public void WithoutThePanelArrayPanelConditionsAreFalse()
        {
            // ATS プラグインが読み込まれていない (配列が null) 間は、atsN の条件は「分からない」ので偽です。ほかの条件はそのまま評価します。
            Assert.False(True(Lit("ats45, 0"), null));
            Assert.False(True(Lit("ats45"), null));
            Assert.True(True(Lit("Always"), null));
            Assert.True(True(Lit("Reverser, F"), null, ReverserSet.Forward));
        }

        [Fact]
        public void SwitchReverserAndHeadlightConditions()
        {
            LampCondition[] sw = Lit("\"通過標識灯\", \"点灯\", \"減光\"", "DefineSwitch \"通過標識灯\"{ Entry = \"消灯\"; Entry = \"点灯\"; Entry = \"減光\"; }\n");
            Assert.False(True(sw, null, switches: new[] { 0 }));
            Assert.True(True(sw, null, switches: new[] { 1 }));
            Assert.True(True(sw, null, switches: new[] { 2 }));
            Assert.False(True(sw, null, switches: null));

            LampCondition[] reverser = Lit("Reverser, F, N");
            Assert.True(True(reverser, null, ReverserSet.Forward));
            Assert.True(True(reverser, null, ReverserSet.Neutral));
            Assert.False(True(reverser, null, ReverserSet.Backward));
            Assert.False(True(reverser, null, ReverserSet.None));

            Assert.True(True(Lit("Headlight"), null, headlight: HeadlightMode.Low));
            Assert.False(True(Lit("Headlight"), null, headlight: HeadlightMode.Off));
            Assert.True(True(Lit("High"), null, headlight: HeadlightMode.High));
            Assert.False(True(Lit("High"), null, headlight: HeadlightMode.Low));
            Assert.True(True(Lit("Low"), null, headlight: HeadlightMode.Low));
            Assert.False(True(Lit("Never"), null));
        }

        [Fact]
        public void ConditionsOfOneFieldAreOr()
        {
            LampCondition[] either = LampCondition.FromList(new[]
            {
                new ConditionSpec { Kind = ConditionKind.Panel, PanelIndex = 213 },
                null,
                new ConditionSpec { Kind = ConditionKind.Panel, PanelIndex = 214 },
            });
            Assert.Equal(2, either.Length);
            Assert.False(True(either, PanelValues()));
            Assert.True(True(either, PanelValues(213, 1)));
            Assert.True(True(either, PanelValues(214, 1)));

            // 空の並びは偽 (Lit を書いていない) で、KeyWhen のような「書かなければいつも真」の欄は AllowsAll で真です。
            Assert.Same(LampCondition.None, LampCondition.FromList(null));
            Assert.False(LampCondition.Any(LampCondition.None, new ConditionContext()));
            Assert.True(LampCondition.AllowsAll(LampCondition.None, new ConditionContext()));
        }

        [Fact]
        public void UnresolvedConditionsAreNever()
        {
            // 数だけの条件と、番号の決まっていないスイッチの条件は、計画が直しているはずです。残っていれば偽にします。
            Assert.Equal(ConditionKind.Never, LampCondition.From(new ConditionSpec { Kind = ConditionKind.SubjectValue, Values = new[] { new IntRange(0, 0) } }).Kind);
            Assert.Equal(ConditionKind.Never, LampCondition.From(new ConditionSpec { Kind = ConditionKind.Switch, SwitchName = "x" }).Kind);
            Assert.Equal(ConditionKind.Never, LampCondition.From(null).Kind);

            // 読み込み時の条件はキャッシュで使い回すので、直した条件は配列を写して持ちます。
            var spec = new ConditionSpec { Kind = ConditionKind.Panel, PanelIndex = 29, Values = new[] { new IntRange(2, 2) } };
            LampCondition condition = LampCondition.From(spec);
            spec.Values[0] = new IntRange(5, 5);
            Assert.True(condition.Matches(2));
            Assert.False(condition.Matches(5));
        }

        [Fact]
        public void EvaluationDoesNotAllocate()
        {
            LampCondition[] conditions = Lit("ats29, 1-3, -1").Concat(Lit("ats214")).Concat(Lit("Reverser, B")).Concat(Lit("Headlight")).ToArray();
            int[] panel = PanelValues(29, 7);
            int[] switches = { 0 };
            var context = new ConditionContext { Panel = panel, Switches = switches, Reverser = ReverserSet.Forward, Headlight = HeadlightMode.Off };
            LampCondition.Any(conditions, in context);

            long before = GC.GetAllocatedBytesForCurrentThread();
            int hits = 0;
            for (int i = 0; i < 10000; i++)
            {
                panel[29] = i % 5;
                context.Headlight = (HeadlightMode)(i % 3);
                if (LampCondition.Any(conditions, in context)) hits++;
            }
            Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
            Assert.True(hits > 0);
        }
    }
}
