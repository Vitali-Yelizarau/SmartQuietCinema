# VB-CABLE Laboratory

Research tools of Task #016.2. They record how the original setup of VB-CABLE behaves with the options `-i -h` and `-u -h` inside an isolated VMware guest. The options are reported by users of the official forum and **not documented by the manufacturer for VB-CABLE**. Nothing here is a part of the product. Every result covers only the tested package and the tested guest.

The package, its signatures and everything that is already known about the setup are described in [VB-CABLE-INTEGRATION.md](../VB-CABLE-INTEGRATION.md). The permission to distribute VB-CABLE is a separate open question: [VB-CABLE-LICENSING.md](../VB-CABLE-LICENSING.md).

## Files

| File | Changes the guest | Purpose |
| --- | --- | --- |
| `Get-VbCableInventory.ps1` | No | Records the state: Windows, protection, UAC policy, devices, endpoints, six default roles, driver packages, files, registry, certificates, restart marks, and the report of the accepted diagnostic tool. `-AfterExperiment` also evaluates the state after a restart |
| `Invoke-VbCableInstallation.ps1` | **Yes** | Starts the setup with `-i -h` for one named scenario |
| `Invoke-VbCableRemoval.ps1` | **Yes** | Starts the setup with `-u -h` |
| `Compare-VbCableInventory.ps1` | No | Lists the differences of two inventories |
| `Compare-VbCableAudio.ps1`, `AudioSegments.cs` | No | Compares the recordings of D and E sample by sample, on the physical computer and only from the exported archive |
| `Export-VbCableEvidence.ps1` | No | Packs the evidence and copies it to the physical computer |
| `Test-VbCableAudio.ps1`, `VbCableAudio.ps1`, `VBCableAudio.cs` | No, but it plays and records a test signal inside VB-CABLE | Experiments D and E, see [Experiment D](#experiment-d-audio-before-the-first-restart) |
| `VbCableLab.ps1`, `VbCableLab.cs` | No, when loaded | Shared functions. Only `Invoke-SetupExperiment` can start the setup |
| `VbCableRules.ps1` | No, when loaded | The rules that classify every difference and every observation |
| `VendorFiles.sha256` | No | SHA-256 of the 31 files of the original archive |

The vendor archive is not in Git. The test package contains it unchanged, only for private tests by the project owner. It must not be published.

## Protection

- Every script that runs in the guest first requires five independent signs of a VMware guest together: manufacturer, model, hypervisor, BIOS serial number and a PCI device of VMware. One missing or unreadable sign is a refusal. There is no option to skip this.
- The virtual machine of the experimental driver, an administrator session, a start from the shared folder, a changed signature enforcement and a UAC that does not ask are refused.
- A scenario starts only from its expected state. The diagnostic tool and the inventory have to agree that a clean guest is clean.
- The archive needs the recorded SHA-256 and exactly the recorded files. The signatures of the setup and the driver catalog are checked. The setup is checked again directly before the start.
- The operator has to type the word of the scenario. No parameter replaces it.
- The setup is started with the normal UAC dialog. The scripts never answer or hide a question of Windows, never restart Windows, never repair anything, and never end the setup. After the time limit the result is called uncertain.
- Evidence is written only to new folders and files. `started.json` and `timeline.tsv` are written during the experiment, so they survive an unexpected restart.

## Experiments

Each row tests one assumption. The criteria were defined before the first experiment.

| Scenario | Start | Assumption | Confirmed by | Refuted by | Decision that depends on it |
| --- | --- | --- | --- | --- | --- |
| A. Baseline | Clean snapshot | The guest is clean and stable | `NotInstalled`, no traces, no differences after a restart | Any trace, or changes without an action | Whether the later differences can be attributed to the setup |
| B. `DeclinedElevation` | Snapshot 1 | Declining UAC changes nothing | Error 1223, no differences of devices, packages, files and registry | Any such difference | The application can treat it as a decision of the user without a cleanup |
| C. `FreshInstall` | Snapshot 1 | `-i -h` installs without a window and without a further question of Windows | One device 3.5.2.0, no visible window of the setup, no other dialog | A window, a dialog or no device | Hidden or visible setup in the installer |
| D. Inventory before a restart, `-CheckPlayback`, and `Test-VbCableAudio.ps1` | After C | VB-CABLE works before the restart | `Usable`, and the test signal arrives at CABLE Output in every run | Any other state, or no signal in complete recordings | Whether processing may be offered before the restart |
| E. The same after a restart | After D | The restart completes the installation | `Usable`, no device restart required, and no worse result class of the audio test than in D | Any other state | The text about the restart |
| F. `RepeatedInstall` | Snapshot 2 | A second installation creates no duplicates | One device, one package, same files | A second device or package, or a removal | Whether the same setup can be used for a repair |
| G. `Removal` | Snapshot 2 | `-u -h` removes without a window | No present device, no visible window | A remaining device or a window | Silent or visible removal |
| H. Inventory before and after a restart | After G | The restart completes the removal | `NotInstalled` and a list of the remains | Another state after the restart | What the uninstaller has to report |
| I. `Reinstall` | Snapshot 3 | A new installation works after a removal | `Usable`, one device, one package, and CABLE Input can be opened | Another result | Recovery without internet |

Questions across the scenarios:

- **Exit codes** of B, C, F, G and I are compared with the independent state. They can be used later only if they differ for different results. A code of zero alone proves nothing.
- **Default roles** are compared after each step. On the physical computer the visible setup of Task #014.1D changed five of six roles. In the VMware guest of Task #014.1B it changed none.
- **Restarts** that a program requested are read from the System log (event 1074) by the next inventory.

Snapshots, always with the guest powered off: *1* after an accepted baseline with the unpacked package, *2* after E, *3* after H. Export the evidence before every return to a snapshot, because the snapshot deletes it in the guest. F and G both start from snapshot 2, so that the removal is not influenced by the second installation.

### Virtual machine

The separate machine `SmartQuietCinema_VBCable` of Task #014.1B was not available. Since January 2, 2027 the experiments use the machine `SmartQuietCinema_Test` in its own snapshot branch:

| Item | Value |
| --- | --- |
| Parent snapshot | `01.1 - Clean Windows 11 Powered Off` |
| Snapshot 1 | `016-01 Baseline ready`, taken with the guest powered off after experiment A |
| Snapshot 1b | `016-01b Package v2 ready`, a child of snapshot 1, taken with the guest powered off after the baseline of package v2. Experiment C starts here |
| Snapshot 2 | `016-02 Installed, restarted`, a child of snapshot 1b, taken at 15:14 with the guest powered off after experiment E and before F. Experiments F and G start here |
| Snapshot 3 | `016-03 Removed, restarted`, taken at 15:45 with the guest powered off after experiment H and before I. Experiment I starts here |
| Separate branch | The snapshots with the experimental driver (`02` to `15`) start from `Snapshot 1` and take no part. Their guest would be refused, because the driver service exists there |
| Network | Host-only adapter, no internet connection is intended. The settings of the machine connect it at each start, so it has to be disconnected by hand. That it was disconnected in experiment B is a statement of the operator and not in the evidence |
| Shared folder `Shared` | The common folder of the packages, read-only |
| Shared folder `VbEvidence` | The folder `evidence` of the package, writable |

Package v2 has its own writable share, `VbEvidenceV2`, for its own folder `evidence`. It is the default of `Export-VbCableEvidence.ps1`. The export refuses every folder without the file `vbcable-lab-v2-evidence.txt`, so the evidence of package v1 cannot be mixed with it. In the guest, package v2 uses the folder `SQC-VBCable-v2` beside the folder of package v1. Shared folders belong to the settings that a snapshot restores, so the new one has to be added after the return to snapshot 1. Nothing changes VMware automatically.

## Measurement and evaluation (package v2)

### Phases

An experiment records a complete and independent inventory at the end of each phase and compares neighboring ones:

| Inventory | When | Comparison | Shows |
| --- | --- | --- | --- |
| `before` | Before anything of the experiment | | The initial state |
| `prepared` | After unpacking and after the check of SHA-256, files and signatures, before the question to the operator | `before` -> `prepared` | What the preparation itself changed |
| `after` | After the end of the setup, its cancellation or the time limit | `prepared` -> `after` | What happened since the preparation |
| A new inventory with `-AfterExperiment <scenario>` | After a restart that the operator performed | `after` -> new inventory | What changed until after the restart |

The phases separate times, not causes. The setup phase also contains the UAC dialog, which makes its own signature check, and everything that Windows does by itself meanwhile. No comparison names the cause of a difference.

The preparation stops the experiment before the start if its comparison contains something unexpected or unreadable. A certificate change in the preparation does not stop it, because it needs a review but no longer hides in the result of the setup.

### Certificates

- Each entry has store, thumbprint, subject, the time of the last change in the store, and whether `crypt32.dll` contains the certificate. The stores are the machine roots (`Default`, `AuthRoot`, `Enterprise`, `GroupPolicy`), the trusted publishers of the machine, and the own roots of the user. A visible certificate outside these stores is listed as `OtherRoot` or `OtherTrustedPublisher`.
- Identities are compared, so a replacement is found although the number is the same. A new time of an unchanged entry is an own difference.
- The events of `Microsoft-Windows-CAPI2` in the Application log since the start of Windows are recorded separately with their own times. An event without a changed certificate is an own difference.
- The reader builds no certificate chain, because this can add certificates itself. Private keys, the personal store and the content of the certificates are not read.
- An inventory of package v1 contains only the number. A comparison with it says so.

### Rules

Every difference gets exactly one class, in this order of rules. `Review` means that a person has to examine it. It is not a failure.

| Rule | Difference | Class |
| --- | --- | --- |
| D1 | Any certificate, trusted publisher, certificate time or certificate event, also known ones and ones of GlobalSign or `CryptSvc` | Review |
| D2 | VB-CABLE changes in the preparation or after a declined elevation | Unexpected |
| D3 | VB-CABLE changes as the scenario expects: added by an installation, removed by a removal, added or changed by a reinstallation. The record of a removed device also counts as removed | Expected |
| D4 | VB-CABLE is added or removed although the scenario does not expect it | Unexpected |
| D5 | Another change of VB-CABLE, or any change of it after a restart | Review |
| D6 | A default role | Review in the setup phase and after a restart, otherwise Unexpected |
| D7 | Another sound device or driver package | Unexpected, after a restart Review |
| D8 | Secure Boot, signature enforcement, test signing, memory integrity, Smart App Control, UAC | Unexpected |
| D9 | A restart mark | Review. Expected if it disappears after a restart |
| D0 | Everything without a rule | Review |

| Rule | Observation | Class |
| --- | --- | --- |
| P1 | The setup ended, or the elevation was declined as planned | Expected |
| P1 | Declined although not planned, access denied, or another failed start | Unexpected |
| P1 | No answer, the setup or a child process still runs, or the outcome is unknown | Inconclusive |
| P2 | The setup started although the answer No was needed | Unexpected |
| P2 | A process of the setup was seen although Windows reported no start | Inconclusive |
| P3 | An exit code other than zero, or an unreadable one | Review |
| P4, P5 | A visible window of the setup, of another program | Unexpected, Review |
| P6 | The process of the UAC dialog was not seen | Review |
| P7 | A step failed after the request to start | Inconclusive |
| S1 | The diagnostic tool reports the expected state, a possible one, another one, no clear one | Expected, Review, Unexpected, Inconclusive |
| S2, S3 | Several devices or packages, a problem code, another driver version | Unexpected |
| S4, S5 | A part could not be read, a program of VB-CABLE still runs | Inconclusive |
| S6 | The restart is not proven | Inconclusive |

### Result

| Result | Exit code | When |
| --- | --- | --- |
| `Expected` | 0 | Every finding is expected |
| `ExpectedWithReview` | 3 | At least one finding needs a review |
| `Unexpected` | 1 | At least one finding contradicts the expectation |
| `Inconclusive` | 4 | Something is unknown or unfinished. This is stronger than `Unexpected`, whose findings are still printed |
| `Blocked` | 2 | The setup was not started |

Only `Expected` allows the next experiment without an examination. The operator also stops if Windows asks an unexpected question, reports an unknown publisher, or wants to restart. An unexpected dialog is not answered before it was photographed or noted.

### Start, error and exit code

| `Outcome` | Meaning |
| --- | --- |
| `ElevationDeclined` | Windows error 1223 |
| `AccessDenied` | Windows error 5 |
| `LaunchFailed` | Any other error of the start |
| `NoAnswer` | The UAC dialog was not answered before the limit |
| `StillRunning`, `ChildrenStillRunning` | The observation ended first |
| `Exited` | The process ended. This says nothing about its success |
| `Unknown` | Windows gave no process, or the observation failed |

`StartError` is the error of the start and `ExitCode` the result of a process. They are never mixed. `WasSetupStarted` is true, false, or null if Windows gave no answer. Everything that does not exist is null. After the request to start, a failed step does not prevent the other ones: the inventory after the setup is taken independently.

1223 alone does not prove that the user selected No, because a dialog that was closed in another way could give the same code. The result therefore also needs the observed `consent.exe` and the note of the operator.

## Results

### Experiment A, January 2, 2027: confirmed

Performed by the project owner with package `sqc-vbcable-installation-v1-20270102` (SHA-256 `8E1EA93F031788A74109EEBCB13306300EBFF1E3D1EA63466F742EB216434674`) and evaluated from the archive `VbCableLab-20270102-131511.zip` (7670 bytes, SHA-256 `F132E68CD992686C148F15B983AC6D9C99DC35E41733E8B47B231292095440B3`).

| Criterion | Evidence |
| --- | --- |
| Guest | VMware20,1, all five signs, 41 VMware PCI devices; Windows 11 Home 25H2, build 26200.9457, x64 |
| Protection | Secure Boot and signature enforcement on, test signing and memory integrity off, Smart App Control 2, UAC level 5 with secure desktop, no administrator session |
| State | `NotInstalled` / `Confirmed` / `OfferInstallation` in both inventories, exit code 1 of the diagnostic tool as expected |
| No traces | No device, package, endpoint, driver, file, registry key or trusted publisher of VB-CABLE. The only sound device is High Definition Audio, and the 8 third-party packages contain no audio driver |
| Default roles | All six use the High Definition Audio Device |
| Stability | No differences after one restart (boot 7 to 8), no restart marks, every part was readable |

Notes:

- The first inventory was taken about 6 minutes after the start of Windows, the second about 125 seconds after it instead of the suggested 5 minutes. A later change by Windows itself is therefore less certainly excluded. The inventory before experiment B is a further check of this.
- The restart event 1074 names `wmiprvse.exe`. It fits the `Restart-Computer` command of the instructions and is not caused by VB-CABLE.
- The first export went to the read-only folder and failed with access denied. The evidence in the guest was not affected, and the export to `VbEvidence` succeeded.

### Experiment B, January 2, 2027: passed with documented observation

Performed once by the project owner from snapshot 1, with the network adapter disconnected, and evaluated from `VbCableLab-20270102-133217.zip` (16491 bytes, SHA-256 `697F63D47FE6B7E07D99F995BA0362713632D18010FAB0B47133CCFCCF7C9707`). The project owner accepted it on the same day.

| Criterion | Evidence |
| --- | --- |
| UAC dialog | `consent.exe` existed for about 20 seconds. The project owner saw `VB-Audio Virtual Cable Installer` with the verified publisher `BUREL VINCENT Entrepreneur individuel` and selected No |
| Cancellation | `StartError` 1223, outcome `ElevationDeclined`, no process ID and no exit code. The setup was never started |
| No effect on VB-CABLE | No device, package, endpoint, driver, file, registry key or trusted publisher, and no new line in the installation log of Windows |
| Default roles, restart | No change, no restart marks |
| Diagnosis | `NotInstalled` / `Confirmed` / `OfferInstallation` before and after |
| Comparison with experiment A | The inventory before is identical apart from the start of Windows. The inventory after differs only in the number of root certificates: 19 before, 22 after |

**Observation: three root certificates.** The script `Get-RootCertificateEvidence.ps1` of the separate package `sqc-vbcable-rootcheck-v1-20270102` read their identities in the same session of the guest (`VbCableLab-20270102-134006.zip`, 18488 bytes, SHA-256 `9A28FE89FD043E72F34C431699ADCDD76E9308C8D608A001A6064C88691CF3CA`). Its reader is now a part of the inventory. All three are in the store `AuthRoot` and in `crypt32.dll`. Times of January 2, 2027, 13:30 and 13:31:

| Certificate | Thumbprint | Event 4097 | Time of the store |
| --- | --- | --- | --- |
| GlobalSign Root CA - R6 | `8094640EB5A7A1CA119C1FDDD59F810263A7FBD1` | 13:30:41.050 | 13:30:41.063 |
| GlobalSign Root CA (R1) | `B1BC968BD4F49D622AA89A81F2150152A41D829C` | 13:30:41.063 | 13:30:41.070 |
| GlobalSign Root CA - R3 | `D69B561148F01C77C54578C10926DF5B856976AD` | 13:30:41.070 | **13:31:27.559** |

Confirmed facts:

- Event 4097 of `Microsoft-Windows-CAPI2` reports the automatic update of a third-party root. All three came from process 1312, a `svchost.exe` that hosted only `CryptSvc`.
- The events are earlier than the request to start the setup (13:30:47.8), the UAC dialog (13:30:48.3) and the Windows task `appidcertstorecheck.exe` (13:30:51.2). The laboratory checked the signatures in the seconds before the request.
- The setup did not run, so it did not add them.
- The certificates of the setup contain cross certificates that lead to R3 and R1, and the chain of its time stamp ends at R6.

Strongly supported, but **not conclusively proven**: the signature check of the laboratory was the trigger. No record names which request made `CryptSvc` act.

Unexplained: the store time of R3 is 46 seconds later than its event. It lies after the declined dialog and about one second before the last inventory. The cause is not known, and no explanation is assumed.

Correction: an earlier version of this document expected GlobalSign Code Signing Root R45, R3 and R6. This was partly wrong. R45 was not added, R1 was.

No further certificate experiment is planned, because nothing shows an effect on the correctness or the security of an installer. Package v2 makes such changes visible in the phase in which they appear. Since snapshot 1 is older than these entries, they will probably appear again in the preparation of experiment C. The result is then `ExpectedWithReview` at best.

### Baseline of package v2, January 2, 2027: accepted

Performed by the project owner from snapshot 1 with package `sqc-vbcable-installation-v2-20270102` (SHA-256 `310EFCB95E45DADDAC3CF4B9758A712461B60472527B9A063581860111ABE420`), and evaluated from `VbCableLab-v2-20270102-141431.zip` (5491 bytes, SHA-256 `2952104816E2B2FAAC9DFC480711C40059FE8C0BCCC966408C80A80BA11DABD6`, observation `20270102-141335-C-baseline`). It is no repetition of experiment A, but the first use of the new inventory in the guest.

| Criterion | Evidence |
| --- | --- |
| State | `NotInstalled` / `Confirmed` / `OfferInstallation`, no finding. No device, package, endpoint, driver, file, registry key, trusted publisher or running setup |
| Completeness | Every part was readable |
| Comparison with experiment A | All parts are equal, only the start of Windows differs (boot 8 and 9) |
| Certificates | 19 entries, 12 in `Default` and 7 in `AuthRoot`, no event since the start of Windows. Thumbprints and store times are equal to the 19 older entries that were read after experiment B. None of the three GlobalSign roots exists |
| Protection | Secure Boot, signature enforcement and UAC with secure desktop on, test signing and memory integrity off, Smart App Control 2 |
| Default roles, restart | All six use the High Definition Audio Device, no restart marks |

The prerequisites of experiment C are met. Since the three GlobalSign roots are absent, experiment C can show whether they appear again, and in which phase. That they will appear in the preparation is an expectation, not a fact.

### Experiment C, January 2, 2027: passed with documented observations

Performed by the project owner from snapshot 1b, and evaluated from `VbCableLab-v2-20270102-142439.zip` (32392 bytes, SHA-256 `4EDF4750475C5BFA52B854CE42A4EC8FF0422F12F202347FE6640F3A88F08F10`, observation `20270102-142312-FreshInstall`). The silent installation with `-i -h` worked in this guest after the explicit approval of the UAC dialog. This is experimental evidence for the tested package and this environment only. The options are not officially supported, and nothing is known about their reliability elsewhere.

| Criterion | Evidence |
| --- | --- |
| Result of the laboratory | `ExpectedWithReview`, exit code 3. The review items are the certificate differences below |
| UAC | Requested at 14:23:26.2. `consent.exe` existed until 14:23:43.7. The project owner approved it |
| Setup | Started at 14:23:43.866, ended by itself at 14:23:54.014 (10.1 s) with exit code 0. Its parent and child processes show no further program of the package |
| Windows and dialogs | The project owner saw no window, question or restart request. The setup had a hidden main window (`VB-Audio Virtual Cable Driver Installation (Version 2.1.5.8)`), which was never visible |
| Device | `ROOT\MEDIA\0000` about 1 s after the start, with driver 3.5.2.0 about 2 s after it. Problem code 0, no device restart required |
| Endpoints | CABLE Input, CABLE In 16ch and CABLE Output, active about 4 s after the start |
| Driver package | `oem8.inf`, 3.5.2.0. Windows accepted the catalog as attested by Microsoft and closed the installation with `SUCCESS` |
| State | `Usable` / `Confirmed` / `None` |
| Six default roles | **Unchanged.** All six identifiers are equal before, after the preparation and at the end, and no temporary change was recorded |
| Restart | Windows recorded no restart mark. **The manufacturer still asks for a restart** after the installation, and the absence of a mark does not replace this instruction |

All 48 differences between the prepared state and the end were read one by one:

| Kind | Number | Content |
| --- | --- | --- |
| Device, endpoints, package, driver | 1 + 3 + 1 + 1 | The items above, and the running service `VBAudioVACMME` |
| Files | 9 | 3 files of the driver package and its `.ini` of Windows in the driver store; 5 files in `%ProgramFiles%\VB\CABLE`. All except the `.ini` are unchanged vendor files |
| Registry | 30 | Keys and values of VB-CABLE, including its uninstall entry, whose command starts the copied setup without an option |
| Certificates | 3 | 2 later store times and 1 event, see below |

45 of them are expected by rule `D3`, 3 need a review by rule `D1`. No other device, package, protection setting, service or restart mark changed.

**Initial settings of the driver**, kept for later research and not modified: `VBAudioCableWDM_Latency` 7168, `VBAudioCableWDM_LoopBack` 1, `VBAudioCableWDM_SR` 48000. On the physical computer the recordings were complete with 7168 and with 3072, but only 3072 met the limit for the delay and was accepted (December 29, 2026). These are registry values. On that computer they did not follow a later change of the active latency, so they do not prove the active value.

**Certificates.** Times of 14:23:

| Certificate | Event 4097 | First store time | Store time at the end |
| --- | --- | --- | --- |
| R6 | 19.673 | 19.692 | 19.692 |
| R1 | 19.692 | 19.699 | **43.664** |
| R3 | 19.699 | 19.699 | **43.663** |

- The three GlobalSign roots of experiment B appeared again, now clearly in the preparation: more than six seconds before the request to start the setup. The events came from `CryptSvc`. This agrees with the expectation, but no record names the operation that caused it.
- Windows showed the three events to the laboratory only later. The prepared inventory contains none of them, although their own times are earlier. The comparison therefore reports the event of R6 in the phase of the setup. Its own time decides, so it belongs to the preparation.
- The later store times of R1 and R3 are about 0.2 s **earlier** than the start of the setup process and fall at the end of the UAC dialog. The setup did not exist yet. The initiating operation is not known, and no explanation is assumed.
- No certificate was added, removed or replaced in the phase of the setup. No further certificate experiment is planned without a material reason.

The guest stayed in this state for experiment D, without a restart and without a snapshot.

## Experiment D: audio before the first restart

The diagnosis `Usable` and an opened stream do not prove that sound passes through the driver. Experiment D therefore plays a signal to CABLE Input and records it from CABLE Output. Experiment E repeats exactly the same test after the restart.

**Existing tools and the gap.** The Probe already plays two reproducible aperiodic signals, one per channel, and records them with its own WASAPI reader (`control-sequence`). `VBCableAudio.cs` of Task #014.1B already compares the recorded samples with the source. But every earlier test recorded the *loopback* of CABLE Input, so CABLE Output was never opened. The Probe therefore got one additional command, `cable-sequence <CABLE-Input-ID> <CABLE-Output-ID> --trace <new-csv>`, which uses the same signal and the same reader with a recording endpoint. It refuses every endpoint that does not belong to VB-CABLE, so a wrong identifier cannot open a speaker or a microphone. `VBCableAudio.cs` is an unchanged copy.

| File | Purpose |
| --- | --- |
| `Test-VbCableAudio.ps1` | The test for D and E. One loopback run of CABLE Input for comparison with Task #014.1B, then three runs from CABLE Input to CABLE Output of 3.5 s each |
| `VbCableAudio.ps1` | Its functions, including the criteria |
| `VBCableAudio.cs` | Sample comparison of Task #014.1B, SHA-256 `5EFE3206...` is checked. Its function to change a volume is never called |

The published Probe and its SHA-256 (`Probe.sha256`) exist only in the package `sqc-vbcable-audio-v1-20270102`. In the guest it uses its own folder and only loads the scripts of package v2, which stay unchanged.

Criteria, defined before the experiment:

| Result | Exit code | Condition |
| --- | --- | --- |
| Functional | 0 | In all three runs both channels contain at least 1 s of the signal, and there is no interruption |
| Functional, with interruptions | 3 | The same, but at least one run has a gap or a jump |
| Not functional | 1 | All three recordings were complete and contain nothing of the signal, although no endpoint is muted and Windows permits recording |
| Unexpected change | 1 | A default role, volume, driver setting, device or any other recorded fact changed during the test. Certificates are only reported |
| Inconclusive | 4 | Everything else, for example mixed runs, an error, or an endpoint that cannot be opened again |
| Blocked | 2 | The test was refused or stopped |

- A part of the signal counts only if 10 ms of samples match the source with a correlation of at least 0.95. Noise or another sound cannot reach this.
- Interruptions are expected to be possible: in Task #014.1B four of five loopback recordings in VMware were damaged while all counters of Windows stayed at zero. Interruptions do not refute the installation, and their cause is not decided by this experiment. The counters are only recorded.
- Windows reports no underruns to an application. They are visible as gaps in the recording, and as a pause between two requests for samples that is longer than the buffer of 200 ms.
- The decision that depends on it: whether an installer may offer processing before the restart. Even a positive result does not override the instruction of the manufacturer to restart.

### Result of experiment D, January 2, 2027: functional, with interruptions

Performed by the project owner in the state after experiment C, and evaluated from `VbCableLab-v2-20270102-144837.zip` (16030392 bytes, SHA-256 `D6C52654E5D13103796B55CE1D3B64E71848D732EB992DDEF5AF48167ADE1B19`, observations `20270102-144732-D-before-restart` and `20270102-144747-D-audio-before-restart`). Windows had not been restarted since the installation.

**The transport from CABLE Input to CABLE Output worked before the first restart.** In all three runs both channels contained their own signal at the original level, and most of the samples were equal to the source. **The transport was not continuous in any run.** Both statements are true together: the function is confirmed, freedom from errors is not.

The state was `Usable` / `Confirmed`, problem code 0, all endpoints active. Both endpoints could be opened again. During the test nothing changed: six default roles, volumes, registry values, files and devices are equal before and after.

Exact values from the recordings, mean of both channels, calculated by `Compare-VbCableAudio.ps1` after the experiment. The columns of the laboratory are the original values:

| Run | Exact audio | Inserted | Places | Source skipped | Source repeated | Matched (lab) | Lost blocks (lab) | Jumps (lab) | Render pause |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Loopback of CABLE Input | 87.4 % | 299 ms | 3 | 10 ms | 0 ms | 2.04 s | 34 | 4 | 21.0 ms |
| Input to Output 1 | 89.5 % | 358 ms | 23 | 17 ms | 2 ms | 2.86 s | 55 | 25 | 23.8 ms |
| Input to Output 2 | 94.1 % | 187 ms | 13 | 0 ms | 12 ms | 3.08 s | 32 | 15 | 24.1 ms |
| Input to Output 3 | 88.4 % | 395 ms | 25 | 78 ms | 0 ms | 2.75 s | 61.5 | 29 | 21.7 ms |

Exact audio is the share of the recorded time between the first and the last equal sample. It does not contain skipped source, which is a separate column. The first 10 ms of each playback differ from the source in all VMware recordings and are not counted.

**Meaning of the numbers of the laboratory:**

- *Matched*: the number of 10 ms blocks that correspond to the source, as a time. It is no measure of the quality, because it also depends on the length of the recording.
- *Lost block*: a block of the **recording** in which the signal was not recognized. A block counts completely even if only a part of it is damaged, and it also counts when silence was inserted and nothing of the source is missing.
- *Jump*: the source position after a defect is not the expected one. A negative jump means that time was inserted, a positive one that source is missing.
- *Exit code 1 of the Probe*: its own stricter check of continuity failed. The streams worked, and transport and storage were reported as `PASS`. It is neither a crash nor a contradiction to the result of the laboratory.

**Lost blocks must not be converted into missing milliseconds or percent.** The analyzer does not support it, and the exact values show it: 55 blocks would be 550 ms, but 358 ms were inserted and only 17 ms of the source are missing. The relation is different in each run.

**Counters of Windows.** All discontinuity, position and timestamp errors are zero, and no packet was marked as silent. Every packet has 480 frames and the position advances without a gap. So Windows delivered an uninterrupted stream whose *content* already contained the silence. The counters describe the delivery, not the content, and zero is no proof of intact audio.

**Comparison with Task #014.1B.** Only the loopback run is comparable: same driver version, same signal and reader, another VMware guest. Exact audio was 100, 88.1, 90.1, 77.9 and 79.8 percent there, and is 87.4 percent here. The insertions are of the same kind (77 to 124 ms there, 93 to 107 ms here). CABLE Output was never recorded before, so nothing older is comparable. Its defects look different: many short insertions instead of a few long ones.

Confirmed observations:

- Almost all insertions from CABLE Input to CABLE Output are digital silence of 15 to 17 ms, two are twice as long. They lie on a regular grid of about 15.6 ms.
- The Probe supplied its samples in time. The longest pause was 24.1 ms with a buffer of 200 ms. It also collected in time: at most 36 ms between two packets with a buffer of 100 ms.
- The time stamps of the packets are irregular and go backwards once to four times in each run, without the error flag of Windows.
- In the runs 2 and 3 CABLE Output first delivered 10 to 20 ms of the **previous** run. A program that starts to record can therefore receive a short remain of earlier audio. The loopback run shows no such remain.
- Three times about 1 to 10 ms of audio from about 4096 frames earlier were repeated.

Possible effects of VMware: the grid of 15.6 ms and the time stamps that go backwards fit to late timers. The experimental driver of this project had late timers in VMware too, and the recordings of VB-CABLE on the physical computer were exact. This is an indication and no proof.

Possible behavior of VB-CABLE: the silence, the repeated audio and the remains come from a place before the recording interface of Windows, which can be the buffer of the driver. 15.6 ms is also the normal timer interval of Windows itself, so a driver that depends on such a timer could show this elsewhere. Both explanations can be true together, and **the cause is not established**.

Possible limits of the measurement: the way to CABLE Output has no clean reference in this guest, and it was used for the first time. The same reader and signal gave complete recordings with other endpoints and on the physical computer, so the Probe does not produce such defects in general. Three short runs do not describe a long playback.

**Restart mark of Windows servicing.** `Component Based Servicing\RebootPending` did not exist 3.4 minutes after the start of Windows (end of experiment C) and existed after 26.7 minutes (experiment D). It is the only difference between both inventories. The time in between was not observed. Facts: the restart mark of the device stayed `False`, no file of VB-CABLE waits for a change, the installation log of the driver ended with `SUCCESS`, and the setup had ended before the last inventory without the mark. The longest earlier session with an inventory lasted 11.1 minutes, so it is also unknown whether this guest sets the mark without VB-CABLE. Background maintenance of Windows is possible, but nothing in the evidence names it. **The mark is not attributed to VB-CABLE.** The diagnostic tool handled it as intended: `Usable` with the separate finding `UnattributedRestartPending`. No risk for an installer follows from it. It only means that the restart of experiment E may also complete a change of Windows. The result of experiment E contains a later observation about its origin.

## Experiment E: audio after the first restart

It repeats experiment D after one normal restart, without any other change: same package, Probe, signal, reader, duration, number of runs, format, analysis, criteria, settings of VB-CABLE and virtual hardware.

Before the restart one additional observation is necessary: the keys of the Windows servicing and the log `Setup`, because the restart removes the mark. The evidence of D is already on the physical computer, and the new file is exported before the restart too.

| Question | Confirmed by | Refuted by |
| --- | --- | --- |
| Did Windows really restart? | Another start time and boot number, and the restart request in the System log | The same boot number |
| Does the restart complete the installation? | `Usable`, device without problem and restart mark, no unexpected difference to the end of experiment C | Another state |
| Are the default roles unchanged? | All six identifiers are equal | Any other identifier |
| Does the transport still work? | `Functional`, with or without interruptions | `Not functional` |

The time since the start of Windows was 27 minutes in D. The audio test of E was therefore planned after at least 25 minutes, so that the work of Windows after its start does not become an additional difference.

**Comparison of D and E**, defined before experiment E. `Compare-VbCableAudio.ps1 -Archive <zip>` runs on the physical computer, reads only the archive, and opens no audio device:

1. It first lists different conditions: files of the package, signal, volumes, format, number of runs, build of Windows, settings of VB-CABLE, and a time since the start of Windows that differs by more than five minutes. With such a difference the numbers are only described.
2. The state, the default roles and all other facts are compared with the inventories.
3. The result class of D and E is compared. Only this decides whether E is called the same, better or worse.
4. For each number all three values of D and E are shown: exact audio, inserted time and places, skipped and repeated source, matched time, lost blocks, jumps, render pause. If the ranges overlap, no difference can be seen. If they are apart, this is an observation.
5. The loopback run is shown separately, because it is a single run of another way.

No number of this comparison can prove an effect of the restart. Three runs after one start of Windows are not three independent restarts, several numbers describe the same defect, and the values of D already differ strongly from each other (13 to 25 insertions). Even three values that are all better than all three values of D occur by chance in one of 20 cases, and with several numbers more often. Equal interruptions in E mean only that the restart did not remove them in this guest.

### Result of experiment E, January 2, 2027: functional, with interruptions

Performed by the project owner after one normal restart, and evaluated from `VbCableLab-v2-20270102-151248.zip` (31738107 bytes, SHA-256 `B02F22C541D31DBC9EB566C57FCF14D0FB786FA927B5FBA7B7775C4878A425DC`, observations `20270102-150338-E-servicing-before-restart`, `20270102-151038-E-after-restart` and `20270102-151211-E-audio-after-restart`). All earlier observations in the archive are unchanged.

| Question | Evidence |
| --- | --- |
| Restart | Requested with `shutdown.exe` at 15:04:23, Windows started at 15:04:50, boot number 11 instead of 10 |
| Installation | `Usable` / `Confirmed` / `None`, version 3.5.2.0, problem code 0, three active endpoints, CABLE Input could be opened. **No difference** to the end of experiment C, result `Expected` |
| Default roles | All six unchanged |
| Transport | The test signal arrived at CABLE Output in 3 of 3 runs. No run was continuous. All error counters of Windows are zero |

**VB-CABLE transports audio both before and after the restart in this guest, and the restart did not remove the interruptions.** The result class is the same as in D.

Exact values, mean of both channels:

| Run | Exact audio | Inserted | Places | Source skipped | Source repeated | Matched (lab) | Lost blocks (lab) | Jumps (lab) | Render pause |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Loopback of CABLE Input | 83.7 % | 388 ms | 5 | 77 ms | 0 ms | 1.92 s | 45.5 | 9 | 23.8 ms |
| Input to Output 1 | 82.6 % | 596 ms | 36 | 171 ms | 0 ms | 2.48 s | 93 | 37 | 18.8 ms |
| Input to Output 2 | 78.8 % | 716 ms | 47 | 420 ms | 0 ms | 2.15 s | 124 | 52 | 19.4 ms |
| Input to Output 3 | 78.4 % | 722 ms | 45 | 311 ms | 11 ms | 2.13 s | 125.5 | 48 | 31.5 ms |

Range of the three runs from CABLE Input to CABLE Output:

| Number | D | E | Ranges |
| --- | --- | --- | --- |
| Exact audio | 88.4 to 94.1 % | 78.4 to 82.6 % | apart |
| Inserted | 187 to 395 ms | 596 to 722 ms | apart |
| Source skipped | 0 to 78 ms | 171 to 420 ms | apart |
| Source repeated | 0 to 12 ms | 0 to 11 ms | overlap |
| Longest render pause | 21.7 to 24.1 ms | 18.8 to 31.5 ms | overlap |

The interruptions in E were stronger than in D. This is an observation, and **neither the restart nor VMware is its established cause**.

**Limitation of the comparison.** The project owner deliberately ran the audio test about 7 minutes and 21 seconds after the start of Windows instead of the planned 25 minutes. In D it was 27 minutes. So the restart and the time since the start differ together, and their effects cannot be separated. The comparison tool now names such a difference. The test is not repeated for this reason, because no decision depends on it.

**Restart mark of Windows servicing.** The observation before the restart explains the mark of experiment D better: a maintenance task of Windows (`CbsTask`) processed language and edition packages of Windows from 14:32:15 on. The only unfinished servicing session was queued at 14:32:40 and delayed at 14:32:44, almost nine minutes after the setup had ended. None of the recorded packages belongs to VB-CABLE. The unfinished session itself names no package, so the last step is a conclusion. After the restart the mark is gone.

**Consequences.** The installation is complete and stable over a restart, so experiments F and G can start from it. The restart that the manufacturer asks for stays a part of the installer design. The continuity of the audio is not a question of the installation: it is outside the rest of Task #016.2, and no further audio measurement is planned there unless a concrete defect of the installation is found.

## Experiment F: the same version is installed again

`RepeatedInstall` starts the original setup with `-i -h` while the same version is installed and works. It answers what happens if this occurs by mistake, and whether the setup could later serve as a repair. **It does not prepare a reinstallation by the product: an installer must keep a working VB-CABLE and must not start the setup for the same version.**

It starts from the snapshot `016-02 Installed, restarted`, with the unchanged scripts of package v2.

| Question | Source of the answer |
| --- | --- |
| Does the setup detect the installation? | Window titles, duration, and whether the installation log of Windows gets new entries. The setup itself writes no known log, so a detection can only be concluded |
| Repair, reinstallation or removal? | `setupapi-extract.log`, and `timeline.tsv`, which records each second whether the device and the endpoints disappear |
| Dialogs, exit code | `run.json`, and the notes of the operator for the text of a window |
| Duplicates | Number of devices and driver packages, rules D4 and S2 |
| Identifiers of the endpoints | Comparison `prepared` -> `after`. A new identifier appears as one removed and one added endpoint, rule D4 |
| Latency and sample rate | The registry values 7168 and 48000, rule D5 |
| Six default roles | Comparison, rule D6, and temporary changes in `timeline.tsv` |
| Restart | The mark of the device and the marks of Windows, rules D5, D9 and S1 |
| Still usable | Independent diagnostics, and one opened stream on CABLE Input. No audio test |

| Outcome, defined before the experiment | Meaning for the installer |
| --- | --- |
| No difference, exit code 0, `Usable` | An accidental second start is harmless in this guest. The installer still skips it |
| A changed setting, identifier or default role | A second start damages settings of the user. It must be prevented, and a repair needs a backup and a warning |
| A second device or package, or a removal | The setup must never be started over an existing installation, also not for a repair |
| A window, or no end within the limit | `-i -h` is not silent in this state. A repair cannot use it without a user |
| Another exit code with an unchanged state | A possible sign of a detection. One observation does not define the code |

Limits of the observation: a file that is replaced by an identical one is not visible in the inventory. An event shorter than one second can be missed in the device timeline, but not in the installation log of Windows. The mark of Windows servicing can appear by itself in a longer session.

A simulation with the real inventory of experiment E and the unchanged rules of package v2 gave the intended result for each of these outcomes: a new identifier, a second package, a second device, a removal and a window are `Unexpected` or `Inconclusive`, and a changed latency, role or restart mark needs a review.

### Result of experiment F, January 2, 2027: passed with documented observation

Performed by the project owner from snapshot 2, and evaluated from `VbCableLab-v2-20270102-152358.zip` (31767998 bytes, SHA-256 `76FB87A6999A7FD2EB2AFEA6476B17A8D43377C66FB3D4EAFEFB2DD51C036686`, observations `20270102-152244-RepeatedInstall` and `20270102-152348-F-after`). The return to snapshot 2 deletes this evidence in the guest, so later archives do not contain it.

| Question | Evidence |
| --- | --- |
| Result of the laboratory | `ExpectedWithReview`, only because of the certificate time below |
| UAC | The expected program and the verified publisher, approved by the project owner |
| Setup | Started at 15:23:16.455, ended by itself after **88 ms** with exit code 0. The installation in experiment C needed 10.1 s |
| Installation log of Windows | **No new entry.** Windows recorded no installation, removal or repair of a device |
| Device, endpoints, default roles | Read each second and never changed. All identifiers are the same |
| Inventory | No difference of device, package, files, registry, latency (7168), sample rate (48000), roles or restart marks. The only difference is the certificate time below |
| Afterwards | `Usable` / `Confirmed` / `None`, and CABLE Input could be opened |

**The existing installation was preserved.** The duration, the empty installation log and the unchanged inventory fit together: this call changed nothing that the laboratory can see. Why the setup ended so early is not known. A detection of the installed version is a plausible explanation, not an observation, and nothing is claimed about the inside of the setup.

Consequences:

- **The exit code 0 does not tell an installation from a call without an effect.** Both gave 0. `Usable` alone does not tell them apart either, because VB-CABLE worked before. Only the comparison of the states before and after shows what happened.
- A second call is no repair of a working installation. Nothing is known about a damaged one.
- The design stays: an installer skips the setup when a compatible VB-CABLE works.

Limits: the setup ran shorter than the interval of 200 ms between two observations, so its process was not seen in the list and a window of this short time could have been missed. The project owner saw none. A file that was replaced by an identical one would not be visible.

**Certificate.** The store time of GlobalSign Root CA - R6 (`AuthRoot`) changed from 14:23:19.692 to 15:23:18.606, about two seconds after the end of the setup. The certificate itself, the number of 22 and the other times stayed the same, and Windows recorded no event. What wrote the entry again is not known. No further experiment is made for it.

## Experiment G: silent removal

`Removal` starts the original setup with `-u -h` while VB-CABLE works. It starts from snapshot 2 and not from the state after F, with the unchanged scripts of package v2. Nothing is cleaned or repaired afterwards, because the remains are the subject of experiment H.

| Question | Source of the answer |
| --- | --- |
| Success, exit code, duration, remaining processes | `run.json`, and the independent inventory |
| Dialogs and security questions | Window titles in `run.json`, and the notes of the operator |
| Device and endpoints | Inventory, and `timeline.tsv` for the order |
| Driver package | Published `oem*.inf`, the folder in the driver store, and `setupapi-extract.log` |
| Remaining files and registry keys | The line `Files, registry` and the lists in `after/inventory.json` |
| Six default roles | Comparison, rule D6, and temporary changes in `timeline.tsv` |
| Restart | The mark of the device, the marks of Windows, and pending changes of files of VB-CABLE |
| Classification | The diagnostic tool of Task #016.1 |

| Outcome, defined before the experiment | Meaning for the uninstaller |
| --- | --- |
| `NotInstalled`, no window | A silent removal is possible in this guest after the UAC dialog |
| `PackageWithoutDevice` | The device is gone, the package stays. The diagnostics would then recommend a repair although the user wanted the removal, so the uninstaller needs its own record |
| `RestartRequired`, or pending changes of files | The removal ends only with a restart, which experiment H examines |
| `Usable` | The call removed nothing. The exit code alone would hide this, as experiment F shows |
| A window, or no end within the limit | `-u -h` is not silent |

**`Expected` does not mean that nothing is left.** The rules of package v2 compare the differences, and a file or key that stays is no difference. The remains are therefore read from the inventory. A simulation with the real inventory of snapshot 2 confirmed this, and gave the intended result for the outcomes above.

The product keeps VB-CABLE by default and removes it only after a separate decision of the user, because other applications can use it; see `INSTALLER-REQUIREMENTS.md`.

### Result of experiment G, January 2, 2027: the device is removed, the driver package stays

Performed by the project owner from snapshot 2, and evaluated from `VbCableLab-v2-20270102-153515.zip` (31762261 bytes, SHA-256 `1833C7ED0F4D1EE551D3045CF9E2458AB8E0947AB6C2AEEBAA32E05998E7BA97`, observation `20270102-153423-Removal`). This is the state before a restart. A complete removal is not claimed.

| Question | Evidence |
| --- | --- |
| Result of the laboratory | `ExpectedWithReview`: the state below, the stopped service and two counters of Windows for it |
| UAC | The expected program and the verified publisher, approved by the project owner |
| Setup | Started at 15:34:47.156, ended by itself after 218 ms with exit code 0. No child process, nothing visible. Its hidden main window was seen |
| Installation log of Windows | One entry: `Delete Device - ROOT\MEDIA\0000` with the command line of the setup, `Query-and-Remove succeeded`, `SUCCESS`. **No entry about a deleted driver package** |
| State | `PackageWithoutDevice` / `Confirmed` / `OfferRepair`, not usable, no restart mark |
| Six default roles | Unchanged, also in the observation each second |

All 19 differences were read one by one:

| Kind | Number | Content |
| --- | --- | --- |
| Device | 1 | `ROOT\MEDIA\0000` removed |
| Endpoints | 3 | CABLE Input, CABLE In 16ch and CABLE Output changed from `Active` to `NotPresent`. Windows keeps such records |
| Service | 1 | `VBAudioVACMME` changed from `Running` to `Stopped` |
| Files | 5 | The whole content of `%ProgramFiles%\VB\CABLE` removed: setup, Control Panel, INF file and two icons. An empty folder would not be recorded |
| Registry, service | 3 | The reference to the device removed, two counters of Windows set to 0 |
| Registry, uninstall entry | 6 | The key and its five values removed |

What is left:

| Kind | Content |
| --- | --- |
| Driver package | `oem8.inf`, 3.5.2.0 |
| 4 files | `.sys`, `.inf` and `.cat` of the package and the `.ini` of Windows, all in the driver store and unchanged |
| Service registration | `VBAudioVACMME`, stopped, start type manual, with 4 keys |
| 3 keys with settings | `SOFTWARE\VB-Audio`, `SOFTWARE\VB-Audio\Cable` and `Services\VB-Cable`. Latency 7168, loopback 1 and sample rate 48000 are unchanged |
| Endpoint records | 3, `NotPresent` |

**The evidence is consistent with a removal of the device by the setup that leaves the driver package in Windows.** Whether this is intended by the manufacturer is not known. The setup also removes its own copy and its entry in the list of programs, so Windows offers the user no visible way to remove the rest.

Consequences:

- **The state `PackageWithoutDevice` is a normal result of a deliberate removal.** It looks the same as an installation that lost its device, and the diagnostics cannot tell them apart. The recommendation `OfferRepair` must therefore never start anything and must not be presented as a defect; see `INSTALLER-REQUIREMENTS.md`, section Respecting a Deliberate Removal.
- Exit code 0 now stands for an installation, a call without an effect, and a removal that leaves the package. It is no proof of any of them.
- Nothing is cleaned by hand, neither here nor by the product. The setup of the manufacturer is the only mechanism.

## Experiment H: the removed state after a restart

One normal restart after G and one inventory with `-AfterExperiment Removal`. The state at the end of G is the comparison, so no other inventory is necessary before the restart, and there is no waiting period.

| Question | Source of the answer |
| --- | --- |
| Did Windows restart? | Start time, boot number, rule S6 |
| What is left? | Package, files, registry keys, service and endpoint records in `inventory.json` |
| Did the restart change something? | Comparison with the end of G |
| Six default roles | The printed names, and rule D6 |

With the state `PackageWithoutDevice` the laboratory reports `ExpectedWithReview`, because its expected state is `NotInstalled`. This examination is done in advance: **experiment I may follow directly if all these points are true**, otherwise it waits for an evaluation.

1. Windows was restarted, and everything was read.
2. The state is `PackageWithoutDevice` / `Confirmed`, without a device of VB-CABLE.
3. There is no difference to the end of G, except certificates or the three `NotPresent` endpoint records that Windows removed.
4. All six default roles are unchanged.
5. The evidence is exported and verified, and snapshot 3 exists.

### Result of experiment H, January 2, 2027: the restart does not remove the driver package

Evaluated from `VbCableLab-v2-20270102-154414.zip` (31770416 bytes, SHA-256 `0DE925884EBA8A2EAF0390975BF19883E628FD79218B1410BD4EC4526EC3EC6B`, observation `20270102-154300-H-after-restart`). Windows was restarted at 15:40:48 and started at 15:41:03, and everything was read. The assumption of the scenario, that the restart completes the removal, is **refuted**.

| Question | Evidence |
| --- | --- |
| State | Still `PackageWithoutDevice` / `Confirmed`. No device |
| Left | The same package `oem8.inf` with its four files in the driver store, the service registration (stopped, manual), and six registry keys with the unchanged settings |
| Differences to the end of G | Six, all removals: the three `NotPresent` endpoint records, and the key `Enum` of the service with its two counters |
| Six default roles | Unchanged |
| Result of the laboratory | `ExpectedWithReview`, as announced before |

**Deviation from the procedure.** Point 3 of the conditions allowed only certificates and the three endpoint records. The three registry differences of the key `Enum` were not foreseen, so by the written rule experiment I had to wait for an evaluation. The project owner continued directly. The later evaluation found no influence on the validity of H or I:

- Windows keeps its own list of the devices of a service in `Enum`. It was already empty at the end of G (both counters 0), so its removal is no new change of VB-CABLE.
- Experiment I recorded its own start state. It is the same as in H in every recorded part, apart from the data of the new start of Windows, and its preparation changed nothing.
- The state `PackageWithoutDevice` is one of the permitted start states of `Reinstall`.

So the conditions were too narrow, not the evidence, and no repetition is necessary.

## Experiment I: installation after a removal

`Reinstall` starts the original setup with `-i -h` from snapshot 3 or its identical running state. The scenario accepts `NotInstalled`, `PackageWithoutDevice` and `IncompleteInstallation` and refuses every other state. So package v2 supports both possible results of H without a change.

| Question | Source of the answer |
| --- | --- |
| Outcome, exit code | `run.json` and the independent diagnostics |
| Device, version, duplicates | Rules S2 and S3. More than one device or package is `Unexpected` |
| Endpoints | Comparison. The old identifiers become active again, or new ones appear beside the old records |
| Six default roles | Rule D6, and temporary changes in `timeline.tsv` |
| Opened stream | One inventory with `-CheckPlayback`. No audio test |
| Restart | The mark of the device and the marks of Windows. No further restart is made only for the experiment |
| Settings | The registry values. **Limit:** the kept values are equal to the values of a fresh installation, so a reuse cannot be told from a new default. Nothing is changed to find this out |

| Outcome, defined before the experiment | Meaning for the installer |
| --- | --- |
| `Usable`, one device and one package | The original setup restores VB-CABLE after its own removal, without a manual cleanup |
| The state stays `PackageWithoutDevice` | A new installation needs another way. This would be a blocker for the installer |
| A second device or package | An installation over the remains is not allowed |
| `RestartRequired` | The installer reports the restart as necessary. In every other case it still tells the user what the manufacturer asks for |

A package that gets another number, for example `oem9.inf`, is also reported as `Unexpected`, because the rules see one removed and one added package. This needs an examination and would be no failure of the installation.

A simulation with the real inventories of G gave the intended result for these outcomes of H and I.

### Result of experiment I, January 2, 2027: VB-CABLE works again, with new endpoint identifiers

Evaluated from `VbCableLab-v2-20270102-154840.zip` (31803538 bytes, SHA-256 `CC3C416EB478051146A269F94518889A8C12A8EE2EA88BC2E04015EFFD5CA9BB`, observations `20270102-154719-Reinstall` and `20270102-154831-I-after`).

| Question | Evidence |
| --- | --- |
| Result of the laboratory | `Expected`: 21 differences, each with a rule |
| Setup | Started at 15:47:46 after the approved UAC dialog, ended by itself after 9.3 s with exit code 0. Nothing visible, no child process |
| State | `Usable` / `Confirmed` / `None`. One device `ROOT\MEDIA\0000`, 3.5.2.0, one package |
| Driver package | Windows reported it as already imported and used the package that G had left, `oem8.inf` |
| Restored | Device, service, five program files, uninstall entry |
| Opened stream | CABLE Input could be opened. No audio test |
| Six default roles | The same as before G, in every observation |
| Restart | No mark of the device or of Windows. The manufacturer still asks for a restart, and none was examined after I |
| Settings | The known values. As announced, a reuse cannot be told from new defaults |

**All three endpoint identifiers are new.** CABLE Input, CABLE In 16ch and CABLE Output have other GUIDs than before the removal, while the names, the form factors, the hardware ID and the instance ID of the device are the same. This was compared independently in the inventories before G and after I. A stored endpoint identifier is therefore not valid after a removal and a new installation. [VB-CABLE-INTEGRATION.md](../VB-CABLE-INTEGRATION.md#endpoint-identifiers) describes the consequences.

## Acceptance Review

Experiments A to I were performed by the project owner on January 2, 2027, who then accepted the research with its documented limitations. This table compares every experiment with the criteria that were defined before.

| Experiment | Assumption | Review |
| --- | --- | --- |
| A. Baseline | The guest is clean and stable | Confirmed |
| B. Declined UAC dialog | Nothing changes | Confirmed for VB-CABLE: error 1223, the setup did not start. Documented observation: three root certificates, probable trigger only |
| C. First installation | `-i -h` installs without a window | Confirmed, with documented observations |
| D. Audio before the restart | VB-CABLE works before the restart | Confirmed for the function: the signal arrived in every run, with interruptions of unknown cause |
| E. Audio after the restart | The restart completes the installation | Confirmed by the criteria: complete, and the same result class. The restart did not remove the interruptions |
| F. Same version again | No duplicates | Confirmed. The call had no visible effect and also gave exit code 0 |
| G. Removal | `-u -h` removes without a window | Confirmed for the device. The driver package stays |
| H. Restart after the removal | The restart completes the removal | **Refuted.** The package stays. One deviation from the procedure without influence on the result |
| I. Installation after the removal | A new installation works | Confirmed, with new endpoint identifiers |

Nothing in A to I prevents the development of an installer. What the results mean for it is in [VB-CABLE-INTEGRATION.md](../VB-CABLE-INTEGRATION.md#findings-of-the-experiments). The interrupted audio of D and E stays a separate limitation of this guest and no subject of the installer.

### Defects of package v1, corrected in package v2

Package v1 and its evidence stay unchanged.

1. `FINISHED: nothing unexpected was seen` was printed although the comparison contained a difference.
2. The inventory recorded only the number of root certificates.
3. The signature check ran between both inventories, so its effect appeared as an effect of the experiment.
4. An empty `StartedAt` or `ExitedAt` was saved as `{}`, and the console did not show `StartError`.
5. Access denied was not distinguished from other failed starts.

## Evidence

Each observation has its own folder `<time>-<label>`. An experiment contains `before`, `prepared`, `after`, `started.json`, `timeline.tsv` (processes, windows, devices, endpoints and roles with the time of each change), `run.json` (command line, result, findings with their rules, both comparisons, and what is known about the process), `events.json`, `setupapi-extract.log` and `console.txt`. A blocked experiment contains only what existed until then. The evaluation after a restart is in `restart.json`. The names of the user and the computer are replaced.

## Limits

- The UAC dialog is on the secure desktop. Only its process `consent.exe` can be seen, not its content.
- The text inside a window of an elevated program cannot be read. Only the title and the class are recorded, so the operator has to note the text.
- The snapshots of processes and windows are taken about five times per second. A shorter window can be missed.
- Windows passed the working directory to the elevated setup and gave its exit code in experiment C. The exit code is reported as unknown if Windows does not give it.
- A stream that could be opened does not prove that sound is transported without errors. The audio test of D and E proves the transport, but it was damaged in both VMware guests, so it cannot judge the quality on a physical computer.
- The results cover one guest with one version of Windows 11, without an internet connection and without memory integrity. They say nothing about Arm64, older versions of VB-CABLE or an upgrade.
- The times of the stores and of the events are facts of Windows, and both can change without a visible reason. The service names of an event are read later and only say who has the process ID at that time.
- The inventory of package v2, including the certificate reader, worked in the guest. Its phases and rules were used in all experiments from C to I. Outcomes that did not occur there, for example a second device, were only tested with simulated data. An event can become readable later than it happened, so its own time decides about the phase, not the inventory in which it appears.
- The inventory looks for files, services and registry keys of VB-CABLE by their known names and places. Something that the setup would create under another name or elsewhere is not found by it. The installation log of Windows is a further source for the driver package.
- The guest checks are a protection against a mistake, not against an attacker.

## Tests

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\SmartQuietCinema.Tests\VbCableLab.Tests.ps1
```

They use simulated inventories, the exact sequence of experiment B with public certificate data, and a harmless program instead of the setup. With `-PrivateEvidence <folder>` they also read the archives of the real experiments A and B. This evidence is never changed and never added to Git; without the parameter these cases are reported as skipped. On a physical computer they also start the scripts from a folder without the vendor archive and expect a refusal.
