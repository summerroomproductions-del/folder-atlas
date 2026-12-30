using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Mail;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace FolderAtlas
{
    static class Stored
    {
        public static void Save<T>(string file, T value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string part = file + ".part";
            using (var s = File.Create(part)) new DataContractSerializer(typeof(T)).WriteObject(s, value);
            File.Delete(file);
            File.Move(part, file);
        }

        public static T Load<T>(string file)
        {
            using (var s = File.OpenRead(file)) return (T)new DataContractSerializer(typeof(T)).ReadObject(s);
        }
    }

    /// <summary>How to send email. The password is encrypted by Windows so only this Windows account can read it.</summary>
    [DataContract(Namespace = "")]
    public sealed class Mail
    {
        const long MostAttached = 15 * 1024 * 1024;
        [DataMember] public string Server = "", From = "", User = "", Secret = "";
        [DataMember] public int Port = 587;

        static string Saved { get { return Path.Combine(Storage.Settings, "mail.xml"); } }
        public static Mail Load() { return File.Exists(Saved) ? Stored.Load<Mail>(Saved) : new Mail(); }
        public void Save() { Stored.Save(Saved, this); }
        public bool Ready { get { return Server != "" && From != ""; } }

        public void SetPassword(string password)
        {
            Secret = password == "" ? "" : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(password), null, DataProtectionScope.CurrentUser));
        }

        public static string CheckAddresses(string to)
        {
            string list = string.Join(",", to.Split(',', ';').Select(a => a.Trim()).Where(a => a != ""));
            try { using (var m = new MailMessage()) if (list != "") m.To.Add(list); }
            catch (FormatException) { throw new FormatException("\"" + to + "\" isn't a list of email addresses."); }
            return list;
        }

        public void Send(string to, string subject, string body, IList<string> files)
        {
            if (!Ready) throw new InvalidOperationException("Email isn't set up yet. Fill in Email settings first.");
            using (var m = new MailMessage())
            using (var client = new SmtpClient(Server, Port))
            {
                m.From = new MailAddress(From, "Folder Atlas");
                m.To.Add(CheckAddresses(to));
                m.Subject = subject;
                if (files.Sum(f => new FileInfo(f).Length) <= MostAttached) foreach (string f in files) m.Attachments.Add(new Attachment(f));
                else body += "\r\n\r\nThe reports are too large to attach. They are saved in " + Path.GetDirectoryName(files[0]);
                m.Body = body;
                // Always encrypted, except to a mail server on this same PC.
                client.EnableSsl = !(Server == "localhost" || Server == "127.0.0.1");
                client.Timeout = 60000;
                if (Secret != "")
                    client.Credentials = new System.Net.NetworkCredential(User == "" ? From : User, Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(Secret), null, DataProtectionScope.CurrentUser)));
                try { client.Send(m); }
                catch (SmtpException e)
                {
                    throw new InvalidOperationException("The email wasn't sent: " + e.Message + (e.InnerException == null ? "" : " " + e.InnerException.Message), e);
                }
            }
        }
    }

    public enum Repeat { Daily, Weekly, Monthly }

    /// <summary>A scan that Windows Task Scheduler runs at set times, saving reports, a snapshot, or both.</summary>
    [DataContract(Namespace = "")]
    public sealed class Schedule
    {
        [DataMember] public string Id = Guid.NewGuid().ToString("N").Substring(0, 12);
        [DataMember] public string Name = "", Folder = "", SaveTo = "", EmailTo = "", Type = "xlsx";
        [DataMember] public Repeat Repeat = Repeat.Weekly;
        [DataMember] public int Weekday = 1, Monthday = 1, Hour = 9, Minute;   // Weekday: 0 is Sunday
        [DataMember] public List<string> Reports = new List<string>();
        [DataMember] public bool KeepSnapshot = true;
        [DataMember] public int SnapshotsToKeep = 90;                          // 0 keeps all of them

        string FileName { get { return Path.Combine(Storage.Schedules, Id + ".xml"); } }
        string ResultFile { get { return Path.Combine(Storage.Schedules, Id + ".result.txt"); } }
        public string Title { get { return Name; } }   // lists can only show properties
        public override string ToString() { return Name; }

        public string When
        {
            get
            {
                string at = " at " + DateTime.Today.AddHours(Hour).AddMinutes(Minute).ToString("t");
                return Repeat == Repeat.Daily ? "Every day" + at : Repeat == Repeat.Weekly ? "Every " + (DayOfWeek)Weekday + at : "Day " + Monthday + " of each month" + at;
            }
        }

        public string LastResult
        {
            get
            {
                try { return File.Exists(ResultFile) ? File.ReadAllText(ResultFile) : "Hasn't run yet"; }
                catch (IOException) { return "Running now"; }
            }
        }

        public static List<Schedule> List()
        {
            if (!Directory.Exists(Storage.Schedules)) return new List<Schedule>();
            return Directory.GetFiles(Storage.Schedules, "*.xml").Select(Stored.Load<Schedule>).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public static Schedule Load(string file) { return Stored.Load<Schedule>(file); }

        /// <summary>Explains what is missing, or returns null when the schedule can be used.</summary>
        public string Problem()
        {
            if (Name.Trim() == "") return "Give the schedule a name.";
            if (Folder.Trim() == "") return "Choose a folder or drive to scan.";
            if (Reports.Count == 0 && !KeepSnapshot) return "Choose at least one report, or keep a snapshot.";
            if (Reports.Count > 0 && SaveTo.Trim() == "") return "Choose where to save the reports.";
            if (Reports.Count > 0 && !Path.IsPathRooted(SaveTo)) return "Give the full path of the folder for reports.";
            if (EmailTo != "" && !Mail.Load().Ready) return "Fill in Email settings before asking for email.";
            return null;
        }

        // ---- Windows Task Scheduler ----

        const string TaskFolder = "\\Folder Atlas";
        public static string Program = Assembly.GetEntryAssembly().Location;

        static dynamic Tasks()
        {
            dynamic service = Activator.CreateInstance(System.Type.GetTypeFromProgID("Schedule.Service"));
            service.Connect();
            try { return service.GetFolder(TaskFolder); }
            catch (FileNotFoundException) { return service.GetFolder("\\").CreateFolder(TaskFolder.TrimStart('\\')); }
        }

        public void Save()
        {
            Stored.Save(FileName, this);
            dynamic folder = Tasks();
            dynamic service = Activator.CreateInstance(System.Type.GetTypeFromProgID("Schedule.Service"));
            service.Connect();
            dynamic task = service.NewTask(0);
            task.RegistrationInfo.Description = "Folder Atlas report: " + Name;
            task.Settings.StartWhenAvailable = true;            // catch up if the PC was off
            task.Settings.DisallowStartIfOnBatteries = false;
            task.Settings.StopIfGoingOnBatteries = false;
            task.Settings.ExecutionTimeLimit = "PT6H";
            dynamic trigger = task.Triggers.Create(Repeat == Repeat.Daily ? 2 : Repeat == Repeat.Weekly ? 3 : 4);
            DateTime start = DateTime.Today.AddHours(Hour).AddMinutes(Minute);
            if (start < DateTime.Now) start = start.AddDays(1);
            trigger.StartBoundary = start.ToString("s");
            if (Repeat == Repeat.Weekly) trigger.DaysOfWeek = (short)(1 << Weekday);
            if (Repeat == Repeat.Monthly) trigger.DaysOfMonth = 1 << (Monthday - 1);
            dynamic action = task.Actions.Create(0);
            action.Path = Program;
            action.Arguments = "--run \"" + FileName + "\"" + (Storage.Moved == null ? "" : " \"" + Storage.Moved + "\"");
            folder.RegisterTaskDefinition(Id, task, 6, null, null, 3); // create or replace; runs as this person, only while signed in
        }

        public DateTime? Next()
        {
            try
            {
                DateTime d = Tasks().GetTask(Id).NextRunTime;
                return d.Year < 2000 ? (DateTime?)null : d;
            }
            catch (FileNotFoundException) { return null; }
        }

        /// <summary>Stops future runs. Reports and snapshots already saved are left alone.</summary>
        public void Remove()
        {
            try { Tasks().DeleteTask(Id, 0); }
            catch (FileNotFoundException) { }
            File.Delete(FileName);
            File.Delete(ResultFile);
        }

        // ---- doing the work ----

        /// <summary>Runs now and records how it went. Returns the outcome in words; throws if it failed.</summary>
        public string Run(Scanner scanner, CancellationToken cancel)
        {
            string result;
            try
            {
                result = DateTime.Now.ToString("g") + ": " + Work(scanner, cancel);
                Record(result);
                return result;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                Record(DateTime.Now.ToString("g") + ": Failed. " + e.Message);
                throw;
            }
        }

        void Record(string text)
        {
            Directory.CreateDirectory(Storage.Schedules);
            File.WriteAllText(ResultFile, text);
        }

        string Work(Scanner scanner, CancellationToken cancel)
        {
            DateTime taken = DateTime.Now;
            Node root;
            try { root = scanner.Scan(Folder, cancel); }
            catch (IOException e)
            {
                if (EmailTo != "") Mail.Load().Send(EmailTo, "Folder Atlas: " + Name + " couldn't run", "The scan of " + Folder + " didn't work.\r\n\r\n" + e.Message, new string[0]);
                throw;
            }
            var files = new List<string>();
            if (Reports.Count > 0) Directory.CreateDirectory(SaveTo);
            foreach (ReportType type in FolderAtlas.Reports.All.Where(t => Reports.Contains(t.Name)))
            {
                Report r = type.Make(new Source { Folder = root, Taken = taken, Cancel = cancel });
                string file = Path.Combine(SaveTo, Export.FileName(Name + " - " + r.Title + " - " + taken.ToString("yyyy-MM-dd HHmm")) + "." + Type);
                Export.Write(r, file);
                files.Add(file);
            }
            string done = files.Count > 0 ? Format.Count(files.Count, "report", "reports") + " saved" : "Scan finished";
            if (KeepSnapshot)
            {
                Snapshot.Save(root, taken, scanner.OnlineBytes, scanner.Unreadable, Id);
                Trim();
                done += ", snapshot saved";
            }
            if (EmailTo != "")
            {
                string body = Name + "\r\n\r\n" + Folder + "\r\n" + Format.Size(root.Size) + " in " + Format.Count(root.Files, "file", "files") + ", scanned " + taken.ToString("g")
                    + (scanner.Unreadable > 0 ? "\r\n" + Format.Count(scanner.Unreadable, "folder", "folders") + " couldn't be read" : "")
                    + (files.Count > 0 ? "\r\n\r\nReports are saved in " + SaveTo : "");
                Mail.Load().Send(EmailTo, "Folder Atlas: " + Name + ", " + Format.Size(root.Size), body, files);
                done += ", email sent";
            }
            return done;
        }

        /// <summary>Removes this schedule's own oldest snapshots beyond the number to keep. Never touches anyone else's.</summary>
        void Trim()
        {
            if (SnapshotsToKeep <= 0) return;
            int damaged;
            foreach (Snapshot s in Snapshot.List(out damaged).Where(s => s.Origin == Id).Skip(SnapshotsToKeep)) File.Delete(s.File);
        }
    }
}
