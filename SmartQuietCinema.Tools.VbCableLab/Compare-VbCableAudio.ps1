#Requires -Version 5.1
<#
.SYNOPSIS
Compares the audio tests of the experiments D and E from one exported archive. It only reads the archive, opens no audio device and can run on the physical computer.
.DESCRIPTION
The results of both experiments stay as they are. The script adds exact values from the recordings, checks that both tests used the same conditions, and lists the differences
of the system. Three runs per experiment come from one start of Windows each, so a difference of the numbers is never called an effect of the restart.
.PARAMETER Archive
The newest archive of Export-VbCableEvidence.ps1. It contains all earlier observations too.
.PARAMETER Before
The label of the first audio test.
.PARAMETER After
The label of the second audio test. Without such an observation only the first one is shown.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Archive, [string]$Before = 'D-audio-before-restart', [string]$After = 'E-audio-after-restart')

. (Join-Path $PSScriptRoot 'VbCableLab.ps1')
Add-Type -Path (Join-Path $PSScriptRoot 'AudioSegments.cs')
Add-Type -AssemblyName System.IO.Compression.FileSystem

# The compared numbers. Higher is better only for the exact share and the matched time.
$Metrics = [ordered]@{
    ExactPercent = 'exact audio, percent'; InsertedMs = 'inserted, ms'; Insertions = 'insertions'; SkippedMs = 'source skipped, ms'; RepeatedMs = 'source repeated, ms'
    MatchedSeconds = 'matched, s (lab)'; LostBlocks = 'lost blocks (lab)'; Jumps = 'jumps (lab)'; RenderPauseMs = 'longest render pause, ms'
}
# A larger difference of the time since the start of Windows is reported, because Windows does other work shortly after its start.
$UptimeToleranceMinutes = 5
$Ranks = @{ Continuous = 0; Interrupted = 1; Inconclusive = 2; Refuted = 3; Changed = 3 }

function Read-ArchiveFile {
    <# .SYNOPSIS
    Returns the content of one file of the archive. Nothing is unpacked to the disk. #>
    param([string]$Name)
    $entry = @($zip.Entries | Where-Object { $_.FullName.Replace('\', '/') -eq $Name })[0]
    if (!$entry) { throw "The archive has no file '$Name'." }
    $stream = $entry.Open()
    $memory = New-Object IO.MemoryStream
    try { $stream.CopyTo($memory) } finally { $stream.Dispose() }
    , $memory.ToArray()
}

function Read-ArchiveJson {
    <# .SYNOPSIS
    Reads one JSON file of the archive. #>
    param([string]$Name)
    [Text.Encoding]::UTF8.GetString((Read-ArchiveFile $Name)).TrimStart([char]0xFEFF) | ConvertFrom-Json
}

function Get-ByteHash {
    <# .SYNOPSIS
    Returns the SHA-256 of a content. #>
    param([byte[]]$Content)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($sha.ComputeHash($Content)) -replace '-' } finally { $sha.Dispose() }
}

function Read-AudioTest {
    <# .SYNOPSIS
    Reads the newest observation with a label and evaluates its recordings again. Returns nothing when it does not exist. #>
    param([string]$Label)
    $folder = @($zip.Entries | ForEach-Object { ($_.FullName -split '[\\/]')[0] } | Where-Object { $_ -match "\A\d{8}-\d{6}-$([regex]::Escape($Label))\z" } | Sort-Object -Unique) | Select-Object -Last 1
    if (!$folder) { return }
    $report = Read-ArchiveJson "$folder/audio.json"
    $sources = New-Object System.Collections.Generic.List[string]
    $runs = @(foreach ($run in @($report.Loopback) + @($report.Runs)) {
        $base = "$folder/$($run.Name).csv"
        $recorded = [SqcAudioSegments.SegmentAnalysis]::ReadStereo((Read-ArchiveFile "$base.capture.wav"))
        $channels = @(foreach ($channel in 0, 1) {
            $source = Read-ArchiveFile "$base-source-$(('left', 'right')[$channel]).wav"
            $sources.Add("$channel $(Get-ByteHash $source)")
            [SqcAudioSegments.SegmentAnalysis]::Analyze($recorded[$channel], [SqcAudioSegments.SegmentAnalysis]::ReadStereo($source)[$channel])
        })
        $values = [ordered]@{ Name = $run.Name; IsDelivered = $run.IsDelivered; IsContinuous = $run.IsContinuous; Format = $run.CaptureFormat; Errors = [int]$run.Discontinuities + [int]$run.PositionMismatches + [int]$run.TimestampErrors; RemainsMs = [math]::Round(($channels | Measure-Object RemainsMs -Maximum).Maximum, 1) }
        # Each number is the mean of both channels. They carry different signals but share the same way.
        foreach ($name in 'ExactPercent', 'InsertedMs', 'Insertions', 'SkippedMs', 'RepeatedMs') { $values[$name] = [math]::Round(($channels | Measure-Object $name -Average).Average, 2) }
        foreach ($name in 'MatchedSeconds', 'LostBlocks', 'Jumps') { $values[$name] = [math]::Round((@($run.Channels) | Measure-Object $name -Average).Average, 2) }
        $values.RenderPauseMs = (@($run.LongestRenderPauseMs) | Measure-Object -Maximum).Maximum
        [pscustomobject]$values
    })
    [pscustomobject]@{ Folder = $folder; Report = $report; Runs = $runs; Sources = @($sources | Sort-Object -Unique); Inventory = Read-ArchiveJson "$folder/before/inventory.json"; Diagnostics = Read-ArchiveJson "$folder/before/diagnostics.json" }
}

function Get-UptimeMinutes {
    <# .SYNOPSIS
    Returns how long Windows was running when the observation began. #>
    param($Inventory)
    [math]::Round(([datetime]$Inventory.CapturedAt - [datetime]$Inventory.System.LastBoot).TotalMinutes, 1)
}

function Write-AudioTest {
    <# .SYNOPSIS
    Prints the numbers of all runs of one observation. #>
    param($Test)
    Write-Lab "$($Test.Folder): $($Test.Report.Verdict.Result), delivered $($Test.Report.Verdict.Delivered) of $($Test.Report.Verdict.Runs)" 'White'
    Write-Lab "  Windows started $($Test.Inventory.System.LastBoot), $(Get-UptimeMinutes $Test.Inventory) minutes before; diagnostics $($Test.Diagnostics.State); servicing mark $($Test.Inventory.Restart.ComponentServicing)"
    foreach ($run in $Test.Runs) {
        Write-Lab "  $($run.Name): exact $($run.ExactPercent) percent, inserted $($run.InsertedMs) ms in $($run.Insertions) places, source skipped $($run.SkippedMs) ms, repeated $($run.RepeatedMs) ms, remains of earlier audio $($run.RemainsMs) ms"
        Write-Lab "    lab: matched $($run.MatchedSeconds) s, lost blocks $($run.LostBlocks), jumps $($run.Jumps), render pause $($run.RenderPauseMs) ms, Windows errors $($run.Errors)"
    }
}

function Get-ConditionDifference {
    <# .SYNOPSIS
    Lists every condition of the measurement that is not the same in both observations. #>
    param($First, $Second)
    if (($First.Report.Files -join '|') -cne ($Second.Report.Files -join '|')) { 'the files of the test package' }
    if (($First.Sources -join '|') -cne ($Second.Sources -join '|')) { 'the test signal' }
    if (($First.Report.VolumeBefore -join '|') -cne ($Second.Report.VolumeBefore -join '|')) { 'the volumes' }
    if (@(@($First.Runs) + @($Second.Runs) | ForEach-Object { $_.Format } | Sort-Object -Unique).Count -ne 1) { 'the format' }
    if ($First.Runs.Count -ne $Second.Runs.Count) { 'the number of runs' }
    if ($First.Inventory.System.Build -ne $Second.Inventory.System.Build) { 'the build of Windows' }
    if (($First.Inventory.Registry | ConvertTo-Json -Depth 5) -cne ($Second.Inventory.Registry | ConvertTo-Json -Depth 5)) { 'the settings of VB-CABLE' }
    $old = Get-UptimeMinutes $First.Inventory; $new = Get-UptimeMinutes $Second.Inventory
    if ([math]::Abs($old - $new) -gt $UptimeToleranceMinutes) { "the time since the start of Windows ($old and $new minutes)" }
}

$zip = $null
try {
    $zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Archive).ProviderPath)
    $first = Read-AudioTest $Before
    if (!$first) { throw "The archive has no observation '$Before'." }
    Write-AudioTest $first
    $second = Read-AudioTest $After
    if (!$second) { Write-Lab "The archive has no observation '$After' yet, so nothing is compared." 'Yellow'; exit 0 }
    Write-AudioTest $second

    $conditions = @(Get-ConditionDifference $first $second)
    Write-Lab "Different conditions of the measurement: $(Format-LabList $conditions)" $(if ($conditions.Count -gt 0) { 'Yellow' } else { 'Green' })
    $system = Compare-CableInventory $first.Inventory $second.Inventory
    Write-LabComparison $system
    Write-Lab "Default roles changed: $(@($system.Changes | Where-Object { $_.Item -like 'Default: *' }).Count) of $(@($second.Inventory.Defaults.PSObject.Properties).Count)"

    Write-Lab 'Runs from CABLE Input to CABLE Output, before | after' 'White'
    foreach ($name in $Metrics.Keys) {
        $old = @($first.Runs | Where-Object { $_.Name -ne 'loopback-input' } | ForEach-Object { [double]$_.$name })
        $new = @($second.Runs | Where-Object { $_.Name -ne 'loopback-input' } | ForEach-Object { [double]$_.$name })
        $a = $old | Measure-Object -Minimum -Maximum; $b = $new | Measure-Object -Minimum -Maximum
        $isApart = $a.Maximum -lt $b.Minimum -or $b.Maximum -lt $a.Minimum
        Write-Lab "  $($Metrics[$name]): $(@($old | ForEach-Object { "$_" }) -join ', ') | $(@($new | ForEach-Object { "$_" }) -join ', ') - $(if ($isApart) { 'the ranges are apart, which is an observation and no proof' } else { 'the ranges overlap, no difference can be seen' })"
    }
    $change = $Ranks[$second.Report.Verdict.Result] - $Ranks[$first.Report.Verdict.Result]
    Write-Lab "Result class: $($first.Report.Verdict.Result) -> $($second.Report.Verdict.Result) ($(if ($change -eq 0) { 'the same' } elseif ($change -lt 0) { 'better' } else { 'worse' })). One restart and three runs cannot show that the restart is the reason."
    exit 0
}
catch { Write-Host "STOPPED: $($_.Exception.Message)" -ForegroundColor Red; exit 2 }
finally { if ($zip) { $zip.Dispose() } }
