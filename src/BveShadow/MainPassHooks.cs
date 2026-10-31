using System;
using System.Reflection;

using HarmonyLib;

namespace BveShadow
{
    /// <summary>
    /// BVE が景色を描く Scenario.Draw の前後への割り込みです。BVE 自身の景色の描画 (ObjectDrawer.Draw) を、
    /// ほかの拡張が別の画面へ描く分と見分けるのに使います。
    ///
    /// ITV (CCTV) のプラグインや MultiView・TS HUD の観戦画面は、Scenario.Draw の前処理の中で ObjectDrawer.Draw を呼び、
    /// 自分の面へ景色を描きます。BveEx の割り込み (ObjectiveHarmonyPatch) は、どれも Harmony の優先度「普通」の前処理 1 つにまとめられます。
    /// ここでは優先度を「最後」にした前処理を入れるので、ほかの拡張の前処理が描き終えてから呼ばれます。
    /// そのあとの最初の ObjectDrawer.Draw が、BVE 自身の描画です。後処理は「最初」にして、ほかの拡張の後処理より先に区切ります。
    /// </summary>
    internal static class MainPassHooks
    {
        private const string HarmonyId = "BveShadow.MainPass";

        private static ShadowExtension Owner;
        private static Harmony Instance;

        /// <summary>割り込みを入れます。入れられなければ偽を返し、呼び出し元は ObjectDrawer.Draw のたびに 1 フレームとして扱います (これまでどおり)。</summary>
        public static bool TryInstall(ShadowExtension owner, MethodBase scenarioDraw, out string error)
        {
            error = null;
            Owner = owner;
            try
            {
                var harmony = new Harmony(HarmonyId);
                harmony.Patch(scenarioDraw,
                    prefix: new HarmonyMethod(typeof(MainPassHooks), nameof(ScenarioDrawPrefix)) { priority = Priority.Last },
                    postfix: new HarmonyMethod(typeof(MainPassHooks), nameof(ScenarioDrawPostfix)) { priority = Priority.First });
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

        private static void ScenarioDrawPrefix() => Owner?.OnSceneDrawStarting();

        private static void ScenarioDrawPostfix() => Owner?.OnSceneDrawFinished();
    }
}
