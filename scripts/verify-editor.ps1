#Requires -Version 7.0
param(
    [string]$App = 'artifacts/AppShared/Inkstone.exe',
    [string]$Output = ('artifacts/editor-regression-' + [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds())
)
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
$application = (Resolve-Path -LiteralPath $App).Path
$outputPath = [IO.Path]::GetFullPath($Output, $PWD.Path)
$artifactRoot = [IO.Path]::GetFullPath('artifacts', $PWD.Path) + [IO.Path]::DirectorySeparatorChar
if (-not $outputPath.StartsWith($artifactRoot, [StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $outputPath)) {
    throw 'Use a new project artifacts directory for isolated verification.'
}
New-Item -ItemType Directory -Path $outputPath | Out-Null
function Invoke-Verification([string]$name, [string[]]$arguments, [int]$expected) {
    $start = [Diagnostics.ProcessStartInfo]::new($application)
    $start.UseShellExecute = $false
    $start.WorkingDirectory = $PWD.Path
    $start.Environment['INKSTONE_DATA_DIR'] = Join-Path $outputPath ($name + '-profile')
    foreach ($argument in $arguments) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    if (-not $process.WaitForExit(180000)) {
        $process.Kill($true)
        throw "Timed out: $name"
    }
    if ($process.ExitCode -ne $expected) {
        $errorFile = Join-Path $outputPath "$name/error.txt"
        if (Test-Path -LiteralPath $errorFile) { Get-Content -LiteralPath $errorFile | Write-Output }
        throw "$name exited $($process.ExitCode), expected $expected"
    }
    $process.Dispose()
    Write-Output "PASS $name"
}
Invoke-Verification 'large' @('--verify-editor', '--out', (Join-Path $outputPath 'large')) 0
Invoke-Verification 'modes' @('--verify-modes', '--out', (Join-Path $outputPath 'modes')) 0
Invoke-Verification 'export' @('--verify', (Join-Path $PWD 'samples/综合验收.md'), '--out', (Join-Path $outputPath 'export')) 0
Invoke-Verification 'warnings' @('--verify', (Join-Path $PWD 'samples/异常提示验收.md'), '--out', (Join-Path $outputPath 'warnings')) 2
$large = Get-Content -LiteralPath (Join-Path $outputPath 'large/editor-report.json') | ConvertFrom-Json
$modes = Get-Content -LiteralPath (Join-Path $outputPath 'modes/mode-report.json') | ConvertFrom-Json
$export = Get-Content -LiteralPath (Join-Path $outputPath 'export/report.json') | ConvertFrom-Json
$warnings = Get-Content -LiteralPath (Join-Path $outputPath 'warnings/report.json') | ConvertFrom-Json
if ($large.status -ne 'passed' -or $modes.status -ne 'passed' -or $export.status -ne 'passed' -or $warnings.status -ne 'warnings') { throw 'Incomplete verification results' }
$report = @{
    status = 'passed'; version = ([Version](Get-Item -LiteralPath $application).VersionInfo.FileVersion).ToString(3); published = $false; application = $application
    output = $outputPath; characters = $large.characters; editorChecks = $large.checks.Count
    modeChecks = $modes.checks.Count; initialMilliseconds = $large.initialMilliseconds
    fortyEditsMilliseconds = $large.fortyEditsMilliseconds
    burstParses = $large.afterBurst.parses - $large.initial.parses
    reusedBlocks = $large.afterBurst.reusedBlocks - $large.initial.reusedBlocks
    liveDiagramRasterizations = $large.afterBurst.rasterizations
    export = $export; warnings = $warnings.warnings
}
$report | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $outputPath 'report.json') -Encoding utf8NoBOM
Write-Output "Verified actual application: $outputPath"
