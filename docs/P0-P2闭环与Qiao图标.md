# P0–P2 闭环与 Qiao 图标版本（2026-11-25）

本轮范围为 2026-11-25 审查表中的 20 项问题，不宣称程序不存在其他未知缺陷。
旧发布与用户原始文件保留。最终入口：`dist/SCH-AI-Qiao-Final-20261125/SchAi.Desktop.exe`。
`SCH-AI-Qiao-20261125` 为本次测试迭代目录，曾因运行窗口文件锁造成发布未完成，不作为最终分发包。

## 20 项修复记录

| 编号 | 原问题 | 修复/避免策略 |
|---|---|---|
| 1 | 原子组绕过正则检查 | 原子组递归检查；未知节点默认拒绝；嵌套重复/重复分支的绕过回归测试 |
| 2 | ImageSharp 安全公告 | 移除 ImageSharp 依赖，Excel 转换采用 NPOI 2.5.6；覆盖为修复后的 ZIP/加密/配置依赖；NuGet 漏洞扫描不得隐藏公告 |
| 3 | 电源/地子串误判 | electrical.py 统一保守命名边界，PWRGOOD/PWR_GOOD/VDD_SENSE/信号电压后缀不自动作电源 |
| 4 | 跨页差分和同名覆盖 | 按页码集合和真实 net ID 配对；每页单独保留；差分引脚数量按 ID 核对 |
| 5 | 第三条导线歧义漏检 | 最小距离附近全部候选按根网络判断，不只看前两条 |
| 6 | PSpice 中段 T 接 | 空间索引进行点在线段投影匹配；无连接点的中部 X 交叉不合并 |
| 7 | 提取局部错误不可见 | errors.jsonl 消费并输出 EXTRACT-001；pin/net/net-member/致命错误阻止报告；数量/必需产物校验 |
| 8 | 重新分析覆盖历史报告 | 所有应用导出入口拒绝已有目标；提交最终 move 不覆盖；外部实例竞争同路径也不覆盖 |
| 9 | PSpice 悬空引脚不可靠 | 孤立声明引脚不分配伪网络；IC 引脚默认 Unknown；缺符号库以完整性告警明确输出，禁止用不完整模型证明通过 |
| 10 | 原始 false 和孤儿引用 | 明确 boolean 解析；未知 componentKey/netKey 拒绝；复核原始计数 |
| 11 | netmap 混成原生证据 | Net Class/Differential Pair/Impedance 独立来源标记；人工映射不提升到原生高置信 |
| 12 | C1A/R1A 漏识别 | 共享位号语法支持一个字母后缀，仍排除 CN/RV 等其他前缀 |
| 13 | GT/s 混为 Mbps | 统一 parse_signal_rate；GT/s/MT/s 保留文本线索，不数值转换为有效 Mbps |
| 14 | OPJ 选错 DSN | 显式引用优先；没有引用或引用失效不猜同名/唯一文件；越目录引用拒绝，提示直接选 DSN |
| 15 | 多 EXE 清单互覆盖 | 进程间 FileShare.None 锁；完整读改写、导入和报告提交受保护，异常退出自动释放；取消等待有界 |
| 16 | 报告成功而归档失败 | staged report + durable journal + report hash；失败保留恢复记录；项目加载恢复并补运行完成态；独立故障注入测试 |
| 17 | PDF 草稿编辑导致不可恢复 | Kind 使用下拉；保存前结构/坐标/关联校验；非法旧草稿可进入修复模式；未通过校验不覆盖草稿 |
| 18 | PDF 合并网后续页注释丢失 | NetModel 双端添加 Pages；注释索引/人工规则匹配确认后的页集合 |
| 19 | 连通性网格内存和耗时失控 | 线段网格 4096 上限、累计比较预算 200 万；超限明确失败并要求裁剪，不静默输出不完整网表；基准增加连通性 |
| 20 | 重导出/旧备注/小窗口 | 历史按最近 export JSON 加载；机器备注 BEGIN/END 区块替换，旧未分界备注归档 Prior Notes；列表紧凑五列，完整说明/证据在下方详情 |

## 图标

- 原始 `Qiao_Sch.ico` 保留，基于用户蓝色 Qiao 图案生成 `GUI/SCH-AI.Desktop/Assets/Qiao_Sch.ico`。
- 16/20/24/32/40/48/64/96/128/256 共 10 个 RGBA 图标帧，小尺寸适度锐化。
- 16/20/24 像素采用小尺寸光学校正版：简化原图立体阴影，独立绘制清晰白色 Qiao 字样和蓝色电路线；32–256 像素保留原始设计。小图不是把 256px 图片简单缩小。
- EXE ApplicationIcon、主窗口/PDF/对话框 WPF Icon 设置一致；固定 AppUserModelID 为 `Qiao.SchAi.Workbench`。
- `scripts/build-icon.py` 可重复生成；`scripts/verify-icon.ps1` 实际提取运行窗口大小图标及 EXE 图标。
- 如任务栏固定的是旧版快捷方式，取消旧固定后从新目录重新固定；程序不强制清空系统图标缓存或改用户固定项。

## 依赖决策

尝试 ImageSharp 3.2.1/3.2.0 时，Release 编译提示需要 Six Labors 许可证。
没有绕过许可检查、伪造 key 或改变项目许可证；改为不携带 ImageSharp 的 NPOI 2.5.6 转换路径。
覆盖 Portable.BouncyCastle=1.9.0、SharpZipLib=1.4.2、System.Drawing.Common/ConfigurationManager/Xml/Pkcs=10.0.15。
旧 NPOI 使用 Close 而非 IDisposable，已统一 WorkbookLifetime；Excel 格式矩阵全部回归。
仅声明本次 NuGet 扫描无已知公告，不等于绝对安全或任意未来输入无漏洞。

## 验证和边界

- C# 138 项、Python 157 项回归通过；完整性、错误路径、跨进程锁、报告中断恢复、正则原子组、PSpice T/X/孤立引脚等有新增用例。
- 本机真实 DSN smoke 完成并通过 xls/xlsx、原始哈希、真实 finding ID、旧结果 JSON 不变验证。
- 5000 网络基准：阻抗约 0.051s、最近线段约 0.008s、连通性约 0.054s、PSpice 约 0.223s（合成数据，不保证真实图纸相同比例）。
- 发布 EXE/GUI/图标的实际证据位于 `dist/SCH-AI-Qiao-Validation/`，以该目录最终文件为准。
- 原生 `WM_GETICON` 已验证在本机 125% DPI 下产生 20px/40px 两种图标；第一次验证发现 XAML 资源路径与发布复制位置不一致，已修正并重跑，未把首次失败记为成功。
- `final-icons/icon-verification.json` 和对应 PNG：最终 EXE 原生大小图标、EXE 图标均已提取验证；小图为光学校正版。
- `final-gui-sch-pdf/validation-summary.json`：最终 EXE 启动/导航/102 项 PSpice 报告/搜索、PDF 草稿不误报失败且不生成未批准报告通过。
- `final-gui-dsn/validation-summary.json`：最终 EXE 真实 Cadence DSN 分析、102 项报告、搜索筛选及原图/模板 SHA256 不变通过。
- `final-smoke-dsn/summary.json`：服务级真实 DSN 的 xlsx 生成、xls 重导出、旧结果 JSON 不变及定位 ID 有效通过。
- `final-published-regressions.json`：直接加载发布包模块复核正则绕过拒绝、信号/电源边界、页码差分、第三线歧义、跨页注释、高速统计、图标帧通过。
- `dependency-audit-final.json`：当前整个 solution 的 NuGet 扫描无已知漏洞记录，未屏蔽公告；CI 使用相同扫描方式。
- 最终 GUI 功能验证明确跳过截图与最小化/最大化状态检查（当前桌面环境不可可靠捕获），未将跳过项目记为通过。
- 仍需要外部 Python；DSN 需要 Cadence，扫描 PDF 需要 Tesseract。缺证据不自动 OK，人工签核不自动填写。
- 不支持补造不存在的符号库引脚、从原理图证明 PCB 实测阻抗；此类能力边界通过拒绝/告警避免误判，不宣称已实现完整 CAD 解析器。
