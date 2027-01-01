using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SmartQuietCinema.Core.Models;
using Windows.ApplicationModel;

namespace SmartQuietCinema.Platform.Windows.Applications
{
    /// <summary>Opens processes with the least right that identifies them. It works without administrator rights, also for most elevated programs.</summary>
    internal sealed class WindowsProcesses : IWindowsProcesses
    {
        private const int QueryLimitedInformation = 0x1000; // PROCESS_QUERY_LIMITED_INFORMATION
        private const int Success = 0, InsufficientBuffer = 122, NoPackage = 15700, NoApplication = 15703; // ERROR_* and APPMODEL_ERROR_* values
        private const int MaximumPathLength = 32767; // The limit of Windows for extended paths.

        /// <inheritdoc />
        public IReadOnlyList<uint> FindIds()
        {
            Process[] processes = Process.GetProcesses();
            try { return [.. processes.Select(process => (uint)process.Id)]; }
            finally { foreach (Process process in processes) process.Dispose(); }
        }

        /// <inheritdoc />
        public IWindowsProcess? TryOpen(uint processId)
        {
            SafeProcessHandle handle = OpenProcess(QueryLimitedInformation, false, processId);
            if (!handle.IsInvalid && Identify(handle) is ApplicationIdentity identity) return new OpenedProcess(handle, processId, identity);
            handle.Dispose();
            return null;
        }

        /// <summary>
        /// Finds the identity under which Windows stores the output: the application user model ID of a packaged application, otherwise the path of the executable.
        /// </summary>
        /// <param name="handle">The open process.</param>
        /// <returns>The identity, or null when it is not clear. That includes a process of a package that belongs to none of its applications.</returns>
        private static ApplicationIdentity? Identify(SafeProcessHandle handle)
        {
            int length = 0;
            switch (GetApplicationUserModelId(handle, ref length, null))
            {
                case InsufficientBuffer:
                    var id = new char[length];
                    return GetApplicationUserModelId(handle, ref length, id) == Success && length > 1 ? new(ApplicationKind.Packaged, new(id, 0, length - 1)) : null;
                case NoApplication:
                    length = 0;
                    if (GetPackageFamilyName(handle, ref length, null) != NoPackage) return null;
                    var path = new char[MaximumPathLength];
                    length = path.Length;
                    return QueryFullProcessImageName(handle, 0, path, ref length) && length > 0 ? new(ApplicationKind.Desktop, new(path, 0, length)) : null;
                default:
                    return null;
            }
        }

        /// <summary>A process that is kept open.</summary>
        /// <param name="handle">The handle. This object disposes it.</param>
        /// <param name="id">The process ID.</param>
        /// <param name="identity">The identity, read through the handle.</param>
        private sealed class OpenedProcess(SafeProcessHandle handle, uint id, ApplicationIdentity identity) : IWindowsProcess
        {
            private const int StillActive = 259; // STILL_ACTIVE

            /// <inheritdoc />
            public uint Id => id;

            /// <inheritdoc />
            public ApplicationIdentity Identity => identity;

            /// <inheritdoc />
            /// <remarks>
            /// A program that ends with the exit code 259 looks like a running one. That has no consequence except for the reason that is shown: Windows refuses
            /// every request for it anyway.
            /// </remarks>
            public bool HasExited => !GetExitCodeProcess(handle, out int code) || code != StillActive;

            /// <inheritdoc />
            public string ReadDisplayName()
            {
                try
                {
                    string? name = identity.Kind == ApplicationKind.Packaged ? AppInfo.GetFromAppUserModelId(identity.Key).DisplayInfo.DisplayName : FileVersionInfo.GetVersionInfo(identity.Key).FileDescription;
                    if (!string.IsNullOrWhiteSpace(name)) return name.Trim();
                }
                catch (Exception) { } // Without a name of its own, the application is shown with the name of its file or package.
                return identity.Kind == ApplicationKind.Packaged ? identity.Key.Split('_', '!')[0] : Path.GetFileNameWithoutExtension(identity.Key);
            }

            /// <inheritdoc />
            public ApplicationEvidence ReadEvidence() => identity.Kind == ApplicationKind.Packaged ? new(null) : ProgramFileEvidence.Read(identity.Key);

            /// <summary>Releases the process ID.</summary>
            public void Dispose() => handle.Dispose();
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeProcessHandle OpenProcess(int access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetExitCodeProcess(SafeProcessHandle process, out int exitCode);

        [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryFullProcessImageName(SafeProcessHandle process, int flags, [Out] char[] path, ref int length);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetApplicationUserModelId(SafeProcessHandle process, ref int length, [Out] char[]? id);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetPackageFamilyName(SafeProcessHandle process, ref int length, [Out] char[]? name);
    }
}
