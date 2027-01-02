using System.Runtime.InteropServices;

namespace SmartQuietCinema.Core.VirtualCable
{
    /// <summary>One installed instance of the standard VB-CABLE device, recognized by its exact hardware ID.</summary>
    /// <param name="IsPresent">Whether the device exists now. A record of a removed device stays in Windows and is not present.</param>
    /// <param name="ProblemCode">The problem code of the Windows Device Manager, 0 for none, or null when it could not be read.</param>
    /// <param name="DriverVersion">The version of the installed driver, or null when it is unknown.</param>
    /// <param name="Provider">The provider of the installed driver, or null when it is unknown.</param>
    /// <param name="IsRestartRequired">Whether Windows reports for this device that it needs a restart, or null when it reports nothing.</param>
    public sealed record VbCableDevice(bool IsPresent, int? ProblemCode, Version? DriverVersion, string? Provider, bool? IsRestartRequired);

    /// <summary>The role of an endpoint of VB-CABLE. It never depends on a display name, because names are localized and can be changed by the user.</summary>
    public enum VbCableEndpointKind
    {
        /// <summary>The playback endpoint with the speaker form factor, CABLE Input. Processing captures this one.</summary>
        Playback,

        /// <summary>A further playback endpoint without the speaker form factor, CABLE In 16ch. Older drivers do not have it.</summary>
        LinePlayback,

        /// <summary>The recording endpoint, CABLE Output.</summary>
        Recording,
    }

    /// <summary>The state of an endpoint as Windows reports it.</summary>
    public enum VbCableEndpointState
    {
        /// <summary>Applications can use the endpoint.</summary>
        Active,

        /// <summary>The user or a program disabled the endpoint in the Windows sound settings.</summary>
        Disabled,

        /// <summary>The endpoint exists, but Windows reports that nothing is connected to it.</summary>
        Unplugged,

        /// <summary>Only the record of an earlier endpoint exists.</summary>
        NotPresent,
    }

    /// <summary>One endpoint that belongs to the standard VB-CABLE.</summary>
    /// <param name="Kind">The role of the endpoint.</param>
    /// <param name="State">The state of the endpoint.</param>
    public sealed record VbCableEndpoint(VbCableEndpointKind Kind, VbCableEndpointState State);

    /// <summary>A driver package for the standard VB-CABLE that Windows keeps, independent of a device.</summary>
    /// <param name="Version">The driver version of the package, or null when it is unknown.</param>
    public sealed record VbCablePackage(Version? Version);

    /// <summary>The independent parts of an inspection. One can fail while the others supply results.</summary>
    public enum VbCableInspectionPart
    {
        /// <summary>The devices of the Windows device tree.</summary>
        Devices,

        /// <summary>The audio endpoints.</summary>
        Endpoints,

        /// <summary>The driver packages that Windows keeps.</summary>
        Packages,

        /// <summary>The state of the Windows audio services.</summary>
        AudioServices,

        /// <summary>The general marks of a pending restart.</summary>
        SystemRestart,
    }

    /// <summary>A part that could not be inspected.</summary>
    /// <param name="Part">The part.</param>
    /// <param name="IsAccessDenied">Whether Windows refused the access. Any other reason is false.</param>
    /// <param name="Detail">The native operation and its status. It must not contain a device ID, a path or a name.</param>
    public sealed record VbCableInspectionFailure(VbCableInspectionPart Part, bool IsAccessDenied, string Detail);

    /// <summary>
    /// What an inspection found, without a conclusion. Every list contains only the standard VB-CABLE. Other products are only counted, so a report cannot reveal
    /// which devices and programs a computer has.
    /// </summary>
    public sealed record VbCableInventory
    {
        /// <summary>Gets the devices, including records of removed ones.</summary>
        public IReadOnlyList<VbCableDevice> Devices { get; init; } = [];

        /// <summary>Gets the endpoints that belong to a present device. Endpoints of removed devices are counted in <see cref="StaleEndpointCount"/>.</summary>
        public IReadOnlyList<VbCableEndpoint> Endpoints { get; init; } = [];

        /// <summary>Gets the driver packages.</summary>
        public IReadOnlyList<VbCablePackage> Packages { get; init; } = [];

        /// <summary>Gets the number of records of earlier endpoints and of endpoints whose device is not present.</summary>
        public int StaleEndpointCount { get; init; }

        /// <summary>Gets the number of present devices of other VB-Audio products. They never stand for the standard VB-CABLE.</summary>
        public int OtherProductCount { get; init; }

        /// <summary>Gets the number of existing endpoints without any information about their device. One of them could belong to VB-CABLE.</summary>
        public int UnattributedEndpointCount { get; init; }

        /// <summary>Gets whether the Windows audio services run, or null when this is unknown.</summary>
        public bool? AreAudioServicesRunning { get; init; }

        /// <summary>Gets whether Windows waits for a restart for any reason, or null when this is unknown. It never proves that VB-CABLE needs one.</summary>
        public bool? IsSystemRestartPending { get; init; }

        /// <summary>Gets the processor architecture of Windows.</summary>
        public Architecture Architecture { get; init; } = Architecture.X64;

        /// <summary>Gets whether a device or an endpoint disappeared while it was inspected, so the result can mix two states.</summary>
        public bool HasChangedDuringInspection { get; init; }

        /// <summary>Gets the parts that could not be inspected. An empty list of such a part means nothing.</summary>
        public IReadOnlyList<VbCableInspectionFailure> Failures { get; init; } = [];
    }
}
