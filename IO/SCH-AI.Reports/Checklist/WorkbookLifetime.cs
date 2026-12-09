using NPOI.SS.UserModel;

namespace SchAi.Reports.Checklist;

/// <summary>NPOI 2.5 workbook ownership: Close rather than IDisposable.</summary>
public sealed class WorkbookLifetime : IDisposable
{
    private readonly IWorkbook _workbook;
    public WorkbookLifetime(IWorkbook workbook) => _workbook = workbook;
    public void Dispose() => _workbook.Close();
}
