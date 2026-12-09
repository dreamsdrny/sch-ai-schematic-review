# sch-ai-schematic-review
功能一：提取原理图页、器件、网络等信息，整理电源、时钟、差分信号等，识别网络问题，留存溯源信息。不同格式文件适配对应解析方案，原理图无法验证 PCB 阻抗、线长等，结论分四类，避免关键词误判合格。 功能二：自动评估102 项检查项，对齐模板行号，缺证据不自动 OK，中英文不一致项单独提示，无法核验项留人工复核，签核由工程师填写。

## 当前版本

- 运行：`dist/SCH-AI-Appearance-Final-20261125/SchAi.Desktop.exe`（Windows x64 自包含 .NET 发布，Qiao 图标）。
- 仓库只上传源码：`dist/` 发布目录、设计数据、检查表模板均不入库；需要可执行程序时按下方 `scripts/publish.ps1` 本地生成。
- 新增 **DSN 原理图浏览器**（OrCAD Capture 风格）：主界面“项目与文件 → 打开 DSN 原理图浏览器”或底部“原理图浏览器”按钮；**支持命令行直开**（`SchAi.Desktop.exe 设计.dsn`，资源管理器右键“打开方式”选本程序后双击 .dsn 即可查看）与**拖放打开**（拖到主窗口或浏览器窗口）；页面树 + Design Cache + 网络列表页签、导线/总线入口/器件/网络标注/结点/页面注释图形几何渲染、引脚编号与引脚名标注、图纸网格参考、跨页信号追踪（双击跨页连接符跳转 + 页间引用标注）、属性全文查找与结果面板、网络成员交叉探针跳页、网络高亮、缩放平移、导出页面 PNG。提取端 `extract_design.tcl` 新增只读几何导出（`graphics.jsonl` 等，逐图元容错）；库符号真实图形需 Cadence C++ SDK（开发文档第 22 节）。
- 中英文、浅深色、自定义背景和项目菜单说明：[docs/界面语言主题与背景.md](docs/界面语言主题与背景.md)。
- 本轮 20 项问题闭环与依赖说明：[docs/P0-P2闭环与Qiao图标.md](docs/P0-P2闭环与Qiao图标.md)。
- 第 7–12 项加固、基准与限制：[docs/加固7-12与性能验证.md](docs/加固7-12与性能验证.md)。
- 本次正确性修复与边界说明：[docs/正确性修复与验证.md](docs/正确性修复与验证.md)。旧发布目录保留。
- GUI 默认窗口不超过屏幕工作区面积的一半，支持最小化/最大化、调整大小及 80%～125% 内容缩放。
- 代码按功能整理：`GUI/` 界面、`Application/` 编排、`IO/` 提取/解析/报告、`Data/` 存储与资料、`Core/` 模型、`Engine/` 规则、`Tests/` 测试。
- 开发与使用：[docs/开发文档.md](docs/开发文档.md)。
- 代码与架构梳理：[docs/架构总览.md](docs/架构总览.md)。
- 上传要求（只上传代码，构建产物/设计数据/凭据不入库）：[docs/上传文件要求.md](docs/上传文件要求.md)；提交前运行 `powershell -ExecutionPolicy Bypass -File scripts/verify-upload.ps1`。
- 发布：`powershell -ExecutionPolicy Bypass -File scripts/publish.ps1 -Output dist/新版本目录`。
- GUI 验证：`powershell -ExecutionPolicy Bypass -File scripts/test-gui.ps1`。

Python 环境需另行安装；`.dsn/.opj/.dsh` 还需 Cadence，扫描 PDF OCR 需 Tesseract。
**分发时请复制整个发布目录，不要只复制 EXE。** 历史发布与用户工作区保留不变。
