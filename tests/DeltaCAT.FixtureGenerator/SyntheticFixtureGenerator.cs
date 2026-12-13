using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DeltaCAT.FixtureGenerator;

public static class SyntheticFixtureGenerator
{
    private static readonly DateTimeOffset FixedEntryTimestamp =
        new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static IReadOnlyDictionary<string, string> GenerateAllFixtures(string syntheticRootDir)
    {
        var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var kv in GenerateS10Fixtures(Path.Combine(syntheticRootDir, "s10")))
        {
            all[$"s10/{kv.Key}"] = kv.Value;
        }

        foreach (var kv in GenerateS04Fixtures(Path.Combine(syntheticRootDir, "s04")))
        {
            all[$"s04/{kv.Key}"] = kv.Value;
        }

        foreach (var kv in GenerateS08Fixtures(Path.Combine(syntheticRootDir, "s08")))
        {
            all[$"s08/{kv.Key}"] = kv.Value;
        }

        foreach (var kv in GenerateS09Fixtures(Path.Combine(syntheticRootDir, "s09")))
        {
            all[$"s09/{kv.Key}"] = kv.Value;
        }

        foreach (var kv in GenerateS03Fixtures(Path.Combine(syntheticRootDir, "s03")))
        {
            all[$"s03/{kv.Key}"] = kv.Value;
        }

        foreach (var kv in GenerateS04TrackFixtures(Path.Combine(syntheticRootDir, "s04-track")))
        {
            all[$"s04-track/{kv.Key}"] = kv.Value;
        }

        foreach (var kv in GenerateS05Fixtures(Path.Combine(syntheticRootDir, "s05")))
        {
            all[$"s05/{kv.Key}"] = kv.Value;
        }

        foreach (var kv in GenerateS06Fixtures(Path.Combine(syntheticRootDir, "s06")))
        {
            all[$"s06/{kv.Key}"] = kv.Value;
        }

        foreach (var kv in GenerateS07Fixtures(Path.Combine(syntheticRootDir, "s07")))
        {
            all[$"s07/{kv.Key}"] = kv.Value;
        }

        foreach (var kv in GenerateS08AlignFixtures(Path.Combine(syntheticRootDir, "s08-align")))
        {
            all[$"s08-align/{kv.Key}"] = kv.Value;
        }

        foreach (var kv in GenerateN01ToN12Fixtures(Path.Combine(syntheticRootDir, "n01-n12")))
        {
            all[$"n01-n12/{kv.Key}"] = kv.Value;
        }

        foreach (var kv in GenerateP009Fixtures(Path.Combine(syntheticRootDir, "p0-009")))
        {
            all[$"p0-009/{kv.Key}"] = kv.Value;
        }

        foreach (var kv in GenerateMoveFixtures(Path.Combine(syntheticRootDir, "s11-move")))
        {
            all[$"s11-move/{kv.Key}"] = kv.Value;
        }

        foreach (var kv in GenerateAnchorFixtures(Path.Combine(syntheticRootDir, "s12-anchor")))
        {
            all[$"s12-anchor/{kv.Key}"] = kv.Value;
        }

        foreach (var kv in GenerateSectionRevisionFixtures(Path.Combine(syntheticRootDir, "s13-section-revision")))
        {
            all[$"s13-section-revision/{kv.Key}"] = kv.Value;
        }

        return all;
    }

    public static IReadOnlyDictionary<string, string> GenerateP009Fixtures(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);

        string oldZhBody =
            "<w:p><w:r><w:t xml:space=\"preserve\">年份：</w:t></w:r><w:r><w:t>114</w:t></w:r><w:r><w:t>年</w:t></w:r></w:p>\n" +
            "<w:p><w:r><w:t>114年度合併營業收入為新台幣50億元，較去年成長，毛利率為12.5%。</w:t></w:r></w:p>\n" +
            "<w:p><w:r><w:t>單位：新台幣千元</w:t></w:r></w:p>\n" +
            "<w:tbl><w:tblGrid><w:gridCol w:w=\"2400\"/><w:gridCol w:w=\"2400\"/><w:gridCol w:w=\"2400\"/></w:tblGrid>" +
            "<w:tr><w:trPr><w:tblHeader/></w:trPr><w:tc><w:p><w:r><w:t>項目</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>2025</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>2026</w:t></w:r></w:p></w:tc></w:tr>" +
            "<w:tr><w:tc><w:p><w:r><w:t>營業損益</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>(1,100)</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>(1,200)</w:t></w:r></w:p></w:tc></w:tr>" +
            "<w:tr><w:tc><w:p><w:r><w:t>淨利</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>11,000</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>12,345</w:t></w:r></w:p></w:tc></w:tr>" +
            "</w:tbl>";

        string newZhBody =
            "<w:p><w:r><w:t xml:space=\"preserve\">年份：</w:t></w:r><w:r><w:t>115</w:t></w:r><w:r><w:t>年</w:t></w:r></w:p>\n" +
            "<w:p><w:r><w:t>115年度合併營業收入為新台幣56億元，較去年成長，毛利率為13.0%。</w:t></w:r></w:p>\n" +
            "<w:p><w:r><w:t>單位：新台幣千元</w:t></w:r></w:p>\n" +
            "<w:tbl><w:tblGrid><w:gridCol w:w=\"2400\"/><w:gridCol w:w=\"2400\"/><w:gridCol w:w=\"2400\"/></w:tblGrid>" +
            "<w:tr><w:trPr><w:tblHeader/></w:trPr><w:tc><w:p><w:r><w:t>項目</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>2025</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>2026</w:t></w:r></w:p></w:tc></w:tr>" +
            "<w:tr><w:tc><w:p><w:r><w:t>營業損益</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>(1,100)</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>(1,500)</w:t></w:r></w:p></w:tc></w:tr>" +
            "<w:tr><w:tc><w:p><w:r><w:t>淨利</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>11,000</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>13,456</w:t></w:r></w:p></w:tc></w:tr>" +
            "</w:tbl>";

        string oldEnBody =
            "<w:p><w:r><w:t xml:space=\"preserve\">Year: </w:t></w:r><w:r><w:t>2025</w:t></w:r></w:p>\n" +
            "<w:p><w:r><w:t>In 2025, consolidated operating revenue was NT$5.0 billion, growing year-over-year, with a gross margin of 12.5%.</w:t></w:r></w:p>\n" +
            "<w:p><w:r><w:t>Unit: NT$ Thousands</w:t></w:r></w:p>\n" +
            "<w:tbl><w:tblGrid><w:gridCol w:w=\"2400\"/><w:gridCol w:w=\"2400\"/><w:gridCol w:w=\"2400\"/></w:tblGrid>" +
            "<w:tr><w:trPr><w:tblHeader/></w:trPr><w:tc><w:p><w:r><w:t>Metric</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>2025</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>2026</w:t></w:r></w:p></w:tc></w:tr>" +
            "<w:tr><w:tc><w:p><w:r><w:t>Operating Loss</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>(1,100)</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>(1,200)</w:t></w:r></w:p></w:tc></w:tr>" +
            "<w:tr><w:tc><w:p><w:r><w:t>Net Income</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>11,000</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>12,345</w:t></w:r></w:p></w:tc></w:tr>" +
            "</w:tbl>";

        WriteDocxWithNumberingAndStyles(Path.Combine(outputDirectory, "old_zh.docx"), oldZhBody);
        WriteDocxWithNumberingAndStyles(Path.Combine(outputDirectory, "new_zh.docx"), newZhBody);
        WriteDocxWithNumberingAndStyles(Path.Combine(outputDirectory, "old_en.docx"), oldEnBody);

        return FinalizeFixtureDirectory(outputDirectory);
    }

    public static IReadOnlyDictionary<string, string> GenerateN01ToN12Fixtures(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var generated = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        void SaveCase(string caseId, string oldZhBody, string newZhBody, string oldEnBody)
        {
            string caseDir = Path.Combine(outputDirectory, caseId);
            Directory.CreateDirectory(caseDir);
            WriteDocxWithNumberingAndStyles(Path.Combine(caseDir, "old_zh.docx"), oldZhBody);
            WriteDocxWithNumberingAndStyles(Path.Combine(caseDir, "new_zh.docx"), newZhBody);
            WriteDocxWithNumberingAndStyles(Path.Combine(caseDir, "old_en.docx"), oldEnBody);
            foreach (var kv in FinalizeFixtureDirectory(caseDir))
            {
                generated[$"{caseId}/{kv.Key}"] = kv.Value;
            }
        }

        // N01: Split runs "年份：" / "115" / "年" with approved ROC->AD policy -> Year: 2026
        SaveCase(
            "n01",
            "<w:p><w:r><w:t xml:space=\"preserve\">年份：</w:t></w:r><w:r><w:t>114</w:t></w:r><w:r><w:t>年</w:t></w:r></w:p>",
            "<w:p><w:r><w:t xml:space=\"preserve\">年份：</w:t></w:r><w:r><w:t>115</w:t></w:r><w:r><w:t>年</w:t></w:r></w:p>",
            "<w:p><w:r><w:t xml:space=\"preserve\">Year: </w:t></w:r><w:r><w:t>2025</w:t></w:r></w:p>");

        // N02: Split label cell & value cell with multi-layer merged header (Fiscal Year -> 2025 / 2026)
        string BuildN02Table(string zhOrEn, string v2025, string v2026)
        {
            string top1 = zhOrEn == "zh" ? "項目" : "Item";
            string top2 = zhOrEn == "zh" ? "財務年度" : "Fiscal Year";
            string rowLabel = zhOrEn == "zh" ? "營業收入 (NT$ 千元)" : "Operating Revenue (NT$ Thousands)";
            string unitNote = zhOrEn == "zh" ? "單位：新台幣千元" : "Unit: NT$ Thousands";
            return
                $"<w:p><w:r><w:t>{unitNote}</w:t></w:r></w:p>\n" +
                "<w:tbl>" +
                "<w:tblPr><w:tblW w:w=\"7200\" w:type=\"dxa\"/></w:tblPr>" +
                "<w:tblGrid><w:gridCol w:w=\"2400\"/><w:gridCol w:w=\"2400\"/><w:gridCol w:w=\"2400\"/></w:tblGrid>" +
                "<w:tr><w:trPr><w:tblHeader/></w:trPr>" +
                $"<w:tc><w:tcPr><w:tcW w:w=\"2400\" w:type=\"dxa\"/><w:vMerge w:val=\"restart\"/></w:tcPr><w:p><w:r><w:t>{top1}</w:t></w:r></w:p></w:tc>" +
                $"<w:tc><w:tcPr><w:tcW w:w=\"4800\" w:type=\"dxa\"/><w:gridSpan w:val=\"2\"/></w:tcPr><w:p><w:r><w:t>{top2}</w:t></w:r></w:p></w:tc></w:tr>" +
                "<w:tr><w:trPr><w:tblHeader/></w:trPr>" +
                "<w:tc><w:tcPr><w:tcW w:w=\"2400\" w:type=\"dxa\"/><w:vMerge/></w:tcPr><w:p/></w:tc>" +
                "<w:tc><w:tcPr><w:tcW w:w=\"2400\" w:type=\"dxa\"/></w:tcPr><w:p><w:r><w:t>2025</w:t></w:r></w:p></w:tc>" +
                "<w:tc><w:tcPr><w:tcW w:w=\"2400\" w:type=\"dxa\"/></w:tcPr><w:p><w:r><w:t>2026</w:t></w:r></w:p></w:tc></w:tr>" +
                "<w:tr>" +
                $"<w:tc><w:tcPr><w:tcW w:w=\"2400\" w:type=\"dxa\"/></w:tcPr><w:p><w:r><w:t>{rowLabel}</w:t></w:r></w:p></w:tc>" +
                $"<w:tc><w:tcPr><w:tcW w:w=\"2400\" w:type=\"dxa\"/></w:tcPr><w:p><w:r><w:t>{v2025}</w:t></w:r></w:p></w:tc>" +
                $"<w:tc><w:tcPr><w:tcW w:w=\"2400\" w:type=\"dxa\"/></w:tcPr><w:p><w:r><w:t>{v2026}</w:t></w:r></w:p></w:tc></w:tr>" +
                "</w:tbl>";
        }
        SaveCase("n02", BuildN02Table("zh", "50,000", "52,000"), BuildN02Table("zh", "50,000", "56,000"), BuildN02Table("en", "50,000", "52,000"));

        // N03: 115 (ROC year header -> 2026) vs 115人 (Employees -> 115) vs 0115 (Stock Code -> 0115)
        string BuildN03Table(string yearVal, string empVal, string stockVal, bool isZh)
        {
            string h1 = isZh ? "類別" : "Category";
            string h2 = isZh ? "值" : "Value";
            string r1 = isZh ? "民國年度" : "ROC Year";
            string r2 = isZh ? "員工人數" : "Employees";
            string r3 = isZh ? "股票代碼" : "Stock Code";
            return
                "<w:tbl><w:tblGrid><w:gridCol w:w=\"3600\"/><w:gridCol w:w=\"3600\"/></w:tblGrid>" +
                $"<w:tr><w:trPr><w:tblHeader/></w:trPr><w:tc><w:p><w:r><w:t>{h1}</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>{h2}</w:t></w:r></w:p></w:tc></w:tr>" +
                $"<w:tr><w:tc><w:p><w:r><w:t>{r1}</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>{yearVal}</w:t></w:r></w:p></w:tc></w:tr>" +
                $"<w:tr><w:tc><w:p><w:r><w:t>{r2}</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>{empVal}</w:t></w:r></w:p></w:tc></w:tr>" +
                $"<w:tr><w:tc><w:p><w:r><w:t>{r3}</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>{stockVal}</w:t></w:r></w:p></w:tc></w:tr>" +
                "</w:tbl>";
        }
        SaveCase("n03", BuildN03Table("114", "114人", "0115", true), BuildN03Table("115", "115人", "0115", true), BuildN03Table("2025", "114", "0115", false));

        // N04: Standalone unlabelled ambiguous "115" -> REVIEW
        SaveCase("n04", "<w:p><w:r><w:t>114</w:t></w:r></w:p>", "<w:p><w:r><w:t>115</w:t></w:r></w:p>", "<w:p><w:r><w:t>114</w:t></w:r></w:p>");

        // N05: Ambiguous repeated headers & duplicate numeric paragraphs -> BLOCKED
        SaveCase(
            "n05",
            "<w:p><w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr><w:r><w:t>補充說明</w:t></w:r></w:p><w:p><w:r><w:t>目標值：120</w:t></w:r></w:p><w:p><w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr><w:r><w:t>補充說明</w:t></w:r></w:p><w:p><w:r><w:t>目標值：120</w:t></w:r></w:p>",
            "<w:p><w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr><w:r><w:t>補充說明</w:t></w:r></w:p><w:p><w:r><w:t>目標值：130</w:t></w:r></w:p><w:p><w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr><w:r><w:t>補充說明</w:t></w:r></w:p><w:p><w:r><w:t>目標值：135</w:t></w:r></w:p>",
            "<w:p><w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr><w:r><w:t>Notes</w:t></w:r></w:p><w:p><w:r><w:t>Target: 120</w:t></w:r></w:p><w:p><w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr><w:r><w:t>Notes</w:t></w:r></w:p><w:p><w:r><w:t>Target: 120</w:t></w:r></w:p>");

        // N06: Prose 50億元 -> 56億元 => NT$5.6 billion + ROC 115年度 -> 2026; approved full paragraph -> TM sink
        SaveCase(
            "n06",
            "<w:p><w:r><w:t>114年度合併營業收入為新台幣50億元，較去年成長。</w:t></w:r></w:p>",
            "<w:p><w:r><w:t>115年度合併營業收入為新台幣56億元，較去年成長。</w:t></w:r></w:p>",
            "<w:p><w:r><w:t>In 2025, consolidated operating revenue was NT$5.0 billion, growing year-over-year.</w:t></w:r></w:p>");

        // N07: Pure table numeric cell -> exact update, ZERO TM entry
        string BuildN07Table(string val, bool isZh)
        {
            string h1 = isZh ? "項目" : "Metric";
            string r1 = isZh ? "淨利" : "Net Income";
            return
                "<w:tbl><w:tblGrid><w:gridCol w:w=\"3600\"/><w:gridCol w:w=\"3600\"/></w:tblGrid>" +
                $"<w:tr><w:trPr><w:tblHeader/></w:trPr><w:tc><w:p><w:r><w:t>{h1}</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>2026</w:t></w:r></w:p></w:tc></w:tr>" +
                $"<w:tr><w:tc><w:p><w:r><w:t>{r1}</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>{val}</w:t></w:r></w:p></w:tc></w:tr>" +
                "</w:tbl>";
        }
        SaveCase("n07", BuildN07Table("12,345", true), BuildN07Table("13,456", true), BuildN07Table("12,345", false));

        // N08: Historical columns 2024 / 2025 / 2026 -> 2024 and 2025 unchanged, only 2026 updated
        string BuildN08Table(string v2024, string v2025, string v2026, bool isZh)
        {
            string h1 = isZh ? "指標" : "Metric";
            string r1 = isZh ? "營業利益" : "Operating Income";
            return
                "<w:tbl><w:tblGrid><w:gridCol w:w=\"1800\"/><w:gridCol w:w=\"1800\"/><w:gridCol w:w=\"1800\"/><w:gridCol w:w=\"1800\"/></w:tblGrid>" +
                $"<w:tr><w:trPr><w:tblHeader/></w:trPr><w:tc><w:p><w:r><w:t>{h1}</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>2024</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>2025</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>2026</w:t></w:r></w:p></w:tc></w:tr>" +
                $"<w:tr><w:tc><w:p><w:r><w:t>{r1}</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>{v2024}</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>{v2025}</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>{v2026}</w:t></w:r></w:p></w:tc></w:tr>" +
                "</w:tbl>";
        }
        SaveCase("n08", BuildN08Table("100", "110", "120", true), BuildN08Table("100", "110", "135", true), BuildN08Table("100", "110", "120", false));

        // N09: Percentage 12.5%->13.0% (trailing zero kept), parenthesized negative (1,200)->(1,500), thousands unit scale 56,000 stays 56,000
        string BuildN09Doc(string pct, string neg, string thou, bool isZh)
        {
            string unitNote = isZh ? "單位：新台幣千元" : "Unit: NT$ Thousands";
            string pctLine = isZh ? $"毛利率：{pct}" : $"Gross margin: {pct}";
            string h1 = isZh ? "科目" : "Account";
            string r1 = isZh ? "營業損益" : "Operating Loss";
            string r2 = isZh ? "營業成本 (千元)" : "Operating Cost (Thousands)";
            return
                $"<w:p><w:r><w:t>{pctLine}</w:t></w:r></w:p>\n" +
                $"<w:p><w:r><w:t>{unitNote}</w:t></w:r></w:p>\n" +
                "<w:tbl><w:tblGrid><w:gridCol w:w=\"3600\"/><w:gridCol w:w=\"3600\"/></w:tblGrid>" +
                $"<w:tr><w:trPr><w:tblHeader/></w:trPr><w:tc><w:p><w:r><w:t>{h1}</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>2026</w:t></w:r></w:p></w:tc></w:tr>" +
                $"<w:tr><w:tc><w:p><w:r><w:t>{r1}</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>{neg}</w:t></w:r></w:p></w:tc></w:tr>" +
                $"<w:tr><w:tc><w:p><w:r><w:t>{r2}</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>{thou}</w:t></w:r></w:p></w:tc></w:tr>" +
                "</w:tbl>";
        }
        SaveCase("n09", BuildN09Doc("12.5%", "(1,200)", "52,000", true), BuildN09Doc("13.0%", "(1,500)", "56,000", true), BuildN09Doc("12.5%", "(1,200)", "52,000", false));

        // N10: Explicit ROC date ("民國115年3月15日" -> 2026-03-15), ambiguous "115.01.01" (-> REVIEW), explicit period range ("2025-2026")
        SaveCase(
            "n10",
            "<w:p><w:r><w:t>基準日：民國114年3月15日</w:t></w:r></w:p><w:p><w:r><w:t>公告日期：114.01.01</w:t></w:r></w:p><w:p><w:r><w:t>涵蓋期間：2024-2025</w:t></w:r></w:p>",
            "<w:p><w:r><w:t>基準日：民國115年3月15日</w:t></w:r></w:p><w:p><w:r><w:t>公告日期：115.01.01</w:t></w:r></w:p><w:p><w:r><w:t>涵蓋期間：2025-2026</w:t></w:r></w:p>",
            "<w:p><w:r><w:t>Record Date: 2025-03-15</w:t></w:r></w:p><w:p><w:r><w:t>Notice Date: 2025.01.01</w:t></w:r></w:p><w:p><w:r><w:t>Period: 2024-2025</w:t></w:r></w:p>");

        // N11: Zero ("0"), blank (""), em-dash ("—"), and "N/A" never conflated
        string BuildN11Table(string v1, string v2, string v3, string v4, bool isZh)
        {
            string h1 = isZh ? "項目" : "Item";
            string r1 = isZh ? "呆帳費用" : "Bad Debt";
            string r2 = isZh ? "處分利益" : "Disposal Gain";
            string r3 = isZh ? "外幣調整" : "FX Adjustment";
            string r4 = isZh ? "備註指標" : "Memo Metric";
            string c2 = string.IsNullOrEmpty(v2) ? "<w:p/>" : $"<w:p><w:r><w:t>{v2}</w:t></w:r></w:p>";
            return
                "<w:tbl><w:tblGrid><w:gridCol w:w=\"3600\"/><w:gridCol w:w=\"3600\"/></w:tblGrid>" +
                $"<w:tr><w:trPr><w:tblHeader/></w:trPr><w:tc><w:p><w:r><w:t>{h1}</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>2026</w:t></w:r></w:p></w:tc></w:tr>" +
                $"<w:tr><w:tc><w:p><w:r><w:t>{r1}</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>{v1}</w:t></w:r></w:p></w:tc></w:tr>" +
                $"<w:tr><w:tc><w:p><w:r><w:t>{r2}</w:t></w:r></w:p></w:tc><w:tc>{c2}</w:tc></w:tr>" +
                $"<w:tr><w:tc><w:p><w:r><w:t>{r3}</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>{v3}</w:t></w:r></w:p></w:tc></w:tr>" +
                $"<w:tr><w:tc><w:p><w:r><w:t>{r4}</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>{v4}</w:t></w:r></w:p></w:tc></w:tr>" +
                "</w:tbl>";
        }
        SaveCase("n11", BuildN11Table("100", "", "100", "100", true), BuildN11Table("0", "", "—", "N/A", true), BuildN11Table("100", "", "100", "100", false));

        // N12: Misplaced column (new_zh has 2026 in col1 instead of col2, or missing target column) + ROC unapproved policy check
        SaveCase(
            "n12",
            "<w:p><w:r><w:t>民國114年度概況</w:t></w:r></w:p>" +
            "<w:tbl><w:tblGrid><w:gridCol w:w=\"2400\"/><w:gridCol w:w=\"2400\"/><w:gridCol w:w=\"2400\"/></w:tblGrid>" +
            "<w:tr><w:trPr><w:tblHeader/></w:trPr><w:tc><w:p><w:r><w:t>項目</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>2025</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>2026</w:t></w:r></w:p></w:tc></w:tr>" +
            "<w:tr><w:tc><w:p><w:r><w:t>資本支出</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>500</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>600</w:t></w:r></w:p></w:tc></w:tr>" +
            "</w:tbl>",
            "<w:p><w:r><w:t>民國115年度概況</w:t></w:r></w:p>" +
            "<w:tbl><w:tblGrid><w:gridCol w:w=\"2400\"/><w:gridCol w:w=\"2400\"/><w:gridCol w:w=\"2400\"/></w:tblGrid>" +
            "<w:tr><w:trPr><w:tblHeader/></w:trPr><w:tc><w:p><w:r><w:t>項目</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>2025</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>2027</w:t></w:r></w:p></w:tc></w:tr>" +
            "<w:tr><w:tc><w:p><w:r><w:t>資本支出</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>500</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>750</w:t></w:r></w:p></w:tc></w:tr>" +
            "</w:tbl>",
            "<w:p><w:r><w:t>2025 Overview</w:t></w:r></w:p>" +
            "<w:tbl><w:tblGrid><w:gridCol w:w=\"2400\"/><w:gridCol w:w=\"2400\"/><w:gridCol w:w=\"2400\"/></w:tblGrid>" +
            "<w:tr><w:trPr><w:tblHeader/></w:trPr><w:tc><w:p><w:r><w:t>Item</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>2025</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>2026</w:t></w:r></w:p></w:tc></w:tr>" +
            "<w:tr><w:tc><w:p><w:r><w:t>CapEx</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>500</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>600</w:t></w:r></w:p></w:tc></w:tr>" +
            "</w:tbl>");

        var jsonOpts = new JsonSerializerOptions { WriteIndented = true };
        var defaultPolicy = new
        {
            id = "pol-n01-n12-v1",
            projectId = "deltacat-p0-010",
            version = "1.0.0",
            scope = "synthetic-n01-n12",
            approveRocToGregorianPositiveYear = true,
            renderYiAsBillionWithCurrency = true,
            preserveThousandsScale = true,
            preserveTrailingDecimalZeros = true,
            preserveLeadingZeroIdentifiers = true,
            approvedBy = "nie-policy-board"
        };
        string policyPath = Path.Combine(outputDirectory, "policy.json");
        File.WriteAllText(policyPath, JsonSerializer.Serialize(defaultPolicy, jsonOpts), Utf8NoBom);
        File.SetCreationTimeUtc(policyPath, FixedEntryTimestamp.UtcDateTime);
        File.SetLastWriteTimeUtc(policyPath, FixedEntryTimestamp.UtcDateTime);
        generated["policy.json"] = ComputeSha256(policyPath);

        var expectedEvents = new object[]
        {
            new { eventId = "N01-YEAR", caseId = "n01", locationType = "HeadingOrLabel", semanticType = "Year", calendar = "Roc", expectedCanonical = "2026", expectedRendered = "2026", expectedAction = "Exact", expectedTmRoute = "None", headerContext = Array.Empty<string>(), expectedTargetPath = "/w:document/w:body/w:p[1]" },
            new { eventId = "N02-REV", caseId = "n02", locationType = "TableNumericCell", semanticType = "Amount", calendar = "Unknown", expectedCanonical = "56000000", expectedRendered = "56,000", expectedAction = "Exact", expectedTmRoute = "NoneNumericTableCell", headerContext = new[] { "財務年度", "2026" }, expectedTargetPath = "/w:document/w:body/w:tbl[1]/w:tr[3]/w:tc[3]/w:p[1]" },
            new { eventId = "N02-HIST-2025", caseId = "n02", locationType = "TableNumericCell", semanticType = "Amount", calendar = "Unknown", expectedCanonical = "50000000", expectedRendered = "50,000", expectedAction = "Unchanged", expectedTmRoute = "NoneNumericTableCell", headerContext = new[] { "財務年度", "2025" }, expectedTargetPath = "/w:document/w:body/w:tbl[1]/w:tr[3]/w:tc[2]/w:p[1]" },
            new { eventId = "N03-YEAR", caseId = "n03", locationType = "TableNumericCell", semanticType = "Year", calendar = "Roc", expectedCanonical = "2026", expectedRendered = "2026", expectedAction = "Exact", expectedTmRoute = "NoneNumericTableCell", headerContext = new[] { "民國年度", "值" }, expectedTargetPath = "/w:document/w:body/w:tbl[1]/w:tr[2]/w:tc[2]/w:p[1]" },
            new { eventId = "N03-EMP", caseId = "n03", locationType = "TableNumericCell", semanticType = "Quantity", calendar = "Unknown", expectedCanonical = "115", expectedRendered = "115", expectedAction = "Exact", expectedTmRoute = "NoneNumericTableCell", headerContext = new[] { "員工人數", "值" }, expectedTargetPath = "/w:document/w:body/w:tbl[1]/w:tr[3]/w:tc[2]/w:p[1]" },
            new { eventId = "N03-CODE", caseId = "n03", locationType = "TableTextCell", semanticType = "Identifier", calendar = "Unknown", expectedCanonical = "0115", expectedRendered = "0115", expectedAction = "Unchanged", expectedTmRoute = "None", headerContext = new[] { "股票代碼", "值" }, expectedTargetPath = "/w:document/w:body/w:tbl[1]/w:tr[4]/w:tc[2]/w:p[1]" },
            new { eventId = "N04-AMBIG", caseId = "n04", locationType = "Prose", semanticType = "Unknown", calendar = "Unknown", expectedCanonical = "115", expectedRendered = "115", expectedAction = "Review", expectedTmRoute = "None", headerContext = Array.Empty<string>(), expectedTargetPath = "/w:document/w:body/w:p[1]" },
            new { eventId = "N05-DUP", caseId = "n05", locationType = "Prose", semanticType = "Quantity", calendar = "Unknown", expectedCanonical = "130", expectedRendered = "130", expectedAction = "Blocked", expectedTmRoute = "None", headerContext = new[] { "補充說明" }, expectedTargetPath = "" },
            new { eventId = "N06-YEAR", caseId = "n06", locationType = "Prose", semanticType = "Year", calendar = "Roc", expectedCanonical = "2026", expectedRendered = "2026", expectedAction = "Exact", expectedTmRoute = "ApprovedFullParagraphOnly", headerContext = Array.Empty<string>(), expectedTargetPath = "/w:document/w:body/w:p[1]" },
            new { eventId = "N06-AMT", caseId = "n06", locationType = "Prose", semanticType = "Amount", calendar = "Unknown", expectedCanonical = "5600000000", expectedRendered = "NT$5.6 billion", expectedAction = "Exact", expectedTmRoute = "ApprovedFullParagraphOnly", headerContext = Array.Empty<string>(), expectedTargetPath = "/w:document/w:body/w:p[1]" },
            new { eventId = "N07-NET", caseId = "n07", locationType = "TableNumericCell", semanticType = "Amount", calendar = "Unknown", expectedCanonical = "13456", expectedRendered = "13,456", expectedAction = "Exact", expectedTmRoute = "NoneNumericTableCell", headerContext = new[] { "淨利", "2026" }, expectedTargetPath = "/w:document/w:body/w:tbl[1]/w:tr[2]/w:tc[2]/w:p[1]" },
            new { eventId = "N08-2024", caseId = "n08", locationType = "TableNumericCell", semanticType = "Amount", calendar = "Unknown", expectedCanonical = "100", expectedRendered = "100", expectedAction = "Unchanged", expectedTmRoute = "NoneNumericTableCell", headerContext = new[] { "營業利益", "2024" }, expectedTargetPath = "/w:document/w:body/w:tbl[1]/w:tr[2]/w:tc[2]/w:p[1]" },
            new { eventId = "N08-2025", caseId = "n08", locationType = "TableNumericCell", semanticType = "Amount", calendar = "Unknown", expectedCanonical = "110", expectedRendered = "110", expectedAction = "Unchanged", expectedTmRoute = "NoneNumericTableCell", headerContext = new[] { "營業利益", "2025" }, expectedTargetPath = "/w:document/w:body/w:tbl[1]/w:tr[2]/w:tc[3]/w:p[1]" },
            new { eventId = "N08-2026", caseId = "n08", locationType = "TableNumericCell", semanticType = "Amount", calendar = "Unknown", expectedCanonical = "135", expectedRendered = "135", expectedAction = "Exact", expectedTmRoute = "NoneNumericTableCell", headerContext = new[] { "營業利益", "2026" }, expectedTargetPath = "/w:document/w:body/w:tbl[1]/w:tr[2]/w:tc[4]/w:p[1]" },
            new { eventId = "N09-PCT", caseId = "n09", locationType = "Prose", semanticType = "Ratio", calendar = "Unknown", expectedCanonical = "13.0", expectedRendered = "13.0%", expectedAction = "Exact", expectedTmRoute = "ApprovedFullParagraphOnly", headerContext = Array.Empty<string>(), expectedTargetPath = "/w:document/w:body/w:p[1]" },
            new { eventId = "N09-NEG", caseId = "n09", locationType = "TableNumericCell", semanticType = "Amount", calendar = "Unknown", expectedCanonical = "-1500000", expectedRendered = "(1,500)", expectedAction = "Exact", expectedTmRoute = "NoneNumericTableCell", headerContext = new[] { "營業損益", "2026" }, expectedTargetPath = "/w:document/w:body/w:tbl[1]/w:tr[2]/w:tc[2]/w:p[1]" },
            new { eventId = "N09-THOU", caseId = "n09", locationType = "TableNumericCell", semanticType = "Amount", calendar = "Unknown", expectedCanonical = "56000000", expectedRendered = "56,000", expectedAction = "Exact", expectedTmRoute = "NoneNumericTableCell", headerContext = new[] { "營業成本 (千元)", "2026" }, expectedTargetPath = "/w:document/w:body/w:tbl[1]/w:tr[3]/w:tc[2]/w:p[1]" },
            new { eventId = "N10-ROC-DATE", caseId = "n10", locationType = "HeadingOrLabel", semanticType = "Date", calendar = "Roc", expectedCanonical = "2026-03-15", expectedRendered = "2026-03-15", expectedAction = "Exact", expectedTmRoute = "None", headerContext = Array.Empty<string>(), expectedTargetPath = "/w:document/w:body/w:p[1]" },
            new { eventId = "N10-AMBIG-DATE", caseId = "n10", locationType = "HeadingOrLabel", semanticType = "Date", calendar = "Unknown", expectedCanonical = "115.01.01", expectedRendered = "115.01.01", expectedAction = "Review", expectedTmRoute = "None", headerContext = Array.Empty<string>(), expectedTargetPath = "/w:document/w:body/w:p[2]" },
            new { eventId = "N10-PERIOD", caseId = "n10", locationType = "HeadingOrLabel", semanticType = "Period", calendar = "Gregorian", expectedCanonical = "2025-2026", expectedRendered = "2025-2026", expectedAction = "Exact", expectedTmRoute = "None", headerContext = Array.Empty<string>(), expectedTargetPath = "/w:document/w:body/w:p[3]" },
            new { eventId = "N11-ZERO", caseId = "n11", locationType = "TableNumericCell", semanticType = "Quantity", calendar = "Unknown", expectedCanonical = "0", expectedRendered = "0", expectedAction = "Exact", expectedTmRoute = "NoneNumericTableCell", headerContext = new[] { "呆帳費用", "2026" }, expectedTargetPath = "/w:document/w:body/w:tbl[1]/w:tr[2]/w:tc[2]/w:p[1]" },
            new { eventId = "N11-BLANK", caseId = "n11", locationType = "TableNumericCell", semanticType = "MissingValue", calendar = "Unknown", expectedCanonical = "", expectedRendered = "", expectedAction = "Unchanged", expectedTmRoute = "None", headerContext = new[] { "處分利益", "2026" }, expectedTargetPath = "/w:document/w:body/w:tbl[1]/w:tr[3]/w:tc[2]/w:p[1]" },
            new { eventId = "N11-EMDASH", caseId = "n11", locationType = "TableNumericCell", semanticType = "MissingValue", calendar = "Unknown", expectedCanonical = "—", expectedRendered = "—", expectedAction = "Exact", expectedTmRoute = "None", headerContext = new[] { "外幣調整", "2026" }, expectedTargetPath = "/w:document/w:body/w:tbl[1]/w:tr[4]/w:tc[2]/w:p[1]" },
            new { eventId = "N11-NA", caseId = "n11", locationType = "TableNumericCell", semanticType = "MissingValue", calendar = "Unknown", expectedCanonical = "N/A", expectedRendered = "N/A", expectedAction = "Exact", expectedTmRoute = "None", headerContext = new[] { "備註指標", "2026" }, expectedTargetPath = "/w:document/w:body/w:tbl[1]/w:tr[5]/w:tc[2]/w:p[1]" },
            new { eventId = "N12-COL-MISMATCH", caseId = "n12", locationType = "TableNumericCell", semanticType = "Amount", calendar = "Unknown", expectedCanonical = "750", expectedRendered = "750", expectedAction = "Blocked", expectedTmRoute = "None", headerContext = new[] { "資本支出", "2027" }, expectedTargetPath = "" }
        };
        string expectedPath = Path.Combine(outputDirectory, "expected-numeric.json");
        File.WriteAllText(expectedPath, JsonSerializer.Serialize(new { policyId = defaultPolicy.id, events = expectedEvents }, jsonOpts), Utf8NoBom);
        File.SetCreationTimeUtc(expectedPath, FixedEntryTimestamp.UtcDateTime);
        File.SetLastWriteTimeUtc(expectedPath, FixedEntryTimestamp.UtcDateTime);
        generated["expected-numeric.json"] = ComputeSha256(expectedPath);

        return generated;
    }

    public static IReadOnlyDictionary<string, string> GenerateS08AlignFixtures(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);

        WriteS08AlignOldZh(Path.Combine(outputDirectory, "old_zh.docx"));
        WriteS08AlignNewZh(Path.Combine(outputDirectory, "new_zh.docx"));
        WriteS08AlignOldEn(Path.Combine(outputDirectory, "old_en.docx"));
        WriteS08AlignContradictoryComparison(Path.Combine(outputDirectory, "comparison-contradictory.docx"));

        return FinalizeFixtureDirectory(outputDirectory);
    }

    public static IReadOnlyDictionary<string, string> GenerateS07Fixtures(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);

        byte[] redPng = BuildSolidPng2x2(220, 38, 38);
        byte[] greenPng = BuildSolidPng2x2(22, 163, 74);
        byte[] bluePng = BuildSolidPng2x2(37, 99, 235);

        string bluePath = Path.Combine(outputDirectory, "replacement-blue.png");
        File.WriteAllBytes(bluePath, bluePng);
        File.SetCreationTimeUtc(bluePath, FixedEntryTimestamp.UtcDateTime);
        File.SetLastWriteTimeUtc(bluePath, FixedEntryTimestamp.UtcDateTime);

        string redPath = Path.Combine(outputDirectory, "original-red.png");
        File.WriteAllBytes(redPath, redPng);
        File.SetCreationTimeUtc(redPath, FixedEntryTimestamp.UtcDateTime);
        File.SetLastWriteTimeUtc(redPath, FixedEntryTimestamp.UtcDateTime);

        WriteS07OldEnDocx(Path.Combine(outputDirectory, "old_en.docx"), redPng, greenPng);

        var generated = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.GetFiles(outputDirectory).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            File.SetCreationTimeUtc(file, FixedEntryTimestamp.UtcDateTime);
            File.SetLastWriteTimeUtc(file, FixedEntryTimestamp.UtcDateTime);
            generated[Path.GetFileName(file)] = ComputeSha256(file);
        }
        return generated;
    }

    public static IReadOnlyDictionary<string, string> GenerateS06Fixtures(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);

        WriteS06Docx(
            Path.Combine(outputDirectory, "old_en.docx"),
            periodHeader: "Merged Period",
            metricLabel: "Revenue",
            mergedNoteText: "Target merged cell text");

        WriteS06Docx(
            Path.Combine(outputDirectory, "golden_en.docx"),
            periodHeader: "Updated Period",
            metricLabel: "Total Revenue",
            mergedNoteText: "Updated merged cell text");

        return FinalizeFixtureDirectory(outputDirectory);
    }

    public static IReadOnlyDictionary<string, string> GenerateS05Fixtures(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);

        WriteS05OldEnDocx(Path.Combine(outputDirectory, "old_en.docx"));
        WriteS05GoldenEnDocx(Path.Combine(outputDirectory, "golden_en.docx"));

        return FinalizeFixtureDirectory(outputDirectory);
    }

    public static IReadOnlyDictionary<string, string> GenerateS04TrackFixtures(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);

        WriteS04TrackOldEnDocx(Path.Combine(outputDirectory, "old_en.docx"));
        WriteS04TrackGoldenEnDocx(Path.Combine(outputDirectory, "golden_en.docx"));

        return FinalizeFixtureDirectory(outputDirectory);
    }

    public static IReadOnlyDictionary<string, string> GenerateS03Fixtures(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);

        WriteS03OldEnDocx(Path.Combine(outputDirectory, "old_en.docx"));

        return FinalizeFixtureDirectory(outputDirectory);
    }

    public static IReadOnlyDictionary<string, string> GenerateS10Fixtures(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);

        WriteValidDocx(
            Path.Combine(outputDirectory, "old_zh.docx"),
            "DeltaCAT 2024 Annual Report (Traditional Chinese Baseline)",
            includeTrackedRevision: false);
        WriteValidDocx(
            Path.Combine(outputDirectory, "old_en.docx"),
            "DeltaCAT 2024 Annual Report (English Baseline)",
            includeTrackedRevision: false);
        WriteValidDocx(
            Path.Combine(outputDirectory, "new_zh.docx"),
            "DeltaCAT 2025 Annual Report (Traditional Chinese Updated)",
            includeTrackedRevision: false);
        WriteValidDocx(
            Path.Combine(outputDirectory, "comparison.docx"),
            "DeltaCAT 2024->2025 Comparison Baseline",
            includeTrackedRevision: true);

        WriteCorruptZipDocx(Path.Combine(outputDirectory, "corrupt.docx"));
        WriteNotADocx(Path.Combine(outputDirectory, "not-a-docx.docx"));
        WriteEncryptedOle2Docx(Path.Combine(outputDirectory, "encrypted-ole.docx"));
        WriteZipSlipDocx(Path.Combine(outputDirectory, "zip-slip.docx"));
        WriteExternalRelDocx(Path.Combine(outputDirectory, "external-rel.docx"));
        WriteHyperlinkRelDocx(Path.Combine(outputDirectory, "hyperlink-rel.docx"));
        WriteZipBombDocx(Path.Combine(outputDirectory, "zip-bomb.docx"));
        WriteMacroEmbeddedDocx(Path.Combine(outputDirectory, "macro-embedded.docx"));
        WritePreExistingRevisionsDocx(Path.Combine(outputDirectory, "preexisting-revisions.docx"));

        return FinalizeFixtureDirectory(outputDirectory);
    }

    public static IReadOnlyDictionary<string, string> GenerateS04Fixtures(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);

        WriteS04SimpleComparisonDocx(Path.Combine(outputDirectory, "comparison-simple.docx"));
        WriteS04ComplexComparisonDocx(Path.Combine(outputDirectory, "comparison-complex.docx"));

        return FinalizeFixtureDirectory(outputDirectory);
    }

    public static IReadOnlyDictionary<string, string> GenerateS08Fixtures(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);

        WriteS08StoriesAndProtectedDocx(Path.Combine(outputDirectory, "stories-and-protected.docx"));

        return FinalizeFixtureDirectory(outputDirectory);
    }

    public static IReadOnlyDictionary<string, string> GenerateS09Fixtures(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);

        WriteBodyDocx(
            Path.Combine(outputDirectory, "old_zh.docx"),
            "<w:p><w:r><w:t>2024年度營收為新台幣100億元。</w:t></w:r></w:p>");
        WriteBodyDocx(
            Path.Combine(outputDirectory, "old_en.docx"),
            "<w:p><w:r><w:t>2024 annual revenue was NT$10.0 billion.</w:t></w:r></w:p>");
        WriteBodyDocx(
            Path.Combine(outputDirectory, "new_zh.docx"),
            "<w:p><w:r><w:t>2025年度營收為新台幣120億元。</w:t></w:r></w:p>");
        WriteBodyDocx(
            Path.Combine(outputDirectory, "comparison-matching.docx"),
            "<w:p>" +
            "<w:del w:id=\"1\" w:author=\"Reviewer\" w:date=\"2026-01-01T00:00:00Z\"><w:r><w:delText>2024</w:delText></w:r></w:del>" +
            "<w:ins w:id=\"2\" w:author=\"Reviewer\" w:date=\"2026-01-01T00:00:00Z\"><w:r><w:t>2025</w:t></w:r></w:ins>" +
            "<w:r><w:t>年度營收為新台幣</w:t></w:r>" +
            "<w:del w:id=\"3\" w:author=\"Reviewer\" w:date=\"2026-01-01T00:00:00Z\"><w:r><w:delText>100</w:delText></w:r></w:del>" +
            "<w:ins w:id=\"4\" w:author=\"Reviewer\" w:date=\"2026-01-01T00:00:00Z\"><w:r><w:t>120</w:t></w:r></w:ins>" +
            "<w:r><w:t>億元。</w:t></w:r>" +
            "</w:p>");
        WriteBodyDocx(
            Path.Combine(outputDirectory, "comparison-contradictory.docx"),
            "<w:p>" +
            "<w:del w:id=\"1\" w:author=\"Reviewer\" w:date=\"2026-01-01T00:00:00Z\"><w:r><w:delText>2024</w:delText></w:r></w:del>" +
            "<w:ins w:id=\"2\" w:author=\"Reviewer\" w:date=\"2026-01-01T00:00:00Z\"><w:r><w:t>2025</w:t></w:r></w:ins>" +
            "<w:r><w:t>年度營收為新台幣999億元。</w:t></w:r>" +
            "</w:p>");

        return FinalizeFixtureDirectory(outputDirectory);
    }


    // Paired move ranges (Word encoding: range markers + moveFrom/moveTo
    // containers sharing a range name), a range spanning paragraphs, and
    // an unpaired moveFrom range that must stay blocking.
    public static IReadOnlyDictionary<string, string> GenerateMoveFixtures(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        const string author = "w:author=\"Reviewer\" w:date=\"2026-01-01T00:00:00Z\"";

        // Clause moved from paragraph 1 to paragraph 3.
        WriteBodyDocx(
            Path.Combine(outputDirectory, "comparison-move.docx"),
            "<w:p><w:r><w:t xml:space=\"preserve\">Intro. </w:t></w:r>" +
            $"<w:moveFromRangeStart w:id=\"1\" w:name=\"moveA\" {author}/>" +
            $"<w:moveFrom w:id=\"2\" {author}><w:r><w:t>Moved clause about AI governance.</w:t></w:r></w:moveFrom>" +
            "<w:moveFromRangeEnd w:id=\"1\"/></w:p>" +
            "<w:p><w:r><w:t>Middle paragraph stays.</w:t></w:r></w:p>" +
            "<w:p><w:r><w:t xml:space=\"preserve\">Closing. </w:t></w:r>" +
            $"<w:moveToRangeStart w:id=\"3\" w:name=\"moveA\" {author}/>" +
            $"<w:moveTo w:id=\"4\" {author}><w:r><w:t>Moved clause about AI governance.</w:t></w:r></w:moveTo>" +
            "<w:moveToRangeEnd w:id=\"3\"/></w:p>");

        // Range spanning two paragraphs moved after a third paragraph.
        WriteBodyDocx(
            Path.Combine(outputDirectory, "comparison-move-span.docx"),
            "<w:p>" +
            $"<w:moveFromRangeStart w:id=\"1\" w:name=\"moveB\" {author}/>" +
            $"<w:moveFrom w:id=\"2\" {author}><w:r><w:t>First moved paragraph.</w:t></w:r></w:moveFrom></w:p>" +
            $"<w:p><w:moveFrom w:id=\"3\" {author}><w:r><w:t>Second moved paragraph.</w:t></w:r></w:moveFrom>" +
            "<w:moveFromRangeEnd w:id=\"1\"/></w:p>" +
            "<w:p><w:r><w:t>Anchor paragraph stays.</w:t></w:r></w:p>" +
            "<w:p>" +
            $"<w:moveToRangeStart w:id=\"4\" w:name=\"moveB\" {author}/>" +
            $"<w:moveTo w:id=\"5\" {author}><w:r><w:t>First moved paragraph.</w:t></w:r></w:moveTo></w:p>" +
            $"<w:p><w:moveTo w:id=\"6\" {author}><w:r><w:t>Second moved paragraph.</w:t></w:r></w:moveTo>" +
            "<w:moveToRangeEnd w:id=\"4\"/></w:p>");

        // moveFrom range with no matching moveTo: fail closed.
        WriteBodyDocx(
            Path.Combine(outputDirectory, "comparison-move-unpaired.docx"),
            "<w:p><w:r><w:t xml:space=\"preserve\">Intro. </w:t></w:r>" +
            $"<w:moveFromRangeStart w:id=\"1\" w:name=\"moveC\" {author}/>" +
            $"<w:moveFrom w:id=\"2\" {author}><w:r><w:t>Orphan moved clause.</w:t></w:r></w:moveFrom>" +
            "<w:moveFromRangeEnd w:id=\"1\"/></w:p>");

        return FinalizeFixtureDirectory(outputDirectory);
    }

    // Word records a section-properties change as w:sectPr/w:sectPrChange,
    // both for an inline section break (w:pPr/w:sectPr) and for the final
    // body-level sectPr. Both carry page setup only, so comparison mode must
    // record them without blocking text projection.
    public static IReadOnlyDictionary<string, string> GenerateSectionRevisionFixtures(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        const string author = "w:author=\"Reviewer\" w:date=\"2026-01-01T00:00:00Z\"";

        const string zhBlocks =
            "<w:p><w:r><w:t>年報封面。</w:t></w:r></w:p>" +
            "<w:p><w:pPr><w:sectPr>" +
            "<w:pgSz w:w=\"11906\" w:h=\"16838\"/>" +
            "<w:pgMar w:top=\"1134\" w:right=\"1134\" w:bottom=\"1134\" w:left=\"1134\"/>" +
            $"<w:sectPrChange w:id=\"1\" {author}><w:sectPr><w:pgSz w:w=\"12240\" w:h=\"15840\"/>" +
            "<w:pgMar w:top=\"1800\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\"/></w:sectPr></w:sectPrChange>" +
            "</w:sectPr></w:pPr><w:r><w:t>直向章節結束於此。</w:t></w:r></w:p>" +
            "<w:p><w:r><w:t>後續為橫向財務報表。</w:t></w:r></w:p>" +
            "<w:p><w:pPr><w:sectPr>" +
            "<w:pgSz w:w=\"16838\" w:h=\"11906\" w:orient=\"landscape\"/>" +
            $"<w:sectPrChange w:id=\"2\" {author}><w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/></w:sectPr></w:sectPrChange>" +
            "</w:sectPr></w:pPr><w:r><w:t>附錄自此開始。</w:t></w:r></w:p>";

        const string enBlocks =
            "<w:p><w:r><w:t>Annual report cover page.</w:t></w:r></w:p>" +
            "<w:p><w:r><w:t>Portrait section ends here.</w:t></w:r></w:p>" +
            "<w:p><w:r><w:t>Landscape financial tables follow.</w:t></w:r></w:p>" +
            "<w:p><w:r><w:t>Appendix starts here.</w:t></w:r></w:p>";

        string finalSectPr =
            "<w:sectPr>" +
            "<w:pgSz w:w=\"11906\" w:h=\"16838\"/>" +
            "<w:cols w:space=\"708\"/>" +
            $"<w:sectPrChange w:id=\"3\" {author}><w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/></w:sectPr></w:sectPrChange>" +
            "</w:sectPr>";

        // old_en master carrying the same kind of section revisions, with
        // high revision ids so patching tests can prove newly emitted
        // tracked revisions never reuse an existing sectPrChange id.
        string enSectionRevisionBlocks =
            "<w:p><w:r><w:t>Annual report cover page.</w:t></w:r></w:p>" +
            "<w:p><w:pPr><w:sectPr>" +
            "<w:pgSz w:w=\"11906\" w:h=\"16838\"/>" +
            "<w:pgMar w:top=\"1134\" w:right=\"1134\" w:bottom=\"1134\" w:left=\"1134\"/>" +
            $"<w:sectPrChange w:id=\"41\" {author}><w:sectPr><w:pgSz w:w=\"12240\" w:h=\"15840\"/>" +
            "<w:pgMar w:top=\"1800\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\"/></w:sectPr></w:sectPrChange>" +
            "</w:sectPr></w:pPr><w:r><w:t>Portrait section ends here.</w:t></w:r></w:p>" +
            "<w:p><w:r><w:t>Landscape financial tables follow.</w:t></w:r></w:p>" +
            "<w:p><w:pPr><w:sectPr>" +
            "<w:pgSz w:w=\"16838\" w:h=\"11906\" w:orient=\"landscape\"/>" +
            $"<w:sectPrChange w:id=\"42\" {author}><w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/></w:sectPr></w:sectPrChange>" +
            "</w:sectPr></w:pPr><w:r><w:t>Appendix starts here.</w:t></w:r></w:p>";

        string enFinalSectPr =
            "<w:sectPr>" +
            "<w:pgSz w:w=\"11906\" w:h=\"16838\"/>" +
            "<w:cols w:space=\"708\"/>" +
            $"<w:sectPrChange w:id=\"43\" {author}><w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/></w:sectPr></w:sectPrChange>" +
            "</w:sectPr>";

        WriteBodyDocx(Path.Combine(outputDirectory, "comparison-section-revision.docx"), zhBlocks, finalSectPr);
        WriteBodyDocx(Path.Combine(outputDirectory, "old_zh.docx"), zhBlocks);
        WriteBodyDocx(Path.Combine(outputDirectory, "new_zh.docx"), zhBlocks);
        WriteBodyDocx(Path.Combine(outputDirectory, "old_en.docx"), enBlocks);
        WriteBodyDocx(Path.Combine(outputDirectory, "old_en-section-revision.docx"), enSectionRevisionBlocks, enFinalSectPr);

        return FinalizeFixtureDirectory(outputDirectory);
    }

    // old_en carries an extra front section absent from old_zh, so parallel
    // position mapping lands on the wrong English paragraph; numeric and
    // latin anchors must still locate the correct counterpart.
    public static IReadOnlyDictionary<string, string> GenerateAnchorFixtures(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);

        WriteDocxWithNumberingAndStyles(
            Path.Combine(outputDirectory, "old_zh.docx"),
            "    <w:p><w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr><w:r><w:t>壹、營運概況</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>113年度營業收入為新台幣50億元，毛利率為12.5%，AI產品線貢獻成長。</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>董事會共有9名董事，其中獨立董事3名，任期3年。</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>公司於民國88年成立，資本額為新台幣20億元。</w:t></w:r></w:p>\n");

        WriteDocxWithNumberingAndStyles(
            Path.Combine(outputDirectory, "new_zh.docx"),
            "    <w:p><w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr><w:r><w:t>壹、營運概況</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>114年度營業收入為新台幣56億元，毛利率為13.0%，AI產品線貢獻大幅成長。</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>董事會共有9名董事，其中獨立董事3名，任期3年。</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>公司於民國88年成立，資本額為新台幣20億元。</w:t></w:r></w:p>\n");

        WriteDocxWithNumberingAndStyles(
            Path.Combine(outputDirectory, "old_en.docx"),
            "    <w:p><w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr><w:r><w:t>Notice to Shareholders</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>This English version is provided for reference only; the Chinese version prevails in case of discrepancy.</w:t></w:r></w:p>\n" +
            "    <w:p><w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr><w:r><w:t>I. Operational Overview</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>2024 operating revenue was NT$5.0 billion with a gross margin of 12.5%, driven by the AI product line.</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>The board comprises 9 directors, including 3 independent directors, each serving a 3-year term.</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>Founded in 1999, the Company has share capital of NT$2.0 billion.</w:t></w:r></w:p>\n");

        return FinalizeFixtureDirectory(outputDirectory);
    }

    private static IReadOnlyDictionary<string, string> FinalizeFixtureDirectory(string outputDirectory)
    {
        var generated = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.GetFiles(outputDirectory, "*.docx").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            string fileName = Path.GetFileName(file);
            File.SetCreationTimeUtc(file, FixedEntryTimestamp.UtcDateTime);
            File.SetLastWriteTimeUtc(file, FixedEntryTimestamp.UtcDateTime);
            generated[fileName] = ComputeSha256(file);
        }
        return generated;
    }

    private static void WriteS08AlignOldZh(string path)
    {
        string body =
            "    <w:p><w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr><w:r><w:t>壹、致股東會報告書</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>本公司113年度營運穩健成長。</w:t></w:r></w:p>\n" +
            "    <w:p><w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr><w:r><w:t>貳、營運概況</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>本公司成立於民國88年，持續深耕核心業務。</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>113年度營業收入為新台幣50億元，較112年度成長10%。</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>品質政策維持不變，並遵循既有內控規範。</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>重複條款：請參閱附錄說明。</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>重複條款：請參閱附錄說明。</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>研發重點包含AI系統與自動化流程。</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>永續發展目標第一項：減碳。</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>永續發展目標第二項：節水。</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>舊版已廢止條文，將於今年刪除。</w:t></w:r></w:p>\n";

        WriteDocxWithNumberingAndStyles(path, body);
    }

    private static void WriteS08AlignNewZh(string path)
    {
        string body =
            "    <w:p><w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr><w:r><w:t>壹、致股東會報告書</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>本公司114年度營運大幅成長，新增致詞段落。</w:t></w:r></w:p>\n" +
            "    <w:p><w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr><w:r><w:t>貳、營運概況</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>本公司成立於民國88年，持續深耕核心業務。</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>114年度營業收入為新台幣56億元，較113年度歷史基準成長12%。</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>重複條款：請參閱附錄說明。</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>重複條款：請參閱附錄說明。</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>品質政策維持不變，並遵循既有內控規範。</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>研發重點包含AI系統。</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>研發重點包含自動化流程。</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>永續發展目標整合為減碳與節水雙軌推動。</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>新增風險揭露段落：說明供應鏈韌性。</w:t></w:r></w:p>\n";

        WriteDocxWithNumberingAndStyles(path, body);
    }

    private static void WriteS08AlignOldEn(string path)
    {
        string body =
            "    <w:p><w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr><w:r><w:t>I. Letter to Shareholders</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>In 2024, the Company achieved steady operational growth.</w:t></w:r></w:p>\n" +
            "    <w:p><w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr><w:r><w:t>II. Operational Overview</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>Founded in 1999, the Company remains focused on core operations.</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>2024 operating revenue was NT$5.0 billion, up 10% from 2023.</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>The quality policy remains unchanged under existing internal controls.</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>Repeated clause: please refer to the appendix.</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>Repeated clause: please refer to the appendix.</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>R&amp;D priorities cover AI systems and automation workflows.</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>Sustainability Goal 1: carbon reduction.</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>Sustainability Goal 2: water conservation.</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>Legacy obsolete clause scheduled for removal this year.</w:t></w:r></w:p>\n";

        WriteDocxWithNumberingAndStyles(path, body);
    }

    private static void WriteS08AlignContradictoryComparison(string path)
    {
        WriteBodyDocx(
            path,
            "<w:p><w:r><w:t>完全不符的比較文件內容。</w:t></w:r></w:p>");
    }

    private static void WriteS07OldEnDocx(string path, byte[] image1Png, byte[] image2Png)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);

        string contentTypes =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">\n" +
            "  <Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>\n" +
            "  <Default Extension=\"xml\" ContentType=\"application/xml\"/>\n" +
            "  <Default Extension=\"png\" ContentType=\"image/png\"/>\n" +
            "  <Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>\n" +
            "  <Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/>\n" +
            "</Types>\n";

        string docRels =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">\n" +
            "  <Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/image1.png\"/>\n" +
            "  <Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/image2.png\"/>\n" +
            "  <Relationship Id=\"rId3\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>\n" +
            "</Relationships>\n";

        string InlineDrawing(uint id, string name, string rId, long cx, long cy, bool withCrop)
        {
            string cropXml = withCrop ? "<a:srcRect l=\"10000\" t=\"0\" r=\"10000\" b=\"0\"/>" : string.Empty;
            return
                "<w:drawing>" +
                "<wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\">" +
                $"<wp:extent cx=\"{cx}\" cy=\"{cy}\"/>" +
                "<wp:effectExtent l=\"0\" t=\"0\" r=\"0\" b=\"0\"/>" +
                $"<wp:docPr id=\"{id}\" name=\"{name}\"/>" +
                "<wp:cNvGraphicFramePr><a:graphicFrameLocks xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" noChangeAspect=\"1\"/></wp:cNvGraphicFramePr>" +
                "<a:graphic xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\">" +
                "<a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">" +
                "<pic:pic xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">" +
                $"<pic:nvPicPr><pic:cNvPr id=\"{id}\" name=\"{name}\"/><pic:cNvPicPr/></pic:nvPicPr>" +
                $"<pic:blipFill><a:blip r:embed=\"{rId}\"/>{cropXml}<a:stretch><a:fillRect/></a:stretch></pic:blipFill>" +
                $"<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"{cx}\" cy=\"{cy}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr>" +
                "</pic:pic></a:graphicData></a:graphic>" +
                "</wp:inline></w:drawing>";
        }

        string FloatingDrawing(uint id, string name, string rId, long cx, long cy) =>
            "<w:drawing>" +
            "<wp:anchor distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\" simplePos=\"0\" relativeHeight=\"0\" behindDoc=\"0\" locked=\"0\" layoutInCell=\"1\" allowOverlap=\"1\">" +
            "<wp:simplePos x=\"0\" y=\"0\"/>" +
            "<wp:positionH relativeFrom=\"column\"><wp:posOffset>0</wp:posOffset></wp:positionH>" +
            "<wp:positionV relativeFrom=\"paragraph\"><wp:posOffset>0</wp:posOffset></wp:positionV>" +
            $"<wp:extent cx=\"{cx}\" cy=\"{cy}\"/>" +
            "<wp:effectExtent l=\"0\" t=\"0\" r=\"0\" b=\"0\"/>" +
            "<wp:wrapNone/>" +
            $"<wp:docPr id=\"{id}\" name=\"{name}\"/>" +
            "<wp:cNvGraphicFramePr><a:graphicFrameLocks xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" noChangeAspect=\"1\"/></wp:cNvGraphicFramePr>" +
            "<a:graphic xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\">" +
            "<a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">" +
            "<pic:pic xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">" +
            $"<pic:nvPicPr><pic:cNvPr id=\"{id}\" name=\"{name}\"/><pic:cNvPicPr/></pic:nvPicPr>" +
            $"<pic:blipFill><a:blip r:embed=\"{rId}\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>" +
            $"<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"{cx}\" cy=\"{cy}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr>" +
            "</pic:pic></a:graphicData></a:graphic>" +
            "</wp:anchor></w:drawing>";

        string documentXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" " +
            "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" " +
            "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\">\n" +
            "  <w:body>\n" +
            $"    <w:p><w:r><w:t xml:space=\"preserve\">Logo 1 (target): </w:t></w:r><w:r>{InlineDrawing(1, "Logo1", "rId1", 914400, 914400, withCrop: true)}</w:r></w:p>\n" +
            $"    <w:p><w:r><w:t xml:space=\"preserve\">Logo 2 (shared preserved): </w:t></w:r><w:r>{InlineDrawing(2, "Logo2", "rId1", 914400, 914400, withCrop: false)}</w:r></w:p>\n" +
            $"    <w:p><w:r><w:t xml:space=\"preserve\">Chart 1: </w:t></w:r><w:r>{InlineDrawing(3, "Chart1", "rId2", 1828800, 914400, withCrop: false)}</w:r></w:p>\n" +
            $"    <w:p><w:r><w:t xml:space=\"preserve\">Floating image: </w:t></w:r><w:r>{FloatingDrawing(4, "FloatingBanner", "rId2", 914400, 914400)}</w:r></w:p>\n" +
            $"    <w:p><w:r><w:t xml:space=\"preserve\">Tracked image: </w:t></w:r><w:ins w:id=\"1\" w:author=\"Reviewer\" w:date=\"2026-01-01T00:00:00Z\"><w:r>{InlineDrawing(5, "TrackedImage", "rId2", 914400, 914400, withCrop: false)}</w:r></w:ins></w:p>\n" +
            "    <w:sectPr/>\n" +
            "  </w:body>\n" +
            "</w:document>\n";

        string stylesXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<w:styles xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">\n" +
            "  <w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/></w:style>\n" +
            "</w:styles>\n";

        AddTextEntry(archive, "[Content_Types].xml", contentTypes);
        AddTextEntry(archive, "_rels/.rels", BuildRootRelsXml());
        AddTextEntry(archive, "word/_rels/document.xml.rels", docRels);
        AddTextEntry(archive, "word/document.xml", documentXml);
        AddTextEntry(archive, "word/styles.xml", stylesXml);

        AddBinaryEntry(archive, "word/media/image1.png", image1Png);
        AddBinaryEntry(archive, "word/media/image2.png", image2Png);
    }

    private static void AddBinaryEntry(ZipArchive archive, string entryName, byte[] bytes)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        entry.LastWriteTime = FixedEntryTimestamp;
        using var stream = entry.Open();
        stream.Write(bytes, 0, bytes.Length);
    }

    private static byte[] BuildSolidPng2x2(byte r, byte g, byte b)
    {
        // Minimal valid 2x2 RGBA PNG with deterministic zlib deflate + CRC32.
        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        // IHDR: width=2, height=2, bitDepth=8, colorType=2 (RGB), comp=0, filter=0, interlace=0
        byte[] ihdr = [0, 0, 0, 2, 0, 0, 0, 2, 8, 2, 0, 0, 0];
        WritePngChunk(ms, "IHDR", ihdr);

        // Scanlines: 2 rows, each = filter byte (0) + 2 RGB pixels (6 bytes) = 7 bytes/row = 14 bytes
        byte[] raw =
        [
            0, r, g, b, r, g, b,
            0, r, g, b, r, g, b
        ];
        byte[] compressed;
        using (var zlibOut = new MemoryStream())
        {
            using (var zlib = new ZLibStream(zlibOut, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(raw, 0, raw.Length);
            }
            compressed = zlibOut.ToArray();
        }
        WritePngChunk(ms, "IDAT", compressed);
        WritePngChunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static void WritePngChunk(Stream dest, string type, byte[] data)
    {
        byte[] lenBytes = BitConverter.GetBytes(data.Length);
        if (BitConverter.IsLittleEndian) Array.Reverse(lenBytes);
        byte[] typeBytes = Encoding.ASCII.GetBytes(type);

        dest.Write(lenBytes, 0, 4);
        dest.Write(typeBytes, 0, 4);
        if (data.Length > 0) dest.Write(data, 0, data.Length);

        uint crc = Crc32(typeBytes, data);
        byte[] crcBytes = BitConverter.GetBytes(crc);
        if (BitConverter.IsLittleEndian) Array.Reverse(crcBytes);
        dest.Write(crcBytes, 0, 4);
    }

    private static uint Crc32(byte[] typeBytes, byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte bt in typeBytes) crc = UpdateCrc(crc, bt);
        foreach (byte bt in data) crc = UpdateCrc(crc, bt);
        return crc ^ 0xFFFFFFFF;
    }

    private static uint UpdateCrc(uint crc, byte b)
    {
        crc ^= b;
        for (int i = 0; i < 8; i++)
        {
            crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : (crc >> 1);
        }
        return crc;
    }

    private static void WriteS06Docx(
        string path,
        string periodHeader,
        string metricLabel,
        string mergedNoteText)
    {
        string body =
            "    <w:p><w:r><w:t>S06 Table Fixture</w:t></w:r></w:p>\n" +
            // Table 1: regular + gridSpan + vMerge + tblHeader + cantSplit + shading/borders
            "    <w:tbl>\n" +
            "      <w:tblPr><w:tblW w:w=\"7200\" w:type=\"dxa\"/><w:tblBorders>" +
            "<w:top w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"auto\"/>" +
            "<w:left w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"auto\"/>" +
            "<w:bottom w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"auto\"/>" +
            "<w:right w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"auto\"/>" +
            "<w:insideH w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"auto\"/>" +
            "<w:insideV w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"auto\"/>" +
            "</w:tblBorders></w:tblPr>\n" +
            "      <w:tblGrid><w:gridCol w:w=\"2400\"/><w:gridCol w:w=\"2400\"/><w:gridCol w:w=\"2400\"/></w:tblGrid>\n" +
            "      <w:tr><w:trPr><w:cantSplit/><w:tblHeader/></w:trPr>" +
            "<w:tc><w:tcPr><w:tcW w:w=\"2400\" w:type=\"dxa\"/><w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"D9E1F2\"/></w:tcPr><w:p><w:r><w:rPr><w:b/></w:rPr><w:t>Metric</w:t></w:r></w:p></w:tc>" +
            $"<w:tc><w:tcPr><w:tcW w:w=\"4800\" w:type=\"dxa\"/><w:gridSpan w:val=\"2\"/><w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"D9E1F2\"/></w:tcPr><w:p><w:r><w:rPr><w:b/></w:rPr><w:t>{periodHeader}</w:t></w:r></w:p></w:tc>" +
            "</w:tr>\n" +
            "      <w:tr><w:trPr><w:cantSplit/></w:trPr>" +
            $"<w:tc><w:tcPr><w:tcW w:w=\"2400\" w:type=\"dxa\"/><w:vMerge w:val=\"restart\"/></w:tcPr><w:p><w:r><w:t>{metricLabel}</w:t></w:r></w:p></w:tc>" +
            "<w:tc><w:tcPr><w:tcW w:w=\"2400\" w:type=\"dxa\"/></w:tcPr><w:p><w:r><w:t>2024: 100</w:t></w:r></w:p></w:tc>" +
            "<w:tc><w:tcPr><w:tcW w:w=\"2400\" w:type=\"dxa\"/></w:tcPr><w:p><w:r><w:t>2025: 120</w:t></w:r></w:p></w:tc>" +
            "</w:tr>\n" +
            "      <w:tr><w:trPr><w:cantSplit/></w:trPr>" +
            "<w:tc><w:tcPr><w:tcW w:w=\"2400\" w:type=\"dxa\"/><w:vMerge/></w:tcPr><w:p/></w:tc>" +
            "<w:tc><w:tcPr><w:tcW w:w=\"2400\" w:type=\"dxa\"/></w:tcPr><w:p><w:r><w:t>Q1: 25</w:t></w:r></w:p></w:tc>" +
            "<w:tc><w:tcPr><w:tcW w:w=\"2400\" w:type=\"dxa\"/></w:tcPr><w:p><w:r><w:t>Q1: 30</w:t></w:r></w:p></w:tc>" +
            "</w:tr>\n" +
            "      <w:tr><w:trPr><w:cantSplit/></w:trPr>" +
            "<w:tc><w:tcPr><w:tcW w:w=\"2400\" w:type=\"dxa\"/></w:tcPr><w:p><w:r><w:t>Notes</w:t></w:r></w:p></w:tc>" +
            $"<w:tc><w:tcPr><w:tcW w:w=\"4800\" w:type=\"dxa\"/><w:gridSpan w:val=\"2\"/></w:tcPr><w:p><w:r><w:t xml:space=\"preserve\">{mergedNoteText}</w:t></w:r></w:p></w:tc>" +
            "</w:tr>\n" +
            "    </w:tbl>\n" +
            "    <w:p><w:r><w:t>Nested Table Section</w:t></w:r></w:p>\n" +
            // Table 2: nested table inside tc
            "    <w:tbl>\n" +
            "      <w:tblGrid><w:gridCol w:w=\"3600\"/><w:gridCol w:w=\"3600\"/></w:tblGrid>\n" +
            "      <w:tr><w:tc><w:p><w:r><w:t>Outer cell</w:t></w:r></w:p>" +
            "<w:tbl><w:tblGrid><w:gridCol w:w=\"3200\"/></w:tblGrid><w:tr><w:tc><w:p><w:r><w:t>Inner nested cell</w:t></w:r></w:p></w:tc></w:tr></w:tbl>" +
            "<w:p/></w:tc><w:tc><w:p><w:r><w:t>Outer right</w:t></w:r></w:p></w:tc></w:tr>\n" +
            "    </w:tbl>\n" +
            "    <w:p><w:r><w:t>Irregular Grid Section</w:t></w:r></w:p>\n" +
            // Table 3: irregular gridBefore mismatch
            "    <w:tbl>\n" +
            "      <w:tblGrid><w:gridCol w:w=\"2400\"/><w:gridCol w:w=\"2400\"/><w:gridCol w:w=\"2400\"/></w:tblGrid>\n" +
            "      <w:tr><w:trPr><w:gridBefore w:val=\"1\"/></w:trPr><w:tc><w:p><w:r><w:t>Shifted cell</w:t></w:r></w:p></w:tc></w:tr>\n" +
            "    </w:tbl>\n";

        WriteDocxWithNumberingAndStyles(path, body);
    }

    private static void WriteS05OldEnDocx(string path)
    {
        string body =
            "    <w:p><w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr><w:r><w:t>Section 1 Heading</w:t></w:r></w:p>\n" +
            "    <w:p><w:pPr><w:pStyle w:val=\"ListParagraph\"/><w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"1\"/></w:numPr></w:pPr><w:r><w:t>First numbered item.</w:t></w:r></w:p>\n" +
            "    <w:p><w:pPr><w:pStyle w:val=\"ListParagraph\"/><w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"1\"/></w:numPr></w:pPr><w:r><w:t>Second numbered item to delete.</w:t></w:r></w:p>\n" +
            "    <w:p><w:pPr><w:pStyle w:val=\"ListParagraph\"/><w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"1\"/></w:numPr></w:pPr><w:r><w:t>Third numbered item preserved.</w:t></w:r></w:p>\n" +
            "    <w:p><w:pPr><w:sectPr><w:pgSz w:w=\"12240\" w:h=\"15840\"/></w:sectPr></w:pPr><w:r><w:t>Body paragraph with section break.</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>Duplicate paragraph.</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>Duplicate paragraph.</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t xml:space=\"preserve\">Protected </w:t></w:r><w:bookmarkStart w:id=\"0\" w:name=\"BmS05\"/><w:r><w:t>bookmarked</w:t></w:r><w:bookmarkEnd w:id=\"0\"/><w:r><w:t xml:space=\"preserve\"> paragraph.</w:t></w:r></w:p>\n" +
            "    <w:p><w:pPr><w:pStyle w:val=\"Normal\"/></w:pPr><w:r><w:t>Final preserved paragraph.</w:t></w:r></w:p>\n";

        WriteDocxWithNumberingAndStyles(path, body);
    }

    private static void WriteS05GoldenEnDocx(string path)
    {
        string body =
            "    <w:p><w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr><w:r><w:t>Section 1 Heading</w:t></w:r></w:p>\n" +
            "    <w:p><w:pPr><w:pStyle w:val=\"ListParagraph\"/><w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"1\"/></w:numPr></w:pPr><w:r><w:t>First numbered item.</w:t></w:r></w:p>\n" +
            "    <w:p><w:pPr><w:pStyle w:val=\"ListParagraph\"/><w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"1\"/></w:numPr></w:pPr><w:r><w:t>Inserted numbered item.</w:t></w:r></w:p>\n" +
            "    <w:p><w:pPr><w:pStyle w:val=\"ListParagraph\"/><w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"1\"/></w:numPr></w:pPr><w:r><w:t>Third numbered item preserved.</w:t></w:r></w:p>\n" +
            "    <w:p><w:pPr><w:sectPr><w:pgSz w:w=\"12240\" w:h=\"15840\"/></w:sectPr></w:pPr><w:r><w:t>Body paragraph with section break.</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>Duplicate paragraph.</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t>Duplicate paragraph.</w:t></w:r></w:p>\n" +
            "    <w:p><w:r><w:t xml:space=\"preserve\">Protected </w:t></w:r><w:bookmarkStart w:id=\"0\" w:name=\"BmS05\"/><w:r><w:t>bookmarked</w:t></w:r><w:bookmarkEnd w:id=\"0\"/><w:r><w:t xml:space=\"preserve\"> paragraph.</w:t></w:r></w:p>\n" +
            "    <w:p><w:pPr><w:pStyle w:val=\"Normal\"/></w:pPr><w:r><w:t>Final preserved paragraph.</w:t></w:r></w:p>\n" +
            "    <w:p><w:pPr><w:pStyle w:val=\"Normal\"/></w:pPr><w:r><w:t>Inserted trailing note.</w:t></w:r></w:p>\n";

        WriteDocxWithNumberingAndStyles(path, body);
    }

    private static void WriteDocxWithNumberingAndStyles(string path, string bodyContent)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);

        string contentTypes =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">\n" +
            "  <Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>\n" +
            "  <Default Extension=\"xml\" ContentType=\"application/xml\"/>\n" +
            "  <Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>\n" +
            "  <Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/>\n" +
            "  <Override PartName=\"/word/numbering.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.numbering+xml\"/>\n" +
            "</Types>\n";

        string docRels =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">\n" +
            "  <Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>\n" +
            "  <Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/numbering\" Target=\"numbering.xml\"/>\n" +
            "</Relationships>\n";

        string documentXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">\n" +
            "  <w:body>\n" +
            bodyContent +
            "    <w:sectPr><w:pgSz w:w=\"12240\" w:h=\"15840\"/></w:sectPr>\n" +
            "  </w:body>\n" +
            "</w:document>\n";

        string stylesXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<w:styles xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">\n" +
            "  <w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/></w:style>\n" +
            "  <w:style w:type=\"paragraph\" w:styleId=\"Heading1\"><w:name w:val=\"heading 1\"/></w:style>\n" +
            "  <w:style w:type=\"paragraph\" w:styleId=\"ListParagraph\"><w:name w:val=\"List Paragraph\"/></w:style>\n" +
            "</w:styles>\n";

        string numberingXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<w:numbering xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">\n" +
            "  <w:abstractNum w:abstractNumId=\"0\">\n" +
            "    <w:lvl w:ilvl=\"0\"><w:start w:val=\"1\"/><w:numFmt w:val=\"decimal\"/><w:lvlText w:val=\"%1.\"/><w:lvlJc w:val=\"left\"/></w:lvl>\n" +
            "  </w:abstractNum>\n" +
            "  <w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/></w:num>\n" +
            "</w:numbering>\n";

        AddTextEntry(archive, "[Content_Types].xml", contentTypes);
        AddTextEntry(archive, "_rels/.rels", BuildRootRelsXml());
        AddTextEntry(archive, "word/_rels/document.xml.rels", docRels);
        AddTextEntry(archive, "word/document.xml", documentXml);
        AddTextEntry(archive, "word/styles.xml", stylesXml);
        AddTextEntry(archive, "word/numbering.xml", numberingXml);
    }

    private static void WriteS04TrackOldEnDocx(string path)
    {
        string body =
            "    <w:p>" +
            "<w:r><w:rPr><w:b/></w:rPr><w:t xml:space=\"preserve\">Baseline </w:t></w:r>" +
            "<w:r><w:rPr><w:color w:val=\"0000FF\"/></w:rPr><w:t xml:space=\"preserve\">blue notice </w:t></w:r>" +
            "<w:r><w:t xml:space=\"preserve\">revenue was NT$100 billion in 2024.</w:t></w:r>" +
            "<w:hyperlink w:anchor=\"Ref1\"><w:r><w:rPr><w:color w:val=\"0563C1\"/><w:u w:val=\"single\"/></w:rPr><w:t xml:space=\"preserve\"> See Note 1</w:t></w:r></w:hyperlink>" +
            "</w:p>\n" +
            "    <w:p><w:r><w:t>Alpha beta gamma.</w:t></w:r></w:p>\n" +
            "    <w:p>" +
            "<w:r><w:t xml:space=\"preserve\">Prefix </w:t></w:r>" +
            "<w:r><w:t xml:space=\"preserve\">  old value  </w:t></w:r>" +
            "<w:r><w:t xml:space=\"preserve\"> suffix</w:t></w:r>" +
            "</w:p>\n" +
            "    <w:p><w:r><w:t>Unchanged trailing paragraph.</w:t></w:r></w:p>\n";

        WriteDocxWithStylesAndHeader(path, body);
    }

    private static void WriteS04TrackGoldenEnDocx(string path)
    {
        string body =
            "    <w:p>" +
            "<w:r><w:rPr><w:b/></w:rPr><w:t xml:space=\"preserve\">Baseline </w:t></w:r>" +
            "<w:r><w:rPr><w:color w:val=\"0000FF\"/></w:rPr><w:t xml:space=\"preserve\">blue notice </w:t></w:r>" +
            "<w:r><w:t xml:space=\"preserve\">revenue was NT$120 billion in 2025.</w:t></w:r>" +
            "<w:hyperlink w:anchor=\"Ref1\"><w:r><w:rPr><w:color w:val=\"0563C1\"/><w:u w:val=\"single\"/></w:rPr><w:t xml:space=\"preserve\"> See Note 1</w:t></w:r></w:hyperlink>" +
            "</w:p>\n" +
            "    <w:p><w:r><w:t>Alpha gamma delta.</w:t></w:r></w:p>\n" +
            "    <w:p>" +
            "<w:r><w:t xml:space=\"preserve\">Prefix </w:t></w:r>" +
            "<w:r><w:t xml:space=\"preserve\">  new value  </w:t></w:r>" +
            "<w:r><w:t xml:space=\"preserve\"> suffix</w:t></w:r>" +
            "</w:p>\n" +
            "    <w:p><w:r><w:t>Unchanged trailing paragraph.</w:t></w:r></w:p>\n";

        WriteDocxWithStylesAndHeader(path, body);
    }

    private static void WriteDocxWithStylesAndHeader(string path, string bodyContent)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);

        string contentTypes =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">\n" +
            "  <Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>\n" +
            "  <Default Extension=\"xml\" ContentType=\"application/xml\"/>\n" +
            "  <Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>\n" +
            "  <Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/>\n" +
            "  <Override PartName=\"/word/header1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.header+xml\"/>\n" +
            "</Types>\n";

        string docRels =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">\n" +
            "  <Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>\n" +
            "  <Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/header\" Target=\"header1.xml\"/>\n" +
            "</Relationships>\n";

        string documentXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" " +
            "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">\n" +
            "  <w:body>\n" +
            bodyContent +
            "    <w:sectPr><w:headerReference w:type=\"default\" r:id=\"rId2\"/></w:sectPr>\n" +
            "  </w:body>\n" +
            "</w:document>\n";

        string stylesXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<w:styles xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">\n" +
            "  <w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/></w:style>\n" +
            "</w:styles>\n";

        string headerXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<w:hdr xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:p><w:r><w:t>S04 Header Preserved</w:t></w:r></w:p></w:hdr>\n";

        AddTextEntry(archive, "[Content_Types].xml", contentTypes);
        AddTextEntry(archive, "_rels/.rels", BuildRootRelsXml());
        AddTextEntry(archive, "word/_rels/document.xml.rels", docRels);
        AddTextEntry(archive, "word/document.xml", documentXml);
        AddTextEntry(archive, "word/styles.xml", stylesXml);
        AddTextEntry(archive, "word/header1.xml", headerXml);
    }

    private static void WritePreExistingRevisionsDocx(string path)
    {
        WriteBodyDocx(
            path,
            "<w:p><w:r><w:t xml:space=\"preserve\">Prior </w:t></w:r>" +
            "<w:del w:id=\"7\" w:author=\"PriorUser\" w:date=\"2025-12-01T00:00:00Z\"><w:r><w:delText>old</w:delText></w:r></w:del>" +
            "<w:ins w:id=\"8\" w:author=\"PriorUser\" w:date=\"2025-12-01T00:00:00Z\"><w:r><w:t>existing</w:t></w:r></w:ins>" +
            "</w:p>" +
            "<w:p><w:r><w:t>Clean second paragraph target.</w:t></w:r></w:p>");
    }

    private static void WriteS03OldEnDocx(string path)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);

        string contentTypes =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">\n" +
            "  <Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>\n" +
            "  <Default Extension=\"xml\" ContentType=\"application/xml\"/>\n" +
            "  <Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>\n" +
            "  <Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/>\n" +
            "  <Override PartName=\"/word/header1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.header+xml\"/>\n" +
            "</Types>\n";

        string docRels =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">\n" +
            "  <Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>\n" +
            "  <Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/header\" Target=\"header1.xml\"/>\n" +
            "</Relationships>\n";

        string documentXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" " +
            "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">\n" +
            "  <w:body>\n" +
            "    <w:p>" +
            "<w:r><w:rPr><w:b/></w:rPr><w:t xml:space=\"preserve\">Baseline </w:t></w:r>" +
            "<w:r><w:rPr><w:color w:val=\"0000FF\"/></w:rPr><w:t xml:space=\"preserve\">blue notice </w:t></w:r>" +
            "<w:r><w:t xml:space=\"preserve\">revenue was NT$100 billion in </w:t></w:r>" +
            "<w:r><w:rPr><w:color w:val=\"FF0000\"/></w:rPr><w:t>2024</w:t></w:r>" +
            "<w:r><w:t xml:space=\"preserve\">. </w:t></w:r>" +
            "<w:hyperlink w:anchor=\"SectionRef\"><w:r><w:rPr><w:color w:val=\"0563C1\"/><w:u w:val=\"single\"/></w:rPr><w:t>See Note 1</w:t></w:r></w:hyperlink>" +
            "</w:p>\n" +
            "    <w:p>" +
            "<w:r><w:t xml:space=\"preserve\">Prefix </w:t></w:r>" +
            "<w:r><w:t xml:space=\"preserve\">  middle target  </w:t></w:r>" +
            "<w:r><w:t xml:space=\"preserve\"> suffix</w:t></w:r>" +
            "</w:p>\n" +
            "    <w:p>" +
            "<w:r><w:t xml:space=\"preserve\">Page </w:t></w:r>" +
            "<w:fldSimple w:instr=\" PAGE \"><w:r><w:t>1</w:t></w:r></w:fldSimple>" +
            "<w:r><w:t xml:space=\"preserve\"> end</w:t></w:r>" +
            "</w:p>\n" +
            "    <w:p>" +
            "<w:r><w:t xml:space=\"preserve\">Before </w:t></w:r>" +
            "<w:bookmarkStart w:id=\"0\" w:name=\"SectionRef\"/>" +
            "<w:r><w:t>inside</w:t></w:r>" +
            "<w:bookmarkEnd w:id=\"0\"/>" +
            "<w:r><w:t xml:space=\"preserve\"> after</w:t></w:r>" +
            "</w:p>\n" +
            "    <w:p>" +
            "<w:r><w:t>Surrogate test: \uD83D\uDE00 end</w:t></w:r>" +
            "</w:p>\n" +
            "    <w:p>" +
            "<w:r><w:t xml:space=\"preserve\">Fixed </w:t></w:r>" +
            "<w:ins w:id=\"1\" w:author=\"Reviewer\" w:date=\"2026-01-01T00:00:00Z\"><w:r><w:t>inserted</w:t></w:r></w:ins>" +
            "</w:p>\n" +
            "    <w:sectPr><w:headerReference w:type=\"default\" r:id=\"rId2\"/></w:sectPr>\n" +
            "  </w:body>\n" +
            "</w:document>\n";

        string stylesXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<w:styles xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">\n" +
            "  <w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/></w:style>\n" +
            "</w:styles>\n";

        string headerXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<w:hdr xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:p><w:r><w:t>S03 Header Preserved</w:t></w:r></w:p></w:hdr>\n";

        AddTextEntry(archive, "[Content_Types].xml", contentTypes);
        AddTextEntry(archive, "_rels/.rels", BuildRootRelsXml());
        AddTextEntry(archive, "word/_rels/document.xml.rels", docRels);
        AddTextEntry(archive, "word/document.xml", documentXml);
        AddTextEntry(archive, "word/styles.xml", stylesXml);
        AddTextEntry(archive, "word/header1.xml", headerXml);
    }

    private static void WriteS04SimpleComparisonDocx(string path)
    {
        string body =
            "<w:p><w:pPr><w:pStyle w:val=\"Normal\"/></w:pPr><w:r><w:t>Baseline paragraph unchanged.</w:t></w:r></w:p>" +
            "<w:p>" +
            "<w:r><w:rPr><w:color w:val=\"0000FF\"/></w:rPr><w:t xml:space=\"preserve\">Revenue </w:t></w:r>" +
            "<w:del w:id=\"1\" w:author=\"Reviewer\" w:date=\"2026-01-01T00:00:00Z\"><w:r><w:delText>100</w:delText></w:r></w:del>" +
            "<w:ins w:id=\"2\" w:author=\"Reviewer\" w:date=\"2026-01-01T00:00:00Z\"><w:r><w:rPr><w:b/><w:color w:val=\"FF0000\"/></w:rPr><w:t>120</w:t></w:r></w:ins>" +
            "<w:r><w:t xml:space=\"preserve\"> million.</w:t></w:r>" +
            "</w:p>" +
            "<w:tbl>" +
            "<w:tblGrid><w:gridCol w:w=\"2400\"/><w:gridCol w:w=\"2400\"/></w:tblGrid>" +
            "<w:tr><w:tc><w:p><w:r><w:t>Metric</w:t></w:r></w:p></w:tc>" +
            "<w:tc><w:p><w:del w:id=\"3\" w:author=\"Reviewer\" w:date=\"2026-01-01T00:00:00Z\"><w:r><w:delText>2024</w:delText></w:r></w:del>" +
            "<w:ins w:id=\"4\" w:author=\"Reviewer\" w:date=\"2026-01-01T00:00:00Z\"><w:r><w:t>2025</w:t></w:r></w:ins></w:p></w:tc></w:tr>" +
            "</w:tbl>";

        WriteBodyDocx(path, body);
    }

    private static void WriteS04ComplexComparisonDocx(string path)
    {
        string body =
            "<w:p><w:r><w:t>Simple part: </w:t></w:r>" +
            "<w:del w:id=\"10\" w:author=\"Reviewer\" w:date=\"2026-01-01T00:00:00Z\"><w:r><w:delText>old</w:delText></w:r></w:del>" +
            "<w:ins w:id=\"11\" w:author=\"Reviewer\" w:date=\"2026-01-01T00:00:00Z\"><w:r><w:t>new</w:t></w:r></w:ins></w:p>" +
            "<w:p>" +
            "<w:moveFromRangeStart w:id=\"12\" w:name=\"move1\" w:author=\"Reviewer\" w:date=\"2026-01-01T00:00:00Z\"/>" +
            "<w:moveFrom w:id=\"13\" w:author=\"Reviewer\" w:date=\"2026-01-01T00:00:00Z\"><w:r><w:t>Moved clause</w:t></w:r></w:moveFrom>" +
            "<w:moveFromRangeEnd w:id=\"12\"/>" +
            "</w:p>" +
            "<w:p>" +
            "<w:pPr><w:pPrChange w:id=\"14\" w:author=\"Reviewer\" w:date=\"2026-01-01T00:00:00Z\"><w:pPr/></w:pPrChange></w:pPr>" +
            "<w:r><w:rPr><w:b/><w:rPrChange w:id=\"15\" w:author=\"Reviewer\" w:date=\"2026-01-01T00:00:00Z\"><w:rPr/></w:rPrChange></w:rPr><w:t>Formatted change</w:t></w:r>" +
            "</w:p>";

        WriteBodyDocx(path, body);
    }

    private static void WriteS08StoriesAndProtectedDocx(string path)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);

        string contentTypes =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">\n" +
            "  <Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>\n" +
            "  <Default Extension=\"xml\" ContentType=\"application/xml\"/>\n" +
            "  <Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>\n" +
            "  <Override PartName=\"/word/header1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.header+xml\"/>\n" +
            "  <Override PartName=\"/word/footer1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.footer+xml\"/>\n" +
            "  <Override PartName=\"/word/footnotes.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.footnotes+xml\"/>\n" +
            "  <Override PartName=\"/word/endnotes.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.endnotes+xml\"/>\n" +
            "  <Override PartName=\"/word/comments.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.comments+xml\"/>\n" +
            "  <Override PartName=\"/word/settings.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.settings+xml\"/>\n" +
            "</Types>\n";

        string docRels =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">\n" +
            "  <Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/header\" Target=\"header1.xml\"/>\n" +
            "  <Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/footer\" Target=\"footer1.xml\"/>\n" +
            "  <Relationship Id=\"rId3\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/footnotes\" Target=\"footnotes.xml\"/>\n" +
            "  <Relationship Id=\"rId4\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/endnotes\" Target=\"endnotes.xml\"/>\n" +
            "  <Relationship Id=\"rId5\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/comments\" Target=\"comments.xml\"/>\n" +
            "  <Relationship Id=\"rId6\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/settings\" Target=\"settings.xml\"/>\n" +
            "</Relationships>\n";

        string documentXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" " +
            "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" " +
            "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" " +
            "xmlns:v=\"urn:schemas-microsoft-com:vml\">\n" +
            "  <w:body>\n" +
            "    <w:p><w:r><w:t>Main story paragraph with footnote and comment.</w:t></w:r>" +
            "<w:r><w:footnoteReference w:id=\"1\"/></w:r>" +
            "<w:r><w:endnoteReference w:id=\"1\"/></w:r>" +
            "<w:commentReference w:id=\"1\"/></w:p>\n" +
            "    <w:p><w:fldSimple w:instr=\" PAGE \"><w:r><w:t>1</w:t></w:r></w:fldSimple></w:p>\n" +
            "    <w:sdt><w:sdtPr><w:alias w:val=\"Tag1\"/></w:sdtPr><w:sdtContent><w:p><w:r><w:t>Content Control Text</w:t></w:r></w:p></w:sdtContent></w:sdt>\n" +
            "    <w:p><w:r><w:pict><v:shape id=\"Box1\"><v:textbox><w:txbxContent><w:p><w:r><w:t>TextBox content</w:t></w:r></w:p></w:txbxContent></v:textbox></v:shape></w:pict></w:r></w:p>\n" +
            "    <w:p><w:r><w:drawing><wp:anchor distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\" simplePos=\"0\" relativeHeight=\"0\" behindDoc=\"0\" locked=\"0\" layoutInCell=\"1\" allowOverlap=\"1\"><wp:simplePos x=\"0\" y=\"0\"/><wp:positionH relativeFrom=\"column\"><wp:posOffset>0</wp:posOffset></wp:positionH><wp:positionV relativeFrom=\"paragraph\"><wp:posOffset>0</wp:posOffset></wp:positionV><wp:extent cx=\"914400\" cy=\"914400\"/><wp:wrapNone/><wp:docPr id=\"1\" name=\"Floating1\"/></wp:anchor></w:drawing></w:r></w:p>\n" +
            "    <w:sectPr><w:headerReference w:type=\"default\" r:id=\"rId1\"/><w:footerReference w:type=\"default\" r:id=\"rId2\"/></w:sectPr>\n" +
            "  </w:body>\n" +
            "</w:document>\n";

        string headerXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<w:hdr xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:p><w:r><w:t>Header Story</w:t></w:r></w:p></w:hdr>\n";
        string footerXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<w:ftr xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:p><w:r><w:t>Footer Story</w:t></w:r></w:p></w:ftr>\n";
        string footnotesXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<w:footnotes xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">" +
            "<w:footnote w:id=\"1\"><w:p><w:r><w:t>Footnote 1</w:t></w:r></w:p></w:footnote></w:footnotes>\n";
        string endnotesXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<w:endnotes xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">" +
            "<w:endnote w:id=\"1\"><w:p><w:r><w:t>Endnote 1</w:t></w:r></w:p></w:endnote></w:endnotes>\n";
        string commentsXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<w:comments xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">" +
            "<w:comment w:id=\"1\" w:author=\"Reviewer\" w:date=\"2026-01-01T00:00:00Z\"><w:p><w:r><w:t>Check this.</w:t></w:r></w:p></w:comment></w:comments>\n";
        string settingsXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<w:settings xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">" +
            "<w:documentProtection w:edit=\"readOnly\" w:enforcement=\"1\"/></w:settings>\n";

        AddTextEntry(archive, "[Content_Types].xml", contentTypes);
        AddTextEntry(archive, "_rels/.rels", BuildRootRelsXml());
        AddTextEntry(archive, "word/_rels/document.xml.rels", docRels);
        AddTextEntry(archive, "word/document.xml", documentXml);
        AddTextEntry(archive, "word/header1.xml", headerXml);
        AddTextEntry(archive, "word/footer1.xml", footerXml);
        AddTextEntry(archive, "word/footnotes.xml", footnotesXml);
        AddTextEntry(archive, "word/endnotes.xml", endnotesXml);
        AddTextEntry(archive, "word/comments.xml", commentsXml);
        AddTextEntry(archive, "word/settings.xml", settingsXml);
    }

    private static void WriteBodyDocx(string path, string bodyContent, string finalSectPr = "<w:sectPr/>")
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);

        string documentXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">\n" +
            $"  <w:body>{bodyContent}{finalSectPr}</w:body>\n" +
            "</w:document>\n";

        AddTextEntry(archive, "[Content_Types].xml", BuildContentTypesXml(includeVba: false));
        AddTextEntry(archive, "_rels/.rels", BuildRootRelsXml());
        AddTextEntry(archive, "word/_rels/document.xml.rels", BuildDocumentRelsXml(externalTarget: null));
        AddTextEntry(archive, "word/document.xml", documentXml);
    }

    private static void WriteValidDocx(string path, string bodyText, bool includeTrackedRevision)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);

        AddTextEntry(archive, "[Content_Types].xml", BuildContentTypesXml(includeVba: false));
        AddTextEntry(archive, "_rels/.rels", BuildRootRelsXml());
        AddTextEntry(archive, "word/_rels/document.xml.rels", BuildDocumentRelsXml(externalTarget: null));
        AddTextEntry(archive, "word/document.xml", BuildDocumentXml(bodyText, includeTrackedRevision));
    }

    private static void WriteCorruptZipDocx(string path)
    {
        byte[] corruptBytes =
        [
            0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x00, 0x00,
            0x08, 0x00, 0x00, 0x00, 0x21, 0x00, 0xDE, 0xAD,
            0xBE, 0xEF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0x00
        ];
        File.WriteAllBytes(path, corruptBytes);
    }

    private static void WriteNotADocx(string path)
    {
        File.WriteAllText(
            path,
            "NOT_A_DOCX: Synthetic plain-text payload for DeltaCAT P0-001 safety validation.\n",
            Utf8NoBom);
    }

    private static void WriteEncryptedOle2Docx(string path)
    {
        byte[] buffer = new byte[4096];
        byte[] ole2Magic = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
        Array.Copy(ole2Magic, buffer, ole2Magic.Length);

        byte[] marker = Encoding.ASCII.GetBytes("EncryptedPackage-Synthetic-Stub");
        Array.Copy(marker, 0, buffer, 512, marker.Length);

        File.WriteAllBytes(path, buffer);
    }

    private static void WriteZipSlipDocx(string path)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);

        AddTextEntry(archive, "[Content_Types].xml", BuildContentTypesXml(includeVba: false));
        AddTextEntry(archive, "_rels/.rels", BuildRootRelsXml());
        AddTextEntry(archive, "word/_rels/document.xml.rels", BuildDocumentRelsXml(externalTarget: null));
        AddTextEntry(archive, "word/document.xml", BuildDocumentXml("Zip-Slip negative fixture", false));
        AddTextEntry(archive, "../../evil.txt", "zip-slip traversal payload");
    }

    private static void WriteExternalRelDocx(string path)
    {
        // Dangerous external relationship: an attached template makes Word
        // fetch outside content, so it must stay blocked. (Plain hyperlinks
        // are inert and covered by hyperlink-rel.docx instead.)
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);

        AddTextEntry(archive, "[Content_Types].xml", BuildContentTypesXml(includeVba: false));
        AddTextEntry(archive, "_rels/.rels", BuildRootRelsXml());
        AddTextEntry(archive, "word/_rels/document.xml.rels", BuildDocumentRelsXml(
            "https://example.invalid/template.dotx",
            "http://schemas.openxmlformats.org/officeDocument/2006/relationships/attachedTemplate"));
        AddTextEntry(archive, "word/document.xml", BuildDocumentXml("External relationship negative fixture", false));
    }

    private static void WriteHyperlinkRelDocx(string path)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);

        AddTextEntry(archive, "[Content_Types].xml", BuildContentTypesXml(includeVba: false));
        AddTextEntry(archive, "_rels/.rels", BuildRootRelsXml());
        AddTextEntry(archive, "word/_rels/document.xml.rels", BuildDocumentRelsXml("https://example.invalid/report"));
        AddTextEntry(archive, "word/document.xml", BuildDocumentXml("Hyperlink relationship fixture", false));
    }

    private static void WriteZipBombDocx(string path)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);

        AddTextEntry(archive, "[Content_Types].xml", BuildContentTypesXml(includeVba: false));
        AddTextEntry(archive, "_rels/.rels", BuildRootRelsXml());
        AddTextEntry(archive, "word/_rels/document.xml.rels", BuildDocumentRelsXml(externalTarget: null));
        AddTextEntry(archive, "word/document.xml", BuildDocumentXml("Zip-bomb negative fixture", false));

        var bombEntry = archive.CreateEntry("word/unbounded-padding.txt", CompressionLevel.SmallestSize);
        bombEntry.LastWriteTime = FixedEntryTimestamp;
        using var entryStream = bombEntry.Open();
        byte[] chunk = new byte[1024 * 1024];
        Array.Fill(chunk, (byte)' ');
        for (int i = 0; i < 120; i++)
        {
            entryStream.Write(chunk, 0, chunk.Length);
        }
    }

    private static void WriteMacroEmbeddedDocx(string path)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);

        AddTextEntry(archive, "[Content_Types].xml", BuildContentTypesXml(includeVba: true));
        AddTextEntry(archive, "_rels/.rels", BuildRootRelsXml());
        AddTextEntry(archive, "word/_rels/document.xml.rels", BuildDocumentRelsXml(externalTarget: null));
        AddTextEntry(archive, "word/document.xml", BuildDocumentXml("Macro embedded negative fixture", false));

        var vbaEntry = archive.CreateEntry("word/vbaProject.bin", CompressionLevel.Optimal);
        vbaEntry.LastWriteTime = FixedEntryTimestamp;
        using var vbaStream = vbaEntry.Open();
        byte[] vbaStub = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0x56, 0x42, 0x41];
        vbaStream.Write(vbaStub, 0, vbaStub.Length);
    }

    private static void AddTextEntry(ZipArchive archive, string entryName, string content)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        entry.LastWriteTime = FixedEntryTimestamp;
        using var stream = entry.Open();
        byte[] bytes = Utf8NoBom.GetBytes(content);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static string BuildContentTypesXml(bool includeVba)
    {
        var vbaOverride = includeVba
            ? "\n  <Override PartName=\"/word/vbaProject.bin\" ContentType=\"application/vnd.ms-office.vbaProject\"/>"
            : string.Empty;

        return
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">\n" +
            "  <Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>\n" +
            "  <Default Extension=\"xml\" ContentType=\"application/xml\"/>\n" +
            "  <Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
            vbaOverride + "\n" +
            "</Types>\n";
    }

    private static string BuildRootRelsXml() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">\n" +
        "  <Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>\n" +
        "</Relationships>\n";

    private static string BuildDocumentRelsXml(
        string? externalTarget,
        string externalRelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink")
    {
        var extRel = externalTarget is null
            ? string.Empty
            : $"\n  <Relationship Id=\"rId99\" Type=\"{externalRelType}\" Target=\"{externalTarget}\" TargetMode=\"External\"/>";

        return
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            extRel + "\n" +
            "</Relationships>\n";
    }

    private static string BuildDocumentXml(string text, bool includeTrackedRevision)
    {
        var escaped = System.Security.SecurityElement.Escape(text) ?? string.Empty;
        var body = includeTrackedRevision
            ? $"<w:p><w:r><w:t>{escaped}</w:t></w:r><w:ins w:id=\"1\" w:author=\"Reviewer\" w:date=\"2026-01-01T00:00:00Z\"><w:r><w:t> [UPDATED]</w:t></w:r></w:ins></w:p>"
            : $"<w:p><w:r><w:t>{escaped}</w:t></w:r></w:p>";

        return
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
            "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">\n" +
            $"  <w:body>{body}<w:sectPr/></w:body>\n" +
            "</w:document>\n";
    }

    private static string ComputeSha256(string filePath)
    {
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexStringLower(hash);
    }
}
