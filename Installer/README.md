# Installer

The installer of Smart Quiet Cinema for Windows x64. [INSTALLER-REQUIREMENTS.md](../INSTALLER-REQUIREMENTS.md) contains the requirements; this document describes the implementation.

**State: implemented and tested with replacement programs, not accepted in Windows yet.** See [Verification](#verification) and [Limits](#limits) for what was and was not proven.

## Build

One command from the root of the repository:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Installer\Build-Installer.ps1
```

- **Needed:** the .NET SDK with the MAUI workload for Windows, and a connection for the first run. Nothing has to be installed for Inno Setup.
- **Result:** `Installer\out\SmartQuietCinema-Setup-<version>-x64.exe` and its SHA-256 beside it. The script prints the full path. `-OutputFolder` selects another folder.
- **Version:** from `Directory.Build.props`. `-Version 0.17.1` builds another one, only for a test of an upgrade or a downgrade.
- **Commit first.** The application writes the commit and the mark `modified` into its log.

The script publishes the application and the helper as self-contained Release builds, so the computer of the user needs neither .NET nor the Windows App SDK. Then it combines both folders, collects the license texts of all packages in `ThirdPartyNotices.txt`, examines the files, and compiles. It stops with a clear message when a file or a language is missing, when a file has another version, when both programs need different versions of a library, or when a driver, an archive, debug symbols or a file of VB-Audio is among the files. The folders `obj` and `out` are not tracked.

**The installer is not signed.** Windows shows an unknown publisher in the UAC dialog, and SmartScreen can warn about a downloaded file. Signing needs a certificate, which is an open decision. Do not work around these warnings.

## Technology

Inno Setup 7.1.1. Its license permits the free use and distribution of the created installers; its authors ask commercial users to buy a license.

| Requirement | Inno Setup | WiX / MSI | MSIX |
| --- | --- | --- | --- |
| Explicit downgrade with an own page | Yes | Needs workarounds against the built-in rules | Only with a forced update |
| Seven languages, also Belarusian in two scripts | One file, own texts | One package for each language or a transformation | Yes |
| Close the application normally and wait for its decisions | Own code | Custom actions | No |
| Return to the old version after a failure | Own code, tested | Built in | Built in |
| Unsigned installation for tests | Yes | Yes | No |
| Costs | None | Maintenance fee for the official binaries under conditions | None |

The compiler comes from the NuGet package `Tools.InnoSetup`, an unofficial repackaging of the official files. The build accepts only the recorded SHA-256 and checks that `ISCC.exe` has a valid signature of Pyrsys B.V. Inno Setup has no official Belarusian translation, so both variants are in `Languages`. They and all own texts were not reviewed by native speakers.

## What the User Sees

| State | First page |
| --- | --- |
| Nothing installed | Version, folder, optional shortcut on the desktop, "Install" |
| Older version | Update, or uninstall |
| Same version | Repair or reinstall, or uninstall |
| Newer version | Install the older version, with its consequences, or uninstall |

- Before that, Windows asks for administrator rights, and a list offers the language. Belarusian in Latin script has no identifier in Windows, so this list is the only way to it.
- The folder is always `SmartQuietCinema` below Program Files. The helper gets administrator rights, so nobody else may be able to replace it there.
- The identity is the entry of Inno Setup in the registry. A folder, a portable copy or a running process is no installation.
- The last page starts the application without administrator rights.
- VB-CABLE is not a part of the installer, and the installer never changes it. The application offers the installation when the virtual device is missing; see [VB-CABLE-INTEGRATION.md](../VB-CABLE-INTEGRATION.md#installation-by-the-application).

The uninstaller shows one page. Everything is kept unless the user selects it: settings with their backups, logs, and VB-CABLE. The result of a removal of VB-CABLE is checked with a new inspection, and the last message tells what happened. Then the restart that the manufacturer recommends is mentioned, and never started.

## Coordination

| Object | Purpose |
| --- | --- |
| `Local\SmartQuietCinema.SingleInstance.Main` | Exists while the application runs in this Windows session |
| `Local\SmartQuietCinema.SingleInstance.Close` | The request to close, which the application handles like a click on the close button. Questions of the application stay possible |
| `Global\SmartQuietCinema.Maintenance` | Exists while files are changed. The application, also a portable copy of this version, does not start meanwhile, and the helper refuses |
| `Global\SmartQuietCinema.DeviceOperation` | Exists while the helper changes VB-CABLE. Setup and uninstaller wait for the user then |
| `Global\SmartQuietCinema.Setup` | Only one setup or uninstaller runs |

These names are a contract with the application and must not change; `InstallerTests` compares them. The application is never terminated. If it does not close within 45 seconds, the user can try again or cancel, and nothing has changed. The same happens with an older application that does not know the request.

Everything that concerns the data of the user is done by `SmartQuietCinema.Helper.exe` (`data-status`, `data-backup`, `data-delete-settings`, `data-delete-logs`), which answers with its exit code. The setup runs it with the account of the user who started it. The uninstaller cannot do this, so the helper compares the account with the one at the screen and refuses when they differ; the page then explains that the data stays.

## Files and Recovery

1. The installed folder is renamed to `SmartQuietCinema.previous`. If a file is in use, this fails as a whole and nothing has changed.
2. The new version is installed into an empty folder, so no old library can stay.
3. `SmartQuietCinema.files.txt` lists every file with its size. The installer compares the result with it and never reports a success for an incomplete installation.
4. Files that do not belong to the old version are moved back. Then the old folder is renamed to `SmartQuietCinema.removed` and deleted.

After a failure or a cancellation the new files are deleted and the old folder gets its name back. After a power failure the next start of the installer does this first, or completes the cleanup if the new version is complete.

Before a downgrade, the settings and the recovery records are copied to `%LOCALAPPDATA%\SmartQuietCinema\Backups\<time>-<version>` and compared with the originals. Without this copy, or when the older version cannot read a waiting restoration, the downgrade does not begin.

## Command Line

`/SILENT` and `/VERYSILENT` work as usual. A downgrade then needs `/DOWNGRADE`. With `/SUPPRESSMSGBOXES` a running application is asked to close. A silent uninstallation keeps settings, logs and VB-CABLE.

## Verification

| What | How | State |
| --- | --- | --- |
| Object names, flags, texts and the defaults of the uninstallation | `InstallerTests` | Automatic |
| Installation, repair, update, downgrade, refused downgrade, failed backup, running application, file in use, damaged installer, interruption, uninstallation | `SmartQuietCinema.Tests/Installer.Tests.ps1` with replacement programs in a temporary folder, without administrator rights and without the registry | Automatic |
| Pages in Russian, German and Belarusian (Latin) | Seen once with the test build on January 2, 2027 | Manual |
| Content of the installer | The build script; it also starts the helper from the combined folder with two tasks that only read | Automatic |
| UAC, Program Files, the entry in the installed apps, the start without administrator rights, the real application and helper, VB-CABLE | Task #018 in the VMware guest | **Open** |

## Acceptance in the VMware Guest

`Acceptance/Invoke-Acceptance.ps1` guides the project owner through 17 short steps in one run from a clean snapshot, checks each result in Windows, and packs the evidence. It refuses every computer that is not a VMware guest, and continues with the same command after the restart. Its criterion for the whole acceptance: every step is `PASS`.

The package for the guest is one new folder with both installers (`0.17.0`, and `0.17.1` only for the upgrade and the downgrade), their SHA-256 files, the script, and `VbCableLab.ps1`, `VbCableLab.cs` and `VbCableRules.ps1` of `SmartQuietCinema.Tools.VbCableLab` in the subfolder `lab`. The original VB-CABLE archive is taken from the neighbor folder `vb-cable-official-20261229` and is no part of the package.

## Limits

- An installation by another administrator account (a standard user who enters other credentials) was not tried.
- If another Windows user runs the application, only the files in use show it, and that user has to close it.
- After a rollback the entry in the registry still describes the old version, because Inno Setup writes it only after the files. This was concluded from its documentation and log, not tested.
- Programs of the same user can influence the environment variables of the helper. Startup hooks of .NET are disabled in it, but a profiler that the user configures for all programs is not. This gives no way around the UAC dialog by itself.
- Arm64 is not blocked, but nothing was tested there.
