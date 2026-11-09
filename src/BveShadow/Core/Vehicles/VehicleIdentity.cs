using System;
using System.Collections.Generic;
using System.IO;

using BveShadow.Core.Profile;

namespace BveShadow.Core.Vehicles
{
    /// <summary>ATS のモジュールの並び (車両の仕様 3.7) の 1 つです。</summary>
    public sealed class AtsModuleInfo
    {
        /// <summary>md5 をまだ求めていないモジュールです。md5 は、比べる Target があるときだけ求めます。</summary>
        public AtsModuleInfo(string path)
        {
            Path = path;
            FileName = SafeFileName(path);
        }

        /// <summary>md5 を分かっているモジュールです (試験と、ほかで求めた値を使うとき)。md5 が null なら「読めない」です。</summary>
        public AtsModuleInfo(string path, string md5)
            : this(path)
        {
            Md5 = md5?.Trim().ToLowerInvariant();
            HashComputed = true;
        }

        /// <summary>整えたフルパスです。</summary>
        public string Path { get; }

        /// <summary>ファイル名です (ログに出すため)。</summary>
        public string FileName { get; }

        /// <summary>md5 (小文字の 16 進 32 桁) です。まだ求めていないか、読めなければ null です。</summary>
        public string Md5 { get; private set; }

        /// <summary>md5 を求めた (か、求めようとした) かどうかです。</summary>
        public bool HashComputed { get; private set; }

        /// <summary>md5 を求めます (AtsModuleChain のキャッシュを使います)。2 回目からは求め直しません。</summary>
        public string EnsureHash()
        {
            if (!HashComputed)
            {
                Md5 = AtsModuleChain.ComputeMd5(Path);
                HashComputed = true;
            }
            return Md5;
        }

        public override string ToString() => Md5 is null ? FileName : $"{FileName} ({Md5.Substring(0, Math.Min(VehicleTargetSpec.MinHashDigits, Md5.Length))})";

        internal static string SafeFileName(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            int separator = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/'));
            return separator < 0 ? path : path.Substring(separator + 1);
        }
    }

    /// <summary>
    /// 自列車の寸法です (車両の仕様 3.7)。シナリオを開いたときに BVE から 1 回だけ読んだ数を入れます。読めなかった値は NaN か 0 です。
    /// </summary>
    public struct VehicleDimensions
    {
        /// <summary>1 両の長さ [m] (Vehicle.Dynamics.CarLength) です。分からなければ NaN です。</summary>
        public double CarLength;

        /// <summary>両数 (MotorCar.Count + TrailerCar.Count) です。分からなければ 0 です。</summary>
        public int CarCount;

        /// <summary>[ViewPoint] を読めたかどうかです。</summary>
        public bool HasViewPoint;

        /// <summary>[ViewPoint] の X・Y・Z [m] です (Vehicle.Vibration.ViewPoint)。</summary>
        public double ViewPointX;
        public double ViewPointY;
        public double ViewPointZ;

        /// <summary>何も分からない寸法です。</summary>
        public static VehicleDimensions Unknown => new VehicleDimensions { CarLength = double.NaN };

        /// <summary>編成の長さ [m] (1 両の長さ × 両数) です。分からなければ NaN です。</summary>
        public double TrainLength => CarCount > 0 && CarLength > 0 ? CarLength * CarCount : double.NaN;
    }

    /// <summary>
    /// 車両の識別です (車両の仕様 3.7)。車両ファイル・パネル・入口の ATS・モジュールの並び・md5・題名・シナリオと寸法を持ちます。
    /// BveEx の型を持たない入れ物で、シナリオを開いたときに 1 回だけ作ります。パスはすべて PathPattern.Normalize で整えて持ちます。
    /// </summary>
    public sealed class VehicleIdentity
    {
        public VehicleIdentity(string vehiclePath, string panelPath, string atsPath, IEnumerable<AtsModuleInfo> modules, string vehicleTitle, string scenarioPath)
        {
            VehiclePath = Normalize(vehiclePath);
            PanelPath = Normalize(panelPath);
            AtsPath = Normalize(atsPath);
            var list = new List<AtsModuleInfo>();
            if (modules != null) foreach (AtsModuleInfo module in modules) if (module != null) list.Add(module);
            AtsModules = list;
            VehicleTitle = vehicleTitle?.Trim();
            ScenarioPath = Normalize(scenarioPath);
        }

        /// <summary>実際に読み込んだ車両ファイルです。分からなければ null です。</summary>
        public string VehiclePath { get; }

        /// <summary>車両のパネルファイルです。分からなければ null です。</summary>
        public string PanelPath { get; }

        /// <summary>車両ファイルの Ats / Ats32 / Ats64 が指す入口の DLL です (BVE が選んだあとの値)。分からなければ null です。</summary>
        public string AtsPath { get; }

        /// <summary>ATS のモジュールの並びです (DetailManager の detailmodules.txt、keisei.txt など。それ以外は入口だけ)。</summary>
        public IReadOnlyList<AtsModuleInfo> AtsModules { get; }

        /// <summary>シナリオの VehicleTitle です。</summary>
        public string VehicleTitle { get; }

        /// <summary>シナリオファイルです。</summary>
        public string ScenarioPath { get; }

        /// <summary>パスをどこから取ったかです (「Vehicle.Load から」など。ログに出すため)。</summary>
        public string Source { get; set; }

        /// <summary>自列車の寸法です。</summary>
        public VehicleDimensions Dimensions { get; set; } = VehicleDimensions.Unknown;

        /// <summary>
        /// 識別を作ります。モジュールの並びは入口の ATS から AtsModuleChain で作ります (読めなければ入口だけ)。読めなかったことは notes に書きます。
        /// </summary>
        public static VehicleIdentity Create(string vehiclePath, string panelPath, string atsPath, string vehicleTitle, string scenarioPath, ICollection<string> notes)
        {
            string ats = Normalize(atsPath);
            var modules = new List<AtsModuleInfo>();
            if (!string.IsNullOrEmpty(ats))
                foreach (string module in AtsModuleChain.Build(ats, notes)) modules.Add(new AtsModuleInfo(module));
            return new VehicleIdentity(vehiclePath, panelPath, ats, modules, vehicleTitle, scenarioPath);
        }

        /// <summary>
        /// 車両ファイルを自分で読んだ結果から識別を作ります (Vehicle.Load から受け取れなかったときの予備。車両の仕様 3.7)。
        /// 入口の ATS は、今のプロセスのビット数で Ats64 か Ats32 (Ats) を選びます。
        /// </summary>
        public static VehicleIdentity FromVehicleFile(VehicleFileInfo info, bool is64BitProcess, string vehicleTitle, string scenarioPath, ICollection<string> notes)
        {
            if (info is null) return new VehicleIdentity(null, null, null, null, vehicleTitle, scenarioPath);
            VehicleIdentity identity = Create(info.Path, info.PanelPath, info.SelectAtsPath(is64BitProcess), vehicleTitle, scenarioPath, notes);
            identity.Source = "車両ファイルを読んで";
            return identity;
        }

        /// <summary>
        /// 並びの index 番目のモジュールの md5 (小文字の 16 進) です。まだ求めていなければ求めます (読み込み時にだけ呼びます)。読めなければ null です。
        /// </summary>
        public string GetModuleHash(int index)
        {
            if (index < 0 || index >= AtsModules.Count) return null;
            return AtsModules[index].EnsureHash();
        }

        /// <summary>モジュールの並びを、ログに出す 1 行にします (md5 を求めたものは頭の 12 桁を添えます)。</summary>
        public string DescribeModules()
        {
            if (AtsModules.Count == 0) return "(無し)";
            var parts = new List<string>();
            foreach (AtsModuleInfo module in AtsModules) parts.Add(module.ToString());
            return string.Join("、", parts);
        }

        private static string Normalize(string path) => string.IsNullOrWhiteSpace(path) ? null : PathPattern.Normalize(path);

        /// <summary>パスのフォルダーです。分からなければ null です。</summary>
        internal static string DirectoryOf(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try
            {
                return System.IO.Path.GetDirectoryName(path.Trim());
            }
            catch (Exception ex) when (ex is ArgumentException || ex is PathTooLongException || ex is NotSupportedException)
            {
                return null;
            }
        }
    }
}
