using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

using BveShadow.Core.Profile;

namespace BveShadow.RouteProfileCheck
{
    /// <summary>
    /// 路線の指定 (docs/author-syntax.md) を、BVE を起動せずに路線のファイルで確かめる道具です (仕様 13.3、実装計画 12 番)。
    /// シナリオの「Route =」の全部のマップについて、Target の判定、Zone の範囲、範囲の端の手がかり (霧・CabIlluminance・コメント・壁)、
    /// Structure の当たりを表にします。--vehicle を渡せば、車両の灯火の指定 (docs/vehicle-syntax.md) も車両ファイルで確かめます (車両の仕様 12.3)。
    /// 路線と車両のファイルは読むだけで、何も書きません。
    /// </summary>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            if (!Options.TryParse(args, out Options options, out string error))
            {
                Console.Error.WriteLine(error);
                Console.Error.WriteLine();
                Console.Error.WriteLine(Options.Usage);
                return 2;
            }
            if (options.Help)
            {
                Console.WriteLine(Options.Usage);
                return 0;
            }

            using (var report = new Report(options.Output))
            {
                try
                {
                    int result = 0;
                    if (options.Scenarios != null || options.Maps.Count > 0) result = new Checker(options, report).Run();
                    if (options.Vehicles.Count > 0) result = Math.Max(result, new VehicleChecker(options, report).Run());
                    return result;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
                {
                    report.Line("確かめを続けられませんでした: " + ex.Message);
                    return 2;
                }
            }
        }
    }

    /// <summary>コマンドラインの指定です。</summary>
    internal sealed class Options
    {
        public const string Usage =
@"BveShadow.RouteProfileCheck.exe [--scenarios <フォルダー>] [--map <マップ>]... [--profile <路線の指定>]... [--vehicle <車両ファイル>]... [ほかの指定]

  --scenarios <フォルダー>   シナリオのフォルダー。中のシナリオを全部読み、「Route =」のマップを確かめます。
  --recurse                  --scenarios の下のフォルダーのシナリオも読みます。
  --map <パス>               シナリオに書いていないマップも確かめます (ファイル名に * を使えます。何度でも)。
  --profile <パス>           路線の指定のファイル (何度でも)。BveShadow.user.txt は L4、BveShadow.txt と BveShadow.*.txt は L1、
                             ほかは L2 (BveShadow.Routes) として読みます。マップのフォルダーの BveShadow.txt (L1) はいつも探します。
  --extension <フォルダー>   拡張機能のフォルダー。BveShadow.Routes の下 (L2)、BveShadow.user.txt (L4)、BveShadow.rules.txt (L3) も読みます。
  --rules <パス>             BveShadow.rules.txt (L3) を読みます。
  --filter <パターン>        マップかシナリオのパスの末尾がこのパターンに当たるものだけを確かめます (何度でも)。例 ""nanakuro\KTKH\*.txt""
  --out <パス>               結果をこのファイルにも書きます (UTF-8)。
  --window <m>               範囲の端の前後に手がかりを並べる長さ (既定 300 m)。
  --wall <パターン>          トンネルの壁とみなす Repeater のキー (既定 Wall*)。
  --structures               Structure が当たったモデルと材質を 1 つずつ書きます。
  --all-stations             範囲の端に使っていない駅も、停止位置のマップごとのずれを書きます。
  --emit-fixtures <フォルダー> マップごとの駅の表 (駅名, 距離程, 通過) を CSV で書きます (単体試験の Fixtures/Routes と同じ形)。
  --fixture-prefix <フォルダー名>=<頭>  駅の表のファイル名の頭を、マップのフォルダー名から替えます (例 都営浅草線・京急本線=Toei)。

  車両の灯火の指定 (docs/vehicle-syntax.md) を確かめるとき:
  --vehicle <車両ファイル>    車両ファイル (何度でも)。車両のフォルダーと 1 つ上の BveShadow.Vehicle.txt と、--extension の
                             BveShadow.Vehicles (プリセットを含む) と BveShadow.user.txt を探し、BveShadow と同じ順で解きます。
                             --extension があれば、BveShadow.dll に同梱のプリセットも使います (同じ名前のファイルがあればそちら)。
  --vehicle-profile <パス>    車両の灯火の指定のファイルを足します (何度でも)。BveShadow.user.txt は V4、BveShadow.Vehicle*.txt は V1、
                             Presets フォルダーのファイルは V0 (同じ名前のプリセットの代わり)、ほかは V2 (BveShadow.Vehicles) として読みます。
  --vehicle-out <フォルダー>  パネルの部品の表 (CSV) と、指定の無い車両の下書きを書きます。
  --x86                      入口の ATS を Ats32 (Ats) で選びます (既定は BVE 6 と同じ Ats64)。";

        public string Scenarios;
        public bool Recurse;
        public readonly List<string> Maps = new List<string>();
        public readonly List<string> Profiles = new List<string>();
        public string Extension;
        public string Rules;
        public readonly List<string> Filters = new List<string>();
        public string Output;
        public double Window = 300;
        public string WallPattern = "Wall*";
        public bool ShowStructures;
        public bool AllStations;
        public string FixtureDirectory;
        public readonly Dictionary<string, string> FixturePrefixes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Vehicles = new List<string>();
        public readonly List<string> VehicleProfiles = new List<string>();
        public string VehicleOutput;
        public bool Vehicle32Bit;
        public bool Help;

        public static bool TryParse(string[] args, out Options options, out string error)
        {
            options = new Options();
            error = null;
            for (int i = 0; i < args.Length; i++)
            {
                string name = args[i];
                string value = null;
                bool needsValue = name != "--recurse" && name != "--structures" && name != "--all-stations" && name != "--x86" && name != "--help" && name != "-h" && name != "/?";
                if (needsValue)
                {
                    if (i + 1 >= args.Length)
                    {
                        error = $"{name} の値がありません。";
                        return false;
                    }
                    value = args[++i];
                }
                switch (name)
                {
                    case "--scenarios": options.Scenarios = value; break;
                    case "--recurse": options.Recurse = true; break;
                    case "--map": options.Maps.Add(value); break;
                    case "--profile": options.Profiles.Add(value); break;
                    case "--extension": options.Extension = value; break;
                    case "--rules": options.Rules = value; break;
                    case "--filter": options.Filters.Add(value); break;
                    case "--out": options.Output = value; break;
                    case "--wall": options.WallPattern = value; break;
                    case "--structures": options.ShowStructures = true; break;
                    case "--all-stations": options.AllStations = true; break;
                    case "--emit-fixtures": options.FixtureDirectory = value; break;
                    case "--vehicle": options.Vehicles.Add(value); break;
                    case "--vehicle-profile": options.VehicleProfiles.Add(value); break;
                    case "--vehicle-out": options.VehicleOutput = value; break;
                    case "--x86": options.Vehicle32Bit = true; break;
                    case "--help":
                    case "-h":
                    case "/?":
                        options.Help = true;
                        break;
                    case "--window":
                        if (!double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out options.Window) || options.Window < 0)
                        {
                            error = "--window には 0 以上の数を書きます。";
                            return false;
                        }
                        break;
                    case "--fixture-prefix":
                        int eq = value.IndexOf('=');
                        if (eq <= 0)
                        {
                            error = "--fixture-prefix は <フォルダー名>=<頭> の形で書きます。";
                            return false;
                        }
                        options.FixturePrefixes[value.Substring(0, eq).Trim()] = value.Substring(eq + 1).Trim();
                        break;
                    default:
                        error = $"知らない指定「{name}」です。";
                        return false;
                }
            }
            if (!options.Help && options.Scenarios is null && options.Maps.Count == 0 && options.Vehicles.Count == 0)
            {
                error = "--scenarios か --map か --vehicle を書いてください。";
                return false;
            }
            return true;
        }
    }

    /// <summary>結果を画面とファイル (--out) に書きます。</summary>
    internal sealed class Report : IDisposable
    {
        private readonly StreamWriter File;

        public Report(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            string full = Path.GetFullPath(path);
            string directory = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File = new StreamWriter(full, false, new UTF8Encoding(true)) { NewLine = "\r\n" };
        }

        public void Line(string text = "")
        {
            Console.WriteLine(text);
            File?.WriteLine(text);
        }

        public void Dispose() => File?.Dispose();
    }
}
