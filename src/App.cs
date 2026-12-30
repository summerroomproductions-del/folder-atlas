using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Threading;

[assembly: AssemblyTitle("Folder Atlas – Visual Disk Space Analyzer")]
[assembly: AssemblyProduct("Folder Atlas")]
[assembly: AssemblyVersion("2.0.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace FolderAtlas
{
    public sealed class FolderRow
    {
        public Node Node { get; set; }
        public double Share { get; set; }
        public string Name { get { return Node.Name; } }
        public string SizeText { get { return Node.OnlineOnly ? "online only" : Format.Size(Node.Size); } }
        public string ShareText { get { return Share > 0 && Share < 0.1 ? "<0.1%" : Share.ToString("0.0") + "%"; } }
        public FontWeight Weight { get { return Node.IsFolder ? FontWeights.SemiBold : FontWeights.Normal; } }
        public override string ToString() { return Name + ", " + SizeText + ", " + ShareText; }
    }

    public sealed class DuplicateRow
    {
        public string Text { get; set; }
        public string Path { get; set; }
        public FontWeight Weight { get { return Path == null ? FontWeights.SemiBold : FontWeights.Normal; } }
        public Thickness Margin { get { return Path == null ? new Thickness(4, 8, 4, 1) : new Thickness(22, 1, 4, 1); } }
        public override string ToString() { return Text; }
    }

    public sealed partial class App
    {
        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length > 1 && args[0] == "--run")
            {
                if (args.Length > 2) Storage.Moved = args[2];
                return RunSchedule(args[1]);
            }
            var ui = new App();
            if (args.Length > 0) { ui.path.Text = args[0].Trim('"'); ui.Window.Loaded += delegate { ui.ScanOrStop(); }; }
            return new Application().Run(ui.Window);
        }

        /// <summary>Windows Task Scheduler starts the program this way: no window, and the outcome is kept with the schedule.</summary>
        static int RunSchedule(string file)
        {
            try { Schedule.Load(file).Run(new Scanner(), CancellationToken.None); return 0; }
            catch (Exception) { return 1; } // already recorded; there is nobody to show a message to
        }

        public readonly Window Window;
        public readonly TreemapView Map = new TreemapView();
        public readonly ChartView Chart = new ChartView { Visibility = Visibility.Collapsed };
        readonly ComboBox path, minBox, view;
        readonly Button scan, up, find, theme;
        readonly TextBlock status, heading, empty, dupSummary;
        readonly ListView list, dups;
        readonly CheckBox free;
        readonly ProgressBar progress;
        readonly Border tip;
        readonly TextBlock tipText;
        Node root, current;
        string scanNote = "";
        DateTime taken;
        bool saved;                     // showing a snapshot, not a scan made just now
        long onlineBytes;
        int unreadable;
        CancellationTokenSource job;   // the scan, search or report in progress, if any
        Button jobButton;
        object jobLabel;
        Node picked;
        bool syncing, dark;
        bool? chosen = Theme.Choice();   // null = match Windows

        public bool Busy { get { return job != null; } }

        public App()
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("MainWindow.xaml"))
                Window = (Window)XamlReader.Load(s);
            path = Find<ComboBox>("PathBox"); minBox = Find<ComboBox>("MinBox"); view = Find<ComboBox>("ViewBox");
            scan = Find<Button>("ScanButton"); up = Find<Button>("UpButton"); find = Find<Button>("FindButton"); theme = Find<Button>("ThemeButton");
            status = Find<TextBlock>("Status"); heading = Find<TextBlock>("Heading"); empty = Find<TextBlock>("Empty"); dupSummary = Find<TextBlock>("DupSummary");
            list = Find<ListView>("FolderList"); dups = Find<ListView>("DupList");
            free = Find<CheckBox>("FreeBox"); progress = Find<ProgressBar>("Progress");

            var host = Find<Grid>("MapHost");
            host.Children.Insert(0, Map);
            host.Children.Insert(1, Chart);
            tipText = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 380 };
            tip = new Border
            {
                Child = tipText, BorderThickness = new Thickness(1),
                Padding = new Thickness(9, 6, 9, 6), IsHitTestVisible = false, Visibility = Visibility.Collapsed,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
            };
            tip.SetResourceReference(Border.BackgroundProperty, "Surface");
            tip.SetResourceReference(Border.BorderBrushProperty, "Line");
            host.Children.Add(tip);

            foreach (DriveInfo d in DriveInfo.GetDrives()) if (d.IsReady) path.Items.Add(d.Name);
            path.Text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            empty.Text = "Pick a folder or drive and press Scan.\nBigger blocks take up more space.";
            status.Text = "Ready. Folder Atlas only looks: it never changes or deletes files.";

            UseTheme(chosen ?? Theme.WindowsIsDark());
            theme.Click += delegate { chosen = !dark; Theme.Save(!dark); UseTheme(!dark); };
            Window.SourceInitialized += delegate { Theme.TitleBar(Window, dark); };
            Window.Activated += delegate { if (chosen == null && Theme.WindowsIsDark() != dark) UseTheme(!dark); };

            scan.Click += delegate { ScanOrStop(); };
            path.KeyDown += delegate(object o, KeyEventArgs e) { if (e.Key == Key.Enter && !Busy) ScanOrStop(); };
            Find<Button>("BrowseButton").Click += delegate { Browse(); };
            up.Click += delegate { GoUp(); };
            find.Click += delegate { FindOrStop(); };
            free.Click += delegate { Open(current); };
            foreach (ContentsView v in new ContentsView[] { Map, Chart }) { v.Hovered += ShowTip; v.Picked += Pick; v.Opened += OpenOrReveal; }
            view.SelectionChanged += delegate
            {
                Map.Visibility = view.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
                Chart.Visibility = view.SelectedIndex == 0 ? Visibility.Collapsed : Visibility.Visible;
                Chart.Pie = view.SelectedIndex == 2;
                tip.Visibility = Visibility.Collapsed;
            };
            list.MouseDoubleClick += delegate(object o, MouseButtonEventArgs e) { if (RowUnder<FolderRow>(e) != null) OpenOrReveal(RowUnder<FolderRow>(e).Node); };
            list.SelectionChanged += delegate { var r = list.SelectedItem as FolderRow; if (r != null && !syncing) { Mark(r.Node); Describe(r.Node); } };
            list.KeyDown += delegate(object o, KeyEventArgs e) { var r = list.SelectedItem as FolderRow; if (e.Key == Key.Enter && r != null) OpenOrReveal(r.Node); };
            dups.MouseDoubleClick += delegate(object o, MouseButtonEventArgs e) { var r = RowUnder<DuplicateRow>(e); if (r != null && r.Path != null) Reveal(r.Path); };
            Window.PreviewKeyDown += delegate(object o, KeyEventArgs e)
            {
                if (path.IsKeyboardFocusWithin || Keyboard.FocusedElement is TextBox || Keyboard.FocusedElement is PasswordBox) return;
                if (e.Key == Key.Back && Find<TabControl>("Tabs").SelectedIndex == 0) { GoUp(); e.Handled = true; }
                if (e.Key == Key.F5 && !Busy) { ScanOrStop(); e.Handled = true; }
            };
            Window.Closing += delegate { if (job != null) job.Cancel(); };

            Map.ContextMenu = Chart.ContextMenu = Menu(delegate { return picked == null || picked.Category == Category.Free ? null : picked.FullPath; });
            list.ContextMenu = Menu(delegate { var r = list.SelectedItem as FolderRow; return r == null ? null : r.Node.FullPath; });
            dups.ContextMenu = Menu(delegate { var r = dups.SelectedItem as DuplicateRow; return r == null ? null : r.Path; });
            SetUpPages();
            UpdateButtons();
        }

        public void UseTheme(bool useDark)
        {
            dark = useDark;
            Theme.Apply(Window, dark);
            theme.Content = dark ? "Light mode" : "Dark mode";
            var legend = Find<StackPanel>("Legend");
            legend.Children.Clear();
            foreach (Category c in new[] { Category.Media, Category.Programs, Category.Archives, Category.Other })
            {
                legend.Children.Add(new Border { Width = 11, Height = 11, Background = Palette.Fill(c), Margin = new Thickness(12, 0, 5, 0) });
                var text = new TextBlock { Text = Palette.Name(c), FontSize = 12 };
                text.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                legend.Children.Add(text);
            }
            Map.Redraw();
            Chart.Redraw();
            trend.InvalidateVisual();
        }

        T Find<T>(string name) where T : class { return (T)Window.FindName(name); }

        static T RowUnder<T>(MouseButtonEventArgs e) where T : class
        {
            var f = e.OriginalSource as FrameworkElement;
            return f == null ? null : f.DataContext as T;
        }

        ContextMenu Menu(Func<string> target)
        {
            var show = new MenuItem { Header = "Show in File Explorer" };
            var copy = new MenuItem { Header = "Copy path" };
            show.Click += delegate { if (target() != null) Reveal(target()); };
            copy.Click += delegate
            {
                try { if (target() != null) Clipboard.SetText(target()); }
                catch (System.Runtime.InteropServices.ExternalException) { status.Text = "Another program is using the clipboard. Try again."; }
            };
            var m = new ContextMenu { Resources = Window.Resources };
            m.Items.Add(show);
            m.Items.Add(copy);
            m.Opened += delegate { show.IsEnabled = copy.IsEnabled = target() != null; };
            return m;
        }

        void Browse()
        {
            using (var d = new System.Windows.Forms.FolderBrowserDialog { Description = "Choose a folder to map", ShowNewFolderButton = false, SelectedPath = Directory.Exists(path.Text) ? path.Text : "" })
                if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) { path.Text = d.SelectedPath; if (!Busy) ScanOrStop(); }
        }

        /// <summary>
        /// Runs slow work in the background while its button says Stop. Pressing the button again stops it.
        /// Returns true if the work finished; otherwise the status line says why not.
        /// </summary>
        async Task<bool> RunJob(Button button, Func<string> soFar, Action<CancellationToken> work)
        {
            if (Busy) { if (button == jobButton) job.Cancel(); return false; }
            job = new CancellationTokenSource();
            jobButton = button;
            jobLabel = button.Content;
            button.Content = "Stop";
            progress.Visibility = Visibility.Visible;
            progress.IsIndeterminate = true;
            UpdateButtons();
            status.Text = soFar();
            var timer = Every(delegate { status.Text = soFar(); });
            CancellationToken token = job.Token;
            string problem = null;
            try { await Task.Run(delegate { work(token); }); }
            catch (OperationCanceledException) { problem = "Stopped."; }
            catch (AggregateException e) { problem = "That didn't work: " + e.Flatten().InnerException.Message; }
            catch (Exception e) { problem = "That didn't work: " + e.Message; }
            timer.Stop();
            job.Dispose();
            job = null;
            button.Content = jobLabel;
            progress.IsIndeterminate = false;
            progress.Visibility = Visibility.Collapsed;
            UpdateButtons();
            status.Text = problem ?? scanNote;
            return problem == null;
        }

        /// <summary>Something quick that can still fail, such as saving a file.</summary>
        void Try(Action work)
        {
            try { work(); }
            catch (Exception e) { status.Text = "That didn't work: " + e.Message; }
        }

        public async void ScanOrStop()
        {
            string target = path.Text.Trim().Trim('"');
            if (target.Length == 2 && target[1] == ':') target += "\\";
            if (target.Length == 0) { status.Text = "Type or choose a folder first."; return; }

            var scanner = new Scanner();
            var watch = Stopwatch.StartNew();
            Node result = null;
            DateTime started = DateTime.Now;
            if (!await RunJob(scan, () => "Scanning…  " + Format.Count(scanner.Files, "file", "files") + ", " + Format.Size(scanner.Bytes) + " so far", cancel => result = scanner.Scan(target, cancel))) return;
            Load(result, started, false, scanner.OnlineBytes, scanner.Unreadable, "scanned in " + watch.Elapsed.TotalSeconds.ToString("0.0") + " s");
        }

        /// <summary>Shows a finished scan or an opened snapshot, and clears results that belonged to the last one.</summary>
        void Load(Node result, DateTime when, bool fromSnapshot, long online, int notRead, string how)
        {
            root = result;
            taken = when;
            saved = fromSnapshot;
            onlineBytes = online;
            unreadable = notRead;
            dups.ItemsSource = null;
            dupReport = null;
            dupSummary.Text = saved ? "This is a snapshot. Scan the folder again to compare its files." : "Checks file contents, so large folders can take a while.";
            ClearPages();
            scanNote = (saved ? "Snapshot from " + taken.ToString("g") + ":  " : "") + Format.Count(root.Files, "file", "files") + ", " + Format.Size(root.Size) + (how == "" ? "" : ", " + how)
                + (online > 0 ? "  ·  " + Format.Size(online) + " is online only and not counted" : "")
                + (notRead > 0 ? "  ·  " + Format.Count(notRead, "folder", "folders") + " couldn't be read" : "");
            free.Visibility = !saved && Path.GetPathRoot(root.Name) == root.Name && !root.Name.StartsWith("\\\\") ? Visibility.Visible : Visibility.Collapsed;
            Open(root);
            UpdateButtons();
        }

        public async void FindOrStop()
        {
            Node where = current;
            if (where == null) return;
            long min = long.Parse((string)((ComboBoxItem)minBox.SelectedItem).Tag);
            var finder = new DuplicateFinder();
            List<DuplicateGroup> groups = null;
            if (!Busy) { dups.ItemsSource = null; dupReport = null; dupSummary.Text = "Looking in " + where.FullPath; }
            else if (jobButton != find) return;
            bool finished = await RunJob(find, () => "Comparing files…  " + Format.Size(finder.BytesRead) + " read", cancel => groups = finder.Find(where, min, cancel));
            if (!finished) { if (!Busy) dupSummary.Text = "The search didn't finish."; return; }

            var rows = new List<DuplicateRow>();
            var report = new Report("Duplicate files", where.FullPath, new Column("File", Kind.Path, 560), new Column("Size", Kind.Size, 90), new Column("Set", Kind.Number, 60), new Column("Copies in set", Kind.Number, 90));
            long set = 0;
            foreach (DuplicateGroup g in groups)
            {
                set++;
                rows.Add(new DuplicateRow { Text = g.Paths.Count + " copies, " + Format.Size(g.Size) + " each  ·  " + Format.Size(g.Extra) + " extra" });
                foreach (string p in g.Paths)
                {
                    rows.Add(new DuplicateRow { Text = p, Path = p });
                    report.Add(p, p, g.Size, set, (long)g.Paths.Count);
                }
            }
            dups.ItemsSource = rows;
            dupSummary.Text = report.Note = groups.Count == 0
                ? "No duplicates of this size in " + where.FullPath
                : Format.Count(groups.Count, "set", "sets") + " of duplicates  ·  extra copies use " + Format.Size(groups.Sum(g => g.Extra));
            if (groups.Count > 0) dupReport = report;
            status.Text = "Finished comparing files in " + where.FullPath
                + (finder.Unreadable > 0 ? "  ·  " + Format.Count(finder.Unreadable, "file", "files") + " couldn't be read" : "");
            UpdateButtons();
        }

        static DispatcherTimer Every(Action tick)
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            t.Tick += delegate { tick(); };
            t.Start();
            return t;
        }

        public void Open(Node folder)
        {
            if (folder == null) return;
            current = folder;
            var nodes = new List<Node>(folder.Children);
            if (folder == root && free.Visibility == Visibility.Visible && free.IsChecked == true)
            {
                try { nodes.Add(new Node { Name = "Free space", Size = new DriveInfo(root.Name).AvailableFreeSpace, Category = Category.Free }); }
                catch (IOException) { }
                nodes = nodes.OrderByDescending(n => n.Size).ToList();
            }
            double total = nodes.Sum(n => (double)n.Size);
            heading.Text = folder.FullPath + "   " + Format.Size(folder.Size);
            heading.ToolTip = folder.FullPath;
            up.IsEnabled = folder.Parent != null;
            list.ItemsSource = nodes.Select(n => new FolderRow { Node = n, Share = total > 0 ? n.Size * 100 / total : 0 }).ToList();
            picked = null;
            Map.Show(nodes);
            Chart.Show(nodes);
            empty.Text = total > 0 ? "" : "Nothing in this folder takes up space on this PC.";
            tip.Visibility = Visibility.Collapsed;
            if (!Busy) status.Text = folder == root ? scanNote : Format.Count(folder.Files, "file", "files") + ", " + Format.Size(folder.Size) + " in " + folder.FullPath;
        }

        void GoUp()
        {
            if (current == null || current.Parent == null) return;
            Node from = current;
            Open(current.Parent);
            Pick(from);
        }

        void Pick(Node n)
        {
            Mark(n);
            Describe(n);
            // Highlight the row for whichever item in this folder contains the picked block.
            Node top = n;
            while (top.Parent != null && top.Parent != current) top = top.Parent;
            syncing = true;
            foreach (FolderRow r in list.Items) if (r.Node == top) { list.SelectedItem = r; list.ScrollIntoView(r); break; }
            syncing = false;
        }

        void Mark(Node n)
        {
            picked = n;
            Map.Select(n);
            Chart.Select(n);
        }

        void Describe(Node n)
        {
            if (!Busy) status.Text = (n.Category == Category.Free ? "Free space" : n.IsGroup ? n.Name + " in " + n.Parent.FullPath : n.FullPath) + "  ·  " + Format.Size(n.Size);
        }

        void OpenOrReveal(Node n)
        {
            if (n.IsFolder) Open(n);
            else if (n.IsGroup) { if (n.Parent != null) Open(n.Parent); }
            else if (n.Category != Category.Free) Reveal(n.FullPath);
        }

        void Reveal(string file)
        {
            try { Process.Start("explorer.exe", "/select,\"" + file + "\"").Dispose(); }
            catch (Exception e) { status.Text = "Couldn't open File Explorer: " + e.Message; }
        }

        public void ShowTip(Node n, Point p)
        {
            if (n == null) { tip.Visibility = Visibility.Collapsed; return; }
            tipText.Text = n.Name + "\n" + Format.Size(n.Size)
                + (n.IsFolder || n.IsGroup ? "  ·  " + Format.Count(n.Files, "file", "files") + "  ·  mostly " + Palette.Name(n.Category).ToLower() : n.Category == Category.Free ? "" : "  ·  " + Palette.Name(n.Category))
                + (n.Parent != null && n.Parent != current && view.SelectedIndex == 0 ? "\nin " + n.Parent.Name : "");
            tip.Visibility = Visibility.Visible;
            tip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double x = p.X + 16, y = p.Y + 18;
            if (x + tip.DesiredSize.Width > Map.ActualWidth) x = Math.Max(0, p.X - tip.DesiredSize.Width - 8);
            if (y + tip.DesiredSize.Height > Map.ActualHeight) y = Math.Max(0, p.Y - tip.DesiredSize.Height - 8);
            tip.Margin = new Thickness(x, y, 0, 0);
        }
    }
}
