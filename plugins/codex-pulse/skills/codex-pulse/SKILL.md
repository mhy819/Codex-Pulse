---
name: codex-pulse
description: 在 Windows 上打开 Codex Pulse 悬浮窗与任务栏，查看个性化额度预测及回测、低功耗状态、监控自检、速度可信度、Token 消耗归因和异常、项目用量、日历、会话统计、任务复盘及压缩与缓存恢复。
---

在此 SKILL.md 所在目录下运行 PowerShell 脚本 `scripts\pulse.ps1`。使用脚本的完整路径即可，不需要切换用户项目目录。

- 用户要求打开或恢复悬浮窗时使用 `-Show`。已在运行的窗口会被唤起。
- 查看常驻版监控性能和自检时单独使用 `-Runtime`，读取同一 Windows 登录会话中当前 Pulse 的状态。未启动或超时就直接说明。独立检查本机索引用 `-Health -Thread current` 并查看 `health`，这次扫描的耗时、进程内存及请求计数与常驻实例分开。设置入口在仪表盘齿轮、悬浮条右键或托盘。不要代用户修改注册表或窗口偏好文件。
- 自检中 `Traffic.Sent` 只有握手和账户读请求。常驻程序按本机日期累计，独立报告只统计该进程。模型调用数为零时可说明监控本身未发起生成，不能用账户总量变化推断监控开销。用户在 Codex 中提问、使用对话插件会产生正常对话用量。
- 个性化预测用 `-Personal`，可同时加 `-Online`。读取 `personal[]` 的窗口、`Method`、`Reason`、`Confidence`、`Next` 与 `Low` / `High`，单位为消耗百分点。说明快照至 `Through` 的时段。比较 `Week` / `Month` 内的 `Hours`、`Comparable`、`Baseline`、`Personal`、`Applied` 和 `Hits/Intervals`。误差越小越好。样本少或改善不稳定时使用正常情景。首小时范围来自历史误差，不能用作耗尽时间的保证。空值表示不可估计。
- 查询实时速度用 `-Live -Thread current`。先看 `live.current.signal` 的 `Source`、`Value`、`Level` 和 `Reason`，说明采用生成估算、近 30 秒吞吐还是整轮吞吐。可信度针对生成计时。`tools` 或 `wait` 时给出 `Pending` 和 `ElapsedMs`，缺失样本显示未知。原始生成估算不是逐 Token 流速。`-Diagnostics` 同时返回 `diagnostics.signals`。脚本始终按智能口径计算。
- 查询高消耗任务用 `-Attribution -Minutes 15`，支持 1 到 1440 分钟和可选的 `-UntilMs` 历史 Unix 毫秒。`attribution.Projects` 按非缓存输入排序，依次展开 `Rows` 得到会话与线程轮次，`Checks` 比较各项目近 10 分钟和前 60 分钟。`Bins` 每 5 分钟统计一次，覆盖最近一小时，可用 `-Minutes 5 -UntilMs` 加目标柱的 `EndMs` 复查。消耗归因统计本机所有项目，与日历的 `-Project` 筛选独立。
- 解释 `Spike`、`CacheDrop`、`LowOutput` 时给出具体窗口、计数与比较基线，基线不足时不报倍数。`Children` 与 `Reviews` 已包含在总计中，可能交叉。`PostDifference` 是压缩后不超过 5 个普通请求相对之前平均非缓存输入的差值，不能当作额外账单或因果结论。
- 按项目查询用量用 `-Trends -Period week`，可改为 `day`、`month` 或 `all`。不指定时按月。`-Date yyyy-MM-dd` 选择日期所属的时段，`-Project current` 选择本次对话所在项目，也可传入 `trends.projects.Rows[].Id`。同名目录应按 ID 区分。
- `trends.projects` 的 `ActiveMs` 已合并重叠任务。`Rows[].Sessions` 是主会话，`Threads` 可查看独立贡献，`Children` 是其中子会话的小计，避免重复相加。`Share` 是所选项目范围内的 Token 占比。
- 历史热力图用 `-Trends -Metric total`。另有 `uncached`、`output`、`requests`。`trends.calendar.Days` 覆盖有记录的日期，`Level` 只对所选月份分级，`PeakDate` 和 `MetricTotal` 按该月份统计。主报告 `today`、`week` 始终是本机当日与本周。需要比较项目时以 `trends` 为准。
- 预测额度用 `-Scenarios`，可加 `-Online`。按窗口说明 `scenarios[].Cases` 中保守、正常和轻度三种结果。`NextUse` 是未来一小时或重置前更短时段的消耗百分点，`Rate` 是首小时后的每小时百分点，`EmptyAt` 是预计耗尽的 Unix 秒。轻度只计工作日 09–12 和 14–19 时。情景范围不保证覆盖真实结果。`BudgetStart` 到当前快照为 `Spent` 的覆盖时间，`PartialBudget` 为真时说明缺少更早读数，`Over` 表示超出时段预算 0.5 个百分点以上。若没有预测，看 `Status` 说明原因。
- 智能提醒在桌面铃铛或「通知」页管理。默认只提醒后台主会话。通知历史只保留在正在运行的桌面程序内。
- 每轮复盘用 `-Diagnostics -Thread current`。按需用 `-Turn <轮次 UUID>` 选取对应时间线。`diagnostics.turns` 按从新到旧排列，`FirstMs` 是完成事件上报的首 Token 延迟，已包含在整轮耗时。`ModelMs`、`ToolMs`、`CompactMs` 和 `OtherMs` 分配整轮墙钟时间。慢调用 `Slowest` 保留重叠的工具往返时长，不可直接相加。原始片段 `steps` 只输出选中的一轮。
- `diagnostics.models` 按模型和推理等级统计成功主任务。展示样本量、耗时中位数、包含工具和等待的总吞吐。生成估算在计时偏短时可能偏高。
- `diagnostics.context.Forecast` 的 Requests 是到估计压缩位置的普通请求数，Low 和 High 为情景范围，不能当作剩余对话轮数或触发保证。Recoveries 记录压缩或突降后的首次 90% 缓存命中及耗时。压缩前后用 `insights.current.History` 中的 Throughput、Rate、MeanUncached，分别说明吞吐、生成估算和平均非缓存输入。
- 预测额度消耗、查看压缩记录和缓存命中率时运行 `-Insights -Thread current`。可加 `-Online` 查询最新账户快照。任务栏可在额度预测页或右键菜单开关。
- `insights.forecasts` 按实际额度窗口分开推算。说明快照时间、倍速、每小时或每日预算与预计重置时间。预计耗尽时间按周期平均速度外推，不能当作服务承诺。接近临界或样本不足时说明不确定性。
- `insights.current.History` 按时间倒序展示压缩，`Before` 和 `After` 比较相邻的各最多 5 次普通请求，`FirstAfter` 是压缩后首条。命中率为缓存输入量除以输入总量，`DeltaPoints` 的单位是百分点。缺少触发类型时说明是检测到的压缩事件，不猜测是否手动触发。
- 使用 `-Thread current` 读取本次对话，依赖环境变量 `CODEX_THREAD_ID`。需要桌面最近打开的本地会话时用 `-Live`，需要指定会话时用 `-Thread <UUID>`。查看 `live.source` 与 `live.current`，缺失时说明原因。`live.active` 列出运行中的主会话，添加 `-Split` 可包含子会话。
- `turn.Rate` 是已有计时的输出除以合并生成时长的估算值，`turn.Missing` 表示缺计时的请求数。`turnThroughput` 是包括等待在内的整轮平均值，`outputPerSecond` 是当前线程近 30 秒实际吞吐。说明单位和范围。`context` 是最新上报快照，缺失数据不能当作零。
- 只询问用量时直接运行脚本读取 JSON。按需加 `-Days`、`-Sessions -Period today`、`-Sessions -Period week` 或 `-Sessions -Period all`。需要独立子会话时再加 `-Split`。
- 默认额度取本机最近快照。需要实时账户额度或账户每日数据时加 `-Online`。账户查询不可用时注明数据来源和时间，过期或缺失的额度显示未知。无需查看任何登录凭据。

本机统计按电脑时区分日、周一开始，含归档和自动审查。历史用量默认把子会话归入主会话，实时数据按线程单独计算。缓存命中已包含在输入中，推理已包含在输出中。账户日期由服务返回，两种用量不能相加。报告出现 failed 或 ignoredLines 时说明数据可能不全。只展示本次问题需要的会话信息。
