# 回归与截图

不依赖测试框架。入口 `Program.cs` 把 `--<Key>` 分发给实现了 `ITestSuite` 的套件（`TestSuite.cs`），新增套件只加文件，不改入口。

真实删除只作用于本次运行在输出目录内创建的随机测试目录，退出时删除。命令类用例用测试程序自己的输出、等待与失败模式，或经测试注入缝换成假命令，不运行系统维护命令。权限类用例只临时调整本次夹具的 ACL，并在 finally 中恢复。界面类套件在屏幕外建窗口，桌面上看不到。

## 怎么跑

```powershell
dotnet run --project tests/Regression/Regression.csproj -c Release            # 清理流程回归
dotnet run --project tests/Regression/Regression.csproj -c Release -- --theme  # 换成下表任意一个套件
```

## 套件

| 参数 | 覆盖 |
|---|---|
| （无参数） | 清理流程：双管道大量输出、超时与取消、预览零删除、真实删除、保留期、失败后继续、残留计量、只读文件与属性恢复、不可读子目录、`reportOnly` / `neverTouch` / LocalHistory 保护、目录链接、项目工件、规则库合法性 |
| `--theme` | 两套主题下设计系统与页面自带的资源键逐个取值；8 轮主题切换期间反复新建与关闭内容；选中行说明文字与行底的对比度（放大三倍渲染后按 WCAG 公式计算，逐条打印成 `CAPTION …`） |
| `--xamlkeys` | 静态扫描全部 XAML 与 code-behind：引用的资源键都有定义、设计系统字典之间没有同名键、浅色与深色 token 表的键集合一致 |
| `--session` | `CleanSession`：扫描与清理的状态变化、勾选与分档、一键智能清理、取消、失败汇总（设置目录指向临时位置） |
| `--cleanfix` | 清理失效修复：WinSxS 分发、DISM 被拒后的兜底、升级残留实测、失败分组、被占用清单、日志格式（命令全部是假的） |
| `--space` | 空间分析转清理：路径校验与拒绝原因、空目录链、回收站容量预检、清空目录降级、STA 线程套间 |
| `--rules` | 规则库：内嵌规则的名称、路径、清理方式，新增的「注意」级规则必须默认不勾选 |
| `--analysis` | 空间分析、重复文件、增长诊断三个页面的模型与树图算法 |
| `--shell` | 外壳契约：导航服务、页面发现、对话框服务与轻提示的接线 |
| `--cleanpage` | 清理页视图 |
| `--analysispage` | 空间分析、重复文件、增长诊断三个页面的视图 |
| `--settings` | 设置页与对话框 |

套件全部通过时末行是 `<名字大写>_OK`，例如 `THEME_OK`；有断言失败时逐条打印 `FAIL` 并返回非零退出码。个别用例在当前机器上不适用时打印 `SKIP`，例如测试进程已经是管理员时，「非管理员写不了重启删除队列」的分支无法验证。

## 截图

```powershell
dotnet run --project tests/Regression/Regression.csproj -c Release -- --shot _tmp/shots --theme both
```

在屏幕外建出设计系统样例与各页面，按主题各出一张 PNG。`--theme light|dark|both` 选主题，`--scale 1.5` 指定缩放比例，`--only <名称片段>` 只出名字包含该片段的图，`--settle <毫秒>` 指定渲染前的等待时间（默认 700）。新增截图只需加一个实现 `IShotProvider` 的类。

## 发布产物

```powershell
dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
pwsh -NoProfile -File tests/Regression/published-smoke.ps1
```

冒烟脚本启动真实的单文件 `CacheCleaner.exe --smoke <目录>`。程序自己在屏幕外建出主窗口与每个页面并截图，把 DPI 感知级别、资源键、规则数量和逐项结果写进 `<目录>\smoke-report.txt`，全部通过时退出码为 0。不扫描、不清理、不保存设置。

## 只读实测

```powershell
dotnet run --project tests/Regression/Regression.csproj -c Release -- --disk-live
```

只读统计系统盘占用，输出文件数、目录数及无法读取或跳过的链接数量，不动任何文件。
