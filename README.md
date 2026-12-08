# Codex Usage Tray for Windows

**简体中文** · [English](README.en.md)

在 Windows 任务栏查看 Codex 和 Claude 还剩多少额度、何时重置。单击托盘图标可查看最近会话，打开主窗口可按项目、模型和日期查看本地 Token 用量与估算费用。

## 快速开始

**从源码运行 1.6.2。** 准备好 .NET 10 SDK、WinUI 构建工具和 WebView2 Runtime 后，在仓库根目录打开 PowerShell，依次运行以下命令。第一条构建并注册应用，第二条打开主窗口。

```powershell
.\RegisterCodexUsageWidget.ps1
.\StartCodexUsageTray.cmd
```

如果你使用 Codex，也可以直接告诉它「帮我部署 https://github.com/SuperMan-Sam/Codex-Usage-Tray-Windows 」。首次打开时，应用会读取已登录的 Codex CLI 额度。如需登录，打开「官方页面」，完成登录后点击「刷新」。在 Windows 11 上，按 `Win+W`，选择添加小组件，再固定 `Codex Usage`。小组件显示托盘应用最近一次成功刷新的数据。

### 使用发布包

从 [GitHub Releases](https://github.com/SuperMan-Sam/Codex-Usage-Tray-Windows/releases) 选择所需版本，下载 Windows x64 ZIP，解压并运行 `Install-CodexUsageTray.cmd`。发布包自带运行所需组件，无需安装 .NET SDK。请保留解压目录，Windows 从该目录启动已注册的应用。请核对发布标签，仓库截图对应源码版本 1.6.2。

从 1.6.2 源码构建的安装包支持以下命令。安装脚本会在升级前保存旧版布局，升级失败时恢复，保留用户设置和日志。

| 操作 | 在解压目录运行 |
| --- | --- |
| 仅校验文件 | `.\Install-CodexUsageTray.ps1 -ValidateOnly` |
| 恢复旧版布局 | `.\Install-CodexUsageTray.ps1 -Rollback` |

## 界面截图

以下为 1.6.2 的中文界面，项目名、用量和费用均为演示数据。

**任务栏**

Codex 和 Claude 各占一行，依次显示 5 小时和每周剩余额度。

<img src="docs/screenshots/taskbar.png" width="190" alt="任务栏：Codex 和 Claude 各占一行，依次显示 5 小时和每周剩余额度。" />

**用量概览**

查看额度使用率、重置时间和按当前速度估算的用量。

<img src="docs/screenshots/overview.png" width="760" alt="用量概览：查看额度使用率、重置时间和按当前速度估算的用量。" />

**每日用量**

按天比较两个客户端的估算费用，也可切换为 Token 数量。

<img src="docs/screenshots/daily.png" width="640" alt="每日用量：按天比较两个客户端的估算费用，也可切换为 Token 数量。" />

**项目与模型明细**

查看各项目和模型的 Token 总量。

<img src="docs/screenshots/details.png" width="760" alt="项目与模型明细：查看各项目和模型的 Token 总量。" />

**托盘浮窗**

单击托盘图标查看额度和最近会话。

<img src="docs/screenshots/flyout.png" width="360" alt="托盘浮窗：单击托盘图标查看额度和最近会话。" />

## 任务栏、托盘与设置

- 任务栏显示剩余额度；概览中的进度条显示已用额度。客户端输出时，任务栏还可显示实时输出速度。默认浮动显示块跟随主窗口所在显示器和任务栏 DPI，占用空白位置，空间不足时自动隐藏。
- Windows 11 可选用 Windhawk 模组，将读数嵌入主显示器的任务栏，随任务栏切换主题或自动隐藏。单击打开浮窗，双击打开主窗口，右键打开菜单。停用模组后恢复浮动显示。[模组源码与安装脚本](windhawk/)
- 托盘图标绿色表示正常，剩余额度 ≤20% 时为黄色，≤10% 时为红色；灰色表示数据未知、过期、需要登录或暂不支持。悬停可查看状态，右键可刷新、打开官方页面、进入设置或退出。资源管理器重启后会恢复托盘图标。
- 设置中可开启随 Windows 启动、调整任务栏字号（7–28），以及开启低额度与额度恢复提醒。提醒默认关闭，仅使用有效的新数据。系统从睡眠恢复后会重新读取额度。
- 界面语言可选跟随系统、简体中文（`zh-CN`）或英语（`en-US`）。跟随系统时，中文 Windows 界面使用简体中文，其余使用英语。设置覆盖主窗口、托盘菜单、任务栏和小组件。内嵌官方页面使用其自身的会话语言。设置页支持滚动，长路径自动换行，关闭按钮始终可见。

## 用量统计

按今天、近 7 天、本月、全部历史或自定义日期查看统计，可按项目、模型和模式筛选，并将当前结果导出为 CSV。明细包括输入、输出、缓存和推理 Token，以及按客户端和模型汇总的估算美元费用。中文界面以「万」「亿」缩写大数。官方额度返回重置时间时，还可查看当前 5 小时窗口内的 Codex Token 数。

- **Fast 模式**。应用将本地 `logs_2.sqlite` 中的提交元数据与 `turn_context` / `task_started` 的轮次 ID 关联。`priority` 和 `fast` 计入 Fast，显式 `default` 计入标准模式，其余计入未知。Fast 占比以所选范围内全部 Codex Token 为分母，包含未知模式。此数值说明请求使用的服务层级；实际计费由服务端决定。模式标记不改变估算费用。首次读取后只查询新增调试日志，即使 Token 文件已缓存也会更新；本地仍保留的日志决定可回溯的范围。
- **历史周额度**。统计读取活动和归档会话中的共享 Codex 周额度（`rate_limits` 中 `window_minutes = 10080`），包括仅记录额度的事件。每个重置周期取观测到的最高使用率，再跨周期求和。例如 75% + 80% + 100% = 255%，约合 2.55 份完整周额度。每组以首个重置时间为准，允许 1 分钟偏差。此统计独立于日期筛选，不含模型专属额度和 5 小时窗口。缺失日志、最后一次记录之后的用量或过于接近的重置时间都会限制精度。
- **支持的本地来源**。OpenCode、Claude Code、Codex、Cursor、Gemini、Amp、Codebuff、Droid、OpenClaw、Pi、Kimi、Qwen、RooCode、KiloCode、Mux、Kilo、Crush、Hermes、Copilot、Goose 和 Antigravity。

## 数据来源与隐私

**Codex 额度。** 应用每 5 分钟通过已登录的 Codex CLI 调用 `account/rateLimits/read`，并通过 `account/usage/read` 获取可用的账户累计 Token 数。每次刷新后关闭只读 app-server 进程。托盘应用不读取 Codex 的 `auth.json`，也不调用 ChatGPT 私有网络接口。本地账户哈希用于识别账户切换，共享额度和模型专属额度（如 Codex Spark）分别处理。

结构化读取失败时，应用使用 WebView2 打开[官方用量页面](https://chatgpt.com/codex/settings/usage)。Cookie 和会话保存在当前用户的本地应用数据目录。应用可解析中英文时间、AM/PM 和相对时长。无法解析或需要登录时会显示相应状态；上一次成功的数据会标记为过期，缺失值显示为「—」。Windows 小组件只读取已缓存的额度快照。

**Claude 额度（默认关闭）。** 启用后，应用从本机 `~/.claude/.credentials.json` 读取 Claude Code 的 `claudeAiOauth.accessToken`，仅发往 `api.anthropic.com` 查询额度。应用不保存或记录该令牌。令牌过期时，应用可运行 Claude CLI，通过一条简短的 Haiku 请求触发续期，两次尝试至少间隔 10 分钟。需要重新登录时，可点击 Claude 额度行下方的登录按钮。此额度接口未公开，后续可能变更。

**Token 与费用。** 应用每分钟在本机扫描支持的会话日志，读取模型、时间和 Token 数等用量元数据，不上传日志。估算费用使用 LiteLLM 和 OpenRouter 的公开模型价格，网络不可用时回退到本地价格缓存。实际费用以服务商账单为准。Codex 扫描以下两个目录：

```text
%USERPROFILE%\.codex\sessions
%USERPROFILE%\.codex\archived_sessions
```

计数以 `last_token_usage` 为增量，`total_token_usage` 只用于去重和检查累计值是否单调，避免会话恢复或上下文压缩时重复计数。

### 本地文件

以下路径均相对于 `%LOCALAPPDATA%\CodexUsageTray`。提交或分享项目时，请排除个人日志、登录数据、设置、缓存和本地构建产物。

```text
WebView2/
Pricing/
Pricing/token-scan-v7.bin.gz
usage-snapshot.json
settings.json
token-meter-settings.json
taskbar-mod/state.json
```

扫描、定价和汇总在后台进行。扫描缓存保存用量元数据，未修改的文件可跨重启复用。对于追加写入的 Codex JSONL，扫描器保留模型、轮次、模式和累计计数，从上次位置继续读取。文件截断或边界内容变化会触发重新解析，未写完的末行在文件下次变化时重试。诊断页显示日志读取字节数（不含缓存和数据库）、耗时、缓存命中和进程工作集。

## 构建与测试

应用使用 WinUI 3，目标框架为 `net10.0-windows10.0.26100.0`，最低系统要求为支持 Windows App SDK 的 Windows 10 1809。Windows 小组件面板需要 Windows 11。从仓库根目录运行：

```powershell
$platform = if ($env:PROCESSOR_ARCHITECTURE -eq "AMD64") { "x64" } else { $env:PROCESSOR_ARCHITECTURE }
dotnet build .\CodexUsageTray\CodexUsageTray.csproj -c Debug "-p:Platform=$platform"
dotnet test .\CodexUsageTray.Tests\CodexUsageTray.Tests.csproj -c Debug "-p:Platform=$platform"
```

可直接运行刚构建的项目：

```powershell
dotnet run --no-build -c Debug "-p:Platform=$platform" --project .\CodexUsageTray\CodexUsageTray.csproj
```

运行 `.\Build-CodexUsageTrayRelease.ps1` 可生成发布包，输出到 `BundleArtifacts/`。发布包包含应用、安装脚本、文档和文件校验清单。测试覆盖额度解析、共享与模型额度分离、中英文重置时间、托盘阈值、各客户端日志样例、Token 汇总、价格缓存及回退、未知价格、目录权限、文件锁和 SQLite 版本。

## 常见问题

| 现象 | 处理方法 |
| --- | --- |
| 任务栏文字太小或消失 | 在设置中调大任务栏字号。如果空间不足，默认浮动显示块会自动隐藏；减少占用任务栏的按钮后再查看。 |
| 官方页面空白或额度未知 | 在主窗口打开「官方页面」，确认已经登录后点击「刷新」。Windows 小组件也需要托盘应用至少成功刷新一次。 |
| Token 数与其他工具不同 | 比较日期、筛选项、是否包含归档会话，以及是否按 `last_token_usage` 的增量计数。 |
| 需要查看重置时间或模型专属额度 | 打开概览和诊断页，核对重置时间、数据来源及最近成功刷新的时间。 |

## 项目结构

| 位置 | 内容 |
| --- | --- |
| `CodexUsageTray/` | WinUI 3 主程序、WebView2、原生托盘图标（`Shell_NotifyIconW`）和 Windows 小组件提供程序 |
| `CodexUsageTray.Core/` | 额度解析、Token 统计、定价缓存和共享数据模型 |
| `CodexUsageTray.Tests/` | MSTest 单元测试 |
| `windhawk/` | 可选的 Windows 11 任务栏模组及安装脚本 |
| `StartCodexUsageTray.*`、`RegisterCodexUsageWidget.ps1` | 启动程序，构建并注册小组件 |

## 许可证

项目采用 [Codex Usage Tray 非商用许可证](LICENSE)。允许个人使用、学习、研究、评估以及附带许可证的非商业修改和分享。销售、收费分发、集成到商业产品或付费服务中，或主要用于商业利益或金钱报酬，均需取得权利人的单独书面许可。

Token 统计参考了 MIT 许可项目 [tokscale](https://github.com/junhoyeo/tokscale) 的行为与兼容性实现。详见[第三方声明](THIRD_PARTY_NOTICES.md)。
