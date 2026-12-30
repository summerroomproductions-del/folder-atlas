using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace FolderAtlas
{
    public enum Kind { Text, Path, Size, Change, Number, Percent, Date }

    public sealed class Column
    {
        public readonly string Title;
        public readonly Kind Kind;
        public readonly double Width;
        public Column(string title, Kind kind, double width) { Title = title; Kind = kind; Width = width; }
        public bool IsText { get { return Kind == Kind.Text || Kind == Kind.Path || Kind == Kind.Date; } }
    }

    public sealed class Row
    {
        readonly Report report;
        public readonly object[] Cells;
        public string Path { get; private set; }   // null when the row isn't one file or folder
        internal Row(Report report, string path, object[] cells) { this.report = report; Path = path; Cells = cells; }
        public string this[int i] { get { return Report.Text(Cells[i], report.Columns[i].Kind); } }
        public override string ToString() { return string.Join(", ", Enumerable.Range(0, Cells.Length).Select(i => this[i])); }
    }

    /// <summary>A titled table. Everything shown in a list or exported to a file is one of these.</summary>
    public sealed class Report
    {
        public string Title, Where, Note = "";
        public DateTime Made = DateTime.Now;
        public readonly Column[] Columns;
        public readonly List<Row> Rows = new List<Row>();

        public Report(string title, string where, params Column[] columns) { Title = title; Where = where; Columns = columns; }
        public void Add(string path, params object[] cells) { Rows.Add(new Row(this, path, cells)); }

        public static string Text(object value, Kind kind)
        {
            if (value == null) return "";
            switch (kind)
            {
                case Kind.Size: return Format.Size((long)value);
                case Kind.Change: return Change((long)value);
                case Kind.Number: return ((long)value).ToString("N0");
                case Kind.Percent: return ((double)value).ToString("0.0") + "%";
                case Kind.Date: return ((DateTime)value).ToString("g");
                default: return (string)value;
            }
        }

        public static string Change(long bytes)
        {
            return bytes == 0 ? "no change" : (bytes > 0 ? "+" : "−") + Format.Size(Math.Abs(bytes));
        }
    }

    /// <summary>What a report is made from.</summary>
    public sealed class Source
    {
        public Node Folder;
        public DateTime Taken = DateTime.Now;
        public bool Saved;                 // from a snapshot, so the files may no longer be there
        public CancellationToken Cancel = CancellationToken.None;
        public long Done;                  // files handled so far by a slow report
    }

    public static class Files
    {
        /// <summary>Everything under a folder, not including the folder itself.</summary>
        public static IEnumerable<Node> Under(Node folder, CancellationToken cancel)
        {
            var stack = new Stack<Node>();
            stack.Push(folder);
            while (stack.Count > 0)
            {
                cancel.ThrowIfCancellationRequested();
                foreach (Node c in stack.Pop().Children)
                {
                    yield return c;
                    if (c.IsFolder) stack.Push(c);
                }
            }
        }

        public static DateTime? Date(long fileTime)
        {
            if (fileTime <= 0 || fileTime > 2650467743999999999) return null; // blank, or past the year 9999
            return DateTime.FromFileTime(fileTime);
        }

        public static string Extension(string name)
        {
            int dot = name.LastIndexOf('.');
            return dot <= 0 || dot == name.Length - 1 ? "" : name.Substring(dot).ToLowerInvariant();
        }
    }

    /// <summary>Looks up who owns a file. Reads permissions only, never the file's contents.</summary>
    public static class Owners
    {
        static readonly ConcurrentDictionary<SecurityIdentifier, string> Names = new ConcurrentDictionary<SecurityIdentifier, string>();

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetFileSecurityW(string path, int what, byte[] buffer, int length, out int needed);

        public static string Of(string path)
        {
            var buffer = new byte[256];
            int needed;
            path = Paths.Long(path);
            if (!GetFileSecurityW(path, 1, buffer, buffer.Length, out needed))
            {
                if (Marshal.GetLastWin32Error() != 122) return "Unknown (couldn't be read)"; // 122 = buffer too small
                buffer = new byte[needed];
                if (!GetFileSecurityW(path, 1, buffer, buffer.Length, out needed)) return "Unknown (couldn't be read)";
            }
            SecurityIdentifier sid = new RawSecurityDescriptor(buffer, 0).Owner;
            return sid == null ? "Nobody" : Names.GetOrAdd(sid, Translate);
        }

        static string Translate(SecurityIdentifier sid)
        {
            try { return sid.Translate(typeof(NTAccount)).Value; }
            catch (IdentityNotMappedException) { return "Deleted account " + sid.Value; }
            catch (SystemException) { return sid.Value; }
        }
    }

    public sealed class ReportType
    {
        public readonly string Name;
        public readonly Func<Source, Report> Make;
        public readonly bool NeedsLiveFiles;
        public ReportType(string name, Func<Source, Report> make, bool live) { Name = name; Make = make; NeedsLiveFiles = live; }
        public override string ToString() { return Name; }
    }

    public static class Reports
    {
        public const int Most = 1000;
        const uint ReadOnly = 1, Hidden = 2, SystemFile = 4, Archive = 0x20, Compressed = 0x800, Encrypted = 0x4000, Sparse = 0x200;

        public static readonly KeyValuePair<string, Func<Node, bool>>[] Attributes =
        {
            Attribute("Read-only", ReadOnly), Attribute("Hidden", Hidden), Attribute("System", SystemFile),
            Attribute("Archive", Archive), Attribute("Compressed", Compressed), Attribute("Encrypted", Encrypted), Attribute("Sparse", Sparse),
            new KeyValuePair<string, Func<Node, bool>>("Online only", n => n.OnlineOnly)
        };

        static KeyValuePair<string, Func<Node, bool>> Attribute(string name, uint flag)
        {
            return new KeyValuePair<string, Func<Node, bool>>(name, n => (n.Attributes & flag) != 0);
        }

        public static readonly ReportType[] All =
        {
            new ReportType("Largest files", Largest, false),
            new ReportType("Largest folders", LargestFolders, false),
            new ReportType("Oldest files", s => ByDate(s, "Oldest files", true), false),
            new ReportType("Newest files", s => ByDate(s, "Newest files", false), false),
            new ReportType("Temporary files", Temporary, false),
            new ReportType("File types", Types, false),
            new ReportType("File sizes", Sizes, false),
            new ReportType("File ages", Ages, false),
            new ReportType("File names used more than once", RepeatedNames, false),
            new ReportType("File attributes", ByAttribute, false),
            new ReportType("File owners", ByOwner, true),
            new ReportType("Folder depths", Depths, false)
        };

        static IEnumerable<Node> FilesIn(Source s) { return Files.Under(s.Folder, s.Cancel).Where(n => !n.IsFolder); }

        // ---- lists of files ----

        public static Report FileList(string title, Source s, IEnumerable<Node> found, int most)
        {
            var r = new Report(title, s.Folder.FullPath, new Column("Name", Kind.Text, 260), new Column("Size", Kind.Size, 90),
                new Column("Modified", Kind.Date, 140), new Column("Folder", Kind.Path, 520)) { Made = s.Taken };
            foreach (Node n in found.Take(most))
                r.Add(n.FullPath, n.Name, n.Size, Files.Date(n.Written), n.Parent == null ? "" : n.Parent.FullPath);
            return r;
        }

        static string Showing(int shown, int total, string what)
        {
            return shown < total ? "Showing the first " + shown.ToString("N0") + " of " + total.ToString("N0") + " " + what : Format.Count(total, what.TrimEnd('s'), what);
        }

        static Report Largest(Source s)
        {
            var all = FilesIn(s).ToList();
            all.Sort((a, b) => b.Size.CompareTo(a.Size));
            Report r = FileList("Largest files", s, all, Most);
            r.Note = Showing(r.Rows.Count, all.Count, "files");
            return r;
        }

        static Report LargestFolders(Source s)
        {
            var all = Files.Under(s.Folder, s.Cancel).Where(n => n.IsFolder).ToList();
            all.Sort((a, b) => b.Size.CompareTo(a.Size));
            var r = new Report("Largest folders", s.Folder.FullPath, new Column("Folder", Kind.Path, 620), new Column("Size", Kind.Size, 90),
                new Column("Share", Kind.Percent, 70), new Column("Files", Kind.Number, 90)) { Made = s.Taken };
            foreach (Node n in all.Take(Most)) r.Add(n.FullPath, n.FullPath, n.Size, Share(n.Size, s.Folder.Size), (long)n.Files);
            r.Note = Showing(r.Rows.Count, all.Count, "folders") + ". A folder's size includes the folders inside it.";
            return r;
        }

        static Report ByDate(Source s, string title, bool oldest)
        {
            var all = FilesIn(s).Where(n => Files.Date(n.Written) != null).ToList();
            all.Sort((a, b) => oldest ? a.Written.CompareTo(b.Written) : b.Written.CompareTo(a.Written));
            Report r = FileList(title, s, all, Most);
            r.Note = Showing(r.Rows.Count, all.Count, "files") + ", by the date they were last changed";
            return r;
        }

        static readonly HashSet<string> TempFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Temp", "tmp", "Temporary Internet Files", "INetCache" };
        static readonly HashSet<string> TempTypes = new HashSet<string> { ".tmp", ".temp", ".chk", ".dmp", ".crdownload", ".partial" };

        static Report Temporary(Source s)
        {
            var all = new List<Node>();
            var stack = new Stack<KeyValuePair<Node, bool>>();
            bool inside = s.Folder.FullPath.Split('\\').Any(TempFolders.Contains);
            stack.Push(new KeyValuePair<Node, bool>(s.Folder, inside));
            while (stack.Count > 0)
            {
                s.Cancel.ThrowIfCancellationRequested();
                var at = stack.Pop();
                foreach (Node c in at.Key.Children)
                {
                    if (c.IsFolder) stack.Push(new KeyValuePair<Node, bool>(c, at.Value || TempFolders.Contains(c.Name)));
                    else if (at.Value || TempTypes.Contains(Files.Extension(c.Name)) || c.Name.StartsWith("~$")) all.Add(c);
                }
            }
            all.Sort((a, b) => b.Size.CompareTo(a.Size));
            Report r = FileList("Temporary files", s, all, Most);
            r.Note = Showing(r.Rows.Count, all.Count, "files") + ", " + Format.Size(all.Sum(n => n.Size)) + " in all" + (all.Count == 0 ? "" : ". Some may still be in use, so check before removing any.");
            return r;
        }

        // ---- totals ----

        sealed class Tally { public long Files, Size; public void Add(Node n) { Files++; Size += n.Size; } }

        static double Share(long part, long whole) { return whole > 0 ? part * 100.0 / whole : 0; }

        static Report Totals(string title, string first, Source s, IEnumerable<KeyValuePair<string, Tally>> rows)
        {
            var r = new Report(title, s.Folder.FullPath, new Column(first, Kind.Text, 320), new Column("Files", Kind.Number, 100),
                new Column("Size", Kind.Size, 100), new Column("Share of space", Kind.Percent, 110)) { Made = s.Taken };
            foreach (var kv in rows) r.Add(null, kv.Key, kv.Value.Files, kv.Value.Size, Share(kv.Value.Size, s.Folder.Size));
            r.Note = Format.Count(s.Folder.Files, "file", "files") + ", " + Format.Size(s.Folder.Size) + " in all";
            return r;
        }

        static Dictionary<string, Tally> Group(Source s, Func<Node, string> key, StringComparer comparer)
        {
            var d = new Dictionary<string, Tally>(comparer);
            foreach (Node n in FilesIn(s))
            {
                string k = key(n);
                Tally t;
                if (!d.TryGetValue(k, out t)) d[k] = t = new Tally();
                t.Add(n);
            }
            return d;
        }

        static Report Types(Source s)
        {
            var d = Group(s, n => { string e = Files.Extension(n.Name); return e == "" ? "(no extension)" : e; }, StringComparer.Ordinal);
            return Totals("File types", "Type", s, d.OrderByDescending(kv => kv.Value.Size).ThenByDescending(kv => kv.Value.Files));
        }

        static Report Bands(string title, string first, Source s, string[] names, Func<Node, int> band)
        {
            var t = names.Select(n => new Tally()).ToArray();
            foreach (Node n in FilesIn(s)) t[band(n)].Add(n);
            return Totals(title, first, s, names.Select((n, i) => new KeyValuePair<string, Tally>(n, t[i])));
        }

        static Report Sizes(Source s)
        {
            string[] names = { "Empty or online only", "Under 10 KB", "10 KB to 100 KB", "100 KB to 1 MB", "1 MB to 10 MB", "10 MB to 100 MB", "100 MB to 1 GB", "1 GB to 10 GB", "10 GB and over" };
            long[] from = { 1, 10L << 10, 100L << 10, 1L << 20, 10L << 20, 100L << 20, 1L << 30, 10L << 30 };
            return Bands("File sizes", "Size", s, names, n => from.Count(f => n.Size >= f));
        }

        static Report Ages(Source s)
        {
            string[] names = { "Past week", "Past month", "1 to 3 months", "3 to 6 months", "6 to 12 months", "1 to 2 years", "2 to 5 years", "Over 5 years", "No date" };
            DateTime now = s.Taken;
            DateTime[] before = { now.AddDays(-7), now.AddMonths(-1), now.AddMonths(-3), now.AddMonths(-6), now.AddYears(-1), now.AddYears(-2), now.AddYears(-5) };
            Report r = Bands("File ages", "Last changed", s, names, n =>
            {
                DateTime? d = Files.Date(n.Written);
                return d == null ? 8 : before.Count(b => d.Value < b);
            });
            return r;
        }

        static Report Depths(Source s)
        {
            var levels = new List<Tally>();
            var stack = new Stack<KeyValuePair<Node, int>>();
            stack.Push(new KeyValuePair<Node, int>(s.Folder, 0));
            while (stack.Count > 0)
            {
                s.Cancel.ThrowIfCancellationRequested();
                var at = stack.Pop();
                while (levels.Count <= at.Value) levels.Add(new Tally());
                foreach (Node c in at.Key.Children)
                    if (c.IsFolder) stack.Push(new KeyValuePair<Node, int>(c, at.Value + 1));
                    else levels[at.Value].Add(c);
            }
            return Totals("Folder depths", "Depth", s, levels.Select((t, i) => new KeyValuePair<string, Tally>(i == 0 ? "Directly in this folder" : Format.Count(i, "folder down", "folders down"), t)));
        }

        static Report ByAttribute(Source s)
        {
            var t = Attributes.Select(a => new Tally()).ToArray();
            foreach (Node n in FilesIn(s))
                for (int i = 0; i < t.Length; i++) if (Attributes[i].Value(n)) t[i].Add(n);
            Report r = Totals("File attributes", "Attribute", s, Attributes.Select((a, i) => new KeyValuePair<string, Tally>(a.Key, t[i])));
            r.Note = "A file can have several attributes, so these don't add up to the total.";
            return r;
        }

        static Report RepeatedNames(Source s)
        {
            var d = Group(s, n => n.Name, StringComparer.OrdinalIgnoreCase).Where(kv => kv.Value.Files > 1).OrderByDescending(kv => kv.Value.Size).ToList();
            var r = Totals("File names used more than once", "Name", s, d.Take(Most));
            r.Note = Showing(r.Rows.Count, d.Count, "names") + ". Files with the same name can have different contents; use Duplicates to compare them.";
            return r;
        }

        static Report ByOwner(Source s)
        {
            if (s.Saved) throw new InvalidOperationException("Owners are read from the files themselves, so this report needs a fresh scan, not a snapshot.");
            var d = new ConcurrentDictionary<string, Tally>();
            var options = new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = s.Cancel };
            Parallel.ForEach(FilesIn(s), options, delegate(Node n)
            {
                Tally t = d.GetOrAdd(Owners.Of(n.FullPath), k => new Tally());
                lock (t) t.Add(n);
                Interlocked.Increment(ref s.Done);
            });
            return Totals("File owners", "Owner", s, d.OrderByDescending(kv => kv.Value.Size));
        }
    }

    /// <summary>Finds files and folders by any mix of name, size, age, attribute and owner. Blank means anything.</summary>
    public sealed class Search
    {
        public const int Most = 10000;
        public string Name = "", Owner = "";
        public bool FilesToo = true, FoldersToo;
        public long? Smallest, Largest;
        public DateTime? Before, After;    // last changed
        public Func<Node, bool> Attribute;

        public Report Run(Source s)
        {
            Func<string, bool> name = NameTest(Name);
            if (Owner.Trim() != "" && s.Saved) throw new InvalidOperationException("Owners are read from the files themselves, so searching by owner needs a fresh scan, not a snapshot.");
            var found = new List<Node>();
            foreach (Node n in Files.Under(s.Folder, s.Cancel))
            {
                if (n.IsFolder ? !FoldersToo : !FilesToo) continue;
                if (Smallest != null && n.Size < Smallest || Largest != null && n.Size > Largest) continue;
                if (Attribute != null && !Attribute(n)) continue;
                if (Before != null || After != null)
                {
                    DateTime? d = Files.Date(n.Written);
                    if (d == null || Before != null && d >= Before || After != null && d < After) continue;
                }
                if (!name(n.Name)) continue;
                Interlocked.Increment(ref s.Done);
                if (Owner.Trim() != "" && Owners.Of(n.FullPath).IndexOf(Owner.Trim(), StringComparison.OrdinalIgnoreCase) < 0) continue;
                found.Add(n);
            }
            found.Sort((a, b) => b.Size.CompareTo(a.Size));
            Report r = Reports.FileList("Search results", s, found, Most);
            r.Note = found.Count == 0 ? "Nothing matched" : Format.Count(found.Count, "match", "matches")
                + (FoldersToo ? "" : ", " + Format.Size(found.Sum(n => n.Size)) + " in all") // folder sizes overlap, so no sum
                + (found.Count > Most ? ". Showing the largest " + Most.ToString("N0") : "");
            return r;
        }

        /// <summary>"report" matches part of a name; "*.mp4; *.mov" matches either pattern.</summary>
        public static Func<string, bool> NameTest(string text)
        {
            var tests = new List<Regex>();
            foreach (string part in text.Split(';').Select(p => p.Trim()).Where(p => p != ""))
            {
                string p = Regex.Escape(part).Replace("\\*", ".*").Replace("\\?", ".");
                if (part.IndexOfAny(new[] { '*', '?' }) >= 0) p = "^" + p + "$";
                tests.Add(new Regex(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline));
            }
            return n => tests.Count == 0 || tests.Any(t => t.IsMatch(n));
        }

        /// <summary>Reads "500 KB", "1.5gb" or "20" (MB). Blank gives null.</summary>
        public static long? ParseSize(string text)
        {
            if (text.Trim() == "") return null;
            Match m = Regex.Match(text.Trim(), @"^([\d.,]+)\s*(bytes|b|kb|mb|gb|tb)?$", RegexOptions.IgnoreCase);
            double v;
            if (!m.Success || !double.TryParse(m.Groups[1].Value, out v)) throw new FormatException("\"" + text + "\" isn't a size. Try 500 KB, 20 MB or 1.5 GB.");
            string unit = m.Groups[2].Value.ToLowerInvariant();
            int power = unit == "bytes" || unit == "b" ? 0 : unit == "kb" ? 1 : unit == "gb" ? 3 : unit == "tb" ? 4 : 2;
            v *= Math.Pow(1024, power);
            if (v > long.MaxValue / 2) throw new FormatException("\"" + text + "\" is too big.");
            return (long)v;
        }
    }
}
