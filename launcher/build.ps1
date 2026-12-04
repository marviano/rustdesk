# Build dist\RemoteSetup.exe memakai compiler C# bawaan Windows (tanpa install apa pun).
# Nilai server diambil dari config.local.ps1 (lihat config.example.ps1) dan ditulis ke
# src\ServerConfig.g.cs, yang tidak ikut di-commit.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

if (-not (Test-Path .\config.local.ps1)) {
    throw 'config.local.ps1 belum ada. Salin config.example.ps1 menjadi config.local.ps1 lalu isi nilainya.'
}
. .\config.local.ps1
foreach ($name in 'Server', 'Key', 'UpdateBase') {
    if (-not (Get-Variable $name -ValueOnly -ErrorAction SilentlyContinue)) { throw "config.local.ps1: `$$name kosong." }
}
if (-not $UpdateBase.EndsWith('/')) { $UpdateBase += '/' }
function ConvertTo-CSharpString([string]$s) { '"' + $s.Replace('\', '\\').Replace('"', '\"') + '"' }
$generated = @"
// Dibuat otomatis oleh build.ps1 dari config.local.ps1. Jangan di-commit, jangan diedit.
static class ServerConfig
{
    public const string Server = $(ConvertTo-CSharpString $Server);
    public const string Key = $(ConvertTo-CSharpString $Key);
    public const string UpdateBase = $(ConvertTo-CSharpString $UpdateBase);
}
"@
[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'src\ServerConfig.g.cs'), $generated, (New-Object Text.UTF8Encoding $false))

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
New-Item -ItemType Directory -Force dist | Out-Null
# exe lama yang masih berjalan tidak bisa ditimpa, tapi bisa dipindah
if (Test-Path dist\RemoteSetup.exe) {
    try { Remove-Item dist\RemoteSetup.exe -ErrorAction Stop }
    catch { Move-Item dist\RemoteSetup.exe (Join-Path $env:TEMP "RemoteSetup-old-$(Get-Random).exe") }
}
& $csc /nologo /target:winexe /platform:anycpu /optimize+ /utf8output /codepage:65001 `
    /win32manifest:src\app.manifest `
    /out:dist\RemoteSetup.exe `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.ServiceProcess.dll /r:System.Management.dll `
    src\RemoteSetup.cs src\Program.cs src\ServerConfig.g.cs
if ($LASTEXITCODE -ne 0) { throw "Build gagal ($LASTEXITCODE)" }
Write-Host "OK -> $PSScriptRoot\dist\RemoteSetup.exe"
