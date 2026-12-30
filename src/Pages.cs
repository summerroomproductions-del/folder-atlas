using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace FolderAtlas
{
    /// <summary>Shows a report in a list. Click a heading to sort.</summary>
    public sealed class Table
    {
        sealed class ByColumn : IComparer
        {
            public int Column;
            public bool Down;
            public int Compare(object a, object b)
            {
                object x = ((Row)a).Cells[Column], y = ((Row)b).Cells[Column];
                if (x == null || y == null) return (x == null ? 1 : 0) - (y == null ? 1 : 0); // blanks always last
                int c = x is string ? string.Compare((string)x, (string)y, StringComparison.CurrentCultureIgnoreCase) : ((IComparable)x).CompareTo(y);
                return Down ? -c : c;
            }
        }

        public readonly ListView List;
        public Report Report { get; private set; }
        int sorted = -1;
        bool down;

        public Table(ListView list, Action<string> open)
        {
            List = list;
            list.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler(delegate(object o, RoutedEventArgs e)
            {
                var h = e.OriginalSource as GridViewColumnHeader;
                if (h != null && h.Column != null) Sort((int)h.Tag);
            }));
            list.MouseDoubleClick += delegate(object o, MouseButtonEventArgs e)
            {
                var f = e.OriginalSource as FrameworkElement;
                var r = f == null ? null : f.DataContext as Row;
                if (r != null && r.Path != null) open(r.Path);
            };
            list.KeyDown += delegate(object o, KeyEventArgs e) { if (e.Key == Key.Enter && SelectedPath != null) open(SelectedPath); };
        }

        public string SelectedPath { get { var r = List.SelectedItem as Row; return r == null ? null : r.Path; } }

        public void Show(Report r)
        {
            Report = r;
            sorted = -1;
            if (r == null) { List.ItemsSource = null; List.View = null; return; }
            var view = new GridView { AllowsColumnReorder = false };
            for (int i = 0; i < r.Columns.Length; i++)
            {
                Column c = r.Columns[i];
                TextAlignment side = c.IsText ? TextAlignment.Left : TextAlignment.Right;
                var text = new FrameworkElementFactory(typeof(TextBlock));
                text.SetBinding(TextBlock.TextProperty, new Binding("[" + i + "]") { Mode = BindingMode.OneTime });
                text.SetValue(TextBlock.TextAlignmentProperty, side);
                text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
                text.SetValue(FrameworkElement.MarginProperty, new Thickness(1, 0, 1, 0));
                if (c.Kind == Kind.Path || c.Kind == Kind.Text) text.SetBinding(FrameworkElement.ToolTipProperty, new Binding("[" + i + "]") { Mode = BindingMode.OneTime });
                var head = new GridViewColumnHeader { Content = c.Title, Tag = i, HorizontalContentAlignment = c.IsText ? HorizontalAlignment.Left : HorizontalAlignment.Right };
                view.Columns.Add(new GridViewColumn { Header = head, Width = c.Width, CellTemplate = new DataTemplate { VisualTree = text } });
            }
            List.View = view;
            List.ItemsSource = new ListCollectionView(r.Rows);
        }

        public void Sort(int column)
        {
            // Numbers and dates start with the biggest; names start with A.
            down = column == sorted ? !down : !(Report.Columns[column].Kind == Kind.Text || Report.Columns[column].Kind == Kind.Path);
            sorted = column;
            ((ListCollectionView)List.ItemsSource).CustomSort = new ByColumn { Column = column, Down = down };
            var view = (GridView)List.View;
            for (int i = 0; i < view.Columns.Count; i++)
                ((GridViewColumnHeader)view.Columns[i].Header).Content = Report.Columns[i].Title + (i == column ? (down ? "  ↓" : "  ↑") : "");
        }
    }

    // The Reports, Search, Snapshots, Schedule and Network tabs.
    public sealed partial class App
    {
        sealed class Age { public string Text; public Action<Search> Set; public override string ToString() { return Text; } }

        readonly TrendView trend = new TrendView();
        Table reportTable, searchTable, compareTable, netTable;
        Report dupReport, trendReport;
        List<Snapshot> snapshots = new List<Snapshot>();
        Schedule plan = new Schedule();      // the one in the form
        bool filling;

        /// <summary>For the checks, which can't answer a message box.</summary>
        public Func<string, bool> Ask;

        void SetUpPages()
        {
            Ask = q => MessageBox.Show(Window, q, "Folder Atlas", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;

            reportTable = NewTable("ReportTable", Reveal);
            searchTable = NewTable("SearchTable", Reveal);
            compareTable = NewTable("CompareTable", Reveal);
            netTable = NewTable("NetTable", p => { path.Text = p; Find<TabControl>("Tabs").SelectedIndex = 0; if (!Busy) ScanOrStop(); });

            Find<ComboBox>("ReportBox").ItemsSource = Reports.All;
            Find<ComboBox>("ReportBox").SelectedIndex = 0;
            On("ReportButton", ShowReport);
            On("ReportExport", () => Export(reportTable.Report));
            On("SearchExport", () => Export(searchTable.Report));
            On("DupExport", () => Export(dupReport));
            On("TrendExport", () => Export(trendReport));
            On("CompareExport", () => Export(compareTable.Report));

            SetUpSearch();
            SetUpSnapshots();
            SetUpSchedule();
            On("NetFind", () => FindShares(Find<Button>("NetFind"), null));
            On("NetAsk", () => FindShares(Find<Button>("NetAsk"), Find<TextBox>("NetServer").Text));
            Enter("NetServer", () => FindShares(Find<Button>("NetAsk"), Find<TextBox>("NetServer").Text));
        }

        Table NewTable(string name, Action<string> open)
        {
            var t = new Table(Find<ListView>(name), open);
            t.List.ContextMenu = Menu(() => t.SelectedPath);
            return t;
        }

        void On(string button, Action click) { Find<Button>(button).Click += delegate { Try(click); }; }
        void Enter(string box, Action go) { Find<TextBox>(box).KeyDown += delegate(object o, KeyEventArgs e) { if (e.Key == Key.Enter && !Busy) Try(go); }; }

        void ClearPages()
        {
            reportTable.Show(null);
            searchTable.Show(null);
            Find<TextBlock>("ReportNote").Text = "Covers the folder open on the Map tab.";
            Find<TextBlock>("SearchNote").Text = "Searches the folder open on the Map tab.";
            FillCompare();
        }

        void UpdateButtons()
        {
            bool idle = !Busy, scanned = idle && root != null;
            Action<string, bool> set = delegate(string name, bool on) { var b = Find<Button>(name); b.IsEnabled = on || Busy && b == jobButton; };
            set("ScanButton", idle); set("BrowseButton", idle);
            set("FindButton", scanned && !saved);
            set("ReportButton", scanned); set("SearchButton", scanned);
            set("SnapSave", scanned && !saved);
            bool snap = idle && Find<ListView>("SnapList").SelectedItem != null;
            set("SnapOpen", snap); set("SnapDelete", snap);
            set("CompareButton", idle && Find<ComboBox>("CompareFrom").SelectedItem != null && Find<ComboBox>("CompareTo").SelectedItem != null);
            bool planned = idle && Find<ListView>("PlanList").SelectedItem != null;
            set("PlanRun", planned); set("PlanRemove", planned); set("PlanSave", idle);
            set("MailTest", idle);
            set("NetFind", idle); set("NetAsk", idle);
            set("ReportExport", idle && reportTable.Report != null); set("SearchExport", idle && searchTable.Report != null);
            set("CompareExport", idle && compareTable.Report != null); set("DupExport", idle && dupReport != null); set("TrendExport", idle && trendReport != null);
        }

        Source Here() { return new Source { Folder = current, Taken = taken, Saved = saved }; }

        // ---- reports and exporting ----

        public async void ShowReport()
        {
            var type = (ReportType)Find<ComboBox>("ReportBox").SelectedItem;
            if (current == null && !Busy) return;
            Source s = Here();
            Report r = null;
            if (!await RunJob(Find<Button>("ReportButton"), () => "Making the report…" + (s.Done > 0 ? "  " + Format.Count(Interlocked.Read(ref s.Done), "file", "files") + " looked up" : ""), cancel => { s.Cancel = cancel; r = type.Make(s); })) return;
            reportTable.Show(r);
            Find<TextBlock>("ReportNote").Text = r.Note;
            status.Text = r.Title + " in " + r.Where;
            UpdateButtons();
        }

        void Export(Report r)
        {
            if (r == null) return;
            var d = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Export " + r.Title,
                FileName = FolderAtlas.Export.FileName(r.Title + " " + r.Made.ToString("yyyy-MM-dd")),
                Filter = string.Join("|", FolderAtlas.Export.Formats.Select((f, i) => FolderAtlas.Export.FormatNames[i] + "|*." + f)),
                AddExtension = true
            };
            if (d.ShowDialog(Window) == true) ExportTo(r, d.FileName);
        }

        public async void ExportTo(Report r, string file)
        {
            if (await RunJob(jobless, () => "Exporting…", cancel => FolderAtlas.Export.Write(r, file))) status.Text = "Saved " + file;
        }

        readonly Button jobless = new Button(); // for work that has no Stop button

        // ---- search ----

        void SetUpSearch()
        {
            var ages = new List<Age> { new Age { Text = "Any time", Set = s => { } } };
            Action<string, Func<DateTime, DateTime>> add = delegate(string text, Func<DateTime, DateTime> back)
            {
                ages.Add(new Age { Text = "In the past " + text, Set = s => s.After = back(DateTime.Now) });
            };
            add("day", d => d.AddDays(-1)); add("week", d => d.AddDays(-7)); add("month", d => d.AddMonths(-1)); add("year", d => d.AddYears(-1));
            foreach (int years in new[] { 1, 2, 5, 10 })
            {
                int y = years;
                ages.Add(new Age { Text = "Over " + Format.Count(y, "year", "years") + " ago", Set = s => s.Before = DateTime.Now.AddYears(-y) });
            }
            Find<ComboBox>("SearchAge").ItemsSource = ages;
            Find<ComboBox>("SearchAttribute").ItemsSource = new[] { "Any" }.Concat(Reports.Attributes.Select(a => a.Key)).ToList();
            On("SearchButton", RunSearch);
            foreach (string box in new[] { "SearchName", "SearchMin", "SearchMax", "SearchOwner" }) Enter(box, RunSearch);
            On("SearchClear", delegate
            {
                foreach (string box in new[] { "SearchName", "SearchMin", "SearchMax", "SearchOwner" }) Find<TextBox>(box).Text = "";
                foreach (string box in new[] { "SearchKind", "SearchAge", "SearchAttribute" }) Find<ComboBox>(box).SelectedIndex = 0;
            });
        }

        public async void RunSearch()
        {
            if (current == null) return;
            Source s = Here();
            Report r = null;
            Search q;
            try
            {
                q = new Search
                {
                    Name = Find<TextBox>("SearchName").Text, Owner = Find<TextBox>("SearchOwner").Text,
                    Smallest = Search.ParseSize(Find<TextBox>("SearchMin").Text), Largest = Search.ParseSize(Find<TextBox>("SearchMax").Text),
                    FilesToo = Find<ComboBox>("SearchKind").SelectedIndex != 1, FoldersToo = Find<ComboBox>("SearchKind").SelectedIndex != 0
                };
            }
            catch (FormatException e) { status.Text = e.Message; return; }
            ((Age)Find<ComboBox>("SearchAge").SelectedItem).Set(q);
            int a = Find<ComboBox>("SearchAttribute").SelectedIndex;
            if (a > 0) q.Attribute = Reports.Attributes[a - 1].Value;
            if (!await RunJob(Find<Button>("SearchButton"), () => "Searching…  " + Format.Count(Interlocked.Read(ref s.Done), "possible match", "possible matches"), cancel => { s.Cancel = cancel; r = q.Run(s); })) return;
            searchTable.Show(r);
            Find<TextBlock>("SearchNote").Text = r.Note;
            status.Text = "Searched " + r.Where;
            UpdateButtons();
        }

        // ---- snapshots ----

        void SetUpSnapshots()
        {
            Find<Grid>("TrendHost").Children.Insert(0, trend);
            var list = Find<ListView>("SnapList");
            list.SelectionChanged += delegate { ShowTrend(true); UpdateButtons(); };
            list.MouseDoubleClick += delegate(object o, MouseButtonEventArgs e) { if (RowUnder<Snapshot>(e) != null && !Busy) OpenSnapshot(); };
            Find<ComboBox>("TrendFolder").SelectionChanged += delegate { if (!filling) ShowTrend(false); };
            foreach (string box in new[] { "CompareFrom", "CompareTo" }) Find<ComboBox>(box).SelectionChanged += delegate { if (!filling) UpdateButtons(); };
            On("SnapSave", SaveSnapshot);
            On("SnapOpen", OpenSnapshot);
            On("SnapDelete", DeleteSnapshot);
            On("CompareButton", Compare);
            Find<TabControl>("Tabs").SelectionChanged += delegate(object o, SelectionChangedEventArgs e)
            {
                // Scheduled runs happen outside this window, so look again whenever these tabs are opened.
                if (!(e.OriginalSource is TabControl) || Busy) return;
                var tab = (string)((TabItem)Find<TabControl>("Tabs").SelectedItem).Header;
                if (tab == "Snapshots") Try(ListSnapshots);
                if (tab == "Schedule") Try(() => ListPlans(plan.Id));
            };
            Try(ListSnapshots);
        }

        public void ListSnapshots()
        {
            var list = Find<ListView>("SnapList");
            var was = list.SelectedItem as Snapshot;
            int damaged;
            snapshots = Snapshot.List(out damaged);
            list.ItemsSource = snapshots;
            list.SelectedItem = (was == null ? null : snapshots.FirstOrDefault(s => s.File == was.File)) ?? snapshots.FirstOrDefault();
            if (damaged > 0) status.Text = Format.Count(damaged, "snapshot", "snapshots") + " couldn't be read.";
            if (snapshots.Count == 0) ShowTrend(true);
            FillCompare();
        }

        public async void SaveSnapshot()
        {
            Node what = root;
            if (what == null) return;
            Snapshot s = null;
            if (!await RunJob(jobless, () => "Saving the snapshot…", cancel => s = Snapshot.Save(what, taken, onlineBytes, unreadable, ""))) return;
            ListSnapshots();
            Find<ListView>("SnapList").SelectedItem = snapshots.FirstOrDefault(x => x.File == s.File);
            status.Text = "Snapshot saved. It uses " + Format.Size(new FileInfo(s.File).Length) + ".";
        }

        public async void OpenSnapshot()
        {
            var s = (Snapshot)Find<ListView>("SnapList").SelectedItem;
            Node result = null;
            if (!await RunJob(Find<Button>("SnapOpen"), () => "Opening the snapshot…", cancel => result = s.Load(cancel))) return;
            Load(result, s.Taken, true, s.OnlineBytes, s.Unreadable, "");
            Find<TabControl>("Tabs").SelectedIndex = 0;
        }

        void DeleteSnapshot()
        {
            var s = (Snapshot)Find<ListView>("SnapList").SelectedItem;
            if (!Ask("Delete the snapshot of " + s.Root + " from " + s.When + "?\n\nThis can't be undone. The files it lists aren't affected.")) return;
            File.Delete(s.File);
            ListSnapshots();
            status.Text = "Snapshot deleted.";
        }

        const string Whole = "Everything";

        void ShowTrend(bool newRoot)
        {
            var s = Find<ListView>("SnapList").SelectedItem as Snapshot;
            var box = Find<ComboBox>("TrendFolder");
            var note = Find<TextBlock>("TrendEmpty");
            trendReport = null;
            trend.Show(new TrendView.Point[0]);
            if (s == null) { box.ItemsSource = null; note.Text = "Snapshots you save appear here. Two or more of the same folder show a trend."; UpdateButtons(); return; }
            try
            {
                var same = snapshots.Where(x => string.Equals(x.Root, s.Root, StringComparison.OrdinalIgnoreCase)).OrderBy(x => x.Taken).ToList();
                if (newRoot)
                {
                    filling = true;
                    string was = box.SelectedItem as string;
                    var names = new[] { Whole }.Concat(s.Totals().Where(kv => kv.Key != "").OrderByDescending(kv => kv.Value.Size).Take(500).Select(kv => kv.Key)).ToList();
                    box.ItemsSource = names;
                    box.SelectedItem = was != null && names.Contains(was) ? was : Whole;
                    filling = false;
                }
                string folder = (string)box.SelectedItem == Whole ? "" : (string)box.SelectedItem;
                var points = new List<TrendView.Point>();
                foreach (Snapshot x in same)
                {
                    Total t = new Total { Size = x.Size, Files = x.Files };
                    if (folder != "") x.Totals().TryGetValue(folder, out t); // a folder that wasn't there yet counts as nothing
                    points.Add(new TrendView.Point { When = x.Taken, Size = t.Size, Files = t.Files });
                }
                note.Text = "";
                trend.Show(points);
                trendReport = new Report("Trend", folder == "" ? s.Root : Paths.Join(s.Root, folder), new Column("Date", Kind.Date, 200), new Column("Size", Kind.Size, 110), new Column("Files", Kind.Number, 110), new Column("Change", Kind.Change, 120));
                for (int i = 0; i < points.Count; i++)
                    trendReport.Add(null, points[i].When, points[i].Size, (long)points[i].Files, i == 0 ? (object)null : points[i].Size - points[i - 1].Size);
                trendReport.Note = Format.Count(points.Count, "snapshot", "snapshots");
            }
            catch (IOException e) { note.Text = e.Message; }
            catch (InvalidDataException e) { note.Text = e.Message; }
            finally { filling = false; UpdateButtons(); }
        }

        sealed class ThisScan { public override string ToString() { return "The scan on the Map tab"; } }

        void FillCompare()
        {
            filling = true;
            var from = Find<ComboBox>("CompareFrom");
            var to = Find<ComboBox>("CompareTo");
            var wasFrom = from.SelectedItem as Snapshot;
            var wasTo = to.SelectedItem as Snapshot;
            var later = new List<object>();
            if (root != null && !saved) later.Add(new ThisScan());
            later.AddRange(snapshots);
            from.ItemsSource = snapshots;
            to.ItemsSource = later;
            to.SelectedItem = (wasTo == null ? null : snapshots.FirstOrDefault(s => s.File == wasTo.File)) ?? later.FirstOrDefault();
            // Start with the scan just before the later one, of the same place.
            var end = to.SelectedItem as Snapshot;
            string place = end != null ? end.Root : root != null ? root.Name : "";
            from.SelectedItem = (wasFrom == null ? null : snapshots.FirstOrDefault(s => s.File == wasFrom.File))
                ?? snapshots.FirstOrDefault(s => string.Equals(s.Root, place, StringComparison.OrdinalIgnoreCase) && (end == null || s.Taken < end.Taken));
            filling = false;
            UpdateButtons();
        }

        public async void Compare()
        {
            var from = (Snapshot)Find<ComboBox>("CompareFrom").SelectedItem;
            object to = Find<ComboBox>("CompareTo").SelectedItem;
            var later = to as Snapshot;
            Node now = root;
            DateTime nowTaken = taken;
            bool folders = Find<ComboBox>("CompareKind").SelectedIndex == 0;
            Report r = null;
            if (!await RunJob(Find<Button>("CompareButton"), () => "Comparing…", delegate(CancellationToken cancel)
            {
                Node before = from.Load(cancel), after = later == null ? now : later.Load(cancel);
                r = Comparison.Run(before, from.Taken, after, later == null ? nowTaken : later.Taken, folders, cancel);
            })) return;
            compareTable.Show(r);
            Find<TextBlock>("CompareNote").Text = r.Note;
            status.Text = "Compared " + r.Where;
            UpdateButtons();
        }

        // ---- schedules and email ----

        void SetUpSchedule()
        {
            foreach (ReportType t in Reports.All) Find<WrapPanel>("PlanReports").Children.Add(new CheckBox { Content = t.Name, Width = 225, Margin = new Thickness(0, 3, 0, 3) });
            Find<ComboBox>("PlanType").ItemsSource = FolderAtlas.Export.FormatNames;
            var list = Find<ListView>("PlanList");
            list.SelectionChanged += delegate { if (!filling && list.SelectedItem != null) FillPlan((Schedule)list.SelectedItem, false); UpdateButtons(); };
            Find<ComboBox>("PlanRepeat").SelectionChanged += delegate { FillDays(0); };
            On("PlanNew", () => { list.SelectedItem = null; FillPlan(new Schedule(), true); });
            On("PlanSave", SavePlan);
            On("PlanRemove", RemovePlan);
            On("PlanRun", RunPlan);
            On("PlanFolderPick", () => Pick("PlanFolder", "Choose a folder to scan"));
            On("PlanSavePick", () => Pick("PlanSaveTo", "Choose where to save reports"));
            On("MailSave", () => { ReadMail().Save(); FillMail(); status.Text = "Email settings saved."; });
            On("MailTest", TestMail);
            FillPlan(plan, true);
            Try(FillMail);
        }

        void Pick(string box, string title)
        {
            var b = Find<TextBox>(box);
            using (var d = new System.Windows.Forms.FolderBrowserDialog { Description = title, SelectedPath = Directory.Exists(b.Text) ? b.Text : "" })
                if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) b.Text = d.SelectedPath;
        }

        void FillDays(int selected)
        {
            int repeat = Find<ComboBox>("PlanRepeat").SelectedIndex;
            Find<StackPanel>("PlanDayPanel").Visibility = repeat == 0 ? Visibility.Collapsed : Visibility.Visible;
            var box = Find<ComboBox>("PlanDay");
            box.ItemsSource = repeat == 1 ? Enumerable.Range(0, 7).Select(d => ((DayOfWeek)d).ToString()) : Enumerable.Range(1, 28).Select(d => "Day " + d);
            box.SelectedIndex = selected;
        }

        void FillPlan(Schedule s, bool isNew)
        {
            plan = s;
            Find<TextBlock>("PlanTitle").Text = isNew ? "New schedule" : "Edit \"" + s.Name + "\"";
            Find<TextBox>("PlanName").Text = s.Name;
            Find<TextBox>("PlanFolder").Text = s.Folder != "" ? s.Folder : root != null ? root.Name : "";
            Find<ComboBox>("PlanRepeat").SelectedIndex = (int)s.Repeat;
            FillDays(s.Repeat == Repeat.Monthly ? s.Monthday - 1 : s.Weekday);
            Find<TextBox>("PlanTime").Text = DateTime.Today.AddHours(s.Hour).AddMinutes(s.Minute).ToString("t");
            foreach (CheckBox c in Find<WrapPanel>("PlanReports").Children) c.IsChecked = isNew ? (string)c.Content == "Largest files" || (string)c.Content == "Largest folders" : s.Reports.Contains((string)c.Content);
            Find<ComboBox>("PlanType").SelectedIndex = Math.Max(0, Array.IndexOf(FolderAtlas.Export.Formats, s.Type));
            Find<TextBox>("PlanSaveTo").Text = isNew ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Folder Atlas reports") : s.SaveTo;
            Find<TextBox>("PlanEmail").Text = s.EmailTo;
            string keep = s.KeepSnapshot ? s.SnapshotsToKeep.ToString() : "-1";
            var box = Find<ComboBox>("PlanKeep");
            box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == keep) ?? box.Items[2];
        }

        Schedule ReadPlan()
        {
            DateTime time;
            if (!DateTime.TryParse(Find<TextBox>("PlanTime").Text, out time)) throw new FormatException("Type a time such as 9:00 or 21:30.");
            int keep = int.Parse((string)((ComboBoxItem)Find<ComboBox>("PlanKeep").SelectedItem).Tag), day = Find<ComboBox>("PlanDay").SelectedIndex;
            var s = new Schedule
            {
                Id = plan.Id, Name = Find<TextBox>("PlanName").Text.Trim(), Folder = Find<TextBox>("PlanFolder").Text.Trim().Trim('"'),
                Repeat = (Repeat)Find<ComboBox>("PlanRepeat").SelectedIndex, Hour = time.Hour, Minute = time.Minute,
                Reports = Find<WrapPanel>("PlanReports").Children.Cast<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Content).ToList(),
                Type = FolderAtlas.Export.Formats[Find<ComboBox>("PlanType").SelectedIndex], SaveTo = Find<TextBox>("PlanSaveTo").Text.Trim().Trim('"'),
                EmailTo = Mail.CheckAddresses(Find<TextBox>("PlanEmail").Text), KeepSnapshot = keep >= 0, SnapshotsToKeep = Math.Max(0, keep)
            };
            if (s.Folder.Length == 2 && s.Folder[1] == ':') s.Folder += "\\";
            if (s.Repeat == Repeat.Weekly) s.Weekday = day;
            if (s.Repeat == Repeat.Monthly) s.Monthday = day + 1;
            return s;
        }

        public void SavePlan()
        {
            Schedule s = ReadPlan();
            string problem = s.Problem();
            if (problem != null) { status.Text = problem; return; }
            s.Save();
            ListPlans(s.Id);
            DateTime? next = s.Next();
            status.Text = "Schedule saved." + (next == null ? "" : " It next runs " + next.Value.ToString("f") + ".");
        }

        void ListPlans(string select)
        {
            var list = Find<ListView>("PlanList");
            filling = true;
            list.ItemsSource = Schedule.List();
            list.SelectedItem = list.Items.Cast<Schedule>().FirstOrDefault(s => s.Id == select);
            filling = false;
            if (list.SelectedItem != null) { plan = (Schedule)list.SelectedItem; Find<TextBlock>("PlanTitle").Text = "Edit \"" + plan.Name + "\""; }
            UpdateButtons();
        }

        public void RemovePlan()
        {
            var s = (Schedule)Find<ListView>("PlanList").SelectedItem;
            if (!Ask("Remove the schedule \"" + s.Name + "\"?\n\nIt won't run again. Reports and snapshots it already saved are kept.")) return;
            s.Remove();
            ListPlans(null);
            FillPlan(new Schedule(), true);
            status.Text = "Schedule removed.";
        }

        public async void RunPlan()
        {
            var s = (Schedule)Find<ListView>("PlanList").SelectedItem;
            var scanner = new Scanner();
            string result = null;
            bool ok = await RunJob(Find<Button>("PlanRun"), () => "Running " + s.Name + "…  " + Format.Count(scanner.Files, "file", "files") + " scanned", cancel => result = s.Run(scanner, cancel));
            if (Busy) return;
            string problem = status.Text;
            ListPlans(s.Id);
            status.Text = ok ? result : problem;
        }

        void FillMail()
        {
            Mail m = Mail.Load();
            Find<TextBox>("MailServer").Text = m.Server;
            Find<TextBox>("MailPort").Text = m.Port.ToString();
            Find<TextBox>("MailFrom").Text = m.From;
            Find<TextBox>("MailUser").Text = m.User;
            Find<PasswordBox>("MailPassword").Password = "";
            Find<TextBlock>("MailPasswordTag").Text = m.Secret == "" ? "Password" : "Password (saved; type to replace it)";
        }

        Mail ReadMail()
        {
            Mail old = Mail.Load();
            int port;
            if (!int.TryParse(Find<TextBox>("MailPort").Text, out port) || port < 1 || port > 65535) throw new FormatException("The port should be a number, usually 587.");
            if (port == 465) throw new FormatException("Port 465 uses an older kind of connection that isn't supported. Most providers also offer 587.");
            string from = Mail.CheckAddresses(Find<TextBox>("MailFrom").Text);
            if (from.Contains(",")) throw new FormatException("Send from should be a single email address.");
            var m = new Mail { Server = Find<TextBox>("MailServer").Text.Trim(), Port = port, From = from, User = Find<TextBox>("MailUser").Text.Trim() };
            string password = Find<PasswordBox>("MailPassword").Password;
            if (password != "") m.SetPassword(password);
            else if (m.Server.Equals(old.Server, StringComparison.OrdinalIgnoreCase)) m.Secret = old.Secret; // never hand a saved password to a different server
            return m;
        }

        async void TestMail()
        {
            Mail m;
            try { m = ReadMail(); }
            catch (FormatException e) { status.Text = e.Message; return; }
            if (await RunJob(jobless, () => "Sending a test email…", cancel => m.Send(m.From, "Folder Atlas test", "Email from Folder Atlas is working.", new string[0])))
                status.Text = "Test email sent to " + m.From + ". Save the settings to keep them.";
        }

        // ---- network ----

        public async void FindShares(Button button, string server)
        {
            Report r = null;
            if (!await RunJob(button, () => "Looking on the network…  this can take a minute", cancel => r = server == null ? Network.Find(cancel) : Network.Ask(server, cancel))) return;
            netTable.Show(r);
            Find<TextBlock>("NetNote").Text = r.Note;
            status.Text = "Finished looking on the network.";
        }
    }
}
