using System;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Threading;

namespace Wsm
{
    public enum VolumeDirtyStatus { Reported, Unavailable, InvalidResponse, IdentityChanged, Cancelled }

    public sealed class VolumeDirtyResult
    {
        public string Root { get; internal set; }
        public Guid? VolumeId { get; internal set; }
        public string FileSystem { get; internal set; }
        public DateTime ObservedUtc { get; internal set; }
        public VolumeDirtyStatus Status { get; internal set; }
        public uint? Flags { get; internal set; }
        public bool? Dirty { get { return Flags.HasValue ? (bool?)((Flags.Value & 1u) != 0) : null; } }
        public int? NativeError { get; internal set; }
    }

    public static class VolumeDirtyDiagnostics
    {
        // FSCTL_IS_VOLUME_DIRTY: FILE_DEVICE_FILE_SYSTEM, function 30, METHOD_BUFFERED, FILE_ANY_ACCESS.
        internal const uint QueryDirty = 0x00090078;

        public static bool Eligible(StorageVolumeInfo selected)
        {
            return VolumeTrimDiagnostics.Eligible(selected) && String.Equals(selected.Format, "NTFS", StringComparison.OrdinalIgnoreCase);
        }

        public static VolumeDirtyResult Read(StorageVolumeInfo selected, CancellationToken cancellation)
        {
            return ReadCore(selected, root => FileSystemCheck.ReadMountedVolumeIdentity(root, false),
                id => VolumeTrimDiagnostics.QueryNative(id, QueryDirty), cancellation);
        }

        internal static VolumeDirtyResult ReadCore(StorageVolumeInfo selected, Func<string, FileSystemCheckSnapshot> identity,
            Func<Guid, TrimDescriptorRead> query, CancellationToken cancellation)
        {
            if (!Eligible(selected)) throw new ArgumentException("A ready local NTFS drive-letter volume is required.");
            string root = FileSystemCheck.CanonicalRoot(selected.Name);
            var result = new VolumeDirtyResult { Root = root, Status = VolumeDirtyStatus.Unavailable };
            try
            {
                cancellation.ThrowIfCancellationRequested();
                var before = identity(root);
                cancellation.ThrowIfCancellationRequested();
                if (!VolumeTrimDiagnostics.MatchesSelected(before, selected, root))
                { result.Status = VolumeDirtyStatus.IdentityChanged; return result; }
                result.VolumeId = before.VolumeId;
                result.FileSystem = before.FileSystem;
                var raw = query(before.VolumeId);
                cancellation.ThrowIfCancellationRequested();
                var after = identity(root);
                cancellation.ThrowIfCancellationRequested();
                if (!before.Matches(after)) { result.Status = VolumeDirtyStatus.IdentityChanged; return result; }
                if (raw == null) return result;
                if (raw.Error.HasValue) { result.NativeError = raw.Error; return result; }
                if (raw.Buffer == null || raw.Returned != sizeof(uint) || raw.Buffer.Length < sizeof(uint))
                { result.Status = VolumeDirtyStatus.InvalidResponse; return result; }
                result.Flags = BitConverter.ToUInt32(raw.Buffer, 0);
                result.Status = VolumeDirtyStatus.Reported;
            }
            catch (OperationCanceledException) { result.Status = VolumeDirtyStatus.Cancelled; }
            catch (Win32Exception error)
            {
                result.Status = cancellation.IsCancellationRequested ? VolumeDirtyStatus.Cancelled : VolumeDirtyStatus.Unavailable;
                if (result.Status == VolumeDirtyStatus.Unavailable) result.NativeError = error.NativeErrorCode;
            }
            catch (Exception) { result.Status = cancellation.IsCancellationRequested ? VolumeDirtyStatus.Cancelled : VolumeDirtyStatus.Unavailable; }
            finally { result.ObservedUtc = DateTime.UtcNow; }
            return result;
        }

        private static string T(bool en, string ru, string english) { return en ? english : ru; }

        public static string Report(VolumeDirtyResult result, bool en)
        {
            if (result == null) throw new ArgumentNullException("result");
            var report = new StringBuilder();
            report.AppendLine(T(en, "Флаг состояния файловой системы", "Filesystem dirty flag") + " · " + result.Root);
            report.AppendLine(T(en, "Наблюдение (UTC) ", "Observed (UTC) ") + result.ObservedUtc.ToString("u", CultureInfo.InvariantCulture));
            if (result.VolumeId.HasValue) report.AppendLine(T(en, "Идентификатор тома ", "Volume identity ") + result.VolumeId.Value.ToString("D"));
            switch (result.Status)
            {
                case VolumeDirtyStatus.Reported:
                    report.AppendLine(result.Dirty == true ? T(en, "Флаг установлен. Возможна несогласованность файловой системы.",
                        "Dirty flag is set. The filesystem may be inconsistent.") : T(en, "Флаг не установлен.", "Dirty flag is clear."));
                    report.AppendLine(T(en, "Флаги Windows ", "Windows flags ") + "0x" + result.Flags.Value.ToString("X8", CultureInfo.InvariantCulture));
                    break;
                case VolumeDirtyStatus.IdentityChanged:
                    report.AppendLine(T(en, "Идентификатор тома изменился. Обновите список.", "Volume identity changed. Refresh the list.")); break;
                case VolumeDirtyStatus.InvalidResponse:
                    report.AppendLine(T(en, "Некорректный ответ Windows.", "Invalid Windows response.")); break;
                case VolumeDirtyStatus.Cancelled:
                    report.AppendLine(T(en, "Чтение отменено.", "Read cancelled.")); break;
                default:
                    report.AppendLine(T(en, "Флаг недоступен.", "Dirty flag unavailable.")); break;
            }
            if (result.NativeError.HasValue) report.AppendLine("Win32 " + result.NativeError.Value.ToString(CultureInfo.InvariantCulture));
            report.AppendLine(T(en, "Флаг отражает текущее состояние Windows. Полная проверка файловой системы выполняется отдельно.",
                "The flag reflects the current Windows observation. A full filesystem check is a separate operation."));
            return report.ToString();
        }
    }
}
