[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$FixtureDirectory,
    [Parameter(Mandatory)][string]$Output,
    [ValidateSet('card','banner')][string]$First = 'card',
    [string]$Dotnet = 'dotnet',
    [string]$Runner,
    [switch]$NoBuild
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$destination = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $destination) { throw 'Choose a new output path; this benchmark preserves existing results.' }
$fixtures = (Resolve-Path -LiteralPath $FixtureDirectory).Path
foreach ($name in @('card','banner')) { if (-not (Test-Path -LiteralPath (Join-Path $fixtures ($name + '.lk')))) { throw "Missing $name.lk" } }
[void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination))
if (-not $NoBuild) {
    & $Dotnet build (Join-Path $repo 'tests/Layka.App.Tests') -t:Rebuild -m:1 -c Release -p:CanvasPerformance=true
    if ($LASTEXITCODE -ne 0) { throw 'Benchmark build failed' }
}
if (-not $Runner) { $Runner = Join-Path $repo 'tests/Layka.App.Tests/bin/Release/net10.0/Layka.App.Tests.dll' }
$names = @('LAYKA_OPEN_PERF','LAYKA_OPEN_FIXTURES','LAYKA_OPEN_FIRST','LAYKA_PROFILE_DIR')
$previous = @{}
foreach ($name in $names) { $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
try {
    $env:LAYKA_OPEN_PERF = $destination
    $env:LAYKA_OPEN_FIXTURES = $fixtures
    $env:LAYKA_OPEN_FIRST = $First
    $env:LAYKA_PROFILE_DIR = [IO.Path]::ChangeExtension($destination, $null) + '-profile'
    & $Dotnet $Runner -class '*ProjectOpeningPerformance' -nocolor
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $destination)) { throw 'First-frame replay failed' }
} finally {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process') }
}
