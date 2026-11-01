using System;
using System.Numerics;

namespace BveShadow.Core.Vehicles
{
    /// <summary>
    /// 描く側へ渡す、にじみ (急行灯・標識灯・尾灯) の 1 灯です (車両の仕様 10.2)。位置と向きは車両の座標 (End の端から見た座標) で、
    /// カメラの座標へは VehicleSpace.GlowPosition と GlowAxis で直します。
    /// </summary>
    public struct VehicleGlow
    {
        /// <summary>計画の Lamps の番号です。</summary>
        public int Lamp;

        public LampType Type;
        public LampEnd End;

        /// <summary>灯の位置 (車両の座標) です。</summary>
        public Vector3 Position;

        /// <summary>にじみの向き (車両の座標の単位ベクトル。その端から外向きが +z) です。</summary>
        public Vector3 Direction;

        /// <summary>
        /// 色 × 明るさ (#AARRGGBB の AA × Intensity) です。利用者の LocalLightIntensity と、夜とトンネルの度合い・adapt は描く側で掛けます (車両の仕様 7.3)。
        /// </summary>
        public Vector3 Color;

        /// <summary>光が 0 になる距離と、明るさが半分になる距離 [m] です (シェーダーの点光源と同じ意味)。</summary>
        public float Range;
        public float HalfDistance;

        /// <summary>向きの項です。</summary>
        public GlowCone Cone;
    }

    /// <summary>
    /// 車両の灯火を描くための、そのフレームの値です (車両の仕様 7.1 の Renderer.Vehicle)。<see cref="VehicleLightOutputBuilder"/> が毎フレーム詰め、
    /// 描く側 (LocalLights) は VehicleSpace でカメラの座標へ直して使います。値の型で、にじみの配列はシナリオを開いたときに確保したものを指します。
    /// 前照灯の明るさの倍率 (HeadlightIntensity)、点け具合 (夜とトンネル、駅、adapt)、影の有無 (HeadlightShadow) は、今までどおり描く側で掛けます。
    /// </summary>
    public struct VehicleLightOutput
    {
        private static readonly VehicleGlow[] NoGlows = new VehicleGlow[0];

        /// <summary>車両の灯火の値かどうかです。偽 (<see cref="None"/>) なら、描く側は今までの式 (ini の 2 灯) のままにします。</summary>
        public bool Active;

        /// <summary>前照灯の状態です。</summary>
        public HeadlightMode Headlight;

        /// <summary>ハイビームかどうかです。</summary>
        public bool HighBeam => Headlight == HeadlightMode.High;

        /// <summary>点いている前照灯の灯の数 (まとめる前) です。</summary>
        public int HeadlightLamps;

        /// <summary>描く前照灯の数 (0〜2) です。0 なら前照灯は消えています (状態が Off か、点いている灯が無い)。</summary>
        public int HeadCount;

        /// <summary>前照灯が点いているかどうかです。</summary>
        public bool HeadlightLit => HeadCount > 0;

        /// <summary>描く 2 灯の位置 (車両の座標) と、2 灯目の重み (0〜1) です。</summary>
        public Vector3 HeadFirst;
        public Vector3 HeadSecond;
        public float HeadSecondWeight;

        /// <summary>点いている前照灯の重み付きの重心 (車両の座標) です。円すいの頂点として、物が照らされるかの判定に使います。</summary>
        public Vector3 HeadCenter;

        /// <summary>影マップを描くかどうか (Shadow = yes の灯が点いている) と、描く位置 (車両の座標) です。利用者の HeadlightShadow は描く側で見ます。</summary>
        public bool HeadShadow;
        public Vector3 ShadowCenter;

        /// <summary>今のビームの内側の半角 [度] (今の angle) と、光の縁の半角 [度] です。</summary>
        public float BeamAngle;
        public double BeamOuterAngle;

        /// <summary>cos(内側) と cos(外側) です。今の LocalLights.cs の inner・outer と同じ式で求めます。</summary>
        public float BeamInnerCos;
        public float BeamOuterCos;

        /// <summary>光が 0 になる距離、明るさが半分になる距離 [m]、群の明るさ (今の beamIntensity) です。</summary>
        public float BeamRange;
        public float BeamHalfDistance;
        public float BeamIntensity;

        /// <summary>光軸の下がり (VehicleSpace.BeamAxis に渡す) です。</summary>
        public float BeamDrop;

        /// <summary>前照灯の色 (sRGB の値) です。TS HUD・ini の色 > 車両の Color > ハロゲンの順に決めたものです (車両の仕様 7.4)。</summary>
        public Vector3 HeadColor;

        /// <summary>点いているにじみです。頭の <see cref="GlowCount"/> 個だけが今のフレームの値です。書き換えないでください。</summary>
        public VehicleGlow[] Glows;

        /// <summary>点いているにじみの数です。見えるかどうか (視野にかかるか) と、1 フレーム 4 灯までの選び方は描く側で決めます。</summary>
        public int GlowCount;

        /// <summary>灯ごとの点灯のビット列 (VehicleLightState.LitMask) です。</summary>
        public int LitMask;

        /// <summary>車両の灯火を使わない値です。描く側は今までの式のままにします。</summary>
        public static VehicleLightOutput None => new VehicleLightOutput { Glows = NoGlows };

        /// <summary>
        /// 今までの式 (ini の 2 灯) で詰めた前照灯の値です。車両の指定を使わないフレーム (<see cref="Active"/> が偽) に、描く側が
        /// 車両の灯火と同じ道筋で描くために使います。位置は車両の座標 (原点は VehicleOrigin.FromSettings) で、
        /// 1 灯目が (−HeadlightSpacing/2, HeadlightHeight, +0.3)、2 灯目が (+HeadlightSpacing/2, …)、間隔が 0.05 以下なら真ん中に 1 灯です。
        /// ビームの値と色は、今の LocalLights.cs が直接書いていた式 (float の計算も同じ) で求めるので、VehicleSpace で直すと今と同じ値になります。
        /// にじみはありません。確保しません。
        /// </summary>
        public static VehicleLightOutput FromSettings(ShadowSettings settings, bool highBeam)
        {
            settings = settings ?? ShadowSettings.Default;
            bool twoLamps = settings.HeadlightSpacing > 0.05f;
            float half = settings.HeadlightSpacing * 0.5f;
            float height = settings.HeadlightHeight;
            var center = new Vector3(0, height, 0.3f);

            // ハイビームはほぼ水平に遠くまで、狭く照らします。ロービーム (減光) は下へ向けて、
            // 前方 35 m ほどでレールに当たるようにし、手前を広めに照らします。
            float angle = highBeam ? settings.HeadlightAngle : settings.HeadlightAngle * 1.4f;
            return new VehicleLightOutput
            {
                Active = false,
                Headlight = highBeam ? HeadlightMode.High : HeadlightMode.Low,
                HeadlightLamps = twoLamps ? 2 : 1,
                HeadCount = twoLamps ? 2 : 1,
                HeadFirst = twoLamps ? new Vector3(-half, height, 0.3f) : center,
                HeadSecond = new Vector3(half, height, 0.3f),
                HeadSecondWeight = twoLamps ? 0.5f : 0f,
                HeadCenter = center,
                HeadShadow = true,
                ShadowCenter = center,
                BeamAngle = angle,
                BeamOuterAngle = Math.Min(85, angle * 2.4),
                BeamInnerCos = (float)Math.Cos(angle * Math.PI / 180),
                BeamOuterCos = (float)Math.Cos(Math.Min(85, angle * 2.4) * Math.PI / 180),
                BeamRange = highBeam ? settings.HeadlightRange : settings.HeadlightRange * 0.45f,
                BeamHalfDistance = highBeam ? 26f : 16f,
                BeamIntensity = highBeam ? 1f : 0.8f,
                BeamDrop = highBeam ? 0.006f : Math.Max(0.02f, (settings.HeadlightHeight - 0.5f) / 35f),
                // 前照灯の色です (HeadlightColor: ハロゲン・HID・LED、または色温度。auto はハロゲン)。
                HeadColor = ColorTemperature.LampColor(settings.HeadlightKelvin),
                Glows = NoGlows,
            };
        }
    }

    /// <summary>
    /// 計画 (VehicleLightPlan) と、毎フレームの状態 (VehicleLightState の LitMask と前照灯の状態) と設定から、<see cref="VehicleLightOutput"/> を詰めます。
    /// シナリオを開いたときに 1 回作ります。Update は確保しません。
    /// <list type="bullet">
    /// <item>前照灯は BeamPacker で 2 灯にまとめ、今のビーム (HighBeam・LowBeam) の値と色を添えます。ビームの値は今の LocalLights.cs と同じ式で求めます。</item>
    /// <item>色は、ini (TS HUD で選んだ値を含む) の HeadlightColor が auto でなければその色、auto なら車両の Color (書いていない灯はハロゲン) です。</item>
    /// <item>にじみは、点いていて、ini の VehicleLamps が真のものだけを入れます。後ろの端の灯は、編成の長さが分かり、
    /// <see cref="MaxRearTrainLength"/> 以下のときだけです (直線の近似が外れにくいため。車両の仕様 6.4、決めたこと D7)。</item>
    /// </list>
    /// </summary>
    public sealed class VehicleLightOutputBuilder
    {
        /// <summary>後ろの端の灯を描く編成の長さの上限 [m] (2 ブロック) です。</summary>
        public const float MaxRearTrainLength = 50f;

        /// <summary>ビームごとの、毎フレーム変わらない値です。</summary>
        private struct BeamValues
        {
            public BeamPlan Plan;
            public float InnerCos;
            public float OuterCos;
        }

        private readonly VehicleLightPlan plan;
        private readonly BeamPacker packer;
        private readonly BeamValues high;
        private readonly BeamValues low;
        private readonly VehicleGlow[] templates;
        private readonly VehicleGlow[] glows;
        private VehicleLightOutput output;

        private bool glowsReady;
        private int glowMask;
        private bool glowLamps;
        private float colorKelvin = float.NaN;
        private Vector3 kelvinColor;

        public VehicleLightOutputBuilder(VehicleLightPlan plan)
        {
            this.plan = plan ?? throw new ArgumentNullException(nameof(plan));
            LampPlan[] lamps = plan.Lamps ?? new LampPlan[0];
            packer = new BeamPacker(lamps);
            high = Values(plan.HighBeam);
            low = Values(plan.LowBeam);

            DrawsRearLamps = RearLampsDrawable(plan.Car);

            int glowCount = 0;
            foreach (LampPlan lamp in lamps)
            {
                if (lamp != null && lamp.Type != LampType.Headlight)
                {
                    glowCount++;
                    if (lamp.End != LampEnd.Rear || DrawsRearLamps) DrawableGlowCount++;
                }
                if (lamp != null && lamp.Type == LampType.Headlight && lamp.ColorWritten) HasWrittenHeadlightColor = true;
            }
            templates = new VehicleGlow[glowCount];
            glows = new VehicleGlow[glowCount];
            int g = 0;
            for (int i = 0; i < lamps.Length; i++)
            {
                LampPlan lamp = lamps[i];
                if (lamp is null || lamp.Type == LampType.Headlight) continue;
                Vector3 direction = lamp.Direction;
                float length = direction.Length();
                templates[g++] = new VehicleGlow
                {
                    Lamp = i,
                    Type = lamp.Type,
                    End = lamp.End,
                    Position = lamp.Position,
                    Direction = length > 1e-6f ? direction / length : Vector3.UnitZ,
                    Color = lamp.Color * (lamp.ColorGain * lamp.Intensity),
                    Range = lamp.Range,
                    HalfDistance = lamp.HalfDistance,
                    Cone = GlowCone.FromAngles(lamp.Angle, lamp.OuterAngle),
                };
            }
            output = VehicleLightOutput.None;
            output.Active = true;
            output.Glows = glows;
        }

        /// <summary>もとの計画です。</summary>
        public VehicleLightPlan Plan => plan;

        /// <summary>前照灯をまとめる部品です。</summary>
        public BeamPacker Beams => packer;

        /// <summary>計画の前照灯に、色を書いた灯があるかどうかです (HeadlightColor が auto でない利用者に、1 回だけ知らせるため)。</summary>
        public bool HasWrittenHeadlightColor { get; }

        /// <summary>後ろの端の灯 (End = Rear) を描くかどうかです。編成の長さが分かり、<see cref="MaxRearTrainLength"/> 以下のときだけ真です。</summary>
        public bool DrawsRearLamps { get; }

        /// <summary>
        /// 描くことのあるにじみの数です (前の端の灯と、<see cref="DrawsRearLamps"/> なら後ろの端の灯)。0 なら、この車両では急行灯・尾灯の光を描きません
        /// (TS HUD の「急行灯・尾灯の光」を出さないのに使います)。
        /// </summary>
        public int DrawableGlowCount { get; }

        /// <summary>
        /// 後ろの端の灯を描く編成かどうかです。編成の長さが車両から分かり (Car.LengthFromVehicle)、<see cref="MaxRearTrainLength"/> 以下のときだけ真です
        /// (直線の近似が外れにくいため。車両の仕様 6.4、決めたこと D7)。VehicleLightState も、隠してよい絵の組 (Replaces) を決めるのに使います。
        /// </summary>
        public static bool RearLampsDrawable(CarPlan car)
            => car != null && car.LengthFromVehicle && car.Length > 0 && car.Length <= MaxRearTrainLength;

        /// <summary>最後の Update の値です。</summary>
        public VehicleLightOutput Output => output;

        /// <summary>状態から詰めます (描き始めに、VehicleLightState.Update のあとで 1 回呼びます)。確保しません。</summary>
        public void Update(VehicleLightState state, ShadowSettings settings)
        {
            if (state is null) throw new ArgumentNullException(nameof(state));
            Update(state.LitMask, state.Headlight, settings);
        }

        /// <summary>
        /// 灯ごとの点灯のビット列 litMask (計画の Lamps の番号) と前照灯の状態 mode から詰めます。settings は VehicleLamps と HeadlightColor に使います。確保しません。
        /// </summary>
        public void Update(int litMask, HeadlightMode mode, ShadowSettings settings)
        {
            settings = settings ?? ShadowSettings.Default;
            output.Headlight = mode;
            output.LitMask = litMask;

            // 前照灯。消灯でもビームの値は入れておきます (描く側の今の式と同じく、ハイの値です)。
            BeamPack pack = packer.Pack(litMask);
            BeamValues beam = mode == HeadlightMode.Low ? low : high;
            output.HeadlightLamps = pack.LampCount;
            output.HeadCount = mode == HeadlightMode.Off ? 0 : pack.Count;
            output.HeadFirst = pack.First;
            output.HeadSecond = pack.Second;
            output.HeadSecondWeight = pack.SecondWeight;
            output.HeadCenter = pack.Center;
            output.HeadShadow = output.HeadCount > 0 && pack.HasShadow;
            output.ShadowCenter = pack.HasShadow ? pack.ShadowCenter : pack.Center;
            output.BeamAngle = beam.Plan.Angle;
            output.BeamOuterAngle = beam.Plan.OuterAngle;
            output.BeamInnerCos = beam.InnerCos;
            output.BeamOuterCos = beam.OuterCos;
            output.BeamRange = beam.Plan.Range;
            output.BeamHalfDistance = beam.Plan.HalfDistance;
            output.BeamIntensity = beam.Plan.Intensity;
            output.BeamDrop = beam.Plan.DropFor(pack.Center.Y);

            // 色 (車両の仕様 7.4)。色温度の色は、値が変わったときだけ求め直します。
            float kelvin = settings.HeadlightKelvin;
            if (!(kelvin == colorKelvin))
            {
                kelvinColor = ColorTemperature.LampColor(kelvin);
                colorKelvin = kelvin;
            }
            output.HeadColor = settings.HeadlightColorAuto ? pack.ColorFor(kelvinColor) : kelvinColor;

            // にじみは、点灯か VehicleLamps が変わったときだけ詰め直します。
            bool lamps = settings.VehicleLamps;
            if (!glowsReady || litMask != glowMask || lamps != glowLamps)
            {
                int n = 0;
                if (lamps)
                {
                    for (int i = 0; i < templates.Length; i++)
                    {
                        int index = templates[i].Lamp;
                        if (index >= 31 || (litMask & (1 << index)) == 0) continue;
                        if (templates[i].End == LampEnd.Rear && !DrawsRearLamps) continue;
                        glows[n++] = templates[i];
                    }
                }
                output.GlowCount = n;
                glowMask = litMask;
                glowLamps = lamps;
                glowsReady = true;
            }
        }

        /// <summary>
        /// ビームの毎フレーム変わらない値を求めます。cos は今の LocalLights.cs と同じ式
        /// ((float)Math.Cos(angle × π / 180) と (float)Math.Cos(min(85, angle × 2.4) × π / 180)) で、外側は BeamPlan.OuterAngle を使います。
        /// </summary>
        private static BeamValues Values(BeamPlan beam)
        {
            return new BeamValues
            {
                Plan = beam,
                InnerCos = (float)Math.Cos(beam.Angle * Math.PI / 180),
                OuterCos = (float)Math.Cos(beam.OuterAngle * Math.PI / 180),
            };
        }
    }
}
