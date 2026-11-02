using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

using BveTypes.ClassWrappers;

using SlimDX;
using SlimDX.Direct3D9;

using TypeWrapping;

using BveShadow.Core.Profile;

namespace BveShadow.Rendering
{
    /// <summary>
    /// BVE の材質 (MaterialInfo.Material) をメモリ上で書き換える部品をまとめたものです (仕様 7.5)。路線のファイルは変えません。
    ///
    /// 材質ごとに元の値を 1 回だけ覚え、いつも決まった順で組み直して書きます:
    /// 元の値 → ChangeMaterial の欄 → ChangeAlpha のアルファ → 疑似影の板を隠す (アルファ 0)。
    /// ChangeMaterial と ChangeAlpha は路線の指定を使っていて (RouteProfile)、BveShadow が効いている (Ctrl+S、Bypass で切っていない) 間だけ当てます。
    /// 疑似影の板を隠すかは FakeShadows の設定で決めます (FakeShadowMaterials がこの上の入口です)。
    /// シナリオを閉じたとき、拡張機能を終えるときは、すべて元の値に戻します。
    /// </summary>
    internal static class MaterialOverrides
    {
        /// <summary>
        /// ChangeAlpha で毎フレーム変わる、材質のいまのアルファです。面の情報 (SubsetInfo) がこれを読むので、
        /// アルファを書き換えても面の情報を作り直さずに済みます。
        /// </summary>
        internal sealed class DynamicAlpha
        {
            public float Value = 1f;

            /// <summary>このアルファが最後に影を落とすかどうかの境をまたいだときの <see cref="AlphaCrossings"/> の値です。まだまたいでいなければ 0 です。</summary>
            public int CrossStamp;
        }

        /// <summary>
        /// ChangeAlpha のアルファが、影を落とすかどうかの境をまたいだ回数です。変わったら、取っておいた影マップのうち、
        /// またいだ面を持つ物が範囲にかかるカスケードを描き直します (DynamicAlpha.CrossStamp で見分けます)。
        /// </summary>
        public static int AlphaCrossings { get; private set; }

        private sealed class Entry
        {
            public MaterialInfo Info;
            public object Source;
            public Material Original;

            /// <summary>ChangeMaterial (と ChangeAlpha) の欄です。無ければ null です。</summary>
            public ChangeFields Change;

            /// <summary>ChangeAlpha です。無ければ null です。</summary>
            public AlphaRule Alpha;

            /// <summary>ChangeAlpha のいまのアルファです (面の情報が読みます)。ChangeAlpha が無ければ null です。</summary>
            public DynamicAlpha Current;

            /// <summary>ChangeAlpha で最後に書いたアルファです。まだ書いていなければ NaN です。</summary>
            public float Written = float.NaN;

            /// <summary>疑似影の板として覚えた材質かどうかです。</summary>
            public bool Fake;
        }

        private static readonly Dictionary<object, Entry> Entries = new Dictionary<object, Entry>(new ReferenceComparer());

        /// <summary>覚えた順の材質です。毎フレームの経路で、辞書をたどらずに済むよう並べておきます。</summary>
        private static readonly List<Entry> Ordered = new List<Entry>();

        /// <summary>ChangeAlpha のある材質です。</summary>
        private static readonly List<Entry> AlphaEntries = new List<Entry>();

        /// <summary>路線の指定 (ChangeMaterial・ChangeAlpha) を使うかどうかです (RouteProfile)。</summary>
        private static bool ChangeEnabled;

        /// <summary>BveShadow が効いているかどうかです (Ctrl+S や Bypass で切っている間は偽)。</summary>
        private static bool Applied;

        /// <summary>疑似影の板を BVE に描かせないかどうかです (FakeShadows = merge / hide のあいだ)。</summary>
        private static bool FakeSuppressed;

        /// <summary>MaterialInfo.Material を箱に入れずに書く、BVE の型に合わせて作った書き手です。作れなければ null で、BveTypes の口を使います。</summary>
        private static Action<object, Material> FastSetter;

        private static bool ChangeInEffect => ChangeEnabled && Applied;

        /// <summary>見つけた疑似影の板の材質の数です。</summary>
        public static int FakeCount { get; private set; }

        /// <summary>ChangeMaterial か ChangeAlpha を当てる材質の数です。</summary>
        public static int ChangeCount { get; private set; }

        /// <summary>ChangeAlpha を当てる材質の数です。</summary>
        public static int AlphaCount => AlphaEntries.Count;

        /// <summary>
        /// BVE の材質の型に合わせて、Material を箱に入れずに書く書き手を作ります。拡張機能を読み込んだときに 1 回だけ呼びます。
        /// BveTypes の口 (MaterialInfo.Material) は値を object として渡すので、書くたびにメモリを確保します。
        /// ChangeAlpha は昼夜やトンネルで毎フレーム書くことがあるので、BVE のプロパティ (無ければフィールド) を直接呼ぶ形にします。
        /// 作れなければ偽を返し、BveTypes の口を使います (動きは同じで、書いたときだけ少し確保します)。
        /// </summary>
        public static bool TryInstallFastSetter(ClassMemberSet members, out string error)
        {
            error = null;
            try
            {
                Type owner = members.OriginalType;
                if (owner is null || owner.IsValueType)
                {
                    error = "BVE の材質の型が分かりません";
                    return false;
                }

                MethodInfo setter = null;
                FieldInfo field = null;
                try
                {
                    setter = members.GetSourcePropertySetterOf(nameof(MaterialInfo.Material)).Source as MethodInfo;
                }
                catch (Exception)
                {
                    setter = null;
                }
                if (setter is null)
                {
                    try
                    {
                        field = members.GetSourceFieldOf(nameof(MaterialInfo.Material)).Source;
                    }
                    catch (Exception)
                    {
                        field = null;
                    }
                }
                if (setter != null && (setter.IsStatic || setter.GetParameters().Length != 1 || setter.GetParameters()[0].ParameterType != typeof(Material))) setter = null;
                if (field != null && (field.IsStatic || field.FieldType != typeof(Material))) field = null;
                if (setter is null && field is null)
                {
                    error = "MaterialInfo.Material のプロパティもフィールドも見つかりません";
                    return false;
                }

                var method = new DynamicMethod("BveShadowSetMaterial", null, new[] { typeof(object), typeof(Material) }, typeof(MaterialOverrides).Module, true);
                ILGenerator il = method.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, owner);
                il.Emit(OpCodes.Ldarg_1);
                if (setter != null) il.Emit(setter.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, setter);
                else il.Emit(OpCodes.Stfld, field);
                il.Emit(OpCodes.Ret);
                FastSetter = (Action<object, Material>)method.CreateDelegate(typeof(Action<object, Material>));
                return true;
            }
            catch (Exception ex)
            {
                FastSetter = null;
                error = ex.Message;
                return false;
            }
        }

        // ---- 読み込み時 -----------------------------------------------------------

        /// <summary>
        /// 材質に ChangeMaterial (と ChangeAlpha) を当てます。最初の描画フレームで、面の情報を作る前に呼びます。
        /// 疑似影の板と分かっている材質には当てずに偽を返します。既にほかのモデルの指定が当たっていれば、後の指定に置き換えます (sharedConflict が真)。
        /// </summary>
        public static bool SetChangeMaterial(MaterialInfo info, ChangeFields change, out bool sharedConflict)
        {
            sharedConflict = false;
            if (info?.Src is null || change is null || change.IsEmpty) return false;
            Entry entry = GetOrAdd(info);
            if (entry.Fake) return false;
            if (entry.Change != null)
            {
                sharedConflict = !entry.Change.SameValues(change);
                if (entry.Alpha != null) AlphaEntries.Remove(entry);
            }
            else
            {
                ChangeCount++;
            }

            entry.Change = change;
            entry.Alpha = change.Alpha;
            entry.Written = float.NaN;
            if (entry.Alpha != null)
            {
                if (entry.Current is null) entry.Current = new DynamicAlpha();
                AlphaEntries.Add(entry);
            }
            Write(entry);
            return true;
        }

        /// <summary>
        /// 疑似影の板の材質を覚えます。いま隠している最中なら、すぐに隠します。
        /// その材質に ChangeMaterial か ChangeAlpha を当てていたら外して、真を返します (呼ぶ側が警告します)。
        /// </summary>
        public static bool SetFakeHidden(MaterialInfo info)
        {
            if (info?.Src is null) return false;
            Entry entry = GetOrAdd(info);
            if (entry.Fake) return false;
            entry.Fake = true;
            FakeCount++;

            bool removed = false;
            if (entry.Change != null)
            {
                removed = true;
                if (entry.Alpha != null) AlphaEntries.Remove(entry);
                entry.Change = null;
                entry.Alpha = null;
                entry.Written = float.NaN;
                ChangeCount--;
            }
            Write(entry);
            return removed;
        }

        // ---- 切り替え ---------------------------------------------------------------

        /// <summary>路線の指定 (ChangeMaterial・ChangeAlpha) を当てるかどうかを切り替えます (RouteProfile、TS HUD、RouteProfileKey)。</summary>
        public static void SetChangeMaterialActive(bool enabled)
        {
            if (ChangeEnabled == enabled) return;
            bool before = ChangeInEffect;
            ChangeEnabled = enabled;
            if (ChangeInEffect != before) RewriteChanged();
        }

        /// <summary>BveShadow が効いているかどうかを渡します。毎フレームの描き始めに呼びます (変わったときだけ書き直します)。</summary>
        public static void SetApplied(bool applied)
        {
            if (Applied == applied) return;
            bool before = ChangeInEffect;
            Applied = applied;
            if (ChangeInEffect != before) RewriteChanged();
        }

        /// <summary>BVE に疑似影の板を描かせるかどうかを切り替えます。</summary>
        public static void SetFakeSuppressed(bool suppress)
        {
            if (FakeSuppressed == suppress) return;
            FakeSuppressed = suppress;
            for (int i = 0; i < Ordered.Count; i++)
                if (Ordered[i].Fake) Write(Ordered[i]);
        }

        /// <summary>ChangeMaterial を当てた材質を、いまの状態で書き直します。ChangeAlpha は次の UpdateAlphas で書きます。</summary>
        private static void RewriteChanged()
        {
            for (int i = 0; i < Ordered.Count; i++)
            {
                Entry entry = Ordered[i];
                if (entry.Change is null) continue;
                entry.Written = float.NaN;
                Write(entry);
            }
        }

        // ---- 毎フレーム -------------------------------------------------------------

        /// <summary>
        /// ChangeAlpha のアルファを、このフレームの昼夜・地下の度合いで書き直します。フレームの描き始めに呼びます。
        /// 1/255 より小さい変化は書きません。確保もしません。影を落とすかどうかの境 (threshold) をまたいだ材質があれば真を返します
        /// (取っておいた影マップを描き直すため)。
        /// </summary>
        public static bool UpdateAlphas(in AlphaInputs inputs, float threshold)
        {
            if (!ChangeInEffect || AlphaEntries.Count == 0) return false;
            bool anyCrossed = false;
            for (int i = 0; i < AlphaEntries.Count; i++)
            {
                Entry entry = AlphaEntries[i];
                if (!MaterialAlpha.Step(entry.Alpha, inputs, threshold, ref entry.Written, out bool crossed)) continue;
                if (crossed)
                {
                    anyCrossed = true;
                    AlphaCrossings++;
                    if (entry.Current != null) entry.Current.CrossStamp = AlphaCrossings;
                }
                Write(entry);
            }
            return anyCrossed;
        }

        // ---- 面の情報を作るとき -------------------------------------------------------

        /// <summary>BVE が読み込んだままの材質です (書き換える前に覚えた値)。覚えていない材質は今の値です。調査の出力に使います。</summary>
        public static Material Original(MaterialInfo info)
        {
            if (info?.Src is null || !Entries.TryGetValue(info.Src, out Entry entry)) return info.Material;
            return entry.Original;
        }

        /// <summary>
        /// 面の情報 (影・局所光) に使う材質です。元の値に、路線の指定を使っているなら ChangeMaterial を当てたもので、
        /// ChangeAlpha と疑似影を隠すためのアルファ 0 は含みません。覚えていない材質は今の値です。
        /// </summary>
        public static Material Base(MaterialInfo info)
        {
            if (info?.Src is null || !Entries.TryGetValue(info.Src, out Entry entry)) return info.Material;
            Material material = entry.Original;
            if (ChangeEnabled && entry.Change != null) ApplyChange(ref material, entry.Change);
            return material;
        }

        /// <summary>
        /// その材質の ChangeAlpha のいまのアルファです。路線の指定を使っていない材質と、ChangeAlpha の無い材質は null です。
        /// 面の情報はこれを読むので、アルファが運転中に変わっても作り直しません。
        /// </summary>
        public static DynamicAlpha AlphaOf(MaterialInfo info)
        {
            if (!ChangeEnabled || info?.Src is null || !Entries.TryGetValue(info.Src, out Entry entry)) return null;
            return entry.Alpha != null ? entry.Current : null;
        }

        // ---- 戻す ---------------------------------------------------------------------

        /// <summary>すべての材質を元の値に戻して、覚えたものを忘れます。シナリオを閉じたときと、拡張機能を終えるときに呼びます。</summary>
        public static void RestoreAll()
        {
            for (int i = 0; i < Ordered.Count; i++)
            {
                Entry entry = Ordered[i];
                try
                {
                    Set(entry, entry.Original);
                }
                catch (Exception)
                {
                }
            }
            Entries.Clear();
            Ordered.Clear();
            AlphaEntries.Clear();
            FakeCount = 0;
            ChangeCount = 0;
            FakeSuppressed = false;
            ChangeEnabled = false;
            Applied = false;
        }

        // ---- 組み直し -------------------------------------------------------------------

        private static Entry GetOrAdd(MaterialInfo info)
        {
            if (Entries.TryGetValue(info.Src, out Entry entry)) return entry;
            entry = new Entry { Info = info, Source = info.Src, Original = info.Material };
            Entries.Add(info.Src, entry);
            Ordered.Add(entry);
            return entry;
        }

        /// <summary>元の値 → ChangeMaterial → ChangeAlpha → 疑似影を隠す の順で組み直して書きます。</summary>
        private static void Write(Entry entry)
        {
            Material material = entry.Original;
            if (ChangeInEffect && entry.Change != null)
            {
                ApplyChange(ref material, entry.Change);
                if (entry.Alpha != null && !float.IsNaN(entry.Written))
                {
                    Color4 d = material.Diffuse;
                    material.Diffuse = new Color4(entry.Written, d.Red, d.Green, d.Blue);
                }
            }
            if (entry.Current != null)
            {
                // 面の情報が読むアルファです。BveShadow が描くのは効いている間だけなので、そのときの値 (疑似影の分は含まない) にします。
                entry.Current.Value = ChangeEnabled && entry.Alpha != null && !float.IsNaN(entry.Written) ? entry.Written : BaseAlpha(entry);
            }
            if (FakeSuppressed && entry.Fake)
            {
                Color4 d = material.Diffuse;
                material.Diffuse = new Color4(0, d.Red, d.Green, d.Blue);
            }
            try
            {
                Set(entry, material);
            }
            catch (Exception)
            {
            }
        }

        private static float BaseAlpha(Entry entry)
        {
            Material material = entry.Original;
            if (ChangeEnabled && entry.Change != null) ApplyChange(ref material, entry.Change);
            return material.Diffuse.Alpha;
        }

        private static void Set(Entry entry, Material material)
        {
            Action<object, Material> setter = FastSetter;
            if (setter != null) setter(entry.Source, material);
            else entry.Info.Material = material;
        }

        /// <summary>ChangeMaterial の書いた欄だけを当てます (書いていない欄は BVE が読み込んだ値のまま)。</summary>
        private static void ApplyChange(ref Material material, ChangeFields change)
        {
            float[] diffuse = change.Diffuse;
            if (diffuse != null) material.Diffuse = new Color4(diffuse[3], diffuse[0], diffuse[1], diffuse[2]);
            float[] ambient = change.Ambient;
            if (ambient != null) material.Ambient = new Color4(material.Ambient.Alpha, ambient[0], ambient[1], ambient[2]);
            float[] specular = change.Specular;
            if (specular != null) material.Specular = new Color4(material.Specular.Alpha, specular[0], specular[1], specular[2]);
            float[] emissive = change.Emissive;
            if (emissive != null) material.Emissive = new Color4(material.Emissive.Alpha, emissive[0], emissive[1], emissive[2]);
            if (change.Power.HasValue) material.Power = change.Power.Value;
        }

        private sealed class ReferenceComparer : IEqualityComparer<object>
        {
            public new bool Equals(object x, object y) => ReferenceEquals(x, y);
            public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
        }
    }
}
