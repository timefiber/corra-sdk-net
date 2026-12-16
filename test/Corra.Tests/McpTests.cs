using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Corra.Mcp;
using ModelContextProtocol.Protocol;
using Xunit;
using Environment = System.Environment;

namespace Corra.Tests
{
    public class McpTests : SdkTestBase
    {
        private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        public McpTests()
        {
            CorraWarehouseMcpClient.Delay = (d, ct) => Task.CompletedTask;
        }

        private WarehouseMcpConfig Config(FakeWarehouseMcp fake) => new()
        {
            ServiceURL = FakeWarehouseMcp.McpUrl,
            ClientId = FakeWarehouseMcp.ClientId,
            SigningKey = WarehouseMcpSigningKey.FromKey(_key),
            HttpMessageHandler = fake,
        };

        private WarehouseMcpTokenProvider Provider(FakeWarehouseMcp fake, WarehouseMcpSigningKey? key = null) =>
            new(new Uri(FakeWarehouseMcp.McpUrl), FakeWarehouseMcp.ClientId, key ?? WarehouseMcpSigningKey.FromKey(_key), null,
                new HttpClient(fake, disposeHandler: false));

        private static JsonObject Part(string jwt, int i)
        {
            var s = jwt.Split('.')[i].Replace('-', '+').Replace('_', '/');
            return JsonNode.Parse(Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=')))!.AsObject();
        }

        // ── Signing ─────────────────────────────────────────────────────────────────────────────

        [Fact]
        public void Es256_assertion_has_the_required_claims_and_a_raw_signature()
        {
            var key = WarehouseMcpSigningKey.FromKey(_key);
            Assert.Equal("ES256", key.Algorithm);
            var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
            var jwt = key.CreateClientAssertion("wid_1", "https://as.example.com", now, TimeSpan.FromMinutes(2));
            var header = Part(jwt, 0);
            Assert.Equal(new[] { "alg", "typ" }, header.Select(kv => kv.Key).ToArray());
            Assert.Equal("ES256", (string?)header["alg"]);
            var claims = Part(jwt, 1);
            Assert.Equal("wid_1", (string?)claims["iss"]);
            Assert.Equal("wid_1", (string?)claims["sub"]);
            Assert.Equal("https://as.example.com", (string?)claims["aud"]);
            Assert.Equal(1_800_000_000L, (long)claims["iat"]!);
            Assert.Equal(1_800_000_120L, (long)claims["exp"]!);
            Assert.Matches("^[0-9a-f]{32}$", (string)claims["jti"]!);
            var parts = jwt.Split('.');
            var sig = Convert.FromBase64String(parts[2].Replace('-', '+').Replace('_', '/').PadRight(88, '='));
            Assert.Equal(64, sig.Length);
            Assert.True(_key.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), sig, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
            Assert.NotEqual((string)claims["jti"]!, (string)Part(key.CreateClientAssertion("wid_1", "x", now, TimeSpan.FromMinutes(1)), 1)["jti"]!);
            Assert.Throws<ArgumentOutOfRangeException>(() => key.CreateClientAssertion("wid_1", "x", now, TimeSpan.FromMinutes(6)));
        }

        [Theory]
        [InlineData("RS256")]
        [InlineData("PS256")]
        public void Rsa_assertions_verify(string alg)
        {
            using var rsa = RSA.Create(2048);
            var key = WarehouseMcpSigningKey.FromPem(rsa.ExportPkcs8PrivateKeyPem(), alg);
            var jwt = key.CreateClientAssertion("wid_1", "https://as.example.com", DateTimeOffset.UtcNow, TimeSpan.FromMinutes(2));
            var parts = jwt.Split('.');
            var s = parts[2].Replace('-', '+').Replace('_', '/');
            var sig = Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
            Assert.Equal(alg, (string?)Part(jwt, 0)["alg"]);
            Assert.True(rsa.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), sig, HashAlgorithmName.SHA256,
                alg == "PS256" ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1));
            key.Dispose();
        }

        [Fact]
        public void Keys_the_server_would_refuse_are_refused_locally()
        {
            using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
            Assert.Contains("P-256", Assert.Throws<CorraClientException>(() => WarehouseMcpSigningKey.FromKey(p384)).Message);
            using var small = RSA.Create(1024);
            Assert.Contains("2048", Assert.Throws<CorraClientException>(() => WarehouseMcpSigningKey.FromKey(small)).Message);
            Assert.Throws<CorraClientException>(() => WarehouseMcpSigningKey.FromKey(_key, "RS256"));
            Assert.Throws<CorraClientException>(() => WarehouseMcpSigningKey.FromKey(_key, "HS256"));
            Assert.Contains("Ed25519", Assert.Throws<CorraClientException>(() => WarehouseMcpSigningKey.FromPem(_key.ExportPkcs8PrivateKeyPem(), "EdDSA")).Message);
            // A PKCS#8 Ed25519 key (RFC 8410 test vector shape): refused with the reason, not a parse error.
            const string ed25519 = "-----BEGIN PRIVATE KEY-----\nMC4CAQAwBQYDK2VwBCIEINTuctv5E1hK1bbY8fdp+K06/nwoy/HU++CXqI9EdVhC\n-----END PRIVATE KEY-----\n";
            Assert.Contains("Ed25519", Assert.Throws<CorraClientException>(() => WarehouseMcpSigningKey.FromPem(ed25519)).Message);
            Assert.Contains("encrypted", Assert.Throws<CorraClientException>(() => WarehouseMcpSigningKey.FromPem("-----BEGIN ENCRYPTED PRIVATE KEY-----\nAA==\n-----END ENCRYPTED PRIVATE KEY-----")).Message);
            Assert.Equal("ES256", WarehouseMcpSigningKey.FromPem(_key.ExportPkcs8PrivateKeyPem()).Algorithm);
        }

        // ── Discovery ───────────────────────────────────────────────────────────────────────────

        [Fact]
        public async Task Discovery_reads_both_documents()
        {
            var fake = new FakeWarehouseMcp(_key);
            using var http = new HttpClient(fake, false);
            var ep = await WarehouseMcp.DiscoverAsync(new Uri("HTTPS://Warehouse-MCP.example.com/mcp/"), http);
            Assert.Equal(FakeWarehouseMcp.McpUrl, McpDiscovery.Canonical(ep.Resource));
            Assert.Equal(FakeWarehouseMcp.Origin, ep.Issuer);
            Assert.Equal(FakeWarehouseMcp.Origin + "/oauth/token", ep.TokenEndpoint.ToString());
            Assert.Contains("warehouse:sql", ep.ScopesSupported);
            Assert.False(ep.Mtls);
            Assert.Equal("https://h.example.com/.well-known/oauth-protected-resource/mcp/w/ws1",
                McpDiscovery.ProtectedResourceMetadataUrl(new Uri("https://h.example.com/mcp/w/ws1")).ToString());
            Assert.Equal("https://h.example.com/.well-known/oauth-authorization-server",
                McpDiscovery.AuthorizationServerMetadataUrl(new Uri("https://h.example.com")).ToString());
        }

        [Fact]
        public async Task Discovery_refuses_metadata_for_another_resource_or_issuer()
        {
            using var http1 = new HttpClient(new FakeWarehouseMcp(_key) { PrmResource = "https://other.example.com/mcp" }, false);
            Assert.Contains("names the resource", (await Assert.ThrowsAsync<McpDiscoveryException>(() =>
                WarehouseMcp.DiscoverAsync(new Uri(FakeWarehouseMcp.McpUrl), http1))).Message);

            var fake2 = new FakeWarehouseMcp(_key) { Issuer = "https://evil.example.com" };
            using var http2 = new HttpClient(fake2, false);
            await Assert.ThrowsAsync<McpDiscoveryException>(() => WarehouseMcp.DiscoverAsync(new Uri(FakeWarehouseMcp.McpUrl), http2));

            using var http3 = new HttpClient(new FakeWarehouseMcp(_key) { AuthMethods = new[] { "client_secret_basic" } }, false);
            Assert.Contains("private_key_jwt", (await Assert.ThrowsAsync<McpDiscoveryException>(() =>
                WarehouseMcp.DiscoverAsync(new Uri(FakeWarehouseMcp.McpUrl), http3))).Message);
            Assert.Contains("mTLS", (await Assert.ThrowsAsync<McpDiscoveryException>(() =>
                WarehouseMcp.DiscoverAsync(new Uri(FakeWarehouseMcp.McpUrl), http3, mtls: true))).Message);

            using var http4 = new HttpClient(new FakeWarehouseMcp(_key), false);
            Assert.Contains("HTTP 404", (await Assert.ThrowsAsync<McpDiscoveryException>(() =>
                WarehouseMcp.DiscoverAsync(new Uri(FakeWarehouseMcp.Origin + "/other"), http4))).Message);
        }

        // ── Tokens ──────────────────────────────────────────────────────────────────────────────

        [Fact]
        public async Task Tokens_are_cached_and_renewed_before_they_expire()
        {
            var fake = new FakeWarehouseMcp(_key);
            var now = DateTimeOffset.UtcNow;
            var tokens = Provider(fake);
            tokens.Clock = () => now;
            var first = await tokens.GetAccessTokenAsync();
            Assert.Equal(first, await tokens.GetAccessTokenAsync());
            Assert.Equal(1, tokens.TokenRequests);
            var form = fake.TokenRequests.Single();
            Assert.Equal(FakeWarehouseMcp.McpUrl, form["resource"]);
            Assert.False(form.ContainsKey("scope"));
            Assert.False(form.ContainsKey("client_secret"));

            now += TimeSpan.FromSeconds(539);                      // 600 s token, renewed 60 s early
            Assert.Equal(first, await tokens.GetAccessTokenAsync());
            now += TimeSpan.FromSeconds(2);
            var second = await tokens.GetAccessTokenAsync();
            Assert.NotEqual(first, second);
            Assert.Equal(2, tokens.TokenRequests);
            Assert.Equal(2, fake.AssertionClaims.Select(c => (string)c["jti"]!).Distinct().Count());

            tokens.Invalidate("not-the-current-one");
            Assert.Equal(second, await tokens.GetAccessTokenAsync());
            tokens.Invalidate(second);
            Assert.NotEqual(second, await tokens.GetAccessTokenAsync());
            Assert.Equal(3, tokens.TokenRequests);
        }

        [Fact]
        public async Task A_short_token_is_renewed_at_half_its_life_and_requests_are_single_flight()
        {
            var fake = new FakeWarehouseMcp(_key) { TokenLifetimeSeconds = 60 };
            var now = DateTimeOffset.UtcNow;
            var tokens = Provider(fake);
            tokens.Clock = () => now;
            var all = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => tokens.GetAccessTokenAsync())));
            Assert.Single(all.Distinct());
            Assert.Equal(1, tokens.TokenRequests);
            now += TimeSpan.FromSeconds(29);
            await tokens.GetAccessTokenAsync();
            Assert.Equal(1, tokens.TokenRequests);
            now += TimeSpan.FromSeconds(2);
            await tokens.GetAccessTokenAsync();
            Assert.Equal(2, tokens.TokenRequests);
        }

        [Fact]
        public async Task Scope_is_sent_when_configured()
        {
            var fake = new FakeWarehouseMcp(_key);
            var tokens = new WarehouseMcpTokenProvider(new Uri(FakeWarehouseMcp.McpUrl), FakeWarehouseMcp.ClientId, WarehouseMcpSigningKey.FromKey(_key),
                "warehouse:metrics warehouse:sql", new HttpClient(fake, false));
            await tokens.GetAccessTokenAsync();
            Assert.Equal("warehouse:metrics warehouse:sql", fake.TokenRequests.Single()["scope"]);
        }

        [Fact]
        public async Task A_signature_by_another_key_is_invalid_client()
        {
            using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var e = await Assert.ThrowsAsync<InvalidClientException>(() => Provider(new FakeWarehouseMcp(_key), WarehouseMcpSigningKey.FromKey(other)).GetAccessTokenAsync());
            Assert.IsAssignableFrom<AuthenticationException>(e);
            Assert.IsAssignableFrom<CorraAuthenticationException>(e);
            Assert.Equal("invalid_client", e.ErrorCode);
            Assert.Equal(HttpStatusCode.Unauthorized, e.StatusCode);
            Assert.Contains("registered key", e.Message);
            Assert.DoesNotContain("eyJ", e.Message);
        }

        [Theory]
        [InlineData(400, "unauthorized_client", typeof(UnauthorizedClientException), typeof(AccessDeniedException))]
        [InlineData(400, "invalid_scope", typeof(InvalidScopeException), typeof(ValidationException))]
        [InlineData(400, "invalid_target", typeof(InvalidTargetException), typeof(ValidationException))]
        [InlineData(400, "invalid_request", typeof(InvalidRequestException), typeof(ValidationException))]
        [InlineData(400, "unsupported_grant_type", typeof(UnsupportedGrantTypeException), typeof(ValidationException))]
        [InlineData(503, "temporarily_unavailable", typeof(TemporarilyUnavailableException), typeof(ServiceUnavailableException))]
        [InlineData(400, "something_new", typeof(ValidationException), typeof(ValidationException))]
        public async Task Token_errors_map_to_the_sdk_exceptions(int status, string error, Type type, Type category)
        {
            var fake = new FakeWarehouseMcp(_key)
            {
                TokenError = (status, $"{{\"error\":\"{error}\",\"error_description\":\"Ask for warehouse:metrics.\"}}", status == 503 ? "300" : null),
            };
            var e = await Assert.ThrowsAnyAsync<CorraServiceException>(() => Provider(fake).GetAccessTokenAsync());
            Assert.Equal(type, e.GetType());
            Assert.IsAssignableFrom(category, e);
            Assert.Equal(error, e.ErrorCode);
            Assert.Equal("req-token-1", e.RequestId);
            Assert.Contains("Ask for warehouse:metrics.", e.Message);
            if (status == 503) Assert.Equal(300, e.RetryAfterSeconds);
        }

        // ── Tool errors ─────────────────────────────────────────────────────────────────────────

        private static CallToolResult ToolResult(JsonObject structured)
        {
            var json = FakeWarehouseMcp.Result(structured, isError: true).ToJsonString();
            return JsonSerializer.Deserialize<CallToolResult>(json, ModelContextProtocol.McpJsonUtilities.DefaultOptions)!;
        }

        [Fact]
        public void A_denied_call_is_access_denied_with_the_deny_record()
        {
            var e = WarehouseMcpErrors.FromToolResult("query_metric", ToolResult(new JsonObject
            {
                ["schema"] = "corra.warehouse-mcp.result/1",
                ["tool"] = "query_metric",
                ["denied"] = true,
                ["reason"] = "dimension_restricted",
                ["reason_label"] = "Restricted dimension outside workload scope",
                ["policy"] = "warehouse.query.dimension.restricted",
                ["deny_event_id"] = "dny_1",
                ["missing_scope"] = new JsonObject { ["kind"] = "dimension", ["id"] = "ds_0123456789abcdef.segment", ["name"] = "segment" },
                ["budget_resets_at"] = null,
                ["call_id"] = "call_9",
                ["untrusted_text"] = "…",
            }))!;
            Assert.IsType<AccessDeniedException>(e);
            Assert.Equal("dimension_restricted", e.ErrorCode);
            Assert.Equal("call_9", e.RequestId);
            Assert.Equal("segment", e.Details!.Value.GetProperty("missing_scope").GetProperty("name").GetString());
            Assert.Contains("policy warehouse.query.dimension.restricted, deny event dny_1", e.Message);

            var budget = WarehouseMcpErrors.FromToolResult("query_metric", ToolResult(new JsonObject
            {
                ["denied"] = true,
                ["reason"] = "budget_reached",
                ["policy"] = "mcp.warehouse.budget.daily",
                ["deny_event_id"] = "dny_2",
                ["budget_resets_at"] = "2026-12-16T23:00:00Z",
            }))!;
            Assert.IsType<ThrottlingException>(budget);
            Assert.Equal("budget_reached", budget.ErrorCode);
        }

        [Theory]
        [InlineData("DOWNSTREAM_UNAVAILABLE", typeof(ServiceUnavailableException))]
        [InlineData("PRINCIPAL_NOT_READY", typeof(ServiceUnavailableException))]
        [InlineData("CUT_OFF", typeof(ServiceUnavailableException))]
        [InlineData("ENDPOINT_NOT_SERVING", typeof(ServiceUnavailableException))]
        [InlineData("NOT_FOUND", typeof(ResourceNotFoundException))]
        [InlineData("VALIDATION_FAILED", typeof(ValidationException))]
        [InlineData("SQL_REJECTED", typeof(ValidationException))]
        [InlineData("QUERY_DENIED", typeof(AccessDeniedException))]
        [InlineData("TOOL_NOT_GRANTED", typeof(AccessDeniedException))]
        [InlineData("INSUFFICIENT_SCOPE", typeof(AccessDeniedException))]
        [InlineData("WORKLOAD_REVOKED", typeof(AuthenticationException))]
        [InlineData("WORKLOAD_EXPIRED", typeof(AuthenticationException))]
        [InlineData("SOMETHING_ELSE", typeof(CorraServiceException))]
        public void A_failed_call_maps_by_code(string code, Type type)
        {
            var e = WarehouseMcpErrors.FromToolResult("query_metric", ToolResult(new JsonObject
            {
                ["failed"] = true,
                ["code"] = code,
                ["message"] = "The warehouse isn't answering right now.",
                ["call_id"] = "call_3",
            }))!;
            Assert.Equal(type, e.GetType());
            Assert.Equal(code, e.ErrorCode);
            Assert.Contains("isn't answering", e.Message);
        }

        [Fact]
        public void A_schema_refusal_is_a_validation_error_and_success_is_not_an_error()
        {
            var json = "{\"content\":[{\"type\":\"text\",\"text\":\"Error executing tool query_metric: 1 validation error\"}],\"isError\":true}";
            var e = WarehouseMcpErrors.FromToolResult("query_metric", JsonSerializer.Deserialize<CallToolResult>(json, ModelContextProtocol.McpJsonUtilities.DefaultOptions)!)!;
            Assert.IsType<ValidationException>(e);
            Assert.Equal("INVALID_ARGUMENTS", e.ErrorCode);
            Assert.Contains("1 validation error", e.Message);
            var ok = JsonSerializer.Deserialize<CallToolResult>(FakeWarehouseMcp.Result(new JsonObject { ["tool"] = "x" }).ToJsonString(), ModelContextProtocol.McpJsonUtilities.DefaultOptions)!;
            Assert.Null(WarehouseMcpErrors.FromToolResult("x", ok));
        }

        // ── Configuration ───────────────────────────────────────────────────────────────────────

        [Fact]
        public void Settings_come_from_code_then_environment_then_the_profile()
        {
            var file = Path.Combine(TempDir, "config");
            File.WriteAllText(file, "[default]\nmcp_warehouse_url = https://from-file.example.com/mcp\nmcp_warehouse_client_id = wid_file\n" +
                                    "mcp_warehouse_scope = warehouse:metrics\nmcp_capabilities_url = https://cap.example.com/mcp\nread_timeout = 30\n" +
                                    "[profile other]\nmcp_warehouse_url = https://other.example.com/mcp\n");
            Environment.SetEnvironmentVariable("CORRA_CONFIG_FILE", file);
            var c = new WarehouseMcpConfig();
            Assert.Equal("https://from-file.example.com/mcp", c.DetermineServiceURL().ToString());
            Assert.Equal("wid_file", c.DetermineClientId());
            Assert.Equal("warehouse:metrics", c.Scope);
            Assert.Equal(TimeSpan.FromSeconds(30), c.Timeout);
            Assert.Equal("https://other.example.com/mcp", new WarehouseMcpConfig { Profile = "other" }.DetermineServiceURL().ToString());
            Assert.Equal("https://cap.example.com/mcp", CapabilitiesMcp.ResolveServerUrl()!.ToString());

            Environment.SetEnvironmentVariable("CORRA_MCP_WAREHOUSE_URL", "https://from-env.example.com/mcp/");
            Environment.SetEnvironmentVariable("CORRA_MCP_WAREHOUSE_CLIENT_ID", "wid_env");
            Environment.SetEnvironmentVariable("CORRA_MCP_CAPABILITIES_URL", "https://cap-env.example.com/mcp/w/ws1");
            Assert.Equal("https://from-env.example.com/mcp", c.DetermineServiceURL().ToString());
            Assert.Equal("wid_env", c.DetermineClientId());
            Assert.Equal("https://cap-env.example.com/mcp/w/ws1", CapabilitiesMcp.ResolveServerUrl()!.ToString());
            c.ClientId = "wid_code";
            Assert.Equal("wid_code", c.DetermineClientId());

            var keyFile = Path.Combine(TempDir, "workload.pem");
            File.WriteAllText(keyFile, _key.ExportPkcs8PrivateKeyPem());
            Environment.SetEnvironmentVariable("CORRA_MCP_WAREHOUSE_PRIVATE_KEY_FILE", keyFile);
            Assert.Equal("ES256", c.DetermineSigningKey()!.Algorithm);
        }

        [Fact]
        public void Missing_settings_name_their_environment_variables()
        {
            var c = new WarehouseMcpConfig();
            Assert.Contains("CORRA_MCP_WAREHOUSE_URL", Assert.Throws<CorraClientException>(() => c.DetermineServiceURL()).Message);
            Assert.Contains("CORRA_MCP_WAREHOUSE_CLIENT_ID", Assert.Throws<CorraClientException>(() => c.DetermineClientId()).Message);
            Assert.Contains("CORRA_MCP_WAREHOUSE_PRIVATE_KEY_FILE", Assert.Throws<CorraClientException>(() => c.DetermineSigningKey()).Message);
            Assert.Throws<CorraClientException>(() => new WarehouseMcpConfig { ServiceURL = "warehouse-mcp" }.DetermineServiceURL());
            Assert.Contains("does not exist", Assert.Throws<CorraClientException>(() => new WarehouseMcpConfig { PrivateKeyFile = Path.Combine(TempDir, "nope.pem") }.DetermineSigningKey()).Message);
        }

        // ── End to end through the official MCP C# SDK ────────────────────────────────────────

        [Fact]
        public async Task List_datasets_and_query_metric_end_to_end()
        {
            var fake = new FakeWarehouseMcp(_key) { JobPolls = 2 };
            await using var warehouse = await CorraWarehouseMcpClient.ConnectAsync(Config(fake));

            var tools = await warehouse.McpClient.ListToolsAsync();
            Assert.Equal(WarehouseMcpCatalog.Tools.All.OrderBy(n => n), tools.Select(t => t.Name).OrderBy(n => n));

            var datasets = await warehouse.ListDatasetsAsync();
            Assert.Equal("serving.loan_book", datasets.GetProperty("datasets")[0].GetProperty("name").GetString());

            var result = await warehouse.QueryMetricAsync(new QueryMetricRequest
            {
                MetricId = "loan_disbursements",
                Start = new DateTime(2026, 11, 1),
                End = new DateTime(2026, 12, 15),
                Grain = "month",
                Dimensions = new[] { "branch" },
                Filters = new[] { new QueryMetricFilter { Dimension = "branch", Op = "in", Values = new[] { "Ikoyi", "Yaba" } } },
                ComparablePeriod = "previous_period",
            });
            Assert.Equal("succeeded", result.GetProperty("job").GetProperty("status").GetString());
            Assert.Equal("912804117.50", result.GetProperty("rows")[0][1].GetString());

            var call = fake.ToolCalls.First(c => (string)c["name"]! == "query_metric")["arguments"]!.AsObject();
            Assert.Equal("{\"start\":\"2026-11-01\",\"end\":\"2026-12-15\"}", call["time_range"]!.ToJsonString());
            Assert.Equal("month", (string?)call["grain"]);
            Assert.False(call.ContainsKey("limit"));
            Assert.Equal(2, fake.ToolCalls.Count(c => (string)c["name"]! == "get_query_job"));

            var catalogue = await warehouse.ReadResourceAsync(WarehouseMcpCatalog.Resources.Metrics);
            Assert.Equal("loan_disbursements", catalogue.GetProperty("metrics")[0].GetProperty("id").GetString());
            Assert.Equal(1, warehouse.Tokens.TokenRequests);           // one token for the whole session
        }

        [Fact]
        public async Task A_401_renews_the_token_and_retries_once()
        {
            var fake = new FakeWarehouseMcp(_key);
            await using var warehouse = await CorraWarehouseMcpClient.ConnectAsync(Config(fake));
            fake.Reject401 = 1;
            await warehouse.ListDatasetsAsync();
            Assert.Equal(2, warehouse.Tokens.TokenRequests);
            Assert.Equal(1, fake.McpUnauthorized);
        }

        [Fact]
        public async Task A_refused_tool_call_throws_through_the_client()
        {
            var fake = new FakeWarehouseMcp(_key);
            await using var warehouse = await CorraWarehouseMcpClient.ConnectAsync(Config(fake));
            fake.NextToolError = FakeWarehouseMcp.Result(FakeWarehouseMcp.Doc("get_metric_definition", new JsonObject
            {
                ["denied"] = true,
                ["reason"] = "metric_out_of_scope",
                ["reason_label"] = "Metric outside workload scope",
                ["policy"] = "mcp.warehouse.scope.metric",
                ["deny_event_id"] = "dny_7",
                ["call_id"] = "call_7",
            }), isError: true);
            var e = await Assert.ThrowsAsync<AccessDeniedException>(() => warehouse.GetMetricDefinitionAsync("loan_book_size"));
            Assert.Equal("metric_out_of_scope", e.ErrorCode);
            Assert.Equal("call_7", e.RequestId);
        }

        [Fact]
        public async Task A_failed_query_job_ends_the_wait()
        {
            var fake = new FakeWarehouseMcp(_key);
            await using var warehouse = await CorraWarehouseMcpClient.ConnectAsync(Config(fake));
            var running = JsonDocument.Parse("{\"job\":{\"job_id\":\"job_1\",\"status\":\"running\",\"poll_after_ms\":10}}").RootElement;
            fake.NextToolError = null;
            fake.JobPolls = 0;
            // get_query_job answers succeeded at once with JobPolls 0; a failed job document ends with a waiter error.
            var failed = JsonDocument.Parse("{\"job\":{\"job_id\":\"job_1\",\"status\":\"failed\",\"error\":{\"code\":\"QUERY_TIMEOUT\",\"message\":\"too long\"}}}").RootElement;
            var e = await Assert.ThrowsAsync<CorraWaiterException>(() => warehouse.WaitForQueryJobAsync(failed));
            Assert.Contains("QUERY_TIMEOUT", e.Message);
            Assert.False(e.TimedOut);
            var done = await warehouse.WaitForQueryJobAsync(running);
            Assert.Equal("succeeded", done.GetProperty("job").GetProperty("status").GetString());
        }

        // ── The generated catalogue ───────────────────────────────────────────────────────────

        [Fact]
        public void The_generated_catalogue_matches_the_contract_and_every_tool_has_a_method()
        {
            var contract = FakeWarehouseMcp.Catalogue();
            Assert.Equal(WarehouseMcpCatalog.ProtocolVersion, (string?)contract["protocol"]);
            var names = contract["tools"]!.AsArray().Select(t => (string)t!["name"]!).OrderBy(n => n).ToArray();
            Assert.Equal(names, WarehouseMcpCatalog.Tools.All.OrderBy(n => n).ToArray());
            foreach (var tool in contract["tools"]!.AsArray())
            {
                var name = (string)tool!["name"]!;
                var described = WarehouseMcpCatalog.AllTools.Single(t => t.Name == name);
                var props = (tool["inputSchema"]!["properties"] as JsonObject)!.Select(kv => kv.Key).OrderBy(n => n);
                Assert.Equal(props, described.Arguments);
                Assert.Equal((bool)tool["annotations"]!["readOnlyHint"]!, described.ReadOnly);
                var method = string.Concat(name.Split('_').Select(w => char.ToUpperInvariant(w[0]) + w.Substring(1))) + "Async";
                Assert.NotNull(typeof(CorraWarehouseMcpClient).GetMethod(method, BindingFlags.Public | BindingFlags.Instance));
            }
            Assert.Equal("warehouse://metrics", WarehouseMcpCatalog.Resources.Metrics);
            Assert.Equal("warehouse://metrics/{metric_id}", WarehouseMcpCatalog.ResourceTemplates.Metric);
            Assert.Equal("metric_trend", WarehouseMcpCatalog.Prompts.MetricTrend);
            Assert.Equal("previous_end", WarehouseMcpCatalog.ComparePeriodsPromptArguments.PreviousEnd);
            var sources = File.ReadAllText(Path.Combine(DocsSnippetTests.RepoRoot(), "generator", "contracts", "SOURCES.md"));
            using var sha = SHA256.Create();
            var digest = Convert.ToHexString(sha.ComputeHash(File.ReadAllBytes(Path.Combine(DocsSnippetTests.RepoRoot(), "generator", "contracts",
                "corra-warehouse-mcp-tools-2026-12-16.json")))).ToLowerInvariant();
            Assert.Contains(digest, sources);
        }

        // ── Capabilities MCP ───────────────────────────────────────────────────────────────────

        [Fact]
        public async Task Capabilities_server_urls_and_discovery()
        {
            Assert.Equal("https://cap.example.com/mcp", CapabilitiesMcp.ServerUrl("https://CAP.example.com/").ToString());
            Assert.Equal("https://cap.example.com/mcp/w/ws_01-a", CapabilitiesMcp.ServerUrl("https://cap.example.com", "ws_01-a").ToString());
            Assert.Throws<ArgumentException>(() => CapabilitiesMcp.ServerUrl("https://cap.example.com", "-bad"));
            Assert.Throws<ArgumentException>(() => CapabilitiesMcp.ServerUrl("https://cap.example.com", new string('a', 65)));
            Assert.Throws<ArgumentException>(() => CapabilitiesMcp.ServerUrl("cap.example.com"));
            Assert.Null(CapabilitiesMcp.ResolveServerUrl());

            var server = "https://cap.example.com/mcp/w/ws1";
            var handler = new MockHttpHandler(r => r.Path switch
            {
                "/.well-known/oauth-protected-resource/mcp/w/ws1" => MockHttpHandler.Json(200, new
                {
                    resource = server,
                    authorization_servers = new[] { "https://cap.example.com" },
                    scopes_supported = new[] { "corra.capabilities" },
                }),
                "/.well-known/oauth-authorization-server" => MockHttpHandler.Json(200, new
                {
                    issuer = "https://cap.example.com",
                    authorization_endpoint = "https://cap.example.com/oauth/authorize",
                    token_endpoint = "https://cap.example.com/oauth/token",
                    registration_endpoint = "https://cap.example.com/oauth/register",
                    revocation_endpoint = "https://cap.example.com/oauth/revoke",
                    scopes_supported = new[] { "corra.capabilities" },
                    code_challenge_methods_supported = new[] { "S256" },
                    grant_types_supported = new[] { "authorization_code", "refresh_token" },
                }),
                _ => MockHttpHandler.Json(404, new { }),
            });
            using var http = new HttpClient(handler);
            var ep = await CapabilitiesMcp.DiscoverAsync(new Uri(server), http);
            Assert.Equal(server, ep.Resource.ToString());
            Assert.Equal("https://cap.example.com/oauth/authorize", ep.AuthorizationEndpoint!.ToString());
            Assert.Equal("https://cap.example.com/oauth/register", ep.RegistrationEndpoint!.ToString());
            Assert.Equal(new[] { "S256" }, ep.CodeChallengeMethodsSupported);
            Assert.Equal(new[] { CapabilitiesMcp.Scope }, ep.ScopesSupported);
            await Assert.ThrowsAsync<McpDiscoveryException>(() => CapabilitiesMcp.DiscoverAsync(new Uri("https://cap.example.com/mcp/w/ws2"), http));
        }
    }
}
