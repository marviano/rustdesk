# Ambil build RustDesk fork (GitHub Actions repo ini, workflow custom-windows.yml) lalu unggah ke
# server update. Launcher di Windows 64-bit 8+ memasangnya lewat "Cek pembaruan" / updater SYSTEM.
#   <UpdateBase>rustdesk/custom.txt   (version, build, file, sha256)
# Pemakaian:  publish-rustdesk.ps1 [-RunId <id>]   (default: run sukses terakhir)
param([string]$RunId)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
. .\config.local.ps1

$repo   = 'marviano/rustdesk'
$base   = $UpdateBase.TrimEnd('/') + '/rustdesk'
$remote = "${SshHost}:$RemoteDir/rustdesk/"

if (-not $RunId) {
    $RunId = gh run list -R $repo -w custom-windows.yml -s success -L 1 --json databaseId -q '.[0].databaseId'
    if (-not $RunId) { throw 'Belum ada build sukses di GitHub Actions.' }
}

$stage = Join-Path $env:TEMP "rustdesk-custom-$RunId"
Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
gh run download $RunId -R $repo -n rustdesk-custom-x86_64 -D $stage
if ($LASTEXITCODE -ne 0) { throw "Gagal mengunduh artifact run $RunId." }

$exe = Get-ChildItem $stage -Filter 'rustdesk-*-custom*-x86_64.exe' | Select-Object -First 1
if (-not $exe) { throw 'File rustdesk-*-custom*-x86_64.exe tidak ada di artifact.' }
$m = [regex]::Match($exe.Name, '^rustdesk-([\d.]+)-custom(\d+)-x86_64\.exe$')
if (-not $m.Success) { throw "Nama file tidak dikenal: $($exe.Name)" }
$ver = $m.Groups[1].Value; $build = $m.Groups[2].Value
$hash = (Get-FileHash $exe.FullName -Algorithm SHA256).Hash.ToLower()

$manifest = Join-Path $stage 'custom.txt'
[IO.File]::WriteAllText($manifest, "version=$ver`nbuild=$build`nfile=$($exe.Name)`nsha256=$hash`n", [Text.Encoding]::ASCII)

# exe dulu, manifest terakhir
scp -q $exe.FullName $remote
if ($LASTEXITCODE -ne 0) { throw 'Upload exe gagal.' }
scp -q $manifest $remote
if ($LASTEXITCODE -ne 0) { throw 'Upload custom.txt gagal.' }
# simpan 2 build terakhir
ssh $SshHost "cd '$RemoteDir/rustdesk' && ls -1t rustdesk-*-custom*-x86_64.exe | tail -n +3 | xargs -r rm -f"

$check = (Invoke-WebRequest "$base/custom.txt?t=$(Get-Random)" -UseBasicParsing).Content
if ($check -notmatch "sha256=$hash") { throw "custom.txt di server tidak sesuai:`n$check" }
$dl = Join-Path $stage 'check.exe'
Invoke-WebRequest "$base/$($exe.Name)" -OutFile $dl -UseBasicParsing
if ((Get-FileHash $dl -Algorithm SHA256).Hash.ToLower() -ne $hash) { throw 'Hash exe di server tidak sesuai.' }

Write-Host "Published RustDesk $ver build $build -> $base/$($exe.Name)"
