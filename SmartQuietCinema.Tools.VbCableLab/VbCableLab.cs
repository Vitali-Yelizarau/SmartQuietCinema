// Compiled by Add-Type inside Windows PowerShell 5.1, so only C# 5 syntax is allowed. No project of the solution compiles this file.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace SqcVbCableLab
{
    /// <summary>One sound device of the Windows device tree, also a removed one.</summary>
    public sealed class DeviceInfo
    {
        public string InstanceId, Service, DriverVersion, Provider, InfName, Description;
        public string[] HardwareIds;
        public bool IsPresent;
        public int? ProblemCode;
        public bool? IsRestartRequired;
    }

    /// <summary>One audio endpoint in any state.</summary>
    public sealed class EndpointInfo
    {
        public string Flow, State, Id, Name, DeviceInstanceId;
        public uint? FormFactor;
    }

    /// <summary>One process of a snapshot.</summary>
    public sealed class ProcessInfo
    {
        public int Id, ParentId;
        public string Name;
    }

    /// <summary>One top-level window of a snapshot.</summary>
    public sealed class WindowInfo
    {
        public long Handle;
        public int ProcessId, Width, Height;
        public string Title, ClassName;
        public bool IsVisible;
    }

    /// <summary>Reads devices, endpoints, processes and windows. No method changes the system.</summary>
    public static class SystemReader
    {
        private const uint Success = 0, NoSuchDevice = 0x0D, BufferTooSmall = 0x1A, NoSuchValue = 0x25;
        private const uint FilterByClass = 0x200, IncludeRemoved = 1;
        private const int NotFound = unchecked((int)0x80070490);
        private const int ListAttempts = 3; // The list can grow between the query of its size and of its content.
        private const string SoundClass = "{4d36e96c-e325-11ce-bfc1-08002be10318}";
        private const string EndpointPrefix = @"SWD\MMDEVAPI\", StoredDevicePrefix = "{1}.";

        /// <summary>Lists all sound devices with their driver, including the records of removed devices.</summary>
        public static DeviceInfo[] ListSoundDevices()
        {
            uint status = Success;
            for (int attempt = 0; attempt < ListAttempts; attempt++)
            {
                uint length;
                CheckConfig(CM_Get_Device_ID_List_SizeW(out length, SoundClass, FilterByClass));
                var buffer = new char[length];
                status = CM_Get_Device_ID_ListW(SoundClass, buffer, length, FilterByClass);
                if (status == BufferTooSmall) continue;
                CheckConfig(status);
                var result = new List<DeviceInfo>();
                foreach (string id in new string(buffer).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    DeviceInfo device = ReadDevice(id);
                    if (device != null) result.Add(device);
                }
                return result.ToArray();
            }
            throw new Win32Exception((int)status);
        }

        /// <summary>Lists the endpoints of both directions in all states. It opens no audio stream.</summary>
        public static EndpointInfo[] ListEndpoints()
        {
            var result = new List<EndpointInfo>();
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            try
            {
                for (int flow = 0; flow < 2; flow++)
                {
                    IMMDeviceCollection devices;
                    Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(flow, 15, out devices));
                    uint count;
                    Marshal.ThrowExceptionForHR(devices.GetCount(out count));
                    for (uint i = 0; i < count; i++)
                    {
                        IMMDevice device;
                        Marshal.ThrowExceptionForHR(devices.Item(i, out device));
                        result.Add(ReadEndpoint(device, flow));
                        Marshal.ReleaseComObject(device);
                    }
                    Marshal.ReleaseComObject(devices);
                }
            }
            finally { Marshal.ReleaseComObject(enumerator); }
            return result.ToArray();
        }

        /// <summary>Returns the ID of a default endpoint, or null when the role has none.</summary>
        /// <param name="flow">0 for playback, 1 for recording.</param>
        /// <param name="role">0 console, 1 multimedia, 2 communications.</param>
        public static string GetDefault(int flow, int role)
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            try
            {
                IMMDevice device;
                int status = enumerator.GetDefaultAudioEndpoint(flow, role, out device);
                if (status == NotFound) return null;
                Marshal.ThrowExceptionForHR(status);
                string id;
                Marshal.ThrowExceptionForHR(device.GetId(out id));
                Marshal.ReleaseComObject(device);
                return id;
            }
            finally { Marshal.ReleaseComObject(enumerator); }
        }

        /// <summary>
        /// Asks the audio engine whether a shared stream with its own format could be opened on a playback endpoint. The stream is never started and is released at once,
        /// so nothing is played. It answers whether the driver works before a restart, which the state of the endpoint alone does not prove.
        /// </summary>
        /// <param name="id">The endpoint ID.</param>
        /// <returns>"OK" or the failed step with its code.</returns>
        public static string TryOpenPlayback(string id)
        {
            const long BufferDuration = 1000000; // 100 ms in units of 100 ns.
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            IMMDevice device = null;
            object service = null;
            IntPtr format = IntPtr.Zero;
            try
            {
                int status = enumerator.GetDevice(id, out device);
                if (status < 0) return string.Format("GetDevice 0x{0:X8}", status);
                Guid client = typeof(IAudioClient).GUID;
                status = device.Activate(ref client, 1, IntPtr.Zero, out service);
                if (status < 0) return string.Format("Activate 0x{0:X8}", status);
                status = ((IAudioClient)service).GetMixFormat(out format);
                if (status < 0) return string.Format("GetMixFormat 0x{0:X8}", status);
                status = ((IAudioClient)service).Initialize(0, 0, BufferDuration, 0, format, IntPtr.Zero);
                return status < 0 ? string.Format("Initialize 0x{0:X8}", status) : "OK";
            }
            finally
            {
                if (format != IntPtr.Zero) Marshal.FreeCoTaskMem(format);
                if (service != null) Marshal.ReleaseComObject(service);
                if (device != null) Marshal.ReleaseComObject(device);
                Marshal.ReleaseComObject(enumerator);
            }
        }

        /// <summary>Returns the kernel code integrity options: 0x1 enforcement, 0x2 test signing, 0x400 memory integrity.</summary>
        public static uint GetCodeIntegrityOptions()
        {
            var info = new CodeIntegrityInformation { Length = 8 };
            int size, status = NtQuerySystemInformation(103, ref info, 8, out size); // 103 is SystemCodeIntegrityInformation.
            if (status != 0) throw new InvalidOperationException(string.Format("NtQuerySystemInformation returned 0x{0:X8}.", status));
            return info.Options;
        }

        /// <summary>Lists all processes with their parents. It needs no access to them, so elevated processes are included.</summary>
        public static ProcessInfo[] ListProcesses()
        {
            IntPtr snapshot = CreateToolhelp32Snapshot(2, 0); // TH32CS_SNAPPROCESS.
            if (snapshot == new IntPtr(-1)) throw new Win32Exception();
            try
            {
                var result = new List<ProcessInfo>();
                var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf(typeof(ProcessEntry)) };
                for (bool found = Process32FirstW(snapshot, ref entry); found; found = Process32NextW(snapshot, ref entry))
                    result.Add(new ProcessInfo { Id = (int)entry.ProcessId, ParentId = (int)entry.ParentProcessId, Name = entry.FileName });
                return result.ToArray();
            }
            finally { CloseHandle(snapshot); }
        }

        /// <summary>
        /// Lists the top-level windows of the current desktop. The UAC dialog is on the secure desktop and never appears here. The text inside a window of an elevated
        /// process cannot be read either, only its title.
        /// </summary>
        public static WindowInfo[] ListWindows()
        {
            var result = new List<WindowInfo>();
            EnumWindows(delegate(IntPtr window, IntPtr unused)
            {
                uint process;
                Rectangle bounds;
                int cloaked;
                GetWindowThreadProcessId(window, out process);
                GetWindowRect(window, out bounds);
                // Windows keeps hidden application windows "visible", but cloaked (attribute 14).
                if (DwmGetWindowAttribute(window, 14, out cloaked, sizeof(int)) != 0) cloaked = 0;
                var title = new StringBuilder(256);
                var name = new StringBuilder(256);
                GetWindowTextW(window, title, title.Capacity);
                GetClassNameW(window, name, name.Capacity);
                int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
                result.Add(new WindowInfo { Handle = window.ToInt64(), ProcessId = (int)process, Width = width, Height = height, Title = title.ToString(), ClassName = name.ToString(), IsVisible = IsWindowVisible(window) && cloaked == 0 && width > 0 && height > 0 });
                return true;
            }, IntPtr.Zero);
            return result.ToArray();
        }

        /// <summary>Reads one device, or returns null when it disappeared.</summary>
        private static DeviceInfo ReadDevice(string id)
        {
            uint node, status = CM_Locate_DevNodeW(out node, id, IncludeRemoved);
            if (status == NoSuchDevice) return null;
            CheckConfig(status);
            byte[] problem = ReadProperty(node, "4340a6c5-93fa-4706-972c-7b648008a5a7", 3), present = ReadProperty(node, "540b947e-8b40-45bc-a8a2-6a0b894cbda2", 5), restart = ReadProperty(node, "540b947e-8b40-45bc-a8a2-6a0b894cbda2", 16);
            string ids = ReadText(node, "a45c254e-df1c-4efd-8020-67d146a850e0", 3);
            return new DeviceInfo
            {
                InstanceId = id,
                HardwareIds = ids == null ? new string[0] : ids.Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries),
                Description = ReadText(node, "a45c254e-df1c-4efd-8020-67d146a850e0", 2),
                Service = ReadText(node, "a45c254e-df1c-4efd-8020-67d146a850e0", 6),
                DriverVersion = ReadText(node, "a8b865dd-2e3d-4094-ad97-e593a70c75d6", 3),
                InfName = ReadText(node, "a8b865dd-2e3d-4094-ad97-e593a70c75d6", 5),
                Provider = ReadText(node, "a8b865dd-2e3d-4094-ad97-e593a70c75d6", 9),
                IsPresent = present != null && present[0] != 0,
                ProblemCode = problem == null ? (int?)null : BitConverter.ToInt32(problem, 0),
                IsRestartRequired = restart == null ? (bool?)null : restart[0] != 0,
            };
        }

        /// <summary>Reads the identifying properties of an endpoint and the device that it belongs to.</summary>
        private static EndpointInfo ReadEndpoint(IMMDevice device, int flow)
        {
            var info = new EndpointInfo { Flow = flow == 0 ? "Playback" : "Recording" };
            uint state, node;
            Marshal.ThrowExceptionForHR(device.GetId(out info.Id));
            Marshal.ThrowExceptionForHR(device.GetState(out state));
            info.State = state == 1 ? "Active" : state == 2 ? "Disabled" : state == 4 ? "NotPresent" : state == 8 ? "Unplugged" : state.ToString();
            IPropertyStore store;
            Marshal.ThrowExceptionForHR(device.OpenPropertyStore(0, out store));
            info.Name = ReadStored(store, "a45c254e-df1c-4efd-8020-67d146a850e0", 14) as string;
            info.FormFactor = ReadStored(store, "1da5d803-d492-4edd-8c23-e0c0ffee7f0e", 0) as uint?;
            if (CM_Locate_DevNodeW(out node, EndpointPrefix + info.Id, 0) == Success) info.DeviceInstanceId = ReadText(node, "4340a6c5-93fa-4706-972c-7b648008a5a7", 8);
            if (info.DeviceInstanceId == null)
            {
                // An undocumented property names the device of a disabled or removed endpoint, which has no software device.
                string stored = ReadStored(store, "b3f8fa53-0004-438e-9003-51a46e139bfc", 2) as string;
                if (stored != null && stored.StartsWith(StoredDevicePrefix, StringComparison.Ordinal)) info.DeviceInstanceId = stored.Substring(StoredDevicePrefix.Length);
            }
            Marshal.ReleaseComObject(store);
            return info;
        }

        /// <summary>Reads a text property of a device.</summary>
        private static string ReadText(uint node, string format, uint id)
        {
            byte[] value = ReadProperty(node, format, id);
            return value == null ? null : Encoding.Unicode.GetString(value).TrimEnd('\0');
        }

        /// <summary>Reads a property of a device, or null when it does not exist.</summary>
        private static byte[] ReadProperty(uint node, string format, uint id)
        {
            var key = new PropertyKey { Format = new Guid(format), Id = id };
            uint type, size = 0, status = CM_Get_DevNode_PropertyW(node, ref key, out type, null, ref size, 0);
            if (status == NoSuchValue || size == 0) return null;
            if (status != BufferTooSmall) CheckConfig(status);
            var buffer = new byte[size];
            CheckConfig(CM_Get_DevNode_PropertyW(node, ref key, out type, buffer, ref size, 0));
            return buffer;
        }

        /// <summary>Reads a text or a number of an endpoint. Other types and missing values return null.</summary>
        private static object ReadStored(IPropertyStore store, string format, uint id)
        {
            const ushort TypeNumber = 19, TypeText = 31;
            var key = new PropertyKey { Format = new Guid(format), Id = id };
            PropVariant value;
            Marshal.ThrowExceptionForHR(store.GetValue(ref key, out value));
            try { return value.Type == TypeNumber ? (object)value.Number : value.Type == TypeText ? Marshal.PtrToStringUni(value.Pointer) : null; }
            finally { PropVariantClear(ref value); }
        }

        /// <summary>Turns an error of the Configuration Manager into an exception.</summary>
        private static void CheckConfig(uint status) { if (status != Success) throw new Win32Exception((int)status, string.Format("Configuration Manager error 0x{0:X}", status)); }

        private delegate bool WindowCallback(IntPtr window, IntPtr parameter);

        [StructLayout(LayoutKind.Sequential)] private struct Rectangle { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct CodeIntegrityInformation { public uint Length, Options; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry
        {
            public uint Size, Usage, ProcessId;
            public IntPtr HeapId;
            public uint ModuleId, Threads, ParentProcessId;
            public int Priority;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string FileName;
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern uint CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern uint CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint length, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
        [DllImport("cfgmgr32.dll", ExactSpelling = true)] private static extern uint CM_Get_DevNode_PropertyW(uint node, ref PropertyKey key, out uint type, [Out] byte[] buffer, ref uint size, uint flags);
        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);
        [DllImport("ntdll.dll")] private static extern int NtQuerySystemInformation(int type, ref CodeIntegrityInformation information, int length, out int returned);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint process);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rectangle bounds);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int GetWindowTextW(IntPtr window, StringBuilder text, int length);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int GetClassNameW(IntPtr window, StringBuilder text, int length);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
    }

    /// <summary>Reads key times and the certificates inside crypt32.dll. It has no function that writes.</summary>
    public static class RootReader
    {
        private const uint AsDataFile = 0x22; // LOAD_LIBRARY_AS_DATAFILE | LOAD_LIBRARY_AS_IMAGE_RESOURCE, so no code of the file runs.
        private const int StoreHeader = 8, ElementHeader = 12, CertificateElement = 32; // Serialized certificate store: version and "CERT", then elements with type, encoding and length.

        /// <summary>Returns when Windows last changed a registry key.</summary>
        public static DateTime GetLastWrite(RegistryKey key)
        {
            long time;
            int error = RegQueryInfoKey(key.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out time);
            if (error != 0) throw new Win32Exception(error);
            return DateTime.FromFileTime(time);
        }

        /// <summary>Returns the SHA-1 thumbprints of the root certificates inside crypt32.dll.</summary>
        public static HashSet<string> ListEmbedded()
        {
            IntPtr module = LoadLibraryEx(Environment.SystemDirectory + "\\crypt32.dll", IntPtr.Zero, AsDataFile);
            if (module == IntPtr.Zero) throw new Win32Exception();
            try
            {
                IntPtr name = IntPtr.Zero;
                EnumResourceNames(module, "AUTHROOTS", delegate(IntPtr m, IntPtr t, IntPtr n, IntPtr p) { name = n; return false; }, IntPtr.Zero);
                IntPtr resource = name == IntPtr.Zero ? IntPtr.Zero : FindResource(module, name, "AUTHROOTS");
                if (resource == IntPtr.Zero) throw new InvalidOperationException("crypt32.dll has no list of roots.");
                var data = new byte[SizeofResource(module, resource)];
                Marshal.Copy(LockResource(LoadResource(module, resource)), data, 0, data.Length);
                var thumbprints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (SHA1 sha = SHA1.Create())
                    for (int i = StoreHeader; i + ElementHeader <= data.Length;)
                    {
                        int type = BitConverter.ToInt32(data, i), length = BitConverter.ToInt32(data, i + 8);
                        i += ElementHeader;
                        if (type == 0) break;
                        if (type == CertificateElement) thumbprints.Add(BitConverter.ToString(sha.ComputeHash(data, i, length)).Replace("-", ""));
                        i += length;
                    }
                return thumbprints;
            }
            finally { FreeLibrary(module); }
        }

        private delegate bool NameCallback(IntPtr module, IntPtr type, IntPtr name, IntPtr parameter);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern int RegQueryInfoKey(SafeRegistryHandle key, IntPtr a, IntPtr b, IntPtr c, IntPtr d, IntPtr e, IntPtr f, IntPtr g, IntPtr h, IntPtr i, IntPtr j, out long lastWrite);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll")] private static extern bool FreeLibrary(IntPtr module);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumResourceNames(IntPtr module, string type, NameCallback callback, IntPtr parameter);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindResource(IntPtr module, IntPtr name, string type);
        [DllImport("kernel32.dll")] private static extern IntPtr LoadResource(IntPtr module, IntPtr resource);
        [DllImport("kernel32.dll")] private static extern IntPtr LockResource(IntPtr data);
        [DllImport("kernel32.dll")] private static extern int SizeofResource(IntPtr module, IntPtr resource);
    }

    /// <summary>
    /// Starts one program on its own thread and waits for it there. The start blocks until the UAC dialog is answered, and the caller has to observe Windows in the
    /// meantime. The class has no function that ends the program.
    /// </summary>
    public sealed class ProgramRun
    {
        private readonly object _lock = new object();
        private string _state = "Starting", _exitCodeError;
        private int? _errorCode, _processId, _exitCode;
        private DateTime? _startedAt, _exitedAt;

        private ProgramRun() { }

        /// <summary>Gets Starting, Running, Exited, NotStarted, or Unknown when Windows did not tell whether a process exists.</summary>
        public string State { get { lock (_lock) return _state; } }
        /// <summary>Gets the Windows error of a failed start. 1223 means that the UAC dialog was declined.</summary>
        public int? ErrorCode { get { lock (_lock) return _errorCode; } }
        /// <summary>Gets the process ID.</summary>
        public int? ProcessId { get { lock (_lock) return _processId; } }
        /// <summary>Gets the exit code, or null when Windows did not give it.</summary>
        public int? ExitCode { get { lock (_lock) return _exitCode; } }
        /// <summary>Gets the type of the error of the start or of the observation.</summary>
        public string ExitCodeError { get { lock (_lock) return _exitCodeError; } }
        /// <summary>Gets when the process was created, after the UAC dialog.</summary>
        public DateTime? StartedAt { get { lock (_lock) return _startedAt; } }
        /// <summary>Gets when the end of the process was noticed.</summary>
        public DateTime? ExitedAt { get { lock (_lock) return _exitedAt; } }

        /// <summary>Starts the program.</summary>
        /// <param name="path">The full path.</param>
        /// <param name="arguments">The arguments.</param>
        /// <param name="directory">The working directory.</param>
        /// <param name="verb">"runas" for the normal UAC dialog, or an empty text in the tests.</param>
        public static ProgramRun Start(string path, string arguments, string directory, string verb)
        {
            var run = new ProgramRun();
            var information = new ProcessStartInfo(path, arguments) { WorkingDirectory = directory, UseShellExecute = true, Verb = verb };
            var thread = new Thread(delegate() { run.Execute(information); }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA); // Required by the shell functions.
            thread.Start();
            return run;
        }

        /// <summary>Starts the program and waits for its end without a limit. The caller limits only its own observation.</summary>
        private void Execute(ProcessStartInfo information)
        {
            try
            {
                using (Process process = Process.Start(information))
                {
                    // The shell can start a program without giving its process. This is neither a start that can be observed nor a failed one.
                    if (process == null) { lock (_lock) { _exitCodeError = "NoProcess"; _state = "Unknown"; } return; }
                    lock (_lock) { _processId = process.Id; _startedAt = DateTime.Now; _state = "Running"; }
                    process.WaitForExit();
                    int? code = null;
                    string error = null;
                    try { code = process.ExitCode; }
                    catch (Exception exception) { error = exception.GetType().Name; }
                    lock (_lock) { _exitCode = code; _exitCodeError = error; _exitedAt = DateTime.Now; _state = "Exited"; }
                }
            }
            catch (Exception exception)
            {
                var native = exception as Win32Exception;
                lock (_lock)
                {
                    if (_processId == null) _errorCode = native == null ? exception.HResult : native.NativeErrorCode;
                    // After the start only the observation failed. The program can still run, so its end stays unknown.
                    _exitCodeError = exception.GetType().Name;
                    _state = _processId != null ? "Running" : native == null ? "Unknown" : "NotStarted";
                }
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)] internal struct PropertyKey { public Guid Format; public uint Id; }

    /// <summary>The 64-bit PROPVARIANT layout with the members used here.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public uint Number;
        [FieldOffset(8)] public IntPtr Pointer;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumerator { }

    // COM calls methods by position. The documented order must not change.
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid id, uint context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint flags, long bufferDuration, long periodicity, IntPtr format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
    }
}
