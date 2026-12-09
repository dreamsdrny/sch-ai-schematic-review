using SchAi.Core.Models;

namespace SchAi.Engine.Checklist;

public sealed partial class ChecklistEvaluator
{
    public ChecklistRunResult Evaluate(
        DesignModel design,
        AnalysisResult analysis,
        ChecklistTemplateInfo template,
        string templatePath,
        DesignFacts? facts = null,
        HighSpeedReport? highSpeed = null)
    {
        facts ??= new DesignFacts();

        var results = new List<ChecklistResult>();
        foreach (var item in template.Items)
        {
            var result = template.ProfileId switch
            {
                ChecklistProfiles.Legacy => EvaluateItem(item, design, analysis, facts),
                ChecklistProfiles.RevA13 => EvaluateRevA13(item, design, analysis, facts, highSpeed),
                _ => new ChecklistResult
                {
                    Item = item,
                    RuleId = $"CL-UNMAPPED-{item.Number:000}",
                    Status = CheckStatus.Manual,
                    Severity = FindingSeverity.Low,
                    Note = "模板条目与已支持版本不匹配，未套用编号规则。请按本行检查内容人工评审，或新增模板版本映射。"
                }
            };
            if (design.Components.Count == 0 || design.Pins.Count == 0 || design.Nets.Count == 0)
            {
                if (result.Status != CheckStatus.Manual)
                {
                    result.Status = CheckStatus.Unknown;
                    result.Note = "原理图器件、引脚或网络数据不完整，不能自动判定。" + result.Note;
                }
            }
            if (design.SourceKind.Equals("Pdf", StringComparison.OrdinalIgnoreCase))
            {
                if (result.Status is CheckStatus.Pass or CheckStatus.Fail or CheckStatus.NotApplicable)
                    result.Status = CheckStatus.Review;
                if (!design.HumanReviewed && result.Status != CheckStatus.Manual)
                    result.Status = CheckStatus.Unknown;
                result.Note += $" PDF 图形重建（{design.ExtractionConfidence}），未确认候选 {design.PendingReviewCount} 项；仅包含人工批准的关系，不证明原生 DRC、完整网表或器件参数正确。";
            }
            results.Add(result);
        }

        var summary = new ChecklistSummary
        {
            Total = results.Count,
            Pass = results.Count(r => r.Status == CheckStatus.Pass),
            Fail = results.Count(r => r.Status == CheckStatus.Fail),
            Warning = results.Count(r => r.Status == CheckStatus.Warning),
            Review = results.Count(r => r.Status == CheckStatus.Review),
            NotApplicable = results.Count(r => r.Status == CheckStatus.NotApplicable),
            Unknown = results.Count(r => r.Status == CheckStatus.Unknown),
            Manual = results.Count(r => r.Status == CheckStatus.Manual)
        };

        return new ChecklistRunResult
        {
            DesignId = design.DesignId,
            DesignName = design.Name,
            ChecklistTemplate = templatePath,
            TemplateProfile = template.ProfileId,
            GeneratedAt = DateTimeOffset.UtcNow,
            Summary = summary,
            Items = results
        };
    }

    private static ChecklistResult EvaluateItem(
        ChecklistItem item,
        DesignModel design,
        AnalysisResult analysis,
        DesignFacts facts)
    {
        var result = new ChecklistResult
        {
            Item = item,
            RuleId = $"CL-{item.Number:000}"
        };

        switch (item.Number)
        {
            case 1:
                ApplyNetConnectivity(result, analysis);
                break;
            case 2:
                ApplyInterfaceLevel(result, facts);
                break;
            case 6:
                ApplyResetControl(result, analysis, facts);
                break;
            case 7:
            case 12:
                ApplyControlPinReview(result, analysis, facts);
                break;
            case 10:
                ApplyJtagConnector(result, facts);
                break;
            case >= 14 and <= 21:
                ApplyProtectionReview(result, item, design, facts);
                break;
            case >= 22 and <= 45:
                ApplyPowerReview(result, design, analysis, facts, item);
                break;
            case >= 46 and <= 54:
                ApplyClockReview(result, design, facts);
                break;
            case >= 55 and <= 65:
                ApplyConnectorReview(result, facts);
                break;
            case 66:
            case 67:
                ApplyPartKeywordReview(result, design, facts.DdrRefs, new[] { "DDR", "LPDDR", "SDRAM" }, "DDR");
                break;
            case >= 68 and <= 73:
                ApplyPartKeywordReview(result, design, facts.EthernetRefs, new[] { "PHY", "ETHERNET", "ETH" }, "PHY");
                break;
            case >= 74 and <= 78:
                ApplyResetItem(result, item, facts);
                break;
            case 83:
            case 84:
                ApplyJtagReview(result, analysis, facts);
                break;
            case 85:
            case 86:
                ApplyTestPointReview(result, design, facts);
                break;
            case >= 79 and <= 82:
                result.Status = CheckStatus.Manual;
                result.Severity = FindingSeverity.Low;
                result.Note = "该条目依赖工艺、结构或人工评审信息，当前版本不自动判定。";
                AppendFacts(result, FactLines.FromDesign(design));
                break;
            default:
                result.Status = CheckStatus.Unknown;
                result.Severity = FindingSeverity.Low;
                result.Note = "当前版本尚未实现该条目的自动判定，需要人工复核。";
                break;
        }

        if (string.IsNullOrWhiteSpace(result.Note))
        {
            result.Note = result.Status switch
            {
                CheckStatus.Pass => "自动检查通过。",
                CheckStatus.Fail => "自动检查发现明确问题。",
                CheckStatus.Warning => "自动检查发现需要关注的问题。",
                CheckStatus.Review => "自动检查提供了线索，需要工程师复核。",
                CheckStatus.NotApplicable => "当前设计中不适用。",
                CheckStatus.Manual => "需要人工检查。",
                _ => "数据不足或规则尚未实现，不能判定为通过。"
            };
        }

        return result;
    }

    // ---------------------------------------------------------------------
    // General rules
    // ---------------------------------------------------------------------

    private static void ApplyNetConnectivity(ChecklistResult result, AnalysisResult analysis)
    {
        var findings = Findings(analysis, "NET-001", "NET-002", "DATA-006", "NET-003", "EXTRACT-001");
        if (findings.Count == 0)
        {
            result.Status = CheckStatus.Pass;
            result.Severity = FindingSeverity.Info;
            result.Note = "未发现单引脚网络、未命名网络或未连接引脚。";
            return;
        }

        result.Status = findings.Any(f => f.Status == CheckStatus.Warning)
            ? CheckStatus.Warning
            : CheckStatus.Review;
        result.Severity = FindingSeverity.Medium;
        result.Note = $"发现 {findings.Count} 项网络连接问题线索。";
        result.Evidence = FormatEvidence(findings);
    }

    private static void ApplyInterfaceLevel(ChecklistResult result, DesignFacts facts)
    {
        var rails = facts.PowerRails
            .Where(r => !string.IsNullOrWhiteSpace(r.Voltage))
            .Select(r => $"{r.Net}({r.Voltage})")
            .ToList();

        result.Status = rails.Count > 1 ? CheckStatus.Review : CheckStatus.Unknown;
        result.Severity = FindingSeverity.Low;
        result.Note = rails.Count > 0
            ? $"已提取 {rails.Count} 个电源电压，接口电平匹配需结合器件手册人工确认。"
            : "未识别到电源电压信息，需人工确认接口电平。";
        if (rails.Count > 0)
        {
            result.Evidence = "电源电压: " + string.Join("; ", rails);
        }
    }

    private static void ApplyResetControl(
        ChecklistResult result,
        AnalysisResult analysis,
        DesignFacts facts)
    {
        var findings = Findings(analysis, "IC-004", "RST-001");
        if (facts.Resets.Count == 0 && findings.Count == 0)
        {
            result.Status = CheckStatus.Unknown;
            result.Severity = FindingSeverity.Low;
            result.Note = "未识别到复位网络，需人工确认复位引脚的软件可控性。";
            return;
        }

        result.Status = CheckStatus.Review;
        result.Severity = FindingSeverity.Medium;
        result.Note = "复位网络与复位引脚已提取，需确认是否由软件控制及上下拉。";
        result.Evidence = FormatEvidence(findings, () => string.Join("; ", facts.Resets.Select(FormatReset)));
    }

    private static void ApplyControlPinReview(
        ChecklistResult result,
        AnalysisResult analysis,
        DesignFacts facts)
    {
        var findings = Findings(analysis, "IC-004", "RST-001");
        if (findings.Count == 0 && facts.Resets.Count == 0)
        {
            result.Status = CheckStatus.Unknown;
            result.Severity = FindingSeverity.Low;
            result.Note = "未发现明显悬空控制引脚，但上下拉和软件可控性仍需结合器件手册人工确认。";
            return;
        }

        result.Status = CheckStatus.Review;
        result.Severity = FindingSeverity.Medium;
        result.Note = $"发现 {findings.Count} 个控制/复位/配置引脚线索，需要确认上下拉或软件控制。";
        result.Evidence = FormatEvidence(findings, () => string.Join("; ", facts.Resets.Select(FormatReset)));
    }

    private static void ApplyJtagConnector(ChecklistResult result, DesignFacts facts)
    {
        if (facts.JtagPins.Count == 0)
        {
            result.Status = CheckStatus.Unknown;
            result.Severity = FindingSeverity.Low;
            result.Note = "未识别到 JTAG 引脚，需人工确认调试接口。";
            return;
        }

        result.Status = CheckStatus.Review;
        result.Severity = FindingSeverity.Medium;
        result.Note = $"识别到 {facts.JtagPins.Count} 个 JTAG 引脚，需核对调试接口连接器与电平。";
        result.Evidence = string.Join("; ", facts.JtagPins.Select(FormatJtag));
    }

    // ---------------------------------------------------------------------
    // Protection (14-21)
    // ---------------------------------------------------------------------

    private static void ApplyProtectionReview(
        ChecklistResult result,
        ChecklistItem item,
        DesignModel design,
        DesignFacts facts)
    {
        var protection = facts.Protection;
        if (protection.Count == 0)
        {
            result.Status = CheckStatus.Unknown;
            result.Severity = FindingSeverity.Low;
            result.Note = "未识别到 TVS/ESD/压敏/GDT 器件，或设计中不需要保护器件。";
            return;
        }

        result.Status = CheckStatus.Review;
        result.Severity = FindingSeverity.Medium;
        result.Note = $"识别到 {protection.Count} 个保护器件，钳位/功率/结电容/响应时间等参数需人工核对。";
        result.Evidence = string.Join("; ", protection.Select(p =>
            $"{p.RefDes}={p.Value}{(p.Nets.Count > 0 ? " @ " + string.Join(",", p.Nets) : string.Empty)}"));
    }

    // ---------------------------------------------------------------------
    // Power (22-45)
    // ---------------------------------------------------------------------

    private static void ApplyPowerReview(
        ChecklistResult result,
        DesignModel design,
        AnalysisResult analysis,
        DesignFacts facts,
        ChecklistItem item)
    {
        var text = item.Content;
        var isDecouplingRule = text.Contains("去耦", StringComparison.OrdinalIgnoreCase) ||
                               text.Contains("decoupling", StringComparison.OrdinalIgnoreCase) ||
                               text.Contains("滤波", StringComparison.OrdinalIgnoreCase) ||
                               text.Contains("电容", StringComparison.OrdinalIgnoreCase);
        var isOcpRule = text.Contains("限流", StringComparison.OrdinalIgnoreCase) ||
                        text.Contains("OCP", StringComparison.OrdinalIgnoreCase) ||
                        text.Contains("过流", StringComparison.OrdinalIgnoreCase);
        var isPowerPinRule = text.Contains("电源引脚", StringComparison.OrdinalIgnoreCase) ||
                             text.Contains("电源网络", StringComparison.OrdinalIgnoreCase) ||
                             text.Contains("供电", StringComparison.OrdinalIgnoreCase);

        if (isOcpRule)
        {
            result.Status = CheckStatus.Unknown;
            result.Severity = FindingSeverity.Low;
            result.Note = "限流/OCP 需要结合电源器件手册和保护电路人工确认，当前版本不自动判定。";
            return;
        }

        if (isDecouplingRule)
        {
            var decouplingFindings = Findings(analysis, "IC-003", "PWR-002");
            if (decouplingFindings.Count > 0)
            {
                result.Status = CheckStatus.Review;
                result.Severity = FindingSeverity.Medium;
                result.Note = $"发现 {decouplingFindings.Count} 个电源引脚/网络缺少去耦电容，需要复核。";
                result.Evidence = FormatEvidence(decouplingFindings);
            }
            else
            {
                result.Status = CheckStatus.Review;
                result.Severity = FindingSeverity.Info;
                result.Note = "未发现缺少去耦电容的线索，但电容参数、ESR/ESL、稳定性和降额尚未验证，不能据此判定整条通过。";
            }
            return;
        }

        if (isPowerPinRule)
        {
            var pinFindings = Findings(analysis, "IC-001", "IC-002", "NET-004", "PWR-001");
            if (pinFindings.Count > 0)
            {
                result.Status = CheckStatus.Warning;
                result.Severity = FindingSeverity.High;
                result.Note = $"发现 {pinFindings.Count} 项电源引脚/电源网络问题线索。";
                result.Evidence = FormatEvidence(pinFindings);
                return;
            }
        }

        var rails = facts.PowerRails;
        var powerNets = design.Nets.Count(n => n.IsPower && !n.IsGround);
        var powerPins = design.Pins.Count(p => p.IsPower && !p.IsGround);
        result.Status = powerPins > 0 ? CheckStatus.Review : CheckStatus.Unknown;
        result.Severity = FindingSeverity.Low;
        result.Note = powerPins > 0
            ? $"识别到 {powerNets} 个电源网络、{powerPins} 个电源引脚；电压/电流/纹波/热设计等参数需人工核对。"
            : "未识别到电源引脚，需人工确认电源设计。";
        if (rails.Count > 0)
        {
            result.Evidence = "电源树: " + string.Join("; ", rails.Select(FormatRail));
        }
    }

    // ---------------------------------------------------------------------
    // Clock (46-54)
    // ---------------------------------------------------------------------

    private static void ApplyClockReview(ChecklistResult result, DesignModel design, DesignFacts facts)
    {
        if (facts.Clocks.Count == 0)
        {
            result.Status = CheckStatus.Unknown;
            result.Severity = FindingSeverity.Low;
            result.Note = "未识别到晶振/时钟器件，或时钟由 IC 内部提供。";
            return;
        }

        result.Status = CheckStatus.Review;
        result.Severity = FindingSeverity.Medium;
        result.Note = $"识别到 {facts.Clocks.Count} 个时钟器件，频率、电平、负载和匹配需要人工核对。";
        result.Evidence = string.Join("; ", facts.Clocks.Select(FormatClock));
    }

    // ---------------------------------------------------------------------
    // Connector (55-65)
    // ---------------------------------------------------------------------

    private static void ApplyConnectorReview(ChecklistResult result, DesignFacts facts)
    {
        if (facts.Connectors.Count == 0)
        {
            result.Status = CheckStatus.Unknown;
            result.Severity = FindingSeverity.Info;
            result.Note = "未识别到连接器器件；提取或器件分类可能不完整，不自动判定为不适用。";
            return;
        }

        result.Status = CheckStatus.Review;
        result.Severity = FindingSeverity.Low;
        result.Note = $"识别到 {facts.Connectors.Count} 个连接器，带宽、Pin 定义、电平、防呆和可靠性需要人工核对。";
        result.Evidence = string.Join("; ", facts.Connectors.Select(FormatConnector));
    }

    // ---------------------------------------------------------------------
    // DDR / PHY keyword rules (66-73)
    // ---------------------------------------------------------------------

    private static void ApplyPartKeywordReview(
        ChecklistResult result,
        DesignModel design,
        IReadOnlyList<string> factRefs,
        string[] keywords,
        string label)
    {
        var parts = factRefs.Count > 0
            ? factRefs.Take(8).ToList()
            : design.Components
                .Where(c => keywords.Any(k =>
                    c.Value.Contains(k, StringComparison.OrdinalIgnoreCase) ||
                    c.PartNumber.Contains(k, StringComparison.OrdinalIgnoreCase) ||
                    c.Description.Contains(k, StringComparison.OrdinalIgnoreCase)))
                .Select(c => c.RefDes)
                .Take(8)
                .ToList();

        if (parts.Count == 0)
        {
            result.Status = CheckStatus.Unknown;
            result.Severity = FindingSeverity.Low;
            result.Note = $"未识别到 {label} 相关器件，或该条目不适用。";
            return;
        }

        result.Status = CheckStatus.Review;
        result.Severity = FindingSeverity.Medium;
        result.Note = $"识别到 {parts.Count} 个 {label} 相关器件，需要结合器件手册和接口规范人工核对。";
        result.Evidence = $"器件: {string.Join(", ", parts)}";
    }

    // ---------------------------------------------------------------------
    // Reset signal items (74-78)
    // ---------------------------------------------------------------------

    private static void ApplyResetItem(ChecklistResult result, ChecklistItem item, DesignFacts facts)
    {
        if (facts.Resets.Count == 0)
        {
            result.Status = CheckStatus.Unknown;
            result.Severity = FindingSeverity.Low;
            result.Note = "未识别到复位网络，需人工确认复位信号设计。";
            return;
        }

        var noPull = facts.Resets.Where(r => r.PullUp.Count == 0 && r.PullDown.Count == 0).ToList();

        if (item.Number == 74 && noPull.Count > 0)
        {
            result.Status = CheckStatus.Review;
            result.Severity = FindingSeverity.Medium;
            result.Note = $"{noPull.Count} 个复位网络未识别到上拉/下拉，需确认开漏信号的上拉阻值。";
            result.Evidence = string.Join("; ", noPull.Select(FormatReset));
            return;
        }

        result.Status = CheckStatus.Review;
        result.Severity = FindingSeverity.Low;
        result.Note = $"识别到 {facts.Resets.Count} 个复位网络，其电平、扇出和时序需人工核对。";
        result.Evidence = string.Join("; ", facts.Resets.Select(FormatReset));
    }

    // ---------------------------------------------------------------------
    // JTAG / DFT (83-84)
    // ---------------------------------------------------------------------

    private static void ApplyJtagReview(
        ChecklistResult result,
        AnalysisResult analysis,
        DesignFacts facts)
    {
        if (facts.JtagPins.Count == 0)
        {
            result.Status = CheckStatus.Unknown;
            result.Severity = FindingSeverity.Low;
            result.Note = "未发现 JTAG 引脚线索，但 JTAG 电平、上下拉和可控性仍需人工确认。";
            return;
        }

        var floating = facts.JtagPins.Where(p => string.IsNullOrWhiteSpace(p.Net)).ToList();
        result.Status = floating.Count > 0 ? CheckStatus.Warning : CheckStatus.Review;
        result.Severity = floating.Count > 0 ? FindingSeverity.High : FindingSeverity.Medium;
        result.Note = floating.Count > 0
            ? $"发现 {floating.Count} 个 JTAG 引脚悬空，需要处理。"
            : $"识别到 {facts.JtagPins.Count} 个 JTAG 引脚，需核对上下拉与电平。";
        result.Evidence = string.Join("; ", facts.JtagPins.Select(FormatJtag));
    }

    // ---------------------------------------------------------------------
    // Test points (85-86)
    // ---------------------------------------------------------------------

    private static void ApplyTestPointReview(ChecklistResult result, DesignModel design, DesignFacts facts)
    {
        if (facts.TestPoints.Count == 0)
        {
            result.Status = CheckStatus.Unknown;
            result.Severity = FindingSeverity.Low;
            result.Note = "未识别到测试点器件。";
            return;
        }

        var withGround = facts.TestPoints.Count(tp => !string.IsNullOrWhiteSpace(tp.NearGroundTp));
        result.Status = CheckStatus.Review;
        result.Severity = FindingSeverity.Low;
        result.Note = $"识别到 {facts.TestPoints.Count} 个测试点（{withGround} 个已匹配就近接地测试点），测试位置与信号覆盖需人工核对。";
        result.Evidence = string.Join("; ", facts.TestPoints.Select(tp =>
            $"{tp.RefDes}@{tp.Net}{(string.IsNullOrWhiteSpace(tp.NearGroundTp) ? string.Empty : " GNDTP=" + tp.NearGroundTp)}"));
    }

    // ---------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------

    private static List<CheckFinding> Findings(AnalysisResult analysis, params string[] ruleIds)
    {
        var set = new HashSet<string>(ruleIds, StringComparer.OrdinalIgnoreCase);
        return analysis.Findings
            .Where(f => set.Contains(f.RuleId))
            .ToList();
    }

    private static string FormatEvidence(IEnumerable<CheckFinding> findings)
    {
        var text = string.Join(
            "; ",
            findings.Take(10).Select(f => $"{f.RuleId} {f.Message} {f.Evidence} @{f.Page}"));
        return text.Length <= 800 ? text : text[..800] + "...";
    }

    private static string FormatEvidence(IEnumerable<CheckFinding> findings, Func<string> fallback)
    {
        var text = FormatEvidence(findings);
        return string.IsNullOrWhiteSpace(text) ? fallback() : text;
    }

    private static void AppendFacts(ChecklistResult result, IEnumerable<string> lines)
    {
        var text = string.Join("; ", lines);
        if (!string.IsNullOrWhiteSpace(text))
        {
            result.Evidence = text;
        }
    }

    private static string FormatRail(FactPowerRail rail)
    {
        var parts = new List<string> { rail.Net };
        if (rail.LoadIcs.Count > 0)
        {
            parts.Add($"loads={string.Join(",", rail.LoadIcs)}");
        }
        if (rail.DecouplingCaps.Count > 0)
        {
            parts.Add($"caps={string.Join(",", rail.DecouplingCaps)}");
        }
        return string.Join(" ", parts);
    }

    private static string FormatClock(FactClock clock) =>
        $"{clock.RefDes}={clock.Value}[{clock.Kind}] → {string.Join(",", clock.OutputNets)}";

    private static string FormatConnector(FactConnector connector) =>
        $"{connector.RefDes}({connector.PinCount}p,{connector.GndPins}gnd)";

    private static string FormatReset(FactReset reset)
    {
        var pull = new List<string>();
        if (reset.PullUp.Count > 0)
        {
            pull.Add("up=" + string.Join(",", reset.PullUp));
        }
        if (reset.PullDown.Count > 0)
        {
            pull.Add("down=" + string.Join(",", reset.PullDown));
        }
        var suffix = pull.Count > 0 ? " " + string.Join(" ", pull) : " no-pull";
        return $"{reset.Net}{suffix}";
    }

    private static string FormatJtag(FactJtagPin pin) =>
        $"{pin.RefDes}.{pin.PinNumber}({pin.PinName})@{(string.IsNullOrWhiteSpace(pin.Net) ? "-" : pin.Net)}{(string.IsNullOrWhiteSpace(pin.Pull) ? string.Empty : " " + pin.Pull)}";
}

internal static class FactLines
{
    public static IEnumerable<string> FromDesign(DesignModel design)
    {
        yield return $"器件={design.Summary.ComponentCount}";
        yield return $"网络={design.Summary.NetCount}";
        yield return $"IC={design.Summary.IcCount}";
    }
}
