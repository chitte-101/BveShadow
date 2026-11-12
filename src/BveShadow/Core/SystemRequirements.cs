using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace BveShadow.Core
{
    /// <summary>GPU (アダプター) 1 枚の様子です。</summary>
    public sealed class GpuAdapterInfo
    {
        public string Name = string.Empty;
        public int VendorId;
        public int DeviceId;

        /// <summary>専用の VRAM [MB] です。分からなければ -1 です。</summary>
        public long DedicatedMB = -1;

        /// <summary>共有のメモリ [MB] です。分からなければ -1 です。</summary>
        public long SharedMB = -1;
    }

    /// <summary>
    /// 起動時に 1 回だけ調べた PC の様子です。調べる処理 (SpecProbe) は本体の側にあり、ここは値を持つだけです。
    /// 分からなかった値は 0 か -1 のままにします。
    /// </summary>
    public sealed class PcSpecs
    {
        /// <summary>Direct3D 9 のアダプター 0 (BVE が使うもの) の性能を読めたかどうかです。偽なら、GPU の判定をしません。</summary>
        public bool CapsRead;

        /// <summary>BVE が使う GPU です。VRAM は DXGI か登録情報から埋めます。</summary>
        public GpuAdapterInfo Gpu = new GpuAdapterInfo();

        /// <summary>ほかの GPU です (ノート PC の、もう 1 枚の GPU など)。</summary>
        public List<GpuAdapterInfo> OtherGpus = new List<GpuAdapterInfo>();

        /// <summary>シェーダーの版です。3.0 なら 30 です。</summary>
        public int PixelShader;
        public int VertexShader;

        /// <summary>テクスチャの大きさの上限 [px] です (幅と高さの小さいほう)。</summary>
        public int MaxTextureSize;

        /// <summary>R32F の描画先テクスチャを作れるかどうかです。</summary>
        public bool FloatTarget;

        /// <summary>D24X8 の深度バッファーを作れるかどうかです。</summary>
        public bool DepthTarget;

        public string CpuName = string.Empty;

        /// <summary>論理プロセッサーの数 (スレッド数) です。</summary>
        public int LogicalCores;

        /// <summary>メモリ [MB] です。分からなければ -1 です。</summary>
        public long RamMB = -1;

        /// <summary>Windows の名前と build です (例: Windows 11 (26100))。</summary>
        public string Windows = string.Empty;

        /// <summary>調べるのにかかった時間 [ms] です。</summary>
        public double DetectMs;
    }

    /// <summary>判定の結果です。</summary>
    public enum SpecTier
    {
        /// <summary>判定できません (GPU を見分けられない、性能を読めない)。知らせは出しません。</summary>
        Unknown,

        /// <summary>BveShadow が影を出すのに要るものが足りません。影を切ります。</summary>
        Unsupported,

        /// <summary>最低限の目安 (画質「低」を 60 fps の 1/4 の時間で描ける) に届きません。画質を「低」で始めます。</summary>
        BelowMinimum,

        /// <summary>最低限を満たします (推奨には届きません)。</summary>
        Minimum,

        /// <summary>推奨 (既定の画質「中」を 60 fps の 1/4 の時間で描ける) を満たします。</summary>
        Recommended,
    }

    /// <summary>GPU の速さの組です (名前から見分けます)。</summary>
    public enum GpuClass
    {
        Unknown,
        BelowMinimum,
        Minimum,
        Recommended,
    }

    /// <summary>判定です。足りないものは、利用者に見せる短い言葉で持ちます。</summary>
    public sealed class SpecVerdict
    {
        public SpecTier Tier;
        public GpuClass Gpu;

        /// <summary>BVE が使う GPU が内蔵の GPU かどうかです。</summary>
        public bool Integrated;

        /// <summary>内蔵の GPU のほかに別の GPU があり、BVE がどちらで描くか分からないかどうかです。</summary>
        public bool Hybrid;

        /// <summary>影を出すのに要るのに無いものです (Unsupported の理由)。</summary>
        public readonly List<string> Missing = new List<string>();

        /// <summary>目安に届かないものです (BelowMinimum の理由)。</summary>
        public readonly List<string> Short = new List<string>();
    }

    /// <summary>
    /// BveShadow の動作の条件 (要るもの、最低限、推奨) です。README、起動時の知らせ、BveShadowBenchmark.exe はここの値と文を使います。
    ///
    /// 最低限と推奨は、ShadowBench で測った画質ごとの時間から決めます。BveShadow の GPU の時間 (95 パーセンタイル) が
    /// 60 Hz の 1 フレーム (16.7 ms) の 1/4 (4.2 ms) に収まる GPU を、画質「低」なら最低限、既定の画質「中」なら推奨とします。
    /// 測った GPU に比べて何分の 1 の速さまでよいかを <see cref="RequiredGpuSpeed"/> で出し、GPU の世代の例 (下の表) に置き換えます。
    /// </summary>
    public static class SystemRequirements
    {
        /// <summary>速さを調べる道具のファイル名です (BVE を起動せずに、BveShadow と同じ描画で画質ごとの fps を測ります)。</summary>
        public const string BenchmarkToolName = "BveShadowBenchmark.exe";

        /// <summary>同梱の BveShadow.ini の画質です (ShadowSettings.Default.Quality と同じ。試験で確かめます)。</summary>
        public const string DefaultQuality = "medium";

        /// <summary>目安より遅い PC で始める画質です。</summary>
        public const string LowQuality = "low";

        // ---- 測った時間 -----------------------------------------------------------------------

        /// <summary>BveShadow に使ってよい時間 [ms] です。60 Hz の 1 フレームの 1/4 です。</summary>
        public const double BudgetMs = 1000.0 / 60.0 / 4.0;

        /// <summary>時間を測った PC です。</summary>
        public const string MeasuredOn = "NVIDIA GeForce RTX 3060 Laptop GPU (VRAM 6 GB)、Core i7-11800H、メモリ 32 GB";

        /// <summary>測った道具と場面です。</summary>
        public const string MeasuredWith = "ShadowBench (tools/ShadowBench/ab.ps1)、昼、走行の区間、1920×1080、各 3 回の中央値";

        /// <summary>画質ごとに測った時間です (MeasuredOn の PC)。low・medium・high・ultra の順です。</summary>
        public static readonly IReadOnlyList<LevelCost> MeasuredCosts = new[]
        {
            new LevelCost("low", 0.83, 1.02, 0.38, 0.48),
            new LevelCost("medium", 0.90, 1.12, 0.43, 0.54),
            new LevelCost("high", 1.00, 1.25, 0.47, 0.60),
            new LevelCost("ultra", 1.10, 1.40, 0.52, 0.66),
        };

        /// <summary>画質の時間です。知らない画質は null です。</summary>
        public static LevelCost CostOf(string quality)
        {
            foreach (LevelCost cost in MeasuredCosts)
                if (string.Equals(cost.Quality, quality, StringComparison.OrdinalIgnoreCase)) return cost;
            return null;
        }

        /// <summary>
        /// その画質を <see cref="BudgetMs"/> に収めるのに要る GPU の速さです。測った GPU を 1 とした割合です (0.25 なら 1/4 の速さでよい)。
        /// </summary>
        public static double RequiredGpuSpeed(string quality)
        {
            LevelCost cost = CostOf(quality);
            return cost is null ? double.NaN : cost.GpuP95Ms / BudgetMs;
        }

        // ---- 要るもの (無ければ影を出せません) -----------------------------------------------------

        /// <summary>頂点シェーダーとピクセルシェーダーの版です (ShaderSet が vs_3_0 と ps_3_0 でコンパイルします)。</summary>
        public const int RequiredShader = 30;

        /// <summary>テクスチャの大きさの上限 [px] の下限です。影マップは解像度をこの上限に合わせて縮めるので、2048 あれば動きます。</summary>
        public const int RequiredTextureSize = 2048;

        /// <summary>影マップのほかに見込む VRAM [MB] です (BVE の景色のテクスチャのための余り)。</summary>
        public const long VramMarginMB = 128;

        /// <summary>
        /// 影マップと画面の大きさの面に使う VRAM [MB] の見込みです。
        /// カスケード 1 枚に 1 テクセルあたり 15 バイト (影マップ R32F 4、深度 4、取り置き 4、ガラスの面 (半分の解像度) 3)、
        /// 遠景の影マップに 12 バイト (R32F 2 枚と深度)、画面 1 画素あたり 40 バイト (影の面、AO、Bloom など) とします。
        /// </summary>
        public static long EstimateShadowMemoryMB(int resolution, int cascades, int farResolution, int screenWidth, int screenHeight)
        {
            double bytes = (double)resolution * resolution * cascades * 15
                + (double)farResolution * farResolution * 12
                + (double)screenWidth * screenHeight * 40;
            return (long)Math.Ceiling(bytes / (1024.0 * 1024.0));
        }

        /// <summary>画質のカスケードの数です (ShadowSettings の Quality と同じ。low と medium は 3 枚、high と ultra は 4 枚)。</summary>
        public static int CascadesOf(string quality)
            => string.Equals(quality, "high", StringComparison.OrdinalIgnoreCase) || string.Equals(quality, "ultra", StringComparison.OrdinalIgnoreCase) ? 4 : 3;

        // ---- 最低限と推奨 -------------------------------------------------------------------------

        public const long MinimumVramMB = 1024;
        public const long RecommendedVramMB = 2048;
        public const int MinimumLogicalCores = 2;
        public const int RecommendedLogicalCores = 4;

        /// <summary>メモリの下限 [MB] です。4 GB の PC は 3.8 GB ほどと出ることがあるので、少し低く見ます。</summary>
        public const long MinimumRamMB = 3500;
        public const long RecommendedRamMB = 7500;

        /// <summary>最低限の GPU の例です (画質「低」が目安の時間に収まる速さ)。</summary>
        public const string MinimumGpuExamples = "GeForce GTX 950 / GTX 1050、Radeon RX 460、Intel Iris Xe、Radeon 680M";

        /// <summary>推奨の GPU の例です (画質「中」が目安の時間に収まる速さ)。</summary>
        public const string RecommendedGpuExamples = "GeForce GTX 970 / GTX 1060 / GTX 1650、Radeon RX 470 / RX 5500、Intel Arc A580";

        /// <summary>README に載せる表の行です (項目、最低限、推奨)。</summary>
        public static readonly IReadOnlyList<string[]> RequirementRows = new[]
        {
            new[] { "Windows", "Windows 10 / 11 (BVE Trainsim 6 と BveEX 2.0 が動くこと)", "同じ" },
            new[] { "GPU", MinimumGpuExamples + " 以上", RecommendedGpuExamples + " 以上" },
            new[] { "GPU の機能", "DirectX 9 のシェーダー 3.0、R32F の描画先", "同じ" },
            new[] { "VRAM", "1 GB (内蔵の GPU は共有のメモリ)", "2 GB" },
            new[] { "CPU", "2 スレッド", "4 スレッド" },
            new[] { "メモリ", "4 GB", "8 GB" },
        };

        // ---- GPU を見分ける -----------------------------------------------------------------------

        private const int Nvidia = 0x10DE;
        private const int Amd = 0x1002;
        private const int Intel = 0x8086;

        private static readonly Regex IntelDiscreteArc = new Regex(@"arc\(tm\)\s*[ab]\d{3}|arc\s*[ab]\d{3}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex AmdIntegrated = new Regex(@"radeon(\(tm\))?\s*graphics|vega\s*\d+\s*graphics|radeon(\(tm\))?\s*\d{3}m\b|radeon(\(tm\))?\s*80[4-6]0s\b|radeon\s*r[2-7]\s*graphics",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Number = new Regex(@"\d{3,4}", RegexOptions.CultureInvariant);

        /// <summary>内蔵の GPU かどうかです。Intel は Arc の A・B 番台のほか、AMD は内蔵の名前、ほかは専用の VRAM が 512 MB 未満で共有のメモリがあるものです。</summary>
        public static bool IsIntegrated(GpuAdapterInfo gpu)
        {
            if (gpu is null) return false;
            string name = gpu.Name ?? string.Empty;
            if (gpu.VendorId == Intel || name.IndexOf("intel", StringComparison.OrdinalIgnoreCase) >= 0)
                return !IntelDiscreteArc.IsMatch(name);
            if (gpu.VendorId == Amd || name.IndexOf("radeon", StringComparison.OrdinalIgnoreCase) >= 0)
                return AmdIntegrated.IsMatch(name);
            if (gpu.VendorId == Nvidia) return false;
            return gpu.DedicatedMB >= 0 && gpu.DedicatedMB < 512 && gpu.SharedMB > 0;
        }

        /// <summary>
        /// GPU の速さの組を、名前 (と分からない名前なら専用の VRAM) から見分けます。
        /// 組は、測った GPU (RTX 3060 Laptop) に比べた速さで分けています: 最低限は約 1/4、推奨は約 1/3 以上です。
        /// </summary>
        public static GpuClass ClassifyGpu(GpuAdapterInfo gpu)
        {
            if (gpu is null) return GpuClass.Unknown;
            string name = (gpu.Name ?? string.Empty).ToLowerInvariant();
            bool integrated = IsIntegrated(gpu);

            if (name.Contains("basic render") || name.Contains("basic display")) return GpuClass.BelowMinimum;

            if (gpu.VendorId == Nvidia || name.Contains("nvidia") || name.Contains("geforce"))
            {
                if (name.Contains("rtx") || name.Contains("titan")) return GpuClass.Recommended;
                int model = ModelAfter(name, "gtx");
                if (model > 0)
                {
                    if (model >= 1600) return GpuClass.Recommended;      // GTX 16xx
                    if (model >= 1000) return model % 100 >= 60 ? GpuClass.Recommended : model % 100 >= 50 ? GpuClass.Minimum : GpuClass.BelowMinimum;
                    if (model >= 900) return model >= 970 ? GpuClass.Recommended : model >= 950 ? GpuClass.Minimum : GpuClass.BelowMinimum;
                    if (model >= 700) return model >= 770 ? GpuClass.Minimum : GpuClass.BelowMinimum;
                    return GpuClass.BelowMinimum;
                }
                model = ModelAfter(name, "mx");
                if (model > 0) return model >= 450 ? GpuClass.Minimum : GpuClass.BelowMinimum;
                if (ModelAfter(name, "gt") > 0) return GpuClass.BelowMinimum;   // GT 730、GT 1030 など
                return ByVram(gpu, integrated);
            }

            if (gpu.VendorId == Amd || name.Contains("radeon") || name.Contains("amd"))
            {
                if (integrated)
                {
                    int model = ModelBefore(name, "m");
                    if (model >= 600 && model < 1000) return GpuClass.Minimum;    // Radeon 680M、780M、890M
                    if (Regex.IsMatch(name, @"80[4-6]0s\b")) return GpuClass.Minimum;
                    return GpuClass.BelowMinimum;                                  // Vega の内蔵、Radeon(TM) Graphics
                }
                if (name.Contains("rx vega") || name.Contains("radeon vii")) return GpuClass.Recommended;
                int rx = ModelAfter(name, "rx");
                if (rx >= 1000) return GpuClass.Recommended;                       // RX 5000〜9000
                if (rx > 0) return rx % 100 >= 70 ? GpuClass.Recommended : rx % 100 >= 60 ? GpuClass.Minimum : GpuClass.BelowMinimum;   // RX 460・560 は最低限、RX 550 は届かない
                if (name.Contains("r9 ")) return GpuClass.Minimum;
                if (name.Contains("r7 ") || name.Contains("r5 ") || name.Contains(" hd ")) return GpuClass.BelowMinimum;
                return ByVram(gpu, integrated);
            }

            if (gpu.VendorId == Intel || name.Contains("intel"))
            {
                if (!integrated)
                {
                    int arc = ModelAfterLetter(name);
                    return arc >= 500 ? GpuClass.Recommended : GpuClass.Minimum;  // A380 は最低限、A580・B580 などは推奨
                }
                if (name.Contains("arc")) return GpuClass.Minimum;                // Core Ultra の内蔵 (Arc Graphics)
                if (name.Contains("iris") && name.Contains("xe")) return GpuClass.Minimum;
                if (name.Contains("iris") || name.Contains("uhd") || name.Contains("hd graphics")) return GpuClass.BelowMinimum;
                return GpuClass.Unknown;
            }

            return ByVram(gpu, integrated);
        }

        /// <summary>名前で見分けられない GPU です。内蔵なら判定しません。専用の VRAM で大まかに分けます。</summary>
        private static GpuClass ByVram(GpuAdapterInfo gpu, bool integrated)
        {
            if (integrated || gpu.DedicatedMB < 0) return GpuClass.Unknown;
            if (gpu.DedicatedMB >= 4096) return GpuClass.Recommended;
            if (gpu.DedicatedMB >= 2048) return GpuClass.Minimum;
            if (gpu.DedicatedMB < MinimumVramMB) return GpuClass.BelowMinimum;
            return GpuClass.Unknown;
        }

        /// <summary>「gtx 1060」のように、言葉のすぐあとの番号です。無ければ 0 です。</summary>
        private static int ModelAfter(string name, string word)
        {
            Match match = Regex.Match(name, @"\b" + word + @"\s*(\d{3,4})", RegexOptions.CultureInvariant);
            return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        }

        /// <summary>「780m」のように、番号のすぐあとに文字が付くものの番号です。無ければ 0 です。</summary>
        private static int ModelBefore(string name, string suffix)
        {
            Match match = Regex.Match(name, @"(\d{3,4})" + suffix + @"\b", RegexOptions.CultureInvariant);
            return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        }

        /// <summary>「a580」「b580」の番号です。無ければ 0 です。</summary>
        private static int ModelAfterLetter(string name)
        {
            Match match = Regex.Match(name, @"\b[ab](\d{3})\b", RegexOptions.CultureInvariant);
            return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        }

        // ---- 判定 -----------------------------------------------------------------------------

        /// <summary>
        /// PC の様子を判定します。resolution と farResolution は ini の Resolution と FarResolution です (VRAM の見込みに使います)。
        /// </summary>
        public static SpecVerdict Evaluate(PcSpecs specs, int resolution, int farResolution)
        {
            var verdict = new SpecVerdict();
            if (specs is null || !specs.CapsRead)
            {
                verdict.Tier = SpecTier.Unknown;
                return verdict;
            }

            GpuAdapterInfo gpu = specs.Gpu ?? new GpuAdapterInfo();
            verdict.Integrated = IsIntegrated(gpu);
            foreach (GpuAdapterInfo other in specs.OtherGpus)
            {
                if (verdict.Integrated && !IsIntegrated(other) && other.DedicatedMB >= MinimumVramMB) verdict.Hybrid = true;
            }
            verdict.Gpu = verdict.Hybrid ? GpuClass.Unknown : ClassifyGpu(gpu);

            // 要るもの
            if (specs.VertexShader < RequiredShader) verdict.Missing.Add("頂点シェーダー 3.0");
            if (specs.PixelShader < RequiredShader) verdict.Missing.Add("ピクセルシェーダー 3.0");
            if (!specs.FloatTarget) verdict.Missing.Add("R32F の描画先");
            if (!specs.DepthTarget) verdict.Missing.Add("D24X8 の深度バッファー");
            if (specs.MaxTextureSize < RequiredTextureSize) verdict.Missing.Add($"{RequiredTextureSize}px のテクスチャ");
            long need = EstimateShadowMemoryMB(resolution, CascadesOf(LowQuality), farResolution, 1920, 1080) + VramMarginMB;
            if (!verdict.Integrated && gpu.DedicatedMB >= 0 && gpu.DedicatedMB < need)
                verdict.Missing.Add($"VRAM (影に約 {need} MB、この GPU は {gpu.DedicatedMB} MB)");
            if (verdict.Missing.Count > 0)
            {
                verdict.Tier = SpecTier.Unsupported;
                return verdict;
            }

            // 最低限
            if (verdict.Gpu == GpuClass.BelowMinimum) verdict.Short.Add($"GPU の速さ ({GpuName(gpu)}。目安は {MinimumGpuExamples} 以上)");
            if (!verdict.Integrated && gpu.DedicatedMB >= 0 && gpu.DedicatedMB < MinimumVramMB)
                verdict.Short.Add($"VRAM ({FormatMB(gpu.DedicatedMB)}。目安は 1 GB 以上)");
            if (specs.LogicalCores > 0 && specs.LogicalCores < MinimumLogicalCores)
                verdict.Short.Add($"CPU ({specs.LogicalCores} スレッド。目安は {MinimumLogicalCores} スレッド以上)");
            if (specs.RamMB >= 0 && specs.RamMB < MinimumRamMB)
                verdict.Short.Add($"メモリ ({FormatRam(specs.RamMB)}。目安は 4 GB 以上)");
            if (verdict.Short.Count > 0)
            {
                verdict.Tier = SpecTier.BelowMinimum;
                return verdict;
            }

            if (verdict.Gpu == GpuClass.Unknown)
            {
                verdict.Tier = SpecTier.Unknown;
                return verdict;
            }

            bool recommended = verdict.Gpu == GpuClass.Recommended
                && (verdict.Integrated || gpu.DedicatedMB < 0 || gpu.DedicatedMB >= RecommendedVramMB)
                && (specs.LogicalCores <= 0 || specs.LogicalCores >= RecommendedLogicalCores)
                && (specs.RamMB < 0 || specs.RamMB >= RecommendedRamMB);
            verdict.Tier = recommended ? SpecTier.Recommended : SpecTier.Minimum;
            return verdict;
        }

        // ---- 画質の決まり ---------------------------------------------------------------------------

        /// <summary>
        /// 始める画質を返します。変えないときは null です。
        /// 最低限に届かない PC だけ「低」で始めます。ただし、BveShadow.ini で既定 (medium) と違う画質を選んでいるときと、
        /// 運転中に画質を選んだあと (一時停止の画面など) は、利用者の選んだ画質のままにします。
        /// </summary>
        public static string StartQuality(SpecTier tier, string fileQuality, bool qualityChosenAtRuntime)
        {
            if (tier != SpecTier.BelowMinimum || qualityChosenAtRuntime) return null;
            if (!string.Equals((fileQuality ?? string.Empty).Trim(), DefaultQuality, StringComparison.OrdinalIgnoreCase)) return null;
            return LowQuality;
        }

        // ---- 文 -----------------------------------------------------------------------------------

        /// <summary>画質の表示名です (一時停止の画面の段と同じ)。</summary>
        public static string QualityLabel(string quality)
        {
            switch ((quality ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "low": return "低";
                case "medium": return "中";
                case "high": return "高";
                case "ultra": return "最高";
                default: return quality ?? string.Empty;
            }
        }

        /// <summary>判定の言葉です (ログと scene.txt)。</summary>
        public static string TierText(SpecVerdict verdict)
        {
            switch (verdict?.Tier ?? SpecTier.Unknown)
            {
                case SpecTier.Recommended: return "推奨を満たします";
                case SpecTier.Minimum: return "最低限を満たします (推奨には届きません)";
                case SpecTier.BelowMinimum: return "最低限に届きません (" + string.Join("、", verdict.Short) + ")";
                case SpecTier.Unsupported: return "影を出せません (無いもの: " + string.Join("、", verdict.Missing) + ")";
                default: return verdict != null && verdict.Hybrid ? "判定しません (GPU が 2 枚あり、BVE がどちらで描くか分かりません)" : "判定しません (GPU を見分けられません)";
            }
        }

        /// <summary>PC の様子の 1 行です。そのまま写して人に見せられる形です。</summary>
        public static string SpecLine(PcSpecs specs)
        {
            if (specs is null) return "PC の様子は分かりません";
            var text = new StringBuilder();
            GpuAdapterInfo gpu = specs.Gpu ?? new GpuAdapterInfo();
            text.Append("GPU: ").Append(GpuName(gpu)).Append(" (");
            if (IsIntegrated(gpu)) text.Append("内蔵");
            else text.Append("VRAM ").Append(gpu.DedicatedMB >= 0 ? FormatMB(gpu.DedicatedMB) : "不明");
            text.Append(")");
            foreach (GpuAdapterInfo other in specs.OtherGpus)
            {
                text.Append("、ほかに ").Append(GpuName(other));
                if (!IsIntegrated(other) && other.DedicatedMB >= 0) text.Append(" (VRAM ").Append(FormatMB(other.DedicatedMB)).Append(")");
            }
            text.Append(" / シェーダー ").Append(ShaderText(specs.PixelShader));
            text.Append(" / CPU: ").Append(string.IsNullOrWhiteSpace(specs.CpuName) ? "不明" : specs.CpuName.Trim());
            if (specs.LogicalCores > 0) text.Append(" (").Append(specs.LogicalCores.ToString(CultureInfo.InvariantCulture)).Append(" スレッド)");
            text.Append(" / メモリ: ").Append(specs.RamMB >= 0 ? FormatRam(specs.RamMB) : "不明");
            if (!string.IsNullOrWhiteSpace(specs.Windows)) text.Append(" / ").Append(specs.Windows.Trim());
            return text.ToString();
        }

        /// <summary>ログの 1 行です。</summary>
        public static string LogLine(PcSpecs specs, SpecVerdict verdict)
            => $"PC の様子 (調べた時間 {specs?.DetectMs ?? 0:0} ms): {SpecLine(specs)}。判定: {TierText(verdict)}。";

        /// <summary>scene.txt の 1 行です。startedQuality は目安に届かないので選んだ画質 (選んでいなければ null) です。</summary>
        public static string SceneLine(PcSpecs specs, SpecVerdict verdict, string startedQuality)
        {
            string line = $"PC: {SpecLine(specs)} / 判定: {TierText(verdict)}";
            if (startedQuality != null) line += $" / 画質を「{QualityLabel(startedQuality)}」で始めました";
            return line;
        }

        /// <summary>
        /// 知らせの文です (BVE の読み込みエラーの一覧に出します)。知らせることが無ければ null です。
        /// startedQuality は「低」で始めたときの画質、keptQuality は利用者の選んだ画質のままにしたときの画質です。
        /// </summary>
        public static string NoticeText(SpecVerdict verdict, string startedQuality, string keptQuality)
        {
            if (verdict is null) return null;
            if (verdict.Tier == SpecTier.Unsupported)
                return $"この GPU では影を出せないので、影を切りました。無いもの: {string.Join("、", verdict.Missing)}。"
                    + $"PC の様子は {BenchmarkToolName} で調べられます。";
            if (verdict.Tier != SpecTier.BelowMinimum) return null;

            string head = $"この PC は BveShadow の目安に届きません。足りないもの: {string.Join("、", verdict.Short)}。";
            string action = startedQuality != null
                ? $"影の画質を「{QualityLabel(startedQuality)}」で始めました。一時停止の画面で変えられます。"
                : $"影の画質は選んだまま (「{QualityLabel(keptQuality)}」) にしています。";
            return head + action + $"合う画質は {BenchmarkToolName} で調べられます。";
        }

        /// <summary>一時停止の画面の「この PC」の行に出す短い文です。知らせることが無ければ null です。</summary>
        public static string StatusText(SpecVerdict verdict, string startedQuality)
        {
            if (verdict is null) return null;
            if (verdict.Tier == SpecTier.Unsupported) return "影を出せません (" + string.Join("、", verdict.Missing) + " がありません)";
            if (verdict.Tier != SpecTier.BelowMinimum) return null;
            return startedQuality != null ? $"目安に届かないので、画質「{QualityLabel(startedQuality)}」で始めました" : "目安に届きません";
        }

        /// <summary>「この PC」の行の説明です (50 文字以内)。</summary>
        public static string StatusHelp => $"合う画質は、{BenchmarkToolName} で調べられます。";

        private static string GpuName(GpuAdapterInfo gpu)
            => string.IsNullOrWhiteSpace(gpu?.Name) ? "不明" : gpu.Name.Trim();

        private static string ShaderText(int version)
            => version <= 0 ? "不明" : (version / 10).ToString(CultureInfo.InvariantCulture) + "." + (version % 10).ToString(CultureInfo.InvariantCulture);

        /// <summary>VRAM の表示です。2 GB 以上は 1 GB 刻み、それより下は 0.5 GB 刻みにし、512 MB 未満は MB で書きます。</summary>
        public static string FormatMB(long mb)
        {
            if (mb < 512) return mb.ToString(CultureInfo.InvariantCulture) + " MB";
            double gb = mb / 1024.0;
            double rounded = gb >= 2 ? Math.Round(gb) : Math.Round(gb * 2) / 2;
            return rounded.ToString("0.#", CultureInfo.InvariantCulture) + " GB";
        }

        /// <summary>メモリの表示です (1 GB 刻み)。</summary>
        public static string FormatRam(long mb)
            => Math.Max(1, Math.Round(mb / 1024.0)).ToString("0", CultureInfo.InvariantCulture) + " GB";
    }

    /// <summary>画質ごとに測った BveShadow の時間 [ms] です (GPU と CPU、平均と 95 パーセンタイル)。</summary>
    public sealed class LevelCost
    {
        public LevelCost(string quality, double gpuMeanMs, double gpuP95Ms, double cpuMeanMs, double cpuP95Ms)
        {
            Quality = quality;
            GpuMeanMs = gpuMeanMs;
            GpuP95Ms = gpuP95Ms;
            CpuMeanMs = cpuMeanMs;
            CpuP95Ms = cpuP95Ms;
        }

        public string Quality { get; }
        public double GpuMeanMs { get; }
        public double GpuP95Ms { get; }
        public double CpuMeanMs { get; }
        public double CpuP95Ms { get; }
    }
}
