# Builds a release folder and zip: the self-contained PC app plus the TV app, the PS5 bridge, adb, the general
# translation standard, licenses and a release appsettings.json without personal values.
#
#   powershell -File tools\make-release.ps1 -Version 1.0
#
# Build the TV APK first (tv\build.ps1) and the bridge (bridge\build-ffmpeg.sh once, then bridge\build-bridge.sh) with
# matching versions.
param(
    [string]$Version = '1.0',
    [string]$OutRoot = 'F:\Releases',
    [string]$TvApk = 'F:\Builds\ps5-subtitle\tv\PS5-Subtitle-TV.apk',
    [string]$TvFontLicenses = (Join-Path $PSScriptRoot '..\..\tv\assets\fonts\licenses'),
    [string]$BridgeBin = 'F:\Builds\ps5-subtitle\bridge\bin',
    [string]$BridgeSource = (Join-Path $PSScriptRoot '..\..\bridge'),
    [string]$PlatformTools = 'C:\Users\Admin\AndroidSdk\platform-tools'
)
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot -Parent
$release = Join-Path $OutRoot "PS5-Subtitle-$Version"
$app = Join-Path $release 'app'

if (Test-Path $release) { Remove-Item $release -Recurse -Force -Confirm:$false }

# 1. Self-contained PC app (no .NET install needed on the target PC).
& dotnet publish (Join-Path $project 'Ps5SubTranslator.csproj') -c Release -r win-x64 --self-contained true -o $app
if ($LASTEXITCODE) { throw 'dotnet publish failed' }
# Debug symbols are of no use to players.
Get-ChildItem $app -Recurse -Filter *.pdb | Remove-Item -Force -Confirm:$false

# 2. Parts the app finds next to its exe (paths in the release appsettings.json are relative to it).
# The game profiles (app\profiles) come with dotnet publish.
New-Item -ItemType Directory -Force "$app\bridge", "$app\tools", "$app\tv", "$app\licenses" | Out-Null
Get-ChildItem $BridgeBin -File | Where-Object { $_.Name -notin 'bridge.log', 'frame.bmp' } |
    Copy-Item -Destination "$app\bridge"
'adb.exe', 'AdbWinApi.dll', 'AdbWinUsbApi.dll' | ForEach-Object { Copy-Item "$PlatformTools\$_" "$app\tools\" }
Copy-Item $TvApk "$app\tv\PS5-Subtitle-TV.apk"

# 3. Licenses, and the bridge source (chiaki-ng is AGPL v3).
Copy-Item "$BridgeSource\tmremoteplay\COPYING" "$app\licenses\tmremoteplay-COPYING.txt"
New-Item -ItemType Directory -Force "$app\licenses\ps5bridge-source" | Out-Null
Copy-Item "$BridgeSource\src", "$BridgeSource\CMakeLists.txt", "$BridgeSource\build-bridge.sh" `
    "$app\licenses\ps5bridge-source\" -Recurse
Get-ChildItem $TvFontLicenses | Copy-Item -Destination "$app\licenses\"
if (Test-Path "$PlatformTools\NOTICE.txt") { Copy-Item "$PlatformTools\NOTICE.txt" "$app\licenses\adb-NOTICE.txt" }

# 4. Release settings: no PS5 address or PSN account (saved per user when pairing), app-relative paths, no OCR
#    debug images.
$config = Get-Content (Join-Path $project 'appsettings.json') -Raw | ConvertFrom-Json
$t = $config.Translator
$t.Ps5Host = ''
$t.PsnAccountId = ''
$t.BridgeExePath = 'bridge\ps5bridge.exe'
$t.AdbPath = ''
$t.TvApkPath = 'tv\PS5-Subtitle-TV.apk'
$t.RecordOcr = $false
$t.GameProfilePath = ''
[IO.File]::WriteAllText("$app\appsettings.json", ($config | ConvertTo-Json -Depth 6), (New-Object Text.UTF8Encoding $false))

# 5. Read-me and zip.
Copy-Item (Join-Path $PSScriptRoot 'release-README.txt') "$release\README.txt"
$zip = "$release.zip"
if (Test-Path $zip) { Remove-Item $zip -Force -Confirm:$false }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($release, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
Write-Host ("OK -> {0} ({1:N0} MB)" -f $zip, ((Get-Item $zip).Length / 1MB))
