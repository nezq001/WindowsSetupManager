# Winquora

![Winquora provisional logo](branding/Winquora.png)

**Your PC. Your Rules.**

Winquora is a local Windows 11 x64 configuration, diagnostics and maintenance utility. It is the provisional brand of Windows Setup Manager; existing repository URLs, installation identity and local data paths are preserved until the final branding decision. No account or subscription is required.

## Interface

![Actual optimization page in light theme](docs/screenshots/optimization-light.png)

[Dark theme](docs/screenshots/settings-dark.png) · [Design system](DESIGN_SYSTEM.md).

[Service manager](docs/screenshots/services-dark.png) · [Storage cleanup preview using isolated test files](docs/screenshots/storage-cleanup-preview-light.png) · [Recovery Center on a disposable GitHub runner](docs/screenshots/recovery-overview-light.png) · [Physical disk health using fixture data](docs/screenshots/storage-health-light.png) · [System Restore using fixture data](docs/screenshots/system-restore-light.png) · [Startup folder using fixture data](docs/screenshots/startup-folder-light.png) · [Windows integrity using fixture data](docs/screenshots/integrity-light.png).

## Download

Download the installer or portable ZIP from [GitHub Releases](https://github.com/nezq001/WindowsSetupManager/releases). The installer includes the protected driver broker; Windows may request administrator approval. Extract the portable ZIP to a controlled directory for read-only inspection and regular user functions. Source and intermediate releases are public. These packages do not have publisher code signing yet. Check `SHA256SUMS.txt` for release integrity.

## Features

- Driver search through Windows Update, official vendor sources and signed Driver Store alternatives. Explicit selection, verification, backup, batch updates and rollback journal.
- Gaming, Work, Developer and Balanced profiles with 20 reversible settings, existing power plans, named custom profiles, tweak search and favorites.
- Local computer assessment, display and HDR diagnostics, security, storage, network and developer environment reports.
- Current-user Run registration and Startup folder shortcut management with independently verified, conflict-aware recovery; bounded read-only scheduled boot and logon task inventory. 17 optional current-user AppX entries with exact identity and dependency checks, software selection through WinGet and guided Windows maintenance. [Startup manager](docs/STARTUP_MANAGER.md).
- Windows services inventory with a bounded dependency overview, recent local SCM event diagnostics, native trigger and failure recovery policy inspection, reversible startup-mode and restricted runtime start/stop operations for own-process services in a fixed optional-service catalog, cooperative cancellation, verified target journals, a fresh read-only recovery readiness review and approval-bound recovery. [Service management](docs/SERVICE_MANAGER.md).
- Storage cleanup of old temporary files, shader cache, narrowly matched Explorer thumbnail cache files and explicitly opt-in recognized application minidumps with explicit pre-scan category and 14/30/90-day minimum age selection, persistent exact-path exclusions, actual scan progress, category skip counts, searchable and sortable candidate previews, explicit file selection and local reviewed-plan export, backup-space checks, verified compressed backups on the default or explicitly selected separate fixed NTFS volume, read-only retained-archive verification, raw and payload hash checks, conflict-aware restoration, explicit interrupted-restoration completion and separately confirmed release of redundant restored archives. Includes live volume overview and disk extents, Windows-reported physical disk health and associated reliability counters, native read-only large-file and folder analysis with observed allocation coverage, bounded 30-day storage-event diagnostics, per-volume device TRIM, NTFS dirty flag and separate Windows notification diagnostics, and a read-only filesystem check. [Storage cleanup](docs/STORAGE_CLEANUP.md) · [Physical disk health](docs/STORAGE_HEALTH.md).
- Detailed Windows component-store flags and DISM full scan through the native diagnostic API, plus captured SFC verification-only process output. Both provide explicit cancellation, completion evidence and reports. [Windows integrity diagnostics](docs/REPAIR_DIAGNOSTICS.md).
- Unified recovery overview for recorded profile, driver, startup, service and cleanup operations, read-only session archive integrity verification, explicit local report export and navigation to the individual restoration tools. Client Windows restore-point inventory and separately approved, independently verified creation. [Recovery center](docs/RECOVERY_CENTER.md) · [Windows restore points](docs/SYSTEM_RESTORE.md).

## Safety, privacy and development

The application reads local system information. No default telemetry is sent to the developer. Driver changes require a protected broker, user confirmation and signed compatible packages. A hardware driver update and reboot/rollback matrix on Windows 11 Home/Pro remains open.

The 1.1 development branch offers manual GitHub checks and optional daily or weekly checks at startup, disabled by default. Settings also offers beta and RC releases. Signed installations can download and verify both installers after confirmation, install the update and restore the cached predecessor. Portable and unsigned builds only check for releases. Moving from 1.0.0 requires a manual installation of the first production-signed release. [Signing and recovery](docs/RELEASE.md).

[Russian documentation](README.md) · [Optimization](docs/OPTIMIZATION.md) · [Driver Center](docs/DRIVER_CENTER.md) · [Architecture](docs/ARCHITECTURE.md) · [Security](SECURITY.md) · [License](LICENSE) · [Progress](PROGRESS.md) · [Issues](https://github.com/nezq001/WindowsSetupManager/issues).

Build on Windows with the .NET Framework x64 compiler using `build.ps1 -Test -Package`. Inno Setup 6 is required only for installer builds.
