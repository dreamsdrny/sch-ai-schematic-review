using SchAi.Core.Models;
using SchAi.Data.Storage;

namespace SchAi.Application;

/// <summary>Stage report+JSON, retain durable recovery record, never replace a historical target.</summary>
public static class ReportCommitter
{
    public static void Commit(string output, string record, ChecklistRunResult result, Action<string> writeReport,
        CancellationToken token = default)
    {
        output = Path.GetFullPath(output);
        record = Path.GetFullPath(record);
        var id = Guid.NewGuid().ToString("N");
        var staged = Path.Combine(Path.GetDirectoryName(output)!, ".schai-" + id + Path.GetExtension(output));
        var journal = Path.Combine(Path.GetDirectoryName(record)!, "report-commit-" + id + ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(record)!);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        using var lease = InterprocessFileLock.Acquire(output + ".report", token);
        if (File.Exists(output)) throw new IOException("报告已存在，必须另存为新文件以保留历史: " + output);
        result.ReportPath = output;
        var committed = false;
        try
        {
            writeReport(staged);
            token.ThrowIfCancellationRequested();
            JsonFileStore.Write(journal, new ReportCommitRecord { OutputPath = output, ResultPath = record,
                StagedPath = staged, OutputHash = FileHasher.ComputeSha256(staged), Result = result });
            File.Move(staged, output); // Never overwrite a concurrently-created or archived report.
            committed = true;
            JsonFileStore.Write(record, result);
            File.Delete(journal);
        }
        catch (Exception ex) when (committed)
        {
            throw new IOException("报告已生成，但结果归档未完成；保留恢复记录 " + journal + "。请加载项目重试恢复。", ex);
        }
        finally
        {
            if (!committed)
            {
                if (File.Exists(staged)) File.Delete(staged);
                if (File.Exists(journal)) File.Delete(journal);
            }
        }
    }

    public static void Recover(string checksDirectory)
    {
        if (!Directory.Exists(checksDirectory)) return;
        foreach (var path in Directory.GetFiles(checksDirectory, "report-commit-*.json"))
        {
            var pending = JsonFileStore.Read<ReportCommitRecord>(path) ?? throw new InvalidDataException("恢复记录无效。");
            if (pending.Result is null || string.IsNullOrWhiteSpace(pending.OutputPath) ||
                Path.GetExtension(pending.OutputPath).ToLowerInvariant() is not (".xlsx" or ".xls"))
                throw new InvalidDataException("恢复记录报告格式不合法。");
            SchAi.Core.Services.PathBoundary.RequireWithin(checksDirectory, pending.ResultPath);
            var resultName = Path.GetFileName(pending.ResultPath);
            if (resultName != "checklist-results.json" && !System.Text.RegularExpressions.Regex.IsMatch(resultName, @"^checklist-export-[a-f0-9]{32}\.json$"))
                throw new InvalidDataException("恢复记录不能指向任意 JSON 文件。");
            using var lease = InterprocessFileLock.Acquire(pending.OutputPath + ".report");
            if (pending.Result.ReportPath != pending.OutputPath)
                throw new InvalidDataException("恢复记录目标或报告路径不一致。");
            // A completed output must still be exactly the one staged by this transaction.
            if (!File.Exists(pending.OutputPath))
            {
                var directory = Path.GetDirectoryName(Path.GetFullPath(pending.OutputPath))!;
                SchAi.Core.Services.PathBoundary.RequireWithin(directory, pending.StagedPath);
                if (Path.GetDirectoryName(Path.GetFullPath(pending.StagedPath)) != directory ||
                    !Path.GetFileName(pending.StagedPath).StartsWith(".schai-", StringComparison.Ordinal) ||
                    !File.Exists(pending.StagedPath) || FileHasher.ComputeSha256(pending.StagedPath) != pending.OutputHash)
                    throw new InvalidDataException("未完成提交的报告缺失，保留恢复记录，请人工检查。");
                File.Move(pending.StagedPath, pending.OutputPath);
            }
            if (FileHasher.ComputeSha256(pending.OutputPath) != pending.OutputHash)
                throw new InvalidDataException("报告恢复哈希不一致，拒绝改写历史。");
            JsonFileStore.Write(pending.ResultPath, pending.Result);
            File.Delete(path);
        }
    }

    public static bool IsRecoverable(DesignRunInfo run) => Directory.Exists(run.ChecksDirectory) &&
        (File.Exists(Path.Combine(run.ChecksDirectory, "checklist-results.json")) ||
         Directory.GetFiles(run.ChecksDirectory, "report-commit-*.json").Length > 0);
}

public sealed class ReportCommitRecord
{
    public string OutputPath { get; set; } = "";
    public string ResultPath { get; set; } = "";
    public string StagedPath { get; set; } = "";
    public string OutputHash { get; set; } = "";
    public ChecklistRunResult Result { get; set; } = new();
}
