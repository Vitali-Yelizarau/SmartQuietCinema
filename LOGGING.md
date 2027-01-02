# Application Log, Crash Handling and Next-Start Recovery

This document describes the application log of SmartQuietCinema for Windows: where it is, what it contains, how long it is kept, and how the application reacts to a fatal error and to an interrupted previous run. The rules for the restoration of audio outputs are in `README.md` (sections Lost output device, Deferred restoration, Sleep and resume) and `APPLICATION-ROUTING-REQUIREMENTS.md`. The log and the session marker never change those rules.

## Location and Files

The log folder is `%LOCALAPPDATA%\SmartQuietCinema\Logs`, resolved for the current Windows user at run time.

| File | Content |
| --- | --- |
| `application.log` | The active file with the entries of one local calendar day. |
| `application-yyyyMMdd-NNN.log` | An archive. The date is the local day of its entries, the number starts at 001 for each day. |
| `application.previous.log` | The second file of earlier versions. It is never written anymore. |

The files are UTF-8 with a byte order mark and CRLF line ends, so Windows PowerShell 5.1 and Notepad read every language correctly. The active file can be read while the application runs.

## Format of an Entry

```text
2027-01-02T01:15:32.128+01:00 [INF] [APP-001] Smart Quiet Cinema 1.0 started. Source code: 0123456, build: 89abcdef. Windows 10.0.26300.0, process ID: 4242. {version="1.0"; windows="10.0.26300.0"; process="4242"; revision="0123456"; build="89abcdef"}
2027-01-02T01:15:36.402+01:00 [INF] [RTE-002] The Windows output was changed (Console): CABLE Input. {role="Console"; output="CABLE Input"}
2027-01-02T01:15:40.511+01:00 [INF] [DSP-003] Обработка звука выключена.
```

An entry consists of the local time with milliseconds and the UTC offset (ISO 8601), the severity, the event identifier and the text. The first three parts never depend on the language. An entry with an exception is followed by indented lines with the exception type, its HRESULT, the original message of the system and the stack trace. Only entries begin with a date, so a script recognizes them with `^\d{4}-\d\d-\d\dT`.

Some events end with their values in braces: `{name="value"; name="value"}`. This part is the same in every language, and scripts must use it instead of the sentence. Numbers are written without separators, a missing value is `-`, and a quotation mark or a backslash inside a value gets a backslash. The catalog lists the names. They are as stable as the identifiers: a later version may add a name at the end but never removes or renames one.

| Severity | Meaning |
| --- | --- |
| `INF` | Normal operation. |
| `WRN` | Something did not work as usual, and the application deals with it or waits. |
| `ERR` | An operation failed. The application continues. |
| `FTL` | An error that ends the application. |

## Languages

The texts are in `SmartQuietCinema.Maui/Resources/Localization/LogMessages*.resx`, one file for each supported language, with the event identifier as the key. They are separate from the texts of the interface.

- An entry uses the language that is selected when the event happens. After a change of the language, only later entries use the new one. Existing entries are never translated.
- If a text is missing or damaged in the selected language, the English one is used. If that is not possible either, the entry contains the identifier and the values.
- A code such as `ProcessEnded` is explained in the selected language, and its unchanged name follows in parentheses: "unexpected end of the process (ProcessEnded)". The texts have the keys `Value.<type>.<name>`. The values in braces contain only the name.
- Identifiers, severities, exception types, original exception messages, stack traces, HRESULTs, and the roles `Console` and `Multimedia` of Windows are never translated. Exception messages of Windows are in the language of Windows or .NET.
- A new language needs its RESX file and its entry in `LanguageCatalog`. The code that writes the log does not change. `LogMessagesTests` checks the completeness and the placeholders of every language, and that every code that can be written has an explanation.

## Event Catalog

The identifiers are defined in `SmartQuietCinema.Core/Diagnostics/LogEvents.cs`. They are a contract with scripts: never change, reuse or renumber one. A new event takes the next free number of its category, a text in every language and a row here. `LogMessagesTests` compares this table with the code.

A code is a name from the source code. `{0}`, `{1}` and so on are the values in the given order.

### Version and Build

`APP-001` identifies the running program. Everything comes from the build itself; nothing is maintained by hand.

- The version comes from `Directory.Build.props`, the only source for the application, the helper and the installer. The portable acceptance packages up to v14.2 have the version 1.0 and their own numbers, for example v14.1, which the application does not know.
- The source code is the beginning of the Git commit that the .NET SDK writes into the assembly. `-modified` follows when the working tree contained changes that are not in this commit, including new files, and `-unverified` when the build could not run Git to check that. The target `MarkUncommittedBuild` in `SmartQuietCinema.Maui.csproj` adds the mark. Without a repository the value is `-`.
- The build is a short hash of the module identifiers of the application, Core and Platform.Windows. The compiler derives those from the content, so two different uncommitted builds of the same commit can be told apart. It contains no names, paths or times.

### Who Changed an Output

The log only claims a change by the application after an own request to Windows that was verified. For everything else it states what was found, never who did it:

| Situation of a role | Activation | Restoration |
| --- | --- | --- |
| The application requested the change, and Windows confirmed it. | `RTE-002` | `RTE-004` |
| The role already had the wanted output when it was examined. Nothing was requested. | `RTE-010` | `RTE-011` |
| The role already had a different output before the restoration began. It stays. | | `RTE-005` |
| The role changed to a different output while the restoration was running, for an unknown reason. It stays. | | `RTE-012`, also after `RTE-004` or `RTE-011` of the same role |

Every cycle therefore has one of these entries for each role. Only `RTE-012` can follow another one: after all requests the application reads both roles once more, because the request for one role can change the other one.

### Roles That Change Together

One `RTE-002` for the console role and one `RTE-010` for the multimedia role is a normal activation on the computer of the project owner. A separate experiment on January 2, 2027 (package v14.1, Windows build 26300) listened to the notifications of Windows for 60 seconds while processing was turned on and off twice:

| Change | Console | Multimedia | Difference |
| --- | --- | --- | --- |
| On, first cycle | 10:22:17.120 | 10:22:17.120 | 0 ms |
| Off, first cycle | 10:22:26.685 | 10:22:26.686 | 1 ms |
| On, second cycle | 10:22:35.567 | 10:22:35.567 | 0 ms |
| Off, second cycle | 10:22:42.724 | 10:22:42.724 | 0 ms |

- **Observed:** both roles changed within one millisecond, in both directions. The application had requested only the console role. When it examined the multimedia role, that role already had the wanted output. All six default roles were right afterwards.
- **Inferred:** on this installation the two roles are coupled, so the request for the console role also changes the multimedia role.
- **Not shown:** who changed the multimedia role, because a notification does not name its cause; whether every Windows version does the same, because `IPolicyConfig` is not documented; and whether a request for the multimedia role would change the console role, because none was necessary.

The application works with coupled and with independent roles as long as both had the same output before. Different original outputs are a limit, which only simulations have covered:

| Roles with different original outputs | Result of the restoration |
| --- | --- |
| Independent | Both roles get their own output back. |
| The multimedia role follows the console role | The multimedia role ends with the output of the console role (`RTE-012`). Its original output is named in the log and is not stored anymore. If that output was missing, the application does not wait for it either. |
| The console role follows the multimedia role | The console role ends with the output of the multimedia role (`RTE-012` after its `RTE-004`). |

Both originals are stored separately before the first request, so the activation loses nothing. The restoration does not correct the role, because that would overwrite an output that is not the virtual device, without a proof that the application itself caused it. It could also alternate between the roles. Such a result is never reported as complete.

On January 2, 2027 the project owner decided to keep this behavior: no warning before processing starts and no additional request that corrects a role. After an interrupted session the user gets a notification and the log has `REC-008`. After a normal end of processing only the log shows it, with `RTE-012`. `README.md` (section Automatic Windows routing) contains the description for a later user documentation.

For a single application, `APR-007` and `APR-008` are own changes, `APR-020` means that the original output was selected already, and `APR-009` that another output is kept.

Versions before Task #015.1 wrote `RTE-005` in all these situations except an own change, with the wrong claim that somebody else had changed the output.

### Recovery Numbers and the End of a Recovery

- A Windows role is Console or Multimedia. Two roles with the same device count as two.
- `REC-002` is written only if nothing waits. Its first number contains every role that has its original output again. `switched` is the part that the application requested itself, so "2, of which switched by the application: 1" fits one `RTE-004` and one `RTE-011`. Applications count only when they were switched back completely. If nothing had to be requested, `REC-001` is written instead.
- `REC-003` counts what still waits. Roles and applications that are complete already have their own entries.
- If a role of Windows was restored at the start, but the other one keeps another output, nothing waits and `REC-008` is written instead of `REC-002`. Versions before Task #015.2 wrote `REC-002` with only one role.
- Exactly one of `REC-001`, `REC-002`, `REC-003` and this `REC-008` is the summary of a start.
- `REC-007` is written once when a recovery that was incomplete before has reached its complete end: after `REC-003`, or when processing ended while an output or an application was missing. It covers the roles of Windows and of applications together. A recovery that is complete at once has no `REC-007`.
- `REC-008` takes its place when a different output was kept, the user gave an application up, or a record was lost. Its numbers count roles, so an application with both roles counts twice. It is no error: every decision was respected.
- If the application closes before the end, the next start continues. Its `REC-002` is then the end, unless it has to wait again.

These entries only describe. No decision about an output depends on them, and a failure of the log has no influence on the recovery.

### APP: Application

| ID | Severity | English text | Values and notes |
| --- | --- | --- | --- |
| `APP-001` | INF | Smart Quiet Cinema {0} started. Source code: {3}, build: {4}. Windows {1}, process ID: {2}. | Version of the application, version of Windows, process ID, revision of the source code, identifier of the build. Names: `version`, `windows`, `process`, `revision`, `build`. |
| `APP-002` | INF | Interface language: {0} ({1}). | Name and culture code of the language at the start. |
| `APP-003` | INF | Smart Quiet Cinema closed normally. | No values. All audio devices were released before. |
| `APP-004` | INF | The user asked to close the application. | No values. The user asked to close the window. |
| `APP-005` | INF | Closing was canceled. The application stays open. | No values. The user decided to keep the application open. |
| `APP-006` | INF | The Windows session is ending. | No values. Windows shuts down or the user signs out. |
| `APP-007` | INF | The application was started again. The existing window is shown. | No values. Another start asked the running application to show its window. |
| `APP-008` | ERR | The application did not start because the state of another instance prevented it: {0}. | Code of the reason. Written by the process that did not start. |
| `APP-009` | WRN | The previous session did not end normally. Probable cause: {0}. Start of that session: {1}. | Code of the presumed end, time of the start of that session. |
| `APP-010` | WRN | The session marker could not be written or removed. | No values. Without the session marker the next start cannot recognize an interrupted session. |
| `APP-011` | ERR | A dialog could not be shown: {0}. | Code of the dialog. |
| `APP-012` | WRN | The application closes although the Windows outputs are not restored. | No values. The user decided to close although the default outputs are not restored. |

### CFG: Settings

| ID | Severity | English text | Values and notes |
| --- | --- | --- | --- |
| `CFG-001` | INF | The interface language was changed: {0} ({1}). | Name and culture code of the new language. |
| `CFG-002` | INF | Correction intensity: {0}%. | Correction intensity in percent, after the slider has come to rest. |
| `CFG-003` | WRN | A setting could not be read or stored: {0}. | Code of the setting. |

### AUD: Audio devices

| ID | Severity | English text | Values and notes |
| --- | --- | --- | --- |
| `AUD-001` | INF | The virtual audio device was found. | No values. |
| `AUD-002` | WRN | The virtual audio device cannot be used: {0}. | Code of the problem. |
| `AUD-003` | ERR | The audio devices could not be read: {0}. | Code of the purpose for which the devices were read. |
| `AUD-004` | WRN | Windows does not report changes of audio devices. | No values. |
| `AUD-005` | WRN | The output device is not available anymore: {0}. | Name of the output. |
| `AUD-006` | INF | The output device is available again: {0}. | Name of the output. |
| `AUD-007` | WRN | The output device did not return in time: {0}. | Name of the output. |
| `AUD-008` | INF | VB-CABLE check: {0}. Reliability: {1}. Driver version: {2}. | Code of the state, code of the confidence, version of the driver or "-". Written after the virtual device could not be used. Names: `state`, `confidence`, `version`. |
| `AUD-009` | INF | A change of VB-CABLE was started: {0}. | Code of the operation. Written after the consent and directly before the change. Name: `operation`. |
| `AUD-010` | INF | Change of VB-CABLE: {0}. Result: {1}. State afterwards: {2}. Code: {3}. | Code of the operation, code of the outcome, code of the state afterwards, error of Windows or exit code of the setup, or 0. Names: `operation`, `outcome`, `state`, `code`. |
| `AUD-011` | WRN | VB-CABLE was not changed successfully: {0}. Result: {1}. State afterwards: {2}. Code: {3}. | The same values as `AUD-010`. Written when VB-CABLE is not usable afterwards, or when the operation was declined or not permitted. |
| `AUD-012` | INF | Default audio devices returned after a change of VB-CABLE: {0}. | Number of roles that the setup or the activation had moved to VB-CABLE and that have their device again. Name: `roles`. |
| `AUD-013` | WRN | Default audio devices that still name VB-CABLE after a change: {0}. | Number of roles whose device is not available or could not be assigned. Name: `roles`. |

`AUD-008` explains an `AUD-002`, for example that the device is only disabled. It is written only if the result differs from the last one. `VB-CABLE-INTEGRATION.md` (section States) describes the codes. They authorize no change, and a failed check never means that the driver is missing.

The code `EndpointDisabled` means only a disabled CABLE Input, because processing requires no other endpoint. Its text names this device in every language and must not sound as if all playback of Windows was disabled.

### DSP: Audio processing

| ID | Severity | English text | Values and notes |
| --- | --- | --- | --- |
| `DSP-001` | INF | Audio processing was requested. Output device: {0}. | Name of the selected output. |
| `DSP-002` | INF | Audio processing is on. Output device: {0}. Sample rate: {1} Hz, channels: {2}. | Name of the output, sample rate in Hz and channels of the route. |
| `DSP-003` | INF | Audio processing is off. | No values. |
| `DSP-004` | WRN | Audio processing is paused: {0}. | Code of the state. |
| `DSP-005` | ERR | Audio processing could not be started: {0}. | Code of the failure. |
| `DSP-006` | ERR | Audio processing ended because of an error: {0}. | Code of the failure. |
| `DSP-007` | ERR | Audio processing could not be continued: {0}. | Code of the failure. |

### RTE: Default outputs of Windows

| ID | Severity | English text | Values and notes |
| --- | --- | --- | --- |
| `RTE-001` | INF | Original Windows outputs: Console: {0}; Multimedia: {1}. | Names of the original Console and Multimedia outputs. Names: `console`, `multimedia`. |
| `RTE-002` | INF | The Windows output was changed ({0}): {1}. | Code of the role, name of the new output. Only written after an own request to Windows that was verified. Names: `role`, `output`. |
| `RTE-003` | INF | The change of the Windows outputs was verified. | No values. |
| `RTE-004` | INF | The original Windows output was restored ({0}): {1}. | Code of the role, name of the original output. Only written after an own request to Windows that was verified. Names: `role`, `output`. |
| `RTE-005` | INF | Another Windows output is selected and is kept ({0}): {1}. Original output: {2}. | Code of the role, name of the output that stays, name of the original output. Before the restoration began, the role already had an output that is neither the virtual device nor the original one. Who selected it is not known. Names: `role`, `output`, `original`. |
| `RTE-006` | WRN | The Windows outputs will be restored when these devices are available: {0}. | Names of the missing outputs. Names: `outputs`. |
| `RTE-007` | ERR | Windows did not accept the restoration of these outputs: {0}. | Names of the original outputs. Names: `outputs`. |
| `RTE-008` | WRN | The virtual audio device was the Windows output before processing started, so no other output can be restored. | No values. |
| `RTE-009` | INF | The output selected by the user for the time after closing was assigned ({0}): {1}. | Code of the role, name of the output that the user selected for the time after closing. Names: `role`, `output`. |
| `RTE-010` | INF | The virtual audio device is already the Windows output ({0}): {1}. No additional change is required. | Code of the role, name of the virtual device. The role had it already when it was examined, so nothing was requested from Windows. Names: `role`, `output`. |
| `RTE-011` | INF | The original Windows output is already selected ({0}): {1}. No additional change is required. | Code of the role, name of the original output. The role had it already when it was examined, so nothing was requested from Windows. Names: `role`, `output`. |
| `RTE-012` | WRN | The Windows output changed during the restoration for an unknown reason and is kept ({0}): {1}. Original output: {2}. | Code of the role, name of the output that stays, name of the original output. The role still had the virtual device when the restoration began and has a third output now, or it was restored first and had another output at the end. Whether Windows, another program or the user caused that is not known. Names: `role`, `output`, `original`. |
| `RTE-013` | INF | The output selected by the user for the time after closing is already the Windows output ({0}): {1}. No additional change is required. | As `RTE-009`, but the role had the selected output already, so nothing was requested from Windows. Names: `role`, `output`. |

### APR: Outputs of single applications

| ID | Severity | English text | Values and notes |
| --- | --- | --- | --- |
| `APR-001` | INF | The selection of applications was confirmed. Selected: {0}. | Number of the selected applications. Names: `selected`. |
| `APR-002` | INF | The selection of applications was canceled. | No values. |
| `APR-003` | INF | The original outputs of an application were stored for recovery: {0} ({1}). | Name of the application, codes of its roles with an own output. Names: `application`, `roles`. |
| `APR-004` | INF | The application now uses the Windows default output: {0} ({1}). Original output: {2}. | Name of the application, code of the role, name of the original output. The target is the default output of Windows. Names: `application`, `role`, `original`. |
| `APR-005` | WRN | The output of the application was not changed: {0}. Reason: {1}. | Name of the application, code of the reason. Names: `application`, `reason`. |
| `APR-006` | WRN | The incomplete change of the application was undone: {0}. | Name of the application. Names: `application`. |
| `APR-007` | INF | The application got its own output back: {0} ({1}): {2}. | Name of the application, code of the role, name of the output. Names: `application`, `role`, `output`. |
| `APR-008` | INF | The application got its own output back after a wait or an interruption: {0} ({1}): {2}. | As `APR-007`, but only after an interruption or a wait. Names: `application`, `role`, `output`. |
| `APR-009` | INF | The application has another output now, which is kept: {0} ({1}). | Name of the application, code of the role. The application has neither the temporary nor the original output. Who selected it is not known. Names: `application`, `role`. |
| `APR-010` | WRN | The application is waiting for its own output: {0}. Reason: {1}. | Name of the application, code of the obstacle. Names: `application`, `reason`. |
| `APR-011` | WRN | The application gets its own output back only after a decision of the user: {0}. Reason: {1}. | Name of the application, code of the obstacle. Names: `application`, `reason`. |
| `APR-012` | INF | The user decided not to restore the output of the application: {0}. | Name of the application. Names: `application`. |
| `APR-013` | WRN | The applications could not be read: {0}, {1}. | Code of what was read, type and code of the error. |
| `APR-014` | ERR | The stored original outputs of applications are damaged. The damaged file was kept under another name. | No values. The damaged file was kept under another name. |
| `APR-015` | ERR | The recovery information of applications could not be read or stored. | No values. The recovery information of applications could not be read or stored. |
| `APR-016` | WRN | The applications changed too often, so the request was not carried out. | No values. |
| `APR-017` | INF | New applications with their own output: {0}. | Number of the new applications. Their names are not written, because the user did not select them. |
| `APR-018` | WRN | New applications may not be noticed: {0}. | Type and code of the error. |
| `APR-019` | ERR | The output of the application could not be restored: {0} ({1}). Reason: {2}. | Name of the application, code of the role, type and code of the error. Names: `application`, `role`, `error`. |
| `APR-020` | INF | The application already has its original output: {0} ({1}): {2}. No additional change is required. | Name of the application, code of the role, name of the original output. The application had it already, so nothing was requested from Windows. Names: `application`, `role`, `output`. |

### REC: Recovery

| ID | Severity | English text | Values and notes |
| --- | --- | --- | --- |
| `REC-001` | INF | Startup check: there was nothing to restore. | No values. At the start nothing was left to restore, or nothing had to be changed for it. |
| `REC-002` | INF | Startup recovery is complete. Windows roles with their original output device: {0}, of which switched by the application: {2}. Applications switched back to their own output device: {1}. | Number of Windows roles that have their original output again, number of applications that were switched back, number of Windows roles that the application switched back itself. The first number contains the third one. Nothing waits anymore. Names: `roles`, `applications`, `switched`. |
| `REC-003` | WRN | Startup recovery is incomplete. Waiting Windows roles: {0}; waiting applications: {1}. | Number of Windows roles and number of applications that still wait. Names: `roles`, `applications`. |
| `REC-004` | ERR | The stored Windows outputs could not be used for recovery: {0}. | Code of the failure. Names: `reason`. |
| `REC-005` | ERR | The audio devices were not released in time or without an error. The next start continues the recovery. | No values. The next start continues with the stored recovery information. |
| `REC-006` | WRN | Restoration after the fatal error: {0}. | Code of the result of the restoration directly after a fatal error. Names: `result`. |
| `REC-007` | INF | Audio settings recovery completed successfully. | No values. A recovery that was incomplete before has ended, and every assignment of Windows and of applications that belonged to it has its original output again. A recovery that is complete at once is reported by `REC-002` only. |
| `REC-008` | INF | Audio settings recovery has ended without restoring every original output. Restored: {0}; other output kept: {1}; given up by the user: {2}. | Number of assignments with their original output, number of assignments whose other output was kept, number of assignments that the user gave up. One assignment is one role of Windows or of one application. Written instead of `REC-007` when not everything has its original output. At the start it also replaces `REC-002` when a role of Windows was restored and the other one keeps another output. Names: `restored`, `kept`, `abandoned`. |

### PWR: Sleep and session

| ID | Severity | English text | Values and notes |
| --- | --- | --- | --- |
| `PWR-001` | INF | The computer is going to sleep. | No values. |
| `PWR-002` | INF | The computer resumed from sleep. | No values. |
| `PWR-003` | INF | Windows reports a user after the sleep. | No values. |
| `PWR-004` | INF | Duration of the sleep: {0} s. | Duration of the sleep in seconds. |
| `PWR-005` | INF | A sleep was announced, but the computer did not sleep. | No values. |
| `PWR-006` | INF | The application waits for the decision of the user whether to continue processing. Output device: {0}. | Name of the output. |
| `PWR-007` | INF | The user confirmed to continue processing after the sleep. | No values. |
| `PWR-008` | INF | The user declined to continue processing after the sleep. | No values. |
| `PWR-009` | WRN | Windows does not report sleep and resume. Error code: {0}. | Win32 error code. |
| `PWR-010` | WRN | Windows does not tell whether the session is locked. Error code: {0}. | Win32 error code. |

### DIA: Diagnostic mode and capture

| ID | Severity | English text | Values and notes |
| --- | --- | --- | --- |
| `DIA-001` | INF | The diagnostic mode is on. | No values. |
| `DIA-002` | INF | The diagnostic mode is off. | No values. |
| `DIA-003` | INF | The diagnostic capture started. Device: {0}. Sample rate: {1} Hz, channels: {2}. | Name of the device, sample rate in Hz, channels. |
| `DIA-004` | INF | The diagnostic capture stopped. Captured bytes: {0}. | Number of captured bytes. |
| `DIA-005` | ERR | The diagnostic capture could not be started. | No values. |
| `DIA-006` | ERR | The diagnostic capture ended with an error. The recording may be incomplete. | No values. |

### LOG: The log itself

| ID | Severity | English text | Values and notes |
| --- | --- | --- | --- |
| `LOG-001` | INF | Old log files were removed: {0}. | Number of removed files. |
| `LOG-002` | WRN | Log entries were lost because they could not be written in time: {0}. | Number of lost entries. |
| `LOG-003` | INF | Repeated entries were left out. Event: {0}, number: {1}. | Identifier of the event, number of entries that were left out. |
| `LOG-004` | WRN | Old log files could not be removed now: {0}. | Number of files that could not be removed now. |

### ERR: Errors after which the application continues

| ID | Severity | English text | Values and notes |
| --- | --- | --- | --- |
| `ERR-001` | ERR | An operation failed: {0}. The application continues. | Code of the operation. The application continues. |
| `ERR-002` | ERR | A background task failed. The application continues. | No values. A background task failed without an observer. The application continues. |

### FTL: Fatal errors

| ID | Severity | English text | Values and notes |
| --- | --- | --- | --- |
| `FTL-001` | FTL | An unexpected error ended the application: {0}. | Code of the place that reported the exception. |

### What Is Not Written

There is no entry for a movement of the intensity slider (only for the stored value after it has come to rest), an audio buffer, a sample, a packet, a repeated check, or a repeated identical notification of Windows. The audio callbacks never write to the log.

## Retention

- **Age.** The current local calendar day and the nine days before it are kept. Example: on January 10, files of January 1 are kept and files of December 31 are removed. The exact boundary is local midnight, and the length of a day does not matter, so a change to or from daylight saving time has no effect.
- **When.** Old files are removed at the start and at every local midnight while the application runs. A check every hour also notices a changed clock or time zone. A new active file begins with the first entry or check of a new day.
- **Size.** All log files together stay at or below 20 MiB. The active file becomes an archive at 2 MiB, and the oldest archives are removed first. A day can therefore have several archives.
- **Clock set back.** Entries of an earlier day start a new file again. A file with a date in the future is kept until its age or the size limit applies.
- **Files in use.** An archive that another program has open is skipped and removed by a later check (`LOG-004`). If the active file cannot be moved because a program reads it, its content is copied to the archive.
- **Earlier versions.** An `application.log` in the old format becomes an archive of the day of its last change, unchanged. `application.previous.log` follows the same age and size rules with the day of its last change.

Only the three kinds of names in the table above are ever moved or removed, only directly in the log folder and only after a complete match of the name. Routing recovery records, recovery records of applications, settings, the session marker, A/B samples and every other file are in other folders or have other names and are never touched. Their lifetime rules are unchanged: recovery records do not expire.

## Behavior under Failure

- A caller only puts an entry into a queue of at most 1000 entries; 200 places are reserved for warnings and errors. A thread of the pool formats the text and writes the file. When the queue is full, entries are lost and their number is written later (`LOG-002`).
- A failed write (missing rights, a full disk, a locked file) keeps the entries in the queue. The pause between attempts doubles from 5 seconds, and after eight attempts only a new entry leads to another one. A part of an entry that was already written is removed again.
- The same warning or error is written at most three times within one minute. Then only its number is written (`LOG-003`).
- The end of the application waits at most two seconds for the log. An error of the log never ends the application and never prevents the restoration of an output.
- A second start that is refused only adds its entry (`APP-008`). Only the running instance moves and removes files. An ordinary second start writes nothing itself; the running instance records it (`APP-007`).

## Privacy

The log stays on the computer. The application has no upload, telemetry or external crash service.

Never written: audio content, media titles, window titles, web addresses, account data and the list of the running applications.

Written: the names of audio devices, and the names of applications that the user selected for the routing or that have a stored recovery. Other applications are only counted. For an error about an application only the type and the code are written, because the message of Windows can contain its path.

From all texts, including exceptions and stack traces, the folders of the user are replaced by their variable (for example `%USERPROFILE%`), the source folder of the build is removed, and the account name is replaced.

Limits: a name that the user gave to a device is written as it is, except for the account name in it. An account name with fewer than three characters is replaced only within paths. The message of an unexpected exception comes from Windows or .NET and can contain a value that no rule recognizes. Look through a log before passing it on.

## Fatal Errors

`ApplicationRun` is registered for `AppDomain.UnhandledException`, for `Application.UnhandledException` of WinUI, and for `TaskScheduler.UnobservedTaskException`. An unobserved exception of a background task is only recorded (`ERR-002`), because .NET continues after it. For the other two the application ends. It never marks such an exception as handled and never continues normal work.

1. The error is written (`FTL-001`), waiting at most two seconds for the disk.
2. Later starts no longer activate this instance; they wait for its end.
3. The session marker gets the phase `Failed`.
4. Processing ends by the normal rules within at most five seconds (`REC-006`). Ownership checks apply: an output that somebody else has changed stays. Everything that cannot be restored keeps its recovery record.
5. One localized message appears. It says that the outputs are restored only if they are, asks for a new start if something is left, and mentions the log only if the error was really written. It is a system message box, which needs neither the window nor its thread; the caption of its button comes from Windows.
6. Windows ends the process.

Further errors during these steps do not open another message.

WinUI raises its event for exceptions in events of controls, in `async void` methods and in work that was posted to the synchronization context, but not for an exception in a callback of its dispatcher queue: then it ends the process at once. Therefore every callback that the application gives to a dispatcher or a dispatcher timer must go through `UserInterfaceCallback.Observe`, which forwards the exception to the synchronization context. Callbacks inside the frameworks themselves cannot be changed.

| End of the process | Recorded directly | Recognized by the next start |
| --- | --- | --- |
| Handled error | `ERR` or `WRN` entry, the application continues | Not needed |
| Unhandled .NET exception on any thread | `FTL-001` | `FatalError` |
| Unhandled exception in a dispatcher callback of WinUI or MAUI itself | No, WinUI ends the process at once. | `ProcessEnded` |
| Stack overflow, damaged memory, fail-fast of the runtime, crash in native code or in a driver interface | No. No code in the process can rely on running. | `ProcessEnded` |
| Process ended by another program or the Task Manager | No | `ProcessEnded` |
| Loss of power, forced restart | No | `SystemRestarted` |
| Ended while closing | The entries so far | `ShutdownInterrupted` |
| Error before the entry point of the application (missing runtime or file) | No | No, the run had not begun |

There is deliberately no helper process, service or separate crash program. Windows itself can keep information about a crash in the event log (Application, sources `.NET Runtime` and `Application Error`).

## Interrupted Previous Session

`%LOCALAPPDATA%\SmartQuietCinema\Session\session.json` exists while the application runs. It contains only the start time and a phase (`Running`, `Closing`, `Failed`), and a normal end removes it. If it exists at the start, the previous session did not end normally (`APP-009`).

The marker explains something to the user. It is never a permission to change an audio setting, and it is separate from the recovery records. The same recovery as always runs at every start, with the same ownership checks, pending decisions and lifetimes. The marker only decides whether its result is shown:

| Result of the recovery | Notification after an interrupted session |
| --- | --- |
| Nothing was left to restore, or the user had already changed the outputs | None |
| Everything was restored | The settings were restored |
| One role of Windows was restored, the other one keeps another output | The user should check the sound output of Windows. It does not claim a restoration. |
| Something waits, failed, or its record is damaged | The restoration is not complete, with the usual explanation of what is left |

Without an interrupted session, the usual notifications appear unchanged. Processing never starts by itself. The notification ends when the user closes it, when processing starts, or when nothing waits anymore.

Limits: the cause is an assumption (`SystemRestarted` compares the start time with the running time of Windows). If the marker cannot be written, the next start cannot recognize an interruption (`APP-010`), but the recovery still runs.

The notification has a primary button only if applications wait, **Review applications**. **Close** is the secondary button. It only closes the notification; the waiting applications keep their entries and the button at the bottom of the window.

## Physical Acceptance

On January 2, 2027 the project owner tested the packages v14, v14.1 and v14.2 on one computer with VB-CABLE, one Bluetooth output and one application from the Microsoft Store, and accepted them.

- **Package v14:** log files, languages, normal operation, and the recovery after a forced termination. The misleading `RTE-005` entries, unexplained codes and the missing end of a recovery were found here and corrected by Task #015.1.
- **Package v14.1, normal operation:** the expected build was recorded. Every processing cycle had its own complete entries, with `RTE-010` and `RTE-011` for the multimedia role and without `RTE-005`. The checking script was first run after two cycles, not after the first one, and reported both separately. The selected application was redirected and got its own output back.
- **Package v14.1, interrupted session:** after a forced termination during processing, the next start recorded `ProcessEnded`, restored Windows, and reported one waiting application with `OwnershipUncertain` (`REC-003`). The button in the notification opened the list, and Escape closed only the list. After **Restore device** the application had its output again without an audible interruption, the list, the notification and the button at the bottom disappeared, exactly one `REC-007` and no `REC-008` was written, and no recovery record was left. The normal end was recorded.
- **Package v14.2, the accepted version:** build `ee49b9a9`. One processing cycle was checked completely, with the labels `[cycle-count]` and `[app-count]`, and the selected application got its own output back. After a forced termination the next start recognized the interrupted session, restored Windows and reported one waiting application. The notification showed one primary and one secondary button and the approved Belarusian captions, and the list had no **Try again**, because only a decision was missing. **Restore device** returned both roles of the application (`APR-008` twice), followed by one `REC-007` and no `REC-008`. After the normal end no process was left, and all six default roles had their original outputs.
- **Sequence of the checks for v14.2:** two checks for active processing failed because processing had not been turned on yet, and one check for the end failed because the application was still running. All three passed when they were repeated in the right state. They are no defects of the application.
- **Not covered:** a fatal error inside the application, a restart of Windows, several waiting applications, a given-up restoration, different original outputs of both roles and high contrast. All of them except high contrast were covered by automated tests or simulations.

These results cover one computer. They are no statement about other Windows versions, audio devices or applications.

## Opening the Log Folder

`IDiagnosticLogFolder.TryOpen` opens the folder on an explicit request of the user. The Windows implementation is registered, and nothing in the interface uses it yet. It is prepared for the Help menu of Task #017.

## Procedures for Developers

Read the last entries:

```powershell
Get-Content "$env:LOCALAPPDATA\SmartQuietCinema\Logs\application.log" -Encoding UTF8 -Tail 40
```

Find all warnings and errors, in any language:

```powershell
Select-String -Path "$env:LOCALAPPDATA\SmartQuietCinema\Logs\application*.log" -Encoding UTF8 -Pattern '^\d{4}-\S+ \[(WRN|ERR|FTL)\]'
```

- `SmartQuietCinema.Tools.AudioTestBench/Check-Log.ps1` checks the last session of a log without changing anything. `-Step processing` follows every role through every processing cycle, `-Step apps` also every selected application, and `-Step recovery -Expect complete|waiting|finished|ended` the recovery at the start. The code in brackets names what a line checks (`[cycle-count]`, `[app-count]`); only `ERROR` at its beginning means a failure. A missing entry is never replaced by an entry of another role, application or cycle. `SmartQuietCinema.Tests/Check-Log.Tests.ps1` contains its regression tests.
- Search by identifiers, not by texts. Scripts written for versions before Task #015 that search for English sentences do not work with new logs; the file name is unchanged.
- To add an event: add it to `LogEvents`, add its text to every `LogMessages` file, add the row here, name its values if a script needs them, and run `LogMessagesTests`. Pass codes as enumeration values or names, never as sentences.
- Never write to the log from an audio callback. Publish a state and record it from the thread that handles the state.
- Tests use `MemoryDiagnosticLog` or a temporary folder. They must not use `WindowsDiagnosticLog` with the default folder.
