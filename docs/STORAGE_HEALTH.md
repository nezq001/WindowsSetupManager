# Physical disk health

[Example using isolated fixture data](screenshots/storage-health-light.png).

The **Physical disk health** card on the Storage page runs an explicit read-only check using Windows storage management providers. It shows the reported friendly name, capacity, bus and media type, health and operational status for each returned physical disk. The result includes its observation time and identifies unavailable, limited, partial or canceled reads. Refresh starts a fresh observation, and cancellation is cooperative across provider calls.

Reliability counters are attached to a physical disk only through the documented `MSFT_PhysicalDiskToStorageReliabilityCounter` association and a matching provider device identifier. A missing, ambiguous or inconsistent association leaves the counters unavailable. Provider identifiers are used locally during validation and excluded from diagnostic output.

Available counters include reported temperature in degrees Celsius, maximum temperature for normal operation, the wear indicator, reported power-on hours, total read and write errors, and uncorrected read and write errors. A reported zero is preserved. Missing fields are shown as unavailable. Windows provider health status and counters are displayed independently in provider terms. Some controllers, virtual devices, Windows editions and ordinary user sessions may expose limited information.

The existing read-only volume inventory, filesystem check, disk-event report, TRIM diagnostics and large-file analysis remain available. The physical disk observation uses the Windows read-only provider query and association interfaces.

## Storage events

The **Storage events** button opens a local, read-only view of critical events, errors and warnings in the Windows System log from the last 30 days. The fixed provider filter includes disk, NTFS, ReFS, AHCI, NVMe, StorPort, volume/partition manager and selected Intel storage drivers. The report lists the exact included providers and the UTC time window, reviewed record count, severity totals, provider/event-ID frequency and the most recent matching entries. Each entry retains the Windows-reported provider, ID, severity, timestamp, record identifier and available formatted description. Event messages remain in the local dialog.

The scan uses the shared native event-log reader with a 200-record cap, 15-second cooperative budget and up to two seconds for each read. A current native call can finish after the budget or cancellation request. Missing metadata, unavailable or truncated descriptions, access errors, cancellation and scan limits remain visible as partial results. Identifying a physical disk and assessing hardware health require additional evidence. The event IDs and provider text are observations from Windows. This feature does not modify logs, scan filesystem structures or issue disk repair commands.

Microsoft documents the interpretation of common storage error and warning IDs, including 129, 153, 157 and NTFS 55/98, in its [storage troubleshooting guidance](https://learn.microsoft.com/en-us/troubleshoot/windows-server/backup-and-storage/troubleshoot-data-corruption-and-disk-errors) and [event ID 51 reference](https://learn.microsoft.com/en-us/troubleshoot/windows-server/backup-and-storage/event-id-51-information).

## Device TRIM status

For a ready local drive-letter volume, **Device TRIM status** opens an independent read-only query. The current mount-manager GUID, direct DOS-device mapping, volume serial, filesystem and capacity are observed before the request. The query opens that exact native volume path with desired access zero and requests the `StorageDeviceTrimProperty` descriptor through `IOCTL_STORAGE_QUERY_PROPERTY`. The returned buffer size, descriptor header and `TrimEnabled` boolean are checked, and the mounted-volume identity is rechecked before displaying the result.

The report distinguishes a device-reported enabled or disabled value from an unavailable, malformed, changed or cancelled observation. The observed value belongs to the selected volume's Windows storage stack. Windows delete-notification configuration remains available separately through the existing TRIM diagnostic command. Some virtual storage devices, controllers or standard-user sessions may not expose the device property. Cancellation discards a late native result; the dialog can be closed while Windows finishes its current read.

- [DEVICE_TRIM_DESCRIPTOR](https://learn.microsoft.com/windows/win32/api/winioctl/ns-winioctl-device_trim_descriptor)
- [IOCTL_STORAGE_QUERY_PROPERTY](https://learn.microsoft.com/en-us/windows/win32/api/winioctl/ni-winioctl-ioctl_storage_query_property)
- [fsutil behavior](https://learn.microsoft.com/windows-server/administration/windows-commands/fsutil-behavior)

## Volume disk layout

Choose **Disk layout** for a ready local volume to display the current Windows-reported disk extents. The report shows the exact observed mounted-volume identity, disk numbers, 64-bit starting offsets and extent lengths. A volume may span more than one disk. The reported disk numbers describe the current Windows storage layout; relating old events or hardware counters to those numbers requires separate identity evidence.

The engine uses the fixed read-only `IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS` query on the same exact GUID device handle as the TRIM metadata observation. It validates the native returned array and its maximum of 256 extent records, including offset/length ranges, then rechecks the mounted identity. A driver response requiring additional output space, an invalid descriptor or an unavailable or cancelled query remains visible. Partial extent arrays are not reported as complete.

- [IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS](https://learn.microsoft.com/windows/win32/api/winioctl/ni-winioctl-ioctl_volume_get_volume_disk_extents)
- [DISK_EXTENT](https://learn.microsoft.com/windows/win32/api/winioctl/ns-winioctl-disk_extent)

## NTFS dirty flag

Choose **Filesystem dirty flag** for a ready local NTFS volume to read the Windows dirty-bit observation. Winquora obtains a read-only filesystem-volume handle and calls `FSCTL_IS_VOLUME_DIRTY`. It accepts exactly the returned DWORD, reports the dirty bit and raw hexadecimal flags, and verifies the mounted-volume identity before and after the native call. Access denied, unsupported and cancelled queries are shown separately from a reported clear flag. The query does not mark, lock, dismount or repair the volume. A complete filesystem integrity check is available separately.

- [FSCTL_IS_VOLUME_DIRTY](https://learn.microsoft.com/en-us/windows-hardware/drivers/ifs/fsctl-is-volume-dirty)

Microsoft's documented Windows interfaces

- [MSFT_PhysicalDisk](https://learn.microsoft.com/en-us/windows-hardware/drivers/storage/msft-physicaldisk)
- [MSFT_PhysicalDiskToStorageReliabilityCounter](https://learn.microsoft.com/en-us/windows-hardware/drivers/storage/msft-physicaldisktostoragereliabilitycounter)
- [MSFT_StorageReliabilityCounter](https://learn.microsoft.com/en-us/windows-hardware/drivers/storage/msft-storagereliabilitycounter)
- [MSFT_StorageFaultDomain](https://learn.microsoft.com/en-us/windows-hardware/drivers/storage/msft-storagefaultdomain)
