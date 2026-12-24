# Next actions

[Winquora 1.0.0](https://github.com/nezq001/WindowsSetupManager/releases/tag/v1.0.0) was built from `763f31f573d038bd44f287d54abb7af1eacd2330`. Both package hashes match [the laboratory pins](tests/driver-vm/media-sha256.txt). See [test results](TEST_RESULTS.md) for the Windows 11 upgrade, offline launch and maintenance checks.

1. Use the published-package workflow with verified hashes for future Windows 11 installation and upgrade acceptance.
2. Extend the [driver batch lab](tests/driver-lab.md) to additional device classes and test physical Windows 11 Home and Pro hardware, including OEM graphics drivers.
3. Publisher signing requires an authorized signing identity. Winquora remains the preliminary brand pending a final naming decision.
