# SmartQuietCinema Development Rules

## Architecture

- `SmartQuietCinema.Core` contains platform-independent DSP logic and interfaces.
- `SmartQuietCinema.Platform.Windows` contains Windows-specific implementations, including WASAPI loopback capture.
- `SmartQuietCinema.Maui` owns the UI and user interaction.
- `SmartQuietCinema.Tests` contains unit tests.
- Do not cross existing project boundaries without prior agreement.

## Primary DSP Goal

- Apply bidirectional adaptive correction: boost quiet, useful sounds and attenuate excessively loud sounds.
- Preserve natural sound, channel balance, and smooth transitions. Protect against sudden loud sounds.
- Do not confuse level-based correction with speech recognition, which is not implemented yet.
- Do not change experimental DSP thresholds without justification and tests.

## Universal and Content-Independent Audio Processing

Develop SmartQuietCinema as a universal, intelligent, adaptive processor for arbitrary system audio. It must work automatically on previously unseen content without content-specific configuration. This principle applies to all future development unless the project owner explicitly changes it.

### Bidirectional Processing

- Amplify quiet, useful audio, including quiet dialogue, whispered speech, and subtle details. Attenuate excessive loudness from sudden impacts, explosions, loud music, and sustained effects.
- Adapt the amount and timing of gain correction to the incoming signal. Preserve natural sound, intelligibility, channel balance, and smooth transitions. Avoid excessive noise amplification, clipping, audible pumping, abrupt gain changes, and unnecessary suppression.
- Evaluate both directions together: stronger attenuation must not compromise quiet-speech intelligibility, and stronger amplification must not introduce unacceptable noise or loudness artifacts.

### No Recording-Specific Tuning

- Do not design DSP around one movie, song, recording, WAV file, timestamp, or isolated event. Do not add hardcoded exceptions or content-specific thresholds to improve a single example.
- A single recording can reveal a general weakness, not establish that a fix generalizes. Treat experimental parameters as hypotheses until validated on diverse audio. Prefer generalizable signal characteristics and justified adaptive behavior to ad hoc corrections.
- Keep universal DSP behavior distinct from any optional user preferences introduced in the future.

### Generalization and Acceptance

- For significant DSP changes, test sudden transients, gradually rising effects, repeated impacts at different intervals, and sustained loud music and effects.
- Also test quiet dialogue and whispers, quiet speech after both silence and loud events, normal speech and moderate-volume content, ambient sounds and low-level noise, and both stereo and genuine multichannel audio.
- Use synthetic reference signals for deterministic regression tests and real-world recordings for controlled listening. A horror-movie scene is one regression example, not the definition of correct behavior.
- Compare candidates against the existing implementation using identical unprocessed inputs, as required by Original Audio Source Integrity. Measure RMS, sample peak, gain behavior, timing, and other relevant metrics; evaluate audible quality through controlled listening and check for regressions on unrelated audio.
- Distinguish confirmed improvements, experimental observations, and unverified assumptions. Lower RMS, lower peaks, passing tests, or an improvement on one recording are not sufficient grounds for claiming better overall quality or declaring a change production-ready.

### Engineering Decision Rule

Before proposing or implementing a DSP change, explicitly answer:

1. What general audio-processing problem does this change address?
2. Why is it a general algorithmic improvement rather than a recording-specific workaround?
3. Which types of audio should benefit?
4. Which types of audio could become worse?
5. How will it be evaluated beyond the recording that exposed the problem?

If these questions cannot be answered with sufficient technical justification, investigate further before modifying the DSP algorithm.

## Original Audio Source Integrity

This policy is mandatory for all future SmartQuietCinema development and testing unless the project owner explicitly changes it.

### Mandatory Input Requirements

- Use the original, unprocessed audio recording as input for DSP experiments, A/B comparisons, regression testing, and candidate evaluation. For real-world movie experiments, use the original capture from the source playback stream, such as `Original.wav`.
- Never feed a DSP-processed WAV, baseline output, or candidate output into another DSP run unless the project owner explicitly authorizes that specific experiment.
- Unit tests may use synthetic signals generated as unprocessed reference inputs.

### A/B Comparison Rules

- Process the same original input independently for the baseline and every candidate. Do not chain or accumulate processing across candidate versions.
- Previously processed files may be used as reference outputs for comparison, not as processing inputs by default.
- Use unambiguous labels: **Original Input** is the unprocessed source; **Baseline Output** is the result from the previous DSP implementation; **Candidate Output** is the result from the experimental implementation. Never refer to the baseline output as the source audio.

### Source Verification and File Safety

- Record the exact input and output file paths for every experiment. For DSP comparisons, verify and record the SHA-256 of the original input and confirm that the baseline and candidate outputs came from identical input audio.
- Never modify or overwrite the original recording, an existing baseline, or an existing candidate output.
- Preserve sample rate, channel count, and other relevant audio format details in experiment reports. Identify any format differences when reporting results.

### Capture Selection and Numbered Outputs

- Use `%LOCALAPPDATA%\SmartQuietCinema\Samples` as the default root for new Windows A/B captures and real-world DSP experiments. Resolve the current user's LocalAppData with the Windows known folder in .NET and `$env:LOCALAPPDATA` in PowerShell. Create the root when needed; report resolution or access failures without falling back to OneDrive. Leave historical captures in place; use the explicit input/output CLI only when requested.
- Enumerate only the immediate subdirectories of the capture root whose names strictly match `yyyyMMdd_HHmmss_fff` and parse as valid timestamps.
- Select exactly the two newest valid capture folders by the timestamp in their names, not by file metadata, duration, content, or previous outputs. Use the newest as the primary reference and the next newest for regression. Report if fewer than two valid folders exist. Verify that each selected folder contains an accessible `Original.wav`; report any failure without substituting an older folder.
- Process only each selected folder's `Original.wav`, independently with fresh DSP state per recording and continuous state across its buffers. Record the capture timestamp, exact input and output paths, source SHA-256, WAV format, sample rate, channel count, duration, and input/output RMS and sample peak. Verify that the source hash is unchanged.
- Publish each offline result in its source capture folder as `ProcessedOutput_N.wav`, starting at `1` and using the lowest available positive integer independently in each folder. Never use an unnumbered `ProcessedOutput.wav`, rename existing recordings, or delete previous outputs.
- Guarantee exclusive, no-overwrite publication rather than relying on a filename check alone. On a naming collision, try the next available number. Publish only a complete, verified WAV; on failure, clean up only staging files created by the current run and leave all pre-existing files untouched.

## Coding Rules

- Use C# and follow existing project conventions.
- Use `namespace SmartQuietCinema.Tests` for new unit tests.
- Reuse existing classes, interfaces, and variable names. Do not introduce abstractions or dependencies without a clear need.
- Account for continuity across audio buffers, multichannel formats, and real-time audio constraints.
- Avoid blocking operations, file I/O, and unnecessary memory allocations in audio callbacks.
- Windows automation scripts must support Windows PowerShell 5.1 unless the project owner explicitly authorizes a newer minimum version.

## Clean Code

- Avoid unexplained magic numbers in application-owned code. Prefer meaningful named constants at the narrowest appropriate scope, preserving original numeric types and expression semantics. When a numeric literal is intentionally retained and its meaning is non-obvious, document its purpose, units, and consequences of changing it. Do not mechanically replace self-evident literals or independent test data.

## Compact C# Formatting

- Prefer concise, clean, readable C#. Prioritize readability, consistency, and compactness over excessive vertical formatting.
- Prefer one line for readable method, local function, constructor, and delegate declarations, including generic signatures, and for method and constructor calls. Keep parameter and argument lists on one line when clear, including lists with four to six items. The number of items alone does not justify placing each on its own line.
- Apply the same preference to assignments, arithmetic, return expressions, simple conditions, short lambdas, properties, and small initializers. Prefer one line for readable constructs up to 160 characters. Evaluate longer constructs individually and use multiple lines where they improve clarity. This preference sets no hard line length limit.
- Prefer compact single-line `if` statements for simple single-statement branches, including `return`, `throw`, `continue`, `break`, assignments, and short method calls. Omit braces only when doing so is unambiguous, readable, and behavior-preserving. Retain braces for multi-statement blocks, nested conditional ambiguity, scope-sensitive constructs, directives, or other cases where braces improve safety or clarity.
- Keep program behavior unchanged when formatting. Preserve token order, literals, comments, and directives.
- Preserve the project owner's deliberate formatting choices. Do not reformat unrelated code or introduce unnecessary line breaks.
- Apply this policy to future C# and project-owned C++ work in SmartQuietCinema unless the project owner explicitly changes it.

Preferred:

```csharp
_attackCoefficient = CalculateCoefficient(AttackMilliseconds, sampleRate);
LatencyFrames = Math.Max(1, (int)Math.Ceiling(sampleRate * LookaheadMilliseconds / 1000.0));
_delayBuffer = new float[checked(LatencyFrames * channels)];
```

Avoid unnecessary multiline formatting:

```csharp
_attackCoefficient = CalculateCoefficient(
    AttackMilliseconds,
    sampleRate);
```

## Documentation and Comments

When reviewing or implementing code, document important previously undocumented behavior, architectural assumptions, API contracts, resource ownership, threading constraints, limitations, and technical risks. Prefer verified explanations of why code works a certain way and what may be affected by changing it. Do not add redundant comments or present unverified assumptions as facts.

### Language

- Write all project documentation exclusively in English. This includes every Markdown documentation file, such as `AGENTS.md`, `README.md`, architecture documents, and development guidelines. All headings, descriptions, instructions, and examples in `AGENTS.md` must be in English.
- Write all source code comments exclusively in English, including inline comments, XML documentation, summaries, parameter descriptions, remarks, and TODO comments. Do not introduce non-English text into technical documentation or source code comments.
- This policy remains in effect unless the project owner explicitly instructs otherwise.
- Give conversational explanations and progress reports to the project owner in Russian unless requested otherwise. This policy does not affect application localization: RESX resources and user-facing translations must use their intended languages.

### Typography

- The em dash (U+2014) and the en dash (U+2013) are not allowed in any project-authored human-readable text. Use the ordinary hyphen-minus (U+002D) instead, with the spacing that the sentence needs.
- This applies to every language and to every kind of text: RESX resources, dialogs, notifications, error messages, tooltips, accessibility descriptions, source code comments, Markdown documentation, instructions, acceptance packages and commit messages.
- Do not change third-party files, recorded evidence or published packages for this rule, and never replace characters inside technical data without checking their meaning.
- `LocalizationResourceTests` checks the resources of all supported languages. Other texts need a search before the commit.

### XML Documentation

- Place a `///` XML documentation comment immediately above every new class, constructor, method, and unit test, before any attributes. Explain what the code does and why it exists.
- For unit tests, describe the scenario, the expected behavior, and the regression the test is intended to prevent.
- When changing the behavior of an existing documented method, update its XML documentation to match.
- Use `<param>` tags when parameter descriptions add useful information, `<returns>` for meaningful return-value descriptions, and `<remarks>` when technical context, assumptions, limitations, or side effects need explanation. Keep documentation concise and informative.

Example:

```csharp
/// <summary>
/// Calculates the smoothing coefficient used for audio gain transitions.
/// This coefficient ensures consistent behavior across different sample rates.
/// </summary>
/// <param name="milliseconds">The smoothing time constant in milliseconds.</param>
/// <param name="sampleRate">The audio sample rate in Hertz.</param>
/// <returns>The exponential smoothing coefficient.</returns>
private static double CalculateCoefficient(double milliseconds, int sampleRate)
{
    return Math.Exp(-1000.0 / (milliseconds * sampleRate));
}
```

### Comments Inside Methods

- Use `//` comments to explain non-obvious implementation details, important calculations, algorithmic decisions, and special cases. Explain the reasoning behind complex DSP operations when it is not immediately apparent.
- Do not restate what the code already makes clear or comment on every statement.

## Localization

These rules are mandatory for every localization change, including newly supported languages, and apply to every coding agent. The resources are the RESX files in `SmartQuietCinema.Maui/Resources/Localization`; English is the neutral language.

### Linguistic Quality

- Verify spelling, grammar, punctuation and linguistic correctness of every added or modified translation. Check that the phrasing sounds natural to native speakers.
- Preserve the original meaning and the application context. Avoid literal translations, unnatural calques and unsuitable terms. Check that a sentence cannot be understood in another way, for example which window a pronoun refers to.
- Follow the established software UI terminology of the target language, and use one term for one concept throughout the application.
- When correctness is uncertain, consult authoritative dictionaries, official language references or established localizations.
- Never claim a linguistic check that was not performed. Name the sources used and report every unresolved uncertainty. Passing resource tests do not prove linguistic correctness.
- Do not replace a correct translation only because another valid synonym exists. Choose between Ukrainian variants such as "уже" and "вже" by euphony and context, not by global replacement.
- A number in a placeholder can take any value. In languages with several plural forms, phrase the text so that no word has to agree with the number, for example "Отримано байтів: {0:N0}".

### German

- German (culture `de`, caption DE) uses Standard German for Germany and the formal address "Sie". The informal address is not allowed.
- Keep the established terms: Audioausgabegerät (heading) and Ausgabegerät (messages), Audioverarbeitung, Korrekturstärke, Aufnahme (capture), Tonausgabe, Windows-Soundeinstellungen, Standbymodus (sleep), angehalten (suspended), aktiviert and deaktiviert, Anwendung.
- Use German quotation marks („…“).

### Belarusian

- Belarusian Cyrillic (`be`) and Belarusian Latin (`be-Latn`) are separate localization variants. Update and check both.
- Belarusian Latin (`be-Latn`) orthography is explicitly controlled by the project owner. Existing diacritical marks must be preserved. Any proposed orthographic changes require explicit prior approval from the project owner. Never silently remove, replace or normalize diacritical marks for consistency, convenience or compatibility.
- A different spelling in another existing translation does not authorize such a change.
- **Settings (permanent decision of the project owner, January 2, 2027).** Settings of the application and of the sound are called "налады" (`be`) and "nałady" (`be-Latn`), for example "налады гуку" and "nałady huku", "у наладах гуку Windows" and "u naładach huku Windows". Use the grammatical form and "у" or "ў", "u" or "ŭ", that the complete sentence needs, for example "адключаны ў наладах". Do not use this word mechanically for parameters of an algorithm, numerical values or terms of programming. All resources were reviewed for this on January 2, 2027, and `LogMessagesTests` checks that the earlier words do not return. A future text about a technical parameter needs an exception in that test.
- Approved terms: the verb for viewing something is "Праглядзець" (`be`) and "Prahliadzieć" (`be-Latn`), for example "Праглядзець праграмы" and "Prahliadzieć prahramy". In `be-Latn` keep "kampjutar" (without an apostrophe) and "interfejsu". `LogMessagesTests` checks these forms. They are no rule for the spelling of other words.

### Resource Files

- Keep all supported languages complete: every key exists in every file with a non-empty value.
- Never insert an exception message, an error code or an internal name into a localized text of the interface. Give a new failure its own text and write the technical details to `IDiagnosticLog`.
- The texts of the application log are in the separate `LogMessages*.resx` files. The same linguistic rules apply, but their values can be technical codes, which stay untranslated. The keys are the event identifiers of `LogEvents`: never change, reuse or renumber one. A new event needs its text in every language and its row in `LOGGING.md`; `LogMessagesTests` checks both.
- Preserve placeholders, their indexes, their format strings, and required escape sequences.
- Keep the RESX keys in alphabetical order, ignoring case, and update the generated `AppResources.Designer.cs`.
- Add every supported language to `LanguageCatalog`. `LocalizationResourceTests` then checks it automatically.

### Language Selection and Selector Order

- The start language is the language explicitly selected by the user, then the system interface language, then English. Never use the regional format culture, and never store an automatically selected language as a user selection.
- The selector lists the languages by their button captions in ordinal order, with Russian (RU) always last. `LanguageCatalog.SortForSelector` applies this to future languages too. Do not hardcode the order, and keep the existing captions and culture codes.

## User Experience Principles

These rules are permanent. The project owner defined them on January 2, 2027. They apply to every later development of the product, not only to VB-CABLE.

**Whenever a problem can be resolved safely and reliably through a single explicit user action, offer that action directly.**

Design for users without technical knowledge. Assume that they skip instructions, misunderstand technical terms, click repeatedly, act in an unexpected order, and cancel at any stage.

- Prevent invalid operations where this is practical, and offer the corrective action where the problem appears.
- Perform safe intermediate steps automatically, and hide unnecessary technical complexity.
- Ask only for decisions that are really necessary. Avoid repeated confirmations and unnecessary notifications.
- Verify the outcome of an operation independently instead of assuming it.
- Preserve the preferences of the user and all unrelated settings of the system. Change only what the function requires.
- Give manual instructions only when an automatic solution is unavailable or unsafe.
- Keep diagnostic details available without overwhelming ordinary users.

Convenience never overrides informed consent, security boundaries, ownership rules or the protection against destructive operations. These principles do not reopen accepted decisions in this file and do not authorize new functions by themselves.

## Development Workflow

- Before implementation, review the affected files and propose a short change plan.
- Change only files relevant to the task. Add or update regression tests when changing behavior.
- Run appropriate tests when permitted and technically feasible. Distinguish a successful build, passing unit tests, and actual sound-quality validation. Report what was verified.
- Show the final diff and explain the changes. If these rules conflict with the source code, report the conflict. Never make corrections silently.
- Work in a dedicated branch as described in Git Workflow. Do not create Git commits without explicit permission. Never delete or overwrite the user's existing changes without agreement.
- Do not install packages, perform large-scale refactoring, or change the architecture without permission.

## Git Workflow

This workflow is permanent. It applies to every task from #014.2.5 on and to every coding agent, unless the project owner explicitly changes it.

### Branches

- `master` represents the stable version of the application that the project owner accepted manually. Never implement anything directly on `master`.
- Every implementation task uses its own branch, created from the accepted `master` before the first change:
  - `feature/<task-number>-<short-description>` for new functions, for example `feature/014.2.5-main-ui-cleanup`;
  - `fix/<task-number>-<short-description>` for corrections;
  - `refactor/<task-number>-<short-description>` for restructuring without a change in behavior;
  - `docs/<task-number>-<short-description>` for documentation.
- Write the description in lowercase English with words separated by hyphens. Do not introduce a `develop` branch at this stage.

### Implementation

1. Verify the repository state and the intended baseline commit.
2. Create the branch. Carry existing changes of the task over without discarding, overwriting or reverting anything.
3. Make all changes of the task in this branch, then build and run the automated tests.
4. Prepare the manual acceptance package from this branch, and wait for the explicit acceptance by the project owner. A successful automated test run is not a manual acceptance.
5. Resolve defects found by the acceptance in the same branch.
6. Update the documentation, and create the final logical commit when the project owner authorizes it.

### Integration

Integrate a branch only after an explicit authorization by the project owner. Never merge into `master` automatically.

1. Verify that all intended changes are committed and that unrelated changes are excluded.
2. Switch to `master`, and verify that the expected baseline has not diverged.
3. Merge with `git merge --no-ff` and a meaningful English merge commit message.
4. Verify the resulting repository state, and perform an appropriate verification after the merge.
5. Delete the local branch only after the successful integration and an explicit authorization.

### Restrictions

- Never push without an explicit authorization by the project owner, and never force-push.
- Never rewrite accepted history, and never rebase published commits automatically.
- Never discard unrelated changes in the working tree, and never use destructive Git operations to simplify the creation or integration of a branch.
- Never delete an unmerged branch automatically.
- Never use `git add -A` while unrelated changes exist. Stage the files of the task by name.

## Current Project Stage

- The latest complete `SmartQuietCinema.Tests` run on January 2, 2027 passed all 1783 tests, including the installer contracts, the VB-CABLE coordination and its helper, the read-only VB-CABLE diagnostics, the VB-CABLE decision policy, the simulated activation of the VB-CABLE device, the localized log, the crash handling, the recovery after an interrupted session, the seven interface languages, the window sizing, the diagnostic mode, the correction intensity, the VB-CABLE support, the single application instance, the lost output device, the deferred restoration, the dialog before closing, the simulated sleep and resume, and the simulated application routing.
- `LookaheadTransientController` implements transient hold, adaptive recovery, and lookahead-assisted quiet gain. The Windows capture path and Offline Audio Test Bench use the original frames to guide quiet gain.
- The processed signal is used for diagnostics, A/B recording, and offline comparisons. A user-mode routing session (virtual endpoint loopback, existing DSP, bounded FIFO, separate WASAPI playback endpoint) is implemented in Core and Platform.Windows and covered by deterministic tests; its first VMware guest run on December 9, 2026 failed acceptance with BusyVcpu active (underflows and capture discontinuities in the steady window, while the HDA output carried the processed stimulus). On December 27, 2026 it achieved its first official PASS with BusyVcpu active and a 3000 ms HDA render warm-up; repeatability, operation without artificial load and production readiness are not established. It has no clock-drift compensation. The route is internally 48 kHz stereo float32; the Windows shared-mode engine converts the application stream to the physical output's mix format, which the project owner confirmed by listening for one 44.1 kHz stereo Bluetooth output; other rates and multichannel outputs have not been verified on real devices. The MAUI processing toggle controls it through `AudioProcessingController`, which also moves the Windows Console and Multimedia default outputs to the virtual endpoint and restores them on stop, failure, shutdown and the next start after a crash. The switch uses the undocumented `IPolicyConfig`, isolated in Platform.Windows; it is covered by simulated tests, and the project owner manually accepted it in the VMware guest on December 28, 2026 (application package v3, driver v7.1, without BusyVcpu). On the same day the owner had already accepted the previous application package at 48 kHz stereo, with and without BusyVcpu. Both acceptances are subjective listening, not instrumented transport validation: the recorded transport failures without BusyVcpu remain valid and unresolved.
- The correction intensity slider controls the DSP of the running route through `CorrectionIntensity` (0 to 100 percent). 50 percent is the accepted processing and must stay bit-identical to the hashes in `CorrectionIntensityBaselineTests`; never regenerate those hashes from a later implementation. The project owner accepted the DSP parameters unchanged for the current prototype on December 29, 2026 by subjective listening in the VMware guest (application package v4, driver v7.1, without BusyVcpu). On the same day the owner also accepted the live adjustment on the physical computer (application package v5, VB-CABLE). Neither is an objective measurement of audio quality or latency.
- The route supports two virtual audio devices: the SmartQuietCinema driver (first priority) and the standard VB-CABLE from driver version 3.5.2.0 on. `VirtualEndpointSelector` in Core makes the choice; `README.md` (section Virtual audio devices) lists the rules and the limits of the protection against other recording applications. The VB-CABLE transport failed in the VMware guest and passed on the owner's physical computer on December 29, 2026 with a current latency of 3072 samples. On the same day the owner accepted the application with VB-CABLE on that computer by subjective listening (application package v5). Both results cover one computer. Multichannel playback, the end-to-end latency and Memory Integrity remain unverified; `README.md` (section Application acceptance on the physical host) lists the observations and the limits.
- The Windows application allows one operating instance per Windows session, regardless of folder and version; a second start activates the existing window. A named mutex decides and two named events coordinate activation and shutdown; `AppInstance` of the Windows App SDK was abandoned because it could end the running application. `README.md` (section Single application instance) describes the protocol, whose object names must not change, and its limits. Task #014.2.1 is complete: after automated tests and experiments with separate test processes, the project owner manually accepted application package v7 on the physical computer on December 31, 2026 (VB-CABLE, MIDDLETON), including starts during active processing and the recovery after a forced termination. A start as administrator beside a normal one, several Windows sessions and several Windows users remain unverified. Application packages v5 and v6 do not take part in the protocol.
- When the selected output device disappears during active processing, the application suspends processing, keeps the default outputs on the silent virtual endpoint, and reconnects the same device for 30 seconds; it never continues on another device by itself. If processing is off while an original output is missing, the default outputs return when that device is available again (deferred restoration), without starting processing. Closing the application in that situation shows a dialog, and only a decision of the user in it closes the application, never a returning device; no service, helper process or automatic substitute device may be added. `README.md` (sections Lost output device, Deferred restoration, Closing the application, Error messages) describes the rules and the limits. The manual acceptance of application package v8 on December 31, 2026 confirmed the reconnection with a real Bluetooth speaker, but failed for the restoration after the device returned. On the same day the owner accepted the corrected application package v9 for the primary scenarios, but rejected that the application closed by itself when the device returned behind the open dialog. The replacement, a question in the same dialog, was accepted with application package v10 on the same day. Task #014.2.2 is complete; its physical acceptance covers one computer with MIDDLETON and VB-CABLE. The selection of another physical output, output changes in Windows during a recovery, and a real shutdown or sign-out of Windows were not verified physically. The outputs that Windows selects by itself, including the silent virtual device after the application has closed, belong to Task #014.2.4. Only a neutral hint about the virtual device exists; do not add an automatic fallback or change the order of devices without a decision of the project owner. `README.md` (section Remaining limitations and investigations) also records an unexplained WinUI hang in a simulation with several windows.
- After a sleep or hibernation the application never continues processing by itself: it returns the default outputs together with the processing output, leaves Windows playing without processing, and asks the user once per sleep. No audio from before the sleep may be played, also when Windows announced nothing. `README.md` (section Sleep and resume) describes the rules and the limits. Task #014.2.3 is complete: on December 31, 2026 the project owner accepted application package v11 on the physical computer (VB-CABLE, MIDDLETON) in five short S3 sleeps, a deliberately reduced scope. Hibernation, hybrid sleep, long sleeps, several sleeps without an answer and a speaker that returns within the first 30 seconds after it was switched off were not tested physically, and Modern Standby is not supported by that computer.
- The main window shows only the controls for daily use and fits its height to its content. The capture controls are hidden by default. `-Debug` shows and `-NoDebug` hides them, also in a running instance through two additional named events, and Ctrl+Shift+D in the main window changes between both. All of them only send a request to `DiagnosticMode`, the single place that changes the mode; it is never stored, and hiding first stops an active capture and is refused if that fails. The window cannot be maximized. `README.md` (section Main window) describes the rules and the limits. Task #014.2.5 is complete: on December 31, 2026 the project owner accepted the compact window with application package v12, both directions of the diagnostic mode with v12.1, and the German interface with v12.2 on the physical computer. The German notifications and dialogs, a capture that cannot be stopped, and changes behind a dialog were only simulated. The task also corrects an older crash: never replace the items of a WinUI list while it is open.
- Task #014.3 (applications with their own output) is complete: on January 2, 2027 the project owner accepted application package v13 on the physical computer (Windows build 26300, Spotify from the Microsoft Store, MIDDLETON, Logitech G432, VB-CABLE). Package v13.1 only corrects texts. Applications that the user selects use the Windows default output while processing is active (strategy A) and get their own output back afterwards. Never assign an application to the virtual endpoint as a fallback, never change an application without a confirmation, never let a restoration expire, and never restore one automatically when the program, the output or the ownership is uncertain. Communication roles and recording devices are never changed. The acceptance covers one application on one computer; sleep, a lost Bluetooth output, a crash and other applications were only simulated (Task #015 later confirmed the restoration after a forced termination for the same application). Do not write an output of an application on the physical computer, this is done by the project owner. `APPLICATION-ROUTING-REQUIREMENTS.md` (sections Implemented Behaviour, Limitations and Physical Acceptance) describes the rules, the limits and the evidence.
- Task #015 (application log, crash handling and next-start recovery) is complete: on January 2, 2027 the project owner accepted application package v14.2 on one computer, after the packages v14 and v14.1. The log uses the selected language with stable event identifiers, keeps ten days and at most 20 MiB, and removes only files with its own names. A fatal error is recorded, the outputs are restored by the normal rules, and one message follows; the next start reports the result of the recovery only after an interrupted session. The session marker never authorizes a change of an audio setting. Every callback for a dispatcher must go through `UserInterfaceCallback.Observe`, because WinUI otherwise ends the process without its event for unhandled exceptions. Crashes were only simulated with replaced audio services, and the log translations were not reviewed by native speakers. `LOGGING.md` describes the rules and the limits. The Help menu belongs to Task #017. The manual test of package v14 on January 2, 2027 led to Task #015.1 (package v14.1): the log separates own changes of an output from states that were only found and never names an unknown cause, explains codes in the selected language, identifies the build, and reports the end of an incomplete recovery exactly once (`REC-007` or `REC-008`); the notification about an incomplete recovery opens the list of waiting applications. The rules for ownership and recovery are unchanged. That Windows moves the multimedia role together with the console role is an observation on one computer, not a proven rule; never build behavior on it. Task #015.2 examined roles with different original outputs in simulations: if Windows changes both roles together, one of them ends with the output of the other one. This is recorded and never reported as a complete recovery, but not corrected, because a second request would overwrite an output that is not the virtual device. On January 2, 2027 the project owner decided to keep this behavior: no warning before the activation and no correcting request. Do not add either without a new decision of the project owner. The recovery list offers another attempt only while an entry can be restored without a decision (`PendingApplicationRestoration.CanRetry`); keep this rule in Core. `LOGGING.md` (sections Roles That Change Together and Physical Acceptance) contains the evidence.
- Task #016.1 (VB-CABLE research and read-only diagnostics) is complete: on January 2, 2027 the project owner accepted the diagnostic package v1 on one computer with a working VB-CABLE. The component finds the state of the standard VB-CABLE without changing anything; only the log uses it, and the selection of the virtual device is unchanged. One healthy installation was inspected on one computer, every other state was only simulated. No program of the manufacturer was executed: the command line options of its setup are only reported by users of the official forum, and the exit codes are unknown. Before an installer with VB-CABLE is published, the project owner needs a written confirmation from VB-Audio, because the license in the package and the website contradict each other. The project owner has requested it, and the answer is pending; do not treat it as given. `VB-CABLE-INTEGRATION.md` and `VB-CABLE-LICENSING.md` contain the results.
- Task #016.2 (behavior of the VB-CABLE setup in an isolated VMware guest) is complete: on January 2, 2027 the project owner performed all nine experiments A to I and accepted the research, its documented limitations and the tools. Do not add experiments without a concrete, reproducible blocker. Experiment A confirmed a clean and stable baseline in a VMware guest, and in experiment B the declined UAC dialog gave error 1223 and the setup did not start. The owner accepted B as passed with a documented observation: `CryptSvc` recorded three GlobalSign roots (R6, R1 and R3) before the UAC dialog. The signature check of the laboratory is the likely trigger, which is not proven, and the later store time of R3 is unexplained; never present either as a fact. Package v2 compares the preparation and the setup separately and classifies every difference by a documented rule; a difference without a rule needs a review and must never give a clean result. On the same day the owner accepted the baseline of package v2 in the guest (snapshot `016-01b Package v2 ready`). Experiment C, the first silent installation with `-i -h`, was accepted on the same day as passed with documented observations: after the approved UAC dialog the setup ended with exit code 0 without a visible window, the diagnostics reported `Usable`, and all six default roles stayed unchanged. This is evidence for one package in one guest: never present the options as officially supported or universally reliable, and never let the missing restart mark replace the restart that the manufacturer asks for. Experiment D (audio before the first restart) had the result functional with interruptions: the signal arrived at CABLE Output in every run, but with inserted silence, while all error counters of Windows were zero. The cause is not established, so never name VMware or VB-CABLE as the proven reason, never convert lost blocks into missing milliseconds, and never use this result to skip the restart. The servicing restart mark that appeared in the same session is not attributed to VB-CABLE. Experiment E (after the restart) had the same result class: the installation was unchanged and `Usable`, audio arrived, and the restart did not remove the interruptions. They were stronger than in D, but the audio test ran 7 instead of 27 minutes after the start of Windows, so never name the restart or VMware as the cause. The audio continuity is outside the rest of Task #016.2: no further audio measurements, tuning or waiting periods there without a concrete defect of the installation. The restart that the manufacturer asks for stays a part of the installer design. Experiment F (the same version installed again) was passed with a documented observation: the setup ended after 88 ms with exit code 0, Windows recorded no installation, and nothing of VB-CABLE changed. So exit code 0 does not tell an installation from a call without an effect; never use it as a proof of success, and never claim to know why the setup ended. The product must keep a working VB-CABLE and never reinstall the same version automatically. Experiment G (silent removal with `-u -h`) removed the device, the programs and the uninstall entry, but left the driver package, its service registration and the settings. The diagnostics then report `PackageWithoutDevice`, which is the normal state after a deliberate removal: never start an installation or a repair because of it, never present it as a defect, and never clean the remains. An installation or a repair is always an explicit, informed decision of the user. Experiment H showed that the package also stays after a restart. The owner continued to experiment I although three registry differences were not covered by the transition rule; the evaluation found no influence on the results. Experiment I (installation after the removal) gave `Usable` again with the retained package, but all three endpoints got new identifiers. Therefore always find VB-CABLE by hardware ID and form factor directly before its use, and never trust a stored endpoint identifier alone. The activation already does this; `VB-CABLE-INTEGRATION.md` (section Endpoint identifiers) records two gaps, in the recovery after an interrupted session and in waiting processing, which Task #016.5 corrected. A setup result is judged by the diagnostics before and after together with the exit code (section Interpretation of a setup result): never call an installation confirmed by exit code 0 alone or because a usable driver already existed, and never silently ignore a contradicting code. The agreed requirements for the installer are in `INSTALLER-REQUIREMENTS.md`. `SmartQuietCinema.Tools.VbCableLab/README.md` defines the experiments and their criteria.
- Task #016.3 (decision policy for VB-CABLE in Core) was accepted by the project owner on January 2, 2027, based on its review and automated tests. `VbCableDecisionPolicy` decides before an operation and `VbCableResultEvaluator` judges its result; both are pure rules. Keep them free of side effects, and never classify a state outside `VbCableEvaluator`. Only `Authorized` permits an operation, for exactly the evaluated state, and a caller has to decide again directly before it. The consent for an installation and the click on "Enable device" are separate and never cover each other. `PackageWithoutDevice` is offered only to a user who tries to start processing or asks for a check, a disabled component never leads to an installation, and a failed activation never becomes one. Only components that processing requires are enabled: the device and CABLE Input. Processing records CABLE Input in loopback and never opens CABLE Output, so a disabled CABLE Output or CABLE In 16ch stays a finding, causes no warning and is never enabled, also not together with CABLE Input. A waiting restoration blocks every operation without a time limit; never let it expire or delete it for this. An installation is limited to x64, while a working VB-CABLE is kept on other architectures too. Never add a single success flag to a result. `VB-CABLE-INTEGRATION.md` (section Decision Policy) contains the matrices, the requirements for callers and the unverified candidates for the activation in Windows.
- Task #016.4 (enabling a disabled VB-CABLE device in Windows) was accepted by the project owner on January 2, 2027, based on its review and automated tests. `VbCableDeviceActivation` in Core runs one attempt, and `WindowsVbCableDeviceEnabler` calls `CM_Enable_DevNode`. It was only tested with simulations and never with a real device. The helper of Task #016.5 uses it. The adapter never accepts a device from its caller, reads the identity again directly before the call, and calls Windows at most once. A success of Windows is no proof, only the inspection afterwards is. Never repeat the call automatically, never report a cancellation after the call as unchanged, and never promise that CABLE Output or CABLE In 16ch keep their state, because Windows decides this. Administrator rights are expected but not documented for this function; the application itself must stay without them. The acceptance in the VMware guest follows together with CABLE Input. `VB-CABLE-INTEGRATION.md` (section Enabling the Device) describes the responsibilities, the open questions and the contract of a later helper.
- Task #016.4.1 corrected a gap in the restoration of applications, approved by the project owner on January 2, 2027. An application that began to play between the last attempt and the new registration for sounds was not noticed until the next event. Every registration is therefore followed by one look (`SessionRegistration.Renew`); keep it, and never replace the events by polling. It was only verified with simulations.
- The project owner approved the requirements for installation, maintenance, downgrade and uninstallation on January 2, 2027. They are in `INSTALLER-REQUIREMENTS.md`. A downgrade is explicitly permitted: never refuse it because of the version number, and save the settings in a verified backup before it. Repair, reinstallation and upgrade keep the settings, the recovery records and a working VB-CABLE. The uninstallation keeps settings, logs and VB-CABLE by default, and its three options are never selected in advance.
- Task #016.5 (activation and installation of VB-CABLE by the application) is implemented and **not accepted**. It was only tested with simulations. `VbCableManager` in Core is the only coordinator, and `SmartQuietCinema.Helper` the only program with administrator rights. Never give the helper a free path, device, option or command, never let it work in a folder that the user can change, and never trust its answer without an own inspection. The application is the only one that returns default devices, and only a role that an operation moved to VB-CABLE. `VB-CABLE-INTEGRATION.md` (sections Enabling the Device and Installation by the Application) describes the rules. The package of the manufacturer is never delivered, downloaded or published by the product; only its exact examined version is accepted.
- Task #017 (installer) is implemented with Inno Setup 7 under an authorization of the project owner, and **not accepted**. Only replacement programs without administrator rights and without the registry were tested. The installer is not signed. `Installer/README.md` describes the design, the evidence and the limits. Never change `AppId`, the object names or the exit codes of the helper on one side only, never terminate the application, never delete a file that is not in the manifest, and never select an optional removal in advance. `Directory.Build.props` is the only source of the version. The acceptance in the VMware guest is Task #018; until then no behavior in a real Windows counts as verified.
- In the Windows 11 x64 VMware lab the experimental virtual audio driver started, the updated probe identified its render endpoint, and WASAPI loopback detected both stereo marker streams at both source rates. Continuity acceptance failed at both rates. All playback default roles were preserved.
