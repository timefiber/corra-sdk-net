// Behaviour every Corra SDK shares (sdkregen BRIEF 2026-12-16): availability, paging, idempotency and retry safety,
// response metadata, deprecation warnings, caller identity, waiters, RFC 9457 problems, exception names, sealed
// credential delivery and tenant neutrality.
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
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Corra.DataWarehouse;
using Corra.DBaaS;
using Corra.Intelligence;
using Corra.Internal;
using Microsoft.Extensions.Logging;
using Xunit;
using Dw = Corra.DataWarehouse.Model;
using Db = Corra.DBaaS.Model;
using Ai = Corra.Intelligence.Model;

namespace Corra.Tests
{
    public class AvailabilityAndPagingTests : SdkTestBase
    {
        [Fact]
        public async Task Planned_ListWorkspaces_is_refused_before_any_call_and_formerly_planned_ops_now_send()
        {
            var fake = new FakeCorra();
            using var ai = new CorraIntelligenceClient(Creds, Config<CorraIntelligenceConfig>(fake));
            var e = await Assert.ThrowsAsync<CorraOperationNotAvailableException>(() => ai.ListWorkspacesAsync());
            Assert.Equal("ListWorkspaces", e.OperationName);
            Assert.Empty(fake.Handler.Requests);

            var dashboards = await ai.ListDashboardsAsync();
            Assert.Equal("Loan book", dashboards.Items.Single().Title);
            using var db = new CorraDbaasClient(Creds, Config<CorraDbaasConfig>(fake));
            Assert.NotEmpty((await db.ListDatabasesAsync()).Items);

            fake.Intercept = r => r.Path.EndsWith("/auth/workspaces") ? MockHttpHandler.Json(200, new { items = new object[0], next_token = (string?)null }) : null;
            var cfg = Config<CorraIntelligenceConfig>(fake);
            cfg.EnablePlannedOperations = true;
            using var enabled = new CorraIntelligenceClient(Creds, cfg);
            await enabled.ListWorkspacesAsync();
            Assert.Single(fake.Seen("/auth/workspaces"));
        }

        [Fact]
        public async Task Planned_operations_can_be_enabled_by_environment_variable()
        {
            Environment.SetEnvironmentVariable("CORRA_ENABLE_PLANNED_OPERATIONS", "true");
            var fake = new FakeCorra { Intercept = r => r.Path.EndsWith("/auth/workspaces") ? MockHttpHandler.Json(200, new { items = new object[0] }) : null };
            using var ai = new CorraIntelligenceClient(Creds, Config<CorraIntelligenceConfig>(fake));
            await ai.ListWorkspacesAsync();
            Assert.Single(fake.Seen("/auth/workspaces"));
        }

        [Fact]
        public async Task Intelligence_lists_page_with_max_results_and_next_token()
        {
            var fake = new FakeCorra();
            using var ai = new CorraIntelligenceClient(Creds, Config<CorraIntelligenceConfig>(fake));
            var titles = new List<string>();
            await foreach (var d in ai.Paginators.ListDashboards(new Ai.ListDashboardsRequest { MaxResults = 1 }).Items) titles.Add(d.Title);
            Assert.Equal(new[] { "Loan book", "Branch performance" }, titles);
            var calls = fake.Seen("/dashboards").ToList();
            Assert.Contains("max_results=1", calls[0].Uri.Query);
            Assert.DoesNotContain("next_token", calls[0].Uri.Query);
            Assert.Contains("next_token=page2", calls[1].Uri.Query);
        }

        [Fact]
        public void Every_Intelligence_list_with_x_corra_pagination_has_a_paginator()
        {
            var names = typeof(IIntelligencePaginatorFactory).GetMethods().Select(m => m.Name).ToHashSet();
            Assert.Equal(17, names.Count);
            foreach (var n in new[] { "ListWorkspaces", "ListDashboards", "ListCharts", "ListScheduledAnalyses", "ListDataSources", "ListSegments", "ListUploadJobs" })
            {
                Assert.Contains(n, names);
            }
            var db = typeof(IDBaaSPaginatorFactory).GetMethods().Select(m => m.Name).ToHashSet();
            Assert.Equal(18, db.Count); // 17 cursor lists + ListOperationEvents (sequence)
            Assert.Contains("ListOperationEvents", db);
            Assert.DoesNotContain("ListSites", db); // style none: bounded list
        }

        [Fact]
        public async Task Dbaas_sequence_paginator_pages_after_the_last_seq_until_a_short_page()
        {
            var fake = new FakeCorra();
            fake.Intercept = r =>
            {
                if (!r.Path.EndsWith("/events")) return null;
                var after = System.Web.HttpUtility.ParseQueryString(r.Uri.Query)["after_seq"];
                var start = after == null ? 1 : int.Parse(after) + 1;
                var count = start == 1 ? 2 : start == 3 ? 2 : 1;
                return MockHttpHandler.Json(200, new
                {
                    items = Enumerable.Range(start, count).Select(i => new { seq = i, operation_id = "op1", type = "stage_started", at = "2026-12-16T10:00:00Z", message = "m" + i }),
                });
            };
            using var db = new CorraDbaasClient(Creds, Config<CorraDbaasConfig>(fake));
            var seqs = new List<long>();
            await foreach (var ev in db.Paginators.ListOperationEvents(new Db.ListOperationEventsRequest { OperationId = "op1", Limit = 2 }).Items) seqs.Add(ev.Seq);
            Assert.Equal(new long[] { 1, 2, 3, 4, 5 }, seqs);
            Assert.Equal(new[] { null, "2", "4" }, fake.Seen("/events").Select(r => System.Web.HttpUtility.ParseQueryString(r.Uri.Query)["after_seq"]).ToArray());
        }
    }

    public class IdempotencyAndRetryTests : SdkTestBase
    {
        private static List<OperationInfo> Ops(Type client) => client.GetFields(BindingFlags.NonPublic | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(OperationInfo)).Select(f => (OperationInfo)f.GetValue(null)!).ToList();

        [Fact]
        public void Idempotency_keys_and_retry_safety_come_from_the_contract()
        {
            var ai = Ops(typeof(CorraIntelligenceClient));
            Assert.Equal(65, ai.Count);
            Assert.Equal(new[] { "AskInsightsAgent", "CreateScheduledAnalysis", "RefreshStaleForecasts", "RunScheduledAnalysis", "SaveAnswerChart",
                                 "StartChartAnalysis", "StartDashboardAnalysis", "StartPredictiveRun", "StartRediscovery" },
                ai.Where(o => o.IdempotencyHeader == "Idempotency-Key").Select(o => o.Name).OrderBy(n => n).ToArray());
            // x-corra-idempotent: read-POSTs, cancels and pauses are retry-safe like GETs.
            foreach (var n in new[] { "QueryChartData", "ValidateQuery", "CancelAnalysisRun", "PauseScheduledAnalysis", "EstimateRediscovery" })
            {
                Assert.True(ai.Single(o => o.Name == n).Idempotent, n);
            }
            Assert.False(ai.Single(o => o.Name == "UpdateScheduledAnalysis").Idempotent);
            Assert.True(ai.Single(o => o.Name == "DeleteScheduledAnalysis").Idempotent);

            var db = Ops(typeof(CorraDbaasClient));
            Assert.Equal(114, db.Count);
            Assert.Equal(44, db.Count(o => o.IdempotencyHeader != null));
            var dw = Ops(typeof(CorraDataWarehouseClient));
            Assert.Equal(18, dw.Count);
            Assert.Equal(new[] { "AbortUpload", "CompleteUpload", "CreateUpload", "StartPipelineRun" },
                dw.Where(o => o.IdempotencyHeader != null).Select(o => o.Name).OrderBy(n => n).ToArray());
        }

        [Fact]
        public async Task A_non_idempotent_call_without_a_key_is_not_retried_after_500_502_504()
        {
            // UpdateScheduledAnalysis: a PATCH with no Idempotency-Key and not x-corra-idempotent. (QuotePrice was the
            // example until the DBaaS contract marked its read-only POSTs x-corra-idempotent, contractfix 87c6d9b.)
            foreach (var status in new[] { 500, 502, 504 })
            {
                var fake = new FakeCorra { Intercept = r => r.Path.EndsWith("/ai/schedules/s1") ? MockHttpHandler.Error(status, "BOOM") : null };
                using var ai = new CorraIntelligenceClient(Creds, Config<CorraIntelligenceConfig>(fake));
                var e = await Assert.ThrowsAsync<ServiceUnavailableException>(() =>
                    ai.UpdateScheduledAnalysisAsync(new Ai.UpdateScheduledAnalysisRequest { ScheduleId = "s1", Version = 1 }));
                Assert.Equal(status, (int)e.StatusCode);
                Assert.Single(fake.Seen("/ai/schedules/s1"));
            }
            Assert.Empty(Delays);
        }

        [Fact]
        public async Task A_DBaaS_read_only_POST_is_retried_after_500_like_a_read()
        {
            var n = 0;
            var fake = new FakeCorra
            {
                Intercept = r => r.Path.EndsWith("/v1/pricing/quote") && ++n == 1 ? MockHttpHandler.Error(500, "BOOM")
                    : r.Path.EndsWith("/v1/pricing/quote") ? MockHttpHandler.Json(200, new { currency = "USD" }) : null,
            };
            using var db = new CorraDbaasClient(Creds, Config<CorraDbaasConfig>(fake));
            var r = await db.QuotePriceAsync(new Db.QuotePriceRequest());
            Assert.Equal(2, r.ResponseMetadata.Attempts);
            Assert.Equal(new[] { "PlanBackupPolicyChange", "PlanDatabase", "PlanRestore", "QuotePrice" },
                Ops(typeof(CorraDbaasClient)).Where(o => o.Idempotent && o.Method == "POST").Select(o => o.Name).OrderBy(x => x).ToArray());
        }

        [Fact]
        public async Task A_non_idempotent_call_is_retried_after_429_and_503()
        {
            var n = 0;
            var fake = new FakeCorra
            {
                Intercept = r => r.Path.EndsWith("/v1/pricing/quote") ? ++n switch
                {
                    1 => MockHttpHandler.Error(429, "RATE_LIMITED"),
                    2 => MockHttpHandler.Error(503, "MAINTENANCE"),
                    _ => MockHttpHandler.Json(200, new { currency = "USD" }),
                } : null,
            };
            using var db = new CorraDbaasClient(Creds, Config<CorraDbaasConfig>(fake));
            var r = await db.QuotePriceAsync(new Db.QuotePriceRequest());
            Assert.Equal(3, r.ResponseMetadata.Attempts);
        }

        [Fact]
        public async Task An_x_corra_idempotent_POST_and_a_keyed_POST_are_retried_after_500()
        {
            var n = 0;
            var fake = new FakeCorra
            {
                Intercept = r => r.Path.EndsWith("/query/validate") && ++n == 1 ? MockHttpHandler.Error(500, "INTERNAL_ERROR")
                    : r.Path.EndsWith("/query/validate") ? MockHttpHandler.Json(200, new { valid = true }) : null,
            };
            using var ai = new CorraIntelligenceClient(Creds, Config<CorraIntelligenceConfig>(fake));
            await ai.ValidateQueryAsync(new Ai.ValidateQueryRequest());
            Assert.Equal(2, fake.Seen("/query/validate").Count());

            var m = 0;
            fake.Intercept = r => r.Path.EndsWith("/ai/chat") && ++m <= 2 ? MockHttpHandler.Error(m == 1 ? 504 : 502, "GATEWAY") : null;
            await ai.AskInsightsAgentAsync(new Ai.AskInsightsAgentRequest { Message = "q" });
            var keys = fake.Seen("/ai/chat").Select(r => r.Headers["Idempotency-Key"]).ToList();
            Assert.Equal(3, keys.Count);
            Assert.Single(keys.Distinct());
            Assert.True(Guid.TryParse(keys[0], out _));
        }

        [Fact]
        public async Task A_read_timeout_is_retried_only_for_retry_safe_calls()
        {
            var hang = new HangingHandler(new FakeCorra().Handler, "/ai/schedules/s1");
            var cfg = new CorraIntelligenceConfig { Region = "ng", HttpMessageHandler = hang, Timeout = TimeSpan.FromMilliseconds(200) };
            using var ai = new CorraIntelligenceClient(Creds, cfg);
            var e = await Assert.ThrowsAsync<CorraClientException>(() => ai.UpdateScheduledAnalysisAsync(new Ai.UpdateScheduledAnalysisRequest { ScheduleId = "s1", Version = 1 }));
            Assert.Contains("not retried", e.Message);
            Assert.Equal(1, hang.Hung);

            hang.Hung = 0;
            await Assert.ThrowsAsync<CorraClientException>(() => ai.GetScheduledAnalysisAsync(new Ai.GetScheduledAnalysisRequest { ScheduleId = "s1" }));
            Assert.Equal(5, hang.Hung); // GET: every attempt
        }

        [Fact]
        public async Task Retry_After_up_to_120_s_is_waited_for_and_a_longer_one_throws_at_once()
        {
            var n = 0;
            var fake = new FakeCorra { Intercept = r => r.Path.Contains("caller-identity") && ++n == 1 ? MockHttpHandler.Error(429, "RATE_LIMITED", retryAfter: 120) : null };
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            await dw.GetCallerIdentityAsync();
            Assert.Equal(TimeSpan.FromSeconds(120), Delays.Single());

            Delays.Clear();
            fake.Intercept = r => r.Path.Contains("caller-identity") ? MockHttpHandler.Error(429, "RATE_LIMITED", retryAfter: 121) : null;
            var e = await Assert.ThrowsAsync<Dw.RateLimitedException>(() => dw.GetCallerIdentityAsync());
            Assert.IsAssignableFrom<ThrottlingException>(e);
            Assert.Equal(121, e.RetryAfterSeconds);
            Assert.Empty(Delays);
            Assert.Equal(3, fake.Seen("caller-identity").Count()); // 2 for the first call, 1 for this one
        }

        [Fact]
        public async Task A_problem_retry_after_seconds_is_honoured()
        {
            var n = 0;
            var fake = new FakeCorra
            {
                Intercept = r => r.Path.EndsWith("/v1/caller-identity") && ++n == 1
                    ? MockHttpHandler.Json(503, new { type = "urn:corra:dbaas:problem:maintenance_mode", title = "Maintenance", status = 503,
                                                       code = "maintenance_mode", request_id = "rq-1", retryable = true, retry_after_seconds = 9 }, null)
                    : null,
            };
            using var db = new CorraDbaasClient(Creds, Config<CorraDbaasConfig>(fake));
            await db.GetCallerIdentityAsync();
            Assert.Equal(TimeSpan.FromSeconds(9), Delays.Single());
        }

        [Fact]
        public async Task Idempotency_key_in_use_is_retried_with_the_same_key()
        {
            var n = 0;
            var fake = new FakeCorra
            {
                Intercept = r => r.Path.EndsWith("/dw/v1/uploads") && r.Method == "POST" && ++n == 1
                    ? MockHttpHandler.Error(409, "IDEMPOTENCY_KEY_IN_USE", retryAfter: 1) : null,
            };
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            await dw.CreateUploadAsync(new Dw.CreateUploadRequest { Folder = "loans-daily", FileName = "a.csv", SizeBytes = 10 });
            var keys = fake.Creates().Select(r => r.Headers["Idempotency-Key"]).ToList();
            Assert.Equal(2, keys.Count);
            Assert.Equal(keys[0], keys[1]);
            Assert.Equal(TimeSpan.FromSeconds(1), Delays.Single());
        }

        [Fact]
        public void Back_off_is_full_jitter_from_half_a_second_capped_at_20_s()
        {
            var cfg = new CorraDataWarehouseConfig();
            Assert.Equal(TimeSpan.FromSeconds(20), cfg.MaxBackoff);
            Assert.Equal(5, cfg.MaxAttempts);
            RetryPolicy.Random01 = () => 1.0;
            Assert.Equal(TimeSpan.FromMilliseconds(500), RetryPolicy.Backoff(2, cfg));
            Assert.Equal(TimeSpan.FromMilliseconds(1000), RetryPolicy.Backoff(3, cfg));
            Assert.Equal(TimeSpan.FromSeconds(20), RetryPolicy.Backoff(12, cfg));
            RetryPolicy.Random01 = () => 0.0;
            Assert.Equal(TimeSpan.Zero, RetryPolicy.Backoff(5, cfg));
            Assert.Null(RetryPolicy.Wait(2, cfg, TimeSpan.FromSeconds(121)));
        }

        /// <summary>Never answers the matching path (until the SDK's read timeout cancels it).</summary>
        private sealed class HangingHandler : DelegatingHandler
        {
            private readonly string _path;
            public int Hung;
            public HangingHandler(HttpMessageHandler inner, string path) : base(inner) { _path = path; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (request.RequestUri!.AbsolutePath.EndsWith(_path))
                {
                    Interlocked.Increment(ref Hung);
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
                return await base.SendAsync(request, cancellationToken);
            }
        }
    }

    public class ResponseMetadataTests : SdkTestBase
    {
        [Fact]
        public async Task Every_answer_carries_request_id_status_replay_and_rate_limit()
        {
            var fake = new FakeCorra
            {
                Intercept = r => r.Path.EndsWith("/v1/caller-identity")
                    ? MockHttpHandler.Json(200, new { organisation_id = "o", principal_type = "access_key", principal_id = "p", roles = new string[0], permissions = new string[0] }, null, m =>
                    {
                        m.Headers.TryAddWithoutValidation("Corra-Request-Id", "rq-db-1");
                        m.Headers.TryAddWithoutValidation("Idempotent-Replayed", "true");
                        m.Headers.TryAddWithoutValidation("RateLimit-Policy", "\"access-key\";q=100;w=60");
                        m.Headers.TryAddWithoutValidation("RateLimit", "\"access-key\";r=97;t=42");
                    })
                    : null,
            };
            using var db = new CorraDbaasClient(Creds, Config<CorraDbaasConfig>(fake));
            var me = await db.GetCallerIdentityAsync();
            var md = me.ResponseMetadata;
            Assert.Equal("rq-db-1", md.RequestId);
            Assert.Equal(200, md.HttpStatusCode);
            Assert.True(md.IdempotencyReplayed);
            Assert.Equal(1, md.Attempts);
            Assert.Equal("access-key", md.RateLimit!.Policy);
            Assert.Equal(100, md.RateLimit.Limit);
            Assert.Equal(60, md.RateLimit.WindowSeconds);
            Assert.Equal(97, md.RateLimit.Remaining);
            Assert.Equal(42, md.RateLimit.ResetSeconds);
            Assert.Null(md.Deprecation);
        }

        [Theory]
        [InlineData(null, null, false)]
        [InlineData("garbage", "also;;garbage", true)]
        [InlineData("\"access-key\";q=abc;w=-1", null, true)]
        public void Rate_limit_headers_absent_or_malformed_are_tolerated(string? policy, string? state, bool present)
        {
            var info = ResponseHeaders.ParseRateLimit(policy, state);
            Assert.Equal(present, info != null);
            if (info != null)
            {
                Assert.Null(info.Limit);
                Assert.Null(info.Remaining);
            }
        }

        [Fact]
        public void Idempotency_replayed_reads_both_header_names()
        {
            foreach (var name in new[] { "Idempotency-Replayed", "Idempotent-Replayed" })
            {
                using var r = new HttpResponseMessage(HttpStatusCode.Created);
                r.Headers.TryAddWithoutValidation(name, "true");
                r.Headers.TryAddWithoutValidation("X-Request-Id", "rq");
                var md = ResponseHeaders.Read(r, 2);
                Assert.True(md.IdempotencyReplayed, name);
                Assert.Equal(201, md.HttpStatusCode);
                Assert.Equal(2, md.Attempts);
            }
        }

        [Fact]
        public async Task Deprecation_is_on_the_metadata_and_warned_once_per_client_per_operation()
        {
            var fake = new FakeCorra
            {
                Intercept = r => r.Path.EndsWith("/v1/caller-identity") || r.Path.EndsWith("/v1/databases")
                    ? MockHttpHandler.Json(200, r.Path.EndsWith("/v1/databases") ? new { items = new object[0], page = new { limit = 25 } }
                        : (object)new { organisation_id = "o", principal_type = "service_account", principal_id = "p", roles = new string[0], permissions = new string[0] }, null, m =>
                    {
                        m.Headers.TryAddWithoutValidation("Deprecation", "@1767225600");
                        m.Headers.TryAddWithoutValidation("Sunset", "Thu, 01 Jul 2027 00:00:00 GMT");
                        m.Headers.TryAddWithoutValidation("Link", "<https://ng-dbaas-console.corra.timefiber.co/docs/guides/api-keys>; rel=\"deprecation\"; type=\"text/html\"");
                    })
                    : null,
            };
            var provider = new ListLoggerProvider();
            using var logs = LoggerFactory.Create(b => b.AddProvider(provider).SetMinimumLevel(LogLevel.Trace));
            using var db = new CorraDbaasClient(Creds, Config<CorraDbaasConfig>(fake, logs));
            var first = await db.GetCallerIdentityAsync();
            await db.GetCallerIdentityAsync();
            await db.ListDatabasesAsync();
            Assert.Equal("@1767225600", first.ResponseMetadata.Deprecation!.Deprecation);
            Assert.Equal("Thu, 01 Jul 2027 00:00:00 GMT", first.ResponseMetadata.Deprecation.Sunset);
            Assert.Equal("https://ng-dbaas-console.corra.timefiber.co/docs/guides/api-keys", first.ResponseMetadata.Deprecation.Link);

            var warnings = provider.Lines.Where(l => l.StartsWith("Warning Corra.Deprecation:")).ToList();
            Assert.Equal(2, warnings.Count); // one per operation
            Assert.Contains(warnings, w => w.Contains(
                "Corra DBaaS GetCallerIdentity: Corra marks this call deprecated (sunset Thu, 01 Jul 2027 00:00:00 GMT); see https://ng-dbaas-console.corra.timefiber.co/docs/guides/api-keys"));
            Assert.DoesNotContain(provider.Lines, l => l.Contains(FakeCorra.Secret) || l.Contains("eyJ"));

            using var other = new CorraDbaasClient(Creds, Config<CorraDbaasConfig>(fake, logs));
            await other.GetCallerIdentityAsync();
            Assert.Equal(3, provider.Lines.Count(l => l.StartsWith("Warning Corra.Deprecation:"))); // per client
        }

        [Fact]
        public void Deprecation_without_headers_is_null_and_link_needs_rel_deprecation()
        {
            Assert.Null(ResponseHeaders.ParseDeprecation(null, null, new string[0]));
            Assert.Null(ResponseHeaders.ParseDeprecation(null, null, new[] { "<https://x>; rel=\"next\"" }));
            var d = ResponseHeaders.ParseDeprecation(null, "Thu, 01 Jul 2027 00:00:00 GMT", new[] { "<https://a>; rel=next, <https://b>; rel=deprecation" })!;
            Assert.Equal("https://b", d.Link);
            Assert.Null(d.Deprecation);
        }
    }

    public class CallerIdentityTests : SdkTestBase
    {
        [Fact]
        public async Task GetCallerIdentity_works_on_all_three_products()
        {
            var fake = new FakeCorra();
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            using var ai = new CorraIntelligenceClient(Creds, Config<CorraIntelligenceConfig>(fake));
            using var db = new CorraDbaasClient(Creds, Config<CorraDbaasConfig>(fake));
            Assert.Equal(FakeCorra.KeyId, (await dw.GetCallerIdentityAsync()).AccessKeyId);
            var aiMe = await ai.GetCallerIdentityAsync();
            Assert.Equal("access_key", aiMe.PrincipalType);
            Assert.Equal(FakeCorra.KeyId, aiMe.AccessKeyId);
            var dbMe = await db.GetCallerIdentityAsync();
            Assert.Equal(FakeCorra.KeyId, dbMe.AccessKeyId);
            Assert.Single(fake.Seen("/api/public/dw/v1/caller-identity"));
            Assert.Single(fake.Seen("/v1/analytics/caller-identity"));
            Assert.Single(fake.Seen("/v1/caller-identity"), r => !r.Path.Contains("analytics") && !r.Path.Contains("/dw/"));
            // Intelligence's old /auth/me is GetCurrentPrincipal now.
            Assert.NotNull(typeof(ICorraIntelligence).GetMethod("GetCurrentPrincipalAsync", new[] { typeof(CancellationToken) }));
        }
    }

    public class WaiterTests : SdkTestBase
    {
        private static IEnumerable<(string Service, string Name, string Operation, IEnumerable<(string Pointer, WaiterState State, IReadOnlyList<string> Values, IReadOnlyList<string> Contract)>)> All()
        {
            foreach (var holder in new[] { typeof(DataWarehouseWaiters), typeof(IntelligenceWaiters), typeof(DBaaSWaiters) })
            {
                foreach (var f in holder.GetFields(BindingFlags.Public | BindingFlags.Static))
                {
                    dynamic def = f.GetValue(null)!;
                    var acceptors = new List<(string, WaiterState, IReadOnlyList<string>, IReadOnlyList<string>)>();
                    foreach (dynamic a in def.Acceptors) acceptors.Add(((string)a.Pointer, (WaiterState)a.State, (IReadOnlyList<string>)a.Values, (IReadOnlyList<string>)a.ContractValues));
                    yield return (holder.Name, (string)def.Name, (string)def.Operation, acceptors);
                }
            }
        }

        [Fact]
        public void The_waiter_set_is_the_same_as_the_other_SDKs_and_every_state_is_in_the_contract()
        {
            var all = All().ToList();
            Assert.Equal(new[] { "PipelineRunComplete", "UploadCompleted", "UploadLoaded" }, all.Where(w => w.Service == "DataWarehouseWaiters").Select(w => w.Name).OrderBy(x => x));
            Assert.Equal(new[] { "AnalysisRunComplete", "AnswerInsightsReady", "DiscoveryRunComplete", "ScheduledAnalysisRunComplete" },
                all.Where(w => w.Service == "IntelligenceWaiters").Select(w => w.Name).OrderBy(x => x));
            Assert.Equal(new[] { "ApprovalDecided", "ApprovalExecuted", "BackupCompleted", "DatabaseAvailable", "DatabaseStopped", "OperationCompleted", "ReplicaAvailable" },
                all.Where(w => w.Service == "DBaaSWaiters").Select(w => w.Name).OrderBy(x => x));
            foreach (var w in all)
            {
                foreach (var a in w.Item4)
                {
                    Assert.NotEmpty(a.Contract);
                    Assert.All(a.Values, v => Assert.Contains(v, a.Contract));
                }
            }
            var upload = all.Single(w => w.Name == "UploadLoaded").Item4.ToList();
            Assert.Equal(new[] { "loaded" }, upload.Where(a => a.State == WaiterState.Success).SelectMany(a => a.Values));
            Assert.Equal(new[] { "aborted", "expired", "failed", "held" }, upload.Where(a => a.State == WaiterState.Failure).SelectMany(a => a.Values).OrderBy(x => x));
            // sdkregen decisions shared with Python and Java: discovery "reviewing" has finished (its model waits for
            // review); insights "unavailable" has settled (none could be written): both end the wait as success.
            var discovery = all.Single(w => w.Name == "DiscoveryRunComplete").Item4.ToList();
            Assert.Equal(new[] { "completed", "reviewing" }, discovery.Where(a => a.State == WaiterState.Success).SelectMany(a => a.Values).OrderBy(x => x));
            Assert.Equal(new[] { "awaiting_input", "cancelled", "failed" }, discovery.Where(a => a.State == WaiterState.Failure).SelectMany(a => a.Values).OrderBy(x => x));
            var insightsReady = all.Single(w => w.Name == "AnswerInsightsReady").Item4.ToList();
            Assert.Equal(new[] { "/ready", "/unavailable" }, insightsReady.Where(a => a.State == WaiterState.Success).Select(a => a.Pointer).OrderBy(x => x));
            Assert.DoesNotContain(insightsReady, a => a.State == WaiterState.Failure);
            // Every waiter is a method on the client interface.
            Assert.NotNull(typeof(ICorraDbaas).GetMethod("WaitUntilDatabaseAvailableAsync"));
            Assert.NotNull(typeof(ICorraDataWarehouse).GetMethod("WaitUntilPipelineRunCompleteAsync"));
            Assert.NotNull(typeof(ICorraIntelligence).GetMethod("WaitUntilScheduledAnalysisRunCompleteAsync"));
            Assert.Null(typeof(ICorraDbaas).GetMethod("WaitUntilOperationSucceededAsync")); // the hand-written ones are gone
        }

        [Fact]
        public async Task Generated_dbaas_waiter_uses_the_contract_states_timing_and_404()
        {
            Assert.Equal(TimeSpan.FromSeconds(15), DBaaSWaiters.DatabaseAvailable.Delay);
            Assert.Equal(TimeSpan.FromSeconds(7200), DBaaSWaiters.DatabaseAvailable.MaxWait);
            var fake = new FakeCorra();
            using var db = new CorraDbaasClient(Creds, Config<CorraDbaasConfig>(fake));
            var ready = await db.WaitUntilDatabaseAvailableAsync(new Db.GetDatabaseRequest { DatabaseId = "db_1" });
            Assert.Equal(Db.DatabaseStatus.Available, ready.Status);
            Assert.Equal(2, fake.Seen("/v1/databases/db_1").Count());
            Assert.Equal(TimeSpan.FromSeconds(15 * 0.8 + 15 * 0.4 * 0.5), Delays.Single());

            fake.Intercept = r => r.Path.EndsWith("/v1/databases/db_2") ? MockHttpHandler.Json(200, new { id = "db_2", name = "x", status = "failed" }) : null;
            var failed = await Assert.ThrowsAsync<CorraWaiterException>(() => db.WaitUntilDatabaseAvailableAsync(new Db.GetDatabaseRequest { DatabaseId = "db_2" }));
            Assert.False(failed.TimedOut);
            Assert.Contains("/status=failed", failed.Message);

            fake.Intercept = r => r.Path.EndsWith("/v1/databases/db_3")
                ? MockHttpHandler.Json(404, new { type = "urn:corra:dbaas:problem:not_found", title = "Not found", status = 404, code = "not_found", request_id = "rq" }, null) : null;
            var gone = await Assert.ThrowsAsync<CorraWaiterException>(() => db.WaitUntilDatabaseAvailableAsync(new Db.GetDatabaseRequest { DatabaseId = "db_3" }));
            Assert.IsType<Db.NotFoundException>(gone.InnerException);
        }

        [Fact]
        public async Task Upload_completed_and_answer_insights_waiters_poll_to_success()
        {
            var fake = new FakeCorra();
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            var up = await dw.UploadFileAsync(new Corra.DataWarehouse.Transfer.FileDropUploadRequest { Folder = "loans-daily", InputStream = new MemoryStream(Encoding.UTF8.GetBytes("a\n1\n")), FileName = "x.csv" });
            var done = await dw.WaitUntilUploadCompletedAsync(new Dw.GetUploadRequest { UploadId = up.UploadId });
            Assert.Equal(Dw.UploadStatus.Uploaded, done.Status);

            using var ai = new CorraIntelligenceClient(Creds, Config<CorraIntelligenceConfig>(fake));
            var insights = await ai.WaitUntilAnswerInsightsReadyAsync(new Ai.GetAnswerInsightsRequest { MessageId = "m1" });
            Assert.True(insights.Ready);
            Assert.Equal(2, fake.Seen("/ai/chat/messages/m1/insights").Count());
        }
    }

    public class ErrorTests : SdkTestBase
    {
        private static JsonElement Names() =>
            JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "error-names.json"))).RootElement.GetProperty("services");

        [Theory]
        [InlineData("datawarehouse")]
        [InlineData("intelligence")]
        [InlineData("dbaas")]
        public void Exception_names_and_categories_equal_the_shared_error_names_table(string service)
        {
            var map = service switch
            {
                "datawarehouse" => Dw.DataWarehouseExceptions.TypesByCode,
                "intelligence" => Ai.IntelligenceExceptions.TypesByCode,
                _ => Db.DBaaSExceptions.TypesByCode,
            };
            var table = Names().GetProperty(service).EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
            Assert.Equal(table.Keys.OrderBy(k => k, StringComparer.Ordinal), map.Keys.OrderBy(k => k, StringComparer.Ordinal));
            foreach (var (code, e) in table)
            {
                var type = map[code];
                Assert.Equal(e.GetProperty("net").GetString(), type.Name);
                var category = e.GetProperty("category");
                var expectedBase = category.ValueKind == JsonValueKind.Null ? nameof(CorraServiceException) : category.GetString() + "Exception";
                Assert.Equal(expectedBase, type.BaseType!.Name);
                Assert.Equal("Corra", type.BaseType.Namespace);
            }
        }

        [Fact]
        public void The_eight_categories_exist_and_the_old_names_are_gone()
        {
            foreach (var c in new[] { "Validation", "Authentication", "PaymentRequired", "AccessDenied", "ResourceNotFound", "Conflict", "Throttling", "ServiceUnavailable" })
            {
                var t = typeof(CorraServiceException).Assembly.GetType("Corra." + c + "Exception");
                Assert.NotNull(t);
                Assert.Equal(typeof(CorraServiceException), t!.BaseType);
            }
            Assert.Null(typeof(CorraServiceException).Assembly.GetType("Corra.PermissionDeniedException"));
            Assert.Null(typeof(CorraServiceException).Assembly.GetType("Corra.InvalidTokenException"));
            Assert.Null(typeof(CorraServiceException).Assembly.GetType("Corra.IdempotencyConflictException"));
        }

        [Theory]
        [InlineData(400, typeof(ValidationException))]
        [InlineData(413, typeof(ValidationException))]
        [InlineData(415, typeof(ValidationException))]
        [InlineData(422, typeof(ValidationException))]
        [InlineData(401, typeof(AuthenticationException))]
        [InlineData(402, typeof(PaymentRequiredException))]
        [InlineData(403, typeof(AccessDeniedException))]
        [InlineData(404, typeof(ResourceNotFoundException))]
        [InlineData(410, typeof(ResourceNotFoundException))]
        [InlineData(409, typeof(ConflictException))]
        [InlineData(412, typeof(ConflictException))]
        [InlineData(428, typeof(ConflictException))]
        [InlineData(429, typeof(ThrottlingException))]
        [InlineData(501, typeof(ServiceUnavailableException))]
        [InlineData(418, typeof(CorraServiceException))]
        public void Unknown_codes_map_by_HTTP_status_category(int status, Type expected)
        {
            var e = CommonExceptions.Create(Db.DBaaSExceptions.ByCode, "m", "brand_new_code", (HttpStatusCode)status, "rq", null);
            Assert.Equal(expected, e.GetType());
        }

        [Fact]
        public async Task Rfc9457_problems_fill_the_exception()
        {
            var fake = new FakeCorra
            {
                Intercept = r => r.Path.EndsWith("/v1/databases") && r.Method == "POST"
                    ? MockHttpHandler.Json(422, new
                    {
                        type = "urn:corra:dbaas:problem:idempotency_key_reused", title = "Idempotency key reused", status = 422,
                        detail = "This key was used with another request.", instance = "/v1/databases", code = "idempotency_key_reused",
                        request_id = "rq-422", retryable = false, required_permission = "database.create",
                        errors = new[] { new { pointer = "/name", code = "pattern", message = "Lower-case letters only." } },
                    }, null, m => m.Headers.TryAddWithoutValidation("Corra-Request-Id", "rq-422"))
                    : null,
            };
            using var db = new CorraDbaasClient(Creds, Config<CorraDbaasConfig>(fake));
            var e = await Assert.ThrowsAsync<Db.IdempotencyKeyReusedException>(() => db.CreateDatabaseAsync(new Db.CreateDatabaseRequest { Name = "X" }));
            Assert.IsAssignableFrom<ValidationException>(e);
            Assert.Equal("idempotency_key_reused", e.ErrorCode);
            Assert.Equal("rq-422", e.RequestId);
            Assert.Equal("urn:corra:dbaas:problem:idempotency_key_reused", e.Type);
            Assert.Equal("Idempotency key reused", e.Title);
            Assert.Equal("This key was used with another request.", e.Detail);
            Assert.Equal("This key was used with another request.", e.Message);
            Assert.Equal("/v1/databases", e.Instance);
            Assert.False(e.Retryable);
            Assert.False(e.IsRetryable);
            Assert.Equal("database.create", e.RequiredPermission);
            Assert.Equal("/name", e.Errors.Single().Pointer);
            Assert.Equal("pattern", e.Errors.Single().Code);
            Assert.Equal("rq-422", e.ResponseMetadata!.RequestId);
            Assert.Single(fake.Seen("/v1/databases", "POST")); // 422: never retried
        }

        [Fact]
        public async Task FastAPI_validation_detail_is_REQUEST_VALIDATION_FAILED()
        {
            var fake = new FakeCorra
            {
                Intercept = r => r.Path.EndsWith("/v1/analytics/dashboards")
                    ? MockHttpHandler.Json(422, "{\"detail\":[{\"loc\":[\"query\",\"max_results\"],\"msg\":\"too big\",\"type\":\"less_than_equal\"}]}") : null,
            };
            using var ai = new CorraIntelligenceClient(Creds, Config<CorraIntelligenceConfig>(fake));
            var e = await Assert.ThrowsAsync<Ai.RequestValidationFailedException>(() => ai.ListDashboardsAsync(new Ai.ListDashboardsRequest { MaxResults = 1000 }));
            Assert.IsAssignableFrom<ValidationException>(e);
            Assert.Equal("REQUEST_VALIDATION_FAILED", e.ErrorCode);
        }

        [Fact]
        public async Task Token_errors_are_authentication_errors_named_by_code()
        {
            var fake = new FakeCorra { Intercept = r => r.Path.Contains("caller-identity") ? MockHttpHandler.Error(401, "TOKEN_INVALID") : null };
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            var e = await Assert.ThrowsAsync<Dw.TokenInvalidException>(() => dw.GetCallerIdentityAsync());
            Assert.IsAssignableFrom<AuthenticationException>(e);
            Assert.True(typeof(AuthenticationException).IsAssignableFrom(typeof(CorraAuthenticationException)));
        }
    }

    public class SealedDeliveryTests : SdkTestBase
    {
        private static byte[] Hex(string h) => Convert.FromHexString(h);

        [Fact]
        public void Aes_key_wrap_matches_RFC_3394()
        {
            var kek = Hex("000102030405060708090A0B0C0D0E0F101112131415161718191A1B1C1D1E1F");
            var key = Hex("00112233445566778899AABBCCDDEEFF000102030405060708090A0B0C0D0E0F");
            var wrapped = AesKeyWrap.Wrap(kek, key);
            Assert.Equal("28C9F404C4B810F4CBCCB35CFB87F8263F5786E2D80ED326CBC7F0E71A99F43BFB988B9B7A02DD21", Convert.ToHexString(wrapped));
            Assert.Equal(key, AesKeyWrap.Unwrap(kek, wrapped));
            wrapped[5] ^= 1;
            Assert.Throws<CryptographicException>(() => AesKeyWrap.Unwrap(kek, wrapped));
        }

        [Fact]
        public void Concat_kdf_matches_RFC_7518_appendix_C()
        {
            var z = new byte[] { 158, 86, 217, 29, 129, 113, 53, 211, 114, 131, 66, 131, 191, 132, 38, 156, 251, 49, 110, 163, 218, 128, 106, 72, 246, 218, 167, 121, 140, 254, 144, 196 };
            var key = ConcatKdf.Derive(z, "A128GCM", Encoding.ASCII.GetBytes("Alice"), Encoding.ASCII.GetBytes("Bob"), 128);
            Assert.Equal("VqqN6vgjbSBcIijNcacQGg", Base64Url.Encode(key));
        }

        [Fact]
        public async Task Delivery_sends_a_fresh_public_key_opens_the_jwe_and_masks_the_password()
        {
            var fake = new FakeCorra();
            var provider = new ListLoggerProvider();
            using var logs = LoggerFactory.Create(b => b.AddProvider(provider).SetMinimumLevel(LogLevel.Trace));
            using var db = new CorraDbaasClient(Creds, Config<CorraDbaasConfig>(fake, logs));
            var d = await db.DeliverDatabaseUserCredentialPasswordAsync("db_1", "app_ro", "Nightly export job");
            Assert.False(d.ApprovalRequired);
            Assert.Equal(fake.Products.DatabasePassword, d.Password!.Reveal());
            Assert.Equal("****", d.Password.ToString());
            Assert.DoesNotContain(fake.Products.DatabasePassword, d.ToString());
            Assert.Equal(2, d.CredentialVersion);
            Assert.StartsWith("reveal:", d.CorraBind);

            var sent = JsonDocument.Parse(fake.Seen("/credential-delivery").Single().Body).RootElement;
            var key = sent.GetProperty("recipient_key");
            Assert.Equal("EC", key.GetProperty("kty").GetString());
            Assert.Equal("P-256", key.GetProperty("crv").GetString());
            Assert.Equal("ECDH-ES+A256KW", key.GetProperty("alg").GetString());
            Assert.Equal(43, key.GetProperty("x").GetString()!.Length);
            Assert.False(key.TryGetProperty("d", out _)); // never the private part
            Assert.Equal("Nightly export job", sent.GetProperty("purpose").GetString());
            Assert.True(Guid.TryParse(fake.Seen("/credential-delivery").Single().Headers["Idempotency-Key"], out _));
            Assert.DoesNotContain(provider.Lines, l => l.Contains(fake.Products.DatabasePassword));

            // A second delivery of the same version: 410.
            var gone = await Assert.ThrowsAsync<Db.SecretAlreadyRetrievedException>(() => db.DeliverDatabaseUserCredentialPasswordAsync("db_1", "app_ro", "Nightly export job"));
            Assert.IsAssignableFrom<ResourceNotFoundException>(gone);
            Assert.Equal(HttpStatusCode.Gone, gone.StatusCode);

            // Each call has its own key pair.
            var keys = fake.Seen("/credential-delivery").Select(r => JsonDocument.Parse(r.Body).RootElement.GetProperty("recipient_key").GetProperty("x").GetString()).ToList();
            Assert.NotEqual(keys[0], keys[1]);
        }

        [Fact]
        public async Task Approval_required_returns_the_approval_id_and_no_password()
        {
            var fake = new FakeCorra();
            fake.Products.DeliveryNeedsApproval = true;
            using var db = new CorraDbaasClient(Creds, Config<CorraDbaasConfig>(fake));
            var d = await db.DeliverDatabaseUserCredentialPasswordAsync("db_1", "app_ro", "Nightly export job");
            Assert.True(d.ApprovalRequired);
            Assert.Equal("apr_0001", d.ApprovalRequestId);
            Assert.Null(d.Password);
            Assert.Equal(202, d.ResponseMetadata.HttpStatusCode);
        }

        [Fact]
        public async Task A_binding_mismatch_is_refused()
        {
            var fake = new FakeCorra();
            fake.Products.AnswerBindOverride = "reveal:organisations/org/databases/db_1/someone_else@v2";
            using var db = new CorraDbaasClient(Creds, Config<CorraDbaasConfig>(fake));
            var e = await Assert.ThrowsAsync<CorraSealedSecretException>(() => db.DeliverDatabaseUserCredentialPasswordAsync("db_1", "app_ro", "Nightly export job"));
            Assert.Contains("corra_bind", e.Message);
            Assert.DoesNotContain(fake.Products.DatabasePassword, e.ToString());
        }

        [Fact]
        public async Task A_jwe_for_another_key_or_with_a_bad_tag_is_refused()
        {
            var fake = new FakeCorra();
            using var other = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            var q = other.ExportParameters(false).Q;
            // Sealed to someone else's key (no kid, so only the key unwrap can tell).
            fake.Products.TamperSealed = jwe => InMemoryProducts.Seal(Encoding.UTF8.GetBytes("x"), Base64Url.Encode(q.X!), Base64Url.Encode(q.Y!), null,
                JsonDocument.Parse(Base64Url.Decode(jwe.Split('.')[0])).RootElement.GetProperty("corra_bind").GetString()!);
            using var db = new CorraDbaasClient(Creds, Config<CorraDbaasConfig>(fake));
            var wrongKey = await Assert.ThrowsAsync<CorraSealedSecretException>(() => db.DeliverDatabaseUserCredentialPasswordAsync("db_1", "app_ro", "Nightly export job"));
            Assert.IsType<CryptographicException>(wrongKey.InnerException);

            fake.Products.Deliveries = 0;
            fake.Products.TamperSealed = jwe =>
            {
                var parts = jwe.Split('.');
                var tag = Base64Url.Decode(parts[4]);
                tag[0] ^= 0x01;
                parts[4] = Base64Url.Encode(tag);
                return string.Join(".", parts);
            };
            var badTag = await Assert.ThrowsAsync<CorraSealedSecretException>(() => db.DeliverDatabaseUserCredentialPasswordAsync("db_1", "app_ro", "Nightly export job"));
            Assert.IsAssignableFrom<CryptographicException>(badTag.InnerException);

            fake.Products.Deliveries = 0;
            fake.Products.TamperSealed = jwe =>
            {
                var parts = jwe.Split('.');
                var header = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Base64Url.Decode(parts[0]))!;
                header["corra_bind"] = JsonSerializer.SerializeToElement("reveal:changed@v9");
                parts[0] = Base64Url.Encode(JsonSerializer.SerializeToUtf8Bytes(header)); // the header is the AAD: GCM refuses it
                return string.Join(".", parts);
            };
            await Assert.ThrowsAsync<CorraSealedSecretException>(() => db.DeliverDatabaseUserCredentialPasswordAsync("db_1", "app_ro", "Nightly export job"));
        }
    }

    public class TenantNeutralityTests
    {
        private static readonly string[] Forbidden = { "portfolio_id", "event_ids", "channel_ids", "customer_type_codes" };

        [Fact]
        public void No_generated_operation_parameter_or_type_names_a_tenant_or_a_tenant_specific_filter()
        {
            var assemblies = new[] { typeof(CorraIntelligenceClient).Assembly, typeof(CorraDbaasClient).Assembly, typeof(CorraDataWarehouseClient).Assembly };
            var problems = new List<string>();
            foreach (var t in assemblies.SelectMany(a => a.GetTypes()))
            {
                if (Tenant(t.Name)) problems.Add("type " + t.FullName);
                foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    if (Tenant(m.Name)) problems.Add("method " + t.Name + "." + m.Name);
                }
                foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    var json = p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? p.Name;
                    if (Tenant(p.Name) || Tenant(json)) problems.Add($"property {t.Name}.{p.Name}");
                    if (Forbidden.Contains(json)) problems.Add($"legacy filter {t.Name}.{json}");
                    if (json == "countries" && t.Name.Contains("Chart")) problems.Add($"chart-data filter {t.Name}.countries");
                }
                if (t.IsSubclassOf(typeof(ConstantClass)))
                {
                    foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Static))
                    {
                        if (Tenant(f.Name)) problems.Add($"enum value {t.Name}.{f.Name}");
                    }
                }
            }
            Assert.Empty(problems);
        }

        // SHA-256 of former customer names, kept as hashes so this public code never spells them out.
        private static readonly (int Length, string Digest)[] TenantNameHashes =
        {
            (6, "83006a438f94daf3a7dd9c7b27f70c15e443c0ca55d58fcdfa76899ae466b455"),
            (8, "2e21a046e35efd3b3edc102753a19e5b99b6be67ed745dc564f6d286879041e1"),
        };

        private static bool Tenant(string s)
        {
            var t = s.ToLowerInvariant();
            using var sha = System.Security.Cryptography.SHA256.Create();
            foreach (var (n, digest) in TenantNameHashes)
                for (var i = 0; i + n <= t.Length; i++)
                {
                    var hash = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(t.Substring(i, n)));
                    if (BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant() == digest) return true;
                }
            return false;
        }
    }
}
