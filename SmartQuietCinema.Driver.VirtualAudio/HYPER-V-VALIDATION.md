# Offline VM validation of the experimental virtual audio driver

## Validation status

| Status | Evidence or requirement |
| --- | --- |
| Confirmed on the build host | Debug x64 build, INF validation, and unsigned catalog generation for the actual package. SysVAD v7 (`Prepared-v7.txt`) is prepared from the pinned revision. User-mode mocks cover adapter ownership and shutdown. |
| Prepared for the guest | Package signing and trust checks, checkpoint and dump collection, and the five guest tests below. |
| Confirmed in the Windows 11 x64 VMware guest | The test-signed driver installed as `oem8.inf`. `SmartQuietCinemaVirtualAudio` was Running and the PnP devnode was OK with problem code 0. The corrected user-mode probe identified the experimental endpoint with exit 0. Loopback captured both simultaneous stereo markers at both source rates. All three default playback roles were unchanged. |
| Latest VMware PCM evidence | The four-condition experiment completed all sixteen trials. Off, Audio, CPU and Combined recorded 111, 3, 1 and 2 discontinuities respectively. The first Off trial accounted for 101. Carryover and driver attribution remain unresolved. Real PnP teardown and Driver Verifier remain pending. |
| Latest v7 condition evidence | The BusyVcpu archive contains eight experimental and eight control passes with zero discontinuities. The TimerPeriod archive contains 487 discontinuities in four 48 kHz cases. Installed image identity and the condition measurements are absent from the archives. See [guest condition experiments](#v7-guest-condition-experiments). |
| Latest route validation | December 27, 2026, commit `3fff1ff`, BusyVcpu active, 3000 ms HDA warm-up: first complete official **PASS**. It is one laboratory run under artificial CPU load, not production readiness; see [the result](#route-validation-result-december-27-2026). The December 9 run without warm-up failed. |
| MAUI application acceptance | December 28, 2026, package `sqc-maui-v2-20261227`: accepted by the project owner through subjective listening, with and without BusyVcpu. It is not an instrumented transport result; see [the record](#maui-application-manual-acceptance-december-28-2026). |
| Default output eligibility | December 28, 2026, package v7.1 with the unchanged v7 SYS: accepted in the VMware guest. Console and Multimedia can use the virtual endpoint, Communications stays on HDA, and the original routing can be restored; see [the v7.1 record](#v71-configuration-revision-default-output-eligibility). |
| Automatic Windows routing | December 28, 2026, package `sqc-maui-v3-20261228` on driver v7.1, without BusyVcpu: accepted by the project owner. Switching, restoration, recovery after a forced termination and the ownership between two instances worked. It is a manual acceptance, not an instrumented transport result; see [the record](#automatic-windows-routing-manual-acceptance-december-28-2026). |
| Correction intensity | December 29, 2026, package `sqc-maui-v4-20261229` on driver v7.1, without BusyVcpu: accepted by the project owner through subjective listening, with the DSP parameters unchanged. Intermittent guest crackling is unexplained and acceptance on a physical computer is pending; see [the record](#correction-intensity-manual-acceptance-december-29-2026). |
| Known limitations | The driver exposes an experimental render-only endpoint. The probe measures recognizable stereo content and transport integrity. Bit-exact output is outside that probe's checks. |
| Installation blockers | A package accepted by the guest, verified signatures and hashes, a recoverable isolated guest, and explicit authorization for that guest's installation. An unsigned package is for offline review. |

Keep installation and security-policy changes in the designated lab. VMware Workstation Pro and Hyper-V have separate transfer instructions. The Windows guest checks are shared.

## Build the offline laboratory bundle

From the repository root, use Windows PowerShell 5.1 and WDK-enabled MSBuild. Obtain the local pinned SysVAD checkout as described in the [driver README](README.md#prepare-and-build). The host needs the .NET SDK, the Windows MAUI workload for the optional app, and access to NuGet runtime packs through a cache or feed. The guest is offline.

```powershell
$bundleScript = '.\SmartQuietCinema.Driver.VirtualAudio\New-HyperVTestBundle.ps1'
$output = Join-Path $env:TEMP ('sqc-lab-' + [guid]::NewGuid().ToString('N'))
powershell.exe -NoProfile -ExecutionPolicy Bypass -File $bundleScript -SourceCheckout $upstream -OutputDirectory $output -UnsignedReview
```

Pass `-MSBuildPath` for an explicit WDK-enabled executable or `-KitRoot` for a custom Windows Kits root. Choose a new output directory under an existing, short parent path to stay within Windows PowerShell 5.1 and WDK path limits. The script delegates the fresh SysVAD v7 Debug x64 build, InfVerif, catalog generation and optional signing to `New-HyperVDriverPackage.ps1`. It verifies the native manifest, runs the published probe, reopens the ZIP and checks each member's relative path, length and SHA-256. StampInf assigns a build-specific `DriverVer`, so separate builds can have different hashes.

| ZIP location | Contents |
| --- | --- |
| `Driver/` | Exact INF, SYS and CAT for `ROOT\SmartQuietCinemaVirtualAudio`. |
| `Certificate/` | Selected public X.509 CER in signed mode. |
| `Tools/VirtualAudioProbe/` | Self-contained x64 probe and both production PCM sources. |
| `Application/` | Optional unpackaged MAUI and its app-local dependencies. |
| `AudioTestBench/` | Optional self-contained Offline Audio Test Bench. |
| `Scripts/` | Payload verification, CLI smoke test and read-only guest evidence collection. |
| `Documentation/` | This runbook, driver README, analysis notes and SysVAD license. |
| `manifest.json` | Git provenance, component status, native manifest, and hashes of all payload files. |

Keep the ZIP SHA-256 sidecar, `build.log`, `msbuild.log`, `driver-manifest.json` and the `Symbols/` PDB on the host. The native manifest records SYS and PDB hashes. WinDbg matches the PDB by identifier and age, and the SYS records the PDB filename. The archive has no user A/B samples, debug tools, or private keys.

**Stage A - Driver Laboratory.** The manifest records whether the checkout was clean and which signature checks were performed. An unsigned review bundle is `NotSigned` and `NotInstallable`. A signed build verified by the host reports `RequiresGuestPrerequisites`. A VMware transfer signed on the host for verification in the guest reports `SignedPendingGuestVerification` and `NotInstallableUntilGuestVerification`. All signed bundles require the guest checks and manual lab prerequisites before installation.

**Stage B - Application Laboratory.** A failed app or Test Bench publication leaves Stage A available. The log records the reason and the manifest identifies omitted components. Use `-SkipApplication` when the build host lacks the MAUI Windows workload. A packaged MSIX needs registration, signature trust and any external dependencies staged offline. The bundle uses the app's existing unpackaged configuration with `WindowsAppSDKSelfContained=true`, app-local .NET for `win-x64`, and the Visual Studio x64 CRT from REDIST. If discovery fails, supply the licensed `x64\Microsoft.VC*.CRT` directory via `-VCRuntimeDirectory`. Launch on a clean guest remains **Not yet validated**. The app does not demonstrate a Virtual Audio → Loopback → DSP → Physical Output route. [MAUI Windows publishing](https://learn.microsoft.com/en-us/dotnet/maui/windows/deployment/publish-unpackaged-cli?view=net-maui-10.0) · [Windows App SDK self-contained deployment](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps) · [Visual C++ REDIST](https://learn.microsoft.com/en-us/cpp/windows/redistributing-visual-cpp-files)

### Build with an existing test certificate

Use a clean Git checkout, an existing Code Signing identity in `CurrentUser\My` or `LocalMachine\My`, and the matching public CER. Keep any private key on the signer. Prefer an existing non-exportable laboratory key.

```powershell
$thumbprint = Read-Host 'Approved signer thumbprint (40 hexadecimal characters)'
$publicCerPath = Read-Host 'Existing corresponding public CER path'
$signed = Join-Path $env:TEMP ('sqc-signed-' + [guid]::NewGuid().ToString('N'))
powershell.exe -NoProfile -ExecutionPolicy Bypass -File $bundleScript -SourceCheckout $upstream -OutputDirectory $signed -CertificateThumbprint $thumbprint -PublicCertificatePath $publicCerPath
```

Add `-CertificateStore LocalMachine` if needed. The driver packager signs SYS, generates a new CAT from the final INF and signed SYS, and signs CAT. By default it requires successful host Authenticode and SignTool verification of both signatures and both catalog members. Repeat the checks in the guest. [Test-signing driver packages](https://learn.microsoft.com/en-us/windows-hardware/drivers/install/test-signing-driver-packages)

For VMware Workstation Pro, run the same command with `-VMware` to publish `SmartQuietCinema-VMware-Test-Signed.zip`. With `-UnsignedReview -VMware`, the output is `SmartQuietCinema-VMware-Test-Unsigned.zip`.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File $bundleScript -SourceCheckout $upstream -OutputDirectory $signed -CertificateThumbprint $thumbprint -PublicCertificatePath $publicCerPath -VMware
```

### Sign on the host and verify trust in VMware

A self-signed certificate in `CurrentUser\My` can sign files while Windows reports an untrusted root during Authenticode verification. With `-VMware -DeferTrustToGuest`, the host requires successful SYS and CAT signing, checks the observed signer against the supplied certificate thumbprint, and verifies the native and ZIP hashes and clean Git provenance. Authenticode observations on the host do not establish trusted signatures or catalog membership in this mode. The guest must run both checks on the final files. No host trust-store change is required. [Verifying the test signature](https://learn.microsoft.com/en-us/windows-hardware/drivers/install/verifying-the-test-signature)

```powershell
$transfer = Read-Host 'Unused host output directory under a short existing parent'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File $bundleScript -SourceCheckout $upstream -OutputDirectory $transfer -CertificateThumbprint $thumbprint -PublicCertificatePath $publicCerPath -VMware -DeferTrustToGuest
if ($LASTEXITCODE -ne 0) { throw 'The signed transfer build failed.' }
```

Transfer `SmartQuietCinema-VMware-Test-GuestVerification.zip` and its `.sha256` sidecar. Deliver the ZIP SHA-256 and signer thumbprint through an independent handoff. The archive remains labeled pending after guest verification. Keep the guest result with the tested archive hash. If a new signer is needed for a separate approved run, create a non-exportable key in the signing user's personal store and export only the public CER to an unused path. [Creating a test certificate](https://learn.microsoft.com/en-us/powershell/module/pki/new-selfsignedcertificate)

### External guest tools

Use the official Microsoft WDK and SDK under the lab's license. For the verified host tool layout, select the Windows 11 26H2 kit row, release `28000.3231`, and use the official EWDK ISO or the matching SDK and WDK installers. Kit directories use `10.0.28000.0`. The x64 executables were verified at the following paths relative to the Windows Kits 10 root.

| Tool | Kit | Relative path |
| --- | --- | --- |
| `DevGen.exe` | WDK (available from Windows 11 version 22H2 WDK onward) | `Tools\10.0.28000.0\x64\devgen.exe` |
| `SignTool.exe` | Windows SDK | `bin\10.0.28000.0\x64\signtool.exe` |

Obtain the official EWDK image on a connected machine and attach it to the offline guest as CD/DVD media for authorized lab use. EWDK includes the SDK, WDK and build tools. Microsoft lists .NET Framework 4.7.2 as the minimum for its build environment. Find the executables under the mounted image's Windows Kits tree; the ISO layout was not inspected for this run. Verify both binaries have valid Microsoft Authenticode signatures before use. Keep DevGen with the official kit because Microsoft prohibits redistribution. The bundle leaves both kit tools external. Windows supplies PnPUtil. The probe, Test Bench and optional MAUI publish carry their own .NET runtime. [DevGen terms and usage](https://learn.microsoft.com/en-us/windows-hardware/drivers/devtest/devgen-command-syntax) · [Exact kit release and EWDK download](https://learn.microsoft.com/en-us/windows-hardware/drivers/other-wdk-downloads) · [EWDK prerequisites](https://learn.microsoft.com/en-us/windows-hardware/drivers/download-the-wdk)

The operator successfully ran `DevGen.exe` and `SignTool.exe` in the offline VMware guest directly from authorized read-only VMware shares pointing to the corresponding installed WDK and SDK x64 directories. Those existing shares can be used as the tool paths for this run. The guest verification script still checks the Microsoft signatures. Keep those tools outside the transfer archives.

### Offline transfer and integrity checks

**VMware Workstation Pro.** Place only the ZIP and sidecar in the existing approved VMware shared folder. From the designated offline guest, use the VMware Tools shared-folder path `\\vmware-host\Shared Folders\<share-name>` and copy to guest-local storage. Use a new destination directory and keep the existing unsigned extraction. The archive transfer needs no custom ISO. [VMware Tools shared folders](https://knowledge.broadcom.com/external/article/415374/customizing-vmware-tools-for-automated-w.html)

```powershell
$share = Join-Path '\\vmware-host\Shared Folders' (Read-Host 'Existing VMware share name')
$copyTo = Join-Path 'C:\Test' ('SmartQuietCinema-VMware-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $copyTo -ErrorAction Stop
$zipName = 'SmartQuietCinema-VMware-Test-GuestVerification.zip'
Copy-Item -LiteralPath (Join-Path $share $zipName), (Join-Path $share "$zipName.sha256") -Destination $copyTo -ErrorAction Stop
$zip = Join-Path $copyTo $zipName
```

**Hyper-V only.** For the existing Generation 2 workflow, use basic VMConnect. If approved for that guest, enable Hyper-V Guest Service Interface and check `vmicguestinterface` in Windows. Transfer the ZIP and checksum over the integration channel.

```powershell
$vmId = [guid](Read-Host 'Recorded isolated VM ID')
$vm = Get-VM -Id $vmId -ErrorAction Stop
if ($vm.Generation -ne 2 -or @(Get-VMNetworkAdapter -VM $vm).Count) { throw 'Check the offline Generation 2 guest.' }
Get-VMIntegrationService -VM $vm
$zip = Join-Path $output 'SmartQuietCinema-HyperV-Test.zip'
Copy-VMFile -VM $vm -SourcePath $zip -DestinationPath 'C:\Lab\SmartQuietCinema-HyperV-Test.zip' -FileSource Host -CreateFullPath
Copy-VMFile -VM $vm -SourcePath "$zip.sha256" -DestinationPath 'C:\Lab\SmartQuietCinema-HyperV-Test.zip.sha256' -FileSource Host -CreateFullPath
```

In the guest, compare SHA-256 before extracting to a new directory. Compare the sidecar value with the independent handoff record as well.

```powershell
$zip = Read-Host 'Full path of the copied ZIP in the guest'
$expected = Read-Host 'ZIP SHA-256 received independently from the signer'
$sidecar = (Get-Content -LiteralPath "$zip.sha256" -Raw).Trim().Split(' ')[0]
if ($expected -notmatch '\A[0-9A-Fa-f]{64}\z' -or $expected -ne $sidecar -or (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $expected) { throw 'ZIP hash mismatch.' }
$package = Join-Path (Split-Path -Path $zip -Parent) ([IO.Path]::GetFileNameWithoutExtension($zip))
if (Test-Path -LiteralPath $package) { throw 'Choose an unused extraction path.' }
Expand-Archive -LiteralPath $zip -DestinationPath $package -ErrorAction Stop
$verify = Join-Path $package 'Scripts\Test-HyperVTestBundle.ps1'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File $verify -PayloadOnly
if ($LASTEXITCODE -ne 0) { throw 'The offline payload check failed.' }
```

The CLI smoke test exercises the production PCM generators and analyzer without opening live streams. [Copy-VMFile](https://learn.microsoft.com/en-us/powershell/module/hyper-v/copy-vmfile) · [Guest Service Interface](https://learn.microsoft.com/en-us/windows-server/virtualization/hyper-v/manage/manage-hyper-v-integration-services)

## Prepare the designated VM

All settings and PnP actions below are manual steps for a later authorized lab session. Use a disposable Windows 11 x64 guest on a serviced build at or above 22621. For VMware Workstation Pro, verify the saved VM name and clean snapshot in Snapshot Manager and use the Workstation console. Provide ample disk space for symbols and dumps. Keep guest internet access disabled. Any debugger or HLK network requires another authorized lab pass.

For Hyper-V only, use the recorded VM ID to confirm the target and read its firmware configuration.

```powershell
$vmId = [guid](Read-Host 'Recorded VM ID of the isolated SmartQuietCinema guest')
$vm = Get-VM -Id $vmId -ErrorAction Stop
$vm | Select-Object Name, Id, Generation, State
Get-VMFirmware -VM $vm | Select-Object SecureBoot, SecureBootTemplate
```

Take a clean powered-off checkpoint before policy changes. Keep a backup or export separate from checkpoints, and preserve the guest's BitLocker recovery key if encryption is enabled. Set **Kernel memory dump** in the guest's **System Properties → Advanced → Startup and Recovery**. Keep a system-managed pagefile on the guest boot volume, enough free disk space and the default `%SystemRoot%\MEMORY.DMP` destination. Clear **Automatically restart** if the console will be monitored. Verify the settings without intentionally crashing the VM. [Hyper-V checkpoints](https://learn.microsoft.com/en-us/windows-server/virtualization/hyper-v/checkpoints) · [Windows crash dump settings](https://learn.microsoft.com/en-us/troubleshoot/windows-client/performance/configure-system-failure-and-recovery-options)

From an elevated **guest** PowerShell, record the build, architecture, Secure Boot state, BCD entry, VBS and Memory Integrity, and audio service readiness.

```powershell
Get-CimInstance Win32_OperatingSystem | Select-Object Caption, OSArchitecture, BuildNumber
Confirm-SecureBootUEFI
bcdedit.exe /enum '{current}'
Get-CimInstance -Namespace root\Microsoft\Windows\DeviceGuard -ClassName Win32_DeviceGuard | Select-Object VirtualizationBasedSecurityStatus, SecurityServicesConfigured, SecurityServicesRunning
Get-Service AudioEndpointBuilder, Audiosrv
Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\CrashControl' | Select-Object CrashDumpEnabled, DumpFile, AutoReboot
```

Value `2` in `SecurityServicesRunning` indicates Memory Integrity is running. Verify both audio services are running before endpoint tests. Record any service or policy failure and resolve it separately inside the guest before proceeding. [VBS and Memory Integrity state](https://learn.microsoft.com/en-us/windows/security/hardware-security/enable-virtualization-based-protection-of-code-integrity)

### Guest test signing

- Microsoft preproduction signing uses a separately provisioned guest and validation process with Secure Boot enabled. The driver laboratory steps below describe the self-signed test package produced by this repository's tool. Any external signing process requires a manifest for its final files.
- For a self-signed test package, use a clean snapshot and verify the guest recovery key first. The operator configures the designated guest's Secure Boot and Test Signing Mode. In Workstation, UEFI settings are under **VM → Settings → Options → Advanced** when the selected VM is powered off. In Hyper-V Manager, the corresponding option is under that guest's **Settings → Security**. Verify the setting inside the booted guest. [VMware UEFI settings](https://knowledge.broadcom.com/external/article?legacyId=86207)
- In the guest, verify the public self-signed certificate's thumbprint against the package manifest and a value obtained through the authorized signing handoff. Import that same public certificate into the guest's Local Computer **Trusted Root Certification Authorities** and **Trusted Publishers**. For a lab CA chain, trust the approved CA root and use the selected publisher certificate for Trusted Publishers. Keep the signing private key outside the guest.

The following commands apply only to the already approved **guest** with the selected public **self-signed** certificate. Run each change manually, then recheck the certificate stores and current boot entry after reboot.

```powershell
$expectedSigner = Read-Host 'Signer thumbprint received independently from the signer'
$publicCert = Join-Path $package 'Certificate\SmartQuietCinema-Lab.cer'
$manifest = Get-Content -LiteralPath (Join-Path $package 'manifest.json') -Raw | ConvertFrom-Json
$identity = [Security.Cryptography.X509Certificates.X509Certificate2]::new($publicCert)
try { if ($expectedSigner -notmatch '\A[0-9A-Fa-f]{40}\z' -or $identity.HasPrivateKey -or $identity.Thumbprint -ne $expectedSigner -or $manifest.driver.certificateThumbprint -ne $expectedSigner) { throw 'Unexpected public certificate.' } } finally { $identity.Dispose() }
Import-Certificate -FilePath $publicCert -CertStoreLocation Cert:\LocalMachine\Root -ErrorAction Stop
Import-Certificate -FilePath $publicCert -CertStoreLocation Cert:\LocalMachine\TrustedPublisher -ErrorAction Stop
```

The first VMware guest did not initially expose `LocalMachine\TrustedPublisher`. The operator successfully installed the same pinned public certificate using the following command in the elevated **guest** session. Use it when that store is missing during guest setup. The existing VMware run has already completed this step. [Certutil store commands](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/certutil)

```powershell
certutil.exe -f -addstore TrustedPublisher $publicCert
if ($LASTEXITCODE -ne 0) { throw 'Guest TrustedPublisher import failed.' }
```

After any separately authorized boot-policy adjustment and guest restart, confirm the current boot entry shows `testsigning Yes`. If the boot option is protected or the guest rejects the embedded signature with Memory Integrity active, stop and record the guest policy and Code Integrity events. Take a second checkpoint after guest policy and dump setup, before installing the package. [Loading test-signed code](https://learn.microsoft.com/en-us/windows-hardware/drivers/install/the-testsigning-boot-configuration-option) · [Test certificate installation](https://learn.microsoft.com/en-us/windows-hardware/drivers/install/installing-a-test-certificate-on-a-test-computer) · [Preproduction signing](https://learn.microsoft.com/en-us/windows-hardware/drivers/install/preproduction-driver-signing-and-install)

## Test 1 - Driver load

In the designated guest, record playback defaults using the bundled probe. Compare the public certificate thumbprint with the independent handoff record. After the approved guest trust procedure, run the prerequisites check before creating the devnode.

```powershell
$driver = Join-Path $package 'Driver'
$inf = Join-Path $driver 'SmartQuietCinemaVirtualAudio.inf'
$sys = Join-Path $driver 'SmartQuietCinemaVirtualAudio.sys'
$cat = Join-Path $driver 'SmartQuietCinemaVirtualAudio.cat'
$probe = Join-Path $package 'Tools\VirtualAudioProbe\SmartQuietCinema.Tools.VirtualAudioProbe.exe'
& $probe defaults
$devgen = Read-Host 'Full path to x64 DevGen.exe in the approved guest kit'
$signtool = Read-Host 'Full path to x64 SignTool.exe in the approved guest kit'
& $signtool verify /pa /v $sys; if ($LASTEXITCODE -ne 0) { throw 'SYS signature verification failed.' }
& $signtool verify /pa /v $cat; if ($LASTEXITCODE -ne 0) { throw 'CAT signature verification failed.' }
& $signtool verify /pa /v /c $cat $inf; if ($LASTEXITCODE -ne 0) { throw 'INF catalog membership verification failed.' }
& $signtool verify /pa /v /c $cat $sys; if ($LASTEXITCODE -ne 0) { throw 'SYS catalog membership verification failed.' }
powershell.exe -NoProfile -ExecutionPolicy Bypass -File $verify -RequireDriverLab -DevGenPath $devgen -SignToolPath $signtool -ExpectedSignerThumbprint $expectedSigner -TransferArchivePath $zip -ExpectedTransferSha256 $expected
if ($LASTEXITCODE -ne 0) { throw 'Stage A guest checks failed.' }
```

The combined gate repeats the four SignTool checks. It also requires valid Authenticode and the pinned signer on both files, the matching public CER, the manifest and file hashes, Microsoft-signed guest tools, a supported OS, running audio services and a passing probe smoke test. For transfers awaiting guest verification it requires the guest-local ZIP and independent SHA-256, and checks that the extracted manifest matches the verified ZIP. A nonzero SignTool exit code, including a warning, blocks success. `-PayloadOnly` checks the transfer payload and smoke test but cannot establish installation readiness. Preserve the guest verification report outside the extraction and rerun the gate before any installation if the extracted files change. Authenticode `/pa` does not prove that kernel Code Integrity will allow the driver to load. Confirm test signing, guest recovery and authorization separately. [SignTool verification](https://learn.microsoft.com/en-us/windows/win32/seccrypto/signtool)

Check for existing devices and prior package versions before creating a devnode.

```powershell
$hwid = 'ROOT\SmartQuietCinemaVirtualAudio'
pnputil.exe /enum-devices /deviceid $hwid
pnputil.exe /enum-drivers
```

If an existing or disconnected instance matches, record it and resolve that prior attempt before proceeding. Also check for an older published SmartQuietCinema package. Creating the devnode could immediately bind a matching driver already in the store. Use the scoped cleanup procedure for an older package before creating a fresh device. PnPUtil stages a driver and binds matching devices already enumerated by PnP. Use DevGen to create this persistent ROOT devnode. Use the actual instance ID printed by DevGen and check its hardware IDs before installing.

```powershell
& $devgen /add /bus ROOT /hardwareid $hwid
if ($LASTEXITCODE -ne 0) { throw 'DevGen did not create the test devnode.' }
$instanceId = Read-Host 'Exact instance ID reported by DevGen'
$deviceHardwareIds = (Get-PnpDeviceProperty -InstanceId $instanceId -KeyName 'DEVPKEY_Device_HardwareIds' -ErrorAction Stop).Data
if ($hwid -notin $deviceHardwareIds) { throw 'The selected devnode is not the experimental adapter.' }
pnputil.exe /add-driver $inf /install
if ($LASTEXITCODE -ne 0) { throw 'PnPUtil reported a package or binding failure.' }
```

Record the exact published `oem*.inf` from PnPUtil. Confirm that Windows bound that package and the experimental service to the same instance. Check the problem code and service state. Preserve new Code Integrity, Kernel-PnP, and Service Control Manager errors from the run, and inspect `%SystemRoot%\INF\setupapi.dev.log` for the exact instance. Successful installation requires the expected binding and started devnode with no problem code.

```powershell
pnputil.exe /enum-devices /instanceid $instanceId /drivers
Get-PnpDevice -InstanceId $instanceId
Get-PnpDeviceProperty -InstanceId $instanceId -KeyName 'DEVPKEY_Device_DriverInfPath','DEVPKEY_Device_ProblemCode','DEVPKEY_Device_Service'
sc.exe query SmartQuietCinemaVirtualAudio
```

If creation succeeds and binding fails, keep the instance ID for precise cleanup. Stop the trial if there is an unexpected default-endpoint change, wrong binding, problem code, or security-policy error. [DevGen ROOT device syntax](https://learn.microsoft.com/en-us/windows-hardware/drivers/devtest/devgen-command-syntax) · [PnPUtil command syntax](https://learn.microsoft.com/en-us/windows-hardware/drivers/devtest/pnputil-command-syntax) · [SetupAPI device logs](https://learn.microsoft.com/en-us/windows-hardware/drivers/install/setupapi-device-installation-log-entries)

## Continue the existing VMware run with the probe update

### Independent native PCM diagnostics

#### Native evidence, WAV correlation, and WPR observer effect

`PcmNativeEvidence-20261124-231453-4d055429b7b44127aebf0d1f93e607e1.zip` has SHA-256 `106EE17BA62D51A14ADB97846B9E65FED10C63D19E70371E523B409E4A0303C5`. The independent analysis read 40 cases, 13,790 packet rows, 11,666 nonempty packets, 2,124 empty reads, and 56 stereo IEEE float32 WAVs. All 12 experimental marker cases failed transport. The four independent native marker runs returned 94 and 90 position mismatches at 44,100 Hz and 101 and 101 at 48,000 Hz. All 13,743 next-packet queries, 6,872 acquisitions, and 6,872 releases in the 24 native cases returned `S_OK`. All 20 control cases passed. Native WASAPI reproduces the symptom without NAudio capture interop.

An independent offline analysis used the original exported left and right source WAVs, a 32-tap windowed-sinc polyphase conversion for 44.1 kHz references, and separate initial alignment per channel. It derived the starting alignment from early captured PCM blocks, then predicted each subsequent source offset from accumulated captured frames, independent of device position. With a one-frame search tolerance around the prediction, 412 of the 414 position mismatches in untraced experimental sequence runs matched the consecutive source block above 0.98 normalized correlation in both channels. The smallest confirmed correlation was above 0.99999999. Two near-stop mismatches were unresolved because the left channel correlation fell below threshold. This is evidence of consecutive content at the confirmed blocks. It does not establish correct playback speed or resolve the final two blocks.

| Experimental sequence | Position mismatches / consecutive PCM without ETW | Post-start flags without / with WPR | Captured PCM duration without / with WPR (s) |
| --- | ---: | ---: | ---: |
| 48,000 Hz r1 | 105 / 105 | 105 / 2 | 3.31 / 2.51 |
| 48,000 Hz r2 | 105 / 104 | 105 / 0 | 3.29 / 2.50 |
| 44,100 Hz r1 | 109 / 109 | 110 / 1 | 3.27 / 2.51 |
| 44,100 Hz r2 | 95 / 94 | 95 / 0 | 3.29 / 2.52 |

Combined Audio and CPU WPR tracing coincided with a 99.28% decrease in the post-start flag count and two passing experimental sequence transport cases. First-to-last callback elapsed time stayed near 2.5 seconds. The four untraced experimental median callback intervals ranged from 2.810 to 4.475 ms, with medians of 15.182 to 15.465 ms before repeated positions and 0.516 to 1.686 ms before ordinary advances. Under WPR the overall medians were 9.954 to 10.060 ms. Both render voices requested an initial 200 ms fill in every experimental sequence case. After removing that fill, provider reads supplied 3.251-3.300 seconds of source samples without WPR and 2.500-2.521 seconds with WPR, an increase of approximately 29-32% without tracing. The traced `IAudioRenderClient::ReleaseBuffer` totals match the provider counts for both streams in all eight traced cases, confirming submission to WASAPI. Source generation, submission, engine processing, loopback delivery, and final presentation are distinct measurements. The ETL pair contains no untraced baseline for engine events or scheduling. WPR changes the observed workload and is not a production remedy.

Host `xperf` opened both ETLs (38.923 s experimental and 38.245 s control) and reported zero lost events and buffers. All eight traced capture windows are covered. All 2,095 probe packet records matched the Microsoft Audio Client Streaming `GetBuffer` events for the capture PID and TID in order, including frame count, position, QPC, flags, and HRESULT. `DeviceGraph` reports a 100,000-unit period (10 ms) for both render endpoint IDs. In the experimental ETL, the two position repeats occurred 0.155 and 0.278 ms after `BASE_OUTPUT_UNEXPECTED_BUFFER_COMPLETED` at the Kernel Streaming Endpoint. Each was also preceded by `RTREN_OUTPUT_IO_DEVICE_ERROR` within 1.737 ms. The third post-start flag occurred at initial playback and had no position mismatch. The control ETL also contains `BASE_OUTPUT_UNEXPECTED_BUFFER_COMPLETED` despite passing transport. These events locate an association in the audio path and do not identify which component supplied an incorrect position.

The ETLs contain context switches, ready-thread, DPC, ISR, and timer-DPC events. The traced experimental capture threads had per-case median ready-to-next-switch intervals of 25-33 microseconds. The render thread medians were 56-75 microseconds. One passing experimental case still had a capture ready-to-switch interval of 13.297 ms and a 19.270 ms `vm3dmp.sys` timer DPC elsewhere in its playback window. The observed KSE errors cannot be explained solely by the longest DPC or scheduler delay. The ETLs include the loaded PortCls and experimental driver images, but no decoded per-notification callback, WaveRT packet count, `SetWritePacket` status, or timer-resolution event that establishes the cause. Application and ETW clock anchoring has a per-case offset, so the sub-millisecond glitch intervals above use matching ETW events on the same ETL clock. [Windows Performance Toolkit](https://learn.microsoft.com/en-us/windows-hardware/test/wpt/windows-performance-toolkit-technical-reference)

#### Exact 32-bit signature and WaveRT review

Six experimental discontinuities have `current_position - previous_position - 480 = 2,061,584,301,120` frames. The actual start-to-start position advance is therefore `(2^32 - 1) × 480`. The QPC increment is `(2^32 - 1) × 100,000` in 100 ns units, with residuals of −16 to +3,905 units. The callback intervals for these transitions were only 15.200-16.987 ms. The anomalous base is retained by subsequent packets, and the two events in `experimental-44100-ordered-r2` accumulate. The affected cases are both 44.1 kHz recorder trials, 44.1 kHz ordered r2 twice, 48 kHz ordered r2, and the untraced 44.1 kHz native sequence r1. The native sequence occurrence has successful HRESULTs and matching consecutive PCM. The numerical signature is consistent with a one-packet backward delta interpreted as an unsigned 32-bit packet advance before converting to frame and time units. The six events occurred outside the available ETLs, so the expression and component that performed that interpretation are not observed.

In the adapted `EndpointsCommon/minwavertstream.cpp`, `GetPacketCount` returns the low 32 bits of `m_llPacketCounter` at line 1134. `SetWritePacket` assigns the modulo difference to a signed `LONG` at line 1036 and uses its sign for late or overrun status. Neither render path contains the paired unsigned multiplication above. `GetReadPacket` has unsigned dropped-packet arithmetic and a timestamp extrapolation, but it belongs to the WaveRT input path, while the tested endpoint is render-only and the loopback is provided by the audio engine. `UpdatePosition` does narrow elapsed 100 ns units at line 1432 before converting to milliseconds, a separate 429.497-second wrap domain, and does not directly generate the observed paired jump. Presentation frames and QPC are returned by `GetPresentationPosition` and `GetPositions` in `MiniportStreamAudioEngineNode.cpp` from a locked snapshot. The pinned original shares the relevant arithmetic. [WaveRT packet count contract](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/ksproperty-rtaudio-packetcount) · [WaveRT presentation position](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/portcls/nf-portcls-iminiportwavertoutputstream-getoutputstreampresentationposition)

`TimerNotifyRT` in the adapted file, lines 1794-1814, can advance simulated byte position across several packet boundaries while incrementing the completed-packet counter only once and carrying the other elapsed intervals forward. This is a source-level count/position discrepancy for a multi-interval late callback. The high-resolution 1 ms timer in the original and adapted versions does not guarantee timely callbacks under guest scheduling. No existing trace measures simultaneous driver position, packet count, and write status during an affected run. Before changing the driver, correlate these values or reproduce the discrepancy under controlled lateness. If the contract violation is confirmed in that path, the minimal correction to evaluate would derive the completed count from full transferred packet boundaries under the position lock, preserving pause, stop, EOS, and `SetWritePacket` behavior. Validate sub-interval, single-interval, multi-interval and near-32-bit-rollover cases and then repeat the same guest workloads against the existing driver. A driver change requires separate approval.

#### Counterbalanced WPR evidence and next experiment

`PcmWprComparison-20261124-235439.zip` has SHA-256 `694EFFEB359209E6D88AB34FA5ADF85D7E49448BAD1C32F9648D73A96DF6AF65`. Independent reconstruction of the twelve native cases reproduced the counts below. Both source rates used a 48 kHz stereo capture stream and 480-frame packets. WPR produced the same effect in both execution orders. All three playback roles were unchanged in every run.

| WPR condition | PCM packets | Post-start discontinuities | Position mismatches | QPC regressions | Mean PCM / arrival span (s) |
| --- | ---: | ---: | ---: | ---: | ---: |
| Off | 1933 | 598 | 597 | 286 | 3.221667 / 2.496279 |
| Audio and CPU | 1505 | 3 | 3 | 1 | 2.508333 / 2.491204 |

All 600 mismatches had a delta of −480 frames and a discontinuity flag. The counts include one additional untraced flag with ordinary position advancement. All 6,876 packet-size queries, 3,438 buffer acquisitions, and 3,438 releases returned `S_OK`. Empty reads, equal QPC values, native timestamp-error flags and large wrap-shaped jumps were absent. Sequential WAV correlation exceeded 0.98 on each channel for 595 of 597 untraced mismatches and all three traced mismatches. The two unresolved cases were the final 48 kHz packets of untraced runs 1 and 4. Both had left/right correlations of approximately 0.726/1.000. The result leaves their PCM continuity unresolved.

The mean excess of captured duration over the arrival span was 29.06% untraced and 0.69% traced. The latter includes the first packet duration. After discarding each render voice's initial 200 ms fill, source reads supplied 3.141-3.360 seconds per voice untraced and 2.491-2.520 seconds traced. Untraced median arrival intervals preceding repeated positions ranged from 15.118 to 15.422 ms, versus 1.297-1.923 ms preceding ordinary advances. Traced overall medians ranged from 9.974 to 10.053 ms.

| Traced run | ETL suffix | Trace duration (s) | Lost events / buffers | Matched native capture acquisitions |
| --- | --- | ---: | ---: | ---: |
| 2 | `b1a1b2232ee645cfadd0a27c07e160e9` | 29.950 | 0 / 0 | 501 / 501 |
| 3 | `1cbe953177a14e5fa14605c07aa1d27c` | 29.976 | 0 / 0 | 501 / 501 |
| 6 | `3627395b581f4044b7610d4f21ac6370` | 29.936 | 0 / 0 | 503 / 503 |

Xperf decoded audio-engine and Kernel Streaming events, capture `GetBuffer` tuples, both render voices' submissions, CPU context switches, ready-thread events, and DPC/ISR events. Both streaming windows fit inside each trace. Render release totals agreed with source read totals for every voice. Each of the three post-start traced discontinuities followed `RTREN_OUTPUT_IO_DEVICE_ERROR` and `BASE_OUTPUT_UNEXPECTED_BUFFER_COMPLETED` on its applicable stream within approximately 0.2-3.8 ms. These events establish temporal association. The trace does not show raw `TimerNotifyRT` invocations, simultaneous WaveRT notification counts and presentation positions, `SetWritePacket` results, or timer-resolution changes. The decoded trace also contains no untraced run. Driver or virtualization attribution is not yet validated. The inherited count/position discrepancy and the prior unsigned wrap signature remain separate investigation leads.

The three archived guest profile reports agree for each profile. The existing runner queried `Audio.Verbose.Memory` and `CPU.Verbose.Memory` but recorded in file mode. Those reports show system/event buffer counts of 245/429 for Audio and 409/20 for CPU. Their buffer counts describe the query rather than the recording. The comparison script requests file mode for both the exports and the reports.

On the analysis host, file-mode exports from WPR 10.0.26100 used the same named system and event collectors for all three profiles. Audio and Audio+CPU enabled the same kernel keyword and stack sets and the same 45 event-provider definitions. CPU enabled 14 event-provider definitions, 13 shared with Audio. All included `SampledProfile`, `CSwitch`, `ReadyThread`, `Power` and stacks for the first three. Audio and Audio+CPU additionally enabled `DiskIO`, `DPC`, `FileIO`, `FileIOInit`, `HardFaults`, `Interrupt`, `WDFDPC`, and `WDFInterrupt`, and collected `ThreadDCEnd` stacks. The three exports used 1024 KiB buffers with system/event buffer counts of 20/84 for Audio, 20/20 for CPU, and 40/104 for Audio+CPU. `wpr -profint` returned 10,000 × 100 ns (1 ms) and the exported XML had no explicit clock-resolution or sampling-interval override. This sampling setting is distinct from the system timer resolution. The experiment saves the guest's actual exports and settings for comparison. Similar results in Audio-only and Combined would therefore require examining their actual guest collector differences before attributing an effect to a particular provider. [WPR command and export reference](https://learn.microsoft.com/en-us/windows-hardware/test/wpt/wpr-command-line-options)

Use `Invoke-VMwareWprComparison.ps1` as a standalone script alongside the existing lab. Place it in the existing VMware transfer share. From elevated Windows PowerShell 5.1 in the designated guest, copy it to a new local path, verify the independently provided script SHA-256, and launch it. The known Probe and signed driver archives and extracted directories are prepopulated under `C:\Test`. Leave them unchanged. Use `-DevGenPath` and `-SignToolPath` if the existing verifier cannot discover a unique read-only kit share. An optional `-XperfPath` adds trace coverage and loss-counter reports after the last trial; xperf on `PATH` is used if available. Raw ETLs are retained in either case.

```powershell
$source = Join-Path (Join-Path '\\vmware-host\Shared Folders' (Read-Host 'Existing transfer share name')) 'Invoke-VMwareWprComparison.ps1'; $local = 'C:\Test\Invoke-VMwareWprComparison.ps1'; [IO.File]::Copy($source, $local, $false); if ((Get-FileHash -LiteralPath $local -Algorithm SHA256).Hash -ne (Read-Host 'Independent script SHA-256')) { throw 'Unexpected WPR comparison script.' }; powershell.exe -NoProfile -ExecutionPolicy Bypass -File $local
```

The script verifies the original signed driver package, the existing Probe payload, and the hardware-identified endpoint with the existing runner. Each cycle runs sixteen 48 kHz native aperiodic trials. Each condition occupies every order position once per cycle, and all twelve ordered predecessor pairs occur once inside the blocks. The script waits the same fixed interval before each trial and checks playback defaults outside the recording window. Keep other audio clients and investigative traces idle during the experiment. No driver changes, format-setting operations, or timer-adjustment requests are needed.

`timer-resolution.csv` records `NtQueryTimerResolution` status and intervals in 100 ns units before the condition, immediately after starting it, during the overlap, after the streaming window, and after stopping the condition. The sampler uses the Probe's relative QPC stamps plus its origin to classify absolute QPC observations. The first available after-streaming observation can be the post-process sample if the Probe exits between polls. The reported current system interval does not establish a process's effective wakeup granularity on modern Windows. Compare it with packet and render cadence; treat changed scheduling and collection load as competing explanations even if the reported interval changes. The PowerShell 5.1 native query, session scope, watchdog completion and accounting have local tests. A real four-condition guest run is not yet validated. [Windows timer resolution behavior](https://learn.microsoft.com/en-us/windows/win32/api/timeapi/nf-timeapi-timebeginperiod)

Every trace instance has a unique recorded name. Normal and exceptional exits only target that name. A separate guest watchdog waits for owner exit and attempts private cancellation if necessary. If the guest or both processes terminate abruptly, verify the exact instance recorded in `active-session.txt` before proceeding. Use the following explicit recovery only when the recorded private session remains active.

```powershell
$name = (Get-Content -LiteralPath (Read-Host 'Full active-session.txt path') -Raw).Trim(); if ($name -cnotmatch '\ASqcWpr-[a-f0-9]{32}\z') { throw 'Unexpected private WPR instance name.' }; wpr.exe -cancel -instancename $name
```

Transfer the new `C:\Test\PcmWprProfiles-*.zip` and its `.sha256` sidecar back through the existing share. `result.json`, `trials.csv`, `conditions.csv`, the raw Probe data and the profile exports preserve the observed failure cases. A completed experiment with failed PCM acceptance returns a failure exit code after packaging its evidence. Interpret incomplete comparisons separately from completed comparisons that reproduce the transport defect. If the former 32-bit signature recurs, correlate it with driver count, presentation position and write status before proposing a driver change.

#### v7 guest condition experiments

The pre-v7 repository revision is `3abd1e73275d9ba2c6e61e22419488e9b3686d1d`. Driver revision `0b4f1f27a3533086d5a1c6c6ae4a3d77383e6e1a` retains pinned SysVAD `d49bb7d72f3651952b2b6e4ad28d14fe2247eb69`. The driver patch changes `TimerNotifyRT` and bumps the staging stamp, build gate and package metadata to v7. Diagnostics revision `7cf49aa728504190e6afed823353bdbdb110f33c` adds the guest condition runner. The reported deployment was `oem9.inf` and transfer ZIP SHA-256 `95E0AF56CB770279053261EB7E666CB5E4C99FC78975F9EE2713CACBC9D4DE18`, with the PCM-Native probe (expected ZIP SHA-256 `4CAD1D0887B4B2895B7ECF86E8C4F62E3F66F5C71836F9356A84C1F70E99FFE4`).

| Condition | Experimental 48 kHz flags (r1-r4) | 48 kHz position mismatches | Control | Evidence |
| --- | --- | --- | --- | --- |
| None (v6, earlier runbook data) | 105, 105 (two cases) | 105, 104 | Passed | Historical reference |
| None (reported v7) | 116, 118, 124, 111 | 45, 48, 46, 43 | One reported case with three forward gaps | Source archive unavailable for this review |
| TimerPeriod | 126, 122, 118, 121 | 48, 42, 46, 44 | No control files in this archive | Verified CSV and WAV |
| BusyVcpu | 0, 0, 0, 0 | 0 | All eight passed | Verified CSV and WAV |

Independent archive review confirmed the same experimental and HDA endpoint IDs, same signed staged SYS/CAT image digests in the verification logs, unchanged default roles, the same native aperiodic workload, and 48 kHz stereo float capture throughout. Source WAVs match by hash for each stimulus and source rate across conditions. `Test-HyperVTestBundle.ps1` and the Probe runner verify the staged package and the Probe payload. The archives do not record the active `DriverInfPath`, service image path or a raw checksum of the installed SYS. They also omit per-trial process exit-code records. Captured outcomes follow the unchanged console acceptance checks: all eight TimerPeriod experimental cases report `FAIL` on transport; all sixteen BusyVcpu cases report `PASS` for transport, content and capture. Every logged native WASAPI call succeeded.

At 44.1 kHz source rate TimerPeriod had another 454 flags and 144 position mismatches. Across both rates it had 145 QPC regressions and one equal value. Independent WAV correlation confirms sequential stereo content at 322 of 324 position mismatches; two remain unresolved. Three position jumps match the previous `(2^32 − 1) × 480` start-to-start signature. There were no such jumps, position mismatches, or QPC regressions in BusyVcpu. Its experimental trials captured 120,480-120,960 frames. The BusyVcpu alignment CSVs classify 36 pairs, including startup rows, as unresolved. An independent two-channel correlation check corroborated 4,155 consecutive pairs, leaving one additional HDA pair below its correlation threshold. Passing the probe does not establish sample continuity in these unresolved pairs.

The guest ZIPs contain no `condition-summary.json`, worker/idle trace, or independent WPR status snapshot. The runner starts no WPR session, but external recording state remains unverified. Reported 1 ms and 15.625 ms timer readings and 75.7-83.2 CPU seconds per worker remain handover observations. The timer calls in the runner sample before the condition, before the experimental batch, between batches, after the control batch and after release. They do not sample the individual streaming windows. A successful request by the PowerShell process, even with a corresponding `NtQueryTimerResolution` reading, does not establish the effective timer behavior of the child Probe, the kernel callback or the hypervisor. These restrictions follow the Windows version-specific timer contract. [Microsoft `timeBeginPeriod`](https://learn.microsoft.com/en-us/windows/win32/api/timeapi/nf-timeapi-timebeginperiod)

The runner assigns Idle priority and one affinity bit per worker and samples cumulative CPU time and liveness at shutdown. Those fields cannot establish runnable coverage within the audio windows or show that vCPUs did not halt. The original runner could leak already-started workers if one affinity or priority assignment failed before ownership reached its caller. The corrected runner owns each worker before setup, rejects non-VMware systems, and attempts all owned cleanup even when a worker fails. Forced shell or guest termination remains outside the PowerShell cleanup guarantee. The timer arm and BusyVcpu arm were separate sessions, with experimental cases first and no matched interleaved Off condition. Warm-up, run order, changed scheduler behavior, host activity and carryover remain possible confounders. The result strongly supports sensitivity to guest execution conditions. It does not identify idle vCPU wake-up latency, timer callback delays, or a VMware-exclusive defect. BusyVcpu may be used only as a labelled, optional functional laboratory condition after confirming the active build and a fresh clean transport sample. Keep continuity and production acceptance separate.

If repeatability of that condition becomes a functional-test blocker, run one matched 48 kHz `Off → BusyVcpu → Off` sequence with the installed driver and existing Probe. Record the INF binding, service and running image path, and compare the raw SYS checksum with the signed staging payload. Keep the source, endpoint, WPR state and idle interval fixed. Record per-window worker CPU deltas, timer snapshots, and raw PCM evidence. If both Off trials reproduce at least 20 flags and BusyVcpu stays at or below 3, the contrast supports lab repeatability. If the Off trials reproduce the symptom and BusyVcpu does not reduce it, the condition is unreliable. All other outcomes are inconclusive. No such repetition is required to develop or test the user-mode route offline.

Verified archive SHA-256: TimerPeriod `PcmNativeEvidence-20261127-004704-4d75d0a8584f4a658628da0ce9a6a10a.zip`, `D1A2906DCE663A83F832C393C57C2A22899959DCBED735CFCCB9E340DB469E95`; BusyVcpu `PcmNativeEvidence-20261127-005717-0ea1c2ab02ce4f25a8d0f2a7ca17afb9.zip`, `0B119FF390D6CD289798E4D576E10FC6ED0F0E82E4EAD0CEEB716C1569D0580D`.

#### Independent v7 source review and next routing milestone

Line references in this section are for `obj/SysVAD/audio/sysvad` with `Prepared-v7.txt` at pinned upstream revision `d49bb7d7`. `TimerNotifyRT` at `EndpointsCommon/minwavertstream.cpp:1794-1821` counts every elapsed whole-millisecond notification interval and updates position under the existing spin lock. This fixes the specific one-completion-per-callback lag for an exact packet time grid. It signals each registered event once per callback and advances the reportable low 32 bits via `GetPacketCount`. A delayed callback cannot retroactively deliver missed PCM or discrete wakeups. The contract distinguishes completely transferred packets from recent presentation and requires a common stream coordinate. `GetPacketCount` at lines 1124-1135 can update position before the asynchronous callback updates the count. `GetOutputStreamPresentationPosition` uses `MiniportStreamAudioEngineNode.cpp:738` and `:863` to read presentation bytes and QPC under the position lock. [Packet count](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/ksproperty-rtaudio-packetcount) · [Presentation position](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/ksproperty-rtaudio-presentation-position)

- Confirmed source defect: `AllocateBufferWithNotification` at lines 547-557 truncates each packet duration to whole milliseconds and accepts a positive fractional-duration geometry. Example: a 4,096-byte stereo PCM16 buffer at 48 kHz with two notifications has 512-frame packets (10⅔ ms). At 30 ms, 1,440 elapsed frames contain two complete packets, but v7 publishes three with the 10 ms period. This can also change `SetWritePacket`'s expected packet and late/overrun classification. No archived trace records that driver geometry in a failing case. [WaveRT buffer geometry](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/portcls/nf-portcls-iminiportwavertstreamnotification-allocatebufferwithnotification)
- Confirmed inherited arithmetic defects: `UpdatePosition` at lines 1432-1445 narrows elapsed 100 ns units before division and performs the byte-rate product in 32 bits. A single 25 s position update at 192,000 bytes/s advances 505,032 bytes instead of 4,800,000 while v7 advances 2,500 packets on a 10 ms grid. At STOP, lines 1203-1218 clear packet and byte positions but retain the timing and byte carries. RUN at lines 1352-1376 reanchors timestamps without clearing that carry. For a stream that re-enters RUN with 9 ms of stale notification carry, a callback 1 ms later can publish the first packet of the new stream early.
- `SetWritePacket` at lines 1012-1084 uses a signed modulo delta for late/overrun classification. With the documented one/two notifications per buffer, the low-word modulo index remains valid across rollover. Counter sampling, state and final write commit do not share one lock scope. Callback interleaving is therefore a risk to validate. At lines 1050-1076 it tests the EOS bit without rejecting unknown flag bits as the contract requires. The patch retains the EOS condition at lines 1817-1821, which stops count advancement as soon as EOS is queued even when a preceding full packet still has to transfer. EOS also clamps cyclic/linear bytes after the presentation increment. Test unknown flags and zero-byte, partial and full EOS at both circular boundaries before changing it. The large loopback jump signature alone does not identify which component interpreted a packet delta. [Write packet and EOS contract](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/portcls/nf-portcls-iminiportwavertoutputstream-setwritepacket)
- The adapted callback keeps RUN/buffer/adapter gates under the position lock, STOP gates before cancel, and the destructor calls `ExDeleteTimer` with cancellation and waiting. PAUSE cancels and flushes queued DPCs, preserves phase and snapshots positions before returning. Cancellation alone does not establish callback quiescence, and `KeFlushQueuedDpcs` has a bounded queue-time guarantee. Live transition and PnP teardown remain unvalidated. The v7 patch does not alter these paths. `ExSetTimer` documents variable callback delay despite the nominal 1 ms period. [Timer dispatch](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/wdm/nf-wdm-exsettimer) · [Timer deletion](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/wdm/nf-wdm-exdeletetimer) · [DPC flushing](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/wdm/nf-wdm-keflushqueueddpcs)

Retain v7 as the current experimental baseline. A separately approved correction should derive completed packets from transferred bytes/frames on the exact negotiated grid, use wide elapsed/rate arithmetic with fractional carry, and reset the carries on STOP while preserving the intended PAUSE phase. Keep presentation distinct from transferred position, count complete pre-EOS packets and validate write admission against a consistent state snapshot. These changes can affect underrun recovery, phase on resume, and notification semantics. Require deterministic production arithmetic checks for fractional geometry, long stalls, cyclic and 32-bit rollover, pause/resume versus stop/restart, EOS packet lengths and late/overrun statuses. Require guest validation of packet/position QPC and flags with unchanged signed baseline, known geometry, identical Probe workload, and all default roles preserved. If the candidate regresses, restore the guest checkpoint with the verified v7 package, symbols and logs retained. No kernel change was made in this review. The extended C# model tests characterize these examples but do not compile or execute production C++ or validate callback lifetime.

`WindowsAudioLoopbackCapture.Start(deviceId)` already captures an explicit render endpoint, uses the Core adaptive dynamics and transient controller, and writes diagnostics/A/B samples. `WindowsAudioDeviceEnumerator` lists active render endpoints. `MainPageViewModel.SelectedOutputDevice` selects the capture source today. There is no production playback sink or per-application routing policy. The first user-mode milestone is the read-only Probe `route-check` gate described in the [driver README](README.md). It verifies a distinct hardware-identified virtual source and an HDA destination, plus compatible shared mix formats. Continue with one explicit, bounded 48 kHz stereo capture-DSP-render session launched under manual guest routing. Revalidate identities and format at startup. Exercise sample FIFO order, silence on underflow, bounded overflow and discontinuity recovery, deterministic cancellation and device-loss disposal with offline/mocked endpoints first. Equal nominal sample rates still permit independent clock drift; record occupancy and reject or stop on sustained drift before adding resampling. Keep source audio on the virtual endpoint to avoid duplicate direct playback. The milestone does not write system or application default routing, so it needs no restoration mechanism for changes it does not make.

#### User-mode route session laboratory entry point

The user-mode route described in the [repository README](../README.md#user-mode-audio-routing-session) is implemented and covered by deterministic tests without devices. Its first guest run, on December 9, 2026, **failed acceptance**; see [the result](#route-validation-result-december-9-2026). The first complete official pass followed on December 27, 2026 with BusyVcpu and a 3000 ms HDA warm-up; see [that result](#route-validation-result-december-27-2026). The route does not change the driver. The open WaveRT findings listed above remain open: whole-millisecond notification interval truncation, 32-bit narrowing and multiplication in `UpdatePosition`, fractional carries surviving STOP, EOS packet-counter freezing, and the unresolved (2^32 − 1) × 480-frame discontinuities. A clean route run would not resolve them. `BusyVcpu` results do not show the driver is correct or that these defects occur only in VMware.

The route update contains a self-contained Windows x64 Probe and `Invoke-VMwareRouteValidation.ps1`. Use the host handoff SHA-256, copy the ZIP through `\\vmware-host\Shared Folders\Shared`, verify it before extracting into a new directory under `C:\Test`, and retain the ZIP. Use the existing v7 ZIP and extraction under `C:\Test\SmartQuietCinema-VMware-v7` and the read-only VMware kit shares already used for DevGen and SignTool. Close unrelated playback on the selected devices. From an elevated Windows PowerShell 5.1 console in the four-vCPU VMware guest, execute the extracted runner once. Supply the local ZIP and the independently recorded digest.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File 'C:\Test\<new-directory>\Extracted\Invoke-VMwareRouteValidation.ps1' -ProbeArchive 'C:\Test\<new-directory>\SmartQuietCinema-VMware-PCM-Native-win-x64.zip' -ExpectedProbeSha256 '<host-handoff-sha256>'
```

The runner first verifies the existing signed driver bundle and the new Probe manifest using the original package gate. It identifies the present MEDIA device from its hardware ID and checks PnP status, problem code and running service. It hashes the on-disk SYS named by that running service before and after the experiment. The expected v7 SYS SHA-256 is `A8AC5A867410266437899B03329F51D6F62257E9D0419B9C05EA544BE2EC2CFB`. This establishes the file identity at the active service path. Kernel memory pages are not inspected. The runner records WPR status and the ETW session inventory at its phase boundaries and aborts if Off cannot be verified. [WPR status](https://learn.microsoft.com/en-us/windows-hardware/test/wpt/wpr-command-line-options#status)

Endpoint discovery uses opaque IDs and the read-only `route-check`. With the same four pinned Idle-priority `BusyVcpu` workers, the runner attempts one native 48 kHz `probe-sequence` baseline, then one 20-second production route. Baseline acceptance requires the native content, storage and transport checks, zero QPC regressions and repeats, and captured frames within 5% of the streaming window. A failed baseline or missing worker evidence blocks the route. Worker snapshots use the same Stopwatch counter as Probe. Each worker must retain its affinity and Idle priority and use at least half the observed in-window CPU time over samples spanning at least half of each window. The workers are a guest-only experimental condition.

Route acceptance excludes the 250 ms lead-in, 500 ms settling and shutdown. Captured, rendered and HDA loopback frames must be within 5% of the measured steady window. The run must complete without a stream failure, underflows, re-priming silence, overflow drops or capture discontinuity/timestamp-error flags in that window. The independent HDA packet trace must show continuous positions and increasing QPC. Startup priming has a separate count. The default render roles must stay unchanged and owned processes must be reaped.

The two rendered aperiodic voices alternate quiet and loud levels. The HDA check compares 20 ms windows every 250 ms on both channels against an independently generated reference processed by the production DSP. It requires correlation of at least 0.86, matching channel offsets within three frames, and matches in at least 95% of windows. After accounting for constant per-channel gain and DC, at least 95% of the matched windows must be within 3 dB of the processed level profile. The dry hypothesis must show at least 6 dB of interquartile variation in its gain error. This rejects a constant-gain dry pass-through. The criteria apply to the shared-mode HDA loopback mix. Audible presentation and subjective sound quality require separate validation.

The runner writes a new `C:\Test\SqcRouteEvidence-*.zip` and a `.sha256` sidecar. The ZIP contains `condition-summary.json`, verification and cleanup records, native baseline traces, per-worker CPU samples, route statistics, the HDA WAV and correlation/level evidence when available. Failed runs retain their evidence. Keep `VMwareBusyWorkers.ps1` beside `Invoke-VMwareGuestConditionTrial.ps1` when deploying a new copy of the earlier test from this revision.

#### Route validation result (December 9, 2026)

This run is the documented baseline for the user-mode route. It is not evidence of driver correctness or production readiness.

| Item | Value |
| --- | --- |
| Repository and package | Commit `85edb99`; `SmartQuietCinema-VMware-PCM-Native-win-x64.zip`, SHA-256 `40AE06070357EB3AB5C6AC163ADA6887530ADAF447810DC4784D89C0F175F399`, verified on the host and in the guest |
| Driver | `oem9.inf`, `ROOT\DEVGEN\{D5697EC0-5FAE-CB4C-AD7A-0D47A6EB58DA}`, Running, problem code 0, DriverStore SYS SHA-256 `A8AC5A867410266437899B03329F51D6F62257E9D0419B9C05EA544BE2EC2CFB` before and after |
| Condition | **BusyVcpu active in both the baseline and the route**: four Idle-priority workers, affinities 0x1/0x2/0x4/0x8, in-window activity verified, 23.95-25.58 CPU seconds each, all reaped. WPR Off before, between and after. Default roles unchanged. |
| Endpoints | Source `{0.0.0.00000000}.{71dc18fb-d21f-44d6-9b37-d8b333de502c}`, HDA `{0.0.0.00000000}.{87c87844-2978-4fbe-ba24-62d5ff2dbc96}`, both 48 kHz stereo float32 |
| Evidence | `SqcRouteEvidence-20261209-195430-5522bb2cae2145f0a7cb6918ce0feb01.zip`, SHA-256 `844BD1DFBC82D4CAEF367A0795F32E6D59F75502AADBBC0E894CD21D0F19BC00`; host copy under `F:\VM\Shared\sqc-route-dsp-v1-85edb99\evidence` |

| Criterion | Observed | Result |
| --- | --- | --- |
| Package gate, driver identity, WPR Off, single source and HDA target | All confirmed | Pass |
| Native baseline content, storage and transport | Pass; 0 discontinuities | Pass |
| Baseline QPC regressions and repeats | 0 / 0 | Pass |
| Baseline frames within 5% | 120,000 of 120,132 expected | Pass |
| Route completed without session fault | Stopped, no fault | Pass |
| Captured, rendered, HDA frames within 5% of 20.1477 s (967,090 frames) | 967,680 / 967,200 / 974,400 | Pass |
| Underflow events | 6 | **Fail** |
| Re-prime silence | 4,320 frames | **Fail** |
| Overflow drops | 0 | Pass |
| Capture discontinuity flags | 3 | **Fail** |
| Capture timestamp-error flags | 0 | Pass |
| HDA loopback positions and QPC | 0 packet errors | Pass |
| Strict content correlation, ≥ 95% of windows | 1 of 82 windows | **Fail** |
| Level within 3 dB in ≥ 95% of matched windows | Not evaluable without matched windows | **Fail** |
| Default roles unchanged, owned processes reaped | Yes | Pass |

Verified observations:

- Over the whole session there were 8 underflow events (3,840 silence frames) and 4 capture discontinuities; 2 underflow events and 1 discontinuity occurred before the steady window. The cumulative counts had reached 6 underflow events one second after settling, then 7 by 2 s and 8 by 14 s; discontinuities reached 2, 3 and 4 by 2, 8 and 14 s. Occupancy snapshots were 0-1,440 frames, mostly 480-960, and never exceeded the 1,440-frame prefill.
- `hda.wav` has six silent runs of exactly 1,440 frames between 0.551 and 1.961 s, one of 480 frames at 2.741 s and one of 960 frames at 14.471 s, after the initial priming silence.
- `route-analyze` (offline, see below) aligned 412 of 424 windows of 20 ms every 50 ms. It found eight changes of the processed-reference shift. Each is negative and equals the silence inserted between the two windows, a total of −10,080 frames. No positive shift (missing source audio) and no shift change without silence (repeated audio) was found at the ±3-frame alignment tolerance. In all nine segments between shifts the processed-reference level error has a median of 0.00 dB with 100% of windows within ±3 dB. The dry-reference error interquartile range reaches 17-27 dB in segments spanning quiet/loud transitions. Minimum correlation is 0.991 in the windows that do not overlap silence.

Conclusions:

- The strict content check failed because the inserted silence shifted the output beyond its ±20 ms tracking margin, not because processing was absent or wrong. In the sampled windows outside the gaps, the HDA mix matches the production DSP reference (median level error 0.00 dB).
- In the sampled windows, the underflows delayed audio rather than losing it, and the four discontinuity flags did not remove detectable stimulus content. Sampling limits apply (see the offline analysis section).

Hypotheses (not established):

- H1, that a 1,440-frame prefill smaller than the 40 ms render buffer causes repeated underflows, was **not reproduced** by the deterministic model in `SharedModeRouteModelTests`. That model follows the NAudio 3.3.0 shared event render loop. The initial full-buffer fill is served during priming, regular 10 ms scheduling with ±2 ms jitter never underflows, and late render wakes request up to three periods without underflow. In the modeled schedules only prefill minus one period (960 frames, 20 ms) remains after each read. Three capture delays of 30 ms whose packets arrive later as a burst did not underflow, and three delays of 45 ms underflowed once. The limit depends on phase, jitter and current occupancy, so these cases do not establish a general capture-delay threshold. Lost packets lower occupancy until re-priming. A refined hypothesis is that capture delivery was late by more than the available margin, repeatedly during the first two seconds and twice later. It fits the gap sizes and the absence of detected content loss. No capture timing was recorded in the route, and the model does not establish the cause in the VMware guest.
- H2, that the extra concurrent streams of the route cause the capture discontinuity flags, remains open.

Unavailable metrics: virtual-endpoint capture packet positions, QPC and arrival times inside the route; render request sizes, padding and callback times; the actual engine buffer size; FIFO occupancy per operation; end-to-end latency; audible presentation.

Instrumentation status: the opt-in telemetry described in the [repository README](../README.md#opt-in-route-telemetry) now implements this proposal with one lock-free bounded buffer shared by all writers. The proposal read: a preallocated single-writer event ring per audio thread holding fixed-size records (event kind, Stopwatch ticks, frames, device position, QPC, flags, occupancy before and after, priming state). The capture callback records packet frames, position, QPC and flags. The render callback records requested frames, occupancy and priming transitions. The playback stream records buffer size and padding once per wake, which requires access below `WasapiPlayer` or a reading of `AudioClient.BufferSize`/`CurrentPadding`. Records are written with plain stores and a published index, never allocated, logged or locked on the audio threads, and exported by `route-run` after the streams have stopped.

#### Bundle test path limit

Windows cannot launch an executable whose full path has 260 or more characters, even with long file paths enabled. The Windows PowerShell 5.1 call operator then starts the program without its arguments, so the extracted Probe printed its usage text and the bundle validator reported a failed self-test. With the signed v7 archive, `HyperVTestBundle.Tests.ps1` passes all 14 checks when the parent of `-BundleDirectory` has 131 characters or fewer. With 132 it now stops with the path length and the limit. `Test-HyperVTestBundle.ps1` contains the same check for future bundles; the validator inside the existing v7 archive is unchanged.

#### Offline route content analysis

`route-analyze <hda.wav> <new-csv>` reads a 48 kHz stereo float WAV recorded by `route-run --verify-output`. It rejects malformed files: inconsistent RIFF sizes, truncated chunks, missing padding, unsupported formats or subtypes, partial frames and non-finite samples. It rebuilds the processed reference with `RouteContent.BuildReference` (production DSP, fresh state, same stimulus) and the dry stimulus. It then aligns 20 ms windows every 50 ms against both references with a ±250 ms search and a full-reference fallback. It opens no audio device and is safe on the host. It is a diagnostic only and does not alter the strict acceptance in `RouteContent.Verify`.

The content result has three values:

- `DefectDetected`: audio is missing, repeated, replaced by silence or low-level noise, or not recognized. Shifts are compared with a stable anchor, so several losses below the 3-frame tolerance are reported once they add up to more. Silence is expected only where the aligned reference is silent too (before the stimulus and during the 576-frame DSP lookahead) or where the output fell behind by exactly its length. This also applies at the start and end of the recording. For trailing silence the recording cannot show whether audio was lost or the stream had ended. Audio next to silence must match the reference; overlapping a silent run does not explain a window.
- `Inconclusive`: fewer than four windows matched, a window matches several positions, or audio between silent runs is too short to compare.
- `NoDefectDetectedInSampledWindows`: neither of the above. This is sampled evidence, not full PCM integrity verification. The windows cover 40% of the recording. A loss and an equal repetition between two windows cancel and stay undetected, as does a total change of at most 3 frames. Correlation uses every eighth sample.

The processing result is evaluated for each channel. `Consistent` requires at least eight windows, 95% of the level errors within ±3 dB of their median, and a reference DSP gain that varies by at least 6 dB (interquartile range) over the same windows. Without that variation, processed and dry audio differ only by a nearly constant gain, and the result is `InsufficientEvidence`. A bypass of one channel gives `Inconsistent`.

The corrected analyzer was run again on `hda.wav` from the unchanged December 9 archive (WAV SHA-256 `66BADFAD6804BF081AAC9964767F34DD25D1B0554810D552B689CC09AA347295`). It reported 412 matched, 10 silent and 2 verified boundary windows out of 424, the same eight shift changes totaling −10,080 frames, no defect detected in the sampled windows, and consistent processing in both channels (410 windows each, reference gain range 17.9 dB). The reports are `hda-analysis-v3.txt` and `hda-analysis-v3.csv` beside the archive.

#### Telemetry-enabled route validation

`Invoke-VMwareRouteValidation.ps1 -Telemetry` passes `--telemetry` to `route-run`. All baseline, worker, driver, WPR, default-role and route acceptance criteria are unchanged, and the non-telemetry command line is unchanged. The route evidence directory then also contains `route-telemetry.csv`, `route-telemetry-schema.txt` and `route-telemetry-summary.txt`. `condition-summary.json` records `Telemetry` and `TelemetryStatus`: complete, truncated, missing, not-exported, or not-run, with the reason. A child timeout or crash also gets a status, taken from the preserved partial output. `SessionUnderflows` counts the whole session including startup; `SteadyUnderflows` counts only the acceptance window. Every status other than complete produces a warning and never changes the verdict. Telemetry files are created without overwriting; if one cannot be written, only the files from that attempt are removed and the failure is reported. Telemetry is exported on every `route-run` exit path after the route stop, including startup failures. A new Probe package is required; none has been built for this revision.

#### HDA render warm-up experiment

Hypothesis: the VMware HDA endpoint consumes audio faster than nominal for the first seconds after its stream starts, and this alone drains the FIFO at route startup. In both route archives (December 9 and 10, 2026) the HDA loopback position advances at up to 54-55 kHz during the first 1.5 s of the stream and returns to 48 kHz after about 3.5 s, while capture stays at 100 packets of 480 frames per second. In the December 10 run the acceleration begins before the stimulus.

`Invoke-VMwareRouteValidation.ps1 -Telemetry -RenderWarmupMs 5000` passes `--render-warmup-ms 5000` to `route-run`. The session starts normally, and its playback client renders silence for 5 s before the unchanged sequence of 250 ms lead-in, stimulus start, 500 ms settling and 20 s acceptance window. The playback client is not stopped or recreated. The loopback of the idle virtual endpoint delivers no packets, so nothing is buffered; `capture_idle=True` confirms this for each run. The default of zero keeps the original command line, sequence and output. Acceptance criteria are unchanged.

`RenderWarmup:` reports the warm-up counters and ticks, `RouteStartup:` reports the interval between warm-up and acceptance window, and the existing line reports the steady window. With a warm-up, `Startup priming silence` excludes warm-up silence. The first two lines are copied to `condition-summary.json`. `hda-packets.csv`, `hda.wav` and `route-telemetry.csv` contain the warm-up as well.

- Confirmed: with `capture_idle=True`, the HDA rate is elevated during the warm-up, stays within 1% of nominal over each second after the stimulus starts, and the startup underflows (seven in the first 2.3 s without warm-up) disappear.
- Refuted: the elevated rate returns after the stimulus starts, or the underflow cluster remains although the rate is nominal.
- Not decided by this experiment: capture discontinuities and isolated capture gaps such as the one at 8.3 s. Either can still fail the strict acceptance, so an overall FAIL does not refute the hypothesis.

#### Route validation result (December 27, 2026)

This is the first complete official PASS of the user-mode route. It was obtained **with artificial BusyVcpu load and a 3000 ms HDA warm-up**.

| Item | Value |
| --- | --- |
| Repository and package | Commit `3fff1ff`; ZIP SHA-256 `767386B79D1F73139D969EF133DF90D4556EDA4B70E8A9846EF2908F25D200CE`; .NET Runtime 10.0.15 |
| Driver | SysVAD v7, SYS SHA-256 `A8AC5A867410266437899B03329F51D6F62257E9D0419B9C05EA544BE2EC2CFB` before and after |
| Condition | `-Telemetry -RenderWarmupMs 3000`; four BusyVcpu workers verified in the baseline and route windows and reaped; WPR Off at all three stages |
| Evidence | `SqcRouteEvidence-20261227-183936-222fbb6fd52f47939606fada4c9c346c.zip`, SHA-256 `EA25BA4CBC39FC01F3CD0BDB64736857C3CD2F5F8C1E6A7BF0ABEC69E1D8F65C`; host copy under `F:\VM\Shared\sqc-route-warm-v2-3fff1ff\evidence` |
| Verdict | PASS; baseline and route exit codes 0; no errors |
| Steady window (20.19 s) | Captured 969,600, rendered 969,120, HDA 969,120 frames; 0 underflows, re-prime silence, overflow drops, capture discontinuities and timestamp errors |
| Whole session | 0 underflows; 1 capture discontinuity during startup, outside the acceptance window |
| Content | 81 of 81 windows matched |
| Telemetry | Complete, 21,769 records, none dropped |
| Default roles | Unchanged |

The HDA rate reached 54.4 kHz during the warm-up and stayed within 0.56% of 48 kHz over each second after the stimulus started. With `capture_idle=True` and no startup underflows, this run meets the confirmation criteria of the warm-up hypothesis.

Two other attempts on the same day used the previous package, commit `cb8d8bc`:

- 17:57: FAIL. The native baseline had one capture discontinuity, so the route was not launched.
- 18:02: no official verdict. The route output reports a pass without underflows, but the validator hung while writing its summary (fixed in `3fff1ff`). The largest one-second HDA rate deviation after the stimulus was 1.1%, slightly above the 1% criterion.

Not established by this result: repeatability, operation without artificial CPU load, behavior on physical hardware, sessions longer than the 20-second window, clock-drift tolerance, and subjective sound quality. The open WaveRT findings also remain.

#### MAUI application manual acceptance (December 28, 2026)

The project owner tested the MAUI application manually and accepted it. The results are the owner's observations and subjective listening. No telemetry, recording or transport measurement was taken, so they do not measure transport continuity or DSP performance.

| Item | Value |
| --- | --- |
| Application | Package `sqc-maui-v2-20261227-win-x64.zip`, SHA-256 `3CE1A2866515F717D7512ABC97CE80B3A40CC8A4E3ACC825366D1E3F54321033`; unpackaged, self-contained |
| Guest | VMware, Windows 11 x64, SysVAD v7 |
| Output | Guest HDA endpoint, 48 kHz stereo, selected in the application; it also remained the Windows default output |
| Routing | Windows Media Player assigned manually to the virtual endpoint in the Windows per-application volume mixer |

**First test, external BusyVcpu enabled.** A two-minute audiovisual clip contained normal speech, speech attenuated by 20 dB, sudden transients, background noise, alternating loudness, stereo impulses, audio/video synchronization markers and digital silence. The owner confirmed:

- The application started, detected the virtual endpoint and selected the HDA output.
- Real-time processing worked. Quiet speech that was barely audible before became noticeably louder and stayed quieter than normal speech.
- Turning processing off interrupted playback, as expected while the player is assigned to the virtual endpoint. Turning it on restored playback. Several repeated cycles succeeded.
- The listening result was satisfactory, and the shutdown and cleanup procedure was completed.

**Second test, same package, no external BusyVcpu workers.** The owner reported working real-time processing, satisfactory subjective quality, successful repeated toggling with playback recovering each time, and no obvious audible defects. This is a successful subjective manual acceptance without artificial CPU load.

The second test does not replace instrumented validation. Earlier instrumented runs without BusyVcpu recorded transport discontinuities. Those failures remain valid and are not resolved by this result.

Observations:

- A device disconnection/reconfiguration error occurred during the initial manual routing configuration. Processing then restarted successfully. The cause is unconfirmed.
- The virtual endpoint could not be selected as the Windows default output in the standard UI. The cause was confirmed later the same day: the guest registry held the mask `0x105` for the endpoint, which excludes the Console and Communications roles. See [the v7.1 configuration revision](#v71-configuration-revision-default-output-eligibility).

Not verified or not implemented:

- Playback at 44.1 kHz and at rates above 48 kHz, and multichannel playback.
- Instrumented transport continuity of the MAUI route without BusyVcpu.
- End-to-end latency, which has not been measured objectively.
- Automatic Windows audio routing was not part of this package, and the intensity slider is not connected to the DSP.

#### v7.1 configuration revision (default output eligibility)

v7.1 is a configuration-only revision of the v7 package. The INF changes the `PKEY_AudioDevice_NeverSetAsDefaultEndpoint` mask from `0x105` to `0x104` and carries a newer `DriverVer`; the catalog is regenerated and signed. The signed v7 SYS is reused byte for byte (SHA-256 `A8AC5A867410266437899B03329F51D6F62257E9D0419B9C05EA544BE2EC2CFB`), so the transport results recorded for v7 still describe the same binary.

| Mask bit | Meaning in the Microsoft documentation | v7 (`0x105`) | v7.1 (`0x104`) |
| --- | --- | --- | --- |
| `0x100` | Render flow | Set | Set |
| `0x004` | Communications role | Excluded | Excluded |
| `0x001` | Console role | Excluded | Allowed |

**Guest acceptance passed on December 28, 2026.** The project owner installed the v7.1 package in the VMware guest over v7 and selected the outputs manually. The guest was recorded five times, each time reading the three default render roles, the virtual endpoint ID, the effective mask and the `PKEY_AudioEndpoint_Association` value. The evidence folder is `sqc-v7.1-default-eligible-64e19c2\evidence` in the shared VM folder.

| Recorded state | Console and Multimedia | Communications | Effective mask |
| --- | --- | --- | --- |
| Before the update | HDA | HDA | `0x105` |
| After the installation | HDA | HDA | `0x104` |
| After a reboot | HDA | HDA | `0x104` |
| Virtual endpoint selected manually | Virtual endpoint | HDA | `0x104` |
| HDA selected again | HDA | HDA | `0x104` |

- The virtual endpoint appears in the Windows sound settings and can be the Console and Multimedia default. Communications stayed on HDA.
- After the original output was selected again, all six fields matched the state recorded after the reboot.
- Windows did not make the endpoint the default by itself during the installation or the reboot.
- The update gave the virtual endpoint a new ID: `{0.0.0.00000000}.{71dc18fb-d21f-44d6-9b37-d8b333de502c}` became `{0.0.0.00000000}.{e655215f-2b9a-4f5f-bff9-d3fe9c95a910}`. Code must find the endpoint by its hardware identity and must not store its ID beyond one activation.

A guest snapshot was taken with the VM powered off after this acceptance. Known constraints:

- The property blocks automatic and manual selection together. With the Console role allowed, Windows can make the endpoint the default output by itself, in particular when it treats the endpoint as new. Record the default roles before the update, compare them afterwards, and restore the physical output manually if needed.
- Microsoft does not document whether an in-place INF update refreshes the property of an existing endpoint. In the accepted update the effective mask was `0x104` directly after the installation, on an endpoint with a new ID, so this run does not show that an existing endpoint would be refreshed. Read the effective mask after every update.

[Property documentation](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/pkey-audiodevice-neversetasdefaultendpoint), [default endpoint selection](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/default-audio-endpoint-selection)

#### Automatic Windows routing manual acceptance (December 28, 2026)

The project owner tested automatic routing in the MAUI application manually and accepted it. The default roles were read with the Probe and saved after most steps. Playback, repeated toggling and the application messages are the owner's observations.

| Item | Value |
| --- | --- |
| Application | Package `sqc-maui-v3-20261228-win-x64.zip`, SHA-256 `E08986F554D5D11DD6EAB8D07D24CD5929F77EB36A84AC8712D52F300F952857`; unpackaged, self-contained, started without administrator privileges |
| Guest | VMware, Windows 11 x64, SysVAD v7.1 (unchanged v7 SYS), no external BusyVcpu workers |
| Original routing | Console, Multimedia and Communications on the guest HDA endpoint |
| Evidence | `sqc-maui-v3-20261228\evidence` in the shared VM folder |

| Step | Console and Multimedia | Communications | Saved role check |
| --- | --- | --- | --- |
| Before the start, and after the application start | HDA | HDA | `before`, `launch` |
| Processing on, first and later activation | Virtual endpoint | HDA | `on1`, `on2` |
| Processing off after repeated toggling | HDA | HDA | `off2` |
| Window closed while processing was on | HDA | HDA | `closed` |
| Processing on, then the process terminated by force | Virtual endpoint | HDA | `on3`, `killed` |
| Next application start, processing not turned on | HDA | HDA | `recovered` |
| Processing used again after the recovery, then turned off | HDA | HDA | `off3` |
| Second instance rejected and closed, first instance still active | Virtual endpoint | HDA | `firstOwner` |
| First instance closed | HDA | HDA | `two windows` |

The owner also confirmed:

- Processed playback worked while processing was on, and ordinary playback returned after it was turned off. Repeated activation and deactivation worked.
- The recovery information survived the forced termination and was removed after the successful restoration. The saved `recovery-state.json` names HDA as the original output of both roles and marks both as pending.
- A second instance could not take over the routing. Closing it did not affect the first instance.

A process check after closing the window and one two-window check first reported a failure. The owner had run them before closing the relevant window. They are not implementation defects.

Visual issues, deferred to a separate task:

- Long status messages push the bottom controls out of the initially visible area.
- The language selection panel stays dark in light mode.

Not covered by this acceptance:

- The shutdown duration, end-to-end latency and transport continuity were not measured. The earlier instrumented failures without BusyVcpu remain valid and unresolved.
- Different original outputs for Console and Multimedia, a disconnected original output, an output changed by the user while processing is on, a rejected switch and a damaged recovery file are covered only by automated tests with simulated outputs.
- The cause of the device disconnection/reconfiguration error recorded during the v2 acceptance is still unconfirmed.

#### Correction intensity manual acceptance (December 29, 2026)

The project owner tested the correction intensity in the MAUI application manually and accepted it. The existing DSP parameters are accepted unchanged for the current prototype. The default roles were read with the Probe and saved. Everything else is the owner's observation and subjective listening.

| Item | Value |
| --- | --- |
| Application | Package `sqc-maui-v4-20261229-win-x64.zip`, SHA-256 `E8345C6E93F2823BD0F4F9F1E72BAE12C3ABA4702523FEF950E4D086F1EA4E8A`; unpackaged, self-contained, started with standard user privileges |
| Guest | VMware, Windows 11 x64, SysVAD v7.1, no external BusyVcpu workers |
| Output | Guest HDA endpoint, 48 kHz stereo; physical host output through the MIDDLETON device |
| Material | The audiovisual test clip, and the Blender Foundation short film Sintel for independent listening |
| Evidence | `sqc-maui-v4-20261229\evidence` in the shared VM folder |

| Step of the guest procedure | Console and Multimedia | Communications | Saved role check |
| --- | --- | --- | --- |
| Before the application start | HDA | HDA | `before` |
| Processing on, before and after the intensity changes | Virtual endpoint | HDA | `on1`, `on2` |
| Processing off | HDA | HDA | `off1` |
| Window closed | HDA | HDA | `closed` |
| Processing off after the restart | HDA | HDA | `off2` |

All six saved checks report OK, and the last one names the same endpoints as the first one. The owner confirmed:

- The intensity could be adjusted during playback.
- Quiet speech became noticeably more audible. At 100 percent, attenuated speech approached the loudness of normal speech and kept a small natural difference.
- An intensity changed while processing was off applied to the next activation.
- The selected 73 percent was written to the preference storage. This check was not saved in the evidence folder, and the value shown after a restart was not reported. Restoring a stored value was checked on the build host with the same application build.
- With Sintel, playback was substantially more comfortable with processing on. The owner considers it very likely that manual volume adjustment would be unnecessary during nighttime viewing.

Known limitations:

- Subjective listening is not an objective measurement of audio quality or latency. The earlier instrumented transport failures without BusyVcpu remain valid and unresolved.
- Intermittent crackling was observed in the VMware guest, including Windows test sounds on HDA with SmartQuietCinema completely closed. Subsequent direct playback of the test video sounded clean. The root cause is unconfirmed.
- Above 50 percent, weak transients after quiet passages can become louder, and at high intensity speech directly after a strong transient is attenuated for a short time. Both follow from synthetic measurements; see [Correction intensity](../README.md#correction-intensity).
- Acceptance on a physical computer is pending.

#### Route validation without artificial CPU load (prepared, not run)

`Invoke-VMwareRouteValidation.ps1 -NoBusyVcpu` starts no load workers for either the baseline or the route. The default keeps the workers. `condition-summary.json` records `Condition` as `NoBusyVcpu, WPR Off` and `BusyVcpu` as `false`. `WorkerWindowVerified` and `CleanupVerified` are `null`, not `true`, because there is nothing to verify. The baseline gate and all audio acceptance criteria are unchanged, and the evidence archive is written even if the baseline fails.

Hypothesis: with the 3000 ms HDA warm-up, the baseline and the route pass without BusyVcpu. All other conditions match the December 27 run.

- Confirmed for this run: the official verdict is PASS. The next step is then repetition without load before BusyVcpu is dropped from functional tests.
- Refuted at the baseline: the native baseline reports transport errors and the route is not launched. BusyVcpu then remains a required laboratory condition, and the run says nothing about the route without load. Earlier v7 trials without load make this outcome likely: they reported 111-124 discontinuity flags per 48 kHz case.
- Refuted at the route: the baseline passes and the route fails. The telemetry then shows whether capture or playback was responsible.
- Not decided: a package, driver, WPR or endpoint check stops the run before the baseline.

#### Four-condition results and focused follow-up

`PcmWprProfiles-20261124-232733-f61656762ef64f0584a5d861fb53841b.zip` has SHA-256 `B9C420FDEE84059E264001057E161D5CFD7958E6E50F643A6AB3E96CB0C86FC9`. Independent decoding of the 561 files confirmed all 16 completed trials, nine acceptance failures, all default roles preserved, and twelve successful named starts and stops. All 117 position mismatches were −480 frames and flagged discontinuities. WAV correlation confirmed sequential PCM on both channels for 116. The final unresolved mismatch in `1-1-1-Off` had correlations of 0.712 and 1.000. One equal QPC value occurred in that trial, in addition to its regressions. All 8,200 size queries, 4,100 native acquisitions and 4,100 releases returned `S_OK`. All trials passed the separate content and capture checks.

| Condition | Acceptance | Discontinuities | QPC regressions | Mean PCM / arrival span (s) |
| --- | ---: | ---: | ---: | ---: |
| Off | 1/4 | 111 | 59 | 2.7125 / 2.49865 |
| Audio | 1/4 | 3 | 1 | 2.5125 / 2.49369 |
| CPU | 3/4 | 1 | 0 | 2.5100 / 2.49556 |
| Combined | 2/4 | 2 | 1 | 2.5150 / 2.49827 |

All 291 trial queries, including 149 in-stream queries, and the separate preflight query reported 156,250 × 100 ns with bounds of 5,000 and 156,250 × 100 ns. The query excludes a sustained change in the sampled system interval. Guest scheduling, individual timer delivery and host CPU states remain unmeasured by this API.

All twelve ETLs reported zero lost events and buffers and cover the full recorded audio windows. Audio and Combined matched all 2,011 native capture acquisitions and both voices' render release totals. All five post-start flags with Audio-provider coverage followed `RTREN_OUTPUT_IO_DEVICE_ERROR` and `BASE_OUTPUT_UNEXPECTED_BUFFER_COMPLETED` by 0.142-3.705 ms. The four CPU ETLs lack these audio providers and standalone DPC/ISR duration coverage. The remaining flag is confirmed by native CSV and WAV. Across the twelve ETLs, capture-thread median ready-to-switch times were 0.027-0.049 ms. There are no comparable untraced scheduler observations. Across in-stream windows, the traces contained 66 classic `PowerProcessorIdleState` events and 16 Audio Service `AcquirePdcTimerActivation` events. None of the decoded power/timer events fell within ±5 ms of the five exact audio flags. The decoded data do not provide a direct `TimerNotifyRT` delivery clock or host C-state measurements.

The actual guest File-mode XML has the same buffer counts and provider totals described above. All twelve traces contain CPU samples and frequency rundown values of 9,929 × 100 ns. Per-vCPU median sample spacing in the audio windows was approximately 1.025-1.050 ms. The last decoded CPU samples were about 21.26-22.36 s after the Probe stop request. `wpr -stop` returned 23.21-25.22 s after Probe process exit. The three later Off trials began 2.110, 2.126 and 2.173 s after the corresponding WPR stop command returned, approximately 4.78, 4.47 and 5.90 s after the last decoded CPU sample, and 26.10, 26.29 and 28.27 s after the prior audio stop request. Their discontinuity counts were 1, 0 and 9, versus 101 in the first Off trial. These observations motivate a controlled carryover comparison. The data cannot distinguish residual tracing, warm-up, the original capture shutdown procedure, or other time-dependent state. The CPU result shows that audio-specific providers are unnecessary for the observed improvement in this archive. Sampling, live scheduler behavior, virtual power behavior, and ETW load remain plausible contributors.

The first live two-second carryover run, `PcmWprCarryover2s-20261125-000836-3f5faad47f3f49a7998e0ecb54389f20.zip`, had a matching SHA-256 of `FECB645D15D9639C8025170A792FA77065A3D5C9D0B49F1F206FBB23FE72B62D`. The CPU primer passed with 120,480 frames in 251 packets. Its private cancellation returned zero, the default roles matched, and no session remained pending. The OFF target directory contains only timer samples. At 10 MHz QPC frequency, the primer exit-to-post-cancel sample was 1.0371587 s and the post-cancel sample-to-OFF guard was 1.3397316 s. The guard ran 376.8903 ms after the deadline, exceeding the allowed tolerance by 126.8903 ms before process creation. The former serialized path disposed the primer, cancelled WPR, classified timer samples, read packet/render CSVs, exported reports, ran the defaults check, and prepared the target. The old capture cannot attribute the second interval to individual operations. This incomplete arm gives no evidence about carryover.

Use `-CarryoverDelaySeconds 2` for the smallest follow-up. It tests two opposite-order pairs of `CPU → Off` versus `Off → Off` with 60 s of idle between arms and the same 48 kHz stimulus. Both arms use the same deadline from the primer exit observation and the same 250 ms tolerance. The corrected runner precreates trial directories, defers primer evidence to after the target or the abort, and launches the same read-only playback defaults query in both arms immediately after the primer exits. For the CPU arm that query can overlap the named `wpr -cancel`. The target requires successful cancellation for the CPU arm and a matching default-role snapshot for both arms. `trial-timing.csv` records QPC boundaries around preparation, cancellation, the defaults query and verification, timer queries, waiting, process creation and evidence processing. It also records Windows process timestamps for the launch and verifier lifetime. The target enforces the tolerance before issuing process creation and again at its return. A late creation is reaped and its result excluded. `carryover-targets.csv` records both QPC launch bounds and the separately measured audio start. Guest reliability at two seconds is not yet validated. If it still misses, three seconds is the next whole-second experimental condition suggested by the original 2.377 s observation. Select `-CarryoverDelaySeconds 3` explicitly, and use the new critical-path observations to assess whether it is adequate. Keep these results separate from two-second trials.

Compare target discontinuities, position deltas and PCM duration against arrival time within each pair. The result is informative when the controls reproduce the defect and the two pairs agree. If the short run suggests persistence, use separate `15` and `60` invocations to measure decay. The fixed idle interval is a control, with washout not yet validated. A null result applies to the no-merge procedure. The original 23-25 s save path would require a separate matched comparison if it remains a candidate explanation. The corrected handoff uses `C:\Test\Invoke-VMwareWprFollowUp-v2.ps1` beside the earlier script.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File 'C:\Test\Invoke-VMwareWprFollowUp-v2.ps1' -CarryoverDelaySeconds 2
```

Use `-IsolationProfile Sampling` separately when a stable reference can exhibit the defect. It runs two opposite-order pairs of the minimal `Reference` profile versus `Sampling`. Both use `ProcessThread` and `Loader` with matched file-mode collectors and no stacks or added providers. `Sampling` adds only `SampledProfile`. `-IsolationProfile Scheduling` substitutes `CSwitch` and `ReadyThread` in a separate comparison. No profile sets profiling or timer interval values. The script checks the loaded definitions, actual named active collectors, and Xperf event families and loss counters. An unintended event family, loss, or missing expected family invalidates the isolation result. Provide `xperf.exe` on `PATH` or via `-XperfPath` in the isolated guest. A result only under Sampling supports a sampling-linked mechanism. A result under both could reflect ETW pressure or multiple mechanisms. A quiet reference or incomplete coverage leaves the result inconclusive. Active custom profile coverage and effect size are not yet validated in VMware. [WPR system provider schema](https://learn.microsoft.com/en-us/windows-hardware/test/wpt/systemprovider) · [WPR active collector status](https://learn.microsoft.com/en-us/windows-hardware/test/wpt/wpr-command-line-options)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File 'C:\Test\Invoke-VMwareWprFollowUp-v2.ps1' -IsolationProfile Sampling
```

If the focused comparisons fail to distinguish a mechanism, direct WaveRT observations require explicit approval for a separate diagnostic build. In adapted `minwavertstream.cpp`, capture the existing QPC, notification interval, prior timestamp and remainder, 64-bit elapsed/expected boundaries, packet count before and after, linear byte position and write position at `TimerNotifyRT` around lines 1791-1814. Capture submitted packet, expected packet, signed modulo delta and result at `SetWritePacket` around lines 1023-1045, and returned count in `GetPacketCount` at line 1134. Record presentation frames/QPC in `MiniportStreamAudioEngineNode.cpp` `GetPresentationPosition` and `GetPositions` using the existing locked snapshot. Correlate with Probe QPC origin/frequency on the same guest. Use preallocated nonpaged per-stream bounded storage, for example 4,096 × 64-byte fixed records, a limited normal-reference prefix and late/anomalous records thereafter, an overflow counter, and post-stop retrieval at passive level. Reuse the existing lock/QPC samples where available, with no file I/O, ETW emission, allocation, new lock or clock requests in the callback. Measure overhead and run instrumentation-disabled and enabled controls with WPR off before interpreting any data. The previously observed unsigned 32-bit signature did not recur in this archive. Driver attribution remains not yet validated.

#### Earlier native diagnostics setup

Reanalysis of `PcmContinuityEvidence-20261124-224422.zip` (SHA-256 `239E14F243504B9C1B709602356A1B27D4EA232A10A75D9D5144FDC41A27E269`) used the raw fields from eight CSV files. It reproduced 3,327 rows, 1,006 empty reads, and 2,321 nonempty PCM packets. All runs negotiated stereo 48 kHz IEEE float32 and passed marker and capture checks. The transport results follow. The three times are PCM duration, first-to-last nonempty callback elapsed time, and position coverage including the last packet.

| Endpoint / rate / reader | PCM packets | Empty | Position mismatches | QPC decreases / repeats | Median advance / repeated-position callback interval (ms) | Duration / elapsed / coverage (s) |
| --- | ---: | ---: | --- | --- | --- | --- |
| Experimental / 48,000 / recorder | 327 | 238 | 97 × −480 | 45 / 1 | 1.804 / 15.291 | 3.270 / 2.492 / 2.300 |
| Experimental / 48,000 / ordered | 318 | 0 | 102 × −480 | 56 / 1 | 1.502 / 15.324 | 3.180 / 2.494 / 2.160 |
| Experimental / 44,100 / recorder | 318 | 274 | 103 × −480 | 49 / 0 | 1.525 / 15.348 | 3.180 / 2.509 / 2.150 |
| Experimental / 44,100 / ordered | 307 | 0 | 101 × −480 | 49 / 1 | 1.277 / 15.332 | 3.070 / 2.504 / 2.060 |
| Control / 48,000 / recorder | 232 | 221 | 2 × +480, +1440, +1920 | 0 / 0 | 10.120 / - | 2.340 / 2.489 / 2.430 |
| Control / 48,000 / ordered | 274 | 0 | None | 0 / 0 | 9.124 / - | 2.740 / 2.501 / 2.740 |
| Control / 44,100 / recorder | 273 | 273 | None | 0 / 0 | 9.163 / - | 2.730 / 2.495 / 2.730 |
| Control / 44,100 / ordered | 272 | 0 | None | 0 / 0 | 9.124 / - | 2.720 / 2.491 / 2.720 |

All 403 experimental position repeats carried `DATA_DISCONTINUITY` and accounted for every observed backwards or repeated QPC. Every experimental nonempty packet contained 480 frames, with no forward jumps. The control 48 kHz recorder had four positive jumps totaling 4,320 reported frames, two 960-frame packets, and a maximum nonempty callback interval of 115.202 ms. Ordered drain removed empty reads on both endpoints while preserving the characteristic experimental fault. The position and timestamp evidence cannot establish the captured sample content. The 15.3 ms median describes delivery to the capture callback. Initial buffering, engine processing, coalesced notifications, render starvation and guest scheduling can affect that delivery. The observed interval does not establish timer resolution or a 15.3 ms driver period.

The driver manifest pins SysVAD `d49bb7d72f3651952b2b6e4ad28d14fe2247eb69`. The upstream and adapted `EndpointsCommon/minwavertstream.cpp` allocate the timer with `EX_TIMER_HIGH_RESOLUTION` and arm a nominal 1 ms periodic timer in `SetState` on `RUN` when notifications are configured. `UpdatePosition` advances cyclic and linear byte positions by elapsed QPC time with fractional carry. `GetPosition` returns cyclic offsets, while `GetOutputStreamPresentationPosition` uses the presentation count and a QPC snapshot from `MiniportStreamAudioEngineNode.cpp`. `GetPacketCount` returns the accumulated notification counter under the position lock. In `TimerNotifyRT`, a late callback that crosses multiple intervals subtracts only one notification interval from the accumulated time and increments `m_llPacketCounter` once. For example, 25 ms elapsed with a 10 ms interval produces one notification and retains 15 ms for later callbacks, even though position advances using the elapsed time. This observable implementation detail is inherited from SysVAD and can temporarily separate packet counts from position after a delay. Its occurrence and contribution to the VMware traces are unverified. Before proposing a driver edit, correlate delayed callbacks, underruns and packet count with native loopback records. If that confirms a contract violation, evaluate advancing by completed packet boundaries under the same lock with only the fractional remainder and test on-time, late, pause and EOS cases. Notification semantics and `SetWritePacket` must remain consistent. [High-resolution timers](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/wdm/nf-wdm-exallocatetimer) · [WaveRT presentation position](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/portcls/nf-portcls-iminiportwavertoutputstream-getoutputstreampresentationposition)

Use `-CompareOrderedDrain -CompareNative` to run the same stereo marker workload through all three readers. Native capture activates Windows `IMMDevice`, `IAudioClient` and `IAudioCaptureClient` directly. It releases each nonempty packet on the same thread, records native next/read/release HRESULTs, flags, positions, QPC, wake reason and exact frame counts, and keeps empty reads out of continuity. The renderer is still the same NAudio shared-mode renderer. The native stream reports the endpoint's buffer and device periods plus PID and capture TID. Per-voice render request traces record source sample offsets, returned counts and start/end Stopwatch ticks. `origin_ticks`, `origin_utc` and Stopwatch frequency tie operation times and packet delivery to ETW without confusing native 100 ns QPC with raw Stopwatch ticks. `wake_result=1` is an event and `258` is a timeout. Keep the existing transport thresholds. First compare without ETW overhead, then repeat under `-CollectEtw` if needed. A polling comparison would change wakeup behavior and is deferred until these event-driven captures isolate it as the next variable. [WASAPI capture contract](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudiocaptureclient-getbuffer)

`-Sequence` runs a separate native test using two independent, smoothly interpolated deterministic code streams. Each render client writes only its own channel. The runner saves exact source-rate reference WAVs, the native captured WAV at the negotiated rate, and the packet alignment CSV. Alignment uses centered normalized correlation and a capture-rate reference model for each channel, with independent startup offsets. The capture-rate approximation is tested under synthetic resampling, mixing, gain and DC changes. The algorithm leaves low-confidence, silent or short packets unresolved. An advancing source offset with repeated metadata supports consecutive PCM. A repeated source block or a forward source gap with a strong match supports duplicated or missing content. The CSV retains per-channel findings so one source can disagree with the other. These classifications do not override native transport failures. Check the raw WAV and references for independent verification. All disk writes are after capture joins.

When `-CollectEtw` is requested, the runner saves the guest's actual `logman` provider inventory and WPR profile details. It uses the `Audio` and `CPU` profiles only when discovered. The host's read-only WPR inspection confirmed `Audio` includes context switches, ready-thread, DPC and interrupt keywords, and `CPU` includes scheduler and sampled CPU data. Host logman discovered Microsoft-Windows-Audio and scheduling-related providers but no named PortCls or PortClass provider. Actual guest profile/provider availability, ETL creation and PortCls coverage are still unverified. An unavailable named PortCls provider is reported instead of assuming coverage. The runner uses a private WPR instance, records start/stop UTC and status, and attempts to save its own ETL even if a case fails. Examine Audio Glitches, CPU Usage (Precise) and DPC/ISR views where the collected profile supports them. Compare native wake timing with render start/stop, engine events and scheduler delays. Run ETW only inside the designated guest. [WPR commands and named instances](https://learn.microsoft.com/en-us/windows-hardware/test/wpt/wpr-command-line-options)

Transfer `SmartQuietCinema-VMware-PCM-Native-win-x64.zip`, its SHA-256 sidecar, and `Copy-VMwarePcmProbeUpdate.ps1` through the existing VMware share. Verify the transfer script and ZIP against their independent SHA-256 values. Use a new destination `C:\Test\SmartQuietCinema-PCM-Native`. The defaults retain the existing signed extraction, independently recorded original ZIP digest and signer, and discovered read-only kit shares. Each case gets its own stdout and stderr files. Run the following single-line commands in the guest, using the supplied SHA-256 when prompted for the update.

```powershell
$copy = Join-Path (Read-Host 'Existing VMware share path') 'Copy-VMwarePcmProbeUpdate.ps1'; if ((Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash -ne (Read-Host 'Independent transfer script SHA-256')) { throw 'Unexpected transfer script.' }; powershell.exe -NoProfile -ExecutionPolicy Bypass -File $copy -SharePath (Split-Path -LiteralPath $copy) -ExpectedProbeSha256 (Read-Host 'Independent native ZIP SHA-256') -Destination 'C:\Test\SmartQuietCinema-PCM-Native'; if ($LASTEXITCODE -ne 0) { throw 'Transfer failed.' }
```

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File 'C:\Test\SmartQuietCinema-PCM-Native\Extracted\Invoke-VMwareProbeUpdate.ps1' -Check Pcm -CompareOrderedDrain -CompareNative -Repeat 2 -ExpectedProbeSha256 (Read-Host 'Independent native ZIP SHA-256'); if ($LASTEXITCODE -ne 0) { throw 'One or more experimental marker cases failed. Keep all evidence.' }
```

Use the same command with `-Check Control -ControlEndpointId '{0.0.0.00000000}.{87c87844-2978-4fbe-ba24-62d5ff2dbc96}'` for the VMware High Definition Audio Device. Run separate sequence cases with `-Sequence -CollectEtw` in place of the two compare switches, keeping both endpoints and both rates. WPR collection may require an elevated guest shell. To package all completed cases, use the following in the designated guest.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File 'C:\Test\SmartQuietCinema-PCM-Native\Extracted\Export-VMwarePcmEvidence.ps1'; if ($LASTEXITCODE -ne 0) { throw 'Evidence packaging failed.' }
```

### Earlier probe updates

The old probe required `PKEY_Device_InstanceId` in the MMDevice property store as its only way to reach the PnP tree. The key itself matched the SDK, but the read returned no value on four active render endpoints checked on the build host. The old code returned before calling Configuration Manager. The guest evidence identified the software devnode `SWD\MMDEVAPI\{0.0.0.00000000}.{230D41D0-1363-46A1-82FD-52807ECE0923}` with hardware ID `MMDEVAPI\AudioEndpoints`. Its `DEVPKEY_Device_Parent` identified the DevGen `ROOT\DEVGEN\{D5697EC0-5FAE-CB4C-AD7A-0D47A6EB58DA}` node with the exact experimental hardware ID. The guest did not record a separate read of the old MMDevice property.

The correction prefixes `SWD\MMDEVAPI\` to the complete opaque MMDevice ID, a device-instance naming convention observed on the tested Windows 11 systems. The probe neither parses the ID's internal parts nor accepts a friendly name as identity. It requires a present software devnode with the expected endpoint hardware ID, then uses `CM_Get_Parent` and looks for the exact experimental hardware ID, using ordinal case-insensitive comparison. The resolver uses Configuration Manager directly. An independent host check using `SetupDiOpenDeviceInfoW` and `SetupDiGetDevicePropertyW` found the same devnodes and parent IDs on all four host endpoints. The SDK `DEVPKEY_Device_HardwareIds` has type `DEVPROP_TYPE_STRING_LIST`. A null-buffer call supplies the byte count, and the second call must return the full double-NUL-terminated UTF-16 list. The host observed `CR_BUFFER_SMALL` (`0x1A`) during sizing and `CR_SUCCESS` (`0x0`) for locating, reading and finding parents. Malformed or unresolved identities fail closed. `list --diagnostics` and rejected `probe` requests identify the failing native operation and report `CONFIGRET` codes where available. [IMMDevice endpoint IDs](https://learn.microsoft.com/en-us/windows/win32/api/mmdeviceapi/nf-mmdeviceapi-immdevice-getid) · [Device property call](https://learn.microsoft.com/en-us/windows/win32/api/cfgmgr32/nf-cfgmgr32-cm_get_devnode_propertyw) · [Parent property](https://learn.microsoft.com/en-us/windows-hardware/drivers/install/devpkey-device-parent)

Build the user-mode ZIP from a clean checkout if another copy is needed. The publisher builds only VirtualAudioProbe, verifies each ZIP member and emits a SHA-256 sidecar and manifest.

```powershell
$output = Read-Host 'Unused output directory under an existing host directory'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File '.\SmartQuietCinema.Tools.VirtualAudioProbe\New-VMwareProbeUpdate.ps1' -OutputDirectory $output
```

Place the diagnostics ZIP, its `.sha256` sidecar and the transfer script in the existing VMware share. Verify the standalone transfer script against the independently supplied script digest. Use the independently supplied archive digest to copy and extract the ZIP to a new guest-local directory. Keep the original ZIP, its extraction and the current installed device. The update anchors the existing driver verification script to the original archive and calls it with `-RequireDriverLab` before running the updated probe. This includes the original probe smoke test and the original signature, catalog and payload checks.

```powershell
$copy = Join-Path (Join-Path '\\vmware-host\Shared Folders' (Read-Host 'Existing transfer share name')) 'Copy-VMwarePcmProbeUpdate.ps1'; if ((Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash -ne (Read-Host 'Independent transfer script SHA-256')) { throw 'Unexpected transfer script.' }; powershell.exe -NoProfile -ExecutionPolicy Bypass -File $copy -SharePath (Split-Path -LiteralPath $copy) -ExpectedProbeSha256 (Read-Host 'Independent continuity ZIP SHA-256') -Destination 'C:\Test\SmartQuietCinema-PCM-Continuity'; if ($LASTEXITCODE -ne 0) { throw 'Transfer failed.' }
```

The runner uses the diagnostic ZIP beside its extraction, the existing signed extraction at `C:\Test\SmartQuietCinema-VMware-GuestVerification\Extracted`, and the original ZIP beside that extraction. The original SHA-256 and signer thumbprint default to the first handoff. It uses a unique matching executable from the root of an existing VMware shared folder when no explicit kit path is supplied. Override `-DriverPackage`, `-DriverArchive`, `-DevGenPath` or `-SignToolPath` if the paths differ. The original verifier still checks signatures. Close other apps playing on the selected devices. Run the experiment first. The runner verifies exactly one experimental endpoint via hardware identity, then tests both source rates and reader variants even after a failed case.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File 'C:\Test\SmartQuietCinema-PCM-Continuity\Extracted\Invoke-VMwareProbeUpdate.ps1' -Check Pcm -CompareOrderedDrain -ExpectedProbeSha256 (Read-Host 'Independent continuity ZIP SHA-256'); if ($LASTEXITCODE -ne 0) { throw 'Experimental PCM cases failed. Keep all reports.' }
```

Run the separate control using the exact ID of the existing VMware High Definition Audio Device shown in the endpoint inventory. Copy the ID from that inventory. The control command requires a separate active render endpoint, never chooses a default endpoint on the operator's behalf, and cannot count as experimental acceptance. It uses the same two stereo sources, timing, event-driven capture, and acceptance checks. Keep the current default roles. The runner checks all three role IDs before and after each run and writes logs and CSVs to a new directory outside the extracted packages.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File 'C:\Test\SmartQuietCinema-PCM-Continuity\Extracted\Invoke-VMwareProbeUpdate.ps1' -Check Control -CompareOrderedDrain -ControlEndpointId '{0.0.0.00000000}.{87c87844-2978-4fbe-ba24-62d5ff2dbc96}' -ExpectedProbeSha256 (Read-Host 'Independent continuity ZIP SHA-256'); if ($LASTEXITCODE -ne 0) { throw 'Control PCM cases failed. Keep all reports.' }
```

Windows PowerShell 5.1 can surface native stderr as `NativeCommandError` when streams are merged under `$ErrorActionPreference = 'Stop'`. The original verifier deliberately calls the probe with an invalid command as a smoke test, so its usage line on stderr can accompany a successful verifier exit. The diagnostics runner launches processes with separate stdout and stderr files and uses each process's exit code. A Windows PowerShell 5.1 regression test exercised a benign stderr line with both zero and nonzero exit codes. Nonzero results remain failures. Retain both streams and `*-packets.csv` from each run.

### VMware live continuity evidence

#### Continuity trace follow-up

Recalculation from `PcmEvidence.zip` (SHA-256 `BBE2E8C231A0BA5ED24A33412A47023DB46FAF8C42AF29C03E6706DC095B2B8A`) covered 2,222 CSV records. It used raw `frames`, `position_frames`, `qpc_100ns` and `raw_flags_hex` and recomputed the adjacent position and QPC differences after excluding only zero-frame rows. All 1,043 empty rows reported zero position, QPC and flags. Every one of the 1,179 nonempty packets had 480 frames. All four streams captured stereo IEEE float32 at 48 kHz, so 480 frames is exactly 10 ms. Each verified the markers and kept all three default playback roles. The 44.1 kHz tests changed source rate, while the capture clock remained 48 kHz.

| Endpoint / source | Records | Empty | PCM packets | Old mismatches | Recomputed position deltas | Post-start discontinuities | QPC decreases / repeats | Native timestamp errors |
| --- | ---: | ---: | ---: | ---: | --- | ---: | --- | ---: |
| Experimental / 48,000 Hz | 546 | 225 | 321 | 449 | 108 × −480 | 108 | 52 / 1 | 0 |
| Experimental / 44,100 Hz | 590 | 275 | 315 | 549 | 101 × −480 | 101 | 55 / 2 | 0 |
| Control / 48,000 Hz | 544 | 272 | 272 | 543 | None | 0 | 0 / 0 | 0 |
| Control / 44,100 Hz | 542 | 271 | 271 | 541 | 1 × +480 | 1 | 0 / 0 | 0 |

Every experimental mismatch repeated the previous packet's start position and carried `DATA_DISCONTINUITY`. Every observed experimental QPC decrease and repeat was on one of those packets. Other repeated-position packets had increasing QPC. There were no positive experimental position deltas. The control's sole forward delta carried `DATA_DISCONTINUITY` and increasing QPC. A reported position repeated over a whole packet is evidence of a device-position discontinuity in the delivered stream. The packet metadata and periodic marker detections cannot establish that the PCM samples were duplicated. The flags continue to fail acceptance, and diagnostics retain both packets in the original order.

`AUDCLNT_S_BUFFER_EMPTY` is a success status with zero frames and undefined position and QPC outputs. The pinned NAudio `IAudioCaptureClient` preserves the native `HRESULT`, but `GetBufferLease` checks only failure codes and does not expose successful status codes to `WasapiRecorder.DataAvailable`. Its span length comes from the returned frame count. The old probe counted every callback, so an empty span updated both the continuity baseline and the CSV's QPC comparison. The new tracker counts empty reads separately, keeps their raw rows for diagnosis and excludes their metadata from all PCM and continuity state. A nonempty first packet at position zero is valid. Nonempty timestamp-error flags and observed QPC decreases or equal values are reported independently. Comparisons across a native timestamp-error packet are omitted because its clock values are unreliable, and the flag still fails acceptance. The past CSV does not establish an HRESULT for each empty row. [GetBuffer](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudiocaptureclient-getbuffer) · [Pinned NAudio lease](https://github.com/naudio/NAudio/blob/4f8889e2bd34c3978a25652c6c172fa1502ccba3/src/NAudio.Wasapi/CoreAudioApi/AudioCaptureClient.cs)

`WasapiRecorder` queries `GetNextPacketSize` before releasing the current lease. This can justify a controlled drain-order comparison, but the API documentation requires alternating `GetBuffer` and `ReleaseBuffer` and does not attribute these traces to the intervening size query. `-CompareOrderedDrain` runs the existing recorder and a separate worker that releases the current lease before the next size query and ends its drain on an empty read. It keeps the endpoint, source signals and rates, mix format, requested buffers, shared event mode, and use of NAudio's low-level COM wrapper. It changes the drain and stop signaling. If only the ordered reader improves, repeat the comparison before attributing the change to ordering. If the flagged repeats persist, the high-level recorder alone cannot explain them. A standalone native `IAudioCaptureClient` reader logging raw HRESULT, sizes and QPC, plus synchronized Audio Engine and PortCls ETW, would then isolate the remaining wrapper and driver boundary. [Pinned recorder loop](https://github.com/naudio/NAudio/blob/4f8889e2bd34c3978a25652c6c172fa1502ccba3/src/NAudio.Wasapi/WasapiRecorder.cs) · [GetNextPacketSize](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudiocaptureclient-getnextpacketsize)

The prepared WaveRT stream was compared with pinned SysVAD `d49bb7d72f3651952b2b6e4ad28d14fe2247eb69`. `GetPosition` queries QPC while holding the position lock and returns cyclic byte offsets. `GetOutputStreamPresentationPosition` calls `GetPresentationPosition`, which calls `GetPositions`, which derives a linear presentation frame count from bytes and pairs it with QPC under the same lock. `UpdatePosition` keeps fractional elapsed time and fractional byte displacement and advances linear and wrapped byte positions separately. `TimerNotifyRT` has a 1 ms timer tick, uses elapsed time and the requested notification interval, and increments the render packet counter once per qualifying callback. `RUN` refreshes QPC timestamps. Stop and pause handle timer and position state. SmartQuietCinema adds PnP and buffer-state gates, buffer validation, timer lifetime synchronization and teardown changes. The nominal position arithmetic and notification accounting are inherited from SysVAD. The loopback position is a capture-stream frame coordinate, not a WaveRT cyclic byte offset. Exact 480-frame repeats therefore identify one negotiated loopback packet quantum, not a direct driver counter or DMA-buffer wrap. The traces do not identify where Windows Audio Engine position correlation, WaveRT notification timing or virtualization scheduling diverged. No driver change is supported by the current evidence. [WaveRT cyclic position contract](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/portcls/nf-portcls-iminiportwavertstream-getposition) · [WaveRT presentation position contract](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/portcls/nf-portcls-iminiportwavertoutputstream-getoutputstreampresentationposition)

To distinguish repeated PCM from repeated metadata if the ordered comparison is inconclusive, render two independent, seeded, band-limited pseudo-random sequences with unique time windows at conservative levels. Capture the unprocessed mixed PCM and align each window to the known source sequence with normalized correlation that tolerates shared-mode resampling and gain. Compare the source sample offsets of adjacent windows and the confidence of each match. A source offset that advances while metadata repeats supports a metadata-only repeat. A repeated source interval across adjacent windows with a strong unique match supports PCM repetition. Compare the 48 kHz native-rate case first, then repeat at 44.1 kHz. Keep the same failed transport flags and thresholds during this independent content check.

#### Initial VMware runs

Both runs negotiated `WAVEFORMATEXTENSIBLE` stereo IEEE float32 at 48,000 Hz. Both gave 24 joint 125 ms marker windows (A=24, B=24), a longest joint run of 24, peak 0.160000, zero silent frames and zero stock-tone windows. The 44,100 Hz source run therefore exercised shared-mode conversion. The old output used one combined failure message even though marker detection passed.

| Source rate | Frames | Packets | Post-start discontinuity flags | Position mismatches | Timestamp-error flags | Exit |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 48,000 Hz | 144,960 | 554 | 53 | 503 | 0 | 1 |
| 44,100 Hz | 145,440 | 570 | 61 | 533 | 0 | 1 |

`IAudioCaptureClient::GetBuffer` reports an unsigned frame count and unsigned 64-bit positions for the first frame. QPC is already converted to 100 ns units. NAudio 3.3.0 passes the native flags and position bits through its callback, and the span length is the native frame count times block alignment in bytes. The old probe computed the correct expected position for ordinary valid values but counted both signs as gaps and discarded QPC. The new CSV records raw flags and timing, actual and expected positions, signed frame deltas, and callback arrival timing. Positive means the reported position advanced beyond the expected position. Negative means the packet started before the expected position. Both still fail acceptance and neither alone establishes sample loss or duplication. The trace preserves startup flags and unreliable timestamps. Post-start flags or explicit timestamp errors still fail independently. The trace and console report distinguish stream errors and data storage failures from marker and position results. Raw PCM is not written by this diagnostic. [GetBuffer contract](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudiocaptureclient-getbuffer) · [Buffer flags](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/ne-audioclient-_audclnt_bufferflags)

The experiment keeps the original 100 ms capture and 200 ms render requests, shared event synchronization, 250 ms lead-in and 2,500 ms requested overlap. The NAudio recorder waits for an event or a timeout of three capture-buffer requests and loops on `GetNextPacketSize` on its capture thread. It queries the next size before the current lease is disposed. This is an ordering detail to investigate if the traces suggest delayed drains; its effect has not been demonstrated. The player's separate workers use event synchronization. The probe copies packet PCM into preallocated storage and only stores value records in the callback. CSV formatting and I/O occur after shutdown. Compare arrival-time clusters, frame-count distributions and QPC deltas after factoring in the logged capture, play and stop requests. Compare the unflagged steady-state packets on both devices separately from the first packet and stream transitions. [Pinned NAudio recorder](https://github.com/naudio/NAudio/blob/4f8889e2bd34c3978a25652c6c172fa1502ccba3/src/NAudio.Wasapi/WasapiRecorder.cs) · [GetNextPacketSize contract](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudiocaptureclient-getnextpacketsize)

The adapted WaveRT stream starts a 1 ms timer in `RUN` when notifications are configured. `TimerNotifyRT` uses elapsed QPC and the notification interval, advances the packet counter once per qualifying callback, and records a PortCls underrun event if the write position has not updated. `UpdatePosition` carries both fractional milliseconds and fractional bytes and keeps separate linear and cyclic positions. `PAUSE` and terminal branches cancel the timer while position state is protected. Notification coalescing, position quantization and underruns are candidates to correlate with the two device traces and existing ETW evidence. The aggregate results do not establish a driver defect or justify a new driver build.

## Test 2 - Virtual endpoint

Use the self-contained probe from the verified extraction. Run these commands before and after installation when taking the defaults and endpoint inventory.

```powershell
& $probe self-test
& $probe defaults
& $probe list --diagnostics
```

Verify the defaults match the pre-install snapshot verbatim and select exactly one entry marked `SmartQuietCinema experiment`. Save its opaque MMDevice render ID. Inspect the endpoint's supported/default formats in the Windows Sound control panel. Source advertises stereo PCM16 at 44,100 and 48,000 Hz. Windows shared mode may negotiate another WASAPI representation. Establish that client initialization and stream start work with the first targeted `probe` run below. Keep its actual negotiated format in the run record even when marker validation fails.

## Test 3 - Real PCM

Stop other playback to the experimental endpoint. In the guest, run at both source rates, allowing each run to close cleanly. Use the endpoint ID recorded in Test 2.

```powershell
$endpointId = Read-Host 'Exact experimental render endpoint ID from the probe list'
& $probe probe $endpointId 48000
& $probe probe $endpointId 44100
& $probe defaults
```

The probe opens two independent shared render clients. Source A emits 688/1104 Hz (left/right), and source B emits 1424/1936 Hz. A separate WASAPI Loopback client must retrieve both with correct channel placement in at least four consecutive 125 ms windows, without discontinuities after startup, packet-position gaps, timestamp errors, malformed samples, or the stock 3000 Hz SysVAD marker. Save both exit codes, all marker and transport counts, source and capture rates, channels, encoding, bit depth, and any subtype. Check the longest consecutive run of marker windows and transport counters as the sequence evidence. Phase, resampling and gain may differ in the shared engine.

Repeat at each endpoint mix rate if the guest offers both in the experimental endpoint's **Default Format**. Changing that format is a separate manual guest action. Verify the capture rate from the output. A 44.1 kHz source run with 48 kHz capture only exercises conversion. For broader application coverage, repeat with an independent playback app explicitly routed to the virtual endpoint and verify that app's known PCM through an approved loopback capture. Physical leakage requires a separately monitored physical output. Endpoint listing and successful PCM delivery are separate acceptance checks. [WASAPI Loopback](https://learn.microsoft.com/en-us/windows/win32/coreaudio/loopback-recording) · [Probe marker validation](README.md#marker-validation)

## Test 4 - PnP lifecycle

Proceed after Tests 1-3 pass and the pre-install checkpoint and matching PDB are available. Perform one targeted operation at a time. Recheck binding, PnP status, defaults and reproducible PCM after every restart or reinstall.

1. Close all clients and restart the exact devnode with `pnputil.exe /restart-device $instanceId`. Record observable Stop and Start events. A reset of the endpoint alone does not establish which PnP requests ran.
2. Repeat with an explicitly selected WASAPI client held open beyond the operation. The current probe is bounded to a few seconds, so use a lab client that keeps its handle open until the operator closes it. Confirm invalidation or clean shutdown, then close that handle, reopen the endpoint and repeat Test 3. Repeat during both active playback and pause when available.
3. Test ordinary remove using the scoped cleanup procedure below, then recreate the ROOT devnode and repeat Tests 1-3. Use the newly reported instance ID.
4. For **Surprise Removal**, use the Windows Hardware Lab Kit **DF - PNP Surprise Remove Device Test (Reliability)** with the exact experimental devnode as its only target. It uses the EDT filter to send `IRP_MN_SURPRISE_REMOVAL` followed by `IRP_MN_REMOVE_DEVICE`. Require separate approval for the guest filter/test, the checkpoint and exact target identity. Run with a held-open client when the test setup can preserve that condition. Confirm the IRP sequence from the test log or guest kernel debugger. `DevGen /remove`, `PnPUtil /remove-device` and VM power-off alone do not establish Surprise Removal coverage. Leave it pending if an exact-target test is unavailable.

With an explicitly configured guest kernel-debugging session and the matching PDB, break at `SmartQuietCinemaVirtualAudio!PnpHandler`. At x64 function entry `!irp @rdx` shows the IRP passed as the second argument. Record the current PnP major and minor function, including `0x04` for STOP and `0x17` for SURPRISE_REMOVAL. Inspect the `StartDevice` callback to confirm startup, then repeat timing-sensitive tests without debugger pauses. [PortCls rebalance](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/implement-pnp-rebalance-for-portcls-audio-drivers) · [HLK Surprise Remove test](https://learn.microsoft.com/en-us/windows-hardware/test/hlk/testref/decf00f0-0eae-4768-b06b-85e9c0aaf7da) · [WinDbg !irp](https://learn.microsoft.com/en-us/windows-hardware/drivers/debuggercmds/-irp)

### Scoped cleanup

Close the clients. Confirm that the exact instance you recorded has the experiment's hardware ID. In the guest, remove only that instance.

```powershell
$deviceHardwareIds = (Get-PnpDeviceProperty -InstanceId $instanceId -KeyName 'DEVPKEY_Device_HardwareIds' -ErrorAction Stop).Data
if ($hwid -notin $deviceHardwareIds) { throw 'Refusing cleanup for a different adapter.' }
& $devgen /remove $instanceId
if ($LASTEXITCODE -ne 0) { throw 'DevGen did not remove the recorded devnode.' }
pnputil.exe /enum-devices /deviceid $hwid
```

For a device created with another approved enumerator, use `pnputil.exe /remove-device $instanceId` with the same exact hardware-ID check. Verify the experimental endpoint disappears and the playback defaults match the original snapshot. To remove its package, first verify in `pnputil.exe /enum-drivers` that the recorded `oem*.inf` maps to `SmartQuietCinemaVirtualAudio.inf` and the SmartQuietCinema provider. Check the installed driver fields in `pnputil.exe /enum-devices /drivers`, including disconnected devices. Only when there are no remaining bindings, run `pnputil.exe /delete-driver $publishedInf` with the exact manually recorded name. Leave any package that cannot be identified or removed safely. Avoid wildcard, forced, bulk, or subtree operations. [PnPUtil](https://learn.microsoft.com/en-us/windows-hardware/drivers/devtest/pnputil-command-syntax)

## Test 5 - Driver Verifier

After the basic guest tests and a separate explicit approval, create another guest checkpoint. Record existing Verifier settings. Use only the driver's exact SYS filename. Flags `0x0002003B` select Special Pool, Force IRQL Checking, Pool Tracking, I/O Verification, Deadlock Detection and DDI Compliance Checking. Confirm the selection and the only verified driver with `/querysettings` before restart.

```powershell
verifier.exe /querysettings
verifier.exe /flags 0x0002003B /driver SmartQuietCinemaVirtualAudio.sys
verifier.exe /bootmode oneboot
verifier.exe /querysettings
```

Restart the guest, inspect `verifier.exe /query`, and repeat the approved lifecycle and PCM cases. On a fault, follow the evidence procedure below before resuming. To end an active Verifier run explicitly, use `verifier.exe /reset` **inside the guest**, reboot and confirm `/querysettings`. For a boot loop use the one-boot policy, guest recovery/Safe Mode, or the known-good checkpoint. [Verifier command reference](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/verifier) · [DDI Compliance Checking](https://learn.microsoft.com/en-us/windows-hardware/drivers/devtest/ddi-compliance-checking)

## Optional application and DSP checks

Read Stage B status in `manifest.json`. If present, launch `Application\SmartQuietCinema.Maui.exe` from the full extracted folder as a normal guest user. Record OS build, start-up errors and audio device enumeration. The app carries local .NET, Windows App SDK and CRT files. Its ordinary WASAPI/DSP checks are independent of the experimental system audio route.

Use a supported original or synthetic IEEE Float WAV and an unused output path with the Test Bench.

```powershell
$bench = Join-Path $package 'AudioTestBench\SmartQuietCinema.Tools.AudioTestBench.exe'
$original = Read-Host 'Full path of original or synthetic IEEE Float WAV'
$processed = Read-Host 'Unused output WAV path'
& $bench $original $processed --interval 'sample:0:0.5'
```

## Evidence and recovery

Use the bundled diagnostics after each guest test. Select a new evidence directory outside the extraction.

```powershell
$evidence = Join-Path $env:TEMP ('sqc-evidence-' + [guid]::NewGuid().ToString('N'))
powershell.exe -NoProfile -ExecutionPolicy Bypass -File $verify -EvidenceDirectory $evidence
```

Use `-ProbeResultFile` and `-PnpResultFile` to include selected results. The script records guest and audio service configuration, the exact hardware-ID query, Driver Store identities, SetupAPI, System, Code Integrity and available audio channels. Copy these records through an approved offline evidence channel before restoring the VM.

Preserve the package manifest, exact SYS/PDB pair, test timestamps, ID and binding, probe output, Verifier settings, OS and CI settings, and debugger or HLK evidence. Copy these and any dumps to approved lab storage outside the guest disk before restoring a checkpoint. Export the System and Code Integrity logs, and retain SetupAPI logs and, when available, Kernel-PnP configuration events. The following commands write only to a new evidence directory selected inside the guest.

```powershell
$evidence = Join-Path $env:TEMP ('sqc-evidence-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $evidence
wevtutil.exe epl System (Join-Path $evidence 'System.evtx')
wevtutil.exe epl 'Microsoft-Windows-CodeIntegrity/Operational' (Join-Path $evidence 'CodeIntegrity.evtx')
Copy-Item -LiteralPath (Join-Path $env:SystemRoot 'INF\setupapi.dev.log') -Destination $evidence
Get-ChildItem -LiteralPath $env:SystemRoot -Filter MEMORY.DMP
```

After a BSOD, record the stop code, wait for the dump to complete when possible, copy the dump or recover it from a clone of the stopped guest disk, then restore the clean checkpoint. Kernel dumps can contain sensitive guest data. Analyze a copy in WinDbg with the exact private PDB and Microsoft symbols. Save the output of `!analyze -v`, `lmvm SmartQuietCinemaVirtualAudio`, and, during a Verifier test, `!verifier`.

```text
.symfix
.sympath+ <full path to the matching Symbols directory>
.reload /f
!analyze -v
lmvm SmartQuietCinemaVirtualAudio
!verifier
```

Record passed, failed and pending stages separately before any further rollout. Guest-only test signing, certificate trust and any firmware changes can be rolled back by restoring the clean pre-policy checkpoint. Confirm the recorded VM ID before restoring it. [Code Integrity events](https://learn.microsoft.com/en-us/windows-hardware/drivers/install/code-integrity-event-log-messages) · [Analyze a kernel dump in WinDbg](https://learn.microsoft.com/en-us/windows-hardware/drivers/debugger/analyzing-a-kernel-mode-dump-file-with-windbg)
