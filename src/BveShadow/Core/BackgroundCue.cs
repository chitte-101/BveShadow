using System;
using System.Collections.Generic;
using System.Numerics;

namespace BveShadow.Core
{
    /// <summary>
    /// 路線の背景 (Background.Change で切り替える空の物) の暗さを、地下の手がかりにします。
    ///
    /// 天井の物を置かずに、背景を真っ黒にして地下を表す路線があります (西武有楽町線の小竹向原など)。上に何も無いので、
    /// 影マップを引く判定 (SunProbe) も上から見た覆い (SkyCover) も地上と取り違え、地下駅に太陽の影が落ちます。
    /// そこで、自列車の位置で使う背景が真っ黒 (平均の明るさが <see cref="DarkLuminance"/> 未満) なのに、
    /// 時刻や路線の光が昼を示しているなら、その所を地下とみなします。夜は背景が暗くて当たり前なので使いません。
    /// 時刻による変化 (DayCycle) を使うときは、路線がもともと昼として作られているか (BVE が付けたままの光) も見ます (<see cref="DayFactor"/>)。
    /// 背景の絵は路線が作ったときのままなので、昼の路線の真っ黒な背景は、時計が夜になっても地下です。
    ///
    /// 背景の平均の明るさは、背景のモデルごとに、読み込みのときにテクスチャから 1 回だけ求めます (毎フレームの読み戻しはしません)。
    /// 地下とみなした所では、上から見た覆いと同じように SunProbe を地下へ寄せます (前の値から少しずつ寄せるのも同じです)。
    /// 毎フレームの経路 (<see cref="Update"/>) は確保しません。D3D には依存しません。
    /// </summary>
    public sealed class BackgroundCue
    {
        /// <summary>背景の平均の明るさ (0〜1、画面の値) がこれより暗ければ、真っ黒な背景とみなします。</summary>
        public const float DarkLuminance = 0.05f;

        /// <summary>昼の度合い (0〜1) がこれ以上になったら、真っ黒な背景の所を地下とみなします。</summary>
        public const float DayEnter = 0.5f;

        /// <summary>地下とみなしたあと、昼の度合いがこれを下回ったら (夜になったら) やめます。夕方に行ったり来たりしないよう、入る値より低くします。</summary>
        public const float DayLeave = 0.25f;

        /// <summary>
        /// 判定に使う昼の度合いです。day は今の光 (時刻による変化を当てたあと) の昼の度合い、routeDay は路線がもともと付けた光
        /// (BVE が付けたままの向きと明るさ) の昼の度合いです。時刻による変化 (cycle) を使うときは、大きいほうを使います。
        /// 日没後や太陽が低いときは、SunProbe が影マップの判定を使わない (DayLight.SunProbeUsable・SunProbeCoverNeeded) ので、
        /// 天井の物が無い地下を見分けられるのはこの手がかりだけです。昼として作られた路線なら、時計が夜でも真っ黒な背景の所を地下とみなし、
        /// 地下の駅に夜の暗さを掛けないようにします。夜として作られた路線 (routeDay が低い) では、今までどおり使いません。
        /// 時刻による変化を使わないときと、routeDay が分からない (NaN) ときは day のままです。
        /// </summary>
        public static float DayFactor(float day, bool cycle, float routeDay) => cycle && routeDay > day ? routeDay : day;

        private static readonly double[] NoLocations = new double[0];
        private static readonly int[] NoModels = new int[0];
        private static readonly float[] NoLuminances = new float[0];

        /// <summary>背景の変わり目の距離程 [m] です。距離程の順で、同じ距離程は BVE の並びの順です。</summary>
        private double[] Locations = NoLocations;

        /// <summary>変わり目ごとの、そこから使う背景の番号です。モデルが分からなければ −1 です。</summary>
        private int[] Models = NoModels;

        /// <summary>背景ごとの平均の明るさです。求めていないか求められなければ NaN です。</summary>
        private float[] Luminances = NoLuminances;

        /// <summary>背景の変わり目の数です。</summary>
        public int ChangeCount => Locations.Length;

        /// <summary>背景の数です (同じモデルを何度使っても 1 つと数えます)。</summary>
        public int ModelCount => Luminances.Length;

        /// <summary>真っ黒な背景の所を、地下とみなしているかどうかです。</summary>
        public bool Underground { get; private set; }

        /// <summary>直前の判定で、自列車の位置で使っていた背景の番号です。背景が無いか分からなければ −1 です。</summary>
        public int CurrentModel { get; private set; } = -1;

        /// <summary>直前の判定で使った背景の平均の明るさです。分からなければ NaN です。</summary>
        public float CurrentLuminance { get; private set; } = float.NaN;

        /// <summary>直前の判定で受け取った昼の度合いです。</summary>
        public float Day { get; private set; }

        /// <summary>
        /// 背景の変わり目を設定します。locations は距離程 [m]、models はそこから使う背景の番号 (0〜modelCount − 1、分からなければ −1) です。
        /// 背景の明るさは、まだ分からないもの (NaN) にします (<see cref="SetLuminance"/> で入れます)。判定も始めからにします。
        /// </summary>
        public void SetChanges(IList<double> locations, IList<int> models, int modelCount)
        {
            int count = locations is null || models is null ? 0 : Math.Min(locations.Count, models.Count);
            var order = new int[count];
            for (int i = 0; i < count; i++) order[i] = i;
            // BVE の一覧は距離程の順ですが、念のため並べ直します。同じ距離程は並びの順のまま (あとの指定が勝つ) にします。
            Array.Sort(order, (a, b) =>
            {
                int compare = locations[a].CompareTo(locations[b]);
                return compare != 0 ? compare : a.CompareTo(b);
            });

            Locations = count == 0 ? NoLocations : new double[count];
            Models = count == 0 ? NoModels : new int[count];
            int total = Math.Max(0, modelCount);
            for (int i = 0; i < count; i++)
            {
                Locations[i] = locations[order[i]];
                int model = models[order[i]];
                Models[i] = model >= 0 && model < total ? model : -1;
            }

            Luminances = total == 0 ? NoLuminances : new float[total];
            for (int i = 0; i < total; i++) Luminances[i] = float.NaN;
            Reset();
        }

        /// <summary>背景の変わり目を持たない状態 (読み込む前と同じ) にします。</summary>
        public void Clear() => SetChanges(null, null, 0);

        /// <summary>背景 model の平均の明るさ (0〜1) を入れます。分からなければ NaN にします。</summary>
        public void SetLuminance(int model, float luminance)
        {
            if (model < 0 || model >= Luminances.Length) return;
            Luminances[model] = float.IsNaN(luminance) ? float.NaN : Saturate(luminance);
        }

        /// <summary>背景 model の平均の明るさです。分からなければ NaN です。</summary>
        public float LuminanceOf(int model) => model >= 0 && model < Luminances.Length ? Luminances[model] : float.NaN;

        /// <summary>真っ黒な背景の数です。</summary>
        public int DarkModelCount
        {
            get
            {
                int count = 0;
                for (int i = 0; i < Luminances.Length; i++)
                {
                    if (IsDark(Luminances[i])) count++;
                }
                return count;
            }
        }

        /// <summary>変わり目 index の距離程 [m] です。</summary>
        public double ChangeLocation(int index) => index >= 0 && index < Locations.Length ? Locations[index] : double.NaN;

        /// <summary>変わり目 index から使う背景の番号です。</summary>
        public int ChangeModel(int index) => index >= 0 && index < Models.Length ? Models[index] : -1;

        /// <summary>
        /// 距離程 location [m] で使う背景の番号です。その所より手前の変わり目のうち、いちばん後ろのもの (同じ距離程なら後に書いたもの) です。
        /// 最初の変わり目より手前と、距離程が分からないときは −1 です。確保しません。
        /// </summary>
        public int ModelAt(double location)
        {
            if (double.IsNaN(location)) return -1;
            int low = 0;
            int high = Locations.Length - 1;
            int found = -1;
            while (low <= high)
            {
                int middle = low + (high - low) / 2;
                if (Locations[middle] <= location)
                {
                    found = middle;
                    low = middle + 1;
                }
                else
                {
                    high = middle - 1;
                }
            }
            return found < 0 ? -1 : Models[found];
        }

        /// <summary>読み込み直後と同じ判定 (地下とみなさない) に戻します。背景の表と明るさはそのままです。</summary>
        public void Reset()
        {
            Underground = false;
            CurrentModel = -1;
            CurrentLuminance = float.NaN;
            Day = 0;
        }

        /// <summary>
        /// 自列車の距離程 location [m] と昼の度合い day (0〜1。時刻と路線の光から求めたもの) で判定を進めます。地下とみなすかが変わったら真を返します。
        /// 使う背景が真っ黒で昼なら地下とみなし、背景が変わるか夜になったらやめます。背景の明るさが分からない所では使いません。確保しません。
        /// </summary>
        public bool Update(double location, float day)
        {
            bool before = Underground;
            int model = ModelAt(location);
            float luminance = LuminanceOf(model);
            CurrentModel = model;
            CurrentLuminance = luminance;
            Day = float.IsNaN(day) ? 0 : Saturate(day);

            if (!IsDark(luminance)) Underground = false;
            else if (Underground) Underground = Day >= DayLeave;
            else Underground = Day >= DayEnter;
            return Underground != before;
        }

        /// <summary>真っ黒な背景とみなす明るさかどうかです。NaN (分からない) は偽です。</summary>
        public static bool IsDark(float luminance) => luminance < DarkLuminance;

        /// <summary>色 (0〜1、画面の値) の明るさです (Rec. 709 の重み)。</summary>
        public static float Luminance(Vector3 color) => 0.2126f * color.X + 0.7152f * color.Y + 0.0722f * color.Z;

        /// <summary>
        /// 詰めて並べた B、G、R、A (1 画素 4 バイト、width × height 画素) の平均の色 (0〜1) です。アルファは見ません。
        /// 画素が無ければ NaN の色を返します。
        /// </summary>
        public static Vector3 MeanColor(byte[] bgra, int width, int height)
        {
            long count = width <= 0 || height <= 0 ? 0 : (long)width * height;
            if (bgra is null || count == 0 || bgra.Length < count * 4) return new Vector3(float.NaN);
            long blue = 0, green = 0, red = 0;
            for (long i = 0; i < count; i++)
            {
                long at = i * 4;
                blue += bgra[at];
                green += bgra[at + 1];
                red += bgra[at + 2];
            }
            double scale = 1.0 / (255.0 * count);
            return new Vector3((float)(red * scale), (float)(green * scale), (float)(blue * scale));
        }

        /// <summary>
        /// 背景の 1 つの材質の明るさです。テクスチャがあればその平均の色をそのまま使います (BVE が背景を照らすかどうかが分からないので、
        /// 材質の色で暗くはしません。暗いと取り違えないためです)。テクスチャが無ければ、拡散色と自己発光の色を足したもの (1 まで) です。
        /// </summary>
        public static float MaterialLuminance(bool hasTexture, Vector3 textureMean, Vector3 diffuse, Vector3 emissive)
        {
            Vector3 color = hasTexture ? textureMean : Vector3.Clamp(diffuse + emissive, Vector3.Zero, Vector3.One);
            return Saturate(Luminance(color));
        }

        private static float Saturate(float value) => value < 0 ? 0 : value > 1 ? 1 : value;
    }
}
