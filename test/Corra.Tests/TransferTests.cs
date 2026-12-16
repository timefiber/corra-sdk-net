using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Corra.DataWarehouse;
using Corra.DataWarehouse.Model;
using File = System.IO.File;
using Corra.DataWarehouse.Transfer;
using Corra.Extensions.NETCore.Setup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Environment = System.Environment;

namespace Corra.Tests
{
    public class TransferTests : SdkTestBase
    {
        private string WriteCsv(string name, int bytes)
        {
            var path = Path.Combine(TempDir, name);
            var sb = new StringBuilder("account_id,branch,amount\n");
            var i = 0;
            while (sb.Length < bytes) sb.Append($"{i++},LAG{i % 17:D3},{i * 13 % 99991}.{i % 100:D2}\n");
            File.WriteAllText(path, sb.ToString(0, bytes));
            return path;
        }

        private FileDropTransferUtility Utility(CorraDataWarehouseClient dw) =>
            new(dw, new FileDropTransferUtilityConfig { ConcurrentPartUploads = 3, ResumeStateDirectory = Path.Combine(TempDir, "state") });

        [Fact]
        public async Task Multipart_upload_sends_every_part_with_its_sha256_in_parallel_and_completes()
        {
            var fake = new FakeCorra { PartSize = 1024 * 1024 }; // 1 MiB parts keep the test fast
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            var path = WriteCsv("loans-2026-12-16.csv", 3 * 1024 * 1024 + 123);
            var progress = new ConcurrentBag<UploadProgressArgs>();
            var req = new FileDropUploadRequest { Folder = "loans-daily", FilePath = path };
            req.UploadProgressEvent += (_, a) => progress.Add(a);

            var done = await Utility(dw).UploadAsync(req);

            Assert.Equal(UploadStatus.Uploaded, done.Status);
            Assert.Equal("loans-2026-12-16.csv", done.FileName);
            var rec = fake.Uploads[done.UploadId];
            Assert.Equal(4, rec.Parts.Count);
            Assert.Equal(File.ReadAllBytes(path), Enumerable.Range(1, 4).SelectMany(p => rec.Parts[p]).ToArray());
            Assert.Equal(FakeCorra.Hex(SHA256.HashData(File.ReadAllBytes(path))), rec.Sha256);
            var create = fake.Creates().Single();
            Assert.Contains("\"size_bytes\":3145851", create.BodyText);
            Assert.All(fake.Seen("/parts/", "PUT"), p =>
            {
                Assert.Equal(FakeCorra.Hex(SHA256.HashData(p.Body)), p.Headers["x-corra-content-sha256"]);
                Assert.Equal("application/octet-stream", p.Headers["Content-Type"]);
            });
            Assert.Equal(4, progress.Count);
            Assert.Contains(progress, a => a.PercentDone == 100 && a.PartsCompleted == 4);
            Assert.Empty(Directory.EnumerateFiles(Path.Combine(TempDir, "state")));
        }

        [Fact]
        public async Task A_failed_part_is_retried_by_the_client()
        {
            var fake = new FakeCorra { PartSize = 1024 * 1024 };
            var failed = 0;
            fake.Intercept = r => r.Path.EndsWith("/parts/2") && System.Threading.Interlocked.Increment(ref failed) <= 2
                ? MockHttpHandler.Error(503, "DOWNSTREAM_UNAVAILABLE") : null;
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            var done = await Utility(dw).UploadAsync(WriteCsv("a.csv", 2 * 1024 * 1024 + 5), "loans-daily");
            Assert.Equal(UploadStatus.Uploaded, done.Status);
            // The same bytes were sent three times (the body stream is rewound on each retry).
            var sends = fake.Seen("/parts/2", "PUT").ToList();
            Assert.Equal(3, sends.Count);
            Assert.All(sends, s => Assert.Equal(sends[0].Body, s.Body));
        }

        [Fact]
        public async Task An_interrupted_upload_resumes_with_only_the_missing_parts()
        {
            var fake = new FakeCorra { PartSize = 1024 * 1024 };
            var path = WriteCsv("big.csv", 5 * 1024 * 1024 + 7);
            var down = true;
            fake.Intercept = r => down && r.Path.EndsWith("/parts/4") ? MockHttpHandler.Error(503, "DOWNSTREAM_UNAVAILABLE") : null;
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            var utility = new FileDropTransferUtility(dw, new FileDropTransferUtilityConfig { ConcurrentPartUploads = 1, ResumeStateDirectory = Path.Combine(TempDir, "state") });

            await Assert.ThrowsAsync<DownstreamUnavailableException>(() => utility.UploadAsync(path, "loans-daily"));
            var upload = fake.Uploads.Values.Single();
            Assert.Equal("uploading", upload.Status);
            Assert.Equal(new[] { 1, 2, 3 }, upload.Parts.Keys.OrderBy(k => k));
            var stateFile = Directory.EnumerateFiles(Path.Combine(TempDir, "state")).Single();
            Assert.DoesNotContain(FakeCorra.Secret, File.ReadAllText(stateFile));

            down = false;
            var before = fake.Seen("/parts/", "PUT").Count();
            var done = await utility.UploadAsync(path, "loans-daily");
            Assert.Equal(upload.Id, done.UploadId);                                  // same upload, not a new one
            Assert.Single(fake.Creates());
            var resent = fake.Seen("/parts/", "PUT").Skip(before).Select(r => r.Path.Split('/').Last()).OrderBy(x => x).ToList();
            Assert.Equal(new[] { "4", "5", "6" }, resent);                           // parts 1–3 were not sent again
            Assert.Equal(UploadStatus.Uploaded, done.Status);
            Assert.False(File.Exists(stateFile));
        }

        [Fact]
        public async Task Resume_starts_over_when_the_old_upload_expired_and_returns_at_once_when_it_completed()
        {
            var fake = new FakeCorra { PartSize = 1024 * 1024 };
            var path = WriteCsv("c.csv", 1024 * 1024 + 1);
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            var utility = Utility(dw);

            var first = await utility.UploadAsync(new FileDropUploadRequest { Folder = "loans-daily", FilePath = path });
            var again = await utility.UploadAsync(new FileDropUploadRequest { Folder = "loans-daily", FilePath = path, ResumeUploadId = first.UploadId });
            Assert.Equal(first.UploadId, again.UploadId);
            Assert.Single(fake.Creates());

            fake.Uploads[first.UploadId].Status = "expired";
            var fresh = await utility.UploadAsync(new FileDropUploadRequest { Folder = "loans-daily", FilePath = path, ResumeUploadId = first.UploadId });
            Assert.NotEqual(first.UploadId, fresh.UploadId);
        }

        [Fact]
        public async Task Abort_on_failure_deletes_the_parts()
        {
            var fake = new FakeCorra { PartSize = 1024 * 1024 };
            fake.Intercept = r => r.Path.EndsWith("/parts/2") ? MockHttpHandler.Error(422, "VALIDATION_FAILED", "bad part") : null;
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            var e = await Assert.ThrowsAsync<ValidationFailedException>(() => Utility(dw).UploadAsync(new FileDropUploadRequest
            {
                Folder = "loans-daily", FilePath = WriteCsv("d.csv", 2 * 1024 * 1024), AbortOnFailure = true,
            }));
            Assert.IsAssignableFrom<ValidationException>(e); // per-code class under its category (error-names.json)
            Assert.Equal("aborted", fake.Uploads.Values.Single().Status);
            Assert.Single(fake.Seen("/abort", "POST"));
        }

        [Fact]
        public async Task Local_checks_fail_before_any_call()
        {
            var fake = new FakeCorra();
            using var dw = new CorraDataWarehouseClient(Creds, Config<CorraDataWarehouseConfig>(fake));
            var notCsv = Path.Combine(TempDir, "report.xlsx");
            File.WriteAllText(notCsv, "x");
            var e = await Assert.ThrowsAsync<CorraClientException>(() => dw.UploadFileAsync(new FileDropUploadRequest { Folder = "loans-daily", FilePath = notCsv }));
            Assert.Contains("not a CSV", e.Message);
            var empty = Path.Combine(TempDir, "empty.csv");
            File.WriteAllText(empty, "");
            await Assert.ThrowsAsync<CorraClientException>(() => dw.UploadFileAsync(new FileDropUploadRequest { Folder = "loans-daily", FilePath = empty }));
            Assert.Empty(fake.Handler.Requests);
        }
    }

    public class ExtensionsTests : SdkTestBase
    {
        [Fact]
        public void Options_come_from_configuration()
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Corra:Region"] = "ng",
                ["Corra:Profile"] = "uploads",
                ["Corra:MaxErrorRetry"] = "2",
                ["Corra:Timeout"] = "00:00:30",
                ["Corra:ServiceURL"] = "https://dw.example.test/api/public",
            }).Build();
            var o = config.GetCorraOptions();
            Assert.Equal(CorraRegion.NG, o.Region);
            Assert.Equal("uploads", o.Profile);
            Assert.Equal(2, o.DefaultClientConfig.MaxErrorRetry);
            Assert.Equal(TimeSpan.FromSeconds(30), o.DefaultClientConfig.Timeout);
        }

        [Fact]
        public void Half_a_key_in_configuration_is_refused()
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Corra:AccessKeyId"] = FakeCorra.KeyId }).Build();
            var e = Assert.Throws<CorraClientException>(() => config.GetCorraOptions());
            Assert.Contains("SecretAccessKey", e.Message);
        }

        [Fact]
        public async Task Dependency_injection_creates_a_working_singleton_client()
        {
            var fake = new FakeCorra();
            var file = Path.Combine(TempDir, "credentials");
            File.WriteAllText(file, $"[uploads]\ncorra_access_key_id = {FakeCorra.KeyId}\ncorra_secret_access_key = {FakeCorra.Secret}\n");
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Corra:Region"] = "ng",
                ["Corra:Profile"] = "uploads",
                ["Corra:ProfilesLocation"] = file,
            }).Build();
            var options = config.GetCorraOptions();
            var services = new ServiceCollection();
            services.AddDefaultCorraOptions(options);
            services.AddCorraService<ICorraDataWarehouse>();
            using var sp = services.BuildServiceProvider();
            var dw = sp.GetRequiredService<ICorraDataWarehouse>();
            Assert.Same(dw, sp.GetRequiredService<ICorraDataWarehouse>());
            var client = Assert.IsType<CorraDataWarehouseClient>(dw);
            Assert.Equal("ng", client.Config.Region);
            // The same options, with the test's HTTP handler, reach the service with the profile's key.
            using var direct = new CorraDataWarehouseClient(options.ResolveCredentials(), new CorraDataWarehouseConfig { Region = "ng", HttpMessageHandler = fake.Handler });
            var id = await direct.GetCallerIdentityAsync();
            Assert.Equal(FakeCorra.KeyId, id.AccessKeyId);
        }
    }
}
