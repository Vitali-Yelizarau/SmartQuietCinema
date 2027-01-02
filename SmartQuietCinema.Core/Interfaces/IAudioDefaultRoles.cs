using SmartQuietCinema.Core.VirtualCable;

namespace SmartQuietCinema.Core.Interfaces
{
    /// <summary>Reads and returns all six default roles around an operation of the driver. The routing of the processing uses <see cref="IDefaultRenderEndpoints"/> instead.</summary>
    public interface IAudioDefaultRoles
    {
        /// <summary>Reads the device of a role.</summary>
        /// <param name="role">The role.</param>
        /// <returns>The opaque endpoint ID, or null without a device.</returns>
        string? Read(AudioDefaultRole role);

        /// <summary>Checks whether an endpoint can be a default device now.</summary>
        /// <param name="endpointId">The endpoint ID.</param>
        /// <returns>Whether it is active.</returns>
        bool IsActive(string endpointId);

        /// <summary>Checks whether an endpoint belongs to the standard VB-CABLE, by its hardware ID.</summary>
        /// <param name="endpointId">The endpoint ID.</param>
        /// <returns>Whether it belongs to it.</returns>
        bool IsVbCable(string endpointId);

        /// <summary>Asks Windows to assign a role. The caller has to confirm the change.</summary>
        /// <param name="role">The role.</param>
        /// <param name="endpointId">The ID of an active endpoint of the same direction.</param>
        void Set(AudioDefaultRole role, string endpointId);
    }

    /// <summary>Keeps the record of the default devices until the restart after an installation was examined.</summary>
    public interface IVbCableRoleStore
    {
        /// <summary>Reads the record.</summary>
        /// <returns>The text, or null.</returns>
        string? Read();

        /// <summary>Replaces the record.</summary>
        /// <param name="content">The text.</param>
        void Write(string content);

        /// <summary>Removes the record.</summary>
        void Clear();
    }
}
