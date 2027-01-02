namespace SmartQuietCinema.Core.Diagnostics
{
    /// <summary>
    /// What the application was doing when something failed. The log writes the name of the value, which is a technical code and not translated. Do not rename a
    /// value: diagnostic scripts can search for it.
    /// </summary>
    public enum LogOperation
    {
        /// <summary>Reading the devices for the list in the main window.</summary>
        DeviceList,

        /// <summary>Reading the default outputs of Windows.</summary>
        DefaultOutputs,

        /// <summary>Looking for the output after a sleep.</summary>
        OutputAfterSleep,

        /// <summary>Reading the devices for the dialog before closing.</summary>
        ExitDialogDevices,

        /// <summary>Reading the devices for the question after a sleep.</summary>
        ResumeDialogDevices,

        /// <summary>Checking whether the confirmed applications are unchanged.</summary>
        ConfirmedApplications,

        /// <summary>Looking at the applications before a question to the user.</summary>
        ApplicationSurvey,

        /// <summary>Confirming the applications again after a sleep.</summary>
        ApplicationConsentAfterSleep,

        /// <summary>A request of the user to process audio.</summary>
        ProcessingRequest,

        /// <summary>Continuing after a sleep within the time limit.</summary>
        ResumeProcessing,

        /// <summary>Opening the sound settings of Windows.</summary>
        SoundSettings,

        /// <summary>Restoring the default outputs before the application closes.</summary>
        RestorationBeforeClosing,

        /// <summary>Checking a restoration for the dialog before closing.</summary>
        RestorationCheck,

        /// <summary>Assigning the output that the user selected for the time after closing.</summary>
        ExitOutput,

        /// <summary>Continuing after the user canceled the request to close.</summary>
        ExitCancellation,

        /// <summary>Handling a power notification of Windows.</summary>
        PowerNotification,

        /// <summary>Ending the observation of audio sessions.</summary>
        SessionRegistration,

        /// <summary>Opening the folder of the log.</summary>
        LogFolder,

        /// <summary>Reading or storing the selected language.</summary>
        InterfaceLanguage,

        /// <summary>Reading or storing the correction intensity.</summary>
        CorrectionIntensity,

        /// <summary>The dialog before closing.</summary>
        ExitDialog,

        /// <summary>The question after a sleep.</summary>
        ResumeDialog,

        /// <summary>The dialogs about applications.</summary>
        ApplicationDialog,

        /// <summary>Reading or observing playback sessions.</summary>
        AudioSessions,

        /// <summary>Reading recording sessions.</summary>
        RecordingSessions,

        /// <summary>Finding the processes of applications.</summary>
        RunningApplications,

        /// <summary>Explaining why VB-CABLE cannot be used.</summary>
        VbCableInspection,

        /// <summary>Changing VB-CABLE for the user.</summary>
        VbCableManagement,

        /// <summary>Keeping the default devices from before a change of VB-CABLE.</summary>
        DefaultDeviceRecord,
    }
}
