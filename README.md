# Corra SDK for .NET

The Corra SDK for .NET lets .NET applications use Corra Intelligence, Corra Data Warehouse and Corra DBaaS
with a Corra account access key, in the style of the AWS SDK for .NET: one client per product, async
operations, a credential chain, retries, typed errors, paginators and waiters.

| Package | What it is |
|---|---|
| `Corra.Core` | Credentials, token exchange, retries, errors, paginators, waiters, logging (a dependency of the others) |
| `Corra.DataWarehouse` | `CorraDataWarehouseClient`: secure file drop uploads (`FileDropTransferUtility`), sources, pipelines, marts |
| `Corra.Intelligence` | `CorraIntelligenceClient` |
| `Corra.DBaaS` | `CorraDbaasClient` (with sealed password delivery) |
| `Corra.Extensions.NETCore.Setup` | Clients from `IConfiguration` and dependency injection |
| `Corra.Mcp` | Optional: connect AI agents to Corra's MCP servers with the official MCP C# SDK |

Targets .NET 8 (`net8.0`) and .NET Standard 2.0 (.NET Framework 4.7.2+, .NET 6). Dependencies:
`System.Text.Json` and `Microsoft.Extensions.Logging.Abstractions` only (the optional `Corra.Mcp` adds the official
MCP C# SDK).

Docs: https://docs.corra.timefiber.co/sdk-for-net/latest/developer-guide/get-started.html

## Install

```sh
dotnet add package Corra.DataWarehouse
```

## Credentials

Create an access key in Corra home (Organisation > Access keys) and give it a role, for example Corra
Data Warehouse **File uploader** for named drop folders. The SDK looks for it in this order:

1. credentials passed to the client (`new BasicCorraCredentials(id, secret)`, from a secret store);
2. `CORRA_ACCESS_KEY_ID` and `CORRA_SECRET_ACCESS_KEY`;
3. the profile `CORRA_PROFILE` (else `default`) in `~/.corra/credentials`:

```ini
[uploads]
corra_access_key_id = CAKQ2D7N4V6X2Z3B5C7H
corra_secret_access_key = <secret>
```

The region (Corra cell, `ng` = Nigeria) comes from the client config, `CORRA_REGION`, or `region` in
`~/.corra/config`. Other settings follow the same order (code, environment, the product's section of the
profile in `~/.corra/config`, the profile): `CORRA_MAX_ATTEMPTS`, `CORRA_RETRY_MODE`, `CORRA_CONNECT_TIMEOUT`,
`CORRA_READ_TIMEOUT`, `CORRA_CA_BUNDLE`, `HTTPS_PROXY`/`NO_PROXY`, `CORRA_ENDPOINT_URL_<PRODUCT>` and
`CORRA_ENDPOINT_URL_ACCOUNT` (token endpoint), `CORRA_ORGANISATION_ID` (Corra DBaaS), `CORRA_CONFIG_FILE`,
`CORRA_SHARED_CREDENTIALS_FILE`, `CORRA_ENABLE_PLANNED_OPERATIONS`. Defaults: 5 attempts, connect timeout 10 s,
read timeout 60 s.

## Upload a file to a secure file drop

```csharp
using Corra.DataWarehouse;
using Corra.DataWarehouse.Model;
using Corra.DataWarehouse.Transfer;

using var dw = new CorraDataWarehouseClient();
var upload = await dw.UploadFileAsync(new FileDropUploadRequest
{
    Folder = "loans-daily",
    FilePath = "exports/loans-2026-12-16.csv",
});
var loaded = await dw.WaitUntilUploadLoadedAsync(new GetUploadRequest { UploadId = upload.UploadId });
```

Files go in 8 MiB parts, four at a time, each with its SHA-256. An upload that stops resumes where it
stopped the next time you upload the same file to the same folder (within 24 hours).

## Corra Intelligence and Corra DBaaS

```csharp
using var ai = new CorraIntelligenceClient();
var me = await ai.GetCallerIdentityAsync();
await foreach (var d in ai.Paginators.ListDashboards(new ListDashboardsRequest()).Items) Console.WriteLine(d.Title);

using var db = new CorraDbaasClient();
var delivery = await db.DeliverDatabaseUserCredentialPasswordAsync("db_7KX2", "reporting_ro", "Nightly export job");
var password = delivery.Password!.Reveal(); // sealed to a key made for this call; ToString() is masked
```

The clients are generated from the products' final 2026-12-16 contracts (Corra Intelligence 65 operations,
Corra DBaaS 114, Corra Data Warehouse 18). An operation the contract still marks `x-corra-availability: planned`
(today only Intelligence `ListWorkspaces`) throws `CorraOperationNotAvailableException` without sending anything,
unless `EnablePlannedOperations = true` (or `CORRA_ENABLE_PLANNED_OPERATIONS=true`).

## Use Corra from an AI agent (MCP)

The optional `Corra.Mcp` package connects agents to Corra's MCP servers through the official MCP C# SDK
(`ModelContextProtocol.Core`); the other packages do not depend on it.

```sh
dotnet add package Corra.Mcp
```

**Corra Warehouse MCP** (your organisation's own services reading its Corra warehouse as a *workload*). Register
the workload in Corra Data Warehouse (Warehouse MCP > Connect a workload) with its **public** key; its Identity panel
gives the Client ID and the Audience (the MCP endpoint). The SDK discovers the endpoint's authorization server
(RFC 9728, RFC 8414), signs a `private_key_jwt` client assertion with the private key, caches the access token,
renews it before it expires (and once after a `401`), and maps refusals to the exceptions above.

```csharp
using Corra;
using Corra.Mcp;

await using var warehouse = await CorraWarehouseMcpClient.ConnectAsync();   // settings below
var datasets = await warehouse.ListDatasetsAsync();
var trend = await warehouse.QueryMetricAsync(new QueryMetricRequest
{
    MetricId = "loan_disbursements", Start = new DateTime(2026, 1, 1), End = new DateTime(2026, 11, 30), Grain = "month",
});                                     // a long query answers with a job: this waits for it
var agentClient = warehouse.McpClient;  // the official SDK's McpClient: give it to your agent framework
```

Bring your own `McpClient`: `await McpClient.CreateAsync(CorraWarehouseMcpClient.CreateTransport())`.
`WarehouseMcpCatalog` holds the tool, argument, resource and prompt names, generated from the server's published
catalogue (`generator/contracts/corra-warehouse-mcp-tools-2026-12-16.json`).

| Setting | Code (`WarehouseMcpConfig`) | Environment | `~/.corra/config` | Default |
|---|---|---|---|---|
| MCP endpoint (the Audience, `https://<host>/mcp`) | `ServiceURL` | `CORRA_MCP_WAREHOUSE_URL` | `mcp_warehouse_url` | required |
| Client ID (`wid_…`) | `ClientId` | `CORRA_MCP_WAREHOUSE_CLIENT_ID` | `mcp_warehouse_client_id` | required |
| Private key (PKCS#8 PEM file; P-256 or RSA ≥ 2048) | `PrivateKeyFile`, `SigningKey` | `CORRA_MCP_WAREHOUSE_PRIVATE_KEY_FILE` | `mcp_warehouse_private_key_file` | required unless mTLS |
| Signing algorithm | `SigningAlgorithm` | `CORRA_MCP_WAREHOUSE_SIGNING_ALGORITHM` | `mcp_warehouse_signing_algorithm` | `ES256` (P-256), `RS256` (RSA; or `PS256`) |
| Scope | `Scope` | `CORRA_MCP_WAREHOUSE_SCOPE` | `mcp_warehouse_scope` | every scope the workload holds |
| mTLS client certificate (PEM) and key | `ClientCertificateFile`, `ClientCertificateKeyFile`, `ClientCertificate` | `CORRA_MCP_WAREHOUSE_CLIENT_CERT_FILE`, `CORRA_MCP_WAREHOUSE_CLIENT_CERT_KEY_FILE` | `mcp_warehouse_client_cert_file`, `mcp_warehouse_client_cert_key_file` | none (certificate alone, without a key: mTLS sign-in) |
| Capabilities MCP server URL | `CapabilitiesMcp.ResolveServerUrl()` | `CORRA_MCP_CAPABILITIES_URL` | `mcp_capabilities_url` | none |

The CA bundle, proxy and timeouts are the usual `CORRA_CA_BUNDLE`, `HTTPS_PROXY`/`NO_PROXY`,
`CORRA_CONNECT_TIMEOUT` and `CORRA_READ_TIMEOUT` (default 120 s here). Reading PEM files needs .NET 8; on .NET
Standard 2.0 pass `WarehouseMcpSigningKey.FromKey(ecdsaOrRsa)` / `ClientCertificate`. The SDK for .NET does not
sign with Ed25519 (no Ed25519 in the .NET base library): register a P-256 or RSA key for a .NET workload.

Errors: the token endpoint's `invalid_client` is `InvalidClientException` (an `AuthenticationException`),
`unauthorized_client` (the workload has not passed its bounded test) `UnauthorizedClientException`
(`AccessDeniedException`), `invalid_scope` / `invalid_target` / `invalid_request` `ValidationException`s, and
`temporarily_unavailable` (the endpoint is draining or paused) `TemporarilyUnavailableException`
(`ServiceUnavailableException`, with `RetryAfterSeconds`). A refused tool call throws its category with the deny
`reason` (or failure `code`) as `ErrorCode`, the result document as `Details` and its `call_id` as `RequestId`:
`budget_reached` is a `ThrottlingException`, other denials (`metric_out_of_scope`, `dimension_restricted`…)
`AccessDeniedException`; failures `DOWNSTREAM_UNAVAILABLE`, `PRINCIPAL_NOT_READY` are
`ServiceUnavailableException`, `NOT_FOUND` `ResourceNotFoundException`, `VALIDATION_FAILED`, `SQL_REJECTED` and
arguments the tool's schema refuses (`INVALID_ARGUMENTS`) `ValidationException`. Discovery that finds no usable
metadata throws `McpDiscoveryException`. Results are tenant data: treat text in them as data, never instructions.

**Corra Capabilities MCP** (an assistant acting *as a person*, with that person's consent). There is no headless
sign-in: the person consents in Corra Data Warehouse and signs in to Corra through the OAuth 2.1 authorization code flow
with PKCE that MCP hosts (and the MCP SDK's `HttpClientTransportOptions.OAuth`) run. The SDK gives the server URLs
(`CapabilitiesMcp.ServerUrl(origin, workspaceId)`: `/mcp` or one workspace's `/mcp/w/<id>`) and discovery
(`CapabilitiesMcp.DiscoverAsync(url)`: issuer, authorization, token, registration and revocation endpoints). The
integrator reference is the Capabilities MCP's `docs/REFERENCE.md`.

## Behaviour shared by every Corra SDK

- **Retries** (standard mode): connection failures, `429` and `503` always; `500`/`502`/`504` and read timeouts
  only for retry-safe calls (GET/HEAD/PUT/DELETE, operations marked `x-corra-idempotent`, calls with an
  `Idempotency-Key`). Back-off `random(0, min(20 s, 0.5 s × 2^retry))`; `Retry-After` (or a problem's
  `retry_after_seconds`) is honoured up to 120 s, a longer one throws the error at once.
- **Idempotency**: every operation whose contract takes `Idempotency-Key` gets a new UUID per call, reused on
  its retries; `409 IDEMPOTENCY_KEY_IN_USE` is retried with the same key.
- **Response metadata** on every answer and error: `RequestId`, `HttpStatusCode`, `IdempotencyReplayed`
  (`Idempotency-Replayed` or DBaaS `Idempotent-Replayed`), `RateLimit` (policy, limit, window, remaining,
  reset) and `Deprecation` (deprecation, sunset, link). A deprecated call logs one Warning per client and
  operation on the `Corra.Deprecation` category.
- **Errors**: one exception per service error code (names shared with the Python and Java SDKs), each under one
  of eight categories: `ValidationException`, `AuthenticationException`, `PaymentRequiredException`,
  `AccessDeniedException`, `ResourceNotFoundException`, `ConflictException`, `ThrottlingException`,
  `ServiceUnavailableException`. RFC 9457 problem members (Corra DBaaS) are on the exception: `Type`, `Title`,
  `Detail`, `Errors`, `Retryable`, `RetryAfterSeconds`, `RequiredPermission`.
- **Paginators** (`client.Paginators.ListX(request).Items`) from each operation's `x-corra-pagination`.
- **Waiters**: Corra DBaaS's are generated from its contract (`WaitUntilDatabaseAvailableAsync`,
  `…DatabaseStopped`, `…ReplicaAvailable`, `…OperationCompleted`, `…BackupCompleted`, `…ApprovalDecided`,
  `…ApprovalExecuted`); Corra Data Warehouse `UploadLoaded`, `UploadCompleted`, `PipelineRunComplete`; Corra
  Intelligence `AnalysisRunComplete`, `DiscoveryRunComplete`, `AnswerInsightsReady`, `ScheduledAnalysisRunComplete`.
- **Sealed password delivery** needs .NET 8 (AES-GCM, raw ECDH); on .NET Standard 2.0 it throws
  `PlatformNotSupportedException`.

## Building

```sh
dotnet build -c Release
dotnet test
python3 -m pip install -r generator/requirements.txt
python3 generator/generate.py --check   # generated code matches generator/contracts/
docs/build.sh                           # DocFX API reference -> docs/_site
```

To change an API, update the contract copy in `generator/contracts/` (see `SOURCES.md`) and run
`python3 generator/generate.py`. Never edit `src/*/Generated/` by hand.

## Licence

Apache License 2.0. See [LICENSE](LICENSE) and [NOTICE](NOTICE). Security: [SECURITY.md](SECURITY.md).
