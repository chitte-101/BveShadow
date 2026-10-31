using System;
using System.Reflection;

using HarmonyLib;

namespace BveShadow
{
    /// <summary>
    /// 時刻による変化と、運転台にかかる影 (CabShadow) で、運転台 (パネル) の明暗を変えます。
    ///
    /// BVE は運転台を描くたびに、路線の「運転台の明るさ」(CabIlluminance) から求めた値を VehiclePanel.Brightness に渡し、
    /// 各部品の昼の絵の不透明度にします (1 で昼の絵、0 で夜の絵)。その値を、時刻から求めた明るさと、運転台が日陰に入った分で頭打ちにします。
    /// 路線がトンネルなどで暗くした区間はそのまま (路線の値を優先し、明るくはしません)、日没後は夜の絵になります。
    /// 上限を決める関数には BVE が渡そうとしている値も渡します (CabShadow = routefirst で、路線が明るさを書いた所を見分けるため)。
    /// </summary>
    internal static class PanelHooks
    {
        private const string HarmonyId = "BveShadow.Panel";

        private static Func<double, double> Limit;
        private static Harmony Instance;

        public static bool TryInstall(MethodBase brightnessSetter, Func<double, double> limit, out string error)
        {
            error = null;
            try
            {
                Limit = limit;
                var harmony = new Harmony(HarmonyId);
                harmony.Patch(brightnessSetter, prefix: new HarmonyMethod(typeof(PanelHooks), nameof(BrightnessPrefix)));
                Instance = harmony;
                return true;
            }
            catch (Exception ex)
            {
                try { new Harmony(HarmonyId).UnpatchAll(HarmonyId); }
                catch (Exception) { }
                Limit = null;
                error = ex.Message;
                return false;
            }
        }

        public static void Uninstall()
        {
            try { Instance?.UnpatchAll(HarmonyId); }
            catch (Exception) { }
            Instance = null;
            Limit = null;
        }

        private static void BrightnessPrefix(ref double __0)
        {
            Func<double, double> limit = Limit;
            if (limit is null) return;
            double value = limit(__0);
            if (!double.IsNaN(value) && value < __0) __0 = value;
        }
    }
}
