# Installer and Uninstaller Requirements

Status: **approved requirements. Implemented since Tasks #016.5 and #017, and not accepted yet.** [Installer/README.md](Installer/README.md) describes the implementation. It was only tested with simulations and replacement programs; its behavior in a real Windows is the subject of Task #018. The rules for VB-CABLE were approved on December 29, 2026 and January 2, 2027, the rules for installation and maintenance on January 2, 2027.

## How to Read This Document

| Kind | Where |
| --- | --- |
| Approved requirements of the project owner | All sections, unless a line says something else |
| Existing behavior of the application | [Existing Basis](#existing-basis), and the links to [README.md](README.md) and [VB-CABLE-INTEGRATION.md](VB-CABLE-INTEGRATION.md) |
| Verified by experiments | Only what refers to the experiments A to I, to the physical host or to Task #014.1. The limits of these results stay valid |
| Consequences that were derived and not decided by the owner | Marked as such |
| Open technical and product decisions, licensing | [Open Points](#open-points) |

The project owner authorized the selection of a technology with Task #017. It is Inno Setup 7, and [Installer/README.md](Installer/README.md#technology) gives the reasons. No distribution channel is selected. The requirements are independent of the technology.

## Installation and Maintenance

### Detecting an Installation

Before it offers anything, the installer determines independently whether SmartQuietCinema is installed, in which version and in which condition.

- It uses the installation identity and the version record of the selected technology.
- The existence of a file or a folder, a display name and a running process are only hints. None of them is sufficient alone.
- Portable acceptance packages and development builds are no installations. They are never removed, overwritten or changed, also when they run or were used last.

### Maintenance Mode

The first page shows only what fits the detected state, without other wizard pages before it.

| State | Offered |
| --- | --- |
| No registered installation, also beside portable or development copies | Install |
| Same version | Repair or Reinstall as one offer, Uninstall, Cancel |
| Older version installed | Upgrade in place, with both versions shown. Compatible settings are kept |
| Newer version installed | "Install previous version", with both versions and the possible limits shown; see [Downgrade](#downgrade) |
| Registered, but damaged or incomplete | Repair or Reinstall, whichever can help |
| Ambiguous | An explanation and the direct way to clarify it. Nothing destructive happens before the identity is reliable |

Cancel is always possible before the first change and then leaves everything as it was.

### Downgrade

**Explicit decision of the project owner: an older version may be installed over a newer one.** A newer installed version is never by itself a reason to refuse. The technology and the version management must support this.

- The user sees the installed version, the target version and the possible limits, and starts the operation with one direct action. After this informed decision no second confirmation follows. The UAC dialog of Windows stays.
- Before any change, the existing settings are saved automatically in a recoverable backup. The downgrade begins only after the backup was read back and proven complete.
- Settings that the older version does not know or cannot use stay in the backup. They are never discarded silently, and the user learns that they were not taken over.
- The only valid backup is never overwritten, in particular not by incomplete or incompatible data.
- Waiting restorations are protected. A working VB-CABLE is kept.
- Only a real technical incompatibility or an unsafe state can prevent a downgrade. It is named exactly. A version number is no such reason.

Derived from the code, not decided by the owner: the application accepts the two recovery files only in its own format version and moves others aside as unusable. An older version could therefore lose a waiting restoration that a newer one has stored in a later format. Restorations have to be resolved before such a downgrade, or the older version must be proven to read them.

### Repair

- Repair restores missing or damaged parts of the application and nothing else.
- It keeps the settings, the selected language, the correction intensity, all compatible preferences, the logs, the recovery records and a working VB-CABLE. A repair is no reason to reset a preference.

### Reinstallation

- The program is installed again. The settings are kept by default.
- A working VB-CABLE is not installed again. No audio routing and no unrelated setting of Windows is reset.

### Uninstallation

- SmartQuietCinema is removed only after an explicit confirmation. The same page offers the optional removals in plain language, so that no further questions follow:
  - settings and preferences;
  - diagnostic logs;
  - VB-CABLE, as a separate decision with its own explanation and "keep" as the default; see [Removing VB-CABLE](#removing-vb-cable-with-smartquietcinema).
- Decided on January 2, 2027: settings, logs and VB-CABLE are **kept by default**. The three options are independent of each other and never selected in advance: "Delete my SmartQuietCinema settings", "Delete my SmartQuietCinema logs" and "Uninstall VB-CABLE". Only an option with something to remove is shown.
- A portable copy uses the same settings and logs. The page says so next to the options.
- Backups of the settings belong to the settings: they are kept or deleted together with them.
- Recordings, exports and A/B samples are never removed. Nothing is removed from another Windows user, and no driver package, file or registry key of VB-CABLE is cleaned up by hand.
- Components that other applications share are never removed automatically. VB-CABLE is neither removed nor repaired only because the application is uninstalled.
- Recovery records of a waiting restoration are never deleted silently, also not together with the settings. The installer first offers the direct way to resolve them, which is the existing workflow of the application.

### Running Application and Simultaneous Operations

If SmartQuietCinema runs, the installer offers one action that closes it and then continues the requested operation:

1. End the processing normally.
2. Give the outputs of Windows and of the applications back.
3. Verify the restoration.
4. Confirm that the process has really ended.
5. Continue when this is safe, without asking again for the same operation.

If the application cannot close safely, for example because an output is missing, the installer explains the reason and offers the suitable action. Terminating the process is not the normal way.

Derived, not decided by the owner: a restoration can wait for an application that does not run, which never prevents the exit today. An operation that keeps the recovery records can continue then. An uninstallation, and a downgrade with the limit above, cannot.

Only one operation runs at a time: installation, repair, upgrade, downgrade, removal and the activation of VB-CABLE exclude each other. SmartQuietCinema must not be able to start during a critical step, also not from a portable copy that uses the same data.

There are three separate tasks:

| Task | State |
| --- | --- |
| One operating instance of the application | Implemented and accepted, see [Single application instance](README.md#single-application-instance). It is used again and not duplicated |
| Coordination between application and installer | Implemented, see [Coordination](Installer/README.md#coordination) |
| Coordination with the helper with administrator rights | Implemented, see [Elevation](VB-CABLE-INTEGRATION.md#elevation) |

### Failure and Recovery

- After a failed operation the user can recover a working application whenever this is technically possible. No unusable remains are left without a direct way to repair them.
- Settings and backups survive a failed installation, repair, upgrade or downgrade.
- Undoing an operation of the application never removes a working VB-CABLE that was installed independently.
- The way to do this is described in [Installer/README.md](Installer/README.md#files-and-recovery).

### Versions

Decided by the project owner on January 2, 2027:

- A version has the form Major.Minor.Patch and is compared as three numbers, never as text.
- The Git commit and other build metadata are separate and have no order.
- There is one authoritative source, and the application, the helper, the installer, its registration in Windows and the diagnostics use it. It is `Directory.Build.props`.
- No public version and no history of releases is invented. The present number is a development version.

### User Experience

The [User Experience Principles](AGENTS.md#user-experience-principles) apply to every page. In particular:

- Only relevant actions, and no page or question without a necessary decision.
- Consequences in plain language. Nobody needs to know the Device Manager, the registry or the routing.
- Safe intermediate steps happen automatically, and every result is verified independently instead of being assumed.
- A problem comes with the action that solves it. Technical details are available, but not in the way.
- A cancellation and the existing preferences are respected. The security dialogs of Windows and the informed consent stay.

### Existing Basis

What the application does today and what an installer must take into account. Nothing of this is an installer function.

- **Data.** The logs, the recovery records and the session marker are below `%LOCALAPPDATA%\SmartQuietCinema`. The language and the correction intensity are in the preferences file of MAUI, whose path depends on the publisher name and `ApplicationId`; see [Interface language](README.md#interface-language). Changing one of them would lose the settings without a migration.
- **Shared data.** Portable packages, development builds and a later installation use the same data of the Windows user. Removing it also affects these copies, and the user must be told so.
- **Versions.** The portable acceptance packages up to v14.2 all have the version 1.0 and are distinguished only by commit and build hash, see [Version and Build](LOGGING.md#version-and-build). Later builds have the version of `Directory.Build.props`.
- **Single instance.** The protection covers one Windows user in one session. Since Task #016.5 an installer can request a normal closing. A start that finds it occupied waits for up to 60 seconds and then shows a message. Its object names must not change. It does not protect an installer with administrator rights or another session by itself.
- **Closing.** A normal exit already returns the outputs and asks when one is missing, see [Closing the application](README.md#closing-the-application).

## Removing VB-CABLE with SmartQuietCinema

When uninstalling SmartQuietCinema, explicitly ask the user whether VB-CABLE should also be removed.

- Default selection: Keep VB-CABLE.
- Warn that other applications may depend on it.
- Inform the user if VB-CABLE was installed before SmartQuietCinema.
- Never remove VB-CABLE without explicit consent.
- Use the official VB-Audio uninstallation mechanism.
- Restore Windows audio routing before removal.
- Handle administrator elevation and reboot requirements.
- Localize the confirmation dialog in all supported application languages.

### Confirmation Dialog

The dialog must provide clear guidance for non-technical users.

- Explain that VB-CABLE can be removed together with SmartQuietCinema if the user did not install it independently and does not use it with other applications.
- If the user is unsure, recommend keeping VB-CABLE and explain that it can be removed later.
- When installation ownership is reliably known, explicitly indicate whether VB-CABLE was installed by SmartQuietCinema or was already present.
- Avoid unnecessary technical terminology and alarming language.
- Preserve explicit user consent before removal.

## Agreed Requirements for VB-CABLE

Confirmed by the project owner on January 2, 2027, at the end of Task #016.2. The decisions are implemented in Core (Task #016.3), the installation by the application and its helper in Task #016.5. The evidence is in [VB-CABLE-INTEGRATION.md](VB-CABLE-INTEGRATION.md#findings-of-the-experiments).

Installation:

- VB-CABLE is installed only after the explicit and informed consent of the user.
- After the consent the setup of the manufacturer runs silently where this is supported. The UAC dialog and every other security question of Windows stay visible and are never bypassed.
- An ambiguous, failed or incomplete diagnosis never starts an installation.
- A working VB-CABLE is kept unchanged.
- The result is always verified with independent diagnostics after the operation. Exit code 0 alone never establishes a success.
- The exit code of the manufacturer stays an additional source. A contradiction to the diagnosed state is never silently ignored, and no unverified meaning is given to a code.
- A usable driver that existed before does not prove that a new installation succeeded.
- The result distinguishes: installation confirmed by the diagnostics, working device with an unconfirmed installation, restart required, cancelled by the user (including the native start error 1223), installation failed, and unknown or incomplete. The conditions are in [VB-CABLE-INTEGRATION.md](VB-CABLE-INTEGRATION.md#interpretation-of-a-setup-result).
- After an installation, a reinstallation or a repair, the endpoints are searched and validated again. A stored endpoint identifier is never used alone.
- The restart that the manufacturer asks for is respected, independently of a restart mark of Windows for the device. It is never started without the user.
- The Windows default roles and the settings of the user are preserved.

Removal:

- `PackageWithoutDevice` never starts a repair automatically. An intentional removal is respected; see the next section.
- The uninstallation of SmartQuietCinema keeps VB-CABLE by default, see [Removing VB-CABLE](#removing-vb-cable-with-smartquietcinema).

Transparency and licensing:

- VB-Audio is clearly named as the manufacturer, together with its donationware model.
- The conditions for professional use are documented separately, in [VB-CABLE-LICENSING.md](VB-CABLE-LICENSING.md).
- The written clarification of VB-Audio is pending. Until it arrives, no installer that contains VB-CABLE is published.

## Enabling Disabled Components

Required by the project owner on January 2, 2027, in Task #016.3. The decisions exist in Core, see [VB-CABLE-INTEGRATION.md](VB-CABLE-INTEGRATION.md#decision-policy). The device can be enabled by code since Task #016.4, and CABLE Input, the elevation and the interface since Task #016.5, see [Enabling the Device](VB-CABLE-INTEGRATION.md#enabling-the-device). Nothing was tried with a real device.

- A disabled VB-CABLE device or a disabled CABLE Input can be enabled directly in the application with one button, "Enable device". The user normally does not need the Device Manager or the sound settings.
- The click is the consent for this one activation. The application does not ask a second time. The UAC dialog of Windows stays visible when it is necessary.
- One click covers everything that is required: first the device, then, after a new inspection, CABLE Input if it is disabled.
- CABLE Output and CABLE In 16ch are not required and keep their state, also when they are disabled together with CABLE Input. A disabled CABLE Output alone causes no offer and no warning.
- Nothing is enabled only because the application started. The click never permits an installation, a removal, a replacement or another change.
- Nothing is enabled without a proven identity. Microphones, sound cards and other products of VB-Audio are never touched.
- The default roles and the settings of the user are preserved, and the safety conditions of the application apply as for an installation.
- The result is verified by an independent inspection. If the activation fails, the application explains the manual way and never starts a new installation instead.

## Blocked by a Waiting Restoration

Decided by the project owner on January 2, 2027. Implemented in Tasks #016.3 and #016.5.

- While an output of Windows or of an application waits for its restoration, VB-CABLE is not installed or enabled. Keeping a working VB-CABLE needs no such condition.
- The application then offers one direct action that opens the existing restoration workflow. The user does not have to look through settings or search for files.
- Waiting restorations never expire and are never deleted to remove the obstacle.
- After the restoration is resolved, the application inspects VB-CABLE and its own state again and decides again. An earlier authorization is never used for another operation.

## Processor Architecture

Decided by the project owner on January 2, 2027. VB-CABLE is installed only on x64, which is the only validated architecture. Arm64 needs its own validation first. A working VB-CABLE that already exists is kept independently of this limit.

## Respecting a Deliberate Removal

Required by the project owner on January 2, 2027, after experiment G of Task #016.2. Implemented: nothing is shown until the user tries to start processing or asks for a check. Then the offer is the same as for a missing VB-CABLE.

- The official removal of VB-CABLE leaves its driver package in Windows, also after a restart. The diagnostics then report `PackageWithoutDevice` with the recommendation `OfferRepair`. This state does not establish that the user wants VB-CABLE back.
- A retained driver package must never trigger an installation or a repair automatically, neither at the start of the application, nor by the installer or an update.
- The application respects that the user removed VB-CABLE. An installation or a repair is always an explicit and informed decision of the user.
- The state must not be presented as a defect or as a broken installation. The application cannot know whether the user removed VB-CABLE or something else did, so it must not claim either.
- The product does not delete the retained package, files, service or registry keys by itself.

## Consequences for the Installer

These points follow from the requirements above and are not separate owner decisions. They are implemented.

- Ownership can be stated reliably only if the installer checks for an existing VB-CABLE before it installs anything and stores the result. If that record is missing or contradictory, the dialog must not claim to know who installed VB-CABLE.
- An unattended uninstallation cannot obtain consent, so it must keep VB-CABLE.
- The localization rules in `AGENTS.md`, including the owner's control of the Belarusian Latin orthography and the approved Belarusian word for settings, apply to all texts of the installer.

## Default Audio Devices during Installation

Recorded at the owner's request in Task #014.1D. The behavior was observed on the physical host on December 29, 2026 with VB-CABLE driver 3.5.2.0 (Pack46).

- The official setup changed five of the six Windows default roles: Render Console and Render Multimedia became CABLE Input, and Capture Console, Capture Multimedia and Capture Communications became CABLE Output. Only Render Communications stayed unchanged. The changes were still present after the restart.
- The effect for the user is silence from the usual output and a silent microphone in every application, including calls. In the VMware guest the same setup changed no role, so a guest test does not cover this case.
- The `RestoreRoles` step of the Task #014.1C package restored all six roles.

The following points are derived from this observation and are not separate owner decisions. The operation must, and since Task #016.5 does:

- Record all six default roles, render and capture, before it starts the VB-CABLE setup, and store the record so that it survives the restart.
- Compare and restore all six roles after the setup and again after the restart. Restoring only the render roles that the application itself switches is not sufficient.
- Restore only a role that the setup moved to a VB-CABLE endpoint. A role that points to any other device is a later choice of the user and must be kept.
- Report a role that cannot be restored, for example because a Bluetooth device is not connected, instead of choosing another device silently.
- Identify the VB-CABLE endpoints by hardware ID and form factor, not by display name or endpoint GUID.

## VB-CABLE Latency Configuration

Findings of Tasks #014.1D and #014.1E. No automatic configuration is approved or implemented. The measurements are listed in [README.md](README.md#vb-cable-transport-validation).

- On the physical host, the default latency of 7168 samples delivered exact audio but missed the 100 ms limit. A current latency of 3072 with an unchanged Max Latency of 7168 met it. This is a validated setting of one computer, not a general requirement.
- The setting can be made persistent with the official Control Panel. On December 29, 2026 the owner started it as administrator, selected `Latency > Set Current Latency: 3x 1024 smp` and restarted Windows. Afterwards the panel showed a current latency of 3072 and a Max Latency of 7168, and all eight recordings passed.
- Before that, 3072 had been selected without administrator rights. The panel showed 3072, but the registry values kept 7168. Whether such a change survives a restart was not tested.
- The elevated panel itself changed the stored `VBAudioCableWDM_Latency` values to 3072. The application, the scripts and the future installer must not write them.
- A possible installation step follows from this and needs its own approval: open the official Control Panel once with administrator rights, let the user select the value, and combine it with the restart that the VB-CABLE setup requires anyway. Whether the panel can be used before the first restart was not tested. An update or a new installation of VB-CABLE may reset the value.
- The only documented way to change the latency is the VB-CABLE Control Panel. The reference manual describes no command line, API or registry interface for it. The driver keeps `VBAudioCableWDM_Latency` in the registry, but writing it directly is undocumented, so the installer must not do it without written confirmation from VB-Audio.
- The latency is one setting of the driver and applies to every application that uses VB-CABLE. A value that suits SmartQuietCinema can interrupt the audio of another application with larger buffers.
- If VB-CABLE was present before SmartQuietCinema, never change its settings automatically. Read them, and at most explain the recommended value and let the user decide.
- If SmartQuietCinema installed VB-CABLE, a change still needs a supported mechanism, a record of the original value and a way back to it.

## Open Points

Installation and maintenance:

- **Distribution.** The channel, a code signing certificate, the publisher name that Windows shows, the company in the file properties, and the license of the application itself.
- **Backup.** The copy before a downgrade is made and verified, but no function gives the settings back, and nothing removes old backups except the deletion of the settings.
- **Recovery files between versions**, see [Downgrade](#downgrade). Both formats have the version 1 today, so the protection was only tested with simulated answers.

VB-CABLE:

- Ask VB-Audio in writing for a supported way to read and set the current latency without user interaction. The registry is not a reliable source for the active value: while the current latency was 3072 for the running session only, the stored values still showed 7168.
- The official setup program needs administrator rights, the user's own confirmation in its window, and a restart after installation and after removal. The vendor manual states this. [VB-CABLE-INTEGRATION.md](VB-CABLE-INTEGRATION.md#installer-behavior) lists what is known about its command line. The removal was observed in one guest in the experiments G and H of Task #016.2, see [Findings of the experiments](VB-CABLE-INTEGRATION.md#findings-of-the-experiments).
- The `readme.txt` in Pack46 does not allow integrating the package into another installer without the author's agreement, while the vendor website describes distribution more permissively. Written confirmation from VB-Audio is needed before distribution. The project owner has requested it, and the answer is pending. [VB-CABLE-LICENSING.md](VB-CABLE-LICENSING.md) compares the sources.
