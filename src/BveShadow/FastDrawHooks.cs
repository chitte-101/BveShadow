using System;
using System.Reflection;

using HarmonyLib;
using SlimDX;

namespace BveShadow
{
    /// <summary>
    /// Model.Draw と、PutBetween の描画への割り込みです。
    /// BVE はこれを 1 フレームに 1 万回ほど呼びます (前後で 2 万回)。BveEx の汎用の割り込みは呼ぶたびに引数の配列と
    /// イベントを作るので、Harmony の静的メソッドで直接受けます。中央西線 勝川では、汎用の割り込みの手間が
    /// BVE の描画時間に 10 ms 近く乗っていました。
    /// </summary>
    internal static class FastDrawHooks
    {
        private const string HarmonyId = "BveShadow.FastDraw";

        private static ShadowExtension Owner;
        private static Harmony Instance;

        /// <summary>割り込みを入れます。入れられなければ偽を返し、呼び出し元はこれまでの割り込みを使います。</summary>
        public static bool TryInstall(ShadowExtension owner, MethodBase modelDraw, MethodBase putBetweenDraw, out string error)
        {
            error = null;
            Owner = owner;
            try
            {
                var harmony = new Harmony(HarmonyId);
                harmony.Patch(modelDraw,
                    prefix: new HarmonyMethod(typeof(FastDrawHooks), nameof(ModelDrawPrefix)),
                    postfix: new HarmonyMethod(typeof(FastDrawHooks), nameof(DrawPostfix)));
                if (putBetweenDraw != null)
                {
                    harmony.Patch(putBetweenDraw,
                        prefix: new HarmonyMethod(typeof(FastDrawHooks), nameof(PutBetweenPrefix)),
                        postfix: new HarmonyMethod(typeof(FastDrawHooks), nameof(DrawPostfix)));
                }
                Instance = harmony;
                return true;
            }
            catch (Exception ex)
            {
                try { new Harmony(HarmonyId).UnpatchAll(HarmonyId); }
                catch (Exception) { }
                Owner = null;
                error = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }

        public static void Uninstall()
        {
            try { Instance?.UnpatchAll(HarmonyId); }
            catch (Exception) { }
            Instance = null;
            Owner = null;
        }

        // 引数は位置で受けます (__1 は 2 番目の引数)。1 番目は BVE の描画装置 (難読化された型) なので受けません。
        private static void ModelDrawPrefix(object __instance, bool __1) => Owner?.RecordFromHook(__instance, __1, null);

        private static void PutBetweenPrefix(object __instance, bool __1, Vector3[] __2) => Owner?.RecordFromHook(__instance, __1, __2);

        private static void DrawPostfix() => Owner?.RestoreFromHook();
    }
}
