# Security

## Supported versions

Security fixes go into the latest minor release of the current major version (1.x). Upgrade to the latest
1.x package to receive them.

## Reporting a vulnerability

Please report security issues in the Corra SDK for .NET privately to Timefiber through
https://timefiber.co/contact?subject=security, not in a public issue. Include the package and version,
what you found and how to reproduce it. We acknowledge reports within two working days. You can also use GitHub private vulnerability reporting
(Security > Report a vulnerability) on https://github.com/timefiber/corra-sdk-net.

## How the SDK handles secrets

- Access keys (Corra account, Organisation > Access keys) are read from code, the environment
  (`CORRA_ACCESS_KEY_ID` / `CORRA_SECRET_ACCESS_KEY`), `~/.corra/credentials` or configuration (via
  `Corra.Extensions.NETCore.Setup`). Keep the secret in a secret store; never commit it.
- The secret leaves the process only to the Corra account token endpoint (HTTPS, HTTP Basic), once per
  900-second token; product APIs only ever see the bearer token.
- Logs and exception messages never carry the secret, tokens or `Authorization` headers: the SDK redacts
  them (`Corra.Internal.SecretRedactor`) and its tests check this.
- Resumable-upload state files (`~/.corra/uploads`) hold the upload ID, folder, file name, size, SHA-256
  and the part numbers sent; no secret and no file content.
- Give each access key only the roles it needs (for example Corra Data Warehouse **File uploader** limited
  to named drop folders), rotate keys before they expire, and revoke a key you no longer use.
