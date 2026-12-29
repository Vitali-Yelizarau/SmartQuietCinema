# Per-Application Audio Routing Requirements

Status: Task #014.3, requested by the project owner on December 29, 2026. Approved as a future task and recorded only. Neither the investigation nor the implementation has started. The precondition, the manual acceptance of Task #014.2, was met on December 29, 2026. The work starts only when the project owner requests it.

## Observed Problem

The project owner found this during the manual acceptance of Task #014.2 on the physical computer:

- Windows Media Player had an explicit per-application output assignment to MIDDLETON.
- Its playback bypassed SmartQuietCinema, although the automatic routing of the Windows default outputs had succeeded.
- After the owner set the player's output assignment back to Default, audio processing worked correctly.

This is an observation of one application on one computer. It is the motivation for this task and did not prevent the acceptance of Task #014.2; see [the acceptance record](README.md#application-acceptance-on-the-physical-host-december-29-2026).

## Goal

Detect applications that bypass processing through an explicit output assignment, and redirect the applications that the user selects for as long as processing is active. All existing audio processing behaviour stays unchanged.

## Feasibility Investigation

Investigate the feasibility of:

- Enumerating active audio sessions with documented Windows Core Audio interfaces.
- Detecting persisted per-application output assignments.
- Distinguishing explicit Windows assignments from applications that open a device independently.
- Using `IAudioPolicyConfigFactory` with its methods `GetPersistedDefaultAudioEndpoint` and `SetPersistedDefaultAudioEndpoint`.
- Restoring an assignment when the target process has terminated or restarted with a different PID.

Reference implementation for research: [EarTrumpet](https://github.com/File-New-Project/EarTrumpet).

## Required Behaviour

1. Detect applications that bypass processing through explicit output assignments.
2. Display a localized confirmation dialog with the application names, their current output devices and individual selection checkboxes.
3. Let the user select which applications are temporarily redirected.
4. Prefer to temporarily return the selected applications to the Windows Default output assignment, where technically supported.
5. Never modify the routing of an individual application without explicit user consent.
6. Preserve the original assignments and restore them when processing stops, the application closes, or crash recovery runs.
7. Do not overwrite later manual changes made by the user.
8. Handle the restoration for a target process that has terminated or restarted with a different PID, as far as the investigation shows that it is possible.
9. Detect newly activated audio sessions with event-driven mechanisms where possible.
10. Support remembered user decisions and exclusions.
11. Never modify recording device assignments or the Windows Communications roles as part of this functionality.
12. Provide a fallback that opens the Windows volume mixer if programmatic routing is unavailable.

Do not directly modify undocumented registry storage.

## Confirmation Dialog

The dialog is a hierarchical selection with three-state checkboxes. Applications are grouped by their explicitly assigned physical output device.

- Each device has a parent checkbox with three states:

  | State | Meaning |
  | --- | --- |
  | Checked | All child applications are selected. |
  | Unchecked | No child application is selected. |
  | Indeterminate | Some child applications are selected. |

- Each application has its own checkbox.
- Selecting a device selects all listed child applications of that device.
- The dialog explicitly tells the user that the original audio routing is restored when processing is disabled or the SmartQuietCinema application window is closed.
- An optional checkbox offers **Remember my selection**.
- The dialog has two actions: **Apply** and **Continue without changes**.
- The dialog is not displayed when no conflicting application assignment is detected.
- The complete dialog is localized in all supported languages, following the localization rules in [AGENTS.md](AGENTS.md#localization).

The dialog must preserve explicit consent, crash recovery, manual user changes and all other requirements above.

## Open Questions

These questions follow from the requirements above. They are not owner decisions and must be answered before the implementation.

- Whether a remembered selection counts as consent for later activations without showing the dialog, and how the user can review or withdraw it.
- Whether the dialog appears before or after the default outputs are switched, and what happens when a conflicting application starts while processing is already active.
- What clearing a device checkbox and clicking an indeterminate one do. The requirements define only the selection of a device.
- What to restore when the originally assigned device is no longer available.
- How crash recovery can recognize a manual change that the user made after the crash. The existing recovery of the default outputs cannot do this; see [the limitations](README.md#automatic-windows-routing).
- What to tell the user about an application that opens a physical device independently, because returning it to the Windows Default assignment would have no effect.
