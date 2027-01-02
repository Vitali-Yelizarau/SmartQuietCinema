# Installer and Uninstaller Requirements

Status: approved by the project owner on December 29, 2026. Not implemented. The application supports VB-CABLE since Task #014.2, but it neither installs nor configures it.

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

## Consequences for the Installer

These points follow from the requirements above and are not separate owner decisions.

- Ownership can be stated reliably only if the installer checks for an existing VB-CABLE before it installs anything and stores the result. If that record is missing or contradictory, the dialog must not claim to know who installed VB-CABLE.
- An unattended uninstallation cannot obtain consent, so it must keep VB-CABLE.
- The localization rules in `AGENTS.md`, including the owner's control of the Belarusian Latin orthography, apply to the dialog.

## Default Audio Devices during Installation

Recorded at the owner's request in Task #014.1D. The behavior was observed on the physical host on December 29, 2026 with VB-CABLE driver 3.5.2.0 (Pack46).

- The official setup changed five of the six Windows default roles: Render Console and Render Multimedia became CABLE Input, and Capture Console, Capture Multimedia and Capture Communications became CABLE Output. Only Render Communications stayed unchanged. The changes were still present after the restart.
- The effect for the user is silence from the usual output and a silent microphone in every application, including calls. In the VMware guest the same setup changed no role, so a guest test does not cover this case.
- The `RestoreRoles` step of the Task #014.1C package restored all six roles.

The following points are derived from this observation and are not separate owner decisions. The future installer must:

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

- Ask VB-Audio in writing for a supported way to read and set the current latency without user interaction. The registry is not a reliable source for the active value: while the current latency was 3072 for the running session only, the stored values still showed 7168.
- The official setup program needs administrator rights, the user's own confirmation in its window, and a restart after installation and after removal. The vendor manual states this. [VB-CABLE-INTEGRATION.md](VB-CABLE-INTEGRATION.md#installer-behavior) lists what is known about its command line. The removal has not been observed yet; the `RollbackCheck` stage of the Task #014.1B package records it.
- The `readme.txt` in Pack46 does not allow integrating the package into another installer without the author's agreement, while the vendor website describes distribution more permissively. Written confirmation from VB-Audio is needed before distribution. The project owner has requested it, and the answer is pending. [VB-CABLE-LICENSING.md](VB-CABLE-LICENSING.md) compares the sources.
