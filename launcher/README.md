# RustDesk Remote — launcher

Launcher Windows untuk fork RustDesk di repo ini: memasang RustDesk, mengarahkannya ke server
RustDesk pribadi, dan menjaga RustDesk serta dirinya sendiri tetap ter-update. Koneksi P2P langsung
diutamakan (LAN maupun internet); relay server hanya dipakai jika P2P gagal.

## Konfigurasi (wajib sebelum build)

Nilai server pribadi tidak disimpan di repo. Salin `config.example.ps1` menjadi `config.local.ps1`
lalu isi: alamat server (`$Server`), kunci publik hbbs (`$Key`), URL folder update (`$UpdateBase`),
alias SSH (`$SshHost`) dan folder web di server (`$RemoteDir`). `config.local.ps1`,
`src/ServerConfig.g.cs` dan `dist/` ada di `.gitignore`.

## Pakai

1. Jalankan `RemoteDesktop.exe` dari `<UpdateBase>RemoteDesktop.exe` (atau `dist\RemoteSetup.exe`).
2. Instalasi pertama: isi password → **Install** → catat ID yang muncul.
3. Buka lewat shortcut **RustDesk Remote** (Start Menu / Desktop) atau ikon tray.
4. Dari perangkat lain: masukkan ID → Connect → centang *Remember password* → klik ★.

## Launcher (ikon tray)

Berjalan di tray (monitor graphite dengan titik status: hijau = service RustDesk jalan) dan ikut jalan
saat login (`HKCU\...\Run`, `--tray`). Menu: **Buka RustDesk**, **Cek pembaruan**,
**Jalankan saat Windows mulai**, versi, **Keluar**.

Terpasang per-user di `%LOCALAPPDATA%\RustDeskRemote\RemoteDesktop.exe`, sehingga bisa memperbarui
diri tanpa izin Administrator:

- cek `<UpdateBase>version.txt`; jika lebih baru, unduh, cocokkan SHA256, ganti diri, jalankan ulang;
- cek RustDesk terbaru: build fork dari `<UpdateBase>rustdesk/custom.txt` (Windows 64-bit 8+) atau
  RustDesk resmi `x86-sciter` (Windows 7 / 32-bit);
- tampilan default `view_style = adaptive`, `scroll_style = scrollbar`, `custom-fps = 60`;
- ikon tray RustDesk bawaan dan shortcut `RustDesk` di Desktop dihapus agar hanya ada satu ikon.

## Update otomatis (SYSTEM)

Pengaturan mesin v6 memasang salinan launcher di `C:\Program Files\RustDeskRemoteUpdater\` dan dua
tugas terjadwal SYSTEM, `RustDesk Remote Updater (startup)` (2 menit setelah komputer menyala) dan
`RustDesk Remote Updater (6 jam)`, yang menjalankan `--system-update`:

1. updater memperbarui dirinya,
2. memperbaiki service RustDesk bila mati,
3. menerapkan pengaturan mesin terbaru,
4. memasang update RustDesk, kecuali RustDesk sedang dipakai (koneksi masuk `--cm` atau jendela
   RustDesk terbuka) — dicoba lagi di jadwal berikutnya.

Tanpa jendela izin dan tanpa perlu login. Log: `C:\ProgramData\RustDeskRemote\updater.log`.

## Build & publish

```powershell
cd C:\Code\rustdesk\launcher; powershell -ExecutionPolicy Bypass -File .\build.ps1
```

```powershell
cd C:\Code\rustdesk\launcher; powershell -ExecutionPolicy Bypass -File .\publish.ps1
```

```powershell
cd C:\Code\rustdesk\launcher; powershell -ExecutionPolicy Bypass -File .\publish-rustdesk.ps1
```

- `build.ps1`: `csc.exe` bawaan .NET Framework 4 (AnyCPU, butuh .NET 4.5+ di klien).
- `publish.ps1`: build + unggah launcher ke `$RemoteDir` lewat SSH, lalu perbarui mirror installer
  RustDesk resmi (`deploy/rustdesk-mirror.sh`, cadangan untuk Windows 7). **Naikkan `AssemblyVersion`
  di `src\RemoteSetup.cs` setiap kali publish.**
- `publish-rustdesk.ps1`: ambil artifact build fork dari GitHub Actions (`custom-windows.yml`) dan
  unggah sebagai `rustdesk/custom.txt` + installer.

## Server RustDesk

- Docker `rustdesk/rustdesk-server`: `hbbs -r <server>:21117 -k _` dan `hbbr -k _`, data di
  `/opt/rustdesk/data` (kunci publik: `id_ed25519.pub`).
- Port: TCP 21115–21117, UDP 21116.
- Folder update `$RemoteDir` disajikan web server dengan `Cache-Control: no-store`.
