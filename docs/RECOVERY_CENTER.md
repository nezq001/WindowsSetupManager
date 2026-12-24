# Recovery Center overview

Winquora's Recovery page includes a cross-module read-only journal overview. The existing profile undo, individual-setting undo and Windows recovery entry points remain available. Navigation links open the originating Drivers, Startup, Services or Storage cleanup module for the module's own preview and recovery checks.

## Journal sources

- **Profiles and settings:** ProfileEngine.History indicates whether profile history is present. UndoableKeys identifies settings in the latest unfinished transaction. The overview lists these as candidates, while the existing profile section displays the historical transaction transcript. The overview does not infer the number of historical profile transactions or inspect setting values.
- **Drivers:** DriverJournal.Records evaluates the active driver and device condition against recorded operations. A rollback observation allows review when the journal reports RollbackAvailable. Drift appears as a conflict, missing observations as unavailable, and pending restart or uncertain observations as requiring review. Superseded records are historical. An observed completed rollback is reported separately from rollback candidates. The Drivers module rechecks the device, available original package and any backup before applying recovery.
- **Startup:** StartupManager.List contributes current-user Run registrations with saved backups. A disabled registration offers rollback review, the original registration already present offers finalization review, and a replacement registration is a conflict.
- **Services:** ServiceManager.List contributes saved startup-mode and runtime-state transactions. The overview distinguishes original-state finalization, verified target rollback review, missing or inaccessible configuration, conflict, pending transition and unverified target. It also recognizes recovery interlocks and unavailable prerequisites. An unverified target or inverse service request requires restoring the original configuration or state through Windows Services before finalizing in Winquora. New service journals contribute their recorded creation time. Legacy entries have an unavailable creation time.
- **Storage cleanup:** StorageCleanup.History contributes the existing history reconciliation results. Restorable file backups and restored-file archive release reviews are separate statuses. Conflicting files, inaccessible archives, unresolved releases and orphan archives require manual review. When the original volume is unavailable, the overview identifies that volume separately and the retained archive can still be verified. Released archives are historical completed entries. An orphan archive with no readable session is displayed as an observation, outside the recorded-transaction count. Explicit restore and release operations repeat their own full verification. Restore shows progress and can be canceled during verification and staging.

Provider errors are isolated by module. The overview identifies unavailable and partially read sources, rather than silently reporting an empty history. Profile history and profile rollback candidates are retrieved independently. Observations may change after a read and the module's existing recovery operation performs its own checks.

## Interaction

The overview runs journal reads asynchronously, offers cancellation between providers and service inventory records, and ignores results from an older page revision. Individual module reads may need to finish before cancellation takes effect. Per-module status counts distinguish completed journal entries, recorded history, candidates, rollback review, finalization review, archive review, conflicts and unavailable observations. Details are paginated at eight entries per section.

The overview presents recovery availability for review. Profile candidates are based on a journal, not a current-value comparison. Driver, service and cleanup operations retain their existing installation, session, permission and validation requirements. The Recovery Center does not automatically perform rollback or archive release.

## Local recovery status report

The **Save recovery status report** button opens a file selection dialog. The user selects a text file location and confirms saving. The default report contains localized observations, per-module status counts, safe transaction identifiers, timestamps and generic recovery guidance. UI-only startup registration names, driver and device display/instance identifiers, storage filenames, raw startup command lines and arguments, service paths and accounts, hashes, raw provider exception messages and raw profile history text are omitted.

The optional **Include recorded local file paths** checkbox is unchecked initially. Selecting it includes drive-qualified recorded cleanup original/archive paths, driver backup paths and recorded Startup folder original/quarantine paths in the report. UNC paths, alternate stream syntax and control characters are excluded. The overview does not inspect optional path contents for export, and the report is written only to the selected location.

## Verification

RecoveryOverviewTests provides fake independent journal providers. Cases cover profile candidate/history separation, completed records, driver verified observations and conflict, startup backups, service runtime interlocks and unverified/unknown observations, cleanup archive-vs-restore review and orphan entries, provider failure isolation, cancellation and report privacy with and without explicit path inclusion. The test suite invokes neither module mutations nor real journal providers. Existing module-specific tests remain responsible for their rollback behavior.

## Windows System Restore

The Recovery page also contains the independent [Windows restore point card](SYSTEM_RESTORE.md). Its inventory and creation results have local UI scope. Creating a point requires an administrator Windows client, explicit confirmation of a unique plan, and an exact new provider record to establish success. Winquora's per-operation journals and file archives continue to support targeted recovery.
