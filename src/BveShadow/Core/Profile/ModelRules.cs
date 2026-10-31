using System;
using System.Collections.Generic;

namespace BveShadow.Core.Profile
{
    /// <summary>
    /// 材質ごとの扱いの軸です (仕様 7.6)。層をまたぐときは、上の層が書いた軸だけ下の層の値を置き換えます。
    /// </summary>
    [Flags]
    public enum RuleAxis
    {
        None = 0,

        /// <summary>落とす (自動 / しない / 必ず)。NoCastShadow と AlwaysCastShadow の旗です。</summary>
        Cast = 1,

        /// <summary>受ける (自動 / しない / 必ず)。NoReceiveShadow と AlwaysReceiveShadow の旗です。</summary>
        Receive = 2,

        /// <summary>光源 (自動 / はい / いいえ)。LightSource と NotLightSource の旗です。</summary>
        Light = 4,

        /// <summary>描く順 (そのまま / Transparent)。</summary>
        Order = 8,

        /// <summary>AlphaZeroTest (受け付けるだけで何もしない) です。</summary>
        AlphaZero = 16,

        /// <summary>抜き (モデル全体。自動 / 硬く / BVE のまま)。HardCutout と NoHardCutout の旗です。</summary>
        Cutout = 32,
    }

    /// <summary>
    /// 1 つの材質 (かモデル全体) の扱いです。値は今の <see cref="ShadowFlags"/> の旗で持ち、どの軸を書いたかを Written に持ちます。
    ///
    /// 同じ層の中では、書いた旗を全部重ねます (rules.txt と同じ)。食い違ったときの勝ち方 (「しない」が「必ず」に勝つ、
    /// NotLightSource が LightSource に勝つ、NoHardCutout が HardCutout に勝つ) は、今の実装と同じく旗を使う側で決まります。
    /// こうしておくと、rules.txt だけのときに今の ShadowRules.GetFlags と旗まで同じになります。
    /// </summary>
    public struct RuleAxes
    {
        public RuleAxes(ShadowFlags flags, RuleAxis written)
        {
            Flags = flags;
            Written = written;
        }

        /// <summary>その材質に当てる旗です。</summary>
        public ShadowFlags Flags;

        /// <summary>どれかの層が書いた軸です (AutoShadow と HardCutout = auto は、旗を立てずに軸だけを書きます)。</summary>
        public RuleAxis Written;

        /// <summary>何も書いていないかどうかです。</summary>
        public bool IsEmpty => Flags == ShadowFlags.None && Written == RuleAxis.None;

        /// <summary>同じ層の中で、旗と軸を重ねます。</summary>
        public void Add(ShadowFlags flags, RuleAxis axes)
        {
            Flags |= flags;
            Written |= axes;
        }

        /// <summary>下の層の値に、上の層の値を重ねます。上の層が書いた軸だけ、下の層の旗を置き換えます。</summary>
        public static RuleAxes Merge(RuleAxes lower, RuleAxes upper)
            => new RuleAxes((lower.Flags & ~FlagsOf(upper.Written)) | upper.Flags, lower.Written | upper.Written);

        /// <summary>その軸に属する旗です。</summary>
        public static ShadowFlags FlagsOf(RuleAxis axes)
        {
            ShadowFlags flags = ShadowFlags.None;
            if ((axes & RuleAxis.Cast) != 0) flags |= ShadowFlags.NoCastShadow | ShadowFlags.AlwaysCastShadow;
            if ((axes & RuleAxis.Receive) != 0) flags |= ShadowFlags.NoReceiveShadow | ShadowFlags.AlwaysReceiveShadow;
            if ((axes & RuleAxis.Light) != 0) flags |= ShadowFlags.LightSource | ShadowFlags.NotLightSource;
            if ((axes & RuleAxis.Order) != 0) flags |= ShadowFlags.Transparent;
            if ((axes & RuleAxis.AlphaZero) != 0) flags |= ShadowFlags.AlphaZeroTest;
            if ((axes & RuleAxis.Cutout) != 0) flags |= ShadowFlags.HardCutout | ShadowFlags.NoHardCutout;
            return flags;
        }

        public override string ToString() => Flags == ShadowFlags.None ? "自動" : Flags.ToString().Replace(",", "");
    }

    /// <summary>ChangeMaterial の欄です。</summary>
    public enum ChangeField
    {
        Diffuse,
        Ambient,
        Specular,
        Emissive,
        Power,

        /// <summary>ChangeAlpha (拡散色のアルファを、決まった数か昼夜・地下の度合いにする) です。ChangeMaterial の Diffuse のアルファより後に当てます。</summary>
        Alpha,
    }

    /// <summary>
    /// 1 つの材質に当てる ChangeMaterial と ChangeAlpha を、欄ごとに合わせたものです (仕様 7.5、7.6)。
    /// 欄ごとに、上の層、同じ層なら後に書いた物が勝ちます。書いていない欄は null で、BVE が読み込んだ値のままです。
    /// ChangeAlpha は Alpha の欄として持ちます (RestoreMaterial で一緒に消えます)。
    /// </summary>
    public sealed class ChangeFields
    {
        private readonly string[] SourceTexts = new string[6];

        /// <summary>拡散色 (赤・緑・青・アルファ、0〜1) です。</summary>
        public float[] Diffuse { get; private set; }

        /// <summary>環境光の色 (赤・緑・青、0〜1) です。</summary>
        public float[] Ambient { get; private set; }

        /// <summary>鏡面反射の色 (赤・緑・青、0〜1) です。</summary>
        public float[] Specular { get; private set; }

        /// <summary>自己発光の色 (赤・緑・青、0〜1) です。</summary>
        public float[] Emissive { get; private set; }

        /// <summary>鏡面反射の鋭さ (0〜1000) です。</summary>
        public float? Power { get; private set; }

        /// <summary>ChangeAlpha です。書いていなければ null です。</summary>
        public AlphaRule Alpha { get; private set; }

        /// <summary>1 つも欄が無いかどうかです。</summary>
        public bool IsEmpty => Diffuse is null && Ambient is null && Specular is null && Emissive is null && !Power.HasValue && Alpha is null;

        /// <summary>ChangeAlpha の欄の無い ChangeMaterial の欄 (Diffuse、Ambient、Specular、Emissive、Power) が 1 つも無いかどうかです。</summary>
        public bool HasNoMaterialFields => Diffuse is null && Ambient is null && Specular is null && Emissive is null && !Power.HasValue;

        /// <summary>その欄を書いた所 ("ファイル名:行") です。書いていなければ null です。</summary>
        public string SourceOf(ChangeField field) => SourceTexts[(int)field];

        /// <summary>ChangeMaterial の書いた欄を重ねます (後から重ねた欄が勝ちます)。</summary>
        internal void Overlay(ChangeMaterialSpec change, string source)
        {
            if (change is null) return;
            if (change.Diffuse != null) Set(ChangeField.Diffuse, change.Diffuse, source);
            if (change.Ambient != null) Set(ChangeField.Ambient, change.Ambient, source);
            if (change.Specular != null) Set(ChangeField.Specular, change.Specular, source);
            if (change.Emissive != null) Set(ChangeField.Emissive, change.Emissive, source);
            if (change.Power.HasValue)
            {
                Power = change.Power;
                SourceTexts[(int)ChangeField.Power] = source;
            }
        }

        /// <summary>ChangeAlpha を重ねます (後から重ねたものが勝ちます)。</summary>
        internal void Overlay(ChangeAlphaSpec alpha, string source)
        {
            if (alpha is null) return;
            Alpha = new AlphaRule(alpha.Kind, alpha.Value, alpha.NightThreshold);
            SourceTexts[(int)ChangeField.Alpha] = source;
        }

        /// <summary>ほかの ChangeFields の書いた欄を重ねます (上の層の値を重ねるとき)。</summary>
        internal void Overlay(ChangeFields upper)
        {
            if (upper is null) return;
            if (upper.Diffuse != null) Set(ChangeField.Diffuse, upper.Diffuse, upper.SourceOf(ChangeField.Diffuse));
            if (upper.Ambient != null) Set(ChangeField.Ambient, upper.Ambient, upper.SourceOf(ChangeField.Ambient));
            if (upper.Specular != null) Set(ChangeField.Specular, upper.Specular, upper.SourceOf(ChangeField.Specular));
            if (upper.Emissive != null) Set(ChangeField.Emissive, upper.Emissive, upper.SourceOf(ChangeField.Emissive));
            if (upper.Power.HasValue)
            {
                Power = upper.Power;
                SourceTexts[(int)ChangeField.Power] = upper.SourceOf(ChangeField.Power);
            }
            if (upper.Alpha != null)
            {
                Alpha = upper.Alpha;
                SourceTexts[(int)ChangeField.Alpha] = upper.SourceOf(ChangeField.Alpha);
            }
        }

        /// <summary>欄の値が同じかどうかです (出所は比べません)。</summary>
        internal bool SameValues(ChangeFields other)
        {
            if (other is null) return IsEmpty;
            return Same(Diffuse, other.Diffuse) && Same(Ambient, other.Ambient) && Same(Specular, other.Specular)
                && Same(Emissive, other.Emissive) && Power == other.Power
                && (Alpha is null ? other.Alpha is null : Alpha.SameAs(other.Alpha));
        }

        private void Set(ChangeField field, float[] value, string source)
        {
            switch (field)
            {
                case ChangeField.Diffuse: Diffuse = value; break;
                case ChangeField.Ambient: Ambient = value; break;
                case ChangeField.Specular: Specular = value; break;
                default: Emissive = value; break;
            }
            SourceTexts[(int)field] = source;
        }

        private static bool Same(float[] a, float[] b)
        {
            if (a is null || b is null) return a is null && b is null;
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        public override string ToString()
        {
            var parts = new List<string>();
            if (Diffuse != null) parts.Add("Diffuse " + Join(Diffuse));
            if (Ambient != null) parts.Add("Ambient " + Join(Ambient));
            if (Specular != null) parts.Add("Specular " + Join(Specular));
            if (Emissive != null) parts.Add("Emissive " + Join(Emissive));
            if (Power.HasValue) parts.Add("Power " + ProfileText.FormatNumber(Power.Value));
            if (Alpha != null) parts.Add("ChangeAlpha " + Alpha);
            return string.Join("、", parts);
        }

        private static string Join(float[] values)
        {
            var parts = new string[values.Length];
            for (int i = 0; i < values.Length; i++) parts[i] = ProfileText.FormatNumber(values[i]);
            return string.Join(", ", parts);
        }
    }

    /// <summary>
    /// 1 つのモデルの扱いです (仕様 7.6 の合成の結果)。シナリオの読み込み時に作り、描画中は引くだけです (確保しません)。
    /// </summary>
    public sealed class ModelRules
    {
        /// <summary>モデル全体にしか効かない旗です。BVE はモデルを 1 回の呼び出しで描くので、面ごとには変えられません。</summary>
        public const ShadowFlags WholeModelOnly = ShadowFlags.HardCutout | ShadowFlags.NoHardCutout;

        /// <summary>何の指定も無いモデルです。</summary>
        public static readonly ModelRules Empty = new ModelRules(default(RuleAxes), default(RuleAxes), new RuleAxes[0], null, new string[0], new string[0]);

        private readonly RuleAxes[] Materials;
        private readonly ChangeFields[] Changes;

        internal ModelRules(RuleAxes model, RuleAxes others, RuleAxes[] materials, ChangeFields[] changes, string[] keys, string[] sources)
        {
            Model = model;
            Others = others;
            Materials = materials ?? new RuleAxes[0];
            Changes = changes;
            Keys = keys ?? new string[0];
            Sources = sources ?? new string[0];

            bool transparent = (model.Flags & ShadowFlags.Transparent) != 0 || (others.Flags & ShadowFlags.Transparent) != 0;
            foreach (RuleAxes material in Materials) if ((material.Flags & ShadowFlags.Transparent) != 0) transparent = true;
            HasTransparent = transparent;

            bool any = false;
            if (changes != null) foreach (ChangeFields change in changes) if (change != null && !change.IsEmpty) any = true;
            HasChanges = any;
        }

        /// <summary>モデル全体への指定です (All で選んだ材質の指定、CastShadow = no、HardCutout)。</summary>
        public RuleAxes Model { get; }

        /// <summary>表の外の材質番号 (材質の数が分からなかったときなど) に当てる値です。All で選んだ指定だけです。</summary>
        public RuleAxes Others { get; }

        /// <summary>表にある材質の数です。</summary>
        public int MaterialCount => Materials.Length;

        /// <summary>このモデルを指すキーです (BVE が同じモデルを使い回すキーをすべて)。</summary>
        public IReadOnlyList<string> Keys { get; }

        /// <summary>当たった指定の場所 ("ファイル名:行") です。</summary>
        public IReadOnlyList<string> Sources { get; }

        /// <summary>Transparent の材質を持つかどうかです。</summary>
        public bool HasTransparent { get; }

        /// <summary>ChangeMaterial か ChangeAlpha を当てる材質を持つかどうかです。</summary>
        public bool HasChanges { get; }

        /// <summary>何の指定も無いかどうかです。</summary>
        public bool IsEmpty
        {
            get
            {
                if (!Model.IsEmpty || !Others.IsEmpty || HasChanges) return false;
                foreach (RuleAxes material in Materials) if (!material.IsEmpty) return false;
                return true;
            }
        }

        /// <summary>その材質の扱い (旗と、書いた軸) です。</summary>
        public RuleAxes GetMaterial(int material) => material >= 0 && material < Materials.Length ? Materials[material] : Others;

        /// <summary>モデル全体への旗です。今の ShadowRules.GetFlags(名前) にあたります。</summary>
        public ShadowFlags ToModelFlags() => Model.Flags;

        /// <summary>1 つの面 (材質番号) への旗です。モデル全体への指定も含みます。今の ShadowRules.GetFlags(名前, 材質番号) にあたります。</summary>
        public ShadowFlags ToFlags(int material) => GetMaterial(material).Flags & ~WholeModelOnly;

        /// <summary>その材質に当てる ChangeMaterial です。無ければ null です。</summary>
        public ChangeFields GetChange(int material)
            => Changes != null && material >= 0 && material < Changes.Length ? Changes[material] : null;

        /// <summary>旗と ChangeMaterial の値が同じかどうかです (共有モデルのキーの間の食い違いを見つけるため)。</summary>
        internal bool SameAs(ModelRules other)
        {
            if (other is null) return false;
            if (Model.Flags != other.Model.Flags || Others.Flags != other.Others.Flags) return false;
            int count = Math.Max(MaterialCount, other.MaterialCount);
            for (int i = 0; i < count; i++)
            {
                if (GetMaterial(i).Flags != other.GetMaterial(i).Flags) return false;
                ChangeFields a = GetChange(i), b = other.GetChange(i);
                if (a is null ? b != null && !b.IsEmpty : !a.SameValues(b)) return false;
            }
            return true;
        }

        public override string ToString() => $"{string.Join("・", Keys)}: 全体 {Model}、材質 {MaterialCount} 個";
    }
}
