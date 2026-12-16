using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Corra.DataWarehouse.Model;
using File = System.IO.File;

namespace Corra.DataWarehouse.Transfer
{
    /// <summary>Settings for <see cref="FileDropTransferUtility"/>.</summary>
    public sealed class FileDropTransferUtilityConfig
    {
        private int _concurrency = 4;

        /// <summary>Parts sent at the same time (default 4, at most 16). Each holds one part (8 MiB) in memory.</summary>
        public int ConcurrentPartUploads
        {
            get => _concurrency;
            set
            {
                if (value < 1 || value > 16) throw new ArgumentOutOfRangeException(nameof(value), "ConcurrentPartUploads must be 1 to 16.");
                _concurrency = value;
            }
        }

        /// <summary>
        /// Where resume state is kept (default <c>~/.corra/uploads</c>; <c>CORRA_UPLOAD_STATE_DIR</c> overrides).
        /// One small JSON file per unfinished upload; it holds no secret and no file content.
        /// </summary>
        public string? ResumeStateDirectory { get; set; }
    }

    /// <summary>What to upload. Give <see cref="FilePath"/>, or <see cref="InputStream"/> with <see cref="FileName"/>.</summary>
    public sealed class FileDropUploadRequest
    {
        /// <summary>The drop folder (one of the access key's folders).</summary>
        public string Folder { get; set; } = string.Empty;

        /// <summary>A CSV file on disk.</summary>
        public string? FilePath { get; set; }

        /// <summary>A seekable stream of the CSV content (instead of <see cref="FilePath"/>). The utility does not close it.</summary>
        public Stream? InputStream { get; set; }

        /// <summary>The name to keep the file under (default: the file's own name). Must end <c>.csv</c>.</summary>
        public string? FileName { get; set; }

        /// <summary>The whole file's SHA-256 (hex) if you already have it; otherwise the utility computes it.</summary>
        public string? Sha256 { get; set; }

        /// <summary>
        /// Resume this unfinished upload (its <c>upl_…</c> ID). Without it, a file uploaded from a path resumes
        /// automatically from the state the utility saved when an earlier attempt stopped.
        /// </summary>
        public string? ResumeUploadId { get; set; }

        /// <summary>Abort the upload (delete the parts sent) when it fails, instead of keeping it for a resume. Default <c>false</c>.</summary>
        public bool AbortOnFailure { get; set; }

        /// <summary>Raised after each part arrives.</summary>
        public event EventHandler<UploadProgressArgs>? UploadProgressEvent;

        internal void RaiseProgress(object sender, UploadProgressArgs args) => UploadProgressEvent?.Invoke(sender, args);
    }

    /// <summary>Progress of an upload, like <c>Amazon.S3.Transfer.UploadProgressArgs</c>.</summary>
    public sealed class UploadProgressArgs : EventArgs
    {
        /// <summary>Creates the arguments.</summary>
        public UploadProgressArgs(string uploadId, long transferredBytes, long totalBytes, int partsCompleted, int partsTotal)
        {
            UploadId = uploadId;
            TransferredBytes = transferredBytes;
            TotalBytes = totalBytes;
            PartsCompleted = partsCompleted;
            PartsTotal = partsTotal;
        }

        /// <summary>The upload's ID.</summary>
        public string UploadId { get; }

        /// <summary>Bytes stored so far (parts sent in an earlier, resumed attempt included).</summary>
        public long TransferredBytes { get; }

        /// <summary>The file's size.</summary>
        public long TotalBytes { get; }

        /// <summary>Parts stored so far.</summary>
        public int PartsCompleted { get; }

        /// <summary>Parts in all.</summary>
        public int PartsTotal { get; }

        /// <summary>0 to 100.</summary>
        public int PercentDone => TotalBytes == 0 ? 100 : (int)(TransferredBytes * 100 / TotalBytes);
    }

    /// <summary>
    /// Uploads a CSV file into a Corra Data Warehouse secure file drop the way <c>Amazon.S3.Transfer.TransferUtility</c>
    /// uploads to S3: in parts (the size the service gives, 8 MiB), several at once, each with its SHA-256; failed parts
    /// are retried by the client; an upload that stops (network loss, a crash, cancellation) resumes where it stopped
    /// the next time the same file is uploaded to the same folder, within the upload's 24 hours.
    /// </summary>
    public class FileDropTransferUtility
    {
        private readonly ICorraDataWarehouse _client;
        private readonly FileDropTransferUtilityConfig _config;

        /// <summary>Uses <paramref name="client"/> for every call.</summary>
        public FileDropTransferUtility(ICorraDataWarehouse client, FileDropTransferUtilityConfig? config = null)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _config = config ?? new FileDropTransferUtilityConfig();
        }

        /// <summary>Uploads the file at <paramref name="filePath"/> into <paramref name="folder"/>.</summary>
        public Task<CompleteUploadResponse> UploadAsync(string filePath, string folder, CancellationToken cancellationToken = default) =>
            UploadAsync(new FileDropUploadRequest { FilePath = filePath, Folder = folder }, cancellationToken);

        /// <summary>Uploads a file; returns the completed upload (<c>status</c> <c>uploaded</c>).</summary>
        /// <exception cref="CorraClientException">A local check failed (not CSV, empty, not seekable) or the network failed after every retry.</exception>
        /// <exception cref="CorraServiceException">Corra Data Warehouse refused the upload (for example <c>FolderNotPermittedException</c>).</exception>
        public async Task<CompleteUploadResponse> UploadAsync(FileDropUploadRequest request, CancellationToken cancellationToken = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (string.IsNullOrWhiteSpace(request.Folder)) throw new CorraClientException("Folder is required.");
            if ((request.FilePath == null) == (request.InputStream == null))
            {
                throw new CorraClientException("Give FilePath or InputStream (one of them).");
            }

            Stream? owned = null;
            try
            {
                Stream stream;
                if (request.FilePath != null)
                {
                    if (!File.Exists(request.FilePath)) throw new CorraClientException($"File not found: {request.FilePath}");
                    owned = new FileStream(request.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
                    stream = owned;
                }
                else
                {
                    stream = request.InputStream!;
                    if (!stream.CanSeek) throw new CorraClientException("InputStream must be seekable (parts are read by position and resent on retry).");
                }

                var fileName = request.FileName ?? (request.FilePath != null ? Path.GetFileName(request.FilePath) : null);
                if (string.IsNullOrWhiteSpace(fileName)) throw new CorraClientException("FileName is required with InputStream.");
                if (!fileName!.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
                {
                    throw new CorraClientException($"'{fileName}' is not a CSV file name: secure file drops take .csv files.");
                }
                var origin = stream.Position;
                var size = stream.Length - origin;
                if (size <= 0) throw new CorraClientException($"'{fileName}' is empty.");

                var sha256 = request.Sha256 ?? await HashAsync(stream, origin, cancellationToken).ConfigureAwait(false);
                var stateFile = StatePath(request.Folder, fileName, size, sha256);
                var state = LoadState(stateFile);

                // Resume: an earlier attempt's upload, if Corra still has it open.
                CreateUploadResponse? upload = null;
                var resumeId = request.ResumeUploadId ?? (state != null && state.Sha256 == sha256 && state.Size == size ? state.UploadId : null);
                var done = new ConcurrentDictionary<int, bool>();
                if (resumeId != null)
                {
                    var existing = await TryGetAsync(resumeId, cancellationToken).ConfigureAwait(false);
                    if (existing != null && existing.Status == UploadStatus.Uploaded)
                    {
                        DeleteState(stateFile);
                        return ToComplete(existing);
                    }
                    if (existing != null && existing.Status == UploadStatus.Uploading && existing.SizeBytes == size &&
                        (existing.FileSha256 == null || string.Equals(existing.FileSha256, sha256, StringComparison.OrdinalIgnoreCase)))
                    {
                        upload = ToCreate(existing);
                        if (state != null && state.UploadId == resumeId)
                        {
                            foreach (var p in state.Parts) done[p] = true;
                        }
                    }
                }

                if (upload == null)
                {
                    upload = await _client.CreateUploadAsync(new CreateUploadRequest
                    {
                        Folder = request.Folder,
                        FileName = fileName,
                        SizeBytes = size,
                        Sha256 = sha256,
                        ContentType = "text/csv",
                    }, cancellationToken).ConfigureAwait(false);
                    state = new UploadState { UploadId = upload.UploadId, Sha256 = sha256, Size = size, Folder = request.Folder, FileName = fileName };
                    done.Clear();
                }
                state ??= new UploadState { UploadId = upload.UploadId, Sha256 = sha256, Size = size, Folder = request.Folder, FileName = fileName };
                state.UploadId = upload.UploadId;
                if (request.FilePath != null) SaveState(stateFile, state, done.Keys);

                var partSize = upload.PartSizeBytes > 0 ? upload.PartSizeBytes : 8L * 1024 * 1024;
                var partsTotal = (int)((size + partSize - 1) / partSize);
                long transferred = done.Keys.Sum(p => PartLength(p, partSize, size));

                try
                {
                    await UploadPartsAsync(request, stream, origin, size, partSize, partsTotal, upload.UploadId, done, stateFile,
                        state, () => Interlocked.Read(ref transferred), b => Interlocked.Add(ref transferred, b), cancellationToken).ConfigureAwait(false);

                    var completed = await _client.CompleteUploadAsync(new CompleteUploadRequest { UploadId = upload.UploadId }, cancellationToken).ConfigureAwait(false);
                    DeleteState(stateFile);
                    return completed;
                }
                catch (Exception) when (request.AbortOnFailure)
                {
                    try
                    {
                        await _client.AbortUploadAsync(new AbortUploadRequest { UploadId = upload.UploadId }, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (CorraException)
                    {
                        // The upload expires on its own within 24 hours.
                    }
                    DeleteState(stateFile);
                    throw;
                }
            }
            finally
            {
                owned?.Dispose();
            }
        }

        private async Task UploadPartsAsync(FileDropUploadRequest request, Stream stream, long origin, long size, long partSize, int partsTotal,
            string uploadId, ConcurrentDictionary<int, bool> done, string stateFile, UploadState state,
            Func<long> transferred, Func<long, long> addTransferred, CancellationToken cancellationToken)
        {
            var pending = new ConcurrentQueue<int>(Enumerable.Range(1, partsTotal).Where(p => !done.ContainsKey(p)));
            var readGate = new SemaphoreSlim(1, 1);
            var stateGate = new object();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            async Task Worker()
            {
                var buffer = ArrayPool<byte>.Shared.Rent((int)partSize);
                try
                {
                    while (pending.TryDequeue(out var part))
                    {
                        cts.Token.ThrowIfCancellationRequested();
                        var length = (int)PartLength(part, partSize, size);
                        // One reader at a time: the stream may be the caller's.
                        await readGate.WaitAsync(cts.Token).ConfigureAwait(false);
                        try
                        {
                            stream.Position = origin + (part - 1) * partSize;
                            await ReadExactlyAsync(stream, buffer, length, cts.Token).ConfigureAwait(false);
                        }
                        finally
                        {
                            readGate.Release();
                        }

                        string partHash;
                        using (var sha = SHA256.Create()) partHash = Hex(sha.ComputeHash(buffer, 0, length));
                        using var body = new MemoryStream(buffer, 0, length, writable: false);
                        await _client.UploadPartAsync(new UploadPartRequest
                        {
                            UploadId = uploadId,
                            PartNumber = part,
                            ContentSha256 = partHash,
                            Body = body,
                        }, cts.Token).ConfigureAwait(false);

                        done[part] = true;
                        var now = addTransferred(length);
                        if (request.FilePath != null)
                        {
                            lock (stateGate) SaveState(stateFile, state, done.Keys);
                        }
                        request.RaiseProgress(this, new UploadProgressArgs(uploadId, now, size, done.Count, partsTotal));
                    }
                }
                catch
                {
                    cts.Cancel(); // stop the other workers; what was sent is kept for a resume
                    throw;
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }

            var workers = Enumerable.Range(0, Math.Min(_config.ConcurrentPartUploads, Math.Max(1, pending.Count))).Select(_ => Task.Run(Worker)).ToArray();
            try
            {
                await Task.WhenAll(workers).ConfigureAwait(false);
            }
            catch
            {
                // Surface the first real failure rather than the cancellations it caused.
                var real = workers.Where(w => w.IsFaulted).SelectMany(w => w.Exception!.InnerExceptions)
                    .FirstOrDefault(e => !(e is OperationCanceledException));
                if (real != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(real).Throw();
                throw;
            }
        }

        private async Task<GetUploadResponse?> TryGetAsync(string uploadId, CancellationToken ct)
        {
            try
            {
                return await _client.GetUploadAsync(new GetUploadRequest { UploadId = uploadId }, ct).ConfigureAwait(false);
            }
            catch (ResourceNotFoundException)
            {
                return null;
            }
        }

        private static long PartLength(int part, long partSize, long size) => Math.Min(partSize, size - (part - 1) * partSize);

        private static async Task ReadExactlyAsync(Stream stream, byte[] buffer, int count, CancellationToken ct)
        {
            var read = 0;
            while (read < count)
            {
                var n = await stream.ReadAsync(buffer, read, count - read, ct).ConfigureAwait(false);
                if (n == 0) throw new CorraClientException("The file got shorter while it was being uploaded.");
                read += n;
            }
        }

        private static async Task<string> HashAsync(Stream stream, long origin, CancellationToken ct)
        {
            stream.Position = origin;
            using var sha = SHA256.Create();
            var buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
            try
            {
                int n;
                while ((n = await stream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
                {
                    sha.TransformBlock(buffer, 0, n, null, 0);
                }
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                return Hex(sha.Hash!);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
                stream.Position = origin;
            }
        }

        internal static string Hex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (var b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        private static CompleteUploadResponse ToComplete(GetUploadResponse u) =>
            JsonSerializer.Deserialize<CompleteUploadResponse>(JsonSerializer.SerializeToUtf8Bytes(u, Internal.CorraJson.Options), Internal.CorraJson.Options)!;

        private static CreateUploadResponse ToCreate(GetUploadResponse u) =>
            JsonSerializer.Deserialize<CreateUploadResponse>(JsonSerializer.SerializeToUtf8Bytes(u, Internal.CorraJson.Options), Internal.CorraJson.Options)!;

        // ---- resume state ----------------------------------------------------------------------

        internal sealed class UploadState
        {
            [JsonPropertyName("upload_id")] public string UploadId { get; set; } = string.Empty;
            [JsonPropertyName("folder")] public string Folder { get; set; } = string.Empty;
            [JsonPropertyName("file_name")] public string FileName { get; set; } = string.Empty;
            [JsonPropertyName("size")] public long Size { get; set; }
            [JsonPropertyName("sha256")] public string Sha256 { get; set; } = string.Empty;
            [JsonPropertyName("parts")] public List<int> Parts { get; set; } = new List<int>();
        }

        internal string StateDirectory =>
            _config.ResumeStateDirectory
            ?? Environment.GetEnvironmentVariable("CORRA_UPLOAD_STATE_DIR")
            ?? Path.Combine(CorraProfileStore.HomeDirectory, ".corra", "uploads");

        internal string StatePath(string folder, string fileName, long size, string sha256)
        {
            using var sha = SHA256.Create();
            var key = Hex(sha.ComputeHash(Encoding.UTF8.GetBytes($"{folder}\n{fileName}\n{size}\n{sha256.ToLowerInvariant()}"))).Substring(0, 32);
            return Path.Combine(StateDirectory, key + ".json");
        }

        private static UploadState? LoadState(string path)
        {
            try
            {
                return File.Exists(path) ? JsonSerializer.Deserialize<UploadState>(File.ReadAllBytes(path)) : null;
            }
            catch (Exception e) when (e is IOException || e is JsonException || e is UnauthorizedAccessException)
            {
                return null; // unreadable state: start a new upload
            }
        }

        private static void SaveState(string path, UploadState state, IEnumerable<int> parts)
        {
            try
            {
                state.Parts = parts.OrderBy(p => p).ToList();
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var tmp = path + ".tmp";
                File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(state));
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // Resume is best effort; the upload itself goes on.
            }
        }

        private static void DeleteState(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (IOException)
            {
            }
        }
    }
}
