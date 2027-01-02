namespace SmartQuietCinema.Core.VirtualCable
{
    /// <summary>
    /// Enables everything that processing requires for one click: first the device, then CABLE Input if it is still disabled. Every step decides again with its own fresh diagnosis.
    /// </summary>
    /// <remarks>Each step is executed at most once. CABLE Output and CABLE In 16ch are never enabled, and nothing is installed when a step fails.</remarks>
    /// <param name="device">Enables the device.</param>
    /// <param name="input">Enables CABLE Input.</param>
    public sealed class VbCableActivationSequence(VbCableDeviceActivation device, VbCableDeviceActivation input)
    {
        /// <summary>Runs the necessary steps.</summary>
        /// <param name="consent">The click of the user, or null.</param>
        /// <param name="readConditions">Reads the present situation directly before every call.</param>
        /// <param name="cancellationToken">Cancels the sequence.</param>
        /// <returns>The result of the step that decides: the second one if it was necessary, otherwise the first one.</returns>
        public async Task<VbCableActivationResult> EnableAsync(VbCableConsent? consent, Func<VbCableConditions> readConditions, CancellationToken cancellationToken = default)
        {
            VbCableActivationResult first = await device.EnableAsync(consent, readConditions, cancellationToken).ConfigureAwait(false);
            // The device can have been enabled before, and then only CABLE Input is missing. The second step finds this out itself.
            if (first.Status is not (VbCableActivationStatus.InputDisabled or VbCableActivationStatus.AlreadyEnabled)) return first;
            VbCableActivationResult second = await input.EnableAsync(consent, readConditions, cancellationToken).ConfigureAwait(false);
            return first.Status == VbCableActivationStatus.AlreadyEnabled || second.Status != VbCableActivationStatus.AlreadyEnabled ? second : first;
        }
    }
}
