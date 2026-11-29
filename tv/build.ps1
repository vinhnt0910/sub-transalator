# Builds the TV app (PS5-Subtitle-TV.apk) without Gradle: aapt2 -> javac -> d8 -> zipalign -> apksigner.
# Build files and the APK go to $BuildRoot (F:\Builds\ps5-subtitle\tv by default), not into the source tree.
param([string]$BuildRoot = 'F:\Builds\ps5-subtitle\tv')
$ErrorActionPreference = 'Stop'
$proj  = $PSScriptRoot
$sdk   = 'C:\Users\Admin\AndroidSdk'
$bt    = "$sdk\build-tools\34.0.0"
$jar   = "$sdk\platforms\android-34\android.jar"
$env:JAVA_HOME = 'C:\Program Files\Java\jdk-21.0.12'
$javaBin = "$env:JAVA_HOME\bin"
$out   = "$BuildRoot\build"
$apk   = "$BuildRoot\PS5-Subtitle-TV.apk"

if (Test-Path $out) { Remove-Item $out -Recurse -Force -Confirm:$false }
New-Item -ItemType Directory -Force "$out\gen", "$out\classes", "$out\dex" | Out-Null

# 1. Resources + manifest
& "$bt\aapt2.exe" compile --dir "$proj\res" -o "$out\res.zip"
if ($LASTEXITCODE) { throw 'aapt2 compile failed' }
$assetArgs = @(); if (Test-Path "$proj\assets") { $assetArgs = @('-A', "$proj\assets") }   # fonts packed in the app
& "$bt\aapt2.exe" link -o "$out\unsigned.apk" -I $jar --manifest "$proj\AndroidManifest.xml" @assetArgs `
    --java "$out\gen" --min-sdk-version 24 --target-sdk-version 34 `
    --version-code 30 --version-name 1.1 "$out\res.zip"
if ($LASTEXITCODE) { throw 'aapt2 link failed' }

# 2. Java -> class files
$sources = @(Get-ChildItem "$proj\src", "$out\gen" -Recurse -Filter *.java | ForEach-Object FullName)
& "$javaBin\javac.exe" -encoding UTF-8 --release 8 -Xlint:-options -classpath $jar `
    -d "$out\classes" @sources
if ($LASTEXITCODE) { throw 'javac failed' }

# 3. class files -> classes.dex
& "$javaBin\jar.exe" cf "$out\classes.jar" -C "$out\classes" .
if ($LASTEXITCODE) { throw 'jar failed' }
& "$bt\d8.bat" --release --min-api 24 --lib $jar --output "$out\dex" "$out\classes.jar"
if ($LASTEXITCODE) { throw 'd8 failed' }

# 4. Add classes.dex to the APK
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::Open("$out\unsigned.apk", 'Update')
[System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, "$out\dex\classes.dex", 'classes.dex') | Out-Null
# aapt2 on Windows names assets in sub-folders "assets/fonts\X.ttf"; Android only finds "assets/fonts/X.ttf", so
# every packed font silently fell back to the default one. Rename those entries with forward slashes.
foreach ($entry in @($zip.Entries | Where-Object { $_.FullName.Contains('\') })) {
    $fixed = $zip.CreateEntry($entry.FullName.Replace('\', '/'), [System.IO.Compression.CompressionLevel]::NoCompression)
    $from = $entry.Open(); $to = $fixed.Open(); $from.CopyTo($to); $to.Dispose(); $from.Dispose()
    $entry.Delete()
}
$zip.Dispose()

# 5. Align + sign (local debug key, generated once)
$ks = "$proj\debug.keystore"
if (-not (Test-Path $ks)) {
    & "$javaBin\keytool.exe" -genkeypair -keystore $ks -storepass android -keypass android `
        -alias debug -keyalg RSA -keysize 2048 -validity 10000 -dname 'CN=Subtitle Overlay Debug' | Out-Null
}
& "$bt\zipalign.exe" -f -p 4 "$out\unsigned.apk" "$out\aligned.apk"
if ($LASTEXITCODE) { throw 'zipalign failed' }
& "$bt\apksigner.bat" sign --ks $ks --ks-pass pass:android --key-pass pass:android `
    --out $apk "$out\aligned.apk"
if ($LASTEXITCODE) { throw 'apksigner failed' }

Write-Host "OK -> $apk"
