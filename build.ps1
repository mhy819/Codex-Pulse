param([switch]$Test, [switch]$Package, [switch]$NoBuild, [switch]$Stage)
$ErrorActionPreference='Stop'
$base=$PSScriptRoot
Push-Location -LiteralPath $base
try {
    if (($Test -and $Stage) -or ($Package -and ($Test -or $Stage))) {
        throw 'Run -Test, -Stage, and -Package separately to avoid packaging an older binary.'
    }
    $fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $bin=Join-Path $base 'plugins\codex-pulse\bin'
    $tmp=Join-Path $base 'build'
    New-Item -Path $tmp -ItemType Directory -Force | Out-Null
    if (!(Test-Path -LiteralPath "$bin\libzstd.dll")) {throw "Missing x64 libzstd.dll in $bin"}
    $common=@('/nologo','/codepage:65001','/optimize+','/platform:x64','/warn:4','/r:System.Web.Extensions.dll',
              '/r:System.Runtime.Serialization.dll','/r:System.Drawing.dll','/r:System.Windows.Forms.dll','/r:System.Xaml.dll',
              "/r:$fx\WPF\WindowsBase.dll","/r:$fx\WPF\PresentationCore.dll","/r:$fx\WPF\PresentationFramework.dll",
              "/r:$fx\WPF\UIAutomationClient.dll","/r:$fx\WPF\UIAutomationTypes.dll",'/resource:ui\Band.xaml,Band.xaml',
              '/resource:ui\Styles.xaml,Styles.xaml','/resource:ui\Widget.xaml,Widget.xaml','/resource:ui\Details.xaml,Details.xaml',
              '/resource:ui\Settings.xaml,Settings.xaml','/win32manifest:src\app.manifest')
    if ($Stage) {
        $stageDir=Join-Path $tmp 'stage'
        New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
        Copy-Item -LiteralPath "$bin\libzstd.dll" -Destination "$stageDir\libzstd.dll" -Force
        & "$fx\csc.exe" @common /target:winexe /win32icon:ui\Pulse.ico "/out:$stageDir\CodexPulse.exe" src\*.cs
        if ($LASTEXITCODE -ne 0) {throw 'Staging build failed'}
    } elseif ($Test) {
        Copy-Item -LiteralPath "$bin\libzstd.dll" -Destination "$tmp\libzstd.dll" -Force
        & "$fx\csc.exe" @common /main:Pulse.Tests /target:exe "/out:$tmp\Tests.exe" src\*.cs tests\*.cs
        if ($LASTEXITCODE -ne 0) {throw 'Test build failed'}
        & "$tmp\Tests.exe"
        if ($LASTEXITCODE -ne 0) {throw 'Tests failed'}
    } elseif (!$NoBuild) {
        if (!(Test-Path -LiteralPath 'ui\Pulse.ico')) {throw 'Missing ui\Pulse.ico'}
        & "$fx\csc.exe" @common /target:winexe /win32icon:ui\Pulse.ico "/out:$bin\CodexPulse.exe" src\*.cs
        if ($LASTEXITCODE -ne 0) {throw 'Release build failed. Exit the running widget before rebuilding.'}
        Get-Item -LiteralPath "$bin\CodexPulse.exe" | Select-Object FullName,Length
    }
    if ($Package) {
        $meta=Get-Content -LiteralPath "$bin\..\.codex-plugin\plugin.json" -Raw -Encoding UTF8 | ConvertFrom-Json
        $program=(Get-Item -LiteralPath "$bin\CodexPulse.exe").VersionInfo
        if ($program.FileVersion -ne ($meta.version + '.0') -or $program.CompanyName -ne $meta.author.name) {
            throw 'Executable version or author differs from the plugin manifest. Build the release first.'
        }
        $zip=Join-Path $base 'CodexPulse-Windows-x64.zip'
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $files=@(
          'start.cmd','README.md','README.en.md','LICENSE','install-plugin.ps1','.agents/plugins/marketplace.json',
          'docs/guide.zh-CN.md','docs/guide.en.md',
          'docs/demo/download-zh.svg','docs/demo/download-en.svg',
          'docs/demo/dashboard.png','docs/demo/cache.png','docs/demo/taskbar.png',
          'docs/demo/calendar.png','docs/demo/projects.png','docs/demo/attribution.png','docs/demo/forecast.png',
          'docs/demo/settings-zh.png','docs/demo/settings-en.png',
          'plugins/codex-pulse/.codex-plugin/plugin.json',
          'plugins/codex-pulse/bin/CodexPulse.exe','plugins/codex-pulse/bin/libzstd.dll',
          'plugins/codex-pulse/bin/LICENSE-zstd.txt','plugins/codex-pulse/skills/codex-pulse/SKILL.md',
          'plugins/codex-pulse/skills/codex-pulse/scripts/pulse.ps1'
        )
        $tmpZip=Join-Path $tmp ('release-'+[guid]::NewGuid().ToString('N')+'.zip')
        $archive=[IO.Compression.ZipFile]::Open($tmpZip,[IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($name in $files) {
                $item=Get-Item -LiteralPath (Join-Path $base $name) -Force
                if ($item.PSIsContainer -or $item.Attributes -band [IO.FileAttributes]::ReparsePoint) {throw 'Unexpected release entry'}
                [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$item.FullName,$name) | Out-Null
            }
        } finally { $archive.Dispose() }
        if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($tmpZip)) -ne $tmp) {throw 'Unexpected build directory'}
        Move-Item -LiteralPath $tmpZip -Destination $zip -Force
        Get-FileHash -LiteralPath $zip
    }
} finally {
    Pop-Location
}
