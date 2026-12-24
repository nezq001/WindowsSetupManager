# Storage management and reversible cleanup

Winquora separates file analysis, explicit selection, the final review, execution and restoration in the Storage page. The scan is based on the local computer. The workflow is inspired by the scan-and-review process described in the [Reg Organizer system cleanup guide](https://help.chemtable.com/reg-organizer-guide/diskcleaner/diskcleaner_working_with).

## Supported cleanup

1. Run Winquora using standard user privileges and open Storage.
2. Select **Scan files**. The cancellable scan examines the current account's `%LOCALAPPDATA%\Temp`, `%LOCALAPPDATA%\D3DSCache`, and direct `thumbcache_*.db` files in `%LOCALAPPDATA%\Microsoft\Windows\Explorer` on a fixed drive. Files must have creation and last-modified timestamps at least 14 days old. Progress shows the actual category and examined, skipped and found counts and file sizes.
3. Review paths, timestamps, categories and logical sizes. Select individual candidates or a category explicitly. No items are selected by default.
4. Choose **Review and clean**, read the exact plan and backup location, and confirm. The program reports removed logical bytes, compressed backup sizes, skipped files and observed available space before and after processing.
5. To recover a file, open the cleanup history in Storage or follow the Storage link in Recovery. Select a file or a session and confirm the original paths.

The scan is bounded to 20,000 entries, 2,000 candidates, 1 GiB of selected candidate data, and 128 MiB per file. A partial scan is identified in the interface. The thumbnail category excludes other Explorer files and nested directories. System-wide cache directories, downloads, application documents and other arbitrary user folders are outside the cleanup engine's mutation scope. Clearing shader cache can cause shaders to be compiled again. Windows can regenerate thumbnails. Explorer remains running and files in use are skipped. [Windows disk cleanup guidance](https://support.microsoft.com/en-us/windows/experience/storage-filemanagement/free-up-drive-space-in-windows).

## Backup, safety and cancellation

The candidate identity includes the actual local file identity, timestamps, attributes and SHA-256. Before mutation the engine reopens the exact file with exclusive access, checks the canonical path, data and identity, and holds ordinary ancestor directory handles to protect the path from replacement. Reparse points, hardlinked files, alternate data streams, unsupported attributes, locked files, files with explicit permissions and files whose owner differs from the current token's default owner are skipped. This matches the owner assigned to newly restored files under normal user rights. The normal-user restriction applies to cleanup and restoration.

By default, each selected file is compressed into a unique archive in `%LOCALAPPDATA%\WindowsSetupManager\CleanupBackups`. The archive is read back and decompressed for SHA-256 verification. The backup directory has protected access rules for the current owner. The original file is deleted through its verified handle only after the archive and journal have been flushed and revalidated. A per-user mutex serializes cleanup and recovery across app instances. In the default same-volume mode, the engine retains incompressible original files when the compressed archive plus estimated bookkeeping would consume at least the same logical storage.

Preview records the backup volume's available space and estimates the temporary workspace needed for the largest selected file. Immediately before every archive creation the engine requires observed headroom of the source size plus a one-percent expansion allowance, 1 MiB for bookkeeping and 32 MiB of reserve. Unavailable or insufficient headroom causes a safe skip before an archive is written. This is a conservative working estimate; concurrent disk activity can also change available space during processing.

Cancellation stops the scan or processing queue at safe boundaries. Any files removed before cancellation retain their journals and backups. A crash before the deletion marker can be reconciled from the archive and original path. An archive whose journal is absent or unreadable is shown as an uncertain record; it cannot supply an automatically verified restoration path.

Restoration verifies the reviewed journal identity and archive hash, writes a new file without overwriting an existing file, verifies the content, restores creation and last-modified timestamps and supported file attributes, and checks inherited access permissions. The original parent must remain present and ordinary, with matching security permissions. Changed originals and occupied destinations produce a conflict. Finalized restoration is recorded so a later external deletion cannot trigger stale rollback. Last-access time, disk allocation, file ID and custom security metadata outside the supported subset are outside the restoration contract.

Archives remain available after cleanup and restoration unless the user explicitly releases a redundant archive after its restore has been finalized. Reviewing a retained archive is a separate read-only operation for the selected item. Release requires the final marker, the same journal, exact original content, metadata and security data, and the verified archive. The original and unresolved backups are retained. Interrupted release is recorded durably and reconciled with the archive's presence. The backup directory occupies space; logical file sizes and actual allocated bytes differ. Available space is observed on the affected volume and can also change because unrelated programs are running. The program reports the observed change.


## Scan categories and cancellation

Choose the current-user temporary files, DirectX shader cache and Explorer thumbnail cache categories before scanning. These three are initially selected. The separate crash dump category is initially unchecked. Changing the category selection clears the previous preview and checked files. The next scan records the selected categories and offers their verified candidates. At least one category is required.

**Application crash dumps (optional)** examines direct ordinary `.dmp` files in the documented default `%LOCALAPPDATA%\CrashDumps` folder. Winquora checks the Windows minidump signature, version and bounded stream-directory metadata before displaying the candidate and again on the exclusively held source before archiving. The same minimum age, size, path, identity, security, exclusions and verified recovery rules apply. Dumps may be valuable for troubleshooting and may contain application memory. Their compressed backups stay in the protected per-user archive. Windows Error Reporting configuration and dump acquisition are outside this cleanup operation.

[Windows LocalDumps location](https://learn.microsoft.com/en-us/windows/win32/wer/collecting-user-mode-dumps) · [Minidump header structure](https://learn.microsoft.com/en-us/windows/win32/api/minidumpapiset/ns-minidumpapiset-minidump_header) · [Minidump directory structure](https://learn.microsoft.com/en-us/windows/win32/api/minidumpapiset/ns-minidumpapiset-minidump_directory).

The minimum age selector offers 14 days (default), 30 days or 90 days. Both creation and last-write times must meet the selected minimum. Choosing a different age clears the previous preview and file selection. The scan records the exact selected age and UTC cutoff. Apply verifies the original native file identity and both timestamps against the reviewed cutoff and current eligibility before archiving and again before removal; an altered, stale or overly broad preview is refused.

The preview provides observed per-category counts of examined entries, eligible file candidates and their logical sizes, excluded paths encountered, files below the minimum age, unsupported/unsafe entries or ineligible file sizes, verification failures and traversed directories. Traversal failures are separate observations. Missing category roots, scan limits and selected categories that were not reached are identified. These measurements describe the enumerated scope. Skipped paths are omitted from the breakdown, and reserved exclusion counts describe encountered paths rather than potential savings.

The candidate preview contains a local filename/path search, largest/newest/path sorting and a selected-files-only view. These controls filter the displayed candidates without changing their recorded identity or silently adding a selection. A category selection action under filtering applies to matching candidates, and the selection summary identifies checked files outside the current view. The final confirmation still lists every selected exact path.

## Persistent exact-path exclusions

Select a single reviewed candidate and choose **Exclude selected path**. The confirmation shows the exact path. The exclusion is stored in a protected current-user metadata record and applies to later scans even if an application regenerates the file. Exact paths are compared case-insensitively for conservative protection on Windows. This can also protect case-only aliases in a case-sensitive directory. Other files in the same folder remain eligible according to the current category and age criteria.

The exclusions list shows active records and unavailable records. Refresh and cancellation apply to the list independently. To remove a record, review and confirm the exact entry. Any change invalidates the previous preview and selected files. Cleanup scans and apply require a complete verified list. Apply checks the reviewed exclusion revision and the exact selected paths while holding the existing transaction locks before writing archives, and rechecks the revision before native source removal. If a change appears during archive preparation, the original remains present and further removal stops. Existing cleanup history and restoration remain available.

A malformed record can be individually removed only when its exact ordinary private file identity, security and bounded byte hash were verified, and then reverified at removal. The UI identifies the potential loss of an unknown path protection. Other inaccessible, redirected, nonprivate or oversized records remain unavailable for automatic removal. Resolve the explicitly identified metadata record before a new cleanup. There is no automatic reset. The application never uses excluded paths as file deletion targets; removing an exclusion removes only its private metadata record.

The alternate-volume chooser and the read-only archive review can be canceled. Canceling volume discovery keeps the previous destination and preview. Canceling archive verification discards the result before showing the release confirmation. Cleanup can also stop while waiting for the transaction lock, leaving the original data and journal unchanged for a request that has yet to acquire the lock.

## Verify a retained backup

Choose **Verify backup** on an eligible history entry to read and check the retained archive without initiating recovery or release. The report identifies the original path, current recorded archive location, volume availability, verification time and result. It checks the recorded compressed SHA-256 when available and always checks the decompressed content against the original SHA-256. Legacy journals without a compressed hash explicitly report payload-only verification. Cancellation discards any late result.

Actual restoration repeats archive, source and volume checks. For records with a compressed hash, it verifies that hash using the held archive handle before copying from the archive. The restored content and metadata are verified before committing the original path. A verification result is an observation at the time of the read.

When an interrupted restore has already produced the exact original file but its durable completion marker is missing, history offers **Finalize restore**. The reviewed original and archive are read-locked, their bytes and metadata are checked again, and the marker is written only after both pass. A stale finalize-only approval cannot create a missing file. Previously completed restoration with a subsequently absent original is identified in history; the retained archive remains verifiable and completed recovery does not automatically repeat. Cleanup journals, preparation and release intent records are checked for the exact known field sets and scalar types; duplicate keys, unknown fields and coercions are unavailable for recovery. Published alpha.11 and alpha.12–14 journal layouts remain supported alongside the current layout.

Choose **Verify session backups…** in a cleanup session to inspect the retained archive entries together. The verified raw/payload, legacy payload-only, unavailable, failed and cancelled outcomes are recorded for each reviewed original path. The scan reports actual completed items, can stop between or during reads, and preserves observations already completed. Each archive repeats the independent current journal, volume, native identity, permission and content checks. No restore, release or file removal is initiated by session verification.

## Separate backup volume

The default storage location is selected initially. **Choose backup volume** lets you explicitly select a different ready fixed, local NTFS drive-letter volume. Winquora displays its exact private directory, volume identity and observed capacity. Changing the destination clears the previous preview and selection. The next scan checks the destination identity and shows available space on both volumes, the largest selected archive workspace and the 4 MiB local journal reserve.

The alternate folder is derived from the volume and current Windows user SID. The engine creates it with protected user-owned access rules only after confirmation. Source files are deleted only after the verified archive is flushed on the chosen volume and the local journal is written and read back. An incompressible selected file can release source-volume space in this mode while consuming space on the backup volume. Logical file and archive sizes, and observed available-space changes, are reported independently.

The local journal records the mount-manager volume identifier and serial number. It also records preparation before creating an external archive so an interrupted operation remains visible. Backup paths are derived from a currently verified mapping for the same volume, including after a drive-letter change. Missing or changed volumes and inaccessible private folders block automatic recovery. Reconnect the recorded volume and refresh history; no different volume is used as a fallback. A durable completed archive-release marker remains recorded when the volume is later disconnected. Unresolved archives are retained for manual review.

## Additional storage analysis

The Storage page shows live fixed and removable local volume capacity, used space and current-user available space when Windows reports consistent values. A lack of capacity information is shown as unavailable. Available user space is distinguished from volume-wide free space when they differ.

**Analyze large files** opens a local folder picker and offers 10 MiB, 100 MiB, and 1 GiB thresholds. It reads only file metadata, enumerates up to 100,000 entries, skips links and offline files, exposes unavailable records, and shows the 200 largest matches in descending order. It also aggregates the logical sizes of all examined files into the selected folder's first-level folder groups, showing up to 50 groups and a chart of the largest four. Logical sizes and results from a partial scan are identified. There is no deletion action for large-file results.

The [Physical disk health card](STORAGE_HEALTH.md) offers explicit refresh and cancellation, Windows-reported status and verified associated reliability counters. The storage inventory retains Windows volume, physical disk, reliability counter, dirty-bit and disk-event reports where providers support them. The TRIM button reads notification configuration, while the Windows storage settings link opens the native controls. A dedicated **Check file system** action on each supported volume requires administrator access and confirms its current volume identity before launching the Windows read-only CHKDSK command. [Filesystem check](FILESYSTEM_CHECK.md).

History loading can be canceled or refreshed from either Storage or Recovery. Requests already running are shared. A damaged journal remains visible with an unavailable or uncertain state. Recovery and archive release actions require verified records.

## Windows interfaces

- [Reparse points and file operations](https://learn.microsoft.com/en-us/windows/win32/fileio/reparse-points-and-file-operations)
- [GetFinalPathNameByHandle](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-getfinalpathnamebyhandlew)
- [SetFileInformationByHandle](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-setfileinformationbyhandle)

Cleanup and rollback tests use isolated fixture directories with old files, hardlinks, alternate streams, altered contents, damaged archives and interrupted journal markers. No production cleanup is executed during development on the owner's computer.
