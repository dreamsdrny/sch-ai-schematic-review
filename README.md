# sch-ai-schematic-review
功能一：提取原理图页、器件、网络等信息，整理电源、时钟、差分信号等，识别网络问题，留存溯源信息。不同格式文件适配对应解析方案，原理图无法验证 PCB 阻抗、线长等，结论分四类，避免关键词误判合格。 功能二：自动评估102 项检查项，对齐模板行号，缺证据不自动 OK，中英文不一致项单独提示，无法核验项留人工复核，签核由工程师填写。

## 当前版本

- 运行：`dist/SCH-AI-Compact-Workbench/SchAi.Desktop.exe`（Windows x64 自包含 .NET 发布）。
- GUI 默认窗口不超过屏幕工作区面积的一半，支持最小化/最大化、调整大小及 80%～125% 内容缩放。
- 代码按功能整理：`GUI/` 界面、`Application/` 编排、`IO/` 提取/解析/报告、`Data/` 存储与资料、`Core/` 模型、`Engine/` 规则、`Tests/` 测试。
- 开发与使用：[docs/开发文档.md](docs/开发文档.md)。
- 发布：`powershell -ExecutionPolicy Bypass -File scripts/publish.ps1 -Output dist/新版本目录`。
- GUI 验证：`powershell -ExecutionPolicy Bypass -File scripts/test-gui.ps1`。

Python 环境需另行安装；`.dsn/.opj/.dsh` 还需 Cadence，扫描 PDF OCR 需 Tesseract。
**分发时请复制整个发布目录，不要只复制 EXE。** 历史发布与用户工作区保留不变。
