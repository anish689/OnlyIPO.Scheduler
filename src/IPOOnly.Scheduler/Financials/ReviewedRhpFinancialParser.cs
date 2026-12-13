using System.Globalization;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;

namespace IPOOnly.Scheduler.Financials;

/// <summary>Exact-document table adapters; see docs/reviewed-rhp-parser.md for review provenance.</summary>
public static class ReviewedRhpFinancialParser
{
    /// <summary>
    /// The caller must hash the exact bytes opened as <paramref name="pdf"/>. Null permits the
    /// existing parser only for an unknown hash. Known-document failures must not fall back.
    /// No I/O other than reading the supplied PDF is performed. Source URLs are compared ordinally.
    /// </summary>
    public static IReadOnlyList<FinancialObservation>? TryParse(PdfDocument pdf, string sha256,
        string sourceUrl, DateTimeOffset at, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (FindProfile(sha256) is null) return null;
        int pageCount;
        try { pageCount = pdf.NumberOfPages; }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        { throw Failure("document_read"); }
        return ParseGeometry(pageCount, number =>
        {
            token.ThrowIfCancellationRequested();
            var page = pdf.GetPage(number);
            return new PageGeometry(number, page.Width, page.Height, page.GetWords().Select(w =>
                new WordGeometry(w.Text, w.BoundingBox.Left, w.BoundingBox.Right,
                    w.BoundingBox.Bottom, w.BoundingBox.Top)).ToArray());
        }, sha256, sourceUrl, at, token);
    }

    internal static IReadOnlyList<FinancialObservation>? ParseGeometry(int pageCount,
        Func<int, PageGeometry> readPage, string sha256, string sourceUrl, DateTimeOffset at, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var profile = FindProfile(sha256);
        if (profile is null) return null;
        if (!string.Equals(profile.Url, sourceUrl, StringComparison.Ordinal)) throw Failure("source_url");
        if (pageCount != profile.PageCount) throw Failure("page_count");
        PageGeometry? table = null;
        foreach (var spec in profile.Pages)
        {
            token.ThrowIfCancellationRequested();
            PageGeometry page;
            try { page = readPage(spec.Number); }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                // PDF reader exceptions, including InvalidDataException, can contain source text.
                throw Failure("document_read");
            }
            if (page.PageNumber != spec.Number || !Near(page.Width, spec.Width) || !Near(page.Height, spec.Height)
                || page.Words.Any(w => !ValidGeometry(w, page))) throw Failure("page_geometry");
            foreach (var anchor in spec.Anchors)
            {
                token.ThrowIfCancellationRequested();
                if (ReadText(Select(page, anchor.Box)) != anchor.Text) throw Failure("anchor");
            }
            if (spec.Number == profile.TablePage) table = page;
        }
        if (table is null) throw Failure("table_page");
        var rows = new List<FinancialObservation>(6);
        for (var metric = 0; metric < 2; metric++)
        for (var year = 0; year < 3; year++)
        {
            token.ThrowIfCancellationRequested();
            var column = profile.Columns[year];
            var line = profile.Rows[metric];
            var box = new Box(column.Left, column.Right, line.Bottom, line.Top);
            if (table.Words.Any(w => w.Bottom >= box.Bottom && w.Bottom < box.Top
                && w.Left < box.Left && w.Right > box.Left)) throw Failure("numeric_cell");
            var words = Select(table, box).OrderBy(w => w.Left).ToArray();
            var value = ReadAmount(words, box) / profile.CroreDivisor; // Explicit reviewed unit anchor: millions /10, lakhs /100.
            rows.Add(new(metric == 0 ? "revenue_from_operations" : "profit_after_tax",
                new DateOnly(2026 - year, 3, 31), profile.Basis, "yearly", value, "INR", "crore",
                "RHP", sourceUrl, profile.TablePage, at));
        }
        if (rows.Count != 6 || !FinancialValidation.Usable(rows)
            || rows.Any(x => FinancialValidation.IsRevenue(x.Metric) && x.Value < 0)
            || rows.GroupBy(x => x.Metric).Any(g => g.Select(x => x.PeriodEnd).Distinct().Count() != 3))
            throw Failure("observations");
        return rows.AsReadOnly();
    }

    private static Profile? FindProfile(string sha256) =>
        Profiles.FirstOrDefault(x => string.Equals(x.Hash, sha256, StringComparison.OrdinalIgnoreCase));
    private static bool Near(double actual, double expected) => double.IsFinite(actual) && Math.Abs(actual - expected) < 0.05;
    private static bool ValidGeometry(WordGeometry w, PageGeometry p) =>
        !string.IsNullOrWhiteSpace(w.Text) && double.IsFinite(w.Left) && double.IsFinite(w.Right)
        && double.IsFinite(w.Bottom) && double.IsFinite(w.Top) && w.Left >= 0 && w.Right >= w.Left
        && w.Right <= p.Width + 1 && w.Bottom >= 0 && w.Top >= w.Bottom && w.Top <= p.Height + 1;
    // PdfPig's Integris font boxes overlap in prose. Anchor membership therefore uses the
    // left/bottom origin; numeric cells additionally require the complete horizontal box below.
    private static IEnumerable<WordGeometry> Select(PageGeometry page, Box b) => page.Words.Where(w =>
        w.Left >= b.Left && w.Left < b.Right && w.Bottom >= b.Bottom && w.Bottom < b.Top);
    private static string ReadText(IEnumerable<WordGeometry> words) => string.Join(" ", words
        .OrderByDescending(w => Math.Round(w.Bottom / 3) * 3).ThenBy(w => w.Left)
        .Select(w => string.Join(" ", w.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))));
    private static decimal ReadAmount(WordGeometry[] words, Box b)
    {
        if (words.Length == 0 || words.Any(w => w.Right > b.Right)
            || words.Max(w => w.Bottom) - words.Min(w => w.Bottom) > 1) throw Failure("numeric_cell");
        // Join only adjacent fragments of one number, never whitespace-separated note/value columns.
        for (var i = 1; i < words.Length; i++)
            if (words[i].Left - words[i - 1].Right is < -0.25 or > 1.5) throw Failure("numeric_cell");
        var text = string.Concat(words.Select(w => w.Text));
        const string magnitude = @"(?:0|[1-9]\d*|[1-9]\d{0,2}(?:,\d{3})+)\.\d{2}";
        if (!Regex.IsMatch(text, $@"\A(?:-?{magnitude}|\({magnitude}\))\z", RegexOptions.CultureInvariant)
            || !decimal.TryParse(text, NumberStyles.Number | NumberStyles.AllowParentheses,
                CultureInfo.InvariantCulture, out var value)
            || value <= -10_000_000_000_000_000_000m || value >= 10_000_000_000_000_000_000m)
            throw Failure("numeric_cell");
        return value;
    }
    private static InvalidDataException Failure(string code) => new($"Reviewed RHP validation failed: {code}.");

    internal sealed record WordGeometry(string Text, double Left, double Right, double Bottom, double Top);
    internal sealed record PageGeometry(int PageNumber, double Width, double Height, IReadOnlyList<WordGeometry> Words);
    private sealed record Box(double Left, double Right, double Bottom, double Top);
    private sealed record Column(double Left, double Right);
    private sealed record Row(double Bottom, double Top);
    private sealed record Anchor(Box Box, string Text);
    private sealed record PageSpec(int Number, double Width, double Height, Anchor[] Anchors);
    private sealed record Profile(string Hash, string Url, int PageCount, int TablePage, string Basis,
        Column[] Columns, Row[] Rows, PageSpec[] Pages, decimal CroreDivisor = 10m);

    private static readonly Profile[] Profiles =
    [
        new("5067b2f21451612b0aefb91e140ec3ab493dbb2c1ce2517f5d0bc3ced302c162", "https://www.applcontainers.com/documents/investors-downloads/offer-documents/APPL_RHP_09.12.26_with_RFS.pdf", 598, 368, "consolidated",
            [new(334, 407), new(408, 480), new(481, 578)], [new(729, 736), new(549, 556)], [
            new(1, 595.44, 841.92, [
                new(new(480, 585, 816, 823), "RED HERRING PROSPECTUS"),
                new(new(500, 585, 807, 814), "Dated: December 9, 2026"),
                new(new(220, 380, 710, 719), "APPL CONTAINERS LIMITED"),
                new(new(205, 410, 698, 706), "Corporate Identity Number: U28129GJ2021PLC126531")
            ]),
            new(368, 595.303937, 841.889764, [
                new(new(40, 280, 804, 811), "APPL CONTAINERS LIMITED (Formerly APPL CONTAINERS PRIVATE LIMITED)"),
                new(new(40, 135, 797, 804), "(CIN: U28129GJ2021PLC126531)"),
                new(new(40, 345, 789, 796), "RESTATED CONSOLIDATED STATEMENT OF PROFIT & LOSS FOR THE PERIOD ENDED 30TH JUNE 2026"),
                new(new(440, 580, 782, 789), "(All amounts in Rs. Lakhs unless otherwise stated)"),
                new(new(265, 333, 758, 781), "FOR THE PERIOD ENDED 30th June 2026"),
                new(new(334, 407, 758, 781), "FOR THE YEAR ENDED 31st March 2026"),
                new(new(408, 480, 758, 781), "FOR THE YEAR ENDED 31st March 2025"),
                new(new(481, 578, 758, 781), "FOR THE YEAR ENDED 31st March 2024"),
                new(new(40, 225, 729, 736), "Revenue from Operations"),
                new(new(235, 255, 729, 736), "31"),
                new(new(40, 225, 549, 556), "RESTATED PROFIT/(LOSS) FOR THE PERIOD")
            ])
        ], CroreDivisor: 100m),
        new("bb3ba8ffb64fd0e9232b48a6cca76267510e496482cf07714f8ba675e3f2caa5", "https://www.govindahnutrition.com/_files/ugd/6f66a5_7e05ef6e53a04864824de81e3ab6a755.pdf", 432, 259, "standalone",
            [new(368, 428), new(429, 490), new(491, 552)], [new(717, 725), new(349, 357)], [
            new(1, 595.32, 841.92, [
                new(new(450, 560, 795, 815), "Red Herring Prospectus December 07, 2026"),
                new(new(215, 400, 675, 686), "GOVINDAH NUTRITION LIMITED")
            ]),
            new(225, 595.32, 841.92, [
                new(new(70, 400, 115, 125), "SUBSIDIARY OF OUR COMPANY"),
                new(new(70, 555, 92, 102), "As on the date of this Red Herring Prospectus, our Company does not have any subsidiary company.")
            ]),
            new(259, 595.32, 841.92, [
                new(new(160, 500, 776, 786), "ANNEXURE - II: RESTATED STATEMENT OF PROFIT AND LOSS"),
                new(new(485, 552, 766, 774), "(Rs. in Lakhs)"),
                new(new(300, 368, 733, 742), "30-06-2026"),
                new(new(368, 428, 733, 742), "31-03-2026"),
                new(new(429, 490, 733, 742), "31-03-2025"),
                new(new(491, 552, 733, 742), "31-03-2024"),
                new(new(75, 255, 717, 725), "1 Revenue From Operations"),
                new(new(75, 255, 349, 357), "10 Profit/(Loss) for the Year (8-9)"),
                new(new(213, 405, 245, 256), "For, Govindah Nutrition Limited")
            ])
        ], CroreDivisor: 100m),
        new("44cac0e37ba89e0c748e8bb20d9a768542d670cb401a8301a891b630a5c6117f", "https://www.sebi.gov.in/sebi_data/attachdocs/dec-2026/1796617177892.pdf", 581, 363, "consolidated",
            [new(400, 449), new(450, 497), new(498, 545)], [new(687, 692), new(562, 568)], [
            new(1, 595.32, 842.04, [
                new(new(450, 553, 814, 821), "RED HERRING PROSPECTUS"),
                new(new(475, 553, 807, 814), "Dated: December 6, 2026"),
                new(new(195, 435, 701, 712), "ATOMBERG TECHNOLOGIES LIMITED")
            ]),
            new(363, 612, 792, [
                new(new(55, 260, 749, 756), "Atomberg Technologies Limited (formerly known as Atomberg Technologies Private Limited)"),
                new(new(55, 215, 735, 741), "Annexure II - Restated Consolidated Summary Statement of Profit and Loss"),
                new(new(55, 185, 728, 735), "All amounts are in INR millions unless otherwise specified"),
                new(new(60, 200, 687, 692), "Revenue from operations"),
                new(new(60, 200, 562, 568), "Restated Profit / (Loss) after tax for the period / year"),
                new(new(400, 449, 707, 722), "For the year ended March 31, 2026"),
                new(new(450, 497, 707, 722), "For the year ended March 31, 2025"),
                new(new(498, 545, 707, 722), "For the year ended March 31, 2024")
            ])
        ]),
        new("5948bb3a8bcc99a980f40fb7165b1d4cedc40886659e5e31c76679a49b5046fb", "https://www.jmfl.com/Common/getFile/6234", 540, 318, "consolidated",
            [new(394, 443), new(444, 492), new(493, 542)], [new(653, 660), new(491, 498)], [
            new(1, 595.32, 841.92, [
                new(new(450, 560, 814, 821), "RED HERRING PROSPECTUS"),
                new(new(480, 560, 807, 814), "Dated: December 4, 2026"),
                new(new(195, 450, 692, 704), "SOCIAL WORTH TECHNOLOGIES LIMITED")
            ]),
            new(318, 595.32001, 841.91998, [
                new(new(65, 510, 804, 813), "Social Worth Technologies Limited (formerly known as Social Worth Technologies Private Limited)"),
                new(new(65, 335, 784, 791), "Annexure II- Restated Consolidated Summary Statement of Profit and Loss"),
                new(new(65, 250, 774, 783), "(All amounts are in INR Million, except as stated otherwise)"),
                new(new(65, 275, 653, 660), "Total revenue from operations"),
                new(new(65, 285, 491, 498), "(IX) Restated profit for the period/year (VII - VIII)"),
                new(new(394, 443, 715, 765), "For the year ended March 31, 2026"),
                new(new(444, 492, 715, 765), "For the year ended March 31, 2025"),
                new(new(493, 542, 715, 765), "For the year ended March 31, 2024")
            ])
        ]),
        new("1fd93de600c97b3e1431175939cd7f3e43b66bd7d87fc69c43002a640bda0131", "https://www.sebi.gov.in/sebi_data/attachdocs/dec-2026/1796628228140.PDF", 1224, 652, "consolidated",
            [new(366, 428), new(429, 491), new(492, 554)], [new(691, 699), new(380, 389)], [
            new(652, 595.276, 841.89, [
                new(new(40, 150, 810, 819), "Oravel Stays Limited"),
                new(new(40, 380, 797, 806), "Annexure II - Restated Consolidated Summary Statement of Profit and Loss"),
                new(new(40, 265, 785, 794), "(All amount in INR Millions unless otherwise stated)"),
                new(new(40, 225, 691, 699), "Revenue from operations 22"),
                new(new(40, 235, 380, 389), "Restated profit for the period/year"),
                new(new(366, 428, 713, 756), "For the year ended 31 March 2026"),
                new(new(429, 491, 713, 756), "For the year ended 31 March 2025"),
                new(new(492, 554, 713, 756), "For the year ended 31 March 2024")
            ])
        ]),
        new("8983ff890880a8fd4cdbe73fda3fe497f60cbecaa189991d9a9a5005fefa3add", "https://www.sebi.gov.in/sebi_data/attachdocs/dec-2026/1796200663505.pdf", 449, 276, "consolidated",
            [new(345, 413), new(413, 487), new(487, 558)], [new(644, 651), new(434, 442)], [
            new(1, 595.44, 841.68, [
                new(new(430, 574, 818, 824), "RED HERRING PROSPECTUS"),
                new(new(460, 574, 806, 813), "Dated: December 01, 2026"),
                new(new(195, 400, 625, 633), "GUJARAT VICTORY FORGINGS LIMITED"),
                new(new(303, 420, 597, 605), "U27201GJ1990PLC014433")
            ]),
            new(276, 612, 792, [
                new(new(55, 385, 719, 734), "GUJARAT VICTORY FORGINGS LIMITED (formerly known as \"GUJARAT VICTORY FORGINGS PRIVATE LIMITED\") (CIN U27201GJ1990PLC014433)"),
                new(new(55, 245, 710, 716), "RESTATED CONSOLIDATED STATEMENT OF PROFIT AND LOSS"),
                new(new(510, 558, 700, 707), "(₹ in Millions)"),
                new(new(256, 277, 672, 688), "Note No."),
                new(new(278, 345, 672, 688), "For the period ended 30th June, 2026"),
                new(new(345, 413, 672, 688), "For the year ended 31st March, 2026"),
                new(new(413, 487, 672, 688), "For the year ended 31st March, 2025"),
                new(new(487, 558, 672, 688), "For the year ended 31st March, 2024"),
                new(new(55, 250, 644, 651), "Revenue from Operations"),
                new(new(256, 277, 644, 651), "27"),
                new(new(55, 250, 434, 442), "Profit / (Loss) for the year")
            ])
        ]),
        new("42eda99f00920fa1a27212fb8e0df80405d21d0c29e3e4927c6791c1162954b1", "https://www.sebi.gov.in/sebi_data/attachdocs/nov-2026/1796015464544.pdf", 519, 340, "consolidated",
            [new(362, 414), new(414, 467), new(467, 519)], [new(641, 649), new(424, 433)], [
            new(1, 595.44, 841.68, [
                new(new(440, 560, 810, 817), "RED HERRING PROSPECTUS"),
                new(new(470, 560, 800, 808), "Dated November 27, 2026"),
                new(new(195, 400, 638, 646), "TMC TRANSFORMERS (INDIA) LIMITED")
            ]),
            new(340, 612, 792, [
                new(new(78, 275, 710, 738), "TMC TRANSFORMERS (INDIA) LIMITED (formerly known as TMC TRANSFORMERS (INDIA) PRIVATE LIMITED) CIN: U29299GJ2009PLC107122"),
                new(new(78, 260, 701, 709), "RESTATED CONSOLIDATED STATEMENT OF PROFIT AND LOSS"),
                new(new(78, 220, 692, 701), "(All figures in ₹ millions unless otherwise stated)"),
                new(new(289, 305, 648, 684), "Note"),
                new(new(306, 360, 648, 684), "For the three month period ended on June 30, 2026"),
                new(new(362, 414, 648, 684), "For the year ended on March 31, 2026"),
                new(new(414, 467, 648, 684), "For the year ended on March 31, 2025"),
                new(new(467, 519, 648, 684), "For the year ended on March 31, 2024"),
                new(new(80, 290, 641, 649), "I Revenue from operations"),
                new(new(290, 305, 641, 649), "23"),
                new(new(80, 305, 424, 433), "IX Profit / (loss) for the period / year (VII - VIII)")
            ])
        ]),
        new("b9455ac5a970afd12d7c903f6179a95c81abac25970461bf924116f555fd1d3d", "https://integrismedtech.com/wp-content/uploads/2026/11/Integris-Medtech-Limited-RHP.pdf", 685, 419, "consolidated",
            [new(610, 684), new(684, 760), new(760, 838)], [new(1037, 1045), new(731, 739)], [
            new(1, 595.32, 841.92, [
                new(new(450, 558, 795, 801), "RED HERRING PROSPECTUS"),
                new(new(475, 558, 785, 793), "Dated: November 28, 2026"),
                new(new(230, 390, 669, 676), "INTEGRIS MEDTECH LIMITED")
            ]),
            new(419, 841.889764, 1190.551181, [
                new(new(20, 360, 1153, 1177), "Integris Medtech Limited (formerly known as Integris Health Private Limited) CIN: U85110DL2008PLC177230"),
                new(new(20, 260, 1124, 1133), "Restated Consolidated Statement of Profit and Loss"),
                new(new(20, 410, 1111, 1122), "(All amounts in ₹ millions except number of shares and per share data, unless otherwise stated)"),
                new(new(340, 390, 1068, 1080), "Note"),
                new(new(395, 497, 1061, 1096), "For the three month period ended 30 June 2026"),
                new(new(497, 591, 1061, 1096), "For the three month period ended 30 June 2025"),
                new(new(592, 669, 1061, 1096), "For the year ended 31 March 2026"),
                new(new(669, 745, 1061, 1096), "For the year ended 31 March 2025"),
                new(new(745, 835, 1061, 1096), "For the year ended 31 March 2024"),
                new(new(20, 340, 1037, 1045), "Revenue from operations"),
                new(new(340, 390, 1037, 1045), "24"),
                new(new(20, 390, 731, 739), "Restated profit/(loss) for the period/year"),
                new(new(215, 435, 323, 332), "Audited Special Purpose Combined Financial Statements"),
                new(new(500, 710, 323, 332), "years ended 31 March 2025 and 31 March 2024.")
            ])
        ]),
        new("450ef8d13aa9c66b20d473e56c33f1fc6f974b02cd5a1528b42e7c658f931e57", "https://www.sebi.gov.in/sebi_data/attachdocs/nov-2026/1796022174989.pdf", 492, 296, "standalone",
            [new(395, 465), new(465, 523), new(523, 583)], [new(722, 731), new(537, 545)], [
            new(1, 595.32, 841.92, [
                new(new(430, 535, 810, 817), "RED HERRING PROSPECTUS"),
                new(new(450, 535, 802, 810), "Dated November 27, 2026"),
                new(new(225, 390, 704, 713), "TRAVELSTACK TECH LIMITED")
            ]),
            new(266, 595.32, 842.04, [
                new(new(40, 555, 758, 768), "Our subsidiary companies"),
                new(new(40, 555, 734, 743), "As on the date of this Red Herring Prospectus, our Company does not have any subsidiary."),
                new(new(40, 555, 710, 719), "Our Joint Ventures and Associates"),
                new(new(40, 555, 688, 698), "As on the date of this Red Herring Prospectus, our Company does not have any joint venture or associates.")
            ]),
            new(292, 595.32, 842.04, [
                new(new(40, 555, 747, 766), "INDEPENDENT AUDITOR’S EXAMINATION REPORT ON RESTATED FINANCIAL INFORMATION"),
                new(new(40, 555, 713, 722), "Travelstack Tech Limited"),
                new(new(227, 480, 655, 663), "Restated Financial Information of Travelstack Tech Limited"),
                new(new(430, 525, 644, 651), "(the “Company” or the"),
                new(new(92, 130, 632, 640), "“Issuer”)"),
                new(new(238, 395, 621, 628), "Restated Statements of Profit and Loss"),
                new(new(280, 461, 598, 605), "years ended March 31 2026, 2025 and 2024,")
            ]),
            new(296, 595.32, 841.92, [
                new(new(15, 290, 785, 801), "Travelstack Tech Limited (formerly known as Travelstack Tech Private Limited or Casa2 Stays Private Limited)"),
                new(new(15, 240, 761, 785), "Restated Statement of Profit and Loss CIN: U74140DL2014PLC267404 (All amounts are in Indian Rupees Millions, unless otherwise stated)"),
                new(new(255, 291, 743, 762), "Note No."),
                new(new(300, 392, 743, 762), "Three months period ended June 30, 2026"),
                new(new(395, 465, 743, 762), "Year ended March 31, 2026"),
                new(new(465, 523, 743, 762), "Year ended March 31, 2025"),
                new(new(523, 583, 743, 762), "Year ended March 31, 2024"),
                new(new(15, 255, 722, 731), "Revenue from operations"),
                new(new(255, 291, 722, 731), "22"),
                new(new(15, 295, 537, 545), "VII RESTATED PROFIT / (LOSS) FOR THE YEAR / PERIOD (V+VI)")
            ])
        ])
    ];
}
