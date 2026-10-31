using BveShadow.Core.Profile;
using BveShadow.Core.Vehicles;

namespace BveShadow.Tests
{
    /// <summary>
    /// 車両の灯火の運転中の状態 (VehicleLightState・LampCondition・KeyEdgeTracker。車両の仕様 7.2・9 章) を確かめる試験の土台です。
    /// 指定は試験の中で書いた短い文だけで、実在の車両の「形」(パネルの番号の使い方) だけをまねています。
    /// </summary>
    public abstract class VehicleStateTestBase : PanelTestBase
    {
        // ATS キーの番号 (S, A1, A2, B1, B2, C1, C2, D, E, F, G, H, I, J, K, L の順)。
        protected const int KeyD = 7;
        protected const int KeyE = 8;
        protected const int KeyH = 11;
        protected const int KeyL = 15;

        /// <summary>文字列から計画を作り (警告が無いことを確かめる)、状態を作ります。</summary>
        protected static VehicleLightState State(string body)
        {
            VehicleLightPlan plan = Plan(body, out ProfileDiagnostics diag);
            NoWarnings(diag);
            return new VehicleLightState(plan);
        }

        /// <summary>長さ 256 のパネルの配列を作ります。引数は「番号, 値, 番号, 値, …」です。</summary>
        protected static int[] PanelValues(params int[] pairs)
        {
            var panel = new int[256];
            for (int i = 0; i + 1 < pairs.Length; i += 2) panel[pairs[i]] = pairs[i + 1];
            return panel;
        }

        protected static VehicleStateInput Input(int[] panel, bool high = false, bool bveShadowControl = false, ReverserSet reverser = ReverserSet.Forward,
            VehicleLampChoice lamps = VehicleLampChoice.Vehicle, bool headlights = true, bool glows = true)
        {
            return new VehicleStateInput
            {
                Panel = panel,
                Reverser = reverser,
                BveShadowHigh = high,
                BveShadowControl = bveShadowControl,
                HeadlightsEnabled = headlights,
                LampsEnabled = glows,
                Lamps = lamps,
            };
        }

        /// <summary>1 フレーム進めて、前照灯の状態を返します。</summary>
        protected static HeadlightMode Step(VehicleLightState state, int[] panel, KeyEdgeTracker keys = null, bool high = false, bool bveShadowControl = false,
            ReverserSet reverser = ReverserSet.Forward)
        {
            state.Update(Input(panel, high, bveShadowControl, reverser), keys);
            return state.Headlight;
        }

        /// <summary>キーを押して離します (押し始め 1 回)。</summary>
        protected static void Press(KeyEdgeTracker keys, int key)
        {
            keys.KeyDown(key);
            keys.KeyUp(key);
        }

        /// <summary>計画の灯の番号 (Lamps の添字) を、名前と Mirror で探します。</summary>
        protected static int LampIndex(VehicleLightState state, string name, bool mirrored = false)
        {
            LampPlan[] lamps = state.Plan.Lamps;
            for (int i = 0; i < lamps.Length; i++)
                if (lamps[i].Name == name && lamps[i].Mirrored == mirrored) return i;
            return -1;
        }

        /// <summary>灯の番号の並びからビット列を作ります。</summary>
        protected static int Bits(params int[] lamps)
        {
            int mask = 0;
            foreach (int lamp in lamps) mask |= 1 << lamp;
            return mask;
        }
    }
}
