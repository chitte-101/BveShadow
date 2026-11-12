using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using BveShadow.Core;

namespace BveShadow
{
    /// <summary>
    /// 起動時の PC の様子の確かめです (SystemRequirements)。
    /// - 読み込み時: 別のスレッドで PC の様子を調べ始めます (SpecProbe)。BVE の起動は待たせません。
    /// - Tick とフレームの描き始め: 調べ終えていれば 1 回だけ判定し、ログに 1 行書きます。そのあとは真偽を 1 つ見るだけです。
    /// - 最初のシナリオの読み込み: 調べ終えるのを最大 3 秒待ち、知らせることがあれば BVE の読み込みエラーの一覧に 1 回出します。
    /// 影を出せない GPU では、この起動の間は影を切ります。目安に届かない PC では、画質を「低」で始めます
    /// (BveShadow.ini で medium 以外を選んでいるとき、画質がまとめて決める項目 (Cascades など) を ini に書いているとき、
    /// SpecCheck = notice のとき、運転中に画質を選んだあとは、そのままにします)。
    /// </summary>
    internal sealed partial class ShadowExtension
    {
        /// <summary>シナリオの読み込みで、調べ終えるのを待つ長さ [ms] です。</summary>
        private const int SpecWaitMs = 3000;

        /// <summary>一時停止の画面の「この PC」の行の id と並びです (影の画質 (40) のすぐ下)。</summary>
        private const string SpecRowId = RuntimeItemCatalog.Prefix + ".spec";
        private const int SpecRowOrder = 41;

        private Task<PcSpecs> SpecTask;

        /// <summary>結果を使い終えたかどうかです (SpecCheck = off のときと、調べられなかったときも真)。</summary>
        private bool SpecHandled;

        private PcSpecs Specs;
        private SpecVerdict SpecResult;

        /// <summary>目安に届かないので選んだ画質です。選んでいなければ null です。</summary>
        private string SpecStartedQuality;

        /// <summary>BVE の読み込みエラーの一覧に出す知らせです。無ければ null です。</summary>
        private string SpecNotice;
        private bool SpecNoticeShown;

        /// <summary>影を出せない GPU なので、この起動の間は影を切るかどうかです。IsActive が見ます。</summary>
        private bool SpecBlocked;

        /// <summary>「この PC」の行を登録し終えたか、登録しないと決めたかどうかです。</summary>
        private bool SpecRowDone;

        /// <summary>拡張機能の読み込み時に呼びます。SpecCheck = off なら何もしません。</summary>
        private void StartSpecCheck()
        {
            if (FileSettings.SpecCheck == "off")
            {
                SpecHandled = true;
                Log.Write("BveShadow.ini の SpecCheck = off なので、PC の様子を調べません。");
                return;
            }
            try
            {
                SpecTask = Task.Run((Func<PcSpecs>)SpecProbe.Detect);
            }
            catch (Exception ex)
            {
                SpecHandled = true;
                Log.Write("PC の様子を調べられませんでした。", ex);
            }
        }

        /// <summary>Tick とフレームの描き始めに呼びます。調べ終えていれば、1 回だけ判定して当てます。</summary>
        private void UpdateSpecCheck()
        {
            if (SpecHandled) return;
            if (SpecTask is null || !SpecTask.IsCompleted) return;
            HandleSpecResult();
        }

        private void HandleSpecResult()
        {
            SpecHandled = true;
            PcSpecs specs;
            try
            {
                specs = SpecTask.Result;
            }
            catch (Exception ex)
            {
                Log.Write("PC の様子を調べられませんでした。", ex);
                return;
            }

            Specs = specs;
            SpecResult = SystemRequirements.Evaluate(specs);
            Log.Write(SystemRequirements.LogLine(specs, SpecResult));

            if (SpecResult.Tier == SpecTier.Unsupported)
            {
                SpecBlocked = true;
                Log.Write("この GPU では影を出せないので、BVE を閉じるまで影を切ります。");
            }
            else if (SpecResult.Tier == SpecTier.BelowMinimum)
            {
                SpecStartedQuality = FileSettings.SpecCheck == "notice" ? null
                    : SystemRequirements.StartQuality(SpecResult.Tier, FileSettings.Quality, QualityChosenAtRuntime(),
                        SystemRequirements.SetsQualityKeys(FileSettings));
                if (SpecStartedQuality != null)
                {
                    // 一時停止の画面で選んだのと同じ、運転中の値にします。「設定ファイルの値に戻す」で ini の画質に戻ります。
                    Override("Quality", SpecStartedQuality);
                    Log.Write($"PC が目安に届かないので、影の画質を「{SystemRequirements.QualityLabel(SpecStartedQuality)}」で始めます。");
                }
                else
                {
                    Log.Write("PC が目安に届きませんが、選んである影の画質のままにします。");
                }
            }
            // BveShadowBenchmark.exe は 64 ビットの SlimDX (BVE Trainsim 6 と一緒に入るもの) で動きます。32 ビットの BVE 5.8 では、そう書き添えます。
            SpecNotice = SystemRequirements.NoticeText(SpecResult, SpecStartedQuality, CurrentRaw("Quality"), Environment.Is64BitProcess);
        }

        /// <summary>運転中に画質を選んだかどうかです (まだ当てていない選択を含みます)。</summary>
        private bool QualityChosenAtRuntime()
        {
            if (PendingOverrides.ContainsKey("Quality")) return true;
            foreach (KeyValuePair<string, string> pair in RuntimeOverrides)
                if (pair.Key.Equals("Quality", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>
        /// シナリオを読み終えたときに呼びます。調べ終えていなければ最大 3 秒待ち、知らせることがあれば、
        /// BVE の起動ごとに 1 回だけ、BVE の読み込みエラーの一覧に出します。
        /// </summary>
        private void ShowSpecNotice()
        {
            if (!SpecHandled && SpecTask != null && !SpecTask.IsCompleted)
            {
                long start = Stopwatch.GetTimestamp();
                try
                {
                    SpecTask.Wait(SpecWaitMs);
                }
                catch (Exception)
                {
                }
                double waited = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
                Log.Write(SpecTask.IsCompleted
                    ? $"PC の様子を調べ終えるのを、シナリオの読み込みで {waited:0} ms 待ちました。"
                    : $"PC の様子を {SpecWaitMs / 1000} 秒で調べ終えなかったので、待たずに続けます。");
            }
            UpdateSpecCheck();
            if (SpecNotice is null || SpecNoticeShown) return;
            SpecNoticeShown = true;
            Log.Write("知らせ: " + SpecNotice);
            ThrowLoadErrorText(SpecNotice, string.Empty, 0, 0);
        }

        /// <summary>
        /// 一時停止の画面 (版 2 の hub) の「影と光」に、読むだけの行「この PC」を 1 つ出します。知らせることがあるときだけです。
        /// RegisterStatus の無い hub では出しません。UpdateVisualToolRegistration から呼びます。
        /// </summary>
        private void UpdateSpecRow()
        {
            if (SpecRowDone || !SpecHandled) return;
            SpecRowDone = true;
            string text = SystemRequirements.StatusText(SpecResult, SpecStartedQuality);
            if (text is null) return;
            if (!VisualToolBridge.RegisterStatus(SpecRowId, "この PC", () => text)) return;
            VisualToolBridge.Describe(SpecRowId, RuntimeItemCatalog.ShadowGroup, RuntimeItemCatalog.LevelBasic, SpecRowOrder, "", SystemRequirements.StatusHelp);
        }

        /// <summary>scene.txt に書く PC の様子の 1 行です。</summary>
        private string DescribeSpecForCapture()
        {
            if (SpecResult != null) return SystemRequirements.SceneLine(Specs, SpecResult, SpecStartedQuality);
            return FileSettings.SpecCheck == "off" ? "PC: SpecCheck = off なので調べていません" : "PC: 調べられませんでした";
        }
    }
}
