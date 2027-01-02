# VB-CABLE Integration

Results of Tasks #016.1 and #016.2: the official package, the observed behavior of its installer, the read-only diagnostics of the application, and the architecture for a later installation and recovery. Nothing in the project installs, repairs, enables or removes VB-CABLE today.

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

- Exit codes. Only 0 was seen: after a first installation, after a repeated call without an effect, after a removal that left the driver package, and after a new installation (experiments C, F, G and I). So 0 is no proof, and no other code is known. In experiment C the process waited for the end of the installation and started no other program of the package.
- Behavior of `-i` when another version is installed or when the installation is damaged, and of `-u` when nothing is installed. The same working version was examined once, see experiment F below.
- A silent repair. No option is mentioned anywhere.
- Whether an interactive desktop is necessary with `-h`, and what happens when the user refuses the dialog of Windows. One report mentions an "Unknown Error" in the window.
- Whether Windows asks about the driver on other computers. For the current package, whose catalog comes from Microsoft, only the UAC dialog appeared in experiment C.
- Whether the setup starts a restart by itself in other situations, and whether it writes a log. In experiment C it requested no restart.

### Validation in a virtual machine

Task #016.2 examined these questions in nine experiments. They ran only in an isolated VMware guest, were performed by the project owner, and used no other option than the ones above. [The laboratory](SmartQuietCinema.Tools.VbCableLab/README.md) describes the scenarios, the criteria and the protection. Experiment A (clean baseline) was confirmed on January 2, 2027. In experiment B on the same day the user declined the UAC dialog: Windows returned error 1223, and the setup did not start. The project owner accepted this as passed with a documented observation: Windows recorded three additional root certificates before the dialog, probably because of the signature check of the laboratory. An installer that checks the signature of the setup can have the same side effect.

Experiment C on the same day was the first real use of `-i -h`. After the approval of the UAC dialog the setup installed VB-CABLE in about ten seconds without a visible window or another question, ended with exit code 0, and the independent diagnostics reported `Usable`. All six default roles were unchanged, and Windows recorded no restart mark. The project owner accepted it as **passed with documented observations**. This is evidence for package 3.5.2.0 in one Windows 11 guest. It does not make the options an official interface, it says nothing about other computers, and it does not replace the restart that the manufacturer asks for. The removal with `-u -h` was tested in experiment G.

Experiment D on the same day tested the audio before the first restart: the signal from CABLE Input arrived at CABLE Output in all three runs, but every recording contained interruptions, mostly inserted silence of about 15.6 ms, while all error counters of Windows stayed at zero. The result is **functional, with interruptions**. The cause is not established: VMware, the driver or both are possible. It does not justify to skip the restart that the manufacturer asks for. In the same session Windows set its general restart mark for servicing. Nothing in the evidence connects it with VB-CABLE, and the diagnostics reported it separately as `UnattributedRestartPending` while the state stayed `Usable`. An installer must handle such a mark in the same way: report it, and never name VB-CABLE as the reason without evidence.

Experiment E repeated this after the first restart. The installation was complete and unchanged, all default roles were the same, and audio arrived in all three runs, again with interruptions. **VB-CABLE transports audio before and after the restart in this guest, and the restart did not remove the interruptions.** They were stronger than before the restart, but the test ran 7 instead of 27 minutes after the start of Windows, so no cause is named. The restart stays a part of the installation because the manufacturer asks for it. The continuity of the audio is no question of the installer. The servicing mark came, by all available evidence, from a maintenance task of Windows.

Experiment F started `-i -h` again while the same version worked. The setup ended after 88 ms with exit code 0, Windows recorded no installation, and device, package, identifiers, settings and default roles stayed the same. **So exit code 0 appears after an installation and also after a call without any visible effect**, and `Usable` afterwards says nothing about the call, because VB-CABLE worked before. See [Interpretation of a setup result](#interpretation-of-a-setup-result). The installer skips the setup when a compatible VB-CABLE works.

Experiment G removed VB-CABLE with `-u -h`. The setup ended after 218 ms with exit code 0 and without a visible window. Windows deleted the device, the endpoints became `NotPresent`, and the programs and the uninstall entry disappeared. **The driver package, its service registration and the settings stayed**, so the diagnostics report `PackageWithoutDevice`. The default roles did not change. The diagnostics cannot tell this deliberate removal from a lost device, so the recommendation `OfferRepair` must never start anything; `INSTALLER-REQUIREMENTS.md` (section Respecting a Deliberate Removal) contains the requirement.

Experiment H restarted Windows after the removal. The package, its service registration and the settings stayed, and only records of Windows about the removed endpoints disappeared. **So `PackageWithoutDevice` is the lasting result of an official removal and not only a state before the restart.**

Experiment I installed VB-CABLE again over these remains with `-i -h`. Windows used the retained driver package, and after about nine seconds the diagnostics reported `Usable` with one device and one package. The default roles did not change. **All three endpoints got new identifiers**, see [Endpoint identifiers](#endpoint-identifiers).

An earlier installation with the visible setup in another VMware guest (Task #014.1B, December 29, 2026) agrees with this: Windows installed the device in about two seconds, accepted the catalog as attested by Microsoft, and left all six default roles unchanged.

Decision: the installer uses the silent setup after the consent of the user, as far as the tested package supports it. The diagnostics after the setup are mandatory, and the exit code is an additional source that is never ignored; see [Interpretation of a setup result](#interpretation-of-a-setup-result). If a success is not confirmed, the installer reports the actual result. The visible setup is then an offer to the user and no automatic second attempt.

### Findings of the experiments

Package 3.5.2.0 of October 31, 2026 with setup 2.1.5.8 in one Windows 11 x64 guest on VMware. Every row is an observation there. None is a guarantee of VB-Audio or a statement about other computers.

| Case | Call | Setup | State afterwards | Default roles | What stays or changes |
| --- | --- | --- | --- | --- | --- |
| First installation (C) | `-i -h` | 10.1 s, exit code 0, no visible window | `Usable` | Unchanged | Device, package, service, programs, uninstall entry |
| UAC dialog declined (B) | `-i -h` | Not started, error 1223 | `NotInstalled` | Unchanged | Nothing of VB-CABLE |
| Restart after the installation (E) | | | `Usable` | Unchanged | Installation identical |
| Same version again (F) | `-i -h` | 0.09 s, exit code 0 | `Usable` | Unchanged | Nothing, also the same identifiers |
| Removal (G) | `-u -h` | 0.2 s, exit code 0, no visible window | `PackageWithoutDevice` | Unchanged | Driver package, service registration and settings stay |
| Restart after the removal (H) | | | `PackageWithoutDevice` | Unchanged | The same remains |
| Installation after the removal (I) | `-i -h` | 9.3 s, exit code 0, no visible window | `Usable` | Unchanged | The retained package is used, **new endpoint identifiers** |

What is documented by VB-Audio and what was only observed:

| Subject | Documented by the manufacturer | Only observed here |
| --- | --- | --- |
| Installation and removal | The same setup, as administrator, from an extracted folder | |
| Silent options | No, only reported by users | They worked in this guest |
| Restart | Necessary after both | Windows set no mark for the device, and VB-CABLE worked before the restart. **The documented request stays valid** |
| Exit codes | No | 0 in all four cases |
| Remains after a removal | No | Package, service registration, settings |
| Default roles | Windows can select the new device | Unchanged in this guest, five of six changed on the physical computer |
| Endpoint identifiers | No | New after a removal and a new installation |

### Consequences for the installer

1. Decide with the diagnostics before any start: keep `Usable`, offer an installation only for a confirmed absence, never act on an ambiguous or failed inspection, and never act on `PackageWithoutDevice` without the explicit wish of the user.
2. Treat error 1223 as a decision of the user.
3. Give the silent setup enough time and never end it. The observed ten seconds are no limit.
4. Inspect again after the end of the setup, and never report a success without that inspection. The endpoints appeared two to four seconds after the start of the setup in experiment I, so an early inspection can be incomplete.
5. Record and compare all six default roles, although nothing changed here, because the physical computer behaved differently.
6. Search the endpoints again after every installation, reinstallation or repair.
7. Do not install, repair or remove while the application processes audio or while a restoration of default outputs is pending.
8. Report the restart that the manufacturer asks for, also without a mark of Windows.
9. After a removal, describe `PackageWithoutDevice` as the normal result and not as a failure.

### Interpretation of a setup result

Clarified by the project owner on January 2, 2027. The rules are implemented in Core, see [After an operation](#after-an-operation), and are not used by an installer yet.

Three sources are judged together: the diagnostics before the start, what is known about the process (native start error, end, exit code), and the mandatory independent diagnostics after the operation.

- Exit code 0 alone never establishes a success. It appeared in four different situations of the experiments.
- The exit code is recorded and evaluated as additional information. If it contradicts the diagnosed state, the contradiction is reported and logged, and the result is not called a confirmed success.
- A usable driver that existed before does not prove that a new installation succeeded. The state before and after has to show what the operation changed.
- No meaning is assigned to an exit code of the manufacturer that was not verified. Only 0 was seen. 1223 is an error of Windows for the declined start and no exit code of the setup.

| Result | Condition |
| --- | --- |
| Installation confirmed | VB-CABLE was not usable before, the setup ended, the diagnostics afterwards report `Usable` with `Confirmed`, and no known fact contradicts it |
| Device works, installation unconfirmed | `Usable` afterwards, but VB-CABLE was usable before, the exit code is not 0 or unknown, or the start state is not known. Processing can use the device, but no successful installation is claimed |
| Restart required | The diagnostics report `RestartRequired` for the device. The final result is decided by an inspection after the restart |
| Cancelled by the user | The user declined, including the native start error 1223. The setup did not start, and this is no error |
| Installation failed | The setup could not be started for another reason, or it ended and a complete inspection, repeated after a delay for the endpoints, confirms that VB-CABLE is not usable. A component that is only disabled is no failure, it has to be enabled |
| Unknown or incomplete | The setup still runs after the time limit, or the inspection failed, is uncertain or incomplete. Nothing is repeated or repaired automatically |

**The restart that the manufacturer documents is a separate fact.** It is reported after every installation and removal, also with a confirmed result and without a mark of Windows. The result `Restart required` only describes what Windows reports for the device. Neither replaces the other.

### Endpoint identifiers

Windows gave all three endpoints new identifiers in experiment I. Names and form factors stayed the same, but names can be changed by the user. Therefore an endpoint is found by the hardware ID of its device and by its form factor, directly before it is used, and a stored identifier alone is never trusted.

Review of the existing application (read-only, with simulated endpoints on January 2, 2027):

| Part | Result |
| --- | --- |
| Start of processing | **Satisfied.** Every activation searches the endpoints again by hardware ID and form factor and uses the new identifier |
| Diagnostics | **Satisfied.** They keep no identifiers |
| Applications with their own output | **Satisfied** for VB-CABLE: they follow the Windows default, so no identifier of VB-CABLE is stored |
| Recovery after an interrupted session | **Gap.** The stored state names the virtual device only by its identifier. If VB-CABLE was reinstalled after the interruption and Windows now uses the new CABLE Input as its default, the recovery takes this for a choice of the user, keeps it and deletes the record of the original output. The computer stays silent until the user selects an output. The simulation showed no failure for this before processing was switched on and off again |
| Processing that waits for a lost output or for an answer after a sleep | **Gap, limited.** It keeps the identifier of the activation. If VB-CABLE is reinstalled meanwhile, reconnecting fails until the user switches processing off and on again |

Both gaps are known limitations and **future work**. They need a reinstallation at an unusual moment. Consequence 7 avoids them for an installation by our own installer, but not for one that the user starts separately. They are not corrected in Task #016.2. Whether explicit assignments of other applications to a removed endpoint are lost was not examined.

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
| `Usable` | One device without a problem, version 3.5.2.0 or later, CABLE Input active, CABLE Output active or disabled | `None` |
| `NotInstalled` | No device, no record and no package, and both lists were read completely | `OfferInstallation` |
| `PackageWithoutDevice` | Driver package, but no present device. Also the normal state after a deliberate removal with the official setup | `OfferRepair`, never automatically |
| `DeviceDisabled` | Problem code 22 | `EnableDevice` |
| `RestartRequired` | Problem code 14, or Windows reports it for this device | `RestartWindows` |
| `DeviceProblem` | Any other problem code | `OfferRepair` for 1, 18 and 28, otherwise `ReviewManually` |
| `PossiblyIncompatible` | Older or unknown version, or x86 | `ReviewManually` |
| `PlaybackEndpointMissing`, `RecordingEndpointMissing` | The device works, one endpoint does not exist | `InspectAgain` |
| `IncompleteInstallation` | The device has no endpoint, or only a record of a removed device exists | `InspectAgain`, `ReviewManually` |
| `EndpointDisabled` | CABLE Input is disabled in the sound settings | `EnableEndpoint` |
| `AmbiguousIdentity` | Several devices or inputs, or another provider | `ReviewManually` |
| `InsufficientPermissions`, `InspectionFailed` | The devices could not be read, or the time was exceeded | `InspectAgain` |
| `Unknown` | An important part is missing, something disappeared during the inspection, or the audio services do not run | `InspectAgain` |

- The rows are checked from doubt to certainty and from cause to consequence, so a disabled device is never reported as missing endpoints.
- `Confirmed`, `Likely` and `Uncertain` describe the reliability. Missing endpoints are at most `Likely`, because Windows creates them some time after the device.
- A recommendation never authorizes anything. `OfferInstallation` is only possible for a confirmed absence. Every later function has to ask the user.
- `InspectAgain` for missing endpoints: a repair may be offered only if the result is the same after a restart.
- `IsUsableForProcessing` uses the conditions of the routing. It can be true for `RecordingEndpointMissing`.
- A disabled CABLE Output or CABLE In 16ch is reported as the finding `RecordingDisabled` or `LinePlaybackUnavailable` and changes neither the state nor the recommendation.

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

## Decision Policy

Task #016.3. Pure rules in `SmartQuietCinema.Core/VirtualCable`, which read and change nothing. Only the [activation of the device](#enabling-the-device) uses them, and the application does not use that yet, so it behaves as before.

| Type | Task |
| --- | --- |
| `VbCableDecisionPolicy.Decide` | Before an operation: turns a diagnosis, the situation of the application and the answer of the user into a `VbCableDecision` |
| `VbCableResultEvaluator.Evaluate` | After an operation: turns the observed facts (`VbCableAttempt`) into a `VbCableResult` |
| `VbCableEvaluator.IsConsistent` | Checks that a diagnosis is the conclusion of its own inventory. An inconsistent one authorizes nothing |

The state is still classified only by `VbCableEvaluator`. The recommendation `OfferRepair` of the diagnosis is never taken over: the product does not repair by itself.

### Before an operation

| State | Recommendation | Operation after consent |
| --- | --- | --- |
| `Usable` | `Preserve`, without a question, a warning or an update | None |
| `NotInstalled` | `Install`: may be offered | `Install` |
| `PackageWithoutDevice` | `InstallOnRequest`: only if the user asks for it, never offered or shown as a defect | `Install` |
| `DeviceDisabled` | `EnableDevice` | `EnableDevice` |
| `EndpointDisabled` | `EnableEndpoints`, always only CABLE Input | `EnableEndpoints` |
| `RestartRequired` | `RestartWindows` | None |
| `PlaybackEndpointMissing`, `RecordingEndpointMissing` | `InspectAgain` | None |
| `IncompleteInstallation` | `InspectAgain`, or `ReviewManually` when only records of a removed device exist | None |
| `DeviceProblem`, `PossiblyIncompatible`, `AmbiguousIdentity` | `ReviewManually`, the installation is kept | None |
| `InsufficientPermissions`, `InspectionFailed`, `Unknown` | `InspectAgain`, never an absence | None |

An operation additionally needs the confidence `Confirmed` (otherwise `InspectAgain`, reason `StateNotConfirmed`). An activation needs a known provider (otherwise `ReviewManually`, `IdentityUncertain`), and an installation needs the examined architecture x64 (otherwise `ReviewManually`, `ArchitectureNotVerified`). Contradictory diagnoses and unknown values authorize nothing. A general pending restart of Windows changes no decision.

The limit to x64 concerns only an installation. A working VB-CABLE is kept on every architecture on which the diagnostics call it `Usable`.

### Required and optional endpoints

Decided by the project owner on January 2, 2027: only components that processing requires are enabled. The production code was checked for this:

- `WasapiRouteCapture` records the **playback** endpoint CABLE Input in loopback. `VirtualEndpointSelector`, the default outputs, the recovery and the routing of applications also use only CABLE Input.
- CABLE Output is never opened. `VirtualEndpointReader.FindRecordingApplications` only asks active recording endpoints for the sessions of other applications. A disabled CABLE Output is not in this list, so it causes no conflict, and processing starts normally.
- CABLE In 16ch is not used.
- Only the audio test of Task #016.2 (`cable-sequence`) records from CABLE Output. It is a laboratory tool and no part of the product.

| Device | CABLE Input | CABLE Output | State | Decision |
| --- | --- | --- | --- | --- |
| Enabled | Active | Active | `Usable` | `Preserve` |
| Enabled | Active | Disabled | `Usable`, finding `RecordingDisabled` | `Preserve`, without a warning |
| Enabled | Disabled | Active | `EndpointDisabled` | Enable CABLE Input |
| Enabled | Disabled | Disabled | `EndpointDisabled`, finding `RecordingDisabled` | Enable only CABLE Input |
| Disabled | Not known | Not known | `DeviceDisabled` | Enable the device, inspect again, then use the rows above |

CABLE In 16ch has no influence on any row and keeps its state. **Missing** endpoints keep their own meaning, because Windows can create them later: a missing CABLE Output stays `RecordingEndpointMissing` with `InspectAgain`, also when processing is possible or CABLE Input is disabled.

### Consent

| Answer | Authorization |
| --- | --- |
| None, `NotAsked`, an unknown value, or an answer to the other question | `ConsentRequired` |
| `Accepted`, but the state is not the one that was shown | `ConsentOutdated`: ask again |
| `Accepted` | `Authorized`, or `Blocked` by the conditions below |
| `Declined`, `Skipped`, `Cancelled` | The same value. None of them prevents the installation or the use of SmartQuietCinema |

There are two separate questions. `Installation` covers only the setup. `Activation` is the button "Enable device": the click is the consent, no second question follows, and it covers the device and then CABLE Input, because a disabled endpoint becomes visible only after the device is enabled. It never covers CABLE Output, CABLE In 16ch, an installation or a removal. An answer is valid for one attempt and is not stored.

### Conditions of the application

Every operation is blocked by the following, read from the existing states and not from a second state machine. `Preserve` and the other recommendations without an operation have no blockers.

| Blocker | Source |
| --- | --- |
| `ProcessingActive`, `ProcessingChanging`, `OutputMissing`, `SleepUnresolved`, `ProcessingUnknown` | `AudioProcessingStatus.State`, everything except `Off` |
| `OutputRestorationPending` | `AudioProcessingStatus.Restoration` |
| `ApplicationRestorationPending` | `ApplicationProcessingStatus.Pending` |
| `RecoveryInformationLost` | `RecoveryStateInvalid`, or `HasLostRecovery` until the user has acknowledged it |
| `RoutingInUse` | The last attempt found another instance that controls the outputs |
| `RecoveryNotChecked` | `RecoverAsync` has not ended yet, so an interrupted session is not visible |
| `OperationRunning` | Reported by the caller |

Restorations have no time limit, and no record is deleted to remove a blocker. This strict rule was confirmed by the project owner on January 2, 2027. The later interface follows [INSTALLER-REQUIREMENTS.md](INSTALLER-REQUIREMENTS.md#blocked-by-a-waiting-restoration).

### After an operation

The first matching row decides. All doubts are listed in `Doubts` in every case, the device is described by the diagnosis after the operation, and there is deliberately no single success flag.

| Outcome | Condition | Recommendation |
| --- | --- | --- |
| `Undetermined` | The facts exclude each other, for example an exit code without a start | `InspectAgain` |
| `Cancelled` | Nothing started, and the user cancelled or Windows reported 1223 | `None` |
| `NotExecuted` | The operation was never requested, for example because it was blocked | `None` |
| `Failed` | The start failed with another Windows error, for example 5 | `ReviewManually`, after an activation `EnableManually` |
| `Undetermined` | The start or the end was not observed, a timeout, or no reliable diagnosis afterwards | `InspectAgain` |
| `RestartRequired` | Windows reports it for the device, or the activation returned error 3010 | `RestartWindows` |
| `Confirmed` | The expected start state before, `Usable` and `Confirmed` afterwards, no doubt | `Preserve` |
| `Unconfirmed` | `Usable` afterwards with a doubt: usable before, unclear start state, exit code missing or not zero, reported error, cancelled after the start | `Preserve` |
| `EndpointsRemaining` | The device was enabled, but CABLE Input is disabled | `EnableEndpoints` with the same consent, after a new decision |
| `Undetermined` | Not usable, and the inspection was not repeated after a delay. After enabling the device also when only endpoints are still missing | `InspectAgain` |
| `Failed` | Not usable after a repeated inspection | `ReviewManually`, after an activation `EnableManually` |
| `Undetermined` | A component that is only disabled after an installation, an unsuitable or ambiguous driver, or not usable after the user cancelled a started operation | After an installation `EnableDevice` or `EnableEndpoints` with an own question, after an activation `EnableManually`, otherwise `ReviewManually` |

A Windows error and an exit code are separate values, so 1223 or 5 as an exit code has no special meaning. A failed activation never leads to an installation, and no result recommends the same operation again.

`VbCableRestart` keeps three reasons apart: Windows reports it **for the device**; the **manufacturer** asks for it, which is true after every started setup until Windows was restarted, also with `Confirmed`; Windows waits for an **unknown reason**, which is never attributed to VB-CABLE.

### Requirements for callers

1. Inspect and decide again directly before every operation, and execute only `Authorized`. A decision is valid only for its own arguments.
2. Hold a lock against other driver changes from the decision to the end, and prevent the start of processing meanwhile. The policy only evaluates a moment.
3. Ask only after an explanation. Offer nothing for `InstallOnRequest`, never enable anything because the application started, and use an answer for one attempt.
4. A separate installer does not have these states. It has to make sure that the application is closed and that no restoration is stored.
5. After enabling the device, wait for the endpoints, inspect again and decide again with the same consent. Find the components by hardware ID and form factor, never by an earlier identifier.
6. Report only observed facts. Never translate a Windows error into an exit code, never end the setup after a timeout, and repeat an inspection after a delay before it counts as a failure.
7. Record the default roles before and compare them afterwards. An activation can change them in the same way as an installation.
8. Enable only the endpoints in `VbCableDecision.Endpoints`. Compare the states of CABLE Output and CABLE In 16ch before and after, and report a change.
9. After a blocker is gone, inspect and decide again. An earlier authorization is never reused, and an answer never covers another operation.
10. Keep the start of the setup in the record until Windows was restarted, so that the request of the manufacturer is not lost.

### Candidates for the activation in Windows

The first one is implemented, see [Enabling the Device](#enabling-the-device). None was tried with a real device.

| Component | Candidate | To clarify |
| --- | --- | --- |
| Device | `CM_Enable_DevNode` of the Configuration Manager, documented and preferred | Administrator rights, result codes, and a required restart |
| Device | `pnputil /enable-device`, documented | Minimum version of Windows, exit codes, and a program start with administrator rights |
| Endpoint | `SetEndpointVisibility` of `IPolicyConfig` | **Undocumented.** The project uses this interface in `PolicyConfigClient` only for `SetDefaultEndpoint` and does not declare this method. It needs a validation of its position, rights and effect before any use |

Values of the registry are never changed for this. The owner of a disabled endpoint is known only through an undocumented property, see [Identity rules](#identity-rules). An activation has to check again that this device exists and has the exact hardware ID. If no reliable way exists, the manual explanation (`EnableManually`) stays.

## Enabling the Device

Task #016.4. The parent device of VB-CABLE can be enabled by code. **The application does not use it yet, and it was never run against a real device.** CABLE Input, the button and the elevation are later tasks.

### Responsibilities

| Part | Responsible for | Not responsible for |
| --- | --- | --- |
| `WindowsVbCableDeviceEnabler` (Platform.Windows) | Finding the device again, its identity, one call of Windows, the original error | Consent, application state, success |
| `VbCableDeviceActivation` (Core) | One attempt: asks `VbCableDecisionPolicy` directly before the call, prevents simultaneous attempts in its instance, limits the time, inspects afterwards, lets `VbCableResultEvaluator` judge | Question to the user, next step |
| Later coordinator of the application | The click, `VbCableConditions`, a lock against the start of processing during the whole attempt, elevation, CABLE Input, default roles, log and messages | Identity and decision rules |

`WindowsVbCableActivation.Create` connects the parts. The platform part contains no second policy. It only refuses what is not the disabled standard VB-CABLE, and then asks the decision of Core with the diagnosis that the device was found by.

### Sequence

1. A fresh inspection by `WindowsVbCableInspector`, which also tells the instance ID of the only present device. The ID does not leave the platform layer and is not stored.
2. `CM_Locate_DevNodeW` opens the handle of a present device. An old instance ID fails here.
3. The device is read again: present, exact hardware ID `VBAudioVACWDM`, provider `VB-Audio Software`, problem code 22. A device that is enabled meanwhile is left alone.
4. The decision with the consent and the state of the application at this moment. Only `EnableDevice` with `Authorized` continues.
5. One call of `CM_Enable_DevNode`. It is never repeated.
6. Inspections every second until the state is clear, for at most 15 seconds. They are never shared with an inspection that began before the call.

Between step 3 and step 5 only the decision is made. Windows has no function that compares the identity and enables the device in one step, so a tiny interval remains.

### Selected function and rights

[`CM_Enable_DevNode`](https://learn.microsoft.com/en-us/windows/win32/api/cfgmgr32/nf-cfgmgr32-cm_enable_devnode) is documented for desktop applications, and Microsoft names it for this purpose in [Porting from SetupAPI to CfgMgr32](https://learn.microsoft.com/en-us/windows-hardware/drivers/install/porting-from-setupapi-to-cfgmgr32). Its page says nothing about rights, duration, a needed restart or a 32-bit process.

| Question | Known | Open |
| --- | --- | --- |
| Rights | [`SetupDiChangeState`](https://learn.microsoft.com/en-us/windows/win32/api/setupapi/nf-setupapi-setupdichangestate), the older way for the same change, requires a member of the Administrators group. So administrator rights are expected | The real answer without them. `CR_ACCESS_DENIED` is expected and handled |
| Restart | `cfgmgr32.h` contains `CR_NEED_RESTART` | Whether this function returns it |
| Duration | Not documented, therefore the inspection afterwards | The real time until CABLE Input exists |
| After a restart of Windows | `CM_Disable_DevNode` distinguishes a temporary and a persistent disabling | Whether the device stays enabled. Not documented for `CM_Enable_DevNode` |

`pnputil /enable-device` was not chosen: it starts a program and needs Windows 10 version 2004. Nothing is written to the registry.

### Result

`VbCableActivationResult` contains the existing `VbCableResult`, the decision, the answer of the platform and a status for the user. The status is only a summary.

| Status | Meaning |
| --- | --- |
| `AlreadyRunning`, `NotAuthorized`, `NotPossible` | Nothing was called. The decision tells why |
| `AlreadyEnabled` | Nothing was called, the device is enabled. CABLE Input can still be disabled |
| `DeviceMissing`, `DeviceChanged`, `AmbiguousIdentity` | There is no proven target, or it disappeared or changed during the attempt |
| `Cancelled` | The user cancelled before the call, or declined the UAC dialog of a later helper |
| `Ready` | Confirmed by the inspection. Only this status may close the message by itself |
| `ReadyUnconfirmed` | VB-CABLE works, but an error or a cancellation contradicts the attempt |
| `InputDisabled` | The device is enabled, CABLE Input is the next step of the same click |
| `Initializing` | The device is enabled, endpoints are still missing. Inspect later, do not call again |
| `RestartRequired` | Windows needs a restart for the device |
| `ElevationRequired` | Windows refused the access |
| `NativeError` | Another error of Windows, and VB-CABLE is not usable |
| `NotReady`, `NotVerified` | The call returned, but the device does not work, or this could not be inspected |
| `Inconclusive` | The call did not return in time, or was followed by a cancellation before the state was clear |

- **Errors.** `NativeError` is the Win32 error from `CM_MapCrToWin32Err`, and `NativeResult` the original `CONFIGRET`. Windows converts `CR_ACCESS_DENIED` to 5. It has no equivalent for `CR_NEED_RESTART`, so this becomes 3010 (`ERROR_SUCCESS_REBOOT_REQUIRED`). Only a started activation gives this number a meaning. As an exit code of the setup it stays undocumented.
- **Cancellation.** Before the call it prevents the call for good, also if the search is still running. Afterwards nothing can be stopped or undone: the end of the call is awaited, the device is inspected once, and the doubt `CancelledAfterStart` stays.
- **Time limit.** Search and call have 30 seconds together. A call that does not return leaves the result open, and the next attempt is refused until it really ends. This protection belongs to one instance of `VbCableDeviceActivation`, so the coordinator must create exactly one for the whole application.

Two rules of Task #016.3 were completed for this. Missing endpoints of an enabled device are `Undetermined` with `InspectAgain` and no failed activation, because enabling the device by hand would not help. Error 3010 gives `RestartRequired`.

### Later elevation

The application stays without administrator rights. A later helper implements `IVbCableDeviceEnabler` for the application and has only one task:

- It is started by Windows with the normal UAC dialog, after the decision and only for the existing click. It accepts no device, path or command, because it finds and checks the device itself with the same adapter.
- It makes one call, reports `VbCableTarget`, `NativeError`, `NativeResult` and whether Windows was called, and ends. It is no service and stays nowhere.
- A declined dialog is reported as error 1223 without a call and becomes `Cancelled`.
- The application inspects afterwards itself and does not trust the report alone.

Open for that task: the protection of its file and its signature, the transport of the report, and the time limit, because 30 seconds are too short while the user reads the UAC dialog. The application knows that it has no administrator rights, so it can use the helper directly and does not need a refused call first.

### Optional endpoints and audio settings

The code never enables CABLE Output or CABLE In 16ch. Windows itself decides which endpoints appear with the device. Their state before is not known, because a disabled device has no usable endpoints, so **it is not promised that they stay disabled**. The diagnosis afterwards shows them.

Default roles, volume, mute, latency, sample rate and the outputs of applications are not changed by the code. Whether Windows changes a default role when the device appears is not known for this case. The coordinator has to record all six roles before and compare them afterwards, see requirement 7 above.

### Pending acceptance in Windows

All results come from simulations. One test in the VMware guest is planned together with CABLE Input: the answer without and with administrator rights, the time until the endpoints appear, their states, all six default roles, and the state after a restart of Windows.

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

A design only. Only the decisions exist, see [Decision Policy](#decision-policy), and every other part needs its own approval.

1. **Archive.** The unchanged ZIP of the manufacturer is installed in the protected program folder, where only administrators can write. Its version, size and SHA-256 are constants of the signed application, so each release is tied to one package. No automatic download. A new package needs a new release, with a new validation.
2. **Consent.** The user sees what VB-CABLE is, who made it, the license, the consequences and the restart before the UAC dialog. Refusing is a normal result: the application is installed, and processing stays unavailable.
3. **Helper.** The application stays without administrator rights. A small separate program with a fixed task (install or remove, no path and no free arguments) is started with `runas`. A cancelled UAC dialog (`ERROR_CANCELLED`, 1223) is reported as a decision of the user and not as an error.
4. **Verification by the helper itself**, because the calling process is not trusted: a named mutex against simultaneous operations; the archive opened without sharing for writing; its SHA-256; a new folder with a random name below a folder that only administrators can write; only the expected file names, without paths, links or additional files; then `WinVerifyTrust` for the setup and the expected publisher, and the catalog for the driver and the INF file. All files stay open without sharing for writing until the setup has started, so nobody can replace them in between.
5. **Protection of the user's sound.** All six default roles are recorded before the setup and restored by the rules in `INSTALLER-REQUIREMENTS.md`. The elevated helper does not change them, because they belong to the user.
6. **Execution.** Only the verified setup with the validated options. The end is observed with a generous limit, but the setup is never terminated, because a partly installed driver is worse than a long wait.
7. **Independent result.** The diagnostics before and after the setup and after the restart are mandatory. The exit code is additional information, and a contradiction is reported; see [Interpretation of a setup result](#interpretation-of-a-setup-result). The endpoints are searched again, because their identifiers can be new.
8. **Transaction record.** Before the start: task, package version, diagnosis, default roles, time of the last start of Windows, and whether VB-CABLE was present. After each step: the step. With it the next start can recognize an interrupted installation and a missing restart, and the uninstaller can tell who installed VB-CABLE. A record that is missing or contradictory authorizes nothing.
9. **Restart.** Offered, never forced, and never started by the setup or by us without a question.
10. **Cleanup.** The temporary folder is deleted after the end of the setup, or by the next start of the helper. Only the folder from the own record is deleted.
11. **Recovery without internet** uses the same way with the same archive. It is offered only for confirmed states, and never for an ambiguous one.
12. **Existing installation.** A working VB-CABLE is kept with its settings. The setup is not started when the same version is already `Usable`, and never as a silent repair.
13. **Other products** of VB-Audio are never touched: the helper runs only the setup of the standard VB-CABLE, and the diagnostics compare the number of other products before and after.

## Future Work

Known limitations of the recovery, found in Task #016.2 and not corrected there; see [Endpoint identifiers](#endpoint-identifiers):

1. The recovery of an interrupted session after VB-CABLE was reinstalled and its endpoint identifiers were replaced.
2. A reinstallation of VB-CABLE while processing is suspended or waits.

## Open Questions

- The written confirmation of VB-Audio, requested by the project owner and still pending; see [VB-CABLE-LICENSING.md](VB-CABLE-LICENSING.md#contradictions).
- Everything in [Unknown](#unknown).
- Whether the interface should explain the new states to the user, and how. That changes accepted texts and needs a decision of the project owner.
