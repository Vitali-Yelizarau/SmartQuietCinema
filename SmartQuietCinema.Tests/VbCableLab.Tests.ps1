#Requires -Version 5.1
<#
.SYNOPSIS
Tests the VB-CABLE laboratory scripts with simulated data. No program of the manufacturer is present in the test folder, and nothing of this computer is changed.
.DESCRIPTION
The setup is replaced by a small program that this script compiles. On a physical computer the entry scripts are also started for real from a folder without the vendor
archive, and have to refuse.
.PARAMETER PrivateEvidence
Optional folder with the archives of the real experiments A and B. They are only read and are never part of the repository. Without it these cases are skipped.
#>
param([string]$PrivateEvidence)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$source = Join-Path (Split-Path $PSScriptRoot -Parent) 'SmartQuietCinema.Tools.VbCableLab'
$temporary = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ('sqc-cable-lab-' + [guid]::NewGuid().ToString('N')))).FullName
$script:passed = 0
$script:failed = 0
$script:skipped = 0

function Test-Case {
    <# .SYNOPSIS
    Runs one case. It passes when the block returns only true values and throws nothing. #>
    param([string]$Name, [scriptblock]$Body)
    try { $results = @(& $Body); $isPassed = $results.Count -gt 0 -and @($results | Where-Object { $_ -isnot [bool] -or !$_ }).Count -eq 0; $detail = $results -join ', ' } catch { $isPassed = $false; $detail = "$($_.Exception.Message) $($_.ScriptStackTrace)" }
    if ($isPassed) { $script:passed++ } else { $script:failed++; Write-Host "FAIL  ${Name}: $detail" -ForegroundColor Red }
}

function Test-Refusal {
    <# .SYNOPSIS
    Tells whether a block throws a message that matches a pattern. #>
    param([scriptblock]$Body, [string]$Pattern)
    try { [void](& $Body) } catch { if ($_.Exception.Message -match $Pattern) { return $true }; throw }
    $false
}

function New-Machine {
    <# .SYNOPSIS
    Creates the signs of a VMware guest, with optional differences. #>
    param([hashtable]$Change = @{})
    $machine = @{ Manufacturer = 'VMware, Inc.'; Model = 'VMware20,1'; HypervisorPresent = $true; BiosSerialIsVMware = $true; VMwarePciDevices = 12 }
    foreach ($key in $Change.Keys) { $machine[$key] = $Change[$key] }
    [pscustomobject]$machine
}

function New-Device {
    <# .SYNOPSIS
    Creates a simulated VB-CABLE device. #>
    param([int]$Problem = 0, [string]$Version = '3.5.2.0', [bool]$Present = $true, [string]$Id = 'ROOT\MEDIA\0000', [bool]$Restart = $false, [string]$Provider = 'VB-Audio Software')
    [pscustomobject]@{ InstanceId = $Id; HardwareIds = @('VBAudioVACWDM'); IsPresent = $Present; ProblemCode = $Problem; DriverVersion = $Version; InfName = 'oem8.inf'; IsRestartRequired = $Restart; Provider = $Provider }
}

function New-Inventory {
    <# .SYNOPSIS
    Creates a simulated inventory: a clean guest, or one with VB-CABLE. #>
    param([switch]$WithCable, [int]$Boot = 5, [string]$Label = 'test')
    [pscustomobject]@{
        Label = $Label
        System = [pscustomobject]@{ Build = '26200.1'; SecureBoot = 1; SignatureEnforcement = $true; TestSigning = $false; MemoryIntegrity = $false; SmartAppControl = 0; BootId = $Boot; Uac = [pscustomobject]@{ EnableLua = 1; ConsentPromptBehaviorAdmin = 5; PromptOnSecureDesktop = 1 } }
        CableDevices = @(if ($WithCable) { New-Device }); OtherDevices = @([pscustomobject]@{ InstanceId = 'HDAUDIO\1'; IsPresent = $true; ProblemCode = 0; DriverVersion = '10.0'; InfName = 'hdaudio.inf'; IsRestartRequired = $false; Provider = 'Microsoft' })
        Endpoints = @([pscustomobject]@{ Flow = 'Playback'; State = 'Active'; Name = 'Speakers'; FormFactor = 1; IsCable = $false; Id = 'hda'; DeviceInstanceId = 'HDAUDIO\1' }; if ($WithCable) { [pscustomobject]@{ Flow = 'Playback'; State = 'Active'; Name = 'CABLE Input'; FormFactor = 1; IsCable = $true; Id = 'cable'; DeviceInstanceId = 'ROOT\MEDIA\0000' } })
        Defaults = [pscustomobject]@{ 'Playback Console' = 'hda'; 'Recording Console' = 'mic' }
        Packages = @([pscustomobject]@{ Name = 'oem1.inf'; DriverVersion = '1/1/2026,1.0'; Catalog = 'a.cat'; IsCable = $false }; if ($WithCable) { [pscustomobject]@{ Name = 'oem8.inf'; DriverVersion = '10/31/2026,3.5.2.0'; Catalog = 'vbaudio_cable64_win10.cat'; IsCable = $true } })
        Driver = @(if ($WithCable) { [pscustomobject]@{ Name = 'VBAudioVACMME'; State = 'Running'; StartMode = 'Manual' } }); Files = @(if ($WithCable) { [pscustomobject]@{ Path = '%ProgramFiles%\VB\CABLE\a.exe'; Bytes = 1; Sha256 = 'AA' } })
        Registry = @(if ($WithCable) { [pscustomobject]@{ Key = 'HKLM\VB'; Values = [pscustomobject]@{ Latency = '7168' } } }); TrustedPublishers = @(); RootCertificates = 2
        Certificates = @((New-Certificate 'Default' 'AA01'), (New-Certificate 'AuthRoot' 'AA02')); CertificateEvents = @()
        Restart = [pscustomobject]@{ ComponentServicing = $false; WindowsUpdate = $false; PendingRenames = 0; PendingCableRenames = @() }; AudioServices = @('Audiosrv=Running'); SetupProcesses = @(); Failures = @()
    }
}

function New-State {
    <# .SYNOPSIS
    Combines an inventory with the answer of the diagnostic tool. #>
    param($Inventory, [string]$State)
    [pscustomobject]@{ Inventory = $Inventory; Diagnostics = [pscustomobject]@{ State = $State; Confidence = 'Confirmed'; Action = 'None'; IsUsableForProcessing = $State -eq 'Usable'; ExitCode = 0; Findings = @() } }
}

function New-Certificate {
    <# .SYNOPSIS
    Creates a simulated certificate entry. #>
    param([string]$Store, [string]$Thumbprint, [string]$Subject = "CN=$Thumbprint", [string]$LastChange = '2026-11-24T16:25:13.0849522+01:00')
    [pscustomobject]@{ Store = $Store; Thumbprint = $Thumbprint; Subject = $Subject; LastChange = $LastChange; IsInCrypt32 = $true }
}

function New-Endpoint {
    <# .SYNOPSIS
    Creates a simulated active endpoint. #>
    param([string]$Flow, [int]$FormFactor, [string]$Id, [bool]$IsCable = $true)
    [pscustomobject]@{ Flow = $Flow; State = 'Active'; Name = $Id; FormFactor = $FormFactor; IsCable = $IsCable; Id = $Id; DeviceInstanceId = 'X' }
}

function New-Run {
    <# .SYNOPSIS
    Creates a simulated start with the members of ProgramRun. #>
    param([string]$State = 'Exited', $ErrorCode, $ProcessId = 42, $ExitCode = 0, $ErrorType)
    if ($State -ne 'Exited') { $ExitCode = $null }
    if (@('NotStarted', 'Starting', 'Unknown') -contains $State) { $ProcessId = $null }
    $time = if ($null -ne $ProcessId) { [datetime]'2027-01-02T13:31:00' } else { $null }
    [pscustomobject]@{ State = $State; ErrorCode = $ErrorCode; ProcessId = $ProcessId; ExitCode = $ExitCode; ExitCodeError = $ErrorType; StartedAt = $time; ExitedAt = $(if ($State -eq 'Exited') { $time } else { $null }) }
}

function New-Observation {
    <# .SYNOPSIS
    Creates an observation of a simulated start with the real functions. The UAC dialog was seen. #>
    param($Run = (New-Run), [object[]]$Windows = @(), [int]$Children = 0, [object[]]$Processes = @([pscustomobject]@{ Id = 7; Name = 'consent.exe' }))
    New-SetupObservation $Run (Get-SetupOutcome $Run.State $Run.ErrorCode $Children $Run.ExitCodeError) $Processes $Windows
}

try {
    # A copy without the vendor archive, so that no mistake in a guard could start a vendor program.
    $lab = [IO.Directory]::CreateDirectory((Join-Path $temporary 'lab')).FullName
    Copy-Item -Path (Join-Path $source '*') -Destination $lab
    $scripts = @(Get-ChildItem -LiteralPath $lab -Filter '*.ps1')

    foreach ($file in $scripts) {
        Test-Case "$($file.Name) parses and is plain ASCII" {
            $tokens = $null; $problems = $null
            [void][Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$tokens, [ref]$problems)
            @($problems).Count -eq 0
            [IO.File]::ReadAllText($file.FullName) -notmatch '[^\x00-\x7F]'
        }
        Test-Case "$($file.Name) contains no forbidden operation" {
            # Commands and members are read from the syntax tree, so comments and messages do not count.
            $tree = [Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$null, [ref]$null)
            $commands = @($tree.FindAll({ param($n) $n -is [Management.Automation.Language.CommandAst] }, $true) | ForEach-Object { $_.GetCommandName() } | Where-Object { $_ })
            $members = @($tree.FindAll({ param($n) $n -is [Management.Automation.Language.InvokeMemberExpressionAst] }, $true) | ForEach-Object { "$($_.Member)" })
            if ($file.Name -eq 'VbCableAudio.ps1') {
                # The audio test starts exactly one program, the Probe of this project, and may stop only this one when it hangs.
                $text = [IO.File]::ReadAllText($file.FullName)
                ([regex]::Matches($text, 'Start-Process')).Count -eq 1; $text -match 'Start-Process -FilePath \$ProbeExe '; ([regex]::Matches($text, '\.Kill\(')).Count -eq 1; $text -match '\$process\.Kill\(\)'
                $commands = @($commands | Where-Object { $_ -ne 'Start-Process' }); $members = @($members | Where-Object { $_ -ne 'Kill' })
            }
            @($commands | Where-Object { $_ -match '^(Stop-|Restart-|Remove-|Disable-|Enable-|Set-(Item|Service|Content|ExecutionPolicy)|Uninstall-|Install-|Clear-|New-ItemProperty|Rename-|Move-|Start-(Process|Service)|pnputil|devcon|reg|sc|shutdown|bcdedit|taskkill|net|cmd|iex|Invoke-Expression)' }).Count -eq 0
            @($members | Where-Object { $_ -match '^(Kill|CloseMainWindow|Delete|SetValue|DeleteValue|Terminate|Invoke)$' }).Count -eq 0
        }
    }
    Test-Case 'Only the installation and the removal script can reach the setup' {
        $users = @($scripts | Where-Object { [IO.File]::ReadAllText($_.FullName) -match 'Invoke-SetupExperiment|Start-SetupProgram|ProgramRun' } | ForEach-Object { $_.Name } | Sort-Object)
        ($users -join ',') -eq 'Invoke-VbCableInstallation.ps1,Invoke-VbCableRemoval.ps1,VbCableLab.ps1'
        @([regex]::Matches([IO.File]::ReadAllText((Join-Path $lab 'VbCableLab.ps1')), 'ProgramRun\]::Start')).Count -eq 1
    }
    Test-Case 'The native helper cannot end a process or change a device' { [IO.File]::ReadAllText((Join-Path $lab 'VbCableLab.cs')) -notmatch 'TerminateProcess|\.Kill\(|SetupDiCallClassInstaller|CM_Disable|CM_Enable|CM_Reenumerate|SetDefaultEndpoint|IPolicyConfig|SetMasterVolume|ExitWindows|\.Start\(\)\s*;\s*//' }
    Test-Case 'The helper waits for the setup but has no function that ends it' { [IO.File]::ReadAllText((Join-Path $lab 'VbCableLab.cs')) -match 'WaitForExit' -and [IO.File]::ReadAllText((Join-Path $lab 'VbCableLab.cs')) -notmatch 'RegSetValue|CertAdd|CertDelete|X509Store' }
    Test-Case 'The list of vendor files is complete' { @(Get-Content -LiteralPath (Join-Path $lab 'VendorFiles.sha256')).Count -eq 31 }

    # Real starts on this computer. Without the archive nothing could be started even if the guard were broken.
    $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    if ((Get-CimInstance Win32_ComputerSystem).Manufacturer -like 'VMware*') { $script:skipped++; Write-Host 'SKIP  The refusal on a physical computer, because this is a virtual machine.' -ForegroundColor Yellow }
    else {
        foreach ($call in @(@('Invoke-VbCableInstallation.ps1', '-Scenario', 'FreshInstall'), @('Invoke-VbCableInstallation.ps1', '-Scenario', 'DeclinedElevation'), @('Invoke-VbCableRemoval.ps1', '-Scenario', 'Removal'), @('Get-VbCableInventory.ps1', '-Label', 'host'), @('Test-VbCableAudio.ps1', '-Label', 'host'), @('Export-VbCableEvidence.ps1', '-Share', $temporary))) {
            Test-Case "$($call[0]) $($call[2]) refuses this physical computer" {
                $output = & $powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $lab $call[0]) $call[1] $call[2] | Out-String
                $LASTEXITCODE -eq 2
                $output -match 'not identified as a VMware guest' -and $output -match 'Nothing was started'
                !(Test-Path -LiteralPath (Join-Path $lab 'evidence'))
                @(Get-ChildItem -LiteralPath $lab -Filter 'pack46*').Count -eq 0
            }
        }
    }

    . (Join-Path $lab 'VbCableLab.ps1')
    function Write-Host { <# .SYNOPSIS
        Hides the output of the tested functions. Failures of this test use the real command. #> param($Object, $ForegroundColor) if ("$Object" -like 'FAIL*') { Microsoft.PowerShell.Utility\Write-Host $Object -ForegroundColor Red } }

    Test-Case 'All signs together prove a VMware guest' { Test-VMwareGuest (New-Machine) }
    foreach ($change in @(@{ Manufacturer = 'Notebook' }, @{ Manufacturer = 'VMware Inc' }, @{ Model = 'Virtual Machine' }, @{ HypervisorPresent = $false }, @{ HypervisorPresent = $null }, @{ BiosSerialIsVMware = $false }, @{ VMwarePciDevices = 0 })) {
        Test-Case "A missing sign is a refusal: $($change.Keys)=$($change.Values)" { !(Test-VMwareGuest (New-Machine $change)) }
    }
    Test-Case 'An unreadable environment is a refusal' { function Get-MachineEvidence { throw 'broken' }; Test-Refusal { Assert-VMwareGuest } 'could not be identified' }
    Test-Case 'An administrator session is refused' { function Test-Elevated { $true }; Test-Refusal { Assert-LabSession } 'not as administrator' }
    Test-Case 'The machine of the experimental driver is refused' { function Test-Elevated { $false }; function Get-CimInstance { 'driver' }; Test-Refusal { Assert-LabSession } 'experimental driver' }
    Test-Case 'A start from the shared folder is refused' { $LabRoot = '\\vmware-host\Shared Folders\VbInstall'; Test-Refusal { Assert-LabSession } 'local folder' }

    foreach ($case in @(
            @('FreshInstall', 'NotInstalled', $false, $null, $null), @('DeclinedElevation', 'NotInstalled', $false, $null, $null), @('RepeatedInstall', 'Usable', $true, $null, $null), @('Removal', 'Usable', $true, $null, $null), @('Reinstall', 'PackageWithoutDevice', $false, $null, $null),
            @('FreshInstall', 'Usable', $true, $null, 'needs the state'), @('FreshInstall', 'Unknown', $false, $null, 'needs the state'), @('Removal', 'NotInstalled', $false, $null, 'needs the state'), @('Reinstall', 'InspectionFailed', $false, $null, 'needs the state'),
            @('FreshInstall', 'NotInstalled', $false, { param($i) $i.Files = @(1) }, 'Remains'), @('FreshInstall', 'NotInstalled', $false, { param($i) $i.Failures = @('Files') }, 'read completely'),
            @('FreshInstall', 'NotInstalled', $false, { param($i) $i.SetupProcesses = @('VBCABLE_Setup_x64.exe 4') }, 'is running'), @('FreshInstall', 'NotInstalled', $false, { param($i) $i.System.TestSigning = $true }, 'signature enforcement'),
            @('FreshInstall', 'NotInstalled', $false, { param($i) $i.System.SignatureEnforcement = $null }, 'signature enforcement'), @('FreshInstall', 'NotInstalled', $false, { param($i) $i.System.Uac.EnableLua = 0 }, 'UAC'), @('FreshInstall', 'NotInstalled', $false, { param($i) $i.System.Uac.ConsentPromptBehaviorAdmin = 0 }, 'UAC'),
            @('FreshInstall', 'NotInstalled', $false, { param($i) $i.OtherDevices[0].Provider = 'VB-Audio Software' }, 'Another VB-Audio'), @('Removal', 'Usable', $true, { param($i) $i.CableDevices[0].IsRestartRequired = $true }, 'waits for a restart'))) {
        Test-Case "Precondition $($case[0]) with $($case[1]), expected refusal '$($case[4])'" {
            $inventory = New-Inventory -WithCable:$case[2]
            if ($case[3]) { & $case[3] $inventory }
            $state = New-State $inventory $case[1]
            if ($case[4]) { Test-Refusal { Assert-ExperimentState $case[0] $state } $case[4] } else { Assert-ExperimentState $case[0] $state; $true }
        }
    }

    Test-Case 'The typed word must match exactly' {
        foreach ($answer in '', 'install', 'yes', 'REMOVE') { function Read-Host { $answer }; Test-Refusal { Confirm-Experiment 'FreshInstall' } 'Cancelled by the operator' }
        function Read-Host { 'INSTALL' }; Confirm-Experiment 'FreshInstall'; $true
    }

    # The archive check with a substitute archive. Its files are texts and cannot be executed.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $files = [IO.Directory]::CreateDirectory((Join-Path $temporary 'files')).FullName
    foreach ($name in $SetupName, 'vbaudio_cable64_win10.cat', 'readme.txt') { [IO.File]::WriteAllText((Join-Path $files $name), "text of $name") }
    function New-Archive {
        <# .SYNOPSIS
        Packs the substitute files and records their hashes, with an optional additional entry. #>
        param([string]$Extra)
        $path = Join-Path $temporary "$([guid]::NewGuid().ToString('N')).zip"
        [IO.Compression.ZipFile]::CreateFromDirectory($files, $path)
        if ($Extra) { $zip = [IO.Compression.ZipFile]::Open($path, 'Update'); [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $files 'readme.txt'), $Extra); $zip.Dispose() }
        $path
    }
    $listed = Join-Path $temporary 'list.sha256'
    [IO.File]::WriteAllLines($listed, [string[]]@(Get-ChildItem -LiteralPath $files | ForEach-Object { "$((Get-FileHash -LiteralPath $_.FullName).Hash)  $($_.Name)" }))
    $VendorFileList = $listed
    $script:unpack = 0
    function New-UnpackRoot { <# .SYNOPSIS
        Creates a new root, because the folder name of two archives in one second would be equal. #> [IO.Directory]::CreateDirectory((Join-Path $temporary "root$(($script:unpack++))")).FullName }
    Test-Case 'A verified archive is unpacked completely' {
        function Assert-LabSignature { }
        $VendorArchive = New-Archive; $VendorArchiveHash = (Get-FileHash -LiteralPath $VendorArchive).Hash; $LabRoot = New-UnpackRoot
        @(Get-ChildItem -LiteralPath (Expand-VendorPackage)).Count -eq 3
    }
    Test-Case 'An archive with another hash is refused before it is unpacked' { $VendorArchive = New-Archive; $LabRoot = New-UnpackRoot; Test-Refusal { Expand-VendorPackage } 'SHA-256 mismatch'; @(Get-ChildItem -LiteralPath $LabRoot).Count -eq 0 }
    Test-Case 'A missing archive is refused' { $VendorArchive = Join-Path $temporary 'none.zip'; Test-Refusal { Expand-VendorPackage } 'missing' }
    foreach ($extra in 'more.dll', '..\outside.txt') {
        Test-Case "An archive with the additional entry $extra is refused" { $VendorArchive = New-Archive $extra; $VendorArchiveHash = (Get-FileHash -LiteralPath $VendorArchive).Hash; $LabRoot = New-UnpackRoot; Test-Refusal { Expand-VendorPackage } 'exactly the recorded files'; !(Test-Path -LiteralPath (Join-Path $LabRoot 'outside.txt')) }
    }
    Test-Case 'An unsigned setup is refused' { $VendorArchive = New-Archive; $VendorArchiveHash = (Get-FileHash -LiteralPath $VendorArchive).Hash; $LabRoot = New-UnpackRoot; Test-Refusal { Expand-VendorPackage } 'signature' }
    Test-Case 'A valid signature of another publisher is refused' { Test-Refusal { Assert-LabSignature $powershell 'BUREL VINCENT' } 'signature' }

    Test-Case 'Evidence is never overwritten' {
        $file = Join-Path $temporary 'once.txt'; Write-NewFile $file 'first'
        Test-Refusal { Write-NewFile $file 'second' } '.'
        [IO.File]::ReadAllText($file) -eq 'first'
        $EvidenceRoot = Join-Path $temporary 'ev'; function Get-Date { '20270102-120000' }
        [void](New-EvidenceDirectory 'A-baseline'); Test-Refusal { New-EvidenceDirectory 'A-baseline' } '.'
    }
    Test-Case 'A label cannot leave the evidence folder' { foreach ($label in '..\x', 'a b', '', 'x/y', ('a' * 41)) { Test-Refusal { New-EvidenceDirectory $label } 'label' } }
    Test-Case 'Names of the user and the computer are replaced' {
        $text = Protect-LabText "$env:USERPROFILE\a on $env:COMPUTERNAME, C:\Users\EXAMPL~1\AppData"
        $text -notmatch [regex]::Escape($env:USERNAME); $text -notmatch [regex]::Escape($env:COMPUTERNAME); $text -match '%USERPROFILE%\\a'; $text -notmatch 'EXAMPL~1'
    }
    Test-Case 'An empty list is saved as an empty JSON list' { $file = Join-Path $temporary 'empty.json'; Save-LabJson $file @(); [IO.File]::ReadAllText($file) -match '^\[\s*\]$' }

    Test-Case 'Equal inventories have no differences' { $c = Compare-CableInventory (New-Inventory) (New-Inventory); @($c.Changes).Count -eq 0; $c.WasRestarted -eq $false }
    Test-Case 'An installation appears as added facts' {
        $c = Compare-CableInventory (New-Inventory) (New-Inventory -WithCable -Boot 6)
        $c.WasRestarted -eq $true
        foreach ($pattern in 'CableDevices:*', 'Endpoint:*cable', 'Package: oem8.inf', 'Driver:*', 'File:*', 'Registry:*Latency*') { @($c.Changes | Where-Object { $_.Change -eq 'Added' -and $_.Item -like $pattern.Replace('[', '`[') }).Count -eq 1 }
    }
    Test-Case 'A removal with remains shows only what disappeared' { $after = New-Inventory -WithCable; $after.CableDevices = @(); $after.Endpoints = @($after.Endpoints[0]); $c = Compare-CableInventory (New-Inventory -WithCable) $after; @($c.Changes).Count -eq 2; @($c.Changes | Where-Object { $_.Change -ne 'Removed' }).Count -eq 0 }
    Test-Case 'A changed default device and an unreadable part are reported' { $after = New-Inventory; $after.Defaults.'Playback Console' = 'cable'; $after.Failures = @('Files'); $c = Compare-CableInventory (New-Inventory) $after; @($c.Changes)[0].Item -eq 'Default: Playback Console'; @($c.NotRead)[0] -eq 'after: Files' }
    Test-Case 'The comparison also works with saved files' {
        foreach ($name in 'old', 'new') { Save-LabJson (Join-Path $temporary "$name.json") (New-Inventory -WithCable:($name -eq 'new') -Label $name) }
        $out = Join-Path $temporary 'diff.json'
        $text = & $powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $lab 'Compare-VbCableInventory.ps1') -Before (Join-Path $temporary 'old.json') -After (Join-Path $temporary 'new.json') -Output $out | Out-String
        $LASTEXITCODE -eq 0; $text -match '\+ Package: oem8.inf'; @((Read-LabJson $out).Changes).Count -eq @((Compare-CableInventory (New-Inventory) (New-Inventory -WithCable)).Changes).Count
    }

    # Certificates: identities decide, never the number.
    function Compare-Certificates {
        <# .SYNOPSIS
        Compares two simulated lists of certificates and returns the differences. #>
        param([object[]]$Old, [object[]]$New)
        $a = New-Inventory; $b = New-Inventory; $a.Certificates = @($Old); $b.Certificates = @($New); $a.RootCertificates = @($Old).Count; $b.RootCertificates = @($New).Count
        , @((Compare-CableInventory $a $b).Changes)
    }
    $one = New-Certificate 'AuthRoot' 'AA01'; $two = New-Certificate 'AuthRoot' 'AA02'; $three = New-Certificate 'AuthRoot' 'AA03'
    Test-Case 'An added certificate is named' { $c = Compare-Certificates @($one) @($one, $two); $c.Count -eq 1; $c[0].Change -eq 'Added'; $c[0].Item -eq 'Certificate: AuthRoot AA02'; $c[0].After -eq 'CN=AA02' }
    Test-Case 'A removed certificate is named' { $c = Compare-Certificates @($one, $two) @($one); $c.Count -eq 1; $c[0].Change -eq 'Removed'; $c[0].Item -eq 'Certificate: AuthRoot AA02' }
    Test-Case 'A replaced certificate is found although the number is the same' { $c = Compare-Certificates @($one, $two) @($one, $three); $c.Count -eq 2; @($c | ForEach-Object { "$($_.Change) $($_.Item)" }) -join '|' -eq 'Removed Certificate: AuthRoot AA02|Added Certificate: AuthRoot AA03' }
    Test-Case 'A certificate that moves to another store is found' { (Compare-Certificates @($one) @(New-Certificate 'Enterprise' 'AA01')).Count -eq 2 }
    Test-Case 'A certificate event without a changed certificate needs a review, and an old event does not' {
        $after = New-Inventory; $after.CertificateEvents = @([pscustomobject]@{ Time = '2027-01-02T13:31:00+01:00'; Id = 4097; ProcessId = 1312; Services = 'CryptSvc'; Values = @('CN=x', 'AA77') })
        $c = Compare-CableInventory (New-Inventory) $after; @($c.Changes).Count -eq 1; $f = @(Get-ComparisonFinding $Scenarios.FreshInstall 'Setup' $c (New-Inventory) $after $null); $f.Count -eq 1; $f[0].Class -eq 'Review'; $f[0].Rule -eq 'D1'; $f[0].Text -match 'AA77'
        @((Compare-CableInventory $after $after).Changes).Count -eq 0
    }
    Test-Case 'A new store time is an own difference' { $c = Compare-Certificates @($one) @(New-Certificate 'AuthRoot' 'AA01' -LastChange '2027-01-02T13:31:27.5588155+01:00'); $c.Count -eq 1; $c[0].Item -eq 'Certificate time: AuthRoot AA01' }
    Test-Case 'Inventories of package v1 are compared by number, and this is said' {
        $old = New-Inventory; $old.PSObject.Properties.Remove('Certificates'); $c = Compare-CableInventory $old (New-Inventory); $c.HasCertificateIdentities -eq $false; @($c.Changes).Count -eq 0
        $old.RootCertificates = 1; @((Compare-CableInventory $old (New-Inventory)).Changes)[0].Item -eq 'Root certificates'
    }

    foreach ($case in @(@('NotStarted', 1223, 0, '', 'ElevationDeclined'), @('NotStarted', 5, 0, '', 'AccessDenied'), @('NotStarted', 2, 0, '', 'LaunchFailed'), @('NotStarted', $null, 0, '', 'LaunchFailed'), @('Starting', $null, 0, '', 'NoAnswer'), @('Running', $null, 0, '', 'StillRunning'),
            @('Running', $null, 0, 'Win32Exception', 'Unknown'), @('Unknown', $null, 0, 'NoProcess', 'Unknown'), @('Exited', $null, 1, '', 'ChildrenStillRunning'), @('Exited', $null, 0, '', 'Exited'))) {
        Test-Case "Outcome $($case[4]) for $($case[0]), error $($case[1])" { (Get-SetupOutcome $case[0] $case[1] $case[2] $case[3]) -eq $case[4] }
    }
    Test-Case 'Missing values are saved as null, never as an empty object' {
        $file = Join-Path $temporary 'null.json'; Save-LabJson $file (New-Observation (New-Run 'NotStarted' 1223 -ErrorType 'Win32Exception'))
        $text = [IO.File]::ReadAllText($file); $text -notmatch '\{\s*\}'
        foreach ($name in 'ProcessId', 'ExitCode', 'ExitCodeError', 'StartedAt', 'ExitedAt') { $text -match "`"$name`":\s+null" }
        $text -match '"StartError":\s+1223'; $text -match '"WasSetupStarted":\s+false'
        $file = Join-Path $temporary 'null2.json'; Save-LabJson $file ([pscustomobject]@{ A = $(if ($false) { 1 }); B = @([pscustomobject]@{ C = $(if ($false) { 1 }) }) }); [IO.File]::ReadAllText($file) -notmatch '\{\s*\}'
    }
    Test-Case 'An unanswered start is unknown and not a No' { $o = New-Observation (New-Run 'Starting'); $null -eq $o.WasSetupStarted; $null -eq $o.StartError; $o.Outcome -eq 'NoAnswer' }

    function Get-Evaluation {
        <# .SYNOPSIS
        Evaluates the setup phase of a simulated experiment and returns the result with all findings in one text. #>
        param([string]$Scenario, $Observation, $Before, $After, [string]$State)
        $settings = $Scenarios[$Scenario]
        $findings = @(Get-ProcessFinding $settings $Observation) + @(Get-ComparisonFinding $settings 'Setup' (Compare-CableInventory $Before $After) $Before $After '2027-01-02T13:30:47.8232234+01:00') + @(Get-StateFinding $settings 'Setup' (New-State $After $State))
        "$(Get-LabResult $findings)|$(@($findings | ForEach-Object { "$($_.Class) $($_.Rule) $($_.Text)" }) -join '|')"
    }
    $declined = New-Run 'NotStarted' 1223 -ErrorType 'Win32Exception'
    Test-Case 'A quiet installation is expected' { (Get-Evaluation 'FreshInstall' (New-Observation) (New-Inventory) (New-Inventory -WithCable) 'Usable') -match '\AExpected\|' }
    Test-Case 'A quiet removal is expected' { (Get-Evaluation 'Removal' (New-Observation) (New-Inventory -WithCable) (New-Inventory) 'NotInstalled') -match '\AExpected\|' }
    Test-Case 'The record of a removed device is expected' { $after = New-Inventory -WithCable; $after.CableDevices[0].IsPresent = $false; (Get-Evaluation 'Removal' (New-Observation) (New-Inventory -WithCable) $after 'NotInstalled') -match '\AExpected\|.*D3 .*present=False' }
    Test-Case 'An unchanged repeated installation is expected' { (Get-Evaluation 'RepeatedInstall' (New-Observation) (New-Inventory -WithCable) (New-Inventory -WithCable) 'Usable') -match '\AExpected\|' }
    Test-Case 'A declined elevation without a change is expected' { (Get-Evaluation 'DeclinedElevation' (New-Observation $declined) (New-Inventory) (New-Inventory) 'NotInstalled') -match '\AExpected\|Expected P1 The elevation was declined, Windows error 1223' }
    foreach ($case in @(
            @('FreshInstall', 'An unanswered UAC dialog', { New-Observation (New-Run 'Starting') }, $false, 'NotInstalled', 'Inconclusive', 'P1 .*NoAnswer.*Do not end the setup'),
            @('FreshInstall', 'A setup that still runs', { New-Observation (New-Run 'Running') }, $false, 'NotInstalled', 'Inconclusive', 'P1 .*StillRunning'),
            @('FreshInstall', 'A child that still runs', { New-Observation -Children 1 }, $true, 'Usable', 'Inconclusive', 'P1 .*ChildrenStillRunning'),
            @('FreshInstall', 'A lost observation', { New-Observation (New-Run 'Unknown' -ErrorType 'NoProcess') }, $true, 'Usable', 'Inconclusive', 'P1 It is unknown'),
            @('FreshInstall', 'Access denied', { New-Observation (New-Run 'NotStarted' 5) }, $false, 'NotInstalled', 'Unexpected', 'P1 .*AccessDenied, Windows error 5'),
            @('DeclinedElevation', 'Access denied instead of No', { New-Observation (New-Run 'NotStarted' 5) }, $false, 'NotInstalled', 'Unexpected', 'P1 .*AccessDenied, Windows error 5'),
            @('FreshInstall', 'A launch failure', { New-Observation (New-Run 'NotStarted' 2) }, $false, 'NotInstalled', 'Unexpected', 'P1 .*LaunchFailed, Windows error 2'),
            @('FreshInstall', 'A No in an installation', { New-Observation $declined }, $false, 'NotInstalled', 'Unexpected', 'P1 The elevation was declined'),
            @('DeclinedElevation', 'A granted elevation', { New-Observation }, $false, 'NotInstalled', 'Unexpected', 'P2 The elevation was granted'),
            @('DeclinedElevation', 'A granted elevation that still runs', { New-Observation (New-Run 'Running') }, $false, 'NotInstalled', 'Inconclusive', 'Unexpected P2 The elevation was granted'),
            @('DeclinedElevation', 'A setup process without a reported start', { New-Observation $declined -Processes @([pscustomobject]@{ Id = 7; Name = 'consent.exe' }, [pscustomobject]@{ Id = 9; Name = $SetupName }) }, $false, 'NotInstalled', 'Inconclusive', 'P2 Windows reported no start'),
            @('DeclinedElevation', 'A change after a No', { New-Observation $declined }, $true, 'Usable', 'Unexpected', 'D2 .*CableDevices'),
            @('FreshInstall', 'An exit code of zero without a device', { New-Observation }, $false, 'NotInstalled', 'Unexpected', 'S1 .*NotInstalled instead of Usable'),
            @('FreshInstall', 'A required restart', { New-Observation }, $true, 'RestartRequired', 'ExpectedWithReview', 'S1 .*RestartRequired'),
            @('FreshInstall', 'An exit code other than zero', { New-Observation (New-Run 'Exited' -ExitCode 7) }, $true, 'Usable', 'ExpectedWithReview', 'P3 The exit code is 7'),
            @('FreshInstall', 'An unreadable exit code', { New-Observation (New-Run 'Exited' -ExitCode $null -ErrorType 'InvalidOperationException') }, $true, 'Usable', 'ExpectedWithReview', 'P3 .*InvalidOperationException'),
            @('FreshInstall', 'A window of the setup', { New-Observation -Windows @([pscustomobject]@{ IsOfSetup = $true; IsVisible = $true; Title = 'Error'; Process = 'x' }) }, $true, 'Usable', 'Unexpected', "P4 .*'Error'"),
            @('FreshInstall', 'A window of another program', { New-Observation -Windows @([pscustomobject]@{ IsOfSetup = $false; IsVisible = $true; Title = 'Security'; Process = 'rundll32.exe' }) }, $true, 'Usable', 'ExpectedWithReview', "P5 .*rundll32.exe 'Security'"),
            @('FreshInstall', 'An installation without a seen UAC dialog', { New-Observation -Processes @() }, $true, 'Usable', 'ExpectedWithReview', 'P6 '))) {
        Test-Case "$($case[0]): $($case[1]) is $($case[5])" { (Get-Evaluation $case[0] (& $case[2]) (New-Inventory) (New-Inventory -WithCable:$case[3]) $case[4]) -match "\A$($case[5])\|.*$($case[6])" }
    }
    foreach ($case in @(@('Unexpected', 'S2 Windows has 2 VB-CABLE devices', { param($i) $i.CableDevices = @((New-Device), (New-Device -Id 'ROOT\MEDIA\0001')) }), @('Unexpected', 'S3 .*problem 52', { param($i) $i.CableDevices[0].ProblemCode = 52 }), @('Unexpected', 'S3 Unexpected driver version', { param($i) $i.CableDevices[0].DriverVersion = '1.0.3.5' }),
            @('Unexpected', 'S2 .*2 VB-CABLE driver packages', { param($i) $i.Packages += $i.Packages[1] }), @('ExpectedWithReview', 'D6 .*Playback Console', { param($i) $i.Defaults.'Playback Console' = 'cable' }), @('Unexpected', 'D7 - OtherDevices', { param($i) $i.OtherDevices = @() }), @('Unexpected', 'D7 .*Package: oem1', { param($i) $i.Packages[0].DriverVersion = '2' }),
            @('Unexpected', 'D8 .*TestSigning', { param($i) $i.System.TestSigning = $true }), @('Unexpected', 'D8 .*Uac EnableLua: 1 -> 0', { param($i) $i.System.Uac.EnableLua = 0 }), @('ExpectedWithReview', 'D9 .*ComponentServicing', { param($i) $i.Restart.ComponentServicing = $true }), @('Inconclusive', 'S4 .*Endpoints', { param($i) $i.Failures = @('Endpoints') }), @('Inconclusive', 'S5 .*Setup_x64', { param($i) $i.SetupProcesses = @('VBCABLE_Setup_x64.exe 4') }),
            @('ExpectedWithReview', 'D1 \+ Certificate: AuthRoot AA09', { param($i) $i.Certificates += New-Certificate 'AuthRoot' 'AA09' }), @('ExpectedWithReview', 'D1 \+ Certificate: TrustedPublisher AA09', { param($i) $i.Certificates += New-Certificate 'TrustedPublisher' 'AA09' }), @('ExpectedWithReview', 'D1 - Certificate: AuthRoot AA02', { param($i) $i.Certificates = @($i.Certificates[0]) }),
            @('ExpectedWithReview', 'D0 No rule.*Audiosrv', { param($i) $i.AudioServices = @('Audiosrv=Stopped') }), @('ExpectedWithReview', 'D0 No rule.*hda', { param($i) $i.Endpoints[0].State = 'Disabled' }))) {
        Test-Case "FreshInstall: '$($case[1])' is $($case[0])" { $after = New-Inventory -WithCable; & $case[2] $after; (Get-Evaluation 'FreshInstall' (New-Observation) (New-Inventory) $after 'Usable') -match "\A$($case[0])\|.*$($case[1])" }
    }
    Test-Case 'A repeated installation with a second device is unexpected' { $after = New-Inventory -WithCable; $after.CableDevices += New-Device -Id 'ROOT\MEDIA\0001'; (Get-Evaluation 'RepeatedInstall' (New-Observation) (New-Inventory -WithCable) $after 'AmbiguousIdentity') -match '\AInconclusive\|.*Unexpected D4 .*Unexpected S2' }
    Test-Case 'An unclear answer of the diagnostic tool is inconclusive' { foreach ($state in 'Unknown', 'InspectionFailed', 'NoReport', 'AmbiguousIdentity') { (Get-Evaluation 'FreshInstall' (New-Observation) (New-Inventory) (New-Inventory -WithCable) $state) -match '\AInconclusive\|' } }
    Test-Case 'Every difference gets exactly one finding, also one of an unknown kind' {
        foreach ($scenario in $Scenarios.Keys) { foreach ($phase in 'Preparation', 'Setup', 'Restart') { foreach ($item in 'New kind: x', 'CableDevices: x', 'Default: x', 'Restart: x', 'System: Build', 'Endpoint: x', 'Certificate: AuthRoot AA01') { foreach ($kind in 'Added', 'Removed', 'Changed') {
            $f = @(Get-ChangeFinding $Scenarios[$scenario] $phase ([pscustomobject]@{ Change = $kind; Item = $item; Before = 'a'; After = 'b' }) (New-Inventory) (New-Inventory) $null)
            if ($f.Count -ne 1 -or ($item -match '^(New|Certificate)' -and $f[0].Class -ne 'Review')) { "$scenario $phase $item $kind" }
        } } } }
        $true
    }
    Test-Case 'No finding at all is no good result' { (Get-LabResult @()) -eq 'Inconclusive' }
    Test-Case 'Only the plain expected result has the exit code zero' { @($Results.Keys | Where-Object { $Results[$_].ExitCode -eq 0 }) -join ',' -eq 'Expected'; @($Results.Values | ForEach-Object { $_.ExitCode } | Sort-Object -Unique).Count -eq 5 }

    # The same difference has another meaning in another phase.
    function Get-PreparationResult {
        <# .SYNOPSIS
        Evaluates the preparation of an installation. #>
        param($After)
        $findings = @(Get-ComparisonFinding $Scenarios.FreshInstall 'Preparation' (Compare-CableInventory (New-Inventory) $After) (New-Inventory) $After $null)
        "$(if ($findings.Count -eq 0) { 'none' } else { Get-LabResult $findings })|$(@($findings | ForEach-Object { "$($_.Phase) $($_.Class) $($_.Rule)" }) -join '|')"
    }
    Test-Case 'A certificate that the preparation added needs a review' { $after = New-Inventory; $after.Certificates += New-Certificate 'AuthRoot' 'AA09'; (Get-PreparationResult $after) -eq 'ExpectedWithReview|Preparation Review D1' }
    Test-Case 'VB-CABLE that appears during the preparation is unexpected' { (Get-PreparationResult (New-Inventory -WithCable)) -match '\AUnexpected\|Preparation Unexpected D2' }
    Test-Case 'A default device that changes during the preparation is unexpected' { $after = New-Inventory; $after.Defaults.'Playback Console' = 'x'; (Get-PreparationResult $after) -eq 'Unexpected|Preparation Unexpected D6' }

    # Experiment B of January 2, 2027, with the public data of the three certificates, as package v2 would have recorded it.
    function New-ExperimentB {
        <# .SYNOPSIS
        Creates the three states of the observed experiment B. Windows wrote the entry of R3 again shortly before the last inventory. #>
        $roots = @(@('8094640EB5A7A1CA119C1FDDD59F810263A7FBD1', 'CN=GlobalSign, O=GlobalSign, OU=GlobalSign Root CA - R6', '2027-01-02T13:30:41.0627566+01:00', '2027-01-02T13:30:41.0503923+01:00'), @('B1BC968BD4F49D622AA89A81F2150152A41D829C', 'CN=GlobalSign Root CA, OU=Root CA, O=GlobalSign nv-sa, C=BE', '2027-01-02T13:30:41.0703952+01:00', '2027-01-02T13:30:41.0627566+01:00'),
            @('D69B561148F01C77C54578C10926DF5B856976AD', 'CN=GlobalSign, O=GlobalSign, OU=GlobalSign Root CA - R3', '2027-01-02T13:30:41.0800000+01:00', '2027-01-02T13:30:41.0703952+01:00'))
        $states = @(foreach ($name in 'before', 'prepared', 'after') { New-Inventory -Label "DeclinedElevation-$name" })
        foreach ($state in $states[1], $states[2]) {
            $state.RootCertificates += 3
            $state.Certificates += @($roots | ForEach-Object { New-Certificate 'AuthRoot' $_[0] $_[1] $_[2] })
            $state.CertificateEvents = @($roots | ForEach-Object { [pscustomobject]@{ Time = $_[3]; Id = 4097; ProcessId = 1312; Services = 'CryptSvc'; Values = @($_[1], $_[0]) } })
        }
        $states[2].Certificates[-1].LastChange = '2027-01-02T13:31:27.5588155+01:00'
        $states
    }
    Test-Case 'The exact experiment B separates the preparation from the declined setup' {
        $b = New-ExperimentB
        $preparation = @(Get-ComparisonFinding $Scenarios.DeclinedElevation 'Preparation' (Compare-CableInventory $b[0] $b[1]) $b[0] $b[1] $null)
        $preparation.Count -eq 3; @($preparation | Where-Object { $_.Class -ne 'Review' -or $_.Rule -ne 'D1' -or $_.Text -notmatch '4097 at 2027-01-02T13:30:41\.0\d+\+01:00 by process 1312 \(CryptSvc\)' }).Count -eq 0
        $text = Get-Evaluation 'DeclinedElevation' (New-Observation $declined) $b[1] $b[2] 'NotInstalled'
        $text -match '\AExpectedWithReview\|Expected P1 .*1223'; $text -match 'D1 \* Certificate time: AuthRoot D69B5611.*store time before the start request: False'; @([regex]::Matches($text, ' D1 ')).Count -eq 1
    }
    Test-Case 'The same certificates during the setup are a review, not a failure and not a clean success' { $b = New-ExperimentB; $text = Get-Evaluation 'DeclinedElevation' (New-Observation $declined) $b[0] $b[2] 'NotInstalled'; $text -match '\AExpectedWithReview\|'; @([regex]::Matches($text, 'Review D1 ')).Count -eq 3 }

    Test-Case 'Only the new part of the installation log is taken' {
        $log = Join-Path $temporary 'setup.log'; function Get-SetupLogPath { $log }
        Test-Path -LiteralPath $log -PathType Container | ForEach-Object { !$_ }
        (Get-SetupLogLength) -eq 0
        [IO.File]::WriteAllText($log, "old`r`n"); $position = Get-SetupLogLength; [IO.File]::AppendAllText($log, "new`r`n")
        (Get-SetupLogSince $position) -eq "new`r`n"
        (Get-SetupLogSince 9999) -match '^NOTE: Windows started a new log'
    }
    Test-Case 'Driver packages are recognized by the exact hardware ID' {
        $inf = [IO.Directory]::CreateDirectory((Join-Path $temporary 'inf')).FullName
        [IO.File]::WriteAllText((Join-Path $inf 'oem1.inf'), "[Version]`r`nDriverVer=10/31/2026,3.5.2.0`r`nCatalogFile = a.cat`r`n[x]`r`nHardwareId=`"VBAudioVACWDM`"")
        [IO.File]::WriteAllText((Join-Path $inf 'oem2.inf'), "[Version]`r`nDriverVer = 1/1/2026,1.0 ; text`r`nCatalogFile.NTamd64=b.cat`r`nHardwareId=`"VBAudioVACWDMA`"", [Text.Encoding]::Unicode)
        $p = @(Get-PublishedPackage $inf); $p.Count -eq 2; $p[0].IsCable; $p[0].DriverVersion -eq '10/31/2026,3.5.2.0'; !$p[1].IsCable; $p[1].Catalog -eq 'b.cat'; $p[1].DriverVersion -eq '1/1/2026,1.0'
    }

    Test-Case 'The certificate reader names every visible root, reads times and changes nothing' {
        Import-LabNative
        $before = @(Get-ChildItem Cert:\LocalMachine\Root | ForEach-Object { $_.Thumbprint } | Sort-Object)
        $list = @(Get-TrustedCertificate)
        @($before | Where-Object { @($list | Where-Object { $_.Store -ne 'UserRoot' } | ForEach-Object { $_.Thumbprint }) -notcontains $_ }).Count -eq 0
        @($list | Where-Object { $null -ne $_.LastChange -and [datetime]$_.LastChange -gt [datetime]'2000-01-01' }).Count -gt 0
        @($list | Where-Object { $_.IsInCrypt32 }).Count -gt 0
        @($list[0].PSObject.Properties.Name) -join ',' -eq 'Store,Thumbprint,Subject,LastChange,IsInCrypt32'
        (@(Get-ChildItem Cert:\LocalMachine\Root | ForEach-Object { $_.Thumbprint } | Sort-Object) -join ',') -eq ($before -join ',')
    }
    Test-Case 'The events of certificates are read or reported, never silently lost' { function Get-WinEvent { throw 'denied' }; Test-Refusal { Get-CertificateEvent (Get-Date) } 'denied' }

    Import-LabNative
    Test-Case 'The native helper reads this computer without an error' { $null -ne [SqcVbCableLab.SystemReader]::ListSoundDevices(); @([SqcVbCableLab.SystemReader]::ListProcesses() | Where-Object { $_.Id -eq $PID }).Count -eq 1; $null -ne [SqcVbCableLab.SystemReader]::ListWindows(); ([SqcVbCableLab.SystemReader]::GetCodeIntegrityOptions() -band 1) -eq 1 }

    # A harmless program instead of the setup. Arguments: exit code, own lifetime, lifetime of a child, title of a window ("-" for none).
    $fake = Join-Path $temporary 'FakeSetup.exe'
    Add-Type -OutputAssembly $fake -OutputType WindowsApplication -ReferencedAssemblies System.Windows.Forms -TypeDefinition @'
public static class FakeSetup
{
    public static int Main(string[] a)
    {
        if (a.Length == 1) { System.Threading.Thread.Sleep(int.Parse(a[0])); return 0; }
        if (a[2] != "0") System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location, a[2]) { UseShellExecute = false });
        if (a[3] != "-") new System.Windows.Forms.Form { Text = a[3], ShowInTaskbar = false, StartPosition = System.Windows.Forms.FormStartPosition.Manual }.Show();
        System.Threading.Thread.Sleep(int.Parse(a[1]));
        return int.Parse(a[0]);
    }
}
'@
    function Get-DeviceSnapshot { <# .SYNOPSIS
        Replaces the devices of this computer. #> [ordered]@{ Device = 'none' } }
    function Watch-Fake {
        <# .SYNOPSIS
        Starts the harmless program without elevation and observes it with short limits. #>
        param([string]$Arguments, [int]$RunSeconds = 20, [string]$Path = $fake)
        $processes = [SqcVbCableLab.SystemReader]::ListProcesses(); $windows = [SqcVbCableLab.SystemReader]::ListWindows()
        $run = [SqcVbCableLab.ProgramRun]::Start($Path, $Arguments, $temporary, '')
        Watch-SetupProgram $run $processes $windows (Join-Path $temporary "$([guid]::NewGuid().ToString('N')).tsv") -AnswerSeconds 10 -RunSeconds $RunSeconds -SettleSeconds 1
    }
    Test-Case 'The exit code and the process are recorded' { $o = Watch-Fake '7 600 0 -'; $o.Outcome -eq 'Exited'; $o.ExitCode -eq 7; $o.ProcessId -gt 0; $o.WasSetupStarted -eq $true; $o.WasSetupSeen; $null -eq $o.StartError; $null -ne $o.StartedAt -and $null -ne $o.ExitedAt; @($o.Windows | Where-Object { $_.IsOfSetup -and $_.IsVisible }).Count -eq 0 }
    Test-Case 'A child that lives longer than the setup is observed until its end' { $o = Watch-Fake '0 500 3000 -'; $o.Outcome -eq 'Exited'; $o.ObservedSeconds -ge 3.5; @($o.Processes | Where-Object { $_.IsOfSetup -and $_.Id -ne $o.ProcessId }).Count -eq 1; $o.ChildrenAtEnd.Count -eq 0 }
    Test-Case 'A visible window of the setup is recorded with its title' { $o = Watch-Fake '0 1500 0 SqcFakeWindow'; @($o.Windows | Where-Object { $_.IsOfSetup -and $_.IsVisible -and $_.Title -eq 'SqcFakeWindow' }).Count -eq 1 }
    Test-Case 'The limit ends the observation, never the program' {
        $o = Watch-Fake '0 6000 0 -' -RunSeconds 2
        $o.Outcome -eq 'StillRunning'; $null -eq $o.ExitCode
        $process = Get-Process -Id $o.ProcessId; $null -ne $process; $process.WaitForExit(15000)
    }
    Test-Case 'A program that cannot be started is reported' { $o = Watch-Fake '' -Path (Join-Path $temporary 'missing.exe'); $o.Outcome -eq 'LaunchFailed'; $o.StartError -eq 2; $null -eq $o.ExitCode; $o.WasSetupStarted -eq $false; $null -eq $o.StartedAt }

    # Complete experiments with simulated Windows, archive and setup.
    $script:vendor = [IO.Directory]::CreateDirectory((Join-Path $temporary 'vendor')).FullName
    [IO.File]::WriteAllText((Join-Path $vendor $SetupName), 'text')
    $script:starts = 0
    $script:states = @()
    function Get-MachineEvidence { New-Machine }
    function Assert-LabSession { }
    function Expand-VendorPackage { $script:vendor }
    function Get-VendorHash { (Get-FileHash -LiteralPath (Join-Path $script:vendor $SetupName)).Hash }
    function Get-SetupLogLength { 0 }
    function Get-SetupLogSince { 'log' }
    function Get-CableEvent { }
    function Save-CableInventory { <# .SYNOPSIS
        Returns the next prepared state. #> param($Directory, $Label) $state, $script:states = $script:states; $state }
    function Start-SetupProgram { <# .SYNOPSIS
        Starts the harmless program and counts the starts. #> param($Directory, $Arguments) $script:starts++; $script:arguments = $Arguments; [SqcVbCableLab.ProgramRun]::Start($fake, '0 300 0 -', $temporary, '') }
    $EvidenceRoot = [IO.Directory]::CreateDirectory((Join-Path $temporary 'runs')).FullName
    function Invoke-Simulation {
        <# .SYNOPSIS
        Runs a complete experiment with prepared states and returns the exit code, the record and the folder. Each run has its own root, because names contain seconds. #>
        param([string]$Scenario, [string]$Answer, [object[]]$States)
        $EvidenceRoot = [IO.Directory]::CreateDirectory((Join-Path $temporary ('runs' + [guid]::NewGuid().ToString('N')))).FullName
        function Read-Host { if (!$Answer) { throw 'asked' }; $Answer }
        $script:starts = 0; $script:states = $States
        $script:ConsoleLines.Clear() # Every real experiment has its own process.
        $code = Invoke-SetupExperiment $Scenario -SettleSeconds 1
        $folder = @(Get-ChildItem -LiteralPath $EvidenceRoot)[0].FullName
        [pscustomobject]@{ Code = $code; Folder = $folder; Record = Read-LabJson (Join-Path $folder 'run.json'); Console = [IO.File]::ReadAllText((Join-Path $folder 'console.txt')) }
    }
    $clean = New-State (New-Inventory) 'NotInstalled'; $installed = New-State (New-Inventory -WithCable) 'Usable'
    $uac = { <# .SYNOPSIS
        Adds the process of the UAC dialog to the real observation, because the harmless program needs none. Windows of other programs are left out: the observation reads
        the real desktop, so a window that opens there during the test would give a review by rule P5. #>
        param($o) $o.WasUacDialogSeen = $true; $o.Windows = @($o.Windows | Where-Object { $_.IsOfSetup }); $o }
    $watch = ${function:Watch-SetupProgram}
    function Watch-SetupProgram { & $uac (& $watch @args) }
    Test-Case 'A complete experiment asks, starts once and writes all evidence' {
        $r = Invoke-Simulation 'FreshInstall' 'INSTALL' @($clean, $clean, $installed)
        $r.Code -eq 0; $script:starts -eq 1; $script:arguments -ceq '-i -h'
        foreach ($name in 'before', 'prepared', 'after', 'started.json', 'timeline.tsv', 'run.json', 'events.json', 'setupapi-extract.log', 'console.txt') { Test-Path -LiteralPath (Join-Path $r.Folder $name) }
        $r.Record.Result -eq 'Expected'; $r.Record.Observation.ExitCode -eq 0; $r.Record.StateAfter.State -eq 'Usable'; @($r.Record.Preparation.Changes).Count -eq 0; @($r.Record.Setup.Changes).Count -gt 0; $null -eq $r.Record.BlockedBy
        $r.Console -match 'RESULT: EXPECTED\.'; $r.Console -notmatch 'nothing unexpected'
    }
    Test-Case 'The removal uses only its own options' { $r = Invoke-Simulation 'Removal' 'REMOVE' @($installed, $installed, $clean); $r.Code -eq 0; $script:arguments -ceq '-u -h' }
    Test-Case 'An exit code of zero without a device is no success' { $r = Invoke-Simulation 'FreshInstall' 'INSTALL' @($clean, $clean, $clean); $r.Code -eq 1; $r.Record.Observation.ExitCode -eq 0; $r.Record.Result -eq 'Unexpected' }
    Test-Case 'A failed inventory after the setup is inconclusive and keeps the observation' { $r = Invoke-Simulation 'FreshInstall' 'INSTALL' @($clean, $clean); $r.Code -eq 4; $r.Record.Observation.ExitCode -eq 0; $null -eq $r.Record.StateAfter; $r.Console -match 'P7' }
    Test-Case 'A failed observation does not stop the inventory after the setup' { function Watch-SetupProgram { throw 'broken' }; $r = Invoke-Simulation 'FreshInstall' 'INSTALL' @($clean, $clean, $installed); $r.Code -eq 4; $r.Record.StateAfter.State -eq 'Usable'; $r.Record.Observation.Outcome -eq 'Unknown'; $r.Console -match 'P7.*observation' }
    Test-Case 'The complete experiment B with error 1223 gives the expected result with a review' {
        function Start-SetupProgram { $script:starts++; $declined }
        $b = @(New-ExperimentB | ForEach-Object { New-State $_ 'NotInstalled' }); $r = Invoke-Simulation 'DeclinedElevation' 'DECLINE' $b
        $r.Code -eq 3; $r.Record.Result -eq 'ExpectedWithReview'; $r.Record.Observation.StartError -eq 1223; $r.Record.Observation.WasSetupStarted -eq $false; $null -eq $r.Record.Observation.ProcessId; $null -eq $r.Record.Observation.StartedAt
        @($r.Record.Preparation.Changes).Count -eq 3; @($r.Record.Setup.Changes).Count -eq 1; @($r.Record.Findings | Where-Object { $_.Class -eq 'Review' }).Count -eq 4
        $r.Console -match 'Windows error of the start: 1223'; $r.Console -match 'Vendor process started: False, process ID: none'; $r.Console -match 'none, because no process existed'; $r.Console -match 'REVIEW REQUIRED'; $r.Console -notmatch 'RESULT: EXPECTED\.'
    }
    foreach ($case in @(@('Without the typed word nothing starts', 'no', { @($clean, $clean) }, 'Cancelled'), @('A wrong state starts nothing and does not ask', '', { @($installed) }, 'needs the state'), @('A preparation that installs something starts nothing and does not ask', '', { @($clean, $installed) }, 'needs the state'),
            @('A preparation that changes a default device starts nothing and does not ask', '', { $i = New-Inventory; $i.Defaults.'Playback Console' = 'x'; @($clean, (New-State $i 'NotInstalled')) }, 'must not change'), @('An incomplete inventory starts nothing and does not ask', '', { $i = New-Inventory; $i.Failures = @('Certificates'); @($clean, (New-State $i 'NotInstalled')) }, 'read completely'))) {
        Test-Case $case[0] { $r = Invoke-Simulation 'FreshInstall' $case[1] (& $case[2]); $r.Code -eq 2; $script:starts -eq 0; $r.Record.Result -eq 'Blocked'; $r.Record.BlockedBy -match $case[3]; $null -eq $r.Record.Observation; $r.Console -match 'BLOCKED BEFORE EXECUTION' }
    }
    Test-Case 'A setup that was replaced during the question is not started' { function Get-VendorHash { 'A' * 64 }; $r = Invoke-Simulation 'FreshInstall' 'INSTALL' @($clean, $clean); $r.Code -eq 2; $r.Record.BlockedBy -match 'SHA-256 mismatch'; $script:starts -eq 0 }
    Test-Case 'On a physical computer nothing starts' { $script:starts = 0; function Get-MachineEvidence { New-Machine @{ Manufacturer = 'Notebook' } }; Test-Refusal { Invoke-SetupExperiment 'FreshInstall' } 'not identified'; $script:starts -eq 0 }

    Test-Case 'Evidence that cannot be written after the start is inconclusive, never blocked' {
        $script:IsStartRequested = $false; (Write-LabFailure 'x') -eq 2
        $save = ${function:Save-LabJson}; function Save-LabJson { param($Path, $Value) if ($Path -like '*run.json') { throw 'disk full' }; & $save $Path $Value }
        Test-Refusal { Invoke-Simulation 'FreshInstall' 'INSTALL' @($clean, $clean, $installed) } 'disk full'; $script:starts -eq 1; (Write-LabFailure 'disk full') -eq 4
    }

    function Invoke-RestartCheck {
        <# .SYNOPSIS
        Compares a simulated state after a restart with the end of a simulated installation. #>
        param($State)
        $r = Invoke-Simulation 'FreshInstall' 'INSTALL' @($clean, $clean, $installed)
        Save-LabJson (Join-Path $r.Folder 'after\inventory.json') $installed.Inventory
        $EvidenceRoot = Split-Path $r.Folder -Parent; $target = [IO.Directory]::CreateDirectory((Join-Path $temporary ([guid]::NewGuid().ToString('N')))).FullName
        "$(Compare-RestartedState 'FreshInstall' $State $target)|$([IO.File]::ReadAllText((Join-Path $target 'restart.json')))"
    }
    Test-Case 'An unchanged state after a requested restart is expected' { (Invoke-RestartCheck (New-State (New-Inventory -WithCable -Boot 6) 'Usable')) -match '\AExpected\|' }
    Test-Case 'Without a restart the comparison is inconclusive' { (Invoke-RestartCheck (New-State (New-Inventory -WithCable) 'Usable')) -match '\AInconclusive\|[\s\S]*S6' }
    Test-Case 'A device that still needs a restart after it is unexpected' { (Invoke-RestartCheck (New-State (New-Inventory -WithCable -Boot 6) 'RestartRequired')) -match '\AUnexpected\|' }

    Test-Case 'The evidence is exported only to the folder of this package' {
        $LabRoot = [IO.Directory]::CreateDirectory((Join-Path $temporary 'exp')).FullName; $share = [IO.Directory]::CreateDirectory((Join-Path $temporary 'share')).FullName
        $EvidenceRoot = [IO.Directory]::CreateDirectory((Join-Path $temporary 'exported')).FullName; [IO.File]::WriteAllText((Join-Path $EvidenceRoot 'a.txt'), 'a')
        Test-Refusal { Export-LabEvidence $share } 'not the evidence folder of package v2'; @(Get-ChildItem -LiteralPath $share).Count -eq 0; @(Get-ChildItem -LiteralPath $LabRoot).Count -eq 0
        [IO.File]::WriteAllText((Join-Path $share $EvidenceMarker), 'v2'); $r = Export-LabEvidence $share
        $r.Name -match '\AVbCableLab-v2-'; (Get-FileHash -LiteralPath (Join-Path $share $r.Name)).Hash -eq $r.Sha256; Test-Path -LiteralPath (Join-Path $share "$($r.Name).sha256")
    }

    # Experiment D: the Probe is replaced by a function that writes files like the real one. No audio device is opened.
    . (Join-Path $lab 'VbCableAudio.ps1')
    Import-AudioAnalysis
    Add-Type -TypeDefinition @'
using System; using System.IO;
/// <summary>Writes stereo float32 files with a reproducible noise signal, its delayed copy, and defects in that copy.</summary>
public static class SimulatedAudio {
    const int Rate = 48000;
    public static void Write(string path, float[] samples) {
        using (var w = new BinaryWriter(File.Create(path))) {
            w.Write(0x46464952); w.Write(36 + samples.Length * 4); w.Write(0x45564157); w.Write(0x20746D66); w.Write(16); w.Write((short)3); w.Write((short)2); w.Write(Rate); w.Write(Rate * 8); w.Write((short)8); w.Write((short)32); w.Write(0x61746164); w.Write(samples.Length * 4);
            foreach (float s in samples) w.Write(s);
        }
    }
    public static void Run(string trace, string kind) {
        int frames = Rate * 4, delay = Rate / 2; var random = new Random(7); var left = new float[frames * 2]; var right = new float[frames * 2]; var capture = new float[frames * 2];
        // The real signal is smooth too, which the coarse search of the analysis needs: one random value per 12 frames, joined by straight lines.
        var points = new float[2, frames / 12 + 2]; for (int k = 0; k < points.Length; k++) points[k % 2, k / 2] = (float)(random.NextDouble() - 0.5) / 8;
        for (int i = 0; i < frames; i++) { int k = i / 12; float part = i % 12 / 12f; left[2 * i] = points[0, k] + (points[0, k + 1] - points[0, k]) * part; right[2 * i + 1] = points[1, k] + (points[1, k + 1] - points[1, k]) * part; }
        for (int i = delay; i < frames; i++) {
            int source = i - delay;
            if (kind == "gap" && i >= Rate * 2) source += 750;
            bool mute = kind == "silent" || kind == "short" && i > delay + Rate / 2 || kind == "left" ; if (source >= frames) break;
            if (kind != "silent" && !(kind == "short" && i > delay + Rate / 2)) capture[2 * i] = left[2 * source];
            if (!mute) capture[2 * i + 1] = right[2 * source + 1];
        }
        if (kind == "foreign") for (int i = 0; i < capture.Length; i++) capture[i] = (float)(random.NextDouble() - 0.5) / 8;
        Write(trace + "-source-left.wav", left); Write(trace + "-source-right.wav", right); Write(trace + ".capture.wav", capture);
    }
}
'@
    function Start-AudioProbe {
        <# .SYNOPSIS
        Replaces the real Probe in the tests and writes the files of a run. The kind of the run is part of the arguments. #>
        param([string]$Arguments, [string]$OutputPath, [string]$ErrorPath)
        $kind, $trace = ($Arguments -replace '"', '') -split ' --trace '
        [IO.File]::WriteAllText($ErrorPath, $(if ($kind -eq 'error') { "Probe failed (0x80070005): $env:USERPROFILE" } else { '' }))
        if ($kind -eq 'error') { [IO.File]::WriteAllText($OutputPath, ''); return 1 }
        [SimulatedAudio]::Run($trace, $kind)
        foreach ($side in 'left', 'right') { [IO.File]::WriteAllText("$trace.render-$side.csv", "call_index,start_ticks,end_ticks`r`n0,0,1`r`n1,1000000,1`r`n2,4000000,1`r`n") }
        [IO.File]::WriteAllText($OutputPath, (@('Playback mix: 32 bit IEEFloat', 'Capture: Extensible, 48000 Hz, 2 channels, 32 bits, subtype=00000003-0000-0010-8000-00aa00389b71, valid bits=32', 'Stopwatch: frequency_hz=10000000, origin_ticks=1', 'Captured frames=192000, packets=400, empty reads=0, silent frames=0',
            'Transport: discontinuities after startup=0, position mismatches=0, native timestamp-error flags=0, invalid positions=0', $(if ($kind -eq 'overflow') { 'Capture: FAIL (x)' } else { 'Capture: PASS (x)' }), $(if ($kind -eq 'broken') { 'WASAPI stream error (0x88890004): gone' })) -join "`r`n"))
        0
    }
    function Invoke-SimulatedRun {
        <# .SYNOPSIS
        Evaluates one simulated run in a new folder. #>
        param([string]$Kind)
        Invoke-AudioRun ([IO.Directory]::CreateDirectory((Join-Path $temporary "audio-$Kind")).FullName) 'run' $Kind
    }
    $sound = @{}
    foreach ($kind in 'good', 'gap', 'silent', 'short', 'left', 'foreign', 'error', 'broken', 'overflow') { $sound[$kind] = Invoke-SimulatedRun $kind }
    function Get-SimulatedVerdict {
        <# .SYNOPSIS
        Evaluates three runs together with a comparison of two inventories. #>
        param([string[]]$Kinds, $After = (New-Inventory -WithCable), [string[]]$Volumes = @('in: 100 percent, muted=False'), [string[]]$Later = $Volumes, [string[]]$Opened = @('OK', 'OK'), $Consent = ([pscustomobject]@{ Apps = 'Allow'; DesktopApps = 'Allow' }))
        Get-AudioVerdict @($Kinds | ForEach-Object { $sound[$_] }) (Compare-CableInventory (New-Inventory -WithCable) $After) $Volumes $Later $Opened (Test-CableAudible $Volumes $Consent)
    }
    Test-Case 'Audio: a delayed complete copy is continuous' { $r = $sound.good; $r.IsDelivered; $r.IsContinuous; $r.Channels.Count -eq 2; $r.Channels[0].FirstMatchSeconds -eq 0.5; [math]::Abs($r.Channels[1].GainDb) -lt 0.01; $r.LongestRenderPauseMs[0] -eq 300 }
    Test-Case 'Audio: a jump is found although all counters of Windows are zero' { $r = $sound.gap; $r.IsDelivered; !$r.IsContinuous; $r.Channels[0].Jumps -eq 1; $r.Discontinuities -eq 0 }
    Test-Case 'Audio: silence, foreign noise, a short signal and one missing channel are no transport' { foreach ($k in 'silent', 'foreign', 'short', 'left') { !$sound[$k].IsDelivered } }
    Test-Case 'Audio: an error, a failed stream and an overflow are no transport' { foreach ($k in 'error', 'broken', 'overflow') { !$sound[$k].IsDelivered }; $sound.error.Error -notlike "*$env:USERPROFILE*"; $sound.error.Error -match '80070005' }
    Test-Case 'Audio: the files of a run stay in the evidence' { $f = Join-Path $temporary 'audio-good'; foreach ($n in 'run.csv.capture.wav', 'run.csv-source-left.wav', 'run.csv-source-right.wav', 'run.stdout.txt', 'run.stderr.txt') { Test-Path -LiteralPath (Join-Path $f $n) } }
    Test-Case 'Audio: three complete runs are functional' { $v = Get-SimulatedVerdict 'good', 'good', 'good'; $v.Result -eq 'Continuous'; $v.Changes.Count -eq 0; $v.Reviews.Count -eq 0 }
    Test-Case 'Audio: one run with a gap is reported' { (Get-SimulatedVerdict 'good', 'gap', 'good').Result -eq 'Interrupted' }
    Test-Case 'Audio: three silent runs refute the function' { (Get-SimulatedVerdict 'silent', 'silent', 'silent').Result -eq 'Refuted'; (Get-SimulatedVerdict 'foreign', 'silent', 'silent').Result -eq 'Refuted' }
    Test-Case 'Audio: silence proves nothing with a muted endpoint or a refused permission' {
        (Get-SimulatedVerdict 'silent', 'silent', 'silent' -Volumes 'in: 100 percent, muted=True').Result -eq 'Inconclusive'; (Get-SimulatedVerdict 'silent', 'silent', 'silent' -Volumes 'in: 0 percent, muted=False').Result -eq 'Inconclusive'
        (Get-SimulatedVerdict 'silent', 'silent', 'silent' -Consent ([pscustomobject]@{ Apps = 'Allow'; DesktopApps = 'Deny' })).Result -eq 'Inconclusive'
    }
    Test-Case 'Audio: mixed, missing, short and failed runs are inconclusive' { foreach ($k in @('good', 'silent', 'good'), @('good', 'good'), @('error', 'error', 'error'), @('short', 'short', 'short'), @('broken', 'broken', 'broken')) { (Get-SimulatedVerdict $k).Result -eq 'Inconclusive' } }
    Test-Case 'Audio: an endpoint that cannot be opened again is inconclusive' { (Get-SimulatedVerdict 'good', 'good', 'good' -Opened 'OK', 'Initialize 0x88890004').Result -eq 'Inconclusive' }
    Test-Case 'Audio: a changed default role, driver setting, volume or boot is never a success' {
        $i = New-Inventory -WithCable; $i.Defaults.'Recording Console' = 'cable'; $v = Get-SimulatedVerdict 'good', 'good', 'good' $i; $v.Result -eq 'Changed'; "$($v.Changes)" -match 'Default: Recording Console'
        $i = New-Inventory -WithCable; $i.Registry[0].Values.Latency = '3072'; (Get-SimulatedVerdict 'good', 'good', 'good' $i).Result -eq 'Changed'
        (Get-SimulatedVerdict 'good', 'good', 'good' -Later 'in: 50 percent, muted=False').Result -eq 'Changed'; (Get-SimulatedVerdict 'good', 'good', 'good' (New-Inventory -WithCable -Boot 6)).Result -eq 'Changed'
    }
    Test-Case 'Audio: an unreadable part is inconclusive' { $i = New-Inventory -WithCable; $i.Failures = @('Defaults X'); (Get-SimulatedVerdict 'good', 'good', 'good' $i).Result -eq 'Inconclusive' }
    Test-Case 'Audio: a certificate difference is only reported' { $i = New-Inventory -WithCable; $i.Certificates += New-Certificate 'AuthRoot' 'AA03'; $v = Get-SimulatedVerdict 'good', 'good', 'good' $i; $v.Result -eq 'Continuous'; $v.Reviews.Count -eq 1 }
    Test-Case 'Audio: every result has a text and an exit code' { foreach ($n in 'Continuous', 'Interrupted', 'Refuted', 'Changed', 'Inconclusive') { $AudioResults[$n].Text -like 'RESULT: *' }; @($AudioResults.Values | Where-Object { $_.ExitCode -eq 0 }).Count -eq 1 }
    Test-Case 'Audio: endpoints are selected by the device, never by a guess' {
        $i = New-Inventory -WithCable; $i.Endpoints = @(New-Endpoint 'Playback' 1 'in'; New-Endpoint 'Playback' 2 'in16'; New-Endpoint 'Recording' 2 'out'; New-Endpoint 'Playback' 1 'hda' $false; New-Endpoint 'Recording' 4 'mic' $false)
        $c = Select-CableEndpoint $i; $c.Playback.Id -eq 'in'; $c.Recording.Id -eq 'out'; $i.Endpoints = @($i.Endpoints | Where-Object { $_.Id -ne 'out' }); Test-Refusal { Select-CableEndpoint $i } 'No audio was played'
    }
    Test-Case 'Audio: the whole script runs from the state before to the result' {
        # Everything that touches the computer is replaced in a copy: the guard, the inventory, the Probe, the volumes and the final opening of the endpoints.
        $place = [IO.Directory]::CreateDirectory((Join-Path $temporary 'whole')).FullName
        Copy-Item -Path (Join-Path $lab 'VbCable*'), (Join-Path $lab 'VBCableAudio.cs') -Destination $place; [IO.File]::WriteAllText((Join-Path $place 'sqc-vbcable-probe-v1-20270102-win-x64.zip'), 'probe')
        $inventory = New-Inventory -WithCable; $inventory.Endpoints = @(New-Endpoint 'Playback' 1 'in'; New-Endpoint 'Recording' 2 'out'); [IO.File]::WriteAllText((Join-Path $place 'simulated.json'), (ConvertTo-Json $inventory -Depth 8))
        $fakes = "function Assert-VMwareGuest { 'vm' }; function Assert-LabSession { }; function Expand-AudioProbe { }; function Get-CableVolume { 'in: 100 percent, muted=False' }; function Get-MicrophoneConsent { [pscustomobject]@{ Apps = 'Allow'; DesktopApps = 'Allow' } }`r`n" +
            "function Save-CableInventory { param(`$Directory) [pscustomobject]@{ Inventory = (Read-LabJson (Join-Path `$LabRoot 'simulated.json')); Diagnostics = [pscustomobject]@{ State = `$env:SQC_LAB_STATE } } }`r`n" +
            "function Start-AudioProbe { param(`$Arguments, `$OutputPath, `$ErrorPath) Add-Content (Join-Path `$LabRoot 'calls.txt') (`$Arguments -replace ' --trace .*'); [IO.File]::WriteAllText(`$OutputPath, ''); [IO.File]::WriteAllText(`$ErrorPath, 'simulated failure'); 1 }`r`n"
        $entry = [IO.File]::ReadAllText((Join-Path $lab 'Test-VbCableAudio.ps1')); $load = ". (Join-Path `$PSScriptRoot 'VbCableAudio.ps1')"; $open = '[SqcVbCableLab.SystemReader]::TryOpenPlayback($endpoint.Id)'
        $entry.Contains($load); $entry.Contains($open)
        [IO.File]::WriteAllText((Join-Path $place 'Test-VbCableAudio.ps1'), $entry.Replace($load, "$load`r`n$fakes").Replace($open, "'OK'"))
        $env:SQC_LAB_STATE = 'Usable'; $text = & $powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $place 'Test-VbCableAudio.ps1') -Label 'D-audio' | Out-String
        $LASTEXITCODE -eq 4; $text -match 'RESULT: INCONCLUSIVE'; $text -match 'Default roles changed: 0 of 2'; $text -match 'Runs with the test signal: 0 of 3'
        $calls = Get-Content (Join-Path $place 'calls.txt'); $calls.Count -eq 4; $calls[0] -eq 'control-sequence in 48000'; @($calls | Where-Object { $_ -eq 'cable-sequence in out' }).Count -eq 3
        $json = Read-LabJson (Get-ChildItem -Path (Join-Path $place 'evidence\*-D-audio\audio.json')).FullName; $json.Verdict.Result -eq 'Inconclusive'; $json.Runs.Count -eq 3; $json.Files.Count -eq 5; $null -eq $json.SinceInstallation
        $env:SQC_LAB_STATE = 'RestartRequired'; $text = & $powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $place 'Test-VbCableAudio.ps1') -Label 'D-other' | Out-String
        $LASTEXITCODE -eq 2; $text -match 'not usable: RestartRequired'; @(Get-Content (Join-Path $place 'calls.txt')).Count -eq 4
    }
    Add-Type -Path (Join-Path $lab 'AudioSegments.cs')
    Test-Case 'Segments: inserted, skipped, repeated and old audio are told apart' {
        $source = [SqcAudioSegments.SegmentAnalysis]::ReadStereo([IO.File]::ReadAllBytes((Join-Path $temporary 'audio-good\run.csv-source-left.wav')))[0]
        $build = { param($Parts) $x = New-Object 'float[]' 96000; $at = 4800; foreach ($p in $Parts) { if ($p[0] -ge 0) { [Array]::Copy($source, $p[0], $x, $at, $p[1]) }; $at += $p[1] }; [SqcAudioSegments.SegmentAnalysis]::Analyze($x, $source) }
        $near = { param($Value, $Expected) [math]::Abs($Value - $Expected) -lt 0.1 } # A few frames at a limit can be equal by chance.
        $r = & $build @(, @(0, 48000)); & $near $r.ExactPercent 100; & $near $r.ExactMs 1000; $r.Insertions -eq 0; $r.Skips -eq 0
        $r = & $build @(@(0, 24000), @(-1, 750), @(24000, 24000)); & $near $r.InsertedMs 15.625; $r.Insertions -eq 1; & $near $r.SkippedMs 0; & $near $r.ExactMs 1000; & $near $r.LongestInsertedMs 15.625
        $r = & $build @(@(0, 24000), @(24750, 24000)); & $near $r.SkippedMs 15.625; $r.Insertions -eq 0; $r.Skips -eq 1
        $r = & $build @(@(0, 24000), @(19904, 480), @(24000, 24000)); & $near $r.RepeatedMs 10; & $near $r.SkippedMs 0; & $near $r.ExactMs 1000
        $r = & $build @(@(150000, 480), @(-1, 9600), @(0, 24000)); & $near $r.RemainsMs 10; $r.Insertions -eq 0; & $near $r.ExactPercent 100
        $r = & $build @(, @(-1, 48000)); !$r.HasSignal
    }
    Test-Case 'Segments: the comparison shows differences without naming a cause, and reports other conditions' {
        $pack = [IO.Directory]::CreateDirectory((Join-Path $temporary 'pack')).FullName
        $add = {
            param([string]$Folder, [string]$Kind, [int]$Boot, [string]$File, [string]$Latency = '7168', [string]$LastBoot = '2027-01-02T14:00:00+01:00')
            $f = [IO.Directory]::CreateDirectory((Join-Path $pack "$Folder\before")).Parent.FullName; $i = New-Inventory -WithCable -Boot $Boot; $i.Registry[0].Values.Latency = $Latency
            Add-Member -InputObject $i -NotePropertyName CapturedAt -NotePropertyValue '2027-01-02T14:30:00+01:00'; Add-Member -InputObject $i.System -NotePropertyName LastBoot -NotePropertyValue $LastBoot
            Save-LabJson (Join-Path $f 'before\inventory.json') $i; Save-LabJson (Join-Path $f 'before\diagnostics.json') ([pscustomobject]@{ State = 'Usable' })
            $runs = @(foreach ($n in 'loopback-input', 'input-to-output-1') { $r = Invoke-AudioRun $f $n $Kind; $r.Name = $n; $r })
            Save-LabJson (Join-Path $f 'audio.json') ([pscustomobject]@{ Files = @($File); VolumeBefore = @('x'); Loopback = $runs[0]; Runs = @($runs[1]); Verdict = [pscustomobject]@{ Result = $(if ($Kind -eq 'good') { 'Continuous' } else { 'Interrupted' }); Delivered = 1; Runs = 1 } })
        }
        $compare = { $z = Join-Path $temporary "$([guid]::NewGuid().ToString('N')).zip"; [IO.Compression.ZipFile]::CreateFromDirectory($pack, $z); $h = (Get-FileHash $z).Hash; $t = & $powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $lab 'Compare-VbCableAudio.ps1') -Archive $z | Out-String -Width 400; if ($LASTEXITCODE -ne 0 -or (Get-FileHash $z).Hash -ne $h) { throw $t }; $t }
        & $add '20270102-140000-D-audio-before-restart' 'gap' 5 'same'; $t = & $compare; $t -match 'source skipped 15\.6'; $t -match "no observation 'E-audio-after-restart' yet"
        & $add '20270102-150000-E-audio-after-restart' 'good' 6 'same'; $t = & $compare
        $t -match 'Different conditions of the measurement: none'; $t -match 'restarted in between: True'; $t -match 'Interrupted -> Continuous \(better\)'; $t -match 'source skipped, ms: 15\.6\d? \| 0 - the ranges are apart, which is an observation and no proof'; $t -match 'longest render pause, ms: 300 \| 300 - the ranges overlap'; $t -match 'Default roles changed: 0 of 2'; $t -match 'cannot show that the restart is the reason'
        & $add '20270102-160000-E-audio-after-restart' 'good' 6 'other' '3072' '2027-01-02T14:22:30+01:00'; $t = & $compare; $t -match 'measurement: the files of the test package; the settings of VB-CABLE; the time since the start of Windows \(30 and 7[.,]5 minutes\)'
    }
    Test-Case 'Audio: the scripts never call a function that changes a volume, a default or a setting' { $code = (Get-Content -Raw (Join-Path $lab 'VbCableAudio.ps1')) + (Get-Content -Raw (Join-Path $lab 'Test-VbCableAudio.ps1')); $code -notmatch '(?i)SetVolume|SetDefault|Set-ItemProperty|New-ItemProperty|VBCABLE_Setup|Restart-|Stop-Service' }

    # The real evidence of experiments A and B stays private. It is read from the archives and never changed.
    $archive = if ($PrivateEvidence) { @(Get-ChildItem -LiteralPath $PrivateEvidence -Filter 'VbCableLab-*.zip' | Sort-Object Name)[-1] }
    if (!$archive) { $script:skipped++; Microsoft.PowerShell.Utility\Write-Host 'SKIP  The real evidence of experiments A and B, because its folder was not given.' -ForegroundColor Yellow }
    else {
        $hash = (Get-FileHash -LiteralPath $archive.FullName).Hash
        $real = Join-Path $temporary 'real'; [IO.Compression.ZipFile]::ExtractToDirectory($archive.FullName, $real)
        $a = Read-LabJson (Get-ChildItem -Path (Join-Path $real '*-A-after-restart\inventory.json')).FullName
        $run = (Get-ChildItem -Path (Join-Path $real '*-DeclinedElevation')).FullName
        $b0 = Read-LabJson (Join-Path $run 'before\inventory.json'); $b1 = Read-LabJson (Join-Path $run 'after\inventory.json'); $roots = Read-LabJson (Get-ChildItem -Path (Join-Path $real '*-root-certificates\roots.json')).FullName
        Test-Case 'Real evidence: experiment A and the state before B are equal' { @((Compare-CableInventory $a $b0).Changes).Count -eq 0 }
        Test-Case 'Real evidence: experiment B is no clean success any more' {
            $old = (Read-LabJson (Join-Path $run 'run.json')).Observation
            $o = New-SetupObservation (New-Run 'NotStarted' $old.StartError -ErrorType $old.ExitCodeError) (Get-SetupOutcome 'NotStarted' $old.StartError 0 $old.ExitCodeError) $old.Processes $old.Windows
            $text = Get-Evaluation 'DeclinedElevation' $o $b0 $b1 'NotInstalled'; $text -match '\AExpectedWithReview\|Expected P1 .*1223'; $text -match 'Review D1 \* Root certificates: 19 -> 22'
        }
        Test-Case 'Real evidence: the identities of B.1 show the three added roots' {
            foreach ($i in $b0, $b1) { Add-Member -InputObject $i -NotePropertyName CertificateEvents -NotePropertyValue @($roots.Events | ForEach-Object { [pscustomobject]@{ Time = $_.Time; Id = $_.Id; ProcessId = $_.ProcessId; Services = ''; Values = $_.Values } }) }
            Add-Member -InputObject $b0 -NotePropertyName Certificates -NotePropertyValue @($roots.Certificates | Where-Object { !$_.IsRecent }); Add-Member -InputObject $b1 -NotePropertyName Certificates -NotePropertyValue @($roots.Certificates)
            $c = @((Compare-CableInventory $b0 $b1).Changes); $c.Count -eq 3; (@($c | ForEach-Object { ($_.Item -split ' ')[-1].Substring(0, 8) } | Sort-Object) -join ',') -eq '8094640E,B1BC968B,D69B5611'
        }
        Test-Case 'Real evidence: the archive was not changed' { (Get-FileHash -LiteralPath $archive.FullName).Hash -eq $hash }
    }
}
finally {
    # Only the folder that this run created. A compiled helper can stay locked until the process ends.
    Remove-Item -LiteralPath $temporary -Recurse -Force -ErrorAction SilentlyContinue
}
Microsoft.PowerShell.Utility\Write-Host "VB-CABLE laboratory tests: $script:passed passed, $script:failed failed, $script:skipped skipped."
if ($script:failed -gt 0) { exit 1 }
