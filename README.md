<div align="center">

# CacheCleaner（CleanX）

**C 盘清理工具 · Windows 磁盘清理 · Rust 重写版**

[![Rust](https://img.shields.io/badge/Rust-stable%20MSVC-DEA584)](https://www.rust-lang.org/)
[![egui](https://img.shields.io/badge/egui%20%2F%20eframe-0.29-20B2AA)](https://github.com/emilk/egui)
[![Platform](https://img.shields.io/badge/Windows-10%20%2F%2011-0078D4)](https://github.com/JiangSuRan/CacheCleaner)
[![License](https://img.shields.io/badge/License-MIT-green)](#license)

</div>

> **`main` 分支是 Rust + egui 的重写版，界面名叫 CleanX。**
> 此前的 C# / .NET 10 WPF 版本已停止维护并从 Releases 下架；源码保留在 git 历史里，
> 最后一次提交见 [`2faf96c`](https://github.com/JiangSuRan/CacheCleaner/commit/2faf96c)。
> 重写版还没有迁移旧版的全部能力，差别见下文[「相对旧版的差别」](#相对旧版的差别)。

## 简介

CleanX 只做一件事：把系统盘上**可以再生**的缓存、日志和临时文件找出来，让你看清楚、勾选、确认之后再删。

扫描是只读的；默认只勾选「安全」档；默认删到回收站，放不下时如实报错，不会悄悄改成永久删除；
自动识别出来的条目一律不默认勾选，并且清理之前会再核对一遍目录内容。

## 它怎么找垃圾：规则清单 + 特征识别

以前的版本只认规则清单——清单里登记过的软件才找得到，没登记过的新软件留下的缓存就成了盲区。
重写版在清单之外加了一层**特征识别**：

1. **按目录名认种类**：在 `%LOCALAPPDATA%`、`%APPDATA%`、`%LOCALLOW%` 下（最多 7 层）找名字语义明确的缓存、日志、临时目录。
2. **看内容再定**：目录里只要有数据库、文档、程序或源码文件就直接排除；日志目录八成以上要像日志；缓存目录里结构化数据至多两成。
3. **绕开不该进的地方**：开发环境、随应用打包的程序目录、系统组件数据区、本地历史，以及一切名字像备份的目录。
4. **按应用归组**：同一个应用的同一种缓存合成一条规则；应用正在运行时整条跳过。

清理时**只处理你在报告里看到并确认过的目录**，删除前再核对一次名字、位置和内容，对不上的跳过；
只删目录内部，目录本身和应用目录不动。

## 核心能力

| 能力 | 说明 |
|---|---|
| **规则清单** | 154 条内置规则（沿用 C# 版）+ 66 条新增规则，覆盖浏览器、开发与 AI 工具、系统与驱动、个人文件夹；另有 18 个 AI 编程助手的收录目录 |
| **特征识别** | 规则清单之外的缓存、日志、临时目录按目录名与内容结构识别，按应用归组；内容核对不过的不列 |
| **三级风险与进程守卫** | 安全 / 需注意 / 高风险三级标注；相关应用运行时整条跳过并说明原因 |
| **保留期** | 临时文件按天数保留（默认 1 天），最近改过的文件不动 |
| **先扫描，后确认** | 扫描只读；默认只勾选安全档；清理前弹出确认，逐项列出条数、文件数和体积 |
| **预览模式** | 只演算能释放多少，不删除任何文件 |
| **删除方式** | 默认移到回收站，可选永久删除（确认按钮随之变红） |
| **不默认提权** | 以普通权限运行；需要管理员的条目照常统计并标注，可一键以管理员身份重启 |
| **审计日志** | 每次清理的逐项结果写入 `%LOCALAPPDATA%\CleanX\logs\` |
| **自定义规则** | 在 `%LOCALAPPDATA%\CleanX\rules.user.json` 里按名称覆盖同名规则，或补充新规则，无需重新编译 |
| **命令行** | `scan` / `clean` / `gui` 三个子命令，另有不读盘的 `--demo` 演示模式 |

## 安全边界

1. **只清理规则指向的可再生位置**——系统关键目录、每条规则自带的 `neverTouch` 名单（例如各 AI 助手的凭据与配置目录）和本地历史一律不碰；特征识别的候选目录里只要出现数据库、文档、程序或源码文件，整个目录就排除
2. **只处理确认过的目标**——特征识别的条目清理时重新识别，扫描之后才冒出来的目录不碰
3. **回收站模式不会静默变成永久删除**——放不下时拒绝执行并给出原因
4. **语义不确定的默认不勾选**——自动识别的条目和全部「需注意」「高风险」条目都不默认勾选
5. **不跟随链接**——符号链接、目录联接点、OneDrive 占位符一律不跟随也不删除
6. **系统还原点、休眠文件、组件存储等只报告不代删**——需要时由你自己执行相应的系统命令

## 快速开始

**直接下载**：到 [Releases](https://github.com/JiangSuRan/CacheCleaner/releases) 下载 `cleanx.exe`，双击运行。
单个文件、免安装，不需要 .NET 或 Visual C++ 运行库，Windows 10 / 11 均可。

**从源码构建**：需要 Rust stable（MSVC 工具链）和 Windows SDK。规则数据在编译时内嵌，产物是一个不依赖外部文件的 exe。

```powershell
cargo build --release
.\target\release\cleanx.exe            # 启动图形界面
```

第一次用建议先扫描、把列表看一遍再决定清理什么。

## 命令行

```powershell
cleanx.exe                                   # 不带子命令时启动图形界面
cleanx.exe --demo                            # 用内置演示数据运行界面，不读取磁盘
cleanx.exe scan --out report.json            # 只读扫描，把报告写成 JSON
cleanx.exe clean --ids builtin:11,builtin:31 --dry-run   # 只演算，不删除
cleanx.exe clean --ids builtin:11 --out result.json      # 按规则 id 清理，默认移到回收站
cleanx.exe gui --report report.json          # 直接展示某次扫描的报告
```

`--ids` 的规则 id 来自 `scan` 的输出或报告 JSON。`--mode permanent` 表示永久删除，请谨慎使用。

## 设置与日志

| 内容 | 位置 |
|---|---|
| 设置 | `%LOCALAPPDATA%\CleanX\settings.json` |
| 用户规则 | `%LOCALAPPDATA%\CleanX\rules.user.json` |
| 清理日志 | `%LOCALAPPDATA%\CleanX\logs\clean-YYYYMMDD.log` |

## 项目结构

```
Cargo.toml                      工作区定义
crates/cleanx-model/            契约：类型、Backend trait、设置、格式化
crates/cleanx-core/             引擎：规则加载、特征识别、并行扫描、安全校验、删除执行、审计日志
crates/cleanx-core/data/        规则数据：rules.default.json、rules.extra.json、agents.catalog.json
crates/cleanx/                  egui 界面与命令行
```

界面只通过 `Backend` trait 和引擎打交道，换一个不碰磁盘的假后端就能脱机演示或截图。

## 测试

```powershell
cargo test --workspace
```

80 个测试，覆盖引擎、特征识别、路径安全网和规则数据兼容性。测试里的删除只作用于测试自建的临时目录；
回收站一律用替身，测试入口拒绝执行任何外部命令。

## 相对旧版的差别

**新增或加强**：规则清单之外的特征识别；清理只处理确认过的目标并在删除前复核内容；
默认不提权运行；规则数据编译时内嵌。

**尚未迁移**（旧版 C# 实现有、重写版暂时没有的能力）：
空间分析（目录树图、下钻、大文件排行）、重复文件查找、增长诊断与基线监控、SQLite 无损压缩、
Docker / WSL 清理与虚拟磁盘压缩、项目工程产物清理、Winapp2.ini 导入、关闭占用进程、重启后删除、
卸载残留识别、Windows 升级残留的专门清理、系统还原点缩减（目前只报告）、未收录助手的探测器、安装包。
需要这些能力可以自行从历史里的旧版源码构建。

## License

[MIT](LICENSE) © JiangSuRan

---

## English

**CacheCleaner (CleanX)** is a Windows system-drive cleaner written in Rust with egui/eframe.
The `main` branch is the Rust rewrite. The earlier C# / .NET 10 WPF implementation is no longer
maintained and its downloads have been removed; the source stays in the git history
(last commit [`2faf96c`](https://github.com/JiangSuRan/CacheCleaner/commit/2faf96c)).

- **Rule list + shape discovery.** Beyond the built-in rules, cache / log / temp directories left by
  tools the rule list has never heard of are recognised by directory name and content structure,
  grouped by application, and never checked by default.
- **Scan first, then confirm.** Scanning is read-only. Only "safe" items are checked by default.
  The default delete mode is the Recycle Bin; if an item does not fit, the tool reports the error
  instead of silently falling back to permanent deletion.
- **Safety.** System-critical locations, every rule's `neverTouch` list (assistant credentials and
  configuration, for example) and local history are never touched. A discovered directory is dropped
  as soon as it contains a database, document, program or source file.
  Discovered items are re-verified right before deletion and only the directories you saw in the report are processed.
  Symbolic links and junctions are neither followed nor deleted.

Download `cleanx.exe` from [Releases](https://github.com/JiangSuRan/CacheCleaner/releases) and run it —
a single file, no installer, no .NET or Visual C++ runtime required (Windows 10 / 11).

```powershell
cargo build --release      # or build from source: single self-contained cleanx.exe
cargo test --workspace     # 80 tests
.\target\release\cleanx.exe
```

Some features of the previous implementation have not been ported yet (space analysis, duplicate files,
growth diagnostics, SQLite compaction, Docker/WSL cleanup, Winapp2 import, to name a few); see the Chinese
section above for the full list.

[MIT](LICENSE) © JiangSuRan
