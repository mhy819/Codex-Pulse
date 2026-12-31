# Optional. The desktop widget runs without registering a plugin.
$ErrorActionPreference='Stop'
$root=$PSScriptRoot
if (!(Test-Path -LiteralPath (Join-Path $root '.agents\plugins\marketplace.json'))) {throw 'Please extract the entire ZIP first.'}
$cmd=Get-Command -Name codex.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
if ($cmd) {
    $cli=$cmd.Source
} else {
    $pkg=Get-AppxPackage -Name OpenAI.Codex -ErrorAction SilentlyContinue | Select-Object -First 1
    if (!$pkg) {throw 'Codex CLI not found. Run this script from a terminal where codex.exe is installed.'}
    $cli=Join-Path $pkg.InstallLocation 'app\resources\codex.exe'
}
& $cli plugin marketplace add $root --json
if ($LASTEXITCODE -ne 0) {throw 'Local marketplace registration failed'}
& $cli plugin add 'codex-pulse@pulse-local' --json
if ($LASTEXITCODE -ne 0) {throw 'Local plugin installation failed'}
& $cli plugin list --marketplace pulse-local --json
if ($LASTEXITCODE -ne 0) {throw 'Could not verify installation'}
