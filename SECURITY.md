# Security Policy

Security is very important to us. If you discover any issue regarding security, please disclose the information responsibly by sending an email to security@count.ly and not by creating a GitHub issue.

## Parts of the SDK (SBOM)

Each GitHub release has the file `countly-unity-sdk.<version>.cdx.json`. It lists every library that the SDK brings into a game, in the CycloneDX 1.6 format. The property `countly:condition` of a library tells which games get it:

- iBoxDB is in the package of the SDK, so every game has it.
- The Android libraries are only in Android games that switch push notifications on.
- Newtonsoft.Json has no version in the list, because each game installs its own.
