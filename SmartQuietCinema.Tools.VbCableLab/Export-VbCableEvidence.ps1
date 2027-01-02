#Requires -Version 5.1
<#
.SYNOPSIS
Packs the collected evidence and copies it to the physical computer. Run it before every return to a snapshot, because the snapshot deletes the evidence in the guest.
.PARAMETER Share
The writable VMware shared folder for the evidence of this package. A folder of another package is refused.
#>
[CmdletBinding()]
param([string]$Share = '\\vmware-host\Shared Folders\VbEvidenceV2')

. (Join-Path $PSScriptRoot 'VbCableLab.ps1')
try {
    [void](Assert-VMwareGuest)
    $result = Export-LabEvidence $Share
    Write-Host "Archive: $($result.Name)"
    Write-Host "SHA-256: $($result.Sha256)"
    Write-Host 'OK: the evidence is on the physical computer.' -ForegroundColor Green
    exit 0
}
catch { Write-Host "STOPPED: $($_.Exception.Message) The evidence is still in $EvidenceRoot." -ForegroundColor Red; exit 2 }
