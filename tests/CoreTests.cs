using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using FolderAtlas;

static class CoreTests
{
    static int failed;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool CreateHardLinkW(string link, string target, IntPtr sec);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool CreateDirectoryW(string path, IntPtr sec);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool MoveFileW(string from, string to);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool SetFileAttributesW(string path, uint attributes);

    static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "pass  " : "FAIL  ") + what);
        if (!ok) failed++;
    }

    static void Put(string path, int size, int seed)
    {
        var b = new byte[size];
        new Random(seed).NextBytes(b);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, b);
    }

    static IEnumerable<Node> All(Node n)
    {
        yield return n;
        foreach (Node c in n.Children) foreach (Node d in All(c)) yield return d;
    }

    // Usage: CoreTests <new empty folder to work in>
    static int Main(string[] args)
    {
        string dir = Path.GetFullPath(args[0]);
        Put(dir + @"\movies\a.mp4", 300000, 1);
        Put(dir + @"\movies\copy of a.mp4", 300000, 1);
        Put(dir + @"\movies\deep\third.bin", 300000, 1);
        Put(dir + @"\docs\note.txt", 1000, 2);
        Put(dir + @"\docs\note2.txt", 1000, 2);
        Put(dir + @"\docs\日本語 ünï.txt", 777, 3);
        Put(dir + @"\docs\empty1.txt", 0, 0);
        Put(dir + @"\docs\empty2.txt", 0, 0);
        // Same size and same ends, but one byte differs in the middle: must not be called duplicates.
        Put(dir + @"\near\x.bin", 400000, 4);
        byte[] nearly = File.ReadAllBytes(dir + @"\near\x.bin");
        nearly[200000] ^= 1;
        File.WriteAllBytes(dir + @"\near\y.bin", nearly);
        Put(dir + @"\links\one.bin", 50000, 5);
        Check(CreateHardLinkW(dir + @"\links\same.bin", dir + @"\links\one.bin", IntPtr.Zero), "set up hard link");
        Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + dir + "\\loop\" \"" + dir + "\"") { UseShellExecute = false, RedirectStandardOutput = true }).WaitForExit();
        Check(Directory.Exists(dir + @"\loop\movies"), "set up junction that loops back");
        Put(dir + @"\online\cloud1.bin", 9000, 6);
        Put(dir + @"\online\cloud2.bin", 9000, 6);
        SetFileAttributesW(dir + @"\online\cloud1.bin", 0x1000);
        SetFileAttributesW(dir + @"\online\cloud2.bin", 0x1000);
        string deep = @"\\?\" + dir + @"\long";
        CreateDirectoryW(deep, IntPtr.Zero);
        for (int i = 0; i < 4; i++) { deep += "\\" + new string((char)('a' + i), 90); CreateDirectoryW(deep, IntPtr.Zero); }
        Put(dir + @"\tmp.bin", 5000, 7);
        Check(MoveFileW(dir + @"\tmp.bin", deep + @"\far.bin") && deep.Length > 260, "set up path over 260 characters");

        var scanner = new Scanner();
        Node root = scanner.Scan(dir + "\\", CancellationToken.None);
        long expected = 3 * 300000 + 2 * 1000 + 777 + 2 * 400000 + 2 * 50000 + 5000;
        Check(root.Size == expected, "total size " + root.Size + " = " + expected);
        Check(root.Files == 15 && scanner.Files == 15, "file count " + root.Files);
        Check(scanner.OnlineBytes == 18000, "online-only files set aside: " + scanner.OnlineBytes);
        Check(scanner.Unreadable == 0, "nothing unreadable");
        Check(!root.Children.Any(c => c.Name == "loop"), "junction not followed");
        Check(All(root).Any(n => n.Name == "far.bin" && n.Size == 5000), "long path read");
        Check(All(root).Where(n => !n.IsFolder && n.FullPath.Length < 250).All(n => File.Exists(n.FullPath)), "full paths are real, including Unicode");
        Check(root.Children[0].Name == "movies" && root.Children[0].Category == Category.Media, "largest first, and coloured by main content");
        Check(All(root).All(n => !n.IsFolder || n.Size == n.Children.Sum(c => c.Size)), "every folder equals the sum of its contents");

        List<DuplicateGroup> groups = new DuplicateFinder().Find(root, 1, CancellationToken.None);
        Check(groups.Count == 2, "two duplicate groups, got " + groups.Count);
        Check(groups[0].Size == 300000 && groups[0].Paths.Count == 3 && groups[0].Extra == 600000, "three copies found across folders");
        Check(groups[1].Size == 1000 && groups[1].Paths.Count == 2, "small text copies found");
        Check(!groups.SelectMany(g => g.Paths).Any(p => p.Contains("near") || p.Contains("links") || p.Contains("online") || p.Contains("empty")), "near-matches, hard links, online-only and empty files left out");
        Check(new DuplicateFinder().Find(root, 100000, CancellationToken.None).Count == 1, "minimum size respected");

        var area = new Rect(10, 20, 900, 500);
        var rand = new Random(9);
        for (int round = 0; round < 50; round++)
        {
            var items = Enumerable.Range(0, 1 + rand.Next(200)).Select(i => new Node { Name = "n" + i, Size = 1 + (long)Math.Exp(rand.NextDouble() * 18) }).OrderByDescending(n => n.Size).ToList();
            var rects = Treemap.Squarify(items, area);
            double total = items.Sum(n => (double)n.Size);
            // Only a leftover strip thinner than half a pixel may go undrawn.
            double undrawn = (total - rects.Sum(r => (double)r.Key.Size)) / total * area.Width * area.Height;
            bool ok = undrawn <= 0.5 * area.Width;
            foreach (var r in rects)
            {
                ok &= Math.Abs(r.Value.Width * r.Value.Height / (area.Width * area.Height) - r.Key.Size / total) < 1e-6;
                ok &= r.Value.X >= area.X - 1e-6 && r.Value.Y >= area.Y - 1e-6 && r.Value.Right <= area.Right + 1e-6 && r.Value.Bottom <= area.Bottom + 1e-6;
            }
            for (int i = 0; i < rects.Count && ok; i++)
                for (int j = i + 1; j < rects.Count; j++)
                {
                    Rect o = Rect.Intersect(rects[i].Value, rects[j].Value);
                    if (!o.IsEmpty && o.Width * o.Height > 1e-4) ok = false;
                }
            if (!ok) { Check(false, "treemap round " + round); break; }
            if (round == 49) Check(true, "treemap areas match sizes, stay inside, never overlap (50 random layouts)");
        }

        var many = Enumerable.Range(0, 5000).Select(i => new Node { Name = "s" + i, Size = i == 0 ? 1000000 : 10, Files = 1, Parent = root }).ToList();
        var grouped = Treemap.GroupSmall(many, new Rect(0, 0, 300, 200));
        Check(grouped.Count == 2 && grouped.Sum(n => n.Size) == many.Sum(n => n.Size) && grouped[1].Files == 4999, "tiny items grouped without losing any size");
        Check(grouped[1].FullPath == root.FullPath, "a group points to its real folder");
        Check(Categories.Of("app.ts") == Category.Other, "code files are not coloured as video");

        var stop = new CancellationTokenSource();
        stop.Cancel();
        bool cancelled = false;
        try { new Scanner().Scan(dir, stop.Token); } catch (OperationCanceledException) { cancelled = true; }
        Check(cancelled, "Stop ends a scan");
        bool missing = false;
        try { new Scanner().Scan(dir + @"\nope", CancellationToken.None); } catch (DirectoryNotFoundException) { missing = true; }
        Check(missing, "missing folder gives a clear error");

        Console.WriteLine(failed == 0 ? "ALL PASSED" : failed + " FAILED");
        return failed;
    }
}
