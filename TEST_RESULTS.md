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
