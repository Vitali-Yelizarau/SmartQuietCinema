namespace SmartQuietCinema.Core.Interfaces
{
    /// <summary>Opens parts of Windows for the user. Every method follows an own click and is never called automatically.</summary>
    public interface IWindowsTools
    {
        /// <summary>Asks Windows to restart. Programs with unsaved work can prevent it, because nothing is ended by force.</summary>
        void Restart();

        /// <summary>Opens the Device Manager, where the user enables a device without this application.</summary>
        void OpenDeviceManager();
    }
}
