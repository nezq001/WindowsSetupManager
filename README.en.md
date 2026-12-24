<p align="center">
  <img src="branding/Winluma.png" alt="" width="96">
</p>
<h1 align="center">Winluma</h1>
<p align="center"><strong>Make Windows yours.</strong><br>
Review Windows 11 settings, find compatible drivers and undo supported changes.</p>
<p align="center">
  <a href="https://github.com/nezq001/WindowsSetupManager/releases/latest"><strong>Download latest release</strong></a> ·
  <a href="#features">Features</a> ·
  <a href="#docs">Documentation</a> ·
  <a href="README.md">Русский</a>
</p>
<p align="center">
  <a href="https://github.com/nezq001/WindowsSetupManager/releases"><img alt="GitHub Release" src="https://img.shields.io/github/v/release/nezq001/WindowsSetupManager?color=207c69"></a>
  <img alt="Windows 11 x64" src="https://img.shields.io/badge/Windows_11-x64-4057bd">
  <a href="LICENSE"><img alt="MIT" src="https://img.shields.io/badge/license-MIT-586170"></a>
</p>

**Winluma 1.2.0 is in development.** The current [stable release, 1.1.0](https://github.com/nezq001/WindowsSetupManager/releases/tag/v1.1.0) still uses the name **Winquora**. Its installer and app are unsigned. The preview below shows the development build.

![System overview in the Winluma development build](docs/screenshots/dashboard.png)

<p align="center">
  <a href="docs/screenshots/drivers.png"><img alt="Driver Center" src="docs/screenshots/drivers.png" width="32%"></a>
  <a href="docs/screenshots/profiles.png"><img alt="Profiles" src="docs/screenshots/profiles.png" width="32%"></a>
  <a href="docs/screenshots/tweaks.png"><img alt="Windows tweaks" src="docs/screenshots/tweaks.png" width="32%"></a>
</p>
<p align="center"><a href="docs/screenshots/drivers.png">Driver Center</a> · <a href="docs/screenshots/profiles.png">Profiles</a> · <a href="docs/screenshots/tweaks.png">Windows tweaks</a></p>

<a id="features"></a>

## What you can do

- **Driver Center** compares your devices with local packages, Windows Update and supported vendor catalogs. Review the hardware match, version and source before installing.
- **Windows tweaks** lets you choose individual settings and inspect the proposed changes before applying them.
- **Profiles** gives you four starting points — Gaming, Work, Developer and Balanced. Adjust the selection, save it or export it as JSON.
- **Diagnostics** shows available system, storage and network data. Review startup items, service dependencies and Windows integrity checks.
- **Software Center** installs selected packages through WinGet. It requires Windows App Installer and access to a package source.
- **Backup and recovery** lets you inspect saved changes and restore supported settings, temporary files and driver packages. Recovery depends on the original backup and current state.

## Download and install

Requires **Windows 11 x64** and .NET Framework 4.8 or later. Choose a file from the [1.1.0 release](https://github.com/nezq001/WindowsSetupManager/releases/tag/v1.1.0).

| Package | When to use it |
|---|---|
| [Setup x64](https://github.com/nezq001/WindowsSetupManager/releases/download/v1.1.0/WindowsSetupManager-Setup-x64.exe) | Install for all users or upgrade 1.0.0 in place. Includes the administrator component for driver changes. |
| [Portable x64](https://github.com/nezq001/WindowsSetupManager/releases/download/v1.1.0/WindowsSetupManager-Portable-x64.zip) | Extract into a separate folder and run WindowsSetupManager.exe. Driver installation and rollback require Setup. |

**Before running 1.1.0**, compare the file's SHA-256 with [SHA256SUMS.txt](https://github.com/nezq001/WindowsSetupManager/releases/download/v1.1.0/SHA256SUMS.txt). A checksum checks file contents but cannot identify the publisher. Windows may display a SmartScreen warning. This release can find new versions. Install updates manually. App rollback is unavailable in 1.1.0.

## Safety and privacy

System inventory and journals stay on your PC. You can start with a read-only review. Administrative actions may require UAC or an elevated session. Driver packages undergo compatibility and signature checks. Back up important files separately.

Update checks, driver searches and package downloads contact external services. Automatic release checks are off by default. Winluma provides no remote-control service. See the [security policy](SECURITY.md) for details.

<a id="docs"></a>

## Documentation and support

- [Getting started, FAQ and troubleshooting](docs/user/README.md#english) · [Known limits](docs/user/KNOWN_ISSUES.md)
- [Test results](docs/testing/TEST_RESULTS.md) · [Changes](CHANGELOG.md) · [Build and contribution guide](CONTRIBUTING.md)
- [Report a problem](https://github.com/nezq001/WindowsSetupManager/issues) without sharing personal data. Report security issues [privately](SECURITY.md).

The project uses the [MIT license](LICENSE). Bundled third-party tools retain their own licenses.
