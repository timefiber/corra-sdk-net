using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Corra.DBaaS.Model;
using Corra.Internal;

namespace Corra.DBaaS
{
    /// <summary>
    /// The result of <see cref="ICorraDbaas.DeliverDatabaseUserCredentialPasswordAsync(DeliverDatabaseUserCredentialRequest, CancellationToken)"/>:
    /// the password (opened on this machine), or, when an approval policy applies, the approval request to wait for.
    /// </summary>
    public sealed class DatabaseUserCredentialDelivery
    {
        /// <summary>The database user.</summary>
        public string? Username { get; set; }

        /// <summary>The password, opened from the sealed JWE; <c>null</c> when <see cref="ApprovalRequired"/>. Its ToString is masked.</summary>
        public CorraSecret? Password { get; set; }

        /// <summary><c>true</c> when Corra answered 202: an approval is needed first. Wait for it
        /// (<c>WaitUntilApprovalDecidedAsync</c> with <see cref="ApprovalRequestId"/>), then call again with a new key.</summary>
        public bool ApprovalRequired { get; set; }

        /// <summary>The approval request's id when <see cref="ApprovalRequired"/>.</summary>
        public string? ApprovalRequestId { get; set; }

        /// <summary>The 202 answer when <see cref="ApprovalRequired"/> (status, resource, approval request).</summary>
        public AcceptedResponse? Accepted { get; set; }

        /// <summary>The credential version delivered (a rotation makes a new one).</summary>
        public long? CredentialVersion { get; set; }

        /// <summary>End of the rotation grace period for the previous password, when one is running.</summary>
        public DateTimeOffset? PreviousValidUntil { get; set; }

        /// <summary>When Corra delivered it.</summary>
        public DateTimeOffset? DeliveredAt { get; set; }

        /// <summary>The audit event that records the delivery.</summary>
        public string? AuditEventId { get; set; }

        /// <summary>The binding Corra sealed into the JWE (<c>reveal:&lt;credential path&gt;@v&lt;version&gt;</c>), checked.</summary>
        public string? CorraBind { get; set; }

        /// <summary>The answer's request id, status and headers.</summary>
        public ResponseMetadata ResponseMetadata { get; set; } = new ResponseMetadata();

        /// <inheritdoc />
        public override string ToString() => ApprovalRequired
            ? $"approval required ({ApprovalRequestId})"
            : $"{Username} v{CredentialVersion}: password ****";
    }

    public partial interface ICorraDbaas
    {
        /// <summary>
        /// Gets a database user's current password, sealed to a key pair made for this call
        /// (DeliverDatabaseUserCredential): sends a fresh P-256 public key, opens the JWE that comes back
        /// (<c>ECDH-ES+A256KW</c>, <c>A256GCM</c>), checks its <c>corra_bind</c>, and discards the private key.
        /// No plaintext crosses the wire. Store the password in your own secret store; never log it.
        /// </summary>
        /// <remarks>
        /// <para>Each credential version is delivered once: a second delivery throws <c>SecretAlreadyRetrievedException</c>
        /// (410); rotate the credential to deliver a new version.</para>
        /// <para>When the organisation's approval policy applies, Corra answers 202: the result has
        /// <see cref="DatabaseUserCredentialDelivery.ApprovalRequired"/> and the approval id, and no password.</para>
        /// <para>.NET 8 and later (the net8.0 build): on .NET Standard 2.0 this throws <see cref="PlatformNotSupportedException"/>.</para>
        /// </remarks>
        /// <param name="request">The database, the user and the purpose (recorded in the audit event). <c>RecipientKey</c> is set by the SDK.</param>
        /// <param name="cancellationToken">Cancels the call.</param>
        /// <returns>The password, or the approval to wait for.</returns>
        /// <exception cref="CorraSealedSecretException">The answer could not be opened with this call's key, or its binding did not match.</exception>
        Task<DatabaseUserCredentialDelivery> DeliverDatabaseUserCredentialPasswordAsync(DeliverDatabaseUserCredentialRequest request,
            CancellationToken cancellationToken = default);

        /// <summary>Gets a database user's current password by sealed delivery (see the request overload).</summary>
        /// <param name="databaseId">The database.</param>
        /// <param name="username">The database user.</param>
        /// <param name="purpose">Why (5–200 characters; recorded in the audit event).</param>
        /// <param name="cancellationToken">Cancels the call.</param>
        /// <returns>The password, or the approval to wait for.</returns>
        Task<DatabaseUserCredentialDelivery> DeliverDatabaseUserCredentialPasswordAsync(string databaseId, string username, string purpose,
            CancellationToken cancellationToken = default);
    }

    public partial class CorraDbaasClient
    {
        /// <inheritdoc />
        public virtual Task<DatabaseUserCredentialDelivery> DeliverDatabaseUserCredentialPasswordAsync(string databaseId, string username, string purpose,
            CancellationToken cancellationToken = default) =>
            DeliverDatabaseUserCredentialPasswordAsync(new DeliverDatabaseUserCredentialRequest
            {
                DatabaseId = databaseId, Username = username, Purpose = purpose,
            }, cancellationToken);

        /// <inheritdoc />
        public virtual async Task<DatabaseUserCredentialDelivery> DeliverDatabaseUserCredentialPasswordAsync(DeliverDatabaseUserCredentialRequest request,
            CancellationToken cancellationToken = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            using var recipient = new SealedRecipient(); // a fresh key pair per call; disposed (private key gone) on return
            var (x, y) = recipient.PublicCoordinates();
            request.RecipientKey = new JsonWebKeyP256
            {
                Kty = "EC", Crv = "P-256", X = x, Y = y, Kid = recipient.Kid, Use = "enc", Alg = SealedRecipient.Alg,
            };
            var answer = await DeliverDatabaseUserCredentialAsync(request, cancellationToken).ConfigureAwait(false);
            var result = new DatabaseUserCredentialDelivery { ResponseMetadata = answer.ResponseMetadata };
            if (answer.Accepted != null || (int)answer.HttpStatusCode == 202)
            {
                result.ApprovalRequired = true;
                result.Accepted = answer.Accepted;
                result.ApprovalRequestId = answer.Accepted?.ApprovalRequest?.Id;
                result.Username = request.Username;
                return result;
            }

            var plaintext = recipient.Open(answer.Sealed, out var header);
            try
            {
                var bind = SealedRecipient.Str(header, "corra_bind");
                if (string.IsNullOrEmpty(answer.CorraBind) || !string.Equals(bind, answer.CorraBind, StringComparison.Ordinal))
                {
                    throw new CorraSealedSecretException(
                        "The sealed password's corra_bind does not match the answer's: it is not the credential that was asked for. " +
                        $"Not used (request id {answer.ResponseMetadata.RequestId ?? "none"}).");
                }
                result.Password = new CorraSecret(Encoding.UTF8.GetString(plaintext));
            }
            finally
            {
                Array.Clear(plaintext, 0, plaintext.Length);
            }
            result.Username = answer.Username;
            result.CorraBind = answer.CorraBind;
            result.CredentialVersion = answer.CredentialVersion;
            result.PreviousValidUntil = answer.PreviousValidUntil;
            result.DeliveredAt = answer.DeliveredAt;
            result.AuditEventId = answer.AuditEventId;
            return result;
        }
    }
}
