using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace FolderAtlas
{
    /// <summary>Light and dark colours. Follows Windows until the person picks one.</summary>
    public static class Theme
    {
        static readonly string[,] Colours =
        {
            // name        light      dark
            { "Page",     "#F9F9F9", "#0B0B0B" },
            { "Surface",  "#FFFFFF", "#191919" },
            { "Ink",      "#191919", "#EFEFEF" },
            { "Muted",    "#666666", "#9C9C9C" },
            { "Line",     "#C2C2C2", "#474747" },
            { "Hair",     "#E7E7E7", "#303030" },
            { "Control",  "#FFFFFF", "#262626" },
            { "Hover",    "#EFEFEF", "#303030" },
            { "Selected", "#CCE3FD", "#1B3A5C" },
            { "Track",    "#EFEFEF", "#303030" },
            { "Bar",      "#8A8A8A", "#8A8A8A" },
            { "Accent",   "#257DE0", "#338CED" }
        };

        static readonly string Saved = Path.Combine(Storage.Settings, "theme.txt");

        /// <summary>True or false if the person chose; null to match Windows.</summary>
        public static bool? Choice()
        {
            try
            {
                string s = File.Exists(Saved) ? File.ReadAllText(Saved).Trim() : "";
                return s == "dark" ? true : s == "light" ? false : (bool?)null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        public static void Save(bool dark)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Saved));
                File.WriteAllText(Saved, dark ? "dark" : "light");
            }
            catch (IOException) { }                  // not being able to remember the choice is harmless
            catch (UnauthorizedAccessException) { }
        }

        public static bool WindowsIsDark()
        {
            object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
            return v is int && (int)v == 0;
        }

        public static void Apply(Window window, bool dark)
        {
            for (int i = 0; i < Colours.GetLength(0); i++)
                window.Resources[Colours[i, 0]] = Palette.Make(Colours[i, dark ? 2 : 1]);
            Palette.Use(dark);
            TitleBar(window, dark);
        }

        public static void TitleBar(Window window, bool dark)
        {
            IntPtr h = new WindowInteropHelper(window).Handle;
            int on = dark ? 1 : 0;
            if (h != IntPtr.Zero) DwmSetWindowAttribute(h, 20, ref on, 4); // ignored by older versions of Windows
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    }
}
