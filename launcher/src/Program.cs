// Titik masuk + aplikasi tray "Remote Desktop".
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

static class Tray
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "RemoteDesktopLauncher";
    static string AutostartOffFlag { get { return Path.Combine(Cfg.InstallDir, "autostart-off"); } }

    public static bool AutostartEnabled()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
            return k != null && k.GetValue(RunName) != null;
    }

    public static void SetAutostart(bool on)
    {
        try
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue(RunName, "\"" + Cfg.LauncherExe + "\" --tray");
                else k.DeleteValue(RunName, false);
            }
            if (on) File.Delete(AutostartOffFlag);
            else File.WriteAllText(AutostartOffFlag, "");
        }
        catch { }
    }

    // Default aktif, kecuali user pernah mematikannya lewat menu.
    public static void EnsureAutostartDefault()
    {
        if (!File.Exists(AutostartOffFlag)) SetAutostart(true);
    }

    // Ikon tray sendiri: monitor graphite + titik status (hijau = service RustDesk jalan).
    public static Icon MakeIcon(bool online)
    {
        using (var bmp = new Bitmap(32, 32))
        {
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (var path = new GraphicsPath())
                {
                    int r = 8;
                    path.AddArc(0, 0, r * 2, r * 2, 180, 90);
                    path.AddArc(31 - r * 2, 0, r * 2, r * 2, 270, 90);
                    path.AddArc(31 - r * 2, 31 - r * 2, r * 2, r * 2, 0, 90);
                    path.AddArc(0, 31 - r * 2, r * 2, r * 2, 90, 90);
                    path.CloseFigure();
                    using (var b = new SolidBrush(Color.FromArgb(0x23, 0x23, 0x25))) g.FillPath(b, path);
                }
                using (var pen = new Pen(Color.FromArgb(0xED, 0xED, 0xED), 2.5f))
                {
                    g.DrawRectangle(pen, 6, 7, 18, 12);
                    g.DrawLine(pen, 15, 19, 15, 23);
                    g.DrawLine(pen, 10, 24, 20, 24);
                }
                var dot = online ? Ui.Online : Color.FromArgb(0x85, 0x85, 0x8B);
                using (var ring = new SolidBrush(Color.FromArgb(0x23, 0x23, 0x25))) g.FillEllipse(ring, 19, 19, 13, 13);
                using (var b = new SolidBrush(dot)) g.FillEllipse(b, 21, 21, 9, 9);
            }
            return Icon.FromHandle(bmp.GetHicon());
        }
    }

    // Hentikan launcher lain dari folder instalasi (mis. sebelum file-nya diganti).
    public static void KillOtherLaunchers()
    {
        int me = Process.GetCurrentProcess().Id;
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Cfg.LauncherExe)))
        {
            try
            {
                if (p.Id != me && Util.SamePath(p.MainModule.FileName, Cfg.LauncherExe)) { p.Kill(); p.WaitForExit(5000); }
            }
            catch { }
        }
    }
}

class TrayApp : ApplicationContext
{
    readonly NotifyIcon tray = new NotifyIcon();
    readonly Control ui = new Control();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    readonly System.Windows.Forms.Timer statusTimer = new System.Windows.Forms.Timer();
    bool? lastOnline;

    void UpdateTrayStatus()
    {
        bool online = Util.ServiceHealthy();
        if (lastOnline == online) return;
        lastOnline = online;
        var old = tray.Icon;
        tray.Icon = Tray.MakeIcon(online);
        tray.Text = Cfg.AppName + (online ? " · siap diremote" : " · service RustDesk tidak berjalan");
        if (old != null) old.Dispose();
    }
    readonly ToolStripMenuItem versionItem;
    int busy;

    public TrayApp(EventWaitHandle activate, bool open, bool manual, bool allowSelfUpdate)
    {
        ui.CreateControl();
        var handle = ui.Handle; // pastikan handle ada untuk Invoke dari thread lain

        var menu = new ContextMenuStrip();
        menu.Items.Add("Buka RustDesk", null, delegate { OpenRustDesk(); });
        menu.Items.Add("Cek pembaruan", null, delegate { Check(false, true, true, false); });
        menu.Items.Add(new ToolStripSeparator());
        var autostart = new ToolStripMenuItem("Jalankan saat Windows mulai") { CheckOnClick = true };
        autostart.Click += delegate { Tray.SetAutostart(autostart.Checked); };
        menu.Items.Add(autostart);
        versionItem = new ToolStripMenuItem(VersionText()) { Enabled = false };
        menu.Items.Add(versionItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Keluar", null, delegate { ExitThread(); });
        menu.Opening += delegate { autostart.Checked = Tray.AutostartEnabled(); versionItem.Text = VersionText(); };

        tray.Icon = Tray.MakeIcon(Util.ServiceHealthy());
        tray.Text = Cfg.AppName;
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += delegate { OpenRustDesk(); };
        tray.BalloonTipClicked += delegate { Check(false, true, false, false); };
        tray.Visible = true;

        Tray.EnsureAutostartDefault();
        Util.EnsureUserShortcuts();

        // Cek berkala di latar belakang (launcher diperbarui diam-diam; update RustDesk hanya diberi tahu).
        // Titik status di ikon tray mengikuti service RustDesk (dicek tiap 30 detik, murah).
        statusTimer.Interval = 30 * 1000;
        statusTimer.Tick += delegate { UpdateTrayStatus(); };
        statusTimer.Start();

        timer.Interval = 24 * 60 * 60 * 1000;
        timer.Tick += delegate { Check(false, false, true, true); };
        timer.Start();

        // Shortcut dibuka lagi saat launcher sudah jalan → cek update + buka RustDesk.
        new Thread(() =>
        {
            while (true)
            {
                activate.WaitOne();
                try { ui.BeginInvoke((Action)(() => Check(true, false, true, false))); }
                catch { return; }
            }
        }) { IsBackground = true }.Start();

        Check(open, manual, allowSelfUpdate, !open && !manual);
    }

    static string VersionText()
    {
        var v = Util.OwnVersion();
        int b = Util.InstalledBuild();
        return "Versi " + v.Major + "." + v.Minor + "." + v.Build + " · RustDesk " + (Util.InstalledVersion() ?? "-")
            + (b > 0 ? " (build " + b + ")" : "");
    }

    static void OpenRustDesk()
    {
        Util.ApplyViewerDefaults();
        Util.StartRustDesk();
        // RustDesk bisa memunculkan ikon tray-nya lagi; singkirkan agar tetap satu ikon.
        new Thread(() => { Thread.Sleep(5000); Util.RemoveRustDeskTray(); }) { IsBackground = true }.Start();
    }

    void Ui(Action a) { ui.Invoke(a); }

    void Balloon(string title, string text)
    {
        Ui(() => tray.ShowBalloonTip(5000, title, text, ToolTipIcon.Info));
    }

    // open: buka RustDesk setelah cek. manual: dari menu (lapor hasil). background: tanpa UI/izin Admin.
    void Check(bool open, bool manual, bool allowSelfUpdate, bool background)
    {
        if (Interlocked.Exchange(ref busy, 1) == 1)
        {
            if (open) OpenRustDesk();
            return;
        }
        new Thread(() =>
        {
            try
            {
                var latestTask = Task.Run(() => Util.LatestRelease(15000));

                Util.RemoveRustDeskTray();
                string relaunch = "--updated" + (open ? "" : " --tray") + (manual ? " --check" : "");
                if (allowSelfUpdate && Util.SelfUpdate(relaunch)) { Ui(ExitThread); return; }

                if (!background) Ui(Program.EnsureMachineConfig);
                else if (!Util.ServiceHealthy())
                    Balloon("Service RustDesk tidak berjalan", "Klik di sini untuk memperbaiki (perlu izin Administrator).");

                string installed = Util.InstalledVersion();
                RustDeskRelease latest = latestTask.Result;
                if (Util.UpdateAvailable(latest, installed))
                {
                    if (background)
                        Balloon("Update RustDesk " + latest.Label + " tersedia", "Klik kanan ikon " + Cfg.AppName + " → Cek pembaruan.");
                    else
                    {
                        bool go = !Util.RustDeskWindowOpen();
                        if (!go && manual)
                            go = (bool)ui.Invoke((Func<bool>)(() => MessageBox.Show(
                                "RustDesk sedang terbuka. Sesi yang berjalan akan terputus saat update. Lanjutkan?",
                                Cfg.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes));
                        if (go) Ui(() => new UpdateForm(installed, latest).ShowDialog());
                    }
                }
                else if (manual)
                {
                    if (latest == null)
                        Balloon("Gagal memeriksa pembaruan", "Server update tidak bisa dihubungi. Coba lagi nanti.");
                    else
                        Balloon("Sudah versi terbaru", VersionText().Replace("Versi", "Launcher"));
                }

                Ui(() => { versionItem.Text = VersionText(); UpdateTrayStatus(); });
                if (open) OpenRustDesk();
                else Util.ApplyViewerDefaults();
            }
            catch { }
            finally { Interlocked.Exchange(ref busy, 0); }
        }) { IsBackground = true }.Start();
    }

    protected override void ExitThreadCore()
    {
        timer.Stop();
        statusTimer.Stop();
        tray.Visible = false;
        tray.Dispose();
        base.ExitThreadCore();
    }
}

static class Program
{
    const string MutexName = "Local\\RustDeskRemoteLauncher";
    const string ActivateEventName = "Local\\RustDeskRemoteLauncher.Activate";

    // Terapkan pengaturan tingkat-mesin sekali per versi (minta izin Administrator).
    public static void EnsureMachineConfig()
    {
        bool healthy = Util.ServiceHealthy();
        if (healthy && Util.AppliedMachineConfig() >= Cfg.MachineConfigVersion) return;
        string text = healthy
            ? "Menerapkan pengaturan (akses penuh, server)...\nSetujui izin Administrator."
            : "Service RustDesk tidak berjalan, memperbaiki...\nSetujui izin Administrator.";
        new BusyForm(text, () =>
        {
            using (var p = Process.Start(new ProcessStartInfo(Cfg.SelfExe, "--elevated-config") { UseShellExecute = true, Verb = "runas" }))
                p.WaitForExit(180000);
        }).ShowDialog();
    }

    // Dipanggil (elevated) oleh launcher untuk memasang versi baru RustDesk.
    static int ElevatedUpdate(string installer, string version, int build)
    {
        var installLock = Util.GlobalMutex("RustDeskRemoteInstall");
        if (!Util.Acquire(installLock, 10 * 60 * 1000)) return 1;
        try
        {
            Util.CloseRustDesk();
            Util.RunNoOutput(installer, "--silent-install", 300000);
            var target = Util.ParseVersion(version);
            Util.WaitFor(() =>
            {
                var v = Util.ParseVersion(Util.InstalledVersion());
                return File.Exists(Cfg.RustDeskExe) && Util.GetService() != null && (target == null || (v != null && v >= target));
            }, 120);
            Thread.Sleep(3000);
            Util.WriteInstalledBuild(build);
            Util.ApplyMachineConfig();
            try { File.Delete(installer); } catch { }
            return 0;
        }
        catch (Exception ex) { Util.Log("update RustDesk gagal: " + ex.Message); return 1; }
        finally { if (installLock != null) { try { installLock.ReleaseMutex(); } catch { } } }
    }

    // Dijalankan tugas terjadwal sebagai SYSTEM: saat komputer menyala dan tiap hari jam 08:00.
    static int SystemUpdate(string[] args)
    {
        bool updated = args.Contains("--updated");
        var runLock = Util.GlobalMutex("RustDeskRemoteSystemUpdate");
        if (!Util.Acquire(runLock, updated ? 60000 : 0)) return 0;
        try
        {
            Util.Log("system-update mulai, updater " + Util.OwnVersion());

            // 1. updater memperbarui dirinya sendiri
            if (!updated && Util.SelfUpdate("--system-update --updated"))
            {
                Util.Log("updater diperbarui, dijalankan ulang");
                return 0;
            }

            if (!File.Exists(Cfg.RustDeskExe)) { Util.Log("RustDesk belum terpasang"); return 0; }

            // 2. service RustDesk harus jalan
            if (!Util.ServiceHealthy())
            {
                Util.Log("service RustDesk tidak berjalan, diperbaiki");
                Util.RepairService();
            }

            // 3. pengaturan tingkat-mesin terbaru
            if (Util.AppliedMachineConfig() < Cfg.MachineConfigVersion || !Util.ServiceHealthy())
            {
                try { Util.ApplyMachineConfig(); Util.Log("pengaturan v" + Cfg.MachineConfigVersion + " diterapkan"); }
                catch (Exception ex) { Util.Log("pengaturan gagal: " + ex.Message); }
            }

            // 4. update RustDesk (resmi atau build fork)
            var rel = Util.LatestRelease(15000);
            string installed = Util.InstalledVersion();
            if (!Util.UpdateAvailable(rel, installed))
            {
                Util.Log("RustDesk sudah terbaru (" + (installed ?? "-") + ", build " + Util.InstalledBuild() + ")");
                return 0;
            }
            bool wasInUse = Util.RustDeskInUse();
            if (wasInUse) Util.Log("update " + rel.Label + " dipaksa: RustDesk sedang dipakai, sesi akan terputus");
            string tmp = Path.Combine(Cfg.UpdaterDir, rel.File);
            Util.Log("mengunduh RustDesk " + rel.Label);
            Util.DownloadRelease(rel, tmp, null);
            int rc = ElevatedUpdate(tmp, rel.Version, rel.Build);
            Util.Log(rc == 0 ? "RustDesk " + rel.Label + " terpasang" : "pemasangan RustDesk gagal");
            if (rc == 0 && wasInUse) Util.ReopenRustDeskForUser();
            return rc;
        }
        catch (Exception ex) { Util.Log("system-update error: " + ex.Message); return 1; }
        finally { if (runLock != null) { try { runLock.ReleaseMutex(); } catch { } } }
    }

    static void RunTray(string[] args)
    {
        bool updated = args.Contains("--updated");
        bool trayOnly = args.Contains("--tray");
        bool manual = args.Contains("--check");

        var mutex = new Mutex(false, MutexName);
        bool owned;
        try { owned = mutex.WaitOne(updated ? 15000 : 0); }
        catch (AbandonedMutexException) { owned = true; }

        if (!owned)
        {
            // Sudah ada launcher berjalan: minta dia cek update & buka RustDesk.
            if (!trayOnly) { try { EventWaitHandle.OpenExisting(ActivateEventName).Set(); } catch { } }
            return;
        }
        using (var activate = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName))
            Application.Run(new TrayApp(activate, !trayOnly, manual, !updated));
        try { mutex.ReleaseMutex(); } catch { }
        GC.KeepAlive(mutex);
        // Pastikan proses benar-benar selesai (mis. setelah update), jangan tertahan thread lain.
        Environment.Exit(0);
    }

    [STAThread]
    static void Main(string[] args)
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        if (args.Length >= 2 && args[0] == "--elevated-update")
        {
            int build = 0;
            if (args.Length >= 4) int.TryParse(args[3], out build);
            Environment.Exit(ElevatedUpdate(args[1], args.Length >= 3 ? args[2] : null, build));
            return;
        }

        if (args.Length >= 1 && args[0] == "--system-update")
        {
            Environment.Exit(SystemUpdate(args));
            return;
        }

        if (args.Length >= 1 && args[0] == "--elevated-config")
        {
            try { Util.ApplyMachineConfig(); } catch { }
            return;
        }

        // RustDesk sudah terpasang → tanpa form.
        if (File.Exists(Cfg.RustDeskExe) && !args.Contains("--setup"))
        {
            if (!Util.SamePath(Cfg.SelfExe, Cfg.LauncherExe))
            {
                // Salinan unduhan: pasang ke folder launcher, lalu jalankan dari sana.
                try
                {
                    Util.InstallLauncherForUser();
                    Process.Start(new ProcessStartInfo(Cfg.LauncherExe, "--updated") { UseShellExecute = false });
                    return;
                }
                catch (Exception ex)
                {
                    // File terkunci sesaat (mis. dipindai antivirus): pakai launcher terpasang, ia akan
                    // memperbarui dirinya sendiri dari server.
                    if (File.Exists(Cfg.LauncherExe))
                    {
                        try
                        {
                            Process.Start(new ProcessStartInfo(Cfg.LauncherExe) { UseShellExecute = false });
                            return;
                        }
                        catch { }
                    }
                    MessageBox.Show("Gagal memasang launcher ke " + Cfg.InstallDir + ":\n" + ex.Message +
                        "\n\nRustDesk tetap dibuka dari salinan ini.", Cfg.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            RunTray(args);
            return;
        }

        // Instalasi pertama: form setup (password) dengan izin Administrator.
        if (!Util.IsAdmin())
        {
            try { Process.Start(new ProcessStartInfo(Cfg.SelfExe, "--setup") { UseShellExecute = true, Verb = "runas" }); }
            catch { } // izin ditolak
            return;
        }
        Application.Run(new SetupForm());
    }
}
