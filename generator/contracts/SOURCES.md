# Contract sources

The generator reads these copies so a build is reproducible. They are the FINAL 2026-12-16 contracts (sdkregen,
2026-12-16), copied verbatim. Refresh them from the product repos (additive changes only within a dated contract),
then run `python3 generator/generate.py`.

| File | Repo | Branch | Commit | sha256 |
|---|---|---|---|---|
| corra-intelligence-2026-12-16.yaml | tf-corra-api | develop | c72b4433 | 7d218a0a32c02cd94246a360ef5bcf98107bc861b5eaa3719a58bd5f623ff214 |
| corra-dbaas-2026-12-16.yaml | tf-corra-dbaas-api | develop | cea4500 (1.0.0-alpha.33) | fe43e8fcaa2436d90951980fee9570b417391fcd64fe5fe48cbdf0d78db05a31 |
| corra-datawarehouse-2026-12-16.yaml | tf-corra-warehouse | develop | cfbf67b | ced6396c090cfd086802dc1dab19cbc5546db6e11e5f5ca5ef3c86f28275efca |
| corra-warehouse-mcp-tools-2026-12-16.json | tf-corra-warehouse-mcp (`contracts/mcp-tools.json`) | develop | 7698b09 | 239f185d5fafa2e57e046aa2a98a1371f1307b48547f587611853e97b0d56264 |

The Warehouse MCP catalogue (tools, resources, resource templates, prompts) generates
`src/Corra.Mcp/Generated/WarehouseMcpCatalog.cs`; the generator refuses a copy whose sha256 is not the one above.

Other generator inputs:
- `../error-names.json`: the per-code exception names and categories shared by the Python, Java and .NET SDKs
  (made by sdkregen `make_error_names.py` from these contracts). The generator fails when a contract names a code
  the table lacks; the test suite checks the generated map equals it.
- `../waiters.yaml`: the Corra Data Warehouse and Corra Intelligence waiters (Corra DBaaS's come from its
  contract's `x-corra-waiters`). Every state is checked against the contract when generating.
