// Remote Desktop: installer + launcher untuk RustDesk dengan server pribadi (VPS).
//
//  - Dijalankan dari luar folder instalasi (mis. dist\RemoteSetup.exe) atau dengan --setup:
//    tampil form setup (butuh Administrator) → pasang RustDesk, atur server & password,
//    pasang launcher + shortcut "Remote Desktop".
//  - Dijalankan dari shortcut "Remote Desktop": cek update RustDesk (update jika ada versi baru),
//    paksa tampilan default "adaptive" (stretch ke ukuran jendela), lalu buka RustDesk.
//
// Dikompilasi oleh build.ps1 memakai csc.exe bawaan .NET Framework 4 (C# 5).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("RustDesk Remote")]
[assembly: AssemblyProduct("RustDesk Remote")]
[assembly: AssemblyVersion("1.9.3.0")]

static class Cfg
{
    // Nilai server pribadi dari config.local.ps1 (lewat src/ServerConfig.g.cs, tidak di-commit).
    public const string Server = ServerConfig.Server;
    public const string Key = ServerConfig.Key;
    public const string LatestReleasePage = "https://github.com/rustdesk/rustdesk/releases/latest";
    public const string DownloadUrlFormat = "https://github.com/rustdesk/rustdesk/releases/download/{0}/{1}";
    public const string FallbackVersion = "1.5.3";
    public const string AppName = "RustDesk Remote";
    public const string ShortcutName = AppName + ".lnk";
    public const string LegacyShortcutName = "Remote Desktop.lnk";
    // Tempat publish.ps1 mengunggah versi terbaru launcher ini (version.txt + exe).
    public const string UpdateBase = ServerConfig.UpdateBase;

    // Naikkan setiap kali pengaturan tingkat-mesin (server, izin) berubah: perangkat akan
    // menerapkannya sekali (satu kali izin Administrator) saat launcher dibuka.
    public const int MachineConfigVersion = 7;

    // Updater otomatis: tugas terjadwal sebagai SYSTEM (tanpa jendela izin, tanpa login).
    public const string TaskStartup = "RustDesk Remote Updater (startup)";
    public const string TaskPeriodic = "RustDesk Remote Updater (harian)";
    // Nama lama tugas 6 jam-an; dihapus saat updater dipasang ulang.
    public const string TaskPeriodicOld = "RustDesk Remote Updater (6 jam)";
    // Tugas sekali-jalan milik pengguna: membuka kembali RustDesk setelah update paksa.
    public const string TaskReopen = "RustDesk Remote Reopen";

    // Izin untuk pihak yang mengontrol komputer ini: akses penuh (perangkat milik sendiri).
    public static readonly KeyValuePair<string, string>[] FullAccessOptions = {
        new KeyValuePair<string, string>("access-mode", "full"),
        new KeyValuePair<string, string>("enable-keyboard", "Y"),
        new KeyValuePair<string, string>("enable-clipboard", "Y"),
        new KeyValuePair<string, string>("enable-file-transfer", "Y"),
        new KeyValuePair<string, string>("enable-file-copy-paste", "Y"),
        new KeyValuePair<string, string>("enable-audio", "Y"),
        new KeyValuePair<string, string>("enable-tunnel", "Y"),
        new KeyValuePair<string, string>("enable-remote-restart", "Y"),
        new KeyValuePair<string, string>("enable-record-session", "Y"),
        new KeyValuePair<string, string>("enable-block-input", "Y"),
        new KeyValuePair<string, string>("allow-remote-config-modification", "Y"),
        // Sembunyikan jendela "connection manager" (taskbar & melayang) saat sedang diremote.
        // RustDesk hanya mengizinkannya jika sesi diterima lewat password permanen.
        new KeyValuePair<string, string>("approve-mode", "password"),
        new KeyValuePair<string, string>("verification-method", "use-permanent-password"),
        new KeyValuePair<string, string>("allow-hide-cm", "Y"),
    };

    // Setelan default sisi pengontrol (RustDesk_default.toml)
    public static readonly KeyValuePair<string, string>[] ViewerDefaults = {
        new KeyValuePair<string, string>("view_style", "adaptive"),   // stretch ke ukuran jendela, tidak zoom/geser
        new KeyValuePair<string, string>("scroll_style", "scrollbar"),
        new KeyValuePair<string, string>("custom-fps", "60"),
    };

    static string ProgramFiles { get { return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles); } }
    static string NativeProgramFiles
    {
        get { return Environment.GetEnvironmentVariable("ProgramW6432") ?? ProgramFiles; }
    }
    static string ProgramFilesX86 { get { return Environment.GetEnvironmentVariable("ProgramFiles(x86)"); } }

    // RustDesk 64-bit ada di "Program Files"; versi 32-bit (sciter) di Windows 64-bit ada di "Program Files (x86)".
    public static string RustDeskExe
    {
        get
        {
            foreach (var dir in new[] { NativeProgramFiles, ProgramFilesX86, ProgramFiles })
            {
                if (string.IsNullOrEmpty(dir)) continue;
                string p = Path.Combine(dir, "RustDesk", "rustdesk.exe");
                if (File.Exists(p)) return p;
            }
            string target = UseSciter && Environment.Is64BitOperatingSystem && ProgramFilesX86 != null ? ProgramFilesX86 : NativeProgramFiles;
            return Path.Combine(target, "RustDesk", "rustdesk.exe");
        }
    }

    // Windows 7 / Windows 32-bit memakai build RustDesk "x86-sciter" (build utama hanya 64-bit Windows 8+).
    public static bool UseSciter
    {
        get
        {
            if (!Environment.Is64BitOperatingSystem) return true;
            if (Environment.OSVersion.Version < new Version(6, 2)) return true;
            return ProgramFilesX86 != null && File.Exists(Path.Combine(ProgramFilesX86, "RustDesk", "rustdesk.exe"));
        }
    }

    public static string RustDeskAsset(string version)
    {
        return "rustdesk-" + version + (UseSciter ? "-x86-sciter.exe" : "-x86_64.exe");
    }
    // Per-user agar launcher bisa memperbarui dirinya sendiri tanpa izin Administrator.
    public static string InstallDir
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RustDeskRemote"); }
    }
    // Lokasi instalasi versi 1.1 (dibersihkan saat setup).
    public static string OldInstallDir { get { return Path.Combine(ProgramFiles, "RustDeskRemote"); } }
    public static string LauncherExe { get { return Path.Combine(InstallDir, "RemoteDesktop.exe"); } }
    public static string SelfExe { get { return Assembly.GetExecutingAssembly().Location; } }
    // Nomor build fork "RustDesk Remote" yang terpasang (0/tidak ada = RustDesk resmi).
    public static string BuildMarker
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"RustDeskRemote\rustdesk-build.txt"); }
    }
    // Salinan launcher untuk updater SYSTEM, di folder yang hanya bisa diubah Administrator.
    public static string UpdaterDir { get { return Path.Combine(NativeProgramFiles, "RustDeskRemoteUpdater"); } }
    public static string UpdaterExe { get { return Path.Combine(UpdaterDir, "RustDeskRemoteUpdater.exe"); } }
    public static string LogFile
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"RustDeskRemote\updater.log"); }
    }
    public static string MachineMarker
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"RustDeskRemote\machine-config.txt"); }
    }
    public static string UserConfigDir
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"RustDesk\config"); }
    }
    public static string[] ServerConfigFiles
    {
        get
        {
            return new[] {
                @"C:\Windows\ServiceProfiles\LocalService\AppData\Roaming\RustDesk\config\RustDesk2.toml",
                Path.Combine(UserConfigDir, "RustDesk2.toml")
            };
        }
    }
}

static class Util
{
    public static bool IsAdmin()
    {
        return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    // Jalankan proses tanpa membaca output: proses anak RustDesk yang tetap hidup
    // tidak boleh membuat kita menunggu selamanya.
    public static void RunNoOutput(string file, string args, int timeoutMs)
    {
        var psi = new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true };
        using (var p = Process.Start(psi))
        {
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } }
        }
    }

    // Jalankan proses dan ambil stdout, dengan batas waktu.
    public static string Run(string file, string args, int timeoutMs)
    {
        var psi = new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        var output = new StringBuilder();
        using (var p = new Process { StartInfo = psi })
        {
            p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            p.Start();
            p.BeginOutputReadLine();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } }
            Thread.Sleep(500);
        }
        lock (output) return output.ToString();
    }

    public static void WaitFor(Func<bool> cond, int seconds)
    {
        for (int i = 0; i < seconds && !cond(); i++) Thread.Sleep(1000);
    }

    public static ServiceController GetService()
    {
        return ServiceController.GetServices().FirstOrDefault(s => s.ServiceName.Equals("RustDesk", StringComparison.OrdinalIgnoreCase));
    }

    public static void RestartService()
    {
        var svc = GetService();
        if (svc == null) return;
        try
        {
            if (svc.Status != ServiceControllerStatus.Stopped)
            {
                svc.Stop();
                svc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
            }
            svc.Start();
            svc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
        }
        catch { }
    }

    // ---------- versi ----------

    public static string InstalledVersion()
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                using (var k = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\RustDesk"))
                {
                    var v = k == null ? null : k.GetValue("DisplayVersion") as string;
                    if (!string.IsNullOrEmpty(v)) return v;
                }
            }
            catch { }
        }
        try
        {
            if (File.Exists(Cfg.RustDeskExe))
                return FileVersionInfo.GetVersionInfo(Cfg.RustDeskExe).ProductVersion.Split('+')[0];
        }
        catch { }
        return null;
    }

    // Versi terbaru: dari GitHub, atau dari mirror di VPS jika GitHub tidak bisa dijangkau
    // (mis. Windows 7 yang tidak mendukung cipher TLS GitHub). null jika keduanya gagal.
    public static string LatestVersion(int timeoutMs)
    {
        string v = LatestVersionGitHub(timeoutMs);
        if (v != null) return v;
        try
        {
            string txt = GetString(Cfg.UpdateBase + "rustdesk/latest.txt?t=" + DateTime.UtcNow.Ticks, timeoutMs);
            string mv;
            return ParseManifest(txt).TryGetValue("version", out mv) && ParseVersion(mv) != null ? mv : null;
        }
        catch { return null; }
    }

    // Unduh installer RustDesk: GitHub dulu, lalu mirror VPS.
    public static void DownloadRustDesk(string version, string path, Action<int> progress)
    {
        string asset = Cfg.RustDeskAsset(version);
        try { Download(string.Format(Cfg.DownloadUrlFormat, version, asset), path, progress); }
        catch
        {
            try { File.Delete(path); } catch { }
            Download(Cfg.UpdateBase + "rustdesk/" + asset, path, progress);
        }
    }

    // RustDesk terbaru yang harus dipasang: build fork "RustDesk Remote" dari VPS untuk Windows
    // 64-bit 8+; RustDesk resmi (sciter) untuk Windows 7 / 32-bit. null jika tidak diketahui.
    // PC yang sudah memakai build fork tetap memakai manifest fork, meski sisa instalasi
    // RustDesk x86 membuat UseSciter bernilai true.
    public static RustDeskRelease LatestRelease(int timeoutMs)
    {
        if (!Cfg.UseSciter || InstalledBuild() > 0)
        {
            try
            {
                var m = ParseManifest(GetString(Cfg.UpdateBase + "rustdesk/custom.txt?t=" + DateTime.UtcNow.Ticks, timeoutMs));
                string v, b, f, h;
                int build;
                if (m.TryGetValue("version", out v) && m.TryGetValue("build", out b) && int.TryParse(b, out build) && build > 0
                    && m.TryGetValue("file", out f) && Regex.IsMatch(f, @"^[\w.-]+\.exe$") && m.TryGetValue("sha256", out h))
                    return new RustDeskRelease { Version = v, Build = build, File = f, Url = Cfg.UpdateBase + "rustdesk/" + f, Sha256 = h };
            }
            catch { }
            // Build fork sudah terpasang tapi manifest tak terjangkau: jangan turun ke versi resmi.
            if (InstalledBuild() > 0) return null;
        }
        string lv = LatestVersion(timeoutMs);
        return lv == null ? null : new RustDeskRelease { Version = lv, Build = 0, File = Cfg.RustDeskAsset(lv) };
    }

    public static int InstalledBuild()
    {
        try { return int.Parse(File.ReadAllText(Cfg.BuildMarker).Trim()); }
        catch { return 0; }
    }

    public static void WriteInstalledBuild(int build)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Cfg.BuildMarker));
            File.WriteAllText(Cfg.BuildMarker, build.ToString());
        }
        catch { }
    }

    public static bool UpdateAvailable(RustDeskRelease r, string installed)
    {
        if (r == null) return false;
        if (installed == null) return true;
        if (r.Build > 0) return r.Build != InstalledBuild() || IsNewer(r.Version, installed);
        return IsNewer(r.Version, installed);
    }

    public static void DownloadRelease(RustDeskRelease r, string path, Action<int> progress)
    {
        if (r.Build > 0)
        {
            Download(r.Url, path, progress);
            if (!Sha256(path).Equals(r.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(path); } catch { }
                throw new Exception("Checksum installer RustDesk tidak cocok.");
            }
        }
        else DownloadRustDesk(r.Version, path, progress);
    }

    // Versi terbaru dari redirect halaman rilis GitHub (tanpa batas rate API). null jika gagal.
    static string LatestVersionGitHub(int timeoutMs)
    {
        try
        {
            var req = (HttpWebRequest)WebRequest.Create(Cfg.LatestReleasePage);
            req.Method = "HEAD";
            req.AllowAutoRedirect = false;
            req.Timeout = timeoutMs;
            req.UserAgent = "remote-desktop-launcher";
            using (var resp = (HttpWebResponse)req.GetResponse())
            {
                var m = Regex.Match(resp.Headers["Location"] ?? "", @"/tag/v?([\d.]+)$");
                return m.Success ? m.Groups[1].Value : null;
            }
        }
        catch { return null; }
    }

    public static Version ParseVersion(string s)
    {
        if (s == null) return null;
        var m = Regex.Match(s, @"\d+(\.\d+){1,3}");
        Version v;
        return m.Success && Version.TryParse(m.Value, out v) ? v : null;
    }

    public static bool IsNewer(string latest, string installed)
    {
        var a = ParseVersion(latest);
        var b = ParseVersion(installed);
        return a != null && b != null && a > b;
    }


    public static void Download(string url, string path, Action<int> progress)
    {
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.UserAgent = "remote-desktop-launcher";
        req.Timeout = 30000;
        using (var resp = req.GetResponse())
        using (var s = resp.GetResponseStream())
        using (var f = File.Create(path))
        {
            long total = resp.ContentLength, done = 0;
            var buf = new byte[81920];
            int n, last = -1;
            while ((n = s.Read(buf, 0, buf.Length)) > 0)
            {
                f.Write(buf, 0, n);
                done += n;
                if (total > 0 && progress != null)
                {
                    int pct = (int)(done * 100 / total);
                    if (pct != last) { last = pct; progress(pct); }
                }
            }
        }
    }

    // ---------- konfigurasi RustDesk ----------

    public static void ApplyServerOptions()
    {
        string exe = Cfg.RustDeskExe;
        RunNoOutput(exe, "--config host=" + Cfg.Server + ",key=" + Cfg.Key + ",relay=" + Cfg.Server + ",", 30000);
        RunNoOutput(exe, "--option custom-rendezvous-server " + Cfg.Server, 30000);
        RunNoOutput(exe, "--option relay-server " + Cfg.Server, 30000);
        RunNoOutput(exe, "--option key " + Cfg.Key, 30000);
        RunNoOutput(exe, "--option enable-hwcodec Y", 30000);
    }

    public static int AppliedMachineConfig()
    {
        try { return int.Parse(File.ReadAllText(Cfg.MachineMarker).Trim()); }
        catch { return 0; }
    }

    // Satu ikon tray saja: ikon "Remote Desktop" menggantikan ikon tray RustDesk.
    // Shortcut Startup hanya bisa dihapus elevated; proses --tray dihentikan jika bisa diakses.
    public static void RemoveRustDeskTray()
    {
        try
        {
            string lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "RustDesk Tray.lnk");
            if (File.Exists(lnk)) File.Delete(lnk);
        }
        catch { }
        try
        {
            using (var q = new System.Management.ManagementObjectSearcher(
                "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'rustdesk.exe'"))
            {
                foreach (System.Management.ManagementObject o in q.Get())
                {
                    string cmd = o["CommandLine"] as string;
                    if (cmd == null || cmd.IndexOf("--tray", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    try { Process.GetProcessById(Convert.ToInt32(o["ProcessId"])).Kill(); } catch { }
                }
            }
        }
        catch { }
    }

    // Update dipasang walau RustDesk sedang dipakai: tutup dulu semua proses RustDesk
    // milik pengguna (service dibiarkan, installer yang menghentikannya).
    public static void CloseRustDesk()
    {
        try
        {
            using (var q = new System.Management.ManagementObjectSearcher(
                "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'rustdesk.exe'"))
            {
                foreach (System.Management.ManagementObject o in q.Get())
                {
                    string cmd = (o["CommandLine"] as string) ?? "";
                    if (cmd.IndexOf("--service", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    try { Process.GetProcessById(Convert.ToInt32(o["ProcessId"])).Kill(); } catch { }
                }
            }
        }
        catch { }
    }

    // Pengguna yang sedang login di konsol, null kalau tidak ada.
    static string InteractiveUser()
    {
        try
        {
            using (var q = new System.Management.ManagementObjectSearcher("SELECT UserName FROM Win32_ComputerSystem"))
                foreach (System.Management.ManagementObject o in q.Get())
                {
                    string u = o["UserName"] as string;
                    if (!string.IsNullOrEmpty(u)) return u;
                }
        }
        catch { }
        return null;
    }

    // Tugas SYSTEM tidak bisa menjalankan program di desktop pengguna, tapi tugas milik
    // pengguna itu bisa. /ST di masa lalu membuatnya tidak pernah jalan sendiri; tugas ini
    // hanya dijalankan manual lalu dihapus.
    public static void ReopenRustDeskForUser()
    {
        string user = InteractiveUser();
        if (user == null) return;
        string tn = "\"" + Cfg.TaskReopen + "\"";
        RunNoOutput("schtasks.exe", "/Create /F /TN " + tn + " /SC ONCE /ST 00:00 /RU \"" + user
            + "\" /IT /TR \"\\\"" + Cfg.RustDeskExe + "\\\"\"", 30000);
        RunNoOutput("schtasks.exe", "/Run /TN " + tn, 30000);
        Thread.Sleep(5000);
        RunNoOutput("schtasks.exe", "/Delete /F /TN " + tn, 30000);
    }

    // ---------- updater SYSTEM ----------

    public static void Log(string msg)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Cfg.LogFile));
            var fi = new FileInfo(Cfg.LogFile);
            if (fi.Exists && fi.Length > 256 * 1024)
            {
                var lines = File.ReadAllLines(Cfg.LogFile);
                File.WriteAllLines(Cfg.LogFile, lines.Skip(lines.Length / 2).ToArray());
            }
            File.AppendAllText(Cfg.LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + "\r\n");
        }
        catch { }
    }

    // Mutex lintas sesi (SYSTEM dan user Administrator bisa sama-sama membukanya).
    public static Mutex GlobalMutex(string name)
    {
        var sec = new MutexSecurity();
        sec.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            MutexRights.Synchronize | MutexRights.Modify, AccessControlType.Allow));
        sec.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            MutexRights.FullControl, AccessControlType.Allow));
        bool created;
        try { return new Mutex(false, @"Global\" + name, out created, sec); }
        catch (UnauthorizedAccessException)
        {
            try { return Mutex.OpenExisting(@"Global\" + name, MutexRights.Synchronize | MutexRights.Modify); }
            catch { return null; }
        }
    }

    public static bool Acquire(Mutex m, int timeoutMs)
    {
        if (m == null) return true;
        try { return m.WaitOne(timeoutMs); }
        catch (AbandonedMutexException) { return true; }
    }

    // Pasang salinan updater di Program Files + 2 tugas terjadwal SYSTEM (butuh Administrator).
    public static void InstallSystemUpdater()
    {
        try
        {
            Directory.CreateDirectory(Cfg.UpdaterDir);
            if (!SamePath(Cfg.SelfExe, Cfg.UpdaterExe)) ReplaceFile(Cfg.SelfExe, Cfg.UpdaterExe);
            string tr = " /TR \"\\\"" + Cfg.UpdaterExe + "\\\" --system-update\"";
            RunNoOutput("schtasks.exe", "/Create /F /TN \"" + Cfg.TaskStartup + "\" /SC ONSTART /DELAY 0002:00 /RU SYSTEM /RL HIGHEST" + tr, 30000);
            RunNoOutput("schtasks.exe", "/Delete /F /TN \"" + Cfg.TaskPeriodicOld + "\"", 30000);
            RunNoOutput("schtasks.exe", "/Create /F /TN \"" + Cfg.TaskPeriodic + "\" /SC DAILY /ST 08:00 /RU SYSTEM /RL HIGHEST" + tr, 30000);
            Log("updater + tugas terjadwal terpasang (" + Cfg.UpdaterExe + ")");
        }
        catch (Exception ex) { Log("gagal memasang updater: " + ex.Message); }
    }

    // RustDesk sedang dipakai? (ada koneksi masuk "--cm", atau jendela RustDesk terbuka)
    public static bool RustDeskInUse()
    {
        try
        {
            using (var q = new System.Management.ManagementObjectSearcher(
                "SELECT CommandLine FROM Win32_Process WHERE Name = 'rustdesk.exe'"))
            {
                foreach (System.Management.ManagementObject o in q.Get())
                {
                    string cmd = (o["CommandLine"] as string) ?? "";
                    string args = Regex.Replace(cmd, "^\\s*(\"[^\"]*\"|\\S+)", "").Trim();
                    if (args.IndexOf("--cm", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                    if (cmd.Length > 0 && args.Length == 0) return true; // jendela utama RustDesk
                }
            }
        }
        catch { }
        return false;
    }

    public static bool ServiceHealthy()
    {
        var svc = GetService();
        try { return svc != null && svc.Status == ServiceControllerStatus.Running; }
        catch { return false; }
    }

    // Opsi "stop-service" RustDesk (mis. dari menu "Stop service") membuat RustDesk menghapus
    // service-nya sendiri. Kosongkan di semua config lalu pasang & jalankan service lagi (elevated).
    public static void RepairService()
    {
        var clear = new[] { new KeyValuePair<string, string>("stop-service", "") };
        foreach (var f in ServerConfigFilesForRepair())
        {
            try
            {
                if (!File.Exists(f)) continue;
                string c = File.ReadAllText(f);
                if (!Regex.IsMatch(c, "(?m)^\\s*stop-service\\s*=\\s*'Y'")) continue;
                File.WriteAllText(f, SetTomlOptions(c, clear));
            }
            catch { }
        }
        if (GetService() == null)
        {
            RunNoOutput(Cfg.RustDeskExe, "--install-service", 120000);
            WaitFor(() => GetService() != null, 60);
        }
        var svc = GetService();
        if (svc == null) return;
        try
        {
            if (svc.Status != ServiceControllerStatus.Running)
            {
                if (svc.Status == ServiceControllerStatus.Stopped) svc.Start();
                svc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
            }
        }
        catch { }
        Thread.Sleep(3000); // beri waktu IPC server siap sebelum --option
    }

    static IEnumerable<string> ServerConfigFilesForRepair()
    {
        foreach (var f in Cfg.ServerConfigFiles) yield return f;
        // config milik user yang sedang login (proses elevated bisa memakai profil admin lain)
        string users = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        string[] dirs = new string[0];
        try { dirs = Directory.GetDirectories(users); } catch { }
        foreach (var d in dirs) yield return Path.Combine(d, @"AppData\Roaming\RustDesk\config\RustDesk2.toml");
    }

    // Pengaturan tingkat-mesin (butuh Administrator): service, server, akses penuh, bersih-bersih.
    // Penanda versi hanya ditulis jika service benar-benar berjalan, supaya dicoba lagi lain kali.
    public static void ApplyMachineConfig()
    {
        RepairService();
        ApplyServerOptions();
        foreach (var p in Cfg.FullAccessOptions)
            RunNoOutput(Cfg.RustDeskExe, "--option " + p.Key + " " + p.Value, 30000);
        RunNoOutput(Cfg.RustDeskExe, "--option stop-service \"\"", 30000);
        RemoveRustDeskDesktopShortcut();
        RemoveRustDeskTray();
        RemoveOldInstall();
        InstallSystemUpdater();
        // Tanpa restart service: opsi berlaku langsung lewat IPC dan sesi yang berjalan tidak terputus.
        if (!ServiceHealthy()) throw new Exception("Service RustDesk tidak berjalan.");
        Directory.CreateDirectory(Path.GetDirectoryName(Cfg.MachineMarker));
        File.WriteAllText(Cfg.MachineMarker, Cfg.MachineConfigVersion.ToString());
    }

    // Tulis key = 'value' ke bagian [options] sebuah file TOML, pertahankan isi lainnya.
    public static string SetTomlOptions(string content, IEnumerable<KeyValuePair<string, string>> values)
    {
        var kv = values.ToList();
        var lines = (content ?? "").Replace("\r\n", "\n").Split('\n').ToList();
        int header = lines.FindIndex(l => l.Trim() == "[options]");
        if (header < 0)
        {
            while (lines.Count > 0 && lines[lines.Count - 1].Trim() == "") lines.RemoveAt(lines.Count - 1);
            if (lines.Count > 0) lines.Add("");
            lines.Add("[options]");
            header = lines.Count - 1;
        }
        int end = header + 1;
        while (end < lines.Count && !lines[end].TrimStart().StartsWith("[")) end++;
        for (int i = end - 1; i > header; i--)
        {
            string l = lines[i];
            if (kv.Any(p => Regex.IsMatch(l, "^\\s*['\"]?" + Regex.Escape(p.Key) + "['\"]?\\s*="))) lines.RemoveAt(i);
        }
        lines.InsertRange(header + 1, kv.Select(p => p.Key + " = '" + p.Value + "'"));
        string result = string.Join("\r\n", lines);
        return result.EndsWith("\r\n") ? result : result + "\r\n";
    }

    // Default tampilan sisi pengontrol + ubah perangkat yang sudah tersimpan agar ikut "adaptive".
    public static void ApplyViewerDefaults()
    {
        try
        {
            string dir = Cfg.UserConfigDir;
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "RustDesk_default.toml");
            string old = File.Exists(file) ? File.ReadAllText(file) : "";
            string updated = SetTomlOptions(old, Cfg.ViewerDefaults);
            if (updated != old) File.WriteAllText(file, updated);

            string peers = Path.Combine(dir, "peers");
            if (Directory.Exists(peers))
            {
                foreach (var p in Directory.GetFiles(peers, "*.toml"))
                {
                    string c = File.ReadAllText(p);
                    string n = Regex.Replace(c, "(?m)^(\\s*view_style\\s*=\\s*)['\"][^'\"\\r\\n]*['\"]", "$1'adaptive'");
                    n = Regex.Replace(n, "(?m)^(\\s*scroll_style\\s*=\\s*)['\"][^'\"\\r\\n]*['\"]", "$1'scrollbar'");
                    if (n != c) File.WriteAllText(p, n);
                }
            }
        }
        catch { }
    }

    // ---------- launcher & shortcut ----------

    // Pasang launcher + shortcut untuk user ini (tidak butuh Administrator).
    public static void InstallLauncherForUser()
    {
        Directory.CreateDirectory(Cfg.InstallDir);
        if (!SamePath(Cfg.SelfExe, Cfg.LauncherExe)) { Tray.KillOtherLaunchers(); ReplaceFile(Cfg.SelfExe, Cfg.LauncherExe); }
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        CreateShortcut(Path.Combine(desktop, Cfg.ShortcutName), Cfg.LauncherExe);
        CreateShortcut(Path.Combine(programs, Cfg.ShortcutName), Cfg.LauncherExe);
        EnsureUserShortcuts();
    }

    // Ganti shortcut lama "Remote Desktop" (mudah tertukar dengan Remote Desktop Connection Windows)
    // dengan "RustDesk Remote". Shortcut Desktop yang sengaja dihapus user tidak dibuat ulang.
    public static void EnsureUserShortcuts()
    {
        try
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);

            string oldDesk = Path.Combine(desktop, Cfg.LegacyShortcutName);
            if (File.Exists(oldDesk))
            {
                File.Delete(oldDesk);
                CreateShortcut(Path.Combine(desktop, Cfg.ShortcutName), Cfg.LauncherExe);
            }

            string oldStart = Path.Combine(programs, Cfg.LegacyShortcutName);
            if (File.Exists(oldStart)) File.Delete(oldStart);
            string start = Path.Combine(programs, Cfg.ShortcutName);
            if (!File.Exists(start)) CreateShortcut(start, Cfg.LauncherExe);
        }
        catch { }
    }

    // Salin src ke dst; jika dst sedang berjalan (terkunci), pindahkan dulu ke .old.
    // Proses yang baru dihentikan kadang masih mengunci file sesaat, jadi dicoba beberapa kali.
    static void ReplaceFile(string src, string dst)
    {
        Exception last = null;
        for (int i = 0; i < 30; i++)
        {
            try
            {
                try { File.Copy(src, dst, true); return; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                string old = dst + ".old";
                if (File.Exists(old)) File.Delete(old);
                if (File.Exists(dst)) File.Move(dst, old);
                File.Copy(src, dst, true);
                return;
            }
            catch (Exception ex) { last = ex; Thread.Sleep(500); }
        }
        throw last;
    }

    public static void RemoveOldInstall()
    {
        foreach (var f in new[] { Environment.SpecialFolder.CommonDesktopDirectory, Environment.SpecialFolder.CommonPrograms })
        {
            try
            {
                string lnk = Path.Combine(Environment.GetFolderPath(f), Cfg.LegacyShortcutName);
                if (File.Exists(lnk)) File.Delete(lnk);
            }
            catch { }
        }
        try { if (Directory.Exists(Cfg.OldInstallDir)) Directory.Delete(Cfg.OldInstallDir, true); } catch { }
    }

    // ---------- self-update launcher ----------

    static Version Normalize(Version v)
    {
        return v == null ? null : new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
    }

    public static Version OwnVersion() { return Normalize(Assembly.GetExecutingAssembly().GetName().Version); }

    static string GetString(string url, int timeoutMs)
    {
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.Timeout = timeoutMs;
        req.ReadWriteTimeout = timeoutMs;
        req.UserAgent = "remote-desktop-launcher";
        using (var resp = req.GetResponse())
        using (var r = new StreamReader(resp.GetResponseStream())) return r.ReadToEnd();
    }

    public static Dictionary<string, string> ParseManifest(string text)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in (text ?? "").Split('\n'))
        {
            string line = raw.Trim();
            int i = line.IndexOf('=');
            if (i > 0) d[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
        }
        return d;
    }

    public static string Sha256(string path)
    {
        using (var sha = System.Security.Cryptography.SHA256.Create())
        using (var f = File.OpenRead(path))
            return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
    }

    // Ganti exe ini dengan versi terbaru dari server jika ada. true = versi baru sudah dijalankan.
    public static bool SelfUpdate(string relaunchArgs)
    {
        string self = Cfg.SelfExe;
        // Hanya launcher terpasang yang boleh mengganti dirinya (bukan salinan di dist/Downloads).
        if (!SamePath(self, Cfg.LauncherExe) && !SamePath(self, Cfg.UpdaterExe)) return false;

        // Satu update dalam satu waktu (mencegah dua proses saling menukar file).
        using (var updateLock = new Mutex(false, "Local\\RustDeskRemoteLauncher.Update"))
        {
            bool locked;
            try { locked = updateLock.WaitOne(0); }
            catch (AbandonedMutexException) { locked = true; }
            if (!locked) return false;
            try { return SelfUpdateLocked(self, relaunchArgs); }
            finally { updateLock.ReleaseMutex(); }
        }
    }

    static bool SelfUpdateLocked(string self, string relaunchArgs)
    {
        // Bersihkan sisa update sebelumnya (nama unik, jadi file yang masih terkunci tidak menghalangi).
        string dir = Path.GetDirectoryName(self), name = Path.GetFileName(self);
        foreach (var pattern in new[] { name + ".*.old", name + ".*.new", name + ".old", name + ".new" })
            foreach (var f in Directory.GetFiles(dir, pattern))
                try { File.Delete(f); } catch { }

        string stamp = DateTime.UtcNow.Ticks.ToString();
        string tmp = self + "." + stamp + ".new";
        string backup = self + "." + stamp + ".old";
        try
        {
            var m = ParseManifest(GetString(Cfg.UpdateBase + "version.txt?t=" + DateTime.UtcNow.Ticks, 4000));
            string ver, file, hash;
            if (!m.TryGetValue("version", out ver) || !m.TryGetValue("file", out file) || !m.TryGetValue("sha256", out hash)) return false;
            if (!Regex.IsMatch(file, @"^[\w.-]+\.exe$")) return false;
            var remote = Normalize(ParseVersion(ver));
            if (remote == null || remote <= OwnVersion()) return false;

            Download(Cfg.UpdateBase + file, tmp, null);
            if (!Sha256(tmp).Equals(hash, StringComparison.OrdinalIgnoreCase)) { File.Delete(tmp); return false; }

            File.Move(self, backup);
            File.Move(tmp, self);
            Process.Start(new ProcessStartInfo(self, relaunchArgs) { UseShellExecute = false });
            return true;
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            try { if (!File.Exists(self) && File.Exists(backup)) File.Move(backup, self); } catch { }
            return false;
        }
    }

    // Shortcut "RustDesk" bawaan dilewati launcher (tanpa auto-update), jadi disingkirkan dari Desktop.
    public static void RemoveRustDeskDesktopShortcut()
    {
        try
        {
            string lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "RustDesk.lnk");
            if (File.Exists(lnk)) File.Delete(lnk);
        }
        catch { }
    }

    static void CreateShortcut(string lnk, string target)
    {
        try
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(t);
            object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
            Type st = sc.GetType();
            st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
            st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { Path.GetDirectoryName(target) });
            st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { Cfg.RustDeskExe + ",0" });
            st.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { "RustDesk Remote (server pribadi)" });
            st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
        }
        catch { }
    }

    public static void StartRustDesk()
    {
        try { Process.Start(new ProcessStartInfo(Cfg.RustDeskExe) { UseShellExecute = true }); } catch { }
    }

    // Ada jendela RustDesk yang terbuka di sesi ini (sedang dipakai)? Jika ya, jangan update dulu.
    public static bool RustDeskWindowOpen()
    {
        int sid = Process.GetCurrentProcess().SessionId;
        return Process.GetProcessesByName("rustdesk").Any(p =>
        {
            try { return p.SessionId == sid && p.MainWindowHandle != IntPtr.Zero; }
            catch { return false; }
        });
    }

    public static void ApplyDpiScaling(Form f)
    {
        f.AutoScaleDimensions = new SizeF(96f, 96f);
        f.AutoScaleMode = AutoScaleMode.Dpi;
    }
}

// Palet & gaya dialog launcher: graphite netral + satu aksen biru RustDesk (sama dengan aplikasi).
static class Ui
{
    public static readonly Color Page = Color.FromArgb(0xFA, 0xFA, 0xFA);
    public static readonly Color Raised = Color.FromArgb(0xF4, 0xF4, 0xF5);
    public static readonly Color Hairline = Color.FromArgb(0xE4, 0xE4, 0xE7);
    public static readonly Color Text = Color.FromArgb(0x17, 0x17, 0x17);
    public static readonly Color Text2 = Color.FromArgb(0x52, 0x52, 0x52);
    public static readonly Color Muted = Color.FromArgb(0x73, 0x73, 0x73);
    public static readonly Color Accent = Color.FromArgb(0x00, 0x71, 0xFF);
    public static readonly Color AccentHover = Color.FromArgb(0x00, 0x5F, 0xD6);
    public static readonly Color Online = Color.FromArgb(0x4C, 0xC3, 0x8A);
    public static readonly Color Danger = Color.FromArgb(0xDC, 0x26, 0x26);

    public static Font Body { get { return new Font("Segoe UI", 10f); } }
    public static Font Title { get { return new Font("Segoe UI Semibold", 14f); } }

    public static void Primary(Button b)
    {
        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = AccentHover;
        b.FlatAppearance.MouseDownBackColor = AccentHover;
        b.BackColor = Accent;
        b.ForeColor = Color.White;
        b.Cursor = Cursors.Hand;
    }

    public static void Secondary(Button b)
    {
        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderSize = 1;
        b.FlatAppearance.BorderColor = Hairline;
        b.FlatAppearance.MouseOverBackColor = Hairline;
        b.FlatAppearance.MouseDownBackColor = Hairline;
        b.BackColor = Raised;
        b.ForeColor = Text;
        b.Cursor = Cursors.Hand;
    }

    public static void Input(TextBox t)
    {
        t.BorderStyle = BorderStyle.FixedSingle;
        t.BackColor = Color.White;
        t.ForeColor = Text;
    }

    // "1827402306" -> "1 827 402 306" (kelompok 3 dari kanan, seperti RustDesk)
    public static string FormatId(string id)
    {
        if (string.IsNullOrEmpty(id)) return id;
        var sb = new StringBuilder();
        int lead = id.Length % 3;
        for (int i = 0; i < id.Length; i++)
        {
            if (i > 0 && (i - lead) % 3 == 0) sb.Append(' ');
            sb.Append(id[i]);
        }
        return sb.ToString();
    }
}

// Installer RustDesk yang akan dipasang (resmi atau build fork "RustDesk Remote").
class RustDeskRelease
{
    public string Version;
    public int Build;   // 0 = RustDesk resmi; >0 = build fork (nomor run GitHub Actions)
    public string File;
    public string Url;  // hanya untuk build fork
    public string Sha256;
    public string Label { get { return Build > 0 ? Version + " (build " + Build + ")" : Version; } }
}

// ======================= Form setup =======================
class SetupForm : Form
{
    readonly TextBox pw1 = new TextBox();
    readonly TextBox pw2 = new TextBox();
    readonly Button installBtn = new Button();
    readonly Label status = new Label();
    readonly ProgressBar bar = new ProgressBar();
    readonly Panel formPanel = new Panel();
    readonly Panel donePanel = new Panel();
    readonly TextBox idBox = new TextBox();
    readonly Label doneNote = new Label();
    readonly bool alreadyInstalled = File.Exists(Cfg.RustDeskExe);

    public SetupForm()
    {
        SuspendLayout();
        Util.ApplyDpiScaling(this);
        Text = Cfg.AppName + " Setup";
        Font = Ui.Body;
        ForeColor = Ui.Text;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(440, 352);
        BackColor = Ui.Page;

        var title = new Label { Text = Cfg.AppName, Font = Ui.Title, AutoSize = true, Location = new Point(24, 24) };
        var sub = new Label { Text = "Server pribadi " + Cfg.Server + " · P2P diutamakan", ForeColor = Ui.Muted, AutoSize = true, Location = new Point(24, 56) };
        Controls.Add(title);
        Controls.Add(sub);

        // --- form input ---
        formPanel.SetBounds(0, 92, 440, 260);
        var l1 = new Label
        {
            Text = alreadyInstalled ? "Password baru (kosongkan jika tidak diubah)" : "Password untuk komputer ini (min. 8 karakter)",
            ForeColor = Ui.Text2, AutoSize = true, Location = new Point(24, 0)
        };
        pw1.SetBounds(24, 24, 392, 28); pw1.UseSystemPasswordChar = true; Ui.Input(pw1);
        var l2 = new Label { Text = "Ulangi password", ForeColor = Ui.Text2, AutoSize = true, Location = new Point(24, 64) };
        pw2.SetBounds(24, 88, 392, 28); pw2.UseSystemPasswordChar = true; Ui.Input(pw2);
        installBtn.Text = alreadyInstalled ? "Install atau perbarui" : "Install";
        installBtn.SetBounds(24, 136, 392, 40);
        Ui.Primary(installBtn);
        installBtn.Click += OnInstall;
        bar.SetBounds(24, 188, 392, 4); bar.Style = ProgressBarStyle.Marquee; bar.Visible = false;
        status.SetBounds(24, 200, 392, 56); status.ForeColor = Ui.Muted;
        formPanel.Controls.AddRange(new Control[] { l1, pw1, l2, pw2, installBtn, bar, status });
        Controls.Add(formPanel);
        AcceptButton = installBtn;

        // --- hasil ---
        donePanel.SetBounds(0, 92, 440, 260); donePanel.Visible = false;
        var dl = new Label { Text = "ID komputer ini", ForeColor = Ui.Text2, AutoSize = true, Location = new Point(24, 0) };
        idBox.SetBounds(24, 24, 392, 40); idBox.ReadOnly = true; idBox.BorderStyle = BorderStyle.None; idBox.BackColor = Ui.Page;
        idBox.ForeColor = Ui.Text;
        idBox.Font = new Font("Consolas", 22f); idBox.TextAlign = HorizontalAlignment.Left;
        var copyBtn = new Button { Text = "Salin ID" }; copyBtn.SetBounds(24, 80, 192, 36); Ui.Secondary(copyBtn);
        EventHandler copyId = delegate
        {
            string raw = idBox.Text.Replace(" ", "");
            if (Regex.IsMatch(raw, @"^\d+$")) { Clipboard.SetText(raw); copyBtn.Text = "Tersalin"; }
        };
        copyBtn.Click += copyId;
        idBox.Click += copyId;          // klik ID langsung menyalin
        idBox.Cursor = Cursors.Hand;
        new ToolTip().SetToolTip(idBox, "Klik untuk menyalin");
        var openBtn = new Button { Text = "Buka " + Cfg.AppName }; openBtn.SetBounds(224, 80, 192, 36); Ui.Primary(openBtn);
        openBtn.Click += delegate
        {
            // lewat explorer agar terbuka sebagai user biasa (tidak ikut elevated)
            try { Process.Start("explorer.exe", "\"" + Cfg.LauncherExe + "\""); } catch { }
            Close();
        };
        doneNote.SetBounds(24, 132, 392, 124); doneNote.ForeColor = Ui.Text2;
        doneNote.Text = "Klik ID untuk menyalin. Mulai sekarang buka lewat shortcut \"RustDesk Remote\" (Start Menu): otomatis update dan tampilan stretch.\n\n"
            + "Dari perangkat lain: masukkan ID ini → Connect → isi password, centang \"Remember password\" → klik ★. Selanjutnya cukup klik 2x di Favorites.";
        donePanel.Controls.AddRange(new Control[] { dl, idBox, copyBtn, openBtn, doneNote });
        Controls.Add(donePanel);

        if (alreadyInstalled)
            status.Text = "RustDesk sudah terpasang. Klik untuk memasang launcher dan mengatur ulang server.";

        ResumeLayout(false);
    }

    void OnInstall(object sender, EventArgs e)
    {
        string a = pw1.Text, b = pw2.Text;
        bool keepPassword = alreadyInstalled && a.Length == 0 && b.Length == 0;
        if (!keepPassword)
        {
            if (a.Length < 8) { Warn("Password minimal 8 karakter."); return; }
            if (a != b) { Warn("Password tidak sama."); return; }
            if (a.IndexOf('"') >= 0 || a.Any(char.IsWhiteSpace)) { Warn("Password tidak boleh berisi spasi atau tanda kutip (\")."); return; }
        }

        pw1.Enabled = pw2.Enabled = installBtn.Enabled = false;
        bar.Visible = true;
        status.ForeColor = Color.DimGray;
        string pw = keepPassword ? null : a;
        new Thread(() => Worker(pw)) { IsBackground = true }.Start();
    }

    void Worker(string password)
    {
        try
        {
            string exe = Cfg.RustDeskExe;
            if (!File.Exists(exe))
            {
                var rel = Util.LatestRelease(10000)
                    ?? new RustDeskRelease { Version = Cfg.FallbackVersion, Build = 0, File = Cfg.RustDeskAsset(Cfg.FallbackVersion) };
                string tmp = Path.Combine(Path.GetTempPath(), rel.File);
                Util.DownloadRelease(rel, tmp, pct => Report("Mengunduh RustDesk " + rel.Label + "... " + pct + "%"));
                Report("Menginstal RustDesk " + rel.Label + "...");
                Util.RunNoOutput(tmp, "--silent-install", 300000);
                Util.WaitFor(() => File.Exists(Cfg.RustDeskExe), 120);
                exe = Cfg.RustDeskExe;
                if (!File.Exists(exe)) throw new Exception("Instalasi RustDesk gagal.");
                Util.WriteInstalledBuild(rel.Build);
                try { File.Delete(tmp); } catch { }
            }

            Report("Menunggu service RustDesk...");
            Util.WaitFor(() => Util.GetService() != null, 60);
            Thread.Sleep(3000);

            Report("Mengatur server pribadi & akses penuh...");
            Util.ApplyMachineConfig();

            if (password != null)
            {
                Report("Menyimpan password...");
                Util.RunNoOutput(exe, "--password \"" + password + "\"", 30000);
            }

            Report("Memasang launcher \"" + Cfg.AppName + "\"...");
            Util.InstallLauncherForUser();
            Util.ApplyViewerDefaults();
            Thread.Sleep(3000);

            string id = "";
            for (int i = 0; i < 10 && id.Length == 0; i++)
            {
                id = Regex.Match(Util.Run(exe, "--get-id", 15000), @"\d{6,}").Value;
                if (id.Length == 0) Thread.Sleep(2000);
            }

            bool serverOk = Cfg.ServerConfigFiles.Any(f => File.Exists(f) && File.ReadAllText(f).Contains(Cfg.Server));
            BeginInvoke((Action)(() => ShowDone(id, serverOk)));
        }
        catch (Exception ex)
        {
            BeginInvoke((Action)(() =>
            {
                bar.Visible = false;
                pw1.Enabled = pw2.Enabled = installBtn.Enabled = true;
                Warn("Gagal: " + ex.Message);
            }));
        }
    }

    void ShowDone(string id, bool serverOk)
    {
        formPanel.Visible = false;
        donePanel.Visible = true;
        idBox.Text = id.Length > 0 ? Ui.FormatId(id) : "(lihat di RustDesk)";
        if (!serverOk)
        {
            doneNote.ForeColor = Ui.Danger;
            doneNote.Text = "Peringatan: server pribadi belum terbaca di konfigurasi. Buka RustDesk → Settings → Network dan pastikan ID server = " + Cfg.Server + ".";
        }
    }

    void Report(string s) { BeginInvoke((Action)(() => status.Text = s)); }
    void Warn(string s) { status.ForeColor = Ui.Danger; status.Text = s; }
}

// ======================= Form update (launcher) =======================
class UpdateForm : Form
{
    readonly Label label = new Label();
    readonly ProgressBar bar = new ProgressBar();
    readonly RustDeskRelease latest;

    public UpdateForm(string installed, RustDeskRelease latest)
    {
        this.latest = latest;
        SuspendLayout();
        Util.ApplyDpiScaling(this);
        Text = Cfg.AppName;
        Font = Ui.Body;
        ForeColor = Ui.Text;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ControlBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(400, 112);
        BackColor = Ui.Page;
        label.SetBounds(24, 24, 352, 44);
        label.Text = "Memperbarui RustDesk " + (installed ?? "-") + " → " + latest.Label + "...";
        bar.SetBounds(24, 80, 352, 4);
        bar.Maximum = 100;
        Controls.Add(label);
        Controls.Add(bar);
        ResumeLayout(false);
        Shown += delegate { new Thread(Work) { IsBackground = true }.Start(); };
    }

    void Work()
    {
        try
        {
            string tmp = Path.Combine(Path.GetTempPath(), latest.File);
            Util.DownloadRelease(latest, tmp, pct => BeginInvoke((Action)(() => bar.Value = pct)));
            BeginInvoke((Action)(() =>
            {
                label.Text = "Memasang RustDesk " + latest.Label + "... (setujui izin Administrator)";
                bar.Style = ProgressBarStyle.Marquee;
            }));
            var psi = new ProcessStartInfo(Cfg.SelfExe, "--elevated-update \"" + tmp + "\" " + latest.Version + " " + latest.Build) { UseShellExecute = true, Verb = "runas" };
            using (var p = Process.Start(psi)) p.WaitForExit(600000);
        }
        catch { } // tidak ada internet / izin Administrator ditolak → pakai versi lama
        BeginInvoke((Action)Close);
    }
}

// Jendela kecil "sedang memproses" yang menjalankan pekerjaan di background lalu menutup diri.
class BusyForm : Form
{
    public BusyForm(string text, Action work)
    {
        SuspendLayout();
        Util.ApplyDpiScaling(this);
        Text = Cfg.AppName;
        Font = Ui.Body;
        ForeColor = Ui.Text;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ControlBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(400, 112);
        BackColor = Ui.Page;
        var label = new Label { Text = text };
        label.SetBounds(24, 24, 352, 44);
        var bar = new ProgressBar { Style = ProgressBarStyle.Marquee };
        bar.SetBounds(24, 80, 352, 4);
        Controls.Add(label);
        Controls.Add(bar);
        ResumeLayout(false);
        Shown += delegate
        {
            new Thread(() =>
            {
                try { work(); } catch { }
                BeginInvoke((Action)Close);
            }) { IsBackground = true }.Start();
        };
    }
}

