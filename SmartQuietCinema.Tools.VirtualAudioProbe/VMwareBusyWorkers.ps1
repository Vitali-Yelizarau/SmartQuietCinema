#Requires -Version 5.1

function Start-BusyVcpu {
    <# .SYNOPSIS
    Starts one hidden spinning Windows PowerShell process per logical processor, each pinned to its processor at Idle priority.
    .DESCRIPTION
    The caller owns the list before setup, including workers started before an affinity or priority assignment fails.
    Affinity masks use bit i for processor i in the first group of up to 64 logical processors.
    #>
    param([int]$ProcessorCount, [Collections.IList]$Spinners)

    $shell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    for ($processor = 0; $processor -lt [Math]::Min($ProcessorCount, 64); $processor++) {
        $process = Start-Process -FilePath $shell -ArgumentList '-NoProfile -NonInteractive -Command "while ($true) { }"' -WindowStyle Hidden -PassThru
        [void]$Spinners.Add($process)
        $process.PriorityClass = [Diagnostics.ProcessPriorityClass]::Idle
        $process.ProcessorAffinity = [IntPtr]([long]1 -shl $processor)
    }
}

function Stop-BusyVcpu {
    <# .SYNOPSIS
    Records cumulative worker CPU time, attempts to reap every owned worker, and rejects cleanup failures.
    #>
    param([Collections.IList]$Spinners)

    $exitTimeoutMs = 5000
    $errors = [Collections.Generic.List[string]]::new()
    foreach ($process in $Spinners) {
        try {
            $process.Refresh()
            $alive = !$process.HasExited
            $affinity = if ($alive) { $process.ProcessorAffinity } else { 0 }
            $priority = if ($alive) { [string]$process.PriorityClass } else { '' }
            [pscustomobject]@{ Id = $process.Id; Affinity = ('0x{0:X}' -f [long]$affinity); Priority = $priority; AliveAtEnd = $alive; CpuSeconds = [Math]::Round($process.TotalProcessorTime.TotalSeconds, 3) }
        } catch { $errors.Add("Worker accounting failed: $_") }
        try {
            if (!$process.HasExited) {
                $process.Kill()
                if (!$process.WaitForExit($exitTimeoutMs)) { throw "Worker $($process.Id) did not exit within $exitTimeoutMs ms." }
            }
        } catch { $errors.Add("Worker cleanup failed: $_") }
        finally { $process.Dispose() }
    }
    if ($errors.Count) { throw ($errors -join ' ') }
}
