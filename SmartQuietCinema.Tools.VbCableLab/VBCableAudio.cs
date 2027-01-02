// Compiled by Add-Type inside Windows PowerShell 5.1, so only C# 5 syntax is allowed.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace SqcVBCable
{
    /// <summary>One audio endpoint with the properties that can identify it without its localized name.</summary>
    public sealed class EndpointInfo
    {
        public string Flow, Id, State, FriendlyName, JackSubType, NeverSetAsDefault, DeviceFormat;
        public uint? FormFactor;
        public MixFormat Mix;
        public string MixError;
    }

    /// <summary>A shared mix format exactly as IAudioClient::GetMixFormat returned it.</summary>
    public sealed class MixFormat
    {
        public int Tag, SampleRate, Channels, Bits, ValidBits, BlockAlign;
        public string SubFormat;
        public uint ChannelMask;

        /// <summary>Checks the unconverted format that the SmartQuietCinema route requires.</summary>
        public bool IsRouteFormat
        {
            get
            {
                bool isFloat = SubFormat == "00000003-0000-0010-8000-00aa00389b71";
                return SampleRate == 48000 && Channels == 2 && Bits == 32 && ValidBits == 32 && BlockAlign == 8 && ChannelMask == 3 && isFloat;
            }
        }

        /// <summary>Formats all fields for the log.</summary>
        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, "{0} Hz, {1} ch, {2}/{3} bit, block {4}, mask 0x{5:X}, tag 0x{6:X}, subformat {7}", SampleRate, Channels, Bits, ValidBits, BlockAlign, ChannelMask, Tag, SubFormat);
        }

        /// <summary>Reads WAVEFORMATEX or WAVEFORMATEXTENSIBLE. A plain stereo format has the defined front left and right order.</summary>
        internal static MixFormat Read(IntPtr p)
        {
            var f = new MixFormat { Tag = (ushort)Marshal.ReadInt16(p), Channels = Marshal.ReadInt16(p, 2), SampleRate = Marshal.ReadInt32(p, 4), BlockAlign = Marshal.ReadInt16(p, 12), Bits = Marshal.ReadInt16(p, 14) };
            f.ValidBits = f.Bits;
            if (f.Tag == 0xFFFE && Marshal.ReadInt16(p, 16) >= 22)
            {
                f.ValidBits = Marshal.ReadInt16(p, 18);
                f.ChannelMask = (uint)Marshal.ReadInt32(p, 20);
                f.SubFormat = ((Guid)Marshal.PtrToStructure(new IntPtr(p.ToInt64() + 24), typeof(Guid))).ToString();
            }
            else
            {
                f.ChannelMask = f.Channels == 2 ? 3u : 0u;
                f.SubFormat = string.Format("{0:x8}-0000-0010-8000-00aa00389b71", f.Tag);
            }
            return f;
        }
    }

    /// <summary>The endpoint volume as Windows reports it.</summary>
    public sealed class VolumeState
    {
        public float Scalar, Decibels, MinimumDb, MaximumDb;
        public bool Muted;
        public uint HardwareSupport;
    }

    /// <summary>Reads Core Audio endpoints. Only <see cref="SetVolume"/> changes anything, and nothing here opens an audio stream.</summary>
    public static class AudioApi
    {
        private const uint InProcess = 1;
        private const int NotFound = unchecked((int)0x80070490);
        private static readonly Guid AudioEndpointKey = new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e");

        /// <summary>Lists endpoints of both directions.</summary>
        /// <param name="stateMask">DEVICE_STATE bits: 1 for active endpoints, 15 for all of them.</param>
        /// <param name="renderMix">Whether to query GetMixFormat for active playback endpoints.</param>
        /// <param name="captureMix">Whether to query GetMixFormat for active recording endpoints. This activates an audio client on them without a stream.</param>
        public static EndpointInfo[] List(uint stateMask, bool renderMix, bool captureMix)
        {
            var result = new List<EndpointInfo>();
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            try
            {
                for (int flow = 0; flow < 2; flow++)
                {
                    IMMDeviceCollection devices;
                    Check(enumerator.EnumAudioEndpoints(flow, stateMask, out devices));
                    uint count;
                    Check(devices.GetCount(out count));
                    for (uint i = 0; i < count; i++)
                    {
                        IMMDevice device;
                        Check(devices.Item(i, out device));
                        result.Add(Describe(device, flow, flow == 0 ? renderMix : captureMix));
                        Marshal.ReleaseComObject(device);
                    }
                    Marshal.ReleaseComObject(devices);
                }
            }
            finally { Marshal.ReleaseComObject(enumerator); }
            return result.ToArray();
        }

        /// <summary>Returns the default endpoint ID, or null when the role has none.</summary>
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
                Check(status);
                string id;
                Check(device.GetId(out id));
                Marshal.ReleaseComObject(device);
                return id;
            }
            finally { Marshal.ReleaseComObject(enumerator); }
        }

        /// <summary>Reads the endpoint volume without changing it.</summary>
        public static VolumeState GetVolume(string id)
        {
            return UseVolume(id, delegate(IAudioEndpointVolume volume)
            {
                var state = new VolumeState();
                float step;
                Check(volume.GetMasterVolumeLevelScalar(out state.Scalar));
                Check(volume.GetMasterVolumeLevel(out state.Decibels));
                Check(volume.GetMute(out state.Muted));
                Check(volume.QueryHardwareSupport(out state.HardwareSupport));
                Check(volume.GetVolumeRange(out state.MinimumDb, out state.MaximumDb, out step));
                return state;
            });
        }

        /// <summary>Changes the volume and mute state of one explicit endpoint and returns the state that Windows reports afterwards.</summary>
        public static VolumeState SetVolume(string id, float scalar, bool muted)
        {
            UseVolume(id, delegate(IAudioEndpointVolume volume)
            {
                Guid context = Guid.Empty;
                Check(volume.SetMasterVolumeLevelScalar(scalar, ref context));
                // S_FALSE means that the endpoint already had the requested mute state.
                Check(volume.SetMute(muted, ref context));
                return null;
            });
            return GetVolume(id);
        }

        /// <summary>Returns the effective kernel code integrity options, which do not depend on the Windows display language.</summary>
        public static uint CodeIntegrityOptions()
        {
            const int SystemCodeIntegrityInformation = 103;
            var info = new CodeIntegrityInformation { Length = 8 };
            int size;
            int status = NtQuerySystemInformation(SystemCodeIntegrityInformation, ref info, 8, out size);
            if (status != 0) throw new InvalidOperationException(string.Format("NtQuerySystemInformation returned 0x{0:X8}.", status));
            return info.Options;
        }

        /// <summary>Collects the identifying properties of one endpoint.</summary>
        private static EndpointInfo Describe(IMMDevice device, int flow, bool readMix)
        {
            var info = new EndpointInfo { Flow = flow == 0 ? "Render" : "Capture" };
            uint state;
            Check(device.GetId(out info.Id));
            Check(device.GetState(out state));
            info.State = state == 1 ? "Active" : state == 2 ? "Disabled" : state == 4 ? "NotPresent" : state == 8 ? "Unplugged" : state.ToString();
            IPropertyStore store;
            Check(device.OpenPropertyStore(0, out store));
            info.FriendlyName = ReadProperty(store, new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14) as string;
            info.FormFactor = ReadProperty(store, AudioEndpointKey, 0) as uint?;
            info.JackSubType = ReadProperty(store, AudioEndpointKey, 8) as string;
            object mask = ReadProperty(store, new Guid("f3e80bef-1723-4ff2-bcc4-7f83dc5e46d4"), 3);
            info.NeverSetAsDefault = mask == null ? null : string.Format("0x{0:X}", mask);
            object format = ReadProperty(store, new Guid("f19f064d-082c-4e27-bc73-6882a1bb8e4c"), 0);
            info.DeviceFormat = format == null ? null : format.ToString();
            Marshal.ReleaseComObject(store);
            if (!readMix || state != 1) return info;
            try { info.Mix = ReadMixFormat(device); }
            catch (Exception exception) { info.MixError = string.Format("0x{0:X8} {1}", exception.HResult, exception.Message); }
            return info;
        }

        /// <summary>Queries the shared mix format through an audio client that is never initialized.</summary>
        private static MixFormat ReadMixFormat(IMMDevice device)
        {
            object service;
            Guid id = typeof(IAudioClient).GUID;
            Check(device.Activate(ref id, InProcess, IntPtr.Zero, out service));
            IntPtr format = IntPtr.Zero;
            try
            {
                Check(((IAudioClient)service).GetMixFormat(out format));
                return MixFormat.Read(format);
            }
            finally
            {
                Marshal.FreeCoTaskMem(format);
                Marshal.ReleaseComObject(service);
            }
        }

        /// <summary>Reads a string, 32-bit integer or wave format property. Other types and missing values return null.</summary>
        private static object ReadProperty(IPropertyStore store, Guid format, uint id)
        {
            const ushort TypeUInt32 = 19, TypeString = 31, TypeBlob = 65;
            var key = new PropertyKey { Format = format, Id = id };
            PropVariant value;
            Check(store.GetValue(ref key, out value));
            try
            {
                if (value.Type == TypeUInt32) return value.UInt32;
                if (value.Type == TypeString) return Marshal.PtrToStringUni(value.Pointer);
                if (value.Type == TypeBlob && value.UInt32 >= 18) return MixFormat.Read(value.BlobData);
                return null;
            }
            finally { PropVariantClear(ref value); }
        }

        /// <summary>Runs one operation on the volume interface of an explicit endpoint.</summary>
        private static VolumeState UseVolume(string id, Func<IAudioEndpointVolume, VolumeState> operation)
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            IMMDevice device = null;
            object service = null;
            try
            {
                Check(enumerator.GetDevice(id, out device));
                Guid volumeId = typeof(IAudioEndpointVolume).GUID;
                Check(device.Activate(ref volumeId, InProcess, IntPtr.Zero, out service));
                return operation((IAudioEndpointVolume)service);
            }
            finally
            {
                if (service != null) Marshal.ReleaseComObject(service);
                if (device != null) Marshal.ReleaseComObject(device);
                Marshal.ReleaseComObject(enumerator);
            }
        }

        /// <summary>Turns a failed HRESULT into an exception.</summary>
        private static void Check(int status) { Marshal.ThrowExceptionForHR(status); }

        [StructLayout(LayoutKind.Sequential)]
        private struct CodeIntegrityInformation { public uint Length, Options; }

        [DllImport("ntdll.dll")]
        private static extern int NtQuerySystemInformation(int informationClass, ref CodeIntegrityInformation information, int length, out int returned);

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PropVariant value);
    }

    /// <summary>The result for one channel of a recorded test sequence.</summary>
    public sealed class ChannelResult
    {
        public int Channel, Blocks, Matched, Jumps, LostBlocks, TrailingUnresolved, LargestSlipFrames;
        public double FirstMatchSeconds, MatchedSeconds, GainDb, ResidualDb, Peak;
        public bool HasSignal, Continuous;
        public string Events;
    }

    /// <summary>
    /// Compares a recording with the exact source signal, independently of the WASAPI packet size and of the playback level.
    /// </summary>
    /// <remarks>
    /// The Probe correlates whole WASAPI packets and leaves packets below 320 frames unresolved. Another driver can use smaller packets,
    /// so this analysis splits the joined recording into fixed blocks. Gain is estimated separately, therefore a lower volume is not reported
    /// as lost audio.
    /// </remarks>
    public static class SequenceAnalysis
    {
        private const int BlockFrames = 480;
        private const int SampleStride = 8, CoarseStep = 4, SlipTolerance = 3;
        private const double SilenceRms = 0.00005; // -86 dBFS, about 60 dB below the test signal.
        private const double MatchCorrelation = 0.95;
        private const double MinimumMatchedSeconds = 2.0;
        private const int MaximumEvents = 20;

        /// <summary>Analyzes both channels of one native Probe run.</summary>
        /// <param name="capturePath">The recorded WAV.</param>
        /// <param name="leftPath">The reference whose left channel holds the first voice.</param>
        /// <param name="rightPath">The reference whose right channel holds the second voice.</param>
        public static ChannelResult[] Analyze(string capturePath, string leftPath, string rightPath)
        {
            int rate, leftRate, rightRate;
            float[][] capture = ReadStereo(capturePath, out rate), left = ReadStereo(leftPath, out leftRate), right = ReadStereo(rightPath, out rightRate);
            if (rate != leftRate || rate != rightRate) throw new InvalidDataException(string.Format("Sample rates differ: capture {0}, references {1} and {2}.", rate, leftRate, rightRate));
            return new[] { AnalyzeChannel(capture[0], left[0], rate, 0), AnalyzeChannel(capture[1], right[1], rate, 1) };
        }

        /// <summary>Follows the source position from block to block and accumulates gain and residual over the matched blocks.</summary>
        internal static ChannelResult AnalyzeChannel(float[] x, float[] r, int rate, int channel)
        {
            var result = new ChannelResult { Channel = channel, Blocks = x.Length / BlockFrames, GainDb = double.NaN, ResidualDb = double.NaN };
            var events = new List<string>();
            foreach (float value in x) result.Peak = Math.Max(result.Peak, Math.Abs(value));
            int expected = -1, pending = 0;
            double xr = 0, rr = 0, xx = 0;
            for (int block = 0; block < result.Blocks; block++)
            {
                int start = block * BlockFrames;
                double energy = 0;
                for (int i = 0; i < BlockFrames; i++) energy += (double)x[start + i] * x[start + i];
                bool silent = energy < BlockFrames * SilenceRms * SilenceRms;
                if (!silent) result.HasSignal = true;
                int offset = silent ? -1 : Locate(x, start, r, expected, rate);
                if (offset < 0)
                {
                    pending++;
                    if (expected >= 0) expected += BlockFrames;
                    continue;
                }

                if (expected < 0) result.FirstMatchSeconds = (double)start / rate;
                else
                {
                    result.LostBlocks += pending;
                    if (pending > 0) AddEvent(events, start, rate, pending + " block(s) without the source signal");
                    int slip = offset - expected;
                    if (Math.Abs(slip) > SlipTolerance) { result.Jumps++; AddEvent(events, start, rate, "source position jumps by " + slip + " frames"); }
                    else result.LargestSlipFrames = Math.Max(result.LargestSlipFrames, Math.Abs(slip));
                }
                pending = 0;
                result.Matched++;
                for (int i = 0; i < BlockFrames; i++) { double a = x[start + i], b = r[offset + i]; xr += a * b; rr += b * b; xx += a * a; }
                expected = offset + BlockFrames;
            }

            // Playback ends inside a block, so unmatched blocks after the last match are reported without failing the run.
            result.TrailingUnresolved = result.Matched > 0 ? pending : 0;
            result.MatchedSeconds = (double)result.Matched * BlockFrames / rate;
            if (result.Matched > 0 && xr > 0)
            {
                // Least-squares gain g = xr / rr. The residual energy xx - xr^2 / rr is everything that is not the scaled source.
                double wanted = xr * xr / rr;
                result.GainDb = 20 * Math.Log10(xr / rr);
                result.ResidualDb = 10 * Math.Log10(Math.Max((xx - wanted) / wanted, 1e-15));
            }
            result.Continuous = result.Jumps == 0 && result.LostBlocks == 0 && result.MatchedSeconds >= MinimumMatchedSeconds;
            result.Events = string.Join("; ", events.ToArray());
            return result;
        }

        /// <summary>Finds the source position of one block: first at the expected place, then nearby, or everywhere before the first match.</summary>
        /// <returns>The source frame, or -1 when no position correlates.</returns>
        private static int Locate(float[] x, int start, float[] r, int expected, int rate)
        {
            int best;
            if (expected >= 0 && Search(x, start, r, expected - SlipTolerance, expected + SlipTolerance, 1, 1, out best) >= MatchCorrelation) return best;
            int from = expected < 0 ? 0 : expected - rate / 4, to = expected < 0 ? r.Length : expected + rate / 4;
            Search(x, start, r, from, to, CoarseStep, SampleStride, out best);
            if (best < 0) return -1;
            return Search(x, start, r, best - CoarseStep, best + CoarseStep, 1, 1, out best) >= MatchCorrelation ? best : -1;
        }

        /// <summary>Returns the best normalized correlation in a range of source positions.</summary>
        private static double Search(float[] x, int start, float[] r, int from, int to, int step, int stride, out int best)
        {
            best = -1;
            double score = -1;
            from = Math.Max(0, from);
            to = Math.Min(r.Length - BlockFrames, to);
            for (int offset = from; offset <= to; offset += step)
            {
                double xr = 0, xx = 0, rr = 0;
                for (int i = 0; i < BlockFrames; i += stride) { double a = x[start + i], b = r[offset + i]; xr += a * b; xx += a * a; rr += b * b; }
                double candidate = xx > 0 && rr > 0 ? xr / Math.Sqrt(xx * rr) : 0;
                if (candidate > score) { score = candidate; best = offset; }
            }
            return score;
        }

        /// <summary>Keeps the first events so a badly damaged recording cannot flood the report.</summary>
        private static void AddEvent(List<string> events, int frame, int rate, string text)
        {
            if (events.Count < MaximumEvents) events.Add(string.Format(CultureInfo.InvariantCulture, "{0:F3} s: {1}", (double)frame / rate, text));
        }

        /// <summary>Reads a stereo float32 WAV, which is the format of the references and of an accepted capture.</summary>
        private static float[][] ReadStereo(string path, out int rate)
        {
            byte[] file = File.ReadAllBytes(path);
            int position = 12, dataStart = -1, dataLength = 0;
            rate = 0;
            while (position + 8 <= file.Length)
            {
                string id = System.Text.Encoding.ASCII.GetString(file, position, 4);
                int length = BitConverter.ToInt32(file, position + 4), body = position + 8;
                if (id == "fmt ")
                {
                    int tag = BitConverter.ToUInt16(file, body), channels = BitConverter.ToUInt16(file, body + 2), bits = BitConverter.ToUInt16(file, body + 14);
                    if (tag == 0xFFFE && length >= 40) tag = BitConverter.ToUInt16(file, body + 24);
                    if (tag != 3 || channels != 2 || bits != 32) throw new InvalidDataException(string.Format("{0}: expected stereo float32, found tag {1}, {2} channels, {3} bits.", Path.GetFileName(path), tag, channels, bits));
                    rate = BitConverter.ToInt32(file, body + 4);
                }
                if (id == "data") { dataStart = body; dataLength = Math.Min(length, file.Length - body); break; }
                position = body + length + (length & 1);
            }
            if (rate == 0 || dataStart < 0) throw new InvalidDataException(Path.GetFileName(path) + ": incomplete WAV file.");
            int frames = dataLength / 8;
            var channelsData = new[] { new float[frames], new float[frames] };
            for (int i = 0; i < frames; i++)
            {
                channelsData[0][i] = BitConverter.ToSingle(file, dataStart + 8 * i);
                channelsData[1][i] = BitConverter.ToSingle(file, dataStart + 8 * i + 4);
            }
            return channelsData;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropertyKey { public Guid Format; public uint Id; }

    /// <summary>The 64-bit PROPVARIANT layout with the members used here.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public uint UInt32;
        [FieldOffset(8)] public IntPtr Pointer;
        [FieldOffset(16)] public IntPtr BlobData;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumerator { }

    // COM calls methods by position. Unused entries only keep the documented slots and must not be removed or reordered.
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
        void UnusedInitialize();
        void UnusedGetBufferSize();
        void UnusedGetStreamLatency();
        void UnusedGetCurrentPadding();
        void UnusedIsFormatSupported();
        [PreserveSig] int GetMixFormat(out IntPtr format);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolume
    {
        void UnusedRegisterControlChangeNotify();
        void UnusedUnregisterControlChangeNotify();
        [PreserveSig] int GetChannelCount(out uint count);
        void UnusedSetMasterVolumeLevel();
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float level);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        void UnusedSetChannelVolumeLevel();
        void UnusedSetChannelVolumeLevelScalar();
        void UnusedGetChannelVolumeLevel();
        void UnusedGetChannelVolumeLevelScalar();
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
        void UnusedGetVolumeStepInfo();
        void UnusedVolumeStepUp();
        void UnusedVolumeStepDown();
        [PreserveSig] int QueryHardwareSupport(out uint mask);
        [PreserveSig] int GetVolumeRange(out float minimum, out float maximum, out float step);
    }
}
