# Replaces the vendored chiaki-ng copy in bridge\tmremoteplay with a trimmed copy of upstream at -Commit (default: newest main).
#
#   powershell -File bridge\update-tmremoteplay.ps1 -Commit f30da0aaeb96fc0026cc03683153f682352e7d7c
#
# Afterwards: review "git diff --stat bridge/tmremoteplay", rebuild (build-bridge.sh), test, update VENDORED.md.
param(
    [string]$Commit = 'main',
    [string]$Upstream = 'https://github.com/chiaki-ng/chiaki-ng.git',
    [string]$WorkDir = (Join-Path $env:TEMP 'chiaki-ng-update')
)
$ErrorActionPreference = 'Stop'
$target = Join-Path $PSScriptRoot 'tmremoteplay'
$keepNotes = Join-Path $target 'VENDORED.md'
$notes = if (Test-Path $keepNotes) { Get-Content $keepNotes -Raw } else { $null }

if (Test-Path $WorkDir) { Remove-Item -LiteralPath $WorkDir -Recurse -Force }
git clone --quiet $Upstream $WorkDir
if ($LASTEXITCODE) { throw 'git clone failed' }
git -C $WorkDir checkout --quiet $Commit
if ($LASTEXITCODE) { throw "commit $Commit not found" }
# Only the submodules the library build needs (curl comes from the system).
git -C $WorkDir submodule update --init --quiet third-party/nanopb third-party/jerasure third-party/gf-complete
if ($LASTEXITCODE) { throw 'submodule update failed' }
$sha = git -C $WorkDir rev-parse HEAD

# Trim exactly like the vendored copy (see VENDORED.md).
foreach ($dir in '.git', '.builds', '.github', 'android', 'assets', 'docs', 'gui', 'scripts', 'switch', 'test',
                 'third-party\curl', 'third-party\cpp-steam-tools') {
    $path = Join-Path $WorkDir $dir
    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
}
Get-ChildItem $WorkDir -Recurse -Force -Filter '.git' | ForEach-Object { Remove-Item -LiteralPath $_.FullName -Recurse -Force }
Remove-Item -LiteralPath (Join-Path $WorkDir '.gitmodules') -Force -ErrorAction SilentlyContinue

Remove-Item -LiteralPath $target -Recurse -Force
Move-Item -LiteralPath $WorkDir -Destination $target
if ($notes) { Set-Content -LiteralPath $keepNotes -Value $notes -NoNewline }
Write-Host "tmremoteplay (chiaki-ng) replaced with upstream $sha. Update the commits in VENDORED.md after testing."
