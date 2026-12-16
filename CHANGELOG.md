# Changelog

All notable changes to the Corra SDK for .NET. The format follows Keep a Changelog; versions follow
Semantic Versioning (all packages share one version).

## [Unreleased]

## [1.0.0] - unreleased

First release of `Corra.Core`, `Corra.Intelligence`, `Corra.DataWarehouse`, `Corra.DBaaS` and
`Corra.Extensions.NETCore.Setup`, plus the optional `Corra.Mcp` (net8.0 and netstandard2.0; SourceLink, deterministic builds, `.snupkg`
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
- `Corra.Mcp` (new, optional package; depends on the official MCP C# SDK `ModelContextProtocol.Core` 2.4.1, nothing
  else changes): connect AI agents to Corra's MCP servers. `CorraWarehouseMcpClient.ConnectAsync()` signs a Corra
  Warehouse MCP workload in with OAuth client credentials (`private_key_jwt`, ES256/RS256/PS256, or the client
  certificate alone where mTLS is offered) at the token endpoint found by discovery (RFC 9728 protected-resource and
  RFC 8414 authorization-server metadata, each checked), caches the access token and renews it at min(60 s, half its
  life) single-flight, and renews once more and retries after a `401` (`WarehouseMcpAuthHandler`, usable with your
  own `HttpClientTransport`: `CreateTransport()`). Typed methods per tool (`ListDatasetsAsync`, `FindMetricsAsync`,
  `GetMetricDefinitionAsync`, `QueryMetricAsync` with job polling, `GetQueryJobAsync`, `CancelQueryJobAsync`,
  `RunValidatedSqlAsync`); `WarehouseMcpCatalog` (tool, argument, resource and prompt names) generated from the
  server's `contracts/mcp-tools.json` (copy and sha256 in `generator/contracts/SOURCES.md`). Token errors and refused
  or failed tool calls throw the SDK's exception categories (`InvalidClientException`, `UnauthorizedClientException`,
  `TemporarilyUnavailableException`…; a deny `reason` or failure `code` as `ErrorCode`). Settings from code,
  `CORRA_MCP_WAREHOUSE_*` / `CORRA_MCP_CAPABILITIES_URL`, or `mcp_*` keys in `~/.corra/config`.
  `CapabilitiesMcp`: Corra Capabilities MCP server URLs and discovery (the person consents in a browser; no
  headless sign-in). Ed25519 workload keys are not supported in .NET (no Ed25519 in the base library): register a
  P-256 or RSA key.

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
