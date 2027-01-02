using SmartQuietCinema.Core.Interfaces;
using SmartQuietCinema.Core.VirtualCable;
using SmartQuietCinema.Platform.Windows.Routing;

namespace SmartQuietCinema.Tests;

/// <summary>Checks the protection of the six default roles with a simulated Windows. No device of this computer is read or changed.</summary>
public sealed class VbCableRoleProtectionTests
{
    private static readonly AudioDefaultRole[] All = Enum.GetValues<AudioDefaultRole>();

    /// <summary>All roles that the setup moved to VB-CABLE must return, also the ones for recording and calls, and a choice of the user must stay.</summary>
    [Fact]
    public async Task OnlyMovedRolesReturn()
    {
        var roles = new Roles();
        var protection = new VbCableRoleProtection(roles, TimeProvider.System);
        VbCableRoleRecord record = protection.Record(DateTimeOffset.UnixEpoch);
        foreach (AudioDefaultRole role in All) roles.Current[role] = "cable new";
        roles.Current[AudioDefaultRole.PlaybackCommunications] = "headset";
        VbCableRoleResult result = await protection.RestoreAsync(record);
        Assert.Equal(All.Except([AudioDefaultRole.PlaybackCommunications]), result.Restored);
        Assert.Empty(result.Unrestored);
        Assert.Equal("headset", roles.Current[AudioDefaultRole.PlaybackCommunications]);
        Assert.Equal("microphone", roles.Current[AudioDefaultRole.RecordingConsole]);
    }

    /// <summary>A role that used VB-CABLE before was chosen by somebody and must be kept, also after the endpoint got a new identifier.</summary>
    [Fact]
    public async Task EarlierCableIsKept()
    {
        var roles = new Roles();
        roles.Current[AudioDefaultRole.RecordingConsole] = "cable old";
        var protection = new VbCableRoleProtection(roles, TimeProvider.System);
        VbCableRoleRecord record = protection.Record(DateTimeOffset.UnixEpoch);
        roles.Current[AudioDefaultRole.RecordingConsole] = "cable new";
        Assert.Empty(protection.FindMoved(record));
        Assert.Equal([], (await protection.RestoreAsync(record)).Restored);
        Assert.Equal("cable new", roles.Current[AudioDefaultRole.RecordingConsole]);
    }

    /// <summary>A missing device must not be replaced by another one. The role must be reported and return with a later attempt.</summary>
    [Fact]
    public async Task MissingDeviceIsReported()
    {
        var roles = new Roles();
        var protection = new VbCableRoleProtection(roles, TimeProvider.System);
        VbCableRoleRecord record = protection.Record(DateTimeOffset.UnixEpoch);
        roles.Current[AudioDefaultRole.PlaybackConsole] = "cable";
        roles.Missing.Add("speakers");
        VbCableRoleResult result = await protection.RestoreAsync(record);
        Assert.Empty(result.Restored);
        Assert.Equal([AudioDefaultRole.PlaybackConsole], result.Unrestored);
        Assert.Equal(0, roles.Changes);
        roles.Missing.Clear();
        Assert.Equal([AudioDefaultRole.PlaybackConsole], (await protection.RestoreAsync(record)).Restored);
    }

    /// <summary>A request that fails or has no effect must be reported as not restored and must not prevent the other roles.</summary>
    [Fact]
    public async Task FailedRequestIsReported()
    {
        var roles = new Roles { Broken = AudioDefaultRole.PlaybackConsole };
        var protection = new VbCableRoleProtection(roles, TimeProvider.System);
        VbCableRoleRecord record = protection.Record(DateTimeOffset.UnixEpoch);
        roles.Current[AudioDefaultRole.PlaybackConsole] = roles.Current[AudioDefaultRole.RecordingMultimedia] = "cable";
        VbCableRoleResult result = await protection.RestoreAsync(record);
        Assert.Equal([AudioDefaultRole.RecordingMultimedia], result.Restored);
        Assert.Equal([AudioDefaultRole.PlaybackConsole], result.Unrestored);
    }

    /// <summary>The record must survive a restart in its file, and a damaged one must never lead to a change.</summary>
    [Fact]
    public void RecordSurvivesTheFile()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"SmartQuietCinema.Tests.{Guid.NewGuid():N}");
        try
        {
            var store = new WindowsVbCableRoleStore(folder);
            Assert.Null(store.Read());
            store.Clear();
            VbCableRoleRecord record = new VbCableRoleProtection(new Roles(), TimeProvider.System).Record(DateTimeOffset.UnixEpoch);
            store.Write(record.Serialize());
            VbCableRoleRecord? read = VbCableRoleRecord.Parse(store.Read()!);
            Assert.Equal(record.Endpoints, read!.Endpoints);
            store.Clear();
            Assert.Null(store.Read());
        }
        finally { Directory.Delete(folder, recursive: true); }

        foreach (string damaged in new[] { "", "{", "null", "[]", "{\"Version\":2,\"Endpoints\":{}}", "{\"Version\":1}", "{\"Version\":1,\"Endpoints\":{\"Other\":\"a\"}}" }) Assert.Null(VbCableRoleRecord.Parse(damaged));
    }

    /// <summary>Six roles with speakers and a microphone. Every identifier that begins with "cable" belongs to VB-CABLE.</summary>
    internal sealed class Roles : IAudioDefaultRoles
    {
        public Dictionary<AudioDefaultRole, string?> Current { get; } = All.ToDictionary(role => role, role => (string?)(role < AudioDefaultRole.RecordingConsole ? "speakers" : "microphone"));
        public HashSet<string> Missing { get; } = [];
        public AudioDefaultRole? Broken { get; set; }
        public int Changes { get; private set; }

        /// <inheritdoc />
        public string? Read(AudioDefaultRole role) => Current[role];

        /// <inheritdoc />
        public bool IsActive(string endpointId) => !Missing.Contains(endpointId);

        /// <inheritdoc />
        public bool IsVbCable(string endpointId) => endpointId.StartsWith("cable", StringComparison.Ordinal);

        /// <inheritdoc />
        public void Set(AudioDefaultRole role, string endpointId)
        {
            if (role == Broken) throw new InvalidOperationException();
            Changes++;
            Current[role] = endpointId;
        }
    }
}
