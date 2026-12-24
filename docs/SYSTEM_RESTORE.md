# Windows restore points

[Recovery card using isolated fixture data](screenshots/system-restore-light.png).

The Recovery page includes a separate **Windows restore points** card. Select **Refresh restore points** to read the local Windows `SystemRestore` provider. The report lists published sequence numbers, descriptions and creation times and distinguishes a complete, partial, unavailable or cancelled read. Descriptions and timestamps remain local. This card is independent of Winquora's service, profile, driver, startup and file journals.

## Create a restore point

1. Start Winquora from an administrator session on a supported Windows client and refresh the list.
2. Choose **Create restore point…**. Review the exact unique Winquora description and the Windows storage and frequency behavior shown in the confirmation.
3. Approve the creation. Winquora verifies the current inventory and permissions again before submitting one request. Wait while Windows processes it.
4. Review the result and refresh the list. An exact verified new sequence and description are required for a confirmed result. The provider may skip creation according to its frequency policy, including after a successful return code. Such a result is shown as unconfirmed.

The application submits an approved `SystemRestore.CreateRestorePoint` request with type `MODIFY_SETTINGS`. It compares the complete current inventory, including sequence, exact description, timestamp and numeric type metadata, to the immutable reviewed baseline. The plan can be consumed only once. Confirmation requires the exact newly issued description, a sequence absent from the baseline, supported creation metadata and an appropriate observation time. Provider failure, cancellation before submission or missing readback are reported separately. Winquora submits no automatic retry.

System Restore availability depends on Windows and its configured protection. Winquora uses the existing Windows policy and available storage. It does not enable protection, change the restore-point frequency, remove restore points or initiate a whole-system restore. Windows manages its restore-point retention. A restore point covers system changes; the application’s reversible operation journals and exact file backups remain necessary for individual recovery and user file preservation. Use the native Windows System Protection controls when full system recovery is required.

Microsoft documents the client-only WMI interface, fields and frequency behavior in [SystemRestore](https://learn.microsoft.com/en-us/windows/win32/sr/systemrestore) and [CreateRestorePoint](https://learn.microsoft.com/en-us/windows/win32/sr/createrestorepoint-systemrestore). The official [Checkpoint-Computer command](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.management/checkpoint-computer?view=powershell-5.1) uses the same start event and requires a Windows client.

The isolated fixture suite covers approval, cancellation, concurrent requests, complete baseline identity, readback and provider failure. A separate GitHub-hosted Windows 11 client workflow performs public creation after enabling protection solely on its disposable runner. The owner workstation is used only for read-only inventory during development.
