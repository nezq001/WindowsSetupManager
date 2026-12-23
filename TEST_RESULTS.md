# Test results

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
