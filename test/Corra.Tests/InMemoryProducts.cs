using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using Corra.Internal;

namespace Corra.Tests
{
    /// <summary>
    /// The in-memory Corra's products beyond file drops, shaped like the 2026-12-16 contracts: Corra Intelligence
    /// (/v1/analytics), Corra DBaaS (/v1) and the rest of Corra Data Warehouse (sources, pipelines, marts). Work that
    /// is asynchronous in Corra (analyses, scheduled runs, pipeline runs, operations, backups) finishes on the second
    /// poll, so the waiters poll at least once. Neutral sample data only.
    /// </summary>
    public sealed class InMemoryProducts
    {
        private const string Org = "8a1f0c2e-0000-4000-8000-0000000000aa";
        private readonly ConcurrentDictionary<string, int> _polls = new();
        private readonly ConcurrentDictionary<string, Dictionary<string, object?>> _databases = new();
        private int _ids;

        /// <summary>The database password the fake "keeps"; DeliverDatabaseUserCredential seals it to the caller's key.</summary>
        public string DatabasePassword { get; set; } = "example-Passw0rd-not-real";

        /// <summary>Set to change the sealed answer (tamper tests): the compact JWE in, the JWE sent out.</summary>
        public Func<string, string>? TamperSealed { get; set; }

        /// <summary>Set to change the answer's corra_bind (binding mismatch tests).</summary>
        public string? AnswerBindOverride { get; set; }

        /// <summary>DeliverDatabaseUserCredential answers 202 (approval required) when set.</summary>
        public bool DeliveryNeedsApproval { get; set; }

        /// <summary>How many times DeliverDatabaseUserCredential was answered with a password (a second is 410).</summary>
        public int Deliveries;

        private string NewId(string prefix) => $"{prefix}{Interlocked.Increment(ref _ids):D4}";

        private int Poll(string key) => _polls.AddOrUpdate(key, 1, (_, n) => n + 1);

        private static HttpResponseMessage Ok(object body, int status = 200) => MockHttpHandler.Json(status, body);

        public HttpResponseMessage? Answer(SeenRequest req, string path)
        {
            if (path.StartsWith("/v1/analytics/")) return Intelligence(req, path.Substring("/v1/analytics".Length));
            if (path.StartsWith("/dw/v1/")) return DataWarehouse(req, path);
            if (path.StartsWith("/v1/")) return Dbaas(req, path);
            return null;
        }

        // ---- Corra Intelligence ------------------------------------------------------------------------------
        private HttpResponseMessage? Intelligence(SeenRequest req, string p)
        {
            Match m;
            if (p == "/caller-identity")
            {
                return Ok(new
                {
                    organisation_id = Org, principal_type = "access_key", principal_id = "ak_0001", access_key_id = FakeCorra.KeyId,
                    workspace_id = "ws_0001", roles = new[] { "analyst" }, permissions = new[] { "dashboard.view", "ai.chat" },
                    expires_at = "2026-12-16T11:00:00Z",
                });
            }
            if (p == "/ai/chat" && req.Method == "POST")
            {
                return Ok(new
                {
                    chat_id = "chat_0001", session_id = "ses_0001", message_id = "msg_0001", user_message_id = "msg_0000",
                    ai_session_id = "ais_0001", title = "Loan disbursements by branch, last month",
                    insights = "Disbursements rose 4% month on month; two branches account for most of the rise.",
                    charts = new[] { new { title = "Disbursements by branch", chart_type = "bar" } },
                });
            }
            if ((m = Regex.Match(p, "^/ai/chat/messages/([^/]+)/insights$")).Success)
            {
                var ready = Poll("insights:" + m.Groups[1].Value) >= 2;
                return Ok(new { ready, insights = ready ? "Two branches drove the rise." : null, unavailable = false,
                                follow_ups = ready ? new[] { "Which products grew most?" } : null });
            }
            if ((m = Regex.Match(p, "^/analysis/chart/([^/]+)$")).Success && req.Method == "POST")
            {
                return Ok(new { status = "pending", run_id = "run_0001", filter_hash = "fh0001" }, 202);
            }
            if ((m = Regex.Match(p, "^/analysis/run/([^/]+)$")).Success)
            {
                var done = Poll("analysis:" + m.Groups[1].Value) >= 2;
                return Ok(new
                {
                    run_id = m.Groups[1].Value, status = done ? "complete" : "running", filter_hash = "fh0001",
                    summary = done ? "Disbursements are up; one branch is an outlier." : null,
                    findings = done ? new[] { new { finding_id = "f1", kind = "anomaly", rank = 1, title = "Branch outlier",
                        summary = "One branch disbursed twice its usual amount.", severity = "high",
                        confidence = new { level = "medium" } } } : null,
                });
            }
            if (p == "/dashboards" && req.Method == "GET")
            {
                var token = Query(req, "next_token");
                return token == null
                    ? Ok(new { items = new[] { Dashboard("dash_0001", "Loan book") }, next_token = "page2" })
                    : Ok(new { items = new[] { Dashboard("dash_0002", "Branch performance") }, next_token = (string?)null });
            }
            if ((m = Regex.Match(p, "^/charts/([^/]+)/data$")).Success)
            {
                return Ok(new
                {
                    columns = new[] { "month", "branch", "disbursed" },
                    data = new object[][] { new object[] { "2026-11-01", "BR-001", 1500000.0 }, new object[] { "2026-11-01", "BR-002", 980000.0 } },
                    row_count = 2, query_duration_ms = 41, cached = false,
                });
            }
            if ((m = Regex.Match(p, "^/data-sources/([^/]+)/forecasts/([^/]+)$")).Success)
            {
                return Ok(new
                {
                    metric_key = m.Groups[2].Value, metric_name = "Loan disbursements", grain = Query(req, "grain") ?? "month",
                    status = "ready", quality_band = "good", data_source_id = m.Groups[1].Value, model_id = "mdl_0001",
                    history = new object[0], history_truncated = false,
                    forecast = new[] { new { period_start = "2026-12-01", forecast = 1610000.0 }, new { period_start = "2027-01-01", forecast = 1650000.0 } },
                });
            }
            if (p == "/ai/schedules" && req.Method == "GET")
            {
                return Ok(new { items = new[] { Schedule("sch_0001") }, next_token = (string?)null });
            }
            if (p == "/ai/schedules" && req.Method == "POST")
            {
                var body = JsonDocument.Parse(req.Body).RootElement;
                return Ok(Schedule("sch_0002", body.TryGetProperty("name", out var n) ? n.GetString() : null), 201);
            }
            if ((m = Regex.Match(p, "^/ai/schedules/([^/]+)/run$")).Success && req.Method == "POST")
            {
                return Ok(new { run = Run(m.Groups[1].Value, "srun_0001", "queued") }, 202);
            }
            if ((m = Regex.Match(p, "^/ai/schedules/([^/]+)/runs$")).Success)
            {
                return Ok(new { items = new[] { Run(m.Groups[1].Value, "srun_0001", "completed") }, next_token = (string?)null });
            }
            if ((m = Regex.Match(p, "^/ai/schedules/([^/]+)/runs/([^/]+)$")).Success)
            {
                var done = Poll("srun:" + m.Groups[2].Value) >= 2;
                return Ok(Run(m.Groups[1].Value, m.Groups[2].Value, done ? "completed" : "running"));
            }
            return null;
        }

        private static object Dashboard(string id, string title) => new
        {
            dashboard_id = id, title, slug = title.ToLowerInvariant().Replace(' ', '-'), status = "published", is_template = false,
            tags = new string[0], owner_id = "usr_0001", created_at = "2026-12-01T09:00:00Z", updated_at = "2026-12-15T09:00:00Z",
        };

        private static object Schedule(string id, string? name = null) => new
        {
            schedule_id = id, name = name ?? "Month-end loan book review", status = "active", display_status = "Active",
            objectives = new[] { "material_changes" }, next_run_at = "2027-01-01T06:00:00Z", version = 1,
            created_at = "2026-12-01T09:00:00Z", updated_at = "2026-12-01T09:00:00Z",
        };

        private static object Run(string scheduleId, string runId, string status) => new
        {
            run_id = runId, run_label = "RUN-1", schedule_id = scheduleId, trigger = "manual", attempt = 1, status, stage = status == "completed" ? "done" : "analysing",
            outcome = status == "completed" ? "findings" : "pending", occurrence_at = "2026-12-16T10:00:00Z", queued_at = "2026-12-16T10:00:00Z",
            completed_at = status == "completed" ? "2026-12-16T10:03:00Z" : null, skipped_occurrences = 0,
        };

        // ---- Corra Data Warehouse (beyond uploads) ------------------------------------------------------------
        private HttpResponseMessage? DataWarehouse(SeenRequest req, string p)
        {
            Match m;
            if (p == "/dw/v1/sources")
            {
                return Ok(new { items = new[] { Source("src_0001", "Loans daily"), Source("src_0002", "Branches") }, next_token = (string?)null });
            }
            if ((m = Regex.Match(p, "^/dw/v1/sources/([^/]+)$")).Success)
            {
                return Ok(Source(m.Groups[1].Value, "Loans daily"));
            }
            if (p == "/dw/v1/pipelines")
            {
                return Ok(new { items = new[] { new { pipeline_id = "pl_0001", name = "loans_nightly", title = "Loans nightly", lifecycle = "deployed" } }, next_token = (string?)null });
            }
            if ((m = Regex.Match(p, "^/dw/v1/pipelines/([^/]+)/runs$")).Success && req.Method == "POST")
            {
                return Ok(new { operation_id = "pop_0001", kind = "trigger", state = "accepted", pipeline_id = m.Groups[1].Value, created_at = "2026-12-16T10:00:00Z" }, 202);
            }
            if ((m = Regex.Match(p, "^/dw/v1/pipeline-operations/([^/]+)$")).Success)
            {
                var done = Poll("pop:" + m.Groups[1].Value) >= 1; // the docs example polls it without a waiter
                return Ok(new
                {
                    operation_id = m.Groups[1].Value, kind = "trigger", state = done ? "succeeded" : "running", pipeline_id = "pl_0001",
                    result = done ? new { run_id = "prun_0001", runtime_run_id = "manual__2026-12-16T10:00:00" } : null, created_at = "2026-12-16T10:00:00Z",
                });
            }
            if ((m = Regex.Match(p, "^/dw/v1/pipelines/([^/]+)/runs/([^/]+)$")).Success)
            {
                var done = Poll("prun:" + m.Groups[2].Value) >= 2;
                return Ok(new
                {
                    run_id = m.Groups[2].Value, runtime_run_id = "manual__2026-12-16T10:00:00", pipeline_id = m.Groups[1].Value,
                    state = done ? "success" : "running", status = done ? "succeeded" : "running", sync_status = "synced", trigger_source = "external",
                    tasks = new object[0],
                });
            }
            if ((m = Regex.Match(p, "^/dw/v1/pipelines/([^/]+)/runs$")).Success)
            {
                return Ok(new { items = new object[0], next_token = (string?)null });
            }
            if (p == "/dw/v1/marts")
            {
                return Ok(new { items = new[] { new { mart_id = "mart_0001", key = "loan_book", name = "Loan book", status = "active", latest_version = 3 } }, next_token = (string?)null });
            }
            return null;
        }

        private static object Source(string id, string name) => new
        {
            source_id = id, name, kind = "file_drop", mode = "append", status = "healthy", freshness = "fresh", lag_seconds = 420,
            watermark_at = "2026-12-16T09:53:00Z", quarantined_rows = 0, schema_changes_pending = 0,
        };

        // ---- Corra DBaaS ---------------------------------------------------------------------------------------
        private HttpResponseMessage? Dbaas(SeenRequest req, string p)
        {
            Match m;
            if (p == "/v1/caller-identity")
            {
                return Ok(new { organisation_id = Org, principal_type = "access_key", principal_id = "ak_0001", access_key_id = FakeCorra.KeyId,
                                roles = new[] { "database_admin" }, permissions = new[] { "database.read" } });
            }
            if (p == "/v1/databases" && req.Method == "POST")
            {
                var body = JsonDocument.Parse(req.Body).RootElement;
                var id = NewId("db_");
                _databases[id] = new Dictionary<string, object?> { ["name"] = body.GetProperty("name").GetString(), ["instance_type_id"] = body.GetProperty("instance_type_id").GetString() };
                return Accepted("database", id, NewId("op_"));
            }
            if (p == "/v1/databases" && req.Method == "GET")
            {
                var items = (_databases.IsEmpty ? new[] { ("db_7KX2", "loans-reporting", "small") }
                        : _databases.Select(d => (d.Key, (string)d.Value["name"]!, (string)d.Value["instance_type_id"]!)).ToArray())
                    .Select(d => new { id = d.Item1, name = d.Item2, project_id = "prj_0001", engine = new { code = "postgresql", name = "PostgreSQL" },
                                       version = "17", status = "available", status_group = "healthy", instance_type_id = d.Item3 });
                return Ok(new { items, page = new { limit = 25, next_cursor = (string?)null } });
            }
            if ((m = Regex.Match(p, "^/v1/databases/([^/]+)$")).Success && req.Method == "GET")
            {
                var available = Poll("db:" + m.Groups[1].Value) >= 2;
                var name = _databases.TryGetValue(m.Groups[1].Value, out var d) ? (string)d["name"]! : "loans-reporting";
                return Ok(new { id = m.Groups[1].Value, name, organisation_id = Org, status = available ? "available" : "provisioning",
                                engine = new { code = "postgresql", name = "PostgreSQL" } });
            }
            if ((m = Regex.Match(p, "^/v1/operations/([^/]+)$")).Success)
            {
                var done = Poll("op:" + m.Groups[1].Value) >= 2;
                return Ok(new { id = m.Groups[1].Value, type = "database.create", status = done ? "succeeded" : "running",
                                resource = new { type = "database", id = "db_7KX2" }, retryable = false, cancellable = !done,
                                created_at = "2026-12-16T10:00:00Z", updated_at = "2026-12-16T10:00:00Z", last_event_seq = 3 });
            }
            if ((m = Regex.Match(p, "^/v1/databases/([^/]+)/scale$")).Success)
            {
                return Accepted("database", m.Groups[1].Value, NewId("op_"));
            }
            if ((m = Regex.Match(p, "^/v1/databases/([^/]+)/backups$")).Success && req.Method == "POST")
            {
                return Accepted("backup", NewId("bkp_"), NewId("op_"));
            }
            if ((m = Regex.Match(p, "^/v1/databases/([^/]+)/backups$")).Success && req.Method == "GET")
            {
                return Ok(new { items = new[] { new { id = "bkp_0001", database_id = m.Groups[1].Value, type = "manual", method = "snapshot",
                                                      label = "before-month-end", status = "succeeded", completed_at = "2026-12-16T10:05:00Z" } },
                                page = new { limit = 25, next_cursor = (string?)null } });
            }
            if ((m = Regex.Match(p, "^/v1/databases/([^/]+)/backups/([^/]+)$")).Success)
            {
                var done = Poll("bkp:" + m.Groups[2].Value) >= 2;
                return Ok(new { id = m.Groups[2].Value, database_id = m.Groups[1].Value, type = "manual", method = "snapshot",
                                status = done ? "succeeded" : "running" });
            }
            if ((m = Regex.Match(p, "^/v1/databases/([^/]+)/restore$")).Success)
            {
                return Accepted("database", NewId("db_"), NewId("op_"));
            }
            if ((m = Regex.Match(p, "^/v1/databases/([^/]+)/users$")).Success && req.Method == "POST")
            {
                var body = JsonDocument.Parse(req.Body).RootElement;
                return Accepted("database_user", body.GetProperty("username").GetString()!, NewId("op_"), body.GetProperty("username").GetString());
            }
            if ((m = Regex.Match(p, "^/v1/databases/([^/]+)/users/([^/]+)/rotate-credentials$")).Success)
            {
                return Accepted("database_user", m.Groups[2].Value, NewId("op_"), m.Groups[2].Value);
            }
            if ((m = Regex.Match(p, "^/v1/databases/([^/]+)/users/([^/]+)/credential-delivery$")).Success && req.Method == "POST")
            {
                return Deliver(req, m.Groups[1].Value, m.Groups[2].Value);
            }
            if ((m = Regex.Match(p, "^/v1/databases/([^/]+)/connection$")).Success)
            {
                return Ok(new
                {
                    database_id = m.Groups[1].Value, engine = "postgresql", database_name = "app", port = 5432,
                    tls = new { mode = "verify-full" },
                    endpoints = new[] { new { id = "ep_0001", database_id = m.Groups[1].Value, kind = "primary", host = "db-7kx2.ng.example.internal",
                                              port = 5432, exposure = "private", tls_required = true, status = "available" } },
                    credential = new { username = "reporting_ro", secret_reference = "corra-dbaas/db_7KX2/reporting_ro" },
                });
            }
            return null;
        }

        private static HttpResponseMessage Accepted(string type, string id, string operationId, string? name = null) => Ok(new
        {
            status = "started",
            resource = new { type, id, name },
            operation = new { id = operationId, type = type + ".change", status = "queued", resource = new { type, id },
                              retryable = false, cancellable = true, created_at = "2026-12-16T10:00:00Z", updated_at = "2026-12-16T10:00:00Z", last_event_seq = 0 },
        }, 202);

        /// <summary>Seals the password to the caller's recipient_key as Corra does (ECDH-ES+A256KW, A256GCM, corra_bind).</summary>
        private HttpResponseMessage Deliver(SeenRequest req, string databaseId, string username)
        {
            if (DeliveryNeedsApproval)
            {
                return Ok(new
                {
                    status = "pending_approval", resource = new { type = "database_user", id = username },
                    approval_request = new { id = "apr_0001", reference = "APR-1", realm = "organisation", action = "database.credentials.reveal",
                                             status = "pending", risk = "high", target = new { type = "database_user", id = username } },
                }, 202);
            }
            if (Interlocked.Increment(ref Deliveries) > 1)
            {
                return MockHttpHandler.Json(410, new { type = "urn:corra:dbaas:problem:secret_already_retrieved", title = "Secret already retrieved",
                    status = 410, code = "secret_already_retrieved", detail = "This credential version was already delivered.", request_id = "rq-410" }, null,
                    r => r.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/problem+json"));
            }
            var key = JsonDocument.Parse(req.Body).RootElement.GetProperty("recipient_key");
            var bind = $"reveal:organisations/org/databases/{databaseId}/{username}@v2";
            var jwe = Seal(Encoding.UTF8.GetBytes(DatabasePassword), key.GetProperty("x").GetString()!, key.GetProperty("y").GetString()!,
                key.TryGetProperty("kid", out var kid) ? kid.GetString() : null, bind);
            if (TamperSealed != null) jwe = TamperSealed(jwe);
            return Ok(new
            {
                username, @sealed = jwe, corra_bind = AnswerBindOverride ?? bind, credential_version = 2,
                delivered_at = "2026-12-16T10:00:00Z", audit_event_id = "6d1f0c2e-0000-4000-8000-000000000001",
            });
        }

        /// <summary>A compact JWE to a P-256 public key: ECDH-ES+A256KW (Concat KDF, RFC 3394 key wrap), A256GCM.</summary>
        public static string Seal(byte[] plaintext, string x, string y, string? kid, string bind, ECDiffieHellman? ephemeral = null)
        {
            using var recipient = ECDiffieHellman.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = Base64Url.Decode(x), Y = Base64Url.Decode(y) },
            });
            var epk = ephemeral ?? ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            var q = epk.ExportParameters(false).Q;
            var header = new Dictionary<string, object?>
            {
                ["alg"] = "ECDH-ES+A256KW", ["enc"] = "A256GCM",
                ["epk"] = new { kty = "EC", crv = "P-256", x = Base64Url.Encode(q.X!), y = Base64Url.Encode(q.Y!) },
                ["corra_bind"] = bind,
            };
            if (kid != null) header["kid"] = kid;
            var protectedB64 = Base64Url.Encode(JsonSerializer.SerializeToUtf8Bytes(header));
            var z = epk.DeriveRawSecretAgreement(recipient.PublicKey);
            var kek = ConcatKdf.Derive(z, "ECDH-ES+A256KW", Array.Empty<byte>(), Array.Empty<byte>(), 256);
            var cek = RandomNumberGenerator.GetBytes(32);
            var wrapped = AesKeyWrap.Wrap(kek, cek);
            var iv = RandomNumberGenerator.GetBytes(12);
            var ct = new byte[plaintext.Length];
            var tag = new byte[16];
            using (var gcm = new AesGcm(cek, 16)) gcm.Encrypt(iv, plaintext, ct, tag, Encoding.ASCII.GetBytes(protectedB64));
            if (ephemeral == null) epk.Dispose();
            return string.Join(".", protectedB64, Base64Url.Encode(wrapped), Base64Url.Encode(iv), Base64Url.Encode(ct), Base64Url.Encode(tag));
        }

        private static string? Query(SeenRequest req, string name) => System.Web.HttpUtility.ParseQueryString(req.Uri.Query)[name];
    }
}
