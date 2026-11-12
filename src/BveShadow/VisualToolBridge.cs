using System;
using System.Collections.Generic;
using System.Reflection;

namespace BveShadow
{
    /// <summary>
    /// BVE Visual Tool (別の DLL) の VisualToolHub に、BveShadow の項目を登録します。
    /// 登録したものは、Visual Tool の一時停止の画面と、TS HUD の一時停止メニュー「BVE Visual Tool」に並びます。
    /// 参照は持たず、読み込まれていれば型名で探して呼びます。入っていなければ何もしません。
    ///
    /// 入口は名前と引数の型の両方で探します。VisualToolHub 1 の登録の入口は internal なので、公開・非公開の両方から探します。
    /// hub が版 2 (Describe などの新しい入口がある) なら、段の選択・数値・操作と、段・並び・説明・条件を渡します。
    /// 版 1 なら、段を選ぶ項目は表示名を「名前|段1|段2|…」にした音量の通り道 (channel) で渡し、
    /// 値は段の番号を 0〜100 に割り振ったものにします (古い TS HUD はこの形を段階の切り替えとして表示します)。
    /// 数値と操作は版 1 には渡せないので、登録しません。
    /// </summary>
    internal static class VisualToolBridge
    {
        private const string HubType = "BveVisualTool.VisualToolHub";
        private const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

        // 入口の引数の型です (VisualToolHub 2 の約束どおり。名前が同じで引数の違う入口が増えても、取り違えないようにします)。
        private static readonly Type[] ToggleArgs = { typeof(string), typeof(string), typeof(Func<bool>), typeof(Action<bool>) };
        private static readonly Type[] ChannelArgs = { typeof(string), typeof(string), typeof(Func<int>), typeof(Action<int>) };
        private static readonly Type[] UnregisterArgs = { typeof(string) };
        private static readonly Type[] ChoiceArgs = { typeof(string), typeof(string), typeof(string[]), typeof(Func<int>), typeof(Action<int>) };
        private static readonly Type[] NumberArgs =
        {
            typeof(string), typeof(string), typeof(double), typeof(double), typeof(double), typeof(string), typeof(Func<double>), typeof(Action<double>),
        };
        private static readonly Type[] ActionArgs = { typeof(string), typeof(string), typeof(Action) };
        private static readonly Type[] StatusArgs = { typeof(string), typeof(string), typeof(Func<string>) };
        private static readonly Type[] GroupArgs = { typeof(string), typeof(string), typeof(int) };
        private static readonly Type[] DescribeArgs = { typeof(string), typeof(string), typeof(int), typeof(int), typeof(string), typeof(string) };
        private static readonly Type[] ConditionArgs = { typeof(string), typeof(Func<bool>), typeof(string), typeof(bool) };
        private static readonly Type[] NoArgs = Type.EmptyTypes;

        private static Type Hub;
        private static DateTime NextSearch;

        /// <summary>探した入口です。無かった入口は null で覚えます。</summary>
        private static readonly Dictionary<string, MethodInfo> Methods = new Dictionary<string, MethodInfo>();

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

        /// <summary>hub が版 2 かどうかです。Describe があれば版 2 とみなします。</summary>
        public static bool IsV2 => Find("Describe", DescribeArgs) != null;

        // ---- 版 1 からある入口 ----------------------------------------------------------------

        public static void RegisterToggle(string id, string label, Func<bool> get, Action<bool> set)
            => Call("RegisterToggle", ToggleArgs, id, label, get, set);

        /// <summary>
        /// 段階を選ぶ項目を登録します。get と set は段の番号 (0 から) を受け渡します。get が -1 なら、どの段にも当たらない値です。
        /// 版 2 の hub には RegisterChoice で、版 1 の hub には「名前|段1|段2|…」の通り道で渡します。
        /// </summary>
        public static void RegisterChoice(string id, string label, string[] steps, Func<int> get, Action<int> set)
        {
            if (IsV2 && Call("RegisterChoice", ChoiceArgs, id, label, steps, get, set)) return;

            int last = Math.Max(1, steps.Length - 1);
            Func<int> percent = () => (int)Math.Round(Math.Max(0, Math.Min(last, get())) * 100.0 / last);
            Action<int> select = value => set(Math.Max(0, Math.Min(last, (int)Math.Round(value * last / 100.0))));
            Call("RegisterChannel", ChannelArgs, id, label + "|" + string.Join("|", steps), percent, select);
        }

        public static void Unregister(string prefix) => Call("Unregister", UnregisterArgs, prefix);

        // ---- 版 2 の入口 (見つからなければ何もせず、偽を返します) --------------------------

        /// <summary>数値を登録します。←→ の刻みと、下限・上限での止め方は hub が受け持ちます。</summary>
        public static bool RegisterNumber(string id, string label, double min, double max, double step, string format,
            Func<double> get, Action<double> set)
            => Call("RegisterNumber", NumberArgs, id, label, min, max, step, format, get, set);

        /// <summary>Enter で実行する操作を登録します。</summary>
        public static bool RegisterAction(string id, string label, Action run)
            => Call("RegisterAction", ActionArgs, id, label, run);

        /// <summary>読むだけの行 (名前と、その横の短い文) を登録します。RegisterStatus の無い hub では何もせず、偽を返します。</summary>
        public static bool RegisterStatus(string id, string label, Func<string> text)
            => Call("RegisterStatus", StatusArgs, id, label, text);

        /// <summary>表示のまとまり (部品のページ) の名前と並びの順です。</summary>
        public static bool RegisterGroup(string group, string label, int order)
            => Call("RegisterGroup", GroupArgs, group, label, order);

        /// <summary>登録した項目の、まとまり・段 (0 = 基本、1 = 細かい調整、2 = 数値で調整)・並び・保存のされ方・説明です。</summary>
        public static bool Describe(string id, string group, int level, int order, string persist, string help)
            => Call("Describe", DescribeArgs, id, group, level, order, persist, help);

        /// <summary>
        /// 項目を使える条件です。available が偽のとき、hideWhenUnavailable が真なら行を出さず、偽なら変えられなくして理由を出します。
        /// 同じ id で呼び直すと置き換わります。
        /// </summary>
        public static bool SetCondition(string id, Func<bool> available, string reason, bool hideWhenUnavailable)
            => Call("SetCondition", ConditionArgs, id, available, reason, hideWhenUnavailable);

        /// <summary>
        /// BVE Visual Tool の一時停止の画面か、hub に登録した TS HUD の一時停止メニューが使えるかどうかです。
        /// hub が無いときと、PauseUiAvailable の無い hub (版 1) のときは偽です。2 秒の間隔を待たずに探します。
        /// </summary>
        public static bool PauseUiAvailable()
        {
            NextSearch = DateTime.MinValue;
            if (!TryFind()) return false;
            MethodInfo method = Find("PauseUiAvailable", NoArgs);
            if (method is null || method.ReturnType != typeof(bool)) return false;
            try
            {
                return (bool)method.Invoke(null, null);
            }
            catch (Exception ex)
            {
                Log.Write($"BVE Visual Tool の一時停止の画面があるかを調べられませんでした。{ex.GetBaseException().Message}");
                return false;
            }
        }

        private static MethodInfo Find(string name, Type[] args)
        {
            if (Hub is null) return null;
            if (Methods.TryGetValue(name, out MethodInfo method)) return method;
            try
            {
                method = Hub.GetMethod(name, Static, null, args, null);
            }
            catch (Exception)
            {
                method = null;
            }
            Methods[name] = method;
            return method;
        }

        /// <returns>入口が見つかって、例外なく呼べたかどうかです。</returns>
        private static bool Call(string name, Type[] args, params object[] values)
        {
            MethodInfo method = Find(name, args);
            if (method is null) return false;
            try
            {
                method.Invoke(null, values);
                return true;
            }
            catch (Exception ex)
            {
                Log.Write($"BVE Visual Tool への登録 ({name}) に失敗しました。{ex.GetBaseException().Message}");
                return false;
            }
        }
    }
}
