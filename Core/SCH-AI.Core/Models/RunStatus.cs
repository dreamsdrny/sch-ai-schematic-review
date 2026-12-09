namespace SchAi.Core.Models;

public static class RunStatus
{
    public const string Imported = "Imported", NeedsDsn = "NeedsDsn", NotStarted = "NotStarted", Running = "Running",
        NeedsReview = "NeedsReview", ReviewFailed = "ReviewFailed", ExtractFailed = "ExtractFailed",
        ParseFailed = "ParseFailed", Failed = "Failed", Cancelled = "Cancelled", Completed = "Completed";
    public static bool IsKnown(string status) => status is Imported or NeedsDsn or NotStarted or Running or NeedsReview or
        ReviewFailed or ExtractFailed or ParseFailed or Failed or Cancelled or Completed;
    public static bool IsReviewable(string status) => status is NeedsReview or ReviewFailed;
}
