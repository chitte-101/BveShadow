using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

using BveTypes.ClassWrappers;

using BveShadow.Core.Vehicles;

namespace BveShadow
{
    /// <summary>
    /// 車両の灯火の診断です (車両の仕様 12 章)。文の組み立ては Core の VehicleReport が受け持ち、ここではファイルとログへ書きます。
    /// - シナリオを開いたとき (VehicleDebug): パネルの部品の表 (diagnostics\vehicle\panel-&lt;車両ファイル名&gt;-&lt;日時&gt;.csv) と、
    ///   指定もプリセットも当たらない車両の下書き (diagnostics\vehicle\draft-&lt;車両ファイル名&gt;.txt) を書きます。
    /// - 毎フレーム (VehicleDebug): 押した ATS キーと、そのあと 1 秒の間に変わったパネルの番号、急行灯・標識灯・尾灯の点灯の変わり目をログに書きます。
    ///   文字列は書くときにだけ作ります。灯の目印は ShadowRenderer (VehicleDebugMarkers) が描きます。
    /// - 調査データ (scene.txt): 前照灯の状態、点いている灯の数、隠している部品の数、灯の原点の出どころを書きます。
    /// </summary>
    internal sealed partial class ShadowExtension
    {
        /// <summary>
        /// 運転台のパネルファイルと実行時の部品を読んだ結果です。HidePanel のある車両と VehicleDebug のときだけ、シナリオを開いたときに 1 回作ります。
        /// </summary>
        private sealed class VehiclePanelView
        {
            /// <summary>パネルファイルです。読めなければ null で、Reason に理由があります。</summary>
            public PanelFile File;
            public string Reason;

            /// <summary>実行時の部品の記述です。読めなければ null で、ElementsError に例外があります。</summary>
            public List<PanelElementInfo> Elements;
            public Exception ElementsError;

            /// <summary>BVE の VehiclePanel の実体と、部品の一覧 (予備の隠し方に使います) です。</summary>
            public object Source;
            public IList List;

            /// <summary>節と部品の突き合わせです。どちらかが読めなければ null です。</summary>
            public PanelMatch Match;

            /// <summary>画像の大きさの求め方です (同じ画像は 1 回だけ読みます)。</summary>
            public Func<string, ImageSize> Sizes;
        }

        /// <summary>古い ini の利用者に、車両の色を使う書き方を 1 回だけ知らせたかどうかです (BVE を閉じるまで)。</summary>
        private bool LoggedHeadlightColorHint;

        /// <summary>パネルファイルと実行時の部品を読み、突き合わせます。読めなかったものは null のままにして、理由を残します。</summary>
        private VehiclePanelView ReadVehiclePanel(Scenario scenario, string panelPath)
        {
            var view = new VehiclePanelView { Sizes = new ImageHeader.Cache().SizeOf };
            view.File = PanelFile.Read(panelPath, out view.Reason);
            try
            {
                view.Elements = ReadPanelElements(scenario, out view.Source, out view.List);
            }
            catch (Exception ex)
            {
                view.Elements = null;
                view.Source = null;
                view.List = null;
                view.ElementsError = ex;
            }
            if (view.File != null && view.Elements != null) view.Match = PanelElementMatcher.Match(view.File, view.Elements);
            return view;
        }

        /// <summary>
        /// VehicleDebug の車両で、シナリオを開いたときに 1 回呼びます。部品の表と下書きを書き、キーとパネルの変化を見る部品を作り、
        /// 灯の目印を描く灯を描画へ渡します。
        /// </summary>
        private void StartVehicleDebug(VehicleSession session)
        {
            WriteVehicleDebugFiles(session);

            HeadlightStatePlan state = session.Plan.HeadlightState;
            bool watch = state != null && session.State.UsesPanelConditions;
            int keyMask = 0;
            if (watch && state.PowerKey >= 0) keyMask |= 1 << state.PowerKey;
            if (watch && state.BeamKey >= 0) keyMask |= 1 << state.BeamKey;
            session.ChangeLog = new PanelChangeLog(Stopwatch.Frequency, watch ? VehicleReport.StatePanelIndices(state) : new int[0], keyMask, session.AtsKeyCodes);
            Renderer.VehicleMarkerLamps = session.Plan.Lamps;

            Log.Write(session.KeyWatcher != null
                ? "車両の指定 (VehicleDebug): 押した ATS キーと、そのあと 1 秒の間に変わったパネルの番号をログに書きます。"
                    + "画面には灯の位置の目印 (十字と光軸の線) と、前の端の面の枠と車体の中心線を描きます。"
                : "車両の指定 (VehicleDebug): BVE のキーの通知を受けられないので、押した ATS キーは書けません。画面には灯の位置の目印を描きます。");
        }

        /// <summary>パネルの部品の表 (CSV) と、指定もプリセットも当たらない車両の下書きを、diagnostics\vehicle に書きます。</summary>
        private void WriteVehicleDebugFiles(VehicleSession session)
        {
            VehicleIdentity identity = session.Identity;
            VehiclePanelView view = session.Panel;
            string directory = Path.Combine(Capture.FolderPath, "vehicle");
            string stem = VehicleReport.FileStem(identity.VehiclePath);
            try
            {
                Directory.CreateDirectory(directory);
                if (view?.File != null)
                {
                    string csvPath = Path.Combine(directory, "panel-" + stem + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".csv");
                    File.WriteAllText(csvPath, VehicleReport.PanelCsv(view.File, view.Match, session.Hides, view.Sizes), new UTF8Encoding(true));
                    Log.Write($"車両の指定 (VehicleDebug): 運転台の部品の表を書きました: {csvPath}");
                }
                else
                {
                    Log.Write("車両の指定 (VehicleDebug): パネルファイルを読めなかったので、運転台の部品の表は書きません。");
                }

                if (!session.Plan.HasAnyProfile)
                {
                    string draftPath = Path.Combine(directory, "draft-" + stem + ".txt");
                    string draft = VehicleReport.Draft(identity, view?.File, view?.Match, view?.Sizes, VehicleReport.PresetNearMisses(session.Plan, identity), DateTime.Now);
                    File.WriteAllText(draftPath, draft, new UTF8Encoding(true));
                    Log.Write($"車両の指定 (VehicleDebug): この車両に当たる指定が無いので、指定の下書きを書きました: {draftPath}");
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                Log.Write("車両の指定 (VehicleDebug): 調査のファイルを書けませんでした。", ex);
            }
        }

        /// <summary>
        /// VehicleDebug の毎フレームの処理です (UpdateVehicleFrame から、状態を決めたあとに呼びます)。押した ATS キーとそのあと 1 秒の間に変わった
        /// パネルの番号、急行灯・標識灯・尾灯の点灯の変わり目をログに書きます。文字列は書くときにだけ作るので、ふだんは確保しません。
        /// </summary>
        private void NoteVehicleDebugFrame(VehicleSession session, int[] panel, VehicleLightState state)
        {
            if (session.ChangeLog.Update(panel, session.Keys.PressedMask, Stopwatch.GetTimestamp(), out string report))
                Log.Write(VehicleLocationText() + "車両の指定 (VehicleDebug): " + report);

            int previousLit = session.PreviousLitMask;
            session.PreviousLitMask = state.LitMask;
            if (!state.LitChanged) return;
            int changed = state.LitMask ^ previousLit;
            LampPlan[] lamps = session.Plan.Lamps;
            var lit = new List<string>();
            var unlit = new List<string>();
            for (int i = 0; i < lamps.Length && i < 31; i++)
            {
                if ((changed & (1 << i)) == 0 || lamps[i].Type == LampType.Headlight) continue;
                string name = lamps[i].Name + (lamps[i].Mirrored ? " (Mirror)" : string.Empty);
                if (state.IsLit(i)) lit.Add(name);
                else unlit.Add(name);
            }
            if (lit.Count > 0) Log.Write(VehicleLocationText() + $"車両の指定 (VehicleDebug): {string.Join("・", lit)} が点きました。");
            if (unlit.Count > 0) Log.Write(VehicleLocationText() + $"車両の指定 (VehicleDebug): {string.Join("・", unlit)} が消えました。");
        }

        /// <summary>ログの行の頭に付ける自列車の距離程です (「12345 m: 」)。読めなければ空です。</summary>
        private string VehicleLocationText()
        {
            try
            {
                return BveHacker.IsScenarioCreated ? BveHacker.Scenario.VehicleLocation.Location.ToString("0", CultureInfo.InvariantCulture) + " m: " : string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        /// <summary>隠す方法の名前です (ログと scene.txt に使います)。</summary>
        private static string PanelHideMethodName(PanelHideMethod method)
            => method == PanelHideMethod.ElementDraw ? "部品の描画を飛ばします"
                : method == PanelHideMethod.PanelList ? "運転台を描く間だけ一覧から抜きます"
                : "割り込めないので隠しません";

        // ---- 調査データ (scene.txt) ----------------------------------------------------------------

        /// <summary>scene.txt に書く、路線の指定と車両の灯火の様子です。車両の分で例外が起きても、路線の分は書きます。</summary>
        private string DescribeCaptureReport()
        {
            string route = DescribeProfileForCapture();
            string vehicle;
            try
            {
                vehicle = DescribeVehicleForCapture();
            }
            catch (Exception ex)
            {
                vehicle = "車両の灯火の様子を書けませんでした: " + ex.Message + Environment.NewLine;
            }
            return DescribeSpecForCapture() + Environment.NewLine + Environment.NewLine + route + Environment.NewLine + vehicle;
        }

        /// <summary>scene.txt の「車両の灯火」の節です (車両の仕様 12.2)。保存するフレームでだけ呼びます。</summary>
        private string DescribeVehicleForCapture()
        {
            VehicleSession session = CurrentVehicle;
            if (session is null)
            {
                string reason = FileSettings.VehicleProfile == "off" ? "BveShadow.ini の VehicleProfile = off なので、車両の灯火の指定を読んでいません。"
                    : VehicleFailed ? "走行中の例外で、このシナリオでは車両の灯火の指定を止めました。"
                    : "このシナリオでは車両の灯火の指定を読んでいません。";
                return VehicleReport.DescribeCapture(null, null, VehicleLightOutput.None, default(VehicleOrigin), null, 0, 0, null, null, reason);
            }
            int mask = session.LastHideMask;
            int hidden = mask > 0 && mask <= session.Hides.AllMask ? session.Hides.IndicesFor(mask).Length : 0;
            string method = session.Hides.IsEmpty ? null : PanelHideMethodName(PanelElementHooks.Method);
            string notUsed = Settings.VehicleProfile == "off" ? "運転中に車両の灯火の指定を切ってあります (前照灯は ini の 2 灯と BveShadow の切り替えです)。" : null;
            return VehicleReport.DescribeCapture(session.Plan, session.State, Renderer.Vehicle, session.Origin, Settings.VehicleOrigin,
                Renderer.LastVehicleGlowCount, hidden, method, session.HeadlightSource, notUsed);
        }
    }
}
