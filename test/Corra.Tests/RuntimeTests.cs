using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using Corra.DataWarehouse;
using Corra.DataWarehouse.Model;
using File = System.IO.File;
using Corra.DBaaS;
using Corra.DBaaS.Model;
using Corra.Intelligence;
using Corra.Intelligence.Model;
using Corra.Internal;
using Microsoft.Extensions.Logging;
using Xunit;
using Environment = System.Environment;

namespace Corra.Tests
{
    public class CredentialTests : SdkTestBase
    {
        [Fact]
        public void Environment_variables_come_first()
        {
            Environment.SetEnvironmentVariable("CORRA_ACCESS_KEY_ID", FakeCorra.KeyId);
            Environment.SetEnvironmentVariable("CORRA_SECRET_ACCESS_KEY", FakeCorra.Secret);
            var c = FallbackCredentialsFactory.GetCredentials();
            Assert.IsType<EnvironmentVariablesCorraCredentials>(c);
            Assert.Equal(FakeCorra.KeyId, c.GetCredentials().AccessKeyId);
        }

        [Fact]
        public void Profile_file_is_read_for_CORRA_PROFILE()
        {
            var file = Path.Combine(TempDir, "credentials");
            File.WriteAllText(file, $"[default]\ncorra_access_key_id = CAKAAAAAAAAAAAAAAAAA\ncorra_secret_access_key = other\n\n# uploads key\n[uploads]\ncorra_access_key_id = {FakeCorra.KeyId}\ncorra_secret_access_key = {FakeCorra.Secret}\n");
            Environment.SetEnvironmentVariable("CORRA_SHARED_CREDENTIALS_FILE", file);
            Environment.SetEnvironmentVariable("CORRA_PROFILE", "uploads");
            var c = FallbackCredentialsFactory.GetCredentials();
            var key = Assert.IsType<StoredProfileCorraCredentials>(c).GetCredentials();
            Assert.Equal(FakeCorra.KeyId, key.AccessKeyId);
            Assert.Equal(FakeCorra.Secret, key.SecretAccessKey);
        }

        [Fact]
        public void No_credentials_says_what_was_tried_and_never_shows_a_secret()
        {
            var e = Assert.Throws<CorraClientException>(() => FallbackCredentialsFactory.GetCredentials());
            Assert.Contains("CORRA_ACCESS_KEY_ID", e.Message);
            Assert.Contains("profile 'default'", e.Message);
            Assert.DoesNotContain(FakeCorra.Secret, new ImmutableCredentials(FakeCorra.KeyId, FakeCorra.Secret).ToString());
        }

        [Fact]
        public void Region_comes_from_env_then_config_file()
        {
            var cfg = new CorraDataWarehouseConfig();
            Assert.Throws<CorraClientException>(() => cfg.DetermineServiceURL());
            var file = Path.Combine(TempDir, "config");
            File.WriteAllText(file, "[default]\nregion = ng\n[profile staging]\nregion = stg\n");
            Environment.SetEnvironmentVariable("CORRA_CONFIG_FILE", file);
            Assert.Equal("https://ng-console.corra.timefiber.co/api/public", cfg.DetermineServiceURL().ToString().TrimEnd('/'));
            Environment.SetEnvironmentVariable("CORRA_PROFILE", "staging");
            Assert.Equal("https://stg-id.corra.timefiber.co/oauth2/token", cfg.DetermineTokenEndpoint().ToString());
            Environment.SetEnvironmentVariable("CORRA_REGION", "dev");
            Assert.Equal("https://dev-dbaas-api.corra.timefiber.co/", new CorraDbaasConfig().DetermineServiceURL().ToString());
            Assert.Equal("https://dev.corra.timefiber.co/v1/analytics", new CorraIntelligenceConfig().DetermineServiceURL().ToString());
            Environment.SetEnvironmentVariable("CORRA_ENDPOINT_URL_DATAWAREHOUSE", "https://dw.example.test/api/public/");
            Assert.Equal("https://dw.example.test/api/public", cfg.DetermineServiceURL().ToString());
        }

        [Fact]
        public void Region_names_are_checked()
        {
            Assert.Same(CorraRegion.NG, CorraRegion.GetByName("NG"));
            Assert.Equal("za", CorraRegion.GetByName("za").SystemName);
            Assert.Throws<ArgumentException>(() => CorraRegion.GetByName("ng.evil.com/"));
        }
    }

    public class TokenTests : SdkTestBase
    {
        [Fact]
        public async Task Token_request_uses_basic_auth_and_the_product_resource_and_is_cached()
        {
            var fake = new FakeCorra();
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            await dw.GetCallerIdentityAsync();
            await dw.GetCallerIdentityAsync();
            await dw.ListDropFoldersAsync();
            Assert.Equal(1, fake.TokensIssued);
            var token = fake.Seen("/oauth2/token").Single();
            Assert.Equal("https://ng-id.corra.timefiber.co/oauth2/token", token.Uri.ToString());
            Assert.Equal("grant_type=client_credentials&resource=urn%3Acorra%3Aapi%3Adatawarehouse", token.BodyText);
            Assert.StartsWith("Bearer eyJ", fake.Seen("/caller-identity").First().Headers["Authorization"]);
        }

        [Fact]
        public async Task Each_product_gets_its_own_token()
        {
            var fake = new FakeCorra();
            fake.Intercept = r => r.Path.Contains("/v1/me/permissions") ? MockHttpHandler.Json(200, new { permissions = new string[0] }) : null;
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            var dbCfg = Config<CorraDbaasConfig>(fake);
            dbCfg.EnablePlannedOperations = true;
            using var db = new CorraDbaasClient(Creds, dbCfg);
            await dw.GetCallerIdentityAsync();
            await db.GetMyPermissionsAsync();
            Assert.Equal(2, fake.TokensIssued);
            Assert.Contains(fake.Seen("/oauth2/token"), r => r.BodyText.EndsWith("urn%3Acorra%3Aapi%3Adbaas"));
        }

        [Fact]
        public async Task Token_is_renewed_when_less_than_60_seconds_are_left()
        {
            var fake = new FakeCorra();
            var now = DateTimeOffset.UtcNow;
            TokenProvider.Clock = () => now;
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            await dw.GetCallerIdentityAsync();
            now = now.AddSeconds(900 - 61);
            await dw.GetCallerIdentityAsync();
            Assert.Equal(1, fake.TokensIssued);
            now = now.AddSeconds(2);
            await dw.GetCallerIdentityAsync();
            Assert.Equal(2, fake.TokensIssued);
        }

        [Fact]
        public async Task Token_expired_answer_renews_the_token_and_retries_once()
        {
            var fake = new FakeCorra();
            var expiredOnce = 0;
            fake.Intercept = r => r.Path.Contains("caller-identity") && System.Threading.Interlocked.Increment(ref expiredOnce) == 1
                ? MockHttpHandler.Error(401, "TOKEN_EXPIRED") : null;
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            var id = await dw.GetCallerIdentityAsync();
            Assert.Equal(FakeCorra.KeyId, id.AccessKeyId);
            Assert.Equal(2, fake.TokensIssued);
            var calls = fake.Seen("caller-identity").ToList();
            Assert.Equal(2, calls.Count);
            Assert.NotEqual(calls[0].Headers["Authorization"], calls[1].Headers["Authorization"]);
            Assert.Empty(Delays); // not a retry: no back-off
        }

        [Fact]
        public async Task Token_expired_twice_is_an_error()
        {
            var fake = new FakeCorra { Intercept = r => r.Path.Contains("caller-identity") ? MockHttpHandler.Error(401, "TOKEN_EXPIRED") : null };
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            var e = await Assert.ThrowsAsync<Corra.DataWarehouse.Model.TokenExpiredException>(() => dw.GetCallerIdentityAsync());
            Assert.IsAssignableFrom<AuthenticationException>(e);
            Assert.Equal("TOKEN_EXPIRED", e.ErrorCode);
            Assert.Equal(2, fake.Seen("caller-identity").Count());
        }

        [Fact]
        public async Task Wrong_secret_is_an_authentication_error_without_the_secret()
        {
            var fake = new FakeCorra();
            using var dw = new CorraDataWarehouseClient(new BasicCorraCredentials(FakeCorra.KeyId, "wrong-secret-wrong-secret-wrong-secret-xx"), Config<CorraDataWarehouseConfig>(fake));
            var e = await Assert.ThrowsAsync<CorraAuthenticationException>(() => dw.GetCallerIdentityAsync());
            Assert.Equal("invalid_client", e.ErrorCode);
            Assert.Contains(FakeCorra.KeyId, e.Message);
            Assert.Contains("revoked", e.Message);
            Assert.DoesNotContain("wrong-secret", e.ToString());
        }

        [Fact]
        public async Task Concurrent_calls_share_one_token_exchange()
        {
            var fake = new FakeCorra();
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => dw.GetCallerIdentityAsync()));
            Assert.Equal(1, fake.TokensIssued);
        }

        [Fact]
        public async Task Throttled_token_request_is_retried()
        {
            var fake = new FakeCorra();
            var first = 0;
            fake.Intercept = r => r.Path.EndsWith("/oauth2/token") && System.Threading.Interlocked.Increment(ref first) == 1
                ? MockHttpHandler.Json(429, new { error = "rate_limited" }, extra: m => m.Headers.TryAddWithoutValidation("Retry-After", "3")) : null;
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            await dw.GetCallerIdentityAsync();
            Assert.Equal(TimeSpan.FromSeconds(3), Delays.Single());
        }
    }

    public class RetryAndErrorTests : SdkTestBase
    {
        [Fact]
        public async Task Retryable_errors_are_retried_with_back_off_and_Retry_After()
        {
            var fake = new FakeCorra();
            var n = 0;
            fake.Intercept = r =>
            {
                if (!r.Path.Contains("caller-identity")) return null;
                return ++n switch
                {
                    1 => MockHttpHandler.Error(503, "DOWNSTREAM_UNAVAILABLE", retryAfter: 7),
                    2 => MockHttpHandler.Error(500, "INTERNAL_ERROR"),
                    3 => MockHttpHandler.Error(429, "RATE_LIMITED"),
                    _ => null,
                };
            };
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            var r = await dw.GetCallerIdentityAsync();
            Assert.Equal(4, r.ResponseMetadata.Attempts);
            Assert.Equal("req-1", r.ResponseMetadata.RequestId);
            Assert.Equal(TimeSpan.FromSeconds(7), Delays[0]);           // Retry-After
            Assert.Equal(TimeSpan.FromMilliseconds(0.5 * 1000), Delays[1]); // 500 ms * 2^(3-2), full jitter 0.5 (sdkregen base 0.5 s)
            Assert.Equal(TimeSpan.FromMilliseconds(0.5 * 2000), Delays[2]);
            var attempts = fake.Seen("caller-identity").Select(x => x.Headers["Corra-Sdk-Request"]).ToList();
            Assert.Equal("attempt=1; max=5", attempts[0]);
            Assert.Equal("attempt=4; max=5", attempts[3]);
        }

        [Fact]
        public async Task Five_attempts_then_a_typed_error_with_the_request_id()
        {
            var fake = new FakeCorra { Intercept = r => r.Path.Contains("caller-identity") ? MockHttpHandler.Error(503, "DOWNSTREAM_UNAVAILABLE", requestId: "req-503") : null };
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            var e = await Assert.ThrowsAsync<DownstreamUnavailableException>(() => dw.GetCallerIdentityAsync());
            Assert.IsAssignableFrom<ServiceUnavailableException>(e);
            Assert.Equal("req-503", e.RequestId);
            Assert.Equal(5, fake.Seen("caller-identity").Count());
            Assert.True(e.IsRetryable);
        }

        [Fact]
        public async Task Other_4xx_are_never_retried_and_map_to_service_exceptions()
        {
            var fake = new FakeCorra();
            fake.Folders.Clear();
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            var e = await Assert.ThrowsAsync<FolderNotPermittedException>(() =>
                dw.CreateUploadAsync(new CreateUploadRequest { Folder = "other", FileName = "a.csv", SizeBytes = 10 }));
            Assert.Equal("FOLDER_NOT_PERMITTED", e.ErrorCode);
            Assert.Equal(HttpStatusCode.Forbidden, e.StatusCode);
            Assert.Equal("other", e.Details!.Value.GetProperty("folder").GetString());
            Assert.Single(fake.Creates());
            Assert.Empty(Delays);
        }

        [Fact]
        public async Task Retried_create_reuses_one_idempotency_key()
        {
            var fake = new FakeCorra();
            var n = 0;
            fake.Intercept = r => r.Path.EndsWith("/dw/v1/uploads") && r.Method == "POST" && ++n == 1 ? MockHttpHandler.Error(502, "BAD_GATEWAY") : null;
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            await dw.CreateUploadAsync(new CreateUploadRequest { Folder = "loans-daily", FileName = "a.csv", SizeBytes = 10 });
            await dw.CreateUploadAsync(new CreateUploadRequest { Folder = "loans-daily", FileName = "b.csv", SizeBytes = 10 });
            var keys = fake.Creates().Select(r => r.Headers["Idempotency-Key"]).ToList();
            Assert.Equal(3, keys.Count);
            Assert.Equal(keys[0], keys[1]);
            Assert.NotEqual(keys[1], keys[2]);
            Assert.True(Guid.TryParse(keys[0], out _));
        }

        [Fact]
        public async Task Network_failures_are_retried_then_reported_as_client_errors()
        {
            var handler = new MockHttpHandler(r => r.Path.EndsWith("/oauth2/token")
                ? MockHttpHandler.Json(200, new { access_token = "eyJhbGciOiJSUzI1NiJ9.eyJzdWIiOiJ4In0.c2ln", token_type = "Bearer", expires_in = 900 })
                : throw new System.Net.Http.HttpRequestException("connection reset"));
            using var dw = new CorraDataWarehouseClient(Creds, new CorraDataWarehouseConfig { Region = "ng", HttpMessageHandler = handler, MaxErrorRetry = 2 });
            var e = await Assert.ThrowsAsync<CorraClientException>(() => dw.GetCallerIdentityAsync());
            Assert.Contains("3 attempt", e.Message);
            Assert.Equal(3, handler.Requests.Count(r => r.Path.Contains("caller-identity")));
        }

        [Fact]
        public async Task Problem_json_and_unknown_codes_are_read()
        {
            var fake = new FakeCorra
            {
                Intercept = r => r.Path.Contains("/v1/databases/db1") ? MockHttpHandler.Json(409, "{\"type\":\"about:blank\",\"title\":\"Conflict\",\"status\":409,\"detail\":\"The database is busy.\",\"code\":\"database_busy\",\"request_id\":\"rq-9\"}", null)
                    : r.Path.Contains("/v1/databases") ? MockHttpHandler.Json(418, "{\"error\":{\"code\":\"NEW_CODE\",\"message\":\"new\",\"details\":{}}}") : null,
            };
            using var db = new CorraDbaasClient(Creds, Config<CorraDbaasConfig>(fake));
            var e = await Assert.ThrowsAsync<ConflictException>(() => db.GetDatabaseAsync(new GetDatabaseRequest { DatabaseId = "db1" }));
            Assert.Equal("database_busy", e.ErrorCode);
            Assert.Equal("The database is busy.", e.Message);
            Assert.Equal("rq-9", e.RequestId);
            var e2 = await Assert.ThrowsAsync<CorraServiceException>(() => db.ListDatabasesAsync());
            Assert.Equal("NEW_CODE", e2.ErrorCode);
        }

        [Fact]
        public async Task Planned_operations_refuse_before_any_call_until_enabled()
        {
            // Contract 2026-12-16 final: only Intelligence ListWorkspaces is planned (more in ContractBehaviourTests).
            var fake = new FakeCorra();
            using var ai = new CorraIntelligenceClient(Creds, Config<CorraIntelligenceConfig>(fake));
            var e = await Assert.ThrowsAsync<CorraOperationNotAvailableException>(() => ai.ListWorkspacesAsync());
            Assert.Equal("ListWorkspaces", e.OperationName);
            Assert.Contains("planned", e.Message);
            Assert.Empty(fake.Handler.Requests);
        }

        [Fact]
        public async Task Path_query_and_header_parameters_are_marshalled()
        {
            var fake = new FakeCorra { Intercept = r => r.Path.Contains("/v1/databases") ? MockHttpHandler.Json(200, new { items = new object[0], page = new { next_cursor = (string?)null } }) : null };
            var cfg = Config<CorraDbaasConfig>(fake);
            cfg.EnablePlannedOperations = true;
            using var db = new CorraDbaasClient(Creds, cfg);
            await db.ListDatabasesAsync(new ListDatabasesRequest
            {
                Status = new() { DatabaseStatus.Available, DatabaseStatus.Degraded },
                Label = new() { "team=risk", "tier=gold" },
                IsProduction = true,
                Limit = 10,
            });
            var q = fake.Seen("/v1/databases").Single().Uri.Query;
            Assert.Contains("status=available%2Cdegraded", q);           // explode: false
            Assert.Contains("label=team%3Drisk&label=tier%3Dgold", q);   // explode: true
            Assert.Contains("is_production=true", q);
            Assert.Contains("limit=10", q);
        }

        [Fact]
        public void Unknown_enum_values_are_kept()
        {
            var u = System.Text.Json.JsonSerializer.Deserialize<GetUploadResponse>("{\"status\":\"quarantined\",\"load\":{\"status\":\"LOADED\"}}", CorraJson.Options)!;
            Assert.Equal("quarantined", u.Status.Value);
            Assert.True(u.Load.Status == LoadStatus.Loaded);
            Assert.Equal("{\"status\":\"uploaded\"}", System.Text.Json.JsonSerializer.Serialize(new { status = UploadStatus.Uploaded }, CorraJson.Options));
        }
    }

    public class PaginatorAndWaiterTests : SdkTestBase
    {
        [Fact]
        public async Task Token_paginator_walks_every_page()
        {
            var fake = new FakeCorra();
            fake.Intercept = r =>
            {
                if (!r.Path.EndsWith("/dw/v1/drop-folders")) return null;
                var token = System.Web.HttpUtility.ParseQueryString(r.Uri.Query)["next_token"];
                return token switch
                {
                    null => MockHttpHandler.Json(200, new { items = new[] { new { name = "a", source_id = "s1", source_name = "A" } }, next_token = "p2" }),
                    "p2" => MockHttpHandler.Json(200, new { items = new[] { new { name = "b", source_id = "s2", source_name = "B" }, new { name = "c", source_id = "s3", source_name = "C" } }, next_token = "p3" }),
                    _ => MockHttpHandler.Json(200, new { items = new object[0], next_token = (string?)null }),
                };
            };
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            var names = new System.Collections.Generic.List<string>();
            await foreach (var f in dw.Paginators.ListDropFolders(new ListDropFoldersRequest { MaxResults = 2 }).Items) names.Add(f.Name);
            Assert.Equal(new[] { "a", "b", "c" }, names);
            var pages = 0;
            await foreach (var _ in dw.Paginators.ListDropFolders(new ListDropFoldersRequest()).Responses) pages++;
            Assert.Equal(3, pages);
        }

        [Fact]
        public async Task Cursor_paginator_reads_page_next_cursor()
        {
            var fake = new FakeCorra();
            fake.Intercept = r =>
            {
                if (!r.Path.EndsWith("/v1/databases")) return null;
                var c = System.Web.HttpUtility.ParseQueryString(r.Uri.Query)["cursor"];
                return MockHttpHandler.Json(200, new { items = new[] { new { id = c ?? "first" } }, page = new { next_cursor = c == null ? "c2" : null } });
            };
            var cfg = Config<CorraDbaasConfig>(fake);
            cfg.EnablePlannedOperations = true;
            using var db = new CorraDbaasClient(Creds, cfg);
            var ids = new System.Collections.Generic.List<string>();
            await foreach (var d in db.Paginators.ListDatabases(new ListDatabasesRequest()).Items) ids.Add(d.Id);
            Assert.Equal(new[] { "first", "c2" }, ids);
        }

        [Fact]
        public async Task A_repeated_page_token_stops_the_paginator()
        {
            var fake = new FakeCorra { Intercept = r => r.Path.EndsWith("/drop-folders") ? MockHttpHandler.Json(200, new { items = new object[0], next_token = "same" }) : null };
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            await Assert.ThrowsAsync<CorraClientException>(async () =>
            {
                await foreach (var _ in dw.Paginators.ListDropFolders(new ListDropFoldersRequest()).Responses) { }
            });
        }

        [Fact]
        public async Task Upload_loaded_waiter_polls_until_loaded_and_fails_on_held()
        {
            var fake = new FakeCorra();
            fake.LoadStatusForPoll = p => p < 3 ? "loading" : "loaded";
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            var up = await dw.UploadFileAsync(new Corra.DataWarehouse.Transfer.FileDropUploadRequest { Folder = "loans-daily", InputStream = new MemoryStream(Encoding.UTF8.GetBytes("a,b\n1,2\n")), FileName = "x.csv" });
            var loaded = await dw.WaitUntilUploadLoadedAsync(new GetUploadRequest { UploadId = up.UploadId });
            Assert.Equal(LoadStatus.Loaded, loaded.Load.Status);
            Assert.Equal(1200, loaded.Load.RowsLoaded);
            Assert.Equal(3, fake.Polls);

            fake.LoadStatusForPoll = _ => "held";
            var e = await Assert.ThrowsAsync<CorraWaiterException>(() => dw.WaitUntilUploadLoadedAsync(new GetUploadRequest { UploadId = up.UploadId }));
            Assert.False(e.TimedOut);
            Assert.Contains("held", e.Message);
            Assert.Equal(LoadStatus.Held, ((GetUploadResponse)e.LastResponse!).Load.Status);
        }
    }

    public class LoggingTests : SdkTestBase
    {
        [Fact]
        public async Task Logs_never_carry_secrets_or_tokens()
        {
            var fake = new FakeCorra();
            var n = 0;
            fake.Intercept = r => r.Path.Contains("caller-identity") && ++n == 1 ? MockHttpHandler.Error(503, "DOWNSTREAM_UNAVAILABLE") : null;
            var provider = new ListLoggerProvider();
            using var factory = LoggerFactory.Create(b => b.AddProvider(provider).SetMinimumLevel(LogLevel.Trace));
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake, factory));
            await dw.GetCallerIdentityAsync();
            var all = string.Join("\n", provider.Lines);
            Assert.Contains("GetCallerIdentity", all);
            Assert.Contains("retrying", all);
            Assert.DoesNotContain(FakeCorra.Secret, all);
            Assert.DoesNotContain("eyJ", all);
            Assert.DoesNotContain("Basic ", all);
        }

        [Theory]
        [InlineData("Authorization: Bearer eyJhbGciOi.eyJzdWIi.c2lnbmF0dXJl", "Authorization: Bearer ***")]
        [InlineData("corra_secret_access_key = abcDEF123", "corra_secret_access_key = ***")]
        [InlineData("{\"access_token\":\"tok-123456\"}", "{\"access_token\":\"***\"}")]
        [InlineData("Basic Q0FLOnNlY3JldA==", "Basic ***")]
        public void Redactor_masks_secrets(string input, string expected) => Assert.Equal(expected, SecretRedactor.Redact(input));

        [Fact]
        public void User_agent_names_sdk_service_and_app()
        {
            var ua = UserAgent.Build("datawarehouse", "2026-12-16", "nightly job");
            Assert.Matches(@"^corra-sdk-net/\d+\.\d+\.\d+ os/\S+ lang/\.NET#\S+ md/\S+ api/datawarehouse#2026-12-16 app/nightly_job$", ua);
        }
    }
}
