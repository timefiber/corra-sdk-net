// The developer guide's .NET examples (docs.corra.timefiber.co/sdk-for-net). Each "snippet:" block is
// exported to tf-corra-docs content/snippets/net/<name>.cs by tools/export_snippets.py, so every example
// in the docs compiles against this SDK and runs here against an in-memory Corra.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Corra.DataWarehouse;
using Corra.DataWarehouse.Model;
using Corra.DataWarehouse.Transfer;
using Corra.DBaaS;
using Corra.DBaaS.Model;
using Corra.Intelligence;
using Corra.Intelligence.Model;
using Corra.Mcp;
using Microsoft.Extensions.Logging;
using Xunit;
using Environment = System.Environment;
using File = System.IO.File;

namespace Corra.Tests
{
    public class DocsSnippetTests : SdkTestBase
    {
        private readonly FakeCorra _fake = new();

        public DocsSnippetTests()
        {
            // The examples use the default chain: a profile in ~/.corra/credentials (CORRA_HOME is a temp dir here).
            Directory.CreateDirectory(Path.Combine(TempDir, ".corra"));
            File.WriteAllText(Path.Combine(TempDir, ".corra", "credentials"),
                $"[default]\ncorra_access_key_id = {FakeCorra.KeyId}\ncorra_secret_access_key = {FakeCorra.Secret}\n" +
                $"[uploads]\ncorra_access_key_id = {FakeCorra.KeyId}\ncorra_secret_access_key = {FakeCorra.Secret}\n");
            File.WriteAllText(Path.Combine(TempDir, ".corra", "config"), "[default]\nregion = ng\n");
            Directory.CreateDirectory(Path.Combine(TempDir, "exports"));
            File.WriteAllText(Path.Combine(TempDir, "exports", "loans-2026-12-16.csv"), "account_id,branch,amount\n1,LAG001,1500.00\n");
            Environment.CurrentDirectory = TempDir;
            _fake.LoadStatusForPoll = _ => "loaded";
        }

        // Clients in the examples are created with no arguments; here they get the fake's HTTP handler.
        private CorraDataWarehouseClient NewDw() => new(new CorraDataWarehouseConfig { HttpMessageHandler = _fake.Handler });

        [Fact]
        public async Task Data_warehouse_examples_run()
        {
            using var dw = NewDw();

            // snippet: dw-upload
            // using Corra.DataWarehouse;
            // using Corra.DataWarehouse.Transfer;
            //
            // Credentials and region come from the default chain: environment variables,
            // then ~/.corra/credentials and ~/.corra/config.
            // using var dw = new CorraDataWarehouseClient();

            var upload = await dw.UploadFileAsync(new FileDropUploadRequest
            {
                Folder = "loans-daily",
                FilePath = "exports/loans-2026-12-16.csv",
            });

            Console.WriteLine($"Uploaded {upload.FileName} ({upload.SizeBytes} bytes): {upload.UploadId}");
            // end-snippet

            // snippet: dw-wait
            // Wait until Corra Data Warehouse has loaded the file. A load that is held
            // (its columns changed) or failed ends the wait with a CorraWaiterException.
            var loaded = await dw.WaitUntilUploadLoadedAsync(
                new GetUploadRequest { UploadId = upload.UploadId },
                maxWait: TimeSpan.FromMinutes(30));

            Console.WriteLine($"{loaded.FileName}: {loaded.Load.Status}, {loaded.Load.RowsLoaded} rows loaded");
            // end-snippet
            Assert.Equal(LoadStatus.Loaded, loaded.Load.Status);

            var uploadId = upload.UploadId;
            // snippet: dw-get-upload
            var got = await dw.GetUploadAsync(new GetUploadRequest { UploadId = uploadId });
            Console.WriteLine(got.Status);      // uploading, uploaded, aborted or expired
            Console.WriteLine(got.Load.Status); // none, waiting, loading, loaded, held, failed or paused
            // end-snippet
            Assert.Equal(UploadStatus.Uploaded, got.Status);

            _fake.Intercept = r => r.Path.EndsWith("/dw/v1/drop-folders")
                ? MockHttpHandler.Json(200, new { items = new[] { new { name = "loans-daily", source_id = "src_1", source_name = "Loans daily" } } })
                : r.Path.EndsWith("/dw/v1/uploads") && r.Method == "GET"
                    ? MockHttpHandler.Json(200, new { items = new[] { _fake.View(_fake.Uploads.Values.First()) } })
                    : null;

            // snippet: dw-list-folders
            var identity = await dw.GetCallerIdentityAsync();
            Console.WriteLine($"{identity.AccessKeyId} {string.Join(", ", identity.Folders)}");

            await foreach (var folder in dw.Paginators.ListDropFolders(new ListDropFoldersRequest()).Items)
            {
                Console.WriteLine($"{folder.Name} -> {folder.SourceName}");
            }
            // end-snippet

            var seen = 0;
            // snippet: dw-list-uploads
            var uploads = dw.Paginators.ListUploads(new ListUploadsRequest { Folder = "loans-daily", Status = UploadStatus.Uploaded });
            await foreach (var u in uploads.Items)
            {
                Console.WriteLine($"{u.FileName} {u.Load.Status} {u.CompletedAt:u}");
                // end-snippet
                seen++;
                // snippet-resume: dw-list-uploads
            }
            // end-snippet
            Assert.Equal(1, seen);
        }

        [Fact]
        public async Task Error_handling_example_catches_the_typed_error()
        {
            _fake.Folders.Clear();
            using var dw = NewDw();
            string? caught = null;
            try
            {
                // snippet: errors
                try
                {
                    await dw.UploadFileAsync(new FileDropUploadRequest
                    {
                        Folder = "loans-daily",
                        FilePath = "exports/loans-2026-12-16.csv",
                    });
                }
                catch (FolderNotPermittedException)
                {
                    Console.Error.WriteLine("This access key may not upload to that folder.");
                    // end-snippet
                    caught = "folder";
                    // snippet-resume: errors
                }
                catch (CorraServiceException ex)
                {
                    // Corra refused the request. Branch on the stable code; quote the request id to support.
                    Console.Error.WriteLine($"{ex.ErrorCode} {ex.Message} (request id {ex.RequestId})");
                    if (ex.ErrorCode == "VALIDATION_FAILED") Console.Error.WriteLine(ex.Details);
                    throw;
                }
                catch (CorraClientException)
                {
                    // No usable answer: no credentials, a network failure after every retry,
                    // or a local check such as a file that is not CSV.
                    throw;
                }
                // end-snippet
            }
            finally
            {
                _fake.Folders.Add("loans-daily");
            }
            Assert.Equal("folder", caught);
        }

        [Fact]
        public async Task Client_and_configuration_examples_build_working_clients()
        {
            // snippet: client-explicit
            var credentials = new StoredProfileCorraCredentials("uploads");
            var region = CorraRegion.GetByName("ng");

            // end-snippet
            var cfgDw = new CorraDataWarehouseConfig { RegionEndpoint = region, HttpMessageHandler = _fake.Handler };
            using var explicitClient = new CorraDataWarehouseClient(credentials, cfgDw);
            /* snippet-resume: client-explicit
            using var dw = new CorraDataWarehouseClient(credentials, region);
            using var ai = new CorraIntelligenceClient(credentials, region);
            using var db = new CorraDbaasClient(credentials, region);
            end-snippet */
            Assert.Equal(FakeCorra.KeyId, (await explicitClient.GetCallerIdentityAsync()).AccessKeyId);

            // snippet: config-code
            using var dw = new CorraDataWarehouseClient(new CorraDataWarehouseConfig
            {
                Region = "ng",
                RetryMode = RequestRetryMode.Standard,
                MaxAttempts = 5,                         // 5 attempts in all (4 retries)
                Timeout = TimeSpan.FromSeconds(60),
                ConnectTimeout = TimeSpan.FromSeconds(10),
                UserAgentSuffix = "loans-nightly",
                // end-snippet
                HttpMessageHandler = _fake.Handler,
                // snippet-resume: config-code
            });
            // end-snippet
            await dw.GetCallerIdentityAsync();
            Assert.EndsWith("app/loans-nightly", _fake.Seen("caller-identity").Last().Headers["User-Agent"]);
        }

        [Fact]
        public async Task Logging_example_logs_without_secrets()
        {
            var provider = new ListLoggerProvider();
            var previous = CorraConfigs.LoggerFactory;
            try
            {
                // snippet: logging-setup
                // using Corra;
                // using Microsoft.Extensions.Logging;
                // Console output needs the Microsoft.Extensions.Logging.Console package.
                using var loggerFactory = LoggerFactory.Create(b => b
                    // .AddConsole()
                    // end-snippet
                    .AddProvider(provider)
                    // snippet-resume: logging-setup
                    .AddFilter("Corra", LogLevel.Information)
                    .AddFilter("Corra.Request", LogLevel.Debug));

                // The SDK logs through Microsoft.Extensions.Logging under the "Corra" category, one
                // Debug line per HTTP call under "Corra.Request". Secrets and tokens are never logged.
                CorraConfigs.LoggerFactory = loggerFactory;
                // end-snippet
                using var dw = NewDw();
                await dw.GetCallerIdentityAsync();
            }
            finally
            {
                CorraConfigs.LoggerFactory = previous;
            }
            Assert.Contains(provider.Lines, l => l.Contains("Corra.Request") && l.Contains("GetCallerIdentity"));
            Assert.DoesNotContain(provider.Lines, l => l.Contains(FakeCorra.Secret) || l.Contains("eyJ"));
        }

        [Fact]
        public async Task Data_warehouse_source_pipeline_and_mart_examples_run()
        {
            using var dw = NewDw();
            // snippet: dw-sources
            await foreach (var source in dw.Paginators.ListSources(new ListSourcesRequest()).Items)
            {
                Console.WriteLine($"{source.SourceId} {source.Name}: {source.Status}, {source.Freshness} (lag {source.LagSeconds} s)");
            }

            var one = await dw.GetSourceAsync(new GetSourceRequest { SourceId = "src_0001" });
            Console.WriteLine($"{one.Name} loaded up to {one.WatermarkAt:u}");
            // end-snippet
            Assert.Equal("Loans daily", one.Name);

            string? runStatus = null;
            // snippet: dw-pipelines
            await foreach (var p in dw.Paginators.ListPipelines(new ListPipelinesRequest()).Items)
            {
                Console.WriteLine($"{p.PipelineId} {p.Title} ({p.Lifecycle})");
            }

            // Start a run. Corra accepts it as an operation; its result names the run.
            var started = await dw.StartPipelineRunAsync(new StartPipelineRunRequest
            {
                PipelineId = "pl_0001",
                Note = "Re-run after the late branch file",
            });
            GetPipelineOperationResponse operation;
            do
            {
                operation = await dw.GetPipelineOperationAsync(new GetPipelineOperationRequest { OperationId = started.OperationId });
                if (operation.State is "accepted" or "running") await Task.Delay(TimeSpan.FromSeconds(5));
            } while (operation.State is "accepted" or "running");
            if (operation.State != "succeeded") throw new InvalidOperationException($"Run not started: {operation.State}");

            // Wait for the run itself. A run that fails, is cancelled or skipped ends the wait with a CorraWaiterException.
            var run = await dw.WaitUntilPipelineRunCompleteAsync(new GetPipelineRunRequest
            {
                PipelineId = "pl_0001",
                RunId = operation.Result!.RunId!, // Corra's run id (RuntimeRunId is the runtime's)
            });
            Console.WriteLine($"{run.RunId}: {run.Status}");
            // end-snippet
            runStatus = run.Status;
            Assert.Equal("succeeded", runStatus);

            var marts = 0;
            // snippet: dw-marts
            await foreach (var mart in dw.Paginators.ListMarts(new ListMartsRequest { Status = "active" }).Items)
            {
                Console.WriteLine($"{mart.MartId} {mart.Name} v{mart.LatestVersion} ({mart.Status})");
                // end-snippet
                marts++;
                // snippet-resume: dw-marts
            }
            // end-snippet
            Assert.Equal(1, marts);
        }

        [Fact]
        public async Task Caller_identity_example_runs()
        {
            using var ai = new CorraIntelligenceClient(new CorraIntelligenceConfig { HttpMessageHandler = _fake.Handler });
            // snippet: caller-identity
            // using Corra.Intelligence;
            // using Corra.Intelligence.Model;
            //
            // using var ai = new CorraIntelligenceClient();
            // Who is calling: the access key, its organisation, workspace, roles and permissions.
            var me = await ai.GetCallerIdentityAsync();
            Console.WriteLine($"{me.AccessKeyId} in organisation {me.OrganisationId}, workspace {me.WorkspaceId}");
            Console.WriteLine($"Roles: {string.Join(", ", me.Roles)}");
            Console.WriteLine($"Request id {me.ResponseMetadata.RequestId}; {me.ResponseMetadata.RateLimit?.Remaining} calls left this minute");
            // end-snippet
            Assert.Equal(FakeCorra.KeyId, me.AccessKeyId);
        }

        [Fact]
        public async Task Intelligence_examples_run()
        {
            using var ai = new CorraIntelligenceClient(new CorraIntelligenceConfig { HttpMessageHandler = _fake.Handler });

            // snippet: intelligence-ask
            // using Corra.Intelligence;
            // using Corra.Intelligence.Model;
            //
            // using var ai = new CorraIntelligenceClient();
            var answer = await ai.AskInsightsAgentAsync(new AskInsightsAgentRequest
            {
                Message = "What were total loan disbursements last month, by branch?",
                DataSourceId = "11111111-2222-3333-4444-555555555555",
            });

            Console.WriteLine(answer.Title);
            foreach (var chart in answer.Charts ?? new List<AIChartItem>())
            {
                Console.WriteLine($"{chart.Title} ({chart.ChartType})");
            }

            // The written narrative and follow-up questions come a little later.
            var narrative = await ai.WaitUntilAnswerInsightsReadyAsync(new GetAnswerInsightsRequest { MessageId = answer.MessageId });
            Console.WriteLine(narrative.Insights ?? "(no narrative for this answer)");
            // end-snippet
            Assert.Equal("Two branches drove the rise.", narrative.Insights);

            // snippet: intelligence-analysis
            var started = await ai.StartChartAnalysisAsync(new StartChartAnalysisRequest
            {
                ChartId = "ch_disbursements_by_branch",
            });
            var done = await ai.WaitUntilAnalysisRunCompleteAsync(
                new GetAnalysisRunRequest { RunId = started.RunId },
                maxWait: TimeSpan.FromMinutes(15));

            Console.WriteLine(done.Summary);
            foreach (var f in done.Findings ?? new List<Finding>())
            {
                Console.WriteLine($"- [{f.Severity}] {f.Title}: {f.Summary}");
            }
            // end-snippet
            Assert.Equal(AnalysisRunStatus.Complete, done.Status);

            var titles = new List<string>();
            // snippet: intelligence-dashboards
            await foreach (var d in ai.Paginators.ListDashboards(new ListDashboardsRequest { MaxResults = 50 }).Items)
            {
                Console.WriteLine($"{d.DashboardId} {d.Title}");
                // end-snippet
                titles.Add(d.Title);
                // snippet-resume: intelligence-dashboards
            }

            var data = await ai.GetChartDataAsync(new GetChartDataRequest
            {
                ChartId = "ch_disbursements_by_branch",
                Grain = "month",
            });
            Console.WriteLine(string.Join(", ", data.Columns));
            foreach (var row in data.Data) Console.WriteLine(string.Join(", ", row));
            // end-snippet
            Assert.Equal(new[] { "Loan book", "Branch performance" }, titles);

            // snippet: intelligence-forecasts
            var forecast = await ai.GetForecastAsync(new GetForecastRequest
            {
                DataSourceId = "11111111-2222-3333-4444-555555555555",
                MetricKey = "loan_disbursements",
                Grain = "month",
            });
            Console.WriteLine($"{forecast.MetricName}: {forecast.Status} ({forecast.QualityBand})");
            foreach (var p in forecast.Forecast)
            {
                Console.WriteLine($"{p.PeriodStart} {p.Forecast}");
            }
            // end-snippet
            Assert.Equal(2, forecast.Forecast.Count);

            // snippet: intelligence-reports
            // using System.Text.Json; // the recurrence is one of five shapes (hourly, daily, weekly, monthly, custom)
            // A scheduled analysis: Corra re-runs the analysis on a schedule and reports what changed.
            var schedule = await ai.CreateScheduledAnalysisAsync(new CreateScheduledAnalysisRequest
            {
                Name = "Month-end loan book review",
                Source = new ScheduleSource { Type = "dashboard", Id = "8a1f0c2e-0000-4000-8000-000000000010" },
                Objectives = new List<string> { "material_changes", "anomalies" },
                Schedule = new ScheduleTiming
                {
                    Recurrence = JsonSerializer.SerializeToElement(new { frequency = "monthly", day_of_month = 1, time = "07:00" }),
                    Timezone = "Africa/Lagos",
                },
            });
            Console.WriteLine($"{schedule.ScheduleId} next runs {schedule.NextRunAt:u}");

            // Run it now as well, and wait for that run to finish (completed, or no_change).
            var queued = await ai.RunScheduledAnalysisAsync(new RunScheduledAnalysisRequest { ScheduleId = schedule.ScheduleId });
            var finished = await ai.WaitUntilScheduledAnalysisRunCompleteAsync(new GetScheduledAnalysisRunRequest
            {
                ScheduleId = schedule.ScheduleId,
                RunId = queued.Run.RunId,
            });
            Console.WriteLine($"{finished.RunLabel}: {finished.Status} ({finished.Outcome})");

            await foreach (var s in ai.Paginators.ListScheduledAnalyses(new ListScheduledAnalysesRequest()).Items)
            {
                Console.WriteLine($"{s.ScheduleId} {s.Name} {s.DisplayStatus} next {s.NextRunAt:u}");
            }
            // end-snippet
            Assert.Equal("completed", finished.Status);
            Assert.True(_fake.Seen("/ai/schedules", "POST").First().Headers.ContainsKey("Idempotency-Key"));
        }

        [Fact]
        public async Task Dbaas_examples_run()
        {
            using var db = new CorraDbaasClient(new CorraDbaasConfig { HttpMessageHandler = _fake.Handler });

            // snippet: dbaas-create
            // using Corra.DBaaS;
            // using Corra.DBaaS.Model;
            //
            // using var db = new CorraDbaasClient();
            var created = await db.CreateDatabaseAsync(new CreateDatabaseRequest
            {
                ProjectId = "8a1f0c2e-0000-4000-8000-000000000001",
                EnvironmentId = "8a1f0c2e-0000-4000-8000-000000000002",
                Name = "loans-reporting",
                Engine = "postgresql",
                Version = "17",
                InstanceTypeId = "small",
            });
            // Creating a database is a long-running operation (it may first need an approval).
            if (created.Operation != null)
            {
                await db.WaitUntilOperationCompletedAsync(new GetOperationRequest { OperationId = created.Operation.Id });
            }
            var ready = await db.WaitUntilDatabaseAvailableAsync(new GetDatabaseRequest { DatabaseId = created.Resource.Id });
            Console.WriteLine($"{ready.Name} {ready.Status}");
            // end-snippet
            Assert.Equal(DatabaseStatus.Available, ready.Status);

            var listed = 0;
            // snippet: dbaas-list
            await foreach (var d in db.Paginators.ListDatabases(new ListDatabasesRequest()).Items)
            {
                Console.WriteLine($"{d.Id} {d.Name} {d.Engine.Code} {d.InstanceTypeId} {d.Status}");
                // end-snippet
                listed++;
                // snippet-resume: dbaas-list
            }
            // end-snippet
            Assert.Equal(1, listed);

            // snippet: dbaas-manage
            await foreach (var d in db.Paginators.ListDatabases(new ListDatabasesRequest { Status = new() { DatabaseStatus.Available } }).Items)
            {
                Console.WriteLine($"{d.Id} {d.Name} {d.InstanceTypeId} {d.Status}");
            }

            // Scale up. With high availability on, the change is applied with a short failover.
            var scaled = await db.ScaleDatabaseAsync(new ScaleDatabaseRequest
            {
                DatabaseId = "db_7KX2", InstanceTypeId = "medium",
            });
            await db.WaitUntilOperationCompletedAsync(new GetOperationRequest { OperationId = scaled.Operation!.Id });
            // end-snippet

            // snippet: dbaas-backups
            var backup = await db.CreateBackupAsync(new CreateBackupRequest { DatabaseId = "db_7KX2", Label = "before-month-end" });
            await db.WaitUntilBackupCompletedAsync(new GetBackupRequest { DatabaseId = "db_7KX2", BackupId = backup.Resource.Id });

            await foreach (var b in db.Paginators.ListBackups(new ListBackupsRequest { DatabaseId = "db_7KX2" }).Items)
            {
                Console.WriteLine($"{b.Id} {b.Label} {b.Type} {b.Status} {b.CompletedAt:u}");
            }

            // Restore into a new database (the original is never overwritten).
            var restored = await db.RestoreDatabaseAsync(new RestoreDatabaseRequest
            {
                DatabaseId = "db_7KX2",
                Source = new RecoverySource { Type = "backup", BackupId = backup.Resource.Id },
                Target = new RestoreRequestTarget { Mode = "new_database", Name = "loans-reporting-restore" },
            });
            Console.WriteLine($"Restoring into {restored.Resource.Id}");
            // end-snippet

            // snippet: dbaas-users
            var user = await db.CreateDatabaseUserAsync(new CreateDatabaseUserRequest
            {
                DatabaseId = "db_7KX2", Username = "reporting_ro", Privileges = "readonly",
            });
            Console.WriteLine(user.Resource.Name); // Corra generates the password and keeps it in its secret store

            await db.RotateDatabaseUserCredentialsAsync(new RotateDatabaseUserCredentialsRequest
            {
                DatabaseId = "db_7KX2", Username = "reporting_ro", GracePeriodSeconds = 3600,
            });
            // end-snippet

            // snippet: dbaas-connect
            // dotnet add package Npgsql
            var info = await db.GetDatabaseConnectionInfoAsync(new GetDatabaseConnectionInfoRequest { DatabaseId = "db_7KX2" });
            var endpoint = info.Endpoints.First(e => e.Kind == "primary");

            Console.WriteLine($"Host={endpoint.Host};Port={endpoint.Port};Database={info.DatabaseName};" +
                              $"Username={info.Credential.Username};SSL Mode={info.Tls.Mode}");
            // The password is not in the answer: a program gets it by sealed delivery
            // (DeliverDatabaseUserCredentialPasswordAsync) and keeps it in its own secret store.
            // end-snippet
            Assert.Equal(5432, endpoint.Port);
            Assert.All(_fake.Seen("/v1/databases", "POST"), r => Assert.True(r.Headers.ContainsKey("Idempotency-Key")));
        }

        [Fact]
        public async Task Dbaas_sealed_credential_delivery_example_runs()
        {
            using var db = new CorraDbaasClient(new CorraDbaasConfig { HttpMessageHandler = _fake.Handler });
            string? revealed = null;
            // snippet: dbaas-deliver-credential
            // using Corra.DBaaS;
            // using Corra.DBaaS.Model;
            //
            // using var db = new CorraDbaasClient();
            // The SDK makes a key pair for this call, sends the public key, opens the sealed answer
            // and checks its binding. The password never crosses the wire in plain text.
            var delivery = await db.DeliverDatabaseUserCredentialPasswordAsync(
                databaseId: "db_7KX2",
                username: "reporting_ro",
                purpose: "Nightly loans export job");

            if (delivery.ApprovalRequired)
            {
                // The organisation's policy asks a person to approve first: wait, then ask again.
                await db.WaitUntilApprovalDecidedAsync(new GetApprovalRequest { ApprovalId = delivery.ApprovalRequestId });
                delivery = await db.DeliverDatabaseUserCredentialPasswordAsync("db_7KX2", "reporting_ro", "Nightly loans export job");
            }

            Console.WriteLine(delivery);          // reporting_ro v2: password ****
            var password = delivery.Password!;    // a CorraSecret: ToString() is masked
            // Store it in your secret store; each credential version is delivered once.
            // end-snippet
            revealed = password.Reveal();
            Assert.Equal(_fake.Products.DatabasePassword, revealed);
            Assert.Equal("****", password.ToString());
        }

        [Fact]
        public async Task Mcp_warehouse_example_runs()
        {
            // The workload's settings as the example expects them: environment variables (here a P-256 key file).
            using var registered = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
            var keyFile = Path.Combine(TempDir, "workload-key.pem");
            File.WriteAllText(keyFile, registered.ExportPkcs8PrivateKeyPem());
            Environment.SetEnvironmentVariable("CORRA_MCP_WAREHOUSE_URL", FakeWarehouseMcp.McpUrl);
            Environment.SetEnvironmentVariable("CORRA_MCP_WAREHOUSE_CLIENT_ID", FakeWarehouseMcp.ClientId);
            Environment.SetEnvironmentVariable("CORRA_MCP_WAREHOUSE_PRIVATE_KEY_FILE", keyFile);
            var fake = new FakeWarehouseMcp(registered) { JobPolls = 1 };
            Corra.Mcp.CorraWarehouseMcpClient.Delay = (d, ct) => Task.CompletedTask;
            var output = new StringWriter();
            var stdout = Console.Out;
            Console.SetOut(output);
            try
            {
                await using var warehouse = await CorraWarehouseMcpClient.ConnectAsync(new WarehouseMcpConfig { HttpMessageHandler = fake });

                // snippet: mcp-warehouse-net
                // using Corra;
                // using Corra.Mcp;
                //
                // The workload's Audience, Client ID and private key (its Identity panel in Corra Data Warehouse) come from
                // CORRA_MCP_WAREHOUSE_URL, CORRA_MCP_WAREHOUSE_CLIENT_ID and CORRA_MCP_WAREHOUSE_PRIVATE_KEY_FILE
                // (or mcp_warehouse_* in ~/.corra/config). The SDK discovers the token endpoint, signs a
                // private_key_jwt assertion and renews the access token before it expires.
                // await using var warehouse = await CorraWarehouseMcpClient.ConnectAsync();

                var datasets = await warehouse.ListDatasetsAsync();
                foreach (var dataset in datasets.GetProperty("datasets").EnumerateArray())
                {
                    Console.WriteLine($"{dataset.GetProperty("name")} ({dataset.GetProperty("access")})");
                }

                try
                {
                    // A long query answers with a job: QueryMetricAsync waits for it.
                    var result = await warehouse.QueryMetricAsync(new QueryMetricRequest
                    {
                        MetricId = "loan_disbursements",
                        Start = new DateTime(2026, 1, 1),
                        End = new DateTime(2026, 11, 30),
                        Grain = "month",
                    });
                    foreach (var row in result.GetProperty("rows").EnumerateArray())
                    {
                        Console.WriteLine($"{row[0]}: {row[1]} {result.GetProperty("unit")}");
                    }
                }
                catch (ThrottlingException e)
                {
                    // budget_reached: the workload's calls per day are used up.
                    Console.WriteLine($"Budget reached: {e.Details?.GetProperty("budget_resets_at")}");
                }
                catch (AccessDeniedException e)
                {
                    // A policy refusal, for example metric_out_of_scope: ask for the scope in Corra Data Warehouse.
                    Console.WriteLine($"Refused: {e.ErrorCode} (call {e.RequestId})");
                }

                // To let an agent choose the tools, give it warehouse.McpClient (the official MCP C# SDK client).
                // end-snippet
            }
            finally
            {
                Console.SetOut(stdout);
            }
            var text = output.ToString();
            Assert.Contains("serving.loan_book (metric_only)", text);
            Assert.Contains("2026-11-01: 912804117.50 NGN", text);
            Assert.Single(fake.TokenRequests);
        }

        internal static string RepoRoot()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Corra.sln"))) dir = Path.GetDirectoryName(dir);
            return dir ?? throw new InvalidOperationException("repo root not found");
        }
    }
}
