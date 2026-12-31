param(
    [switch]$Show,
    [switch]$Online,
    [switch]$Sessions,
    [switch]$Split,
    [switch]$Days,
    [switch]$Live,
    [switch]$Insights,
    [switch]$Diagnostics,
    [switch]$Trends,
    [switch]$Scenarios,
    [switch]$Personal,
    [switch]$Health,
    [switch]$Runtime,
    [switch]$Attribution,
    [ValidateRange(1,1440)][int]$Minutes=15,
    [long]$UntilMs,
    [ValidatePattern('^\d{4}-\d{2}-\d{2}$')][string]$Date,
    [ValidatePattern('^(?:current|unknown|[a-fA-F0-9]{32})$')][string]$Project,
    [ValidateSet('total','output','uncached','requests')][string]$Metric='total',
    [string]$Turn,
    [string]$Thread,
    [ValidateSet('day','today','week','month','all')][string]$Period='all'
)
$ErrorActionPreference='Stop'
$exe=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\..\bin\CodexPulse.exe')).Path
if ($Show) {
    Start-Process -FilePath $exe -WorkingDirectory (Split-Path -Parent $exe)
    return
}
if ($Project -or $PSBoundParameters.ContainsKey('Metric')) { $Trends=$true }
if (!$PSBoundParameters.ContainsKey('Period')) {
    if ($Trends) { $Period='month' } elseif ($Sessions -and $Date) { $Period='day' }
}
$options=@('--report','--period',$Period.ToLowerInvariant())
if ($Trends) {
    $options+=@('--trends','--metric',$Metric.ToLowerInvariant())
    if ($Project) { $options+=@('--project',$Project.ToLowerInvariant()) }
}
if ($Date -and ($Trends -or $Sessions)) { $options+=@('--date',$Date) }
if ($Scenarios) { $options+='--scenarios' }
if ($Personal) { $options+='--personal' }
if ($Health) { $options+='--health' }
if ($Runtime) { $options+='--runtime' }
if ($Attribution -or $PSBoundParameters.ContainsKey('Minutes') -or $PSBoundParameters.ContainsKey('UntilMs')) {
    $options+=@('--attribution','--minutes',[string]$Minutes)
    if ($PSBoundParameters.ContainsKey('UntilMs')) {
        if ($UntilMs -lt 1 -or $UntilMs -gt [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()) { throw 'Use a past Unix time in milliseconds.' }
        $options+=@('--until-ms',[string]$UntilMs)
    }
}
if ($Online) { $options+='--online' }
if ($Sessions) { $options+='--sessions' }
if ($Split) { $options+='--split' }
if ($Days) { $options+='--days' }
if ($Live) { $options+='--live' }
if ($Insights) { $options+='--insights' }
if ($Diagnostics) { $options+='--diagnostics' }
if ($Turn) {
    if ($Turn -notmatch '^[a-fA-F0-9]{8}-(?:[a-fA-F0-9]{4}-){3}[a-fA-F0-9]{12}$') {throw 'Use a turn UUID.'}
    $options+=@('--turn',$Turn.ToLowerInvariant())
}
if ($Thread) {
    if ($Thread -ne 'current' -and $Thread -notmatch '^[a-fA-F0-9]{8}-(?:[a-fA-F0-9]{4}-){3}[a-fA-F0-9]{12}$') {
        throw 'Use current or a thread UUID.'
    }
    $options+=@('--thread',$Thread.ToLowerInvariant())
}
$result=& $exe @options | Out-String
if ($LASTEXITCODE -ne 0 -and !$result.Trim()) { throw "Codex Pulse report failed (exit $LASTEXITCODE)." }
$result
