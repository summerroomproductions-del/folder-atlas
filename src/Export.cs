using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Xml;

namespace FolderAtlas
{
    /// <summary>Writes a report as Excel, PDF, web page, CSV or plain text.</summary>
    public static class Export
    {
        public static readonly string[] Formats = { "xlsx", "pdf", "html", "csv", "txt" };
        public static readonly string[] FormatNames = { "Excel workbook", "PDF document", "Web page", "CSV file", "Text file" };

        /// <summary>The file name's ending picks the format.</summary>
        public static void Write(Report r, string path)
        {
            string type = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
            using (var s = new MemoryStream()) // built in memory first, so a failure can't leave half a file behind
            {
                switch (type)
                {
                    case "xlsx": Excel(r, s); break;
                    case "pdf": Pdf.Write(r, s); break;
                    case "html": Text(s, Html(r)); break;
                    case "csv": Text(s, Csv(r)); break;
                    case "txt": Text(s, Plain(r)); break;
                    default: throw new ArgumentException("Choose a file ending in .xlsx, .pdf, .html, .csv or .txt.");
                }
                using (var f = File.Create(path)) s.WriteTo(f);
            }
        }

        public static string FileName(string title)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) title = title.Replace(c, '-');
            title = title.Trim().TrimEnd('.');
            return title == "" ? "Report" : title;
        }

        internal static string Subtitle(Report r) { return r.Where + "  ·  " + r.Made.ToString("g"); }

        static void Text(Stream s, string text)
        {
            byte[] mark = Encoding.UTF8.GetPreamble(); // so Excel and Notepad read accents correctly
            s.Write(mark, 0, mark.Length);
            byte[] b = new UTF8Encoding(false, false).GetBytes(text);
            s.Write(b, 0, b.Length);
        }

        // Plain numbers for spreadsheets: sizes in bytes, percentages as numbers.
        static string Raw(object v)
        {
            if (v == null) return "";
            if (v is DateTime) return ((DateTime)v).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            if (v is double) return ((double)v).ToString("0.###", CultureInfo.InvariantCulture);
            return Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        static string RawTitle(Column c)
        {
            return c.Title + (c.Kind == Kind.Size || c.Kind == Kind.Change ? " (bytes)" : c.Kind == Kind.Percent ? " (%)" : "");
        }

        static string Csv(Report r)
        {
            var b = new StringBuilder();
            b.Append(string.Join(",", r.Columns.Select(c => Quote(RawTitle(c))))).Append("\r\n");
            foreach (Row row in r.Rows) b.Append(string.Join(",", row.Cells.Select(v => Quote(v is string ? Harmless((string)v) : Raw(v))))).Append("\r\n");
            return b.ToString();
        }

        // Spreadsheets run text that starts like a formula, and a file can be given such a name.
        static string Harmless(string s) { return s.Length > 0 && "=+-@\t\r".IndexOf(s[0]) >= 0 ? "'" + s : s; }

        static string Quote(string s)
        {
            return s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0 ? s : "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        static string Plain(Report r)
        {
            int[] width = r.Columns.Select((c, i) => Math.Max(c.Title.Length, r.Rows.Count == 0 ? 0 : r.Rows.Max(x => x[i].Length))).ToArray();
            Func<Func<int, string>, string> line = cell => string.Join("  ", r.Columns.Select((c, i) => c.IsText ? cell(i).PadRight(width[i]) : cell(i).PadLeft(width[i]))).TrimEnd() + "\r\n";
            var b = new StringBuilder();
            b.Append(r.Title).Append("\r\n").Append(Subtitle(r)).Append("\r\n").Append(r.Note).Append("\r\n\r\n");
            b.Append(line(i => r.Columns[i].Title)).Append(line(i => new string('-', width[i])));
            foreach (Row row in r.Rows) b.Append(line(i => row[i]));
            return b.ToString();
        }

        static string Html(Report r)
        {
            Func<string, string> e = WebUtility.HtmlEncode;
            var b = new StringBuilder();
            b.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n<meta name=\"viewport\" content=\"width=device-width\">\n<title>").Append(e(r.Title)).Append("</title>\n<style>\n" +
                ":root{color-scheme:light dark;--ink:#191919;--muted:#666;--line:#e7e7e7;--page:#fff}\n" +
                "@media (prefers-color-scheme:dark){:root{--ink:#efefef;--muted:#9c9c9c;--line:#303030;--page:#191919}}\n" +
                "body{font:14px 'Segoe UI',sans-serif;margin:32px;color:var(--ink);background:var(--page)}\nh1{font-size:22px;margin:0 0 4px}\np{color:var(--muted);margin:0 0 4px}\n" +
                "table{border-collapse:collapse;margin-top:20px}\nth,td{text-align:left;padding:5px 16px 5px 0;border-bottom:1px solid var(--line);vertical-align:top;overflow-wrap:anywhere}\n" +
                "th{position:sticky;top:0;background:var(--page)}\n.n{text-align:right;white-space:nowrap;font-variant-numeric:tabular-nums}\n</style>\n</head>\n<body>\n<h1>");
            b.Append(e(r.Title)).Append("</h1>\n<p>").Append(e(Subtitle(r))).Append("</p>\n<p>").Append(e(r.Note)).Append("</p>\n<table>\n<thead><tr>");
            foreach (Column c in r.Columns) b.Append(c.IsText ? "<th>" : "<th class=\"n\">").Append(e(c.Title)).Append("</th>");
            b.Append("</tr></thead>\n<tbody>\n");
            foreach (Row row in r.Rows)
            {
                b.Append("<tr>");
                for (int i = 0; i < r.Columns.Length; i++) b.Append(r.Columns[i].IsText ? "<td>" : "<td class=\"n\">").Append(e(row[i])).Append("</td>");
                b.Append("</tr>\n");
            }
            return b.Append("</tbody>\n</table>\n</body>\n</html>\n").ToString();
        }

        // ---- Excel ----

        const string Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string Package = "http://schemas.openxmlformats.org/package/2006/";
        const int HeadRow = 5;

        static void Excel(Report r, Stream to)
        {
            if (r.Rows.Count > 1000000) throw new InvalidOperationException("Excel can't hold this many rows. Export it as CSV instead.");
            using (var zip = new ZipArchive(to, ZipArchiveMode.Create, true))
            {
                Part(zip, "[Content_Types].xml", "<Types xmlns=\"" + Package + "content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                    "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
                    "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
                    "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/></Types>");
                Part(zip, "_rels/.rels", "<Relationships xmlns=\"" + Package + "relationships\"><Relationship Id=\"r1\" Type=\"" + Office + "/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
                Part(zip, "xl/workbook.xml", "<workbook xmlns=\"" + Sheet + "\" xmlns:r=\"" + Office + "\"><sheets><sheet name=\"Report\" sheetId=\"1\" r:id=\"r1\"/></sheets></workbook>");
                Part(zip, "xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"" + Package + "relationships\"><Relationship Id=\"r1\" Type=\"" + Office + "/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
                    "<Relationship Id=\"r2\" Type=\"" + Office + "/styles\" Target=\"styles.xml\"/></Relationships>");
                // Cell styles: 0 plain, 1 bold, 2 whole number, 3 one decimal, 4 date, 5 title, 6 bold right-aligned
                Part(zip, "xl/styles.xml", "<styleSheet xmlns=\"" + Sheet + "\"><fonts count=\"3\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"16\"/><name val=\"Calibri\"/></font></fonts>" +
                    "<fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills><borders count=\"1\"><border/></borders>" +
                    "<cellStyleXfs count=\"1\"><xf/></cellStyleXfs><cellXfs count=\"7\"><xf/><xf fontId=\"1\" applyFont=\"1\"/><xf numFmtId=\"3\" applyNumberFormat=\"1\"/><xf numFmtId=\"164\" applyNumberFormat=\"1\"/>" +
                    "<xf numFmtId=\"22\" applyNumberFormat=\"1\"/><xf fontId=\"2\" applyFont=\"1\"/><xf fontId=\"1\" applyFont=\"1\" applyAlignment=\"1\"><alignment horizontal=\"right\"/></xf></cellXfs><cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>",
                    "<numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"0.0\"/></numFmts>");
                using (var w = XmlWriter.Create(zip.CreateEntry("xl/worksheets/sheet1.xml").Open(), new XmlWriterSettings { Encoding = new UTF8Encoding(false), CloseOutput = true }))
                    Cells(r, w);
            }
        }

        static void Part(ZipArchive zip, string name, string xml, string fontsFollow = null)
        {
            if (fontsFollow != null) xml = xml.Insert(xml.IndexOf("<fonts"), fontsFollow);
            using (var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false))) w.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" + xml);
        }

        static void Cells(Report r, XmlWriter w)
        {
            w.WriteStartElement("worksheet", Sheet);
            w.WriteStartElement("sheetViews", Sheet);
            w.WriteStartElement("sheetView", Sheet);
            w.WriteAttributeString("workbookViewId", "0");
            w.WriteStartElement("pane", Sheet);
            w.WriteAttributeString("ySplit", HeadRow.ToString());
            w.WriteAttributeString("topLeftCell", "A" + (HeadRow + 1));
            w.WriteAttributeString("activePane", "bottomLeft");
            w.WriteAttributeString("state", "frozen");
            w.WriteEndElement(); w.WriteEndElement(); w.WriteEndElement();
            w.WriteStartElement("cols", Sheet);
            for (int i = 0; i < r.Columns.Length; i++)
            {
                w.WriteStartElement("col", Sheet);
                w.WriteAttributeString("min", (i + 1).ToString());
                w.WriteAttributeString("max", (i + 1).ToString());
                w.WriteAttributeString("width", Math.Min(100, Math.Max(RawTitle(r.Columns[i]).Length + 3, r.Columns[i].Width / 6.5)).ToString("0.#", CultureInfo.InvariantCulture));
                w.WriteAttributeString("customWidth", "1");
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteStartElement("sheetData", Sheet);
            Line(w, 1, () => Cell(w, r.Title, 5));
            Line(w, 2, () => Cell(w, Subtitle(r), 0));
            Line(w, 3, () => Cell(w, r.Note, 0));
            Line(w, HeadRow, () => { foreach (Column c in r.Columns) Cell(w, RawTitle(c), c.IsText ? 1 : 6); });
            int at = HeadRow + 1;
            foreach (Row row in r.Rows) Line(w, at++, () => { foreach (object v in row.Cells) Cell(w, v, v is long ? 2 : v is double ? 3 : v is DateTime ? 4 : 0); });
            w.WriteEndElement();
            w.WriteStartElement("autoFilter", Sheet);
            w.WriteAttributeString("ref", "A" + HeadRow + ":" + (char)('A' + r.Columns.Length - 1) + Math.Max(HeadRow, at - 1));
            w.WriteEndElement();
            w.WriteEndElement();
        }

        static void Line(XmlWriter w, int number, Action cells)
        {
            w.WriteStartElement("row", Sheet);
            w.WriteAttributeString("r", number.ToString());
            cells();
            w.WriteEndElement();
        }

        static void Cell(XmlWriter w, object v, int style)
        {
            w.WriteStartElement("c", Sheet);
            w.WriteAttributeString("s", style.ToString());
            var text = v as string;
            if (text != null)
            {
                w.WriteAttributeString("t", "inlineStr");
                w.WriteStartElement("is", Sheet);
                w.WriteStartElement("t", Sheet);
                w.WriteAttributeString("xml", "space", null, "preserve");
                w.WriteString(Clean(text.Length > 32000 ? text.Substring(0, 32000) : text));
                w.WriteEndElement(); w.WriteEndElement();
            }
            else if (v is DateTime && ((DateTime)v).Year < 1900) { } // Excel has no dates before 1900
            else if (v != null) w.WriteElementString("v", Sheet, v is DateTime ? ((DateTime)v).ToOADate().ToString("R", CultureInfo.InvariantCulture) : ((IFormattable)v).ToString(null, CultureInfo.InvariantCulture));
            w.WriteEndElement();
        }

        /// <summary>File names can hold characters that XML can't.</summary>
        static string Clean(string s)
        {
            var b = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                if (i + 1 < s.Length && char.IsSurrogatePair(s[i], s[i + 1])) b.Append(s[i]).Append(s[++i]);
                else b.Append(XmlConvert.IsXmlChar(s[i]) ? s[i] : '\uFFFD');
            }
            return b.ToString();
        }
    }

    /// <summary>A small PDF writer: landscape pages with a table, using parts of Windows' own fonts so any name shows correctly.</summary>
    static class Pdf
    {
        const double Size = 8, Leading = 10.5, Margin = 36, Gap = 8;
        static readonly string[] FontNames = { "Segoe UI", "Segoe UI Symbol", "Yu Gothic", "Microsoft YaHei", "Malgun Gothic", "Leelawadee UI", "Nirmala UI" };

        sealed class Font
        {
            public GlyphTypeface Face;
            public readonly SortedDictionary<ushort, int> Used = new SortedDictionary<ushort, int>(); // glyph to character
        }

        struct Glyph { public int Font; public ushort Id; public double Width; public bool Space; }

        sealed class Writer
        {
            public readonly List<Font> Fonts = new List<Font>();
            readonly Dictionary<int, Glyph> known = new Dictionary<int, Glyph>();

            public Writer()
            {
                foreach (string name in FontNames)
                {
                    GlyphTypeface g;
                    if (new Typeface(name).TryGetGlyphTypeface(out g) && g.FamilyNames.Values.Contains(name)) Fonts.Add(new Font { Face = g });
                }
                if (Fonts.Count == 0) throw new InvalidOperationException("The fonts needed for a PDF aren't on this PC. Export as a web page instead.");
            }

            Glyph Look(int c)
            {
                Glyph g;
                if (known.TryGetValue(c, out g)) return g;
                int wanted = c < 32 ? ' ' : c;
                for (int i = 0; i < Fonts.Count; i++)
                {
                    ushort id;
                    if (!Fonts[i].Face.CharacterToGlyphMap.TryGetValue(wanted, out id)) continue;
                    g = new Glyph { Font = i, Id = id, Width = Fonts[i].Face.AdvanceWidths[id], Space = wanted == ' ' || wanted == '\\' };
                    Fonts[i].Used[id] = wanted;
                    return known[c] = g;
                }
                return known[c] = Look('?');
            }

            public List<Glyph> Glyphs(string s)
            {
                var list = new List<Glyph>(s.Length);
                for (int i = 0; i < s.Length; i++)
                {
                    int c = s[i];
                    if (i + 1 < s.Length && char.IsSurrogatePair(s[i], s[i + 1])) c = char.ConvertToUtf32(s[i], s[++i]);
                    list.Add(Look(c));
                }
                return list;
            }

            /// <summary>Breaks text to fit, after a space or backslash where possible.</summary>
            public List<List<Glyph>> Wrap(string s, double width, double size)
            {
                var lines = new List<List<Glyph>>();
                List<Glyph> all = Glyphs(s);
                int start = 0;
                do
                {
                    double w = 0;
                    int end = start, breakAt = -1;
                    while (end < all.Count && (w + all[end].Width * size <= width || end == start))
                    {
                        w += all[end].Width * size;
                        if (all[end++].Space) breakAt = end;
                    }
                    if (end < all.Count && breakAt > start) end = breakAt;
                    lines.Add(all.GetRange(start, end - start));
                    start = end;
                } while (start < all.Count);
                return lines;
            }

            public static void Draw(StringBuilder to, List<Glyph> line, double x, double y, double size)
            {
                if (line.Count == 0) return;
                to.Append("BT ").Append(N(x)).Append(' ').Append(N(y)).Append(" Td ");
                for (int i = 0; i < line.Count; )
                {
                    int font = line[i].Font;
                    to.Append("/F").Append(font).Append(' ').Append(N(size)).Append(" Tf <");
                    for (; i < line.Count && line[i].Font == font; i++) to.Append(line[i].Id.ToString("X4"));
                    to.Append("> Tj ");
                }
                to.Append("ET\n");
            }
        }

        static string N(double v) { return v.ToString("0.##", CultureInfo.InvariantCulture); }

        public static void Write(Report r, Stream to)
        {
            bool metric = RegionInfo.CurrentRegion.IsMetric;
            double pageW = metric ? 842 : 792, pageH = metric ? 595 : 612, inside = pageW - 2 * Margin;
            var w = new Writer();
            double sum = r.Columns.Sum(c => c.Width), room = inside - Gap * (r.Columns.Length - 1);
            // Numbers and dates keep enough width for their longest entry; text columns share the rest.
            var widths = new double[r.Columns.Length];
            for (int i = 0; i < widths.Length; i++)
                if (r.Columns[i].Kind != Kind.Text && r.Columns[i].Kind != Kind.Path)
                    widths[i] = Math.Min(room / widths.Length, 2 + Size * r.Rows.Select(x => x[i]).Concat(new[] { r.Columns[i].Title }).Distinct().Max(s => w.Glyphs(s).Sum(g => g.Width)));
            double left = room - widths.Sum(), share = r.Columns.Where((c, i) => widths[i] == 0).Sum(c => c.Width);
            for (int i = 0; i < widths.Length; i++) if (widths[i] == 0) widths[i] = left * r.Columns[i].Width / share;

            var pages = new List<StringBuilder>();
            StringBuilder page = null;
            double y = 0;
            Action<string[], bool> row = delegate(string[] cells, bool head)
            {
                double x = Margin;
                for (int i = 0; i < cells.Length; i++)
                {
                    double ly = y;
                    foreach (var line in w.Wrap(cells[i], widths[i], Size))
                    {
                        double at = r.Columns[i].IsText ? x : x + widths[i] - line.Sum(g => g.Width) * Size;
                        Writer.Draw(page, line, at, ly - Size, Size);
                        ly -= Leading;
                    }
                    x += widths[i] + Gap;
                }
            };
            Func<string[], double> height = cells => cells.Select((c, i) => w.Wrap(c, widths[i], Size).Count).Max() * Leading + 3;
            string[] titles = r.Columns.Select(c => c.Title).ToArray();
            Action newPage = delegate
            {
                page = new StringBuilder();
                pages.Add(page);
                y = pageH - Margin;
                if (pages.Count == 1)
                {
                    foreach (var line in w.Wrap(r.Title, inside, 16)) { Writer.Draw(page, line, Margin, y - 16, 16); y -= 22; }
                    foreach (string s in new[] { Export.Subtitle(r), r.Note })
                        foreach (var line in w.Wrap(s, inside, 9)) { Writer.Draw(page, line, Margin, y - 9, 9); y -= 13; }
                    y -= 8;
                }
                row(titles, true);
                y -= height(titles);
                page.Append("0.4 G 0.8 w ").Append(N(Margin)).Append(' ').Append(N(y + 1)).Append(" m ").Append(N(pageW - Margin)).Append(' ').Append(N(y + 1)).Append(" l S\n");
                y -= 2;
            };
            newPage();
            foreach (Row x in r.Rows)
            {
                string[] cells = Enumerable.Range(0, r.Columns.Length).Select(i => x[i]).ToArray();
                double h = height(cells);
                if (y - h < Margin + 14) newPage();
                row(cells, false);
                y -= h;
                page.Append("0.88 G 0.4 w ").Append(N(Margin)).Append(' ').Append(N(y + 1)).Append(" m ").Append(N(pageW - Margin)).Append(' ').Append(N(y + 1)).Append(" l S\n");
            }
            for (int i = 0; i < pages.Count; i++)
            {
                List<Glyph> foot = w.Glyphs("Page " + (i + 1) + " of " + pages.Count);
                Writer.Draw(pages[i], foot, pageW - Margin - foot.Sum(g => g.Width) * Size, Margin - 8, Size);
            }
            Save(to, pages, w.Fonts, pageW, pageH);
        }

        static void Save(Stream to, List<StringBuilder> pages, List<Font> fonts, double pageW, double pageH)
        {
            var offsets = new SortedDictionary<int, long>();
            long at = 0;
            Action<byte[]> raw = delegate(byte[] b) { to.Write(b, 0, b.Length); at += b.Length; };
            Action<string> put = s => raw(Encoding.GetEncoding(28591).GetBytes(s));
            Action<int, string> obj = delegate(int id, string body) { offsets[id] = at; put(id + " 0 obj\n" + body + "\nendobj\n"); };
            Action<int, byte[], string> stream = delegate(int id, byte[] data, string extra)
            {
                byte[] z = Zlib(data);
                offsets[id] = at;
                put(id + " 0 obj\n<< /Length " + z.Length + " /Filter /FlateDecode" + extra + " >>\nstream\n");
                raw(z);
                put("\nendstream\nendobj\n");
            };

            put("%PDF-1.5\n%\u00E2\u00E3\u00CF\u00D3\n");
            obj(1, "<< /Type /Catalog /Pages 2 0 R >>");
            // Each font uses five objects, then each page uses two.
            int[] used = Enumerable.Range(0, fonts.Count).Where(i => fonts[i].Used.Count > 0).ToArray();
            int firstPage = 3 + used.Length * 5;
            obj(2, "<< /Type /Pages /Count " + pages.Count + " /Kids [" + string.Join(" ", pages.Select((p, i) => (firstPage + 2 * i) + " 0 R")) + "] >>");
            for (int k = 0; k < used.Length; k++)
            {
                Font f = fonts[used[k]];
                int id = 3 + 5 * k;
                string name = "/" + (char)('A' + k) + "TLASX+" + FontNames[0].Replace(" ", "") + used[k];
                byte[] data = f.Face.ComputeSubset(f.Used.Keys.ToList());
                obj(id, "<< /Type /Font /Subtype /Type0 /BaseFont " + name + " /Encoding /Identity-H /DescendantFonts [" + (id + 1) + " 0 R] /ToUnicode " + (id + 4) + " 0 R >>");
                obj(id + 1, "<< /Type /Font /Subtype /CIDFontType2 /BaseFont " + name + " /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /CIDToGIDMap /Identity /FontDescriptor " + (id + 2) + " 0 R /DW 1000 /W ["
                    + string.Join(" ", f.Used.Keys.Select(g => g + " [" + N(f.Face.AdvanceWidths[g] * 1000) + "]")) + "] >>");
                obj(id + 2, "<< /Type /FontDescriptor /FontName " + name + " /Flags 4 /FontBBox [-500 -300 1500 1100] /ItalicAngle 0 /Ascent " + N(f.Face.Baseline * 1000) + " /Descent " + N((f.Face.Baseline - f.Face.Height) * 1000)
                    + " /CapHeight " + N(f.Face.CapsHeight * 1000) + " /StemV 80 /FontFile2 " + (id + 3) + " 0 R >>");
                stream(id + 3, data, " /Length1 " + data.Length);
                stream(id + 4, Encoding.ASCII.GetBytes(ToUnicode(f)), "");
            }
            string resources = "<< /Font << " + string.Join(" ", used.Select((f, k) => "/F" + f + " " + (3 + 5 * k) + " 0 R")) + " >> >>";
            for (int i = 0; i < pages.Count; i++)
            {
                obj(firstPage + 2 * i, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 " + N(pageW) + " " + N(pageH) + "] /Resources " + resources + " /Contents " + (firstPage + 2 * i + 1) + " 0 R >>");
                stream(firstPage + 2 * i + 1, Encoding.ASCII.GetBytes(pages[i].ToString()), "");
            }
            long table = at;
            put("xref\n0 " + (offsets.Count + 1) + "\n0000000000 65535 f \n");
            foreach (long o in offsets.Values) put(o.ToString("D10") + " 00000 n \n");
            put("trailer\n<< /Size " + (offsets.Count + 1) + " /Root 1 0 R >>\nstartxref\n" + table + "\n%%EOF\n");
        }

        /// <summary>Lets people search and copy the text in the PDF.</summary>
        static string ToUnicode(Font f)
        {
            var b = new StringBuilder("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CMapName /Atlas def\n/CMapType 2 def\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
            var all = f.Used.ToList();
            for (int i = 0; i < all.Count; i += 100)
            {
                var some = all.Skip(i).Take(100).ToList();
                b.Append(some.Count).Append(" beginbfchar\n");
                foreach (var kv in some) b.Append('<').Append(kv.Key.ToString("X4")).Append("> <").Append(string.Concat(char.ConvertFromUtf32(kv.Value).Select(c => ((int)c).ToString("X4")))).Append(">\n");
                b.Append("endbfchar\n");
            }
            return b.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n").ToString();
        }

        static byte[] Zlib(byte[] data)
        {
            var m = new MemoryStream();
            m.WriteByte(0x78); m.WriteByte(0x9C);
            using (var d = new DeflateStream(m, CompressionLevel.Optimal, true)) d.Write(data, 0, data.Length);
            uint a = 1, b = 0;
            foreach (byte x in data) { a = (a + x) % 65521; b = (b + a) % 65521; }
            foreach (int shift in new[] { 8, 0 }) m.WriteByte((byte)(b >> shift));
            foreach (int shift in new[] { 8, 0 }) m.WriteByte((byte)(a >> shift));
            return m.ToArray();
        }
    }
}
