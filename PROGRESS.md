# Development progress

## 0.1.0-alpha.10 — development preview

- Owner approved provisional brand Winquora and deferred permanent renaming pending trademark resolution. Existing repository, program identity, data and broker remain compatible.
- Updated WPF themes, adaptive navigation, motion policy, welcome scenario/language, status, icons and installer branding; actual screenshots in `docs/screenshots`.
- Added real local assessment with device problems, security, startup, storage and offline update cache results plus review actions.
- Added tweak filtering and persisted favorites, current-user Run startup backup and restoration, and 17 optional AppX entries with identity and removal checks.
- Preserved alpha.9 reversible 20-setting profiles and existing Driver Center unified queue, signed package validation, prerequisites, backup and rollback.
- Local packaging, isolated tests, UI and read-only engine smoke passed. Refer to [TEST_RESULTS.md](TEST_RESULTS.md) and [NEXT_ACTIONS.md](NEXT_ACTIONS.md) for release evidence and continuation.

The repository is the authoritative continuation point. No background development is assumed after the active session.

Release `v0.1.0-alpha.10` published as a prerelease. The hosted build and publishing pipeline succeeded and both downloaded binary assets passed SHA-256 verification. [Release](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.10) · [CI](https://github.com/nezq001/WindowsSetupManager/actions/runs/51445934946).

## 0.1.0-alpha.11 — in development

Owner requested autonomous development through 07:00 MSK (04:00 UTC on 24 December 2026), focused on reversible Windows service management and disk cleanup. All actual host data, settings and device bindings remain untouched during engineering; tests use uniquely named isolated fixtures or disposable GitHub-hosted Windows.

- Upgraded and pinned official Node 24 GitHub Actions, disabled persisted checkout credentials, added hosted read-only engine/UI smoke. Baseline workflow [51448003686](https://github.com/nezq001/WindowsSetupManager/actions/runs/51448003686) passed.
- New maintenance modules in progress: conservative service startup configuration and recovery, explicit file selection with compressed verified backups, history, rollback, and cancellable operation UI.
- Added explicit read-only large-file analysis for a selected local folder. 11 isolated metadata/bounds/cancellation checks passed.
- Next: integrate all new test suites, review native handles and journals, verify entire UI and release pipeline, publish only after success.

Alpha.11 candidate implemented and verified locally (32 service checks, 22 cleanup checks, 11 large-file checks, all 17 UI pages and 12 read-only diagnostic reports). Real screenshots and bilingual instructions are included. Hosted native service fixture and release publishing are pending the candidate commit.

The first hosted alpha.11 candidate was held back by the storage fixture ownership check. The token default-owner handling was corrected and the local suite reverified; the next hosted run will verify this on Windows Server.

Alpha.11 was published successfully after the hosted retry. Both release assets downloaded and passed SHA-256 verification; the disposable runner's real service startup-mode rollback test passed. The owner PC remained unchanged outside isolated development fixtures. [Release](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.11) · [CI](https://github.com/nezq001/WindowsSetupManager/actions/runs/51451797822).

## 0.1.0-alpha.12 — in development

Continuing the owner-directed session with bounded service runtime start/stop and recoverable state journal, verified release of redundant archives only after finalized restoration, storage volume overview and folder-level metadata aggregation. Source work remains isolated from actual owner-PC system operations. Next checkpoint will record integrated tests and release status.

Alpha.12 candidate integration verified locally. New runtime journal and start/stop operations, selected archive release after restoration, volume overview and folder aggregation are implemented. The five maintenance-related test groups produced 193 PASS checks; all 17 UI pages, 12 engine report sections and installer/portable packaging passed. The next CI run will verify the actual disposable service and isolated standard-user public cleanup path.

Alpha.12 published successfully after verifying the standard-user fixture launcher. Native service runtime start/stop and both rollback directions passed on the disposable runner. Public storage cleanup, restoration and release of a verified redundant archive passed under the isolated standard-user account. Both downloaded release assets passed SHA-256. [Release](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.12) · [CI](https://github.com/nezq001/WindowsSetupManager/actions/runs/51455809704).

## 0.1.0-alpha.13 — in development

Working on actual cleanup progress and low-headroom safeguards, narrow Explorer thumbnail cache support, reparse fixture coverage, consolidated read-only recovery overview and explicit local reports. The profile journal read-only operations now avoid creating history directories or lock files. Extending the hosted acceptance lab with the elevated cleanup denial, standard-user thumbnail restoration and isolated real HKCU Run restoration. All user-PC system operations remain disabled during testing.

Alpha.13 candidate locally verified: 228 maintenance assertions, three noncreating profile-history checks, all 17 UI sections and 12 diagnostic reports. Two symlink creation cases require elevated CI and were explicitly skipped locally. Integration includes progress/headroom/thumbnail cleanup, recovery overview with privacy-preserving local report export, and expanded guarded standard-user acceptance. The hosted release pipeline must verify remaining lab cases and screenshot.

Alpha.13 passed the full hosted release pipeline and was published. The runner verified file and directory reparse exclusions, actual elevated cleanup refusal, standard-user thumbnail restore and exact isolated HKCU Run recovery, plus existing service runtime and cleanup labs. Both downloaded release assets matched SHA-256. An actual hosted recovery screenshot was inspected and added to documentation. [Release](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.13) · [CI](https://github.com/nezq001/WindowsSetupManager/actions/runs/51458537029).

## 0.1.0-alpha.14 — in development

Work continues on explicit read-only per-volume filesystem inspection, cancellable and coalesced storage journal reads with visible corrupt-record status, and an independent hosted maintenance regression campaign. Stress workflow [51458897705](https://github.com/nezq001/WindowsSetupManager/actions/runs/51458897705) was dispatched for 20 repeated isolated suites. Later safety work will evaluate a separate-volume backup destination and historical state portability.

The independent alpha.13 maintenance regression campaign completed successfully: 20 consecutive suites, 9,360 explicit PASS lines (plus 40 suite-summary lines), no symbolic-link fixture skips. Downloaded logs confirmed all iteration counts. [CI campaign](https://github.com/nezq001/WindowsSetupManager/actions/runs/51458897705).

Alpha.14 integrated locally: core and broker tests emitted 539 PASS lines; two symbolic link fixture cases were skipped locally due to privilege. All 17 UI pages and 12 read-only engine reports passed. Installer compiled; portable packaging succeeded on a separate retry after a transient application executable lock. No owner-system mutations were performed. The release gate includes the native read-only filesystem lab on a disposable hosted runner.

Alpha.14 was published and both assets verified against the published SHA-256 manifest. Native CHKDSK completed with exit code 0 and after-exit volume identity confirmation. A second independent stress campaign completed 20 consecutive suites (10,760 explicit PASS lines, no skipped symlink fixtures); the normal-user cleanup lab also passed with the fixture executable's outbound networking blocked. [Release](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.14) · [CI](https://github.com/nezq001/WindowsSetupManager/actions/runs/51460858991) · [Stress](https://github.com/nezq001/WindowsSetupManager/actions/runs/51461101335).

## 0.1.0-alpha.15 — in development

Developing an explicitly selected fixed NTFS archive volume with recorded GUID/serial, a protected per-user folder and a local durable journal. Source and backup space are shown independently; an unavailable archive volume blocks fallback and automatic actions. Safety review found startup journals lacked verified-target evidence and restore calls did not bind the approved current state. The next release adds a new verified startup journal schema, conservative legacy handling, bound restore intent and fresh dependency/configuration checks. Planned native tests use a newly created disposable VHD exclusively on GitHub-hosted Windows, with disconnection and remount verification. No configuration, current data, or drivers on the owner's PC are modified.

Hosted VHD capability probe [51462120103](https://github.com/nezq001/WindowsSetupManager/actions/runs/51462120103) verified creation of a new 192 MiB image, its fixed NTFS partition, disconnection and reattachment at a different drive letter. Five additional core test suites passed with the corrected explicit-PASS counter. The alpha.15 native alternate-volume test will use that fixture under a fresh standard-user account, while local tests use synthetic volume mappings and isolated files.

Alpha.15 candidate verified locally: 648 explicit PASS lines, including 208 service and 88 cleanup checks, all 17 bilingual UI pages, 12 read-only diagnostic reports, native lab compilation, installer and portable packing. The reflection-based vendor archive test now runs in an isolated child PowerShell process so it releases the compiled executable before packaging. The hosted acceptance gate must verify separate-volume disconnection, reattachment and restoration; the release remains pending until CI passes.

The first hosted alpha.15 candidate passed the build, diagnostics, UI, native service and standard-user cleanup checks, but the alternate-volume fixture rejected its profile because its launcher copied the elevated runner's environment into the new account. The runner was held back before publication. The launcher now uses the isolated account's environment, verifies its own profile as before and receives an explicit hosted-fixture marker from the guarded parent. The VHD test remains a release gate. [First run](https://github.com/nezq001/WindowsSetupManager/actions/runs/51464035368).

The second alpha.15 hosted candidate [51464563449](https://github.com/nezq001/WindowsSetupManager/actions/runs/51464563449) confirmed the corrected isolated profile, read-only discovery and exact external-volume preview. The selected incompressible fixture then failed the actual removal/accounting assertion. The release remained gated; the next attempt prints the isolated operation state and accounting details to identify the native path failure.

## Alpha.16 parallel development checkpoint

The physical-disk health provider and selected-service SCM event diagnostics are implemented in the working tree while alpha.15 remains gated by the real VHD test. The new disk provider passed 23 synthetic checks, and a read-only native observation returned three complete disk metadata rows with no associated reliability counter rows. The selected-service event reader passed 31 synthetic checks and a counts-only native read reviewed 50 records with no exact matches for the EventLog service. An integrated UI fixture build and smoke passed, including manual health check, cancellation, partial status and counter availability. Final integration, hosted screenshot, complete tests and publication remain pending. Owner data and system settings are untouched by these read-only probes.

The third alpha.15 hosted run [51465080971](https://github.com/nezq001/WindowsSetupManager/actions/runs/51465080971) confirmed that the denied alternate-volume operation retained its original source (RemovedBytes=0, State=Skipped). The engine now reports the precise failing stage and Win32/HRESULT code, preserves the first failure even if incomplete archive cleanup fails, and leaves preparation evidence for unresolved copies. The isolated cleanup suite passed 91 checks, including injected access denial, unavailable owned-handle cleanup and real GUID-native file operations confined to a same-volume test directory. The native VHD gate remains enabled.

The fourth hosted candidate [51466437736](https://github.com/nezq001/WindowsSetupManager/actions/runs/51466437736) located the denial precisely at native external archive creation (Win32 error 5). The original remained present and no archive was reported. External archive creation now supplies an explicit protected current-user file descriptor on the exact GUID path, with private ownership and unchanged ACL verified before compression and again immediately before source deletion. The isolated suite reached 92 storage checks and the complete working-tree suite emitted 706 PASS lines. The hosted lab has an additional disposable DOS-path create/read-write/delete-on-close diagnostic if native creation fails again. No production path fallback or ACL widening was introduced.

The fifth hosted candidate [51467321212](https://github.com/nezq001/WindowsSetupManager/actions/runs/51467321212) still received Win32 5 from private native archive creation. An independent ordinary DOS-path read/write/delete-on-close probe in the same fixture folder also received access denied, pointing to fixture volume access rather than the GUID path. The next isolated VHD fixture explicitly grants the disposable account Modify access on its newly created volume root without inheritance. Winquora's protected per-user directory and archive validation remain mandatory. If denied again, the lab reports ordinary creation and exact owned-file deletion independently.

The sixth hosted candidate [51467907079](https://github.com/nezq001/WindowsSetupManager/actions/runs/51467907079) still received access denied on ordinary DOS CreateNew with no delete-on-close flag, despite the disposable user's Modify permission at the VHD root. The next fixture explicitly sets the VHD attachment user filter to SYSTEM, Administrators and the isolated account, and independently verifies lifecycle of a small owned file in a protected temporary folder before invoking Winquora. This isolates the attachment policy from the application's archive permissions. The release stays gated.

Alpha.15 published successfully from [source run 51468448600](https://github.com/nezq001/WindowsSetupManager/actions/runs/51468448600). Setting the explicit disposable VHD attachment user filter resolved the fixture's write restriction. The actual standard-user test archived an incompressible 65,536-byte fixture into a 65,574-byte protected archive on another NTFS volume, preserved an unavailable journal during disconnection, resolved the same volume at a changed drive letter, restored identical bytes and released the redundant archive. Native startup and runtime service recovery labs also passed. Both release files were downloaded and matched SHA-256. [Release](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.15). A new 20-repeat hosted stress campaign [51468868041](https://github.com/nezq001/WindowsSetupManager/actions/runs/51468868041) has started.

## 0.1.0-alpha.16 release integration

The new physical-disk health and selected-service event diagnostics are integrated into the alpha.16 preview. Final versioned packaging, local tests and hosted native read-only verification, UI screenshot and existing maintenance gates are in progress.

Alpha.16 versioned local build completed with 706 explicit PASS lines, installer version 0.1.0-alpha.16 and a portable executable entry matching the build artifact SHA-256. All 17 bilingual UI pages and 12 read-only reports passed again, including the two native diagnostics. Hosted release and screenshot verification are next.

Alpha.15 repeated hosted regression passed 20 consecutive suites with 651 explicit PASS lines each (13,020 total), no skipped fixture cases, and the normal-user cleanup lab under the fixture-only outbound deny rule. [CI](https://github.com/nezq001/WindowsSetupManager/actions/runs/51468868041).

Alpha.16 published successfully after [CI 51469194520](https://github.com/nezq001/WindowsSetupManager/actions/runs/51469194520). Native hosted diagnostics returned two physical disks, each with an associated reliability counter object, and a completed SCM event scan. Both release assets matched SHA-256. The actual hosted UI screenshot with synthetic provider fixtures was inspected and added to documentation. [Release](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.16).

## Alpha.17 in development

The cleanup engine and UI are gaining explicit category selection, cancellable alternate-volume discovery, cancellable read-only archive verification and cancellable transaction lock waiting. The service view will add a bounded graph of existing dependency observations. A strengthened native VHD lab now introduces a different volume at the original drive letter containing an exact byte copy of the synthetic archive, verifies rejection, then remounts the recorded original volume for restoration. All new native mutation tests remain guarded hosted-only.

Alpha.16 repeated hosted regression completed successfully. The 20 suites emitted 14,100 explicit PASS lines with no skipped fixtures. The enhanced real VHD test verified rejection of a byte-identical lookalike archive on a different volume occupying the original drive letter, then successful restoration on the recorded volume at a new letter. [CI](https://github.com/nezq001/WindowsSetupManager/actions/runs/51469997766).

Alpha.17 versioned local build finished with 760 explicit PASS lines, including 116 storage cleanup and 30 service dependency checks. All 17 bilingual UI pages, 12 read-only reports, installer and portable verification passed. Hosted release gate repeats standard-user alternate-volume cleanup, byte-identical replacement-volume rejection and verified remount recovery.

Added a manual hosted maintenance compatibility matrix for Windows Server runner images windows-2022 and windows-2025. Both run the isolated suites, read-only reports and UI smoke, native service and standard-user cleanup recovery, the replacement-volume VHD test, read-only filesystem check and disposable installer acceptance. The matrix extends Windows API coverage independently of the preview publication gate. It uses GitHub standard public-repository runners and does not substitute for a separate Windows 11 Home/Pro hardware laboratory.

Alpha.17 published after successful [CI 51470977702](https://github.com/nezq001/WindowsSetupManager/actions/runs/51470977702). Native replacement-volume rejection and remount recovery passed again, and both release assets matched SHA-256. [Release](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.17).

The first cross-version maintenance matrix [51471254343](https://github.com/nezq001/WindowsSetupManager/actions/runs/51471254343) passed the complete Windows Server 2025 job. Windows Server 2022 stopped during build because its system tar lacks the archive's LZMA codec. The extractor bootstrap now falls back to the existing installed Program Files 7-Zip on such build hosts while preserving all pinned upstream/input/output hashes. The Windows 2022 matrix tests the portable package and APIs, since the published installer requires Windows build 22000 or above. Installer acceptance remains exercised on Windows 2025. The corrected matrix will be repeated.

## Alpha.18 in development

Adding explicit read-only selected-backup integrity verification, raw compressed archive SHA-256 enforcement during restore when recorded, exact held archive identity and metadata checks, and creation timestamps for new service recovery journals. Legacy records remain supported.

Alpha.17 repeated regression passed 20 consecutive suites (15,180 explicit PASS lines, no skipped fixtures). The corrected compatibility matrix passed both Windows Server 2022 and 2025 jobs, including the 2022 build-host 7-Zip fallback with pinned hashes, real replacement-VHD recovery on both versions, portable package startup and 2025 installer acceptance. [Stress](https://github.com/nezq001/WindowsSetupManager/actions/runs/51471860888) · [Matrix](https://github.com/nezq001/WindowsSetupManager/actions/runs/51471856084).

Alpha.18 versioned local build and packaging passed with 817 explicit PASS lines (138 storage cleanup, 242 service checks), all 17 bilingual UI pages, 12 read-only reports and compiled hosted lab extensions. The prerelease gate adds the real archive verification/header tamper test and startup/runtime recovery across separate processes. Owner-system mutation paths remain confined to disposable hosted runners.

## Alpha.18 published and alpha.19 in development

The [alpha.18 prerelease](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.18) passed [its hosted release gate](https://github.com/nezq001/WindowsSetupManager/actions/runs/51472807204) and both downloaded packages matched SHA-256. The alpha.19 candidate adds an explicit stricter age threshold for cleanup and a fresh read-only service recovery readiness review. The new bounded System storage-event report passed 18 isolated checks plus a native read-only probe (7 reviewed, 7 matched, completed with full metadata; event contents were kept local). No owner system actions ran. Integrated alpha.19 tests and publishing remain pending.

Alpha.18 passed the independent repeat campaign (20 × 816 explicit PASS = 16,320, no skips) and the full Windows Server 2022/2025 hosted compatibility matrix. Both campaigns used the released source; downloaded logs and both checksum manifests were inspected.

## Alpha.19 published, cross-release cleanup validation and alpha.20 development

The [alpha.19 release](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.19) passed its complete hosted pipeline and both downloaded assets match SHA-256. Independent [legacy archive acceptance](https://github.com/nezq001/WindowsSetupManager/actions/runs/51474879790) confirmed actual alpha.11 and alpha.15 published archives can be reopened and recovered byte-for-byte with exact NTFS timestamps in the candidate. Alpha.20 is implementing persistent exact-path cleanup exclusions with stale-preview protection and explicit management, and a read-only SCM trigger viewer. A [Windows 11 ARM64 client probe](https://github.com/nezq001/WindowsSetupManager/actions/runs/51475291268) was started to evaluate x64 emulation and System Restore provider availability without touching the owner's PC.

The released alpha.19 passed 20 repeated suites (17,400 explicit PASS, zero skips). The first real Windows 11 ARM64 client probe verified build 26200, readable System Restore WMI inventory with zero rows, and the maintenance checks under x64 emulation. It exposed a driver-model test tied to native x64 architecture; the separate client maintenance suite preserves the original x64 CI gate. The subsequent client capability and published legacy service journal acceptance jobs are in progress.

Alpha.20 local candidate passed full packaging, 927 explicit PASS lines, all 17 bilingual UI pages and all 12 read-only diagnostic sections. The legacy service journal matrix passed all jobs. The independent disposable Windows 11 client System Restore capability job also verified creation of one exact restore point. A direct Winquora creation engine is staged separately for alpha.21; only isolated synthetic tests have run against that engine so far.

## Alpha.20 published and client validation completed

The [alpha.20 prerelease](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.20) passed the complete hosted gate and both downloaded packages match SHA-256. The Windows 11 ARM64 follow-up additionally passed 631 maintenance checks with zero skips, all 17 bilingual UI pages and 12 read-only diagnostics using x64 emulation. The published legacy journal upgrade matrix proved byte/timestamp recovery and verified SCM restoration across versions. Alpha.21 will add a direct approved Winquora restore-point creation with actual native Windows 11 acceptance before publication, and a read-only session archive integrity review.

Alpha.20 repeated hosted regression is complete (20 × 926 explicit PASS = 18,520, no skips), as is the Windows Server 2022/2025 compatibility matrix. The next candidate additionally hardens external exclusion changes during the archive-preparation window and strict canonical exclusion record decoding, based on concrete independent audit fixtures.

Alpha.21 actual Windows 11 ARM64 native maintenance and five-job cross-release upgrade acceptance passed, including strict alpha.20 exclusion compatibility. Publication is still gated because two direct client System Restore checks returned success with zero verified points (initial and diagnostic rerun). Source d28af21 adds bounded read-only verification and an isolated lab readiness delay; the next native gate will determine whether the provider confirms the new point. The last published and verified version remains alpha.20 until that requirement passes.

## Alpha.21 published; alpha.22 integrated candidate

The [alpha.21 release](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.21) is published after the third mandatory client gate confirmed actual public System Restore creation, exact new ID/readback, consumed-plan rejection and unchanged frequency policy on a disposable Windows 11 ARM64 client. Both downloaded packages match SHA-256. The real screenshot of the synthetic recovery card was inspected. Alpha.22 passed complete local build/packaging (1,032 explicit PASS), both UI languages and read-only native diagnostic probes. Native release acceptance remains pending.

## Alpha.22 published and alpha.23 development

Alpha.22 passed the primary release gate and repeated actual Windows 11 ARM64 client maintenance acceptance. Both released assets match SHA-256. The observed native failure policy and TRIM results were valid on the x64 Server and Windows 11 client runners. Alpha.21 repeated stress passed 19,700 explicit checks and both Server compatibility jobs. Alpha.23 adds detailed preview search/sorting with selection visibility, read-only disk layout extents, stricter Run journal integrity, and the original TZ current-user Startup Folder reversible manager. Native owner startup modifications remain excluded from all development tests.

Alpha.22 passed 20 × 1,031 explicit PASS checks (20,620 total, no skips) and the Windows Server 2022/2025 matrix. Alpha.23 candidate passed local integrated build, packaging, all UI pages, diagnostics and 1,103 explicit PASS checks. Independent review identified an external destination reparse race and unverifiable orphan metadata counting; the final implementation uses pinned-directory native no-replace rename and verified journal classification. The isolated fixture actually created an in-place junction and rejected the redirect while retaining the shortcut and untouched sentinel. The hosted standard-user startup disable/restore cross-process fixture and native client/x64 release acceptance remain pending.

## Alpha.23 published; alpha.24 recovery hardening

The first alpha.23 acceptance runs held publication when Windows re-inherited access rules during native Startup Folder renames. The replacement v2 journal retains exact original and parent security evidence, verifies compatible held ACL and records its observation, and restores and verifies the exact original inherited descriptor before completion. The [alpha.23 release](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.23) passed [native x64 and mandatory client restore-point acceptance](https://github.com/nezq001/WindowsSetupManager/actions/runs/51486222660), with cross-process standard-user shortcut disable, conflict refusal, restoration, exact bytes, times and original ACL. Both downloaded packages match SHA-256. The [hosted screenshot](docs/screenshots/startup-folder-light.png) shows synthetic entries. Additional Windows 11 client, stress and Server compatibility runs are underway.

Alpha.24 integrates scheduled task startup inventory, a read-only native NTFS dirty-flag query, explicit completion of interrupted cleanup restoration, distinction for a subsequently missing restored original, strict legacy-compatible cleanup/service journal reading, and own-process-only runtime service control. The first integrated local regression passed 1,177 explicit checks. The current PC remains untouched outside isolated development fixtures and read-only observations; release acceptance will use guarded disposable Windows runners.

## Alpha.24 published; alpha.25 expanded diagnostics

The [alpha.24 prerelease](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.24) passed the [full x64 and Windows 11 restore gate](https://github.com/nezq001/WindowsSetupManager/actions/runs/51487397100). Downloaded binary hashes matched. Native hidden disabled Task Scheduler fixture XML and execution observations remained unchanged. The exact NTFS dirty flag returned a valid DWORD. The five-job old-release upgrade matrix, Windows 11 ARM64 client maintenance, 20 × 1,180 regression checks and Server 2022/2025 compatibility passed.

Alpha.25 adds explicitly opt-in old application minidump cleanup with exact preview, private compressed backup and restore. Its core tests also verify the structured DISM diagnostic-only lifecycle and SFC fixed verification command without invoking either on the owner PC. The first integrated regression passed 1,240 explicit PASS lines and all bilingual UI pages. The new native repair diagnostic gate runs on disposable hosted Windows before publication.

## Alpha.25 published; alpha.26 durable recovery and storage analysis

The [alpha.25 prerelease](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.25) passed the full [release gate](https://github.com/nezq001/WindowsSetupManager/actions/runs/51490457250) following a launcher-evidence correction for the alternate-credential standard-user lab. The released packages were downloaded and checked. Actual public crash dump cleanup/backup/restore, DISM flags-only and full scan, SFC /verifyonly and mandatory client restore point all passed. The [Windows 11 ARM64 probe](https://github.com/nezq001/WindowsSetupManager/actions/runs/51490456896) passed the actual native maintenance and repair diagnostics. The [integrity card screenshot](docs/screenshots/integrity-light.png) is explicitly synthetic fixture data.

Alpha.26 strengthens large-file metadata scans with handle-relative native directory enumeration and attribute-only opens, exact volume and path identity, observed file allocation/coverage and multi-linked path counts. Cleanup plan export uses the same reviewed selection. Private records use native relative create, durable staging, readback and no-replace publication. Explicit recovery of legacy empty markers, missing-parent reporting and SFC uncertain-exit interlock are integrated. The first full regression including marker tests passed 1,268 explicit checks. Published alpha.23/24 upgrade fixtures for actual legacy Startup Folder and torn cleanup markers are compile-verified and queued for hosted acceptance.

## Alpha.26 published; alpha.27 executable identity inspection

The [alpha.26 prerelease](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.26) passed the [release gate](https://github.com/nezq001/WindowsSetupManager/actions/runs/51493076572), Windows 11 native maintenance and the seven-job upgrade matrix. Both downloaded assets passed independent SHA-256 verification. Alpha.27 adds a user-requested Authenticode inspection of directly identified local executables from service, Run and task views. It reports the verified embedded signer using the local Windows trust result. Native verification is tested on disposable hosted Windows.

Alpha.28 ties cleanup candidates and new journals to the original volume GUID independently of the backup destination. Restore stages and publishes a new file through a verified pinned parent directory, verifies inherited permissions and restores timestamps after the native rename. A replaced source volume retains a verifiable archive and blocks writes. The local tests exercised an actual synthetic in-place junction, a collision after staging, source volume mismatch and legacy journal compatibility.

The verified [alpha.27 prerelease](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.27) is published from its exact hosted artifacts with independently verified release hashes. Alpha.29 extends rollback cancellation through archive verification and preparation, and reports the running phase in the restore dialog. A published original continues to the verified completion marker, while a cancelled preparation removes its exact temporary file.

The [alpha.28 prerelease](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.28) passed all required gates, the expanded older-release upgrade matrix, Windows 11 ARM64 native maintenance, Server compatibility and 25,900 repeated checks. Both released package hashes match. Alpha.29 now has actual x64 and ARM64 standard-user evidence for cancel-before and cancel-after publication.

Alpha.30 creates new root-relative archive handles in the pinned private backup directory and verifies the exact empty file and protected file ACL before compressing any source data. The original is still removed only after the full archive and journal verification. An isolated native in-place archive-root junction and a late filename collision were rejected.

The [alpha.29 prerelease](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.29) passed every release gate. Both retrieved artifacts match their SHA-256 manifest. The archived x64 and Windows 11 ARM64 logs show cancellation before publication kept the backup and cancellation after publication let the exact original reach a durable completion record. Twenty repeated suites and both Windows Server compatibility jobs succeeded.

The [alpha.30 prerelease](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.30) passed the x64 release pipeline, Windows 11 ARM64 diagnostics, the nine-job published upgrade matrix and both Server compatibility jobs. Verified archives on both local destinations were explicitly private under the actual fixture account. Twenty repeated suites passed 26,180 checks with no skips. Both official release hashes matched after download. The [cleanup preview](docs/screenshots/storage-cleanup-preview-light.png) is a visually reviewed capture of synthetic selection on hosted Windows.

A manual published-package workflow now pins both approved hashes before launching the official installer and portable application on a disposable Windows 11 ARM64 client. The existing x64 build-based installer verification still compares the installed and portable components with their build artifacts.

[Published alpha.30 client verification](https://github.com/nezq001/WindowsSetupManager/actions/runs/51501840299) passed on Windows 11 ARM64 build 26200 with official release artifacts. The installer, uninstaller and portable UI were exercised under x64 emulation. The workflow also accepts an independently pinned previous installer for an in-place upgrade with an isolated local data fixture.

The [published in-place upgrade](https://github.com/nezq001/WindowsSetupManager/actions/runs/51502242991) successfully moved Windows 11 ARM64 from alpha.29 to alpha.30, launched the installed and portable application under x64 emulation, and verified the isolated local data fixture after upgrade and uninstall. The owner's workstation was used for source changes, synthetic local tests and read-only diagnostics. Actual service changes, data cleanup, installer execution and Windows restore-point creation were exercised on disposable hosted Windows.

The [exact published executable](https://github.com/nezq001/WindowsSetupManager/actions/runs/51502793986) passed the 17-page bilingual UI suite on Windows 11 ARM64 following a second installer upgrade and data-preservation check. The published source and the current main branch contain the same application code. Subsequent commits add automated acceptance and documentation.
