# Functions of the audio transport test for the VB-CABLE laboratory (experiments D and E). This file only defines functions and starts nothing.
# It needs VbCableLab.ps1, which is loaded first. Windows PowerShell 5.1.

$AudioRoot = $PSScriptRoot
$ProbeArchive = Join-Path $AudioRoot 'sqc-vbcable-probe-v1-20270102-win-x64.zip'
$ProbeDirectory = Join-Path $AudioRoot 'probe'
$ProbeExe = Join-Path $ProbeDirectory 'SmartQuietCinema.Tools.VirtualAudioProbe.exe'
$ProbeListFile = Join-Path $AudioRoot 'Probe.sha256'
$AnalysisSource = Join-Path $AudioRoot 'VBCableAudio.cs'
$AnalysisHash = '5EFE32060C2BA7DFEDE78408B1986D818EC8D2819B23B4913DBC193649ED53E7' # The unchanged analysis of Task #014.1B.

$ProbeTimeoutMilliseconds = 60000
$CableRunCount = 3
$MinimumMatchedSeconds = 1.0   # Sum of 10 ms blocks per channel. Each block must match the aperiodic source with a correlation of at least 0.95, so noise cannot reach it.
$RenderBufferMilliseconds = 200 # The Probe requests this buffer. A longer pause between two requests for audio means that the buffer ran empty.
$ExpectedFormat = '48000 Hz, 2 channels, 32 bits, subtype=00000003-0000-0010-8000-00aa00389b71, valid bits=32'
$MicrophoneConsentKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone'

# The possible results with the text, the color and the exit code of the entry script.
$AudioResults = @{
    Continuous    = @{ ExitCode = 0; Color = 'Green'; Text = 'RESULT: FUNCTIONAL. Every recording contains the test signal without an interruption.' }
    Interrupted   = @{ ExitCode = 3; Color = 'Yellow'; Text = 'RESULT: FUNCTIONAL, WITH INTERRUPTIONS. The test signal arrived in every run, but not without gaps. Such gaps were already known in VMware.' }
    Refuted       = @{ ExitCode = 1; Color = 'Red'; Text = 'RESULT: NOT FUNCTIONAL. No run delivered the test signal.' }
    Changed       = @{ ExitCode = 1; Color = 'Red'; Text = 'RESULT: UNEXPECTED CHANGE. The system differs from the state before the audio test.' }
    Inconclusive  = @{ ExitCode = 4; Color = 'Yellow'; Text = 'RESULT: INCONCLUSIVE. The runs do not prove or refute the function.' }
}

function Import-AudioAnalysis {
    <# .SYNOPSIS
    Compiles the verified analysis once. Its function to change a volume is never called by the laboratory. #>
    Assert-LabFile $AnalysisSource $AnalysisHash
    if (!('SqcVBCable.SequenceAnalysis' -as [type])) { Add-Type -Path $AnalysisSource }
}

function Expand-AudioProbe {
    <# .SYNOPSIS
    Unpacks the Probe at the first use. The archive is verified every time. #>
    $expected = ((Get-Content -LiteralPath $ProbeListFile -TotalCount 1) -split '  ')[0]
    if ($expected -notmatch '\A[0-9A-F]{64}\z') { throw 'The SHA-256 of the Probe is not recorded.' }
    Assert-LabFile $ProbeArchive $expected
    if (!(Test-Path -LiteralPath $ProbeDirectory)) { Expand-Archive -LiteralPath $ProbeArchive -DestinationPath $ProbeDirectory }
}

function Select-CableEndpoint {
    <# .SYNOPSIS
    Returns CABLE Input and CABLE Output. Both are identified by their device and form factor, never by a name or a default role. #>
    param($Inventory)
    $active = @($Inventory.Endpoints | Where-Object { $_.IsCable -and $_.State -eq 'Active' })
    $playback = @($active | Where-Object { $_.Flow -eq 'Playback' -and $_.FormFactor -eq $PlaybackFormFactor })
    $recording = @($active | Where-Object { $_.Flow -eq 'Recording' })
    if ($playback.Count -ne 1 -or $recording.Count -ne 1) { throw "Expected one active CABLE Input and one active CABLE Output, found $($playback.Count) and $($recording.Count). No audio was played." }
    [pscustomobject]@{ Playback = $playback[0]; Recording = $recording[0] }
}

function Get-MicrophoneConsent {
    <# .SYNOPSIS
    Reads the Windows privacy setting for recording. Windows applies it to CABLE Output as well, so a refusal explains an access error. #>
    [pscustomobject][ordered]@{ Apps = Get-RegistryValue $MicrophoneConsentKey 'Value'; DesktopApps = Get-RegistryValue "$MicrophoneConsentKey\NonPackaged" 'Value' }
}

function Test-CableAudible {
    <# .SYNOPSIS
    Tells whether Windows lets the signal pass: no endpoint is muted or at zero, and recording is not refused. Otherwise silence proves nothing about the driver. #>
    param([string[]]$Volume, $Consent)
    @($Volume | Where-Object { $_ -match ': 0 percent|muted=True' }).Count -eq 0 -and @($Consent.Apps, $Consent.DesktopApps) -notcontains 'Deny'
}

function Get-CableVolume {
    <# .SYNOPSIS
    Reads the volume and the mute state of both cable endpoints without changing them. #>
    param($Cable)
    foreach ($endpoint in $Cable.Playback, $Cable.Recording) {
        $volume = [SqcVBCable.AudioApi]::GetVolume($endpoint.Id)
        "$($endpoint.Name): $([math]::Round($volume.Scalar * 100)) percent, muted=$($volume.Muted)"
    }
}

function Get-InstallationComparison {
    <# .SYNOPSIS
    Compares with the state at the end of the newest fresh installation, to show whether Windows was restarted since then. Returns nothing without such a state. #>
    param($Inventory)
    $newest = @(Get-ChildItem -LiteralPath $EvidenceRoot -Directory -Filter '*-FreshInstall' | Sort-Object Name | ForEach-Object { Join-Path $_.FullName 'after\inventory.json' } | Where-Object { Test-Path -LiteralPath $_ }) | Select-Object -Last 1
    if ($newest) { Compare-CableInventory (Read-LabJson $newest) $Inventory }
}

function Start-AudioProbe {
    <# .SYNOPSIS
    Runs the Probe with a time limit and returns its exit code. Null means that it did not end and was stopped, which only concerns this own program. #>
    param([string]$Arguments, [string]$OutputPath, [string]$ErrorPath)
    $process = Start-Process -FilePath $ProbeExe -ArgumentList $Arguments -WorkingDirectory $ProbeDirectory -NoNewWindow -PassThru -RedirectStandardOutput $OutputPath -RedirectStandardError $ErrorPath
    $null = $process.Handle # Keeps the handle open, otherwise Windows PowerShell loses the exit code.
    if ($process.WaitForExit($ProbeTimeoutMilliseconds)) { return $process.ExitCode }
    $process.Kill()
    [void]$process.WaitForExit()
}

function Get-RenderPause {
    <# .SYNOPSIS
    Returns the longest time in milliseconds between two requests of the audio engine for new samples, or null without enough requests.
    .DESCRIPTION
    The file contains Stopwatch ticks, so the difference is divided by the frequency. #>
    param([string]$Path, [double]$Frequency)
    if (!(Test-Path -LiteralPath $Path) -or $Frequency -le 0) { return }
    $starts = @(Import-Csv -LiteralPath $Path | ForEach-Object { [long]$_.start_ticks })
    if ($starts.Count -lt 2) { return }
    $longest = 0
    for ($i = 1; $i -lt $starts.Count; $i++) { $longest = [math]::Max($longest, $starts[$i] - $starts[$i - 1]) }
    [math]::Round($longest * 1000 / $Frequency, 1)
}

function Read-AudioRun {
    <# .SYNOPSIS
    Evaluates one run from its files: what the Probe reported, and how the recorded samples correspond to the source.
    .DESCRIPTION
    The counters of Windows are only recorded. They stayed at zero for damaged recordings in Task #014.1B, so the samples decide. #>
    param([string]$Name, [string]$Trace, $ExitCode, [string]$Text, [string]$ErrorText)
    $first = { param([string]$Pattern) $match = [regex]::Match($Text, $Pattern); if ($match.Success) { $match.Groups[1].Value } }
    $counters = [regex]::Match($Text, 'Transport: discontinuities after startup=(\d+), position mismatches=(\d+), native timestamp-error flags=(\d+), invalid positions=(\d+)')
    $frequency = & $first 'frequency_hz=(\d+)'
    $run = [ordered]@{
        Name = $Name; ExitCode = $ExitCode; Error = (Protect-LabText $ErrorText.Trim()); Completed = $counters.Success; StreamError = & $first '(?m)^(WASAPI stream error.+?)\s*$'; StoragePassed = $Text -match '(?m)^Capture: PASS'
        PlaybackFormat = & $first '(?m)^Playback mix: (.+?)\s*$'; CaptureFormat = & $first '(?m)^Capture: ((?:Extensible|IeeeFloat|Pcm), .+?)\s*$'
        Frames = [long](& $first 'Captured frames=(\d+)'); Packets = [long](& $first 'packets=(\d+), empty'); SilentFrames = [long](& $first 'silent frames=(\d+)')
        Discontinuities = $null; PositionMismatches = $null; TimestampErrors = $null; InvalidPositions = $null
        LongestRenderPauseMs = @('left', 'right' | ForEach-Object { Get-RenderPause "$Trace.render-$_.csv" ([double]$frequency) }); Channels = @(); AnalysisError = $null; IsDelivered = $false; IsContinuous = $false
    }
    if ($counters.Success) { $run.Discontinuities, $run.PositionMismatches, $run.TimestampErrors, $run.InvalidPositions = @(1..4 | ForEach-Object { [int]$counters.Groups[$_].Value }) }
    if ($run.Completed -and $run.Frames -gt 0) {
        try {
            $run.Channels = @([SqcVBCable.SequenceAnalysis]::Analyze("$Trace.capture.wav", "$Trace-source-left.wav", "$Trace-source-right.wav") | Select-Object Channel, HasSignal, Continuous, Matched, Jumps, LostBlocks, TrailingUnresolved, FirstMatchSeconds, MatchedSeconds,
                @{ n = 'GainDb'; e = { if ([double]::IsNaN($_.GainDb)) { $null } else { [math]::Round($_.GainDb, 3) } } }, @{ n = 'ResidualDb'; e = { if ([double]::IsNaN($_.ResidualDb)) { $null } else { [math]::Round($_.ResidualDb, 1) } } }, Peak, Events)
        }
        catch { $run.AnalysisError = Protect-LabText $_.Exception.Message }
    }
    $isSound = $run.Completed -and $run.StoragePassed -and !$run.StreamError -and $run.Channels.Count -eq 2
    $run.IsDelivered = $isSound -and @($run.Channels | Where-Object { !$_.HasSignal -or $_.MatchedSeconds -lt $MinimumMatchedSeconds }).Count -eq 0
    $run.IsContinuous = $run.IsDelivered -and @($run.Channels | Where-Object { !$_.Continuous }).Count -eq 0
    [pscustomobject]$run
}

function Invoke-AudioRun {
    <# .SYNOPSIS
    Plays and records the test signal once and evaluates its files. Nothing is deleted. #>
    param([string]$Directory, [string]$Name, [string]$Arguments)
    $trace = Join-Path $Directory "$Name.csv"
    $output = Join-Path $Directory "$Name.stdout.txt"
    $errors = Join-Path $Directory "$Name.stderr.txt"
    $code = Start-AudioProbe "$Arguments --trace `"$trace`"" $output $errors
    $text = "$(Get-Content -LiteralPath $output -Raw)"
    $run = Read-AudioRun $Name $trace $code $text "$(Get-Content -LiteralPath $errors -Raw)"
    # The Probe prints the path of its trace, which can contain the user name.
    foreach ($file in $output, $errors) { [IO.File]::WriteAllText($file, (Protect-LabText ([IO.File]::ReadAllText($file)))) }
    $run
}

function Write-AudioRun {
    <# .SYNOPSIS
    Prints the essence of one run. #>
    param($Run)
    $state = if ($Run.IsContinuous) { 'signal complete' } elseif ($Run.IsDelivered) { 'signal with interruptions' } else { 'SIGNAL NOT CONFIRMED' }
    Write-Lab "  $($Run.Name): $state" $(if ($Run.IsContinuous) { 'Green' } else { 'Yellow' })
    Write-Lab "    Format: $($Run.CaptureFormat); frames $($Run.Frames), packets $($Run.Packets), exit code $($Run.ExitCode)"
    Write-Lab "    Windows counters: discontinuities $($Run.Discontinuities), position $($Run.PositionMismatches), timestamp $($Run.TimestampErrors); longest render pause $(Format-LabList $Run.LongestRenderPauseMs) ms"
    foreach ($c in $Run.Channels) { Write-Lab "    Channel $($c.Channel): matched $($c.MatchedSeconds) s, first at $($c.FirstMatchSeconds) s, jumps $($c.Jumps), lost blocks $($c.LostBlocks), gain $($c.GainDb) dB, residual $($c.ResidualDb) dB" }
    foreach ($text in $Run.Error, $Run.StreamError, $Run.AnalysisError) { if ($text) { Write-Lab "    ERROR: $text" 'Red' } }
}

function Get-AudioVerdict {
    <# .SYNOPSIS
    Applies the criteria that README.md defines for the experiments D and E.
    .DESCRIPTION
    Only the runs from CABLE Input to CABLE Output decide. The loopback run explains a failure, but it does not replace them. A difference of the certificates is
    reported and does not change the result, because Windows can change them by itself. Any other difference of the system does. #>
    param([object[]]$CableRuns, $Comparison, [string[]]$VolumeBefore, [string[]]$VolumeAfter, [string[]]$OpenAnswers, [bool]$IsAudible)
    $reviews = New-Object System.Collections.Generic.List[string]
    $changes = New-Object System.Collections.Generic.List[string]
    foreach ($change in $Comparison.Changes) { if ($change.Item -like 'Certificate*') { $reviews.Add((Format-LabChange $change)) } else { $changes.Add((Format-LabChange $change)) } }
    if (($VolumeBefore -join '|') -cne ($VolumeAfter -join '|')) { $changes.Add("Volume: $($VolumeBefore -join '; ') -> $($VolumeAfter -join '; ')") }
    if ($Comparison.WasRestarted -ne $false) { $changes.Add('Windows was restarted during the test, or this is unknown.') }
    $delivered = @($CableRuns | Where-Object { $_.IsDelivered }).Count
    $isComplete = $CableRuns.Count -eq $CableRunCount -and $Comparison.NotRead.Count -eq 0 -and @($OpenAnswers | Where-Object { $_ -ne 'OK' }).Count -eq 0
    # A refutation needs runs that worked as a measurement: the streams ran, were stored completely, and contain nothing of the signal although Windows let it pass.
    $empty = @($CableRuns | Where-Object { $_.Completed -and $_.Frames -gt 0 -and $_.StoragePassed -and !$_.StreamError -and !$_.AnalysisError -and @($_.Channels | Where-Object { $_.Matched -gt 0 }).Count -eq 0 }).Count
    $name = if ($changes.Count -gt 0) { 'Changed' }
        elseif (!$isComplete) { 'Inconclusive' }
        elseif ($delivered -eq $CableRunCount) { if (@($CableRuns | Where-Object { !$_.IsContinuous }).Count -eq 0) { 'Continuous' } else { 'Interrupted' } }
        elseif ($empty -eq $CableRunCount -and $IsAudible) { 'Refuted' }
        else { 'Inconclusive' }
    foreach ($run in $CableRuns) { if ($run.CaptureFormat -and $run.CaptureFormat -notlike "*$ExpectedFormat") { $reviews.Add("$($run.Name) has another format: $($run.CaptureFormat)") } }
    [pscustomobject][ordered]@{ Result = $name; Delivered = $delivered; Runs = $CableRuns.Count; Changes = $changes.ToArray(); Reviews = $reviews.ToArray() }
}
