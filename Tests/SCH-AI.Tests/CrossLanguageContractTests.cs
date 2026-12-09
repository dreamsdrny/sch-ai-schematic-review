using System.Diagnostics;
using SchAi.Core.Models;
using SchAi.Core.Services;
using SchAi.Data.Storage;

namespace SchAi.Tests;

public sealed class CrossLanguageContractTests
{
    [Fact]
    public async Task PythonModelsRoundTripThroughCSharpWithRealIdsAndEnums()
    {
        var options = new PythonParserOptions();
        var directory = Path.Combine(Path.GetTempPath(), "schai-contract-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var info = new ProcessStartInfo(options.PythonExecutable) { WorkingDirectory = options.ParserRoot, CreateNoWindow = true };
            info.Environment["PYTHONPATH"] = options.ParserRoot;
            info.ArgumentList.Add("-c");
            info.ArgumentList.Add("from schai_parser.models import *\nimport json,sys\nfrom pathlib import Path\n" +
                "m=DesignModel(design_id='contract',components=[ComponentModel(id='c1',ref_des='U1')],nets=[NetModel(id='n1',display_name='CUSTOM')])\n" +
                "a=AnalysisResult(design_id='contract',findings=[CheckFinding(component_id='c1',net_id='n1',status='Warning',severity='High')])\n" +
                "for name,obj in [('design',m),('analysis',a),('facts',DesignFacts()),('highspeed',HighSpeedReport())]:\n" +
                " Path(sys.argv[1],name+'.json').write_text(obj.model_dump_json(by_alias=True),encoding='utf-8')\n");
            info.ArgumentList.Add(directory);
            var result = await new ExternalProcessRunner().RunAsync(info, TimeSpan.FromSeconds(10));
            Assert.True(result.Success, result.Error);
            var model = JsonFileStore.Read<DesignModel>(Path.Combine(directory, "design.json"))!;
            var analysis = JsonFileStore.Read<AnalysisResult>(Path.Combine(directory, "analysis.json"))!;
            Assert.Equal(model.Components[0].Id, analysis.Findings[0].ComponentId);
            Assert.Equal(model.Nets[0].Id, analysis.Findings[0].NetId);
            Assert.Equal(CheckStatus.Warning, analysis.Findings[0].Status);
            Assert.Equal(FindingSeverity.High, analysis.Findings[0].Severity);
            JsonFileStore.Write(Path.Combine(directory, "design.json"), model);
            info.ArgumentList[1] = "import sys\nfrom pathlib import Path\nfrom schai_parser.models import DesignModel\n" +
                "m=DesignModel.model_validate_json(Path(sys.argv[1],'design.json').read_text(encoding='utf-8-sig'))\nassert m.nets[0].id=='n1'\n";
            result = await new ExternalProcessRunner().RunAsync(info, TimeSpan.FromSeconds(10));
            Assert.True(result.Success, result.Error);
            Assert.NotNull(JsonFileStore.Read<DesignFacts>(Path.Combine(directory, "facts.json")));
            Assert.NotNull(JsonFileStore.Read<HighSpeedReport>(Path.Combine(directory, "highspeed.json")));
        }
        finally { Directory.Delete(directory, true); }
    }
}
