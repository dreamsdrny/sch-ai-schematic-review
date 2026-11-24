# 生成 SCH-AI 介绍 PPT（通过 PowerPoint COM）。
# 用法： powershell -NoProfile -ExecutionPolicy Bypass -File docs\build-ppt.ps1
$ErrorActionPreference = "Stop"

$outPath = Join-Path $PSScriptRoot "SCH-AI-介绍.pptx"
if (Test-Path $outPath) { Remove-Item $outPath -Force }

$slides = @(
  @{ T = "SCH-AI 原理图工程分析工具"; Sub = @(
      "从 OrCAD Capture / PSpice 到检查表自动填写",
      "设计数据提取 · 规则分析 · 高速信号与阻抗识别 · Check-list 自动填写",
      "" ) },
  @{ T = "项目简介"; L = @(
      "把原理图设计文件变成可分析、可核对、可交付的数据",
      "输入：OrCAD .dsn / .opj，PSpice .sch",
      "输出：结构化模型 + 设计资料 + 高速/阻抗识别 + 自动填写的 Excel 检查表",
      "目标：替代/辅助原理图评审中的重复、易漏人工检查，并给出可核对的证据" ) },
  @{ T = "核心能力"; L = @(
      "多格式导入：.dsn（Capture 设计）/ .opj（项目，自动解析 .dsn）/ .sch（PSpice）",
      "原理图数据提取：页 / 器件 / 引脚 / 网络的完整数据",
      "规则分析：位号、值/封装、网络连接、电源/时钟/连接器/Reset/JTAG/测试点",
      "设计资料：电源树、连接器、时钟、保护器件、复位网络、JTAG、测试点、差分对",
      "高速信号识别：协议分类、差分对、器件速率、串阻端接、连接器额定速率",
      "阻抗与等长：目标阻抗、阻抗控制判定、等长分组与 skew 建议",
      "Check-list 自动填写：逐条判定 + 证据，保留人工复核项" ) },
  @{ T = "系统架构"; L = @(
      "分层设计，边界清晰：",
      "",
      "Desktop(WPF) ── 交互 / 编排 / 报告",
      "   │",
      "   ├─ Engine     检查表评估（规则→条目映射）",
      "   ├─ Reports    Excel 模板读取 / 报告写入（ClosedXML）",
      "   ├─ Adapter    提取适配（Cadence Tcl / PSpice）",
      "   ├─ Data       工作区 / 存储 / 哈希 / JSON",
      "   └─ Core       领域模型 + 通用服务",
      "",
      "Core ◀── 进程调用 ──▶ SCH-AI.Parser (Python)",
      "                       normalize / analysis / facts / highspeed / pspice" ) },
  @{ T = "项目组成（8 个）"; L = @(
      "SCH-AI.Core     领域模型 + 通用服务（文件识别 / Python 运行器）",
      "SCH-AI.Data     工作区管理 + 存储（JSON / SHA256）",
      "SCH-AI.Adapter  提取适配器（Tcl 抽取 / PSpice .sch）",
      "SCH-AI.Parser   Python 解析器 schai_parser",
      "SCH-AI.Engine   ChecklistEvaluator",
      "SCH-AI.Reports  Excel 读写 + Facts 表",
      "SCH-AI.Desktop  WPF 桌面应用",
      "SCH-AI.Tests    xUnit 测试",
      "（SCH-AI.Server 为占位）" ) },
  @{ T = "技术栈与环境"; L = @(
      ".NET SDK 10.0.403（global.json 锁定）",
      "WPF（net10.0-windows，仅桌面项目）",
      "Python ≥ 3.11；pydantic>=2.8、networkx>=3.2",
      "Cadence SPB（可选，.dsn/.opj 提取用；实测 17.4）",
      "ClosedXML 0.105.1（Excel）",
      "测试：xUnit + Microsoft.NET.Test.Sdk；Python 用 pytest",
      "",
      "本机 SDK 若无 PATH，可用：D:\Evan\tools\dotnet\dotnet.exe",
      "Python 虚拟环境：仓库根 .venv" ) },
  @{ T = "端到端数据流"; L = @(
      "① 导入：识别类型 → SHA256 取前 16 位作 DesignId → 复制到 raw 并设只读",
      "② 提取：",
      "     .dsn/.opj → Cadence tclsh + orDb_Dll_Tcl64.dll 执行 extract_design.tcl",
      "     .sch     → Python schai_parser.pspice_sch",
      "③ 归一化与分析（Python schai_parser）：",
      "     design.json（模型）→ facts.json（资料）",
      "     → highspeed.json（高速/阻抗）→ analysis.json（规则发现）",
      "④ 评估与报告（C#）：",
      "     ChecklistEvaluator → checklist-results.json",
      "     ChecklistReportWriter → ...ReV1.0-filled.xlsx" ) },
  @{ T = "输入格式支持"; L = @(
      ".dsn  OrCAD Capture 设计（主）",
      ".opj  OrCAD 项目 —— 自动解析内部 .dsn 引用",
      ".sch  PSpice 原理图 —— 纯 Python 解析（分节 + 并查集连通性）",
      "",
      "文件识别：DesignFileDetector（扩展名 + .opj 内 .dsn 解析）",
      "去重：内容哈希（同一文件重复导入自动复用）",
      "归档：原始文件复制到工作区并设为只读，保证可追溯" ) },
  @{ T = "提取层：Cadence Tcl / Dbo"; L = @(
      "extract_design.tcl（只读，不修改设计）：",
      "  · 打开 Design → 遍历 Views → Schematics → Pages",
      "  · 每页导出 components / pins / nets（JSONL）",
      "  · 器件输出全部 effective properties（Part Number/MPN/Footprint/PartType…）",
      "  · 网络输出 properties（未来若含 Impedance/Net Class/Diff Pair 会自动采用）",
      "",
      "CaptureTclAdapter：启动 tclsh、超时控制、日志、读 summary.json",
      "CadenceOptions：探测 CDS_INST_DIR 或 C:\Cadence\SPB_*" ) },
  @{ T = "核心数据模型"; L = @(
      "DesignModel：Summary / Pages / Components / Pins / Nets",
      "ComponentModel：位号、值、PartNumber、Footprint、Description、PartType、属性",
      "PinModel：编号 / 名称 / 类型（电源/地/NoConnect）/ 网络",
      "NetModel：名称 / 别名 / 成员 + 高速注解",
      "AnalysisResult / CheckFinding：规则发现、严重级别、证据",
      "DesignFacts：电源树 / 连接器 / 时钟 / 保护 / 复位 / JTAG / 测试点 / 差分对",
      "HighSpeedReport / HighSpeedNet：高速信号与阻抗/等长",
      "ChecklistTemplateInfo / ChecklistRunResult：检查表模板与结果",
      "",
      "契约：Python 输出 camelCase；C# 大小写不敏感反序列化，字段一一对应" ) },
  @{ T = "规则分析（analysis.py）"; L = @(
      "DATA-001/002   缺失 / 重复位号",
      "DATA-003/004/005   缺 Value / Footprint / PartNumber",
      "DATA-006   引脚未连接且未标记 NoConnect",
      "NET-001/002/003   单引脚 / 未命名 / 同名跨页网络",
      "NET-004   电源网络未连接 IC",
      "IC-001/002/003    IC 电源/地未连接、缺去耦电容",
      "IC-004/005    控制引脚悬空、引脚未映射网络",
      "PWR-001/002   电源网络无源/缺去耦（基于 facts）",
      "CLK-001  CON-001  RST-001  JTAG-001  TP-001  DIFF-001" ) },
  @{ T = "设计资料提取（facts.py）"; L = @(
      "powerRails      电源网络、电压推断、源器件、负载 IC、去耦电容",
      "connectors      脚数、GND 脚、网络、高速网、未连接脚",
      "clocks          晶振/OSC、输出网、负载电容、目标 IC",
      "protection      TVS / ESD / 压敏 / GDT 及其网络",
      "resets          复位网络、接收方、上/下拉、串阻、到地电容",
      "jtagPins        TDI/TMS/TCK/TDO/TRST 及网络、上下拉",
      "testPoints      测试点、所在网络、就近接地测试点",
      "differentialPairs   差分对（_P/_N、+/-、_DP/_DN…）",
      "ddrRefs / ethernetRefs  关键词命中的器件" ) },
  @{ T = "高速信号识别：多信号打分"; L = @(
      "实测：Cadence .dsn 网络上没有阻抗/约束/NetClass 属性 → 必须派生",
      "（但提取层已导出网络 properties，未来有约束会自动优先采用）",
      "",
      "识别来源（证据）：",
      "  A 协议名称：RGMII/OSPI/USB/PCIe/SATA/HDMI/LVDS/MIPI/DDR/CAN/MDIO/CLK…",
      "  B 差分对结构：_P/_N、+/-、_DP/_DN",
      "  C 器件额定速率：从 description 解析 16Gbps / 133MHZ / 5MBPS",
      "  D 时钟源：partType Crystal/OSC + 频率",
      "  E 串阻端接：2 脚电阻桥接 X 与 X_R（22/10/33/49.9R…）",
      "  F 连接器额定速率：BTB 16Gbps → 传播到差分/高速网",
      "  G 保护器件：网络挂 TVS/ESD → 对外接口" ) },
  @{ T = "阻抗判定：阈值与默认表"; L = @(
      "阈值：时钟 ≥ 50 MHz，数据 ≥ 100 Mbps（差分对无条件计入）",
      "",
      "目标阻抗（默认，可按公司规范调整）：",
      "  Ethernet MDI / BASE-T1   100Ω ±15%",
      "  LVDS / MIPI              100Ω ±10%",
      "  USB 2.0 90Ω    PCIe 85Ω    SATA/HDMI 100Ω",
      "  RGMII / OSPI / SPI       50Ω ±10%",
      "  DDR                      40–50Ω SE / DQS 差分 100Ω",
      "  时钟 ≥50MHz              50Ω ±10%",
      "",
      "不需阻抗控制：CAN/CAN-FD、LIN、UART、I2C、JTAG、控制类",
      "未知差分协议（如 DB_CHx）→ 需确认介质：同轴 50Ω / STP 100Ω" ) },
  @{ T = "高速/阻抗识别效果（MB 主板实测）"; L = @(
      "高速网络 88｜差分对 12｜需阻抗控制 88｜待人工确认 63",
      "",
      "类别分布：",
      "  Unclassified(review) 63   RGMII 49   Differential(unclassified) 22",
      "  Clock 16   OSPI/QSPI 14   CAN 11   Control 5   UART 4",
      "  Ethernet MDI 2   LVDS 1",
      "",
      "差分对：DB_CHA..K、ETH_OUT_P/N、Laser_Trig_P/N",
      "串阻端接：RGMII 22R、OSPI/SPI 10R、CAN 33R2 正确关联",
      "LB 板近空、PB 板 ETH+CAN —— 无夸张误报" ) },
  @{ T = "可维护性：规则注册表"; L = @(
      "highspeed.py 顶部集中定义常量与规则表，便于扩展：",
      "",
      "RULES = [",
      "  Rule(HS-CADENCE,    100, _rule_cadence),     # Cadence 约束优先",
      "  Rule(HS-NAME-PROTO,  90, _rule_protocol_name),",
      "  Rule(HS-DEV-RATE,    80, _rule_device_rate),",
      "  Rule(HS-CLOCK-SRC,   80, _rule_clock_source),",
      "  Rule(HS-SERIES-R,    70, _rule_series_termination),",
      "  Rule(HS-CONN-RATING, 70, _rule_connector_rating),",
      "  Rule(HS-DIFFPAIR,    60, _rule_diff_pair),",
      "  Rule(HS-UNNAMED,     20, _rule_unnamed_candidate),",
      "]",
      "",
      "新增协议：追加一行 PROTOCOL_RULES；新增证据：写函数并注册" ) },
  @{ T = "Check-list 自动填写"; L = @(
      "模板：Checklist/Schematic Design Check List_ReV1.0.xlsx（check list 表 86 项）",
      "表头：项目名 C1、评审人 C2、评审日期 F2",
      "数据列：E=符合标准(状态)  F=原因说明(结论+证据)  G=检查戳",
      "",
      "ChecklistEvaluator：按条目号映射评估逻辑",
      "  · 可判定 → 结论 + 证据",
      "  · 不可判定 → 保留 Review/Unknown，并把相关信息写入 F 列（前缀 [SCH-AI]）",
      "",
      "输出：复制模板生成 ...ReV1.0-filled.xlsx",
      "     追加 SCH-AI Summary（汇总）与 SCH-AI Facts（资料）工作表" ) },
  @{ T = "桌面 GUI 界面"; L = @(
      "工具条：新建项目 / 导入设计 / 运行解析与检查 / 打开报告 / 打开工作区",
      "",
      "标签页：",
      "  概览        设计摘要（页/器件/引脚/网络/IC、未连接、发现数）",
      "  器件        可搜索器件表",
      "  网络        网络表（含 HS、目标阻抗两列）+ 成员明细",
      "  IC 关系     选择 IC，查看逐引脚网络/连接器件/去耦电容",
      "  检查结果    规则发现 + 证据",
      "  检查表填充  逐项结果",
      "  设计资料    电源树/连接器/时钟/保护/复位/JTAG/测试点/差分对",
      "  高速信号/阻抗  汇总 + 筛选（仅需阻抗控制/含待确认）+ 端点/端接明细" ) },
  @{ T = "构建与运行"; L = @(
      "构建 / 测试：",
      "  dotnet build SCH-AI.slnx",
      "  dotnet test  SCH-AI.slnx",
      "  （本机 SDK 未在 PATH 时用 D:\Evan\tools\dotnet\dotnet.exe）",
      "",
      "Python 环境：",
      "  python -m venv .venv",
      "  .venv\Scripts\python.exe -m pip install -r IO\SCH-AI.Parser\requirements.txt",
      "",
      "运行桌面：dotnet run --project SCH-AI.Desktop",
      "启动时自动检测 Cadence Tcl 与 Python 解析器环境" ) },
  @{ T = "测试与验证"; L = @(
      "Python：pytest（pipeline / facts / highspeed / pspice_sch）",
      "C#：dotnet test（检查表 / 文件识别 / 工作区 / FactsAndReport / HighSpeed 契约）",
      "真板回归：用 circuit schematic 的 4 个 .dsn 端到端验证",
      "",
      "当前状态：",
      "  Python 12 passed",
      "  C# 13 passed",
      "  dotnet build 0 警告 0 错误" ) },
  @{ T = "扩展与后续路线"; L = @(
      "扩展：",
      "  新增高速协议 → PROTOCOL_RULES 追加一行",
      "  新增识别证据 → 写 _my_rule 并注册到 RULES",
      "  调整阈值 → CLOCK_MHZ_THRESHOLD / DATA_MBPS_THRESHOLD",
      "  新增设计资料 → facts.py + models.py + C# DesignFacts.cs",
      "  新增检查条目判定 → ChecklistEvaluator 按条目号加分支",
      "",
      "后续：",
      "  接入 PCB(.brd) 走 Allegro SKILL（axlGetImpedance / axlSegDelayAndZ0）",
      "  → 实现 目标阻抗 vs 实测阻抗 / 等长偏差 闭环",
      "  将高速/阻抗结果写入检查表并升级条目 55/57/58 为可判定项" ) },
  @{ T = "谢谢"; Sub = @(
      "SCH-AI 原理图工程分析工具",
      "设计数据提取 · 规则分析 · 高速与阻抗识别 · Check-list 自动填写",
      "" ) }
)

$ppt = New-Object -ComObject PowerPoint.Application
try {
    $pres = $ppt.Presentations.Add()
    $index = 0
    foreach ($s in $slides) {
        $index++
        if ($s.ContainsKey("Sub")) {
            $slide = $pres.Slides.Add($index, 1)   # ppLayoutTitle
            $slide.Shapes.Title.TextFrame.TextRange.Text = $s.T
            $sub = $slide.Shapes.Placeholders.Item(2).TextFrame.TextRange
            $sub.Text = ($s.Sub -join "`r")
            $sub.Font.Size = 18
        }
        else {
            $slide = $pres.Slides.Add($index, 2)   # ppLayoutText
            $slide.Shapes.Title.TextFrame.TextRange.Text = $s.T
            $body = $slide.Shapes.Placeholders.Item(2).TextFrame.TextRange
            $body.Text = ($s.L -join "`r")
            $body.Font.Size = 16
        }
    }
    $pres.SaveAs($outPath, 24)   # ppSaveAsOpenXMLPresentation
    $pres.Close()
    Write-Output ("OK: {0} slides -> {1}" -f $slides.Count, $outPath)
}
finally {
    $ppt.Quit()
    [System.Runtime.InteropServices.Marshal]::ReleaseComObject($ppt) | Out-Null
}
