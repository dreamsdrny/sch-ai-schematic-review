using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using SchAi.Core.Services;

namespace SchAi.Data.Storage;

public static class JsonFileStore
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    private static SemaphoreSlim Gate(string path) => Gates.GetOrAdd(Path.GetFullPath(path), _ => new(1, 1));

    public static void Write<T>(string path, T value)
    {
        var json = JsonSerializer.Serialize(value, Options);
        var gate = Gate(path);
        gate.Wait();
        try { using var lease = InterprocessFileLock.Acquire(path); WriteAtomically(path, json); }
        finally { gate.Release(); }
    }

    public static async Task WriteAsync<T>(string path, T value, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(value, Options);
        var gate = Gate(path);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var temporary = Path.GetFullPath(path) + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var lease = InterprocessFileLock.Acquire(path, cancellationToken);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            await File.WriteAllTextAsync(temporary, json, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            finally { gate.Release(); }
        }
    }

    /// <summary>Serializes the complete read/modify/write operation within this process.</summary>
    public static T Update<T>(string path, Action<T> update)
    {
        var gate = Gate(path);
        gate.Wait();
        try
        {
            using var lease = InterprocessFileLock.Acquire(path);
            var value = Read<T>(path) ?? throw new FileNotFoundException("JSON file not found.", path);
            update(value);
            WriteAtomically(path, JsonSerializer.Serialize(value, Options));
            return value;
        }
        finally { gate.Release(); }
    }

    private static void WriteAtomically(string path, string json)
    {
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, json);
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public static T? Read<T>(string path)
    {
        if (!File.Exists(path))
        {
            return default;
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        var json = reader.ReadToEnd();
        JsonContract.Validate<T>(json);
        return JsonSerializer.Deserialize<T>(json, Options);
    }

    public static async Task<T?> ReadAsync<T>(string path, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
        {
            return default;
        }

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            4096, FileOptions.Asynchronous);
        using var reader = new StreamReader(stream);
        var json = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        JsonContract.Validate<T>(json);
        return JsonSerializer.Deserialize<T>(json, Options);
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            RespectNullableAnnotations = true,
            WriteIndented = true
        };
        options.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        return options;
    }
}
