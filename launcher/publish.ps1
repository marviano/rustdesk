# Build lalu unggah launcher ke server update ($UpdateBase di config.local.ps1). Semua perangkat
# memperbarui diri saat launcher dibuka, lewat "Cek pembaruan", atau lewat updater SYSTEM.
#   <UpdateBase>version.txt               (version, file, sha256)
#   <UpdateBase>RemoteDesktop-X.Y.Z.exe
#   <UpdateBase>RemoteDesktop.exe         (link tetap untuk perangkat baru)
# Naikkan AssemblyVersion di src\RemoteSetup.cs sebelum publish, kalau tidak perangkat tidak ikut update.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

& .\build.ps1
. .\config.local.ps1

$ver = [regex]::Match((Get-Content src\RemoteSetup.cs -Raw), 'AssemblyVersion\("(\d+\.\d+\.\d+)').Groups[1].Value
if (-not $ver) { throw 'AssemblyVersion tidak ditemukan.' }
$base   = $UpdateBase.TrimEnd('/')
$remote = "${SshHost}:$RemoteDir/"

$live = try { (Invoke-WebRequest "$base/version.txt?t=$(Get-Random)" -UseBasicParsing).Content } catch { '' }
if ($live -match "(?m)^version=$([regex]::Escape($ver))\s*$") {
    throw "Versi $ver sudah dipublish. Naikkan AssemblyVersion di src\RemoteSetup.cs."
}

$file  = "RemoteDesktop-$ver.exe"
$hash  = (Get-FileHash dist\RemoteSetup.exe -Algorithm SHA256).Hash.ToLower()
$stage = Join-Path $env:TEMP 'rustdesk-remote-publish'
Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory $stage | Out-Null
Copy-Item dist\RemoteSetup.exe (Join-Path $stage $file)
Copy-Item dist\RemoteSetup.exe (Join-Path $stage 'RemoteDesktop.exe')
[IO.File]::WriteAllText((Join-Path $stage 'version.txt'), "version=$ver`nfile=$file`nsha256=$hash`n", [Text.Encoding]::ASCII)

# exe dulu, version.txt terakhir: perangkat tidak pernah melihat versi yang file-nya belum ada.
scp -q (Join-Path $stage $file) (Join-Path $stage 'RemoteDesktop.exe') $remote
if ($LASTEXITCODE -ne 0) { throw 'Upload exe gagal.' }
scp -q (Join-Path $stage 'version.txt') $remote
if ($LASTEXITCODE -ne 0) { throw 'Upload version.txt gagal.' }
# simpan 3 versi terakhir saja
ssh $SshHost "cd '$RemoteDir' && rm -f ping.txt && ls -1t RemoteDesktop-*.exe | tail -n +4 | xargs -r rm -f"
# perbarui mirror installer RustDesk (cadangan untuk Windows 7 / PC yang tidak bisa ke GitHub)
scp -q deploy\rustdesk-mirror.sh "${SshHost}:/tmp/rustdesk-mirror.sh"
ssh $SshHost "sed -i 's/\x0D`$//' /tmp/rustdesk-mirror.sh && bash /tmp/rustdesk-mirror.sh '$RemoteDir/rustdesk'; rc=`$?; rm -f /tmp/rustdesk-mirror.sh; exit `$rc"
if ($LASTEXITCODE -ne 0) { Write-Warning 'Mirror RustDesk gagal diperbarui (publish launcher tetap berhasil).' }

$check = (Invoke-WebRequest "$base/version.txt?t=$(Get-Random)" -UseBasicParsing).Content
if ($check -notmatch "sha256=$hash") { throw "version.txt di server tidak sesuai:`n$check" }
$dl = Join-Path $stage 'check.exe'
Invoke-WebRequest "$base/$file" -OutFile $dl -UseBasicParsing
if ((Get-FileHash $dl -Algorithm SHA256).Hash.ToLower() -ne $hash) { throw 'Hash exe di server tidak sesuai.' }

Write-Host "Published $ver -> $base/$file"
