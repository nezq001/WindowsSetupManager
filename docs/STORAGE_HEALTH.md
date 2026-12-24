# Physical disk health

[Example using isolated fixture data](screenshots/storage-health-light.png).

The **Physical disk health** card on the Storage page runs an explicit read-only check using Windows storage management providers. It shows the reported friendly name, capacity, bus and media type, health and operational status for each returned physical disk. The result includes its observation time and identifies unavailable, limited, partial or canceled reads. Refresh starts a fresh observation, and cancellation is cooperative across provider calls.

Reliability counters are attached to a physical disk only through the documented `MSFT_PhysicalDiskToStorageReliabilityCounter` association and a matching provider device identifier. A missing, ambiguous or inconsistent association leaves the counters unavailable. Provider identifiers are used locally during validation and excluded from diagnostic output.

Available counters include reported temperature in degrees Celsius, maximum temperature for normal operation, the wear indicator, reported power-on hours, total read and write errors, and uncorrected read and write errors. A reported zero is preserved. Missing fields are shown as unavailable. Windows provider health status and counters are displayed independently in provider terms. Some controllers, virtual devices, Windows editions and ordinary user sessions may expose limited information.

The existing read-only volume inventory, filesystem check, disk-event report, TRIM diagnostics and large-file analysis remain available. The physical disk observation uses the Windows read-only provider query and association interfaces.

Microsoft's documented Windows interfaces

- [MSFT_PhysicalDisk](https://learn.microsoft.com/en-us/windows-hardware/drivers/storage/msft-physicaldisk)
- [MSFT_PhysicalDiskToStorageReliabilityCounter](https://learn.microsoft.com/en-us/windows-hardware/drivers/storage/msft-physicaldisktostoragereliabilitycounter)
- [MSFT_StorageReliabilityCounter](https://learn.microsoft.com/en-us/windows-hardware/drivers/storage/msft-storagereliabilitycounter)
- [MSFT_StorageFaultDomain](https://learn.microsoft.com/en-us/windows-hardware/drivers/storage/msft-storagefaultdomain)
