param(
    [Parameter(Mandatory)][string]$AdvisorSourceDir,
    [Parameter(Mandatory)][string]$GameAssembliesDir,
    [Parameter(Mandatory)][string]$BaseLibDll,
    [switch]$StableV0111
)
$ErrorActionPreference = "Stop"

$patch = Join-Path $PSScriptRoot "..\patches\ClockedWorker.cs"
$target = if ($StableV0111) {
    Join-Path $AdvisorSourceDir "ClockedWorker.cs"
} else {
    Join-Path $AdvisorSourceDir "src\Runtime\ClockedWorker.cs"
}

Copy-Item -LiteralPath $patch -Destination $target -Force
Write-Host "Patched $target with Android TCP bridge."

$args = @(
    "build", (Join-Path $AdvisorSourceDir "AlphaDefectAdvisor.csproj"),
    "-c", "Release",
    "-p:GameDir=$GameAssembliesDir",
    "-p:BaseLibPath=$BaseLibDll"
)
if ($StableV0111) {
    $args += "-p:DefineConstants=STS2_STABLE"
}

& dotnet @args
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host "Build complete! Output DLL: $(Join-Path $AdvisorSourceDir 'bin\Release\net9.0\AlphaDefectAdvisor.dll')"
