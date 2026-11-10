using System;
using System.Collections.Generic;

using SlimDX;
using SlimDX.Direct3D9;

using BveTypes.ClassWrappers;

using BveShadow.Core;

using NVector3 = System.Numerics.Vector3;

namespace BveShadow.Rendering
{
    /// <summary>
    /// 背景の暗さ (地下の手がかり) の部分です。
    /// - シナリオを読み込んだあとの最初のフレームに、背景の変わり目 (Background.Change) と背景のモデルを受け取り、
    ///   モデルごとに材質のテクスチャから平均の明るさを 1 回だけ求めます (毎フレームの読み戻しはしません)。
    /// - 毎フレーム、自列車の位置で使う背景と昼の度合いから、地下とみなすか (BackgroundCue) を決め、SunProbe に渡します。
    ///   上から見た覆い (SkyCover) で地下とみなすときと同じく、SunProbe は前の値から少しずつ地下へ寄せます。
    /// 毎フレームの経路は確保しません。
    /// </summary>
    internal sealed partial class ShadowRenderer
    {
        /// <summary>背景の変わり目と、背景ごとの平均の明るさと、地下とみなす判定です。</summary>
        private readonly BackgroundCue Backgrounds = new BackgroundCue();

        /// <summary>背景ごとの材質 (読み込んだときのもの)、名前、明るさを求め直すかどうか (テクスチャがまだ無かった) です。</summary>
        private MaterialInfo[][] BackgroundMaterials = new MaterialInfo[0][];
        private string[] BackgroundNames = new string[0];
        private bool[] BackgroundPending = new bool[0];
        private int[] BackgroundRetries = new int[0];

        /// <summary>明るさを求め直すまでのフレーム数です。</summary>
        private int BackgroundRetryWait;

        /// <summary>テクスチャがまだ無かった背景の明るさを、これだけのフレームごとに求め直します。</summary>
        private const int BackgroundRetryInterval = 120;

        /// <summary>テクスチャがまだ無かった背景の明るさを、求め直す回数の上限です (テクスチャの無い材質で、ずっと続けないためです)。</summary>
        private const int BackgroundRetryLimit = 15;

        /// <summary>テクスチャの平均の色を求めるときに、D3DX で縮める大きさの上限 [px] です。</summary>
        private const int BackgroundSampleSize = 64;

        /// <summary>
        /// 自列車のブロックに BVE が付けたままの光 (時刻・天候・暗いトンネルの扱いを当てる前の、向きと色) です。ShadowExtension が描画の前に渡します。
        /// null なら装置の光のままです。時刻による変化の夜に、路線がもともと昼として作られているかを見るのに使います。
        /// </summary>
        public Light? RouteBaseLight { get; set; }

        /// <summary>自列車の位置の背景が真っ黒で昼なので、地下とみなしているかどうかです (調査用)。</summary>
        public bool BackgroundForcesUnderground => Backgrounds.Underground;

        /// <summary>
        /// 太陽のまぶしさに掛ける倍率です。真っ黒な背景で地下とみなしている間は、SunProbe の地上らしさ (少しずつ地下へ寄せた値) を掛けます。
        /// 天井の物が無いので、影マップでは太陽が遮られず、地下駅で白みやゴーストが出てしまうためです。それ以外は 1 (今までどおり) です。
        /// </summary>
        private float BackgroundGlareScale => Backgrounds.Underground ? ProbeAbove : 1f;

        /// <summary>
        /// 背景の変わり目を受け取り、背景ごとの平均の明るさを求めます。シナリオを読み込んだあとの最初のフレーム (と装置を作り直したあと) に、
        /// ShadowExtension が呼びます。locations は変わり目の距離程、models はそこから使う BVE の Model の実体 (分からなければ null)、
        /// structures はストラクチャーの名前とモデルの表です (背景の名前と材質を引きます)。
        /// </summary>
        public void SetBackgrounds(Device device, IList<double> locations, IList<object> models, IList<StructureModelNames> structures)
        {
            var sources = new List<object>();
            var indices = new List<int>();
            int count = locations is null || models is null ? 0 : Math.Min(locations.Count, models.Count);
            for (int i = 0; i < count; i++)
            {
                object source = models[i];
                int index = -1;
                if (!(source is null))
                {
                    for (int j = 0; j < sources.Count; j++)
                    {
                        if (ReferenceEquals(sources[j], source))
                        {
                            index = j;
                            break;
                        }
                    }
                    if (index < 0)
                    {
                        index = sources.Count;
                        sources.Add(source);
                    }
                }
                indices.Add(index);
            }

            Backgrounds.SetChanges(locations, indices, sources.Count);
            BackgroundMaterials = new MaterialInfo[sources.Count][];
            BackgroundNames = new string[sources.Count];
            BackgroundPending = new bool[sources.Count];
            BackgroundRetries = new int[sources.Count];
            BackgroundRetryWait = BackgroundRetryInterval;
            for (int i = 0; i < sources.Count; i++)
            {
                Model model = null;
                string name = null;
                if (structures != null)
                {
                    foreach (StructureModelNames names in structures)
                    {
                        if (!ReferenceEquals(names.Source, sources[i])) continue;
                        model = names.Model;
                        if (names.Keys.Count > 0) name = names.Keys[0];
                        break;
                    }
                }
                try
                {
                    if (model is null) model = Model.FromSource(sources[i]);
                    BackgroundMaterials[i] = model.Materials;
                }
                catch (Exception)
                {
                    BackgroundMaterials[i] = null;
                }
                BackgroundNames[i] = name ?? $"背景 {i + 1}";
                MeasureBackground(device, i);
            }

            if (count == 0) return;
            var text = new System.Text.StringBuilder();
            text.Append($"背景の変わり目 {count} 件、背景 {sources.Count} 種");
            int dark = Backgrounds.DarkModelCount;
            if (dark == 0)
            {
                text.Append("。真っ黒な背景は無いので、背景の暗さは地下の手がかりに使いません。");
            }
            else
            {
                text.Append($"のうち、真っ黒な背景 (平均の明るさ {BackgroundCue.DarkLuminance:0.##} 未満) が {dark} 種あります。昼にこの背景を使う所は地下とみなします:");
                for (int i = 0; i < sources.Count; i++)
                {
                    if (!BackgroundCue.IsDark(Backgrounds.LuminanceOf(i))) continue;
                    text.Append($" {BackgroundNames[i]} (平均 {Backgrounds.LuminanceOf(i):0.000}、");
                    int shown = 0;
                    for (int c = 0; c < Backgrounds.ChangeCount; c++)
                    {
                        if (Backgrounds.ChangeModel(c) != i) continue;
                        if (shown == 5)
                        {
                            text.Append(" ほか");
                            break;
                        }
                        text.Append(shown == 0 ? string.Empty : "・");
                        text.Append($"{Backgrounds.ChangeLocation(c):0} m");
                        shown++;
                    }
                    text.Append(" から)");
                }
            }
            Log.Write(text.ToString());
        }

        /// <summary>背景の表を捨てます。シナリオを閉じたときに呼びます。</summary>
        public void ClearBackgrounds()
        {
            Backgrounds.Clear();
            BackgroundMaterials = new MaterialInfo[0][];
            BackgroundNames = new string[0];
            BackgroundPending = new bool[0];
            BackgroundRetries = new int[0];
        }

        /// <summary>
        /// 自列車の位置の背景と昼の度合いから、地下とみなすかを決め直します。毎フレーム、SunProbe を描く前に呼びます。確保しません
        /// (テクスチャがまだ無かった背景の明るさを、間を空けて求め直すときだけ確保します)。
        /// 昼の度合いは、運転台の明暗と同じく、太陽の高さ・路線の光の明るさ・時刻による変化の太陽の強さを掛けたものです。
        /// 時刻による変化を使うときは、路線がもともと付けた光 (<see cref="RouteBaseLight"/>) の昼の度合いと比べて、大きいほうを使います。
        /// </summary>
        private void UpdateBackgroundCue(Device device, SceneState scene)
        {
            if (Backgrounds.ChangeCount == 0) return;
            int current = Backgrounds.ModelAt(TraceLocation);
            if (current >= 0 && current < BackgroundPending.Length && BackgroundPending[current] && --BackgroundRetryWait <= 0)
            {
                BackgroundRetryWait = BackgroundRetryInterval;
                bool wasDark = BackgroundCue.IsDark(Backgrounds.LuminanceOf(current));
                MeasureBackground(device, current);
                float luminance = Backgrounds.LuminanceOf(current);
                if (BackgroundCue.IsDark(luminance) != wasDark)
                    Log.Write($"背景の暗さ: 背景「{BackgroundName(current)}」の明るさを求め直しました (平均の明るさ {luminance:0.000}、{(wasDark ? "真っ黒ではありません" : "真っ黒です")})。");
            }

            bool cycle = DayCycleActive && !double.IsNaN(LastSunElevation);
            float day = DaylightFactor(scene) * (1 - SceneNightFactor) * (cycle ? DayLight.SunPower(LastSunElevation) : 1f);
            if (cycle)
            {
                // 時刻による変化では、路線がもともと昼として作られているかも見ます (BackgroundCue.DayFactor)。日没後と太陽が低いときは、
                // SunProbe が影マップの判定を使わないので、天井の物が無い地下を見分けられるのは背景の暗さだけです。
                // BVE が付けたままの光が渡されていなければ、装置の光は BVE のままなので、それで求めます。
                float routeDay = DaylightFactor(scene) * (1 - SceneNightFactor);
                if (RouteBaseLight.HasValue)
                {
                    Light route = RouteBaseLight.Value;
                    routeDay = DaylightFactor(new NVector3(route.Direction.X, route.Direction.Y, route.Direction.Z))
                        * (1 - NightFactor(new NVector3(route.Diffuse.Red + route.Ambient.Red, route.Diffuse.Green + route.Ambient.Green, route.Diffuse.Blue + route.Ambient.Blue)));
                }
                day = BackgroundCue.DayFactor(day, true, routeDay);
            }
            if (Backgrounds.Update(TraceLocation, day))
            {
                Log.Write(Backgrounds.Underground
                    ? $"背景の暗さ: {TraceLocation:0} m で真っ黒な背景「{BackgroundName(Backgrounds.CurrentModel)}」を使う昼の所に入ったので、地下とみなします (平均の明るさ {Backgrounds.CurrentLuminance:0.000}、昼の度合い {Backgrounds.Day:0.00})。"
                    : $"背景の暗さ: {TraceLocation:0} m で地下とみなすのをやめます ({(BackgroundCue.IsDark(Backgrounds.CurrentLuminance) ? $"夜になりました。昼の度合い {Backgrounds.Day:0.00}" : $"背景が「{BackgroundName(Backgrounds.CurrentModel)}」に変わりました")})。");
            }
        }

        private string BackgroundName(int model) => model >= 0 && model < BackgroundNames.Length ? BackgroundNames[model] : "なし";

        /// <summary>
        /// 背景 index の平均の明るさを求めます。材質ごとの明るさのうち、いちばん明るいものです (どの材質も暗いときだけ真っ黒とみなします)。
        /// 読めないテクスチャがあれば、分からない (NaN) にして使いません。テクスチャがまだ無い材質があれば、あとで求め直します。
        /// </summary>
        private void MeasureBackground(Device device, int index)
        {
            MaterialInfo[] materials = index < BackgroundMaterials.Length ? BackgroundMaterials[index] : null;
            // 装置がまだ無ければ、あとで求め直します。
            bool pending = device is null;
            float brightest = float.NaN;
            bool unreadable = device is null || materials is null;
            if (!unreadable)
            {
                foreach (MaterialInfo material in materials)
                {
                    if (material is null) continue;
                    Material m;
                    Texture texture;
                    try
                    {
                        m = MaterialOverrides.Base(material);
                        texture = material.Texture;
                    }
                    catch (Exception)
                    {
                        unreadable = true;
                        break;
                    }
                    // マテリアルのアルファが 0 の面は、BVE が描いても何も映りません。
                    if (m.Diffuse.Alpha < SubsetInfo.InvisibleAlpha) continue;

                    float value;
                    if (texture is null || texture.Disposed)
                    {
                        // テクスチャの無い材質か、BVE がまだ読み込んでいないテクスチャです。あとでもう一度見ます。
                        pending = true;
                        value = BackgroundCue.MaterialLuminance(false, NVector3.One,
                            new NVector3(m.Diffuse.Red, m.Diffuse.Green, m.Diffuse.Blue), new NVector3(m.Emissive.Red, m.Emissive.Green, m.Emissive.Blue));
                    }
                    else if (TryTextureMean(device, texture, out NVector3 mean))
                    {
                        value = BackgroundCue.MaterialLuminance(true, mean, NVector3.One, NVector3.Zero);
                    }
                    else
                    {
                        unreadable = true;
                        break;
                    }
                    brightest = float.IsNaN(brightest) ? value : Math.Max(brightest, value);
                }
            }

            Backgrounds.SetLuminance(index, unreadable ? float.NaN : brightest);
            if (index < BackgroundPending.Length)
            {
                BackgroundRetries[index]++;
                BackgroundPending[index] = pending && (device is null || !unreadable) && BackgroundRetries[index] <= BackgroundRetryLimit;
            }
        }

        /// <summary>
        /// テクスチャの平均の色です。原寸の絵を D3DX で小さな A8R8G8B8 の絵 (64 px まで) に縮めて読み、画素を平均します (DXT も読めます)。
        /// 三角形のフィルターは元の画素をみな同じ重みで混ぜるので、縮めても平均の色は変わりません。読めなければ偽です。
        /// </summary>
        private static bool TryTextureMean(Device device, Texture texture, out NVector3 mean)
        {
            mean = NVector3.One;
            try
            {
                SurfaceDescription top = texture.GetLevelDescription(0);
                int width = Math.Max(1, Math.Min(BackgroundSampleSize, top.Width));
                int height = Math.Max(1, Math.Min(BackgroundSampleSize, top.Height));
                var pixels = new byte[width * height * 4];
                using (Surface source = texture.GetSurfaceLevel(0))
                using (Surface sample = Surface.CreateOffscreenPlain(device, width, height, Format.A8R8G8B8, Pool.SystemMemory))
                {
                    Surface.FromSurface(sample, source, Filter.Triangle, 0);
                    DataRectangle locked = sample.LockRectangle(LockFlags.ReadOnly);
                    try
                    {
                        for (int y = 0; y < height; y++)
                        {
                            locked.Data.Position = (long)y * locked.Pitch;
                            locked.Data.Read(pixels, y * width * 4, width * 4);
                        }
                    }
                    finally
                    {
                        sample.UnlockRectangle();
                    }
                }
                mean = BackgroundCue.MeanColor(pixels, width, height);
                return !float.IsNaN(mean.X);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>調査データ (scene.txt) に書く、背景の暗さの様子です。</summary>
        private string DescribeBackgroundCue()
        {
            var text = new System.Text.StringBuilder();
            text.Append("背景の暗さ (地下の手がかり): ");
            if (Backgrounds.ChangeCount == 0)
            {
                text.Append("背景の変わり目がありません (使いません)");
                return text.ToString();
            }
            text.Append($"背景の変わり目 {Backgrounds.ChangeCount} 件、背景 {Backgrounds.ModelCount} 種 (真っ黒 {Backgrounds.DarkModelCount} 種)");
            int current = Backgrounds.CurrentModel;
            if (current < 0)
            {
                text.Append("、いまの所は最初の変わり目より手前です");
            }
            else
            {
                float luminance = Backgrounds.LuminanceOf(current);
                text.Append($"、いまの背景「{BackgroundName(current)}」の平均の明るさ {(float.IsNaN(luminance) ? "不明" : luminance.ToString("0.000"))}");
                if (current < BackgroundPending.Length && BackgroundPending[current]) text.Append(" (テクスチャの無い材質があり、求め直します)");
            }
            text.Append($"、昼の度合い {Backgrounds.Day:0.00} → 地下とみなす {(Backgrounds.Underground ? "はい" : "いいえ")}");
            return text.ToString();
        }
    }
}
