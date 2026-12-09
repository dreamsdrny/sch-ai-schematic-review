using System.Security.Cryptography;
using System.Text;

namespace SchAi.Data.Storage;

/// <summary>File-share locking is cross-process and released automatically on process exit.</summary>
public sealed class InterprocessFileLock : IDisposable
{
    private readonly FileStream _stream;
    private InterprocessFileLock(FileStream stream) => _stream = stream;
    public static InterprocessFileLock Acquire(string path, CancellationToken token = default)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SCH-AI", "locks");
        Directory.CreateDirectory(root);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return new(new FileStream(Path.Combine(root, key + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)); }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                if (token.WaitHandle.WaitOne(25)) token.ThrowIfCancellationRequested();
            }
        }
    }
    public void Dispose() => _stream.Dispose();
}
