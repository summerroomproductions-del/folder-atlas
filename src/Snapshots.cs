using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;

namespace FolderAtlas
{
    /// <summary>Where Folder Atlas keeps its own files.</summary>
    public static class Storage
    {
        public static string Moved = Environment.GetEnvironmentVariable("FOLDER_ATLAS_DATA"); // lets the tests use their own folder

        public static string Settings { get { return Moved ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Folder Atlas"); } }
        public static string Schedules { get { return Path.Combine(Settings, "Schedules"); } }
        // Snapshots can be large, so they stay on this PC and don't roam.
        public static string Snapshots { get { return Path.Combine(Moved ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Folder Atlas"), "Snapshots"); } }
    }

    public struct Total { public long Size; public int Files; }

    /// <summary>A saved scan: names, sizes, dates and attributes, but no file contents.</summary>
    public sealed class Snapshot
    {
        const string Mark = "Folder Atlas snapshot 1";
        const int TrendDepth = 3;
        static readonly Encoding Text = new UTF8Encoding(false, false);

        public string File, Root, Origin;      // Origin is the schedule that made it, or ""
        public DateTime Taken;
        public long Size, OnlineBytes;
        public int Files, Unreadable;
        public string Where { get { return Root; } }
        public string When { get { return Taken.ToString("g"); } }
        public string Summary { get { return Format.Size(Size) + "  ·  " + Format.Count(Files, "file", "files"); } }
        public override string ToString() { return When + "  ·  " + Root; }

        public static Snapshot Save(Node root, DateTime taken, long onlineBytes, int unreadable, string origin)
        {
            Directory.CreateDirectory(Storage.Snapshots);
            string file = Path.Combine(Storage.Snapshots, taken.ToString("yyyy-MM-dd HHmmss") + " " + Guid.NewGuid().ToString("N").Substring(0, 6) + ".atlas");
            string part = file + ".part";
            try
            {
                using (var stream = System.IO.File.Create(part))
                using (var w = new BinaryWriter(stream, Text))
                {
                    w.Write(Mark);
                    w.Write(root.Name);
                    w.Write(taken.ToUniversalTime().Ticks);
                    w.Write(origin);
                    w.Write(root.Size);
                    w.Write(root.Files);
                    w.Write(onlineBytes);
                    w.Write(unreadable);
                    // Totals for the top few levels come first, so trends don't have to read whole snapshots.
                    var totals = new MemoryStream();
                    using (var zip = new BinaryWriter(new GZipStream(totals, CompressionLevel.Optimal, true), Text))
                    {
                        WriteTotals(zip, root, "", 0);
                        zip.Write(false);
                    }
                    w.Write((int)totals.Length);
                    w.Write(totals.GetBuffer(), 0, (int)totals.Length);
                    w.Flush();
                    using (var zip = new BinaryWriter(new BufferedStream(new GZipStream(stream, CompressionLevel.Optimal), 1 << 16), Text))
                        Scanner.Deep(delegate { WriteNode(zip, root); });
                }
                System.IO.File.Move(part, file);
            }
            finally { System.IO.File.Delete(part); } // gone already unless something failed
            return ReadHeader(file);
        }

        static void WriteTotals(BinaryWriter w, Node n, string path, int depth)
        {
            foreach (Node c in n.Children.Where(c => c.IsFolder))
            {
                string p = depth == 0 ? c.Name : path + "\\" + c.Name;
                w.Write(true);
                w.Write(p);
                w.Write(c.Size);
                w.Write(c.Files);
                if (depth + 1 < TrendDepth) WriteTotals(w, c, p, depth + 1);
            }
        }

        static void WriteNode(BinaryWriter w, Node n)
        {
            w.Write(n.Name);
            w.Write((byte)((n.IsFolder ? 1 : 0) | (n.OnlineOnly ? 2 : 0)));
            w.Write(n.Attributes);
            w.Write(n.Written);
            w.Write(n.Created);
            if (!n.IsFolder) { w.Write(n.Size); return; }
            w.Write(n.Children.Length);
            foreach (Node c in n.Children) WriteNode(w, c);
        }

        static Snapshot Header(BinaryReader r, string file)
        {
            if (r.ReadString() != Mark) throw new InvalidDataException("This isn't a Folder Atlas snapshot: " + file);
            var s = new Snapshot { File = file, Root = r.ReadString(), Taken = new DateTime(r.ReadInt64(), DateTimeKind.Utc).ToLocalTime(), Origin = r.ReadString() };
            s.Size = r.ReadInt64();
            s.Files = r.ReadInt32();
            s.OnlineBytes = r.ReadInt64();
            s.Unreadable = r.ReadInt32();
            return s;
        }

        static T Open<T>(string file, Func<BinaryReader, T> read)
        {
            using (var r = new BinaryReader(System.IO.File.OpenRead(file), Text))
            {
                try { return read(r); }
                catch (Exception e)
                {
                    if (!(e is EndOfStreamException || e is ArgumentException || e is FormatException || e is OverflowException)) throw;
                    throw new InvalidDataException("This snapshot is damaged: " + file, e);
                }
            }
        }

        public static Snapshot ReadHeader(string file) { return Open(file, r => Header(r, file)); }

        /// <summary>All saved snapshots, newest first. Damaged ones are counted, not shown.</summary>
        public static List<Snapshot> List(out int damaged)
        {
            damaged = 0;
            var all = new List<Snapshot>();
            if (!Directory.Exists(Storage.Snapshots)) return all;
            foreach (string f in Directory.GetFiles(Storage.Snapshots, "*.atlas"))
            {
                try { all.Add(ReadHeader(f)); }
                catch (IOException) { damaged++; }
                catch (InvalidDataException) { damaged++; }
                catch (UnauthorizedAccessException) { damaged++; }
            }
            return all.OrderByDescending(s => s.Taken).ToList();
        }

        /// <summary>Folder totals for the top three levels, by path below the root. The root itself is "".</summary>
        public Dictionary<string, Total> Totals()
        {
            return Open(File, delegate(BinaryReader r)
            {
                Header(r, File);
                var d = new Dictionary<string, Total>(StringComparer.OrdinalIgnoreCase);
                d[""] = new Total { Size = Size, Files = Files };
                byte[] zipped = r.ReadBytes(r.ReadInt32());
                using (var zip = new BinaryReader(new GZipStream(new MemoryStream(zipped), CompressionMode.Decompress), Text))
                    while (zip.ReadBoolean()) d[zip.ReadString()] = new Total { Size = zip.ReadInt64(), Files = zip.ReadInt32() };
                return d;
            });
        }

        public Node Load(CancellationToken cancel)
        {
            return Open(File, delegate(BinaryReader r)
            {
                Header(r, File);
                r.ReadBytes(r.ReadInt32());
                Node root = null;
                using (var zip = new BinaryReader(new BufferedStream(new GZipStream(r.BaseStream, CompressionMode.Decompress), 1 << 16), Text))
                    Scanner.Deep(delegate { root = ReadNode(zip, null, cancel); Scanner.Total(root, new long[4]); });
                return root;
            });
        }

        static Node ReadNode(BinaryReader r, Node parent, CancellationToken cancel)
        {
            var n = new Node { Name = r.ReadString(), Parent = parent };
            byte flags = r.ReadByte();
            n.IsFolder = (flags & 1) != 0;
            n.OnlineOnly = (flags & 2) != 0;
            n.Attributes = r.ReadUInt32();
            n.Written = r.ReadInt64();
            n.Created = r.ReadInt64();
            if (!n.IsFolder)
            {
                n.Size = r.ReadInt64();
                n.Files = 1;
                n.Category = Categories.Of(n.Name);
                return n;
            }
            cancel.ThrowIfCancellationRequested();
            int count = r.ReadInt32();
            var children = new List<Node>(Math.Min(count, 4096)); // a damaged count must not reserve gigabytes
            for (int i = 0; i < count; i++) children.Add(ReadNode(r, n, cancel));
            n.Children = children.ToArray();
            return n;
        }
    }

    public static class Comparison
    {
        public const int Most = 5000;

        /// <summary>What grew, shrank, appeared or went away between two scans of the same place, biggest change first.</summary>
        public static Report Run(Node before, DateTime beforeDate, Node after, DateTime afterDate, bool folders, CancellationToken cancel)
        {
            if (!string.Equals(before.Name.TrimEnd('\\'), after.Name.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Both must be scans of the same folder. These are " + before.Name + " and " + after.Name + ".");

            var found = new List<Entry>();
            var stack = new Stack<KeyValuePair<Node, Node>>();
            stack.Push(new KeyValuePair<Node, Node>(before, after));
            while (stack.Count > 0)
            {
                cancel.ThrowIfCancellationRequested();
                var pair = stack.Pop();
                var old = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
                if (pair.Key != null) foreach (Node c in pair.Key.Children) old[c.Name + (c.IsFolder ? "\\" : "")] = c;
                if (pair.Value != null)
                    foreach (Node c in pair.Value.Children)
                    {
                        string key = c.Name + (c.IsFolder ? "\\" : "");
                        Node was;
                        if (old.TryGetValue(key, out was)) old.Remove(key);
                        Note(was, c, folders, found, stack);
                    }
                foreach (Node gone in old.Values) Note(gone, null, folders, found, stack);
            }

            found.Sort((a, b) => Math.Abs(b.Change).CompareTo(Math.Abs(a.Change)));
            var r = new Report(folders ? "Folder changes" : "File changes", after.Name, new Column(folders ? "Folder" : "File", Kind.Path, 330), new Column("What happened", Kind.Text, 100),
                new Column("Before", Kind.Size, 90), new Column("After", Kind.Size, 90), new Column("Change", Kind.Change, 100)) { Made = afterDate };
            foreach (Entry e in found.Take(Most))
            {
                string path = (e.After ?? e.Before).FullPath;
                r.Add(path, path.Substring(after.Name.Length).TrimStart('\\'), e.Before == null ? "New" : e.After == null ? "Gone" : e.Change > 0 ? "Grew" : "Shrank",
                    e.Before == null ? (object)null : e.Before.Size, e.After == null ? (object)null : e.After.Size, e.Change);
            }
            r.Note = beforeDate.ToString("g") + " to " + afterDate.ToString("g") + ":  " + Report.Change(after.Size - before.Size) + " overall, "
                + Format.Count(found.Count, folders ? "folder" : "file", folders ? "folders" : "files") + " changed"
                + (found.Count > Most ? ". Showing the biggest " + Most.ToString("N0") : "");
            return r;
        }

        sealed class Entry { public Node Before, After; public long Change; }

        static void Note(Node before, Node after, bool folders, List<Entry> found, Stack<KeyValuePair<Node, Node>> stack)
        {
            bool isFolder = (after ?? before).IsFolder;
            if (isFolder) stack.Push(new KeyValuePair<Node, Node>(before, after));
            long change = (after == null ? 0 : after.Size) - (before == null ? 0 : before.Size);
            if (isFolder == folders && (change != 0 || before == null || after == null)) found.Add(new Entry { Before = before, After = after, Change = change });
        }
    }
}
