using System;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using Corra.DataWarehouse;
using Corra.DBaaS;
using Corra.DBaaS.Model;
using Xunit;
using Environment = System.Environment;

namespace Corra.Tests
{
    public class SettingsTests : SdkTestBase
    {
        private void ConfigFile(string text)
        {
            var file = Path.Combine(TempDir, "config");
            File.WriteAllText(file, text);
            Environment.SetEnvironmentVariable("CORRA_CONFIG_FILE", file);
        }

        [Fact]
        public void Settings_come_from_code_then_environment_then_product_section_then_profile()
        {
            ConfigFile("[default]\nregion = ng\nmax_attempts = 3\nread_timeout = 45\ndatawarehouse =\n    max_attempts = 8\n    read_timeout = 120\n    endpoint_url = https://dw.private.example\naccount =\n    endpoint_url = https://id.private.example/oauth2/token\n");
            var dw = new CorraDataWarehouseConfig();
            var db = new CorraDbaasConfig();
            Assert.Equal(8, dw.MaxAttempts);
            Assert.Equal(7, dw.MaxErrorRetry);
            Assert.Equal(TimeSpan.FromSeconds(120), dw.Timeout);
            Assert.Equal(3, db.MaxAttempts);
            Assert.Equal(TimeSpan.FromSeconds(45), db.Timeout);
            Assert.Equal("https://dw.private.example/", dw.DetermineServiceURL().ToString());
            Assert.Equal("https://ng-dbaas-api.corra.timefiber.co/", db.DetermineServiceURL().ToString());
            Assert.Equal("https://id.private.example/oauth2/token", db.DetermineTokenEndpoint().ToString());

            Environment.SetEnvironmentVariable("CORRA_MAX_ATTEMPTS", "2");
            Environment.SetEnvironmentVariable("CORRA_ENDPOINT_URL_ACCOUNT", "https://id.env.example/oauth2/token");
            Assert.Equal(2, dw.MaxAttempts);
            Assert.Equal("https://id.env.example/oauth2/token", dw.DetermineTokenEndpoint().ToString());

            dw.MaxAttempts = 6;
            Assert.Equal(6, dw.MaxAttempts);
            Assert.Equal(TimeSpan.FromSeconds(60), new CorraDataWarehouseConfig { Profile = "nobody" }.Timeout);
        }

        [Fact]
        public void Bad_values_are_named()
        {
            Environment.SetEnvironmentVariable("CORRA_RETRY_MODE", "sometimes");
            var e = Assert.Throws<CorraClientException>(() => new CorraDataWarehouseConfig().RetryMode);
            Assert.Contains("retry_mode", e.Message);
            Environment.SetEnvironmentVariable("CORRA_RETRY_MODE", "none");
            Assert.Equal(RequestRetryMode.None, new CorraDataWarehouseConfig().RetryMode);
        }

        [Fact]
        public async Task Planned_operations_are_enabled_by_environment_and_the_organisation_header_is_filled()
        {
            Environment.SetEnvironmentVariable("CORRA_ENABLE_PLANNED_OPERATIONS", "true");
            Environment.SetEnvironmentVariable("CORRA_ORGANISATION_ID", "0b8c6f4e-1111-4222-8333-944455556666");
            var fake = new FakeCorra { Intercept = r => r.Path.Contains("/v1/me/permissions") ? MockHttpHandler.Json(200, new { permissions = new string[0] }) : null };
            using var db = new CorraDbaasClient(Creds, Config<CorraDbaasConfig>(fake));
            await db.GetMyPermissionsAsync();
            Assert.Equal("0b8c6f4e-1111-4222-8333-944455556666", fake.Seen("/v1/me/permissions").Single().Headers["Corra-Organisation"]);
            await db.GetMyPermissionsAsync(new GetMyPermissionsRequest { Organisation = "other" });
            Assert.Equal("other", fake.Seen("/v1/me/permissions").Last().Headers["Corra-Organisation"]);
        }

        [Fact]
        public void HTTPS_PROXY_and_NO_PROXY_are_honoured()
        {
            Assert.Null(EnvironmentProxy.FromEnvironment());
            Environment.SetEnvironmentVariable("HTTPS_PROXY", "proxy.example.internal:3128");
            Environment.SetEnvironmentVariable("NO_PROXY", "localhost, .internal.example,10.0.0.5:443");
            var p = EnvironmentProxy.FromEnvironment()!;
            Assert.Equal(new Uri("http://proxy.example.internal:3128/"), p.GetProxy(new Uri("https://ng-id.corra.timefiber.co/")));
            Assert.True(p.IsBypassed(new Uri("https://localhost/")));
            Assert.True(p.IsBypassed(new Uri("https://db.internal.example/")));
            Assert.True(p.IsBypassed(new Uri("https://10.0.0.5/")));
            Assert.False(p.IsBypassed(new Uri("https://ng-console.corra.timefiber.co/")));
        }

        [Fact]
        public void A_CA_bundle_adds_trust_but_never_skips_checks()
        {
            using var rootKey = RSA.Create(2048);
            var rootReq = new CertificateRequest("CN=Example Bank Inspection CA", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            rootReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            // Public-only certificates (no keychain on macOS): signed with X509SignatureGenerator.
            var rootSigner = X509SignatureGenerator.CreateForRSA(rootKey, RSASignaturePadding.Pkcs1);
            rootReq.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(rootReq.PublicKey, false));
            using var root = rootReq.Create(rootReq.SubjectName, rootSigner, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1), new byte[] { 9, 9, 9, 1 });
            using var leafKey = RSA.Create(2048);
            var leafReq = new CertificateRequest("CN=ng-console.corra.timefiber.co", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            leafReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
            leafReq.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(root, true, false));
            leafReq.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
            using var leaf = leafReq.Create(root.SubjectName, rootSigner, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(30), new byte[] { 1, 2, 3, 4 });
            using var strangerKey = RSA.Create(2048);
            var strangerReq = new CertificateRequest("CN=ng-console.corra.timefiber.co", strangerKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var stranger = strangerReq.Create(strangerReq.SubjectName, X509SignatureGenerator.CreateForRSA(strangerKey, RSASignaturePadding.Pkcs1),
                DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(30), new byte[] { 5, 6, 7, 8 });

            var bundle = Path.Combine(TempDir, "ca.pem");
            File.WriteAllText(bundle, "-----BEGIN CERTIFICATE-----\n" + Convert.ToBase64String(root.RawData, Base64FormattingOptions.InsertLineBreaks) + "\n-----END CERTIFICATE-----\n");
            var trust = new CaBundleTrust(bundle);

            Assert.True(trust.Validate(leaf, SslPolicyErrors.None));
            Assert.True(trust.Validate(leaf, SslPolicyErrors.RemoteCertificateChainErrors));
            Assert.False(trust.Validate(stranger, SslPolicyErrors.RemoteCertificateChainErrors));
            Assert.False(trust.Validate(leaf, SslPolicyErrors.RemoteCertificateNameMismatch));
            Assert.False(trust.Validate(leaf, SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors));

            File.WriteAllText(bundle, "not a certificate");
            Assert.Throws<CorraClientException>(() => new CaBundleTrust(bundle));
        }
    }
}
