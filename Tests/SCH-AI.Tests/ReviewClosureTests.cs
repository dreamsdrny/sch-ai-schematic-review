using SchAi.Application;
using SchAi.Core.Models;
using SchAi.Core.Services;
using SchAi.Data.Storage;
using SchAi.Data.Workspace;
using SchAi.Reports.Checklist;
using ClosedXML.Excel;

namespace SchAi.Tests;

public sealed class ReviewClosureTests
{
    [Fact]
    public void ExplicitOpjReferenceWinsAndMissingReferenceDoesNotGuess()
    {
        var root = Path.Combine(Path.GetTempPath(), "schai-opj-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root,"project.dsn"), "wrong");
            File.WriteAllText(Path.Combine(root,"actual.dsn"), "right");
            var opj = Path.Combine(root,"project.opj");
            File.WriteAllText(opj, "(File \"actual.dsn\")");
            Assert.Equal(Path.Combine(root,"actual.dsn"), DesignFileDetector.ResolveDsnFromOpj(opj));
            File.WriteAllText(opj, "(File \"missing.dsn\")");
            Assert.Throws<InvalidDataException>(() => DesignFileDetector.ResolveDsnFromOpj(opj));
        }
        finally { Directory.Delete(root,true); }
    }

    [Fact]
    public void ReportCommitHasRecoveryAndNeverOverwrites()
    {
        var root = Path.Combine(Path.GetTempPath(), "schai-commit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var output = Path.Combine(root,"report.xlsx");
            var record = Path.Combine(root,"checklist-results.json");
            var result = new ChecklistRunResult();
            ReportCommitter.Commit(output,record,result, staged => File.WriteAllText(staged,"fixture"));
            Assert.Equal(output,JsonFileStore.Read<ChecklistRunResult>(record)!.ReportPath);
            Assert.Empty(Directory.GetFiles(root,"report-commit-*.json"));
            Assert.Throws<IOException>(() => ReportCommitter.Commit(output,record,result,_ => throw new Exception()));
            var journal = Path.Combine(root,"report-commit-recovery.json");
            File.Delete(record);
            JsonFileStore.Write(journal,new ReportCommitRecord { OutputPath=output, ResultPath=record,
                OutputHash=FileHasher.ComputeSha256(output), Result=result });
            ReportCommitter.Recover(root);
            Assert.True(File.Exists(record));
            Assert.False(File.Exists(journal));
            File.Delete(record);
            File.Delete(output);
            var staged=Path.Combine(root,".schai-recovery.xlsx");
            File.WriteAllText(staged,"staged fixture");
            JsonFileStore.Write(journal,new ReportCommitRecord { OutputPath=output,ResultPath=record,StagedPath=staged,
                OutputHash=FileHasher.ComputeSha256(staged),Result=result });
            ReportCommitter.Recover(root);
            Assert.True(File.Exists(record));
            Assert.True(File.Exists(output));
            Assert.False(File.Exists(staged));
        }
        finally { Directory.Delete(root,true); }
    }

    [Fact]
    public async Task FileLockWorksAcrossIndependentOwners()
    {
        var path = Path.Combine(Path.GetTempPath(), "schai-lock-" + Guid.NewGuid().ToString("N"));
        using var owner = InterprocessFileLock.Acquire(path);
        using var token = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Run(() =>
        { using var contender = InterprocessFileLock.Acquire(path,token.Token); }));
    }

    [Fact]
    public async Task FileLockCannotBeOpenedByAnotherProcess()
    {
        var python = PythonParserOptions.LocatePython();
        var lockDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SCH-AI", "locks");
        var path = Path.Combine(Path.GetTempPath(), "schai-crossproc-" + Guid.NewGuid().ToString("N"));
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
        using var owner = InterprocessFileLock.Acquire(path);
        var info = new System.Diagnostics.ProcessStartInfo(python);
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("import sys\ntry:\n open(sys.argv[1],'r+b')\nexcept OSError:\n sys.exit(0)\nelse:\n sys.exit(2)");
        info.ArgumentList.Add(Path.Combine(lockDirectory,key+".lock"));
        var result = await new ExternalProcessRunner().RunAsync(info,TimeSpan.FromSeconds(5));
        Assert.True(result.Success,result.Error);
    }

    [Fact]
    public void DraftValidatorRejectsInvalidEditableFieldsBeforeSaving()
    {
        var document = new PdfReviewDocument { Pages = [new PdfReviewPage { Number=1,Width=100,Height=100 }],
            Candidates = [new PdfReviewCandidate { Id="bad",Page=1,Kind="Typo",Bbox=[0,0,10,10] }] };
        Assert.Throws<InvalidDataException>(() => PdfReviewValidator.Validate(document));
        document.Candidates[0].Kind="pin";
        PdfReviewValidator.Validate(document);
        document.Completed=true; document.Candidates[0].Decision="Accepted";
        Assert.Throws<InvalidDataException>(() => PdfReviewValidator.Validate(document));
    }

    [Fact]
    [Trait("Category", "RequiresChecklistTemplate")]
    public void MachineNotesAreReplacedAsBlocksAndHumanNotesRemain()
    {
        var root = Path.Combine(Path.GetTempPath(), "schai-notes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var template=Path.Combine(root,"template.xlsx");
            using (var book=new XLWorkbook(ChecklistRevA13Tests.TemplatePath()))
            {
                book.Worksheet("check list").Cell("F4").Value="human note\n[SCH-AI BEGIN]\nold line\nold evidence\n[SCH-AI END]";
                book.SaveAs(template);
            }
            var design=new DesignModel();
            var info=new ChecklistTemplateReader().Read(template);
            var result=new SchAi.Engine.Checklist.ChecklistEvaluator().Evaluate(design,new AnalysisResult(),info,template);
            var output=Path.Combine(root,"output.xlsx");
            new ChecklistReportWriter().Write(template,output,"p","r",design,new AnalysisResult(),result);
            using var saved=new XLWorkbook(output);
            var note=saved.Worksheet("check list").Cell("F4").GetString();
            Assert.Contains("human note",note);
            Assert.DoesNotContain("old evidence",note);
            Assert.Equal(1,note.Split("[SCH-AI BEGIN]").Length-1);
        }
        finally { Directory.Delete(root,true); }
    }

    [Fact]
    public void InterruptedReportArchiveLeavesRecoverableRecord()
    {
        var root=Path.Combine(Path.GetTempPath(),"schai-fault-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var output=Path.Combine(root,"output.xlsx");
            var record=Path.Combine(root,"checklist-results.json");
            // Force failure after report commit: a directory occupies the result file name.
            Directory.CreateDirectory(record);
            Assert.Throws<IOException>(() => ReportCommitter.Commit(output,record,new ChecklistRunResult(),
                staged => File.WriteAllText(staged,"fixture")));
            Assert.True(File.Exists(output));
            Assert.Single(Directory.GetFiles(root,"report-commit-*.json"));
            Directory.Delete(record);
            ReportCommitter.Recover(root);
            Assert.Equal(output,JsonFileStore.Read<ChecklistRunResult>(record)!.ReportPath);
        }
        finally { Directory.Delete(root,true); }
    }

    [Fact]
    public void MissingPhysicalHistoricalReportStillProtectsItsPath()
    {
        var root=Path.Combine(Path.GetTempPath(),"schai-history-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var output=Path.Combine(root,"removed-report.xlsx");
            JsonFileStore.Write(Path.Combine(root,"checklist-results.json"),new ChecklistRunResult { ReportPath=output });
            Assert.False(File.Exists(output));
            Assert.Throws<InvalidOperationException>(() => ReportPathValidator.Validate(output,ReportHistory.Paths(root)));
        }
        finally { Directory.Delete(root,true); }
    }
}
