using System;
using System.Reflection;

namespace BveShadow
{
    /// <summary>
    /// BVE Visual Tool (別の DLL) の VisualToolHub に、BveShadow の切り替えを登録します。
    /// 登録したものは、TS HUD の一時停止メニュー「BVE Visual Tool」に並びます。
    /// 参照は持たず、読み込まれていれば型名で探して呼びます。入っていなければ何もしません。
    ///
    /// VisualToolHub 1 の登録の入口は internal なので、リフレクションで公開・非公開の両方から探します。
    /// 段階を選ぶ項目は、表示名を「名前|段1|段2|…」にした音量の通り道 (channel) で渡し、
    /// 値は段の番号を 0〜100 に割り振ったものにします (TS HUD はこの形を段階の切り替えとして表示します)。
    /// </summary>
    internal static class VisualToolBridge
    {
        private const string HubType = "BveVisualTool.VisualToolHub";
        private const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

        private static Type Hub;
        private static DateTime NextSearch;

        /// <summary>VisualToolHub を探します。見つからなければ 2 秒ごとに探し直します。</summary>
        public static bool TryFind()
        {
            if (Hub != null) return true;
            DateTime now = DateTime.UtcNow;
            if (now < NextSearch) return false;
            NextSearch = now.AddSeconds(2);
            try
            {
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type type = assembly.GetType(HubType, false);
                    if (type != null) { Hub = type; break; }
                }
            }
            catch (Exception)
            {
            }
            return Hub != null;
        }

        public static void RegisterToggle(string id, string label, Func<bool> get, Action<bool> set)
            => Call("RegisterToggle", id, label, get, set);

        /// <summary>段階を選ぶ項目を登録します。get と set は段の番号 (0 から) を受け渡します。</summary>
        public static void RegisterChoice(string id, string label, string[] steps, Func<int> get, Action<int> set)
        {
            int last = Math.Max(1, steps.Length - 1);
            Func<int> percent = () => (int)Math.Round(Math.Max(0, Math.Min(last, get())) * 100.0 / last);
            Action<int> select = value => set(Math.Max(0, Math.Min(last, (int)Math.Round(value * last / 100.0))));
            Call("RegisterChannel", id, label + "|" + string.Join("|", steps), percent, select);
        }

        public static void Unregister(string prefix) => Call("Unregister", prefix);

        private static void Call(string name, params object[] args)
        {
            if (Hub is null) return;
            try
            {
                MethodInfo method = Hub.GetMethod(name, Static);
                method?.Invoke(null, args);
            }
            catch (Exception ex)
            {
                Log.Write($"BVE Visual Tool への登録 ({name}) に失敗しました。{ex.GetBaseException().Message}");
            }
        }
    }
}
