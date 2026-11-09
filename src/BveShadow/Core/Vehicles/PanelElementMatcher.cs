using System;
using System.Collections.Generic;

using BveShadow.Core.Profile;

namespace BveShadow.Core.Vehicles
{
    /// <summary>パネルファイルの節と、実行時の部品の結び付きです (PanelElementMatcher の結果)。シナリオを開いたときに 1 回作り、そのあとは書き換えません。</summary>
    public sealed class PanelMatch
    {
        private readonly int[] ElementOfSection;
        private readonly int[] SectionOfElement;

        internal PanelMatch(PanelFile file, IReadOnlyList<PanelElementInfo> elements, int[] elementOfSection, int[] sectionOfElement)
        {
            File = file;
            Elements = elements ?? new PanelElementInfo[0];
            ElementOfSection = elementOfSection;
            SectionOfElement = sectionOfElement;
            var unmatchedSections = new List<PanelSection>();
            var unmatchedElements = new List<int>();
            if (file != null)
                foreach (PanelSection section in file.Sections)
                {
                    if (ElementOfSection[section.Index] >= 0) MatchedCount++;
                    else if (section.CreatesElement) unmatchedSections.Add(section);
                }
            for (int i = 0; i < SectionOfElement.Length; i++)
                if (SectionOfElement[i] < 0) unmatchedElements.Add(i);
            UnmatchedSections = unmatchedSections;
            UnmatchedElements = unmatchedElements;
        }

        public PanelFile File { get; }
        public IReadOnlyList<PanelElementInfo> Elements { get; }

        /// <summary>部品と結べた節の数です ([This] も含む)。</summary>
        public int MatchedCount { get; }

        /// <summary>部品になるはずなのに、BVE の部品が見つからない節です (画像が無い・節の誤りなど)。ログの表に「BVE の部品が見つかりません」と書きます。</summary>
        public IReadOnlyList<PanelSection> UnmatchedSections { get; }

        /// <summary>どの節とも結べなかった部品の番号です。</summary>
        public IReadOnlyList<int> UnmatchedElements { get; }

        /// <summary>節と結んだ部品の番号 (Elements の添字) です。結べなければ -1 です。</summary>
        public int ElementOf(PanelSection section)
        {
            if (section is null || section.Index < 0 || section.Index >= ElementOfSection.Length) return -1;
            return ElementOfSection[section.Index];
        }

        /// <summary>部品と結んだ節です。結べなければ null です。</summary>
        public PanelSection SectionOf(int element)
        {
            if (File is null || element < 0 || element >= SectionOfElement.Length) return null;
            int index = SectionOfElement[element];
            return index < 0 ? null : File.Sections[index];
        }
    }

    /// <summary>
    /// パネルファイルの節と実行時の部品を突き合わせます (車両の仕様 8.4)。BVE は読み終えた部品を Layer で不安定に並べ替えるので、部品の並びの順は使いません。
    /// <para>
    /// 結ぶ条件: 種類が同じ、Subject が atsN どうしなら添字が同じ (atsN とほかの値は結ばない)、昼の画像 (無ければ夜の画像) の整えたフルパスが同じ。
    /// 条件に合う部品が何個もあるとき (タイルに分けた絵、同じ画像を 2 か所に置いたもの) は、Layer・位置・夜の画像・Subject の名前が合うものを選び、
    /// 同じ点なら部品の並びの先のものを使います。節はファイルの順に見るので、同じ組が何個もあれば出てきた順に 1 つずつ結びます。
    /// </para>
    /// <para>
    /// 【未確認 U3】ImageRectangle の位置が Location と同じか、[This] が Subject = true の PilotLamp として一覧に入るか。
    /// 位置と Layer は結ぶ条件にせず、選ぶときの手がかりにだけ使うので、どちらが違っても結び付きは変わりません。
    /// </para>
    /// 読み込み時にだけ使います。
    /// </summary>
    public static class PanelElementMatcher
    {
        private const int LayerScore = 8;
        private const int LocationScore = 4;
        private const int NightScore = 2;
        private const int SubjectScore = 1;
        private const int KnownKindScore = 1;

        /// <summary>突き合わせます。file か elements が null なら、何も結ばない結果を返します。</summary>
        public static PanelMatch Match(PanelFile file, IReadOnlyList<PanelElementInfo> elements)
        {
            int sectionCount = file?.Sections.Count ?? 0;
            int elementCount = elements?.Count ?? 0;
            var elementOfSection = new int[sectionCount];
            var sectionOfElement = new int[elementCount];
            for (int i = 0; i < sectionCount; i++) elementOfSection[i] = -1;
            for (int i = 0; i < elementCount; i++) sectionOfElement[i] = -1;
            if (file is null || elements is null) return new PanelMatch(file, elements, elementOfSection, sectionOfElement);

            // 部品の画像のパスを、比べる前に 1 回だけ整えます。
            var day = new string[elementCount];
            var night = new string[elementCount];
            for (int i = 0; i < elementCount; i++)
            {
                day[i] = Clean(elements[i]?.DaytimeImagePath);
                night[i] = Clean(elements[i]?.NighttimeImagePath);
            }

            // 部品になる節をファイルの順に結び、最後に [This] (背景の絵が Subject = true の PilotLamp になる、と読める) を結びます。
            foreach (PanelSection section in file.Sections)
                if (section.CreatesElement) Bind(section, elements, day, night, elementOfSection, sectionOfElement);
            foreach (PanelSection section in file.Sections)
                if (section.Kind == PanelSectionKind.This) Bind(section, elements, day, night, elementOfSection, sectionOfElement);

            return new PanelMatch(file, elements, elementOfSection, sectionOfElement);
        }

        private static void Bind(PanelSection section, IReadOnlyList<PanelElementInfo> elements, string[] day, string[] night, int[] elementOfSection, int[] sectionOfElement)
        {
            string sectionDay = Clean(section.DaytimeImagePath);
            string sectionNight = Clean(section.NighttimeImagePath);
            string sectionKey = sectionDay ?? sectionNight;
            bool isThis = section.Kind == PanelSectionKind.This;
            // 背景の絵の無い [This] は、部品にならないとみなします。
            if (isThis && sectionKey is null) return;
            PanelElementKind kind = isThis ? PanelElementKind.PilotLamp : section.ElementKind.Value;
            PanelSubjectArray array = isThis ? PanelSubjectArray.AlwaysTrue : PanelSubject.ArrayOf(section.SubjectName);

            int best = -1, bestScore = -1;
            for (int i = 0; i < elements.Count; i++)
            {
                if (sectionOfElement[i] >= 0) continue;
                PanelElementInfo element = elements[i];
                if (element is null) continue;
                if (element.Kind.HasValue && element.Kind.Value != kind) continue;
                if (!SameSubject(array, isThis ? 0 : section.SubjectIndex, element)) continue;
                string elementKey = day[i] ?? night[i];
                if (!SamePath(sectionKey, elementKey)) continue;

                int score = 0;
                if (!isThis && Math.Abs(section.Layer - element.Layer) < 1e-6) score += LayerScore;
                if (!isThis && element.HasLocation && section.X == element.X && section.Y == element.Y) score += LocationScore;
                if (SamePath(sectionNight, night[i])) score += NightScore;
                if (array != PanelSubjectArray.Ats && element.SubjectArray == array && element.SubjectIndex == section.SubjectIndex) score += SubjectScore;
                if (element.Kind.HasValue) score += KnownKindScore;
                if (score > bestScore)
                {
                    best = i;
                    bestScore = score;
                }
            }
            if (best < 0) return;
            elementOfSection[section.Index] = best;
            sectionOfElement[best] = section.Index;
        }

        /// <summary>
        /// Subject が合うかどうかです。atsN どうしは添字まで同じときだけ、atsN とほかの値は合いません。
        /// ほかの値どうしは、どちらかが Other (BveEx の側で見分けられなかった) なら合うとし、両方が分かっていれば同じ配列のときだけ合うとします。
        /// hour・min・sec のように 1 つの配列を添字で分けているかもしれない値があるので、ほかの値の添字は結ぶ条件にしません。
        /// </summary>
        private static bool SameSubject(PanelSubjectArray array, int index, PanelElementInfo element)
        {
            bool sectionAts = array == PanelSubjectArray.Ats;
            if (sectionAts != element.IsAts) return false;
            if (sectionAts) return index == element.SubjectIndex;
            if (array == PanelSubjectArray.Other || element.SubjectArray == PanelSubjectArray.Other) return true;
            return array == element.SubjectArray;
        }

        private static bool SamePath(string a, string b)
        {
            if (a is null || b is null) return a is null && b is null;
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        private static string Clean(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            return PathPattern.Normalize(path);
        }
    }
}
