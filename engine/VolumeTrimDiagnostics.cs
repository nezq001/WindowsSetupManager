using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Wsm
{
    public enum VolumeTrimStatus { Reported, Unavailable, InvalidDescriptor, IdentityChanged, Cancelled }

    public sealed class VolumeTrimResult
    {
        public string Root { get; internal set; }
        public Guid? VolumeId { get; internal set; }
        public string FileSystem { get; internal set; }
        public DateTime ObservedUtc { get; internal set; }
        public VolumeTrimStatus Status { get; internal set; }
        public bool? TrimEnabled { get; internal set; }
        public int? NativeError { get; internal set; }
    }

    internal sealed class TrimDescriptorRead
    {
        internal byte[] Buffer;
        internal int Returned;
        internal int? Error;
    }

    public static class VolumeTrimDiagnostics
    {
        // IOCTL_STORAGE_QUERY_PROPERTY (FILE_ANY_ACCESS, METHOD_BUFFERED).
        internal const uint QueryProperty = 0x002D1400;
        internal const int OutputCapacity = 4096;

        public static bool Eligible(StorageVolumeInfo volume)
        {
            if (volume == null || !FileSystemCheck.LocalKind(volume.Kind) || !volume.TotalBytes.HasValue ||
                volume.TotalBytes.Value <= 0 || String.IsNullOrWhiteSpace(volume.Format) || volume.Error != null) return false;
            try { return FileSystemCheck.CanonicalRoot(volume.Name) != null; }
            catch (ArgumentException) { return false; }
        }

        public static VolumeTrimResult Read(StorageVolumeInfo selected, CancellationToken cancellation)
        {
            return ReadCore(selected, root => FileSystemCheck.ReadMountedVolumeIdentity(root, false), ReadNative, cancellation);
        }

        internal static VolumeTrimResult ReadCore(StorageVolumeInfo selected, Func<string, FileSystemCheckSnapshot> identity,
            Func<Guid, TrimDescriptorRead> query, CancellationToken cancellation)
        {
            if (!Eligible(selected)) throw new ArgumentException("A ready local drive-letter volume is required.");
            string root = FileSystemCheck.CanonicalRoot(selected.Name);
            var result = new VolumeTrimResult { Root = root, Status = VolumeTrimStatus.Unavailable };
            try
            {
                cancellation.ThrowIfCancellationRequested();
                var before = identity(root);
                cancellation.ThrowIfCancellationRequested();
                if (!MatchesSelected(before, selected, root))
                { result.Status = VolumeTrimStatus.IdentityChanged; return result; }
                result.VolumeId = before.VolumeId;
                result.FileSystem = before.FileSystem;
                var raw = query(before.VolumeId);
                cancellation.ThrowIfCancellationRequested();
                // Retain a result only while the same mounted-volume identity can be observed.
                var after = identity(root);
                cancellation.ThrowIfCancellationRequested();
                if (!before.Matches(after)) { result.Status = VolumeTrimStatus.IdentityChanged; return result; }
                if (raw == null) return result;
                if (raw.Error.HasValue) { result.NativeError = raw.Error; return result; }
                bool? enabled = ParseDescriptor(raw.Buffer, raw.Returned);
                if (!enabled.HasValue) { result.Status = VolumeTrimStatus.InvalidDescriptor; return result; }
                cancellation.ThrowIfCancellationRequested();
                result.TrimEnabled = enabled.Value;
                result.Status = VolumeTrimStatus.Reported;
            }
            catch (OperationCanceledException) { result.Status = VolumeTrimStatus.Cancelled; result.TrimEnabled = null; }
            catch (Win32Exception error)
            {
                result.Status = cancellation.IsCancellationRequested ? VolumeTrimStatus.Cancelled : VolumeTrimStatus.Unavailable;
                if (result.Status == VolumeTrimStatus.Unavailable) result.NativeError = error.NativeErrorCode;
            }
            catch (Exception) { result.Status = cancellation.IsCancellationRequested ? VolumeTrimStatus.Cancelled : VolumeTrimStatus.Unavailable; }
            finally { result.ObservedUtc = DateTime.UtcNow; }
            return result;
        }

        internal static bool MatchesSelected(FileSystemCheckSnapshot before, StorageVolumeInfo selected, string root)
        {
            return before != null && before.Root == root && before.VolumeId != Guid.Empty && before.Kind == selected.Kind &&
                before.CapacityBytes == selected.TotalBytes.Value && String.Equals(before.FileSystem, selected.Format, StringComparison.OrdinalIgnoreCase) &&
                FileSystemCheck.DirectMappingMatches(before.DeviceMapping, before.DeviceMapping);
        }
        internal static bool? ParseDescriptor(byte[] buffer, int returned)
        {
            // DEVICE_TRIM_DESCRIPTOR contains two DWORDs and one BOOLEAN.
            if (buffer == null || returned < 9 || returned > buffer.Length || returned > OutputCapacity) return null;
            uint version = BitConverter.ToUInt32(buffer, 0), size = BitConverter.ToUInt32(buffer, 4);
            if (version < 9 || size < version || size > returned || buffer[8] > 1) return null;
            return buffer[8] != 0;
        }

        internal static byte[] NativeQueryBytes()
        {
            var query = new byte[12];
            // STORAGE_PROPERTY_QUERY: StorageDeviceTrimProperty (8), PropertyStandardQuery (0).
            query[0] = 8;
            return query;
        }

        internal static string NativeVolumePath(Guid volumeId)
        {
            if (volumeId == Guid.Empty) throw new ArgumentException("A volume identity is required.");
            return @"\\?\Volume{" + volumeId.ToString("D") + "}";
        }

        private static TrimDescriptorRead ReadNative(Guid volumeId)
        {
            return QueryNative(volumeId, QueryProperty);
        }

        internal static TrimDescriptorRead QueryNative(Guid volumeId, uint controlCode)
        {
            byte[] input;
            int capacity;
            if (controlCode == QueryProperty) { input = NativeQueryBytes(); capacity = OutputCapacity; }
            else if (controlCode == VolumeExtentDiagnostics.QueryExtents) { input = null; capacity = VolumeExtentDiagnostics.OutputCapacity; }
            else if (controlCode == VolumeDirtyDiagnostics.QueryDirty) { input = null; capacity = sizeof(uint); }
            else throw new ArgumentException("Unsupported read-only volume query.");
            // The filesystem control needs a filesystem-volume open; storage
            // descriptor and extent controls use metadata-only access. Never request write access.
            uint desiredAccess = controlCode == VolumeDirtyDiagnostics.QueryDirty ? 0x80000000u : 0u;
            uint previous;
            if (!SetThreadErrorMode(GetThreadErrorMode() | 1u | 0x8000u, out previous))
                return new TrimDescriptorRead { Error = Marshal.GetLastWin32Error() };
            try
            {
                using (var handle = CreateFileW(NativeVolumePath(volumeId), desiredAccess, 1 | 2 | 4, IntPtr.Zero, 3, 0, IntPtr.Zero))
                {
                    if (handle.IsInvalid) return new TrimDescriptorRead { Error = Marshal.GetLastWin32Error() };
                    var output = new byte[capacity];
                    int returned;
                    if (!DeviceIoControl(handle, controlCode, input, input == null ? 0 : input.Length, output, output.Length, out returned, IntPtr.Zero))
                        return new TrimDescriptorRead { Error = Marshal.GetLastWin32Error() };
                    return new TrimDescriptorRead { Buffer = output, Returned = returned };
                }
            }
            finally { uint ignored; SetThreadErrorMode(previous, out ignored); }
        }

        private static string T(bool en, string ru, string english) { return en ? english : ru; }

        public static string Report(VolumeTrimResult result, bool en)
        {
            if (result == null) throw new ArgumentNullException("result");
            var report = new StringBuilder();
            report.AppendLine(T(en, "TRIM — состояние устройства", "TRIM device status") + " · " + result.Root);
            report.AppendLine(T(en, "Наблюдение (UTC) ", "Observed (UTC) ") + result.ObservedUtc.ToString("u", CultureInfo.InvariantCulture));
            if (result.VolumeId.HasValue) report.AppendLine(T(en, "Идентификатор тома ", "Volume identity ") + result.VolumeId.Value.ToString("D"));
            if (!String.IsNullOrEmpty(result.FileSystem)) report.AppendLine(T(en, "Файловая система ", "File system ") + result.FileSystem);
            switch (result.Status)
            {
                case VolumeTrimStatus.Reported:
                    report.AppendLine(!result.TrimEnabled.HasValue ? T(en, "Показатель устройства недоступен.", "Device indicator unavailable.") :
                        result.TrimEnabled.Value ? T(en, "Устройство сообщает: TRIM включён.", "Device reports TRIM enabled.") :
                        T(en, "Устройство сообщает: TRIM выключен.", "Device reports TRIM disabled.")); break;
                case VolumeTrimStatus.IdentityChanged:
                    report.AppendLine(T(en, "Наблюдение тома изменилось. Обновите список и повторите проверку.", "Volume observation changed. Refresh the list and check again.")); break;
                case VolumeTrimStatus.InvalidDescriptor:
                    report.AppendLine(T(en, "Получен неподтверждённый дескриптор устройства.", "Device returned an invalid descriptor.")); break;
                case VolumeTrimStatus.Cancelled:
                    report.AppendLine(T(en, "Чтение отменено.", "Read cancelled.")); break;
                default:
                    report.AppendLine(T(en, "Показатель устройства недоступен.", "Device indicator unavailable.")); break;
            }
            if (result.NativeError.HasValue) report.AppendLine("Win32 " + result.NativeError.Value.ToString(CultureInfo.InvariantCulture));
            report.AppendLine(T(en, "Данные относятся к наблюдаемому стеку хранения тома. Настройка уведомлений Windows проверяется отдельно командой диагностики TRIM.",
                "This observation concerns the volume's storage stack. Windows delete-notification configuration is checked separately by the TRIM diagnostic command."));
            return report.ToString();
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        private static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode, IntPtr security,
            uint creationDisposition, uint flagsAndAttributes, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(SafeFileHandle device, uint controlCode, byte[] input, int inputSize,
            [Out] byte[] output, int outputSize, out int bytesReturned, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetThreadErrorMode(uint mode, out uint oldMode);
        [DllImport("kernel32.dll")]
        private static extern uint GetThreadErrorMode();
    }
}
