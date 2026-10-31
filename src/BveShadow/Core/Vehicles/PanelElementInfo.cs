using System.Globalization;

namespace BveShadow.Core.Vehicles
{
    /// <summary>
    /// 部品の Subject がどの値の配列を指すかです (車両の仕様 8.1)。BVE の部品は Subject に配列そのものを持つので、
    /// BveEx の側は VehicleStateStore の配列と参照で比べて決めます (PanelArray なら Ats)。どれとも同じでなければ Other です。
    /// </summary>
    public enum PanelSubjectArray
    {
        /// <summary>分からないか、下のどれでもない配列 (hour・door・power など) です。</summary>
        Other,

        /// <summary>ATS プラグインのパネルの値 (atsN、VehicleStateStore.PanelArray) です。</summary>
        Ats,

        /// <summary>Subject = true のいつも真の配列です (運転台の絵など)。BveEx の側からは見分けられないことがあり、そのときは Other です。</summary>
        AlwaysTrue,

        /// <summary>速度 (kmph など、VehicleStateStore.Speed) です。</summary>
        Speed,

        /// <summary>電流 (am など、VehicleStateStore.Current) です。</summary>
        Current,

        BcPressure,
        MrPressure,
        SapPressure,
        BpPressure,
        ErPressure,
    }

    /// <summary>パネルの Subject の名前の読み方です (BVE と同じく、末尾の数字を添字として切り出します)。</summary>
    public static class PanelSubject
    {
        public const string AtsName = "ats";
        public const string TrueName = "true";

        /// <summary>
        /// 「ats45」を名前「ats」と添字 45 に分けます。名前は小文字にします。末尾に数字が無ければ添字は 0 です。
        /// 空なら名前も空で偽を返します。
        /// </summary>
        public static bool TryParse(string text, out string name, out int index)
        {
            name = string.Empty;
            index = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string value = text.Trim().ToLowerInvariant();
            int digits = value.Length;
            while (digits > 0 && value[digits - 1] >= '0' && value[digits - 1] <= '9') digits--;
            name = value.Substring(0, digits);
            if (digits < value.Length)
            {
                string number = value.Substring(digits);
                // 桁が多すぎる値は、添字として読めないので 0 ではなく -1 にします (どの部品にも当たらないように)。
                if (number.Length > 9 || !int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out index)) index = -1;
            }
            return name.Length > 0;
        }

        /// <summary>
        /// Subject の名前が指す配列です (BVE6 の名前の表 true kmph kmphd am amabs bc bcd sap mr mrd bp er hour min sec door doorl doorr power brake ats csc)。
        /// ats と true のほかは、BveEx の側の配列と同じとは確かめていないので、突き合わせでは Other と食い違っても結びます (PanelElementMatcher)。
        /// </summary>
        public static PanelSubjectArray ArrayOf(string name)
        {
            switch (name)
            {
                case AtsName: return PanelSubjectArray.Ats;
                case TrueName: return PanelSubjectArray.AlwaysTrue;
                case "kmph":
                case "kmphd": return PanelSubjectArray.Speed;
                case "am":
                case "amabs": return PanelSubjectArray.Current;
                case "bc":
                case "bcd": return PanelSubjectArray.BcPressure;
                case "mr":
                case "mrd": return PanelSubjectArray.MrPressure;
                case "sap": return PanelSubjectArray.SapPressure;
                case "bp": return PanelSubjectArray.BpPressure;
                case "er": return PanelSubjectArray.ErPressure;
                default: return PanelSubjectArray.Other;
            }
        }
    }

    /// <summary>
    /// 実行時の運転台の部品 1 つの記述です (車両の仕様 8.4)。BveEx の側が VehiclePanel.Elements から 1 回だけ作ります。
    /// BveEx の型は持ちません。Source に BVE の部品の実体 (隠す集合に入れるもの) を入れますが、Core は中を見ません。
    /// </summary>
    public sealed class PanelElementInfo
    {
        /// <summary>部品の種類です。BveEx の側で分からなければ null です (突き合わせでは、どの種類とも結びます)。</summary>
        public PanelElementKind? Kind;

        public PanelSubjectArray SubjectArray;

        /// <summary>配列の添字 (VehiclePanelElement.SubjectIndex) です。atsN の N です。</summary>
        public int SubjectIndex;

        /// <summary>昼と夜の画像の整えたフルパス (PathPattern.Normalize) です。無ければ null か空です。</summary>
        public string DaytimeImagePath;
        public string NighttimeImagePath;

        /// <summary>ImageRectangle の位置 [px] です。</summary>
        public bool HasLocation;
        public int X;
        public int Y;

        /// <summary>ImageRectangle の大きさ [px] です。分からなければ 0 です (Coverage の予備に使います)。</summary>
        public int Width;
        public int Height;

        public double Layer;

        /// <summary>BVE の部品の実体です。Core は中を見ません。</summary>
        public object Source;

        /// <summary>Subject が atsN かどうかです。</summary>
        public bool IsAts => SubjectArray == PanelSubjectArray.Ats;

        /// <summary>ログに出す短い形です。</summary>
        public string Describe()
        {
            string subject = IsAts ? PanelSubject.AtsName + SubjectIndex : SubjectArray == PanelSubjectArray.AlwaysTrue ? PanelSubject.TrueName : SubjectArray.ToString();
            string image = PanelSection.FileNameOf(DaytimeImagePath) ?? PanelSection.FileNameOf(NighttimeImagePath) ?? "-";
            return $"{(Kind.HasValue ? Kind.Value.ToString() : "?")} {subject} {image} Layer {Layer.ToString(CultureInfo.InvariantCulture)}";
        }

        public override string ToString() => Describe();
    }
}
