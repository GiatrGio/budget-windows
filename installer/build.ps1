# Publishes the app with everything it needs and wraps it in an installer.
# Needs the .NET 10 SDK and Inno Setup 6 (winget install JRSoftware.InnoSetup).
param([string]$Version = "1.0.0")
$ErrorActionPreference = "Stop"
Set-Location (Join-Path $PSScriptRoot "..")
if (Test-Path dist) { Remove-Item dist -Recurse -Force }

dotnet publish src/Budget/Budget.csproj -c Release -r win-x64 --self-contained -p:Version=$Version -p:DebugType=none -o dist/app
if ($LASTEXITCODE -ne 0) { throw "Publishing failed." }

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 is not installed." }
& $iscc /Qp "/DAppVersion=$Version" installer/Budget.iss
if ($LASTEXITCODE -ne 0) { throw "Building the installer failed." }
Get-Item dist/Budget-Setup-$Version.exe
