using System;
using System.Collections.Generic;
using System.Numerics;

using BveShadow.Core.Profile;

namespace BveShadow.Core.Vehicles
{
    /// <summary>読んだファイルが、この車両に当たったかどうかです (ログに出すため)。</summary>
    public sealed class VehicleFileMatch
    {
        public VehicleFileMatch(VehicleProfileFile file, bool matched, string reason)
        {
            File = file;
            Matched = matched;
            Reason = reason;
        }

        public VehicleProfileFile File { get; }
        public bool Matched { get; }

        /// <summary>どの欄で当たったか・外れたかです。</summary>
        public string Reason { get; }

        public override string ToString() => $"[{VehicleProfileCompiler.LayerName(File.Layer)}] {File.FileName}: {Reason}";
    }

    /// <summary>重ねたあとの寸法です (車両の仕様 5.3)。</summary>
    public sealed class CarPlan
    {
        /// <summary>運転士の目から前の端の面まで [m] です。NaN は auto (BVE の [ViewPoint] か ini の OwnTrainNose。VehicleSpace が決めます) です。</summary>
        public double EyeToFront = double.NaN;

        /// <summary>運転士の目の左右の位置 [m] です (+ が右)。NaN は auto です。</summary>
        public double EyeOffset = double.NaN;

        /// <summary>車体の中心から前の端まで [m] です (Car、TrainInfo、CarLength / 2 の順)。分からなければ NaN です。</summary>
        public double FrontLimit = double.NaN;

        /// <summary>編成の長さ [m] です (Car、CarLength × 両数、ini の OwnTrainLength の順)。</summary>
        public float Length;

        /// <summary>自車の影の箱の幅と高さ [m] です (Car、ini の OwnTrainWidth・OwnTrainHeight の順)。</summary>
        public float Width;
        public float Height;

        /// <summary>Length を車両 (Car か BVE の寸法) から決めたかどうかです (偽なら ini の値)。</summary>
        public bool LengthFromVehicle;
    }

    /// <summary>
    /// 重ねて既定を決めたあとの灯の 1 つです。Mirror はほどいて 2 つにします (同じ名前、2 つ目は Mirrored)。
    /// 位置は書いたとおりの車両の座標 (SourceCoord は前の端の座標に直したもの) で、カメラの座標へは VehicleSpace が直します。
    /// </summary>
    public sealed class LampPlan
    {
        public string Name;
        public LampType Type;
        public LampEnd End;

        /// <summary>x (運転士から見て右が +)、y (レール面から上)、z (端の面から外向きが +) [m] です。End = Rear なら後ろの端から外を向いて見た座標です。</summary>
        public Vector3 Position;

        /// <summary>にじみの向き (正規化したもの) です。Headlight では使いません (向きは HighBeam・LowBeam で決めます)。</summary>
        public Vector3 Direction;

        /// <summary>Mirror でほどいた 2 つ目 (x を反転したもの) かどうかです。</summary>
        public bool Mirrored;

        /// <summary>画面に掛ける色 (sRGB の値) です。色温度なら ColorTemperature.LampColor の値です。</summary>
        public Vector3 Color;

        /// <summary>色温度 [K] です。#RRGGBB で書いた色なら NaN です。</summary>
        public float Kelvin;

        /// <summary>明るさに掛ける値です (#AARRGGBB の AA ÷ 255。ほかは 1)。</summary>
        public float ColorGain = 1;

        /// <summary>
        /// 車両の指定に色を書いたかどうかです。偽の前照灯は ini の HeadlightColor の色 (Kelvin) で、TS HUD と ini の決まり (車両の仕様 7.4) は描く側で当てます。
        /// </summary>
        public bool ColorWritten;

        /// <summary>Headlight は群の中での重み、ほかは明るさ (0〜2) です。</summary>
        public float Intensity;

        /// <summary>にじみが 0 になる距離と、明るさが半分になる距離 [m] です (Marker・Tail)。</summary>
        public float Range;
        public float HalfDistance;

        /// <summary>にじみの半角 [度] です。Angle までは同じ明るさ、OuterAngle で 0 です (Marker・Tail)。</summary>
        public float Angle;
        public float OuterAngle;

        /// <summary>この灯が点くビームです (Headlight)。</summary>
        public BeamSet Beams = BeamSet.Both;

        /// <summary>影マップの中心を求めるときに入れるかです (Headlight)。</summary>
        public bool Shadow = true;

        /// <summary>いつ点くかです (どれかが真なら点く)。スイッチの名前は番号に直してあります。</summary>
        public ConditionSpec[] Lit = new ConditionSpec[0];

        /// <summary>ini から作った暗黙の前照灯かどうかです。</summary>
        public bool Implicit;

        public VehicleLayer Layer;
        public string File;
        public int Line;

        public override string ToString() => $"{Name} {Type} ({Position.X:0.###}, {Position.Y:0.###}, {Position.Z:0.###}){(Mirrored ? " Mirror" : string.Empty)}";
    }

    /// <summary>
    /// 重ねて既定を決めたあとの前照灯の群の光り方です (HighBeam か LowBeam。車両の仕様 5.5)。
    /// 既定は今の LocalLights.cs が直接書いている数と同じ式 (float の計算も同じ) で作るので、何も書かなければ今と同じ光り方です。
    /// </summary>
    public sealed class BeamPlan
    {
        public bool High;

        /// <summary>明るい内側の半角 [度] です。</summary>
        public float Angle;

        /// <summary>光の縁の半角 [度] です (既定は min(85, Angle × 2.4) を double で計算した値)。</summary>
        public double OuterAngle;

        /// <summary>光が 0 になる距離 [m] です。</summary>
        public float Range;

        /// <summary>明るさが半分になる距離 [m] です。</summary>
        public float HalfDistance;

        /// <summary>群の明るさです (ini の HeadlightIntensity を描く側で掛けます)。</summary>
        public float Intensity;

        /// <summary>真なら光軸を AimAt (AimDistance・AimHeight) で決め、偽なら Drop で決めます。</summary>
        public bool UsesAimAt;

        /// <summary>光軸の下がり (−tan(Pitch)) です。前方 1 m あたりに下がる高さで、光軸は normalize(前 − 上 × Drop) です。</summary>
        public float Drop;

        public float AimDistance;
        public float AimHeight;

        /// <summary>点いている灯の重み付きの高さ lampHeight [m] での光軸の下がりです。AimAt なら max(0.02, (H − 高さ) / 距離) です。</summary>
        public float DropFor(float lampHeight) => UsesAimAt ? Math.Max(0.02f, (lampHeight - AimHeight) / AimDistance) : Drop;

        /// <summary>光軸の傾き [度] です (ログに出すため。+ が上)。</summary>
        public double PitchDegrees(float lampHeight) => -Math.Atan(DropFor(lampHeight)) * 180 / Math.PI;
    }

    /// <summary>重ねて既定を決めたあとの HeadlightState です (車両の仕様 5.6)。数だけの条件は Subject のパネルの条件に直してあります。</summary>
    public sealed class HeadlightStatePlan
    {
        /// <summary>数だけの条件の相手のパネルの番号です。無ければ -1 です。</summary>
        public int Subject = -1;

        /// <summary>書けば、偽のとき消灯です。空なら書いていません。</summary>
        public ConditionSpec[] On = new ConditionSpec[0];

        public ConditionSpec[] Off = new ConditionSpec[0];
        public ConditionSpec[] Low = new ConditionSpec[0];
        public ConditionSpec[] High = new ConditionSpec[0];

        /// <summary>どの条件にも当たらないときの状態です (既定 Low)。</summary>
        public HeadlightMode Default = HeadlightMode.Low;

        /// <summary>キーで追うときの初めの値です (既定 Low)。</summary>
        public HeadlightMode Initial = HeadlightMode.Low;

        /// <summary>ATS キーの番号 (0 = S、…、15 = L) です。無ければ -1 です。</summary>
        public int PowerKey = -1;
        public int BeamKey = -1;

        public ConditionSpec[] KeyWhen = new ConditionSpec[0];

        /// <summary>Off 以外の値を一度読むまで「分からない」とするかです (既定はプリセットなら yes、ほかは no)。</summary>
        public bool ConfirmFirst;

        /// <summary>パネルの条件 (On・Off・Low・High) を書いたかどうかです。書いていれば、状態はパネルの値で決め、キーは知らせにだけ使います。</summary>
        public bool HasConditions => On.Length > 0 || Off.Length > 0 || Low.Length > 0 || High.Length > 0;

        /// <summary>キー (PowerKey・BeamKey) を書いたかどうかです。</summary>
        public bool HasKeys => PowerKey >= 0 || BeamKey >= 0;

        /// <summary>このブロックを最初に作った層です。</summary>
        public VehicleLayer Layer;

        public string File;
        public int Line;
    }

    /// <summary>DefineSwitch の値の出どころです (車両の仕様 5.8)。</summary>
    public enum SwitchSource
    {
        /// <summary>出どころが無いので、Initial の値のままです。</summary>
        None,

        /// <summary>パネルの値をそのまま Entry の番号にします (範囲の外は 0 番)。</summary>
        Subject,

        /// <summary>条件つきの Entry のうち、当たった最後のものです。</summary>
        Conditions,

        /// <summary>ATS キーを押すたびに次の Entry へ進みます。</summary>
        Key,
    }

    /// <summary>重ねて既定を決めたあとの DefineSwitch です。</summary>
    public sealed class SwitchPlan
    {
        public string Name;
        public string[] Entries = new string[0];

        /// <summary>Entry ごとの条件です (条件の無い Entry は null)。</summary>
        public ConditionSpec[] EntryConditions = new ConditionSpec[0];

        public SwitchSource Source;

        /// <summary>Subject のパネルの番号です。無ければ -1 です。</summary>
        public int Subject = -1;

        /// <summary>AtsKey の番号です。無ければ -1 です。</summary>
        public int AtsKey = -1;

        public ConditionSpec[] KeyWhen = new ConditionSpec[0];

        /// <summary>初めの値 (Entry の番号) です。</summary>
        public int Initial;

        /// <summary>条件つきの Entry のどれにも当たらないときの Entry (条件の無い最初の Entry、無ければ 0 番) です。</summary>
        public int Fallback;

        public VehicleLayer Layer;
        public string File;
        public int Line;

        /// <summary>Entry の番号です (大文字と小文字は区別しません)。無ければ -1 です。</summary>
        public int IndexOf(string entry)
        {
            for (int i = 0; i < Entries.Length; i++)
                if (string.Equals(Entries[i], entry, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }
    }

    /// <summary>重ねて既定を決めたあとの HidePanel です。どの部品に当たるかは HidePanelResolver が決めます。</summary>
    public sealed class HidePanelPlan
    {
        public string Name;
        public IntRange[] Elements = new IntRange[0];
        public IntRange[] Lines = new IntRange[0];
        public string[] Subjects = new string[0];
        public string[] Images = new string[0];
        public string[] Panels = new string[0];
        public PanelElementKind[] Kinds = new PanelElementKind[0];

        /// <summary>1 コマが [This] の範囲に占める割合の下限 [%] です。書いていなければ null です (Subject だけの指定の自動の 25 は HidePanelResolver が足します)。</summary>
        public double? Coverage;

        public ReplacesKind Replaces = ReplacesKind.Headlight;

        /// <summary>Replaces = "Lamp の名前" のときの名前です。</summary>
        public string ReplacesLamp;

        /// <summary>
        /// 隠す部品の選び方 (Element・Line・Subject・Image・Panel・Kind・Coverage) を最後に書いた層です。ふつうはこのブロックを作った層で、
        /// Active や Replaces だけを書き換えても変わりません。プリセット (V0) の HidePanel は VehiclePanelHide = auto のときだけ使います。
        /// </summary>
        public VehicleLayer Layer;

        public string File;
        public int Line;
    }

    /// <summary>
    /// 車両の灯火の計画です (車両の仕様 3.4)。当たったファイルを「層の順 → 層の中のファイルの順 → ファイルの中の順」に重ね、Vehicle ブロックで絞り、
    /// Mirror をほどき、暗黙の前照灯を作り、既定を決めて配列にします。シナリオを開いたときに 1 回だけ作り、そのあとは書き換えません。
    /// 指定もプリセットも当たらない車両では、ini から作った暗黙の前照灯 (今と同じ 2 灯、今と同じ位置) と今と同じ光り方だけになります。
    /// </summary>
    public sealed class VehicleLightPlan
    {
        /// <summary>前照灯の灯の上限です (描くときは 2 灯にまとめます)。Mirror の 2 灯は 2 灯と数えます。</summary>
        public const int MaxHeadlights = 8;

        /// <summary>急行灯・標識灯・尾灯の灯の上限です (合わせて)。</summary>
        public const int MaxGlows = 8;

        /// <summary>暗黙の前照灯の名前です。BveShadow.user.txt の Lamp "Headlight"{ … } で書き換えられます。</summary>
        public const string ImplicitHeadlightName = "Headlight";

        private VehicleLightPlan()
        {
        }

        /// <summary>読んだファイルごとの、当たったかどうかです (層の順)。</summary>
        public IReadOnlyList<VehicleFileMatch> Files { get; private set; }

        /// <summary>プリセット (V0) の文を使ったかどうかです。</summary>
        public bool HasPreset { get; private set; }

        /// <summary>作者・配布の指定 (V1・V2) の文を使ったかどうかです。</summary>
        public bool HasAuthorProfile { get; private set; }

        /// <summary>BveShadow.user.txt の Vehicle ブロック (V4) の文を使ったかどうかです。</summary>
        public bool HasUserProfile { get; private set; }

        /// <summary>プリセットのほかに車両の指定 (V1・V2・V4) を使ったかどうかです (VehicleOrigin = auto で [ViewPoint] を使うかを決めます)。</summary>
        public bool UsesProfile => HasAuthorProfile || HasUserProfile;

        /// <summary>何か 1 つでも文を使ったかどうかです。偽なら、今と同じ (暗黙の前照灯だけ) です。</summary>
        public bool HasAnyProfile => HasPreset || UsesProfile;

        /// <summary>暗黙の前照灯を作ったかどうかです。</summary>
        public bool ImplicitHeadlight { get; private set; }

        public CarPlan Car { get; private set; }

        /// <summary>灯です (Active な物だけ。前照灯もにじみも、作った順)。</summary>
        public LampPlan[] Lamps { get; private set; }

        /// <summary>Lamps の中の前照灯の数と、急行灯・標識灯・尾灯の数です。</summary>
        public int HeadlightCount { get; private set; }
        public int GlowCount { get; private set; }

        public BeamPlan HighBeam { get; private set; }
        public BeamPlan LowBeam { get; private set; }

        /// <summary>前照灯の状態の出どころです。使える出どころが無ければ null (BveShadow の切り替えのまま) です。</summary>
        public HeadlightStatePlan HeadlightState { get; private set; }

        public SwitchPlan[] Switches { get; private set; }
        public HidePanelPlan[] HidePanels { get; private set; }

        /// <summary>RailSim の Headlight (照らさないフレア) です。v1 では描かず、知らせるだけです。</summary>
        public RailSimHeadlightSpec[] RailSimHeadlights { get; private set; }

        /// <summary>DefineSwitch の番号です (大文字と小文字は区別しません)。無ければ -1 です。</summary>
        public int FindSwitch(string name)
        {
            for (int i = 0; i < Switches.Length; i++)
                if (string.Equals(Switches[i].Name, name, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        /// <summary>
        /// 計画を作ります。files は読めたファイル (VehicleCatalog.LoadAll の結果。順は層の順に並べ直します)、identity は車両の識別です (分からなければ null)。
        /// settings は ini の既定 (暗黙の前照灯の位置、HighBeam・LowBeam の既定、寸法の既定) に使います。知らせは diag に書きます。
        /// </summary>
        public static VehicleLightPlan Build(IReadOnlyList<VehicleProfileFile> files, VehicleIdentity identity, ShadowSettings settings, ProfileDiagnostics diag)
        {
            return new Builder(identity, settings ?? ShadowSettings.Default, diag ?? new ProfileDiagnostics()).Run(files);
        }

        // ---- 重ねる途中の値 -----------------------------------------------------

        private sealed class Source
        {
            public string File;
            public int Line;
            public VehicleLayer Layer;
        }

        private sealed class LampState
        {
            public string Name;
            public LampType? Type;
            public LampPlace? Place;
            public bool? Mirror, Shadow, Active;
            public LampEnd? End;
            public Vector3? Direction;
            public LampColorSpec? Color;
            public double? Intensity, Range, HalfDistance, Angle, OuterAngle;
            public BeamSet? Beams;
            public List<ConditionSpec> Lit;
            public bool Implicit;
            public Source First;
            public Source Last;
        }

        private sealed class SwitchState
        {
            public string Name;
            public List<SwitchEntrySpec> Entries;
            public int? Subject, AtsKey;
            public List<ConditionSpec> KeyWhen;
            public string Initial;
            public bool? Active;
            public Source First;
            public Source Last;
        }

        private sealed class HideState
        {
            public string Name;
            public List<IntRange> Elements, Lines;
            public List<string> Subjects, Images, Panels;
            public List<PanelElementKind> Kinds;
            public double? Coverage;
            public ReplacesKind? Replaces;
            public string ReplacesLamp;
            public bool? Active;
            public Source First;
            public Source Last;

            /// <summary>
            /// 隠す部品の選び方 (Element・Line・Subject・Image・Panel・Kind・Coverage) を最後に書いた層です。HidePanelPlan.Layer になります。
            /// Active や Replaces だけの書き換えでは変わりません (プリセットを Active = yes で戻しても、プリセットのままです)。
            /// </summary>
            public VehicleLayer SelectorLayer;

            /// <summary>
            /// 上の層のファイルがこの HidePanel をその場で書き換えたときの、その層と、書き換える前の写しです。
            /// 同じ層のほかのファイルも同じ名前で書き換えたら、この写しから別の HidePanel を作って両方を使います (車両の仕様 3.4)。
            /// </summary>
            public VehicleLayer? ClaimedLayer;
            public HideState Before;

            /// <summary>同じ層のほかのファイルのために写して作った HidePanel なら、その層です。その層のファイルからは、下の層の HidePanel として扱いません。</summary>
            public VehicleLayer? SplitLayer;

            public bool HasSelector => Elements != null || Lines != null || Subjects != null || Images != null || Coverage.HasValue;

            /// <summary>欄をそのまま写します。一覧は書き換えずに差し替えるだけなので、同じものを指したままでかまいません。</summary>
            public HideState Copy()
            {
                var copy = (HideState)MemberwiseClone();
                copy.ClaimedLayer = null;
                copy.Before = null;
                return copy;
            }
        }

        private sealed class Builder
        {
            private readonly VehicleIdentity Identity;
            private readonly ShadowSettings Settings;
            private readonly ProfileDiagnostics Diag;
            private readonly string VehiclePath;
            private readonly VehicleLightPlan Plan = new VehicleLightPlan();

            private readonly List<LampState> Lamps = new List<LampState>();
            private LampState ImplicitLamp;
            private readonly List<SwitchState> Switches = new List<SwitchState>();
            private readonly List<HideState> Hides = new List<HideState>();

            /// <summary>「ファイル|名前」ごとの、その HidePanel が書き換える (か作った) HidePanel です。同じファイルの後の同じ名前に使います。</summary>
            private readonly Dictionary<string, List<HideState>> HideTargets = new Dictionary<string, List<HideState>>(StringComparer.OrdinalIgnoreCase);

            private readonly CarSpec Car = new CarSpec();
            private Source CarLast;
            private Source TrainInfoLast;
            private readonly BeamSpec[] Beams = { new BeamSpec { High = false }, new BeamSpec { High = true } };
            private readonly Source[] BeamLast = new Source[2];
            private HeadlightStateSpec State;
            private Source StateFirst;
            private Source StateLast;
            private readonly List<RailSimHeadlightSpec> Flares = new List<RailSimHeadlightSpec>();

            public Builder(VehicleIdentity identity, ShadowSettings settings, ProfileDiagnostics diag)
            {
                Identity = identity;
                Settings = settings;
                Diag = diag;
                VehiclePath = identity?.VehiclePath;
            }

            public VehicleLightPlan Run(IReadOnlyList<VehicleProfileFile> files)
            {
                ImplicitLamp = CreateImplicitLamp();
                Plan.Files = ComposeFiles(files);

                // どの層にも Type = Headlight の Lamp が無ければ、ini の前照灯 (今と同じ位置の 2 灯) を使います (車両の仕様 3.4)。
                bool hasHeadlight = false;
                foreach (LampState lamp in Lamps) if (lamp.Type == LampType.Headlight) hasHeadlight = true;
                if (!hasHeadlight)
                {
                    Lamps.Insert(0, ImplicitLamp);
                    Plan.ImplicitHeadlight = true;
                }

                Plan.Car = ResolveCar();
                Plan.Switches = ResolveSwitchNames();
                Plan.Lamps = ResolveLamps(Plan.Car);
                ResolveSwitchConditions(Plan.Switches);
                Plan.HighBeam = ResolveBeam(true, null);
                Plan.LowBeam = ResolveBeam(false, Plan.HighBeam);
                Plan.HeadlightState = ResolveState();
                Plan.HidePanels = ResolveHides(Plan.Lamps);
                Plan.RailSimHeadlights = Flares.ToArray();
                return Plan;
            }

            // ---- 知らせ -------------------------------------------------------

            private void Warn(string file, int line, string text) => Diag.Warning(file, line, 0, text);
            private void Info(string file, int line, string text) => Diag.Info(file, line, 0, text);

            private static string FileNameOf(string path) => path is null ? "BveShadow.ini" : AtsModuleInfo.SafeFileName(path);

            private static string Fmt(double value) => ProfileText.FormatNumber(value);

            private static bool SameFile(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

            private static Source SourceOf(string file, int line, VehicleLayer layer) => new Source { File = file, Line = line, Layer = layer };

            // ---- ファイルを重ねる ----------------------------------------------------

            private List<VehicleFileMatch> ComposeFiles(IReadOnlyList<VehicleProfileFile> files)
            {
                // 層の順に並べ直します (層の中は渡された順のまま)。
                var ordered = new List<VehicleProfileFile>();
                if (files != null)
                    foreach (VehicleLayer layer in new[] { VehicleLayer.V0Preset, VehicleLayer.V1Parent, VehicleLayer.V1Author, VehicleLayer.V2Distribution, VehicleLayer.V4User })
                        foreach (VehicleProfileFile file in files)
                            if (file != null && file.Layer == layer) ordered.Add(file);

                var matches = new List<VehicleFileMatch>();
                foreach (VehicleProfileFile file in ordered)
                {
                    string reason;
                    bool matched = true;
                    if (file.Target != null)
                    {
                        matched = file.Target.Matches(Identity, out reason);
                        if (!matched) Info(file.Path, file.Target.Line, "この車両には当てません: " + reason);
                    }
                    else
                    {
                        reason = file.Layer == VehicleLayer.V4User ? "Vehicle ブロックで絞ります。" : "Target が無いので、このフォルダーのすべての車両に当たります。";
                    }
                    matches.Add(new VehicleFileMatch(file, matched, reason));
                    if (matched) Compose(file);
                }
                return matches;
            }

            private void Compose(VehicleProfileFile file)
            {
                bool used = false;
                foreach (CarSpec car in file.Cars)
                    if (VehicleCondition.Allows(car.Condition, VehiclePath)) used |= ComposeCar(car, file);
                foreach (BeamSpec beam in file.Beams)
                    if (VehicleCondition.Allows(beam.Condition, VehiclePath)) used |= ComposeBeam(beam, file);
                foreach (HeadlightStateSpec state in file.States)
                    if (VehicleCondition.Allows(state.Condition, VehiclePath)) used |= ComposeState(state, file);
                foreach (SwitchSpec spec in file.Switches)
                    if (VehicleCondition.Allows(spec.Condition, VehiclePath)) used |= ComposeSwitch(spec, file);
                foreach (LampSpec lamp in file.Lamps)
                    if (VehicleCondition.Allows(lamp.Condition, VehiclePath)) used |= ComposeLamp(lamp, file);
                foreach (HidePanelSpec hide in file.HidePanels)
                    if (VehicleCondition.Allows(hide.Condition, VehiclePath)) used |= ComposeHide(hide, file);
                foreach (RailSimHeadlightSpec flare in file.RailSimHeadlights)
                    if (VehicleCondition.Allows(flare.Condition, VehiclePath)) Flares.Add(flare);

                if (!used) return;
                switch (file.Layer)
                {
                    case VehicleLayer.V0Preset: Plan.HasPreset = true; break;
                    case VehicleLayer.V4User: Plan.HasUserProfile = true; break;
                    default: Plan.HasAuthorProfile = true; break;
                }
            }

            /// <summary>
            /// 1 つずつのブロックと名前のブロックの、層をまたいだ重なりを知らせます。
            /// 同じ層の別のファイルなら警告 (後のファイルの値を使う)、下の層なら書き換えの情報です。同じファイルの中は構文の段が知らせています。
            /// </summary>
            private void NoteOverride(Source last, string display, VehicleProfileFile file, int line)
            {
                if (last is null) return;
                if (last.Layer == file.Layer)
                {
                    if (!SameFile(last.File, file.Path))
                        Warn(file.Path, line, $"{display}は同じ層のほかのファイル ({FileNameOf(last.File)}) にもあります。後のファイル ({file.FileName}) の値を使います。");
                    return;
                }
                // 1 つずつのブロックの名前 (「HeadlightState 」など) は、「…は」と続けるために後ろに空白が付いているので、括弧の前では落とします。
                string name = display.TrimEnd();
                Info(file.Path, line, last.File is null
                    ? $"{name} (ini から作った暗黙の前照灯) を書き換えました。"
                    : $"{name} ({FileNameOf(last.File)}:{last.Line}) を書き換えました。");
            }

            private bool ComposeCar(CarSpec car, VehicleProfileFile file)
            {
                if (car.FromTrainInfo)
                {
                    NoteOverride(TrainInfoLast, "TrainInfo ", file, car.Line);
                    if (car.TrainInfoFrontLimit.HasValue) Car.TrainInfoFrontLimit = car.TrainInfoFrontLimit;
                    TrainInfoLast = SourceOf(file.Path, car.Line, file.Layer);
                    return true;
                }
                NoteOverride(CarLast, "Car ", file, car.Line);
                if (car.EyeToFront.HasValue) Car.EyeToFront = car.EyeToFront;
                if (car.EyeOffset.HasValue) Car.EyeOffset = car.EyeOffset;
                if (car.FrontLimit.HasValue) Car.FrontLimit = car.FrontLimit;
                if (car.Length.HasValue) Car.Length = car.Length;
                if (car.Width.HasValue) Car.Width = car.Width;
                if (car.Height.HasValue) Car.Height = car.Height;
                CarLast = SourceOf(file.Path, car.Line, file.Layer);
                return true;
            }

            private bool ComposeBeam(BeamSpec beam, VehicleProfileFile file)
            {
                int index = beam.High ? 1 : 0;
                BeamSpec target = Beams[index];
                NoteOverride(BeamLast[index], beam.High ? "HighBeam " : "LowBeam ", file, beam.Line);
                if (beam.Angle.HasValue) target.Angle = beam.Angle;
                if (beam.OuterAngle.HasValue) target.OuterAngle = beam.OuterAngle;
                if (beam.Range.HasValue) target.Range = beam.Range;
                if (beam.HalfDistance.HasValue) target.HalfDistance = beam.HalfDistance;
                if (beam.Aim.HasValue) target.Aim = beam.Aim;
                if (beam.Intensity.HasValue) target.Intensity = beam.Intensity;
                target.File = file.Path;
                target.Line = beam.Line;
                BeamLast[index] = SourceOf(file.Path, beam.Line, file.Layer);
                return true;
            }

            private bool ComposeState(HeadlightStateSpec state, VehicleProfileFile file)
            {
                if (State is null)
                {
                    State = new HeadlightStateSpec();
                    StateFirst = SourceOf(file.Path, state.Line, file.Layer);
                }
                NoteOverride(StateLast, "HeadlightState ", file, state.Line);
                if (state.Subject.HasValue) State.Subject = state.Subject;
                if (state.On != null) State.On = state.On;
                if (state.Off != null) State.Off = state.Off;
                if (state.Low != null) State.Low = state.Low;
                if (state.High != null) State.High = state.High;
                if (state.Default.HasValue) State.Default = state.Default;
                if (state.Initial.HasValue) State.Initial = state.Initial;
                if (state.PowerKey.HasValue) State.PowerKey = state.PowerKey;
                if (state.BeamKey.HasValue) State.BeamKey = state.BeamKey;
                if (state.KeyWhen != null) State.KeyWhen = state.KeyWhen;
                if (state.ConfirmFirst.HasValue) State.ConfirmFirst = state.ConfirmFirst;
                if (state.Active.HasValue) State.Active = state.Active;
                StateLast = SourceOf(file.Path, state.Line, file.Layer);
                return true;
            }

            private bool ComposeSwitch(SwitchSpec spec, VehicleProfileFile file)
            {
                SwitchState target = null;
                foreach (SwitchState candidate in Switches)
                    if (string.Equals(candidate.Name, spec.Name, StringComparison.OrdinalIgnoreCase)) target = candidate;
                string display = $"DefineSwitch「{spec.Name}」";
                if (target != null)
                {
                    NoteOverride(target.Last, display, file, spec.Line);
                }
                else
                {
                    if (spec.Entries is null || spec.Entries.Count == 0)
                    {
                        Info(file.Path, spec.Line, $"{display}には Entry が無く、書き換える下の層の DefineSwitch もありません。この DefineSwitch を使いません。");
                        return false;
                    }
                    target = new SwitchState { Name = spec.Name, First = SourceOf(file.Path, spec.Line, file.Layer) };
                    Switches.Add(target);
                }
                if (spec.Entries != null) target.Entries = spec.Entries;
                if (spec.Subject.HasValue) target.Subject = spec.Subject;
                if (spec.AtsKey.HasValue) target.AtsKey = spec.AtsKey;
                if (spec.KeyWhen != null) target.KeyWhen = spec.KeyWhen;
                if (spec.Initial != null) target.Initial = spec.Initial;
                if (spec.Active.HasValue) target.Active = spec.Active;
                target.Last = SourceOf(file.Path, spec.Line, file.Layer);
                return true;
            }

            private bool ComposeLamp(LampSpec spec, VehicleProfileFile file)
            {
                LampState target = null;
                foreach (LampState candidate in Lamps)
                    if (string.Equals(candidate.Name, spec.Name, StringComparison.OrdinalIgnoreCase)) target = candidate;
                // 暗黙の前照灯を書き換えられるのは BveShadow.user.txt だけです。作者の「Headlight」という名前の灯は、新しい灯として作ります
                // (暗黙の前照灯の Mirror などが、作者の灯に残らないように)。暗黙の前照灯は一覧の外に置き、最後に前照灯が 1 つも無ければ使います。
                if (target is null && file.Layer == VehicleLayer.V4User && string.Equals(spec.Name, ImplicitLamp.Name, StringComparison.OrdinalIgnoreCase))
                    target = ImplicitLamp;

                string display = $"Lamp「{spec.Name}」";
                bool created = false;
                if (target != null)
                {
                    NoteOverride(target.Last, display, file, spec.Line);
                }
                else
                {
                    target = new LampState { Name = spec.Name, First = SourceOf(file.Path, spec.Line, file.Layer) };
                    created = true;
                }

                if (spec.Type.HasValue) target.Type = spec.Type;
                if (spec.Place.HasValue) target.Place = spec.Place;
                if (spec.Mirror.HasValue) target.Mirror = spec.Mirror;
                if (spec.Shadow.HasValue) target.Shadow = spec.Shadow;
                if (spec.Active.HasValue) target.Active = spec.Active;
                if (spec.End.HasValue) target.End = spec.End;
                if (spec.Direction.HasValue) target.Direction = spec.Direction;
                if (spec.Color.HasValue) target.Color = spec.Color;
                if (spec.Intensity.HasValue) target.Intensity = spec.Intensity;
                if (spec.Range.HasValue) target.Range = spec.Range;
                if (spec.HalfDistance.HasValue) target.HalfDistance = spec.HalfDistance;
                if (spec.Angle.HasValue) target.Angle = spec.Angle;
                if (spec.OuterAngle.HasValue) target.OuterAngle = spec.OuterAngle;
                if (spec.Beams.HasValue) target.Beams = spec.Beams;
                if (spec.Lit != null) target.Lit = spec.Lit;
                target.Last = SourceOf(file.Path, spec.Line, file.Layer);

                if (created)
                {
                    if (!target.Type.HasValue || !target.Place.HasValue)
                    {
                        string missing = !target.Type.HasValue && !target.Place.HasValue ? "Type と位置 (Position か SourceCoord)" : !target.Type.HasValue ? "Type" : "位置 (Position か SourceCoord)";
                        Info(file.Path, spec.Line, $"{display}には {missing} が無く、書き換える下の層の Lamp もありません。この Lamp を使いません。");
                        return false;
                    }
                    Lamps.Add(target);
                }
                CheckTypeFields(target, spec, file);
                return true;
            }

            /// <summary>その Type では使わない欄を、書いた文の所で知らせます。</summary>
            private void CheckTypeFields(LampState lamp, LampSpec spec, VehicleProfileFile file)
            {
                if (!lamp.Type.HasValue) return;
                string display = $"Lamp「{spec.Name}」";
                if (lamp.Type == LampType.Headlight)
                {
                    var unused = new List<string>();
                    if (spec.Range.HasValue) unused.Add("Range");
                    if (spec.HalfDistance.HasValue) unused.Add("HalfDistance");
                    if (spec.Angle.HasValue) unused.Add("Angle");
                    if (spec.OuterAngle.HasValue) unused.Add("OuterAngle");
                    if (unused.Count > 0)
                        Warn(file.Path, spec.Line, $"{display}の {string.Join("・", unused)} は Type = Headlight では使いません (前照灯の広がりと届く距離は HighBeam{{}} と LowBeam{{}} で書きます)。");
                    if (spec.Direction.HasValue)
                        Warn(file.Path, spec.Line, $"{display}の Direction は Type = Headlight では使いません (前照灯の向きは HighBeam{{}} と LowBeam{{}} の Pitch か AimAt で決めます)。");
                    if (spec.End == LampEnd.Rear)
                        Warn(file.Path, spec.Line, $"{display}: 前照灯は前の端 (End = Front) にだけ付けられます。End = Rear を使いません。");
                }
                else
                {
                    if (spec.Beams.HasValue) Warn(file.Path, spec.Line, $"{display}の Beams は Type = Headlight だけで使います。");
                    if (spec.Shadow.HasValue) Warn(file.Path, spec.Line, $"{display}の Shadow は Type = Headlight だけで使います。");
                }
            }

            private bool ComposeHide(HidePanelSpec spec, VehicleProfileFile file)
            {
                string name = spec.Name;
                string display = $"HidePanel「{name}」";
                string fileKey = (file.Path ?? file.FileName) + "|" + name;

                // 同じファイルの中で同じ名前が後に出てきたら、前の HidePanel (新しく作ったものか、下の層への書き換え) の書き換えです。
                if (HideTargets.TryGetValue(fileKey, out List<HideState> previous))
                {
                    foreach (HideState target in previous) ApplyHide(target, spec, file);
                    return true;
                }

                // 上の層の HidePanel は、下の層の同じ名前の HidePanel 全部の書き換えです。同じ層のほかのファイルの同じ名前は、両方を使います。
                var lower = new List<HideState>();
                bool sameLayer = false;
                foreach (HideState candidate in Hides)
                {
                    if (!string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                    // 同じ層のほかのファイルのために写したものは、この層から見ると同じ層の HidePanel です。
                    if (candidate.First.Layer < file.Layer && candidate.SplitLayer != file.Layer) lower.Add(candidate);
                    else sameLayer = true;
                }
                if (lower.Count > 0)
                {
                    Info(file.Path, spec.Line, lower.Count == 1
                        ? $"{display} ({FileNameOf(lower[0].First.File)}:{lower[0].First.Line}) を書き換えました。"
                        : $"{display} (下の層の {lower.Count} 個) を書き換えました。");
                    var targets = new List<HideState>(lower.Count);
                    bool split = false;
                    foreach (HideState target in lower)
                    {
                        if (target.ClaimedLayer == file.Layer)
                        {
                            // 同じ層のほかのファイルが先に書き換えています。その書き換えは残し、書き換える前の写しから別の HidePanel を作ります
                            // (後のファイルで前のファイルの選び方を上書きすると、前のファイルが隠したかった部品が消えずに残るため)。
                            HideState copy = target.Before.Copy();
                            copy.SplitLayer = file.Layer;
                            ApplyHide(copy, spec, file);
                            Hides.Add(copy);
                            targets.Add(copy);
                            split = true;
                        }
                        else
                        {
                            target.Before = target.Copy();
                            target.ClaimedLayer = file.Layer;
                            ApplyHide(target, spec, file);
                            targets.Add(target);
                        }
                    }
                    if (split)
                        Info(file.Path, spec.Line, $"{display}は同じ層のほかのファイルでも書き換えています。どちらも使います (隠す部品を合わせます)。");
                    HideTargets[fileKey] = targets;
                    return true;
                }

                if (!spec.HasSelector)
                {
                    Info(file.Path, spec.Line, $"{display}には部品の選び方 (Element・Line・Subject・Image・Coverage) が無く、書き換える下の層の HidePanel もありません。この HidePanel を使いません。");
                    return false;
                }
                if (sameLayer)
                    Info(file.Path, spec.Line, $"{display}は同じ層のほかのファイルにもあります。どちらも使います (隠す部品を合わせます)。");
                var created = new HideState { Name = name, First = SourceOf(file.Path, spec.Line, file.Layer), SelectorLayer = file.Layer };
                ApplyHide(created, spec, file);
                Hides.Add(created);
                HideTargets[fileKey] = new List<HideState> { created };
                return true;
            }

            private static void ApplyHide(HideState target, HidePanelSpec spec, VehicleProfileFile file)
            {
                // 隠す部品の選び方を書いたら、その層の HidePanel として扱います (プリセットの選び方を書き換えたものは、VehiclePanelHide = profile でも使います)。
                if (spec.Elements != null || spec.Lines != null || spec.Subjects != null || spec.Images != null || spec.Panels != null || spec.Kinds != null || spec.Coverage.HasValue)
                    target.SelectorLayer = file.Layer;
                if (spec.Elements != null) target.Elements = spec.Elements;
                if (spec.Lines != null) target.Lines = spec.Lines;
                if (spec.Subjects != null) target.Subjects = spec.Subjects;
                if (spec.Images != null) target.Images = spec.Images;
                if (spec.Panels != null) target.Panels = spec.Panels;
                if (spec.Kinds != null) target.Kinds = spec.Kinds;
                if (spec.Coverage.HasValue) target.Coverage = spec.Coverage;
                if (spec.Replaces.HasValue)
                {
                    target.Replaces = spec.Replaces;
                    target.ReplacesLamp = spec.ReplacesLamp;
                }
                if (spec.Active.HasValue) target.Active = spec.Active;
                target.Last = SourceOf(file.Path, spec.Line, file.Layer);
            }

            // ---- 暗黙の前照灯 ---------------------------------------------------------

            /// <summary>
            /// ini から暗黙の前照灯を作ります: 位置 (∓HeadlightSpacing/2, HeadlightHeight, +0.3)、間隔が 0.05 以下なら中央に 1 灯 (車両の仕様 3.4)。
            /// 今の LocalLights.cs の 2 灯 (1 灯目が −x、2 灯目が +x) と同じ float の値と同じ並びにします。
            /// </summary>
            private LampState CreateImplicitLamp()
            {
                bool twoLamps = Settings.HeadlightSpacing > 0.05f;
                float x = twoLamps ? -(Settings.HeadlightSpacing * 0.5f) : 0f;
                return new LampState
                {
                    Name = ImplicitHeadlightName,
                    Type = LampType.Headlight,
                    Place = new LampPlace { Kind = LampPlaceKind.Position, Value = new Vector3(x, Settings.HeadlightHeight, 0.3f) },
                    Mirror = twoLamps,
                    Implicit = true,
                    First = SourceOf(null, 0, VehicleLayer.V0Preset),
                    Last = SourceOf(null, 0, VehicleLayer.V0Preset),
                };
            }

            // ---- 既定を決める -----------------------------------------------------------

            private CarPlan ResolveCar()
            {
                VehicleDimensions dims = Identity?.Dimensions ?? VehicleDimensions.Unknown;
                var car = new CarPlan
                {
                    EyeToFront = Car.EyeToFront ?? double.NaN,
                    EyeOffset = Car.EyeOffset ?? double.NaN,
                    Width = Car.Width.HasValue ? (float)Car.Width.Value : Settings.OwnTrainWidth,
                    Height = Car.Height.HasValue ? (float)Car.Height.Value : Settings.OwnTrainHeight,
                };
                if (Car.FrontLimit.HasValue) car.FrontLimit = Car.FrontLimit.Value;
                else if (Car.TrainInfoFrontLimit.HasValue) car.FrontLimit = Car.TrainInfoFrontLimit.Value;
                else if (dims.CarLength > 0) car.FrontLimit = dims.CarLength / 2;

                if (Car.Length.HasValue)
                {
                    car.Length = (float)Car.Length.Value;
                    car.LengthFromVehicle = true;
                }
                else if (!double.IsNaN(dims.TrainLength))
                {
                    car.Length = (float)dims.TrainLength;
                    car.LengthFromVehicle = true;
                }
                else
                {
                    car.Length = Settings.OwnTrainLength;
                }
                return car;
            }

            private SwitchPlan[] ResolveSwitchNames()
            {
                var plans = new List<SwitchPlan>();
                foreach (SwitchState state in Switches)
                {
                    if (state.Active == false) continue;
                    if (state.Entries is null || state.Entries.Count == 0) continue;
                    var plan = new SwitchPlan
                    {
                        Name = state.Name,
                        Entries = new string[state.Entries.Count],
                        EntryConditions = new ConditionSpec[state.Entries.Count],
                        Layer = state.First.Layer,
                        File = state.Last.File,
                        Line = state.Last.Line,
                    };
                    for (int i = 0; i < state.Entries.Count; i++) plan.Entries[i] = state.Entries[i].Name;
                    plans.Add(plan);
                }
                return plans.ToArray();
            }

            /// <summary>スイッチの値の出どころと初めの値を決め、条件のスイッチの名前を番号に直します (スイッチの一覧ができてから呼びます)。</summary>
            private void ResolveSwitchConditions(SwitchPlan[] plans)
            {
                foreach (SwitchPlan plan in plans)
                {
                    SwitchState state = null;
                    foreach (SwitchState candidate in Switches)
                        if (candidate.Active != false && string.Equals(candidate.Name, plan.Name, StringComparison.OrdinalIgnoreCase)) state = candidate;
                    if (state is null) continue;
                    string display = $"DefineSwitch「{plan.Name}」";

                    bool conditioned = false;
                    plan.Fallback = -1;
                    for (int i = 0; i < state.Entries.Count; i++)
                    {
                        ConditionSpec condition = state.Entries[i].Condition;
                        if (condition is null)
                        {
                            if (plan.Fallback < 0) plan.Fallback = i;
                            continue;
                        }
                        conditioned = true;
                        plan.EntryConditions[i] = ResolveCondition(condition, -1, plans, plan.Name);
                    }
                    if (plan.Fallback < 0) plan.Fallback = 0;

                    var sources = new List<string>();
                    if (state.Subject.HasValue) sources.Add("Subject");
                    if (conditioned) sources.Add("条件つきの Entry");
                    if (state.AtsKey.HasValue) sources.Add("AtsKey");
                    if (state.Subject.HasValue)
                    {
                        plan.Source = SwitchSource.Subject;
                        plan.Subject = state.Subject.Value;
                    }
                    else if (conditioned)
                    {
                        plan.Source = SwitchSource.Conditions;
                    }
                    else if (state.AtsKey.HasValue)
                    {
                        plan.Source = SwitchSource.Key;
                        plan.AtsKey = state.AtsKey.Value;
                    }
                    if (sources.Count > 1)
                        Warn(plan.File, plan.Line, $"{display}に値の出どころを 2 つ以上書きました ({string.Join("・", sources)})。{sources[0]} を使います。");

                    plan.KeyWhen = ResolveConditions(state.KeyWhen, -1, plans, plan.Name, display + "の KeyWhen ");

                    plan.Initial = 0;
                    if (state.Initial != null)
                    {
                        int index = plan.IndexOf(state.Initial);
                        if (index < 0) Warn(plan.File, plan.Line, $"{display}の Initial「{state.Initial}」という Entry がありません。最初の Entry「{plan.Entries[0]}」にします。");
                        else plan.Initial = index;
                    }
                }
            }

            /// <summary>
            /// 条件の写しを作り、スイッチの名前を番号に、数だけの条件を Subject のパネルの条件に直します。
            /// 使えない条件 (無いスイッチ、Subject の無い数だけの条件) は警告して null を返します。
            /// </summary>
            private ConditionSpec ResolveCondition(ConditionSpec condition, int subject, SwitchPlan[] switches, string owner)
            {
                ConditionSpec copy = condition.Clone();
                if (copy.Kind == ConditionKind.SubjectValue)
                {
                    if (subject < 0)
                    {
                        Warn(copy.File, copy.Line, $"数だけの条件 ({copy.Text}) は HeadlightState の Subject を書いたときだけ使えます。この条件を使いません。");
                        return null;
                    }
                    copy.Kind = ConditionKind.Panel;
                    copy.PanelIndex = subject;
                    return copy;
                }
                if (copy.Kind != ConditionKind.Switch) return copy;

                if (owner != null && string.Equals(copy.SwitchName, owner, StringComparison.OrdinalIgnoreCase))
                {
                    Warn(copy.File, copy.Line, $"DefineSwitch「{owner}」の中の条件で、同じスイッチ自身は使えません。この条件を使いません。");
                    return null;
                }
                int index = -1;
                for (int i = 0; i < switches.Length; i++)
                    if (string.Equals(switches[i].Name, copy.SwitchName, StringComparison.OrdinalIgnoreCase)) index = i;
                if (index < 0)
                {
                    bool inactive = false;
                    foreach (SwitchState state in Switches)
                        if (string.Equals(state.Name, copy.SwitchName, StringComparison.OrdinalIgnoreCase) && state.Active == false) inactive = true;
                    if (inactive) Info(copy.File, copy.Line, $"DefineSwitch「{copy.SwitchName}」は Active = no なので、条件 ({copy.Text}) はいつも偽です。");
                    else Warn(copy.File, copy.Line, $"条件 ({copy.Text}) の DefineSwitch「{copy.SwitchName}」がありません。この条件を使いません。");
                    return inactive ? ConditionSpec.Never(copy.Text, copy.File, copy.Line) : null;
                }
                var entries = new List<int>();
                foreach (string entry in copy.SwitchEntries)
                {
                    int e = switches[index].IndexOf(entry);
                    if (e < 0) Warn(copy.File, copy.Line, $"DefineSwitch「{switches[index].Name}」に Entry「{entry}」がありません。この Entry を条件から外します。");
                    else entries.Add(e);
                }
                if (entries.Count == 0) return null;
                copy.SwitchIndex = index;
                copy.EntryIndices = entries.ToArray();
                return copy;
            }

            private ConditionSpec[] ResolveConditions(List<ConditionSpec> list, int subject, SwitchPlan[] switches, string owner, string display)
            {
                if (list is null || list.Count == 0) return new ConditionSpec[0];
                var resolved = new List<ConditionSpec>(list.Count);
                foreach (ConditionSpec condition in list)
                {
                    ConditionSpec copy = ResolveCondition(condition, subject, switches, owner);
                    if (copy != null) resolved.Add(copy);
                }
                if (resolved.Count == 0 && display != null)
                    Warn(list[0].File, list[0].Line, $"{display}に使える条件がありません。書かなかったものとして扱います。");
                return resolved.ToArray();
            }

            private LampPlan[] ResolveLamps(CarPlan car)
            {
                var plans = new List<LampPlan>();
                int headlights = 0, glows = 0;
                var headKelvins = new List<float>();
                foreach (LampState state in Lamps)
                {
                    if (state.Active == false) continue;
                    LampType type = state.Type.Value;
                    LampPlace place = state.Place.Value;
                    string display = state.Implicit ? "暗黙の前照灯 (Lamp「Headlight」)" : $"Lamp「{state.Name}」";
                    string file = state.Last.File;
                    int line = state.Last.Line;

                    Vector3 position = place.Value;
                    if (place.Kind == LampPlaceKind.SourceCoord)
                    {
                        if (double.IsNaN(car.FrontLimit))
                        {
                            Warn(place.File, place.Line, $"{display}の SourceCoord を前の端の座標に直すための FrontLimit が分かりません (Car か TrainInfo に FrontLimit を書きます)。この灯を使いません。");
                            continue;
                        }
                        position.Z = (float)(position.Z - car.FrontLimit);
                    }

                    var plan = new LampPlan
                    {
                        Name = state.Name,
                        Type = type,
                        Implicit = state.Implicit,
                        Layer = state.First.Layer,
                        File = file,
                        Line = line,
                        Position = position,
                    };

                    if (type == LampType.Headlight)
                    {
                        plan.End = LampEnd.Front;
                        plan.Direction = Vector3.UnitZ;
                        plan.Intensity = (float)(state.Intensity ?? 1.0);
                        plan.Beams = state.Beams ?? BeamSet.Both;
                        if (plan.Beams == BeamSet.None) plan.Beams = BeamSet.Both;
                        plan.Shadow = state.Shadow ?? true;
                    }
                    else
                    {
                        bool marker = type == LampType.Marker;
                        plan.End = state.End ?? (marker ? LampEnd.Front : LampEnd.Rear);
                        plan.Direction = state.Direction ?? Vector3.UnitZ;
                        plan.Intensity = (float)(state.Intensity ?? (marker ? 0.3 : 0.25));
                        plan.Range = (float)(state.Range ?? (marker ? 6.0 : 4.0));
                        plan.HalfDistance = (float)(state.HalfDistance ?? (marker ? 1.0 : 0.8));
                        plan.Angle = (float)(state.Angle ?? 35.0);
                        plan.OuterAngle = (float)(state.OuterAngle ?? 75.0);
                        if (plan.OuterAngle < plan.Angle)
                        {
                            Warn(file, line, $"{display}の OuterAngle ({Fmt(plan.OuterAngle)}) が Angle ({Fmt(plan.Angle)}) より小さいので、{Fmt(plan.Angle)} にしました。");
                            plan.OuterAngle = plan.Angle;
                        }
                        plan.Beams = BeamSet.Both;
                        plan.Shadow = false;
                    }

                    ResolveColor(plan, state.Color);
                    if (type == LampType.Headlight && plan.ColorWritten && !float.IsNaN(plan.Kelvin)) headKelvins.Add(plan.Kelvin);

                    ConditionSpec[] lit = ResolveConditions(state.Lit, -1, Plan.Switches, null, null);
                    if (state.Lit != null && state.Lit.Count > 0 && lit.Length == 0)
                    {
                        Warn(file, line, $"{display}の Lit に使える条件が無いので、この灯は点きません。");
                        lit = new[] { ConditionSpec.Never("Never", file, line) };
                    }
                    if (lit.Length == 0)
                        lit = new[]
                        {
                            type == LampType.Headlight
                                ? new ConditionSpec { Kind = ConditionKind.Headlight, Text = "Headlight", File = file, Line = line }
                                : ConditionSpec.Always("Always", file, line),
                        };
                    plan.Lit = lit;

                    // 位置の確かめ (車両の仕様 5.4)。
                    if (!state.Implicit)
                    {
                        if (position.Y < 0 || position.Y > car.Height)
                            Warn(place.File, place.Line, $"{display}の高さ {Fmt(position.Y)} m が、レール面から車体の高さ ({Fmt(car.Height)} m) までの外です。");
                        if (position.Z < -3 || position.Z > 1)
                            Info(place.File, place.Line, $"{display}は{(plan.End == LampEnd.Rear ? "後ろ" : "前")}の端の面から離れています (z = {Fmt(position.Z)} m)。");
                    }

                    bool mirror = state.Mirror ?? false;
                    if (mirror && Math.Abs(position.X) < 1e-4f)
                    {
                        Info(file, line, $"{display}は x = 0 (中心線の上) なので、Mirror は要りません。1 灯にします。");
                        mirror = false;
                    }
                    int count = mirror ? 2 : 1;
                    if (type == LampType.Headlight)
                    {
                        if (headlights + count > MaxHeadlights)
                        {
                            Warn(file, line, $"前照灯は合わせて {MaxHeadlights} 灯までです (Mirror の 2 灯は 2 灯と数えます)。{display}を使いません。");
                            continue;
                        }
                        headlights += count;
                    }
                    else
                    {
                        if (glows + count > MaxGlows)
                        {
                            Warn(file, line, $"急行灯・標識灯・尾灯は合わせて {MaxGlows} 灯までです (Mirror の 2 灯は 2 灯と数えます)。{display}を使いません。");
                            continue;
                        }
                        glows += count;
                    }

                    plans.Add(plan);
                    if (mirror)
                    {
                        LampPlan twin = Copy(plan);
                        twin.Position = new Vector3(-position.X, position.Y, position.Z);
                        twin.Direction = new Vector3(-plan.Direction.X, plan.Direction.Y, plan.Direction.Z);
                        twin.Mirrored = true;
                        plans.Add(twin);
                    }
                }

                if (headKelvins.Count > 1)
                {
                    float min = float.MaxValue, max = float.MinValue;
                    foreach (float k in headKelvins)
                    {
                        min = Math.Min(min, k);
                        max = Math.Max(max, k);
                    }
                    if (max - min >= 300)
                        Info(null, 0, $"前照灯の灯の色温度が {Fmt(min)} K〜{Fmt(max)} K と違います。描くときは 2 灯にまとめ、色は灯の重みで平均します。");
                }

                Plan.HeadlightCount = headlights;
                Plan.GlowCount = glows;
                return plans.ToArray();
            }

            private static LampPlan Copy(LampPlan plan)
            {
                return new LampPlan
                {
                    Name = plan.Name,
                    Type = plan.Type,
                    End = plan.End,
                    Position = plan.Position,
                    Direction = plan.Direction,
                    Mirrored = plan.Mirrored,
                    Color = plan.Color,
                    Kelvin = plan.Kelvin,
                    ColorGain = plan.ColorGain,
                    ColorWritten = plan.ColorWritten,
                    Intensity = plan.Intensity,
                    Range = plan.Range,
                    HalfDistance = plan.HalfDistance,
                    Angle = plan.Angle,
                    OuterAngle = plan.OuterAngle,
                    Beams = plan.Beams,
                    Shadow = plan.Shadow,
                    Lit = plan.Lit,
                    Implicit = plan.Implicit,
                    Layer = plan.Layer,
                    File = plan.File,
                    Line = plan.Line,
                };
            }

            /// <summary>
            /// 色を決めます。書いていないか auto なら、Headlight は ini の HeadlightColor の色温度、Marker は 6000 K、Tail は #FF2A10 です。
            /// 色温度は ColorTemperature.LampColor で、今の前照灯と同じ色にします。
            /// </summary>
            private void ResolveColor(LampPlan plan, LampColorSpec? written)
            {
                LampColorSpec color;
                if (written.HasValue && written.Value.Kind != LampColorKind.Auto)
                {
                    color = written.Value;
                    plan.ColorWritten = true;
                }
                else if (plan.Type == LampType.Headlight)
                {
                    color = new LampColorSpec { Kind = LampColorKind.Kelvin, Kelvin = Settings.HeadlightKelvin, Gain = 1 };
                }
                else if (plan.Type == LampType.Marker)
                {
                    color = new LampColorSpec { Kind = LampColorKind.Kelvin, Kelvin = 6000f, Gain = 1 };
                }
                else
                {
                    color = new LampColorSpec { Kind = LampColorKind.Rgb, Rgb = new Vector3(0xFF / 255f, 0x2A / 255f, 0x10 / 255f), Gain = 1 };
                }

                if (color.Kind == LampColorKind.Kelvin)
                {
                    plan.Kelvin = color.Kelvin;
                    plan.Color = ColorTemperature.LampColor(color.Kelvin);
                }
                else
                {
                    plan.Kelvin = float.NaN;
                    plan.Color = color.Rgb;
                }
                plan.ColorGain = color.Gain;
            }

            /// <summary>
            /// 前照灯の群の光り方を決めます (車両の仕様 5.5)。既定は今の LocalLights.cs の式と同じです:
            /// ハイは ini の HeadlightAngle・HeadlightRange、HalfDistance 26、下がり 0.006、明るさ 1。
            /// ローはハイの Angle × 1.4、ハイの Range × 0.45、HalfDistance 16、AimAt 35 m で高さ 0.5 m、明るさ 0.8。
            /// </summary>
            private BeamPlan ResolveBeam(bool high, BeamPlan highPlan)
            {
                BeamSpec spec = Beams[high ? 1 : 0];
                string label = high ? "HighBeam" : "LowBeam";
                var plan = new BeamPlan { High = high };
                if (high)
                {
                    plan.Angle = spec.Angle.HasValue ? (float)spec.Angle.Value : Settings.HeadlightAngle;
                    plan.Range = spec.Range.HasValue ? (float)spec.Range.Value : Settings.HeadlightRange;
                    plan.HalfDistance = spec.HalfDistance.HasValue ? (float)spec.HalfDistance.Value : 26f;
                    plan.Intensity = spec.Intensity.HasValue ? (float)spec.Intensity.Value : 1f;
                }
                else
                {
                    plan.Angle = spec.Angle.HasValue ? (float)spec.Angle.Value : highPlan.Angle * 1.4f;
                    plan.Range = spec.Range.HasValue ? (float)spec.Range.Value : highPlan.Range * 0.45f;
                    plan.HalfDistance = spec.HalfDistance.HasValue ? (float)spec.HalfDistance.Value : 16f;
                    plan.Intensity = spec.Intensity.HasValue ? (float)spec.Intensity.Value : 0.8f;
                }

                plan.OuterAngle = Math.Min(85, plan.Angle * 2.4);
                if (spec.OuterAngle.HasValue)
                {
                    plan.OuterAngle = spec.OuterAngle.Value;
                    if (plan.OuterAngle < plan.Angle)
                    {
                        Warn(spec.File, spec.Line, $"{label} の OuterAngle ({Fmt(plan.OuterAngle)}) が Angle ({Fmt(plan.Angle)}) より小さいので、{Fmt(plan.Angle)} にしました。");
                        plan.OuterAngle = plan.Angle;
                    }
                }

                if (spec.Aim.HasValue)
                {
                    BeamAim aim = spec.Aim.Value;
                    if (aim.IsAimAt)
                    {
                        plan.UsesAimAt = true;
                        plan.AimDistance = (float)aim.Distance;
                        plan.AimHeight = (float)aim.Height;
                    }
                    else
                    {
                        plan.Drop = (float)Math.Tan(-aim.Pitch * Math.PI / 180);
                    }
                }
                else if (high)
                {
                    plan.Drop = 0.006f;
                }
                else
                {
                    plan.UsesAimAt = true;
                    plan.AimDistance = 35f;
                    plan.AimHeight = 0.5f;
                }
                return plan;
            }

            private HeadlightStatePlan ResolveState()
            {
                if (State is null) return null;
                string file = StateLast.File;
                int line = StateLast.Line;
                if (State.Active == false)
                {
                    Info(file, line, "HeadlightState は Active = no なので使いません。前照灯は BveShadow の切り替え (HeadlightKey と TS HUD) のままです。");
                    return null;
                }
                int subject = State.Subject ?? -1;
                var plan = new HeadlightStatePlan
                {
                    Subject = subject,
                    On = ResolveConditions(State.On, subject, Plan.Switches, null, "HeadlightState の On "),
                    Off = ResolveConditions(State.Off, subject, Plan.Switches, null, "HeadlightState の Off "),
                    Low = ResolveConditions(State.Low, subject, Plan.Switches, null, "HeadlightState の Low "),
                    High = ResolveConditions(State.High, subject, Plan.Switches, null, "HeadlightState の High "),
                    KeyWhen = ResolveConditions(State.KeyWhen, subject, Plan.Switches, null, "HeadlightState の KeyWhen "),
                    Default = State.Default ?? HeadlightMode.Low,
                    Initial = State.Initial ?? HeadlightMode.Low,
                    PowerKey = State.PowerKey ?? -1,
                    BeamKey = State.BeamKey ?? -1,
                    ConfirmFirst = State.ConfirmFirst ?? StateFirst.Layer == VehicleLayer.V0Preset,
                    Layer = StateFirst.Layer,
                    File = file,
                    Line = line,
                };
                if (!plan.HasConditions && !plan.HasKeys)
                {
                    Info(file, line, "HeadlightState に状態の出どころ (On・Off・Low・High の条件か、PowerKey・BeamKey) がありません。前照灯は BveShadow の切り替えのままです。");
                    return null;
                }
                return plan;
            }

            private HidePanelPlan[] ResolveHides(LampPlan[] lamps)
            {
                var plans = new List<HidePanelPlan>();
                foreach (HideState state in Hides)
                {
                    if (state.Active == false) continue;
                    string display = $"HidePanel「{state.Name}」";
                    if (!state.HasSelector)
                    {
                        Warn(state.Last.File, state.Last.Line, $"{display}には部品の選び方 (Element・Line・Subject・Image・Coverage) がありません。この HidePanel を使いません。");
                        continue;
                    }
                    ReplacesKind replaces = state.Replaces ?? ReplacesKind.Headlight;
                    if (replaces == ReplacesKind.Lamp)
                    {
                        bool found = false;
                        foreach (LampPlan lamp in lamps) if (string.Equals(lamp.Name, state.ReplacesLamp, StringComparison.OrdinalIgnoreCase)) found = true;
                        if (!found)
                        {
                            Warn(state.Last.File, state.Last.Line, $"{display}の Replaces「{state.ReplacesLamp}」という Lamp がありません (Active = no で止めた灯も、無いものとして扱います)。この HidePanel を使いません。");
                            continue;
                        }
                    }
                    plans.Add(new HidePanelPlan
                    {
                        Name = state.Name,
                        Elements = state.Elements?.ToArray() ?? new IntRange[0],
                        Lines = state.Lines?.ToArray() ?? new IntRange[0],
                        Subjects = state.Subjects?.ToArray() ?? new string[0],
                        Images = state.Images?.ToArray() ?? new string[0],
                        Panels = state.Panels?.ToArray() ?? new string[0],
                        Kinds = state.Kinds?.ToArray() ?? new PanelElementKind[0],
                        Coverage = state.Coverage,
                        Replaces = replaces,
                        ReplacesLamp = replaces == ReplacesKind.Lamp ? state.ReplacesLamp : null,
                        Layer = state.SelectorLayer,
                        File = state.Last.File,
                        Line = state.Last.Line,
                    });
                }
                return plans.ToArray();
            }
        }
    }
}
