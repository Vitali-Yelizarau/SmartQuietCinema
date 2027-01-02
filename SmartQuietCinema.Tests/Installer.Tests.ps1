<#
.SYNOPSIS
Tests the script of the installer with small replacement programs in a temporary folder.

.DESCRIPTION
Compiles Installer/SmartQuietCinema.iss as a test build. It has another identity, other object names, no administrator rights and no entry in the registry, and everything it
creates is inside one temporary folder. The real application, its settings, VB-CABLE and the sound are never touched. What remains unproven: the UAC dialog, the folder
below Program Files, the entry in the installed apps of Windows, and everything that the real helper does.

Run Installer/Build-Installer.ps1 once before, because it prepares the compiler.

.PARAMETER Keep
Keeps the temporary folder.
#>
[CmdletBinding()]
param([switch]$Keep)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
$script = Join-Path $repository 'Installer\SmartQuietCinema.iss'
$compiler = Get-ChildItem -Path (Join-Path $repository 'Installer\obj\InnoSetup-*\tools\ISCC.exe') -ErrorAction SilentlyContinue | Select-Object -Last 1
if (-not $compiler) { throw 'The compiler is missing. Run Installer\Build-Installer.ps1 first.' }

$root = Join-Path ([IO.Path]::GetTempPath()) ('SqcInstallerTest-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
$app = Join-Path $root 'app'
$helperLog = Join-Path $root 'helper.log'
$shortcut = Join-Path $root 'menu\Smart Quiet Cinema.lnk'
New-Item -ItemType Directory -Path $root, (Join-Path $root 'menu'), (Join-Path $root 'desktop') | Out-Null
$script:passed = 0
$DamageOffset = 2000 # Inside the compressed files, which begin with a mark of Inno Setup.
$script:run = 0

# The replacement for the application. It owns the same objects and closes on request, unless the file "stubborn" exists.
$applicationSource = @'
using System; using System.IO; using System.Reflection; using System.Threading;
[assembly: AssemblyFileVersion("VERSION.0")]
static class Program {
    static void Main() {
        string root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".."));
        bool isNew;
        using (new Mutex(false, @"Local\Test.SmartQuietCinema.SingleInstance.Main", out isNew))
        using (var close = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Test.SmartQuietCinema.SingleInstance.Close")) {
            File.WriteAllText(Path.Combine(root, "running.txt"), "");
            for (int second = 0; second < 60; second++) if (close.WaitOne(1000) && !File.Exists(Path.Combine(root, "stubborn"))) break;
            File.Delete(Path.Combine(root, "running.txt"));
        }
    }
}
'@

# The replacement for the helper. It writes down its task and returns the prepared code, or the success without any finding.
$helperSource = @'
using System; using System.IO; using System.Linq; using System.Threading;
static class Program {
    static int Main(string[] arguments) {
        string root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".."));
        bool isHeld;
        using (new Mutex(false, @"Global\Test.SmartQuietCinema.Maintenance", out isHeld)) File.AppendAllText(Path.Combine(root, "helper.log"), string.Join(" ", arguments) + (isHeld ? "" : " [held]") + "\r\n");
        string answers = Path.Combine(root, "answers.txt");
        string answer = File.Exists(answers) ? File.ReadAllLines(answers).FirstOrDefault(line => line.StartsWith(arguments[0] + "=")) : null;
        return answer == null ? 0x60000000 : Convert.ToInt32(answer.Substring(arguments[0].Length + 1), 16);
    }
}
'@

function Assert([bool]$Condition, [string]$Text) {
    if (-not $Condition) { throw "FAILED: $Text" }
    $script:passed++
    Write-Host "  ok: $Text"
}

# Compiles an installer for one version. The version 1.1.0 has one file less and one file more.
function New-TestInstaller([string]$Version) {
    $payload = Join-Path $root "payload-$Version"
    New-Item -ItemType Directory -Path (Join-Path $payload 'sub') | Out-Null
    Add-Type -TypeDefinition $applicationSource.Replace('VERSION', $Version) -OutputAssembly (Join-Path $payload 'SmartQuietCinema.Maui.exe') -OutputType WindowsApplication
    Add-Type -TypeDefinition $helperSource -OutputAssembly (Join-Path $payload 'SmartQuietCinema.Helper.exe') -OutputType WindowsApplication
    Copy-Item -LiteralPath (Join-Path (Split-Path -Parent $compiler.FullName) 'SetupClassicIcon.ico') -Destination (Join-Path $payload 'appicon.ico')
    Set-Content -LiteralPath (Join-Path $payload 'sub\common.txt') -Value "common $Version"
    Set-Content -LiteralPath (Join-Path $payload "sub\only-$Version.txt") -Value $Version
    $lines = Get-ChildItem -LiteralPath $payload -File -Recurse | ForEach-Object { "$($_.FullName.Substring($payload.Length + 1))|$($_.Length)" }
    [IO.File]::WriteAllLines((Join-Path $payload 'SmartQuietCinema.files.txt'), [string[]]$lines, [Text.Encoding]::ASCII)
    & $compiler.FullName --quiet --no-signing "--output-dir=$root" "/DAppVersion=$Version" "/DPayloadFolder=$payload" '/DRecoveryFormat=1' "/DTestFolder=$root" $script | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "The compilation failed with exit code $LASTEXITCODE." }
    return Join-Path $root "SmartQuietCinema-Setup-$Version-x64.exe"
}

# Runs a setup or the uninstaller without windows and returns its exit code.
function Invoke-Silent([string]$Path, [string[]]$More = @()) {
    Remove-Item -LiteralPath $helperLog -ErrorAction SilentlyContinue
    $script:run++
    $process = Start-Process -FilePath $Path -ArgumentList (@('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$root\run-$($script:run).log`"") + $More) -Wait -PassThru
    return $process.ExitCode
}

function Get-InstalledVersion { if (Test-Path -LiteralPath "$app\SmartQuietCinema.Maui.exe") { (Get-Item -LiteralPath "$app\SmartQuietCinema.Maui.exe").VersionInfo.FileVersion } else { '' } }
function Get-HelperLog { if (Test-Path -LiteralPath $helperLog) { (Get-Content -LiteralPath $helperLog) -join '; ' } else { '' } }
function Test-Clean { -not (Test-Path -LiteralPath "$app.previous") -and -not (Test-Path -LiteralPath "$app.removed") }
function Start-Application {
    $process = Start-Process -FilePath "$app\SmartQuietCinema.Maui.exe" -PassThru
    for ($attempt = 0; $attempt -lt 50 -and -not (Test-Path -LiteralPath "$root\running.txt"); $attempt++) { Start-Sleep -Milliseconds 100 }
    return $process
}

try {
    Write-Host 'Compile the test installers'
    $first = New-TestInstaller '1.0.0'
    $second = New-TestInstaller '1.1.0'

    Write-Host 'First installation'
    Assert ((Invoke-Silent $first) -eq 0) 'the setup succeeds'
    Assert ((Get-InstalledVersion) -eq '1.0.0.0' -and (Test-Path -LiteralPath $shortcut) -and (Test-Clean)) 'files and shortcut exist, and nothing is left over'
    Assert (-not (Test-Path -LiteralPath (Join-Path $root 'desktop\*'))) 'the shortcut on the desktop is optional'

    Write-Host 'Repair'
    Set-Content -LiteralPath "$app\sub\common.txt" -Value 'damaged'
    Remove-Item -LiteralPath "$app\sub\only-1.0.0.txt"
    Set-Content -LiteralPath "$app\sub\foreign.txt" -Value 'of somebody else'
    Assert ((Invoke-Silent $first) -eq 0) 'the setup succeeds'
    Assert ((Get-Content -LiteralPath "$app\sub\common.txt") -eq 'common 1.0.0' -and (Test-Path -LiteralPath "$app\sub\only-1.0.0.txt")) 'damaged and missing files are back'
    Assert ((Test-Path -LiteralPath "$app\sub\foreign.txt") -and (Test-Clean)) 'an unknown file is kept'
    Assert ((Get-HelperLog) -notmatch 'backup|delete|vbcable') 'neither data nor VB-CABLE is touched'

    Write-Host 'Update'
    Assert ((Invoke-Silent $second) -eq 0 -and (Get-InstalledVersion) -eq '1.1.0.0') 'the newer version replaces the older one'
    Assert (-not (Test-Path -LiteralPath "$app\sub\only-1.0.0.txt") -and (Test-Path -LiteralPath "$app\sub\only-1.1.0.txt") -and (Test-Path -LiteralPath "$app\sub\foreign.txt")) 'an old file disappears, and the unknown one stays'

    Write-Host 'Downgrade'
    Assert ((Invoke-Silent $first) -ne 0 -and (Get-InstalledVersion) -eq '1.1.0.0') 'it never happens without an explicit choice'
    Set-Content -LiteralPath "$root\answers.txt" -Value 'data-backup=60010000'
    Assert ((Invoke-Silent $first '/DOWNGRADE') -ne 0 -and (Get-InstalledVersion) -eq '1.1.0.0' -and (Test-Clean)) 'nothing changes when the settings cannot be saved'
    Set-Content -LiteralPath "$root\answers.txt" -Value 'data-status=60000030'
    Assert ((Invoke-Silent $first '/DOWNGRADE') -ne 0 -and (Get-InstalledVersion) -eq '1.1.0.0' -and (Get-HelperLog) -notmatch 'backup') 'nothing changes when the older version cannot restore the sound'
    Remove-Item -LiteralPath "$root\answers.txt"
    Assert ((Invoke-Silent $first '/DOWNGRADE') -eq 0 -and (Get-InstalledVersion) -eq '1.0.0.0') 'the older version replaces the newer one'
    Assert ((Get-HelperLog) -like 'data-status 1 `[held`]; data-backup 1.1.0* `[held`]; data-status 1 `[held`]') 'the settings were saved before, and the application could not start meanwhile'

    Write-Host 'Running application'
    $running = Start-Application
    Assert ((Invoke-Silent $second) -eq 0 -and $running.HasExited -and (Get-InstalledVersion) -eq '1.1.0.0') 'it closes by itself, and the update continues'
    New-Item -ItemType File -Path "$root\stubborn" | Out-Null
    $running = Start-Application
    Assert ((Invoke-Silent $second) -ne 0 -and -not $running.HasExited) 'one that does not close is never terminated'
    Assert ((Get-InstalledVersion) -eq '1.1.0.0' -and (Test-Clean)) 'and nothing changes'
    Assert ((Invoke-Silent "$app\unins000.exe") -ne 0 -and (Get-InstalledVersion) -eq '1.1.0.0') 'the uninstallation waits for it too'
    Stop-Process -InputObject $running # The own replacement program.
    $running.WaitForExit()
    Remove-Item -LiteralPath "$root\stubborn", "$root\running.txt" -ErrorAction SilentlyContinue

    Write-Host 'Obstacles'
    $isNew = $false
    $device = New-Object Threading.Mutex($false, 'Global\Test.SmartQuietCinema.DeviceOperation', [ref]$isNew)
    Assert ((Invoke-Silent $second) -ne 0 -and (Invoke-Silent "$app\unins000.exe") -ne 0 -and (Get-InstalledVersion) -eq '1.1.0.0') 'an operation with VB-CABLE blocks the setup and the uninstallation'
    $device.Dispose()
    $locked = [IO.File]::Open("$app\sub\common.txt", 'Open', 'Read', 'None')
    Assert ((Invoke-Silent $second) -ne 0 -and (Test-Clean) -and (Get-InstalledVersion) -eq '1.1.0.0') 'a file in use prevents the change completely'
    $locked.Dispose()

    Write-Host 'Failure and interruption'
    $damaged = Join-Path $root 'damaged.exe'
    $bytes = [IO.File]::ReadAllBytes($first)
    $position = [Text.Encoding]::GetEncoding(28591).GetString($bytes).LastIndexOf("zlb$([char]0x1A)", [StringComparison]::Ordinal) + $DamageOffset
    $bytes[$position] = $bytes[$position] -bxor 0xFF
    [IO.File]::WriteAllBytes($damaged, $bytes)
    Assert ((Invoke-Silent $damaged '/DOWNGRADE') -ne 0 -and (Get-Content -LiteralPath "$root\run-$script:run.log" -Raw) -match 'Rolling back') 'a damaged installer fails in the middle of the installation'
    Assert ((Get-InstalledVersion) -eq '1.1.0.0' -and (Test-Path -LiteralPath "$app\sub\foreign.txt") -and (Test-Path -LiteralPath $shortcut) -and (Test-Clean)) 'and the previous version is complete again'
    Rename-Item -LiteralPath $app -NewName 'app.previous'
    New-Item -ItemType Directory -Path "$app\sub" | Out-Null
    Set-Content -LiteralPath "$app\sub\common.txt" -Value 'incomplete'
    Assert ((Invoke-Silent $first) -ne 0 -and (Get-InstalledVersion) -eq '1.1.0.0' -and (Test-Clean) -and (Test-Path -LiteralPath $shortcut)) 'the next start repairs an interrupted operation, also when it then refuses its own'
    Copy-Item -LiteralPath $app -Destination "$app.previous" -Recurse
    Assert ((Invoke-Silent $first) -ne 0 -and (Get-InstalledVersion) -eq '1.1.0.0' -and (Test-Clean)) 'a completed operation is not undone after an interruption at its end'

    Write-Host 'Uninstallation'
    Set-Content -LiteralPath "$root\answers.txt" -Value 'data-status=600000DE'
    Assert ((Invoke-Silent "$app\unins000.exe") -eq 0) 'the uninstaller succeeds'
    for ($attempt = 0; $attempt -lt 50 -and (Test-Path -LiteralPath "$app\unins000.exe"); $attempt++) { Start-Sleep -Milliseconds 100 }
    Assert ((Get-InstalledVersion) -eq '' -and -not (Test-Path -LiteralPath $shortcut) -and -not (Test-Path -LiteralPath "$app\unins000.exe")) 'the application is gone'
    Assert ((Get-HelperLog) -notmatch 'delete|vbcable') 'settings, logs, waiting restorations and VB-CABLE are kept without a decision'
    Assert ((Get-ChildItem -LiteralPath $app -File -Recurse | ForEach-Object Name) -eq 'foreign.txt') 'only the unknown file is left'
    Write-Host "All $script:passed checks passed."
}
finally {
    Get-Process -Name 'SmartQuietCinema.Maui' -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$root\*" } | Stop-Process
    if ($Keep) { Write-Host "Kept: $root" } else { Start-Sleep -Milliseconds 500; Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue }
}
