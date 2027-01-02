namespace SmartQuietCinema.Core.Diagnostics
{
    /// <summary>
    /// The catalog of all events in the application log. LOGGING.md explains them for readers of the log. The comments here name the values of each text.
    /// </summary>
    /// <remarks>
    /// The identifiers are a contract with diagnostic scripts: never change or reuse one. A new event takes the next free number of its category and needs a text
    /// in every LogMessages resource file. A "code" is a name from the source code, for example a value of <see cref="LogOperation"/>. The entry explains it in the
    /// selected language and adds the unchanged name in parentheses. Roles are written without an explanation.
    /// </remarks>
    public static class LogEvents
    {
        /// <summary>Version of the application, version of Windows, process ID, revision of the source code, identifier of the build.</summary>
        public static readonly LogEvent ApplicationStarted = Information("APP-001", "version", "windows", "process", "revision", "build");

        /// <summary>Name and culture code of the language at the start.</summary>
        public static readonly LogEvent LanguageAtStart = Information("APP-002");

        /// <summary>No values. All audio devices were released before.</summary>
        public static readonly LogEvent ApplicationClosed = Information("APP-003");

        /// <summary>No values. The user asked to close the window.</summary>
        public static readonly LogEvent CloseRequested = Information("APP-004");

        /// <summary>No values. The user decided to keep the application open.</summary>
        public static readonly LogEvent CloseCanceled = Information("APP-005");

        /// <summary>No values. Windows shuts down or the user signs out.</summary>
        public static readonly LogEvent SessionEnding = Information("APP-006");

        /// <summary>No values. Another start asked the running application to show its window.</summary>
        public static readonly LogEvent WindowRequested = Information("APP-007");

        /// <summary>Code of the reason. Written by the process that did not start.</summary>
        public static readonly LogEvent StartRefused = Error("APP-008");

        /// <summary>Code of the presumed end, time of the start of that session.</summary>
        public static readonly LogEvent PreviousSessionIncomplete = Warning("APP-009");

        /// <summary>No values. Without the session marker the next start cannot recognize an interrupted session.</summary>
        public static readonly LogEvent SessionMarkerFailed = Warning("APP-010");

        /// <summary>Code of the dialog.</summary>
        public static readonly LogEvent DialogFailed = Error("APP-011");

        /// <summary>No values. The user decided to close although the default outputs are not restored.</summary>
        public static readonly LogEvent ClosingWithoutRestoration = Warning("APP-012");

        /// <summary>Name and culture code of the new language.</summary>
        public static readonly LogEvent LanguageChanged = Information("CFG-001");

        /// <summary>Correction intensity in percent, after the slider has come to rest.</summary>
        public static readonly LogEvent IntensityChanged = Information("CFG-002");

        /// <summary>Code of the setting.</summary>
        public static readonly LogEvent SettingFailed = Warning("CFG-003");

        /// <summary>No values.</summary>
        public static readonly LogEvent VirtualDeviceFound = Information("AUD-001");

        /// <summary>Code of the problem.</summary>
        public static readonly LogEvent VirtualDeviceUnusable = Warning("AUD-002");

        /// <summary>Code of the purpose for which the devices were read.</summary>
        public static readonly LogEvent DevicesUnreadable = Error("AUD-003");

        /// <summary>No values.</summary>
        public static readonly LogEvent DeviceNotificationsUnavailable = Warning("AUD-004");

        /// <summary>Name of the output.</summary>
        public static readonly LogEvent OutputLost = Warning("AUD-005");

        /// <summary>Name of the output.</summary>
        public static readonly LogEvent OutputReturned = Information("AUD-006");

        /// <summary>Name of the output.</summary>
        public static readonly LogEvent OutputTimedOut = Warning("AUD-007");

        /// <summary>Code of the state, code of the confidence, version of the driver or "-". Written after the virtual device could not be used.</summary>
        public static readonly LogEvent VbCableInspected = Information("AUD-008", "state", "confidence", "version");

        /// <summary>Code of the operation.</summary>
        public static readonly LogEvent VbCableOperationStarted = Information("AUD-009", "operation");

        /// <summary>Code of the operation, code of the outcome, code of the state afterwards, and the error of Windows or the exit code of the setup, or 0.</summary>
        public static readonly LogEvent VbCableOperationEnded = Information("AUD-010", "operation", "outcome", "state", "code");

        /// <summary>The same values as <see cref="VbCableOperationEnded"/>. Written when the operation did not lead to a usable VB-CABLE or was not permitted.</summary>
        public static readonly LogEvent VbCableOperationFailed = Warning("AUD-011", "operation", "outcome", "state", "code");

        /// <summary>Number of default roles that were returned to their device.</summary>
        public static readonly LogEvent DefaultDevicesReturned = Information("AUD-012", "roles");

        /// <summary>Number of default roles that still name VB-CABLE, because their device is not available or Windows refused the change.</summary>
        public static readonly LogEvent DefaultDevicesMoved = Warning("AUD-013", "roles");

        /// <summary>Name of the selected output.</summary>
        public static readonly LogEvent ProcessingRequested = Information("DSP-001");

        /// <summary>Name of the output, sample rate in Hz and channels of the route.</summary>
        public static readonly LogEvent ProcessingStarted = Information("DSP-002");

        /// <summary>No values.</summary>
        public static readonly LogEvent ProcessingStopped = Information("DSP-003");

        /// <summary>Code of the state.</summary>
        public static readonly LogEvent ProcessingSuspended = Warning("DSP-004");

        /// <summary>Code of the failure.</summary>
        public static readonly LogEvent ProcessingStartFailed = Error("DSP-005");

        /// <summary>Code of the failure.</summary>
        public static readonly LogEvent ProcessingFailed = Error("DSP-006");

        /// <summary>Code of the failure.</summary>
        public static readonly LogEvent ProcessingContinueFailed = Error("DSP-007");

        /// <summary>Names of the original Console and Multimedia outputs.</summary>
        public static readonly LogEvent OriginalOutputsRecorded = Information("RTE-001", "console", "multimedia");

        /// <summary>Code of the role, name of the new output. Only written after an own request to Windows that was verified.</summary>
        public static readonly LogEvent DefaultOutputChanged = Information("RTE-002", "role", "output");

        /// <summary>No values.</summary>
        public static readonly LogEvent DefaultOutputsVerified = Information("RTE-003");

        /// <summary>Code of the role, name of the original output. Only written after an own request to Windows that was verified.</summary>
        public static readonly LogEvent DefaultOutputRestored = Information("RTE-004", "role", "output");

        /// <summary>
        /// Code of the role, name of the output that stays, name of the original output. Before the restoration began, the role already had an output that is neither the
        /// virtual device nor the original one. Who selected it is not known.
        /// </summary>
        public static readonly LogEvent DefaultOutputKept = Information("RTE-005", "role", "output", "original");

        /// <summary>Names of the missing outputs.</summary>
        public static readonly LogEvent DefaultOutputsWaiting = Warning("RTE-006", "outputs");

        /// <summary>Names of the original outputs.</summary>
        public static readonly LogEvent DefaultOutputsRejected = Error("RTE-007", "outputs");

        /// <summary>No values.</summary>
        public static readonly LogEvent VirtualDeviceWasDefault = Warning("RTE-008");

        /// <summary>Code of the role, name of the output that the user selected for the time after closing.</summary>
        public static readonly LogEvent ExitOutputAssigned = Information("RTE-009", "role", "output");

        /// <summary>Code of the role, name of the virtual device. The role had it already when it was examined, so nothing was requested from Windows.</summary>
        public static readonly LogEvent DefaultOutputAlreadyVirtual = Information("RTE-010", "role", "output");

        /// <summary>Code of the role, name of the original output. The role had it already when it was examined, so nothing was requested from Windows.</summary>
        public static readonly LogEvent DefaultOutputAlreadyOriginal = Information("RTE-011", "role", "output");

        /// <summary>
        /// Code of the role, name of the output that stays, name of the original output. The role still had the virtual device when the restoration began and has a third
        /// output now, or it was restored first and had another output at the end. Whether Windows, another program or the user caused that is not known.
        /// </summary>
        public static readonly LogEvent DefaultOutputChangedMeanwhile = Warning("RTE-012", "role", "output", "original");

        /// <summary>As <see cref="ExitOutputAssigned"/>, but the role had the selected output already, so nothing was requested from Windows.</summary>
        public static readonly LogEvent ExitOutputAlreadyAssigned = Information("RTE-013", "role", "output");

        /// <summary>Number of the selected applications.</summary>
        public static readonly LogEvent ApplicationsConfirmed = Information("APR-001", "selected");

        /// <summary>No values.</summary>
        public static readonly LogEvent ApplicationsCanceled = Information("APR-002");

        /// <summary>Name of the application, codes of its roles with an own output.</summary>
        public static readonly LogEvent ApplicationRecoveryStored = Information("APR-003", "application", "roles");

        /// <summary>Name of the application, code of the role, name of the original output. The target is the default output of Windows.</summary>
        public static readonly LogEvent ApplicationRedirected = Information("APR-004", "application", "role", "original");

        /// <summary>Name of the application, code of the reason.</summary>
        public static readonly LogEvent ApplicationRedirectFailed = Warning("APR-005", "application", "reason");

        /// <summary>Name of the application.</summary>
        public static readonly LogEvent ApplicationRolledBack = Warning("APR-006", "application");

        /// <summary>Name of the application, code of the role, name of the output.</summary>
        public static readonly LogEvent ApplicationRestored = Information("APR-007", "application", "role", "output");

        /// <summary>As <see cref="ApplicationRestored"/>, but only after an interruption or a wait.</summary>
        public static readonly LogEvent ApplicationRestoredLater = Information("APR-008", "application", "role", "output");

        /// <summary>Name of the application, code of the role. The application has neither the temporary nor the original output. Who selected it is not known.</summary>
        public static readonly LogEvent ApplicationOutputKept = Information("APR-009", "application", "role");

        /// <summary>Name of the application, code of the obstacle.</summary>
        public static readonly LogEvent ApplicationWaiting = Warning("APR-010", "application", "reason");

        /// <summary>Name of the application, code of the obstacle.</summary>
        public static readonly LogEvent ApplicationDecisionRequired = Warning("APR-011", "application", "reason");

        /// <summary>Name of the application.</summary>
        public static readonly LogEvent ApplicationAbandoned = Information("APR-012", "application");

        /// <summary>Code of what was read, type and code of the error.</summary>
        public static readonly LogEvent ApplicationsUnreadable = Warning("APR-013");

        /// <summary>No values. The damaged file was kept under another name.</summary>
        public static readonly LogEvent ApplicationRecoveryLost = Error("APR-014");

        /// <summary>No values. The recovery information of applications could not be read or stored.</summary>
        public static readonly LogEvent ApplicationRecoveryFailed = Error("APR-015");

        /// <summary>No values.</summary>
        public static readonly LogEvent ApplicationsChangedTooOften = Warning("APR-016");

        /// <summary>Number of the new applications. Their names are not written, because the user did not select them.</summary>
        public static readonly LogEvent ApplicationsFound = Information("APR-017");

        /// <summary>Type and code of the error.</summary>
        public static readonly LogEvent ApplicationsNotObserved = Warning("APR-018");

        /// <summary>Name of the application, code of the role, type and code of the error.</summary>
        public static readonly LogEvent ApplicationRestoreFailed = Error("APR-019", "application", "role", "error");

        /// <summary>Name of the application, code of the role, name of the original output. The application had it already, so nothing was requested from Windows.</summary>
        public static readonly LogEvent ApplicationAlreadyOriginal = Information("APR-020", "application", "role", "output");

        /// <summary>No values. At the start nothing was left to restore, or nothing had to be changed for it.</summary>
        public static readonly LogEvent NothingToRecover = Information("REC-001");

        /// <summary>
        /// Number of Windows roles that have their original output again, number of applications that were switched back, number of Windows roles that the application
        /// switched back itself. The first number contains the third one. Nothing waits anymore.
        /// </summary>
        public static readonly LogEvent RecoveryCompleted = Information("REC-002", "roles", "applications", "switched");

        /// <summary>Number of Windows roles and number of applications that still wait.</summary>
        public static readonly LogEvent RecoveryIncomplete = Warning("REC-003", "roles", "applications");

        /// <summary>Code of the failure.</summary>
        public static readonly LogEvent RecoveryFailed = Error("REC-004", "reason");

        /// <summary>No values. The next start continues with the stored recovery information.</summary>
        public static readonly LogEvent AudioNotReleased = Error("REC-005");

        /// <summary>Code of the result of the restoration directly after a fatal error.</summary>
        public static readonly LogEvent CrashRestoration = Warning("REC-006", "result");

        /// <summary>
        /// No values. A recovery that was incomplete before has ended, and every assignment of Windows and of applications that belonged to it has its original output again.
        /// A recovery that is complete at once is reported by <see cref="RecoveryCompleted"/> only.
        /// </summary>
        public static readonly LogEvent RecoveryFinished = Information("REC-007");

        /// <summary>
        /// Number of assignments with their original output, number of assignments whose other output was kept, number of assignments that the user gave up. One
        /// assignment is one role of Windows or of one application. Written instead of <see cref="RecoveryFinished"/> when not everything has its original output. At the start it
        /// also replaces <see cref="RecoveryCompleted"/> when a role of Windows was restored and the other one keeps another output.
        /// </summary>
        public static readonly LogEvent RecoveryEnded = Information("REC-008", "restored", "kept", "abandoned");

        /// <summary>No values.</summary>
        public static readonly LogEvent Suspending = Information("PWR-001");

        /// <summary>No values.</summary>
        public static readonly LogEvent Resumed = Information("PWR-002");

        /// <summary>No values.</summary>
        public static readonly LogEvent ResumedByUser = Information("PWR-003");

        /// <summary>Duration of the sleep in seconds.</summary>
        public static readonly LogEvent SleepEnded = Information("PWR-004");

        /// <summary>No values.</summary>
        public static readonly LogEvent SleepDidNotHappen = Information("PWR-005");

        /// <summary>Name of the output.</summary>
        public static readonly LogEvent ResumeQuestion = Information("PWR-006");

        /// <summary>No values.</summary>
        public static readonly LogEvent ResumeConfirmed = Information("PWR-007");

        /// <summary>No values.</summary>
        public static readonly LogEvent ResumeDeclined = Information("PWR-008");

        /// <summary>Win32 error code.</summary>
        public static readonly LogEvent PowerNotificationsUnavailable = Warning("PWR-009");

        /// <summary>Win32 error code.</summary>
        public static readonly LogEvent SessionStateUnavailable = Warning("PWR-010");

        /// <summary>No values.</summary>
        public static readonly LogEvent DiagnosticModeEnabled = Information("DIA-001");

        /// <summary>No values.</summary>
        public static readonly LogEvent DiagnosticModeDisabled = Information("DIA-002");

        /// <summary>Name of the device, sample rate in Hz, channels.</summary>
        public static readonly LogEvent CaptureStarted = Information("DIA-003");

        /// <summary>Number of captured bytes.</summary>
        public static readonly LogEvent CaptureStopped = Information("DIA-004");

        /// <summary>No values.</summary>
        public static readonly LogEvent CaptureStartFailed = Error("DIA-005");

        /// <summary>No values.</summary>
        public static readonly LogEvent CaptureReleaseFailed = Error("DIA-006");

        /// <summary>Number of removed files.</summary>
        public static readonly LogEvent OldLogsRemoved = Information("LOG-001");

        /// <summary>Number of lost entries.</summary>
        public static readonly LogEvent EntriesLost = Warning("LOG-002");

        /// <summary>Identifier of the event, number of entries that were left out.</summary>
        public static readonly LogEvent EntriesRepeated = Information("LOG-003");

        /// <summary>Number of files that could not be removed now.</summary>
        public static readonly LogEvent OldLogsLocked = Warning("LOG-004");

        /// <summary>Code of the operation. The application continues.</summary>
        public static readonly LogEvent OperationFailed = Error("ERR-001");

        /// <summary>No values. A background task failed without an observer. The application continues.</summary>
        public static readonly LogEvent BackgroundTaskFailed = Error("ERR-002");

        /// <summary>Code of the place that reported the exception.</summary>
        public static readonly LogEvent FatalError = new("FTL-001", LogSeverity.Fatal);

        /// <summary>Creates a normal event.</summary>
        /// <param name="id">The identifier.</param>
        /// <param name="fields">The stable names of the values, see <see cref="LogEvent.Fields"/>.</param>
        /// <returns>The event.</returns>
        private static LogEvent Information(string id, params string[] fields) => new(id, LogSeverity.Information) { Fields = fields };

        /// <summary>Creates a warning.</summary>
        /// <param name="id">The identifier.</param>
        /// <param name="fields">The stable names of the values, see <see cref="LogEvent.Fields"/>.</param>
        /// <returns>The event.</returns>
        private static LogEvent Warning(string id, params string[] fields) => new(id, LogSeverity.Warning) { Fields = fields };

        /// <summary>Creates an error.</summary>
        /// <param name="id">The identifier.</param>
        /// <param name="fields">The stable names of the values, see <see cref="LogEvent.Fields"/>.</param>
        /// <returns>The event.</returns>
        private static LogEvent Error(string id, params string[] fields) => new(id, LogSeverity.Error) { Fields = fields };

        /// <summary>Gets the key of the localized explanation of a code.</summary>
        /// <param name="code">The value that an event contains.</param>
        /// <returns>The key in the LogMessages resources. It depends on the names in the source code, so renaming a value needs the same change there.</returns>
        public static string GetTextKey(Enum code)
        {
            ArgumentNullException.ThrowIfNull(code);
            return $"Value.{code.GetType().Name}.{code}";
        }

        /// <summary>
        /// Describes an error by its type and its code only. Used where the message of the system can contain the path or the name of an application.
        /// </summary>
        /// <param name="error">The error.</param>
        /// <returns>For example "COMException 0x80070005".</returns>
        public static string Describe(Exception error)
        {
            ArgumentNullException.ThrowIfNull(error);
            return $"{error.GetType().Name} 0x{error.HResult:X8}";
        }
    }
}
