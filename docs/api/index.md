# Corra SDK for .NET API reference

| Namespace | What is in it |
|---|---|
| `Corra` | Credentials, regions, client configuration, exceptions, paginators and waiters (package Corra.Core) |
| `Corra.DataWarehouse`, `Corra.DataWarehouse.Model`, `Corra.DataWarehouse.Transfer` | `CorraDataWarehouseClient` and `FileDropTransferUtility` |
| `Corra.Intelligence`, `Corra.Intelligence.Model` | `CorraIntelligenceClient` |
| `Corra.DBaaS`, `Corra.DBaaS.Model` | `CorraDbaasClient` |
| `Corra.Extensions.NETCore.Setup` | `IConfiguration` and dependency injection |

Corra Intelligence and Corra DBaaS operations are planned in their 2026-12-16 contracts: they throw
`CorraOperationNotAvailableException` until the products accept access-key tokens.
