using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PisonetClient
{
    public class AppConfig
    {
        public string PcName { get; set; } = "PC-1";
        // Limited token for this PC only: it can request time and read its own state, never approve
        public string PcToken { get; set; } = "";
        public string OwnerPinHash { get; set; } = "";
        public int MinutesPerPeso { get; set; } = 4;      // ₱1 = 4 minutes
        public int MinimumMinutes { get; set; } = 20;     // Minimum 20 minutes (₱5)
        public string CurrencySymbol { get; set; } = "₱";
        public int[] Presets { get; set; } = { 20, 40, 60, 80 };
    }

    public class PcState
    {
        public string status { get; set; } = "LOCKED";
        public long granted_total { get; set; }
        public int resume_seconds { get; set; }
        public string currency_symbol { get; set; } = "₱";
        public int minutes_per_peso { get; set; } = 4;
        public int min_minutes { get; set; } = 20;
        public int[] preset_minutes { get; set; } = { 20, 40, 60, 80 };
    }

    internal static class SecurityHelper
    {
        public const int MinPinLength = 8;
        private const int Iterations = 600_000;

        private static byte[] Derive(string pin, byte[] salt) =>
            Rfc2898DeriveBytes.Pbkdf2(pin, salt, Iterations, HashAlgorithmName.SHA256, 32);

        public static string HashPin(string pin)
        {
            byte[] salt = RandomNumberGenerator.GetBytes(16);
            return Convert.ToHexString(salt) + ":" + Convert.ToHexString(Derive(pin, salt));
        }

        public static bool VerifyPin(string candidatePin, AppConfig cfg)
        {
            string[] parts = cfg.OwnerPinHash.Split(':');
            if (string.IsNullOrEmpty(candidatePin) || parts.Length != 2) return false;
            try
            {
                return CryptographicOperations.FixedTimeEquals(
                    Derive(candidatePin, Convert.FromHexString(parts[0])),
                    Convert.FromHexString(parts[1]));
            }
            catch (FormatException) { return false; }
        }

        public static bool IsAdministrator()
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    internal static class Api
    {
        private static readonly HttpClient http = CreateClient();

        private static HttpClient CreateClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            c.DefaultRequestHeaders.Add("apikey", Program.SUPABASE_ANON_KEY);
            c.DefaultRequestHeaders.Add("Authorization", $"Bearer {Program.SUPABASE_ANON_KEY}");
            return c;
        }

        public static void SetPcToken(string token)
        {
            http.DefaultRequestHeaders.Remove("x-pc-token");
            http.DefaultRequestHeaders.Add("x-pc-token", token);
        }

        // Status is 0 when the server could not be reached
        public static async Task<(int Status, string Body)> CallAsync(string rpcName, object payload)
        {
            try
            {
                using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
                using var resp = await http.PostAsync($"{Program.SUPABASE_URL}/rest/v1/rpc/{rpcName}", content);
                return ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync());
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return (0, "");
            }
        }

        public static bool IsOk(int status) => status is >= 200 and < 300;
    }

    // Graphite & Bone tactile palette
    internal static class Theme
    {
        public static readonly Color Graphite = Color.FromArgb(20, 20, 19);        // #141413
        public static readonly Color Surface = Color.FromArgb(28, 28, 26);         // #1C1C1A
        public static readonly Color SurfaceAlt = Color.FromArgb(36, 36, 33);      // #242421
        public static readonly Color SurfaceHover = Color.FromArgb(44, 44, 40);    // #2C2C28
        public static readonly Color Border = Color.FromArgb(48, 48, 44);          // #30302C
        public static readonly Color BorderStrong = Color.FromArgb(72, 72, 66);    // #484842

        public static readonly Color Bone = Color.FromArgb(234, 230, 223);         // #EAE6DF
        public static readonly Color BoneHover = Color.FromArgb(245, 242, 236);    // #F5F2EC
        public static readonly Color Stone = Color.FromArgb(158, 154, 145);        // #9E9A91
        public static readonly Color Ash = Color.FromArgb(110, 107, 100);          // #6E6B64

        public static readonly Color Sage = Color.FromArgb(132, 169, 140);         // #84A98C
        public static readonly Color Ochre = Color.FromArgb(207, 162, 86);         // #CFA256
        public static readonly Color Terracotta = Color.FromArgb(200, 109, 98);    // #C86D62

        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

        public static void ApplyWin11RoundedCorners(Form form, bool smallRadius = false)
        {
            try
            {
                int preference = smallRadius ? 3 : 2;
                DwmSetWindowAttribute(form.Handle, 33, ref preference, sizeof(int));
            }
            catch { }
        }

        public static void EnableDrag(Control dragHandle, Form targetForm)
        {
            dragHandle.MouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    ReleaseCapture();
                    SendMessage(targetForm.Handle, 0xA1, 0x2, 0);
                }
            };
        }

        public static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        // Fast smooth multi-pass blur via downscale + bicubic upscale
        public static Bitmap CreateBlurredStrip(Image[] sources, int width, int height)
        {
            int smallW = Math.Max(24, width / 16);
            int smallH = Math.Max(8, height / 16);

            using var tiny = new Bitmap(smallW, smallH);
            using (var g = Graphics.FromImage(tiny))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.Clear(Graphite);
                int slotW = Math.Max(1, smallW / Math.Max(1, sources.Length));
                for (int i = 0; i < sources.Length; i++)
                {
                    if (sources[i] != null)
                    {
                        g.DrawImage(sources[i], new Rectangle(i * slotW, 0, slotW + 1, smallH));
                    }
                }
            }

            var blurred = new Bitmap(width, height);
            using (var g = Graphics.FromImage(blurred))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.DrawImage(tiny, new Rectangle(0, 0, width, height));

                // Soft dark Graphite frosted tint so thumbnails stay crisp and readable
                using var darkTint = new SolidBrush(Color.FromArgb(182, 20, 20, 19));
                g.FillRectangle(darkTint, 0, 0, width, height);

                // Smooth fade-out at top edge into Graphite canvas
                using var topFade = new LinearGradientBrush(
                    new Rectangle(0, 0, width, height / 2),
                    Color.FromArgb(245, 20, 20, 19),
                    Color.FromArgb(0, 20, 20, 19),
                    LinearGradientMode.Vertical);
                g.FillRectangle(topFade, 0, 0, width, height / 2);
            }
            return blurred;
        }

        public static Panel CreateStyledInput(string initialText, bool isPassword, int width, out TextBox innerBox)
        {
            bool focused = false;
            var wrapper = new Panel
            {
                Size = new Size(width, 42),
                BackColor = Color.Transparent,
                Padding = new Padding(13, 11, 13, 9)
            };

            var tb = new TextBox
            {
                Text = initialText,
                BorderStyle = BorderStyle.None,
                BackColor = Graphite,
                ForeColor = Bone,
                Font = new Font("Segoe UI", 10.2f),
                Dock = DockStyle.Fill,
                UseSystemPasswordChar = isPassword
            };

            tb.Enter += (s, e) => { focused = true; wrapper.Invalidate(); };
            tb.Leave += (s, e) => { focused = false; wrapper.Invalidate(); };

            wrapper.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var rect = new Rectangle(1, 1, wrapper.Width - 3, wrapper.Height - 3);
                using var path = CreateRoundedRect(rect, 9);
                using var bg = new SolidBrush(Graphite);
                e.Graphics.FillPath(bg, path);
                using var pen = new Pen(focused ? Bone : Border, focused ? 1.5f : 1f);
                e.Graphics.DrawPath(pen, path);
            };

            wrapper.Controls.Add(tb);

            innerBox = tb;
            return wrapper;
        }

        public static Panel CreatePillButton(string text, int width, int height, bool isBonePrimary, Action onClick)
        {
            bool hovered = false;
            var btn = new Panel
            {
                Size = new Size(width, height),
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand
            };
            btn.MouseEnter += (s, e) => { hovered = true; btn.Invalidate(); };
            btn.MouseLeave += (s, e) => { hovered = false; btn.Invalidate(); };
            btn.Click += (s, e) => onClick();
            btn.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                var rect = new Rectangle(0, 0, btn.Width - 1, btn.Height - 1);
                using var path = CreateRoundedRect(rect, 10);

                Color fill = isBonePrimary
                    ? (hovered ? BoneHover : Bone)
                    : (hovered ? SurfaceHover : SurfaceAlt);
                Color fg = isBonePrimary ? Graphite : Bone;

                using var bg = new SolidBrush(fill);
                e.Graphics.FillPath(bg, path);

                if (!isBonePrimary)
                {
                    using var pen = new Pen(hovered ? BorderStrong : Border, 1f);
                    e.Graphics.DrawPath(pen, path);
                }

                using var font = new Font("Segoe UI", 10f, FontStyle.Bold);
                using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                using var textBrush = new SolidBrush(fg);
                e.Graphics.DrawString(text, font, textBrush, rect, sf);
            };
            return btn;
        }

        public static decimal PriceFor(int minutes, AppConfig cfg)
        {
            int mpp = Math.Max(1, cfg.MinutesPerPeso);
            return Math.Round((decimal)minutes / mpp, 2);
        }

        public static string FormatPrice(int minutes, AppConfig cfg)
        {
            decimal p = PriceFor(minutes, cfg);
            return p == Math.Truncate(p)
                ? $"{cfg.CurrencySymbol}{(int)p}"
                : $"{cfg.CurrencySymbol}{p:0.00}";
        }
    }

    internal static class Program
    {
        // Both values are public by design. Never put an owner key or service_role key in this file:
        // customers can read anything inside the EXE.
        public const string SUPABASE_URL = "https://whbzzrawzdppvwkunwba.supabase.co";
        public const string SUPABASE_ANON_KEY = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJpc3MiOiJzdXBhYmFzZSIsInJlZiI6IndoYnp6cmF3emRwcHZ3a3Vud2JhIiwicm9sZSI6ImFub24iLCJpYXQiOjE3OTgxODI5NDYsImV4cCI6MjExMzc1ODk0Nn0.dpZMk4JmG9t9yH6M7EzrShkHVVI3JD8BhS_NN1B2meI";

        public static readonly string ConfigPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "PisonetClient", "config.json");

        [STAThread]
        static void Main(string[] args)
        {
            bool previewMode = args.Any(a =>
                a.Equals("--preview", StringComparison.OrdinalIgnoreCase));

            ApplicationConfiguration.Initialize();
            // Without this an error opens a Windows box with a Quit button on top of the lock screen
            Application.ThreadException += (s, e) => LogError(e.Exception);

            bool Has(string flag) => args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));

            if (previewMode)
            {
                Application.Run(new LockForm(new AppConfig { OwnerPinHash = SecurityHelper.HashPin("preview-pin") }, true));
                return;
            }

            if (Has("--station"))
            {
                var stationConfig = LoadConfig();
                if (StopFlag.StoppedThisBoot()) { Environment.ExitCode = Watchdog.StopExitCode; return; }
                if (stationConfig == null) { Environment.ExitCode = 1; return; } // The watchdog tries again
                MenuPolicy.ApplyToCurrentUser(true);
                Application.Run(new LockForm(stationConfig, false));
                if (Environment.ExitCode == Watchdog.StopExitCode) ShowOwnerMenu(); // Closed with the owner PIN
                return;
            }

            // Task Scheduler and the lock screen use this. After an owner-PIN exit it stays off until a restart.
            if (Has("--start"))
            {
                if (StopFlag.StoppedThisBoot()) { LogStart("not opened: the owner exited with the PIN"); return; }
                // Right after sign-in the settings may not be readable yet
                for (int i = 0; i < 60 && LoadConfig() == null; i++) Thread.Sleep(1000);
                if (LoadConfig() == null) { LogStart("not opened: settings missing or not readable"); return; }
                Watchdog.Run();
                return;
            }

            string? action = new[] { "--setup", "--turn-on", "--turn-off", "--uninstall" }.FirstOrDefault(Has);
            if (action == null)
            {
                // Opened by hand: the first time it installs, afterwards it is the owner menu
                if (LoadConfig() is not { } saved) action = "--setup";
                else if (Watchdog.IsHeld(Watchdog.WatchdogMutex))
                {
                    MessageBox.Show("Pisonet is already running on this PC.", "Pisonet", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                else
                {
                    if (OwnerMenu.AskPin(saved)) ShowOwnerMenu();
                    return;
                }
            }

            if (!SecurityHelper.IsAdministrator()) { RelaunchAsAdministrator(action); return; }
            if (action == "--setup") RunSetup();
            else if (action == "--turn-on") TurnOn();
            else if (action == "--turn-off") TurnOff();
            else Uninstall();
        }

        // Keeps only the latest error: %LOCALAPPDATA%\PisonetClient-error.txt
        private static void LogError(Exception error)
        {
            try
            {
                File.WriteAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "PisonetClient-error.txt"), $"{DateTime.Now}\r\n{error}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        // Shows why the lock did or did not open: %LOCALAPPDATA%\PisonetClient-start.txt
        public static void LogStart(string message)
        {
            try
            {
                string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PisonetClient-start.txt");
                if (File.Exists(file) && new FileInfo(file).Length > 20_000) File.Delete(file);
                File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}\r\n");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        private static void ShowOwnerMenu()
        {
            using var menu = new OwnerMenu();
            menu.ShowDialog();
            if (menu.Action != null) RelaunchAsAdministrator(menu.Action);
        }

        private static void RelaunchAsAdministrator(string argument)
        {
            try
            {
                Process.Start(new ProcessStartInfo(Environment.ProcessPath!, argument) { UseShellExecute = true, Verb = "runas" });
            }
            catch (System.ComponentModel.Win32Exception) { } // The administrator prompt was cancelled
        }

        private static void RunSetup()
        {
            using var setup = new SetupForm();
            if (setup.ShowDialog() != DialogResult.OK || setup.Config == null) return;
            SaveProtectedConfig(setup.Config);
            TurnOn();
        }

        // Installs (or updates) the EXE in Program Files, then locks the PC now and at every login
        private static void TurnOn()
        {
            StopFlag.MarkStopped(); // Keeps running copies from reopening while the file is replaced
            Installer.StopRunningCopies();
            bool ok = Installer.CopyToProgramFiles();
            if (ok)
            {
                ok = StartupTask.Install(Installer.InstalledExe);
                ok &= StartupEntry.Set(Registry.LocalMachine, Installer.InstalledExe);
                ok &= MenuPolicy.ApplyToAllAccounts(true);
                ok &= FastStartup.Disable(Registry.LocalMachine);
            }
            StopFlag.Clear();
            if (!ok)
            {
                MessageBox.Show("Pisonet could not be fully turned on. Restart the PC, open this file again and choose Turn on.",
                    "Pisonet", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            StartupTask.RunNow();
        }

        private static void TurnOff()
        {
            StopFlag.MarkStopped();
            bool ok = StartupTask.Remove();
            ok &= StartupEntry.Set(Registry.LocalMachine, null);
            ok &= MenuPolicy.ApplyToAllAccounts(false);
            Installer.StopRunningCopies();
            MessageBox.Show(
                ok ? $"Pisonet is off and will stay off after a restart. Settings and Task Manager work again (sign out and back in if they do not).\n\nTo turn it back on, open:\n{Installer.InstalledExe}"
                   : "Windows refused part of the change. Restart the PC and try again.",
                "Pisonet", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }

        private static void Uninstall()
        {
            if (MessageBox.Show("Remove Pisonet from this PC? You will need a new pairing code to install it again.",
                    "Uninstall Pisonet", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            StopFlag.MarkStopped();
            bool ok = StartupTask.Remove();
            ok &= StartupEntry.Set(Registry.LocalMachine, null);
            ok &= MenuPolicy.ApplyToAllAccounts(false);
            Installer.StopRunningCopies();
            ok &= FastStartup.Restore(Registry.LocalMachine);
            ok &= Installer.DeleteSettings();
            StopFlag.Clear();
            MessageBox.Show(
                ok ? "Pisonet was removed. Also remove this PC in the owner dashboard."
                   : "Part of Pisonet could not be removed. Restart the PC and try again.",
                "Uninstall Pisonet", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            if (ok) Installer.DeleteProgram();
        }

        private static AppConfig? LoadConfig()
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath));
                return loaded != null && loaded.PcToken != "" && loaded.OwnerPinHash != "" ? loaded : null;
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        // Administrators can change the file; the customer's account can only read it
        private static void SaveProtectedConfig(AppConfig cfg)
        {
            var dir = Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var acl = new DirectorySecurity();
            acl.SetOwner(admins);
            acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            void Allow(SecurityIdentifier sid, FileSystemRights rights) => acl.AddAccessRule(new FileSystemAccessRule(
                sid, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            Allow(admins, FileSystemRights.FullControl);
            Allow(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl);
            Allow(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute);
            dir.SetAccessControl(acl);

            // Recreate the file so it takes the folder's permissions
            File.Delete(ConfigPath);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(cfg));
        }
    }

    // While the PC is locked: blocks the keyboard (except typing in the PIN box), keeps the lock in front, covers
    // every other monitor and closes Task Manager. Windows never lets an app block Ctrl+Alt+Del.
    internal sealed class LockGuard : IDisposable
    {
        private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct KeyInfo { public int VkCode, ScanCode, Flags, Time; public IntPtr ExtraInfo; }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint threadId);
        [DllImport("user32.dll")]
        private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string? name);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")]
        private static extern bool ShowWindowAsync(IntPtr window, int command);
        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")]
        private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr window, out WindowRect rect);
        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder name, int size);

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowRect { public int Left, Top, Right, Bottom; }

        private const byte UnusedKey = 0xE8; // Not on any keyboard and ignored by apps

        private readonly Form owner;
        private readonly Func<bool> isLocked;
        private readonly Func<bool> isPinOpen;
        private readonly HookProc hookProc; // Kept in a field so it is not garbage collected
        private readonly IntPtr hook;
        private readonly System.Windows.Forms.Timer timer = new() { Interval = 250 };
        private readonly Dictionary<string, Form> covers = new();
        private IntPtr minimizedApp;
        private long lastMinimizeAt = -MinimizeRetryMs;
        private const int MinimizeRetryMs = 2000;
        private readonly int sessionId = Process.GetCurrentProcess().SessionId;

        public LockGuard(Form owner, Func<bool> isLocked, Func<bool> isPinOpen)
        {
            this.owner = owner;
            this.isLocked = isLocked;
            this.isPinOpen = isPinOpen;
            hookProc = OnKey;
            hook = SetWindowsHookEx(13, hookProc, GetModuleHandle(null), 0);
            timer.Tick += (s, e) => Enforce();
            timer.Start();
        }

        public static bool ShouldBlock(Keys key, bool alt, bool ctrl, bool pinOpen) => !pinOpen || key switch
        {
            Keys.LWin or Keys.RWin or Keys.Apps => true,
            Keys.Tab or Keys.F4 or Keys.Space => alt,
            Keys.Escape => alt || ctrl,
            _ => false
        };

        private IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0 && isLocked())
            {
                var info = Marshal.PtrToStructure<KeyInfo>(lParam);
                // Let releases through, or a key held down when the lock appeared would stay stuck
                bool isRelease = (info.Flags & 0x80) != 0;
                bool alt = (info.Flags & 0x20) != 0;
                bool ctrl = (GetAsyncKeyState((int)Keys.ControlKey) & 0x8000) != 0;
                if (!isRelease && info.VkCode != UnusedKey && ShouldBlock((Keys)info.VkCode, alt, ctrl, isPinOpen())) return (IntPtr)1;
            }
            return CallNextHookEx(hook, code, wParam, lParam);
        }

        // Asks Windows for the size every time: a game can change the resolution while the lock is hidden or shown,
        // and a maximized window without a border keeps its old size then
        public static Rectangle MainScreen() => new(0, 0, GetSystemMetrics(0), GetSystemMetrics(1));

        public static void FillMainScreen(Form form)
        {
            var screen = MainScreen();
            if (screen.Width <= 0 || screen.Height <= 0) return;
            if (form.WindowState != FormWindowState.Normal) form.WindowState = FormWindowState.Normal;
            if (form.Bounds != screen) form.Bounds = screen;
        }

        // A full-screen game controls the display. Pulling focus from it again and again makes the screen go black
        // and can crash it, so it is minimized instead. Returns true when it was asked to minimize just now.
        public bool MinimizeFullScreenApp()
        {
            if (Environment.TickCount64 - lastMinimizeAt < MinimizeRetryMs) return false;
            IntPtr app = GetForegroundWindow();
            if (!IsFullScreenApp(app)) return false;
            lastMinimizeAt = Environment.TickCount64;
            if (!ShowWindowAsync(app, 6)) return false; // Refused, for example by a game running as administrator
            minimizedApp = app;
            return true;
        }

        // Brings the game back when time is added
        public void RestoreMinimizedApp()
        {
            if (minimizedApp != IntPtr.Zero && IsIconic(minimizedApp)) ShowWindowAsync(minimizedApp, 9);
            minimizedApp = IntPtr.Zero;
            lastMinimizeAt = -MinimizeRetryMs;
        }

        private static bool IsFullScreenApp(IntPtr window)
        {
            if (window == IntPtr.Zero || !GetWindowRect(window, out var r)) return false;
            GetWindowThreadProcessId(window, out int pid);
            GetWindowThreadProcessId(GetShellWindow(), out int shellPid);
            if (pid == Environment.ProcessId || pid == shellPid) return false; // The desktop and taskbar are not apps
            var name = new StringBuilder(64);
            GetClassName(window, name, name.Capacity);
            if (name.ToString() == "Windows.UI.Core.CoreWindow") return false; // Start menu and search
            return r.Left <= 0 && r.Top <= 0 && r.Right >= GetSystemMetrics(0) && r.Bottom >= GetSystemMetrics(1);
        }

        private void Enforce()
        {
            if (!isLocked())
            {
                foreach (var cover in covers.Values) cover.Dispose();
                covers.Clear();
                return;
            }

            CloseTaskManager();
            FillMainScreen(owner);
            CoverOtherMonitors();

            GetWindowThreadProcessId(GetForegroundWindow(), out int foregroundPid);
            if (foregroundPid != Environment.ProcessId && owner.Visible)
            {
                // Above other topmost windows, without moving, resizing or activating
                SetWindowPos(owner.Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                if (MinimizeFullScreenApp()) return; // Give it a moment to let go of the display
                // Windows only lets the app behind the latest input come to the front, so send a harmless key first
                keybd_event(UnusedKey, 0, 0, UIntPtr.Zero);
                keybd_event(UnusedKey, 0, 2, UIntPtr.Zero);
                SetForegroundWindow(owner.Handle);
                owner.Activate();
            }
        }

        private void CloseTaskManager()
        {
            foreach (var p in Process.GetProcessesByName("Taskmgr"))
            {
                using (p)
                {
                    try { if (p.SessionId == sessionId) p.Kill(); }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
                }
            }
        }

        private void CoverOtherMonitors()
        {
            var others = Screen.AllScreens.Where(s => !s.Primary) // The lock itself is always on the main one
                .ToDictionary(s => s.DeviceName, s => s.Bounds);
            foreach (string gone in covers.Keys.Except(others.Keys).ToList())
            {
                covers[gone].Dispose();
                covers.Remove(gone);
            }
            foreach (var (name, bounds) in others)
            {
                if (!covers.TryGetValue(name, out var cover))
                {
                    cover = new Form
                    {
                        FormBorderStyle = FormBorderStyle.None,
                        StartPosition = FormStartPosition.Manual,
                        ShowInTaskbar = false,
                        TopMost = true,
                        BackColor = Theme.Graphite,
                        Bounds = bounds
                    };
                    covers[name] = cover;
                    cover.Show();
                }
                if (cover.Bounds != bounds) cover.Bounds = bounds;
            }
        }

        public void Dispose()
        {
            timer.Dispose();
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
            foreach (var cover in covers.Values) cover.Dispose();
            covers.Clear();
        }
    }

    // Remembers, until the next restart, that the owner exited with the PIN. Stored outside the
    // admin-only config folder so the station (running as the customer) can write it.
    internal static class StopFlag
    {
        private static readonly string Path = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PisonetClient.session");

        // Approximate OS boot time in 5-second buckets: steady within a boot, far apart across restarts
        private static long BootStamp() =>
            (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - Environment.TickCount64) / 5000;

        // Windows counts up on every start. Needed as well, because on a PC with a weak battery the clock
        // starts at the same time on every boot and a restart would look like the same session.
        private static string BootNumber()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters");
                return key?.GetValue("BootId")?.ToString() ?? "";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return ""; }
        }

        public static void MarkStopped()
        {
            try { File.WriteAllText(Path, $"{BootStamp()}|{BootNumber()}"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        public static void Clear()
        {
            try { File.Delete(Path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        public static bool StoppedThisBoot()
        {
            try
            {
                if (!File.Exists(Path)) return false;
                string[] parts = File.ReadAllText(Path).Trim().Split('|');
                return parts.Length == 2 && long.TryParse(parts[0], out long saved)
                    && Math.Abs(saved - BootStamp()) <= 1 && parts[1] == BootNumber();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }

    // Starts the lock screen, starts it again if it is closed without the owner PIN, and is itself
    // restarted by the station if killed. Task Manager is disabled for customers, so neither can be ended there.
    internal static class Watchdog
    {
        public const int StopExitCode = 77;
        public const string WatchdogMutex = @"Local\PisonetWatchdog";
        public const string StationMutex = @"Local\PisonetStation";

        public static bool IsHeld(string name)
        {
            try { using var m = Mutex.OpenExisting(name); return true; }
            catch (WaitHandleCannotBeOpenedException) { return false; }
            catch (UnauthorizedAccessException) { return true; }
        }

        public static void Run()
        {
            // One watchdog per Windows session
            Mutex mutex;
            bool isFirst;
            try { mutex = new Mutex(true, WatchdogMutex, out isFirst); }
            catch (UnauthorizedAccessException) { return; } // Held by one started as administrator
            using (mutex)
            {
                if (!isFirst) return; // The other startup entry was faster
                Program.LogStart("started");
                while (true)
                {
                    if (StopFlag.StoppedThisBoot()) return;

                    // A station may already be running (e.g. this watchdog was respawned by it)
                    if (IsHeld(StationMutex)) { Thread.Sleep(1000); continue; }

                    try
                    {
                        using var station = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--station") { UseShellExecute = false });
                        station!.WaitForExit();
                        if (station.ExitCode == StopExitCode) return;
                        Program.LogStart($"lock screen closed with code {station.ExitCode}, opening it again");
                    }
                    catch (System.ComponentModel.Win32Exception ex) { Program.LogStart("lock screen could not open: " + ex.Message); }
                    Thread.Sleep(1000);
                }
            }
        }
    }

    // Ctrl+Alt+Del itself cannot be blocked, so this hides what customers could pick there: Task Manager,
    // Lock, Sign out, Switch user and Change a password. Covers every account on the PC and new ones.
    internal static class MenuPolicy
    {
        private const string Policies = @"Software\Microsoft\Windows\CurrentVersion\Policies\";
        private const string ProfileList = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";

        private static readonly (string Key, string Name)[] UserValues =
        {
            ("System", "DisableTaskMgr"),
            ("System", "DisableLockWorkstation"),
            ("System", "DisableChangePassword"),
            ("Explorer", "NoLogoff"),
            ("Explorer", "NoControlPanel")   // disables both the Settings app and Control Panel
        };

        public static bool ApplyToAllAccounts(bool enable)
        {
            bool ok = Try(() => SetValue(Registry.LocalMachine, "System", "HideFastUserSwitching", enable));
            foreach (var (sid, folder) in GetProfiles())
            {
                ok &= Try(() =>
                {
                    using var loaded = sid == null ? null : Registry.Users.OpenSubKey(sid, writable: true);
                    if (loaded != null) ApplyTo(loaded, enable);
                    else ApplyToHive(Path.Combine(folder, "NTUSER.DAT"), enable);
                });
            }
            return ok;
        }

        // Re-asserts (or clears) the lock-down for the account logged in now; needs no administrator
        public static bool ApplyToCurrentUser(bool enable)
        {
            try { ApplyTo(Registry.CurrentUser, enable); return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
        }

        // Real people's accounts, plus the template Windows copies for new accounts (Sid is null)
        public static List<(string? Sid, string Folder)> GetProfiles()
        {
            var profiles = new List<(string?, string)>();
            using var list = Registry.LocalMachine.OpenSubKey(ProfileList);
            if (list == null) return profiles;
            if (list.GetValue("Default") is string template) profiles.Add((null, template));
            foreach (string sid in list.GetSubKeyNames())
            {
                if (!sid.StartsWith("S-1-5-21-") && !sid.StartsWith("S-1-12-1-")) continue;
                using var profile = list.OpenSubKey(sid);
                if (profile?.GetValue("ProfileImagePath") is string folder && File.Exists(Path.Combine(folder, "NTUSER.DAT")))
                    profiles.Add((sid, folder));
            }
            return profiles;
        }

        public static void ApplyTo(RegistryKey userRoot, bool enable)
        {
            foreach (var (key, name) in UserValues) SetValue(userRoot, key, name, enable);
        }

        // For accounts that are signed out: their settings file is opened, changed and closed again
        public static void ApplyToHive(string file, bool enable)
        {
            const string mount = "PisonetSetupProfile";
            if (!SystemTool.Run("reg.exe", "load", @"HKU\" + mount, file)) throw new IOException("Could not open " + file);
            try
            {
                using var root = Registry.Users.OpenSubKey(mount, writable: true) ?? throw new IOException("Could not open " + file);
                ApplyTo(root, enable);
            }
            finally
            {
                SystemTool.Run("reg.exe", "unload", @"HKU\" + mount);
            }
        }

        private static void SetValue(RegistryKey root, string key, string name, bool enable)
        {
            if (enable)
            {
                using var k = root.CreateSubKey(Policies + key);
                k.SetValue(name, 1, RegistryValueKind.DWord);
            }
            else
            {
                using var k = root.OpenSubKey(Policies + key, writable: true);
                k?.DeleteValue(name, throwOnMissingValue: false);
            }
        }

        private static bool Try(Action action)
        {
            try { action(); return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
        }
    }

    // With Windows Fast Startup, "Shut down" only sleeps the system, so an owner-PIN exit would survive it.
    // Turning it off makes Shut down count as a restart. Uninstalling puts the old setting back.
    internal static class FastStartup
    {
        private const string PowerKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Power";
        private const string SavedKey = @"SOFTWARE\Pisonet";
        private const string ValueName = "HiberbootEnabled";

        public static bool Disable(RegistryKey root)
        {
            try
            {
                using var power = root.CreateSubKey(PowerKey);
                if (power.GetValue(ValueName) is 0) return true;
                using (var saved = root.CreateSubKey(SavedKey)) saved.SetValue(ValueName, 1, RegistryValueKind.DWord);
                power.SetValue(ValueName, 0, RegistryValueKind.DWord);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
        }

        // Does nothing when Fast Startup was already off before Pisonet
        public static bool Restore(RegistryKey root)
        {
            try
            {
                using (var saved = root.OpenSubKey(SavedKey))
                {
                    if (saved?.GetValue(ValueName) == null) return true;
                }
                using (var power = root.CreateSubKey(PowerKey)) power.SetValue(ValueName, 1, RegistryValueKind.DWord);
                root.DeleteSubKeyTree(SavedKey, throwOnMissingSubKey: false);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
        }
    }

    internal static class SystemTool
    {
        public static bool Run(string exe, params string[] arguments)
        {
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe))
            {
                CreateNoWindow = true,
                UseShellExecute = false
            };
            foreach (string a in arguments) info.ArgumentList.Add(a);
            using var p = Process.Start(info);
            if (p == null) return false;
            p.WaitForExit();
            return p.ExitCode == 0;
        }
    }

    // The one downloaded EXE installs itself here; customers cannot change files in Program Files
    internal static class Installer
    {
        private static readonly string InstallFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Pisonet");
        public static readonly string InstalledExe = Path.Combine(InstallFolder, "PisonetClient.exe");

        private static bool IsInstalledExe(string? path) => string.Equals(path, InstalledExe, StringComparison.OrdinalIgnoreCase);

        public static bool RunningFromInstallFolder => IsInstalledExe(Environment.ProcessPath);

        public static void StopRunningCopies()
        {
            foreach (var p in Process.GetProcessesByName("PisonetClient"))
            {
                using (p)
                {
                    try
                    {
                        if (p.Id == Environment.ProcessId || !IsInstalledExe(p.MainModule?.FileName)) continue;
                        p.Kill();
                        p.WaitForExit(5000);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                }
            }
        }

        public static bool CopyToProgramFiles()
        {
            if (RunningFromInstallFolder) return true;
            try
            {
                Directory.CreateDirectory(InstallFolder);
                File.Copy(Environment.ProcessPath!, InstalledExe, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }

        public static bool DeleteSettings()
        {
            try
            {
                string folder = Path.GetDirectoryName(Program.ConfigPath)!;
                if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }

        // An EXE cannot delete itself while running, so Windows does it a moment after this closes
        public static void DeleteProgram()
        {
            if (!Directory.Exists(InstallFolder)) return;
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                $"/d /c ping -n 4 127.0.0.1 >nul & rmdir /s /q \"{InstallFolder}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WorkingDirectory = Environment.SystemDirectory
            })?.Dispose();
        }
    }

    // Second way to open at sign-in, in case Windows skips the scheduled task. Whichever comes later closes itself.
    internal static class StartupEntry
    {
        private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";

        // A null path removes the entry
        public static bool Set(RegistryKey root, string? exePath)
        {
            try
            {
                using var run = root.CreateSubKey(RunKey);
                if (exePath != null) run.SetValue("Pisonet", $"\"{exePath}\" --start");
                else run.DeleteValue("Pisonet", throwOnMissingValue: false);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
        }
    }

    // Task Scheduler entry that opens Pisonet when anyone logs in, with that person's normal rights
    internal static class StartupTask
    {
        private const string TaskName = "PisonetClient";

        public static bool Install(string exePath)
        {
            string exe = System.Security.SecurityElement.Escape(exePath);
            string dir = System.Security.SecurityElement.Escape(Path.GetDirectoryName(exePath)!);
            string xml = $"""
                <?xml version="1.0" encoding="UTF-16"?>
                <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
                  <Triggers><LogonTrigger><Enabled>true</Enabled></LogonTrigger></Triggers>
                  <Principals><Principal id="Users"><GroupId>S-1-5-32-545</GroupId><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
                  <Settings>
                    <MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy>
                    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                    <Priority>4</Priority>
                  </Settings>
                  <Actions Context="Users"><Exec><Command>{exe}</Command><Arguments>--start</Arguments><WorkingDirectory>{dir}</WorkingDirectory></Exec></Actions>
                </Task>
                """;
            string file = Path.Combine(Path.GetDirectoryName(Program.ConfigPath)!, "startup-task.xml");
            try
            {
                File.WriteAllText(file, xml, Encoding.Unicode);
                return SystemTool.Run("schtasks.exe", "/Create", "/F", "/TN", TaskName, "/XML", file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
            finally
            {
                try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        // Opens the lock screen now, with the logged-in person's normal rights
        public static bool RunNow() => SystemTool.Run("schtasks.exe", "/Run", "/TN", TaskName);

        // Succeeds when the task is already gone
        public static bool Remove() =>
            !SystemTool.Run("schtasks.exe", "/Query", "/TN", TaskName) || SystemTool.Run("schtasks.exe", "/Delete", "/F", "/TN", TaskName);
    }

    // Minimal Graphite & Bone preset tile
    public class TimeTileButton : Panel
    {
        private bool isHovered = false;
        public int Minutes { get; private set; }
        public string TitleText { get; private set; }
        public string PriceText { get; private set; }
        public string Subtitle { get; private set; }

        public event EventHandler? TileClicked;

        public TimeTileButton(int minutes, string title, string priceText, string subtitle)
        {
            Minutes = minutes;
            TitleText = title;
            PriceText = priceText;
            Subtitle = subtitle;
            Size = new Size(216, 72);
            Cursor = Cursors.Hand;
            DoubleBuffered = true;
            BackColor = Color.Transparent;

            MouseEnter += (s, e) => { isHovered = true; Invalidate(); };
            MouseLeave += (s, e) => { isHovered = false; Invalidate(); };
            Click += (s, e) => TileClicked?.Invoke(this, EventArgs.Empty);
        }

        public void UpdateValues(int minutes, string title, string priceText, string subtitle)
        {
            Minutes = minutes;
            TitleText = title;
            PriceText = priceText;
            Subtitle = subtitle;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            var rect = new Rectangle(1, 1, Width - 3, Height - 3);
            using var path = Theme.CreateRoundedRect(rect, 11);

            using var fill = new SolidBrush(isHovered ? Theme.SurfaceHover : Theme.SurfaceAlt);
            e.Graphics.FillPath(fill, path);

            using var borderPen = new Pen(isHovered ? Theme.Bone : Theme.Border, isHovered ? 1.4f : 1f);
            e.Graphics.DrawPath(borderPen, path);

            using var minsFont = new Font("Segoe UI", 14.5f, FontStyle.Bold);
            using var subFont = new Font("Segoe UI", 8.5f, FontStyle.Regular);
            using var priceFont = new Font("Consolas", 13f, FontStyle.Bold);

            using var boneBrush = new SolidBrush(Theme.Bone);
            using var stoneBrush = new SolidBrush(Theme.Stone);

            e.Graphics.DrawString(TitleText, minsFont, boneBrush, new PointF(15, 13));
            e.Graphics.DrawString(Subtitle, subFont, stoneBrush, new PointF(16, 43));

            var priceSize = e.Graphics.MeasureString(PriceText, priceFont);
            e.Graphics.DrawString(PriceText, priceFont, boneBrush,
                new PointF(Width - priceSize.Width - 16, (Height - priceSize.Height) / 2f));
        }
    }

    // Minimal Graphite & Bone Station Setup Window (Station Name + Master PIN + one-time Pairing Code)
    public class SetupForm : Form
    {
        public AppConfig? Config { get; private set; }
        private readonly TextBox pcNameBox;
        private readonly TextBox pinBox;
        private readonly TextBox codeBox;
        private bool submitting;

        public SetupForm()
        {
            Text = "Pisonet Station Setup";
            Size = new Size(424, 410);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.None;
            BackColor = Theme.Surface;
            ForeColor = Theme.Bone;
            DoubleBuffered = true;
            Font = new Font("Segoe UI", 9.5f);

            Load += (s, e) => Theme.ApplyWin11RoundedCorners(this);
            Theme.EnableDrag(this, this);

            Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using var pen = new Pen(Theme.Border, 1f);
                e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            };

            var badge = new Panel
            {
                Size = new Size(34, 34),
                Location = new Point(26, 26),
                BackColor = Color.Transparent
            };
            badge.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using var path = Theme.CreateRoundedRect(new Rectangle(0, 0, 33, 33), 8);
                using var bg = new SolidBrush(Theme.Bone);
                e.Graphics.FillPath(bg, path);
                using var f = new Font("Segoe UI", 11, FontStyle.Bold);
                using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                using var ink = new SolidBrush(Theme.Graphite);
                e.Graphics.DrawString("P", f, ink, new Rectangle(0, 0, 33, 33), sf);
            };
            Theme.EnableDrag(badge, this);

            var header = new Label
            {
                Text = "Station Setup",
                Font = new Font("Segoe UI", 14.5f, FontStyle.Bold),
                ForeColor = Theme.Bone,
                Location = new Point(72, 22),
                AutoSize = true
            };
            Theme.EnableDrag(header, this);

            var sub = new Label
            {
                Text = "Rates & shop sync come from your Owner Dashboard.",
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = Theme.Stone,
                Location = new Point(73, 48),
                AutoSize = true
            };
            Theme.EnableDrag(sub, this);

            var closeBtn = new Label
            {
                Text = "✕",
                Font = new Font("Segoe UI", 10.5f),
                ForeColor = Theme.Ash,
                TextAlign = ContentAlignment.MiddleCenter,
                Size = new Size(32, 32),
                Location = new Point(Width - 44, 16),
                Cursor = Cursors.Hand
            };
            closeBtn.MouseEnter += (s, e) => closeBtn.ForeColor = Theme.Bone;
            closeBtn.MouseLeave += (s, e) => closeBtn.ForeColor = Theme.Ash;
            closeBtn.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };

            Controls.Add(new Label
            {
                Text = "STATION / PC NAME",
                Font = new Font("Segoe UI", 7.8f, FontStyle.Bold),
                ForeColor = Theme.Stone,
                Location = new Point(26, 88),
                AutoSize = true
            });
            var pcNameWrap = Theme.CreateStyledInput("PC-1", isPassword: false, width: 372, out pcNameBox);
            pcNameWrap.Location = new Point(26, 108);

            Controls.Add(new Label
            {
                Text = $"MASTER OWNER PIN ({SecurityHelper.MinPinLength}+ CHARACTERS)",
                Font = new Font("Segoe UI", 7.8f, FontStyle.Bold),
                ForeColor = Theme.Stone,
                Location = new Point(26, 168),
                AutoSize = true
            });
            var pinWrap = Theme.CreateStyledInput("", isPassword: true, width: 372, out pinBox);
            pinWrap.Location = new Point(26, 188);

            Controls.Add(new Label
            {
                Text = "PAIRING CODE (OWNER DASHBOARD > ADD PC)",
                Font = new Font("Segoe UI", 7.8f, FontStyle.Bold),
                ForeColor = Theme.Stone,
                Location = new Point(26, 248),
                AutoSize = true
            });
            var codeWrap = Theme.CreateStyledInput("", isPassword: false, width: 372, out codeBox);
            codeWrap.Location = new Point(26, 268);

            var saveBtn = Theme.CreatePillButton("Save & Start Station", 372, 44, isBonePrimary: true, SubmitSetup);
            saveBtn.Location = new Point(26, 334);

            KeyPreview = true;
            KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) SubmitSetup();
                else if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
            };

            Controls.AddRange(new Control[] { badge, header, sub, closeBtn, pcNameWrap, pinWrap, codeWrap, saveBtn });
        }

        private async void SubmitSetup()
        {
            if (submitting) return;
            if (string.IsNullOrWhiteSpace(pcNameBox.Text))
            {
                MessageBox.Show("Please enter a Station / PC Name.", "Missing PC Name",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string pin = pinBox.Text.Trim();
            if (pin.Length < SecurityHelper.MinPinLength || pin.Contains('+'))
            {
                MessageBox.Show($"The PIN needs at least {SecurityHelper.MinPinLength} characters and cannot contain '+'.",
                    "Weak PIN", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            submitting = true;
            string pcName = pcNameBox.Text.Trim();
            var (status, body) = await Api.CallAsync("enroll_pc", new { p_code = codeBox.Text.Trim(), p_pc_name = pcName });
            submitting = false;
            if (IsDisposed) return;

            string token = "";
            string error = "Could not reach the server. Check the internet connection.";
            if (Api.IsOk(status))
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.GetProperty("ok").GetBoolean())
                    token = doc.RootElement.GetProperty("token").GetString() ?? "";
                else
                    error = doc.RootElement.GetProperty("error").GetString() ?? error;
            }
            if (token == "")
            {
                MessageBox.Show(error, "Pairing Failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            Config = new AppConfig { PcName = pcName, PcToken = token, OwnerPinHash = SecurityHelper.HashPin(pin) };
            DialogResult = DialogResult.OK;
            Close();
        }
    }

    // The small timer in the corner. It never takes the keyboard from a game.
    internal sealed class TimerPill : Form
    {
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int w, int h, uint flags);

        private readonly System.Windows.Forms.Timer topTimer = new() { Interval = 200 };

        public TimerPill()
        {
            DoubleBuffered = true;
            topTimer.Tick += (s, e) => KeepOnTop();
            topTimer.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) topTimer.Dispose();
            base.Dispose(disposing);
        }

        // Repeated all the time, because a game can put itself on top or make the screen smaller
        private void KeepOnTop()
        {
            if (!Visible) return;
            var screen = LockGuard.MainScreen();
            // It may be dragged to another monitor, but never left where no monitor is
            bool onAnyScreen = screen.Contains(Bounds) || Screen.AllScreens.Any(s => !s.Primary && s.Bounds.IntersectsWith(Bounds));
            Point place = onAnyScreen ? Location : new Point(screen.Right - Width - 14, 14);
            SetWindowPos(Handle, new IntPtr(-1), place.X, place.Y, 0, 0, 0x0001 | 0x0010 | 0x0040); // Keep size, no focus, show
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.ExStyle |= 0x08000000 | 0x00000008 | 0x00000080; // No focus, topmost, hidden from Alt+Tab
                return p;
            }
        }
    }

    // Thin flashing line along the top edge of the screen with a small text under it. It never takes the
    // keyboard, and clicks go through it, so it does not get in the way of a game.
    internal sealed class TimeWarning : Form
    {
        private const int LineHeight = 5;
        private const int TextHeight = 22;
        private readonly System.Windows.Forms.Timer flashTimer = new() { Interval = 500 };
        private readonly Font textFont = new("Segoe UI", 9f, FontStyle.Bold);
        private readonly Color color;
        private readonly Func<string> getText;
        private int flashesLeft;
        private int textWidth;
        public bool LastMinute { get; }
        public string Message { get; private set; } = "";

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int w, int h, uint flags);

        public TimeWarning(Color lineColor, int seconds, Func<string> text, bool lastMinute = false)
        {
            color = lineColor;
            getText = text;
            LastMinute = lastMinute;
            flashesLeft = seconds * 2;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            DoubleBuffered = true;
            BackColor = Theme.Graphite;
            StartPosition = FormStartPosition.Manual;
            Opacity = 0.99;
            flashTimer.Tick += (s, e) =>
            {
                if (--flashesLeft <= 0) { Dispose(); return; }
                UpdateLine();
            };
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            UpdateLine();
            flashTimer.Start();
        }

        // Moved to the front on every flash, because a game can put itself on top. Flag 0x10 = do not take focus.
        private void UpdateLine()
        {
            var screen = LockGuard.MainScreen();
            Message = getText();
            int width = TextRenderer.MeasureText(Message, textFont).Width + 16;
            SetWindowPos(Handle, new IntPtr(-1), screen.X, screen.Y, screen.Width, LineHeight + TextHeight, 0x10);
            if (width != textWidth)
            {
                // Only the line and the text exist; the rest of the window is cut away
                textWidth = width;
                var shape = new Region(new Rectangle(0, 0, screen.Width, LineHeight));
                shape.Union(TextArea(screen.Width));
                Region?.Dispose();
                Region = shape;
            }
            Invalidate();
        }

        private Rectangle TextArea(int screenWidth) => new((screenWidth - textWidth) / 2, LineHeight, textWidth, TextHeight);

        protected override void OnPaint(PaintEventArgs e)
        {
            // Only the line flashes, so the text stays readable
            using var line = new SolidBrush(flashesLeft % 2 == 0 ? color : Theme.Graphite);
            e.Graphics.FillRectangle(line, 0, 0, Width, LineHeight);
            TextRenderer.DrawText(e.Graphics, Message, textFont, TextArea(Width), color,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.ExStyle |= 0x08000000 | 0x00000008 | 0x00000080 | 0x00080000 | 0x00000020; // No focus, topmost, hidden from Alt+Tab, click-through
                return p;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { flashTimer.Dispose(); textFont.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // Shown after the owner PIN: turn Pisonet on or off, pair again or uninstall
    public class OwnerMenu : Form
    {
        public string? Action { get; private set; }

        public OwnerMenu()
        {
            Text = "Pisonet Owner Menu";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.None;
            TopMost = true;
            BackColor = Theme.Surface;
            ForeColor = Theme.Bone;
            Font = new Font("Segoe UI", 9.5f);
            Load += (s, e) => Theme.ApplyWin11RoundedCorners(this);
            Paint += (s, e) =>
            {
                using var pen = new Pen(Theme.Border, 1f);
                e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            };
            Theme.EnableDrag(this, this);

            Controls.Add(new Label
            {
                Text = "Owner Menu",
                Font = new Font("Segoe UI", 13, FontStyle.Bold),
                Location = new Point(24, 20),
                AutoSize = true
            });
            Controls.Add(new Label
            {
                Text = StopFlag.StoppedThisBoot() ? "Pisonet is off until this PC restarts." : "Pisonet is not running.",
                ForeColor = Theme.Stone,
                Font = new Font("Segoe UI", 8.6f),
                Location = new Point(25, 48),
                AutoSize = true
            });

            int y = 82;
            void AddButton(string text, string? action, bool primary = false)
            {
                var button = Theme.CreatePillButton(text, 328, 40, primary, () => { Action = action; Close(); });
                button.Location = new Point(24, y);
                Controls.Add(button);
                y += 50;
            }
            bool isUpdate = !Installer.RunningFromInstallFolder && File.Exists(Installer.InstalledExe);
            AddButton(isUpdate ? "Update and lock this PC" : "Turn on and lock this PC", "--turn-on", primary: true);
            AddButton("Turn off for maintenance", "--turn-off");
            AddButton("Pair again or change PIN", "--setup");
            AddButton("Uninstall Pisonet", "--uninstall");
            AddButton("Close", null);
            ClientSize = new Size(376, y + 14);

            KeyPreview = true;
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        }

        internal static bool AskPin(AppConfig config)
        {
            for (int left = 4; left >= 0; left--)
            {
                string? pin = LockForm.ShowPinDialog(null, "Enter your PIN to open the owner menu:");
                if (string.IsNullOrEmpty(pin)) return false;
                if (SecurityHelper.VerifyPin(pin, config)) return true;
                MessageBox.Show(left > 0 ? $"Incorrect Owner PIN ({left} attempts left)." : "Too many wrong PIN attempts.",
                    "Access Denied", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return false;
        }
    }

    // Fullscreen Graphite & Bone Lockscreen + Frosted Blurry Game Showcase Dock + Compact Floating Timer Pill
    public class LockForm : Form
    {
        private readonly AppConfig config;
        private readonly bool previewMode;

        private bool allowClose = false;
        private bool isActive = false;
        private bool isPending = false;
        private bool isPolling = false;
        private int secondsLeft = 0;
        private int countdownSeconds = 0;
        private long grantedSeen = -1;          // -1 until the first successful poll
        private bool pinUnlockUnreported = false;

        // Client-side rate limiting & brute-force protection
        private DateTimeOffset lastRequestAt = DateTimeOffset.MinValue;
        private int failedPinAttempts = 0;
        private bool pinBoxOpen = false;
        private DateTimeOffset pinLockedUntil = DateTimeOffset.MinValue;

        private Panel centerCard = null!;
        private Label statusBadge = null!;
        private Label titleLabel = null!;
        private Label rateLabel = null!;
        private Label statusLabel = null!;
        private Label countdownLabel = null!;
        private readonly List<TimeTileButton> presetTiles = new();
        private Label ownerBtn = null!;

        // Single combined crossover gaming background collage + smooth bottom blur fade
        private Image? lockBgImage;
        private Bitmap? lockBgRendered;

        // Compact smooth HUD pill (no +m button)
        private TimerPill overlayForm = null!;
        private TimeWarning? timeWarning;
        private NotifyIcon trayIcon = null!;

        private readonly LockGuard? guard;
        private readonly Mutex? stationMutex;
        private readonly System.Windows.Forms.Timer? guardianTimer;
        private readonly System.Windows.Forms.Timer tickTimer;
        private readonly System.Windows.Forms.Timer pollTimer;

        public LockForm(AppConfig cfg, bool isPreview = false)
        {
            config = cfg;
            previewMode = isPreview;
            allowClose = isPreview;

            if (!previewMode)
            {
                Api.SetPcToken(config.PcToken);
                try { stationMutex = new Mutex(true, Watchdog.StationMutex); }
                catch (UnauthorizedAccessException) { }

                // If the watchdog process is killed, bring it back so the lock keeps restarting
                guardianTimer = new System.Windows.Forms.Timer { Interval = 3000 };
                guardianTimer.Tick += (s, e) =>
                {
                    if (!allowClose && !Watchdog.IsHeld(Watchdog.WatchdogMutex))
                    {
                        try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--start") { UseShellExecute = false }); }
                        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException) { }
                    }
                };
                guardianTimer.Start();
            }

            DoubleBuffered = true;
            BackColor = Theme.Graphite;
            ForeColor = Theme.Bone;

            if (previewMode)
            {
                Text = $"Pisonet — {config.PcName} (Preview)";
                FormBorderStyle = FormBorderStyle.Sizable;
                StartPosition = FormStartPosition.CenterScreen;
                Size = new Size(1060, 820);
                TopMost = false;
            }
            else
            {
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                LockGuard.FillMainScreen(this);
                TopMost = true;
                ShowInTaskbar = false;
            }

            BuildUI();
            BuildOverlay();
            BuildTrayIcon();
            LoadLockBackground();

            Resize += (s, e) =>
            {
                CenterCard();
                RebuildLockBackground();
                Invalidate();
            };

            // Re-assert lockscreen focus if someone attempts Alt+Tab while locked
            Deactivate += (s, e) =>
            {
                if (!isActive && !previewMode && Visible && Form.ActiveForm == null)
                {
                    TopMost = true;
                    BringToFront();
                }
            };

            FormClosing += (s, e) =>
            {
                if (!allowClose)
                {
                    e.Cancel = true;
                }
                else
                {
                    guardianTimer?.Dispose();
                    stationMutex?.Dispose();
                    guard?.Dispose();
                    trayIcon.Visible = false;
                    trayIcon.Dispose();
                    overlayForm.Close();
                    lockBgRendered?.Dispose();
                    lockBgImage?.Dispose();
                }
            };

            if (!previewMode) guard = new LockGuard(this, () => !isActive && !allowClose, () => pinBoxOpen);

            tickTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            tickTimer.Tick += TickTimer_Tick;
            tickTimer.Start();

            pollTimer = new System.Windows.Forms.Timer { Interval = 2500 };
            pollTimer.Tick += async (s, e) => await PollSupabase();

            if (!previewMode)
            {
                pollTimer.Start();
                _ = PollSupabase();
            }
        }

        private void LoadLockBackground()
        {
            // Built into the EXE. The stream must stay open as long as the image is used.
            var stream = typeof(LockForm).Assembly.GetManifestResourceStream("lockscreen_bg.png");
            if (stream != null) lockBgImage = Image.FromStream(stream);
            RebuildLockBackground();
        }

        private void RebuildLockBackground()
        {
            lockBgRendered?.Dispose();
            lockBgRendered = null;
            if (lockBgImage == null || ClientSize.Width < 300 || ClientSize.Height < 300) return;

            int w = ClientSize.Width;
            int h = ClientSize.Height;

            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;

                // Pure Graphite #141413 canvas
                g.Clear(Theme.Graphite);

                // Scale flush to full screen width (x=0 to w) anchored at bottom so left/right edges never show a vertical cut
                float scale = (float)w / lockBgImage.Width;
                int drawW = w;
                int drawH = (int)(lockBgImage.Height * scale);
                int drawX = 0;
                int drawY = h - drawH;

                g.DrawImage(
                    lockBgImage,
                    new Rectangle(drawX, drawY, drawW, drawH),
                    0, 0, lockBgImage.Width, lockBgImage.Height,
                    GraphicsUnit.Pixel);
            }

            lockBgRendered = bmp;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (lockBgRendered != null)
            {
                e.Graphics.DrawImageUnscaled(lockBgRendered, 0, 0);
            }
        }

        private void BuildUI()
        {
            int min = config.MinimumMinutes;

            centerCard = new Panel
            {
                Size = new Size(532, 576),
                BackColor = Color.Transparent
            };
            centerCard.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var rect = new Rectangle(1, 1, centerCard.Width - 3, centerCard.Height - 3);
                using var path = Theme.CreateRoundedRect(rect, 18);
                using var bg = new SolidBrush(Theme.Surface);
                e.Graphics.FillPath(bg, path);

                Color border = isPending ? Theme.Ochre : Theme.Border;
                using var pen = new Pen(border, 1.2f);
                e.Graphics.DrawPath(pen, path);
            };

            statusBadge = new Label
            {
                Text = "●  LOCKED",
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                ForeColor = Theme.Stone,
                BackColor = Theme.SurfaceAlt,
                TextAlign = ContentAlignment.MiddleCenter,
                Size = new Size(140, 26),
                Location = new Point((centerCard.Width - 140) / 2, 24)
            };

            titleLabel = new Label
            {
                Text = config.PcName,
                Font = new Font("Segoe UI", 26, FontStyle.Bold),
                ForeColor = Theme.Bone,
                TextAlign = ContentAlignment.MiddleCenter,
                Location = new Point(20, 56),
                Size = new Size(492, 44)
            };

            rateLabel = new Label
            {
                Text = $"{config.CurrencySymbol}1 = {config.MinutesPerPeso} min   ·   Minimum {min} min ({Theme.FormatPrice(min, config)})",
                Font = new Font("Segoe UI", 9.5f),
                ForeColor = Theme.Stone,
                TextAlign = ContentAlignment.MiddleCenter,
                Location = new Point(20, 104),
                Size = new Size(492, 22)
            };

            statusLabel = new Label
            {
                Text = "Choose your time below, then pay at the counter.",
                Font = new Font("Segoe UI", 9.5f),
                ForeColor = Theme.Ash,
                TextAlign = ContentAlignment.MiddleCenter,
                Location = new Point(20, 130),
                Size = new Size(492, 24)
            };

            countdownLabel = new Label
            {
                Text = "",
                Font = new Font("Consolas", 20, FontStyle.Bold),
                ForeColor = Theme.Ochre,
                TextAlign = ContentAlignment.MiddleCenter,
                Location = new Point(20, 154),
                Size = new Size(492, 32)
            };

            ownerBtn = new Label
            {
                Text = "Owner PIN",
                Size = new Size(120, 28),
                Location = new Point((centerCard.Width - 120) / 2, 0),
                ForeColor = Theme.Ash,
                BackColor = Theme.Surface,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            ownerBtn.MouseEnter += (s, e) => ownerBtn.ForeColor = Theme.Bone;
            ownerBtn.MouseLeave += (s, e) => ownerBtn.ForeColor = Theme.Ash;
            ownerBtn.Click += OwnerBtn_Click;

            centerCard.Controls.AddRange(new Control[]
            {
                statusBadge, titleLabel, rateLabel, statusLabel, countdownLabel, ownerBtn
            });

            Controls.Add(centerCard);
            RebuildPresetArea();
        }

        // Builds one tile per configured preset in a 2-column grid, then positions
        // the Owner PIN link and the card height to fit however many presets there are.
        private void RebuildPresetArea()
        {
            foreach (var old in presetTiles) { centerCard.Controls.Remove(old); old.Dispose(); }
            presetTiles.Clear();

            int[] mins = config.Presets is { Length: > 0 } ? config.Presets : new[] { 20, 40, 60, 80 };
            const int top = 194, colW = 236;
            bool compact = mins.Length > 6; // Keeps the card on 768-pixel-high screens
            int tileH = compact ? 54 : 72, rowH = tileH + 10;
            for (int i = 0; i < mins.Length; i++)
            {
                int m = mins[i];
                var tile = new TimeTileButton(m, FormatDuration(m), Theme.FormatPrice(m, config), m >= 60 && !compact ? $"{m} min" : "")
                {
                    Height = tileH,
                    Location = new Point(40 + (i % 2) * colW, top + (i / 2) * rowH)
                };
                tile.TileClicked += async (s, e) => await RequestTimeAsync(tile.Minutes);
                presetTiles.Add(tile);
                centerCard.Controls.Add(tile);
                tile.BringToFront();
            }

            int rows = (mins.Length + 1) / 2;
            ownerBtn.Location = new Point((centerCard.Width - ownerBtn.Width) / 2, top + rows * rowH + 6);
            centerCard.Height = ownerBtn.Bottom + 18;
            centerCard.Invalidate(); // Redraw the whole border, not just the newly added part
            CenterCard();
        }

        private static string FormatDuration(int mins)
        {
            int h = mins / 60, m = mins % 60;
            if (h > 0 && m > 0) return $"{h}h {m}m";
            if (h > 0) return $"{h} hour" + (h > 1 ? "s" : "");
            return $"{m} min";
        }

        private void CenterCard()
        {
            if (centerCard == null) return;
            // Position card so top ~30% sits in Graphite upper zone, lower ~70% overlaps artwork,
            // and the bottom foreground characters stay visible below the card
            int targetY = Math.Max(20, (int)(ClientSize.Height * 0.16f));
            if (targetY + centerCard.Height > ClientSize.Height - 20)
            {
                targetY = Math.Max(16, (ClientSize.Height - centerCard.Height) / 2);
            }
            centerCard.Location = new Point(
                Math.Max(0, (ClientSize.Width - centerCard.Width) / 2),
                targetY);
        }

        // Ultra-compact, smooth Graphite & Bone floating corner timer pill (no +m button)
        private void BuildOverlay()
        {
            var workingArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);

            overlayForm = new TimerPill
            {
                FormBorderStyle = FormBorderStyle.None,
                ShowInTaskbar = false,
                Size = new Size(122, 34),
                BackColor = Theme.Surface,
                Opacity = 0.94,
                StartPosition = FormStartPosition.Manual,
                Location = new Point(workingArea.Right - 136, 14)
            };

            overlayForm.Load += (s, e) => Theme.ApplyWin11RoundedCorners(overlayForm, smallRadius: true);
            Theme.EnableDrag(overlayForm, overlayForm);

            overlayForm.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                var rect = new Rectangle(0, 0, overlayForm.Width - 1, overlayForm.Height - 1);
                using var bg = new SolidBrush(Theme.Surface);
                e.Graphics.FillRectangle(bg, rect);

                Color dotColor = secondsLeft <= 60
                    ? Theme.Terracotta
                    : (secondsLeft <= 300 ? Theme.Ochre : Theme.Sage);
                Color borderColor = secondsLeft <= 60 ? Theme.Terracotta : Theme.Border;

                using var pen = new Pen(borderColor, 1f);
                e.Graphics.DrawRectangle(pen, rect);

                using var dotBrush = new SolidBrush(dotColor);
                e.Graphics.FillEllipse(dotBrush, 11, 13, 7, 7);

                using var pcFont = new Font("Segoe UI", 8f, FontStyle.Bold);
                using var stoneBrush = new SolidBrush(Theme.Stone);
                e.Graphics.DrawString(config.PcName, pcFont, stoneBrush, new PointF(24, 10));

                TimeSpan t = TimeSpan.FromSeconds(Math.Max(0, secondsLeft));
                string timeText = $"{(int)t.TotalMinutes:D2}:{t.Seconds:D2}";
                using var timeFont = new Font("Consolas", 11.5f, FontStyle.Bold);
                using var timeBrush = new SolidBrush(secondsLeft <= 60 ? Theme.Terracotta : Theme.Bone);
                var ts = e.Graphics.MeasureString(timeText, timeFont);
                e.Graphics.DrawString(timeText, timeFont, timeBrush,
                    new PointF(overlayForm.Width - ts.Width - 10, (overlayForm.Height - ts.Height) / 2f));
            };
        }

        private void BuildTrayIcon()
        {
            var menu = new ContextMenuStrip();
            var pinItem = new ToolStripMenuItem("Owner PIN Access");
            pinItem.Click += OwnerBtn_Click;

            menu.Items.Add(pinItem);

            trayIcon = new NotifyIcon
            {
                Icon = SystemIcons.Shield,
                Text = $"Pisonet — {config.PcName} (Locked)",
                ContextMenuStrip = menu,
                Visible = true
            };
        }

        private void SyncShopSettings(PcState s)
        {
            string sym = string.IsNullOrWhiteSpace(s.currency_symbol) ? "₱" : s.currency_symbol;
            int mpp = Math.Max(1, s.minutes_per_peso);
            int min = Math.Max(1, s.min_minutes);

            int[] presets = (s.preset_minutes ?? Array.Empty<int>())
                .Where(m => m is >= 1 and <= 480).Distinct().OrderBy(m => m).ToArray();
            if (presets.Length == 0) presets = new[] { 20, 40, 60, 80 };

            if (config.CurrencySymbol == sym &&
                config.MinutesPerPeso == mpp &&
                config.MinimumMinutes == min &&
                config.Presets.SequenceEqual(presets))
            {
                return;
            }

            config.CurrencySymbol = sym;
            config.MinutesPerPeso = mpp;
            config.MinimumMinutes = min;
            config.Presets = presets;

            ApplyPricingToUI();
        }

        private void ApplyPricingToUI()
        {
            int min = config.MinimumMinutes;

            rateLabel.Text = $"{config.CurrencySymbol}1 = {config.MinutesPerPeso} min   ·   Minimum {min} min ({Theme.FormatPrice(min, config)})";
            RebuildPresetArea();
        }

        private static async Task<bool> ReportAsync(string status)
        {
            var (code, _) = await Api.CallAsync("pc_report", new { p_status = status });
            return Api.IsOk(code);
        }

        private async Task RequestTimeAsync(int minutes)
        {
            // Client-side 5-second anti-spam cooldown
            double sinceLast = (DateTimeOffset.UtcNow - lastRequestAt).TotalSeconds;
            if (sinceLast < 5)
            {
                int wait = (int)Math.Ceiling(5 - sinceLast);
                statusLabel.Text = $"Please wait {wait}s before sending another request.";
                statusLabel.ForeColor = Theme.Ochre;
                return;
            }
            lastRequestAt = DateTimeOffset.UtcNow;

            if (minutes < config.MinimumMinutes)
            {
                minutes = config.MinimumMinutes;
            }

            string priceStr = Theme.FormatPrice(minutes, config);
            bool ok = previewMode || Api.IsOk((await Api.CallAsync("request_pc_time", new { p_minutes = minutes })).Status);

            if (!ok)
            {
                statusLabel.Text = "Request not sent — please wait a minute and try again.";
                statusLabel.ForeColor = Theme.Terracotta;
                return;
            }

            isPending = true;
            statusBadge.Text = "●  PENDING";
            statusBadge.ForeColor = Theme.Ochre;
            statusLabel.Text = $"Requested {minutes} min ({priceStr}) — pay the owner to unlock.";
            statusLabel.ForeColor = Theme.Bone;
            countdownSeconds = 300;
            centerCard.Invalidate();
        }

        private async Task PollSupabase()
        {
            if (isPolling) return;
            isPolling = true;

            try
            {
                // Null means "just started": the server answers with paid time to give back after a crash or restart
                int? secondsToReport = isActive ? Math.Max(0, secondsLeft) : (grantedSeen < 0 ? null : 0);
                bool wasPending = isPending; // A reply asked for before the request cannot mean it was declined
                var (code, body) = await Api.CallAsync("pc_poll", new { p_seconds_left = secondsToReport });
                if (code is 401 or 403)
                {
                    statusLabel.Text = "This PC is not paired. Owner: enter your PIN and choose Pair again.";
                    statusLabel.ForeColor = Theme.Terracotta;
                    return;
                }
                if (!Api.IsOk(code)) return;

                var pc = JsonSerializer.Deserialize<PcState>(body);
                if (pc == null) return;
                SyncShopSettings(pc);

                // First contact after start: old approvals and commands belong to the previous session
                if (grantedSeen < 0)
                {
                    if (!isActive && secondsToReport == null && pc.resume_seconds > 0)
                    {
                        grantedSeen = pc.granted_total;
                        secondsLeft = pc.resume_seconds;
                        UnlockScreen();
                        return;
                    }
                    if (isActive || await ReportAsync("LOCKED")) grantedSeen = pc.granted_total;
                    return;
                }

                // An owner PIN unlock must reach the server first, or its old LOCKED state would lock us again
                if (pinUnlockUnreported)
                {
                    if (await ReportAsync("ACTIVE")) pinUnlockUnreported = false;
                    return;
                }

                if (pc.status == "SHUTDOWN")
                {
                    await ReportAsync("LOCKED");
                    TriggerShutdown();
                    return;
                }

                long addedMinutes = pc.granted_total - grantedSeen;
                grantedSeen = pc.granted_total;

                if (pc.status == "LOCKED")
                {
                    if (isActive)
                    {
                        LockScreenNow();
                    }
                    else if (isPending && wasPending)
                    {
                        isPending = false;
                        countdownSeconds = 0;
                        countdownLabel.Text = "";
                        statusBadge.Text = "●  LOCKED";
                        statusBadge.ForeColor = Theme.Stone;
                        statusLabel.Text = "Request declined. Choose your time again.";
                        statusLabel.ForeColor = Theme.Ash;
                        centerCard.Invalidate();
                    }
                    return;
                }

                if (addedMinutes > 0)
                {
                    bool extended = isActive;
                    secondsLeft += (int)addedMinutes * 60;
                    UnlockScreen();
                    if (extended)
                        ShowNotice(new TimeWarning(Color.LimeGreen, 10, () => $"+{FormatDuration((int)addedMinutes)} added.  Time left {TimeLeftText()}"));
                }
            }
            catch { }
            finally
            {
                isPolling = false;
            }
        }

        private void UnlockScreen()
        {
            isActive = true;
            isPending = false;
            countdownSeconds = 0;
            countdownLabel.Text = "";
            Hide();
            guard?.RestoreMinimizedApp();
            overlayForm.Show();
            UpdateOverlayText();
        }

        private void LockScreenNow()
        {
            isActive = false;
            pinUnlockUnreported = false;
            isPending = false;
            secondsLeft = 0;
            timeWarning?.Dispose();
            overlayForm.Hide();
            guard?.MinimizeFullScreenApp();
            if (!previewMode) LockGuard.FillMainScreen(this);
            Show();
            if (!previewMode)
            {
                TopMost = true;
                Activate();
                BringToFront();
            }
            trayIcon.Text = $"Pisonet — {config.PcName} (Locked)";
            countdownSeconds = 0;
            countdownLabel.Text = "";
            statusBadge.Text = "●  LOCKED";
            statusBadge.ForeColor = Theme.Stone;
            statusLabel.Text = "Choose your time below, then pay at the counter.";
            statusLabel.ForeColor = Theme.Ash;
            centerCard.Invalidate();
        }

        private void TickTimer_Tick(object? sender, EventArgs e)
        {
            if (isActive)
            {
                secondsLeft--;
                UpdateOverlayText();
                if (secondsLeft <= 0)
                {
                    LockScreenNow(); // Back to the time selection
                    if (!previewMode) _ = ReportAsync("GRACE"); // The dashboard shows that the time is up
                }
                else if (secondsLeft == 300) ShowTimeWarning(lastMinute: false);
                else if (secondsLeft == 60) ShowTimeWarning(lastMinute: true);
                else if (secondsLeft > 60 && timeWarning is { LastMinute: true }) timeWarning.Dispose(); // Time was added
            }
            else
            {
                if (!previewMode && !Visible)
                {
                    Show();
                    TopMost = true;
                }

                if (countdownSeconds > 0)
                {
                    countdownSeconds--;
                    TimeSpan t = TimeSpan.FromSeconds(countdownSeconds);
                    countdownLabel.Text = $"{t.Minutes:D2}:{t.Seconds:D2}";

                    if (countdownSeconds <= 0)
                    {
                        isPending = false;
                        statusBadge.Text = "●  LOCKED";
                        statusBadge.ForeColor = Theme.Stone;
                        statusLabel.Text = "Payment expired. Choose your time again.";
                        statusLabel.ForeColor = Theme.Ash;
                        countdownLabel.Text = "";
                        centerCard.Invalidate();
                        if (!previewMode)
                        {
                            _ = ReportAsync("LOCKED");
                        }
                    }
                }
            }
        }

        private void ShowTimeWarning(bool lastMinute) => ShowNotice(lastMinute
            ? new TimeWarning(Color.Red, 62, () => $"Time left {TimeLeftText()}", lastMinute: true)
            : new TimeWarning(Color.Orange, 10, () => $"Time left {TimeLeftText()}"));

        private void ShowNotice(TimeWarning notice)
        {
            timeWarning?.Dispose();
            timeWarning = notice;
            timeWarning.Show();
            System.Media.SystemSounds.Exclamation.Play(); // Also heard inside a full-screen game
        }

        private string TimeLeftText()
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, secondsLeft));
            return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:D2}:{t.Seconds:D2}" : $"{t.Minutes}:{t.Seconds:D2}";
        }

        private void UpdateOverlayText()
        {
            TimeSpan t = TimeSpan.FromSeconds(Math.Max(0, secondsLeft));
            string formatted = $"{(int)t.TotalMinutes:D2}:{t.Seconds:D2}";
            overlayForm.Invalidate();
            trayIcon.Text = $"Pisonet — {config.PcName} ({formatted} left)";
        }

        private void OwnerBtn_Click(object? sender, EventArgs e)
        {
            if (pinLockedUntil > DateTimeOffset.UtcNow)
            {
                int secs = (int)Math.Ceiling((pinLockedUntil - DateTimeOffset.UtcNow).TotalSeconds);
                MessageBox.Show($"Too many wrong PIN attempts. Try again in {secs}s.",
                    "PIN Locked", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string? input = PromptOwnerPin();
            if (string.IsNullOrWhiteSpace(input)) return;

            int plusIdx = input.IndexOf('+');
            string pinPart = plusIdx >= 0 ? input.Substring(0, plusIdx) : input;

            if (!SecurityHelper.VerifyPin(pinPart, config))
            {
                failedPinAttempts++;
                if (failedPinAttempts >= 5)
                {
                    pinLockedUntil = DateTimeOffset.UtcNow.AddSeconds(60);
                    failedPinAttempts = 0;
                    MessageBox.Show("5 failed attempts — Owner PIN locked for 60 seconds.",
                        "PIN Locked", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                else
                {
                    MessageBox.Show($"Incorrect Owner PIN ({5 - failedPinAttempts} attempts left).",
                        "Access Denied", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                return;
            }

            failedPinAttempts = 0;

            if (plusIdx < 0)
            {
                MenuPolicy.ApplyToCurrentUser(false);             // Settings & Task Manager back for the owner
                StopFlag.MarkStopped();                           // Stays off until the PC restarts
                Environment.ExitCode = Watchdog.StopExitCode;     // Tells the watchdog not to reopen it
                allowClose = true;
                trayIcon.Visible = false;
                trayIcon.Dispose();
                overlayForm.Close();
                Application.Exit();
            }
            else if (int.TryParse(input.Substring(plusIdx + 1), out int mins) && mins > 0 && mins <= 480)
            {
                secondsLeft += mins * 60;
                pinUnlockUnreported = !previewMode;
                UnlockScreen();
            }
        }

        private string? PromptOwnerPin()
        {
            if (pinBoxOpen) return null;
            pinBoxOpen = true;
            try { return ShowPinDialog(this, "Enter PIN for the owner menu, or PIN+mins (yourpin+20):"); }
            finally { pinBoxOpen = false; }
        }

        internal static string? ShowPinDialog(IWin32Window? owner, string prompt)
        {
            using var dialog = new Form
            {
                Text = "Owner Access",
                Size = new Size(376, 206),
                StartPosition = FormStartPosition.CenterScreen,
                FormBorderStyle = FormBorderStyle.None,
                TopMost = true,
                BackColor = Theme.Surface,
                ForeColor = Theme.Bone,
                Font = new Font("Segoe UI", 9.5f)
            };

            dialog.Load += (s, e) => Theme.ApplyWin11RoundedCorners(dialog);
            dialog.Paint += (s, e) =>
            {
                using var pen = new Pen(Theme.Border, 1f);
                e.Graphics.DrawRectangle(pen, 0, 0, dialog.Width - 1, dialog.Height - 1);
            };

            var title = new Label
            {
                Text = "Master Owner PIN",
                Font = new Font("Segoe UI", 13, FontStyle.Bold),
                ForeColor = Theme.Bone,
                Location = new Point(24, 20),
                AutoSize = true
            };

            var label = new Label
            {
                Text = prompt,
                ForeColor = Theme.Stone,
                Font = new Font("Segoe UI", 8.6f),
                Location = new Point(24, 48),
                AutoSize = true
            };

            var inputWrap = Theme.CreateStyledInput("", isPassword: true, width: 328, out var textBox);
            inputWrap.Location = new Point(24, 78);

            var confirmBtn = Theme.CreatePillButton("Confirm", 158, 40, isBonePrimary: true, () =>
            {
                dialog.DialogResult = DialogResult.OK;
                dialog.Close();
            });
            confirmBtn.Location = new Point(24, 140);

            var cancelBtn = Theme.CreatePillButton("Cancel", 158, 40, isBonePrimary: false, () =>
            {
                dialog.DialogResult = DialogResult.Cancel;
                dialog.Close();
            });
            cancelBtn.Location = new Point(194, 140);

            dialog.KeyPreview = true;
            dialog.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { dialog.DialogResult = DialogResult.OK; dialog.Close(); }
                else if (e.KeyCode == Keys.Escape) { dialog.DialogResult = DialogResult.Cancel; dialog.Close(); }
            };

            dialog.Controls.AddRange(new Control[] { title, label, inputWrap, confirmBtn, cancelBtn });
            dialog.Shown += (s, e) => textBox.Focus();

            // Closes after 30 seconds without typing, so the keyboard does not stay open to customers
            using var idle = new System.Windows.Forms.Timer { Interval = 30_000 };
            idle.Tick += (s, e) => { dialog.DialogResult = DialogResult.Cancel; dialog.Close(); };
            textBox.TextChanged += (s, e) => { idle.Stop(); idle.Start(); };
            idle.Start();

            return dialog.ShowDialog(owner) == DialogResult.OK ? textBox.Text.Trim() : null;
        }

        // Only when the owner presses Shutdown in the dashboard
        private void TriggerShutdown()
        {
            Process.Start(new ProcessStartInfo("shutdown", "/s /f /t 0")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            });
        }
    }
}
