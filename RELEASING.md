# Releasing the Corra SDK for .NET

All six packages (`Corra.Core`, `Corra.Intelligence`, `Corra.DataWarehouse`, `Corra.DBaaS`,
`Corra.Extensions.NETCore.Setup`, `Corra.Mcp`) share one version and are released together from
https://github.com/timefiber/corra-sdk-net (the URL lives in `CorraRepositoryUrl` in `Directory.Build.props`).

## One-time setup (owner)

1. nuget.org: account and profile for Timefiber; `Corra` ID prefix reservation requested
   (https://learn.microsoft.com/nuget/nuget-org/id-prefix-reservation).
2. nuget.org > Trusted Publishing > add a policy: repository owner `timefiber`, repository `corra-sdk-net`,
   workflow file `release.yml`, environment `nuget`.
3. GitHub repository > Settings > Environments > `nuget` (required reviewer: a release approver; deployment
   tags `v*`). Variable `NUGET_USER` = the nuget.org profile name that owns the policy (not a secret).
4. Fallback only if trusted publishing cannot be used: a nuget.org API key scoped to push `Corra.*`, stored as
   environment secret `NUGET_API_KEY` in `nuget`, and the push step in `release.yml` changed to use it
   (drop the `NuGet/login` step). Rotate it before it expires.

## Release steps

1. Make sure `develop` CI is green, merge to `main`.
2. Bump `CorraSdkVersion` in `Directory.Build.props` (Semantic Versioning; `AssemblyVersion` stays `1.0.0.0`
   for the whole 1.x line so binding redirects are not needed; change it only on a major version).
3. In `CHANGELOG.md` move the `[Unreleased]` entries under `## [X.Y.Z] - YYYY-MM-DD` and update the compare
   links at the bottom.
4. Commit (`Platform: Corra SDK for .NET X.Y.Z`), then tag and push:
   ```sh
   git tag -s vX.Y.Z -m "Corra SDK for .NET X.Y.Z"   # -a if you do not sign tags
   git push origin main vX.Y.Z
   ```
5. Approve the `nuget` deployment when GitHub asks.

## What the workflows do

- `ci.yml` (push to `main`/`develop`, pull requests): generator `--check` (the code matches the contracts),
  restore, build (net8.0 + netstandard2.0, warnings as errors), tests on Ubuntu and Windows, `dotnet pack`
  and a check that every package has its `.snupkg`, README, icon, Apache-2.0 licence expression and the
  repository URL + commit.
- `release.yml` (tag `v*`):
  1. **build**: fails unless the tag equals `v` + `CorraSdkVersion`; builds (deterministic,
     `ContinuousIntegrationBuild`, SourceLink), tests, packs, writes a build provenance attestation
     (`actions/attest-build-provenance`) for every `.nupkg`/`.snupkg`, uploads them as an artifact.
  2. **publish** (environment `nuget`): `NuGet/login` exchanges the GitHub OIDC token for a short-lived
     nuget.org API key; `dotnet nuget push artifacts/*.nupkg --skip-duplicate` (the `.snupkg` symbols go with
     them). Re-running the job is safe: versions already on nuget.org are skipped.
  3. **github-release**: GitHub release for the tag with the packages attached.

Check afterwards: the packages on nuget.org (validation can take a few minutes), symbols on the symbol server,
`gh attestation verify Corra.Core.X.Y.Z.nupkg --repo timefiber/corra-sdk-net`.

## Rollback

nuget.org versions cannot be deleted or replaced, only unlisted and deprecated.

1. Unlist the bad version of every package (nuget.org > Manage package > Listing), or
   `dotnet nuget delete Corra.Core X.Y.Z --source https://api.nuget.org/v3/index.json --api-key <key>`
   (this unlists). Existing exact-version references still restore.
2. Mark it deprecated (Manage package > Deprecation) with the fixed version as the alternative; for a
   security problem also publish a GitHub security advisory.
3. Fix forward: release X.Y.(Z+1). Never reuse a version number or move a tag that was published.
