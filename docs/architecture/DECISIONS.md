# Architecture and product decisions

- Existing WPF/.NET Framework application and Git history are retained. Migration to another stack is not required for this release.
- Winluma is the product name. Keep the installer AppId, service and driver journal paths, executable names, registry keys, broker path and protocol identifiers to upgrade existing installations in place. [Migration notes](../user/README.md) · [Previous naming review](../BRAND_REVIEW.md).
- Local computer assessment reports observed counts, unavailable data, and explicit review actions. It does not manufacture an overall health score.
- Testing on the owner's PC is read-only or uses isolated test state. Driver, startup and application mutations run only with explicit user selection in the product; real test mutations are restricted to disposable CI or lab systems.
