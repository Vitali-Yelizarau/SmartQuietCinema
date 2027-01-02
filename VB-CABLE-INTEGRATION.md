# VB-CABLE Integration

Results of Task #016.1: the official package, its installer, the read-only diagnostics of the application, and the architecture for a later installation and recovery. Nothing in the project installs, repairs, enables or removes VB-CABLE today.

- Distribution and licensing: [VB-CABLE-LICENSING.md](VB-CABLE-LICENSING.md)
- Approved requirements for an installer: [INSTALLER-REQUIREMENTS.md](INSTALLER-REQUIREMENTS.md)
- Use of VB-CABLE by the processing: [README.md](README.md#virtual-audio-devices)

Statements are marked as **verified** (seen in a primary source or measured), **reported** (stated in the official forum by users) or **unknown**.

## The Official Package

Verified on January 2, 2027. The package was downloaded from the official address, extracted to an isolated folder and examined without starting anything.

| Property | Value |
| --- | --- |
| Address | `https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack46.zip`, linked as the current package on [the VB-CABLE page](https://vb-audio.com/Cable/) |
| Size, server date | 1324680 bytes, October 31, 2026 |
| SHA-256 | `bc44e8974191a5a2427d6c979e2dab08dbb09925f3f435dfa2f0ba3e45b6eb90` |
| Checksum of the manufacturer | None is published. The value above was calculated locally. It proves that a copy is unchanged, not where it came from. Only the digital signatures prove the origin. |
| Driver for Windows 10 and 11 | 3.5.2.0 of October 31, 2026, sections for x64 and Arm64 from build 16299 on |
| Drivers for Windows XP to 7 | 1.0.3.5 of September 2, 2014, x86 and x64 |
| Setup | `VBCABLE_Setup_x64.exe` 2.1.5.8 for 64-bit Windows, `VBCABLE_Setup.exe` 2.1.5.7 for 32-bit Windows. Both demand administrator rights in their manifest. There is no separate Arm64 program. |

Contents (31 files): 8 INF files, 9 drivers (`.sys`), 8 catalogs (`.cat`), 3 programs, 2 icons and `readme.txt` with the license agreement.

### Signatures

| Files | Signature |
| --- | --- |
| `vbaudio_cable64_win10.sys`, `vbaudio_cable64arm_win10.sys`, `vbMmeCable64_win10.inf` | No own signature, but valid through the catalog `vbaudio_cable64_win10.cat`. All three are members of it. |
| `vbaudio_cable64_win10.cat` | Microsoft Windows Hardware Compatibility Publisher, chain to Microsoft Root Certificate Authority 2010, time stamp October 31, 2026. Windows lists the package as attested. |
| Older drivers and catalogs | Own signature of Vincent Burel (VeriSign), SHA-1, time stamped. Valid, because the time stamp is from the lifetime of the expired certificate. |
| The three programs | BUREL VINCENT Entrepreneur individuel (GlobalSign EV Code Signing), SHA-256, time stamped. The certificate of both setup programs expired in June 2025, the signature stays valid because of the time stamp. |

Consequences: a driver without an embedded signature is not invalid, and an expired certificate alone is no error. A check has to use the catalog and the time stamp, like `WinVerifyTrust` does.

## Installer Behavior

### Documented and reported

| Question | Answer | Source |
| --- | --- | --- |
| Folder | All files have to be extracted to a local folder first. Started from the ZIP archive, the setup reports a missing INF file. | Verified: manual, forum |
| Rights | Administrator. | Verified: manual, manifest |
| Removal | The same setup program. If VB-CABLE is installed, it offers the removal instead of the installation. | Verified: manual |
| Restart | Necessary after the installation and after the removal. | Verified: readme, manual |
| Duration | The window can look frozen for a few seconds. | Verified: readme |
| Silent installation | `-i -h`, except the security dialog of Windows | Reported: [1764](https://forum.vb-audio.com/viewtopic.php?t=1764), [1766](https://forum.vb-audio.com/viewtopic.php?t=1766), [1909](https://forum.vb-audio.com/viewtopic.php?t=1909) |
| Silent removal | `-u -h` | Reported: [1764](https://forum.vb-audio.com/viewtopic.php?t=1764). Another user saw an empty dialog with `-u`, probably without administrator rights: [1235](https://forum.vb-audio.com/viewtopic.php?t=1235) |
| Meaning of the options | `-h` hides the window, `-i` installs, `-u` removes | Verified only for **Voicemeeter**, in the section "Command Line Installation" of its [manual](https://vb-audio.com/Voicemeeter/Voicemeeter_UserManual.pdf). The manual of VB-CABLE mentions no options. |
| Security dialog of Windows | The author writes that a driver cannot be installed without asking the user. | Verified as his statement, 2023 and 2024 |
| Default devices | Windows can select the new device as the default one, and the setup has no option against it. | Verified: manual. Observed in Task #014.1D |

So the licensing page permits a silent deployment, but VB-Audio documents no command line for VB-CABLE. The options are plausible, because they come from the same manufacturer and users confirm them, but they are no documented interface.

### Unknown

- Exit codes, and whether the process waits for the end of the installation or starts another process.
- Behavior of `-i` when another version or the same version is installed, and of `-u` when nothing is installed.
- A silent repair. No option is mentioned anywhere.
- Whether an interactive desktop is necessary with `-h`, and what happens when the user refuses the dialog of Windows. One report mentions an "Unknown Error" in the window.
- Whether the dialog of Windows still appears for the current package, whose catalog comes from Microsoft. The reports are older than this driver.
- Whether the setup starts a restart by itself, and whether it writes a log.
- Whether the setup removes the driver package from Windows, or only the device.

### Procedure for a later validation

Only in an isolated virtual machine with a snapshot, after a separate approval by the project owner. No other option than the ones above may be tried.

1. Clean Windows with the verified package in a local folder. Record the diagnostics, all six default roles, and the list of processes.
2. Start `VBCABLE_Setup_x64.exe -i -h` from an elevated process. Record the dialogs, the child processes, the duration, the exit code, and the diagnostics before and after a manual restart.
3. Repeat with an installed VB-CABLE, and once with a refused dialog of Windows, if it appears.
4. Start `-u -h`, and record the same before and after the restart, including the remaining driver package.
5. Repeat from a process without administrator rights, and with a cancelled UAC dialog.

Decision: a silent installation is used only if the exit code and the independent diagnostics agree in every case. Otherwise the installer opens the visible setup, and the user confirms it there.

## Existing Detection

The audit changed nothing in the accepted detection and routing.

| Part | Rule | Limit |
| --- | --- | --- |
| `EndpointIdentity` | Follows the device tree from an endpoint to its adapter and compares the exact hardware ID. | Works only for active endpoints, because Windows removes the software device of a disabled endpoint. |
| `VirtualEndpointReader` | Form factor `Speakers` separates CABLE Input from CABLE In 16ch. Version from `DEVPKEY_Device_DriverVersion`. | |
| `VirtualEndpointSelector` | Version 3.5.2.0 or later, exactly one CABLE Input, 48 kHz stereo. | |
| `WindowsAudioDeviceEnumerator` | Lists active playback endpoints. | A missing driver, a disabled device, a disabled endpoint and a device problem all become `VirtualEndpointMissing`. |
| Recording side | CABLE Output is only examined for recording sessions during an activation. | A disabled CABLE Output is not noticed. Processing does not need it. |

There is no duplicated identity rule: the new diagnostics use the same hardware ID, form factor and minimum version. The detection does not check the provider of the driver; the diagnostics report a different one.

**CABLE Input and CABLE In 16ch** are two playback endpoints of one device with one driver and one recording endpoint. The first has up to eight channels, the second up to sixteen, and the manual says that both cannot be used at the same time. Only CABLE Input is captured. Drivers before 2024 do not have the second one, so its absence is only a remark.

## Diagnostics

| Project | Type | Task |
| --- | --- | --- |
| Core | `VbCableInventory` | What was found, without IDs and names |
| Core | `VbCableEvaluator` | The rules for the overall state. No Windows function, same result for the same inventory |
| Core | `VbCableDiagnostics` | Background thread, time limit of 15 seconds, cancellation, one inspection at a time |
| Core | `VbCableLog` | Explains an unusable VB-CABLE in the log with `AUD-008` |
| Platform.Windows | `WindowsVbCableInspector` | Identity rules, independent of the native functions |
| Platform.Windows | `WindowsDeviceSource`, `DeviceQueryNative` | The reading functions of Windows |
| Platform.Windows | `WindowsVbCable.CreateDiagnostics` | The entry for the application, the tool and a later installer. It does not depend on MAUI |
| Tools | `SmartQuietCinema.Tools.VbCableDiagnostics` | Console report and JSON |

The sources of information are the Configuration Manager (devices, problem code, version, provider, `DEVPKEY_Device_IsRebootRequired`), MMDevice (endpoints in all states), SetupAPI (driver packages of the sound class), the service manager (`AudioEndpointBuilder`, `Audiosrv`) and three registry marks of a pending restart. Nothing starts a process, opens an audio stream or needs administrator rights. A test compares the native imports with a list of permitted functions.

The application starts an inspection only when the virtual device becomes unusable, in the background and only for the log. The interface and the decisions of the routing do not use it yet.

### Identity rules

- The exact hardware ID `VBAudioVACWDM`, ignoring case. Every INF file of the package uses it.
- Never a display name. Renamed endpoints and localized names have no influence.
- An endpoint belongs to VB-CABLE if its device does. For active endpoints this is the documented parent in the device tree. For others only an undocumented property of the endpoint contains the instance ID of the device. It is used only as a pointer: the named device must exist and have the exact hardware ID. If a later Windows does not have the property, such endpoints count as unattributed and make the result uncertain.
- Present devices of the provider "VB-Audio..." with other hardware IDs are counted as other products. This covers VB-CABLE A, B, C and D, Hi-Fi Cable and Voicemeeter without a list of their IDs, which was not verified.

### States

| State | Condition | Recommendation |
| --- | --- | --- |
| `Usable` | One device without a problem, version 3.5.2.0 or later, CABLE Input and CABLE Output active | `None` |
| `NotInstalled` | No device, no record and no package, and both lists were read completely | `OfferInstallation` |
| `PackageWithoutDevice` | Driver package, but no present device | `OfferRepair` |
| `DeviceDisabled` | Problem code 22 | `EnableDevice` |
| `RestartRequired` | Problem code 14, or Windows reports it for this device | `RestartWindows` |
| `DeviceProblem` | Any other problem code | `OfferRepair` for 1, 18 and 28, otherwise `ReviewManually` |
| `PossiblyIncompatible` | Older or unknown version, or x86 | `ReviewManually` |
| `PlaybackEndpointMissing`, `RecordingEndpointMissing` | The device works, one endpoint does not exist | `InspectAgain` |
| `IncompleteInstallation` | The device has no endpoint, or only a record of a removed device exists | `InspectAgain`, `ReviewManually` |
| `EndpointDisabled` | CABLE Input or CABLE Output is disabled in the sound settings | `EnableEndpoint` |
| `AmbiguousIdentity` | Several devices or inputs, or another provider | `ReviewManually` |
| `InsufficientPermissions`, `InspectionFailed` | The devices could not be read, or the time was exceeded | `InspectAgain` |
| `Unknown` | An important part is missing, something disappeared during the inspection, or the audio services do not run | `InspectAgain` |

- The rows are checked from doubt to certainty and from cause to consequence, so a disabled device is never reported as missing endpoints.
- `Confirmed`, `Likely` and `Uncertain` describe the reliability. Missing endpoints are at most `Likely`, because Windows creates them some time after the device.
- A recommendation never authorizes anything. `OfferInstallation` is only possible for a confirmed absence. Every later function has to ask the user.
- `InspectAgain` for missing endpoints: a repair may be offered only if the result is the same after a restart.
- `IsUsableForProcessing` uses the conditions of the routing. It can be true for `RecordingEndpointMissing` or a disabled CABLE Output.

### Restart

| Kind | How it is recognized | Attribution |
| --- | --- | --- |
| Demanded by the manufacturer | Documented after installation and removal | Only known by a program that has started the setup itself |
| Reported by the setup | Unknown, see above | |
| Required for the device | `DEVPKEY_Device_IsRebootRequired` or problem code 14 | Certain, state `RestartRequired` |
| Windows in general | Three registry marks | None. Only the remark `UnattributedRestartPending`, never a state |
| Delay after a start | Missing endpoints that appear later | `Likely` and `InspectAgain` |
| Audio services | They do not run | `Unknown` |

Windows does not remember that VB-CABLE was installed and not restarted yet. A later installer therefore needs its own record with the time of the last start of Windows. The diagnostics create no such record and do not guess.

### Limits

- Only one computer was inspected, with one healthy installation. All other states come from simulated inventories.
- The inspected computer has no disabled endpoint of VB-CABLE. That Windows removes the software device of a disabled endpoint, and that the property remains, was seen on other devices there.
- The driver packages come from the list of the setup functions. Windows may cache this list on the disk when the program runs with administrator rights. Run the tool without them.
- A hanging function of Windows cannot be interrupted. Its thread stays until Windows answers, but no second one is started.
- Packages cannot be read in a 32-bit process. Then an absence is never confirmed.
- Arm64 is supported by the package, but was never tested by this project.

## Diagnostic Tool

```powershell
dotnet run --project SmartQuietCinema.Tools.VbCableDiagnostics
dotnet run --project SmartQuietCinema.Tools.VbCableDiagnostics -- --json "new-file.json"
```

It uses the component of the application and has no command that changes anything. It does not start the application and does not touch its log or settings. `--json` refuses an existing file. Exit codes: 0 usable, 1 not usable, 2 undetermined or not written, 3 wrong arguments. The report contains no device IDs, no names of other devices and no paths.

### Acceptance

On January 2, 2027 the project owner accepted the diagnostic package v1 on one computer with a working VB-CABLE, without administrator rights and without a UAC dialog:

- State `Usable`, confidence `Confirmed`, recommendation `None`, usable for processing. Version 3.5.2.0, problem code 0, all three endpoints active, no restart required for the device.
- The pending restart of Windows was reported separately as `UnattributedRestartPending`.
- Exit code 0 with and without `--json`. A second request for the same file was refused with exit code 2, and the existing file stayed identical byte for byte.
- The sound settings of Windows stayed unchanged.

The acceptance covers this one healthy state. All other states come from simulations.

## Architecture for a Later Installation and Recovery

A design only. Nothing of it exists, and every part needs its own approval.

1. **Archive.** The unchanged ZIP of the manufacturer is installed in the protected program folder, where only administrators can write. Its version, size and SHA-256 are constants of the signed application, so each release is tied to one package. No automatic download. A new package needs a new release, with a new validation.
2. **Consent.** The user sees what VB-CABLE is, who made it, the license, the consequences and the restart before the UAC dialog. Refusing is a normal result: the application is installed, and processing stays unavailable.
3. **Helper.** The application stays without administrator rights. A small separate program with a fixed task (install or remove, no path and no free arguments) is started with `runas`. A cancelled UAC dialog (`ERROR_CANCELLED`, 1223) is reported as a decision of the user and not as an error.
4. **Verification by the helper itself**, because the calling process is not trusted: a named mutex against simultaneous operations; the archive opened without sharing for writing; its SHA-256; a new folder with a random name below a folder that only administrators can write; only the expected file names, without paths, links or additional files; then `WinVerifyTrust` for the setup and the expected publisher, and the catalog for the driver and the INF file. All files stay open without sharing for writing until the setup has started, so nobody can replace them in between.
5. **Protection of the user's sound.** All six default roles are recorded before the setup and restored by the rules in `INSTALLER-REQUIREMENTS.md`. The elevated helper does not change them, because they belong to the user.
6. **Execution.** Only the verified setup with the validated options. The end is observed with a generous limit, but the setup is never terminated, because a partly installed driver is worse than a long wait.
7. **Independent result.** The exit code is only recorded. The diagnostics decide, before and after the restart.
8. **Transaction record.** Before the start: task, package version, diagnosis, default roles, time of the last start of Windows, and whether VB-CABLE was present. After each step: the step. With it the next start can recognize an interrupted installation and a missing restart, and the uninstaller can tell who installed VB-CABLE. A record that is missing or contradictory authorizes nothing.
9. **Restart.** Offered, never forced, and never started by the setup or by us without a question.
10. **Cleanup.** The temporary folder is deleted after the end of the setup, or by the next start of the helper. Only the folder from the own record is deleted.
11. **Recovery without internet** uses the same way with the same archive. It is offered only for confirmed states, and never for an ambiguous one.
12. **Other products** of VB-Audio are never touched: the helper runs only the setup of the standard VB-CABLE, and the diagnostics compare the number of other products before and after.

## Open Questions

- The written confirmation of VB-Audio, requested by the project owner and still pending; see [VB-CABLE-LICENSING.md](VB-CABLE-LICENSING.md#contradictions).
- Everything in [Unknown](#unknown).
- Whether the interface should explain the new states to the user, and how. That changes accepted texts and needs a decision of the project owner.
