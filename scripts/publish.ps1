param(
    [string]$Version = "1.37.0",
    [switch]$SkipTests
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

if (-not $SkipTests) {
    & (Join-Path $PSScriptRoot "build.ps1") -Configuration "Release" -Test
    if ($LASTEXITCODE -ne 0) { throw "Pre-publish tests failed." }
}

$release = Join-Path $root "artifacts\release"
$dist = Join-Path $root "dist"
if (Test-Path -LiteralPath $release) { Remove-Item -LiteralPath $release -Recurse -Force }
New-Item -ItemType Directory -Force -Path (Join-Path $release "yuyi"), $dist | Out-Null

$publishArgs = @("-c", "Release", "-r", "win-x64", "--self-contained", "true", "--verbosity", "quiet", "-p:DebugType=None", "-p:DebugSymbols=false")
& $dotnet restore (Join-Path $root "src\Yuyi.App\Yuyi.App.csproj") -r win-x64 --configfile $configFile --verbosity quiet
if ($LASTEXITCODE -ne 0) { throw "Yuyi restore failed." }
& $dotnet publish (Join-Path $root "src\Yuyi.App\Yuyi.App.csproj") @publishArgs --no-restore -o (Join-Path $release "yuyi")
if ($LASTEXITCODE -ne 0) { throw "Yuyi publish failed." }

# One product, one package: subtitle translation and the built-in voice translation module.
# Settings, models and data stay next to the exe in portable mode.
New-Item -ItemType File -Force -Path (Join-Path $release "yuyi\portable.flag") | Out-Null
Copy-Item -LiteralPath (Join-Path $root "README.md") -Destination (Join-Path $release "yuyi\README.md") -Force
Copy-Item -LiteralPath (Join-Path $root "LICENSE") -Destination (Join-Path $release "yuyi\LICENSE") -Force
Copy-Item -LiteralPath (Join-Path $root "THIRD_PARTY_NOTICES.md") -Destination (Join-Path $release "yuyi\THIRD_PARTY_NOTICES.md") -Force

$yuyiName = ([string]::new([char[]]@(0x8BED, 0x8BD1))) + "-" + $Version + "-win-x64.zip"
$yuyiZip = Join-Path $dist $yuyiName
if (Test-Path -LiteralPath $yuyiZip) { Remove-Item -LiteralPath $yuyiZip -Force }

Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory((Join-Path $release "yuyi"), $yuyiZip, [IO.Compression.CompressionLevel]::Optimal, $false)
Copy-Item -LiteralPath (Join-Path $root "README.md") -Destination (Join-Path $dist "README.md") -Force

$hash = (Get-FileHash -LiteralPath $yuyiZip -Algorithm SHA256).Hash.ToLowerInvariant()
$sumsFile = Join-Path $dist "SHA256SUMS.txt"
[IO.File]::WriteAllText($sumsFile, ($hash + "  " + (Split-Path -Leaf $yuyiZip) + "`r`n"), (New-Object System.Text.UTF8Encoding($false)))
Write-Host "Published:"
Get-ChildItem -LiteralPath $dist -File | Select-Object Name, Length | Format-Table -AutoSize
