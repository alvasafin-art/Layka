[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Dotnet,
    [string]$Repository = (Split-Path -Parent $PSScriptRoot),
    [string]$OutputDirectory,
    [string]$CompatibilityProject,
    [switch]$Baseline,
    [ValidateRange(5, 1000)]
    [int]$SoakCycles = 12
)

$ErrorActionPreference = 'Stop'
$Repository = (Resolve-Path -LiteralPath $Repository).ProviderPath
$Dotnet = (Resolve-Path -LiteralPath $Dotnet).ProviderPath
if (!$OutputDirectory) {
    $OutputDirectory = Join-Path $Repository 'artifacts/ux-studio'
}
$OutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory)
$profileDirectory = Join-Path $OutputDirectory 'headless-profile'
$null = [System.IO.Directory]::CreateDirectory($OutputDirectory)

$previous = @{}
$settings = @{
    LAYKA_PROFILE_DIR = $profileDirectory
    LAYKA_STUDIO_ACCEPTANCE = $OutputDirectory
    LAYKA_STUDIO_BASELINE = if ($Baseline) { '1' } else { $null }
    LAYKA_STUDIO_SOAK_CYCLES = [string]$SoakCycles
    LAYKA_UX_LEGACY = if ($CompatibilityProject) { (Resolve-Path -LiteralPath $CompatibilityProject).ProviderPath } else { $env:LAYKA_UX_LEGACY }
}
foreach ($key in $settings.Keys) {
    $previous[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
}

try {
    foreach ($key in $settings.Keys) {
        [Environment]::SetEnvironmentVariable($key, $settings[$key], 'Process')
    }
    $selection = if ($Baseline) { 'FullyQualifiedName~StudioAcceptanceMatrixTests' } else { 'FullyQualifiedName~StudioAcceptance' }
    $project = Join-Path $Repository 'tests/Layka.App.Tests/Layka.App.Tests.csproj'
    & $Dotnet test $project -c Release --no-build --no-restore --filter $selection --logger 'trx;LogFileName=acceptance.trx' --results-directory $OutputDirectory
    if ($LASTEXITCODE -ne 0) {
        throw "Studio acceptance test process exited with code $LASTEXITCODE. Results: $OutputDirectory"
    }
}
finally {
    foreach ($key in $previous.Keys) {
        [Environment]::SetEnvironmentVariable($key, $previous[$key], 'Process')
    }
}
