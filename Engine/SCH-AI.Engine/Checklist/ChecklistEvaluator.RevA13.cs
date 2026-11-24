using System.Globalization;
using System.Text.RegularExpressions;
using SchAi.Core.Models;

namespace SchAi.Engine.Checklist;

public sealed partial class ChecklistEvaluator
{
    private static ChecklistResult EvaluateRevA13(
        ChecklistItem item, DesignModel design, AnalysisResult analysis,
        DesignFacts facts, HighSpeedReport? highSpeed)
    {
        var result = new ChecklistResult { Item = item, RuleId = $"CL-A13-{item.Number:000}" };
        switch (item.Number)
        {
            case 1:
                ApplyNetConnectivity(result, analysis);
                if (result.Status == CheckStatus.Pass) result.Status = CheckStatus.Review;
                result.Note += " 栅格间距、走线栅格及 Capture 原生 DRC 报告未被当前提取器验证，仍需人工确认。";
                break;
            case 2:
                ApplyInterfaceLevel(result, facts);
                break;
            case 3:
                Review(result, "器件额定工作速率须与系统设计速率对比；高速识别仅提供线索，不代替 Datasheet 验证。",
                    highSpeed?.Nets.Select(n => $"{n.Net}: {n.SignalClass}; 额定/协议线索={n.RateHint}; " +
                        $"图纸数据速率={n.SignalRateMbps?.ToString() ?? "未标注"}Mbps; 时钟={n.SignalClockMhz?.ToString() ?? "未标注"}MHz; " +
                        $"速率核对={n.RateCheck}; 条件={n.CheckConditions}") ?? Array.Empty<string>());
                if (highSpeed?.Nets.Any(n => n.RateCheck == "Conflict") == true)
                {
                    result.Status = CheckStatus.Warning;
                    result.Note += " 有设计速率标注冲突或超出项目规则适用范围，需核对。";
                }
                break;
            case 6:
                ApplyResetControl(result, analysis, facts);
                break;
            case 7:
                ApplyControlPinReview(result, analysis, facts);
                break;
            case 10:
                ApplyJtagConnector(result, facts);
                result.Note += " 还须核对 Debug UART buffer、E-125-000065/E-125-000051 料号及量产线序。";
                break;
            case 11:
                Review(result, "高压偏置/充电网络的软件未配置状态、器件耐压及最坏输出需联合硬件和软件评审。",
                    facts.PowerRails.Select(r => $"{r.Net} {r.Voltage} @{r.Page}"));
                break;
            case 12:
                Review(result, "已提取电源树线索；图纸 Block Diagram、最大电流、上下电/复位时序、I2C/SPI 拓扑说明需人工核对。",
                    facts.PowerRails.Select(FormatRail));
                break;
            case >= 15 and <= 22:
                ApplyProtectionReview(result, item, design, facts);
                result.Note += " 按本行要求核对对应保护参数/参考地/串联拓扑。";
                break;
            case >= 23 and <= 45:
                ApplyPowerReview(result, design, analysis, facts, item);
                result.Note += " 需逐项验证本行的参数、拓扑、标注或测试要求，电源树存在不代表通过。";
                break;
            case >= 47 and <= 55:
                ApplyClockReview(result, design, facts);
                break;
            case 56:
                Review(result, "需核对时钟网络名、串阻前后名称及图纸高亮标注；提取器不验证高亮样式。",
                    facts.Clocks.Select(FormatClock));
                break;
            case >= 57 and <= 67:
                ApplyConnectorReview(result, facts);
                if (item.Number == 59) CheckConnectorGrounds(result, design, facts);
                if (item.Number == 66) result.Note += " 必须结合实际 pin 排列及 VW80808 爬电距离核对空 pin 与安全间距。";
                break;
            case 68:
            case 69:
                ApplyPartKeywordReview(result, design, facts.DdrRefs, new[] { "DDR", "LPDDR", "SDRAM" }, "DDR");
                result.Note += item.Number == 68 ? " 核对工作频率及降额裕量。" : " 核对 ECC 功能、接线和系统配置。";
                break;
            case >= 70 and <= 77:
                ApplyPartKeywordReview(result, design, facts.EthernetRefs, new[] { "PHY", "ETHERNET", "ETH" }, "PHY");
                if (item.Number == 72) CheckRgmiiTermination(result, highSpeed);
                if (item.Number == 73) result.Note += " 需核对 RGMII IO 电源域是否选择 1.8V，以及两端器件兼容性。";
                if (item.Number == 77) result.Note += " 核对 RGMII clock 串阻两端 0402/6.8pF 电容预留及 BOM 不装配状态。";
                break;
            case >= 78 and <= 83:
                CheckResetRequirement(result, item.Number, design, facts);
                break;
            case 84:
                Review(result, "需提交 DDR/MIPI/SERDES 等高速接口 SI 仿真报告和评审记录；识别到网络不等于仿真完成。",
                    highSpeed?.Nets.Where(n => n.IsHighSpeed).Select(n => $"{n.Net} {n.SignalClass}; 标注={n.AnnotatedImpedance}; " +
                        $"要求={n.ExpectedImpedance}; 核对={n.ImpedanceCheck}; {n.CheckConditions}")
                     ?? design.Nets.Where(n => n.IsHighSpeed).Select(n => $"{n.DisplayName} {n.SignalClass}"));
                if (highSpeed?.Nets.Any(n => n.ImpedanceCheck == "Conflict") == true)
                {
                    result.Status = CheckStatus.Warning;
                    result.Note += " 检出图纸阻抗标注与适用规则冲突；不表示 SI 仿真已完成。";
                }
                break;
            case 85:
                Review(result, "需提交 SOC 核电/大电流电源的 IR DROP、PDN 仿真及判定标准，原理图本身不能证明仿真通过。",
                    facts.PowerRails.Select(FormatRail));
                break;
            case 87:
            case 88:
            case 89:
            case 91:
            case 93:
                Review(result, "需确认适用网络、器件类型、EIA 封装/耐压/故障功耗及 VW80808 条款。未提取条件不能直接判定 NA。",
                    design.Components.Where(c => c.RefDes.StartsWith(item.Number == 93 ? "R" : "C", StringComparison.OrdinalIgnoreCase))
                        .Select(c => $"{c.RefDes}={c.Value} footprint={c.Footprint} @{c.Page}"));
                break;
            case 92:
                CheckHighResistance(result, design);
                break;
            case 94:
                ApplyProtectionReview(result, item, design, facts);
                result.Note += " 还需根据 ESD 敏感器件清单核对覆盖情况。";
                break;
            case 96:
                CheckMsl(result, design);
                break;
            case 98:
                ApplyJtagReview(result, analysis, facts);
                break;
            case 99:
                ApplyJtagConnector(result, facts);
                result.Note += " 必须核对 JTAG 两端电平与 Datasheet。";
                break;
            case 100:
                CheckConnectorTestPoints(result, design, facts);
                break;
            case 101:
                CheckClockTestPoints(result, facts, highSpeed);
                break;
            default:
                result.Status = CheckStatus.Manual;
                result.Severity = FindingSeverity.Low;
                result.Note = item.Number switch
                {
                    4 => "需对照公司成熟模块/通用电路库及例外批准记录，不能仅由网络表判定。",
                    5 => "需对照相同功能模块的电路拓扑、物料及特殊要求，由工程师确认一致性。",
                    8 => "需核对在线/调试配置说明及不装配物料配置表，当前提取器不读取完整图纸注释。",
                    9 => "需核对输出驱动能力、等效负载及 ≤80% 裕量，补充器件手册和负载预算。",
                    13 => "需确认运放/DAC/LDO/基准的容性负载限值及隔离/补偿网络；运放 >100pF 时核对串阻，不能推广到所有缓冲器。",
                    14 => "需核对光电器件装配责任与 BOM 排除状态，原理图不能确认板厂 SMT 范围。",
                    46 => "需提供 PMIC OTP 配置、料号、DV/PV 阶段和功能安全/电性能验证记录。",
                    86 => "需对照 DFMEA 的关键特殊特性参数、预防措施及风险关闭记录。附件本行中英文不一致，以经确认的要求为准。",
                    90 => "需提供软端子 MLCC 的 VW80808-2 附录 A 认可/资格报告。",
                    95 => "需结合 PCB 装配面、插件器件和双面回流焊工艺确认。",
                    97 => "需提供释放前 DFM、优化后第二次 DFM 及全部中高风险关闭记录。",
                    102 => "需确认锡膏规格、可靠性等级及项目特殊要求/例外批准，不能由原理图判定。",
                    _ => "本版本没有该项可验证的自动规则，请按条目内容人工评审。"
                };
                break;
        }

        // The supplied checklist contains bilingual contradictions. Surface them rather than choose silently.
        if (item.Number == 29) result.Note += " 注意：附件钽电容降额中英文分别为 70%/60%，需由规范负责人确认适用标准。";
        if (result.Evidence.Length > 6000) result.Evidence = result.Evidence[..6000] + "…（更多信息见设计资料）";
        return result;
    }

    private static void Review(ChecklistResult result, string note, IEnumerable<string> evidence)
    {
        var lines = evidence.Take(30).ToList();
        result.Status = lines.Count > 0 ? CheckStatus.Review : CheckStatus.Unknown;
        result.Severity = FindingSeverity.Low;
        result.Note = note;
        result.Evidence = string.Join("; ", lines);
    }

    private static void CheckResetRequirement(ChecklistResult result, int number, DesignModel design, DesignFacts facts)
    {
        if (facts.Resets.Count == 0)
        {
            result.Status = CheckStatus.Unknown;
            result.Note = "未识别到复位网络，需补充复位信号资料或确认适用性。";
            return;
        }
        Review(result, number switch
        {
            78 => "需确认 reset 输出是否开漏，并核对外部上拉及阻值；下拉不能替代开漏上拉。",
            79 => "需核对复位信号电压与各接收器 Datasheet 电平限值。",
            80 => "需确认预留对地下拉及阻值、装配状态和驱动冲突。",
            81 => "已统计识别到的接收器；最大 4 个 Device 要求及驱动/负载分类仍需复核。",
            82 => "需核对每个复位网络预留 10nF 对地电容及装配状态。",
            _ => "需核对电源稳定与 reset 有效的时序关系，并提交计算或测试证据。"
        }, facts.Resets.Select(r => $"{FormatReset(r)} receivers={string.Join(",", r.Receivers)} caps={string.Join(",", r.CapsToGnd)} @{r.Page}"));

        var suspicious = facts.Resets.Where(r => number switch
        {
            78 => r.PullUp.Count == 0,
            80 => r.PullDown.Count == 0,
            81 => r.Receivers.Distinct(StringComparer.OrdinalIgnoreCase).Count() > 4,
            82 => !r.CapsToGnd.Any(reference => design.Components.Any(c =>
                c.RefDes.Equals(reference, StringComparison.OrdinalIgnoreCase) &&
                TryValue(c.Value, true, out var value) && Math.Abs(value - 1e-8) < 1e-10)),
            _ => false
        }).ToList();
        if (suspicious.Count > 0)
        {
            result.Status = CheckStatus.Warning;
            result.Severity = FindingSeverity.Medium;
            result.Note += $" 发现 {suspicious.Count} 个网络存在缺失/超限线索（{string.Join(",", suspicious.Select(r => r.Net))}），需结合器件类型和提取完整性复核。";
        }
    }

    private static void CheckConnectorGrounds(ChecklistResult result, DesignModel design, DesignFacts facts)
    {
        var refs = facts.Connectors.Where(c => c.HighSpeedNets.Count > 0).Select(c => c.RefDes)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pins = design.Pins.Where(p => refs.Contains(p.RefDes) &&
            (p.IsGround || Regex.IsMatch(p.Name, "GND|GROUND|VSS", RegexOptions.IgnoreCase))).ToList();
        var suspicious = pins.Where(p => string.IsNullOrWhiteSpace(p.NetId) ||
            !design.Nets.Any(n => n.Id == p.NetId && n.IsGround)).ToList();
        if (suspicious.Count > 0)
        {
            result.Status = CheckStatus.Warning;
            result.Severity = FindingSeverity.High;
            result.Note = "高速连接器存在未连接或未识别为地网络的 GND 引脚，需核对接地。";
            result.Evidence = string.Join("; ", suspicious.Select(p => $"{p.RefDes}.{p.Number}({p.Name}) -> {p.NetName} @{p.Page}"));
        }
        result.Note += " 高速信号周围的物理 pin 排列还需连接器图纸/PCB 验证。";
    }

    private static void CheckRgmiiTermination(ChecklistResult result, HighSpeedReport? highSpeed)
    {
        var nets = highSpeed?.Nets.Where(n => n.SignalClass.Contains("RGMII", StringComparison.OrdinalIgnoreCase)).ToList();
        if (nets is null || nets.Count == 0)
        {
            result.Note += " 未识别到 RGMII 网络，需人工确认适用性及源端 22Ω/33Ω 串阻。";
            return;
        }
        var suspicious = nets.Where(n => !n.Terminations.Any(t =>
            t.Kind.Equals("series", StringComparison.OrdinalIgnoreCase) &&
            TryValue(t.Value, false, out var value) && (Math.Abs(value - 22) < .01 || Math.Abs(value - 33) < .01))).ToList();
        result.Status = suspicious.Count > 0 ? CheckStatus.Warning : CheckStatus.Review;
        result.Note = suspicious.Count > 0
            ? $"{suspicious.Count} 个 RGMII 网络未识别到 22Ω/33Ω 串阻，需核对；源端位置须结合器件方向及 PCB 确认。"
            : "识别到 RGMII 的 22Ω/33Ω 串阻，仍需验证每条总线覆盖、驱动源端位置及信号完整性。";
        result.Evidence = string.Join("; ", nets.Select(n => $"{n.Net}: {string.Join(",", n.Terminations.Select(t => $"{t.RefDes}={t.Value}"))}"));
    }

    private static void CheckHighResistance(ChecklistResult result, DesignModel design)
    {
        var resistors = design.Components.Where(c => Regex.IsMatch(c.RefDes, "^R[0-9]", RegexOptions.IgnoreCase)).ToList();
        var high = resistors.Where(c => TryValue(c.Value, false, out var value) && value > 100000).ToList();
        Review(result, "需确认 >100kΩ 电阻所在支路电流 ≥100μA 或有防凝露措施；缺少支路电压/措施时不能判定通过。",
            high.Select(c => $"{c.RefDes}={c.Value} @{c.Page}"));
        if (high.Count > 0) result.Status = CheckStatus.Warning;
        else result.Note += " 未识别到超限电阻，但物料值/分类完整性和适用性仍需核对。";
    }

    private static void CheckMsl(ChecklistResult result, DesignModel design)
    {
        var components = design.Components.Where(c => c.IsIc).ToList();
        var missing = components.Where(c => !c.Properties.Any(p =>
            (p.Key.Contains("MSL", StringComparison.OrdinalIgnoreCase) || p.Key.Contains("Moisture", StringComparison.OrdinalIgnoreCase)) &&
            !string.IsNullOrWhiteSpace(p.Value))).ToList();
        Review(result, "已检查 IC 属性中的 MSL 标注；其他潮敏器件、等级选择及生产措施须由工艺工程师确认。",
            components.Select(c => $"{c.RefDes}: {string.Join(",", c.Properties.Where(p => p.Key.Contains("MSL", StringComparison.OrdinalIgnoreCase)).Select(p => p.Key + "=" + p.Value))} @{c.Page}"));
        if (missing.Count > 0)
        {
            result.Status = CheckStatus.Warning;
            result.Note += $" {missing.Count} 个 IC 未提取到 MSL 属性。";
        }
    }

    private static void CheckConnectorTestPoints(ChecklistResult result, DesignModel design, DesignFacts facts)
    {
        var nets = facts.Connectors.SelectMany(c => c.Nets.Except(c.HighSpeedNets, StringComparer.OrdinalIgnoreCase))
            .Where(name => !string.IsNullOrWhiteSpace(name) &&
                !design.Nets.Any(n => (n.DisplayName.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                    n.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) && n.IsHighSpeed))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var missing = nets.Where(n => !facts.TestPoints.Any(tp => tp.Net.Equals(n, StringComparison.OrdinalIgnoreCase))).ToList();
        Review(result, "按识别到的非高速连接器网络核对测试点；实际 PCB 测试焊盘和测试可达性仍需验证。", nets);
        if (missing.Count > 0)
        {
            result.Status = CheckStatus.Warning;
            result.Note += $" {missing.Count} 个网络未识别到测试点。";
            result.Evidence = "未识别到测试点: " + string.Join("; ", missing.Take(50));
        }
    }

    private static void CheckClockTestPoints(ChecklistResult result, DesignFacts facts, HighSpeedReport? highSpeed)
    {
        var clocks = facts.Clocks.SelectMany(c => c.OutputNets).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var net in highSpeed?.Nets.Where(n => n.SignalClass.Contains("Clock", StringComparison.OrdinalIgnoreCase))
                     ?? Enumerable.Empty<HighSpeedNet>()) clocks.Add(net.Net);
        var points = facts.TestPoints.Where(tp => clocks.Contains(tp.Net)).ToList();
        Review(result, "Clock 信号线上尽量不加测试点；需结合测试需要、分岔长度和 SI 评估决定。", clocks);
        if (points.Count > 0)
        {
            result.Status = CheckStatus.Warning;
            result.Note += $" 识别到 {points.Count} 个时钟网络测试点。";
            result.Evidence = string.Join("; ", points.Select(tp => $"{tp.RefDes}@{tp.Net} @{tp.Page}"));
        }
    }

    internal static bool TryValue(string text, bool capacitor, out double value)
    {
        value = 0;
        text = text.Trim().Replace("μ", "u").Replace("µ", "u").Replace("Ω", "");
        text = Regex.Replace(text, capacitor ? "(?i)F$" : "(?i)ohms?$", "").Trim();
        var match = Regex.Match(text, @"^(?<n>\d+(?:\.\d+)?)\s*(?<u>[RrKkMmGgPpNnUu]?)(?<tail>\d*)$");
        if (!match.Success) return false;
        var number = match.Groups["n"].Value;
        var tail = match.Groups["tail"].Value;
        if (tail.Length > 0) number += "." + tail;
        if (!double.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed)) return false;
        var unit = match.Groups["u"].Value;
        var factor = unit.ToLowerInvariant() switch
        {
            "p" when capacitor => 1e-12,
            "n" when capacitor => 1e-9,
            "u" when capacitor => 1e-6,
            "m" => capacitor ? 1e-3 : 1e6,
            "k" when !capacitor => 1e3,
            "g" when !capacitor => 1e9,
            "r" when !capacitor => 1,
            "" => 1,
            _ => double.NaN
        };
        value = parsed * factor;
        return double.IsFinite(value);
    }
}
