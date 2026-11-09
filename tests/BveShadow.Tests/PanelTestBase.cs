using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using BveShadow.Core.Vehicles;

namespace BveShadow.Tests
{
    /// <summary>
    /// 運転台のパネルファイルを読む試験の土台です。試験の材料は、ここで書いた短いパネルの文だけです。
    /// 実在の車両のパネルの「形」(同じ Subject の大きな光の絵と小さな表示灯、表示灯と光の絵の名前の違い、夜だけ出す光の絵と Subject = true の運転台) を
    /// まねていますが、中身は写していません。画像も読まず、大きさは Sizes で渡します。パスは架空のものです。
    /// </summary>
    public abstract class PanelTestBase : VehicleTestBase
    {
        protected const string Kq1000Panel = @"C:\BveTs\Scenarios\pack\KQ1000\Panel_v\panelA.txt";
        protected const string FwchPanel = @"C:\BveTs\Scenarios\pack\HK1000\Panel\1000\1000F.txt";
        protected const string Kq600Panel = @"C:\BveTs\Scenarios\pack\KQ600\panel.txt";

        /// <summary>京急新1000 の形: BVE4 の見出し、ats45 の DigitalNumber が 2 つ (全画面の光の絵と小さな表示灯)。</summary>
        protected const string Kq1000Text =
            "Version 1.0\r\n"
            + "\r\n"
            + "[This]\r\n"
            + "Resolution = 1700\r\n"
            + "Left   = 11\r\n"
            + "Top    = 11\r\n"
            + "Right  = 2040\r\n"
            + "Bottom = 2040\r\n"
            + "DaytimeImage   = cab.png\r\n"
            + "NighttimeImage = cab_n.png\r\n"
            + "\r\n"
            + "[Needle]\r\n"                      // Element 1
            + "Layer = 3\r\n"
            + "Subject = ats50\r\n"
            + "Location = 830, 1470\r\n"
            + "DaytimeImage   = spd.png\r\n"
            + "Origin = 32, 280\r\n"
            + "\r\n"
            + "[PilotLamp]\r\n"                   // Element 2
            + "Subject = ats32\r\n"
            + "Location = 280,1190\r\n"
            + "DaytimeImage = pl.png\r\n"
            + "Layer = 5\r\n"
            + "\r\n"
            + "[DigitalNumber]\r\n"               // Element 3
            + "Subject = ats46\r\n"
            + "Location = 85, 1030\r\n"
            + "DaytimeImage   =radio.png\r\n"
            + "Interval  = 270\r\n"
            + "Layer = 6\r\n"
            + "\r\n"
            + "[DigitalNumber]\r\n"               // Element 4: 光の絵 (コマ 0 = ロー、1 = ハイ)
            + "Subject = ats45\r\n"
            + "Location = 0, 0\r\n"
            + "DaytimeImage   = hdlight2.png\r\n"
            + "Interval = 2048\r\n"
            + "Layer = 5\r\n"
            + "\r\n"
            + "[DigitalNumber]\r\n"               // Element 5: ハイの表示灯 (同じ ats45)
            + "Subject = ats45\r\n"
            + "Location = 285,1192\r\n"
            + "DaytimeImage   = z.png\r\n"
            + "Interval = 512\r\n"
            + "Layer = 5\r\n"
            + "\r\n"
            + "[Needle]\r\n"                      // Element 6
            + "Subject = bc\r\n"
            + "Location = 1200, 1470\r\n"
            + "DaytimeImage = bc.png\r\n"
            + "Layer = 3\r\n"
            + "\r\n"
            + "[PilotLamp]\r\n"                   // Element 7
            + "Subject = door\r\n"
            + "Location = 640, 1520\r\n"
            + "DaytimeImage = door.png\r\n"
            + "Layer = 5\r\n"
            + "\r\n"
            + "[PilotLamp]\r\n"                   // Element 8
            + "Subject = ats33\r\n"
            + "Location = 330,1190\r\n"
            + "DaytimeImage = pl2.png\r\n"
            + "Layer = 5\r\n";

        /// <summary>阪急1000 の形: 表示灯 HighBeamInd.png・LowBeamInd.png と、パネルの裏 (Layer -1) の光の絵 HighBeam.png・LowBeam.png。コメントは cp932 で書きます。</summary>
        protected const string FwchText =
            "BveTs Instrument Panel 2.00\r\n"
            + "[This]\r\n"
            + "Resolution = 1995\r\n"
            + "Left = 53\r\n"
            + "Top = 50\r\n"
            + "Right = 2048\r\n"
            + "Bottom = 1274\r\n"
            + "DaytimeImage = Panel.png\r\n"
            + "\r\n"
            + "[Needle]\r\n"
            + "Subject = bc\r\n"
            + "Location = 1014 ,1056\r\n"
            + "DaytimeImage = Bc.png\r\n"
            + "Layer = 1\r\n"
            + "\r\n"
            + "[Needle]\r\n"
            + "Subject = mr\r\n"
            + "Location = 1300 ,1056\r\n"
            + "DaytimeImage = Mr.png\r\n"
            + "Layer = 1\r\n"
            + "\r\n"
            + "\r\n"
            + ";ハイビーム\r\n"
            + "[PilotLamp]\r\n"
            + "Subject = ats106\r\n"
            + "Location = 243, 98\r\n"
            + "DaytimeImage = HighBeamInd.png\r\n"
            + "Layer = 3\r\n"
            + "\r\n"
            + ";ロービーム\r\n"
            + "[PilotLamp]\r\n"
            + "Subject = ats103\r\n"
            + "Location = 243, 115\r\n"
            + "DaytimeImage = LowBeamInd.png\r\n"
            + "Layer = 3\r\n"
            + "\r\n"
            + ";ハイビーム\r\n"
            + "[PilotLamp]\r\n"
            + "Subject = ats106\r\n"
            + "Location = 0,0\r\n"
            + "DaytimeImage = HighBeam.png\r\n"
            + "Layer = -1\r\n"
            + "\r\n"
            + ";ロービーム\r\n"
            + "[PilotLamp]\r\n"
            + "Subject = ats103\r\n"
            + "Location = 0,0\r\n"
            + "DaytimeImage = LowBeam.png\r\n"
            + "Layer = -1\r\n"
            + "\r\n"
            + "[PilotLamp]\r\n"
            + "Subject = door\r\n"
            + "Location = 600, 900\r\n"
            + "DaytimeImage = Door.png\r\n"
            + "Layer = 3\r\n"
            + "\r\n"
            + "[DigitalNumber]\r\n"
            + "Subject = ats10\r\n"
            + "Location = 700, 900\r\n"
            + "DaytimeImage = Ats.png\r\n"
            + "Interval = 32\r\n"
            + "Layer = 3\r\n";

        /// <summary>
        /// 京急600 の形: [This] に絵が無く、運転台の絵は Subject = true の PilotLamp。前照灯の光は夜の絵だけ (昼は 4x4 の透明な絵)。
        /// 同じ ats214 のハイの表示灯と、急行灯のスイッチ (ats224) もあります。見出しの後ろのコメントの形 ([Pilotlamp];…) も使います。
        /// </summary>
        protected const string Kq600Text =
            "BveTs Instrument Panel 2.00\r\n"
            + "\r\n"
            + ";視点\r\n"
            + "[This]\r\n"
            + "Resolution = 1600\r\n"
            + "Left = 10\r\n"
            + "Top = 10\r\n"
            + "Right = 2038\r\n"
            + "Bottom = 2038\r\n"
            + "Center = 950, 1200\r\n"
            + "\r\n"
            + ";運転台の絵\r\n"
            + "[PilotLamp]\r\n"                   // Element 1
            + "Subject = true\r\n"
            + "Location = 0, 0\r\n"
            + "DaytimeImage = panel\\main\\cab.png\r\n"
            + "NighttimeImage = panel\\main\\cab_n.png\r\n"
            + "Layer = 1\r\n"
            + "\r\n"
            + ";前照灯下向\r\n"
            + "[PilotLamp]\r\n"                   // Element 2
            + "Subject = ats213\r\n"
            + "Location = 0, 0\r\n"
            + "DaytimeImage = panel\\misc\\null.png\r\n"
            + "NighttimeImage = panel\\misc\\lb.png\r\n"
            + "Layer = 0\r\n"
            + "\r\n"
            + ";前照灯上向\r\n"
            + "[PilotLamp]\r\n"                   // Element 3
            + "Subject = ats214\r\n"
            + "Location = 0, 0\r\n"
            + "DaytimeImage = panel\\misc\\null.png\r\n"
            + "NighttimeImage = panel\\misc\\hb.png\r\n"
            + "Layer = 0\r\n"
            + "\r\n"
            + "[Pilotlamp]\r\n"                   // Element 4
            + "Subject = door\r\n"
            + "Location = 641, 1525\r\n"
            + "DaytimeImage = panel\\misc\\door.png\r\n"
            + "Layer = 2\r\n"
            + "\r\n"
            + "[DigitalNumber];急行灯スイッチ\r\n"  // Element 5
            + "Subject = ats224\r\n"
            + "Location = 1500, 1700\r\n"
            + "DaytimeImage = panel\\misc\\sw_b.png\r\n"
            + "Interval = 64\r\n"
            + "Layer = 2\r\n"
            + "\r\n"
            + "[Pilotlamp];前照灯上向の表示灯\r\n"  // Element 6
            + "Subject = ats214\r\n"
            + "Location = 300, 1400\r\n"
            + "DaytimeImage = panel\\misc\\hb_.png\r\n"
            + "Layer = 2\r\n"
            + "\r\n"
            + "[Needle]\r\n"                      // Element 7
            + "Subject = kmph\r\n"
            + "Location = 900, 1500\r\n"
            + "DaytimeImage = panel\\needle\\spd.png\r\n"
            + "Layer = 3\r\n"
            + "\r\n"
            + "[Needle]\r\n"                      // Element 8
            + "Subject = bc\r\n"
            + "Location = 1100, 1500\r\n"
            + "DaytimeImage = panel\\needle\\bc.png\r\n"
            + "Layer = 3\r\n";

        /// <summary>試験で使う画像の大きさです (ファイル名で引きます)。</summary>
        protected static readonly Dictionary<string, ImageSize> KnownSizes = new Dictionary<string, ImageSize>(StringComparer.OrdinalIgnoreCase)
        {
            { "cab.png", new ImageSize(2048, 2048, ImageFormat.Png) },
            { "cab_n.png", new ImageSize(2048, 2048, ImageFormat.Png) },
            { "spd.png", new ImageSize(64, 512, ImageFormat.Png) },
            { "pl.png", new ImageSize(64, 64, ImageFormat.Png) },
            { "pl2.png", new ImageSize(64, 64, ImageFormat.Png) },
            { "radio.png", new ImageSize(256, 1080, ImageFormat.Png) },
            { "hdlight2.png", new ImageSize(2048, 4096, ImageFormat.Png) },
            { "z.png", new ImageSize(512, 1024, ImageFormat.Png) },
            { "bc.png", new ImageSize(64, 512, ImageFormat.Png) },
            { "door.png", new ImageSize(64, 64, ImageFormat.Png) },
            { "Panel.png", new ImageSize(2048, 1324, ImageFormat.Png) },
            { "Mr.png", new ImageSize(64, 512, ImageFormat.Png) },
            { "HighBeamInd.png", new ImageSize(64, 16, ImageFormat.Png) },
            { "LowBeamInd.png", new ImageSize(64, 16, ImageFormat.Png) },
            { "HighBeam.png", new ImageSize(2048, 1024, ImageFormat.Png) },
            { "LowBeam.png", new ImageSize(2048, 1024, ImageFormat.Png) },
            { "Ats.png", new ImageSize(32, 64, ImageFormat.Png) },
            { "null.png", new ImageSize(4, 4, ImageFormat.Png) },
            { "lb.png", new ImageSize(2048, 2048, ImageFormat.Png) },
            { "hb.png", new ImageSize(2048, 2048, ImageFormat.Png) },
            { "sw_b.png", new ImageSize(32, 128, ImageFormat.Png) },
            { "hb_.png", new ImageSize(128, 32, ImageFormat.Png) },
            { "glow.png", new ImageSize(1024, 1024, ImageFormat.Png) },
        };

        /// <summary>試験の画像の大きさの求め方です。読んだ画像の名前を reads に足します (画像を読みすぎないことを確かめるため)。</summary>
        protected static Func<string, ImageSize> Sizes(List<string> reads = null)
        {
            return path =>
            {
                string name = Path.GetFileName(path ?? string.Empty);
                reads?.Add(name);
                return KnownSizes.TryGetValue(name, out ImageSize size) ? size : ImageSize.Unknown;
            };
        }

        protected static PanelFile Panel(string text, string path) => PanelFile.ParseText(text, path);

        /// <summary>画像の名前で節を探します。</summary>
        protected static PanelSection SectionOf(PanelFile file, string imageName)
            => file.Sections.Single(s => string.Equals(s.ImageName, imageName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(PanelSection.FileNameOf(s.NighttimeImage), imageName, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// BVE が作るはずの部品の一覧をまねます。部品になる節から作り、背景の絵のある [This] は Subject = true の PilotLamp にします。
        /// BVE は読み終えたあと Layer で不安定に並べ替えるので、同じ Layer の中の順を逆にして崩します。Source には節の見出しの行を入れます。
        /// missing に入れた画像の節は、BVE が部品を作らなかったものとして除きます。
        /// </summary>
        protected static List<PanelElementInfo> ElementsOf(PanelFile file, params string[] missing)
        {
            var list = new List<KeyValuePair<int, PanelElementInfo>>();
            foreach (PanelSection section in file.Sections)
            {
                if (section.ImageName != null && missing.Contains(section.ImageName, StringComparer.OrdinalIgnoreCase)) continue;
                if (section.Kind == PanelSectionKind.This)
                {
                    if (section.DaytimeImagePath is null) continue;
                    list.Add(new KeyValuePair<int, PanelElementInfo>(list.Count, new PanelElementInfo
                    {
                        Kind = PanelElementKind.PilotLamp,
                        SubjectArray = PanelSubjectArray.Other,
                        DaytimeImagePath = section.DaytimeImagePath,
                        NighttimeImagePath = section.NighttimeImagePath,
                        HasLocation = true,
                        Layer = double.MinValue,
                        Source = section.HeaderLine,
                    }));
                    continue;
                }
                if (!section.CreatesElement) continue;
                list.Add(new KeyValuePair<int, PanelElementInfo>(list.Count, new PanelElementInfo
                {
                    Kind = section.ElementKind,
                    SubjectArray = section.IsAts ? PanelSubjectArray.Ats : PanelSubjectArray.Other,
                    SubjectIndex = section.SubjectIndex,
                    DaytimeImagePath = section.DaytimeImagePath,
                    NighttimeImagePath = section.NighttimeImagePath,
                    HasLocation = true,
                    X = section.X,
                    Y = section.Y,
                    Layer = section.Layer,
                    Source = section.HeaderLine,
                }));
            }
            return list.OrderBy(p => p.Value.Layer).ThenByDescending(p => p.Key).Select(p => p.Value).ToList();
        }

        /// <summary>部品の番号から、その部品を作った節の見出しの行を引きます。</summary>
        protected static int[] HeaderLines(IReadOnlyList<PanelElementInfo> elements, IEnumerable<int> indices)
            => indices.Select(i => (int)elements[i].Source).OrderBy(n => n).ToArray();
    }
}
