$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dotnetDir = Join-Path $root ".tools\dotnet"
$dotnet = Join-Path $dotnetDir "dotnet.exe"
if (Test-Path -LiteralPath $dotnet) {
    Write-Host "Local .NET SDK already present: $dotnet"
    exit 0
}

New-Item -ItemType Directory -Force -Path (Join-Path $root ".tools") | Out-Null
$installer = Join-Path $root ".tools\dotnet-install.ps1"
if (-not (Test-Path -LiteralPath $installer)) {
    Invoke-WebRequest -Uri "https://dot.net/v1/dotnet-install.ps1" -OutFile $installer -UseBasicParsing
}
$ps = Join-Path $env:SystemRoot "System32\WindowsPowerShell\v1.0\powershell.exe"
& $ps -NoProfile -ExecutionPolicy Bypass -File $installer -Channel "10.0" -Quality "GA" -InstallDir $dotnetDir -NoPath
if ($LASTEXITCODE -ne 0) { throw ".NET SDK bootstrap failed." }
if (-not (Test-Path -LiteralPath $dotnet)) { throw "dotnet.exe not found after bootstrap." }
Write-Host "Installed local .NET SDK to $dotnetDir"
