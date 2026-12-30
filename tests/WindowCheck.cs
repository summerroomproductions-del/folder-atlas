using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FolderAtlas;

// Drives the real window off-screen and saves pictures of it.
// Usage: WindowCheck <folder for pictures> <folder to scan> <drive to scan, or -> [dark or light] [network]
static class WindowCheck
{
    [STAThread]
    static int Main(string[] a)
    {
        var ui = new App();
        Window w = ui.Window;
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -5000; w.Top = 0; w.ShowInTaskbar = false; w.ShowActivated = false;
        int code = 1;
        w.Loaded += async delegate
        {
            try { await Run(ui, a); code = 0; } catch (Exception e) { Console.WriteLine(e); }
            w.Close();
        };
        new Application().Run(w);
        return code;
    }

    // The newer tabs. FOLDER_ATLAS_DATA must point to a spare folder, so the person's own snapshots aren't touched.
    static async Task Pages(App ui, Func<string, FrameworkElement> find, Func<string> status, Action<string> snap, string[] a)
    {
        if (Storage.Moved == null) throw new Exception("Set FOLDER_ATLAS_DATA first.");
        var tabs = (TabControl)find("Tabs");
        Func<Task> settle = async () => { while (ui.Busy) await Task.Delay(30); await Task.Delay(250); };
        tabs.SelectedIndex = 0;
        var view = (ComboBox)find("ViewBox");
        view.SelectedIndex = 1; await settle();
        var p = new Point(ui.Chart.ActualWidth * .4, 45);
        ui.ShowTip(ui.Chart.At(p), p); snap("6-bars");
        ui.Chart.Select(ui.Chart.At(p));
        view.SelectedIndex = 2; await settle(); snap("7-pie");
        Console.WriteLine("pie slices " + ui.Chart.MarkCount + ", middle-right is " + ui.Chart.At(new Point(ui.Chart.ActualWidth / 2 + 25, ui.Chart.ActualHeight / 2)).Name);
        view.SelectedIndex = 0;

        tabs.SelectedIndex = 1;
        var box = (ComboBox)find("ReportBox");
        for (int i = 0; i < box.Items.Count; i++)
        {
            box.SelectedIndex = i;
            ui.ShowReport(); await settle();
            var t = (ListView)find("ReportTable");
            Console.WriteLine("report " + box.SelectedItem + ": " + t.Items.Count + " rows | " + ((TextBlock)find("ReportNote")).Text);
            if (i == 0)
            {
                var head = (GridViewColumnHeader)((GridView)t.View).Columns[0].Header;
                head.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, head));
                await settle(); snap("8-largest-by-name");
                Console.WriteLine("  sorted: " + t.Items.Cast<Row>().First()[0] + " ... " + t.Items.Cast<Row>().Last()[0]);
            }
            if (box.SelectedItem.ToString() == "File types") snap("9-types");
        }

        tabs.SelectedIndex = 2;
        ((TextBox)find("SearchName")).Text = "*.png; *.jpg"; ((TextBox)find("SearchMin")).Text = "10 KB";
        ui.RunSearch(); await settle(); snap("10-search");
        Console.WriteLine("search: " + ((TextBlock)find("SearchNote")).Text);
        ((TextBox)find("SearchMin")).Text = "lots"; ui.RunSearch(); await settle();
        Console.WriteLine("bad size: " + status());

        tabs.SelectedIndex = 4; await settle();
        ui.SaveSnapshot(); await settle();
        Console.WriteLine("snapshot: " + status());
        // Two older ones with a file missing and a bigger file, to draw a trend and a comparison.
        Node made = new Scanner().Scan(a[1], System.Threading.CancellationToken.None);
        made.Children = made.Children.Skip(1).ToArray(); made.Size = made.Children.Sum(c => c.Size);
        Snapshot.Save(made, DateTime.Now.AddDays(-30), 0, 0, "");
        made.Children = made.Children.Skip(1).ToArray(); made.Size = made.Children.Sum(c => c.Size);
        Snapshot.Save(made, DateTime.Now.AddDays(-50), 0, 0, "");
        ui.ListSnapshots(); await settle();
        ((ComboBox)find("CompareFrom")).SelectedIndex = 2;
        ui.Compare(); await settle(); snap("11-snapshots");
        Console.WriteLine("compare: " + ((TextBlock)find("CompareNote")).Text);

        tabs.SelectedIndex = 5; await settle();
        ui.SavePlan(); Console.WriteLine("blank schedule: " + status());
        // Add a schedule through the form, run it from the window, then remove it.
        Schedule.Program = System.IO.Path.GetFullPath("Folder Atlas.exe");
        ((TextBox)find("PlanName")).Text = "Window check"; ((TextBox)find("PlanFolder")).Text = a[1];
        ((TextBox)find("PlanSaveTo")).Text = Path.Combine(Storage.Moved, "reports");
        ((ComboBox)find("PlanRepeat")).SelectedIndex = 2; ((ComboBox)find("PlanDay")).SelectedIndex = 4;
        try
        {
            ui.SavePlan(); Console.WriteLine("saved: " + status());
            ui.RunPlan(); await settle(); Console.WriteLine("ran: " + status());
            snap("12-schedule");
        }
        finally { ui.Ask = q => true; ui.RemovePlan(); }
        Console.WriteLine("removed: " + status() + " " + ((ListView)find("PlanList")).Items.Count + " left");
        ((ScrollViewer)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(VisualTreeHelper.GetParent((FrameworkElement)find("PlanTitle")))))).ScrollToEnd();
        await settle(); snap("13-email");

        tabs.SelectedIndex = 6;
        ((TextBox)find("NetServer")).Text = "localhost";
        ui.FindShares((Button)find("NetAsk"), "localhost"); await settle(); snap("14-network");
        Console.WriteLine("network: " + ((TextBlock)find("NetNote")).Text + " | " + status());
        if (a.Length > 4)
        {
            ui.FindShares((Button)find("NetFind"), null); await settle(); snap("14-network");
            Console.WriteLine("whole network: " + ((TextBlock)find("NetNote")).Text);
        }

        tabs.SelectedIndex = 4; await settle();
        ui.OpenSnapshot(); await settle(); snap("15-opened-snapshot");
        Console.WriteLine("opened: " + status() + " | duplicates allowed " + ((Button)find("FindButton")).IsEnabled);
    }

    static bool IsDark(string[] a) { return a.Length > 3 && a[3] == "dark"; }

    static async Task Run(App ui, string[] a)
    {
        Func<string, FrameworkElement> find = n => (FrameworkElement)ui.Window.FindName(n);
        Func<string> status = () => ((TextBlock)find("Status")).Text;
        Action<string> snap = name =>
        {
            ui.Window.UpdateLayout();
            var root = (FrameworkElement)ui.Window.Content;
            var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            var back = new DrawingVisual();
            using (var dc = back.RenderOpen()) dc.DrawRectangle(ui.Window.Background, null, new Rect(root.RenderSize));
            bmp.Render(back); bmp.Render(root);
            if (IsDark(a)) name += "-dark";
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var f = File.Create(Path.Combine(a[0], name + ".png"))) enc.Save(f);
        };
        ui.UseTheme(!IsDark(a)); ui.UseTheme(IsDark(a)); // switch once, so a stale colour would show
        await Task.Delay(300); snap("1-start");

        ((ComboBox)find("PathBox")).Text = a[1];
        ui.ScanOrStop(); while (ui.Busy) await Task.Delay(50);
        await Task.Delay(300);
        Console.WriteLine("scan: " + status() + " | tiles " + ui.Map.TileCount);
        var p = new Point(ui.Map.ActualWidth * .3, ui.Map.ActualHeight * .4);
        ui.ShowTip(ui.Map.At(p), p);
        ((ListView)find("FolderList")).SelectedIndex = 1;
        await Task.Delay(100); snap("2-map");
        var menu = ui.Map.ContextMenu; menu.PlacementTarget = ui.Map; menu.IsOpen = true; await Task.Delay(200);
        Console.WriteLine("menu background: " + ((Border)VisualTreeHelper.GetChild(menu, 0)).Background + ", items " + menu.Items.Count); menu.IsOpen = false;
        var first = ((ListView)find("FolderList")).Items.Cast<FolderRow>().First(r => r.Node.IsFolder);
        Node top = first.Node.Parent;
        ui.Open(first.Node); await Task.Delay(100); snap("3-inside");
        Console.WriteLine("inside: " + status());

        ui.Open(top);
        ((TabControl)find("Tabs")).SelectedIndex = 1;
        ui.FindOrStop(); while (ui.Busy) await Task.Delay(50);
        await Task.Delay(200);
        Console.WriteLine("duplicates: " + ((TextBlock)find("DupSummary")).Text + " | " + status());
        snap("4-duplicates");

        await Pages(ui, find, status, snap, a);
        if (a[2] == "-") return;
        ((TabControl)find("Tabs")).SelectedIndex = 0;
        ((ComboBox)find("PathBox")).Text = a[2];
        ui.ScanOrStop();
        var limit = Task.Delay(45000);
        while (ui.Busy && !limit.IsCompleted) await Task.Delay(100);
        if (ui.Busy) { Console.WriteLine("drive still going at 45 s: " + status()); ui.ScanOrStop(); while (ui.Busy) await Task.Delay(50); }
        Console.WriteLine("drive: " + status() + " | tiles " + ui.Map.TileCount + " | memory " + Format.Size(Environment.WorkingSet));
        ((CheckBox)find("FreeBox")).IsChecked = true;
        if (ui.Map.TileCount > 0) ui.Open(((ListView)find("FolderList")).Items.Cast<FolderRow>().First(r => r.Node.Parent != null).Node.Parent);
        await Task.Delay(300); snap("5-drive");
    }
}
