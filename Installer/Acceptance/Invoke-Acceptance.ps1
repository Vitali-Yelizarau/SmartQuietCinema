#Requires -Version 5.1
<#
.SYNOPSIS
Guides the project owner through the acceptance of the installer in the VMware guest (Task #018) and records the evidence.
.DESCRIPTION
One step at a time: the script prepares it, the owner does what the text says, and after Enter the script reads the state of Windows and reports PASS or FAIL. After a restart
of Windows the same command continues. It refuses to run outside a VMware guest. It starts our installer, disables the VB-CABLE device once after a UAC dialog, and puts one
file into the folder of the recordings. Every other change is made by the owner in the product. Texts for the owner are Russian.
.PARAMETER Restart
Begins with the first step again, for example after a return to the snapshot with an older evidence folder.
#>
param([switch]$Restart)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

. (Join-Path $PSScriptRoot 'lab\VbCableLab.ps1')

$OldVersion = '0.17.0'
$NewVersion = '0.17.1'
$Work = Join-Path $env:USERPROFILE 'SqcAcceptance'
$Evidence = Join-Path $Work 'evidence'
$StatePath = Join-Path $Work 'state.json'
$ResultPath = Join-Path $Evidence 'results.txt'
$PackageName = 'VBCABLE_Driver_Pack46.zip'
$PackageSource = Join-Path (Split-Path -Parent $PSScriptRoot) "vb-cable-official-20261229\$PackageName"
$VideoSource = Join-Path (Split-Path -Parent $PSScriptRoot) 'sintel-1024-stereo.mp4'
$EvidenceShare = '\\vmware-host\Shared Folders\SqcEvidence' # Optional and writable.

$Installed = Join-Path $env:ProgramFiles 'SmartQuietCinema'
$UninstallKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{6D6FC7B1-612C-495B-AE27-776CEF7A1B51}_is1'
$Shortcut = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Smart Quiet Cinema.lnk'
$ProcessName = 'SmartQuietCinema.Maui'
$Data = Join-Path $env:LOCALAPPDATA 'SmartQuietCinema'
$Settings = Join-Path $env:LOCALAPPDATA 'User Name\com.companyname.smartquietcinema.maui\Settings\preferences.dat'
$Recording = Join-Path $Data 'Samples\acceptance-must-stay.txt'
$DisabledProblem = 22 # CM_PROB_DISABLED
$SpeakersFormFactor = 1  # EndpointFormFactor.Speakers, CABLE Input.

function Get-Cable {
    <# .SYNOPSIS
    Reads the device of the standard VB-CABLE and its endpoints, found by the hardware ID and the form factor. #>
    $device = @([SqcVbCableLab.SystemReader]::ListSoundDevices() | Where-Object { $_.IsPresent -and $_.HardwareIds -contains $CableHardwareId }) | Select-Object -First 1
    $endpoints = @()
    if ($device) { $endpoints = @([SqcVbCableLab.SystemReader]::ListEndpoints() | Where-Object { $_.DeviceInstanceId -eq $device.InstanceId -and $_.State -ne 'NotPresent' }) }
    [pscustomobject]@{
        Device = $device
        Playback = $endpoints | Where-Object { $_.Flow -eq 'Playback' -and $_.FormFactor -eq $SpeakersFormFactor } | Select-Object -First 1
        Playback16 = $endpoints | Where-Object { $_.Flow -eq 'Playback' -and $_.FormFactor -ne $SpeakersFormFactor } | Select-Object -First 1
        Recording = $endpoints | Where-Object { $_.Flow -eq 'Recording' } | Select-Object -First 1
    }
}

function Get-EndpointState {
    <# .SYNOPSIS
    Returns the state of an endpoint, or a text when it does not exist. #>
    param($Endpoint)
    if ($Endpoint) { $Endpoint.State } else { 'missing' }
}

function Test-Cable {
    <# .SYNOPSIS
    Returns the problems of a VB-CABLE that should be usable. #>
    $cable = Get-Cable
    if (!$cable.Device) { return 'VB-CABLE is not installed.' }
    if ($cable.Device.ProblemCode) { "VB-CABLE has the problem code $($cable.Device.ProblemCode)." }
    if ($cable.Device.DriverVersion -ne $CableVersion) { "VB-CABLE has the version $($cable.Device.DriverVersion)." }
    if ((Get-EndpointState $cable.Playback) -ne 'Active') { "CABLE Input: $(Get-EndpointState $cable.Playback)." }
}

function Test-Role {
    <# .SYNOPSIS
    Compares the six default devices with the ones from the beginning. #>
    $present = Get-DefaultRole
    foreach ($role in $script:State.Roles.PSObject.Properties) { if ($present.($role.Name) -ne $role.Value) { "Default device changed: $($role.Name)." } }
}

function Test-Installation {
    <# .SYNOPSIS
    Checks the registration, the files by the manifest, the shortcut and the absence of working folders. #>
    param([string]$Version)
    if (!(Test-Path -LiteralPath $UninstallKey)) { return 'The application is not registered.' }
    $entry = Get-ItemProperty -LiteralPath $UninstallKey
    if ($entry.DisplayVersion -ne $Version) { "Registered version: $($entry.DisplayVersion), expected $Version." }
    $manifest = Join-Path $Installed 'SmartQuietCinema.files.txt'
    if (!(Test-Path -LiteralPath $manifest)) { return 'The list of the files is missing.' }
    $wrong = @(Get-Content -LiteralPath $manifest -Encoding UTF8 | Where-Object { $_ } | Where-Object {
        $name, $size = $_ -split '\|'
        $file = Get-Item -LiteralPath (Join-Path $Installed $name) -ErrorAction SilentlyContinue
        !$file -or $file.Length -ne [long]$size
    })
    if ($wrong.Count) { "$($wrong.Count) files are missing or different, for example $($wrong[0])." }
    $found = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $Installed "$ProcessName.exe")).ProductVersion
    if ($found -notlike "$Version*") { "The program has the version $found." }
    if (!(Test-Path -LiteralPath $Shortcut)) { 'The shortcut in the Start menu is missing.' }
    foreach ($suffix in 'previous', 'removed') { if (Test-Path -LiteralPath "$Installed.$suffix") { "The folder '.$suffix' was not removed." } }
}

function Test-Running {
    <# .SYNOPSIS
    Checks that the installed application runs without administrator rights. #>
    $process = @(Get-Process -Name $ProcessName -ErrorAction SilentlyContinue)
    if ($process.Count -ne 1) { return "Running instances of the application: $($process.Count)." }
    # Windows refuses the handle of a program with administrator rights to this PowerShell, which has none.
    try { [void]$process[0].Handle } catch { return 'The application seems to run with administrator rights.' }
    if ($process[0].Path -ne (Join-Path $Installed "$ProcessName.exe")) { "Another copy runs: $($process[0].Path)." }
}

function Test-Uninstalled {
    <# .SYNOPSIS
    Checks that no part of the program stays. #>
    if (Test-Path -LiteralPath $UninstallKey) { 'The application is still registered.' }
    foreach ($suffix in '', '.previous', '.removed') { if (Test-Path -LiteralPath "$Installed$suffix") { "The folder 'SmartQuietCinema$suffix' still exists." } }
    if (Test-Path -LiteralPath $Shortcut) { 'The shortcut in the Start menu still exists.' }
    if (Get-Process -Name $ProcessName -ErrorAction SilentlyContinue) { 'The application still runs.' }
}

function Test-Processing {
    <# .SYNOPSIS
    Checks that Windows plays into the virtual device. #>
    $cable = Get-Cable
    if (!$cable.Playback) { return 'CABLE Input is missing.' }
    if ((Get-DefaultRole).'Playback Console' -ne $cable.Playback.Id) { 'Processing is not active: the default output is not CABLE Input.' }
}

function Start-Setup {
    <# .SYNOPSIS
    Starts one of our installers from the verified local copy. Windows shows the UAC dialog. #>
    param([string]$Version)
    $log = Join-Path $Evidence ('setup-{0:HHmmss}-{1}.log' -f (Get-Date), $Version)
    try { [void](Start-Process -FilePath (Join-Path $Work "SmartQuietCinema-Setup-$Version-x64.exe") -ArgumentList "/LOG=`"$log`"" -PassThru) }
    catch { Write-Host "  Установщик не запустился: $($_.Exception.Message)" -ForegroundColor Yellow }
}

function Save-Evidence {
    <# .SYNOPSIS
    Saves the state after a step and a copy of the log of the application. #>
    param([int]$Number)
    $name = 'step-{0:00}-{1:HHmmss}' -f $Number, (Get-Date)
    [pscustomobject]@{
        Time = (Get-Date).ToString('o'); Cable = Get-Cable; Roles = Get-DefaultRole
        Endpoints = [SqcVbCableLab.SystemReader]::ListEndpoints()
        Registration = $(if (Test-Path -LiteralPath $UninstallKey) { Get-ItemProperty -LiteralPath $UninstallKey | Select-Object DisplayName, DisplayVersion, Publisher, InstallLocation, UninstallString })
        Data = @(Get-ChildItem -LiteralPath $Data -Recurse -File -ErrorAction SilentlyContinue | Select-Object FullName, Length)
        HasSettings = Test-Path -LiteralPath $Settings
    } | ConvertTo-Json -Depth 5 | Out-File -LiteralPath (Join-Path $Evidence "$name.json") -Encoding utf8
    $logs = Join-Path $Data 'Logs'
    if (Test-Path -LiteralPath $logs) { Copy-Item -LiteralPath $logs -Destination (Join-Path $Evidence "$name-logs") -Recurse }
}

function Save-State { $script:State | ConvertTo-Json -Depth 5 | Out-File -LiteralPath $StatePath -Encoding utf8 }

function Write-Result {
    <# .SYNOPSIS
    Prints one line and adds it to the results. #>
    param([string]$Text, [string]$Color)
    Write-Host $Text -ForegroundColor $Color
    Add-Content -LiteralPath $ResultPath -Value $Text -Encoding UTF8
}

# Title, Text for the owner, Begin (optional, before the text), Question (optional), Check (returns the problems).
$Steps = @(
    @{ Title = 'Чистая установка'; Begin = { Start-Setup $OldVersion }
        Text = 'Ответь «Да» Windows, выбери русский язык, нажми «Установить», затем «Завершить» (галочку запуска оставь). В открывшейся программе выбери язык UK, затем снова RU.'
        Check = { Test-Installation $OldVersion; Test-Running; if (!(Test-Path -LiteralPath $Settings)) { 'The settings were not stored.' } } }
    @{ Title = 'Программа предлагает VB-CABLE'
        Text = 'В программе нажми «Установить VB-CABLE». Появится окно с условиями и просьбой скачать архив. Страницу не открывай и окно не закрывай: скрипт сам положит архив в «Загрузки».'
        Question = 'Окно с условиями открыто?'
        Check = {
            $target = Join-Path (New-Object -ComObject Shell.Application).Namespace('shell:Downloads').Self.Path $PackageName
            if (!(Test-Path -LiteralPath $target)) { Copy-Item -LiteralPath $PackageSource -Destination $target }
            if ((Get-FileHash -LiteralPath $target).Hash -ne $VendorArchiveHash) { 'The package in the downloads is another one.' }
        } }
    @{ Title = 'Установка VB-CABLE'
        Text = 'Вернись в окно программы. Архив уже найден, видна лицензия. Нажми «Установить VB-CABLE», ответь «Да» Windows и дождись результата.'
        Check = { Test-Cable; Test-Role; if ((Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\SmartQuietCinema' -ErrorAction SilentlyContinue).InstalledVbCable -ne 1) { 'The helper did not record the installation.' } } }
    @{ Title = 'Перезапуск Windows'; Before = { $script:State.Boot = (Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToString('o') }
        Text = 'Нажми в программе «Перезапустить Windows сейчас». После входа запусти эту же команду снова, затем открой Smart Quiet Cinema из меню «Пуск» и только потом нажми Enter.'
        Check = { if ((Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToString('o') -eq $script:State.Boot) { 'Windows was not restarted.' }; Test-Cable; Test-Role; Test-Running } }
    @{ Title = 'Обработка включена'; Begin = { if (Test-Path -LiteralPath $VideoSource) { Start-Process -FilePath $VideoSource } }
        Text = 'Открылось видео (если нет, включи любой звук). Включи обработку в программе и не выключай её.'
        Question = 'Звук слышен? (Короткие прерывания в виртуальной машине известны и не считаются ошибкой.)'
        Check = { Test-Cable; Test-Processing } }
    @{ Title = 'Обработка выключена'; Text = 'Выключи обработку.'; Question = 'Звук по-прежнему слышен?'; Check = { Test-Role } }
    @{ Title = 'Отключение CABLE Input'; Begin = { Start-Process -FilePath control.exe -ArgumentList 'mmsys.cpl,,0' }
        Text = 'В окне «Звук» щёлкни правой кнопкой по CABLE Input и выбери «Отключить». Сделай то же с CABLE In 16ch, если он есть. Закрой окно «Звук».'
        Check = {
            $cable = Get-Cable
            if ((Get-EndpointState $cable.Playback) -ne 'Disabled') { "CABLE Input: $(Get-EndpointState $cable.Playback)." }
            $script:State.Playback16 = Get-EndpointState $cable.Playback16
            $script:State.Recording = Get-EndpointState $cable.Recording
        } }
    @{ Title = 'Включение CABLE Input одной кнопкой'
        Text = 'В программе появилось сообщение. Нажми «Включить CABLE Input». Windows может спросить разрешение, а может и не спросить.'
        Check = {
            Test-Cable; Test-Role
            $cable = Get-Cable
            if ((Get-EndpointState $cable.Playback16) -ne $script:State.Playback16) { "CABLE In 16ch changed: $($script:State.Playback16) -> $(Get-EndpointState $cable.Playback16)." }
            if ((Get-EndpointState $cable.Recording) -ne $script:State.Recording) { "CABLE Output changed: $($script:State.Recording) -> $(Get-EndpointState $cable.Recording)." }
        } }
    @{ Title = 'Отключение устройства VB-CABLE'
        Begin = {
            $id = (Get-Cable).Device.InstanceId
            try { Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\pnputil.exe') -ArgumentList "/disable-device `"$id`"" -Verb RunAs -Wait -WindowStyle Hidden }
            catch { Write-Host '  Устройство не отключено. Отключи VB-Audio Virtual Cable в диспетчере устройств.' -ForegroundColor Yellow }
        }
        Text = 'Скрипт отключил устройство (на вопрос Windows ответь «Да»). В программе должно появиться сообщение с кнопкой «Включить VB-CABLE». Пока не нажимай её.'
        Question = 'Сообщение появилось?'
        Check = { $device = (Get-Cable).Device; if (!$device -or $device.ProblemCode -ne $DisabledProblem) { 'The device is not disabled.' } } }
    @{ Title = 'Включение устройства одной кнопкой'; Text = 'Нажми «Включить VB-CABLE» и ответь «Да» Windows.'; Check = { Test-Cable; Test-Role } }
    @{ Title = 'Исправление при работающей обработке'
        Text = 'Включи обработку. Затем нажми здесь Enter: откроется установщик.'
        Check = { Test-Processing } }
    @{ Title = 'Исправление, продолжение'; Begin = { Start-Setup $OldVersion }
        Text = 'Выбери «Исправить или переустановить», «Продолжить», затем «Закрыть и продолжить» и «Завершить».'
        Check = { Test-Installation $OldVersion; Test-Running; Test-Cable; Test-Role } }
    @{ Title = 'Обновление'; Begin = { Start-Setup $NewVersion }
        Text = 'Выбери «Обновить до версии 0.17.1» и закончи установку.'
        Check = { Test-Installation $NewVersion; Test-Running; Test-Cable; Test-Role; if (!(Test-Path -LiteralPath $Settings)) { 'The settings are missing.' } } }
    @{ Title = 'Возврат к старой версии'; Begin = { Start-Setup $OldVersion }
        Text = 'Выбери «Установить более старую версию 0.17.0» и закончи установку.'
        Question = 'Язык программы остался русским?'
        Check = {
            Test-Installation $OldVersion; Test-Running; Test-Cable; Test-Role
            if (!@(Get-ChildItem -LiteralPath (Join-Path $Data 'Backups') -Recurse -Filter 'preferences.dat' -ErrorAction SilentlyContinue).Count) { 'The backup of the settings is missing.' }
        } }
    @{ Title = 'Удаление без дополнительных галочек'
        Begin = {
            [void](New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Recording))
            'This file stands for a recording of the user.' | Out-File -LiteralPath $Recording -Encoding utf8
            Start-Process 'ms-settings:appsfeatures'
        }
        Text = 'В списке приложений Windows удали Smart Quiet Cinema. Все три галочки оставь пустыми.'
        Check = {
            Test-Uninstalled; Test-Cable; Test-Role
            if (!(Test-Path -LiteralPath $Settings)) { 'The settings were deleted.' }
            if (!(Test-Path -LiteralPath (Join-Path $Data 'Logs'))) { 'The logs were deleted.' }
            if (!(Test-Path -LiteralPath $Recording)) { 'The recording was deleted.' }
        } }
    @{ Title = 'Повторная установка'; Begin = { Start-Setup $OldVersion }
        Text = 'Установи программу снова и дай ей запуститься.'
        Question = 'Язык остался русским, и программа не предлагает установить VB-CABLE?'
        Check = { Test-Installation $OldVersion; Test-Running; Test-Cable; Test-Role } }
    @{ Title = 'Удаление со всеми галочками'; Begin = { Start-Process 'ms-settings:appsfeatures' }
        Text = 'Удали программу ещё раз и отметь все три галочки: настройки, журналы и VB-CABLE. Дождись последнего сообщения.'
        Check = {
            Test-Uninstalled; Test-Role
            if (Test-Path -LiteralPath $Settings) { 'The settings still exist.' }
            if (Test-Path -LiteralPath (Join-Path $Data 'Backups')) { 'The backups still exist.' }
            if (@(Get-ChildItem -LiteralPath (Join-Path $Data 'Logs') -File -ErrorAction SilentlyContinue).Count) { 'The logs still exist.' }
            if (!(Test-Path -LiteralPath $Recording)) { 'The recording was deleted.' }
            if ((Get-Cable).Device) { 'VB-CABLE is still installed.' }
        } }
)

function Invoke-Step {
    <# .SYNOPSIS
    Runs one step until it passes or the owner continues with a recorded failure. #>
    param([int]$Number)
    $step = $Steps[$Number - 1]
    Write-Host "`n[$Number/$($Steps.Count)] $($step.Title)" -ForegroundColor Cyan
    if ($step.ContainsKey('Before') -and !$script:State.Boot) { & $step.Before; Save-State }
    Write-Host "  $($step.Text)"
    if ($step.ContainsKey('Begin')) { & $step.Begin }
    while ($true) {
        [void](Read-Host '  Готово? Enter')
        try { $problems = @(& $step.Check | Where-Object { $_ }) } catch { $problems = @("The check failed: $($_.Exception.Message)") }
        if ($step.ContainsKey('Question')) {
            do { $answer = Read-Host "  $($step.Question) 1 - да, 2 - нет" } until ($answer -in '1', '2')
            if ($answer -eq '2') { $problems += 'The owner answered no: ' + $step.Question }
        }
        Save-Evidence $Number
        if (!$problems.Count) { Write-Result "PASS $Number $($step.Title)" 'Green'; return }
        foreach ($problem in $problems) { Write-Result "  $problem" 'Yellow' }
        if ((Read-Host '  Не сошлось. Enter - проверить ещё раз, 0 - записать как FAIL и продолжить') -eq '0') { Write-Result "FAIL $Number $($step.Title)" 'Red'; $script:State.Failed++; return }
    }
}

function Copy-Setup {
    <# .SYNOPSIS
    Copies the installers to the guest and compares them with their recorded SHA-256. #>
    foreach ($version in $OldVersion, $NewVersion) {
        $name = "SmartQuietCinema-Setup-$version-x64.exe"
        $target = Join-Path $Work $name
        if (!(Test-Path -LiteralPath $target)) { Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $target }
        $expected = (Get-Content -LiteralPath (Join-Path $PSScriptRoot "$name.sha256") -TotalCount 1).Split(' ')[0]
        if ((Get-FileHash -LiteralPath $target).Hash -ne $expected) { throw "$name is damaged. Delete it in $Work and start again." }
    }
}

function Export-Evidence {
    <# .SYNOPSIS
    Packs the evidence, and copies it to the optional writable share. #>
    $archive = Join-Path ([Environment]::GetFolderPath('Desktop')) ('SqcAcceptance-{0:yyyyMMdd-HHmmss}.zip' -f (Get-Date))
    Compress-Archive -Path (Join-Path $Evidence '*') -DestinationPath $archive
    Write-Host "`nАрхив с результатами: $archive"
    if (Test-Path -LiteralPath $EvidenceShare) { Copy-Item -LiteralPath $archive -Destination $EvidenceShare; Write-Host 'Копия уже на основном компьютере.' -ForegroundColor Green }
    else { Write-Host 'Перетащи этот архив на основной компьютер.' }
}

if ($MyInvocation.InvocationName -eq '.') { return }

[void](Assert-VMwareGuest)
if (Test-Elevated) { throw 'Start this script in a normal PowerShell, not as administrator.' }
Import-LabNative
if ($Restart -and (Test-Path -LiteralPath $Work)) { Rename-Item -LiteralPath $Work -NewName ('SqcAcceptance-{0:yyyyMMdd-HHmmss}' -f (Get-Date)) }
[void](New-Item -ItemType Directory -Force -Path $Evidence)
Copy-Setup
if (Test-Path -LiteralPath $StatePath) { $script:State = Get-Content -LiteralPath $StatePath -Raw -Encoding UTF8 | ConvertFrom-Json }
else {
    if (Test-Path -LiteralPath $UninstallKey) { throw 'Smart Quiet Cinema is already installed. Return to the snapshot first.' }
    if ((Get-Cable).Device) { throw 'VB-CABLE is already installed. Return to the snapshot first.' }
    $script:State = [pscustomobject]@{ Next = 1; Failed = 0; Boot = $null; Playback16 = ''; Recording = ''; Roles = Get-DefaultRole }
    Save-State
    Write-Result "Started $(Get-Date -Format o), .NET SDK or runtime in the guest: $([bool](Get-Command dotnet -ErrorAction SilentlyContinue))" 'Gray'
}

while ($script:State.Next -le $Steps.Count) {
    Invoke-Step $script:State.Next
    $script:State.Next++
    Save-State
}

Write-Result "`nFinished: $($Steps.Count - $script:State.Failed) of $($Steps.Count) steps passed." $(if ($script:State.Failed) { 'Yellow' } else { 'Green' })
Export-Evidence
