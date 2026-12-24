# Startup Manager

The Startup page groups current-user Run registrations, the current-user Startup folder and a read-only inventory of scheduled startup tasks. Windows startup settings and an independent inventory of other Windows startup sources remain accessible from the same page.

## Current-user Run registrations

A supported `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` string or expandable string can be selected, reviewed and explicitly disabled. The local journal preserves the exact unexpanded command and registry type. The journal is flushed and read back before removing the source registration. Restoration rechecks the reviewed journal and current registration, and retains a differing registration as a conflict. Strict journal decoding declines malformed or ambiguous metadata. Previously created canonical v1 records remain supported.

**Inspect file signature…** is available for supported local paths in Run registrations and scheduled task executable fields. The result describes the exact displayed file, including any launcher used by the registration. Paths with ambiguous command tokens, network locations or redirects are unavailable. Only the embedded Authenticode signature and locally available trust data are checked. The check does not launch the registration or change its state.

## Current-user Startup folder

Choose **Read Startup folder** to obtain an explicitly requested local observation. The supported folder is the current user's Windows Known Folder inside that user's profile, on a ready fixed NTFS volume with the private backup directory on the same volume. Direct ordinary `.lnk` and `.url` files are candidates. The engine checks the canonical native path, ordinary directory and file identity, links, alternate streams, file size and supported security metadata. A redirected or unavailable root, a partial inventory, unsupported permissions or an uncertain record remains visible. Discovery never opens a shortcut target or launches its contents.

Select **Disable shortcut…** and confirm the exact original path. Winquora creates a durable protected journal record before renaming the exact held file handle into its current-user private backup directory with an inert `.held` filename. The same-volume native rename preserves the original file identity and byte content. The held file and its metadata are reverified. The change takes effect at the next Windows sign-in.

Windows can modify inherited access entries on a cross-directory rename. The v2 journal records the original inherited access descriptor and source parent security evidence. The held ACL must retain the same owner and group, use only the original approved principals and grant no additional access. The observed held descriptor is recorded separately. Returning the original file requires the exact source parent evidence; Winquora repairs the inherited DACL through the held file handle when needed and checks the exact original descriptor before recording restoration.

The Startup folder history distinguishes prepared, disabled, restore-pending, restored, conflicting and unavailable records. A recorded shortcut can be restored with an explicit confirmation and a fresh verification of the journal, current known folder identity, held file and original path. A conflicting existing file is preserved. The inverse intent is recorded before the native no-overwrite rename, followed by validation of the restored file. Interrupted operations are reconciled using the observed exact identities; a historical completed record remains visible in the recovery history.

Journal and marker files are staged, flushed, verified and published through native no-replace rename in the protected backup directory. Empty ordinary private legacy quarantine, restore-intent and completion markers can be recovered after explicit validation of the exact journal and held or restored shortcut. Unexpected nonempty metadata remains available for manual review. Unpublished private staging records are shown separately from verified transactions, and unrelated verified shortcut recovery stays available.

The inventory is bounded to 256 transaction records and ordinary shortcut files up to 1 MiB, with an overall file verification/retained-content budget. New operations require complete observations, ordinary supported access rules and a standard user session. If a destination exists or a folder/backup identity changes, review the current inventory before another action. Winquora performs no shortcut execution and no automatic retargeting to another folder.

The Startup section of [Recovery Center](RECOVERY_CENTER.md) observes Run and Startup Folder journals independently. It exports generic status and safe identifiers by default; recorded local file paths are available only through the explicit path option.

Microsoft documentation for the implementation includes [Known Folder IDs](https://learn.microsoft.com/en-us/windows/win32/shell/knownfolderid), [SHGetKnownFolderPath](https://learn.microsoft.com/en-us/windows/win32/api/shlobj_core/nf-shlobj_core-shgetknownfolderpath) and [FILE_RENAME_INFO](https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-file_rename_info).

## Startup folder native rename interface

Relative renaming uses a pinned, validated destination directory handle and the current shortcut's exact retained file handle. The target is a validated direct basename, with replacement disabled. Native `FileRenameInformation` status is checked and the resulting identity is independently verified. Microsoft documents the relative directory-root semantics in [FILE_RENAME_INFORMATION](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/ntifs/ns-ntifs-_file_rename_information) and [ZwSetInformationFile](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/wdm/nf-wdm-zwsetinformationfile) (user-mode applications use the Nt entry point).

## Scheduled Startup tasks

Choose **Read Startup tasks** to inspect local Task Scheduler entries with observed boot or logon triggers, together with entries that could not be classified. Winquora reports the exact registered task path, enabled flag, native status and last result, available run times, trigger type, account category and available executable path. Task command arguments and raw XML are not displayed. The list supports literal name/path filtering, pagination and cooperative cancellation.

The local read includes hidden entries visible to the current account, within 512 folders, 2,048 tasks, bounded XML size and a cooperative 15-second budget. Windows COM calls may finish after cancellation. Unavailable folders, unclassified or incomplete entries and reached limits are shown explicitly. The separate **Open Task Scheduler** button opens the Windows management console for user-directed task actions.
