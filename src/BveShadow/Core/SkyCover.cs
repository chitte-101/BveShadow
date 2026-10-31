using System;
using System.Numerics;

namespace BveShadow.Core
{
    /// <summary>
    /// 上から見た覆い (自列車の上に物があるか) で、長く覆われた所を地下とみなす判定の、D3D に依存しない部分です。
    ///
    /// SunProbe は太陽の向きで影マップを引くので、太陽の向きが悪いと判定を外します。路線の光が真横を向いている路線
    /// (三田線のように Light.Direction が水平で Diffuse が 0 のもの) や、太陽が低いときは、光がトンネルの軸に沿って抜け、
    /// トンネルの中でも「日が当たっている」と出ます。そこで、太陽の向きによらない手がかりとして、真上から見下ろした
    /// 小さな高さの地図 (影の元だけを描いた深度) を 8 フレームに 1 回作り、運転台のまわりと線路の前後の点の上に物があるかを数えます。
    /// 点が全部覆われたまま進んだ所 (トンネル) は、太陽の向きによらず地下とみなします。
    /// 駅の屋根や短い高架下は、覆われていても前後の近くに切れ目があるので、今までの判定のままです。
    /// </summary>
    public static class SkyCover
    {
        /// <summary>上から見た地図の解像度 [px] です。</summary>
        public const int MapResolution = 128;

        /// <summary>上から見た地図が覆う範囲の半幅 [m] です (運転台を中心に 160 m 四方)。</summary>
        public const float MapHalfExtent = 80f;

        /// <summary>上から見た地図を作り直す間隔 [フレーム] です。</summary>
        public const int RefreshInterval = 8;

        /// <summary>地図の中心から運転台がこれ以上離れたら、間隔を待たずに作り直します [m]。フレーム毎秒が低いときに点が地図の外へ出ないようにします。</summary>
        public const float RefreshDistance = 6f;

        /// <summary>運転台の目の高さより、これより上にある物を覆いとみなします [m]。架線や車両の屋根を数えないためです。</summary>
        public const float ClearanceAboveCab = 1.5f;

        /// <summary>運転台の目の高さから測って、これより上にしかない物は覆いとみなしません [m]。空や雲の板、高い建物の屋上を数えないためです。</summary>
        public const float CoverReach = 40f;

        /// <summary>地図の深度の上端を、覆いの下限 (目の高さ + ClearanceAboveCab) からこれだけ上に置きます [m]。CoverReach より上の物を見分けるための余白です。</summary>
        public const float MapTopMargin = 48f;

        /// <summary>地図の深度の下端を、覆いの下限からこれだけ下に置きます [m]。下り勾配で前方の線路が低くなっても点の高さが地図に入るようにします。</summary>
        public const float MapBottomMargin = 10f;

        /// <summary>地図の深度 0〜1 が表す長さ [m] です。</summary>
        public const float MapDepthRange = MapTopMargin + MapBottomMargin;

        /// <summary>
        /// 地図に描く物の大きさの上限 (包み球の半径 [m]) です。これより大きい物は、空や雲の板とみなして描きません。
        /// トンネルや駅の天井は、ふつう 1 つのモデルがこれより小さいです。
        /// </summary>
        public const float MaxCasterRadius = 400f;

        /// <summary>覆いを調べる点の数です。シェーダーの定数と合わせます。</summary>
        public const int TapCount = 16;

        /// <summary>覆いの割合を出すのに要る、地図の中の点の数です。これより少なければ覆いは 0 (分からない) です。</summary>
        public const int MinTaps = 8;

        /// <summary>運転台の左右に置く点の、線路の中心からの距離 [m] です。</summary>
        public const float CabLateral = 1.2f;

        /// <summary>運転台の前に、線路に沿って置く点の距離 [m] です。</summary>
        private static readonly float[] AheadDistances = { 8f, 16f, 24f, 32f, 40f, 48f, 56f, 64f, 72f };

        /// <summary>運転台の後ろに、線路に沿って置く点の距離 [m] です。</summary>
        private static readonly float[] BehindDistances = { 12f, 24f, 36f, 48f };

        /// <summary>線路の点が運転台からこれ以上離れていたら、線路に沿った点を使いません [m] (外から見る視点など)。</summary>
        private const float MaxTrackDistance = 30f;

        /// <summary>
        /// 運転台の目の位置 (地面に固定した座標系) を中心に、真上から見下ろす地図の範囲を作ります。
        /// 深度 0 が目の高さ + ClearanceAboveCab + MapTopMargin、1 が目の高さ + ClearanceAboveCab − MapBottomMargin です。
        /// </summary>
        public static CascadeFit FitMap(Vector3 cab, Matrix4x4 stableFromCamera)
            => ShadowMath.FitTopDown(cab, MapHalfExtent, cab.Y + ClearanceAboveCab + MapTopMargin, MapDepthRange, MapResolution, stableFromCamera);

        /// <summary>地図の中心 (運転台の位置) から、いまの運転台がどれだけ離れたか [m] (水平) です。</summary>
        public static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            float x = a.X - b.X, z = a.Z - b.Z;
            return (float)Math.Sqrt(x * x + z * z);
        }

        /// <summary>
        /// 覆いを調べる点を、上から見た地図の座標にして taps に書き、地図の中にある点の数を返します。確保しません。
        /// 点は運転台の上と左右 (3 点)、線路に沿って前 9 点 (8〜72 m)、後ろ 4 点 (12〜48 m) です。
        /// それぞれの点で、その場所の線路の高さに合わせた「覆いの下限」(目の高さ + ClearanceAboveCab、勾配の分だけ上下します) より上、
        /// 目の高さから CoverReach までに物があれば覆われているとみなします (判定は SunProbe.hlsl)。
        /// taps[i] は xy が地図の座標、z が覆いの下限の深度、w が覆いの上限 (CoverReach) の深度です。地図の外か線路が無い点は x = −1 です。
        /// </summary>
        /// <param name="track">線路の点 (地面に固定した座標系、レールの 2 m 上、ブロックの順) です。</param>
        /// <param name="trackCount">track のうち使う数です。</param>
        /// <param name="cab">運転台の目の位置 (地面に固定した座標系) です。</param>
        /// <param name="forward">カメラの前方 (地面に固定した座標系) です。線路のどちら向きを前とするかを決めます。</param>
        /// <param name="map">上から見た地図の範囲です (描いたときのもの)。</param>
        /// <param name="taps">結果を書く配列です (TapCount 個以上)。</param>
        public static int BuildTaps(Vector3[] track, int trackCount, Vector3 cab, Vector3 forward, in CascadeFit map, Vector4[] taps)
        {
            int slot = 0;
            int valid = 0;
            bool hasTrack = FindOnTrack(track, trackCount, cab, forward, out int segment, out Vector3 onTrack, out int direction, out Vector3 tangent);

            // 運転台の上と、その左右です。線路の向きが分からなければ、カメラの前方で左右を決めます。
            Vector3 along = hasTrack ? tangent : forward;
            along.Y = 0;
            along = along.LengthSquared() > 1e-8f ? Vector3.Normalize(along) : Vector3.UnitZ;
            var right = new Vector3(along.Z, 0, -along.X);
            float floor = cab.Y + ClearanceAboveCab;
            valid += WriteTap(taps, slot++, new Vector3(cab.X, floor, cab.Z), in map);
            valid += WriteTap(taps, slot++, new Vector3(cab.X + right.X * CabLateral, floor, cab.Z + right.Z * CabLateral), in map);
            valid += WriteTap(taps, slot++, new Vector3(cab.X - right.X * CabLateral, floor, cab.Z - right.Z * CabLateral), in map);

            // 線路に沿った前と後ろの点です。覆いの下限は、運転台の位置からの線路の高さの差だけ上下させます (勾配)。
            for (int i = 0; i < AheadDistances.Length; i++)
            {
                if (hasTrack && Walk(track, trackCount, segment, onTrack, direction, AheadDistances[i], out Vector3 p))
                    valid += WriteTap(taps, slot, new Vector3(p.X, floor + (p.Y - onTrack.Y), p.Z), in map);
                else
                    taps[slot] = Unused;
                slot++;
            }
            for (int i = 0; i < BehindDistances.Length; i++)
            {
                if (hasTrack && Walk(track, trackCount, segment, onTrack, -direction, BehindDistances[i], out Vector3 p))
                    valid += WriteTap(taps, slot, new Vector3(p.X, floor + (p.Y - onTrack.Y), p.Z), in map);
                else
                    taps[slot] = Unused;
                slot++;
            }
            for (; slot < taps.Length; slot++) taps[slot] = Unused;
            return valid;
        }

        /// <summary>使わない点です。</summary>
        public static readonly Vector4 Unused = new Vector4(-1, -1, 0, 0);

        /// <summary>覆いの下限の点を地図の座標に移して書きます。地図の端の 1 画素より内側なら 1、外なら 0 (使わない点) を返します。</summary>
        private static int WriteTap(Vector4[] taps, int slot, Vector3 floorPoint, in CascadeFit map)
        {
            Vector3 clip = Vector3.Transform(floorPoint, map.StableToClip);
            float edge = 1 - 2f / MapResolution;
            if (!(Math.Abs(clip.X) < edge && Math.Abs(clip.Y) < edge))
            {
                taps[slot] = Unused;
                return 0;
            }
            // 覆いの上限 (目の高さから CoverReach) の深度です。地図の上端で頭打ちにした物 (深度 0) は数えません。
            float reach = (CoverReach - ClearanceAboveCab) / Math.Max(map.DepthRange, 1e-3f);
            float top = Math.Max(clip.Z - reach, 1e-4f);
            taps[slot] = new Vector4(0.5f + 0.5f * clip.X, 0.5f - 0.5f * clip.Y, clip.Z, top);
            return 1;
        }

        /// <summary>
        /// 運転台にいちばん近い線路の上の点を探します。線路の点が 2 つ未満か、運転台から MaxTrackDistance より離れていれば偽です。
        /// direction は、カメラの前方へ進むときの点の番号の向き (+1 か −1)、tangent はその向きの線路の向きです。
        /// </summary>
        private static bool FindOnTrack(Vector3[] track, int count, Vector3 cab, Vector3 forward,
            out int segment, out Vector3 onTrack, out int direction, out Vector3 tangent)
        {
            segment = -1;
            onTrack = default;
            direction = 1;
            tangent = default;
            if (track is null || count < 2) return false;

            float best = float.MaxValue;
            for (int i = 0; i + 1 < count; i++)
            {
                Vector3 a = track[i];
                Vector3 ab = track[i + 1] - a;
                float lengthSquared = ab.LengthSquared();
                float t = lengthSquared > 1e-8f ? Vector3.Dot(cab - a, ab) / lengthSquared : 0;
                t = t < 0 ? 0 : t > 1 ? 1 : t;
                Vector3 q = a + ab * t;
                float d = Vector3.DistanceSquared(cab, q);
                if (d < best)
                {
                    best = d;
                    segment = i;
                    onTrack = q;
                }
            }
            if (segment < 0 || best > MaxTrackDistance * MaxTrackDistance) return false;

            Vector3 dir = track[segment + 1] - track[segment];
            direction = Vector3.Dot(dir, forward) >= 0 ? 1 : -1;
            tangent = dir * direction;
            return true;
        }

        /// <summary>線路の上の点 start (segment 番目の区間の中) から、点の番号の向き direction へ線路に沿って distance [m] 進んだ点を求めます。線路が尽きれば偽です。</summary>
        private static bool Walk(Vector3[] track, int count, int segment, Vector3 start, int direction, float distance, out Vector3 point)
        {
            Vector3 current = start;
            int index = direction > 0 ? segment + 1 : segment;
            float remaining = distance;
            while (index >= 0 && index < count)
            {
                Vector3 next = track[index];
                float length = Vector3.Distance(current, next);
                if (length >= remaining)
                {
                    point = length > 1e-6f ? current + (next - current) * (remaining / length) : next;
                    return true;
                }
                remaining -= length;
                current = next;
                index += direction;
            }
            point = default;
            return false;
        }
    }

    /// <summary>
    /// 上から見た覆いの割合 (SunProbe の a を読み戻した値) から、地下とみなすかを決めます。ためを持たせ、確保しません。
    ///
    /// - 点がほぼ全部 (FullCover 以上) 覆われたまま ForceDistance 進んだら、地下とみなします。止まっている間は進んだ距離が増えないので、
    ///   長い駅の屋根の下で停車しても、そのために地下とはみなしません。
    /// - 読み込み直後とジャンプの直後だけは、ほぼ全部覆われた読み戻しが 2 回続けば、すぐに地下とみなします。地下駅から始まるシナリオのためです。
    /// - 地下とみなしたあとは、覆われた割合が ReleaseCover を下回るまで続けます (出口の 45 m ほど手前で外れます)。
    /// </summary>
    public sealed class SkyCoverJudge
    {
        /// <summary>ほぼ全部覆われているとみなす割合です (16 点のうち 1 点までの抜けを許します)。</summary>
        public const float FullCover = 0.93f;

        /// <summary>地下とみなすのをやめる割合です。</summary>
        public const float ReleaseCover = 0.8f;

        /// <summary>ほぼ全部覆われたまま、これだけ進んだら地下とみなします [m]。</summary>
        public const double ForceDistance = 40;

        /// <summary>読み戻しの間にこれより大きく動いたら、ジャンプとみなします [m]。</summary>
        public const double JumpDistance = 100;

        /// <summary>地下とみなしているかどうかです。</summary>
        public bool Underground { get; private set; }

        /// <summary>直前に受け取った覆いの割合です。</summary>
        public float Covered { get; private set; }

        /// <summary>ほぼ全部覆われたまま進んだ距離 [m] です。</summary>
        public double CoveredDistance { get; private set; }

        private double LastLocation = double.NaN;
        private bool Fresh = true;
        private int FreshHits;

        /// <summary>読み込み直後と同じ状態に戻します (地下とみなさず、次に 2 回続けてほぼ全部覆われていればすぐに地下とみなします)。</summary>
        public void Reset()
        {
            Underground = false;
            Covered = 0;
            CoveredDistance = 0;
            LastLocation = double.NaN;
            Fresh = true;
            FreshHits = 0;
        }

        /// <summary>
        /// 新しく読み戻した覆いの割合 covered と、そのときの自列車の距離程 location [m] で判定を進めます。地下とみなすかが変わったら真を返します。
        /// </summary>
        public bool Update(float covered, double location)
        {
            bool before = Underground;
            Covered = float.IsNaN(covered) ? 0 : covered < 0 ? 0 : covered > 1 ? 1 : covered;

            double moved = 0;
            if (!double.IsNaN(location))
            {
                if (!double.IsNaN(LastLocation))
                {
                    moved = Math.Abs(location - LastLocation);
                    if (moved > JumpDistance)
                    {
                        // 跳んだ先では、前の場所の覆いを持ち越しません。
                        Underground = false;
                        CoveredDistance = 0;
                        Fresh = true;
                        FreshHits = 0;
                        moved = 0;
                    }
                }
                LastLocation = location;
            }

            bool full = Covered >= FullCover;
            if (Underground)
            {
                if (Covered < ReleaseCover)
                {
                    Underground = false;
                    CoveredDistance = 0;
                }
            }
            else if (full)
            {
                CoveredDistance += moved;
                if (Fresh) FreshHits++;
                if (CoveredDistance >= ForceDistance || Fresh && FreshHits >= 2) Underground = true;
            }
            else
            {
                CoveredDistance = 0;
            }
            if (!full || Underground)
            {
                Fresh = false;
                FreshHits = 0;
            }
            return Underground != before;
        }
    }
}
