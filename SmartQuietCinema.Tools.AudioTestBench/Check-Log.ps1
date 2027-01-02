#Requires -Version 5.1
<#
.SYNOPSIS
Checks the application log of SmartQuietCinema. It changes nothing, starts nothing and sends nothing.

.DESCRIPTION
Every check uses event identifiers and the values in braces at the end of an entry, never the localized sentences, so the selected language does not matter. LOGGING.md explains both.

A processing cycle is everything from one DSP-001 to the next one. Each cycle of the last session is checked separately: every role of Windows and every role of every selected
application has its own state, so entries of another role, of another application or of another cycle can never replace a missing one. Every finding begins with a stable code in square
brackets.

.PARAMETER Step
start, language, closed: one check of the session. processing: all cycles. apps: all cycles, and the last one must contain applications. recovery: the recovery at the start of the
session. show: only prints the last session.

.PARAMETER Expect
The expected result of the step recovery. complete: everything was restored at the start. waiting: something still waits. finished: it waited and is complete now. ended: it waited and
ended without every original output.

.PARAMETER AllowKept
Accepts that a role keeps another output than the original one. Only correct after a deliberate change in Windows during processing.

.PARAMETER Root
The data folder of the application.
#>
param(
    [Parameter(Mandatory)][ValidateSet('start', 'language', 'processing', 'apps', 'recovery', 'closed', 'show')][string]$Step,
    [ValidateSet('complete', 'waiting', 'finished', 'ended')][string]$Expect,
    [switch]$AllowKept,
    [string]$Root = "$env:LOCALAPPDATA\SmartQuietCinema"
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$script:bad = 0
$windowsRoles = 'Console', 'Multimedia'
$entryPattern = '^(?<time>\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}[+-]\d\d:\d\d) \[(?<severity>INF|WRN|ERR|FTL)\] \[(?<id>[A-Z]{3}-\d{3})\] (?<text>\S.*)$'
$fieldPattern = '(?<name>[a-z]+)="(?<value>(?:[^"\\]|\\.)*)"'
$fieldsPattern = ' \{(?<fields>[a-z]+="(?:[^"\\]|\\.)*"(?:; [a-z]+="(?:[^"\\]|\\.)*")*)\}$'

# Prints the result of one check and counts failures.
function Write-Check([string]$Text, [bool]$Ok) { if ($Ok) { "  да   $Text" } else { $script:bad++; "  ERROR $Text" } }

# Reads a file that the application may have open for writing.
function Read-Shared([string]$Path) {
    $stream = New-Object IO.FileStream($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]'ReadWrite, Delete')
    try { (New-Object IO.StreamReader($stream, [Text.Encoding]::UTF8)).ReadToEnd() } finally { $stream.Dispose() }
}

# Splits one line into its parts and its named values. Returns nothing for a line that only continues an entry.
function ConvertTo-Entry([string]$Line) {
    if ($Line -notmatch $entryPattern) { return }
    $entry = [pscustomobject]@{ Time = $Matches.time; Severity = $Matches.severity; Id = $Matches.id; Text = $Matches.text; Fields = @{} }
    if ($entry.Text -match $fieldsPattern) {
        foreach ($field in [regex]::Matches($Matches.fields, $fieldPattern)) { $entry.Fields[$field.Groups['name'].Value] = $field.Groups['value'].Value -replace '\\(.)', '$1' }
    }
    $entry
}

# Gets the entries of the last session with an identifier. Windows PowerShell 5.1 unrolls a single entry, and that has no count, so callers use @().
function Get-Entries([string]$Id) { @($entries | Where-Object { $_.Id -eq $Id }) }

# Gets the values that a check of an entry needs. Missing ones are a finding, because then nothing can be proven.
function Get-Missing($Entry, [string[]]$Names) { @($Names | Where-Object { -not $Entry.Fields.ContainsKey($_) }) }

<#
Follows one cycle and returns its findings. A role of Windows goes through the states none, original, virtual, and then restored or kept. A role of an application goes through stored,
redirected, and then restored, kept or abandoned.
#>
function Test-Cycle($Cycle, $Selected) {
    $findings = [Collections.Generic.List[string]]::new()
    $windows = @{}
    foreach ($role in $windowsRoles) { $windows[$role] = [pscustomobject]@{ State = 'none'; Original = $null; How = '' } }
    $apps = [Collections.Generic.List[object]]::new()
    $isVerified = $isStarted = $isEnded = $isWaiting = $false
    $failure = $null
    $needed = @{ 'RTE-001' = 'console', 'multimedia'; 'RTE-002' = 'role', 'output'; 'RTE-004' = 'role', 'output'; 'RTE-005' = 'role', 'output'; 'RTE-009' = 'role', 'output'; 'RTE-010' = 'role', 'output'
        'RTE-011' = 'role', 'output'; 'RTE-012' = 'role', 'output'; 'RTE-013' = 'role', 'output'; 'APR-003' = 'application', 'roles'; 'APR-004' = 'application', 'role', 'original'; 'APR-005' = 'application', 'reason'
        'APR-006' = , 'application'; 'APR-007' = 'application', 'role', 'output'; 'APR-008' = 'application', 'role', 'output'; 'APR-009' = 'application', 'role'; 'APR-010' = 'application', 'reason'
        'APR-011' = 'application', 'reason'; 'APR-012' = , 'application'; 'APR-019' = 'application', 'role'; 'APR-020' = 'application', 'role', 'output' }
    foreach ($entry in $Cycle) {
        $at = "$($entry.Time.Substring(11, 12)) $($entry.Id)"
        if ($needed.ContainsKey($entry.Id)) {
            $missing = Get-Missing $entry $needed[$entry.Id]
            if ($missing.Count) { $findings.Add("[old-format] $at`: нет значений $($missing -join ', '), запись нельзя проверить"); continue }
        }

        $name = $entry.Fields['role']
        $role = $null
        if ($entry.Id -like 'RTE-*' -and $name) {
            $role = $windows[$name]
            if (-not $role) { $findings.Add("[role-unknown] $at`: неизвестная роль $name"); continue }
        }

        # The newest record with an open role, because two different programs can have the same name.
        $app = $null
        if ($entry.Id -like 'APR-*' -and $entry.Fields['application']) {
            $app = $apps | Where-Object { $_.Name -eq $entry.Fields['application'] } | Select-Object -Last 1
            if ($app -and $name -and $app.Roles.Contains($name)) { $role = $app.Roles[$name] }
        }

        switch -Regex ($entry.Id) {
            '^RTE-001$' {
                if (@($windowsRoles | Where-Object { $windows[$_].State -eq 'virtual' }).Count) { $findings.Add("[order] $at`: исходные устройства записаны повторно, хотя предыдущие ещё не возвращены") }
                foreach ($item in $windowsRoles) { ($windows[$item].State, $windows[$item].Original) = 'original', $entry.Fields[$item.ToLowerInvariant()] }
                $isVerified = $false
            }
            '^RTE-0(02|10)$' {
                if ($role.State -eq 'virtual') { $findings.Add("[duplicate] $at`: роль $name уже на виртуальном устройстве") }
                elseif ($role.State -ne 'original') { $findings.Add("[order] $at`: исходное устройство роли $name не записано") }
                ($role.State, $role.How) = 'virtual', $(if ($entry.Id -eq 'RTE-002') { 'переключена' } else { 'уже была на месте' })
            }
            '^RTE-003$' {
                foreach ($item in $windowsRoles) { if ($windows[$item].State -ne 'virtual') { $findings.Add("[role-missing] $at`: нет записи о переключении роли $item (RTE-002 или RTE-010)") } }
                $isVerified = $true
            }
            '^DSP-002$' {
                if (-not $isVerified) { $findings.Add("[order] $at`: обработка началась без проверки устройств (RTE-003)") }
                $isStarted = $true
            }
            '^RTE-0(04|11)$' {
                # After a failed start a role can still have its original output, because it was never switched.
                $isUntouched = $entry.Id -eq 'RTE-011' -and $role.State -eq 'original' -and -not $isStarted
                if ($role.State -in 'restored', 'kept') { $findings.Add("[duplicate] $at`: роль $name уже возвращена") }
                elseif ($role.State -ne 'virtual' -and -not $isUntouched) { $findings.Add("[order] $at`: роль $name не была переключена") }
                if ($role.Original -and $entry.Fields['output'] -cne $role.Original) { $findings.Add("[wrong-output] $at`: роль $name получила '$($entry.Fields['output'])', исходное устройство '$($role.Original)'") }
                ($role.State, $role.How) = 'restored', $(if ($entry.Id -eq 'RTE-004') { 'возвращена' } else { 'уже была на месте' })
            }
            '^RTE-0(05|09|12|13)$' {
                # The final check can record a change of a role that was restored just before (RTE-012).
                if ($role.State -eq 'kept' -or ($role.State -eq 'restored' -and $entry.Id -ne 'RTE-012')) { $findings.Add("[duplicate] $at`: роль $name уже возвращена") }
                ($role.State, $role.How) = 'kept', "осталось '$($entry.Fields['output'])'"
                if (-not $AllowKept) { $findings.Add("[role-kept] $at`: у роли $name осталось '$($entry.Fields['output'])' вместо '$($role.Original)'") }
            }
            '^RTE-00[67]$' { $isWaiting = $true }
            '^APR-003$' {
                if ($app -and @($app.Roles.Values | Where-Object { $_.State -in 'stored', 'redirected' }).Count) { $findings.Add("[duplicate] $at`: '$($app.Name)' записано повторно до возврата") }
                $roles = [ordered]@{}
                foreach ($item in ($entry.Fields['roles'] -split ', ')) { $roles[$item] = [pscustomobject]@{ State = 'stored'; Original = $null } }
                $apps.Add([pscustomobject]@{ Name = $entry.Fields['application']; Roles = $roles; Waiting = $null; IsAtStart = -not $isStarted })
            }
            '^APR-004$' {
                if (-not $app -or -not $role) { $findings.Add("[app-role-unknown] $at`: роль $name приложения '$($entry.Fields['application'])' не была сохранена (APR-003)"); break }
                if (-not $isVerified) { $findings.Add("[order] $at`: '$($app.Name)' переключено раньше, чем Windows") }
                if ($role.State -ne 'stored') { $findings.Add("[duplicate] $at`: роль $name приложения '$($app.Name)' уже переключена") }
                ($role.State, $role.Original) = 'redirected', $entry.Fields['original']
            }
            '^APR-00[56]$' { $findings.Add("[app-failed] $at`: '$($entry.Fields['application'])' не переключено") }
            '^APR-0(07|08|20)$' {
                # Without a record it was left by an earlier session or cycle, which is not part of this one.
                if (-not $app) { if ($entry.Id -eq 'APR-007') { $findings.Add("[order] $at`: '$($entry.Fields['application'])' не было переключено") }; break }
                if (-not $role) { $findings.Add("[app-role-unknown] $at`: роль $name приложения '$($app.Name)' не была сохранена"); break }
                if ($role.State -in 'restored', 'kept', 'abandoned') { $findings.Add("[duplicate] $at`: роль $name приложения '$($app.Name)' уже возвращена"); break }
                if ($role.State -ne 'redirected') { $findings.Add("[order] $at`: роль $name приложения '$($app.Name)' не была переключена") }
                if ($entry.Id -eq 'APR-007' -and @($windowsRoles | Where-Object { $windows[$_].State -ne 'virtual' }).Count) { $findings.Add("[order] $at`: '$($app.Name)' возвращено позже, чем Windows") }
                if ($role.Original -and $entry.Fields['output'] -cne $role.Original) { $findings.Add("[wrong-output] $at`: '$($app.Name)' ($name) получило '$($entry.Fields['output'])', исходное устройство '$($role.Original)'") }
                $role.State = 'restored'
            }
            '^APR-009$' {
                if (-not $role) { break }
                $role.State = 'kept'
                if (-not $AllowKept) { $findings.Add("[app-kept] $at`: у '$($app.Name)' ($name) осталось другое устройство вместо '$($role.Original)'") }
            }
            '^APR-01[01]$' { if ($app) { $app.Waiting = $entry.Fields['reason'] } }
            '^APR-012$' {
                if (-not $app) { break }
                foreach ($item in @($app.Roles.Values | Where-Object { $_.State -in 'stored', 'redirected' })) { $item.State = 'abandoned' }
                $findings.Add("[app-abandoned] $at`: от возврата '$($app.Name)' отказались")
            }
            '^DSP-00[567]$' { $failure = $entry.Id; $findings.Add("[failed] $at`: обработка не началась или прервана ошибкой") }
            '^DSP-003$' {
                if (-not $isStarted) { $findings.Add("[order] $at`: обработка закончилась, но не начиналась") }
                if ($isEnded) { $findings.Add("[duplicate] $at`: обработка уже была закончена") }
                $isEnded = $true
            }
        }
    }

    if (-not $isStarted -and -not $failure) { $findings.Add('[incomplete] обработка была запрошена, но не началась (нет DSP-002)') }
    if ($isStarted -and -not $isEnded) { $findings.Add('[incomplete] цикл не закончен (нет DSP-003): обработка ещё включена или сеанс прервался') }
    foreach ($item in $windowsRoles) {
        $state = $windows[$item].State
        if ($state -in 'restored', 'kept') { continue }
        if ($state -eq 'virtual' -and $isWaiting) { $findings.Add("[role-waiting] роль $item ещё ждёт исходное устройство") }
        elseif ($isEnded -or $state -ne 'virtual') { $findings.Add("[role-missing] нет полной записи о роли $item, последнее состояние: $state") }
    }
    foreach ($app in $apps) {
        foreach ($item in $app.Roles.Keys) {
            $state = $app.Roles[$item].State
            if ($state -eq 'stored') { $findings.Add("[app-role-missing] '$($app.Name)' ($item): нет записи о переключении (APR-004)") }
            elseif ($state -eq 'redirected' -and $app.Waiting) { $findings.Add("[app-waiting] '$($app.Name)' ($item) ещё ждёт своё устройство: $($app.Waiting)") }
            elseif ($state -eq 'redirected' -and $isEnded) { $findings.Add("[app-role-missing] '$($app.Name)' ($item): нет записи о возврате (APR-007, APR-008 или APR-020)") }
        }
    }
    if ($null -ne $Selected) {
        $found = @($apps | Where-Object { $_.IsAtStart }).Count
        if ($found -ne $Selected) { $findings.Add("[app-missing] выбрано приложений: $Selected, переключено: $found") }
    }

    $summary = @($windowsRoles | ForEach-Object { "$_ $($windows[$_].How)" }) + @($apps | ForEach-Object { "'$($_.Name)': " + (@($_.Roles.Keys) -join ', ') })
    [pscustomobject]@{ Findings = $findings; Apps = $apps.Count; Summary = $summary -join '; ' }
}

# Checks the recovery at the start of the session, before processing was used.
function Test-Recovery {
    $part = @(foreach ($entry in $entries) { if ($entry.Id -eq 'DSP-001') { break }; $entry })
    $summaries = @($part | Where-Object { $_.Id -in 'REC-001', 'REC-002', 'REC-003' })
    # A recovery that ends at once with another output is summarized by its end.
    if (-not $summaries.Count) { $summaries = @($part | Where-Object { $_.Id -eq 'REC-008' } | Select-Object -First 1) }
    Write-Check '[interrupted] предыдущий сеанс записан как прерванный (APP-009)' (@($part | Where-Object { $_.Id -eq 'APP-009' }).Count -eq 1)
    Write-Check "[summary] итог восстановления при запуске один: $(@($summaries | ForEach-Object { $_.Id }) -join ', ')" ($summaries.Count -eq 1)
    if ($summaries.Count -ne 1) { return }
    $summary = $summaries[0]
    $at = [array]::IndexOf($part, $summary)
    $before = @($part[0..$at])
    $after = @(if ($at + 1 -lt $part.Count) { $part[($at + 1)..($part.Count - 1)] })
    $finished = @($after | Where-Object { $_.Id -eq 'REC-007' }).Count
    $ended = @($after | Where-Object { $_.Id -eq 'REC-008' }).Count
    $actual = if ($summary.Id -eq 'REC-002') { 'complete' } elseif ($summary.Id -eq 'REC-001') { 'nothing' } elseif ($finished) { 'finished' } elseif ($ended -or $summary.Id -eq 'REC-008') { 'ended' } else { 'waiting' }
    Write-Check "[result] результат $actual, ожидался $Expect" ($actual -eq $Expect)
    $ends = @($part | Where-Object { $_.Id -in 'REC-007', 'REC-008' }).Count
    Write-Check "[final] итоговых записей REC-007: $finished, REC-008: $($ends - $finished)" ($ends -eq [int]($Expect -in 'finished', 'ended') -and @($before | Where-Object { $_.Id -in 'REC-007', 'REC-008' -and $_ -ne $summary }).Count -eq 0)
    if ($summary.Id -eq 'REC-002') {
        $own = @($before | Where-Object { $_.Id -eq 'RTE-004' } | ForEach-Object { $_.Fields['role'] } | Sort-Object -Unique)
        $all = @($before | Where-Object { $_.Id -in 'RTE-004', 'RTE-011' } | ForEach-Object { $_.Fields['role'] } | Sort-Object -Unique)
        $restoredApps = @($before | Where-Object { $_.Id -in 'APR-007', 'APR-008' } | ForEach-Object { $_.Fields['application'] } | Sort-Object -Unique)
        Write-Check "[counts] роли: $($summary.Fields['roles']) (записей $($all.Count)), переключено программой: $($summary.Fields['switched']) (записей $($own.Count)), приложений: $($summary.Fields['applications']) (записей $($restoredApps.Count))" ($summary.Fields['roles'] -eq "$($all.Count)" -and $summary.Fields['switched'] -eq "$($own.Count)" -and $summary.Fields['applications'] -eq "$($restoredApps.Count)")
    }
    if ($summary.Id -eq 'REC-003') {
        $waiting = @($before | Where-Object { $_.Id -in 'APR-010', 'APR-011' } | ForEach-Object { $_.Fields['application'] } | Sort-Object -Unique)
        Write-Check "[counts] ожидало ролей Windows: $($summary.Fields['roles']), приложений: $($summary.Fields['applications']) (записей $($waiting.Count))" ($summary.Fields['applications'] -eq "$($waiting.Count)" -and $summary.Fields.ContainsKey('roles'))
        if ($Expect -eq 'finished') {
            foreach ($name in $waiting) { Write-Check "[app-restored] '$name' получило своё устройство" (@($after | Where-Object { $_.Id -in 'APR-008', 'APR-020' -and $_.Fields['application'] -eq $name }).Count -gt 0) }
        }
    }
}

if ($Step -eq 'recovery' -and -not $Expect) { 'ERROR: для шага recovery нужен параметр -Expect.'; exit 1 }
$folder = Join-Path $Root 'Logs'
if (-not (Test-Path -LiteralPath (Join-Path $folder 'application.log'))) { "ERROR: журнал не найден: $folder"; exit 1 }
$files = @(Get-ChildItem -LiteralPath $folder -File | Where-Object { $_.Name -match '^application-\d{8}-\d{3,9}\.log$' } | Sort-Object Name) + @(Get-Item -LiteralPath (Join-Path $folder 'application.log'))
# An archive of an earlier version has another format and is left out.
$lines = @(foreach ($file in $files) { $content = (Read-Shared $file.FullName) -split "`r?`n"; if ($content[0] -match $entryPattern) { $content } })
$first = -1
for ($i = 0; $i -lt $lines.Count; $i++) { if ($lines[$i] -match $entryPattern -and $Matches.id -eq 'APP-001') { $first = $i } }
if ($first -lt 0) { 'ERROR: в журнале нет запуска программы (APP-001).'; exit 1 }
$session = @($lines[$first..($lines.Count - 1)] | Where-Object { $_ -ne '' })
$entries = @($session | ForEach-Object { ConvertTo-Entry $_ })

"Журнал: $folder"
"Последний сеанс: $($entries[0].Time), записей: $($entries.Count)"
"Версия $($entries[0].Fields['version']), исходный код $($entries[0].Fields['revision']), сборка $($entries[0].Fields['build'])"
if ($Step -eq 'show') { ''; $session; exit 0 }
Write-Check 'каждая строка - запись или подробности ошибки' (@($session | Where-Object { $_ -notmatch $entryPattern -and $_ -notmatch '^    ' }).Count -eq 0)
$size = (Get-ChildItem -LiteralPath $folder -File | Where-Object { $_.Name -match '^application(-\d{8}-\d{3,9}|\.previous)?\.log$' } | Measure-Object Length -Sum).Sum
Write-Check ('размер журнала {0:N0} КБ, не больше 20 МБ' -f ($size / 1KB)) ($size -le 20MB)
$oldest = (Get-Date).Date.AddDays(-9).ToString('yyyyMMdd')
Write-Check 'нет журналов старше десяти дней' (@($files | Where-Object { $_.Name -match '^application-(\d{8})-' -and $Matches[1] -lt $oldest }).Count -eq 0)
Write-Check 'имени учётной записи и личных папок нет' (@($session | Where-Object { $_ -match ('(?<!\w)' + [regex]::Escape($env:USERNAME) + '(?!\w)') -or $_ -match ':\\Users\\' }).Count -eq 0)
$marker = Test-Path -LiteralPath (Join-Path $Root 'Session\session.json')
switch ($Step) {
    'start' {
        Write-Check "[start] запуск записан один раз: $($entries[0].Text)" (@(Get-Entries 'APP-001').Count -eq 1)
        Write-Check '[build] исходный код и сборка известны' ($entries[0].Fields['build'] -match '^[0-9a-f]{8}$' -and $entries[0].Fields.ContainsKey('revision'))
        Write-Check '[language] язык записан' (@(Get-Entries 'APP-002').Count -eq 1)
        Write-Check '[marker] отметка работающего сеанса есть' $marker
    }
    'language' { Write-Check "[language] смена языка: $(@(Get-Entries 'CFG-001' | ForEach-Object { $_.Text }) -join ' | ')" (@(Get-Entries 'CFG-001').Count -ge 2) }
    { $_ -in 'processing', 'apps' } {
        $starts = @(for ($i = 0; $i -lt $entries.Count; $i++) { if ($entries[$i].Id -eq 'DSP-001') { $i } })
        Write-Check "[cycle-count] циклов обработки в сеансе: $($starts.Count)" ($starts.Count -gt 0)
        $result = $null
        for ($i = 0; $i -lt $starts.Count; $i++) {
            $end = if ($i + 1 -lt $starts.Count) { $starts[$i + 1] - 1 } else { $entries.Count - 1 }
            # The confirmation of the applications precedes the request. Only the newest one since the previous cycle belongs to it.
            $from = if ($i -gt 0) { $starts[$i - 1] + 1 } else { 0 }
            $selected = $null
            for ($j = $from; $j -lt $starts[$i]; $j++) {
                if ($entries[$j].Id -eq 'DSP-003') { $selected = $null }
                if ($entries[$j].Id -eq 'APR-001' -and $entries[$j].Fields.ContainsKey('selected')) { $selected = [int]$entries[$j].Fields['selected'] }
            }
            $result = Test-Cycle $entries[$starts[$i]..$end] $selected
            Write-Check "цикл $($i + 1) из $($starts.Count), $($entries[$starts[$i]].Time.Substring(11, 8)): $($result.Summary)" ($result.Findings.Count -eq 0)
            foreach ($finding in $result.Findings) { "        $finding" }
        }
        if ($Step -eq 'apps' -and $result) { Write-Check "[app-count] приложений в последнем цикле: $($result.Apps)" ($result.Apps -gt 0) }
    }
    'recovery' { Test-Recovery }
    'closed' {
        Write-Check '[closed] закрытие записано' (@(Get-Entries 'APP-003').Count -eq 1)
        Write-Check '[marker] отметка сеанса убрана' (-not $marker)
        Write-Check '[process] программа завершена' (@(Get-Process SmartQuietCinema.Maui -ErrorAction SilentlyContinue).Count -eq 0)
    }
}
$problems = @($entries | Where-Object { $_.Severity -ne 'INF' })
foreach ($entry in $problems) { "  NOTE  [$($entry.Severity)] [$($entry.Id)] $($entry.Text)" }
''
if ($script:bad) { "ERROR: не прошло проверок: $script:bad"; exit 1 }
if (@($problems | Where-Object { $_.Severity -ne 'WRN' }).Count) { 'NOTE: проверки прошли, но в журнале есть ошибки (строки NOTE выше).'; exit 0 }
'OK'
exit 0
