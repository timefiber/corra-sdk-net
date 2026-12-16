# Changelog

All notable changes to the Corra SDK for .NET. The format follows Keep a Changelog; versions follow
Semantic Versioning (all packages share one version).

## [Unreleased]

## [1.0.0] - unreleased

First release of `Corra.Core`, `Corra.Intelligence`, `Corra.DataWarehouse`, `Corra.DBaaS` and
`Corra.Extensions.NETCore.Setup` (net8.0 and netstandard2.0; SourceLink, deterministic builds, `.snupkg`
symbols). Set the date when the release tag is pushed (see RELEASING.md).

### Added
- Generated from the final 2026-12-16 contracts (Corra Intelligence 65 operations, Corra DBaaS 114, Corra Data
  Warehouse 18); `generator/contracts/SOURCES.md` records each contract's repo, commit and sha256.
- `Corra.Core`: Corra account access-key credential chain (code, environment, `~/.corra/credentials`
  profiles), OAuth 2.0 client-credentials token per product (cached, renewed under 60 s and once after
  `TOKEN_EXPIRED`), standard retries (5 attempts; connection failures, 429 and 503 always; 500/502/504 and read
  timeouts only for retry-safe or keyed calls; full jitter from 0.5 s to 20 s; `Retry-After` up to 120 s),
  per-attempt and connect timeouts, `ResponseMetadata` (request id, status, idempotency replay, rate limit,
  deprecation), one deprecation Warning per client and operation (`Corra.Deprecation`), eight exception
  categories plus one exception per error code (names shared with the other Corra SDKs), RFC 9457 problem
  members on exceptions, `IAsyncEnumerable` paginators, waiter definitions, `CorraSecret`,
  `Microsoft.Extensions.Logging` with secret redaction, User-Agent.
- Every operation: an `Idempotency-Key` per call where the contract takes one; `x-corra-idempotent` operations
  are retried like GETs; `x-corra-availability: planned` operations (only Intelligence `ListWorkspaces`) are
  refused before sending unless `EnablePlannedOperations`.
- `GetCallerIdentityAsync` on all three products (Intelligence's `/auth/me` is `GetCurrentPrincipalAsync`).
- `Corra.DataWarehouse`: drop folders, uploads, files, sources, pipelines and runs, marts;
  `FileDropTransferUtility` / `UploadFileAsync` (8 MiB parts, parallel, SHA-256, resume, progress); waiters
  `UploadLoaded`, `UploadCompleted`, `PipelineRunComplete`.
- `Corra.Intelligence`: paginators from `max_results` / `next_token`; waiters `AnalysisRunComplete`,
  `DiscoveryRunComplete`, `AnswerInsightsReady`, `ScheduledAnalysisRunComplete`.
- `Corra.DBaaS`: paginators from `limit` / `cursor` (`page.next_cursor`) and `after_seq`; waiters generated from
  `x-corra-waiters`; 202 answers on `Accepted`; `DeliverDatabaseUserCredentialPasswordAsync` (sealed delivery:
  P-256 ECDH-ES+A256KW, A256GCM, `corra_bind` checked; .NET 8 only).
- `Corra.Extensions.NETCore.Setup`: `GetCorraOptions()` from `IConfiguration`, `AddCorraService<T>()`.

### Changed

Contract fixes made before the first release (2026-12-16):

- Corra Data Warehouse: a pipeline operation's `Result` is typed (`PipelineOperationResult`: `RunId` for
  `GetPipelineRunAsync`, `RuntimeRunId`) and so is `Error` (`Code`, `Message`).
- Corra Intelligence: `CreateScheduledAnalysisAsync`, `UpdateScheduledAnalysisAsync` (needs `Version`) and
  `PreviewScheduleAsync` take typed members (`ScheduleSource`, `ScheduleTiming`, `ScheduleThreshold`,
  `ScheduleGlobalFilter`); the recurrence stays a `JsonElement` (one of the five recurrence shapes).
- Corra DBaaS: `QuotePriceAsync`, `PlanDatabaseAsync`, `PlanRestoreAsync` and `PlanBackupPolicyChangeAsync` are
  retried like reads.

[Unreleased]: https://github.com/timefiber/corra-sdk-net/compare/v1.0.0...HEAD
[1.0.0]: https://github.com/timefiber/corra-sdk-net/releases/tag/v1.0.0
