using System.Security.Cryptography;

namespace SchAi.Data.Storage;

/// <summary>Hashes and copies the same locked stream. No hash-then-reopen race.</summary>
public sealed class SourceSnapshot : IAsyncDisposable
{
    public string Path { get; }
    public string Sha256 { get; }
    public long Size { get; }
    private SourceSnapshot(string path, string hash, long size) { Path = path; Sha256 = hash; Size = size; }

    public static async Task<SourceSnapshot> CreateAsync(string source, string stagingRoot, CancellationToken token)
    {
        Directory.CreateDirectory(stagingRoot);
        var target = System.IO.Path.Combine(stagingRoot, Guid.NewGuid().ToString("N") + ".snapshot");
        try
        {
            await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long size = 0;
            int count;
            while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                hash.AppendData(buffer, 0, count);
                await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                size += count;
            }
            await output.FlushAsync(token).ConfigureAwait(false);
            return new SourceSnapshot(target, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(), size);
        }
        catch { if (File.Exists(target)) File.Delete(target); throw; }
    }

    public ValueTask DisposeAsync() { if (File.Exists(Path)) File.Delete(Path); return ValueTask.CompletedTask; }
}
