# Virtual Audio PCM Proof of Concept

This experiment tests whether the Windows Audio Engine provides the real shared render mix through standard WASAPI Loopback on a SmartQuietCinema render-only WaveRT endpoint. The driver and probe appear in the solution's `Experimental` folder.

## Source and topology

The native project adapts Microsoft's [SysVAD at revision d49bb7d72f3651952b2b6e4ad28d14fe2247eb69](https://github.com/microsoft/Windows-driver-samples/tree/d49bb7d72f3651952b2b6e4ad28d14fe2247eb69/audio/sysvad). The upstream Microsoft Public License is reproduced in [LICENSE.SysVAD.txt](LICENSE.SysVAD.txt). The preparation step archives tracked source from that revision and keeps upstream notices in the generated files.

- `SmartQuietCinema.VirtualAudio.vcxproj` builds the pinned PortCls/KMDF adapter, topology, WaveRT miniport and stream code. The retained WaveRT implementation allocates and maps the engine's cyclic buffer and advances position and notifications from the sample's software clock.
- `minipairs.h` adapts the speaker topology and two-pin Render3 layout. The one system render sink goes through the DAC topology node to the bridge. One kernel system pin instance is exposed for the Windows engine to mix shared clients. There are no capture, KS loopback, offload, sideband, or APO registrations.
- `Prepare-SysVad.ps1` stages source in the ignored `obj/SysVAD` directory. Its adaptations remove capture filter registration, reject capture stream creation, replace the upstream capture sine write with silence, and remove the registry setting that could enable render dumps. Sideband volume and mute use the same feature guards as the upstream miniport header. The render sink consumes the buffer without sending it to hardware.
- `SmartQuietCinemaVirtualAudio.inx` defines the package and explicit-render endpoint. Hardware ID is `ROOT\SmartQuietCinemaVirtualAudio`, service is `SmartQuietCinemaVirtualAudio`, and the device description is `SmartQuietCinema Virtual Audio (Experimental)`. It sets `PKEY_AudioDevice_NeverSetAsDefaultEndpoint` to `0x104` (render flow, Communications role), so the endpoint can become the default output but not the default communications device. The earlier v7 and v8 packages used `0x105`, which also excluded the Console role. The project owner accepted the `0x104` configuration (package v7.1) in the VMware guest on December 28, 2026. The property has no automatic-only mode: Windows can select a new endpoint by itself during installation. Confirm the actual default IDs before and after a laboratory installation and test.
- `SmartQuietCinema.Tools.VirtualAudioProbe` is an independent .NET 10 console project using `NAudio.Wasapi 3.3.0`. It opens one capture and two shared render clients using a caller-supplied MMDevice render ID. Before opening a stream, it requires an active render device and the exact experimental hardware ID in its PnP ancestry. A friendly name, a missing identity, and a physical endpoint are insufficient.

The miniport advertises stereo PCM16 with a 4-byte frame at 44,100 and 48,000 Hz, with 48,000 Hz as the proposed default. The x64 experimental INF keeps the upstream Windows 11 build 22621 floor. Windows 10, ARM64, multichannel, compressed audio, hardware offload, and a KS capture or loopback pin are outside this package. The probe requests stereo float32 at either source rate. It reads the recorder's actual mix format and accepts stereo PCM16, PCM24, PCM32, or float32, including matching extensible subtypes. The source rate printed by the probe is distinct from the capture rate. A 44.1 kHz source with a 48 kHz capture exercises shared conversion, not a 44.1 kHz endpoint mix.

Without a driver loopback pin, [Microsoft documents](https://learn.microsoft.com/en-us/windows/win32/coreaudio/loopback-recording) that WASAPI can obtain a copy of the engine mix. Whether this topology delivers that PCM on the selected Windows build remains a laboratory result. A successful driver build, endpoint listing, or a moving output meter is insufficient evidence.

## Prepare and build

Use a Windows host with the .NET 10 SDK or a compatible later SDK, Git, Windows PowerShell 5.1, and `tar.exe`. The driver additionally requires Visual Studio C++ tools and a matching SDK and [WDK](https://learn.microsoft.com/en-us/windows-hardware/drivers/download-the-wdk) with the `WindowsKernelModeDriver10.0` MSBuild toolset and InfVerif. A partially cloned source checkout may require Git access to read deferred objects. The driver maps to x64 and is excluded from the default Debug and Release solution builds. Build it explicitly after staging SysVAD. Driver build steps do not deploy or sign the driver.

From the repository root:

```powershell
$revision = 'd49bb7d72f3651952b2b6e4ad28d14fe2247eb69'
$upstream = Join-Path $env:TEMP ('sqc-sysvad-' + [guid]::NewGuid().ToString('N'))
git clone --depth 1 --filter=blob:none --sparse --revision=$revision https://github.com/microsoft/Windows-driver-samples.git $upstream
git -C $upstream sparse-checkout set audio/sysvad
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\SmartQuietCinema.Driver.VirtualAudio\Prepare-SysVad.ps1 -SourceCheckout $upstream
# Run the native build from the matching WDK developer shell.
MSBuild.exe .\SmartQuietCinema.Driver.VirtualAudio\SmartQuietCinema.VirtualAudio.vcxproj /t:Build /p:Configuration=Debug /p:Platform=x64 /p:WindowsTargetPlatformVersion=10.0.28000.0
dotnet build .\SmartQuietCinema.Tools.VirtualAudioProbe\SmartQuietCinema.Tools.VirtualAudioProbe.csproj
$probe = '.\SmartQuietCinema.Tools.VirtualAudioProbe\bin\Debug\net10.0-windows10.0.19041.0\SmartQuietCinema.Tools.VirtualAudioProbe.dll'
dotnet $probe self-test
dotnet $probe list
dotnet $probe defaults
```

Stop on any failed command. Move an incomplete or older generated staging directory aside before preparing SysVAD again. The script applies `SysVad-Preflight.patch`, `SysVad-AdapterOwnership.patch`, and then `SysVad-TimerBoundaries.patch` after the existing transformations. It writes `Prepared-v7.txt` after every adaptation succeeds. An older stamp is insufficient for this build. Keep the pinned upstream checkout for reproducibility. Run [InfVerif](https://learn.microsoft.com/en-us/windows-hardware/drivers/devtest/infverif) on the generated INF.

The adapter omits the SysVAD demonstration that temporarily registers the current PnP thread and immediately removes it. The render stream uses a timer for WaveRT notifications and does not own a streaming thread or interrupt. The v7 adaptation (`SysVad-TimerBoundaries.patch`) makes `TimerNotifyRT` advance the packet counter by every notification boundary crossed since the last completion. Upstream advanced it by at most one per callback, so a timer firing coarser than the notification interval left the counter behind the time-based linear position. `SmartQuietCinema.Tests/WaveRtStreamClockModelTests.cs` replays both behaviors in user mode. Whether this resolves the VMware PCM transport defect is **Not yet validated**. Endpoint registration and ETW discovery are retained. The WDK annotates `ResourceSet` as non-null for both resource manager methods. Microsoft documents `NULL` as the required reserved value. See [AddStreamResource](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/portcls/nf-portcls-iportclsstreamresourcemanager-addstreamresource) and [AddStreamResource2](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/portcls/nf-portcls-iportclsstreamresourcemanager2-addstreamresource2).

### Visual Studio integration and the WDK payload

Visual Studio can discover `WindowsKernelModeDriver10.0` from its WDK extension and still lack the kit files. The extension version identifies the IDE integration. Check the actual WDK content root and build folder in the MSBuild diagnostic log. For the selected SDK build, the kit must supply `Include/<version>/km/portcls.h`, `Include/<version>/km/wdm.h`, `Lib/<version>/km/x64/portcls.lib`, the matching `build/<version>` files, and InfVerif.

The verified environment uses Visual Studio 2026, SDK build 28000, and full WDK `10.0.28000.3231`. In this kit, `InfVerif.exe` is under `Tools\10.0.28000.0\x64` and `Inf2Cat.exe` is under `bin\10.0.28000.0\x86`. The project targets Windows 11 build 22621 at compile time and in the INF. Inf2Cat uses `10_NI_X64`, `10_GE_X64`, and `10_25H2_X64` for Windows 11 22H2, 24H2, and 25H2, respectively. See [Windows Driver Kit](https://learn.microsoft.com/en-us/windows-hardware/drivers/download-the-wdk) and [Inf2Cat](https://learn.microsoft.com/en-us/windows-hardware/drivers/devtest/inf2cat).

The Debug x64 build writes the SYS, stamped INF, and unsigned CAT together under `bin/x64/Debug/SmartQuietCinema.VirtualAudio`. Treat the binary, INF validation, catalog generation, and signature as separate checks. Verify the package signature on the laboratory system before deployment. See [driver signing options](https://learn.microsoft.com/en-us/windows-hardware/drivers/dashboard/driver-signing-offerings).

## Static analysis

See [Static analysis findings](STATIC-ANALYSIS.md) for the MSVC/WDK ruleset, warning registry, startup resource-list contract, and WaveRT ownership and notification constraints.

## Marker validation

Two independent render clients emit continuous deterministic, low-level signals. Source A uses 688 Hz on left and 1104 Hz on right. Source B uses 1424 Hz on left and 1936 Hz on right. The probe starts event-driven loopback first and captures both sources during a bounded overlap. The callback copies packets into preallocated memory and records frame counts, silence flags, discontinuities after startup, timestamp errors, and position gaps.

The analyzer projects Hann-windowed 125 ms chunks onto the marker frequencies at the actual capture rate. Four consecutive windows must contain both sources in the correct stereo channels. Projections allow gain and phase changes and require the expected frequency to exceed opposite-channel leakage. A fixed unrelated tone cannot satisfy all four projections. Significant energy at the pinned SysVAD default loopback tone of 3000 Hz also fails, even alongside the markers. The command reports no frames and captured silence separately, rejects malformed or truncated capture and nonfinite samples, and fails on observed transport errors. This is a controlled test for recognizable PCM and channel placement, with no bit-exact comparison. Keep other audio off the test endpoint while probing.

## Offline VM validation

Use the [offline VM validation runbook](HYPER-V-VALIDATION.md) to build a fresh VMware Workstation Pro or Hyper-V lab package and sign it with a selected certificate. It covers exact ROOT devnode creation and cleanup, PCM acceptance, PnP lifecycle, Driver Verifier and dump recovery.

The offline bundle starts from a fresh v7 SysVAD staging tree. It includes the INF, SYS and CAT, the self-contained probe and PCM sources, guest verification, and optional self-contained MAUI and Audio Test Bench. The ZIP records SHA-256 for its payload files. Keep the matching driver PDB and build logs on the host. DevGen and SignTool come from the separately authorized guest kit. The unsigned output is for offline review. Use [VMware guest verification mode](HYPER-V-VALIDATION.md#sign-on-the-host-and-verify-trust-in-vmware) to sign on the host without changing its trust stores. The VMware lab verified driver start, hardware-based endpoint identification and live stereo marker delivery at both source rates with playback roles preserved. Both runs failed continuity acceptance. Use the [separate PCM diagnostics update](HYPER-V-VALIDATION.md#continue-the-existing-vmware-run-with-the-probe-update) to collect packet traces and a control comparison. PnP with open streams and Driver Verifier remain **Not yet validated**. See the [lifecycle analysis](STATIC-ANALYSIS.md#adapter-ownership-and-terminal-pnp) for the validated source and mock behavior.

If the driver is missing, the probe exits with code 1 before stream creation. A missing ID or invalid rate returns 2. The self-test, list, and defaults commands open no audio streams.

### Explicit routing preflight

Use a current user-mode Probe build in the designated guest. `route-check` verifies an active hardware-identified SmartQuietCinema render source and a distinct active HDA render destination. Unknown hardware, a repeated endpoint ID or incompatible shared mix format fails the check. The first bridge is scoped to 48 kHz stereo IEEE float32 with left/right order and requires no format conversion. This check queries the shared mix formats without initializing audio streams or changing default roles. It does not establish capture/render clock stability, device-loss recovery, or successful end-to-end PCM playback.

```powershell
& $probe route-check '{0.0.0.00000000}.{71dc18fb-d21f-44d6-9b37-d8b333de502c}' '{0.0.0.00000000}.{87c87844-2978-4fbe-ba24-62d5ff2dbc96}'
```

The example IDs are from the reviewed v7 evidence. Obtain current IDs with the probe's `list` command when binding or installing a device changes. The preflight and the bounded capture–DSP–render session (`route-run`) ran in the guest on December 9, 2026. The preflight selected one source and one HDA target, and the route failed acceptance; see [the result](HYPER-V-VALIDATION.md#route-validation-result-december-9-2026). A run on December 27, 2026 with BusyVcpu and a 3000 ms HDA warm-up [passed](HYPER-V-VALIDATION.md#route-validation-result-december-27-2026). See the [v7 review and follow-up](HYPER-V-VALIDATION.md#independent-v7-source-review-and-next-routing-milestone).
