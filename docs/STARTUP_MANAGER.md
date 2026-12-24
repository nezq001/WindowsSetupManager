# Startup Manager

The Startup page groups current-user Run registrations and the current-user Startup folder. Windows startup settings and an independent inventory of other Windows startup sources remain accessible from the same page.

## Current-user Run registrations

A supported `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` string or expandable string can be selected, reviewed and explicitly disabled. The local journal preserves the exact unexpanded command and registry type. The journal is flushed and read back before removing the source registration. Restoration rechecks the reviewed journal and current registration, and retains a differing registration as a conflict. Strict journal decoding declines malformed or ambiguous metadata. Previously created canonical v1 records remain supported.

## Current-user Startup folder

Choose **Read Startup folder** to obtain an explicitly requested local observation. The supported folder is the current user's Windows Known Folder inside that user's profile, on a ready fixed NTFS volume with the private backup directory on the same volume. Direct ordinary `.lnk` and `.url` files are candidates. The engine checks the canonical native path, ordinary directory and file identity, links, alternate streams, file size and supported security metadata. A redirected or unavailable root, a partial inventory, unsupported permissions or an uncertain record remains visible. Discovery never opens a shortcut target or launches its contents.

Select **Disable shortcut…** and confirm the exact original path. Winquora creates a durable protected journal record before renaming the exact held file handle into its current-user private backup directory with an inert `.held` filename. The same-volume native rename preserves the original file identity and byte content. The held file and its metadata are reverified. The change takes effect at the next Windows sign-in.

The Startup folder history distinguishes prepared, disabled, restore-pending, restored, conflicting and unavailable records. A recorded shortcut can be restored with an explicit confirmation and a fresh verification of the journal, current known folder identity, held file and original path. A conflicting existing file is preserved. The inverse intent is recorded before the native no-overwrite rename, followed by validation of the restored file. Interrupted operations are reconciled using the observed exact identities; a historical completed record remains visible in the recovery history.

The inventory is bounded to 256 transaction records and ordinary shortcut files up to 1 MiB, with an overall file verification/retained-content budget. New operations require complete observations, ordinary supported access rules and a standard user session. If a destination exists or a folder/backup identity changes, review the current inventory before another action. Winquora performs no shortcut execution and no automatic retargeting to another folder.

The Startup section of [Recovery Center](RECOVERY_CENTER.md) observes Run and Startup Folder journals independently. It exports generic status and safe identifiers by default; recorded local file paths are available only through the explicit path option.

Microsoft documentation for the implementation includes [Known Folder IDs](https://learn.microsoft.com/en-us/windows/win32/shell/knownfolderid), [SHGetKnownFolderPath](https://learn.microsoft.com/en-us/windows/win32/api/shlobj_core/nf-shlobj_core-shgetknownfolderpath) and [FILE_RENAME_INFO](https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-file_rename_info).

## Startup folder native rename interface

Relative renaming uses a pinned, validated destination directory handle and the current shortcut's exact retained file handle. The target is a validated direct basename, with replacement disabled. Native `FileRenameInformation` status is checked and the resulting identity is independently verified. Microsoft documents the relative directory-root semantics in [FILE_RENAME_INFORMATION](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/ntifs/ns-ntifs-_file_rename_information) and [ZwSetInformationFile](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/wdm/nf-wdm-zwsetinformationfile) (user-mode applications use the Nt entry point).
