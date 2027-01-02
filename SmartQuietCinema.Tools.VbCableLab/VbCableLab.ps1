#Requires -Version 5.1
<#
.SYNOPSIS
Shared functions of the VB-CABLE laboratory (Task #016.2). Loading this file changes nothing and starts nothing.
.DESCRIPTION
Only Invoke-SetupExperiment can start the setup of the manufacturer. Every other function reads Windows or writes new evidence files. No function ends a process,
restarts Windows, changes an audio setting or overwrites an existing file.
#>
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$LabPackage = 'v2'
$LabRoot = $PSScriptRoot
$EvidenceRoot = Join-Path $LabRoot 'evidence'
$VendorArchive = Join-Path $LabRoot 'VBCABLE_Driver_Pack46.zip'
$DiagnosticsArchive = Join-Path $LabRoot 'sqc-vbcable-diagnostics-v1-20270102-win-x64.zip'
$DiagnosticsDirectory = Join-Path $LabRoot 'diagnostics'
$VendorFileList = Join-Path $LabRoot 'VendorFiles.sha256'
$SetupName = 'VBCABLE_Setup_x64.exe'
$EvidenceMarker = 'vbcable-lab-v2-evidence.txt' # Exists only in the evidence folder of this package, so that an export cannot mix packages.

# The original download of January 2, 2027, and the accepted diagnostic tool of Task #016.1.
$VendorArchiveHash = 'BC44E8974191A5A2427D6C979E2DAB08DBB09925F3F435DFA2F0BA3E45B6EB90'
$DiagnosticsArchiveHash = '5C979BFA6D86C1FCCA37D6847EDFC22AFD6843C8108445F1EE7B8AE42CBE0309'
$DiagnosticsExe = 'tool\SmartQuietCinema.Tools.VbCableDiagnostics.exe'

$CableHardwareId = 'VBAudioVACWDM'
$CableVersion = '3.5.2.0'
$LabDriverService = 'SmartQuietCinemaVirtualAudio'
$CanceledByUser = 1223            # ERROR_CANCELLED, the answer "No" in the UAC dialog.
$AccessDenied = 5                 # ERROR_ACCESS_DENIED
$CertificateProvider = 'Microsoft-Windows-CAPI2'
$PlaybackFormFactor = 1           # EndpointFormFactor.Speakers, CABLE Input.

# The physical stores behind Cert:\LocalMachine\Root, the trusted publishers, and the own roots of the user. Each certificate is a key named after its thumbprint.
$CertificateStores = [ordered]@{
    Default          = 'HKLM:\SOFTWARE\Microsoft\SystemCertificates\ROOT\Certificates'
    AuthRoot         = 'HKLM:\SOFTWARE\Microsoft\SystemCertificates\AuthRoot\Certificates'
    Enterprise       = 'HKLM:\SOFTWARE\Microsoft\EnterpriseCertificates\Root\Certificates'
    GroupPolicy      = 'HKLM:\SOFTWARE\Policies\Microsoft\SystemCertificates\Root\Certificates'
    TrustedPublisher = 'HKLM:\SOFTWARE\Microsoft\SystemCertificates\TrustedPublisher\Certificates'
    UserRoot         = 'HKCU:\SOFTWARE\Microsoft\SystemCertificates\Root\Certificates'
}

# What each experiment needs and expects, and the word that the operator has to type. The arguments are only reported by users of the official forum.
# After is the expected state, AfterReview a possible one that needs a review, and CableChanges the changes of VB-CABLE that the setup is expected to make.
$Scenarios = @{
    DeclinedElevation = @{ Arguments = '-i -h'; Word = 'DECLINE'; IsDeclined = $true; States = @('NotInstalled'); After = 'NotInstalled'; AfterReview = @(); CableChanges = @(); Text = 'You will answer NO in the UAC dialog. Nothing may be installed.' }
    FreshInstall      = @{ Arguments = '-i -h'; Word = 'INSTALL'; IsDeclined = $false; States = @('NotInstalled'); After = 'Usable'; AfterReview = @('RestartRequired'); CableChanges = @('Added'); Text = 'The setup will install VB-CABLE in this virtual machine.' }
    RepeatedInstall   = @{ Arguments = '-i -h'; Word = 'REPEAT'; IsDeclined = $false; States = @('Usable'); After = 'Usable'; AfterReview = @('RestartRequired'); CableChanges = @(); Text = 'The setup will run again although the same version is installed.' }
    Reinstall         = @{ Arguments = '-i -h'; Word = 'REINSTALL'; IsDeclined = $false; States = @('NotInstalled', 'PackageWithoutDevice', 'IncompleteInstallation'); After = 'Usable'; AfterReview = @('RestartRequired'); CableChanges = @('Added', 'Changed'); Text = 'The setup will install VB-CABLE again after its removal.' }
    Removal           = @{ Arguments = '-u -h'; Word = 'REMOVE'; IsDeclined = $false; States = @('Usable'); After = 'NotInstalled'; AfterReview = @('RestartRequired', 'PackageWithoutDevice', 'IncompleteInstallation'); CableChanges = @('Removed'); Text = 'The setup will remove VB-CABLE from this virtual machine.' }
}

. (Join-Path $PSScriptRoot 'VbCableRules.ps1')

$script:IsStartRequested = $false # Whether the start of the setup was requested. From then on nothing may be called blocked.
$script:ConsoleLines = New-Object System.Collections.Generic.List[string]

function Write-Lab {
    <# .SYNOPSIS
    Prints one line and keeps it for the evidence. #>
    param([string]$Text, [ValidateSet('Gray', 'Green', 'Yellow', 'Red', 'White')][string]$Color = 'Gray')
    $script:ConsoleLines.Add((Protect-LabText $Text))
    Write-Host $Text -ForegroundColor $Color
}

function Protect-LabText {
    <# .SYNOPSIS
    Replaces the names of the user and the computer, which are of no use for the analysis. #>
    param([AllowNull()][AllowEmptyString()][string]$Text)
    if (!$Text) { return $Text }
    foreach ($pair in @(@($env:USERPROFILE, '%USERPROFILE%'), @($env:COMPUTERNAME, '%COMPUTERNAME%'), @($env:USERNAME, '%USERNAME%'))) {
        if ($pair[0]) { $Text = [regex]::Replace($Text, [regex]::Escape($pair[0]), $pair[1], 'IgnoreCase') }
    }
    # The short form of a profile folder, for example C:\Users\EXAMPL~1.
    [regex]::Replace($Text, '(?i)(\\Users\\)[^\\\s"'']*~\d', '$1%SHORTNAME%')
}

function Import-LabNative {
    <# .SYNOPSIS
    Compiles the native helper once. #>
    if (!('SqcVbCableLab.SystemReader' -as [type])) { Add-Type -Path (Join-Path $LabRoot 'VbCableLab.cs') }
}

function Get-MachineEvidence {
    <# .SYNOPSIS
    Reads independent signs of a VMware guest. Any error is passed on, so an unreadable sign never counts as a guest. #>
    $system = Get-CimInstance Win32_ComputerSystem
    [pscustomobject]@{
        Manufacturer      = "$($system.Manufacturer)"
        Model             = "$($system.Model)"
        HypervisorPresent = $system.HypervisorPresent -eq $true
        BiosSerialIsVMware = "$((Get-CimInstance Win32_BIOS).SerialNumber)" -like 'VMware-*'
        # 15AD is the PCI vendor ID of VMware. The network adapters that VMware Workstation adds to a host are no PCI devices.
        VMwarePciDevices  = @(Get-CimInstance Win32_PnPEntity -Filter "DeviceID LIKE 'PCI\\VEN_15AD%'").Count
    }
}

function Test-VMwareGuest {
    <# .SYNOPSIS
    Decides whether all signs together prove a VMware guest. A single missing sign is a refusal. #>
    param($Machine)
    $Machine.Manufacturer -ceq 'VMware, Inc.' -and $Machine.Model -like 'VMware*' -and $Machine.HypervisorPresent -eq $true -and $Machine.BiosSerialIsVMware -eq $true -and $Machine.VMwarePciDevices -gt 0
}

function Assert-VMwareGuest {
    <# .SYNOPSIS
    Protects the physical computer: stops unless this is certainly a VMware guest. Every entry script calls it before anything else. #>
    try { $machine = Get-MachineEvidence }
    catch { throw "The environment could not be identified ($($_.Exception.GetType().Name)). Nothing was started." }
    if (!(Test-VMwareGuest $machine)) {
        throw "This computer is not identified as a VMware guest (manufacturer '$($machine.Manufacturer)', model '$($machine.Model)', hypervisor $($machine.HypervisorPresent), VMware BIOS serial $($machine.BiosSerialIsVMware), VMware PCI devices $($machine.VMwarePciDevices)). Nothing was started. Never use this package on the physical computer."
    }
    $machine
}

function Test-Elevated {
    <# .SYNOPSIS
    Tells whether this PowerShell already has administrator rights. #>
    (New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Assert-LabSession {
    <# .SYNOPSIS
    Checks the PowerShell session and refuses the virtual machine of the experimental driver. #>
    if ($PSVersionTable.PSVersion.Major -ne 5 -or ![Environment]::Is64BitProcess -or $env:PROCESSOR_ARCHITECTURE -ne 'AMD64') { throw 'Use 64-bit Windows PowerShell 5.1 on x64 Windows.' }
    if ($LabRoot -like '\\*') { throw 'Copy the package to a local folder of the virtual machine first.' }
    if (Test-Elevated) { throw 'Start Windows PowerShell normally, not as administrator. Otherwise the UAC dialog cannot be observed.' }
    if (Get-CimInstance Win32_SystemDriver -Filter "Name='$LabDriverService'") { throw 'This is the virtual machine of the experimental driver. Use the separate VB-CABLE machine.' }
}

function Get-RegistryValue {
    <# .SYNOPSIS
    Reads one registry value, or null when it does not exist. #>
    param([string]$Path, [string]$Name)
    $item = Get-Item -LiteralPath $Path -ErrorAction SilentlyContinue
    if ($item) { $item.GetValue($Name) }
}

function Get-UacSetting {
    <# .SYNOPSIS
    Reads the UAC policy. It is never changed. #>
    $key = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
    [pscustomobject]@{ EnableLua = Get-RegistryValue $key 'EnableLUA'; ConsentPromptBehaviorAdmin = Get-RegistryValue $key 'ConsentPromptBehaviorAdmin'; PromptOnSecureDesktop = Get-RegistryValue $key 'PromptOnSecureDesktop' }
}

function New-EvidenceDirectory {
    <# .SYNOPSIS
    Creates a new folder for one observation. An existing folder is never used again. #>
    param([string]$Label)
    if ($Label -notmatch '\A[A-Za-z0-9][A-Za-z0-9-]{0,39}\z') { throw 'The label may contain only letters, digits and hyphens, at most 40 characters.' }
    if (!(Test-Path -LiteralPath $EvidenceRoot)) { [void](New-Item -ItemType Directory -Path $EvidenceRoot) }
    $path = Join-Path $EvidenceRoot "$(Get-Date -Format 'yyyyMMdd-HHmmss')-$Label"
    (New-Item -ItemType Directory -Path $path).FullName
}

function Write-NewFile {
    <# .SYNOPSIS
    Writes a UTF-8 file and fails when it exists. #>
    param([string]$Path, [AllowEmptyString()][string]$Text)
    $stream = New-Object IO.FileStream($Path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
    try { $bytes = (New-Object Text.UTF8Encoding($false)).GetBytes($Text); $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
}

function Resolve-LabNull {
    <# .SYNOPSIS
    Replaces the empty result of PowerShell by a real null in an object and everything below it, because ConvertTo-Json writes the empty result as {}. #>
    param($Value)
    if ($Value -is [Array]) { foreach ($item in $Value) { Resolve-LabNull $item } }
    elseif ($Value -is [Management.Automation.PSCustomObject]) {
        foreach ($property in $Value.PSObject.Properties) { if ($null -eq $property.Value) { $property.Value = $null } else { Resolve-LabNull $property.Value } }
    }
}

function Save-LabJson {
    <# .SYNOPSIS
    Writes an object as a new JSON file without the names of the user and the computer. #>
    param([string]$Path, $Value)
    Resolve-LabNull $Value
    Write-NewFile $Path (Protect-LabText (ConvertTo-Json -InputObject $Value -Depth 8))
}

function Read-LabJson {
    <# .SYNOPSIS
    Reads a JSON file of the evidence. #>
    param([string]$Path)
    Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json
}

function Save-LabConsole {
    <# .SYNOPSIS
    Writes the printed lines to the evidence. #>
    param([string]$Directory)
    Write-NewFile (Join-Path $Directory 'console.txt') ($script:ConsoleLines -join "`r`n")
}

function Assert-LabFile {
    <# .SYNOPSIS
    Stops when a file is missing or differs from the recorded SHA-256. #>
    param([string]$Path, [string]$Hash)
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { throw "The file is missing: $(Split-Path $Path -Leaf)" }
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Hash) { throw "SHA-256 mismatch: $(Split-Path $Path -Leaf)" }
}

function Get-DiagnosticsTool {
    <# .SYNOPSIS
    Returns the accepted diagnostic tool of Task #016.1 and unpacks its verified archive at the first use. #>
    Assert-LabFile $DiagnosticsArchive $DiagnosticsArchiveHash
    if (!(Test-Path -LiteralPath $DiagnosticsDirectory)) { Expand-Archive -LiteralPath $DiagnosticsArchive -DestinationPath $DiagnosticsDirectory }
    Join-Path $DiagnosticsDirectory $DiagnosticsExe
}

function Invoke-Diagnostics {
    <# .SYNOPSIS
    Runs the diagnostic tool, which only reads, and keeps its report. #>
    param([string]$Directory)
    $tool = Get-DiagnosticsTool
    $json = Join-Path $Directory 'diagnostics.json'
    $text = (& $tool --json $json | Out-String)
    $code = $LASTEXITCODE
    Write-NewFile (Join-Path $Directory 'diagnostics.txt') (Protect-LabText $text)
    $report = if (Test-Path -LiteralPath $json) { Read-LabJson $json }
    [pscustomobject]@{
        ExitCode = $code; State = $(if ($report) { $report.State } else { 'NoReport' }); Confidence = $(if ($report) { $report.Confidence }); Action = $(if ($report) { $report.Action })
        IsUsableForProcessing = $(if ($report) { $report.IsUsableForProcessing }); Findings = @(if ($report) { $report.Findings })
    }
}

function Get-DefaultRole {
    <# .SYNOPSIS
    Reads all six default roles without changing them. #>
    $roles = [ordered]@{}
    foreach ($flow in 0, 1) { foreach ($role in 0..2) { $roles["$(('Playback', 'Recording')[$flow]) $(('Console', 'Multimedia', 'Communications')[$role])"] = [SqcVbCableLab.SystemReader]::GetDefault($flow, $role) } }
    [pscustomobject]$roles
}

function Get-PublishedPackage {
    <# .SYNOPSIS
    Lists the published third-party driver packages from their INF files. This works without administrator rights and does not depend on the language of Windows. #>
    param([string]$Directory = (Join-Path $env:SystemRoot 'INF'))
    foreach ($file in Get-ChildItem -LiteralPath $Directory -Filter 'oem*.inf' -File) {
        $text = Get-Content -LiteralPath $file.FullName -Raw
        $version = [regex]::Match("$text", '(?im)^\s*DriverVer\s*=\s*([^;\r\n]+)')
        $catalog = [regex]::Match("$text", '(?im)^\s*CatalogFile[^=\r\n]*=\s*([^;\r\n]+)')
        [pscustomobject]@{ Name = $file.Name; DriverVersion = $version.Groups[1].Value.Trim(); Catalog = $catalog.Groups[1].Value.Trim(); IsCable = "$text" -match "(?i)\b$CableHardwareId\b" }
    }
}

function Get-CableFile {
    <# .SYNOPSIS
    Lists the files of VB-CABLE in the folders that the setup and the driver use, with their SHA-256. #>
    $places = [ordered]@{
        '%SystemRoot%\System32\drivers' = @((Join-Path $env:SystemRoot 'System32\drivers'), 'vbaudio*')
        '%DriverStore%'                 = @((Join-Path $env:SystemRoot 'System32\DriverStore\FileRepository'), 'vbmmecable*')
        '%ProgramFiles%'                = @($env:ProgramFiles, 'VB*')
        '%ProgramFiles(x86)%'           = @(${env:ProgramFiles(x86)}, 'VB*')
        '%StartMenu%'                   = @((Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs'), 'VB*')
    }
    foreach ($place in $places.Keys) {
        $root, $filter = $places[$place]
        if (!$root -or !(Test-Path -LiteralPath $root)) { continue }
        foreach ($match in Get-ChildItem -LiteralPath $root -Filter $filter) {
            foreach ($file in @(if ($match.PSIsContainer) { Get-ChildItem -LiteralPath $match.FullName -Recurse -File } else { $match })) {
                [pscustomobject]@{ Path = $place + $file.FullName.Substring($root.TrimEnd('\').Length); Bytes = $file.Length; Sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash }
            }
        }
    }
}

function Get-CableRegistry {
    <# .SYNOPSIS
    Reads the registry keys that VB-CABLE uses, and its entry in the list of installed programs. #>
    $keys = @(foreach ($path in 'HKLM:\SOFTWARE\VB-Audio', 'HKLM:\SOFTWARE\WOW6432Node\VB-Audio', 'HKLM:\SYSTEM\CurrentControlSet\Services\VB-Cable', 'HKLM:\SYSTEM\CurrentControlSet\Services\VBAudioVACMME') {
            if (Test-Path -LiteralPath $path) { Get-Item -LiteralPath $path; Get-ChildItem -LiteralPath $path -Recurse }
        })
    $keys += @(foreach ($path in 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall') {
            if (Test-Path -LiteralPath $path) { Get-ChildItem -LiteralPath $path | Where-Object { $_.PSChildName -like 'VB:*' -or "$($_.GetValue('DisplayName')) $($_.GetValue('Publisher'))" -match 'VB-?Audio|VBCABLE' } }
        })
    foreach ($key in $keys) {
        $values = [ordered]@{}
        foreach ($name in @($key.GetValueNames() | Sort-Object)) { $values[$(if ($name) { $name } else { '(default)' })] = "$($key.GetValue($name, $null, 'DoNotExpandEnvironmentNames'))" }
        [pscustomobject]@{ Key = $key.Name; Values = [pscustomobject]$values }
    }
}

function Get-RestartEvidence {
    <# .SYNOPSIS
    Reads the general restart marks. None of them proves that VB-CABLE is the reason, except a pending change of one of its files. #>
    $renames = @(Get-RegistryValue 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager' 'PendingFileRenameOperations')
    [pscustomobject]@{
        ComponentServicing = Test-Path -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending'
        WindowsUpdate      = Test-Path -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired'
        PendingRenames     = @($renames | Where-Object { $_ }).Count
        PendingCableRenames = @($renames | Where-Object { $_ -match 'vbaudio|vbmmecable|\\VB\\' })
    }
}

function Get-RestartEvent {
    <# .SYNOPSIS
    Lists which programs requested a restart or a shutdown since a point in time (System event 1074), without the name of the user. #>
    param([datetime]$Since)
    try {
        foreach ($entry in @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'User32'; Id = 1074; StartTime = $Since } | Sort-Object TimeCreated)) {
            [pscustomobject]@{ Time = $entry.TimeCreated.ToString('o'); Program = "$($entry.Properties[0].Value)"; Kind = "$($entry.Properties[4].Value)" }
        }
    }
    catch { if ($_.FullyQualifiedErrorId -notlike 'NoMatchingEventsFound*') { [pscustomobject]@{ Time = $null; Program = "NOT READ: $($_.Exception.GetType().Name)"; Kind = $null } } }
}

function Get-TrustedCertificate {
    <# .SYNOPSIS
    Lists the trusted certificates with their store, thumbprint, subject and the time of the last change in the store. Nothing else of a certificate is recorded.
    .DESCRIPTION
    No certificate chain is built and no signature is checked, because this can add certificates itself. Private keys and the personal store are never read. #>
    $embedded = [SqcVbCableLab.RootReader]::ListEmbedded()
    $visible = [ordered]@{ OtherRoot = @(Get-ChildItem Cert:\LocalMachine\Root); OtherTrustedPublisher = @(Get-ChildItem Cert:\LocalMachine\TrustedPublisher) }
    $subjects = @{}
    foreach ($certificate in @($visible.Values | ForEach-Object { $_ }) + @(Get-ChildItem Cert:\CurrentUser\Root)) { $subjects[$certificate.Thumbprint] = $certificate.Subject }
    $found = @{}
    foreach ($store in $CertificateStores.Keys) {
        if (!(Test-Path -LiteralPath $CertificateStores[$store])) { continue }
        foreach ($key in @(Get-ChildItem -LiteralPath $CertificateStores[$store] | Sort-Object PSChildName)) {
            $found[$key.PSChildName] = $true
            [pscustomobject][ordered]@{ Store = $store; Thumbprint = $key.PSChildName; Subject = $subjects[$key.PSChildName]; LastChange = [SqcVbCableLab.RootReader]::GetLastWrite($key).ToString('o'); IsInCrypt32 = $embedded.Contains($key.PSChildName) }
        }
    }
    # A certificate that Windows shows, but that is in none of the stores above. Without this entry it would be lost.
    foreach ($store in $visible.Keys) {
        foreach ($certificate in @($visible[$store] | Where-Object { !$found.ContainsKey($_.Thumbprint) })) { [pscustomobject][ordered]@{ Store = $store; Thumbprint = $certificate.Thumbprint; Subject = $certificate.Subject; LastChange = $null; IsInCrypt32 = $embedded.Contains($certificate.Thumbprint) } }
    }
}

function Get-CertificateEvent {
    <# .SYNOPSIS
    Lists the events of Windows about certificates since a point in time. Their times are separate facts from the times of the stores.
    .DESCRIPTION
    Services names the services that have the process ID while the events are read. It is no proof for the time of the event, because Windows can use an ID again. #>
    param([datetime]$Since)
    try { $entries = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = $CertificateProvider; StartTime = $Since } | Sort-Object TimeCreated) }
    catch { if ($_.FullyQualifiedErrorId -like 'NoMatchingEventsFound*') { return }; throw }
    $services = @(Get-CimInstance Win32_Service -Filter 'ProcessId <> 0')
    foreach ($entry in $entries) {
        [pscustomobject][ordered]@{ Time = $entry.TimeCreated.ToString('o'); Id = $entry.Id; ProcessId = $entry.ProcessId; Services = @($services | Where-Object { $_.ProcessId -eq $entry.ProcessId } | ForEach-Object { $_.Name }) -join ', '; Values = @($entry.Properties | ForEach-Object { "$($_.Value)" }) }
    }
}

function Get-CableInventory {
    <# .SYNOPSIS
    Collects everything that the experiments compare. It only reads. A part that cannot be read is listed in Failures and never appears as empty without a note. #>
    param([string]$Label, $Machine)
    Import-LabNative
    $failures = New-Object System.Collections.Generic.List[string]
    $attempt = {
        param([string]$Part, [scriptblock]$Read)
        try { & $Read } catch { $failures.Add("$Part $($_.Exception.GetType().Name) 0x$('{0:X8}' -f $_.Exception.HResult)") }
    }
    $windows = Get-CimInstance Win32_OperatingSystem
    $version = Get-Item -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    $devices = @(& $attempt 'Devices' { [SqcVbCableLab.SystemReader]::ListSoundDevices() })
    $endpoints = @(& $attempt 'Endpoints' { [SqcVbCableLab.SystemReader]::ListEndpoints() })
    $cables = @($devices | Where-Object { $_.HardwareIds -contains $CableHardwareId } | ForEach-Object { $_.InstanceId })
    $integrity = & $attempt 'CodeIntegrity' { [SqcVbCableLab.SystemReader]::GetCodeIntegrityOptions() }
    [pscustomobject][ordered]@{
        Format = 2; Label = $Label; CapturedAt = (Get-Date).ToString('o')
        System = [pscustomobject][ordered]@{
            Windows = "$($windows.Caption)"; Build = "$($windows.BuildNumber).$($version.GetValue('UBR'))"; DisplayVersion = "$($version.GetValue('DisplayVersion'))"; Architecture = $env:PROCESSOR_ARCHITECTURE; Language = (Get-UICulture).Name
            BootId = Get-RegistryValue 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters' 'BootId'; LastBoot = $windows.LastBootUpTime.ToString('o')
            SecureBoot = Get-RegistryValue 'HKLM:\SYSTEM\CurrentControlSet\Control\SecureBoot\State' 'UEFISecureBootEnabled'
            SignatureEnforcement = $(if ($null -ne $integrity) { ($integrity -band 1) -ne 0 }); TestSigning = $(if ($null -ne $integrity) { ($integrity -band 2) -ne 0 }); MemoryIntegrity = $(if ($null -ne $integrity) { ($integrity -band 0x400) -ne 0 })
            SmartAppControl = Get-RegistryValue 'HKLM:\SYSTEM\CurrentControlSet\Control\CI\Policy' 'VerifiedAndReputablePolicyState'
            Uac = Get-UacSetting; IsElevated = Test-Elevated; Machine = $Machine
        }
        CableDevices = @($devices | Where-Object { $cables -contains $_.InstanceId })
        OtherDevices = @($devices | Where-Object { $cables -notcontains $_.InstanceId })
        Endpoints = @($endpoints | ForEach-Object { [pscustomobject][ordered]@{ Flow = $_.Flow; State = $_.State; Name = $_.Name; FormFactor = $_.FormFactor; IsCable = $cables -contains $_.DeviceInstanceId; Id = $_.Id; DeviceInstanceId = $_.DeviceInstanceId } })
        Defaults = & $attempt 'Defaults' { Get-DefaultRole }
        Packages = @(& $attempt 'Packages' { Get-PublishedPackage })
        Driver = @(& $attempt 'Driver' { Get-CimInstance Win32_SystemDriver -Filter "Name LIKE 'VBAudio%'" | ForEach-Object { [pscustomobject]@{ Name = $_.Name; State = $_.State; StartMode = $_.StartMode } } })
        Files = @(& $attempt 'Files' { Get-CableFile })
        Registry = @(& $attempt 'Registry' { Get-CableRegistry })
        TrustedPublishers = @(& $attempt 'TrustedPublishers' { Get-ChildItem Cert:\LocalMachine\TrustedPublisher | ForEach-Object { [pscustomobject]@{ Subject = $_.Subject; Thumbprint = $_.Thumbprint } } })
        RootCertificates = @(& $attempt 'RootCertificates' { Get-ChildItem Cert:\LocalMachine\Root }).Count
        Certificates = @(& $attempt 'Certificates' { Get-TrustedCertificate })
        CertificateEvents = @(& $attempt 'CertificateEvents' { Get-CertificateEvent $windows.LastBootUpTime })
        Restart = & $attempt 'Restart' { Get-RestartEvidence }
        AudioServices = @(& $attempt 'AudioServices' { Get-Service AudioEndpointBuilder, Audiosrv | ForEach-Object { "$($_.Name)=$($_.Status)" } })
        SetupProcesses = @(& $attempt 'SetupProcesses' { Get-SetupProcess } | ForEach-Object { "$($_.Name) $($_.Id)" })
        Failures = @($failures)
    }
}

function Get-SetupProcess {
    <# .SYNOPSIS
    Lists running programs of the VB-CABLE package. #>
    Import-LabNative
    @([SqcVbCableLab.SystemReader]::ListProcesses() | Where-Object { $_.Name -like 'VBCABLE_*' })
}

function Save-CableInventory {
    <# .SYNOPSIS
    Writes the inventory and the report of the diagnostic tool to a folder and prints the essence. #>
    param([string]$Directory, [string]$Label, $Machine)
    $inventory = Get-CableInventory $Label $Machine
    Save-LabJson (Join-Path $Directory 'inventory.json') $inventory
    $diagnostics = Invoke-Diagnostics $Directory
    $cableEndpoints = @($inventory.Endpoints | Where-Object { $_.IsCable -and $_.State -ne 'NotPresent' })
    Write-Lab "  Diagnostics:     $($diagnostics.State) / $($diagnostics.Confidence) / $($diagnostics.Action), usable for processing: $($diagnostics.IsUsableForProcessing), exit code $($diagnostics.ExitCode)"
    Write-Lab "  VB-CABLE device: $(Format-LabList @($inventory.CableDevices | ForEach-Object { "$($_.InstanceId) present=$($_.IsPresent) problem=$($_.ProblemCode) version=$($_.DriverVersion) restart=$($_.IsRestartRequired)" }))"
    Write-Lab "  Driver package:  $(Format-LabList @($inventory.Packages | Where-Object { $_.IsCable } | ForEach-Object { "$($_.Name) $($_.DriverVersion)" }))"
    Write-Lab "  Endpoints:       $(Format-LabList @($cableEndpoints | ForEach-Object { "$($_.Name) [$($_.Flow), $($_.State)]" }))"
    Write-Lab "  Files, registry: $($inventory.Files.Count) files, $($inventory.Registry.Count) keys"
    Write-Lab "  Certificates:    $($inventory.Certificates.Count) entries in the recorded stores, Root shows $($inventory.RootCertificates), $($inventory.CertificateEvents.Count) events since Windows started"
    Write-Lab "  Restart marks:   servicing=$($inventory.Restart.ComponentServicing) update=$($inventory.Restart.WindowsUpdate) renames=$($inventory.Restart.PendingRenames) of VB-CABLE=$($inventory.Restart.PendingCableRenames.Count)"
    foreach ($failure in $inventory.Failures) { Write-Lab "  NOT READ: $failure" 'Yellow' }
    [pscustomobject]@{ Inventory = $inventory; Diagnostics = $diagnostics }
}

function Format-LabList {
    <# .SYNOPSIS
    Joins items for one line, or writes "none". #>
    param([object[]]$Items)
    if ($null -eq $Items -or $Items.Count -eq 0) { 'none' } else { $Items -join '; ' }
}

function ConvertTo-LabMap {
    <# .SYNOPSIS
    Turns an inventory into single named facts, so that two inventories can be compared line by line.
    .PARAMETER HasIdentities
    Both inventories name the certificates. The inventories of package v1 contain only the number of roots. #>
    param($Inventory, [bool]$HasIdentities)
    $map = [ordered]@{}
    foreach ($name in 'Build', 'SecureBoot', 'SignatureEnforcement', 'TestSigning', 'MemoryIntegrity', 'SmartAppControl') { $map["System: $name"] = "$($Inventory.System.$name)" }
    if ($Inventory.System.Uac) { foreach ($p in $Inventory.System.Uac.PSObject.Properties) { $map["System: Uac $($p.Name)"] = "$($p.Value)" } }
    foreach ($group in 'CableDevices', 'OtherDevices') {
        foreach ($d in @($Inventory.$group)) { $map["${group}: $($d.InstanceId)"] = "present=$($d.IsPresent) problem=$($d.ProblemCode) version=$($d.DriverVersion) inf=$($d.InfName) restart=$($d.IsRestartRequired)" }
    }
    foreach ($e in @($Inventory.Endpoints)) { $map["Endpoint: $($e.Flow) $($e.Id)"] = "$($e.Name) state=$($e.State) cable=$($e.IsCable)" }
    if ($Inventory.Defaults) { foreach ($p in $Inventory.Defaults.PSObject.Properties) { $map["Default: $($p.Name)"] = "$($p.Value)" } }
    foreach ($p in @($Inventory.Packages)) { $map["Package: $($p.Name)"] = "$($p.DriverVersion) $($p.Catalog) cable=$($p.IsCable)" }
    foreach ($d in @($Inventory.Driver)) { $map["Driver: $($d.Name)"] = "$($d.State) $($d.StartMode)" }
    foreach ($f in @($Inventory.Files)) { $map["File: $($f.Path)"] = "$($f.Bytes) bytes $($f.Sha256)" }
    foreach ($r in @($Inventory.Registry)) {
        $map["Registry: $($r.Key)"] = 'exists'
        foreach ($p in $r.Values.PSObject.Properties) { $map["Registry: $($r.Key) [$($p.Name)]"] = "$($p.Value)" }
    }
    if ($HasIdentities) { foreach ($c in @($Inventory.Certificates)) { $map["Certificate: $($c.Store) $($c.Thumbprint)"] = "$($c.Subject)" } }
    else {
        foreach ($c in @($Inventory.TrustedPublishers)) { $map["Trusted publisher: $($c.Thumbprint)"] = $c.Subject }
        $map['Root certificates'] = "$($Inventory.RootCertificates)"
    }
    if ($Inventory.Restart) { foreach ($name in 'ComponentServicing', 'WindowsUpdate', 'PendingRenames') { $map["Restart: $name"] = "$($Inventory.Restart.$name)" }; $map['Restart: PendingCableRenames'] = @($Inventory.Restart.PendingCableRenames) -join '; ' }
    foreach ($s in @($Inventory.AudioServices)) { $name, $state = "$s" -split '=', 2; $map["Service: $name"] = $state }
    $map
}

function Compare-CableInventory {
    <# .SYNOPSIS
    Lists every fact that was added, removed or changed between two inventories. An unreadable part is reported, because its absence proves nothing. #>
    param($Before, $After)
    $hasIdentities = $null -ne $Before.PSObject.Properties['Certificates'] -and $null -ne $After.PSObject.Properties['Certificates']
    $old = ConvertTo-LabMap $Before $hasIdentities
    $new = ConvertTo-LabMap $After $hasIdentities
    $changes = @(
        foreach ($key in $old.Keys) {
            if (!$new.Contains($key)) { [pscustomobject]@{ Change = 'Removed'; Item = $key; Before = $old[$key]; After = $null } }
            elseif ($old[$key] -cne $new[$key]) { [pscustomobject]@{ Change = 'Changed'; Item = $key; Before = $old[$key]; After = $new[$key] } }
        }
        foreach ($key in $new.Keys) { if (!$old.Contains($key)) { [pscustomobject]@{ Change = 'Added'; Item = $key; Before = $null; After = $new[$key] } } }
        if ($hasIdentities) {
            # A certificate that stayed in the store, but whose entry was written again.
            $times = @{}
            foreach ($c in @($Before.Certificates)) { $times["$($c.Store) $($c.Thumbprint)"] = "$($c.LastChange)" }
            foreach ($c in @($After.Certificates)) { $key = "$($c.Store) $($c.Thumbprint)"; if ($times.ContainsKey($key) -and $times[$key] -cne "$($c.LastChange)") { [pscustomobject]@{ Change = 'Changed'; Item = "Certificate time: $key"; Before = $times[$key]; After = "$($c.LastChange)" } } }
        }
    )
    if ($hasIdentities) {
        # Each event belongs to the difference of its certificate. An event without such a difference would otherwise be lost.
        $named = @($changes | Where-Object { $_.Item -like 'Certificate*' } | ForEach-Object { ($_.Item -split ' ')[-1] })
        $known = @($Before.CertificateEvents | ForEach-Object { "$($_.Time) $($_.Id)" })
        $changes += @($After.CertificateEvents | Where-Object { $known -notcontains "$($_.Time) $($_.Id)" -and @($_.Values | Where-Object { $named -contains $_ }).Count -eq 0 } | ForEach-Object { [pscustomobject]@{ Change = 'Added'; Item = "Certificate event: $($_.Id) at $($_.Time)"; Before = $null; After = "process $($_.ProcessId) ($($_.Services)): $(@($_.Values) -join '; ')" } })
    }
    [pscustomobject]@{
        Before = $Before.Label; After = $After.Label
        HasCertificateIdentities = $hasIdentities
        WasRestarted = $(if ($null -eq $Before.System.BootId -or $null -eq $After.System.BootId) { $null } else { $Before.System.BootId -ne $After.System.BootId })
        NotRead = @(@($Before.Failures | ForEach-Object { "before: $_" }) + @($After.Failures | ForEach-Object { "after: $_" }))
        Changes = $changes
    }
}

function Write-LabComparison {
    <# .SYNOPSIS
    Prints a comparison. #>
    param($Comparison)
    Write-Lab "Differences '$($Comparison.Before)' -> '$($Comparison.After)': $($Comparison.Changes.Count), Windows restarted in between: $(if ($null -eq $Comparison.WasRestarted) { 'unknown' } else { $Comparison.WasRestarted })" 'White'
    foreach ($change in $Comparison.Changes) { Write-Lab "  $(Format-LabChange $change)" }
    if (!$Comparison.HasCertificateIdentities) { Write-Lab '  Certificates: only their number was compared, because one inventory comes from package v1.' 'Yellow' }
    foreach ($item in $Comparison.NotRead) { Write-Lab "  NOT READ, nothing is proven for this part: $item" 'Yellow' }
}

function Get-SetupLogPath {
    <# .SYNOPSIS
    Returns the log of Windows for device installations. #>
    Join-Path $env:SystemRoot 'INF\setupapi.dev.log'
}

function Get-SetupLogLength {
    <# .SYNOPSIS
    Returns the current length of the installation log. #>
    $file = Get-Item -LiteralPath (Get-SetupLogPath) -ErrorAction SilentlyContinue
    if ($file) { $file.Length } else { 0 }
}

function Get-SetupLogSince {
    <# .SYNOPSIS
    Returns what Windows added to the installation log. If Windows started a new file, the whole new file is returned with a note. #>
    param([long]$Position)
    $path = Get-SetupLogPath
    if (!(Test-Path -LiteralPath $path)) { return 'The installation log does not exist.' }
    $stream = New-Object IO.FileStream($path, [IO.FileMode]::Open, [IO.FileAccess]::Read, ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    try {
        $isNew = $stream.Length -lt $Position
        if (!$isNew) { [void]$stream.Seek($Position, [IO.SeekOrigin]::Begin) }
        $text = (New-Object IO.StreamReader($stream, [Text.Encoding]::UTF8)).ReadToEnd()
    }
    finally { $stream.Dispose() }
    if ($isNew) { "NOTE: Windows started a new log, this is the whole new one.`r`n$text" } else { $text }
}

function Get-CableEvent {
    <# .SYNOPSIS
    Returns events of Code Integrity, Kernel-PnP and System since a point in time that name VB-CABLE. An unreadable log is named. #>
    param([datetime]$Since)
    foreach ($log in 'Microsoft-Windows-CodeIntegrity/Operational', 'Microsoft-Windows-Kernel-PnP/Configuration', 'System') {
        try {
            foreach ($entry in @(Get-WinEvent -FilterHashtable @{ LogName = $log; StartTime = $Since } | Where-Object { "$($_.Message)" -match 'vbaudio|vbmmecable|VB-Audio|VBCABLE' })) {
                [pscustomobject]@{ Time = $entry.TimeCreated.ToString('o'); Log = $log; Id = $entry.Id; Level = $entry.Level; Message = $entry.Message }
            }
        }
        catch { if ($_.FullyQualifiedErrorId -notlike 'NoMatchingEventsFound*') { [pscustomobject]@{ Time = $null; Log = $log; Id = $null; Level = $null; Message = "NOT READ: $($_.Exception.GetType().Name)" } } }
    }
}

function Expand-VendorPackage {
    <# .SYNOPSIS
    Verifies the original archive, unpacks it to a new folder and verifies every file. Returns the folder.
    .DESCRIPTION
    The archive must have the recorded SHA-256 and exactly the recorded files without any folder. The setup and the driver catalog must have valid signatures of the
    expected publishers. The vendor files are never changed, renamed or deleted. #>
    Assert-LabFile $VendorArchive $VendorArchiveHash
    $expected = @{}
    foreach ($line in Get-Content -LiteralPath $VendorFileList) { if ($line -match '\A([0-9A-Fa-f]{64})  (\S.*)\z') { $expected[$Matches[2]] = $Matches[1] } }
    $directory = Join-Path $LabRoot "pack46-$(Get-Date -Format 'yyyyMMdd-HHmmss')"
    [void](New-Item -ItemType Directory -Path $directory)
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($VendorArchive)
    try {
        $names = @($zip.Entries | ForEach-Object { $_.FullName })
        if ($expected.Count -eq 0 -or (Compare-Object @($expected.Keys | Sort-Object) @($names | Sort-Object))) { throw 'The archive does not contain exactly the recorded files.' }
        foreach ($entry in $zip.Entries) { [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $directory $entry.FullName), $false) }
    }
    finally { $zip.Dispose() }
    foreach ($name in $expected.Keys) { Assert-LabFile (Join-Path $directory $name) $expected[$name] }
    Assert-LabSignature (Join-Path $directory $SetupName) 'BUREL VINCENT'
    Assert-LabSignature (Join-Path $directory 'vbaudio_cable64_win10.cat') 'Microsoft Windows Hardware Compatibility Publisher'
    $directory
}

function Assert-LabSignature {
    <# .SYNOPSIS
    Stops unless Windows accepts the signature of the expected publisher. #>
    param([string]$Path, [string]$Publisher)
    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ("$($signature.Status)" -ne 'Valid' -or !$signature.SignerCertificate -or $signature.SignerCertificate.Subject -notmatch [regex]::Escape($Publisher)) { throw "The signature of $(Split-Path $Path -Leaf) was not accepted: $($signature.Status)." }
}

function Start-SetupProgram {
    <# .SYNOPSIS
    Starts the verified setup with the normal UAC dialog. This is the only place that starts a program of the manufacturer. #>
    param([string]$Directory, [string]$Arguments)
    [SqcVbCableLab.ProgramRun]::Start((Join-Path $Directory $SetupName), $Arguments, $Directory, 'runas')
}

function Get-DeviceSnapshot {
    <# .SYNOPSIS
    Describes the device, its endpoints and the default roles in one line each, to record when they change. #>
    $cables = @([SqcVbCableLab.SystemReader]::ListSoundDevices() | Where-Object { $_.IsPresent -and $_.HardwareIds -contains $CableHardwareId })
    $ids = @($cables | ForEach-Object { $_.InstanceId })
    $endpoints = @([SqcVbCableLab.SystemReader]::ListEndpoints() | Where-Object { $ids -contains $_.DeviceInstanceId -and $_.State -ne 'NotPresent' })
    $roles = Get-DefaultRole
    [ordered]@{
        Device    = Format-LabList @($cables | ForEach-Object { "$($_.InstanceId) problem=$($_.ProblemCode) version=$($_.DriverVersion) restart=$($_.IsRestartRequired)" })
        Endpoints = Format-LabList @($endpoints | Sort-Object Flow, FormFactor | ForEach-Object { "$($_.Flow)/$($_.FormFactor)/$($_.State)" })
        Defaults  = Format-LabList @($roles.PSObject.Properties | ForEach-Object { "$($_.Name)=$($_.Value)" })
    }
}

function Watch-SetupProgram {
    <# .SYNOPSIS
    Observes a started setup until it and its child processes have ended, or until the limit. It never ends a program.
    .PARAMETER Run
    The started program.
    .PARAMETER ProcessesBefore
    The processes before the start.
    .PARAMETER WindowsBefore
    The handles of the windows before the start.
    .PARAMETER TimelinePath
    A new file that is written line by line, so that it survives an unexpected restart.
    .PARAMETER AnswerSeconds
    The limit for the answer in the UAC dialog.
    .PARAMETER RunSeconds
    The limit for the setup and its child processes. The installation of December 29, 2026 needed about two seconds.
    .PARAMETER SettleSeconds
    The further observation after the end, because Windows can create endpoints and processes later. #>
    param($Run, [object[]]$ProcessesBefore, [object[]]$WindowsBefore, [string]$TimelinePath, [int]$AnswerSeconds = 300, [int]$RunSeconds = 300, [int]$SettleSeconds = 20)
    $pollMilliseconds = 200
    $known = @{}
    foreach ($process in $ProcessesBefore) { $known["$($process.Id)|$($process.Name)"] = $true }
    $knownWindows = @{}
    foreach ($window in $WindowsBefore) { $knownWindows[$window.Handle] = $true }
    $processes = [ordered]@{}
    $windows = [ordered]@{}
    $family = @{}
    $last = @{}
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $startedAfter = $null; $endedAfter = $null; $nextDevices = [TimeSpan]::Zero; $lastState = ''
    $writer = New-Object IO.StreamWriter((New-Object IO.FileStream($TimelinePath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::Read)), (New-Object Text.UTF8Encoding($false)))
    $writer.AutoFlush = $true
    $note = { param([string]$Kind, [string]$Text) $writer.WriteLine((Protect-LabText "$((Get-Date).ToString('o'))`t$Kind`t$Text")) }
    try {
        while ($true) {
            $state = $Run.State
            if ($state -ne $lastState) { & $note 'Setup' "$state process=$($Run.ProcessId) exit=$($Run.ExitCode) error=$($Run.ErrorCode)"; $lastState = $state }
            if ($null -eq $startedAfter -and $state -ne 'Starting') { $startedAfter = $clock.Elapsed }
            if ($Run.ProcessId) { $family[[int]$Run.ProcessId] = $true }

            $now = (Get-Date).ToString('o')
            $current = @([SqcVbCableLab.SystemReader]::ListProcesses())
            $alive = @{}
            foreach ($process in $current) {
                $key = "$($process.Id)|$($process.Name)"
                $alive[$key] = $true
                if ($known.ContainsKey($key)) { continue }
                # A child belongs to the setup also after its parent has ended, because Windows keeps the ID of the parent.
                if ($family.ContainsKey($process.ParentId)) { $family[$process.Id] = $true }
                if (!$processes.Contains($key)) {
                    $processes[$key] = [pscustomobject]@{ Id = $process.Id; ParentId = $process.ParentId; Name = $process.Name; IsOfSetup = $false; FirstSeen = $now; LastSeen = $now; IsRunningAtEnd = $true }
                    & $note 'Process' "+ $($process.Name) $($process.Id), parent $($process.ParentId)"
                }
                $processes[$key].LastSeen = $now
                $processes[$key].IsOfSetup = $family.ContainsKey($process.Id)
            }
            foreach ($key in $processes.Keys) { if ($processes[$key].IsRunningAtEnd -and !$alive.ContainsKey($key)) { $processes[$key].IsRunningAtEnd = $false; & $note 'Process' "- $($processes[$key].Name) $($processes[$key].Id)" } }

            $names = @{}
            foreach ($process in $current) { $names[$process.Id] = $process.Name }
            foreach ($window in [SqcVbCableLab.SystemReader]::ListWindows()) {
                $isOfSetup = $family.ContainsKey($window.ProcessId)
                if ($knownWindows.ContainsKey($window.Handle) -or !($window.IsVisible -or $isOfSetup)) { continue }
                $key = "$($window.Handle)|$($window.Title)|$($window.IsVisible)"
                if (!$windows.Contains($key)) {
                    $windows[$key] = [pscustomobject]@{ Process = $names[$window.ProcessId]; ProcessId = $window.ProcessId; IsOfSetup = $isOfSetup; IsVisible = $window.IsVisible; Title = $window.Title; ClassName = $window.ClassName; Width = $window.Width; Height = $window.Height; FirstSeen = $now; LastSeen = $now }
                    if ($window.IsVisible) { & $note 'Window' "$($names[$window.ProcessId]) '$($window.Title)' [$($window.ClassName)] of the setup: $isOfSetup" }
                }
                $windows[$key].LastSeen = $now
            }

            if ($clock.Elapsed -ge $nextDevices) {
                $nextDevices = $clock.Elapsed + [TimeSpan]::FromSeconds(1)
                try { $snapshot = Get-DeviceSnapshot } catch { $snapshot = [ordered]@{ Device = "not read: $($_.Exception.GetType().Name)" } }
                foreach ($kind in $snapshot.Keys) { if (!$last.ContainsKey($kind) -or $last[$kind] -cne $snapshot[$kind]) { & $note $kind $snapshot[$kind]; $last[$kind] = $snapshot[$kind] } }
            }

            $children = @($processes.Values | Where-Object { $_.IsOfSetup -and $_.IsRunningAtEnd -and $_.Id -ne $Run.ProcessId })
            if ($state -eq 'NotStarted' -or $state -eq 'Unknown' -or ($state -eq 'Exited' -and $children.Count -eq 0)) {
                if ($null -eq $endedAfter) { $endedAfter = $clock.Elapsed }
                if (($clock.Elapsed - $endedAfter).TotalSeconds -ge $SettleSeconds) { break }
            }
            else {
                $endedAfter = $null
                if ($null -eq $startedAfter) { if ($clock.Elapsed.TotalSeconds -ge $AnswerSeconds) { break } }
                elseif (($clock.Elapsed - $startedAfter).TotalSeconds -ge $RunSeconds) { break }
            }
            Start-Sleep -Milliseconds $pollMilliseconds
        }
    }
    finally { $writer.Dispose() }
    New-SetupObservation $Run (Get-SetupOutcome $Run.State $Run.ErrorCode $children.Count $Run.ExitCodeError) @($processes.Values) @($windows.Values) @($children) $clock.Elapsed
}

function New-SetupObservation {
    <# .SYNOPSIS
    Describes what is known about the setup. Everything that does not exist is null, and the error of the start is never mixed with the exit code. #>
    param($Run, [string]$Outcome, [object[]]$Processes = @(), [object[]]$Windows = @(), [object[]]$Children = @(), [TimeSpan]$Elapsed = [TimeSpan]::Zero)
    [pscustomobject][ordered]@{
        Outcome = $Outcome
        # Null means that Windows gave no answer. It does not mean No.
        WasSetupStarted = $(if ($null -ne $Run.ProcessId) { $true } elseif ($Run.State -eq 'NotStarted') { $false } else { $null })
        WasSetupSeen = @($Processes | Where-Object { $_.Name -eq $SetupName -or ($null -ne $Run.ProcessId -and $_.Id -eq $Run.ProcessId) }).Count -gt 0
        ProcessId = $Run.ProcessId; StartError = $Run.ErrorCode; ExitCode = $Run.ExitCode; ErrorType = $Run.ExitCodeError
        ExitCodeError = $(if ($null -ne $Run.ProcessId) { $Run.ExitCodeError } else { $null })
        StartedAt = $(if ($null -ne $Run.StartedAt) { $Run.StartedAt.ToString('o') } else { $null }); ExitedAt = $(if ($null -ne $Run.ExitedAt) { $Run.ExitedAt.ToString('o') } else { $null }); ObservedSeconds = [math]::Round($Elapsed.TotalSeconds, 1)
        ChildrenAtEnd = @($Children | ForEach-Object { "$($_.Name) $($_.Id)" }); WasUacDialogSeen = @($Processes | Where-Object { $_.Name -eq 'consent.exe' }).Count -gt 0
        Processes = @($Processes); Windows = @($Windows)
    }
}

function Get-SetupOutcome {
    <# .SYNOPSIS
    Names what was observed about the process. "Exited" says nothing about the success of the installation. #>
    param([string]$State, $ErrorCode, [int]$RunningChildren, [string]$ErrorType)
    switch ($State) {
        'NotStarted' { if ($ErrorCode -eq $CanceledByUser) { 'ElevationDeclined' } elseif ($ErrorCode -eq $AccessDenied) { 'AccessDenied' } else { 'LaunchFailed' } }
        'Starting' { 'NoAnswer' }
        # An error type without an end means that only the observation of the process failed.
        'Running' { if ($ErrorType) { 'Unknown' } else { 'StillRunning' } }
        'Exited' { if ($RunningChildren -gt 0) { 'ChildrenStillRunning' } else { 'Exited' } }
        default { 'Unknown' }
    }
}

function Assert-ExperimentState {
    <# .SYNOPSIS
    Checks that the virtual machine is in the state that the experiment needs, and that nothing unexpected is installed. #>
    param([string]$Scenario, $Before)
    $inventory = $Before.Inventory
    if ($inventory.Failures.Count -gt 0) { throw "The state could not be read completely: $($inventory.Failures -join ', ')." }
    if ($inventory.SetupProcesses.Count -gt 0) { throw "A program of VB-CABLE is running: $($inventory.SetupProcesses -join ', '). Let it finish." }
    if ($inventory.System.SignatureEnforcement -ne $true -or $inventory.System.TestSigning -ne $false) { throw 'The signature enforcement of Windows is not in its normal state.' }
    $uac = $inventory.System.Uac
    if ($uac.EnableLua -ne 1 -or !$uac.ConsentPromptBehaviorAdmin) { throw 'UAC does not ask in this virtual machine. Do not change it for the experiment, send the evidence.' }
    $other = @($inventory.OtherDevices | Where-Object { $_.IsPresent -and "$($_.Provider)" -like 'VB-Audio*' })
    if ($other.Count -gt 0) { throw 'Another VB-Audio product is installed. The experiment would not be clean.' }
    if ($Scenarios[$Scenario].States -notcontains $Before.Diagnostics.State) { throw "This experiment needs the state $($Scenarios[$Scenario].States -join ' or '), but the diagnostic tool reports $($Before.Diagnostics.State)." }
    if (@('DeclinedElevation', 'FreshInstall') -contains $Scenario) {
        $remains = @($inventory.Files).Count + @($inventory.Registry).Count + @($inventory.Driver).Count + @($inventory.CableDevices).Count
        if ($remains -gt 0) { throw "Remains of an earlier VB-CABLE exist ($remains). Return to the clean snapshot." }
    }
    if (@($inventory.CableDevices | Where-Object { $_.IsPresent -and ($_.IsRestartRequired -eq $true -or $_.ProblemCode -ne 0) }).Count -gt 0) { throw 'The device waits for a restart or has a problem. Restart the virtual machine first.' }
}

function Confirm-Experiment {
    <# .SYNOPSIS
    Asks the operator to type the word of the experiment. Nothing else continues it, and no parameter replaces it. #>
    param([string]$Scenario)
    $settings = $Scenarios[$Scenario]
    Write-Lab ''
    Write-Lab "Experiment $Scenario" 'White'
    Write-Lab "  $($settings.Text)"
    Write-Lab "  Command: $SetupName $($settings.Arguments) (the options are NOT documented by the manufacturer for VB-CABLE)"
    Write-Lab '  Continue only if the snapshot exists and the earlier evidence is already on the physical computer.' 'Yellow'
    $answer = Read-Host "  Type $($settings.Word) to continue, anything else cancels"
    if ($answer -cne $settings.Word) { throw 'Cancelled by the operator. Nothing was started.' }
}

function Save-LabPhase {
    <# .SYNOPSIS
    Records the state at the end of one phase in its own folder. #>
    param([string]$Directory, [string]$Scenario, [ValidateSet('before', 'prepared', 'after')][string]$Name, $Machine)
    Save-CableInventory (New-Item -ItemType Directory -Path (Join-Path $Directory $Name)).FullName "$Scenario-$Name" $Machine
}

function Write-LabFinding {
    <# .SYNOPSIS
    Prints the findings of one phase with their class and rule. #>
    param([object[]]$Findings)
    $colors = @{ Expected = 'Gray'; Review = 'Yellow'; Unexpected = 'Red'; Inconclusive = 'Yellow' }
    foreach ($finding in $Findings) { Write-Lab "  $($finding.Class.ToUpperInvariant()) [$($finding.Rule)] $($finding.Text)" $colors[$finding.Class] }
}

function Write-LabObservation {
    <# .SYNOPSIS
    Prints what is known about the setup. The error of the start and the exit code are separate lines. #>
    param($Observation)
    $started = if ($null -eq $Observation.WasSetupStarted) { 'unknown' } else { $Observation.WasSetupStarted }
    Write-Lab "Setup: $($Observation.Outcome)" 'White'
    Write-Lab "  Vendor process started: $started, process ID: $(if ($null -eq $Observation.ProcessId) { 'none' } else { $Observation.ProcessId })"
    Write-Lab "  Windows error of the start: $(if ($null -eq $Observation.StartError) { 'none' } else { "$($Observation.StartError) ($($Observation.ErrorType))" })"
    Write-Lab "  Exit code: $(if ($null -ne $Observation.ExitCode) { $Observation.ExitCode } elseif ($Observation.WasSetupStarted -eq $false) { 'none, because no process existed' } else { "unknown $($Observation.ExitCodeError)" })"
    Write-Lab "  Started: $(if ($Observation.StartedAt) { $Observation.StartedAt } else { 'none' }), ended: $(if ($Observation.ExitedAt) { $Observation.ExitedAt } else { 'none' }), observed for $($Observation.ObservedSeconds) s"
    Write-Lab "  UAC dialog seen: $($Observation.WasUacDialogSeen); child processes: $(Format-LabList @($Observation.Processes | Where-Object { $_.IsOfSetup -and $_.Id -ne $Observation.ProcessId } | ForEach-Object { "$($_.Name) $($_.Id)" })); still running: $(Format-LabList @($Observation.ChildrenAtEnd))"
    Write-Lab "  Visible new windows: $(Format-LabList @($Observation.Windows | Where-Object { $_.IsVisible } | ForEach-Object { "$($_.Process) '$($_.Title)'" }))"
}

function Invoke-SetupExperiment {
    <# .SYNOPSIS
    Runs one experiment in three phases: the state before, the state after the preparation, and the state after the setup.
    .DESCRIPTION
    The preparation unpacks and verifies the vendor package. It has its own comparison, so that its side effects are visible and are not taken for effects of the setup.
    Before the start every problem blocks the experiment. After the start every step is done independently: a failed step is reported, and the others still run.
    The exit code is only recorded. Nothing is repaired, ended or restarted afterwards.
    .OUTPUTS
    The exit code of the result, see $Results in VbCableRules.ps1. #>
    param([string]$Scenario, [int]$SettleSeconds = 20)
    $settings = $Scenarios[$Scenario]
    $machine = Assert-VMwareGuest
    Assert-LabSession
    Import-LabNative
    $directory = New-EvidenceDirectory $Scenario
    $findings = New-Object System.Collections.Generic.List[object]
    $record = [ordered]@{ Format = 2; Package = $LabPackage; Scenario = $Scenario; Command = "$SetupName $($settings.Arguments)"; Result = $null; BlockedBy = $null; RequestedAt = $null; Observation = $null; StateBefore = $null; StatePrepared = $null; StateAfter = $null; Preparation = $null; Setup = $null; Findings = @() }
    $script:IsStartRequested = $false
    try {
        try {
            $since = Get-Date
            Write-Lab "Evidence: $directory"
            Write-Lab 'Phase 1, state before:' 'White'
            $before = Save-LabPhase $directory $Scenario 'before' $machine
            $record.StateBefore = $before.Diagnostics
            Assert-ExperimentState $Scenario $before
            $vendor = Expand-VendorPackage
            Write-Lab "  Original package: SHA-256, $(@(Get-ChildItem -LiteralPath $vendor -File).Count) files and signatures verified"

            Write-Lab 'Phase 2, state after unpacking and verifying the package, the setup was not started yet:' 'White'
            $prepared = Save-LabPhase $directory $Scenario 'prepared' $machine
            $record.StatePrepared = $prepared.Diagnostics
            $record.Preparation = Compare-CableInventory $before.Inventory $prepared.Inventory
            Write-LabComparison $record.Preparation
            foreach ($finding in @(Get-ComparisonFinding $settings 'Preparation' $record.Preparation $before.Inventory $prepared.Inventory $null)) { $findings.Add($finding) }
            Write-LabFinding $findings.ToArray()
            Assert-ExperimentState $Scenario $prepared
            if ($findings.Count -gt 0 -and @('Unexpected', 'Inconclusive') -contains (Get-LabResult $findings.ToArray())) { throw 'The preparation changed something that it must not change.' }
            Confirm-Experiment $Scenario

            $processes = @([SqcVbCableLab.SystemReader]::ListProcesses())
            $windows = @([SqcVbCableLab.SystemReader]::ListWindows())
            $position = Get-SetupLogLength
            $record.RequestedAt = (Get-Date).ToString('o')
            # Written before the start, so that it also exists if Windows restarts unexpectedly.
            Save-LabJson (Join-Path $directory 'started.json') ([pscustomobject][ordered]@{ Scenario = $Scenario; Command = $record.Command; WorkingDirectory = $vendor; SetupSha256 = (Get-FileHash -LiteralPath (Join-Path $vendor $SetupName) -Algorithm SHA256).Hash; RequestedAt = $record.RequestedAt; SetupLogPosition = $position })
            # The files could have been replaced while the script waited for the operator.
            Assert-LabFile (Join-Path $vendor $SetupName) (Get-VendorHash $SetupName)
            Write-Lab "The UAC dialog opens now. Answer: $(if ($settings.IsDeclined) { 'NO' } else { 'YES' }). Then wait, do not click anything else." 'Yellow'
            $script:IsStartRequested = $true
            $run = Start-SetupProgram $vendor $settings.Arguments
        }
        catch {
            if ($script:IsStartRequested) { throw }
            $record.Result = 'Blocked'
            $record.BlockedBy = $_.Exception.Message
            Write-Lab "  Reason: $($record.BlockedBy)" 'Red'
        }

        if ($script:IsStartRequested) {
            $attempt = {
                param([string]$Part, [scriptblock]$Step)
                try { & $Step } catch { $findings.Add((New-Finding 'Setup' 'Inconclusive' 'P7' "This step failed after the start of the setup: $Part, $($_.Exception.GetType().Name): $($_.Exception.Message)")) }
            }
            $observation = & $attempt 'observation' { Watch-SetupProgram $run $processes $windows (Join-Path $directory 'timeline.tsv') -SettleSeconds $SettleSeconds }
            if ($null -eq $observation) { $observation = New-SetupObservation $run 'Unknown' }
            $record.Observation = $observation
            & $attempt 'installation log' { Write-NewFile (Join-Path $directory 'setupapi-extract.log') (Protect-LabText (Get-SetupLogSince $position)) }
            & $attempt 'events' { Save-LabJson (Join-Path $directory 'events.json') @(Get-CableEvent $since) }
            Write-LabObservation $observation
            foreach ($finding in @(Get-ProcessFinding $settings $observation)) { $findings.Add($finding) }

            Write-Lab 'Phase 3, state after the setup, before any restart:' 'White'
            $after = & $attempt 'state after' { Save-LabPhase $directory $Scenario 'after' $machine }
            if ($null -ne $after) {
                $record.StateAfter = $after.Diagnostics
                $record.Setup = Compare-CableInventory $prepared.Inventory $after.Inventory
                Write-LabComparison $record.Setup
                foreach ($finding in @(Get-ComparisonFinding $settings 'Setup' $record.Setup $prepared.Inventory $after.Inventory $record.RequestedAt) + @(Get-StateFinding $settings 'Setup' $after)) { $findings.Add($finding) }
            }
            else { $findings.Add((New-Finding 'Setup' 'Inconclusive' 'P7' 'The state after the setup is missing, so nothing is known about its effect.')) }
            $record.Result = Get-LabResult $findings.ToArray()
            Write-Lab ''
            Write-Lab 'Evaluation of the preparation:' 'White'
            Write-LabFinding @($findings | Where-Object { $_.Phase -eq 'Preparation' })
            Write-Lab 'Evaluation of the setup:' 'White'
            Write-LabFinding @($findings | Where-Object { $_.Phase -eq 'Setup' })
        }
    }
    catch {
        # Only an error after the request to start gets here. The setup can be running.
        $record.Result = 'Inconclusive'
        $findings.Add((New-Finding 'Setup' 'Inconclusive' 'P7' "The script failed after the request to start the setup: $($_.Exception.Message)"))
        Write-LabFinding @($findings | Where-Object { $_.Rule -eq 'P7' })
    }
    finally {
        $record.Findings = $findings.ToArray() # Windows PowerShell 5.1 fails for @() around this list.
        Write-LabResult $record.Result
        Save-LabJson (Join-Path $directory 'run.json') ([pscustomobject]$record)
        Save-LabConsole $directory
    }
    $Results[$record.Result].ExitCode
}

function Write-LabFailure {
    <# .SYNOPSIS
    Reports an error that ended an experiment and returns the exit code. After the request to start, the setup can be running, so the result is then never called blocked. #>
    param([string]$Message)
    $result = if ($script:IsStartRequested) { 'Inconclusive' } else { 'Blocked' }
    Write-Lab "  Reason: $Message" 'Red'
    Write-LabResult $result
    $Results[$result].ExitCode
}

function Write-LabResult {
    <# .SYNOPSIS
    Prints the result, and what the operator has to do when it is not the plain expected one. #>
    param([string]$Result)
    Write-Lab ''
    Write-Lab $Results[$Result].Text $Results[$Result].Color
    if ($Result -ne 'Expected') { Write-Lab 'Do not start another experiment. Export the evidence and send it.' 'Yellow' }
}

function Compare-RestartedState {
    <# .SYNOPSIS
    Compares a new inventory with the state after an experiment, when the operator restarted Windows in between. Returns the result name.
    .PARAMETER Scenario
    The experiment. Its newest evidence folder is used. #>
    param([string]$Scenario, $State, [string]$Directory)
    $folder = @(Get-ChildItem -LiteralPath $EvidenceRoot -Directory | Where-Object { $_.Name -match "\A\d{8}-\d{6}-$Scenario\z" } | Sort-Object Name)[-1]
    if (!$folder) { throw "There is no evidence of the experiment $Scenario." }
    $previous = Read-LabJson (Join-Path $folder.FullName 'after\inventory.json')
    $comparison = Compare-CableInventory $previous $State.Inventory
    Write-LabComparison $comparison
    $findings = @(Get-ComparisonFinding $Scenarios[$Scenario] 'Restart' $comparison $previous $State.Inventory $null) + @(Get-StateFinding $Scenarios[$Scenario] 'Restart' $State)
    if ($comparison.WasRestarted -ne $true) { $findings += New-Finding 'Restart' 'Inconclusive' 'S6' 'Windows was not restarted since the experiment, or this is unknown.' }
    $result = Get-LabResult $findings
    Save-LabJson (Join-Path $Directory 'restart.json') ([pscustomobject][ordered]@{ Format = 2; Package = $LabPackage; Scenario = $Scenario; Experiment = $folder.Name; Result = $result; State = $State.Diagnostics; Comparison = $comparison; Findings = $findings })
    Write-LabFinding $findings
    Write-LabResult $result
    $result
}

function Get-VendorHash {
    <# .SYNOPSIS
    Returns the recorded SHA-256 of one vendor file. #>
    param([string]$Name)
    foreach ($line in Get-Content -LiteralPath $VendorFileList) { if ($line -match '\A([0-9A-Fa-f]{64})  (\S.*)\z' -and $Matches[2] -ceq $Name) { return $Matches[1] } }
    throw "No SHA-256 is recorded for $Name."
}

function Export-LabEvidence {
    <# .SYNOPSIS
    Packs all evidence into a new archive and copies it to the shared folder of this package. Existing archives are never replaced. #>
    param([string]$Share)
    if (!(Test-Path -LiteralPath $EvidenceRoot)) { throw 'There is no evidence yet.' }
    if (!(Test-Path -LiteralPath (Join-Path $Share $EvidenceMarker))) { throw "The shared folder is missing or is not the evidence folder of package $LabPackage. Nothing was copied." }
    $name = "VbCableLab-$LabPackage-$(Get-Date -Format 'yyyyMMdd-HHmmss').zip"
    $archive = Join-Path $LabRoot $name
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($EvidenceRoot, $archive)
    $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
    Write-NewFile "$archive.sha256" "$hash  $name`r`n"
    foreach ($file in $archive, "$archive.sha256") { [IO.File]::Copy($file, (Join-Path $Share (Split-Path $file -Leaf)), $false) }
    if ((Get-FileHash -LiteralPath (Join-Path $Share $name) -Algorithm SHA256).Hash -ne $hash) { throw 'The copy on the physical computer has another SHA-256.' }
    [pscustomobject]@{ Name = $name; Sha256 = $hash }
}
