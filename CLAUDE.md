Always write and update this file in English, regardless of the language the user writes in.

@AGENTS.md

# Claude Code Notes for SmartQuietCinema

This file holds only durable information: architecture, working rules, and build and test commands. Do not record current status, experiment results, or test counts here.

## Solution Layout

`SmartQuietCinema.slnx` contains:

| Project | Purpose |
| --- | --- |
| `SmartQuietCinema.Core` | Platform-independent DSP (`DSP/`), interfaces, and models. `net10.0`. |
| `SmartQuietCinema.Platform.Windows` | WASAPI loopback capture, device enumeration, A/B sample storage. NAudio.Wasapi. |
| `SmartQuietCinema.Maui` | UI, localization (RESX), view models. Targets Android, iOS, Mac Catalyst, and Windows. |
| `SmartQuietCinema.Tests` | xUnit tests plus standalone PowerShell scenario tests (`*.Tests.ps1`). |
| `SmartQuietCinema.Helper` | Small program that runs one fixed task with administrator rights for VB-CABLE, or a task for the data of the user for the installer. |
| `Installer` | Inno Setup script, its languages and `Build-Installer.ps1`. No project. |
| `SmartQuietCinema.Tools.AudioTestBench` | Offline DSP CLI, `Invoke-LatestCaptures.ps1` for numbered A/B outputs, and `Check-Log.ps1` for the application log. |
| `SmartQuietCinema.Tools.VbCableDiagnostics` | Read-only console report about the installed VB-CABLE. Uses the component of the application. |
| `SmartQuietCinema.Tools.VbCableLab` | Scripts that observe the original VB-CABLE setup inside an isolated VMware guest (Task #016.2). No project, not a part of the product. |
| `SmartQuietCinema.Driver.VirtualAudio` | Experimental SysVAD-based WaveRT render driver (`Experimental` folder, excluded from solution builds). |
| `SmartQuietCinema.Tools.VirtualAudioProbe` | Experimental endpoint/PCM transport probe, NAudio and native COM WASAPI capture paths, VMware scripts. |

`SmartQuietCinema.Tests` compiles some Platform.Windows, MAUI and Probe sources directly through linked `<Compile Include>` items (for example `WindowsSampleStorage.cs`, `PacketContinuity.cs`, `NativePacketReader.cs`, `SequenceAlignment.cs`, `EndpointIdentity.cs`, `WindowsVbCableInspector.cs`, `IWindowsDeviceSource.cs`, `DeviceQueryNative.cs`, `WindowsVbCableDeviceEnabler.cs`, `IWindowsDeviceControl.cs`, `DeviceControlNative.cs`, `WindowsVbCableInputEnabler.cs`, the files of `Elevation/` except the ones that start a real process, `UserDataMaintenance.cs`, `DiagnosticReport.cs`, `WindowsPowerMonitor.cs`, `WindowsUserPresence.cs`, the files of the log and the session marker in `Diagnostics/`, `AudioPolicyConfigClient.cs` and the other files of the application routing adapter except those that need NAudio or a Windows target, and `LanguageCatalog.cs`, `LocalizationService.cs`, `ProcessingMessages.cs`, `ProcessingNotice.cs`, `ExitPrompt.cs`, `ExitCoordinator.cs`, `ResumePrompt.cs`, `ResumeCoordinator.cs`, `SingleInstanceGate.cs`, `DiagnosticModeRequest.cs`, `StartupOptions.cs`, `DiagnosticMode.cs`, `DiagnosticModeCommand.cs`, `DiagnosticShortcut.cs`, `ApplicationMessages.cs`, `ApplicationSelectionPrompt.cs`, `ApplicationRecoveryPrompt.cs`, `ApplicationCoordinator.cs`, `WindowSizePlanner.cs`, `LogTexts.cs`, `SessionRecovery.cs`, `UserInterfaceCallback.cs`, `BuildIdentity.cs`, `ApplicationRun.cs` and `MainPageViewModel.cs` from the MAUI project; `MauiReplacements.cs` supplies the few MAUI types of the view model), and embeds the RESX files and `MainPage.xaml` of the MAUI project. Keep those files free of dependencies the test project does not reference.

## Virtual Audio Driver Source

- The repository does not track the full driver source. `Prepare-SysVad.ps1` stages pinned upstream SysVAD (revision `d49bb7d72f3651952b2b6e4ad28d14fe2247eb69`) into the ignored `SmartQuietCinema.Driver.VirtualAudio/obj/SysVAD` tree and applies scripted edits plus `SysVad-Preflight.patch`, `SysVad-AdapterOwnership.patch`, and `SysVad-TimerBoundaries.patch`.
- Tracked driver inputs are `minipairs.h`, `SmartQuietCinemaVirtualAudio.inx`, the `.vcxproj`, the patches, and `Prepare-SysVad.ps1`. Any lasting change to staged files such as `EndpointsCommon/minwavertstream.cpp` must be expressed as a tracked patch or script edit, or it is lost on the next staging.
- When citing line numbers in staged source, name the exact staged tree; `obj/` may contain several preserved staging copies.
- See `SmartQuietCinema.Driver.VirtualAudio/README.md`, `STATIC-ANALYSIS.md`, and `HYPER-V-VALIDATION.md` for the build, signing, and lab runbooks.

## Build and Test Commands

Run from the repository root.

```powershell
dotnet build SmartQuietCinema.slnx
dotnet test SmartQuietCinema.Tests/SmartQuietCinema.Tests.csproj
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\SmartQuietCinema.Tests\<Name>.Tests.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Installer\Build-Installer.ps1
dotnet run --project SmartQuietCinema.Tools.AudioTestBench -- "input.wav" "output.wav"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\SmartQuietCinema.Tools.AudioTestBench\Invoke-LatestCaptures.ps1
dotnet build SmartQuietCinema.Tools.VirtualAudioProbe/SmartQuietCinema.Tools.VirtualAudioProbe.csproj
```

- The PowerShell scenario tests are plain Windows PowerShell 5.1 scripts, not Pester; run each one individually.
- `Build-Installer.ps1` creates `Installer\out\SmartQuietCinema-Setup-<version>-x64.exe`. Never run that file on the host; `Installer.Tests.ps1` uses a harmless test build instead.
- The probe's `self-test`, `list`, `defaults`, and `route-check` commands do not initialize audio streams. Keep experimental endpoint checks and live driver tests in the designated guest.
- The probe's `route-run` command opens real capture and playback streams through the production routing session. Run it only in the designated guest.
- The probe's `route-analyze <hda.wav> <new-csv>` command analyzes recorded route evidence offline and opens no audio device.
- The probe's `cable-sequence <CABLE-Input-ID> <CABLE-Output-ID> --trace <new-csv>` command plays and records inside VB-CABLE. Run it only in the designated guest, through `SmartQuietCinema.Tools.VbCableLab/Test-VbCableAudio.ps1`.
- Route telemetry is opt-in (`AudioRouteTelemetry`, `route-run --telemetry`). Keep audio-thread recording allocation-free, lock-free and formatting-free, and export only after the streams stop.
- The driver builds only from a WDK developer shell after staging SysVAD:
  `MSBuild.exe .\SmartQuietCinema.Driver.VirtualAudio\SmartQuietCinema.VirtualAudio.vcxproj /t:Build /p:Configuration=Debug /p:Platform=x64 /p:WindowsTargetPlatformVersion=10.0.28000.0`

## Application Log

- `LOGGING.md` describes the log, its event catalog, retention, privacy, the handling of fatal errors and the recovery after an interrupted session.
- Search logs by event identifiers and by the values in braces, never by texts, because the texts depend on the selected language. `SmartQuietCinema.Tools.AudioTestBench/Check-Log.ps1` does this for an acceptance; its tests are in `SmartQuietCinema.Tests/Check-Log.Tests.ps1`.
- The log must not claim more than was verified: an own change only after an own request to Windows, and never who caused another change.
- Never write to the log from an audio callback. Tests and simulations must use their own folder, never the log or the session marker of the installed application.

## VB-CABLE Diagnostics

- `VB-CABLE-INTEGRATION.md` describes the official package, the identity rules, the states and the design of a later installer; `VB-CABLE-LICENSING.md` describes the conditions for a distribution.
- The inspection only reads. Add a native function only if it cannot change the system, and extend the permitted list in `VbCableInspectionTests`. Never execute a program of the manufacturer on the host.
- `VbCableDecisionPolicy` and `VbCableResultEvaluator` in Core contain all decisions about an installation or an activation. Extend them instead of deciding in a caller, and keep them free of side effects.
- `CM_Enable_DevNode` is the only function that changes a device. Keep it behind `IWindowsDeviceControl`, out of `DeviceQueryNative`, and never call it in a test, on the host or from a tool. `OnlyTheAdapterCanEnableADevice` checks its users.
- Enable only what processing requires: the device and CABLE Input. CABLE Output and CABLE In 16ch keep the state that the user has chosen.
- A diagnosis is a recommendation and never an authorization. A failed or uncertain inspection must never count as a missing driver.
- Never add vendor binaries or the vendor package to Git.
- Find VB-CABLE by hardware ID and form factor directly before its use. Its endpoint identifiers change with a removal and a new installation, so never trust a stored one alone.
- `SmartQuietCinema.Tools.VbCableLab` can start the setup of the manufacturer. Never weaken its guest check, its typed confirmation or its rule never to end the setup, never let a difference without a rule in `VbCableRules.ps1` give a clean result, and never run `Invoke-VbCableInstallation.ps1` or `Invoke-VbCableRemoval.ps1` from a folder with the vendor archive on the host. Its tests are in `SmartQuietCinema.Tests/VbCableLab.Tests.ps1`.

## Installer

- `Installer/README.md` describes the implementation. `InstallerTests` compares the script with the names and flags of the application; change both sides together.
- `SmartQuietCinema.Helper` gets administrator rights. Its tasks for VB-CABLE must never run on the host. Keep its arguments fixed, and never let it trust its caller.
- `Directory.Build.props` is the only source of the version. Never write a version anywhere else.
- `INSTALLER-REQUIREMENTS.md` contains the approved requirements for installation, maintenance and uninstallation, separated from existing behavior and open decisions. Keep this separation, and never describe a planned function as implemented.
- A downgrade is permitted by a decision of the project owner. Never add a prohibition that is based only on the version.
- The object names of the single application instance and the location of the settings are a basis for the installer. Never change them, the publisher name or `ApplicationId` without a migration.

## Host Safety Rules

The host machine is the owner's daily work and gaming computer.

- Never install, start, or load the experimental kernel-mode driver on the host. All driver runtime experiments run inside the VMware test VM.
- Never change host BIOS/UEFI, BCD, Hyper-V, VBS, Secure Boot, BitLocker, CPU/GPU clocks, voltages, power settings, global timer settings, or the NVIDIA driver.
- Modifying, rebuilding, re-signing, uninstalling, or reinstalling the kernel-mode driver requires the owner's prior approval. Before asking, present the specific suspect code, the rationale, the risks, and the verification and recovery plan.

## Diagnostics Discipline

- Every new experiment must test one named hypothesis with confirmation and refutation criteria defined in advance, and its outcome must change a subsequent engineering decision.
- Prefer targeted source analysis, deterministic user-mode models, and minimal instrumentation over new general-purpose diagnostic infrastructure, reports, or archives.
- Base conclusions on the actual source and evidence archives, not on handover summaries.

## User Experience

- `AGENTS.md` (section User Experience Principles) is mandatory for all product development: whenever a problem can be resolved safely and reliably through a single explicit user action, offer that action directly.
- Design for users without technical knowledge: prevent invalid operations, do safe intermediate steps automatically, ask only for necessary decisions, verify outcomes, and give manual instructions only as the last resort.
- Convenience never overrides informed consent, security boundaries, ownership rules or the protection against destructive operations.

## Interaction Rules

- Follow `AGENTS.md` for language: explanations and progress reports to the owner use Russian unless requested otherwise, and project documentation and source comments use English. Keep commands, paths, hashes, and identifiers unchanged when translating.
- Document every method you add from now on, including private helpers, with `///` XML documentation in English. Explain every unusual or complex calculation: prefer extracting it into a documented method or named constant with `<remarks>` describing the formula, units, and assumptions; otherwise use an English `//` comment directly above it. Do not retroactively document existing code unless the owner asks.
- The em dash (U+2014) and the en dash (U+2013) are not allowed in any project-authored human-readable text. Use the ordinary hyphen-minus (U+002D) instead, with the spacing that the sentence needs. This is permanent and applies to all languages, the interface, documentation, comments, instructions and commit messages; see `AGENTS.md` (section Typography).
- The interface supports seven languages: `be-Latn`, `be`, `de` (caption DE), `en`, `es`, `uk` and `ru`. The localization rules in `AGENTS.md` (section Localization) are mandatory for every change of a RESX file, of `LanguageCatalog` or of the language selection. In particular, the project owner controls the Belarusian Latin (`be-Latn`) orthography: never remove, replace or normalize its diacritical marks without explicit prior approval. Settings are "налады" and "nałady" in Belarusian; `AGENTS.md` defines the use.
- Any PowerShell command the owner must type manually must fit on one physical line. Package multi-step procedures as Windows PowerShell 5.1 scripts.
- The Git workflow in `AGENTS.md` (section Git Workflow) is mandatory: `master` holds only manually accepted versions, and every task is implemented in its own `feature/`, `fix/`, `refactor/` or `docs/` branch named `<task-number>-<short-description>`. Create the branch before the first change and prepare the acceptance package from it.
- Commit, merge (`git merge --no-ff`), push or delete a branch only after explicit authorization by the owner, each one separately. Never force-push, rewrite accepted history, or use `git add -A` while unrelated changes exist.
