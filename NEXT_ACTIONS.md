# Next actions

## 1.1.0 release candidate

Read [acceptance results](TEST_RESULTS.md) and [the signing procedure](docs/RELEASE.md). Provide a trusted Code Signing identity and an independent CMS identity on the signing machine. Verify the timestamped release on a clean machine with normal UAC and repeat acceptance against the actual signed assets. Use the [prepared notes](docs/releases/1.1.0.md) for the draft. Do not promote the unsigned CI pair or the synthetic 1.1.1 fixture.

## Published 1.0.0

[Winquora 1.0.0](https://github.com/nezq001/WindowsSetupManager/releases/tag/v1.0.0) was built from `763f31f573d038bd44f287d54abb7af1eacd2330`. Both package hashes match [the laboratory pins](tests/driver-vm/media-sha256.txt). See [test results](TEST_RESULTS.md) for the Windows 11 upgrade, offline launch and maintenance checks.

1. Use the published-package workflow with verified hashes for future Windows 11 installation and upgrade acceptance.
2. Extend the [driver batch lab](tests/driver-lab.md) to additional device classes and test physical Windows 11 Home and Pro hardware, including OEM graphics drivers.
3. Publisher signing requires an authorized signing identity. Winquora remains the preliminary brand pending a final naming decision.
