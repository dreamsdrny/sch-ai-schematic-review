using System.Text.RegularExpressions;
using SchAi.Core.Models;

namespace SchAi.Core.Services;

public static partial class DesignFileDetector
{
    public static DesignSource Detect(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Design file path is required.", nameof(filePath));
        }

        var fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("Design file not found.", fullPath);
        }

        var kind = DetectKind(fullPath);
        if (kind == DesignFileKind.Pdf)
        {
            using var stream = File.OpenRead(fullPath);
            var header = new byte[(int)Math.Min(stream.Length, 1024)];
            stream.ReadExactly(header);
            if (header.AsSpan().IndexOf("%PDF-"u8) < 0)
                throw new NotSupportedException("文件没有 PDF 签名，请选择有效的 PDF 原理图，不能仅修改扩展名。");
        }
        if (kind == DesignFileKind.Dsh && !HasCaptureSignature(fullPath))
        {
            throw new NotSupportedException("该 .dsh 文件未识别为 OrCAD Capture 设计数据库。不是所有 .dsh 都属于原理图格式；请在原设计软件中另存为 .dsn，或提供格式说明。原文件不会被修改。");
        }
        var resolvedDsn = kind switch
        {
            DesignFileKind.Dsn => fullPath,
            DesignFileKind.Dsh => fullPath,
            DesignFileKind.Sch => fullPath,
            DesignFileKind.Pdf => fullPath,
            DesignFileKind.Opj => ResolveDsnFromOpj(fullPath),
            _ => null
        };

        var info = new FileInfo(fullPath);
        return new DesignSource(
            fullPath,
            kind,
            resolvedDsn,
            info.Length,
            string.Empty);
    }

    public static DesignFileKind DetectKind(string filePath)
    {
        return Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".dsn" => DesignFileKind.Dsn,
            ".sch" => DesignFileKind.Sch,
            ".opj" => DesignFileKind.Opj,
            ".dsh" => DesignFileKind.Dsh,
            ".pdf" => DesignFileKind.Pdf,
            _ => DesignFileKind.Unsupported
        };
    }

    public static bool HasCaptureSignature(string filePath)
    {
        // Capture uses an OLE compound document, but so do Excel/Word. Require its design marker as well.
        using var stream = File.OpenRead(filePath);
        var bytes = new byte[(int)Math.Min(stream.Length, 1024 * 1024)];
        stream.ReadExactly(bytes);
        ReadOnlySpan<byte> ole = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
        return bytes.AsSpan().StartsWith(ole) && bytes.AsSpan().IndexOf("OrCAD Windows Design"u8) >= 0;
    }

    public static string? ResolveDsnFromOpj(string opjPath)
    {
        var directory = Path.GetDirectoryName(opjPath);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return null;
        }

        try
        {
            var text = File.ReadAllText(opjPath);
            foreach (Match match in DsnReferenceRegex().Matches(text))
            {
                var raw = match.Groups["path"].Value.Trim();
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                var candidate = Path.IsPathRooted(raw)
                    ? raw
                    : Path.Combine(directory, raw.Replace('/', Path.DirectorySeparatorChar));

                candidate = Path.GetFullPath(candidate);
                PathBoundary.RequireWithin(directory, candidate);
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                var caseInsensitive = FindCaseInsensitiveFile(
                    Path.GetDirectoryName(candidate) ?? directory,
                    Path.GetFileName(candidate));
                if (caseInsensitive is not null)
                {
                    return caseInsensitive;
                }
            }
            if (DsnReferenceRegex().IsMatch(text))
                throw new InvalidDataException(".opj 中指定的 DSN 引用不存在，不能使用其他同名文件替代。请选择正确的 .dsn。");
        }
        catch (Exception ex) when (ex is not InvalidDataException)
        {
            DiagnosticLog.Write("OPJ 解析失败", ex);
            throw new InvalidDataException("无法读取 .opj 引用，请直接选择 .dsn。", ex);
        }
        // No silent inference: a missing explicit reference requires choosing DSN.
        return null;
    }

    private static string? FindCaseInsensitiveFile(string directory, string fileName)
    {
        if (!Directory.Exists(directory))
        {
            return null;
        }

        var direct = Path.Combine(directory, fileName);
        if (File.Exists(direct))
        {
            return direct;
        }

        return Directory
            .EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
            .FirstOrDefault(path =>
                string.Equals(Path.GetFileName(path), fileName, StringComparison.OrdinalIgnoreCase));
    }

    [GeneratedRegex(
        @"""(?<path>[^""]+?\.dsn)""|'(?<path>[^']+?\.dsn)'|(?<path>[A-Za-z]:[\\/][^\s""'<>|]+?\.dsn)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DsnReferenceRegex();
}
