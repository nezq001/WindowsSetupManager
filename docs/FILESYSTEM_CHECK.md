# Read-only filesystem check

A supported volume card in Storage and cleanup offers **Check file system**. The check accepts a ready local fixed or removable drive-letter volume formatted as NTFS, FAT, FAT32 or exFAT. An elevated administrator session is required to prepare and execute CHKDSK. Winquora's as-invoker application provides an administrator-access notice during ordinary use.

## Volume preview and execution

The preview reads the actual drive kind, filesystem, volume serial number, capacity, mount-manager volume GUID and current DOS device mapping. The mounted volume's DOS device target must match the drive-letter target. This excludes substituted drive letters, network drives and unavailable volume identities. The initial identity is also compared with the selected capacity inventory. The confirmation shows the root, filesystem, serial, size, volume identifier and the exact command argument.

After confirmation, Winquora resolves the Windows system directory independently of the process environment and requires its System32 CHKDSK executable. The sole argument is the validated ASCII drive letter and colon, such as X:. The process is launched directly with its working directory and PATH set to System32, its standard input closed and both standard output and standard error redirected. This is the Windows filesystem status operation documented for CHKDSK without repair switches. An already elevated session is required, and the volume identity is independently rechecked immediately before the process launch.

The check uses the selected drive letter, so concurrent reassignment or hot removal remains possible between separate Windows operations. Following a normal process exit, Winquora reads the drive identity again. If it differs or cannot be read, the result is marked uncertain for that volume. The separately exposed read-only identity reader is also usable without administrator elevation, while the CHKDSK preparation and execution entry points enforce administrator access.

## Capture and cancellation

The running operation uses a modal progress window with a cancellation button. The process wait is bounded to five minutes. On cancellation, timeout or capture failure Winquora requests termination only for the process object it launched, waits a further bounded interval for its exit, and reports when exit cannot be confirmed. The process is never located by scanning other processes or by name.

Both output streams are drained concurrently. Retained output is bounded to 256 Ki characters of standard output and 64 Ki characters of standard error. Additional output is drained and discarded to avoid blocking the check. If output capture cannot finish after process exit, Winquora closes its redirected pipes after a bounded drain period and reports incomplete capture. Console text uses the installed Windows OEM code page, with normal stream BOM detection.

The report includes completion, cancellation, timeout or capture status, raw exit code if known, elapsed time, after-exit identity status, truncation flags and the captured raw Windows output. Exit codes are interpreted according to Microsoft's documented meanings and the read-only context. A code zero indicates that CHKDSK reported no errors in that pass. A code one is unexpected for the selected read-only request, and codes two and three require inspecting the raw result. Windows may also report transient observations while an active volume is changing. A completed filesystem check is an observation of filesystem status rather than comprehensive device-health evidence.

## Verification

FileSystemCheckTests uses fake volume identities, process factories and output readers. Tests cover strict command arguments, filesystem constraints, stale volume identities, privilege and cancellation checks, output limits, raw exit codes, reader failures and unsuccessful termination. No test runs CHKDSK or modifies a volume on a developer workstation.

The separately guarded filesystem-lab.ps1 builds and runs a native check only on a disposable GitHub-hosted Windows runner. It explicitly identifies the ready local fixed NTFS drive underlying RUNNER_TEMP and verifies the real process completion, raw captured result and volume identity recheck. The lab uses the same app entry point and command arguments, and requires no drive creation, formatting or repair.

Microsoft documentation:

- [CHKDSK command, read-only mode, and exit codes](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/chkdsk)
- [GetVolumeInformationW](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-getvolumeinformationw)
- [GetVolumeNameForVolumeMountPointW](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-getvolumenameforvolumemountpointw)
- [QueryDosDeviceW](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-querydosdevicew)
