<div align="center">

# CacheCleaner

**C盘缓存清理工具 · Windows 磁盘深度清理**

**系统缓存 · AI 开发工具 · 项目工程产物 · 重复文件 —— 一个 exe 全覆盖**

[![Release](https://img.shields.io/github/v/release/JiangSuRan/CacheCleaner?color=blue&label=%E6%9C%80%E6%96%B0%E7%89%88%E6%9C%AC)](https://github.com/JiangSuRan/CacheCleaner/releases)
[![.NET](https://img.shields.io/badge/.NET-10.0-blueviolet)](https://dotnet.microsoft.com/)
[![Platform](https://img.shields.io/badge/Windows-10%20%2F%2011-0078D4)](https://github.com/JiangSuRan/CacheCleaner/releases)
[![License](https://img.shields.io/badge/License-MIT-green)](#license--许可证)

[![Rules](https://img.shields.io/badge/%E5%86%85%E7%BD%AE%E8%A7%84%E5%88%99-151%E6%9D%A1-teal)](#核心能力)
[![Agents](https://img.shields.io/badge/Agent%E6%94%B6%E5%BD%95-18%E4%B8%AA-blue)](#agent-收录目录)
[![Artifacts](https://img.shields.io/badge/%E5%8F%AF%E5%86%8D%E7%94%9F%E4%BA%A7%E7%89%A9-32%E9%A1%B9-orange)](#核心能力)

*自包含单文件 · 免安装 · 零依赖 · 数据安全优先 · 全程可审计*

**简体中文** · [English](#english)

</div>

---

## 简介

AI agent 与 CLI 的普及，让磁盘出现了一批传统清理工具不认识的新膨胀源：会话转录只进不出、模型权重动辄数十 GB、自更新堆积旧版本、内容寻址存储设计上只增不减。CacheCleaner 的答案是一套**带安全语义的规则引擎**：151 条内置规则覆盖系统、浏览器、常用软件、开发与 AI 工具，三级风险标注、进程守卫、预览模式、全程审计层层兜底，并把收录工作沉淀为可持续维护的 **Agent 收录目录**——**已知全自动，未知看得见**。

## v7.0.0：全新界面与清理能力升级

### 界面全面重写

- **WPF 重写界面层**：自包含单文件 exe、零外部依赖不变；浅色 / 深色两套主题，关键文字对比度按 WCAG 公式校验
- **五个页面**：清理、空间分析、重复文件、增长诊断、设置
- **数据等宽字体**：数字、体积、路径使用 JetBrains Mono 字体栈（不内嵌字体文件；未安装时自动回退 Cascadia Mono / Consolas，正文与中文仍是系统字体）
- **清理前确认对话框**：选中项包含「需注意」或「高风险」条目时逐条列出并说明后果，只含安全项则直接清理
- **被占用文件的进程解锁**：清理遇到占用时列出占用进程，可选择关闭进程后重试或跳过该项

### 一键智能清理

按风险把全部可清理项分为三档，一键按档勾选：

| 档位 | 语义 | 默认 |
|---|---|---|
| 安全 | 可再生缓存，清理后自动重建 | 可自动勾选 |
| 需注意 | 可清理但建议过目（更新安装包、会话数据等） | **默认不勾选** |
| 高风险 | 涉及用户数据或系统组件 | 仅在确认对话框逐条说明后果后清理 |

语义不确定的新规则一律定为「需注意」级且默认不勾选，宁缺毋滥。

### 清理能力四个方向

1. **覆盖面**：内置规则库扩到 **151 条**（新增更新安装包族、Office 加载项与字体缓存、以及 Rust 工具链 / uv 工具环境 / 模型权重等只读报告项）；AI 开发工具 Agent 收录目录 18 个；项目构建产物 10 类 32 项
2. **清得干净**：修复清理失效与空转——WinSxS 组件存储精确分发（不再被路径校验误拦）、DISM 被拒后自动触发系统维护任务兜底、清理失败按目录分组汇总、被占用文件给出完整清单、扫描时为 0 字节的条目不再空转遍历
3. **空间分析转清理**：空间分析页选中的任意目录经安全校验后可直接转为待清理项（回收站 / 清空目录内容 / 永久删除），回收站执行前做容量预检，装不下会明确拒绝而不是悄悄变成永久删除
4. **一键智能清理**：即上面的三档分档

## v6.0.0：架构重构与深度清理

> v6.0.0 已提交但从未单独发版，随 v7.0.0 一并发布。

- **清理管线重构**：修复清理卡死与失效的根因——外部命令输出改为并行读取、限时轮询，全部命令接入可取消；系统维护进程（DISM 等）保留后台自行结束，绝不误杀
- **服务停启改用原生 SCM API**：替换 `net stop` 进程调用，停启状态与恢复更可靠
- **路径安全体系**：路径安全校验白名单 + 执行层保护（`reportOnly` 子目录、Agent `neverTouch` 路径、编辑器 LocalHistory，清理父目录不会绕过），并修复了组件存储等路径被误拦的问题
- **SQLite 数据库无损压缩**：调用系统自带的 winsqlite3 回收数据库空闲页，不丢数据；应用运行中自动跳过
- **Chromium / Electron / WebView2 自动扫描**：自动发现这类应用的缓存，公共缓存与全部 Profile 分层统计
- **Winapp2.ini 导入**：社区规则库一键转为本工具的规则格式，在设置页导入
- **重复大文件查找**：三阶段并行（按大小预筛、内容哈希分组、智能保留一份），删除走回收站
- **全盘占用扫描**：有界并行统计任意目录的全部子目录占用，保留可读部分、跳过链接、随时取消

## 核心能力

| 能力 | 说明 |
|---|---|
| **三阶段智能扫描** | 先扫描内置规则位置，再遍历用户目录自动发现未知工具的缓存（`.cache` / `.tmp` / `.logs` 点目录、Chromium 系应用分层缓存），最后枚举项目工程的可再生产物；路径不存在的条目自动隐藏 |
| **三级风险与进程守卫** | 安全 / 需注意 / 高风险三级标注；路径安全校验 + 系统级精确白名单；`guardProcesses` 进程守卫——相关应用运行中自动跳过对应缓存项并记入日志 |
| **一键智能清理** | 安全 / 需注意 / 高风险三档分档勾选；高风险项先逐条确认后果 |
| **预览模式** | 只统计将释放的量，不删除任何文件、不执行任何命令、不改动服务状态——先看账单，再动手 |
| **效果可观测** | 清理汇总以**磁盘可用空间差**为准（拒绝纸面数字）；逐项处理结果（成功 / 部分失败 / 被占用 / 待重启 / 跳过）与按目录分组的失败明细落盘审计日志；「统计回收多、磁盘净增少」时自动引导去增长诊断定位规则外占用 |
| **空间分析** | 目录树图 + 逐层下钻 + 大文件排行 + 空目录链发现 + 与规则库的覆盖比对；选中的目录经安全校验后可直接转清理 |
| **重复文件** | 三阶段并行查找（大小预筛、哈希分组、智能保留一份），全部勾选时自动保留最新一份不删，删除走回收站 |
| **增长诊断** | 最近 3/7/14 天大文件排行直接回答「谁在吃我的盘」；24 个关键位置与 `growth-baseline.ps1` 脚本共用同一基线 JSON，持续 >100 MB/天 自动标红；命中可迁盘的大缓存时给出迁盘建议 |
| **系统级瘦身** | 回收站、系统还原点（缩减上限保留最新）、WinSxS 组件存储（DISM + 被拒后系统维护任务兜底）、Windows 升级残留（实测释放量）、Windows 更新缓存（原生 SCM API 停启服务） |
| **SQLite 无损压缩** | 浏览器等应用的 SQLite 数据库回收空闲页，应用运行中自动跳过 |
| **Docker/WSL 再生性清理** | `docker system prune` 按 df 差值计释放；vhdx 虚拟磁盘 `diskpart compact` 离线压缩——只回收空白，不碰数据 |
| **IDE 与内置 AI** | JetBrains 全家桶系统缓存（多产品多版本）、VS Code C++ ipch 缓存、Copilot Chat 会话数据（只读报告）、Windsurf 等桌面客户端 |
| **项目工程清理** | 标记文件识别项目根（Node / Python / Rust / .NET / Maven / Gradle / CMake / R / Dart / PHP），枚举 32 项可再生产物，按大小排序、陈旧度分级，注明**再生成命令**；新增项目项默认不勾选 |
| **JSON 规则引擎 + Winapp2 导入** | 151 条内置规则 + Agent 目录编译；放一份 `rules.user.json` 即可增改，无需重新编译；设置页可直接导入 Winapp2.ini |
| **Agent 收录目录与未收录探测器** | 18 个主流 agent 的收录清单（Claude Code / Codex / Gemini CLI / Qwen / OpenCode / Amazon Q / Goose / Crush / 通义灵码 / MarsCode 等），带探测签名、neverTouch 白名单、置信分级与核实日期；未被覆盖的大体积工具目录以「只报告不清理」列出 |
| **通用性** | 系统盘符运行时推导（Windows 不在 C 盘同样可用）；中英文系统输出与小数逗号 locale 兼容；Conda 安装位置动态发现 |

## 安全边界

1. **不夺取受保护目录所有权**——Defender 等系统自保护目录删除被拒时如实报告，不改 ACL、不夺所有权、不绕过
2. **回收站模式不会静默变成永久删除**——执行前做容量预检，目标体积超出回收站容量时拒绝执行并给出原因；执行后核实确实进了回收站，绝不自动改用永久删除
3. **语义不确定的规则默认不勾选**——新增「需注意」级规则一律默认不勾选，全选与智能清理也不会自动带上它们
4. **只读报告项不删除**——模型权重、工具链、安装缓存等 `reportOnly` 条目只报告占用，不提供清理
5. **凭证与配置是红线**——每个 Agent 收录条目都带 neverTouch 白名单（auth / credentials / config 等强制跳过）
6. **预览先行，全程可审计**——预览模式零副作用；每一次扫描与清理的逐项释放量、失败路径、磁盘净增全部落盘可复盘

## 快速开始

1. 前往 [**Releases 页面**](https://github.com/JiangSuRan/CacheCleaner/releases) 下载 `CacheCleaner-Setup.exe`（安装版）或免安装的 `CacheCleaner.exe`
2. 双击运行（启动时弹出 UAC 提权确认——清理系统目录与重启删除登记需要管理员权限）
3. 在**清理**页点击扫描，按大小降序查看所有可清理项；或直接使用**一键智能清理**
4. 不放心？先开**预览模式**再清理，只统计不动手
5. 清理完成后以磁盘可用空间的真实增量为准，逐项处理结果一目了然

> 被占用的文件可以查看占用进程、关闭后重试；确实无法立即清理的会在汇总中如实告知。

## 进阶用法

### 自定义清理规则

在 exe 同目录（便携场景）或 `%LOCALAPPDATA%\CacheCleaner\`（安装场景）放一份 `rules.user.json`，即可以声明式方式新增/覆盖规则，**无需重新编译**：

```json
[
  {
    "name": "MyApp 缓存",
    "base": "localAppData",
    "path": "MyApp\\Cache",
    "desc": "MyApp 播放缓存，清理后自动重建",
    "risk": "safe",
    "guardProcesses": ["MyApp"]
  },
  {
    "name": "某服务日志",
    "base": "windows",
    "path": "Logs\\MyService",
    "desc": "仅清理 30 天前的 *.log",
    "risk": "warn",
    "clean": "files",
    "filesPatterns": ["*.log"],
    "minAgeDays": 30,
    "recursive": true,
    "neverAutoCheck": true
  },
  {
    "name": "Go 模块缓存",
    "base": "userProfile",
    "path": "go\\pkg\\mod",
    "desc": "官方命令清理，按目标目录前后差值计释放",
    "risk": "safe",
    "clean": "command",
    "command": "go clean -modcache",
    "commandTimeoutMs": 600000
  }
]
```

字段速查：`base`（`localAppData` / `appData` / `userProfile` / `windows` / `programData` / `driveRoot`）· `risk`（`safe` / `warn` / `danger`）· `kind`（`path` / `file` / `special`）· `clean`（`directory` / `files` / `command` / `reportOnly`）· `filesPatterns` · `minAgeDays` · `recursive` · `skipSize` · `guardProcesses` · `neverAutoCheck`（默认不勾选）· `command` + `commandTimeoutMs`（`clean: "command"` 时的官方清理命令与超时）。

### Winapp2.ini 导入

在**设置**页导入社区 Winapp2.ini 规则文件，自动转为本工具的规则格式并与内置规则合并。

### 增长基线监控

仓库附带只读的增长基线脚本，定期运行即可看到各关键位置的增量排行；结果与**增长诊断**页互认：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File cleanup\growth-baseline.ps1
```

### 审计日志

每次扫描与清理自动记录到 `%LOCALAPPDATA%\CacheCleaner\logs\clean-日期.log`：条目大小、逐项释放量、按目录分组的失败明细（被占用 / 权限不足的具体路径）、磁盘可用空间前后差——「清理效果不理想」从此有据可查。

## Agent 收录目录

收录清单见 [docs/agent-catalog.md](docs/agent-catalog.md)，收录标准：

- **有官方文档或源码级证据**才纳入可清理条目；语义未核验的 agent 只进「未收录报告」
- 每个条目声明 `detect` 探测签名（特征文件）、`neverTouch` 白名单、`confidence` 置信分级与 `verified` 核实日期
- 布局漂移的防护：目录不存在自动隐藏；用户可用 `rules.user.json` 即时修正

欢迎提 issue 贡献新 agent 的布局证据（附官方文档或源码链接），按流程核实后收录。

## 工程品质

- **回归与截图套件** — [tests/Regression](tests/Regression/) 零框架依赖，覆盖清理流程、规则库合法性、会话状态机、主题与资源键、三个分析页模型等；真实删除仅作用于测试自建的随机目录。套件列表与运行方式见 [tests/Regression/README.md](tests/Regression/README.md)
- **发布产物自检** — `CacheCleaner.exe --smoke <目录>`：对发布后的单文件 exe 屏幕外建出全部页面并截图，检查 DPI 感知、资源键、规则数量与逐项结果，不扫描、不清理、不保存设置
- **主题质量门禁** — 浅色 / 深色 token 键集一致性、资源键引用完整性静态扫描；关键文字对比度按 WCAG 公式实算断言
- **自包含单文件** — 一个 exe 内嵌 .NET 10 运行时与全部规则资产，拷贝即用，无需安装任何依赖
- **性能对照** — [C# 优化与 Rust 只读原型实测](docs/performance/2026-10-15/README.md)：完整扫描中位耗时 10.89s → 6.69s（约 −38.6%），剩余量统计 126ms → 15ms；报告含阶段耗时、原始样本与可复测工具

## 技术栈与构建

- C# / .NET 10 WPF，零 NuGet 依赖，自包含单文件发布
- Inno Setup 打包安装程序（可选）

```bash
# 发布自包含单文件
dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish

# 发布产物自检（不扫描、不清理、不保存设置）
publish\CacheCleaner.exe --smoke <输出目录>

# 回归与截图套件（真实删除仅作用于测试自建的随机目录）
# 套件列表与参数见 tests/Regression/README.md
dotnet run --project tests/Regression/Regression.csproj -c Release

# 生成安装包（需 Inno Setup）
ISCC setup.iss
```

## 项目结构

```
├── App.xaml / App.xaml.cs      # WPF 应用入口与资源合并
├── CacheScanner.cs             # 扫描/清理核心（三阶段扫描、规则消费端、进程守卫）
├── CommandRunner.cs            # 命令式清理执行器（并行管道读取、限时轮询、取消/超时）
├── FileCleaner.cs              # 文件删除执行器（失败继续、跳过链接、只读文件处理）
├── PathProtection.cs           # 执行层保护（reportOnly / neverTouch / LocalHistory、目录链接拦截）
├── CleaningRules.cs            # JSON 规则加载器（内嵌默认 + rules.user.json 覆盖）
├── AgentCatalog.cs             # Agent 收录目录加载与编译
├── ProjectRegistry.cs          # 项目工件注册表加载
├── DiskUsageScanner.cs         # 空间占用统计（有界并行、保留可读部分、跳过链接、可取消）
├── ScanDiagnostics.cs          # 扫描阶段耗时诊断
├── AppSettings.cs              # 设置持久化
├── CleanLog.cs                 # 清理审计日志
├── rules.default.json          # 内置规则库（151 条）
├── agents.catalog.json         # Agent 收录目录（18 个 agent）
├── projects.registry.json      # 项目工件注册表（10 类 / 32 项）
├── Core/                       # PathSafety 路径安全校验、ProcessLockDetector 进程占用检测、
│                               # ServiceHelper 服务停启（原生 SCM API）、CleanReporting 失败分组
├── Cleaners/                   # AdHocCleaner 空间分析转清理、SqliteCompactor SQLite 无损压缩
├── Scanners/                   # ChromiumAutoScanner 自动发现、DuplicateFileScanner 重复文件、
│                               # RuleCoverage 覆盖比对、SpaceInsights 空目录与陈旧度
├── Rules/                      # Winapp2Importer（Winapp2.ini 导入）
├── Presentation/               # 会话与页面模型（CleanSession、导航、对话框服务、三个分析页模型、
│                               # 树图算法、MVVM 基础设施）
├── Views/                      # 五个页面、对话框、树图控件
├── Themes/                     # 浅色/深色设计 token 与控件样式
├── Controls/                   # DiskBar、Badge、InlineMessage、DialogWindow、Toast 等自定义控件
├── Infrastructure/             # ThemeManager 主题管理、SmokeCheck 发布自检
├── Assets/                     # 界面插画资源
├── tests/Regression/           # 回归与截图套件（零框架依赖）
├── tests/Performance/          # 性能对照复测工具
├── cleanup/                    # growth-baseline.ps1 增长基线脚本
└── docs/                       # 设计演进记录 + Agent 目录 + 性能评估
```

---

<div align="center">

## English

**Windows disk cleaner — system caches, AI dev tools, project artifacts, duplicates. One exe.**

[![Release](https://img.shields.io/github/v/release/JiangSuRan/CacheCleaner?color=blue&label=Latest)](https://github.com/JiangSuRan/CacheCleaner/releases)
[![.NET](https://img.shields.io/badge/.NET-10.0-blueviolet)](https://dotnet.microsoft.com/)
[![Platform](https://img.shields.io/badge/Windows-10%20%2F%2011-0078D4)](https://github.com/JiangSuRan/CacheCleaner/releases)
[![License](https://img.shields.io/badge/License-MIT-green)](#license--许可证)

[![Rules](https://img.shields.io/badge/Built_in_rules-151-teal)](#core-capabilities)
[![Agents](https://img.shields.io/badge/Agents-18-blue)](#agent-catalog)
[![Artifacts](https://img.shields.io/badge/Reproducible_artifacts-32-orange)](#core-capabilities)

*Self-contained single file · Portable · Zero dependencies · Safety first · Fully auditable*

[简体中文](#cachecleaner) · **English**

</div>

---

## Why

The rise of AI agents and CLIs has created a generation of disk bloat that traditional cleaners simply don't understand: session transcripts that only grow, model weights weighing tens of GB, self-updates piling up old versions, content-addressable stores designed to never shrink. CacheCleaner's answer is a **semantics-aware rule engine**: 151 built-in rules across system locations, browsers, common apps and AI/dev tools, backed by three-tier risk labels, process guards, preview mode and end-to-end auditing — with curation maintained as a sustainable **agent catalog**. Known locations are handled automatically; unknown ones stay visible.

## What's new in v7.0.0

### A brand-new interface

- **The UI layer is rewritten in WPF**: still a self-contained single-file exe with zero external dependencies; light and dark themes, with key text contrast verified against the WCAG formula
- **Five pages**: Clean, Space Analysis, Duplicates, Growth, Settings
- **Monospace data font**: numbers, sizes and paths use the JetBrains Mono font stack (no font files embedded; falls back to Cascadia Mono / Consolas when not installed; body text and Chinese stay on system fonts)
- **Pre-clean confirmation dialog**: when the selection contains "caution" or "high-risk" items, each one is listed with its consequences; safe-only selections clean directly
- **Process unlock for locked files**: when cleaning hits files in use, the locking processes are listed so you can close them and retry, or skip

### One-click smart cleaning

All cleanable items are tiered by risk; one click selects a tier:

| Tier | Meaning | Default |
|---|---|---|
| Safe | Regenerable caches, rebuilt automatically after cleaning | May be auto-checked |
| Caution | Cleanable, but worth a look first (update installers, session data, etc.) | **Unchecked by default** |
| High risk | Involves user data or system components | Cleaned only after the confirmation dialog explains each consequence |

New rules with uncertain semantics are always classified "caution" and left unchecked by default.

### Four directions of cleaning capability

1. **Coverage**: the built-in rule library grows to **151 rules** (new: update-installer families, Office add-in and font caches, plus read-only report entries for Rust toolchains / uv tool environments / model weights); the AI dev-tool agent catalog covers 18 agents; project build artifacts cover 10 project types and 32 items
2. **Actually clean**: fixes for ineffective and idle-spinning cleanups — exact routing for the WinSxS component store (no longer blocked by path validation), an automatic system-maintenance-task fallback when DISM is denied, failures grouped by directory, a complete list of locked files, and 0-byte entries no longer walked for nothing
3. **Space analysis to cleaning**: any directory selected in Space Analysis can be converted into a clean item after safety validation (Recycle Bin / empty contents / permanent delete); recycle-bin capacity is pre-checked — if it won't fit, the run refuses with a reason instead of silently falling back to permanent deletion
4. **One-click smart cleaning**: the three tiers above

## v6.0.0: architecture rework & deeper cleaning

> v6.0.0 was committed but never released on its own; it ships together with v7.0.0.

- **Cleanup pipeline rework**: fixes the root causes of hangs and ineffective cleanups — external command output is read in parallel with bounded polling, and every command is cancellable; system maintenance processes (DISM etc.) are left to finish in the background, never killed
- **Service stop/start via the native SCM API**: replaces `net stop` process calls for more reliable state control and recovery
- **Path safety system**: path-validation whitelists plus execution-layer protection (`reportOnly` subdirectories, agent `neverTouch` paths, editor LocalHistory — cleaning a parent cannot bypass them), with fixes for paths wrongly blocked, such as the component store
- **Lossless SQLite compaction**: reclaims free pages via the system's winsqlite3 without data loss; skipped automatically while the owning app runs
- **Chromium / Electron / WebView2 auto-scanning**: caches of such apps are discovered automatically, with shared caches and every profile broken out
- **Winapp2.ini import**: convert the community rule set into this tool's format from the Settings page
- **Duplicate file finder**: three parallel phases (size pre-filter, hash grouping, smart keep-one), deletion goes to the Recycle Bin
- **Whole-disk usage scan**: bounded-parallel measurement of every subdirectory under any folder, keeping the readable portion, skipping links, cancellable anytime

## Core Capabilities

| Capability | Description |
|---|---|
| **Three-phase smart scan** | Built-in rule locations first, then a walk over the user profile to discover caches of unknown tools (`.cache` / `.tmp` / `.logs` dot-directories, layered Chromium-family caches), and finally reproducible project artifacts — entries hide themselves when a path doesn't exist |
| **Three-tier risk & process guards** | Safe / caution / high-risk labels; path validation + system-level exact whitelists; per-rule `guardProcesses` — caches are skipped while the owning app runs, and every skip is logged |
| **One-click smart cleaning** | Tiered selection across safe / caution / high-risk; high-risk items are confirmed one by one first |
| **Preview mode** | Only measures what would be freed — deletes no files, runs no commands, touches no service state |
| **Real observability** | Summaries are based on the **free-space delta** (no paper numbers); per-item results (success / partial / locked / reboot pending / skipped) and failures grouped by directory land in audit logs; when "statistics say freed a lot but the disk barely grew", the summary points you to Growth |
| **Space analysis** | Treemap + drill-down + largest-file ranking + empty-directory chains + rule-coverage comparison; any selected directory can be converted into a clean item after validation |
| **Duplicates** | Three parallel phases (size pre-filter, hash grouping, smart keep-one); when everything is checked the newest copy is kept automatically, and deletion goes to the Recycle Bin |
| **Growth diagnosis** | Large files of the last 3/7/14 days answer "what's eating my disk"; 24 key locations share one baseline JSON with the `growth-baseline.ps1` script, auto-flagged above 100 MB/day; relocation advice for big movable caches |
| **System-level slimming** | Recycle Bin, system restore points (capped, newest kept), WinSxS component store (DISM plus a maintenance-task fallback when denied), Windows upgrade leftovers (real measured freed amounts), Windows Update cache (services stopped/started via the native SCM API) |
| **Lossless SQLite compaction** | Free-page reclaim for SQLite databases of browsers and similar apps, skipped while they run |
| **Docker/WSL regenerative cleanup** | `docker system prune` measured by df delta; vhdx virtual disks compacted offline via `diskpart` — reclaims blank space, never touches data |
| **IDEs & built-in AI** | JetBrains system caches (multi-product, multi-version), VS Code C++ ipch cache, Copilot Chat session data (read-only report), Windsurf and similar desktop clients |
| **Project artifact cleanup** | Marker files identify project roots (Node / Python / Rust / .NET / Maven / Gradle / CMake / R / Dart / PHP); 32 reproducible artifacts enumerated, sorted by size with staleness tiers and **regeneration commands**; newly discovered items are unchecked by default |
| **JSON rule engine + Winapp2 import** | 151 built-in rules plus entries compiled from the agent catalog; drop a `rules.user.json` beside the exe to add or override rules — no recompiling; Winapp2.ini imports directly from Settings |
| **Agent catalog & unknown detector** | Curated coverage for 18 mainstream agents (Claude Code / Codex / Gemini CLI / Qwen / OpenCode / Amazon Q / Goose / Crush / Tongyi Lingma / MarsCode and more), each with detection signatures, neverTouch whitelists, confidence tiers and verified dates; large uncovered tool directories are listed read-only |
| **Portability** | System drive resolved at runtime (works even when Windows isn't on C:); Chinese and English system output plus decimal-comma locales; Conda installation auto-discovery |

## Safety boundaries

1. **Never seizing ownership of protected directories** — when system self-protected locations (Defender etc.) refuse deletion, the result is reported honestly; ACLs are never modified and ownership is never taken
2. **Recycle Bin mode never silently becomes permanent deletion** — capacity is pre-checked before execution; if the payload exceeds the bin's capacity the run refuses with a reason; success is verified afterwards; never auto-upgraded to permanent delete
3. **Rules with uncertain semantics are unchecked by default** — new "caution" rules are never auto-selected, not by Select All and not by smart cleaning
4. **Read-only report items are never deleted** — `reportOnly` entries (model weights, toolchains, installer caches) only report usage and offer no cleaning
5. **Credentials and configuration are a red line** — every catalog entry carries a neverTouch whitelist (auth / credentials / config are always skipped)
6. **Preview first, everything audited** — dry-run has zero side effects; per-item freed amounts, failed paths and net disk deltas are all on disk for review

## Getting started

1. Grab `CacheCleaner-Setup.exe` (installer) or the portable `CacheCleaner.exe` from the [**Releases page**](https://github.com/JiangSuRan/CacheCleaner/releases)
2. Double-click to run (a UAC elevation prompt appears at startup — cleaning system directories and reboot-delete registration require administrator rights)
3. On the **Clean** page, click Scan and review everything sorted by size — or use **one-click smart cleaning** directly
4. Unsure? Turn on **Preview mode** first: it measures without touching anything
5. Results are reported as the real free-space gain, with per-item outcomes

> For locked files you can inspect the locking processes, close them and retry; anything that could not be cleaned is honestly reported in the summary.

## Advanced usage

### Custom rules

Drop a `rules.user.json` next to the exe (portable) or in `%LOCALAPPDATA%\CacheCleaner\` (installed) to add or override rules declaratively — **no recompiling**:

```json
[
  {
    "name": "MyApp cache",
    "base": "localAppData",
    "path": "MyApp\\Cache",
    "desc": "MyApp playback cache; rebuilt automatically after cleaning",
    "risk": "safe",
    "guardProcesses": ["MyApp"]
  },
  {
    "name": "Some service logs",
    "base": "windows",
    "path": "Logs\\MyService",
    "desc": "Only *.log older than 30 days",
    "risk": "warn",
    "clean": "files",
    "filesPatterns": ["*.log"],
    "minAgeDays": 30,
    "recursive": true,
    "neverAutoCheck": true
  },
  {
    "name": "Go module cache",
    "base": "userProfile",
    "path": "go\\pkg\\mod",
    "desc": "Official command cleanup; freed amount measured by directory delta",
    "risk": "safe",
    "clean": "command",
    "command": "go clean -modcache",
    "commandTimeoutMs": 600000
  }
]
```

Field reference: `base` (`localAppData` / `appData` / `userProfile` / `windows` / `programData` / `driveRoot`) · `risk` (`safe` / `warn` / `danger`) · `kind` (`path` / `file` / `special`) · `clean` (`directory` / `files` / `command` / `reportOnly`) · `filesPatterns` · `minAgeDays` · `recursive` · `skipSize` · `guardProcesses` · `neverAutoCheck` (unchecked by default) · `command` + `commandTimeoutMs` (the official cleanup command and its timeout when `clean: "command"`).

### Winapp2.ini import

Import a community Winapp2.ini file from the **Settings** page; rules are converted to this tool's format and merged with the built-ins.

### Growth baseline monitoring

A read-only growth-baseline script ships with the repo; run it periodically for an increment ranking of key locations. The result is shared with the **Growth** page:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File cleanup\growth-baseline.ps1
```

### Audit logs

Every scan and cleanup is logged to `%LOCALAPPDATA%\CacheCleaner\logs\clean-<date>.log`: item sizes, per-item freed amounts, failures grouped by directory (the exact locked/unauthorized paths), and the before/after free-space delta — "the cleanup didn't help" is now a question with evidence.

## Agent catalog

The full list lives in [docs/agent-catalog.md](docs/agent-catalog.md). Curation standards:

- An entry becomes cleanable only with **official documentation or source-level evidence**; agents with unverified semantics land in the "uncatalogued report" instead
- Every entry declares a `detect` signature (marker files), a `neverTouch` whitelist, a `confidence` tier and a `verified` date
- Layout-drift protection: entries hide automatically when their directories are absent; users can hot-fix with `rules.user.json`

Issues contributing evidence for new agents (with official docs or source links) are welcome — verified entries get catalogued.

## Engineering quality

- **Regression & screenshot suites** — [tests/Regression](tests/Regression/) with zero framework dependencies, covering the cleanup pipeline, rule legality, the session state machine, themes and resource keys, and the three analysis-page models; real deletion only targets random directories the suite creates itself. See [tests/Regression/README.md](tests/Regression/README.md) for the suite list and how to run
- **Published-artifact self-check** — `CacheCleaner.exe --smoke <dir>`: builds every page of the published single-file exe off-screen with screenshots, checking DPI awareness, resource keys, rule counts and per-item outcomes; no scanning, no cleaning, no settings saved
- **Theme quality gates** — static scans for light/dark token key-set consistency and resource-key references; key text contrast asserted with real WCAG calculations
- **Self-contained single file** — one exe embeds the .NET 10 runtime and all rule assets; copy and run
- **Performance comparison** — [C# optimizations vs. a read-only Rust prototype](docs/performance/2026-10-15/README.md): full-scan median 10.89s → 6.69s (≈ −38.6%), leftover measurement 126ms → 15ms; stage timings, raw samples and reproducible tools included

## Tech stack & build

- C# / .NET 10 WPF, zero NuGet dependencies, self-contained single-file publish
- Optional Inno Setup installer

```bash
# Publish self-contained single file
dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish

# Published-artifact self-check (no scanning, no cleaning, no settings saved)
publish\CacheCleaner.exe --smoke <output-dir>

# Regression & screenshot suites (real deletion only targets the suite's own random directories)
# Suite list and flags: tests/Regression/README.md
dotnet run --project tests/Regression/Regression.csproj -c Release

# Build installer (requires Inno Setup)
ISCC setup.iss
```

## Project layout

```
├── App.xaml / App.xaml.cs      # WPF application entry and resource merging
├── CacheScanner.cs             # Scan/clean core (three-phase scan, rule consumer, process guards)
├── CommandRunner.cs            # Command-based cleanup runner (parallel pipes, bounded polling, cancel/timeout)
├── FileCleaner.cs              # Deletion executor (continue on failure, skip links, read-only handling)
├── PathProtection.cs           # Execution-layer protection (reportOnly / neverTouch / LocalHistory, link interception)
├── CleaningRules.cs            # JSON rule loader (embedded defaults + rules.user.json overrides)
├── AgentCatalog.cs             # Agent catalog loading & compilation
├── ProjectRegistry.cs          # Project artifact registry loading
├── DiskUsageScanner.cs         # Usage measurement (bounded parallel, keeps readable part, skips links, cancellable)
├── ScanDiagnostics.cs          # Scan stage timing diagnostics
├── AppSettings.cs              # Settings persistence
├── CleanLog.cs                 # Cleanup audit log
├── rules.default.json          # Built-in rule library (151 rules)
├── agents.catalog.json         # Agent catalog (18 agents)
├── projects.registry.json      # Project artifact registry (10 types / 32 items)
├── Core/                       # PathSafety validation, ProcessLockDetector, ServiceHelper (native SCM API),
│                               # CleanReporting failure grouping
├── Cleaners/                   # AdHocCleaner (space analysis to cleaning), SqliteCompactor (lossless SQLite compaction)
├── Scanners/                   # ChromiumAutoScanner, DuplicateFileScanner, RuleCoverage, SpaceInsights
├── Rules/                      # Winapp2Importer (Winapp2.ini import)
├── Presentation/               # Session & page models (CleanSession, navigation, dialog services, three analysis
│                               # page models, treemap algorithm, MVVM infrastructure)
├── Views/                      # Five pages, dialogs, treemap control
├── Themes/                     # Light/dark design tokens and control styles
├── Controls/                   # Custom controls: DiskBar, Badge, InlineMessage, DialogWindow, Toast, ...
├── Infrastructure/             # ThemeManager, SmokeCheck
├── Assets/                     # UI illustration resources
├── tests/Regression/           # Regression & screenshot suites (zero framework dependencies)
├── tests/Performance/          # Performance comparison tooling
├── cleanup/                    # growth-baseline.ps1 growth baseline script
└── docs/                       # Design evolution, agent catalog, performance evaluation
```

## Screenshots · 截图

| Main window 主界面 | Scan results 扫描完成 |
|---|---|
| ![Main](docs/screenshots/main.png) | ![Scan](docs/screenshots/scan.png) |

## License · 许可证

MIT
