param(
    [ValidateSet("Debug", "Release")][string]$Configuration = "Release",
    [switch]$Test
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
$dotnet = Join-Path $root ".tools\dotnet\dotnet.exe"
if (-not (Test-Path -LiteralPath $dotnet)) { & (Join-Path $PSScriptRoot "bootstrap.ps1") }

$temp = Join-Path $root ".tools\temp"
New-Item -ItemType Directory -Force -Path $temp, (Join-Path $root ".tools\dotnet-home"), (Join-Path $root ".tools\nuget-http-cache") | Out-Null
$env:TEMP = $temp
$env:TMP = $temp
$env:DOTNET_CLI_HOME = Join-Path $root ".tools\dotnet-home"
$env:NUGET_HTTP_CACHE_PATH = Join-Path $root ".tools\nuget-http-cache"
$env:NUGET_PLUGINS_CACHE_PATH = Join-Path $root ".tools\nuget-plugins-cache"
$env:DOTNET_NOLOGO = "1"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$configFile = Join-Path $root "NuGet.Config"
$roamingNuget = Join-Path $env:APPDATA "NuGet"
if (-not (Test-Path -LiteralPath $roamingNuget)) { New-Item -ItemType Directory -Force -Path $roamingNuget | Out-Null }

& $dotnet restore (Join-Path $root "Yuyi.sln") --configfile $configFile --verbosity quiet
if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed." }
& $dotnet build (Join-Path $root "Yuyi.sln") -c $Configuration --no-restore --verbosity minimal
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed." }
if ($Test) {
    & $dotnet test (Join-Path $root "tests\Yuyi.Tests\Yuyi.Tests.csproj") -c $Configuration --no-build --no-restore --verbosity minimal
    if ($LASTEXITCODE -ne 0) { throw "Tests failed." }
}
Write-Host "Build complete ($Configuration)."
