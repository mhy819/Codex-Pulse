<p align="center"><strong>简体中文</strong> · <a href="README.en.md">English</a></p>

<h1 align="center">Codex Pulse</h1>

<p align="center">在 Windows 任务栏看 Codex 剩余额度和估算生成速度，按项目和会话追踪 Token 用量。</p>

<p align="center">
  <a href="https://github.com/mhy819/Codex-Pulse/releases/download/v1.6.1/CodexPulse-Windows-x64.zip"><img src="docs/demo/download-zh.svg" width="366" alt="下载 Codex Pulse v1.6.1 Windows x64 便携版 ZIP"></a>
</p>

<p align="center">
  <a href="https://github.com/mhy819/Codex-Pulse/releases/tag/v1.6.1">版本说明</a> ·
  <a href="https://github.com/mhy819/Codex-Pulse/releases/download/v1.6.1/CodexPulse-v1.6.1-GitHub.zip">MIT 源码包</a> ·
  <a href="docs/guide.zh-CN.md">使用手册</a>
</p>

<p align="center"><strong>Windows 10 / 11 x64</strong> · .NET Framework 4.8 · 解压后双击 <code>start.cmd</code></p>

<p align="center">
  <a href="docs/demo/dashboard.png"><img src="docs/demo/dashboard.png" width="29%" alt="桌面悬浮窗，显示当前会话、速度、上下文、额度和本周用量"></a>
  <a href="docs/demo/calendar.png"><img src="docs/demo/calendar.png" width="68%" alt="用量日历，选中一天后显示各项目的 Token 贡献"></a>
</p>

<p align="center"><sub>仪表盘与用量日历 · 截图均为虚构数据，点击放大。</sub></p>

## 快速开始

1. 下载 [CodexPulse-Windows-x64.zip](https://github.com/mhy819/Codex-Pulse/releases/download/v1.6.1/CodexPulse-Windows-x64.zip)，**完整解压**到一个文件夹。保留 `plugins` 目录和 `libzstd.dll`，以便读取压缩历史。
2. 双击 **`start.cmd`**。首次启动会为本机 Codex 记录建立索引，底部显示进度。桌面版无需管理员权限、Python、独立 API Key 或安装对话插件。
3. 点击「今日 Token」或「本周 Token」查看会话。要看最新账户额度，请先登录本机 Codex，确保 Codex CLI 可用，再按 `F5` 刷新。

**只想看任务栏？** 按 `Esc` 收起仪表盘，常驻条仍会更新。单击托盘图标可找回窗口，右键可退出。若任务栏空间不足，数字条会靠近工作区边缘显示。

<p align="center"><img src="docs/demo/taskbar.png" width="275" alt="任务栏示例，5 小时额度剩余 11%，估算生成速度 90 tok/s，上下文占用 49.5%"></p>

<details>
<summary>只用本机记录，首次启动就关闭账户查询</summary>

在解压目录打开 PowerShell，执行下面的命令。如果 Pulse 已在运行，请先从系统托盘退出。

```powershell
.\plugins\codex-pulse\bin\CodexPulse.exe --offline
```

`--offline` 会锁定本次运行的离线开关。要长期保存偏好，请退出后通过 `start.cmd` 正常启动，打开齿轮 →「常规」→「离线监控」并保存。离线时仍可读取日志中的额度快照，过期或缺失的读数会标明状态。

</details>

## 从用量峰值找到具体任务

上图中，4 月 25 日的用量最高，达到 5.06M Token。想知道是哪条会话贡献最多，点「日历」→「定位峰值日」→「查看当日项目」，选择项目后双击会话，打开「任务复盘」。

| 项目分析 | 消耗归因 |
| --- | --- |
| [![项目排行、14 天趋势及项目内的会话贡献](docs/demo/projects.png)](docs/demo/projects.png) | [![按 5 分钟分组的用量峰值和非缓存输入异常](docs/demo/attribution.png)](docs/demo/attribution.png) |
| 点「项目」，按总量、非缓存输入或活跃时长排序。点「拆分子会话」查看各线程的贡献。 | 点「消耗归因」→「定位峰值」，展开会话和轮次，检查突增的非缓存输入或下降的缓存命中率。 |

| 想了解什么 | 在哪里查看 |
| --- | --- |
| 剩余额度能否撑到重置 | 点额度百分比，比较保守、正常和轻度三种情景。程序用本机历史检验个人预测，样本不足时沿用正常情景。 |
| 当前速度为什么变了 | 在速度读数上悬停，查看计时可信度。计时不足时改用滚动或整轮吞吐，工具执行和等待确认期间显示计时。 |
| 多条会话同时运行 | 点「实时会话」→「锁定到桌面」跟踪某条线程，点「恢复跟随」切回自动选择。 |
| 上下文压缩后发生了什么 | 点「压缩与缓存」，选择一次压缩，对比释放空间和缓存命中率，再点「缓存恢复」。 |
| 笔记本上减少后台开销 | 齿轮 →「性能与低功耗」→「低功耗」。默认使用电池时自动切换。 |

<details>
<summary>查看额度预测、压缩历史和设置中心截图</summary>

### 额度预测

![额度周期、下一小时消耗范围、回测误差和三种使用情景](docs/demo/forecast.png)

### 压缩与缓存

![选中一次压缩，比较压缩前后的上下文占用与命中率](docs/demo/cache.png)

### 设置中心

![常规设置中的离线监控、界面语言、快捷键和吞吐时间窗](docs/demo/settings-zh.png)

</details>

## 数据与隐私

- **常驻监控不发起模型生成。** 程序在本机分析日志，默认通过已登录的 Codex CLI 只读查询账户额度与用量。可在「监控自检」查看实际请求。通过 Codex 对话或可选技能提问仍会产生对话用量。
- **本机用量和账户额度分开统计。** 本机按 Windows 本地时间分日，周一开始新的一周。缓存输入已计入输入，推理已计入输出。其他设备的用量可能影响账户额度，Token 数不能直接换算成额度百分比。
- **分享前请检查内容。** Pulse 不上传对话内容。普通 JSON 报告和个人截图可能包含标题、路径或会话 ID。提交 [问题反馈](https://github.com/mhy819/Codex-Pulse/issues) 时，建议使用「数据与隐私」中的「导出脱敏自检报告」。

## 常见问题

**看不到会话？** 确认 Codex 已在这台电脑留下记录，等待首次索引完成。默认读取 `%USERPROFILE%\.codex` 或 `CODEX_HOME`。如需自选目录，在「数据与隐私」中选择包含 `sessions` 或 `archived_sessions` 的上级目录。自选目录会启用离线监控。

**为什么速度显示「—」？** 当前轮次可能还没有输出，或日志尚未写入足够的计时信息。`tok/s` 是基于已记录事件的估算。点击速度可查看时间线和工具耗时。

**想从源码构建或在 Codex 对话中查询？** 参阅[构建与命令行](docs/guide.zh-CN.md#命令行与构建)、[可选插件](docs/guide.zh-CN.md#对话插件)和[统计口径](docs/guide.zh-CN.md#数据来源与隐私)。v1.6.1 的原始标签早于许可文件，下载源码请选用上方的 MIT 源码包。

---

© 2027 **Hanyuan Ma** · [MIT License](LICENSE) · [libzstd 的 BSD 许可证](plugins/codex-pulse/bin/LICENSE-zstd.txt) · [设计参考](docs/guide.zh-CN.md#设计参考)
