<#
.SYNOPSIS
  Omnia'yı publish/ klasörüne derler (self-contained, .NET kurulu olması gerekmez) ve
  proje kökünde Omnia.lnk kısayolunu oluşturur.

.PARAMETER SeedFromDebug
  publish/ içinde henüz yoksa, geliştirme derlemesinin indirdiği araçları (tools/) ve
  ayarlarını (data/settings.json) kopyalar; böylece ffmpeg, Whisper modelleri vb. yeniden inmez.

.NOTES
  Windows başlangıcına hiçbir şey eklemez. publish/ içindeki tools, data, logs klasörleri
  yeniden publish'te korunur.
#>
param([switch]$SeedFromDebug)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root 'publish'
$exe = Join-Path $out 'Omnia.exe'

# Çalışan publish kopyası dosyaları kilitler.
$running = Get-Process Omnia -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }
if ($running) {
    Write-Host 'publish\Omnia.exe çalışıyor; kapatılıyor (devam eden işler iptal olur).'
    $running | Stop-Process -Force
    Start-Sleep -Seconds 1
}

dotnet publish (Join-Path $root 'src\Omnia') -c Release -r win-x64 --self-contained true -o $out -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish başarısız.' }

if ($SeedFromDebug) {
    $debug = Join-Path $root 'src\Omnia\bin\Debug\net10.0-windows'
    if ((Test-Path "$debug\tools") -and -not (Test-Path "$out\tools")) {
        Write-Host 'Araçlar geliştirme derlemesinden kopyalanıyor...'
        Copy-Item "$debug\tools" "$out\tools" -Recurse
    }
    if ((Test-Path "$debug\data\settings.json") -and -not (Test-Path "$out\data\settings.json")) {
        New-Item -ItemType Directory -Force "$out\data" | Out-Null
        Copy-Item "$debug\data\settings.json" "$out\data\settings.json"
    }
}

# Proje kökünde kısayol (başlangıç klasörüne değil).
$shell = New-Object -ComObject WScript.Shell
$link = $shell.CreateShortcut((Join-Path $root 'Omnia.lnk'))
$link.TargetPath = $exe
$link.WorkingDirectory = $out
$link.IconLocation = "$exe,0"
$link.Description = 'Omnia Local'
$link.Save()

Write-Host "Hazır: $exe"
Write-Host "Kısayol: $(Join-Path $root 'Omnia.lnk')"
