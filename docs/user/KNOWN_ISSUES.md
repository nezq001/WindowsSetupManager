# Known issues and limits

## Development branch only

The current preview restricts device binding to a specific signed NetKVM pair on native Windows 11 x64 build 26100. A newer local version or an online offer may be available for comparison only. Staging can persist in the Driver Store after cancellation. Restoring the original active driver does not remove a staged package. [Test scope](../testing/READINESS.md).

## Existing limitations

- Winquora 1.1.0 cannot follow GitHub API redirects. Download [Winluma 1.2.1](https://github.com/nezq001/Winluma/releases/tag/v1.2.1) manually. Its checker uses GitHub repository ID 1509151846.
- Published 1.1.0, 1.2.0 and 1.2.1 packages are unsigned. Install updates manually. In-app rollback of the application is unavailable.
- Driver acceptance covers two virtual Red Hat VirtIO network adapters on Windows 11 Enterprise LTSC x64. Physical Home/Pro systems and discrete graphics, chipset and vendor-specific packages still need hardware testing.
- Some vendors use interactive download gateways, and external driver offers require exact compatible signed INF verification.
- Policy, Windows edition and hardware capabilities can make configuration options unavailable.
- Service writes support startup mode and conservative runtime control of the allowlisted optional services. External SCM tools or service triggers may race with Winluma. An unverified target state, interrupted inverse request or conflicting identity retains the journal and blocks automatic reverse controls until the original state can be observed. Legacy startup journals without verified-target evidence remain readable and can be finalized after the original configuration is observed.
- Cleanup supports old, ordinary current-user temporary files, DirectX shader cache and only directly matched Explorer thumbnail cache files. Backups require temporary workspace and are retained until the user explicitly verifies and releases a redundant archive after completed restoration; unresolved copies are retained. Insufficient headroom and unsupported metadata are skipped. Incompressible files are retained when the archive occupies the source volume. Missing parent directories or changed ACLs block automatic recovery.

- Read-only filesystem checks require administrator access and support ready local NTFS, FAT, FAT32 and exFAT drive-letter volumes. They can report transient inconsistencies on changing volumes. Repair, offline scheduling and physical device health certification remain separate Windows operations.

- The alternate cleanup archive destination supports ready fixed local NTFS drive-letter volumes with verified identity and private permissions. The same volume must be accessible for recovery; hardware loss or unreadable archives require independent recovery.

- Physical disk health depends on the Windows storage provider and hardware. Some controllers and standard-user sessions expose metadata but no associated reliability counter rows. The UI reports these fields as unavailable. Selected-service event diagnostics are limited to the available local SCM warning/error log and exact structured-name matches within the selected time window.
