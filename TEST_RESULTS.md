# Test results

## Winquora 1.1.0 release preparation

Application sources at [61c05a9](https://github.com/nezq001/WindowsSetupManager/commit/61c05a9af3a2b566d1aa30fef8022ff5bb66163c). The production signing identity has yet to be provisioned. Version 1.1.1 is a disposable test target only.

| Evidence | Result |
|---|---|
| [Native Windows 11 Enterprise LTSC Evaluation x64, build 26100](https://github.com/nezq001/WindowsSetupManager/actions/runs/51643971434) | KVM guest with Secure Boot and TPM. Installed published 1.0.0, launched Portable 1.1.0 and installed signed 1.1.0 over 1.0.0. A simulated HTTP 403 did not suppress the next startup check. After approval, the updater fetched two CMS manifests and both installers, installed 1.1.1 and restored 1.1.0 after the server stopped. Verified UI responsiveness, language preference, versions and certificate identity of the UI, broker and helper at each signed stage. |
| [Signature and desktop tests](https://github.com/nezq001/WindowsSetupManager/actions/runs/51644289535) | Windows Server with SDK signing. Live GitHub release queries and checksum download. Rejected wrong signer roles, modified assets and damaged backup. Locked files did not replace the recovery record. A forced post-install mismatch triggered automatic recovery. |
| [Windows build](https://github.com/nezq001/WindowsSetupManager/actions/runs/51644800537) | Compilation, automated checks, Setup and Portable packaging, UI and removal checks passed. |
| [Second native Windows 11 x64 guest](https://github.com/nezq001/WindowsSetupManager/actions/runs/51644149139) | Clean installation and offline launch of both ordinary 1.1.0 packages passed. Driver Center updated two virtual network adapters together, verified active drivers after restart and verified rollback after another restart. |

The first native run could not read the updater exit code after the process terminated. The harness now holds the process handle before acknowledging completion. The successful rerun also exercises the network retry fix. The signed tests use temporary certificates and a local HTTPS origin for unpublished versions. The Windows 11 guest uses Set-AuthenticodeSignature. Interactive UAC under a standard account, production timestamps and distribution of actual signed releases through GitHub remain unverified.

The [unsigned CI package pair](https://github.com/nezq001/WindowsSetupManager/actions/runs/51644149139) is separate from the temporary signed builds. The following SHA-256 values were checked against the archive and its checksum file. They must be regenerated after production signing.

| CI package | SHA-256 |
|---|---|
| Setup | `c0b8c9e4e4b7bf31e4858e2d8aaac3fdcfafc464ab1e1ab951c6b4b4183e538d` |
| Portable | `9448d1545d476b0e188394037f3f29daae7fecbf4cad19b90bc8001909f40003` |

## Winquora 1.0.0

[GitHub release](https://github.com/nezq001/WindowsSetupManager/releases/tag/v1.0.0) from `763f31f573d038bd44f287d54abb7af1eacd2330`. The files were taken from the [Windows 11 x64 lab build](https://github.com/nezq001/WindowsSetupManager/actions/runs/51637781339) and matched the GitHub asset digests. Both packages started offline on a clean Windows 11 Enterprise LTSC evaluation guest, build 26100. Application publisher signing is unavailable.

| Package | SHA-256 |
|---|---|
| Setup | `389fe014957d5908b458704dea38c7e0d32fb1bd8317677854378226c9b4fe4f` |
| Portable | `3d9dc2889a68e334ae53553e72d8eef520228d5e9807824353f73303414820e0` |

Both NetKVM catalogs had valid Microsoft Windows Hardware Compatibility Publisher signatures. Two separate VirtIO Net instances used one verified backup batch, `8b1e08a9-6b8a-4b8f-b206-0d7991ea187f`. The installed broker processed one batch and two individual rollback requests. After the first restart both adapters reported `oem1.inf` version `100.103.104.30200`. After the second restart both reported their original `oem0.inf` version `100.101.104.28500`. Both checks matched INF hashes, providers, sections, transaction IDs and PnP code 0. These checks cover virtual adapters with staged packages. Physical OEM hardware and internet throughput remain outside this test.

The [Windows build](https://github.com/nezq001/WindowsSetupManager/actions/runs/51637799718) passed service recovery, standard-user and separate-volume cleanup, live INF readback, motion preference, UI navigation, System Restore and diagnostic checks. [Client maintenance](https://github.com/nezq001/WindowsSetupManager/actions/runs/51637799919), [Server 2022 and 2025](https://github.com/nezq001/WindowsSetupManager/actions/runs/51637799793), [nine journal upgrade jobs](https://github.com/nezq001/WindowsSetupManager/actions/runs/51637799608) and [ten stress iterations](https://github.com/nezq001/WindowsSetupManager/actions/runs/51637800005) passed. Published binaries upgraded [alpha.30](https://github.com/nezq001/WindowsSetupManager/actions/runs/51640214092) and [RC1](https://github.com/nezq001/WindowsSetupManager/actions/runs/51640214000) on Windows 11 ARM64 under x64 emulation with the local data fixture preserved.

## Winquora 1.0.0-rc.1

Source `df3708e8f8d63e29a8fd4478a9a5e9b6e2a966ac`. [Windows build](https://github.com/nezq001/WindowsSetupManager/actions/runs/51622745733) tested update metadata handling, installed version display, navigation, setup, portable launch, standard-user recovery and System Restore. The [upgrade matrix](https://github.com/nezq001/WindowsSetupManager/actions/runs/51622803541) passed all nine service and cleanup journal migration jobs. [Ten regression runs](https://github.com/nezq001/WindowsSetupManager/actions/runs/51622803602) passed with 1,312 assertions per run. Both [Server compatibility jobs](https://github.com/nezq001/WindowsSetupManager/actions/runs/51622803617) passed. [Windows 11 ARM64](https://github.com/nezq001/WindowsSetupManager/actions/runs/51622803556) passed the client UI and native maintenance jobs.

The [published package test](https://github.com/nezq001/WindowsSetupManager/actions/runs/51624086271) verified the alpha.30 upgrade, retained local data, setup removal, portable launch and bilingual UI under x64 emulation on Windows 11 ARM64 build 26200. The [offline x64 run](https://github.com/nezq001/WindowsSetupManager/actions/runs/51625569716) verified responsive installed and portable windows in an isolated Windows 11 Enterprise LTSC evaluation guest, build 26100. Both Microsoft-signed NetKVM catalogs validated. Both adapters reported problem code 0 with `oem0.inf`, version `100.101.104.28500`. The candidate was `oem1.inf`, version `100.103.104.30200`. This run timed out at broker confirmation.

## Previous maintenance preview

[Winquora v0.1.0-alpha.30](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.30) passed the [full Windows release gate](https://github.com/nezq001/WindowsSetupManager/actions/runs/51500015802). Both downloaded SHA-256 values match the release manifest and GitHub's recorded asset digests. Native service and cleanup operations ran on disposable Windows only. The [official package acceptance](https://github.com/nezq001/WindowsSetupManager/actions/runs/51502793986) exercised installation, upgrade from alpha.29, uninstall and all 17 bilingual pages of the exact published executable on Windows 11 ARM64 under x64 emulation. The [cleanup preview screenshot](docs/screenshots/storage-cleanup-preview-light.png) uses synthetic files.

## Driver batch acceptance preparation

[Windows x64 CI 51517378392](https://github.com/nezq001/WindowsSetupManager/actions/runs/51517378392) passed. The independent PnP observer and SetupAPI agreed on an actual hosted adapter's active INF, SHA-256, section, version, provider, class and problem code. The signed OEM monitor sample and its different hardware ID rejection also passed. The runner had zero eligible staged alternatives for present devices. No live driver batch, reboot verification or rollback was performed.

The [lab harness](tests/driver-lab.md) captures three observations on the same native Windows 11 x64 client. Synthetic tests reject a missing reboot, a different VM, an incomplete or mismatched batch, stale operations, hash drift, an unhealthy device and rollback under a different transaction. The harness verifies the exact original backup for each selected device through the broker's read-only backup verifier. Early hosted checks exposed malformed PowerShell path literals and INF matching syntax. Those fixes are covered by the passing run and the mocked PnP-provider assertions. Native Windows 11 x64 acceptance remains pending access to an isolated machine with compatible devices.

## 0.1.0-alpha.10 — local verification

| Test | Result |
| --- | --- |
| `build.ps1 -Test -Package` | Passed: main app, broker, isolated engine and broker suites, nonexecuting archives and Inno installer/portable packaging. |
| Startup manager | 13 isolated checks including exact registry types, backup, conflict and restore. Live read-only inventory completed. |
| Optional AppX | 38 isolated checks including protected identities, version pinning, dependencies and Store URI. Live inventory completed. |
| `tests/ui-smoke.ps1` | Passed all 17 pages, RU/EN, both themes, compact navigation and accessibility labels, actual home assessment, tweak filter preserving selection, driver and profile flows. |
| `tests/engine-smoke.ps1` | Passed 12 read-only report sections. Three individual provider fields reported unavailable. |
| Visual inspection | Actual WPF light optimization and dark preferences captures in `docs/screenshots/`. |

Driver binding, real startup edits and AppX removal/reinstallation were not exercised on the owner's PC. Startup tests use isolated state. See [verification history](docs/VERIFICATION.md) for previously observed Windows runner tests. The new release pipeline also checks portable extraction and startup on a disposable runner.

GitHub verification and publishing status is tracked in the [Actions workflow](https://github.com/nezq001/WindowsSetupManager/actions/workflows/windows.yml) and the [release archive](https://github.com/nezq001/WindowsSetupManager/releases).

## Published alpha.10

- Source commit `f5c9791d6689b8362842c7cea51d2720b643ac8f`.
- [GitHub Actions run 51445934946](https://github.com/nezq001/WindowsSetupManager/actions/runs/51445934946) succeeded in both build and publish-preview jobs. The hosted Windows runner verified monitor catalog staging, device preflight, manifest rejection tests, installed file hashes, application launch, uninstall, portable extraction/hashes, absence of the privileged broker in portable, and portable launch.
- [Published prerelease v0.1.0-alpha.10](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.10) was downloaded and verified against its own SHA256SUMS.txt.
- Setup SHA-256 `4de0345bb6b98a50e4362cc67cb33d2d4eb170597fef2e3b286781e69f95c6fa`.
- Portable SHA-256 `afc14deaa1e8dd2c6c4e487c40e69f31382117ee4cdacb303cea370a6f8c73b3`.
- Hosted workflow completed with a Node.js 20 deprecation annotation for existing GitHub Actions dependencies, which ran under Node.js 24. The next CI maintenance pass should update compatible action versions.

## 0.1.0-alpha.11 — local candidate verification

| Check | Observed result |
| --- | --- |
| `build.ps1 -Test -Package` | Passed, including app, broker, isolated test suites, nonexecuting archive validation, installer and portable build. |
| Service manager | 32 checks passed. Covers fixed allowlist, service identity, delayed-auto, dependencies, journal-before-write, conflict and interrupted restoration, and a real read-only native SCM query. |
| Storage cleanup | 22 isolated fixture checks passed. Covers file age and scope, hardlinks and alternate data streams, selected-file deletion, compression savings, exact backup identity, journal, stale and busy files, corruption, no overwrite, metadata restoration, finalization, cancellation. |
| Large file analyzer | 11 isolated metadata, ordering, threshold, bounds and cancellation checks passed. |
| `tests/ui-smoke.ps1` | Passed 17 pages, both languages/themes, service inventory/search/filters and protected controls, cleanup selection and elevation gate, recovery navigation, existing profile and driver workflows. |
| `tests/engine-smoke.ps1` | Passed 12 read-only report sections; three individual provider values were unavailable. |
| UI images | Actual app screenshots inspected. Storage preview uses isolated example files; Services shows read-only system service inventory. |
| CI action update | Baseline run [51448003686](https://github.com/nezq001/WindowsSetupManager/actions/runs/51448003686) passed with pinned Node 24 action releases and hosted UI/engine tests. |

Native SCM mutation tests are guarded to run solely on disposable GitHub-hosted Windows. The test runner compiled locally and the PowerShell fixture script parsed successfully. Actual Windows service runtime and startup configuration, user files, drivers and settings on the owner's computer have not been modified.

The first hosted candidate run [51451410060](https://github.com/nezq001/WindowsSetupManager/actions/runs/51451410060) failed the storage fixture eligibility check and correctly skipped publishing. The owner check now compares the default owner in the Windows token, matching the owner assigned to newly created files while requiring ordinary rights for production mutation. The new owner assertion and entire local suite passed. The hosted retry is pending.

### Published alpha.11

- Source commit `287f811717a6135f68fa843aefb795ae1d07bb1b` passed [GitHub Actions run 51451797822](https://github.com/nezq001/WindowsSetupManager/actions/runs/51451797822), including the corrected elevated fixture ownership, UI and engine smoke, signed monitor stage-only, manifest rejection, installer/uninstaller and portable launch.
- The hosted native SCM fixture performed and verified a real manual-to-disabled startup mode change and exact rollback, confirmed the original journal and other SCM fields, and removed the disposable fixture registration. No existing service or owner-PC driver was changed.
- [Published prerelease v0.1.0-alpha.11](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.11) was downloaded and both assets matched the published SHA-256 manifest.
- Setup `3cc4c5aeb9a30b26ee0790c2ccf9172bbbd5f8a95d79b0e474b015b552f14ca6`.
- Portable `6abca47016b0f80668121555bf2e81568a6e58af13c155cc7774816a5be9e173`.

## 0.1.0-alpha.12 — local candidate verification

| Check | Observed result |
| --- | --- |
| `build.ps1 -Test -Package` | Passed, including complete previous engine, broker and archive suites, installer and portable packaging. |
| Service startup manager | 32 checks passed, including rollback and real read-only SCM queries. |
| Service runtime manager | 92 checks passed, including dependency checks, exact-state verification, durable intent, startup/runtime interlock, changed process identity, timeout, interrupted and unverified targets. |
| Storage cleanup and redundant archive review | 48 isolated checks passed, including current-token ownership, verified cleanup/restoration, explicit selected-item review, archive release, interrupted release reconciliation, stale and changed original/backup identity, retention of unresolved copies. |
| Storage volumes | 7 checks passed, including actual read-only local capacity, invalid values, cancellation and available versus free byte counts. |
| Large file and folder analysis | 14 isolated checks passed, including group aggregation independent of file threshold, ordering, bounds and partial results. |
| `tests/ui-smoke.ps1` | Passed all 17 pages, both themes/languages, service runtime eligibility and protection, storage volume expand/collapse, selected cleanup and archive review controls without invoking a mutation. |
| `tests/engine-smoke.ps1` | Passed all 12 read-only sections; three individual provider fields unavailable. |
| Hosted fixture preparation | Compiled ServiceLab, ServiceFixture and CleanupPublicLab; PowerShell scripts parsed. They were not executed on the owner PC. |
| Screenshots | Actual UI captures inspected; storage preview uses isolated example files and volume details are collapsed. |

The release candidate adds two guarded hosted-only scenarios: actual startup-mode and runtime round trips on a uniquely identified disposable service, and public cleanup, restoration, archive review and release under a distinct temporary standard-user profile. These scenarios must pass in the hosted workflow before publishing.

First hosted alpha.12 run [51455295122](https://github.com/nezq001/WindowsSetupManager/actions/runs/51455295122) passed the real SCM startup/runtime tests and all eight public cleanup assertions in the temporary non-administrator account. The publication gate held because PowerShell's alternate-credential process wrapper did not return an exit code. The lab launcher now keeps the native process handle and reads redirected output, requires a final marker emitted after fixture cleanup, and checks its exit code. Fixture code and launcher syntax were verified locally without running the lab on the owner PC.

### Published alpha.12

- Source commit `27462d542664267fe1ab2feee45dcdc185c6311b` passed [GitHub Actions run 51455809704](https://github.com/nezq001/WindowsSetupManager/actions/runs/51455809704).
- The disposable native SCM lab verified startup-mode change/rollback, StartServiceW, ControlService STOP, both runtime rollback directions and startup/runtime interlocks on an inert service fixture. The hosted standard-user lab created an isolated account and verified public preview, selected-file removal, compressed backup, exact restoration, explicit archive verification, redundant archive release, and completion after fixture cleanup. Installer and portable launch, uninstall, manifest, driver stage-only, read-only diagnostics and UI smoke all passed.
- [Published prerelease v0.1.0-alpha.12](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.12) was downloaded and both assets matched the published SHA-256 manifest.
- Setup `c8f7ca946dce5f551d773f05a4bb50590b6f37396cebaae1ea10ed09535422e0`.
- Portable `8a35a6aa1802adbac586bdbfdddd457b34f9cc3a597771685fe98f2db5e91bbc`.

## 0.1.0-alpha.13 — local candidate verification

- Complete app/broker build, isolated suites, installer/portable packaging and the 17-page two-language UI smoke passed. The read-only engine smoke passed all 12 sections, with three provider fields unavailable.
- Maintenance suites: 32 service startup, 92 service runtime, 55 storage cleanup, 7 storage volume, 14 large-file analysis, and 28 recovery overview checks. Three new profile checks verify that an absent directory, empty existing directory, and legacy journal without a lock remain read-only. Two local symbolic-link fixture cases were explicitly skipped on Win32 privilege error 1314; the hosted runner must exercise them.
- Recovery overview tests verify independent provider failures, privacy-preserving default report, optional local paths, status and candidate distinctions, and cancellation. UI smoke verifies all five journal sections and report paths are excluded by default, plus actual progress text, three cleanup categories, workspace estimate and volume overview.
- The expanded guarded standard-user acceptance program compiled and its PowerShell script parsed; actual elevated denial, thumbnail round trip and HKCU Run fixture will be executed only on a disposable hosted runner. Hosted CI also captures a genuine recovery UI screenshot from its isolated environment.

### Published alpha.13

- Source commit `e56731585606da34f1a983a0ee98011b15e542bd` passed [GitHub Actions run 51458537029](https://github.com/nezq001/WindowsSetupManager/actions/runs/51458537029).
- Hosted elevated fixtures created and exercised file and directory symbolic links; the scan excluded their targets and retained unrelated source files. The public lab verified all elevated cleanup mutation gates, actual standard-user cleanup/restore/release, direct thumbnail-cache selection and restoration, and exact current-user `Run` registry command/type recovery in its disposable account. Existing native service runtime fixture tests passed.
- The hosted UI smoke created an actual [Recovery overview screenshot](https://github.com/nezq001/WindowsSetupManager/blob/main/docs/screenshots/recovery-overview-light.png) in an isolated environment. It was downloaded and visually checked before publication.
- [Published prerelease v0.1.0-alpha.13](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.13) was downloaded and both assets matched the published SHA-256 manifest.
- Setup `4c49ab8baa400e4a2aca087e83939793b4544c94d0392e843568104d48a59f2b`.
- Portable `1616b16b8958d05f2dbdd8b36c1a0d259ff22b6896b7ab597b72a8ca98d58803`.

### Alpha.13 repeated hosted regression

Independent [maintenance stress campaign 51458897705](https://github.com/nezq001/WindowsSetupManager/actions/runs/51458897705), based on the alpha.13 source, passed 20 consecutive isolated core suites. Each produced 468 explicit PASS lines (9,360 across all repeats) and two suite-summary lines, averaging 2.15 seconds per suite. All 20 published log files were downloaded and their PASS counts verified. The hosted file and directory symbolic-link tests ran without skips. No additional release was published by the stress workflow.

## 0.1.0-alpha.14 — local candidate verification

- Integrated core and driver broker tests emitted 539 PASS lines, with two locally skipped symbolic link fixtures requiring privilege. All 17 UI pages and 12 read-only engine reports passed. Installer compilation and separate portable archive retry passed.
- History cancellation, corrupt journal visibility and unavailable profile/cleanup roots are covered by isolated fixtures. New filesystem checks use injected process/volume observations; actual CHKDSK is reserved for the guarded hosted lab.

### Published alpha.14

- [Source run 51460858991](https://github.com/nezq001/WindowsSetupManager/actions/runs/51460858991) passed the full CI pipeline. The native CHKDSK lab used an explicitly selected ready NTFS runner volume, exited with raw code 0, captured 4,452 stdout characters and reverified the same volume identity after the process exited. No CHKDSK was run on the owner PC.
- [Published prerelease v0.1.0-alpha.14](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.14) was downloaded and both release assets matched the SHA-256 manifest.
- Setup `ff157efbd655ecc0960325309f1ca2bdaa952e53b8ed4bf8a0fb69a058d9539c`.
- Portable `4e8ab873e237ed749118f544790fe8839e8cb13dabf4ad07da6c75a6bf6d3b67`.
- Independent [stress campaign 51461101335](https://github.com/nezq001/WindowsSetupManager/actions/runs/51461101335) passed 20 consecutive suites, with 538 explicit PASS lines per suite (10,760 total), confirmed by downloading each log. File and directory symbolic-link fixtures ran without skips. The initially reported count of 540 included two case-insensitively matched suite-summary lines. The stress counter now counts only explicit PASS lines. The process-only outbound firewall rule was verified in ActiveStore and the normal-user cleanup, restore, archive release, thumbnail restore and Run registration recovery all passed under that rule.

### Hosted fixture capability probe before alpha.15

[Run 51462120103](https://github.com/nezq001/WindowsSetupManager/actions/runs/51462120103) verified the separate-volume fixture independently of the new app path. A new 192 MiB VHD was attached, initialized and formatted as its own fixed NTFS partition, detached, and remounted at a different drive letter with the same volume identity. The fixture was then removed. Five additional isolated alpha.14 suites passed with 538 explicit PASS lines each, and the fixture-only outbound firewall test passed again. The probe ran only on the disposable hosted account and machine.

## 0.1.0-alpha.15 — local candidate verification

- Full build emitted 648 explicit PASS lines. The service suites account for 208, storage cleanup 88, filesystem check 59 and recovery overview 30. Two symbolic-link cases were skipped locally on Win32 privilege error 1314 and remain mandatory hosted coverage.
- All 17 bilingual UI pages and all 12 read-only diagnostic report sections passed. UI fixtures exercise selected destination identity, source/destination estimates and disconnected archive gates, legacy startup and interrupted inverse recovery gating. Both the standard-user cleanup/VHD lab and native service lab compiled without running their mutation paths locally.
- Installer and portable archive built and SHA-256 manifest generated. Earlier Windows PowerShell packaging failures were traced to a reflection-based vendor archive test that retained the application assembly in the build process. It now runs in a separate PowerShell process, and the full build, test and packaging command passed.
- Hosted release gate includes actual separate-volume cleanup of an incompressible fixture, disconnected archive history, reattachment at a changed drive letter, exact restoration and redundant archive release. All volume creation and service mutation tests are restricted to disposable GitHub-hosted runners.

## Alpha.16 working-tree verification (awaiting release integration)

- The physical-disk provider passed 23 isolated checks and selected-service SCM event diagnostics passed 31. The complete working-tree local test run produced 706 explicit PASS lines including the latest cleanup ACL checks. Two privileged symlink fixtures remain hosted acceptance cases.
- The full bilingual UI smoke passed all 17 pages, including manual disk-check activation, partial result, cancellation, unknown versus unavailable status, zero versus missing counters, and protected-service access to read-only event diagnostics.
- Read-only native diagnostic probes returned three physical-disk metadata rows, no associated reliability-counter rows and 50 reviewed SCM warning/error records with zero exact matches for the EventLog service. Both probes completed successfully. Only counts and result status were printed. The probes issued only read-only queries against the local hardware and event-log providers.
- Release workflow changes include exact two-asset checksum verification and a hosted physical-disk UI fixture screenshot. The screenshot and final packaged release remain pending.

### Published alpha.15

- [Hosted run 51468448600](https://github.com/nezq001/WindowsSetupManager/actions/runs/51468448600) passed the complete build and release pipeline. Real SCM verified-target startup journal and both runtime rollback directions passed.
- The disposable VHD attachment uses an explicit user filter. The isolated standard-user account independently verified writable storage, then Winquora performed the real separate-volume backup, disconnection guard, exact volume remount at another drive letter, byte-exact restoration and explicit verified archive release. During disconnection, the source remained absent and the journal stayed unavailable, with no fallback action. The incompressible 65,536-byte source was held until the 65,574-byte archive and journal were verified.
- [Published prerelease v0.1.0-alpha.15](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.15) was downloaded and both assets matched the SHA-256 manifest.
- Setup bff3aaafc877e4687bfc385dedc9e5f3f9cc5cbaa51d86345137726e17e95c87.
- Portable 3d6c8dddaceb13a60a3160c0ef45871f24a51222ce3aeef561c49c9164254b31.

### Alpha.15 repeated hosted regression

[Run 51468868041](https://github.com/nezq001/WindowsSetupManager/actions/runs/51468868041) passed 20 core suites, each with 651 explicit PASS lines (13,020 total), with no skipped fixture cases. Downloaded logs confirmed each count. The fixture-only outbound network block and standard-user cleanup lab passed.

### Published alpha.16

- [CI run 51469194520](https://github.com/nezq001/WindowsSetupManager/actions/runs/51469194520) passed the full build and release gate including the existing native service/cleanup/VHD/CHKDSK labs. The read-only diagnostics observed two physical disks with associated reliability counter objects and one reviewed SCM event, zero exact matches and completed status.
- The actual [hosted physical-disk UI image](docs/screenshots/storage-health-light.png) uses synthetic provider fixtures, and was visually checked before adding it to documentation.
- [Published prerelease v0.1.0-alpha.16](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.16) downloaded and verified against SHA-256.
- Setup cdcfc2240edc329ac3821599109a591160703f9c5478824a4396fbd000a15689.
- Portable e49fff6e4e05c4878243ff6bd98e0070f421ffc06267df74754098f48c91a2f3.

### Alpha.16 repeated hosted regression and exact replacement-volume test

[Run 51469997766](https://github.com/nezq001/WindowsSetupManager/actions/runs/51469997766), based on the published alpha.16 source plus the enhanced fixture, passed 20 consecutive suites with 705 explicit PASS lines each (14,100 total), no skipped fixture cases and the fixture-only outbound block. Downloaded logs confirmed all individual counts. The native VHD lab attached an unrelated volume at the original drive letter and placed an exact byte-identical copy of the synthetic archive there. The app kept the recorded original volume unavailable, retained the decoy unchanged and refused fallback restoration. Remounting the recorded original volume under a different letter enabled exact restoration and explicit verified archive release.

## 0.1.0-alpha.17 — local candidate verification

- Complete versioned build and packaging produced 760 explicit PASS lines, including 116 storage cleanup and 30 service dependency checks. The installer reports 0.1.0-alpha.17 and the portable app entry matches the build artifact SHA-256. Two symbolic-link fixtures still require hosted privilege and are explicitly skipped locally.
- All 17 RU/EN UI pages and all 12 diagnostic sections passed. UI fixtures exercise category selection invalidation, no-category gating, canceled discovery retaining the prior destination, canceled archive verification suppressing late confirmation, and accessible read-only dependency diagnostics on protected services.
- The enhanced VHD replacement test already passed independently on alpha.16; the complete alpha.17 release gate repeats the exact native scenario.

### Published alpha.17

- [CI run 51470977702](https://github.com/nezq001/WindowsSetupManager/actions/runs/51470977702) passed the full candidate build and hosted release gate, including the native replacement-volume decoy rejection and exact remount, restoration and release.
- [Prerelease v0.1.0-alpha.17](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.17) downloaded and verified.
- Setup afdfcab874aaee61aea2b2a74855487721fb9cd1f0d466b3b4381c047a85fe7b.
- Portable deb0b13cebe62e527bef3edcc352df2ebbe3af7c65800b4474e9dd88a3d4f079.
- Cross-version [first matrix 51471254343](https://github.com/nezq001/WindowsSetupManager/actions/runs/51471254343) passed on Windows Server 2025. Windows Server 2022's in-box tar lacks LZMA support and stopped before test execution. The next matrix uses a verified hash-preserving extractor fallback and portable-only acceptance on the older API runner.

### Alpha.17 repeated regression and hosted compatibility

- [Stress campaign 51471860888](https://github.com/nezq001/WindowsSetupManager/actions/runs/51471860888) passed 20 suites. Each downloaded log contains 759 explicit PASS lines and no skipped fixture (15,180 total). The normal-user cleanup lab passed with its executable-only outbound network block.
- Corrected [compatibility matrix 51471856084](https://github.com/nezq001/WindowsSetupManager/actions/runs/51471856084) passed on Windows Server 2022 and 2025 runner images. The older runner used its installed build-host 7-Zip to extract the pinned upstream dependency after the in-box tar codec refusal, with the same input/output hash checks. It passed isolated suites, read-only reports and UI, native service recovery, standard-user cleanup, byte-identical wrong-volume decoy rejection, original remount and recovery, read-only filesystem check and portable package launch. The 2025 runner also passed installed hash, broker rejection, UI startup and uninstallation checks. Both runner checksum artifacts were downloaded. These runner images extend API coverage; the installer minimum build and independent Windows 11 Home/Pro hardware acceptance remain as documented.

## 0.1.0-alpha.18 — local candidate verification

- Complete versioned build emitted 817 explicit PASS lines, including 138 storage cleanup checks, 242 service journal/control checks and exact UTC timestamp mapping in Recovery Center. The installer reports 0.1.0-alpha.18 and the portable app entry matches the build artifact hash. The two unprivileged local symlink fixture skips remain hosted acceptance cases.
- All 17 bilingual UI pages and 12 diagnostic reports passed. UI fixtures verify the ordinary read-only archive action, raw versus payload-only results, unavailable and corrupted states, and cancellation that discards a late result without showing mutation confirmation.
- Expanded guarded hosted labs compiled and parsed locally. They will exercise actual public archive verification without changing journal/source/archive data, same-length gzip-header tampering and raw hash refusal, actual external volume verification, and independent service apply and restore processes observing durable journal timestamps. No native mutation path ran on the owner's computer.

### Published alpha.18

- [CI run 51472807204](https://github.com/nezq001/WindowsSetupManager/actions/runs/51472807204) passed the full build/release gate. Native hosted archive verification, gzip-header integrity refusal, external-volume verification and independent service apply/restore processes passed along with all prior guarded tests.
- [Published prerelease v0.1.0-alpha.18](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.18) downloaded and verified against its published manifest.
- Setup 5d4e2946bb259972586627b5248d22917f3ce758b2e753307b351a6f0627ecea.
- Portable 3c58af61756d9a451db74ed8a3c75f5aa0ca4178896767817dd4b07295d88a4a.
- [Repeated hosted regression 51473486595](https://github.com/nezq001/WindowsSetupManager/actions/runs/51473486595) and [compatibility matrix 51473491416](https://github.com/nezq001/WindowsSetupManager/actions/runs/51473491416) started against the published source.

### Alpha.18 repeated hosted regression and compatibility

- [Stress run 51473486595](https://github.com/nezq001/WindowsSetupManager/actions/runs/51473486595) completed 20 consecutive suites. Downloaded logs confirm 816 explicit PASS lines per suite, 16,320 total, and zero skipped fixtures. The actual separate-volume replacement and remount lab and the standard-user fixture-only outbound block passed.
- [Compatibility matrix 51473491416](https://github.com/nezq001/WindowsSetupManager/actions/runs/51473491416) passed on both Windows Server 2022 and 2025 hosted runners including independent service journal apply/restore processes and protected archive verification. Both runner checksum artifacts were downloaded. Windows 11 consumer hardware acceptance remains separate.

## 0.1.0-alpha.19 — local candidate verification

- Full versioned `build.ps1 -Test -Package` passed with 871 explicit PASS lines, including 150 storage cleanup, 18 storage-event diagnostic and 24 service recovery readiness checks. Two symbolic-link fixtures require hosted privilege and are skipped locally. Installer version is 0.1.0-alpha.19; the portable application entry matches the build executable SHA-256.
- All 17 bilingual pages and 12 read-only diagnostic sections passed. UI fixtures exercise 14/30/90-day choices, stale-preview invalidation and final age binding, storage-event control availability and recovery readiness availability for valid, pending, legacy and unreadable journal states. The read-only owner-PC storage event probe reviewed and matched seven entries within its window with completed status; event contents were kept local.
- The guarded hosted SCM fixture additions compiled locally and check the fresh readiness review during actual native startup/runtime recovery, including journal immutability and unchanged current mode/state/process identity. Actual service control, separate-volume backup and filesystem checks remain hosted-only.

### Published alpha.19 and cross-release cleanup recovery

- [CI run 51474763421](https://github.com/nezq001/WindowsSetupManager/actions/runs/51474763421) passed all release checks, including the actual fresh SCM readiness observations and prior storage/VHD/rollback acceptance.
- [Published prerelease v0.1.0-alpha.19](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.19) downloaded and verified against SHA-256.
- Setup 4fb8ac5896da472466dd4efc5f90d126f8226dec01ff0452889ee3b295e26942.
- Portable b963e7f4ffd9c78a8ee7919603194233a4276d7784ab087bb1639b0cb870bb97.
- [Published cleanup archive upgrade 51474879790](https://github.com/nezq001/WindowsSetupManager/actions/runs/51474879790) passed both matrix jobs. The exact hash-pinned old alpha.11 and alpha.15 released applications created actual journals and archives under independent isolated standard users. The alpha.19 candidate reopened those records and restored exact original bytes, creation/last-write timestamps and durable history. Alpha.11 reported payload-only verification; alpha.15 verified both the original payload and raw archive hash.
- [Alpha.19 repeated regression 51475296035](https://github.com/nezq001/WindowsSetupManager/actions/runs/51475296035) and [Windows 11 ARM64 client compatibility probe 51475291268](https://github.com/nezq001/WindowsSetupManager/actions/runs/51475291268) are running. The client probe is supplemental x64-emulation compatibility, distinct from Windows 11 x64 hardware acceptance.

### Alpha.19 sustained regression and initial Windows 11 client probe

- [Stress 51475296035](https://github.com/nezq001/WindowsSetupManager/actions/runs/51475296035) passed 20 hosted suites including the standard-user fixture-only network restriction and the replacement-volume acceptance lab. Downloaded logs contain 870 explicit PASS lines per suite (17,400 total), zero skips.
- [Initial Windows 11 ARM64 probe 51475291268](https://github.com/nezq001/WindowsSetupManager/actions/runs/51475291268) confirmed Windows client build 26200, a readable System Restore provider with zero existing points, x64 compilation and the maintenance tests under emulation. The complete core suite then failed an x64-specific driver model assertion. The follow-up client workflow isolates the maintenance suite without altering the x64 release tests or driver safety checks.
- [Follow-up client probe 51475951587](https://github.com/nezq001/WindowsSetupManager/actions/runs/51475951587) and [legacy service journal upgrade 51475956584](https://github.com/nezq001/WindowsSetupManager/actions/runs/51475956584) started on disposable runners. The client probe includes an explicitly selected native System Restore capability test on a separate disposable Windows 11 client.

### Published service journal upgrades and isolated Windows System Restore capability

- The complete [upgrade matrix 51475956584](https://github.com/nezq001/WindowsSetupManager/actions/runs/51475956584) passed all four jobs. Logs confirm alpha.15 produced actual verified startup and runtime journals and the alpha.19 candidate reversed both to the original SCM state. The old alpha.11 binary produced its v1 journal; the candidate conservatively refused automatic reverse control while the target was unverified, then finalized the record after the disposable fixture was explicitly returned to its original startup type. Prior cleanup recovery cases passed again.
- The `restore-point` job of [client probe 51475951587](https://github.com/nezq001/WindowsSetupManager/actions/runs/51475951587) passed on a separate disposable Windows 11 ARM64 runner, enabling protection solely in that lab and using the Windows native checkpoint command. A single new exact restore point was verified by description and sequence. The workstation was untouched.

## 0.1.0-alpha.20 — local candidate verification

- Full versioned build and packaging passed with 927 explicit PASS lines, including 186 storage cleanup/exclusion and 20 service trigger checks. Four unprivileged symbolic-link fixture skips are explicit; hosted privilege must run these cases. Setup reports alpha.20 and the portable application entry matches the build executable SHA-256.
- All 17 bilingual UI pages and all 12 read-only diagnostic sections passed. UI fixtures cover exact-path exclusion management, stale or unavailable revision gating, cancellable list reads, preservation of restoration access and trigger diagnostics for protected services. The local native EventLog trigger probe reported an available empty trigger configuration. No raw trigger conditions or event contents were printed.
- The expanded guarded hosted labs compiled locally. They exercise actual standard-user persistent exclusions, regenerated files, stale selections and corrupt private metadata resolution, plus an exact synthetic native SCM trigger creation, read-only inspection and removal on an inert disposable service. Owner PC mutations were not performed.

### Published alpha.20 and Windows 11 client emulation

- [CI run 51476592782](https://github.com/nezq001/WindowsSetupManager/actions/runs/51476592782) passed the full release gate. The real standard-user fixture persisted an exact exclusion, rejected a stale preview, protected a regenerated file, rejected stale removal, and explicitly resolved a malformed private record. The inert hosted SCM fixture returned the exact synthetic trigger action, type and GUID, then restored its empty trigger configuration.
- [Published prerelease v0.1.0-alpha.20](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.20) downloaded and verified against SHA-256.
- Setup a62f38ffc9c00ee21d6c8c3660b9a7f80b01539f273e47481229f829f8d2246d.
- Portable f812d779c1e936a89ed8de362a6f861f8086156df0eee2b65035daf2465aaaa0.
- Independent [Windows 11 ARM64 client probe 51475951587](https://github.com/nezq001/WindowsSetupManager/actions/runs/51475951587) completed successfully on alpha.19. The isolated maintenance suite logged 631 explicit PASS lines and zero skips. The x64 application compiled and ran under client emulation, 12 read-only reports and all 17 bilingual UI pages passed; two physical disks had associated reliability counters. The separate native checkpoint capability job succeeded. This supplements native x64 Windows Server runner coverage; it does not certify x64 hardware or driver binding on consumer Windows.
- [Alpha.20 stress 51477090244](https://github.com/nezq001/WindowsSetupManager/actions/runs/51477090244) and [compatibility 51477095160](https://github.com/nezq001/WindowsSetupManager/actions/runs/51477095160) are running against the published source.

### Alpha.20 stress and compatibility

- [Stress 51477090244](https://github.com/nezq001/WindowsSetupManager/actions/runs/51477090244) passed. Downloaded 20 iteration logs each contain 926 explicit PASS lines, totaling 18,520, with zero skips. The actual persistent-exclusion and separate-volume replacement lab passed under the isolated standard-user account.
- [Compatibility matrix 51477095160](https://github.com/nezq001/WindowsSetupManager/actions/runs/51477095160) passed on Windows Server 2022 and 2025. Both checksum artifacts downloaded. The native SCM trigger fixture, private cleanup exclusions and prior rollback/volume checks passed in both environments.

## 0.1.0-alpha.21 — local candidate verification

- Complete versioned build and packaging passed 981 explicit PASS checks, including 210 cleanup/exclusion/session-verification assertions and 30 System Restore point tests. Four unprivileged symbolic-link fixture skips are explicit; the hosted privilege gate runs them.
- All 17 bilingual UI pages and 12 diagnostic sections passed. The UI fixtures exercise manual restore-point discovery, complete/partial/cancelled eligibility, an unconfirmed provider-success result, batch archive verification and cancellation, and the final exclusion-revision stop message. On the owner PC, a read-only System Restore inventory observed a client Windows session without elevated rights and unavailable provider access; no point creation was attempted.
- Public System Restore, cleanup, SCM, and legacy-upgrade fixture sources compiled without execution on the workstation. Actual pinned published alpha.11, alpha.15 and alpha.20 portable applications were independently hash-verified and the matching cleanup upgrade fixtures compiled against their assemblies. Native client creation and the newly expanded hosted labs are pending.

### Alpha.21 hosted verification and restore-point gate investigation

- [Windows 11 ARM64 client/native maintenance 51478490407](https://github.com/nezq001/WindowsSetupManager/actions/runs/51478490407) passed the client maintenance suite, read-only diagnostics, WPF UI, actual isolated SCM service/trigger tests, standard-user cleanup/session integrity verification, separate-volume replacement/remount and read-only CHKDSK. The x64 application ran under client emulation. The native fixture independently observed valid, altered raw archive and unavailable archive results from the same cleanup session.
- [Published maintenance upgrade 51478485816](https://github.com/nezq001/WindowsSetupManager/actions/runs/51478485816) passed all five jobs. Alpha.11 and alpha.15 legacy private backup roots support candidate exclusion creation and removal while preserving their restored file and history. The exact pinned alpha.20 application generated a persistent exclusion, which the hardened candidate reopened, applied to the protected path, and explicitly removed. Both prior service upgrade cases passed again.
- Initial release gate [51478485991](https://github.com/nezq001/WindowsSetupManager/actions/runs/51478485991) passed the x64 Server build and actual maintenance labs but held publication because the direct client restore-point request returned code 0 without verified readback. Diagnostic rerun [51479258984](https://github.com/nezq001/WindowsSetupManager/actions/runs/51479258984) confirmed a complete inventory of zero points both before and immediately after the one submitted request. The gate did not publish a release.
- Corrected source `d28af21` adds bounded read-only re-observation (35 synthetic restore-point assertions), impersonation and privileges for the already-elevated native provider call, and a separate 20-second readiness wait after enabling protection solely in the disposable test fixture. The documented Enable method returns before monitoring is fully active. No application-side retry of creation, policy change or local owner mutation is introduced.

### Published alpha.21

- [Successful third release gate 51479893015](https://github.com/nezq001/WindowsSetupManager/actions/runs/51479893015) passed both the primary x64 Windows build and mandatory Windows 11 ARM64 client-restore job. The latter confirmed the exact new native restore point after one approved public request, then reopened an independent inventory with the same sequence, description and UTC creation time. Replaying the consumed plan was refused, and Windows creation-frequency policy remained unchanged by the public operation.
- [Published prerelease v0.1.0-alpha.21](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.21) downloaded and verified against SHA-256.
- Setup 2dd4153700dacd5601e9dd1df34f3959136df993f6a3a7d09ba9d523b3959b03.
- Portable 4e2989b1e29a8c7a5943b95e6c71528c8e73b08e42e585c1775938b4ca1046bc.
- The [hosted System Restore card screenshot](docs/screenshots/system-restore-light.png) was downloaded and visually inspected; it contains explicitly synthetic point data.
- [Alpha.21 repeated regression 51480412466](https://github.com/nezq001/WindowsSetupManager/actions/runs/51480412466) and [compatibility matrix 51480417667](https://github.com/nezq001/WindowsSetupManager/actions/runs/51480417667) started from the released source.

## 0.1.0-alpha.22 — local candidate verification

- Complete candidate build and packaging passed 1,032 explicit PASS lines, including 219 cleanup checks, 19 service failure-policy checks and volume TRIM parsing/identity checks. Four local unprivileged symlink cases remain explicit hosted tests. The installer reports alpha.22.
- All 17 RU/EN UI pages and 12 read-only diagnostic sections passed. The owner's normal-user read-only probe reported three EventLog failure actions and an available non-crash flag. The first ready local volume reported its device TRIM indicator enabled after exact identity verification. No native failure actions, TRIM requests or settings changes were made on the workstation.
- Public cleanup and SCM/filesystem acceptance harnesses compiled locally. The next native hosted gate exercises exact ordered synthetic recovery policy and truthful native device TRIM observations. No owner mutation paths ran.

### Alpha.21 repeated hosted regression and compatibility

- [Stress 51480412466](https://github.com/nezq001/WindowsSetupManager/actions/runs/51480412466) passed 20 iterations. Downloaded logs each contain 985 explicit PASS lines (19,700 total) and zero skips. The native standard-user session archive integrity and exclusion/volume acceptance passed.
- [Compatibility matrix 51480417667](https://github.com/nezq001/WindowsSetupManager/actions/runs/51480417667) passed on Windows Server 2022 and 2025, with both checksum artifacts downloaded. The client-only System Restore creation was independently required by the release gate.

### Published alpha.22 and native Windows 11 client acceptance

- [CI 51480616364](https://github.com/nezq001/WindowsSetupManager/actions/runs/51480616364) passed both the primary x64 build and separate Windows 11 client restore-point gate. Native SCM fixture confirmed the exact ordered restart/no-action policy, delay, reset period and independent flag. The hosted volume device reported TRIM enabled after exact identity verification.
- [Released alpha.22](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.22) downloaded and both SHA-256 entries verified.
- Setup 6e227861e18fc27c7a1d35fab02ee26e505629dab3dcc0511434b1fd4b5b248a.
- Portable afd1a218df4606183e9e023e2a79597e4f55b021d202e579d1d1d5a662a265a4.
- [Windows 11 ARM64 client/native maintenance 51480616466](https://github.com/nezq001/WindowsSetupManager/actions/runs/51480616466) passed the x64 emulation maintenance suite, 17-page UI and diagnostics, actual isolated SCM policy/trigger and rollback, standard-user cleanup/session archive checks, VHD restoration and read-only filesystem check. The client volume also reported its TRIM indicator enabled. This is additional client VM/emulation coverage, with native x64 hardware and driver binding acceptance still separate.
- [Alpha.22 repeated regression 51481533949](https://github.com/nezq001/WindowsSetupManager/actions/runs/51481533949) and [compatibility 51481538746](https://github.com/nezq001/WindowsSetupManager/actions/runs/51481538746) started from released source.

### Alpha.22 sustained regression and compatibility

- [Stress 51481533949](https://github.com/nezq001/WindowsSetupManager/actions/runs/51481533949) passed 20 iterations. All downloaded logs contain 1,031 explicit PASS lines per iteration (20,620 total), zero skips; guarded normal-user cleanup and replacement-volume acceptance passed.
- [Windows Server 2022/2025 matrix 51481538746](https://github.com/nezq001/WindowsSetupManager/actions/runs/51481538746) passed both jobs including native service recovery policy, TRIM metadata, startup/cleanup/volume recovery and portable/installer checks as applicable. Both checksum artifacts downloaded.

## 0.1.0-alpha.23 — local candidate verification

- Full versioned build and packaging passed 1,103 explicit PASS lines. Includes 35 Startup Folder isolated checks (actual private native rename/restore, exact ACL and timestamp/identity, in-place junction race and destination conflict), hardened existing Run journals, 21 native extent parser/identity checks, new recovery overview verified-vs-orphan fixtures and all prior suites. Four local symlink privilege skips remain explicit. Setup reports alpha.23, with portable application hash matching the build artifact.
- All 17 bilingual pages and 12 read-only diagnostic sections passed. UI fixtures cover literal search/sorts and hidden checked candidate counts, filtered-category selection, exact final selection, Startup Folder mutation gating and exact accessible paths, cancellation and existing Run panel preservation. The owner's current-user Startup folder read returned zero entries, available and complete; no folder or journal mutations were executed. The owner's first ready volume returned one disk extent on one disk number, observed through the exact native identity.
- Actual hosted standard-user fixture sources compile without local execution. The next native acceptance runs Startup Folder disable and conflict-aware restore in separate processes under the disposable profile, in addition to earlier public cleanup/session/volume and SCM tests. All three hash-pinned alpha.11, .15 and .20 cleanup upgrade binaries compile against the expanded Run journal compatibility fixture.

### Alpha.23 verified release

- [CI 51486222660](https://github.com/nezq001/WindowsSetupManager/actions/runs/51486222660) succeeded after diagnostic runs 51483899292 / 51483903443 / 51484944849 exposed Windows ACL re-inheritance after native rename. The v2 implementation passed 42 isolated Startup Folder assertions and the guarded actual standard-user two-process fixture, including collision preservation and exact original security restoration. The mandatory Windows 11 ARM64 System Restore point creation gate also passed.
- [Release v0.1.0-alpha.23](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.23) downloaded and both hashes verified independently.
  - Setup e56aff7d3418f6fb61b437e252745c0dab615ff5f815a792def2fce5977ebf2c.
  - Portable 8cb74ce20dea8c3da58aa71e999fd554983982b9d7bcd808cd0dc285631883e4.
- [Startup screenshot](docs/screenshots/startup-folder-light.png) downloaded and inspected (synthetic entries, hosted elevated UI so mutation controls remain disabled). Published upgrade [51483899179](https://github.com/nezq001/WindowsSetupManager/actions/runs/51483899179) passed old cleanup, Run and service compatibility. Further native client [51486222532](https://github.com/nezq001/WindowsSetupManager/actions/runs/51486222532), stress [51486633158](https://github.com/nezq001/WindowsSetupManager/actions/runs/51486633158) and Server compatibility [51486638376](https://github.com/nezq001/WindowsSetupManager/actions/runs/51486638376) started from released source.

## Alpha.24 in development

- The integrated x64 local regression passed 1,177 explicit PASS lines on the initial recovery hardening build. It includes exact legacy cleanup writer-shape compatibility, rejection of duplicate path and nested identity, scalar coercion and forged verification fields, durable restore finalization while the original is held against writes/replacement, stale finalize-only approval rejection, archive tamper rejection, and shared-host runtime recovery guards.
- Scheduled Task Scheduler inventory returned a bounded partial observation on the owner PC. Only aggregate counts were logged; no task was created, run or changed. Native hosted task registration fixture is guarded and disabled. The local WPF synthetic task fixture passed pagination, literal filtering, read-only actions and cancellation. The final read-only filesystem-volume open accurately reported access denied under the local standard token. Native hosted acceptance requires a reported DWORD.

- Alpha.23 [stress run 51486633158](https://github.com/nezq001/WindowsSetupManager/actions/runs/51486633158) passed all 20 iterations (22,180 explicit checks, zero skips); repeat logs were downloaded. [Server 2022/2025 matrix](https://github.com/nezq001/WindowsSetupManager/actions/runs/51486638376) passed both jobs, and [Windows 11 ARM64 native client](https://github.com/nezq001/WindowsSetupManager/actions/runs/51486222532) passed both client jobs, including actual Startup Folder and separate-volume recovery.
- Alpha.24 final local build and packaging passed 1,181 explicit PASS lines (four local symlink privilege skips), 17 bilingual UI pages and all 12 read-only diagnostic sections. The stricter journal comparison additionally accepts legitimate object property reordering while rejecting duplicates including escaped keys. Setup and portable local hashes independently verified: 607827cac2a737ed3bcb4bb0504624b2d5281f1d276b64aec276f247a7aed99d and 54d74080073014dd8c44685be203cf2232a8777723e3e6ab775cc02fbb105f4a.

### Alpha.24 verified release

- [Release v0.1.0-alpha.24](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.24), [CI 51487397100](https://github.com/nezq001/WindowsSetupManager/actions/runs/51487397100), full release gate succeeded, including the mandatory actual Windows 11 restore-point creation. Both downloaded package hashes match.
  - Setup 1750d4fd639abdcd71a65ecb601bc70b055dd81765892ca338309855424b54ef.
  - Portable ae7cfba967b508cc78b44d7ee3abf0352ef541498e4ec45e9ecadc6352d35f58.
- The native disposable Task Scheduler fixture was uniquely observed, correctly classified as disabled hidden current-user logon, exact executable path and least-privilege principal. Synthetic raw argument absent from reports. XML, enabled/run observations unchanged, inert fixture removed. Native filesystem dirty flag returned False (0x00000000) on the exact hosted NTFS volume. Owner standard-token access was denied and shown as unavailable.
- [Published maintenance upgrade 51487396716](https://github.com/nezq001/WindowsSetupManager/actions/runs/51487396716) succeeded in all five jobs (cleanup alpha.11/15/20; services alpha.11/15). [Windows 11 ARM64 native client 51487401081](https://github.com/nezq001/WindowsSetupManager/actions/runs/51487401081) passed both jobs, including task fixture, dirty flag, SCM, user cleanup and replacement-volume restoration.
- [Stress 51488016573](https://github.com/nezq001/WindowsSetupManager/actions/runs/51488016573) passed 20 × 1,180 = 23,600 explicit PASS, zero skips. Logs downloaded. [Server 2022/2025 compatibility 51488021123](https://github.com/nezq001/WindowsSetupManager/actions/runs/51488021123) passed both jobs.

## Alpha.25 in development

- Integrated 1,240 explicit PASS lines, including 259 scoped cleanup checks (22 crash-specific), 22 fake DISM component lifecycle cases and fixed SFC verification-only specification and cancellation/report checks. No actual owner crash dump read, DISM or SFC launch. The 17 bilingual UI pages passed, with synthetic optional-dump opt-in/preview selection and Windows integrity result/progress/cancellation fixtures.
- Native DISM flags-only and full scan, SFC /verifyonly process/output, and public CrashDump cleanup/verification/restoration acceptance scripts are hosted-runner guarded. Native fixture binaries compile as part of their hosted jobs. The next published alpha is gated on the actual native diagnostic job, ordinary x64 gate and Windows 11 restore point.

- Final alpha.25 versioned local setup and portable packaging passed 1,240 explicit PASS lines, with five local privilege-dependent fixture skips. The three native fixture executables (DISM, SFC and cleanup) compiled without execution, and guarded scripts parsed. Local package hashes were 7c21f5510900e94ab1e6b925ab9eec51577ac377fc0d45e6af2d7c299072c07a and 0521919ed73d11ad7b59cb0922c782c6a02a2268233b0daf22add4d385ffb88c.

### Alpha.25 verified release

- [Release v0.1.0-alpha.25](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.25) published from f1e2a95 after the initial alternate-credential environment validation failed safely. The guarded launcher now binds an exact fixture GUID/account SID with a read-only marker while preserving the isolated account's own environment. [CI 51490457250](https://github.com/nezq001/WindowsSetupManager/actions/runs/51490457250) passed all four required jobs. Both released assets were downloaded and verified:
  - Setup 66dc28daee66dd4a412aa14b61e6198d5f534679b623b10a736bf8bd2657d036.
  - Portable ae173d015f0cedf4cfee46b88b4eb0135952fe997dbd66440d7ecad8913ac0ac.
- Native x64 DISM flags-only and full scan completed all lifecycle calls with S_OK and a valid Healthy result, full scan 292 actual progress callbacks and 511 seconds. Native SFC verification-only process exited, raw exit 0, output complete (6,171 stdout chars). Actual hosted minidump opt-in preview, selected backup/removal and exact restoration passed.
- [Windows 11 ARM64 client](https://github.com/nezq001/WindowsSetupManager/actions/runs/51490456896) passed native maintenance and both actual diagnostics: flags-only returned Repairable, full scan later reported Healthy on that disposable client (205 progress callbacks, 336 s). SFC exited with raw 0 and complete 4,896-character output. Recorded flags and full scan are independent observations. The [integrity card screenshot](docs/screenshots/integrity-light.png) shows synthetic results and was visually inspected.
- [Stress 51492310029](https://github.com/nezq001/WindowsSetupManager/actions/runs/51492310029) and [Server compatibility 51492314871](https://github.com/nezq001/WindowsSetupManager/actions/runs/51492314871) started against released source.

## Alpha.26 in development

- Integrated local 1,268 explicit PASS lines, including 27 native metadata analyzer assertions with real isolated in-place junction race, hardlinks, sparse/compressed metadata and missing allocation, no owner file content read; private record publication collision preserves existing target, scratch records remain reviewable, exact legacy empty marker recovery, wrong-byte marker rejection and missing-parent verification; SFC uncertain-exit interlock. All 17 bilingual UI pages validated including allocation/coverage and exact hidden-selected cleanup plan export fixtures. No owner cleanup, Startup Folder changes, SFC or DISM launch.
- Actual old published alpha.23 and .24 binaries independently hash-pinned; expanded Startup Folder and cleanup-marker upgrade lab compiled against both old binaries and current candidate without executing locally. Guarded hosted standard-user tests also include native allocation, empty private markers and missing original parent verification/restoration.

- Alpha.25 [stress 51492310029](https://github.com/nezq001/WindowsSetupManager/actions/runs/51492310029) completed 20 × 1,239 explicit PASS checks (24,780, zero skips). All iteration logs downloaded. [Windows Server 2022/2025 compatibility 51492314871](https://github.com/nezq001/WindowsSetupManager/actions/runs/51492314871) passed both jobs.
- Alpha.26 versioned final local build and packaging passed 1,269 explicit PASS lines (five local privilege skips). The final public cleanup and upgrade fixture binaries compiled without execution. Local installer and portable SHA-256: b7de28649e66ce1c4df6a6c37fb8d3ddc2f41c1c9b4ca2f638f1d6982a230c7e and 8bf48451a49d51eaec6e42e5c421cc7399c46f5eae28f4a8beb4af4c890d9fe9.

### Alpha.26 verified release

- [CI 51493076572](https://github.com/nezq001/WindowsSetupManager/actions/runs/51493076572) and [release v0.1.0-alpha.26](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.26) for source `77432a9`. Full build, x64 native acceptance, client restore point, repair diagnostic and publish gates succeeded. Official binaries were downloaded and independently verified against the release manifest:
  - Setup `fede66261a19575abdf58a34d1ff339cf3387e724f35d0a4448fc9a63b2a3170`.
  - Portable `ecb3c41b0f2c76ccc6f8efb7dc756190ca10ccb875331f48757b9b182718409c`.
- [Windows 11 ARM64 client probe 51493081453](https://github.com/nezq001/WindowsSetupManager/actions/runs/51493081453) passed native standard-user maintenance, separate-volume disconnection/remount and native diagnostic-only DISM/SFC.
- [Published upgrade 51493077017](https://github.com/nezq001/WindowsSetupManager/actions/runs/51493077017) passed seven jobs, including actual alpha.23 and .24 Startup Folder quarantine and old empty cleanup restore marker, previous cleanup and service versions.
- Release-pinned [stress 51494704157](https://github.com/nezq001/WindowsSetupManager/actions/runs/51494704157) passed 20 × 1,268 = 25,360 explicit checks, zero skips. Twenty iteration logs downloaded and counted. [Server matrix 51494708568](https://github.com/nezq001/WindowsSetupManager/actions/runs/51494708568) passed Windows Server 2022 and 2025.

### Alpha.27 native signature verification

- Local packaged build passed 1,287 explicit checks, 17 bilingual pages and 12 read-only diagnostics. Windows executable signature tests used synthetic path and report fixtures locally. The native fixture compiled without running trust evaluation on the owner PC.
- [x64 build 51495032748](https://github.com/nezq001/WindowsSetupManager/actions/runs/51495032748) and [Windows 11 ARM64 native maintenance 51495050783](https://github.com/nezq001/WindowsSetupManager/actions/runs/51495050783) separately observed a Microsoft embedded signature with WinVerifyTrust status 0, close status 0 and a selected publisher. Both distinguished the unsigned fixture with raw status 0x800B0100.
- All hosted build, diagnostic and restore-point checks passed. Actions received HTTP 403 when tagging the already superseded source because workflow files differed from the default branch. Authorized GitHub CLI publishing used the exact verified runner artifacts and source `f6784c6171c394df7b53bdc8fcceeee335e914f2`. Both binary assets were downloaded from the resulting [alpha.27 prerelease](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.27) and independently checked.
  - Setup `0821a12b4fe5fdb97dcdf0f14867488950b321be4c9d5268ec84b8b4a7a8bd56`.
  - Portable `b3fc57c3046f9e1448941b76c2e7f8eba32063df09818bcf24e334eee594d030`.

### Alpha.28 local candidate

- Local checks cover a real in-place junction refused by the pinned restore parent, late target collision protection and relative publication of the exact staged handle. Original volume GUID mismatch blocks cleanup and restoration while leaving archive integrity verification available. The tests cover the exact prior journal without a GUID, frozen batch verification identity and current original GUID evidence. Five local privilege-dependent cases remain explicit.
- Local packaged build passed 1,296 explicit checks, all 17 UI pages and 12 read-only report sections. The [eight-job cross-release upgrade matrix](https://github.com/nezq001/WindowsSetupManager/actions/runs/51496391644) passed published alpha.11, .15, .20, .23, .24 and .26 cleanup records and two older service journal versions.
- Initial [x64 gate](https://github.com/nezq001/WindowsSetupManager/actions/runs/51496368105) and [ARM64 native companion](https://github.com/nezq001/WindowsSetupManager/actions/runs/51496385535) both observed actual successful external backup and distinct verified source/archive volumes. The guarded launcher stopped before remount because it expected the previous fixture success string. The launcher now requires the updated exact marker. Publication remains gated on a complete rerun.
- Updated [x64 gate 51496933027](https://github.com/nezq001/WindowsSetupManager/actions/runs/51496933027), [Windows 11 ARM64 native 51496933339](https://github.com/nezq001/WindowsSetupManager/actions/runs/51496933339), [stress 51497350080](https://github.com/nezq001/WindowsSetupManager/actions/runs/51497350080) and [Server matrix 51497354493](https://github.com/nezq001/WindowsSetupManager/actions/runs/51497354493) run the launcher correction.
- Both x64 and Windows 11 ARM64 native maintenance jobs passed distinct original/backup volume identity, refusal with a byte-identical replacement-volume archive and successful restoration after remount. The Server 2022/2025 matrix passed both jobs. Twenty downloaded stress logs contain 25,900 explicit PASS entries (20 × 1,295), zero skips.
- The [full x64 release pipeline](https://github.com/nezq001/WindowsSetupManager/actions/runs/51496933027) and [Windows 11 ARM64 diagnostics](https://github.com/nezq001/WindowsSetupManager/actions/runs/51496933339) completed successfully. The [alpha.28 prerelease](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.28) was published from exact source `1019036df4b99fd1fb97ad140d5cfc51b2b45ee2`; both artifacts were downloaded and independently checked.
  - Setup `4e3768e04c0cddd9b22509ed30964c9f153f87512b2d5f650719c87f6ecf2e98`.
  - Portable `e903078d3a4b32cb1f3ac9e3b3be0f906ad02f3ead9c77359515413294fe6cef`.

### Alpha.29 local candidate

- Scoped backup fixture tests cancel during validation, with an exclusively held staging file and after its content is fully prepared. Each preserves the archive and original journal without creating the original or leaving a temporary file. Cancellation and a progress-display exception after publication still allow exact file verification and durable journal completion. Finalize-only cancellation preserves the exact original and a subsequent explicit retry completes the marker. Bilingual UI checks verify the phase and selected position.
- The versioned local build and packaging report 1,307 explicit PASS checks, five local privilege skips, and all 17 bilingual UI pages. Source-volume mismatch after completed restore blocks archive release even with stale earlier approval while preserving the original and verifiable archive. Hosted standard-user cancellation coverage compiled without executing locally.
- [x64 release gate 51498461635](https://github.com/nezq001/WindowsSetupManager/actions/runs/51498461635) and [Windows 11 ARM64 51498461561](https://github.com/nezq001/WindowsSetupManager/actions/runs/51498461561) passed the actual isolated standard-user cancellation fixture. Late cancellation after publication completed the durable verified record. Pre-publication cancellation discarded staging and kept a verifiable backup. Both native diagnostic runs succeeded.
- [Release-source stress 51499612974](https://github.com/nezq001/WindowsSetupManager/actions/runs/51499612974) passed 20 × 1,306 checks (26,120, zero skips), with all logs downloaded. [Server compatibility 51499617607](https://github.com/nezq001/WindowsSetupManager/actions/runs/51499617607) passed x64 Windows Server 2022 and 2025.
- [Alpha.29 prerelease](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.29) published automatically from exact source `edd739ead9e9adb6049129dfce17d2954fd0d739`. Both binary releases were downloaded and independently verified.
  - Setup `4f7457b65f7072ff70e88883139f6c7592907bb56e44e0bea86f1e659018ab64`.
  - Portable `8dbf26e4afbfebe66d42596b4b2545d3f6761de224955d7ba6a200b94b372192`.

### Alpha.30 verification and release

- New archive creation uses the pinned protected backup directory and a single relative filename on both the default and separate destination. The archive's empty identity, canonical path and explicit user-only protection are checked before payload write. The regression exercises an actual late junction, an existing destination and a fault that leaves a zero-byte owned archive after an injected close. The public fixture checks the explicit protected ACL under actual isolated standard-user credentials.
- Versioned setup/portable packaging and 1,310 explicit local checks passed with five privilege-dependent skips. All 17 bilingual UI pages passed. The updated public archive fixture and the hash-pinned alpha.28/candidate upgrade pair compiled locally without execution. CI also renders a new cleanup-preview screenshot from synthetic file selections.
- Hosted acceptance for source `35649d2c964924890b57cace6929285c765ca8dc`: [full release gate 51500015802](https://github.com/nezq001/WindowsSetupManager/actions/runs/51500015802), [Windows 11 ARM64 51500015960](https://github.com/nezq001/WindowsSetupManager/actions/runs/51500015960), [published upgrade 51500020777](https://github.com/nezq001/WindowsSetupManager/actions/runs/51500020777), [stress 51500153984](https://github.com/nezq001/WindowsSetupManager/actions/runs/51500153984), and [Server matrix 51500158719](https://github.com/nezq001/WindowsSetupManager/actions/runs/51500158719).
- Both x64 and ARM64 native maintenance jobs observed explicitly protected new archive ACLs under the isolated standard user on default and separate volumes. Both verified a retained copy and exercised refusal of a byte-identical archive presented on the replacement volume. The published upgrade matrix passed nine jobs, including original volume evidence and restoration from the actual alpha.28 binaries. The [cleanup preview screenshot](docs/screenshots/storage-cleanup-preview-light.png) was downloaded and visually inspected. The paths and selection are hosted synthetic fixtures.
- The Server 2022/2025 compatibility matrix passed both jobs. The downloaded stress evidence contains 20 runs of 1,309 explicit checks each, 26,180 total with zero skips. The Windows 11 ARM64 companion also passed actual DISM and SFC verification.
- The [alpha.30 prerelease](https://github.com/nezq001/WindowsSetupManager/releases/tag/v0.1.0-alpha.30) published automatically after every required gate passed. Both binary artifacts were downloaded from GitHub Releases and independently verified against the manifest.
  - Setup `a671db4730ba20fb84dd0e463f97237ad9c15b2a3338bd987daf68f9257bbeee`.
  - Portable `c98d8646d79c2105cf9bc90339b8ec280ce8e47e88865a62f39fc3e25c1fb1f3`.
- [Published-package acceptance 51501840299](https://github.com/nezq001/WindowsSetupManager/actions/runs/51501840299) downloaded both published assets with the verified hashes directly onto Windows 11 build 26200 ARM64. Verified actual installation, matching installer/portable app and extractor files, desktop launch under x64 emulation, installer uninstallation, portable launch and rejection of invalid broker tickets.
- [Published in-place upgrade 51502242991](https://github.com/nezq001/WindowsSetupManager/actions/runs/51502242991) verified the earlier and current official installer checksums, installed alpha.29, upgraded to alpha.30, launched the installed UI and portable app, and uninstalled. The disposable local data fixture retained its exact SHA-256 after in-place upgrade and uninstall. No actual driver-update request was issued.
- [Published UI run 51502793986](https://github.com/nezq001/WindowsSetupManager/actions/runs/51502793986) repeated the true package upgrade, verified package and local data hashes and checked all 17 bilingual UI pages from the published portable executable. This includes service protection and startup inventory, explicit cleanup selection, backup availability, recovery navigation and cancellation fixtures.
