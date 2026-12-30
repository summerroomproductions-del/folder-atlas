using System;
using System.Collections.Generic;
using System.DirectoryServices;
using System.DirectoryServices.ActiveDirectory;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace FolderAtlas
{
    /// <summary>Finds computers, storage boxes and the folders they share. Uses the same lists File Explorer does; it doesn't probe addresses.</summary>
    public static class Network
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ShareInfo { public string Name; public uint Type; public string Remark; }

        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
        static extern int NetShareEnum(string server, int level, out IntPtr buffer, int most, out int read, out int total, IntPtr resume);
        [DllImport("netapi32.dll")]
        static extern int NetApiBufferFree(IntPtr buffer);

        public static Report Find(CancellationToken cancel)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            names.Add(Environment.MachineName);
            // Windows itself can take half a minute to list the network.
            foreach (string n in Wait(new[] { Nearby(), InDomain() }, 45000, cancel).SelectMany(l => l)) names.Add(n);

            Report r = Blank("Network shares");
            foreach (DriveInfo d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Network)) r.Add(d.Name, d.Name, "This PC", "Connected network drive");
            var asked = names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).Select(n => new KeyValuePair<string, Task<List<string[]>>>(n, Task.Run(() => Shares(n)))).ToList();
            Wait(asked.Select(a => a.Value).ToArray(), 20000, cancel);
            foreach (var a in asked) Fill(r, a.Key, a.Value);
            r.Note = Format.Count(names.Count, "computer or device", "computers and devices") + " found, " + Format.Count(r.Rows.Count(x => x.Path != null), "shared folder", "shared folders");
            return r;
        }

        /// <summary>The shares of one named server, for computers that don't announce themselves.</summary>
        public static Report Ask(string server, CancellationToken cancel)
        {
            server = server.Trim().TrimStart('\\').Split('\\')[0];
            if (server == "") throw new ArgumentException("Type a computer's name first.");
            Report r = Blank("Shares on " + server);
            var asked = Task.Run(() => Shares(server));
            Wait(new[] { asked }, 30000, cancel);
            Fill(r, server, asked);
            r.Note = Format.Count(r.Rows.Count(x => x.Path != null), "shared folder", "shared folders") + " on " + server;
            return r;
        }

        static Report Blank(string title)
        {
            return new Report(title, "Network", new Column("Shared folder", Kind.Path, 380), new Column("Computer", Kind.Text, 200), new Column("About", Kind.Text, 420));
        }

        static void Fill(Report r, string server, Task<List<string[]>> asked)
        {
            if (asked.Status != TaskStatus.RanToCompletion)
            {
                r.Add(null, "", server, asked.IsFaulted ? asked.Exception.InnerException.Message : "Didn't answer in time");
                return;
            }
            foreach (string[] s in asked.Result) r.Add(@"\\" + server + "\\" + s[0], @"\\" + server + "\\" + s[0], server, s[1]);
            if (asked.Result.Count == 0) r.Add(null, "", server, "No shared folders");
        }

        // Windows can't cancel a network question, so one that takes too long is left behind and ignored.
        static List<T> Wait<T>(Task<T>[] tasks, int most, CancellationToken cancel)
        {
            if (tasks.Length > 0) try { Task.WaitAll(tasks, most, cancel); } catch (AggregateException) { }
            return tasks.Where(t => t.Status == TaskStatus.RanToCompletion).Select(t => t.Result).ToList();
        }

        /// <summary>The computers shown under Network in File Explorer.</summary>
        static Task<List<string>> Nearby()
        {
            var done = new TaskCompletionSource<List<string>>();
            var t = new Thread(delegate()
            {
                try
                {
                    var found = new List<string>();
                    dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                    foreach (dynamic item in shell.NameSpace(0x12).Items())
                    {
                        string path = item.Path;
                        if (path.StartsWith(@"\\")) found.Add(path.TrimStart('\\').Split('\\')[0]);
                    }
                    done.SetResult(found);
                }
                catch (Exception e) { done.SetException(e); }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            return done.Task;
        }

        /// <summary>Servers listed in the company domain, if this PC belongs to one.</summary>
        static Task<List<string>> InDomain()
        {
            return Task.Run(delegate
            {
                var found = new List<string>();
                try
                {
                    using (Domain domain = Domain.GetComputerDomain())
                    using (DirectoryEntry top = domain.GetDirectoryEntry())
                    using (var search = new DirectorySearcher(top, "(&(objectCategory=computer)(operatingSystem=*Server*))", new[] { "name" }) { PageSize = 500 })
                    using (SearchResultCollection all = search.FindAll())
                        foreach (SearchResult s in all) found.Add((string)s.Properties["name"][0]);
                }
                catch (ActiveDirectoryObjectNotFoundException) { } // not in a domain
                return found;
            });
        }

        static List<string[]> Shares(string server)
        {
            IntPtr buffer;
            int read, total, code = NetShareEnum(@"\\" + server, 1, out buffer, -1, out read, out total, IntPtr.Zero);
            if (code != 0) throw new IOException(code == 5 ? "Needs you to sign in. Open it once in File Explorer first." : new System.ComponentModel.Win32Exception(code).Message);
            try
            {
                var found = new List<string[]>();
                for (int i = 0; i < read; i++)
                {
                    var s = (ShareInfo)Marshal.PtrToStructure(buffer + i * Marshal.SizeOf(typeof(ShareInfo)), typeof(ShareInfo));
                    if (s.Type == 0) found.Add(new[] { s.Name, s.Remark ?? "" }); // folders only: no printers or hidden system shares
                }
                return found;
            }
            finally { NetApiBufferFree(buffer); }
        }
    }
}
