// MouseLock - confine le curseur a l'ecran courant tant qu'une touche est maintenue.
// Compilation : voir build.bat (csc.exe du .NET Framework 4.x, deja present sur Windows 10/11)

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MouseLockApp
{
    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left, Top, Right, Bottom;
            public override string ToString()
            {
                return string.Format("{0},{1} {2}x{3}", Left, Top, Right - Left, Bottom - Top);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        public struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szDevice;
        }

        public const uint MONITOR_DEFAULTTONEAREST = 2;

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool ClipCursor(ref RECT lpRect);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool ClipCursor(IntPtr lpRect);

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        public static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool DestroyIcon(IntPtr hIcon);
    }

    internal class HoldKey
    {
        public string Id;
        public string Label;
        public int[] Vks;          // une des touches suffit
        public HoldKey(string id, string label, params int[] vks) { Id = id; Label = label; Vks = vks; }
        public bool IsDown()
        {
            for (int i = 0; i < Vks.Length; i++)
                if ((Native.GetAsyncKeyState(Vks[i]) & 0x8000) != 0) return true;
            return false;
        }
    }

    internal class Settings
    {
        public bool Enabled = true;
        public string KeyId = "alt";
        public bool ToggleMode = false;
        public bool IgnoreShortcuts = true;

        private static string Dir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MouseLock");
            }
        }
        private static string FilePath { get { return Path.Combine(Dir, "settings.ini"); } }

        public static Settings Load()
        {
            Settings s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                foreach (string raw in File.ReadAllLines(FilePath))
                {
                    string line = raw.Trim();
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string v = line.Substring(eq + 1).Trim();
                    switch (k)
                    {
                        case "enabled": s.Enabled = (v == "1" || v.ToLowerInvariant() == "true"); break;
                        case "key": s.KeyId = v.ToLowerInvariant(); break;
                        case "togglemode": s.ToggleMode = (v == "1" || v.ToLowerInvariant() == "true"); break;
                        case "ignoreshortcuts": s.IgnoreShortcuts = (v == "1" || v.ToLowerInvariant() == "true"); break;
                    }
                }
            }
            catch { }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(FilePath,
                    "enabled=" + (Enabled ? "1" : "0") + Environment.NewLine +
                    "key=" + KeyId + Environment.NewLine +
                    "togglemode=" + (ToggleMode ? "1" : "0") + Environment.NewLine +
                    "ignoreshortcuts=" + (IgnoreShortcuts ? "1" : "0") + Environment.NewLine);
            }
            catch { }
        }
    }

    internal class TrayApp : ApplicationContext
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValue = "MouseLock";

        // Touches qui, combinees a la touche de maintien, doivent suspendre le verrou
        // (Alt+Tab, Alt+F4, Alt+Echap, Alt+Entree, Alt+Espace).
        private static readonly int[] ComboKeys = { 0x09, 0x73, 0x1B, 0x0D, 0x20 };

        private static readonly HoldKey[] Keys = new HoldKey[]
        {
            new HoldKey("alt",      "Alt (gauche ou droite)", 0xA4, 0xA5),
            new HoldKey("lalt",     "Alt gauche",             0xA4),
            new HoldKey("ralt",     "Alt droite",             0xA5),
            new HoldKey("ctrl",     "Ctrl",                   0xA2, 0xA3),
            new HoldKey("shift",    "Maj (Shift)",            0xA0, 0xA1),
            new HoldKey("win",      "Windows",                0x5B, 0x5C),
            new HoldKey("scroll",   "Arret defil (ScrollLock)", 0x91),
            new HoldKey("pause",    "Pause",                  0x13),
        };

        private readonly Settings settings;
        private readonly NotifyIcon tray;
        private readonly System.Windows.Forms.Timer timer;
        private readonly Icon iconIdle;
        private readonly Icon iconLocked;

        private bool clipped;
        private bool prevKeyDown;
        private bool suspendedUntilRelease;
        private Native.RECT activeRect;
        private string activeMonitor = "";

        public TrayApp()
        {
            settings = Settings.Load();

            iconIdle = BuildIcon(false);
            iconLocked = BuildIcon(true);

            tray = new NotifyIcon();
            tray.Icon = iconIdle;
            tray.Visible = true;
            tray.ContextMenuStrip = BuildMenu();
            tray.DoubleClick += delegate { ToggleEnabled(); };
            UpdateTooltip();

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 12;
            timer.Tick += OnTick;
            timer.Start();

            Application.ApplicationExit += delegate { Release(); };
            AppDomain.CurrentDomain.ProcessExit += delegate { Release(); };

            tray.BalloonTipTitle = "MouseLock actif";
            tray.BalloonTipText = "Maintiens " + CurrentKey().Label +
                " : le curseur reste sur l'ecran ou il se trouve.";
            tray.ShowBalloonTip(4000);
        }

        private HoldKey CurrentKey()
        {
            foreach (HoldKey k in Keys) if (k.Id == settings.KeyId) return k;
            return Keys[0];
        }

        // ---------- boucle principale ----------

        private void OnTick(object sender, EventArgs e)
        {
            bool down = settings.Enabled && CurrentKey().IsDown();

            if (!down) suspendedUntilRelease = false;

            if (settings.ToggleMode)
            {
                if (down && !prevKeyDown)
                {
                    if (clipped) Release();
                    else Lock();
                }
                else if (clipped)
                {
                    // Windows relache le clip au changement de fenetre : on le reapplique.
                    Native.ClipCursor(ref activeRect);
                }
            }
            else
            {
                if (down && settings.IgnoreShortcuts && AnyComboKeyDown())
                    suspendedUntilRelease = true;

                bool want = down && !suspendedUntilRelease;

                if (want && !clipped) Lock();
                else if (!want && clipped) Release();
                else if (want) Native.ClipCursor(ref activeRect);
            }

            prevKeyDown = down;
        }

        private static bool AnyComboKeyDown()
        {
            for (int i = 0; i < ComboKeys.Length; i++)
                if ((Native.GetAsyncKeyState(ComboKeys[i]) & 0x8000) != 0) return true;
            return false;
        }

        private void Lock()
        {
            Native.POINT p;
            if (!Native.GetCursorPos(out p)) return;

            IntPtr hMon = Native.MonitorFromPoint(p, Native.MONITOR_DEFAULTTONEAREST);
            Native.MONITORINFOEX mi = new Native.MONITORINFOEX();
            mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFOEX));
            if (!Native.GetMonitorInfo(hMon, ref mi)) return;

            activeRect = mi.rcMonitor;
            activeMonitor = mi.szDevice;

            if (Native.ClipCursor(ref activeRect))
            {
                clipped = true;
                tray.Icon = iconLocked;
                UpdateTooltip();
            }
        }

        private void Release()
        {
            Native.ClipCursor(IntPtr.Zero);
            if (clipped)
            {
                clipped = false;
                try { tray.Icon = iconIdle; UpdateTooltip(); } catch { }
            }
        }

        private void UpdateTooltip()
        {
            string text = clipped
                ? "MouseLock - verrouille sur " + activeMonitor
                : (settings.Enabled
                    ? "MouseLock - maintiens " + CurrentKey().Label
                    : "MouseLock - desactive");
            if (text.Length > 63) text = text.Substring(0, 63);
            tray.Text = text;
        }

        // ---------- menu ----------

        private ToolStripMenuItem miEnabled, miToggleMode, miIgnore, miStartup;

        private ContextMenuStrip BuildMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();

            ToolStripMenuItem title = new ToolStripMenuItem("MouseLock");
            title.Enabled = false;
            menu.Items.Add(title);
            menu.Items.Add(new ToolStripSeparator());

            miEnabled = new ToolStripMenuItem("Active");
            miEnabled.Checked = settings.Enabled;
            miEnabled.Click += delegate { ToggleEnabled(); };
            menu.Items.Add(miEnabled);

            ToolStripMenuItem keyMenu = new ToolStripMenuItem("Touche de maintien");
            foreach (HoldKey k in Keys)
            {
                HoldKey captured = k;
                ToolStripMenuItem item = new ToolStripMenuItem(k.Label);
                item.Checked = (k.Id == settings.KeyId);
                item.Click += delegate
                {
                    settings.KeyId = captured.Id;
                    settings.Save();
                    Release();
                    foreach (ToolStripItem other in keyMenu.DropDownItems)
                    {
                        ToolStripMenuItem mi = other as ToolStripMenuItem;
                        if (mi != null) mi.Checked = (mi.Text == captured.Label);
                    }
                    UpdateTooltip();
                };
                keyMenu.DropDownItems.Add(item);
            }
            menu.Items.Add(keyMenu);

            miToggleMode = new ToolStripMenuItem("Mode bascule (appui = verrou on/off)");
            miToggleMode.Checked = settings.ToggleMode;
            miToggleMode.Click += delegate
            {
                settings.ToggleMode = !settings.ToggleMode;
                miToggleMode.Checked = settings.ToggleMode;
                settings.Save();
                Release();
            };
            menu.Items.Add(miToggleMode);

            miIgnore = new ToolStripMenuItem("Laisser passer Alt+Tab, Alt+F4...");
            miIgnore.Checked = settings.IgnoreShortcuts;
            miIgnore.Click += delegate
            {
                settings.IgnoreShortcuts = !settings.IgnoreShortcuts;
                miIgnore.Checked = settings.IgnoreShortcuts;
                settings.Save();
            };
            menu.Items.Add(miIgnore);

            menu.Items.Add(new ToolStripSeparator());

            miStartup = new ToolStripMenuItem("Demarrer avec Windows");
            miStartup.Checked = IsStartupEnabled();
            miStartup.Click += delegate
            {
                SetStartup(!IsStartupEnabled());
                miStartup.Checked = IsStartupEnabled();
            };
            menu.Items.Add(miStartup);

            ToolStripMenuItem quit = new ToolStripMenuItem("Quitter");
            quit.Click += delegate { ExitApp(); };
            menu.Items.Add(quit);

            return menu;
        }

        private void ToggleEnabled()
        {
            settings.Enabled = !settings.Enabled;
            miEnabled.Checked = settings.Enabled;
            settings.Save();
            if (!settings.Enabled) Release();
            UpdateTooltip();
        }

        private void ExitApp()
        {
            timer.Stop();
            Release();
            tray.Visible = false;
            tray.Dispose();
            try
            {
                Native.DestroyIcon(iconIdle.Handle);
                Native.DestroyIcon(iconLocked.Handle);
            }
            catch { }
            ExitThread();
        }

        // ---------- demarrage automatique ----------

        private static bool IsStartupEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, false))
                {
                    if (key == null) return false;
                    object v = key.GetValue(RunValue);
                    return v != null;
                }
            }
            catch { return false; }
        }

        private static void SetStartup(bool on)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (key == null) return;
                    if (on) key.SetValue(RunValue, "\"" + Application.ExecutablePath + "\"");
                    else key.DeleteValue(RunValue, false);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Impossible de modifier le demarrage automatique :" +
                    Environment.NewLine + ex.Message, "MouseLock");
            }
        }

        // ---------- icone dessinee a la volee ----------

        private static Icon BuildIcon(bool locked)
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                Color frame = locked ? Color.FromArgb(255, 60, 200, 110)
                                     : Color.FromArgb(255, 190, 190, 190);
                Color fill = locked ? Color.FromArgb(90, 60, 200, 110)
                                     : Color.FromArgb(45, 190, 190, 190);

                Rectangle screen = new Rectangle(3, 5, 26, 18);
                using (SolidBrush b = new SolidBrush(fill)) g.FillRectangle(b, screen);
                using (Pen p = new Pen(frame, 2.4f)) g.DrawRectangle(p, screen);
                using (Pen p = new Pen(frame, 2.4f))
                {
                    g.DrawLine(p, 11, 27, 21, 27);   // pied
                    g.DrawLine(p, 16, 23, 16, 27);
                }

                // pastille centrale : curseur "enferme"
                using (SolidBrush b = new SolidBrush(frame))
                    g.FillEllipse(b, locked ? 13 : 14, locked ? 11 : 12, locked ? 7 : 5, locked ? 7 : 5);

                IntPtr h = bmp.GetHicon();
                Icon tmp = Icon.FromHandle(h);
                Icon copy = (Icon)tmp.Clone();
                tmp.Dispose();
                Native.DestroyIcon(h);
                return copy;
            }
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            bool createdNew;
            using (Mutex mutex = new Mutex(true, "Local\\MouseLock_SingleInstance", out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show("MouseLock est deja lance (voir la zone de notification).",
                        "MouseLock", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                try { Native.SetProcessDpiAwarenessContext(new IntPtr(-4)); }
                catch { try { Native.SetProcessDPIAware(); } catch { } }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                try
                {
                    Application.Run(new TrayApp());
                }
                finally
                {
                    Native.ClipCursor(IntPtr.Zero); // filet de securite
                }
            }
        }
    }
}
