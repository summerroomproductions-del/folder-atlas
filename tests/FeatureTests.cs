using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FolderAtlas;

// Checks reports, search, snapshots, exports, scheduling, email and network shares.
// Usage: FeatureTests <new empty folder to work in> <path to Folder Atlas.exe>
// It adds one task to Windows Task Scheduler, runs it, and removes it again.
static class FeatureTests
{
    static int failed;

    static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "pass  " : "FAIL  ") + what);
        if (!ok) failed++;
    }

    static bool Throws<T>(Action a) where T : Exception
    {
        try { a(); return false; } catch (T) { return true; }
    }

    static void Put(string path, int size, DateTime when)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, new byte[size]);
        File.SetLastWriteTime(path, when);
    }

    static Report Make(string name, Source s) { return Reports.All.Single(t => t.Name == name).Make(s); }
    static object Cell(Report r, string first, int column) { return r.Rows.Single(x => (string)x.Cells[0] == first).Cells[column]; }

    // A mail server that accepts one message and keeps what it was sent.
    static Task<string> FakeMailServer(TcpListener l)
    {
        return Task.Run(delegate
        {
            using (var c = l.AcceptTcpClient())
            using (var s = c.GetStream())
            {
                var all = new StringBuilder();
                var r = new StreamReader(s, Encoding.ASCII);
                Action<string> say = t => { byte[] b = Encoding.ASCII.GetBytes(t + "\r\n"); s.Write(b, 0, b.Length); };
                say("220 test");
                bool data = false;
                string line;
                while ((line = r.ReadLine()) != null)
                {
                    all.AppendLine(line);
                    if (data) { if (line == ".") { data = false; say("250 ok"); } continue; }
                    if (line.StartsWith("DATA")) { data = true; say("354 go"); }
                    else if (line.StartsWith("QUIT")) { say("221 bye"); break; }
                    else say("250 ok");
                }
                return all.ToString();
            }
        });
    }

    static int Main(string[] args)
    {
        string dir = Path.GetFullPath(args[0]), tree = dir + @"\tree", outDir = dir + @"\out";
        Storage.Moved = dir + @"\data";
        Directory.CreateDirectory(outDir);
        DateTime now = DateTime.Now;
        Put(tree + @"\big.mp4", 5000000, now.AddDays(-2));
        Put(tree + @"\old.doc", 20000, now.AddYears(-6));
        Put(tree + @"\work\report.txt", 3000, now.AddMonths(-2));
        Put(tree + @"\work\inner\report.txt", 7000, now.AddDays(-20));
        Put(tree + @"\work\inner\=1+1, x.txt", 100, now.AddYears(-3));
        Put(tree + @"\work\日本語 ünï 한국어 😀.txt", 200, now);
        Put(tree + @"\Temp\scratch.bin", 9000, now);
        Put(tree + @"\work\left.tmp", 400, now);
        Put(tree + @"\work\no_extension", 50, now);
        File.SetAttributes(tree + @"\old.doc", FileAttributes.Hidden | FileAttributes.ReadOnly);

        var scanner = new Scanner();
        Node root = scanner.Scan(tree, CancellationToken.None);
        var src = new Source { Folder = root, Taken = now };

        // reports
        var all = Reports.All.Select(t => t.Make(src)).ToList();
        Check((string)Make("Largest files", src).Rows[0].Cells[0] == "big.mp4" && Make("Largest files", src).Rows.Count == 9, "largest files");
        Check((string)Make("Oldest files", src).Rows[0].Cells[0] == "old.doc", "oldest files");
        Check(Math.Abs(((DateTime)Make("Oldest files", src).Rows[0].Cells[2] - now.AddYears(-6)).TotalSeconds) < 1, "dates are right");
        root.Name = @"X:\tree"; // the work folder may itself be inside a Temp folder, which counts
        Check(string.Join(",", Make("Temporary files", src).Rows.Select(r => r.Cells[0])) == "scratch.bin,left.tmp", "temporary files found by folder and by type");
        root.Name = tree;
        Check((long)Cell(Make("File types", src), ".txt", 1) == 4 && (long)Cell(Make("File types", src), ".txt", 2) == 10300 && (long)Cell(Make("File types", src), "(no extension)", 1) == 1, "file types");
        Report ages = Make("File ages", src);
        Check((long)Cell(ages, "Past week", 1) == 5 && (long)Cell(ages, "Past month", 1) == 1 && (long)Cell(ages, "1 to 3 months", 1) == 1 && (long)Cell(ages, "2 to 5 years", 1) == 1 && (long)Cell(ages, "Over 5 years", 1) == 1, "file ages");
        foreach (string n in new[] { "File types", "File sizes", "File ages", "File owners", "Folder depths" })
            Check(Make(n, src).Rows.Sum(r => (long)r.Cells[1]) == 9 && Make(n, src).Rows.Sum(r => (long)r.Cells[2]) == root.Size, n + " accounts for every file");
        Check((long)Cell(Make("File attributes", src), "Hidden", 1) == 1 && (long)Cell(Make("File attributes", src), "Read-only", 2) == 20000, "attributes");
        Check((long)Cell(Make("File names used more than once", src), "report.txt", 1) == 2 && Make("File names used more than once", src).Rows.Count == 1, "repeated names");
        string owner = Owners.Of(tree + @"\big.mp4"), real = File.GetAccessControl(tree + @"\big.mp4").GetOwner(typeof(System.Security.Principal.NTAccount)).Value;
        Check(owner == real, "owner matches Windows");
        Check((long)Cell(Make("Largest folders", src), tree + @"\work", 1) == 10750, "folder sizes include inner folders");

        // search
        Func<Search, string> find = q => string.Join(",", q.Run(src).Rows.Select(r => (string)r.Cells[0]).OrderBy(x => x, StringComparer.Ordinal));
        Check(find(new Search { Name = "REPORT" }) == "report.txt,report.txt", "search by part of a name");
        Check(find(new Search { Name = "*.mp4; old.*" }) == "big.mp4,old.doc", "search by patterns");
        Check(find(new Search { Smallest = Search.ParseSize("5 KB"), Largest = Search.ParseSize("10kb") }) == "report.txt,scratch.bin", "search by size");
        Check(find(new Search { Before = now.AddYears(-1) }) == "=1+1, x.txt,old.doc", "search by age");
        Check(find(new Search { Attribute = Reports.Attributes.Single(a => a.Key == "Hidden").Value }) == "old.doc", "search by attribute");
        Check(find(new Search { FilesToo = false, FoldersToo = true, Name = "in" }) == "inner", "search for folders");
        Check(new Search { Owner = real.Split('\\').Last() }.Run(src).Rows.Count == 9 && new Search { Owner = "nobody-at-all" }.Run(src).Rows.Count == 0, "search by owner");
        Check(Search.ParseSize("1.5 GB") == 1610612736 && Search.ParseSize(" ") == null && Throws<FormatException>(() => Search.ParseSize("big")), "sizes are read correctly");

        // snapshots and comparing
        Snapshot first = Snapshot.Save(root, now.AddDays(-7), 5, 1, "");
        Node back = first.Load(CancellationToken.None);
        Func<Node, string> flat = r => string.Join("|", Files.Under(r, CancellationToken.None).Select(n => n.FullPath + n.Size + n.Written + n.Created + n.Attributes + n.IsFolder + n.Files + n.Category).OrderBy(x => x, StringComparer.Ordinal));
        Check(flat(back) == flat(root) && back.Size == root.Size, "a snapshot comes back exactly as saved");
        var totals = first.Totals();
        Check(totals[@"work\inner"].Size == 7100 && totals[""].Size == root.Size && totals["work"].Files == 6, "folder totals for trends");
        File.Delete(tree + @"\work\report.txt");
        Put(tree + @"\work\inner\report.txt", 1000, now);
        Put(tree + @"\new\fresh.zip", 600000, now);
        Node later = new Scanner().Scan(tree, CancellationToken.None);
        Report files = Comparison.Run(back, first.Taken, later, now, false, CancellationToken.None);
        Check(string.Join(",", files.Rows.Select(r => Path.GetFileName((string)r.Cells[0]) + " " + r.Cells[1])) == "fresh.zip New,report.txt Shrank,report.txt Gone", "file changes");
        Check(files.Rows.Sum(r => (long)r.Cells[4]) == later.Size - root.Size, "file changes add up to the overall change");
        Report folders = Comparison.Run(back, first.Taken, later, now, true, CancellationToken.None);
        Check((string)Cell(folders, "new", 1) == "New" && (long)Cell(folders, "work", 4) == -9000, "folder changes");
        Check(Comparison.Run(later, now, later, now, false, CancellationToken.None).Rows.Count == 0, "no changes when nothing changed");
        Check(Throws<InvalidOperationException>(() => Comparison.Run(back, now, new Scanner().Scan(outDir, CancellationToken.None), now, true, CancellationToken.None)), "different folders can't be compared");
        byte[] whole = File.ReadAllBytes(first.File);
        File.WriteAllBytes(Storage.Snapshots + @"\cut.atlas", whole.Take(whole.Length - 60).ToArray());
        File.WriteAllText(Storage.Snapshots + @"\junk.atlas", "not a snapshot");
        int damaged;
        Check(Throws<InvalidDataException>(() => Snapshot.ReadHeader(Storage.Snapshots + @"\cut.atlas").Load(CancellationToken.None)), "a cut-off snapshot is reported, not trusted");
        Check(Snapshot.List(out damaged).Count == 2 && damaged == 1, "junk files are skipped");
        File.Delete(Storage.Snapshots + @"\cut.atlas"); File.Delete(Storage.Snapshots + @"\junk.atlas");
        Check(Throws<InvalidOperationException>(() => Make("File owners", new Source { Folder = back, Saved = true })), "owners need live files");

        // exports: checked further by check_exports.py
        Report sample = Make("Largest files", src);
        foreach (string f in Export.Formats) Export.Write(sample, outDir + @"\sample." + f);
        foreach (Report r in all) foreach (string f in Export.Formats) Export.Write(r, outDir + "\\" + Export.FileName(r.Title) + "." + f);
        Export.Write(new Report("Empty", "nowhere", new Column("Name", Kind.Text, 100)), outDir + @"\empty.pdf");
        var wide = new Report("Long", "many rows", new Column("Path", Kind.Path, 500), new Column("Size", Kind.Size, 90));
        for (int i = 0; i < 10000; i++) wide.Add(null, @"C:\folder " + i + "\\" + new string('x', i % 200) + ".bin", (long)i * 1000);
        Export.Write(wide, outDir + @"\long.pdf");
        Check(File.Exists(outDir + @"\sample.pdf"), "exports written");
        Check(Throws<ArgumentException>(() => Export.Write(sample, outDir + @"\x.exe")), "unknown formats refused");

        // email, to a pretend server on this PC
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var mail = new Mail { Server = "127.0.0.1", Port = ((IPEndPoint)l.LocalEndpoint).Port, From = "me@example.com" };
        mail.Save();
        Task<string> got = FakeMailServer(l);
        var plan = new Schedule { Name = "Atlas self-test", Folder = tree, SaveTo = outDir + @"\scheduled", EmailTo = Mail.CheckAddresses("a@example.com; b@example.com"), Reports = { "Largest files", "File types" }, SnapshotsToKeep = 2 };
        Check(plan.Problem() == null, "schedule is complete");
        string result = plan.Run(new Scanner(), CancellationToken.None);
        Check(got.Wait(5000) && got.Result.Contains("RCPT TO:<a@example.com>") && got.Result.Contains("RCPT TO:<b@example.com>") && got.Result.Split(new[] { "Content-Disposition: attachment" }, StringSplitOptions.None).Length == 3, "email reaches both people with both reports attached");
        Check(result.Contains("2 reports saved, snapshot saved, email sent") && plan.LastResult == result, "outcome recorded: " + result);
        Check(Directory.GetFiles(outDir + @"\scheduled", "*.xlsx").Length == 2, "scheduled reports saved");
        plan.EmailTo = "";
        plan.Run(new Scanner(), CancellationToken.None); Thread.Sleep(1100); plan.Run(new Scanner(), CancellationToken.None);
        var left = Snapshot.List(out damaged);
        Check(left.Count(s => s.Origin == plan.Id) == 2 && left.Any(s => s.File == first.File), "only this schedule's oldest snapshots are cleared");
        mail.SetPassword("secret words"); mail.Save();
        Check(!File.ReadAllText(Storage.Moved + @"\mail.xml").Contains("secret words") && Mail.Load().Secret != "", "password isn't stored readably");
        Check(Throws<FormatException>(() => Mail.CheckAddresses("not an address")), "bad addresses refused");
        plan.Folder = tree + @"\gone";
        Check(Throws<DirectoryNotFoundException>(() => plan.Run(new Scanner(), CancellationToken.None)) && plan.LastResult.Contains("Failed"), "failures are recorded");
        plan.Folder = tree;

        // the real Task Scheduler running the real program
        Schedule.Program = Path.GetFullPath(args[1]);
        try
        {
            foreach (Repeat r in new[] { Repeat.Daily, Repeat.Weekly, Repeat.Monthly })
            {
                plan.Repeat = r; plan.Weekday = 3; plan.Monthday = 15; plan.Hour = 3; plan.Minute = 30;
                plan.Save();
                DateTime n = plan.Next().Value;
                Check(n > DateTime.Now && n.Hour == 3 && n.Minute == 30 && (r != Repeat.Weekly || n.DayOfWeek == DayOfWeek.Wednesday) && (r != Repeat.Monthly || n.Day == 15) && (r != Repeat.Daily || n < DateTime.Now.AddDays(1).AddMinutes(1)), plan.When + ": next is " + n);
            }
            Check(Schedule.List().Count == 1 && Schedule.List()[0].Name == plan.Name && Schedule.List()[0].Reports.Count == 2, "schedule loads back");
            plan.SaveTo = outDir + @"\by Windows";
            plan.Save();
            string was = plan.LastResult;
            File.Delete(Storage.Schedules + "\\" + plan.Id + ".result.txt");
            was = plan.LastResult;
            dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
            service.Connect();
            service.GetFolder("\\Folder Atlas").GetTask(plan.Id).Run(null);
            for (int i = 0; i < 60 && plan.LastResult == was; i++) Thread.Sleep(500);
            Check(plan.LastResult.Contains("2 reports saved") && Directory.GetFiles(plan.SaveTo).Length == 2, "Windows ran the program by itself: " + plan.LastResult);
        }
        finally { plan.Remove(); }
        Check(plan.Next() == null && Schedule.List().Count == 0, "task removed again");

        // network
        Check(Network.Ask("localhost", CancellationToken.None).Rows.Count > 0, "this PC answers when asked for its shares");
        Check(Charts(), "charts group small items without losing size");

        Console.WriteLine(failed == 0 ? "ALL PASSED" : failed + " FAILED");
        return failed;
    }

    static bool Charts()
    {
        var parent = new Node { Name = "p", IsFolder = true };
        var many = Enumerable.Range(1, 500).Select(i => new Node { Name = "n" + i, Size = 100000 / i, Files = 1, Parent = parent }).ToList();
        foreach (int most in new[] { 2, 12, 600 })
            foreach (double share in new[] { 0, 0.02, 0.9 })
            {
                var top = ChartView.Top(many, most, share);
                if (top.Count > most || top.Sum(n => n.Size) != many.Sum(n => n.Size) || top.Sum(n => n.Files) != 500) return false;
            }
        return TrendView.Step(3L << 30) == 1L << 30 && ChartView.Top(new List<Node>(), 5, 0).Count == 0;
    }
}
