<#
.SYNOPSIS
  Builds the Chrome extension into one folder to load with "Load unpacked".

.DESCRIPTION
  Type-checks the OCR TypeScript (ocr/), checks the plain scripts (src/), bundles ocr/offscreen.ts with esbuild, and
  copies the extension files, the onnxruntime-web CPU runtime and the PC app's recognition model
  (pc/Models/PP-OCRv6_small_rec) next to it. Output: F:\Builds\ps5-subtitle\chrome-youtube when an F: drive exists,
  otherwise chrome-youtube\dist (git-ignored), or -Out.

  -Zip also packs the build, with the install guide CAI-DAT.txt, into chrome-youtube\release\phu-de-viet-<version>.zip
  (git-ignored) to install on other computers with "Load unpacked". The zip holds no settings or API key: those live in
  the browser's storage, not in the extension's files.
#>
param(
  [string]$Out,
  [switch]$Zip
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$modelDir = Join-Path $root '..\pc\Models\PP-OCRv6_small_rec'
$ortDist = Join-Path $root 'node_modules\onnxruntime-web\dist'

if (-not $Out) {
  $Out = if (Test-Path 'F:\') { 'F:\Builds\ps5-subtitle\chrome-youtube' } else { Join-Path $root 'dist' }
}

Push-Location $root
try {
  if (-not (Test-Path 'node_modules')) {
    npm ci
    if ($LASTEXITCODE) { throw 'npm ci failed' }
  }

  npx tsc --noEmit -p tsconfig.json
  if ($LASTEXITCODE) { throw 'TypeScript check failed' }
  foreach ($script in Get-ChildItem 'src\*.js') {
    node --check $script.FullName
    if ($LASTEXITCODE) { throw "Syntax error in $($script.Name)" }
  }

  # Only ever clear a folder this script made (it holds a manifest.json) or an empty one.
  if (Test-Path $Out) {
    $isOurs = Test-Path (Join-Path $Out 'manifest.json')
    $isEmpty = -not (Get-ChildItem $Out -Force | Select-Object -First 1)
    if (-not ($isOurs -or $isEmpty)) { throw "$Out is not an earlier build output; choose another -Out" }
    Remove-Item $Out -Recurse -Force
  }
  New-Item -ItemType Directory -Force $Out, "$Out\src", "$Out\ocr", "$Out\ort", "$Out\models\rec" | Out-Null

  Copy-Item 'manifest.json', 'options.html', 'offscreen.html' $Out
  Copy-Item 'src\*' "$Out\src"

  # The ort.wasm.min.mjs entry (condition below) loads ort-wasm-simd-threaded.mjs/.wasm from ort/ at run time.
  npx esbuild 'ocr/offscreen.ts' --bundle --format=esm --target=chrome116 `
    --conditions=onnxruntime-web-use-extern-wasm --outfile="$Out\ocr\offscreen.js" --log-level=warning
  if ($LASTEXITCODE) { throw 'esbuild failed' }
  Copy-Item "$ortDist\ort-wasm-simd-threaded.mjs", "$ortDist\ort-wasm-simd-threaded.wasm" "$Out\ort"

  Copy-Item "$modelDir\inference.onnx", "$modelDir\inference.yml" "$Out\models\rec"

  $size = (Get-ChildItem $Out -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
  Write-Host ("Built {0} ({1:N1} MB). Load it in chrome://extensions with 'Load unpacked'." -f $Out, $size)

  if ($Zip) {
    $version = (Get-Content 'manifest.json' -Raw | ConvertFrom-Json).version
    $releaseDir = Join-Path $root 'release'
    New-Item -ItemType Directory -Force $releaseDir | Out-Null
    $zipPath = Join-Path $releaseDir "phu-de-viet-$version.zip"
    Copy-Item 'CAI-DAT.txt' $Out
    Compress-Archive -Path "$Out\*" -DestinationPath $zipPath -CompressionLevel Optimal -Force
    $zipSize = (Get-Item $zipPath).Length / 1MB
    Write-Host ("Packed {0} ({1:N1} MB)." -f $zipPath, $zipSize)
  }
}
finally {
  Pop-Location
}
