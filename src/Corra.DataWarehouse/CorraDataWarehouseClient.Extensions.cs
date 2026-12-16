using System.Threading;
using System.Threading.Tasks;
using Corra.DataWarehouse.Model;
using Corra.DataWarehouse.Transfer;

namespace Corra.DataWarehouse
{
    public partial interface ICorraDataWarehouse
    {
        /// <summary>
        /// Uploads a CSV file into a secure file drop folder: multipart (8 MiB parts), parallel, SHA-256 per part,
        /// resumable. Same as <see cref="FileDropTransferUtility.UploadAsync(FileDropUploadRequest, CancellationToken)"/>.
        /// </summary>
        /// <param name="request">The folder and the file.</param>
        /// <param name="cancellationToken">Cancels the upload (what was sent is kept for a resume).</param>
        /// <returns>The completed upload.</returns>
        Task<CompleteUploadResponse> UploadFileAsync(FileDropUploadRequest request, CancellationToken cancellationToken = default);
    }

    public partial class CorraDataWarehouseClient
    {
        /// <inheritdoc />
        public virtual Task<CompleteUploadResponse> UploadFileAsync(FileDropUploadRequest request, CancellationToken cancellationToken = default) =>
            new FileDropTransferUtility(this).UploadAsync(request, cancellationToken);
    }
}
