# AI编写PLC程序 · LogicVerse 逻域

[简体中文](#简体中文) | [English](#english)

> 用中文描述控制逻辑，AI 生成 SCL / 梯形图，直接写入西门子 TIA Portal 项目并编译。
> Describe your control logic in plain Chinese, let AI generate SCL / LAD, write it into a Siemens TIA Portal project and compile it.

![License](https://img.shields.io/badge/license-MIT-blue)
![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11-lightgrey)
![.NET](https://img.shields.io/badge/.NET%20Framework-4.8-512BD4)
![Free](https://img.shields.io/badge/price-永久免费-red)

> **🐞 发现 Bug 或有建议？** 请在本仓库提 [Issue](https://github.com/xie03300/-ai-plc/issues)，或联系 QQ：**2811143133**
>
> **Found a bug or have a suggestion?** Open an [Issue](https://github.com/xie03300/-ai-plc/issues), or reach me on QQ: **2811143133**

---

> ## ⚠️ 禁止收费声明
>
> **本项目永久免费。任何个人或组织不得将本项目（含源码、修改版、编译产物、安装包、镜像站点或基于它的服务）用于向他人收取费用。**
>
> 包括但不限于：售卖安装包或源码、售卖激活码/卡密/授权、代激活、付费预装、把本项目作为付费课程的唯一交付物、以「技术支持」「代部署」名义变相收费。
>
> 发现违规收费行为，作者保留追究法律责任、向平台举报并要求下架的权利。
> 如果你是**花钱**拿到这个软件的，请立即申请退款，并在本仓库提 Issue 举报售卖渠道。
>
> 详见 [NOTICE](NOTICE)。

> ## ⚠️ No-Resale Notice
>
> **This project is free, forever. No individual or organization may charge others for it** — including its source code, modified versions, builds, installers, mirrors, or services based on it (selling installers/source, selling activation codes, paid pre-installation, using it as the sole deliverable of a paid course, disguised fees such as "paid support" or "paid deployment").
>
> Violations will be pursued with legal action and platform takedown requests. If you **paid** for this software, demand a refund and report the seller in this repository's Issues.
>
> See [NOTICE](NOTICE).

---

## 简体中文

### 这是什么

一个 Windows 桌面程序（WPF，.NET Framework 4.8）：你把工艺要求用中文说清楚，它调用你自己的 AI 接口生成 SCL 代码或梯形图，再通过 **TIA Openness** 写进本机博途（TIA Portal）工程里、编译并回传结果。附带的「陪学」「入门」「演练」页面可以边用边学，没装 PLC 也能把逻辑在软件里跑一遍。

**完全免费、开源、无任何授权校验**：没有激活码、没有卡密、没有联网验证、没有使用统计。程序不内置任何人的 AI Key，用自己的接口即可。

### 功能

| 页面 | 作用 |
| --- | --- |
| 项目 | 打开博途工程、选择 CPU、查看工程里真实的 PLC 变量表（只读） |
| 编写 | 中文需求 → SCL；支持「只改一处」的增量修改；一键写入块并编译 |
| 全能AI | 带工具调用的 AI 助手：能调本软件功能，也能操作电脑（点击、输入、读屏、文件/命令） |
| 梯形图 | AI 按 LAD 样式画触点/线圈/并联分支/定时器/计数器，可编辑、可转 SCL、可写变量表 |
| 入门 | 9 个知识模块、17 课，含代码示例、博途操作步骤和自测判分 |
| 陪学 | 通用 PLC 知识库（12 个知识板块 + 6 个行业场景），逐行讲解生成的代码 |
| 演练 | 软件内软 PLC：拨输入开关看输出、定时器走时间、单步/连续扫描、高亮当前行 |
| 日志 | 执行记录、编译输出、AI 审计日志 |

其他要点：

- **附件输入**：编写页 / 梯形图页可以贴图片或 PDF（如设备说明书、手绘流程图），作为多模态输入交给模型（PDF 由内置 PDFium 渲染）。
- **环境诊断与修复**：本机 Openness 权限不全时，导航里会出现「AI 安装」页，一键把当前账户加入 `Siemens TIA Openness` 组并把本程序登记进白名单。
- **安全闸门**：AI 执行命令、删除/覆盖文件、结束进程等高风险操作会弹窗确认，全过程写入 `%APPDATA%\LogicVerse\agent-audit.log`。

### 环境要求

- Windows 10 / 11（x64）
- [.NET Framework 4.8](https://dotnet.microsoft.com/download/dotnet-framework/net48)（Win10 1903+ / Win11 一般已自带）
- 西门子 **TIA Portal V15.1 ~ V21**，安装时勾选 **Openness** 组件
- 编译源码需要 **.NET SDK**（能 `dotnet build` net48 目标即可）

### 快速开始

```powershell
# 1. 编译
dotnet build .\Ui\TiaOpennessController.Ui.csproj -c Release

# 2. 运行（首次会提示配置 AI 接口）
.\Ui\bin\Release\net48\LogicVerse.exe
```

可选：生成安装包（需要 [Inno Setup 6](https://jrsoftware.org/isdl.php)）

```powershell
powershell -ExecutionPolicy Bypass -File .\Installer\构建安装包.ps1
```

### 配置 AI 接口

每个使用者填自己的接口，程序不含任何内置 Key。两种方式任选：

1. **界面设置**（推荐）：启动后打开「设置」，填 Base URL、模型名、API Key，保存即生效。
2. **环境变量**：`TIA_LLM_BASE_URL`、`TIA_LLM_API_KEY`、`TIA_LLM_MODEL`。

任何 **OpenAI 兼容** 的 `/chat/completions` 接口都可以，例如 DeepSeek、OpenAI、通义千问（DashScope 兼容模式）、智谱 GLM 等；模型支持 `tools` 时走原生函数调用，不支持时自动退回 JSON 指令。

配置保存在 `%APPDATA%\LogicVerse\settings.json`，其中 API Key 用 Windows DPAPI 按当前账户加密，换账户/换机器需重新填写。

### 目录结构

```
.
├─ LlmClient.cs                       # AI 接口封装：请求、流式、工具调用、JSON 兜底
├─ Ui/
│  ├─ TiaOpennessController.Ui.csproj # 界面工程（程序集名 LogicVerse）
│  ├─ App.xaml(.cs)                   # 启动、程序集解析、环境修复入口
│  ├─ MainWindow.xaml(.cs)            # 主界面：导航、页面切换、设置
│  ├─ MainWindow.Agent.cs             # 全能AI：系统提示、工具定义、工具分发
│  ├─ MainWindow.Setup.cs             # 「AI 安装」页：环境诊断与一键修复
│  ├─ AgentRunner.cs                  # 多轮工具调用循环
│  ├─ AgentSafety.cs                  # 风险分级、确认凭证、审计日志
│  ├─ AgentComputer.cs                # 电脑操控执行层（Win32 / UI Automation / 剪贴板）
│  ├─ Ladder.cs / LadderView.cs       # 梯形图模型、渲染、求值、转 SCL
│  ├─ LadderEditorView.cs             # 梯形图编辑交互
│  ├─ SclProgram.cs / SclSimulator.cs # SCL 解析与软 PLC 仿真
│  ├─ OpennessRuntime.cs              # TIA Openness 连接与项目读写
│  ├─ PublicApiLocator.cs             # 按本机安装版本定位 Siemens.Engineering.dll
│  ├─ EnvironmentFixer.cs             # Openness 权限组 / 白名单修复
│  ├─ PdfRenderer.cs                  # PDFium 渲染（附件功能）
│  ├─ TutorKnowledge.cs / SimPage.xaml(.cs) # 陪学 / 演练页
│  ├─ SettingsStore.cs / SettingsWindow.xaml(.cs) # AI 配置（DPAPI 加密）
│  └─ Assets/, Native/pdfium.dll
└─ Installer/                         # Inno Setup 脚本、环境配置脚本、使用说明
```

### 说明与免责

- 本项目与西门子（Siemens）无任何隶属或背书关系，TIA Portal / Openness 的使用需遵守你已有的西门子许可。
- **不随包分发 `Siemens.Engineering.dll`**：程序运行时从本机博途的 `PublicAPI` 目录动态加载。
- AI 生成的代码**必须人工复核**，尤其是地址、块名和工艺互锁；请先在测试项目上验证，再考虑用于生产项目。
- 软件按现状提供，不对因使用产生的设备损坏、停机或数据丢失承担责任。

第三方组件：[PDFium](https://pdfium.googlesource.com/pdfium/)（BSD-3-Clause，位于 `Ui/Native/pdfium.dll`）。

### 许可证

[MIT](LICENSE)。请同时阅读 [NOTICE](NOTICE)：本项目永久免费，禁止任何形式的付费转售与变相收费。

---

## English

### What it is

A Windows desktop app (WPF, .NET Framework 4.8). You describe the control requirement in plain Chinese; the app calls **your own** OpenAI-compatible AI endpoint to generate SCL code or a ladder diagram, then writes it into a local **TIA Portal** project through **TIA Openness**, compiles it and reports the result. Built-in tutor, beginner course and simulator pages let you learn and test logic without real hardware.

**Free and open source, with zero license enforcement**: no activation codes, no keys, no online checks, no telemetry. No AI key is bundled — bring your own.

### Features

| Page | Purpose |
| --- | --- |
| Project | Open a TIA project, pick a CPU, browse the real PLC tag tables (read-only) |
| Write | Chinese requirement → SCL; incremental "change just this part" edits; write block + compile in one click |
| Agent | Tool-calling AI assistant that can drive the app itself and also operate the desktop |
| Ladder | AI draws LAD-style contacts/coils/branches/timers/counters; editable, convertible to SCL, tags writable |
| Basics | 9 modules, 17 lessons with samples, TIA steps and self-check quizzes |
| Tutor | General PLC knowledge base (12 topics + 6 industry scenarios) explaining generated code line by line |
| Simulate | In-app soft PLC: toggle inputs, watch timers, single-step or continuous scan, highlight current line |
| Log | Execution records, compile output and AI audit log |

Other highlights:

- **Attachments**: paste images or PDFs (datasheets, hand-drawn flows) on the Write / Ladder pages as multimodal input; PDFs are rendered by the bundled PDFium.
- **Environment doctor**: if Openness permissions are incomplete, an "AI Setup" page appears and can add the current account to the `Siemens TIA Openness` group and whitelist this executable.
- **Safety gates**: risky actions (running commands, deleting/overwriting files, killing processes) require explicit confirmation; everything is written to `%APPDATA%\LogicVerse\agent-audit.log`.

### Requirements

- Windows 10 / 11 (x64)
- [.NET Framework 4.8](https://dotnet.microsoft.com/download/dotnet-framework/net48)
- Siemens **TIA Portal V15.1 – V21** installed **with the Openness component**
- **.NET SDK** to build from source (any SDK able to target net48)

### Quick start

```powershell
# 1. Build
dotnet build .\Ui\TiaOpennessController.Ui.csproj -c Release

# 2. Run (you will be asked to configure the AI endpoint on first launch)
.\Ui\bin\Release\net48\LogicVerse.exe
```

Optional — build the installer (requires [Inno Setup 6](https://jrsoftware.org/isdl.php)):

```powershell
powershell -ExecutionPolicy Bypass -File .\Installer\构建安装包.ps1
```

### Configure the AI endpoint

Use your own endpoint; nothing is hard-coded. Pick either way:

1. **In the app** (recommended): open *Settings*, fill Base URL, model and API key.
2. **Environment variables**: `TIA_LLM_BASE_URL`, `TIA_LLM_API_KEY`, `TIA_LLM_MODEL`.

Any **OpenAI-compatible** `/chat/completions` endpoint works — DeepSeek, OpenAI, DashScope (Qwen), Zhipu GLM, etc. Native function calling is used when the model supports `tools`, otherwise it falls back to JSON instructions.

Settings live in `%APPDATA%\LogicVerse\settings.json`; the API key is encrypted with Windows DPAPI for the current account, so re-enter it after switching accounts or machines.

### Safety notes & disclaimer

- Not affiliated with or endorsed by Siemens. Use of TIA Portal / Openness is subject to your existing Siemens license.
- `Siemens.Engineering.dll` is **not** redistributed; it is loaded at runtime from the local `PublicAPI` folder.
- AI-generated code **must be reviewed by a human** (addresses, block names, interlocks). Validate on a test project before any production use.
- Provided "as is", without warranty of any kind.

Third-party: [PDFium](https://pdfium.googlesource.com/pdfium/) (BSD-3-Clause, `Ui/Native/pdfium.dll`).

### License

[MIT](LICENSE). Please also read [NOTICE](NOTICE): the project is free forever and any paid
resale or disguised charging is prohibited.
