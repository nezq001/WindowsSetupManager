# Windows service management

Winquora lists installed Win32 services and driver services, displaying the service name, Windows display name and description, runtime status, SCM startup type, delayed-auto state when applicable, service account, executable path and dependencies. The inventory supports text search and filters for running, disabled, manageable and backed-up services. Entries whose SCM information cannot be read show an error. Per-service recommendations use the currently selected Winquora profile and the feature's purpose. Choosing a profile does not apply service changes.

## Startup mode changes

An elevated administrator session can change startup type (automatic, manual or disabled) for these exact Win32 service names:

- Fax
- MapsBroker
- RetailDemo
- WMPNetworkSvc
- XblAuthManager
- XblGameSave
- XboxNetApiSvc

The list deliberately excludes core Windows services, device drivers and per-user service instances. Direct dependent service relationships and load-order group membership block disabling. Enabling an originally disabled service is subject to the same condition so rollback can restore a disabled configuration safely. The tool retains the existing SCM delayed-start flag, and automatic mode reflects that flag. It does not rewrite trigger configuration, dependencies, the executable, the service account or any other SCM setting. Actual service processes are neither launched nor stopped by the startup-type change. The Windows Services console is accessible for native service controls.

The confirmation preview identifies the service, original and selected startup type, runtime status, dependencies and specific feature consequences. Disabling Xbox services can affect sign-in, game-save synchronization and networking. The Gaming profile recommends keeping these services available. Other recommendations depend on whether the corresponding feature is in use.

The app uses its existing as-invoker manifest. Read-only inventory is available during normal operation, and Winquora needs an already elevated administrator session for mutation. The service screen provides an informational instruction to launch an installed copy with administrator rights. It does not invoke elevation for arbitrary paths.

## Backup and recovery

Each change opens the named SCM service with query and configuration access, rechecks its identity and original mode, and stores one versioned original/target transaction under the 64-bit HKLM SOFTWARE\WindowsSetupManager\ServiceTransactions key. Registry flush and readback must succeed before the SCM write. The app rechecks the service configuration immediately before changing only the startup type and verifies afterward. A machine-wide mutex serializes Winquora service writes.

If interrupted before the SCM write, the original configuration matches the backup and recovery can finalize the backup. If interrupted after the write, the target type matches and rollback is available. Rollback checks the saved service identity and exact original/target configuration, restores the original type, verifies it, and removes the backup only after verification. Any other observed configuration, including identity differences, leaves the backup in place with a conflict status. Winquora cannot perform a transactional compare-and-set against independent Windows configuration tools acting concurrently; the SCM calls are separate. The journal records Winquora's intent for recovery, not an offline snapshot of all service settings.

The SCM's delayed-auto flag is queried independently even when the current start type is manual or disabled. It is ignored by Windows in those modes. A discrepancy in the flag or other identity fields prevents automated restoration. Configuring the flag independently is outside the write scope.

## Verification

Core tests inject an in-memory SCM and journal to cover allowlist/type checks, stale previews, dependent blocking, backup persistence ordering, mid-operation conflicts, rollback, and interrupted operations. A native read-only EventLog service query verifies SCM configuration and dependent enumeration. The local tests never create, mutate, start or stop a real service. The guarded GitHub-hosted runner lab can create one otherwise absent allowlisted service registration, with a unique fixture marker, round-trip manual and disabled startup modes through the real SCM and journal, and remove the stopped fixture. Existing services are never modified by this lab.

Documentation for the SCM interfaces and service feature descriptions:

- [Changing a service configuration](https://learn.microsoft.com/en-us/windows/win32/services/changing-a-service-configuration)
- [QueryServiceConfig2W](https://learn.microsoft.com/en-us/windows/win32/api/winsvc/nf-winsvc-queryserviceconfig2w)
- [Delayed auto-start setting](https://learn.microsoft.com/en-us/windows/win32/api/winsvc/ns-winsvc-service_delayed_auto_start_info)
- [Windows IoT Enterprise service descriptions](https://learn.microsoft.com/en-us/windows/iot/iot-enterprise/optimize/services)
- [Windows Server service descriptions](https://learn.microsoft.com/en-us/windows-server/security/windows-services/security-guidelines-for-disabling-system-services-in-windows-server)

The linked service guidance targets specialized environments. Winquora uses feature descriptions for context and makes no blanket recommendation to disable services on desktop Windows.
