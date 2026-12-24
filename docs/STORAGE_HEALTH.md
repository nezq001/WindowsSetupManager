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

Microsoft's documented Windows interfaces

- [MSFT_PhysicalDisk](https://learn.microsoft.com/en-us/windows-hardware/drivers/storage/msft-physicaldisk)
- [MSFT_PhysicalDiskToStorageReliabilityCounter](https://learn.microsoft.com/en-us/windows-hardware/drivers/storage/msft-physicaldisktostoragereliabilitycounter)
- [MSFT_StorageReliabilityCounter](https://learn.microsoft.com/en-us/windows-hardware/drivers/storage/msft-storagereliabilitycounter)
- [MSFT_StorageFaultDomain](https://learn.microsoft.com/en-us/windows-hardware/drivers/storage/msft-storagefaultdomain)
