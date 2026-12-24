# Windows service management

Winquora lists installed Win32 services and driver services, displaying the service name, Windows display name and description, runtime status, SCM startup type, delayed-auto state when applicable, service account, executable path and dependencies. The inventory supports text search, cancellation and filters for running, disabled, manageable and backed-up services. Entries whose SCM information cannot be read show an error. Per-service recommendations use the currently selected Winquora profile and the feature's purpose. Choosing a profile does not apply service changes.

Use **Inspect file signature…** to check the explicitly displayed path of a directly identified local executable. This is an inspection of the specified file at the observation time. For example, a result for a shared host such as `svchost.exe` describes the host file. The report includes the Windows result and signer where available. It uses embedded Authenticode and cached trust information. Catalog signatures and fresh revocation status require separate evidence. [Microsoft WinVerifyTrust documentation](https://learn.microsoft.com/en-us/windows/win32/api/wintrust/nf-wintrust-winverifytrust).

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

Each change opens the named SCM service with query and configuration access, rechecks its identity and original mode, and stores one versioned original/target transaction under the 64-bit HKLM SOFTWARE\WindowsSetupManager\ServiceTransactions key. Registry flush and readback must succeed before the SCM write. The app rechecks the journal, service configuration and dependent-service conditions immediately before changing the startup type. It rechecks configuration after dependent enumeration and after the SCM write. A verified-target marker is flushed and read back only after the exact target configuration has been observed. A machine-wide mutex serializes Winquora service writes.

The original configuration permits recovery finalization. An exact target with a durable verified-target marker permits reverse-write review. A matching target without that marker is Unverified, including legacy version 1 records and a write or readback interrupted before verification. In this case the user can restore the original startup type through the Windows Services console, refresh and finalize the journal. A conflicting configuration retains the backup for manual review.

The restore preview distinguishes finalizing an already-original configuration from reversing a verified target. Winquora checks the approved configuration and intent again before acting. An approval limited to finalization cannot become permission for a reverse write. A durable reverse-intent marker precedes any inverse SCM write, and the original configuration and journal deletion are verified afterward. If reversal or finalization is interrupted and the target configuration reappears, the pending reverse marker prevents repeating an ambiguous inverse change. Returning to the exact original configuration permits finalization. Version 1 startup records remain readable, and version 2 includes the verification and reverse-intent markers. Winquora rechecks observations before writes, while independent Windows tools can change configuration between separate SCM calls.

New startup-mode and runtime records include optional numeric UTC creation ticks. The timestamp is preserved across target verification and reverse-intent updates and displayed in local time in the service recovery details. Existing version 1 and version 2 records without creation ticks remain readable with creation time unavailable. The numeric field must be within the .NET DateTime range when present. Recovery eligibility continues to depend on the recorded service configuration, approved intent and current SCM observations.

The SCM's delayed-auto flag is queried independently even when the current start type is manual or disabled. It is ignored by Windows in those modes. A discrepancy in the flag or other identity fields prevents automated restoration. Configuring the flag independently is outside the write scope.

## Runtime controls and recovery

Individual Start service and Stop service actions use the exact seven-service allowlist and require `SERVICE_WIN32_OWN_PROCESS`. Winquora checks a stable stopped or running SCM status, the service configuration, stop capability while running, and a readable running process identifier and creation timestamp. Disabled services, services in load-order groups, group or cyclic dependencies, unknown or stopped prerequisites, and services with any dependent service relationships are ineligible. The prerequisite check follows explicit SCM dependencies transitively and reobserves direct dependency configuration and, when available, running process identity after graph traversal. The final readiness check follows journal and interlock operations so the prerequisites are already running as close to the control call as possible.

The user reviews the current and selected runtime state, feature consequences, startup mode, dependencies and recovery implications before confirming. Start uses StartServiceW without service arguments. Stop sends SERVICE_CONTROL_STOP to the individual SCM service. Windows rejects that control when an active dependent service prevents stopping. The app waits up to 25 seconds for a verified stable runtime state after the SCM control request returns. Windows' own SCM calls may take additional time. There is no bulk action, forced stop, process termination, pause or restart operation.

The original runtime state and service identity are recorded in a separate versioned journal under HKLM SOFTWARE\WindowsSetupManager\ServiceRuntimeTransactions. A successful registry flush and readback precede the control request. If the target state is verified, the journal also records that observation, including PID and process creation timestamp for a running service. Startup-mode and runtime operations use the same machine-wide mutex and block changes or rollback in the other journal while a backup for the same service is pending. Version 1 runtime journals remain readable. A verified version 1 forward record is promoted to version 2 when a new durable inverse request is recorded.

A timeout, SCM error, application interruption or unexpected observation retains the runtime recovery record. An exact original state permits recovery finalization. A durably verified target state permits rollback only after matching the approved recovery observation, dependencies and current configuration. Approving finalization of an already-original state cannot authorize an inverse request after the service changes. A known different running process or inconsistent configuration blocks rollback. Before an inverse control, Winquora writes, flushes and verifies a reverse-intent marker. If a later observation reaches the opposite state without a verified forward observation or a prior inverse request remains pending in the journal, further inverse control is blocked. The user can restore the original running or stopped state through Windows Services, refresh and finalize the record. Pending and paused states require a later refresh. Recovery verifies the original state and journal deletion before reporting finalization.

The runtime progress dialog provides Stop waiting. Cancellation before creating a durable forward intent leaves the journal and service untouched. Cancellation after recording a forward or inverse intent retains that intent. Once an SCM request is submitted, Windows may continue processing it after cancellation. Winquora stops its observation wait at the next cancellation checkpoint, preserves the record for review, and leaves any subsequent SCM control to a separately approved recovery action. Windows' synchronous control call itself may need to return before the dialog closes.

Restore can start a new service process or stop the observed one, and cannot recover its previous process memory, in-flight work, startup arguments or application data. A stopped service's future stop capability is unknown until it runs. A running observation that cannot be verified as stoppable retains the journal. External Windows tools, service triggers, maintenance and failure recovery may independently transition services between SCM requests. A shared-process service can reactivate inside an unchanged host PID and creation time, so a legacy shared-host runtime journal remains available for manual review and exact-original finalization without SCM control. Supported startup-mode changes for shared-process services continue to use their independent configuration journal. The SCM supplies no atomic configuration/status compare-and-set; Winquora rechecks the approved observations. Both startup and runtime registry journals reject duplicate keys, unknown fields and coerced scalar types, while accepting exact older published field layouts.

## Verification

Core tests inject an in-memory SCM and both journals to cover allowlist/type checks, stale previews and running process observations, dependency changes during preflight, cyclic dependencies, backup persistence and verified-target ordering, approval-bound finalization, startup/runtime interlocks, timeouts, cooperative cancellation, incomplete forward and inverse requests, legacy journal handling, and restoration. A native read-only EventLog service query verifies SCM configuration, dependent enumeration and runtime status. Local tests never create, mutate, start or stop a real service. The guarded GitHub-hosted runner lab builds an inert ServiceBase executable and creates one otherwise absent allowlisted service registration, with a unique fixture marker and exact binary path. It round-trips startup modes, starts, stops and runtime recovery through the real SCM and journals, and removes the stopped fixture. The lab skips when each allowlisted name already exists or has a pending backup.

Documentation for the SCM interfaces and service feature descriptions:

- [Changing a service configuration](https://learn.microsoft.com/en-us/windows/win32/services/changing-a-service-configuration)
- [QueryServiceConfig2W](https://learn.microsoft.com/en-us/windows/win32/api/winsvc/nf-winsvc-queryserviceconfig2w)
- [Delayed auto-start setting](https://learn.microsoft.com/en-us/windows/win32/api/winsvc/ns-winsvc-service_delayed_auto_start_info)
- [StartServiceW](https://learn.microsoft.com/en-us/windows/win32/api/winsvc/nf-winsvc-startservicew)
- [ControlService](https://learn.microsoft.com/en-us/windows/win32/api/winsvc/nf-winsvc-controlservice)
- [QueryServiceStatusEx](https://learn.microsoft.com/en-us/windows/win32/api/winsvc/nf-winsvc-queryservicestatusex)
- [Windows IoT Enterprise service descriptions](https://learn.microsoft.com/en-us/windows/iot/iot-enterprise/optimize/services)
- [Windows Server service descriptions](https://learn.microsoft.com/en-us/windows-server/security/windows-services/security-guidelines-for-disabling-system-services-in-windows-server)

The linked service guidance targets specialized environments. Winquora uses feature descriptions for context and makes no blanket recommendation to disable services on desktop Windows.

## Recent service events

The detail view includes an explicit **Recent service events** check. Winquora reads warning and error events from the local System log and the Windows Service Control Manager provider for the preceding seven days. The newest events are examined first, with limits of 2,000 reviewed records and 100 matched entries. The report shows the observation window, the scan result, unreadable fields, unavailable or truncated messages and cancellation or timeout status.

The selected canonical service name is checked against complete structured string fields. The current display name is also eligible when Windows inventory establishes an unambiguous match. A matching structured field establishes a mention of the selected name in that event. The actual event text, time and Windows context support diagnostic review. Messages are displayed locally and limited in length.

The event scan uses a cooperative 15-second read budget and up to two seconds per EventLogReader read, with explicit cancellation. Windows calls and event formatting may finish after cancellation is requested. The result identifies a partial scan when any limit, provider failure or incomplete observation applies.

- [Windows Event Log query model](https://learn.microsoft.com/windows/win32/wes/consuming-events)
- [EventLogReader.ReadEvent](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.eventing.reader.eventlogreader.readevent?view=netframework-4.8)
- [EventLogRecord properties](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.eventing.reader.eventlogrecord)

## Dependency details

The selected service offers a read-only dependency view based on the complete inventory observation already displayed by the service manager. The report includes the inventory completion time, direct and transitive prerequisites and dependents, their canonical service names, known states and startup modes. Load-order groups, missing rows, duplicate identities, shared links and observed cycles have distinct entries.

Each direction examines up to six dependency levels, 100 resolved nodes and 250 references. Limits and unavailable links remain visible. The graph summarizes independently observed SCM results, and service changes continue to require fresh configuration, state and dependency checks before execution.

## Review recovery readiness

For a supported service with a recorded or unavailable recovery entry, **Review recovery readiness** opens an explicit, cancellable local read-only review. The two journals are loaded independently and their identities and schema are validated. The report reads the current startup configuration and runtime observation using SCM query access and checks the relevant inverse prerequisites. Startup and runtime records can each show original-state finalization conditions, verified reverse conditions, conflict, an unverified target, pending control, dependency blockage, interlock or unavailable data.

The report includes the journal identifier and creation time where available, recorded and observed startup/runtime state, outstanding reverse intent and names of changed configuration fields. A changed verified running process identity is visible. Final journal observations detect concurrent record changes. Current administrator status is descriptive; executing recovery requires administrator access, separate confirmation, and a fresh operation-level preflight. The review never submits an SCM change or writes journal markers.

## Configured service triggers

Choose **Trigger details** on any named service to open an explicit local read-only report of configured start and stop triggers. Manual-start services can start in response to Windows events. The report shows the action code, trigger type, subtype GUID, condition data item count and observation time. Recognized Windows types and subtype GUIDs are labeled; unknown codes and GUIDs remain visible as returned. Trigger condition contents such as endpoint or user information are omitted. An empty successful result is distinct from an unavailable or cancelled query.

The report uses `QueryServiceConfig2W` and `SERVICE_CONFIG_TRIGGER_INFO` through a service handle with query permission. Native pointers, row counts and data extents are checked inside the documented 8 KiB buffer before reading metadata. Cancellation is cooperative. The actual trigger configuration is read independently from current service state. [Service trigger events](https://learn.microsoft.com/en-us/windows/win32/services/service-trigger-events) · [SERVICE_TRIGGER](https://learn.microsoft.com/en-us/windows/win32/api/winsvc/ns-winsvc-service_trigger).

## Configured failure recovery policy

Choose **Failure policy** on a named service to read the SCM recovery configuration independently from its current service state. The report lists the configured reset interval, ordered failure actions, numeric action codes and delays, and the separate flag for actions on non-crash failures. It distinguishes an available empty action list from missing or partial provider data. When a command or reboot message is configured, the report indicates its presence without showing its contents.

The engine uses two bounded query-only `QueryServiceConfig2W` calls for `SERVICE_CONFIG_FAILURE_ACTIONS` and `SERVICE_CONFIG_FAILURE_ACTIONS_FLAG`. Native pointer extents, array sizes and string termination are checked before metadata is reported. The report observes configured recovery behavior; it does not run commands or initiate service recovery. [SERVICE_FAILURE_ACTIONS](https://learn.microsoft.com/en-us/windows/win32/api/winsvc/ns-winsvc-service_failure_actionsw) · [SERVICE_FAILURE_ACTIONS_FLAG](https://learn.microsoft.com/en-us/windows/win32/api/winsvc/ns-winsvc-service_failure_actions_flag) · [SC_ACTION](https://learn.microsoft.com/en-us/windows/win32/api/winsvc/ns-winsvc-sc_action).
