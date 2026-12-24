# Installs the freshly built installer the way a person would, starts the app,
# and uninstalls it again. For a build machine: it uses this account's own Budget.
param([string]$Version = "1.0.0", [string]$Pictures = "pictures")
$ErrorActionPreference = "Stop"
Set-Location (Join-Path $PSScriptRoot "..")
$app = "$env:LOCALAPPDATA\Programs\Budget"
$data = "$env:LOCALAPPDATA\Budget"
$command = "HKCU:\Software\Classes\budgetapp\shell\open\command"
$shortcut = "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\Budget.lnk"
New-Item $Pictures -ItemType Directory -Force | Out-Null
if (Test-Path $data) { throw "There is a Budget here already; this would not be a first start." }

function Expect([bool]$Holds, [string]$What) { if ($Holds) { "ok   $What" } else { throw "FAIL $What" } }
function Install { Start-Process "dist\Budget-Setup-$Version.exe" "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=$Pictures\install.log" -Wait -PassThru }
function Capture([string]$Name) {
    Add-Type -AssemblyName System.Windows.Forms, System.Drawing
    $bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $picture = New-Object System.Drawing.Bitmap $bounds.Width, $bounds.Height
    [System.Drawing.Graphics]::FromImage($picture).CopyFromScreen(0, 0, 0, 0, $picture.Size)
    $picture.Save((Join-Path (Resolve-Path $Pictures) "$Name.png"))
}

$setup = Install
Expect ($setup.ExitCode -eq 0) "the installer runs without asking anything"
Expect (Test-Path "$app\Budget.exe") "the app is in this user's own programs"
Expect (Test-Path $shortcut) "it is in the Start menu"
Expect ((Get-ItemProperty $command).'(default)' -eq "`"$app\Budget.exe`" `"%1`"") "Windows knows where the bank's reply goes"
Expect ($null -ne (Get-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*" | Where-Object DisplayName -eq "Budget")) "it is listed under installed apps"

$watch = [Diagnostics.Stopwatch]::StartNew()
$running = Start-Process $shortcut -PassThru
while (-not (Test-Path "$data\budget.sqlite") -and $watch.Elapsed.TotalSeconds -lt 40) { Start-Sleep -Milliseconds 200 }
Expect (Test-Path "$data\budget.sqlite") "it starts and makes its database ($([int]$watch.Elapsed.TotalSeconds) s)"
Start-Sleep 6
$first = Get-Process Budget
Expect (@($first).Count -eq 1) "one copy runs"
Expect ($first.MainWindowTitle -eq "Budget") "its window is open"
Expect (-not (Test-Path "$data\last-error.txt")) "nothing went wrong on the way"
Capture "installed-first-start"
Add-Type -Namespace Native -Name Window -MemberDefinition '[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr window, int how);'
[Native.Window]::ShowWindow($first.MainWindowHandle, 3) | Out-Null
Start-Sleep 2
Capture "installed-maximized"
[Native.Window]::ShowWindow($first.MainWindowHandle, 9) | Out-Null

# What the browser does after the bank: opens the address.
Start-Process "budgetapp://auth?code=test&state=nobody"
Start-Sleep 5
Get-ChildItem $data -Filter last-error.txt | Get-Content
Expect (@(Get-Process Budget -ErrorAction SilentlyContinue).Count -eq 1) "the bank's reply reaches the running copy"

# Installing again is how an update works; the app is open and keeps its data.
Set-Content "$data\marker.txt" "still here"
$setup = Install
Expect ($setup.ExitCode -eq 0) "it installs over an open copy"
Expect (Test-Path "$data\marker.txt") "and leaves the data alone"

Get-Process Budget -ErrorAction SilentlyContinue | Stop-Process
Start-Sleep 1
Start-Process "$app\unins000.exe" "/VERYSILENT /SUPPRESSMSGBOXES" -Wait
Start-Sleep 3
Expect (-not (Test-Path "$app\Budget.exe")) "uninstalling removes the app"
Expect (-not (Test-Path "HKCU:\Software\Classes\budgetapp")) "and the bank address"
Expect (Test-Path "$data\budget.sqlite") "but keeps the entries"
Remove-Item $data -Recurse -Force
