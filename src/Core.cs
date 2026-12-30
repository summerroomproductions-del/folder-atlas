using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32.SafeHandles;

namespace FolderAtlas
{
    public enum Category : byte { Other = 0, Media = 1, Programs = 2, Archives = 3, Free = 4 }

    /// <summary>One file or folder. Size is bytes stored on this PC.</summary>
    public sealed class Node
    {
        public static readonly Node[] None = new Node[0];
        public string Name;
        public Node Parent;
        public Node[] Children = None; // largest first once a scan has finished
        public long Size;
        public long Written, Created;    // Windows file times
        public uint Attributes;
        public int Files;
        public bool IsFolder;
        public bool OnlineOnly;
        public bool IsGroup;             // stands for many small items on the map; not a real file
        public Category Category;

        public string FullPath
        {
            get
            {
                if (Parent == null) return Name;
                if (IsGroup) return Parent.FullPath;
                var parts = new List<string>();
                Node n = this;
                for (; n.Parent != null; n = n.Parent) parts.Add(n.Name);
                parts.Reverse();
                return Paths.Join(n.Name, string.Join("\\", parts));
            }
        }
    }

    public static class Paths
    {
        public static string Join(string folder, string name)
        {
            return folder.EndsWith("\\") ? folder + name : folder + "\\" + name;
        }

        /// <summary>Adds the prefix that lets Windows accept paths over 260 characters.</summary>
        public static string Long(string path)
        {
            if (path.StartsWith(@"\\?\")) return path;
            if (path.StartsWith(@"\\")) return @"\\?\UNC\" + path.Substring(2);
            return @"\\?\" + path;
        }
    }

    public static class Categories
    {
        static readonly Dictionary<string, Category> Map = Build();

        static Dictionary<string, Category> Build()
        {
            var d = new Dictionary<string, Category>(StringComparer.OrdinalIgnoreCase);
            Add(d, Category.Media, "mp4 mkv avi mov wmv webm m4v mpg mpeg mts m2ts vob flv 3gp mxf r3d braw " +
                "mp3 wav flac aac ogg m4a wma aiff aif opus mid jpg jpeg png gif bmp tif tiff webp heic heif " +
                "raw cr2 cr3 nef arw dng raf orf psd psb ai svg ico exr tga hdr");
            Add(d, Category.Programs, "exe dll sys msi msix appx ocx drv so lib pdb pak uasset ucas utoc vpk bsa ba2 " +
                "assets bundle rpf wad node pyd jar cab msp gguf safetensors onnx ckpt pt pth");
            Add(d, Category.Archives, "zip 7z rar tar gz bz2 xz zst tgz iso img vhd vhdx vmdk vdi qcow2 wim esd bak bkf tib");
            return d;
        }

        static void Add(Dictionary<string, Category> d, Category c, string list)
        {
            foreach (string e in list.Split(' ')) d["." + e] = c;
        }

        public static Category Of(string name)
        {
            int dot = name.LastIndexOf('.');
            Category c;
            return dot >= 0 && Map.TryGetValue(name.Substring(dot), out c) ? c : Category.Other;
        }
    }

    public static class Format
    {
        public static string Size(long bytes)
        {
            string[] units = { "bytes", "KB", "MB", "GB", "TB", "PB" };
            double v = bytes;
            int u = 0;
            while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
            return u == 0 ? bytes + " bytes" : v.ToString(v >= 100 ? "N0" : "N1") + " " + units[u];
        }

        public static string Count(long n, string one, string many)
        {
            return n.ToString("N0") + " " + (n == 1 ? one : many);
        }
    }

    static class Native
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
        public struct FindData
        {
            public uint Attributes;
            public long Created, Accessed, Written;
            public uint SizeHigh, SizeLow, ReparseTag, Reserved;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string ShortName;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        public struct FileInfo
        {
            public uint Attributes;
            public long Created, Accessed, Written;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        public const uint Directory = 0x10, Offline = 0x1000, Reparse = 0x400, RecallOnOpen = 0x40000, RecallOnRead = 0x400000;
        public const uint TagJunction = 0xA0000003, TagSymlink = 0xA000000C;
        public static readonly IntPtr Invalid = new IntPtr(-1);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr FindFirstFileExW(string path, int level, out FindData data, int search, IntPtr filter, int flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool FindNextFileW(IntPtr handle, out FindData data);
        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool FindClose(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr sec, uint mode, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInfo info);

        public static bool IsOnlineOnly(uint attributes)
        {
            return (attributes & (Offline | RecallOnOpen | RecallOnRead)) != 0;
        }
    }

    /// <summary>Reads a folder tree. Only lists names and sizes; never opens or changes a file.</summary>
    public sealed class Scanner
    {
        long files, bytes, onlineBytes;
        int unreadable, pending;

        public long Files { get { return Interlocked.Read(ref files); } }
        public long Bytes { get { return Interlocked.Read(ref bytes); } }
        public long OnlineBytes { get { return Interlocked.Read(ref onlineBytes); } }
        public int Unreadable { get { return unreadable; } }

        public Node Scan(string path, CancellationToken cancel)
        {
            path = Path.GetFullPath(path);
            if (path.Length > 3) path = path.TrimEnd('\\');
            if (!Directory.Exists(path)) throw new DirectoryNotFoundException("That folder can't be found: " + path);

            var root = new Node { Name = path, IsFolder = true };
            pending = 1;
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            using (var queue = new BlockingCollection<KeyValuePair<Node, string>>(new ConcurrentStack<KeyValuePair<Node, string>>()))
            {
                queue.Add(new KeyValuePair<Node, string>(root, path));
                var workers = new Task[Math.Max(2, Math.Min(8, Environment.ProcessorCount))];
                for (int i = 0; i < workers.Length; i++)
                    workers[i] = Task.Factory.StartNew(delegate { Work(queue, stop); }, TaskCreationOptions.LongRunning);
                try { Task.WaitAll(workers); }
                catch (AggregateException e)
                {
                    cancel.ThrowIfCancellationRequested();
                    throw e.Flatten().InnerExceptions.FirstOrDefault(x => !(x is OperationCanceledException)) ?? e;
                }
            }
            cancel.ThrowIfCancellationRequested();

            Deep(delegate { Total(root, new long[4]); });
            return root;
        }

        /// <summary>Folder nesting can be deep, so recursive work runs on a thread with a roomy stack.</summary>
        internal static void Deep(Action work)
        {
            Exception error = null;
            var t = new Thread(delegate() { try { work(); } catch (Exception e) { error = e; } }, 64 * 1024 * 1024);
            t.IsBackground = true;
            t.Start();
            t.Join();
            if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        }

        void Work(BlockingCollection<KeyValuePair<Node, string>> queue, CancellationTokenSource stop)
        {
            foreach (var item in queue.GetConsumingEnumerable(stop.Token))
            {
                try { ReadFolder(item.Key, item.Value, queue, stop.Token); }
                catch { stop.Cancel(); throw; } // one failed worker must not leave the others waiting
                finally { if (Interlocked.Decrement(ref pending) == 0) queue.CompleteAdding(); }
            }
        }

        void ReadFolder(Node folder, string path, BlockingCollection<KeyValuePair<Node, string>> queue, CancellationToken cancel)
        {
            Native.FindData d;
            IntPtr h = Native.FindFirstFileExW(Paths.Long(Paths.Join(path, "*")), 1, out d, 0, IntPtr.Zero, 2);
            if (h == Native.Invalid)
            {
                if (Marshal.GetLastWin32Error() != 2) Interlocked.Increment(ref unreadable); // 2 = empty drive root
                return;
            }
            var found = new List<Node>();
            try
            {
                do
                {
                    cancel.ThrowIfCancellationRequested();
                    if (d.Name == "." || d.Name == "..") continue;
                    // Junctions and symbolic links point elsewhere; following them would double-count or loop.
                    // OneDrive folders are also "reparse points" but hold real content, so go by the tag.
                    if ((d.Attributes & Native.Reparse) != 0 && (d.ReparseTag == Native.TagJunction || d.ReparseTag == Native.TagSymlink)) continue;

                    var n = new Node { Name = d.Name, Parent = folder, Written = d.Written, Created = d.Created, Attributes = d.Attributes };
                    found.Add(n);
                    if ((d.Attributes & Native.Directory) != 0)
                    {
                        n.IsFolder = true;
                        Interlocked.Increment(ref pending);
                        queue.Add(new KeyValuePair<Node, string>(n, Paths.Join(path, d.Name)));
                    }
                    else
                    {
                        long size = ((long)d.SizeHigh << 32) | d.SizeLow;
                        n.Files = 1;
                        n.Category = Categories.Of(d.Name);
                        if (Native.IsOnlineOnly(d.Attributes)) { n.OnlineOnly = true; Interlocked.Add(ref onlineBytes, size); }
                        else { n.Size = size; Interlocked.Add(ref bytes, size); }
                        Interlocked.Increment(ref files);
                    }
                } while (Native.FindNextFileW(h, out d));
                if (Marshal.GetLastWin32Error() != 18) Interlocked.Increment(ref unreadable); // 18 = no more files
            }
            finally { Native.FindClose(h); }
            folder.Children = found.ToArray();
        }

        /// <summary>Adds up folder sizes from their files and sorts each folder largest first.</summary>
        internal static void Total(Node n, long[] byCategory)
        {
            if (!n.IsFolder) { byCategory[(int)n.Category] += n.Size; return; }
            var mine = new long[4];
            foreach (Node c in n.Children)
            {
                Total(c, mine);
                n.Size += c.Size;
                n.Files += c.Files;
            }
            Array.Sort(n.Children, delegate(Node a, Node b)
            {
                int s = b.Size.CompareTo(a.Size);
                return s != 0 ? s : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            int best = 0;
            for (int i = 0; i < 4; i++) { if (mine[i] > mine[best]) best = i; byCategory[i] += mine[i]; }
            n.Category = (Category)best;
        }
    }

    public struct Tile
    {
        public Node Node;
        public Rect Bounds;
        public bool Container;   // drawn as a frame with its contents inside
        public double Header;
    }

    /// <summary>Squarified treemap: every block's area is in proportion to its size.</summary>
    public static class Treemap
    {
        public const double HeaderHeight = 20, Pad = 2, MinSide = 3;

        public static List<Tile> Layout(IList<Node> items, Rect area)
        {
            var tiles = new List<Tile>();
            Fill(items, area, tiles);
            return tiles;
        }

        static void Fill(IList<Node> items, Rect area, List<Tile> tiles)
        {
            foreach (var kv in Squarify(GroupSmall(items, area), area))
            {
                Rect r = kv.Value;
                if (r.Width < 1 || r.Height < 1) continue;
                Node n = kv.Key;
                var t = new Tile { Node = n, Bounds = r };
                double header = r.Height >= 44 && r.Width >= 44 ? HeaderHeight : Pad;
                double w = r.Width - 2 * Pad, h = r.Height - header - Pad;
                if (n.IsFolder && n.Children.Length > 0 && w >= 4 * MinSide && h >= 4 * MinSide)
                {
                    t.Container = true;
                    t.Header = header;
                    tiles.Add(t);
                    Fill(n.Children, new Rect(r.X + Pad, r.Y + header, w, h), tiles);
                }
                else tiles.Add(t);
            }
        }

        /// <summary>Items too small to see become one block, so no space on the map is left blank.</summary>
        public static IList<Node> GroupSmall(IList<Node> items, Rect area)
        {
            double total = 0;
            foreach (Node n in items) total += n.Size;
            double smallest = total * 6 / Math.Max(1, area.Width * area.Height); // about 6 square pixels
            int keep = 0, end = 0;
            while (keep < items.Count && items[keep].Size >= smallest && items[keep].Size > 0) keep++;
            for (end = keep; end < items.Count && items[end].Size > 0; ) end++;
            if (end - keep < 2) return items;

            var group = new Node { Name = Format.Count(end - keep, "small item", "small items"), Parent = items[keep].Parent, IsGroup = true };
            var by = new long[4];
            for (int i = keep; i < end; i++)
            {
                group.Size += items[i].Size;
                group.Files += items[i].Files;
                by[(int)items[i].Category] += items[i].Size;
            }
            for (int i = 1; i < 4; i++) if (by[i] > by[(int)group.Category]) group.Category = (Category)i;
            var result = new List<Node>(keep + 1);
            for (int i = 0; i < keep; i++) result.Add(items[i]);
            int at = result.FindIndex(n => n.Size < group.Size);
            result.Insert(at < 0 ? keep : at, group);
            return result;
        }

        /// <summary>Items must be sorted largest first.</summary>
        public static List<KeyValuePair<Node, Rect>> Squarify(IList<Node> items, Rect area)
        {
            var result = new List<KeyValuePair<Node, Rect>>();
            double total = 0;
            foreach (Node n in items) total += n.Size;
            if (total <= 0 || area.Width <= 0 || area.Height <= 0) return result;

            double scale = area.Width * area.Height / total;
            double x = area.X, y = area.Y, w = area.Width, h = area.Height;
            int i = 0;
            while (i < items.Count && items[i].Size > 0)
            {
                double side = Math.Min(w, h);
                if (side < 0.5) break;
                double first = items[i].Size * scale, sum = 0, worst = double.MaxValue;
                int end = i;
                while (end < items.Count && items[end].Size > 0)
                {
                    double a = items[end].Size * scale, s = sum + a;
                    double ratio = Math.Max(side * side * first / (s * s), s * s / (side * side * a));
                    if (ratio > worst) break;
                    worst = ratio; sum = s; end++;
                }
                double thick = sum / side, pos = 0;
                for (; i < end; i++)
                {
                    double len = items[i].Size * scale / thick;
                    result.Add(new KeyValuePair<Node, Rect>(items[i], w >= h
                        ? new Rect(x, y + pos, thick, len)
                        : new Rect(x + pos, y, len, thick)));
                    pos += len;
                }
                if (w >= h) { x += thick; w = Math.Max(0, w - thick); }
                else { y += thick; h = Math.Max(0, h - thick); }
            }
            return result;
        }
    }

    public sealed class DuplicateGroup
    {
        public long Size;
        public List<string> Paths;
        public long Extra { get { return Size * (Paths.Count - 1); } }
    }

    /// <summary>Finds files whose contents match exactly. Reads files; never changes or downloads them.</summary>
    public sealed class DuplicateFinder
    {
        const int Edge = 64 * 1024;
        long bytesRead;
        int unreadable;
        public long BytesRead { get { return Interlocked.Read(ref bytesRead); } }
        public int Unreadable { get { return unreadable; } }

        sealed class Candidate { public string Path, Id, Hash; public long Size; }

        public List<DuplicateGroup> Find(Node root, long minSize, CancellationToken cancel)
        {
            var bySize = new Dictionary<long, List<Node>>();
            var stack = new Stack<Node>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                foreach (Node c in stack.Pop().Children)
                {
                    if (c.IsFolder) { stack.Push(c); continue; }
                    if (c.OnlineOnly || c.Size == 0 || c.Size < minSize) continue;
                    List<Node> l;
                    if (!bySize.TryGetValue(c.Size, out l)) bySize[c.Size] = l = new List<Node>();
                    l.Add(c);
                }
            }

            var all = new List<Candidate>();
            foreach (var kv in bySize)
                if (kv.Value.Count > 1)
                    foreach (Node n in kv.Value) all.Add(new Candidate { Path = n.FullPath, Size = kv.Key });

            // Compare the ends of each file first; only files that still match are read in full.
            HashAll(all, true, cancel);
            // Two names for one file on disk (hard links) take no extra space, so count them once.
            var rest = Matching(all.Where(c => c.Hash != null).GroupBy(c => c.Id).Select(g => g.First()));
            var big = rest.Where(c => c.Size > 2 * Edge).ToList();
            HashAll(big, false, cancel);

            return Matching(rest.Where(c => c.Hash != null))
                .GroupBy(c => c.Size + ":" + c.Hash)
                .Select(g => new DuplicateGroup { Size = g.First().Size, Paths = g.Select(c => c.Path).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList() })
                .OrderByDescending(g => g.Extra).ToList();
        }

        static List<Candidate> Matching(IEnumerable<Candidate> items)
        {
            return items.GroupBy(c => c.Size + ":" + c.Hash).Where(g => g.Count() > 1).SelectMany(g => g).ToList();
        }

        void HashAll(List<Candidate> items, bool edgesOnly, CancellationToken cancel)
        {
            var options = new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancel };
            Parallel.ForEach(items, options, delegate(Candidate c)
            {
                try { c.Hash = Hash(c, edgesOnly, cancel); }
                catch (OperationCanceledException) { throw; }
                catch (Exception e)
                {
                    if (!(e is IOException || e is UnauthorizedAccessException || e is Win32Exception)) throw;
                    c.Hash = null;
                    Interlocked.Increment(ref unreadable);
                }
            });
        }

        string Hash(Candidate c, bool edgesOnly, CancellationToken cancel)
        {
            // 0x00100000 = never pull an online-only file down from the cloud.
            using (SafeFileHandle h = Native.CreateFileW(Paths.Long(c.Path), 0x80000000, 7, IntPtr.Zero, 3, 0x00100000 | 0x08000000, IntPtr.Zero))
            {
                if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                Native.FileInfo info;
                if (!Native.GetFileInformationByHandle(h, out info)) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (Native.IsOnlineOnly(info.Attributes)) return null;
                if ((((long)info.SizeHigh << 32) | info.SizeLow) != c.Size) return null; // changed since the scan
                c.Id = info.Volume + ":" + info.IndexHigh + ":" + info.IndexLow;

                using (var s = new FileStream(h, FileAccess.Read, 1))
                using (SHA256 sha = SHA256.Create())
                {
                    var buffer = new byte[edgesOnly ? Edge : 1024 * 1024];
                    if (edgesOnly)
                    {
                        Feed(s, sha, buffer, Edge);
                        if (c.Size > Edge)
                        {
                            s.Position = Math.Max(Edge, c.Size - Edge);
                            Feed(s, sha, buffer, Edge);
                        }
                    }
                    else
                    {
                        int n;
                        while ((n = s.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            cancel.ThrowIfCancellationRequested();
                            sha.TransformBlock(buffer, 0, n, null, 0);
                            Interlocked.Add(ref bytesRead, n);
                        }
                    }
                    sha.TransformFinalBlock(buffer, 0, 0);
                    return BitConverter.ToString(sha.Hash);
                }
            }
        }

        void Feed(FileStream s, SHA256 sha, byte[] buffer, int count)
        {
            int n;
            while (count > 0 && (n = s.Read(buffer, 0, Math.Min(count, buffer.Length))) > 0)
            {
                sha.TransformBlock(buffer, 0, n, null, 0);
                Interlocked.Add(ref bytesRead, n);
                count -= n;
            }
        }
    }
}
