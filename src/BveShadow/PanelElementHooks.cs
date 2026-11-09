using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

using HarmonyLib;

using BveTypes.ClassWrappers;
using TypeWrapping;

using BveShadow.Core.Vehicles;

namespace BveShadow
{
    /// <summary>運転台の部品を隠す方法です (車両の仕様 8.1・8.2)。</summary>
    internal enum PanelHideMethod
    {
        /// <summary>どちらの方法でも割り込めなかったので、隠しません (灯とハイ・ローの追従はそのまま動きます)。</summary>
        None,

        /// <summary>部品の描画 (VehiclePanelElement.Draw とその上書き) の前処理で、隠す部品だけを飛ばします (第一)。</summary>
        ElementDraw,

        /// <summary>運転台の描画 (VehiclePanel.Draw) の間だけ、隠す部品を部品の一覧から抜きます (予備)。</summary>
        PanelList,
    }

    /// <summary>
    /// 1 つの組み合わせ (HidePanelTable のマスク) で隠す部品です。シナリオを開いたときに作り、そのあとは書き換えません
    /// (Removed だけは、予備の方法が運転台を描くたびに使います)。
    /// </summary>
    internal sealed class PanelHideSet
    {
        public PanelHideSet(HashSet<object> elements, int[] listIndices, object[] listItems)
        {
            Elements = elements;
            ListIndices = listIndices;
            ListItems = listItems;
            Removed = new bool[listItems.Length];
        }

        /// <summary>隠す部品の BVE の実体です (参照で比べます)。</summary>
        public readonly HashSet<object> Elements;

        /// <summary>予備の方法で使う、部品の一覧の中の番号 (小さい順) と、その番号の部品です。</summary>
        public readonly int[] ListIndices;
        public readonly object[] ListItems;

        /// <summary>予備の方法で、いま一覧から抜いているかどうかです (ListItems と同じ並び)。</summary>
        internal readonly bool[] Removed;

        public int Count => ListItems.Length;
    }

    /// <summary>
    /// 運転台の部品のうち、BveShadow がその灯を描いている間だけ描かない物を飛ばします (車両の仕様 8.1・8.2)。
    /// <para>
    /// 第一の方法: BVE は運転台を描くとき (VehiclePanel.Draw)、部品の一覧を順に callvirt で VehiclePanelElement.Draw へ渡します。
    /// 上書きは PilotLamp・Needle・DigitalGauge・DigitalNumber の 4 つで、どれも最後に基底を call します。この 5 つに同じ静的な前処理を素の Harmony で入れ、
    /// 隠す集合にある部品なら元のメソッドを飛ばします (BveEx の ObjectiveHarmonyPatch は呼ぶたびにイベントの引数を作るので使いません)。
    /// </para>
    /// <para>
    /// 予備の方法: 部品の描画に割り込めないときは、VehiclePanel.Draw の前処理で隠す部品を一覧から後ろから順に抜き、Finalizer で前から順に戻します
    /// (例外のときも戻ります)。描画の間だけ一覧が短くなるので、そのあいだに一覧を見るほかの拡張には、抜けた一覧が見えます。
    /// </para>
    /// 隠す集合は描き始めに 1 回差し替えるだけで、前処理の中では読むだけです。前処理は例外を外へ出しません。例外が起きたらその部品は描き、
    /// そのシナリオでは隠すのをやめます (Faulted)。前処理は ITV や MultiView の別の画面の描画にも入りますが、集合を差し替えるのはメインの描画の始まりだけです。
    /// </summary>
    internal static class PanelElementHooks
    {
        private const string HarmonyId = "BveShadow.PanelElements";

        private static Harmony Instance;

        /// <summary>今隠す部品です。null なら何もしません。</summary>
        private static volatile PanelHideSet Hidden;

        /// <summary>前処理で例外が起きたかどうかです。真の間は隠しません (シナリオを閉じると戻します)。</summary>
        private static volatile bool faulted;

        // 予備の方法で使う値です。自列車の運転台 (VehiclePanel の BVE の実体) と、その部品の一覧 (List) です。
        private static object OwnPanel;
        private static IList OwnList;

        /// <summary>予備の方法で、いま一覧から抜いている組と、その一覧です。描画の前処理と Finalizer の間だけ null でありません。</summary>
        private static PanelHideSet Removing;
        private static IList RemovingList;

        /// <summary>入れた方法です。</summary>
        public static PanelHideMethod Method { get; private set; }

        /// <summary>割り込んだメソッドの数です (第一の方法では BVE6 で 5 の見込み)。</summary>
        public static int PatchedCount { get; private set; }

        /// <summary>前処理で例外が起きたかどうかです。</summary>
        public static bool Faulted => faulted;

        /// <summary>
        /// 割り込みを入れます。拡張機能を読み込んだときに 1 回だけ呼びます。forceList が真 (ini の隠しキー VehiclePanelHideMethod = list) なら、予備の方法だけを試します。
        /// 第一の方法に 1 つも割り込めなければ予備の方法にし、それも駄目なら None を返します (error に理由を書きます)。
        /// </summary>
        public static PanelHideMethod TryInstall(ClassMemberSet element, ClassMemberSet panel, bool forceList, out string error)
        {
            error = null;
            Uninstall();
            var harmony = new Harmony(HarmonyId);
            string elementError = null;
            if (!forceList)
            {
                int count = TryInstallElementDraw(harmony, element, out elementError);
                if (count > 0)
                {
                    Instance = harmony;
                    Method = PanelHideMethod.ElementDraw;
                    PatchedCount = count;
                    return Method;
                }
            }

            try
            {
                var draw = (MethodInfo)panel.GetSourceMethodOf(nameof(VehiclePanel.Draw)).Source;
                harmony.Patch(draw,
                    prefix: new HarmonyMethod(typeof(PanelElementHooks), nameof(PanelDrawPrefix)),
                    finalizer: new HarmonyMethod(typeof(PanelElementHooks), nameof(PanelDrawFinalizer)));
                Instance = harmony;
                Method = PanelHideMethod.PanelList;
                PatchedCount = 1;
                error = elementError;
                return Method;
            }
            catch (Exception ex)
            {
                try { harmony.UnpatchAll(HarmonyId); }
                catch (Exception) { }
                Method = PanelHideMethod.None;
                PatchedCount = 0;
                string listError = ex.GetType().Name + ": " + ex.Message;
                error = elementError is null ? listError : elementError + " / " + listError;
                return Method;
            }
        }

        /// <summary>
        /// VehiclePanelElement.Draw の元のメソッドと、それを上書きしているメソッドのすべてに前処理を入れます。入れた数を返します。
        /// 上書きは、元の型を継承しているすべての型 (2 段目の Needle・DigitalGauge も) から、同じ名前・同じ引数で宣言していて、
        /// 同じ仮想メソッドを上書きしているものを探します。
        /// </summary>
        private static int TryInstallElementDraw(Harmony harmony, ClassMemberSet element, out string error)
        {
            error = null;
            const BindingFlags Own = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var targets = new List<MethodInfo>();
            try
            {
                Type baseType = element.OriginalType;
                var baseDraw = (MethodInfo)element.GetSourceMethodOf(nameof(VehiclePanelElement.Draw)).Source;
                targets.Add(baseDraw);
                Type[] parameters = Array.ConvertAll(baseDraw.GetParameters(), p => p.ParameterType);
                MethodInfo baseDefinition = baseDraw.GetBaseDefinition();

                Type[] types;
                try { types = baseType.Assembly.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types; }
                foreach (Type type in types)
                {
                    if (type is null || type == baseType || !baseType.IsAssignableFrom(type)) continue;
                    MethodInfo draw = type.GetMethod(baseDraw.Name, Own, null, parameters, null);
                    if (draw is null || draw.GetBaseDefinition() != baseDefinition) continue;
                    targets.Add(draw);
                }
            }
            catch (Exception ex)
            {
                error = "部品の描画メソッドが見つかりません (" + ex.GetType().Name + ": " + ex.Message + ")";
                return 0;
            }

            var prefix = new HarmonyMethod(typeof(PanelElementHooks), nameof(DrawPrefix));
            int patched = 0;
            var failures = new List<string>();
            foreach (MethodInfo target in targets)
            {
                try
                {
                    harmony.Patch(target, prefix: prefix);
                    patched++;
                }
                catch (Exception ex)
                {
                    failures.Add((target.DeclaringType?.Name ?? "?") + ": " + ex.Message);
                }
            }
            // 基底に入っていれば、上書きの一部に入れられなくても隠せます (上書きは最後に基底を呼ぶため)。入れられなかったものはログに出します。
            if (failures.Count > 0) error = "部品の描画メソッドの一部に割り込めませんでした (" + string.Join("、", failures) + ")";
            if (patched == 0)
            {
                try { harmony.UnpatchAll(HarmonyId); }
                catch (Exception) { }
            }
            return patched;
        }

        /// <summary>割り込みを外し、集合を捨てます。</summary>
        public static void Uninstall()
        {
            try { Instance?.UnpatchAll(HarmonyId); }
            catch (Exception) { }
            Instance = null;
            Method = PanelHideMethod.None;
            PatchedCount = 0;
            Hidden = null;
            OwnPanel = null;
            OwnList = null;
            Removing = null;
            RemovingList = null;
        }

        /// <summary>隠す部品を差し替えます (描き始めに 1 回)。集合は作ったあと書き換えません。例外が起きたあとは null にします。確保しません。</summary>
        public static void SetHidden(PanelHideSet set) => Hidden = faulted ? null : set;

        /// <summary>予備の方法で使う、自列車の運転台と部品の一覧です。シナリオを開いたときに渡し、閉じたら null にします。</summary>
        public static void SetPanel(object panel, IList list)
        {
            OwnPanel = panel;
            OwnList = list;
        }

        /// <summary>シナリオを閉じたときに、例外の印を消します (次のシナリオではまた隠します)。</summary>
        public static void ResetFault() => faulted = false;

        private static void Fault()
        {
            faulted = true;
            Hidden = null;
        }

        // ---- 第一の方法 ---------------------------------------------------------------

        /// <summary>隠す部品なら偽を返して、元の描画を飛ばします。例外は外へ出さず、その部品を描きます。</summary>
        private static bool DrawPrefix(object __instance)
        {
            PanelHideSet set = Hidden;
            if (set is null) return true;
            try
            {
                return !set.Elements.Contains(__instance);
            }
            catch (Exception)
            {
                Fault();
                return true;
            }
        }

        // ---- 予備の方法 ---------------------------------------------------------------

        /// <summary>
        /// 自列車の運転台を描く前に、隠す部品を一覧から後ろから順に抜きます (PanelListHider)。抜く前に、一覧の番号の部品が覚えたものと同じかをすべて確かめ、
        /// 1 つでも違えば (一覧が作り直された・ほかの拡張が並べ替えた) 抜かずに、そのシナリオでは隠すのをやめます。
        /// </summary>
        private static void PanelDrawPrefix(object __instance)
        {
            PanelHideSet set = Hidden;
            IList list = OwnList;
            if (set is null || list is null || Removing != null || !ReferenceEquals(__instance, OwnPanel)) return;
            try
            {
                Removing = set;
                RemovingList = list;
                if (PanelListHider.TryRemove(list, set.ListIndices, set.ListItems, set.Removed)) return;
                Removing = null;
                RemovingList = null;
                Fault();
            }
            catch (Exception)
            {
                // 抜いた分は Finalizer で戻します。
                Fault();
            }
        }

        /// <summary>運転台を描き終えたとき (例外のときも) に、抜いた部品を前から順に元の番号へ戻します。例外は元のまま BVE へ渡ります。</summary>
        private static void PanelDrawFinalizer()
        {
            PanelHideSet set = Removing;
            IList list = RemovingList;
            if (set is null) return;
            Removing = null;
            RemovingList = null;
            try
            {
                PanelListHider.Restore(list, set.ListIndices, set.ListItems, set.Removed);
            }
            catch (Exception)
            {
                Fault();
            }
        }
    }
}
