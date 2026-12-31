# Codex Pulse user guide

[English home](../README.en.md) · [中文手册](guide.zh-CN.md) · [Download for Windows x64](https://github.com/mhy819/Codex-Pulse/releases/download/v1.6.1/CodexPulse-Windows-x64.zip) · [v1.6.1 release notes](https://github.com/mhy819/Codex-Pulse/releases/tag/v1.6.1)

## First run

Extract the **entire ZIP** on Windows 10 or 11 x64 with .NET Framework 4.8. Double-click `start.cmd` or run `plugins\codex-pulse\bin\CodexPulse.exe`. Leave `libzstd.dll` next to the executable to read compressed logs. The desktop monitor runs without administrator privileges, Python or a separate API key.

Give the first scan time to finish. Progress appears at the bottom of the dashboard. If you have never used Codex on this PC, there may be no local activity to show. After a task writes its first usage record, click **今日 Token** to see that day's sessions.

**Switch Settings to English.** Click the gear, open **常规** (General), choose **English** beside **设置中心语言**, then click **Save**. The dashboard, details and diagnostic messages remain in Chinese in v1.6.1. This guide includes their on-screen labels.

**Go offline from the first launch.** Exit any running instance from the tray, open PowerShell in the folder containing `start.cmd`, and run the command below.

```powershell
.\plugins\codex-pulse\bin\CodexPulse.exe --offline
```

This locks the offline switch for this run. To save a preference, start normally, then open **General → Offline mode** and click **Save**. In either case, local quota snapshots remain available when present. A fresh account reading requires a signed-in Codex CLI.

| I want to… | Jump to |
| --- | --- |
| Navigate the Chinese dashboard | [Control labels](#finding-your-way-around) · [Desktop and taskbar](#desktop-and-taskbar) · [Speed and status](#speed-and-status) |
| Explain a spike or a slow turn | [Usage breakdown](#usage-breakdown) · [Projects and calendar](#projects-and-calendar) · [Turn review](#turn-review) · [Compaction and cache](#compaction-and-cache) |
| Plan my remaining quota | [Quota and budgets](#quota-and-budgets) · [Personal forecasts](#personal-forecasts) |
| Adjust monitoring | [Settings](#settings-and-health) · [Power](#performance-and-power) · [Notifications](#notifications) · [Data and privacy](#data-sources-and-privacy) |
| Use the optional plugin or build Pulse | [Chat plugin](#chat-plugin) · [CLI and builds](#cli-and-builds) · [Release checks](#release-checks) |

All screenshots use fictional records. [View the dashboard](demo/dashboard.png) or [the taskbar strip](demo/taskbar.png).

## Finding your way around

| Chinese label | Meaning | What to do |
| --- | --- | --- |
| 今日 Token · 本周 Token | Today · This week | Click a total or a daily bar. Use the arrows to move by day or week. |
| 会话明细 | Session details | Choose 全部 for lifetime totals. Search by project, title, ID or model. Sort by 总 Token (tokens) or 最近活动 (latest usage in the selected period). |
| 拆分子会话 | Split child sessions | Show one row per thread. The default parent row already includes child threads and automatic reviews. |
| 实时会话 | Live sessions | View phase, throughput, context and last activity. The headline counts running main sessions. You can include child threads or show only running tasks. |
| 锁定到桌面 · 恢复跟随 | Pin session · Resume following | Keep one thread on the dashboard or switch back to the Codex desktop selection. The window pin controls always-on-top separately. |
| 项目 · 日历 | Projects · Calendar | Compare projects or click a day to see its contributors. |
| 消耗归因 · 定位峰值 | Usage breakdown · Find peak | Find a five-minute spike, then expand sessions and turns. |
| 额度预测 | Quota forecast | Click the remaining percentage to compare scenarios, budgets, reset times and past prediction errors. |
| 压缩与缓存 | Compaction and cache | Select an event and compare context and cache hits on either side. |
| 任务复盘 | Turn review | Click the speed reading to inspect model, tool, compaction and waiting time. |
| 账户日统计 | Account usage by day | Check the service's figures separately from the local history. |
| 通知 · 静音 | Notifications · Mute | Open the bell, review events and change alert preferences. |
| 监控自检 | Health check | Inspect resource use, indexing, session matching, quota freshness and requests made by Pulse. |

Hover over figures for exact values. K, M and B denote thousands, millions and billions. A dash means the reading is unavailable.

## Desktop and taskbar

Drag the title bar to move the dashboard. Double-click it to collapse to the compact strip. Double-click the compact strip or click its arrow to expand. Press `Esc` to hide the dashboard, click the tray icon to restore it, or right-click the icon and choose **退出** to quit. Starting Pulse again restores the active instance.

- By default, hovering for about 0.4 seconds expands the strip. Leaving for about 0.65 seconds collapses it again. After two idle minutes without a running task or mouse hover, the window temporarily folds. You can choose one, two or five minutes, or turn this off. Manual collapse takes priority.
- The window snaps within 14 logical pixels of a work-area edge. Pulse remembers each monitor separately. Scale ranges from 85% to 130% and opacity from 65% to 100%. On small displays it can hide the weekly bars to make room.
- Right-click the strip to choose the speed source and optional columns. Available readings include today's and this week's totals, machine-wide throughput, context, active sessions, today's cache hit rate and uncached input. Under **General**, the optional global shortcut supports a preset or a custom combination. It works only while Pulse is running. A conflict triggers an attempt to restore the previous shortcut.
- The taskbar strip shows the active quota window with the lowest remaining percentage, a speed or timer, then context or your selected metric. Click it to handle a pending action, open unread notifications or toggle the dashboard, in that priority order. **常驻任务栏** toggles the strip. The Windows taskbar button's progress bar also shows remaining quota.
- The strip is a separate window. Pulse checks [taskbar position](https://learn.microsoft.com/en-us/windows/win32/shell/abm-gettaskbarpos) and control bounds on the primary display. For vertical or crowded taskbars, or when it cannot identify free space, it uses the edge of the work area. It normally hides for full-screen apps and follows taskbar auto-hide. The native progress bar uses [WPF TaskbarItemInfo](https://learn.microsoft.com/en-us/dotnet/api/system.windows.shell.taskbariteminfo?view=windowsdesktop-9.0).

## Speed and status

The dashboard, compact view and taskbar choose a reading using the timing data available. Hover to see the reason and underlying samples. Live sessions always use automatic selection. Manually selecting a raw estimate, a 30-second window or a turn average still allows tools, approval requests and stale state to take priority.

| Display | Interpretation |
| --- | --- |
| 生成估算 · 计时高 | Estimated generation rate, marked ≈. At least two measured seconds cover 35–100% of the turn, at least 99.9% of output is paired with timing, and no timing intervals are missing or inferred. An active sample is at most 15 seconds old. |
| 30s 吞吐 · 计时中 | When timing is incomplete, short or aging, Pulse can divide the output recorded in the last 30 seconds by 30. This needs two positive output samples in that window for the same thread and turn. |
| 整轮吞吐 · 计时低 | The turn average includes tools and waits. It is used for very sparse or implausible timing, stale samples, or when the intermediate mode lacks rolling data. |
| 等待采样 | Pulse is waiting for a start signal, output or enough elapsed time. No usable rate is available yet. |

Generation estimates divide paired output tokens by the union of reasoning, response and tool-argument generation intervals. Tool execution is excluded. Pulse estimates missing tool-argument starts from adjacent events only when the boundaries are clear and tools do not overlap. Output lacking a time match still counts toward usage and throughput.

The low-confidence fallback applies when timing is under 0.5 seconds, the estimate exceeds 300 tok/s, a turn of at least 30 seconds has less than 10% timing coverage, coverage exceeds 105%, paired output is below 70% or above 100%, or an active sample is over 30 seconds old. Automatic mode caps what it will display at 300 tok/s to limit misleading spikes. Raw estimates remain available in manual mode and turn review. The log lacks individual token timestamps, so all generation rates are estimates.

**全机吞吐** aggregates output across threads in the selected Codex directory. Click the large figure or chart to cycle through 30, 1 and 10 seconds. The chart shows the past minute. The upper card refers to the selected thread. A request may write all its output at once, causing short spikes or zeroes. A completed turn's average freezes at completion.

**工具执行中** shows how many tools are pending and how long the oldest has been waiting. **等待确认** needs an explicit blocking event. A separate pending session can show **另有待确认**. Opening that session leaves the pinned thread unchanged. An asynchronous question goes to notifications. After 15 quiet minutes an unfinished task shows **状态待确认** and drops out of the running count, including when a tool has stayed silent that long.

For desktop following, Pulse reads the recent local route and thread mapping from `.codex-global-state.sqlite`. Multiple windows can cause lag. If the route is unavailable, **最近活跃** favors a running main thread. A known ID with no local match is marked as unmatched. Context uses the most recent request total and reported window size. After compaction it waits for a new snapshot. Reserved space and missing events can explain differences from the Codex UI.

## Usage breakdown

Open **消耗归因** or the dashboard's anomaly count. Start with the last 15 minutes or choose 10 minutes, one hour or 24 hours. Click **展开会话** (Expand sessions) and then **展开轮次** (Expand turns). Open a turn with a timeline to review it. For records without timing, inspect the thread's cache data.

![A five-minute peak and two fictional projects](demo/attribution.png)

- The chart always shows twelve five-minute bins ending at the selected time. Switch the blue metric between uncached input, total tokens, output or requests. **定位峰值** selects the busiest bin. **回到实时** restores the rolling 15-minute view. A request counts if its timestamp falls after the start and at or before the end. A range may cross midnight. Late log writes can change historical results.
- Each request counts once. Child tasks inherit the parent project. The `codex-auto-review` request model identifies automatic reviews. Reviews and child tasks can overlap and are included in totals. Peak concurrency uses overlapping task intervals with recorded activity in the window. Old records without turn IDs are grouped by thread under **轮次未知**.
- For a post-compaction comparison, Pulse takes up to five ordinary requests on each side, stopping at adjacent compactions in the same thread. It subtracts the earlier average uncached input multiplied by the number of qualifying later requests from the actual later input in the time window. A missing baseline gives a dash. The difference is already reflected in the total and does not establish causation.

**Anomalies.** Pulse compares the last ten minutes with the preceding hour per project, regardless of the displayed range. The baseline divides the previous hour's uncached input by six. With the default settings, the recent window needs at least three requests and 30,000 uncached input tokens. The earlier window needs at least six requests and 30,000 input tokens.

| Signal | Default condition |
| --- | --- |
| 非缓存突增 · Uncached input spike | Recent uncached input reaches at least three times a positive baseline. A zero baseline has no ratio. |
| 命中率下降 · Cache hit drop | The previous hit rate was at least 50% and fell by 15 percentage points or more. |
| 持续低输出 · Sustained low output | One turn on one thread has at least four requests over at least two minutes, at least 5,000 uncached tokens in each of three minute bins, at least 50,000 in total, and output below 1% of that total. This test is independent. |

These signals help locate work worth reviewing. Legitimate searches can trigger them. Repeated clicks on the anomaly count cycle through projects. The initial scan establishes a baseline silently. New transitions to an anomalous state can alert once per project every 30 minutes by default. Continuing anomalies do not generate repeated alerts. An incomplete index suspends those alerts. A single alert opens the original ten-minute range.

## Projects and calendar

![Project ranking with a project's sessions and 14 days of usage](demo/projects.png)

**项目分析** groups main sessions by starting working directory. Child sessions and automatic reviews follow the main session. Directory separators, Windows case, long-path prefixes and relative path components are normalized. Matching folder names get short distinguishing IDs. A missing parent directory falls back to the thread directory, then **未归属项目** (Unassigned). Subfolders form separate projects. Later directory changes do not reassign past activity.

Select a day, week, month or all time. Sort by tokens, uncached input, active time or number of main sessions. **定位当前项目** locates the followed or pinned session. The 14-day chart ends on the last day of the range, capped at today, and compares the two weeks. Today may be incomplete. Project share is based on total tokens. Uncached input equals input minus cached input.

Active time includes tools, approvals and waiting. Intervals are clipped to the selected period and merged within each session, project and machine total. Parallel work can make the sum of rows exceed the overall total. Running tasks count up to the present. After 15 minutes without activity an unfinished task stops at its last signal. A session may have active time before it records any token usage.

![Daily heat map and the five projects contributing to the selected day](demo/calendar.png)

**用量日历** uses local dates and a Monday-first layout. Click the month to jump to recorded history, the arrows to move one month, or **定位峰值日** to select the peak. Switch between total tokens, uncached input, output and requests. The five color levels use 5%, 20%, 45% and 75% of the current month's peak. The scale changes with month, project or metric. Compare exact numbers across months.

A dash means no local requests. Zero means requests existed with a zero value for that metric. Only days with requests contribute to the active-day average. The right pane lists projects for a date, or sessions if filtered to one project. If small screens hide labels, hover over or select the date.

## Turn review

Select **任务复盘**, choose a turn and switch between **慢调用 Top 10** (Slowest calls) and **完整时间线** (Full timeline). Double-click a call or press Enter to locate it. The number after # identifies its position in the turn.

**Time accounting.** Wall time runs from the start to the end of the turn. The reported `time_to_first_token_ms` overlaps that time. Pulse assigns overlapping intervals to compaction first, generation second and tool round trips third. Each millisecond counts once. Remaining time covers waits and gaps in the log. The timeline retains the original overlapping events. The slowest list includes only calls with matched return events. A tool round trip includes scheduling, waiting and transport.

**模型对比** compares successful, completed main tasks by model and reasoning effort. Check sample size and median first-token and turn times. Estimated generation speed uses summed paired output and generation time. Overall throughput uses all output and total elapsed time. Short or batched timing records can inflate generation estimates. Compare similar tasks with their tool times and sample counts in mind.

**上下文与恢复** plots context usage per ordinary request. A turn may include multiple requests. Purple markers show compaction. The reference uses the median pre-compaction level for the same model and window using only earlier events, excluding explicit manual compactions and levels outside 80–110%. Fewer than three examples triggers a reference at 95% of the window. Codex may compact at a different point.

To estimate requests remaining, Pulse averages up to 24 consecutive increments and rounds the remaining space divided by that average up to the next integer. It starts over after a model or window change, compaction or a decrease. It needs at least four increments and positive growth. The range combines the 10th and 90th percentiles of historical positions with the 15th and 85th percentiles of growth over one to four requests. Large tool results can change the estimate quickly. Warnings occur once per cycle at 90% usage, or from 80% with at most three estimated requests left.

## Compaction and cache

![Compaction history and a comparison of the surrounding cache hits](demo/cache.png)

Open **压缩与缓存** from the dashboard or a selected session. **全部压缩** shows events across threads. Double-click an event or select **查看此会话** to visit its thread. **回到当前会话** returns to the current session. Browsing leaves the desktop pin unchanged.

- Cache hit rate is total cached input divided by total input. Zero input yields an unknown rate. Session, current-turn and last-20 views use one thread. Today and this week cover the local directory, including archives and children. Hover for exact counts.
- Pulse pairs each compaction with nearby context snapshots and merges the completion event. Freed tokens measure available context space. They do not reduce account usage. Trigger type is shown only when explicitly recorded. Missing pairs or durations show a dash.
- Before and after rates use up to five ordinary requests with input on each side, within the same thread and between neighboring compactions. The compaction request itself remains in overall usage. The first hit rate after compaction and the difference in percentage points are shown separately.
- **缓存恢复** tracks how many requests and how much time it takes to reach a 90% hit rate again. It also tracks a fall of at least 20 percentage points after three to five requests averaging at least 90% hits, even without compaction. A gap of at least 30 minutes is labeled as a long interval. The next compaction stops the previous observation.
- The comparison includes mean uncached input and output per elapsed second, including tool waits. Timing begins at turn start or the previous request, and at the compaction marker for the first request after it. It excludes idle gaps between turns and compaction time. Paired generation speed is shown separately.

## Quota and budgets

Click the quota card or **额度预测**. Each window has its own reset time. Pulse uses the latest valid reading and the window length to estimate when the cycle started. Pace equals the percentage used divided by the percentage of the cycle completed. At 1×, spending matches the elapsed fraction. A higher pace can exhaust the window before reset. A lower pace can leave some quota unused. The dashboard extrapolates the cycle average.

![Quota, next-hour estimates, historical errors, a daily budget and three usage scenarios](demo/forecast.png)

The dashboard withholds an exhaustion estimate during the first five minutes or first 2% of a cycle, when use is zero or the quota is depleted, and when a reading is invalid, expired or stale. The stale threshold is one-twelfth of the window length, bounded between five and 30 minutes. A gap of at most one percentage point between usage and elapsed time is a close call.

### Comparing scenarios

The three scenarios use readings from the same quota pool, plan and window length with reset times within five seconds. When historical readings share a second, the highest used percentage wins. The current snapshot takes priority for the present second. A rollback exceeding one percentage point discards earlier short-term trends. The full-cycle average still uses current usage and elapsed time.

| Label | Assumption |
| --- | --- |
| 保守 · Heavy use | Continue at the higher of the normal rate, recent average and recent short-window peak. For a seven-day quota, this considers the past two hours and roughly one-hour intervals ending within the past six hours. |
| 正常 · Normal | For the first hour, take the median of the long-term rate and available 30-, 60- and 120-minute rates. Then use the long-term rate. For a seven-day window, that rate averages the past day and cycle to date, falling back to the cycle average. |
| 轻度 · Light use | Count only weekdays from 09:00–12:00 and 14:00–19:00 in local time. The first hour uses at most the long-term rate. Later hours use the long-term rate. Holidays receive no special treatment. |

Shorter quota windows use shorter sample spans. Less than an hour before reset, Pulse forecasts just the remaining time. The range spans the three scenarios. Account changes, service rounding and parallel work can move actual consumption outside it. Logs may lack enough identity information to separate accounts with matching plans and reset times.

### Suggested and current budgets

The suggested daily or hourly budget spreads remaining quota over the remaining time. The current period's budget measures spending against the amount available at the start of the period, multiplied by the fraction of time until reset covered by that period. A period ends no later than reset. Windows shorter than a day use an hourly budget.

If a new window began during the period and there is no evidence of rollback, accounting starts at zero usage for that cycle. Otherwise the earliest usable snapshot for the day or hour sets the baseline. Pulse marks partial coverage. Budget figures use percentage points of the whole quota window. Other devices can change the account balance.

## Personal forecasts

Opening the forecast page runs a historical comparison on this computer. Each window shows the selected method, next-hour usage, an empirical range, and either expected quota remaining or an exhaustion time. Hover over the first figure to compare with the normal scenario.

1. Pulse groups readings by plan and window length, then by four six-hour bands on weekdays and weekends. It weighs history by age, pace and main sessions active in the last ten minutes. Child activity rolls into its parent.
2. Each historical prediction uses only examples completed by that time. Pulse pairs non-overlapping readings 60–63 minutes apart within a single cycle. It skips resets, large reversals and missing end readings. Up to about 60 days of history support the comparison and a rolling 30-day training period. Both methods use the normal long-term rate for any extra minutes beyond the hour.
3. Compare sample counts and mean absolute errors over seven and 30 days. Lower error is better. The personal candidate starts with the normal method until it has four examples. For promotion it needs at least eight comparable samples over 30 days and an average improvement of at least 0.05 percentage points exceeding one standard error. With at least four seven-day examples, that period must also show no regression. Otherwise Pulse keeps the normal scenario and gives the reason.
4. After eight historical samples, previous errors of the selected method set the next-hour range. The target coverage is about 80%. Check actual hits and sample count. This range applies to the first hour only. Longer forecasts depend on future workloads. Damaged logs or expired readings suspend personal forecasts.

## Settings and health

Click the gear on the dashboard or details page, or right-click the floating strip or tray icon. Use **Save** to apply changes. **Cancel** discards preference edits. Rebuilding the index and exporting a report take effect immediately.

![General settings in English, with offline mode and the language selector](demo/settings-en.png)

| Page | Controls |
| --- | --- |
| 常规 · General | Start on sign in (off by default), start in tray, offline mode, settings language, global shortcut and throughput window. |
| 悬浮窗与任务栏 · Desktop | Always on top, snapping, folding, display, scale, opacity, accent, taskbar placement and metrics. |
| 通知与预警 · Notifications | Mute, background alerts, quota thresholds, spike and cache-drop thresholds, and cooldown. The 20%, 10% and 5% remaining alerts are on by default. The 50% threshold is optional. Crossing multiple thresholds at once reports the lowest. |
| 性能与低功耗 · Performance | Background mode, battery policy, active and idle refresh, account reads and index pruning. |
| 数据与隐私 · Data & privacy | Choose a directory containing `sessions` or `archived_sessions`, restore the default, rebuild the index or export a redacted health report. Custom directories force offline monitoring. |
| 监控自检 · Health check | Every four seconds, inspect CPU, memory, indexing, session matching, quota source and freshness, timing quality, directory watching, taskbar placement and request counts. |

**Monitor tokens** counts requests initiated by the monitor itself. The outgoing client allows only `initialize`, `initialized`, `account/rateLimits/read` and `account/usage/read`. The desktop monitor makes no generation requests. Questions you send to Codex, including chat skill requests, have ordinary conversation costs. For support, choose **Data & privacy → Export JSON**. The health export excludes conversation content, session names, IDs, paths and credentials. A normal CLI report can include identifiers.

## Performance and power

These defaults apply when directory watching is available. File changes and manual refreshes may trigger earlier updates.

| Mode | Active | Idle | Directory check | Account read |
| --- | --- | --- | --- | --- |
| Adaptive (default) | 1 s | 10 s | 30 / 60 s | 5 / 15 min |
| Live | 1 s | 1 s | 30 s | 5 min |
| Eco | 3 s | 20 s | 90 s | 20 min |

After about 90 seconds without activity and with the details page closed, Pulse enters idle mode. New log entries wake it. It normally reads just the changes and rechecks the file list after creation, archiving, truncation, duplicates or watcher trouble. When watching fails, polling becomes more frequent.

Eco reads sequentially. Normal startup uses up to three reader threads. By default, unplugging switches Pulse to Eco and restoring AC power restores the selected mode. Locking or suspending Windows pauses new collection and drawing. In-flight reads can finish. Pulse catches up on unlock or resume.

## Notifications

Open the bell or **通知**. Pulse keeps the last 100 events in memory. Startup skips past tasks, and events first detected more than two minutes late do not produce banners. Child sessions, automatic reviews and archived threads do not get separate alerts. Pulse groups events arriving roughly two seconds apart, with at least eight seconds between batches.

- The default **只提醒后台** limits banners to background work. It uses the foreground app and saved Codex route, which may lag with multiple windows. An unknown route while Codex is in front is recorded quietly. Pinning a session leaves this behavior unchanged.
- Completion appears in green. Questions, approvals and compaction warnings appear in amber. Failures and interruptions appear in red. **需要答复** is a nonblocking question. Only explicitly logged events can be recognized. Retryable errors do not end the turn early.
- Spending more than 0.5 percentage points over the period budget triggers one alert when the threshold is first crossed. An overrun already present at startup appears in the dashboard and forecast only.
- A Windows banner contains limited status information, a short ID and usage figures or a summary. A single notification can open a [local Codex session](https://developers.openai.com/codex/app/commands#deep-links) when the protocol handler is registered. Grouped notifications return to the notification center. Windows notification preferences can suppress banners. Muted events remain in the list.

## Data sources and privacy

- **Account.** When enabled, Pulse connects to the signed-in Codex CLI over standard input and output at startup, on manual refresh and periodically. It requests quota and daily usage through the [Codex App Server](https://developers.openai.com/codex/app-server/). Recent log records can also update the quota. Pulse prefers the Codex pool and shows one or two windows as provided. Remaining percentage is 100 minus the percentage used. An expired reading waits for a new snapshot.
- **Local files.** Pulse reads `sessions`, `archived_sessions` and `session_index.jsonl` under `CODEX_HOME` or `%USERPROFILE%\.codex`. This includes retained logs for accounts using that directory. Missing logs and unsynced activity on other devices are absent. Account daily totals use service-defined dates and coverage. Keep the two totals separate.
- **Counting.** Windows local midnight starts a day and Monday starts a week. Modern `token_usage_record.usage` events are deduplicated by response ID. Inherited child history is skipped. For older `token_count` records, Pulse uses cumulative deltas and handles repeated snapshots and counter resets. Input includes cache hits and output includes reasoning. A token count cannot be converted directly into quota points.
- **Storage.** Pulse does not read login files itself, upload conversation content or start an HTTP server. The CLI handles account access. `%LOCALAPPDATA%\CodexPulse` holds index data, quota snapshots, settings and anomaly records. The index contains identifiers, project labels, working-directory digests, models, reasoning levels, tool identifiers, event types, timestamps and counts. It excludes prompts, replies, session titles, command arguments, tool output and raw errors.
- **Maintenance.** Version 1.6.1 builds `index-v11` while retaining previous indexes and settings. `window.json` holds preferences. `reads-*.json` stores the day's read counts. Optional pruning removes current-version cache entries for missing source files under the selected directory. Original logs stay read-only.
- **Rechecking changes.** Pulse verifies file identity, creation time and a digest of previous content. Up to 20 KiB is checked in full. For larger prefixes it samples five 4 KiB regions including the beginning, middle and end. A rewrite between samples that preserves file identity can escape detection. Use **Data & privacy → Rebuild index** if totals look stale.

## Chat plugin

The desktop app works on its own. For the optional `$codex-pulse` skill, keep the extracted folder in a permanent location. With a Codex CLI that supports local plugins, run `.\install-plugin.ps1` from PowerShell in that folder. The script registers the directory as `pulse-local`, installs `codex-pulse@pulse-local` and lists the result. Open a new conversation and restart the client if the plugin is still missing.

You can also perform the same steps manually from the project root.

```powershell
codex plugin marketplace add .
codex plugin add codex-pulse@pulse-local
codex plugin list --marketplace pulse-local --json
```

To remove the chat integration, run `codex plugin remove codex-pulse@pulse-local` followed by `codex plugin marketplace remove pulse-local`. The desktop monitor does not require either registration.

## CLI and builds

Open PowerShell in the extracted folder or repository root containing `start.cmd`. Ordinary JSON reports can contain local titles and IDs. Review the output before sharing. The following commands read usage data. The examples with `--online` also query the signed-in account.

```powershell
$exe = '.\plugins\codex-pulse\bin\CodexPulse.exe'
& $exe --report --runtime | ConvertFrom-Json
& $exe --report --health --personal --thread current | ConvertFrom-Json
& $exe --report --online | ConvertFrom-Json
& $exe --report --live | ConvertFrom-Json
& $exe --report --attribution --minutes 15 | ConvertFrom-Json
$end = [DateTimeOffset]::Now.AddHours(-1).ToUnixTimeMilliseconds()
& $exe --report --attribution --minutes 10 --until-ms $end | ConvertFrom-Json
& $exe --report --thread current | ConvertFrom-Json
& $exe --report --insights --thread current | ConvertFrom-Json
& $exe --report --diagnostics --thread current | ConvertFrom-Json
& $exe --report --insights --online | ConvertFrom-Json
& $exe --report --scenarios --online | ConvertFrom-Json
& $exe --report --trends --period week | ConvertFrom-Json
& $exe --report --trends --period month --project current --metric uncached | ConvertFrom-Json
& $exe --report --trends --period day --date 2024-04-18 --metric output | ConvertFrom-Json
& $exe --report --sessions --period week | ConvertFrom-Json
& $exe --report --sessions --split --period today | ConvertFrom-Json
& $exe --report --days | ConvertFrom-Json
```

### Report options

| Option | Result and scope |
| --- | --- |
| `--runtime` | Reads the running monitor's health over a local connection without a fresh scan or account query. It fails when the monitor is absent. CPU percent is normalized across logical processors. `CorePercent` uses one core. Memory is in MiB. |
| `--health` | Reports the standalone scan under `health`. Standalone reports read `CODEX_HOME` or the default directory independently of the desktop's custom folder. Only `--online` initiates new account queries for reports. Resident counters span a local day, standalone counters span one process. |
| `--personal` | Returns `personal` and `scenarios`. Look at `Method`, `Reason`, `Next`, `Low`, `High`, `Week` and `Month`. Adding `--audit-offsets` includes per-file boundaries keyed by path digests and individual backtest records. |
| `--scenarios` | Returns quota scenarios. `NextUse` uses percentage points. `EmptyAt`, `BudgetStart` and `Reset` use Unix seconds. |
| `--live` | Follows the desktop route independently of the widget's pinned session. `live.current` includes the current turn and timing for up to six completed turns. `live.active` contains each running thread's latest readings. Add `--split` to include children. |
| `--thread current` | Uses `CODEX_THREAD_ID` supplied inside Codex. `--project current` uses the same source. From a separate terminal, use a thread UUID or a project ID instead. |
| `--attribution` | Returns `attribution.Projects`, `Checks` and `Bins`. Expand nested `Rows` to find main sessions and per-thread turns. `ThreadId` and `TurnId` link to review. `--minutes` accepts 1–1440 and defaults to 15. `--until-ms` takes a Unix timestamp in milliseconds up to the present. `--project` does not filter this report. |
| `--trends` | Includes `trends.projects`, `trends.calendar` and `scenarios`. Use `--period` with `day`, `week`, `month` (default for projects) or `all`. Choose a date with `--date`. The metric can be `total`, `uncached`, `output` or `requests`. |
| `--project` | Use `current` or an ID from `trends.projects.Rows[].Id`. The filter also applies to `--sessions` and `--days`. Top-level `today` and `week` always span the whole directory. Calendar `Days` retains recorded dates, while `Level` colors the selected month. |
| `--insights` | Returns `insights.forecasts`, `current.History`, cache metrics and the local compaction count. |
| `--diagnostics` | Adds `diagnostics.turns`, `models`, `context.Forecast`, `context.Points` and `context.Recoveries`. The newest turn is selected by default. Pass `--turn` with a `turns[].TurnId` to choose another turn. |

The plugin's PowerShell wrapper uses options such as `-Runtime`, `-Health`, `-Personal`, `-Online`, `-Attribution`, `-Minutes`, `-UntilMs`, `-Trends`, `-Project`, `-Period`, `-Date`, `-Metric`, `-Scenarios`, `-Insights`, `-Diagnostics` and `-Turn`.

**Reading the timeline.** `steps` retains raw intervals for the selected turn. `Segments` contains the non-overlapping allocation. `Kind` values 0 through 3 mean unclassified, tool, generation and compaction. Millisecond timestamps and interval endpoints use the Unix epoch. `live.current.signal` and `diagnostics.signals` include `Source`, `Value`, `Level`, `Reason`, `ElapsedMs` and the raw readings. They use automatic selection independently of the desktop preference.

### Build from source

Use the repository or [v1.6.1 MIT source archive](https://github.com/mhy819/Codex-Pulse/releases/download/v1.6.1/CodexPulse-v1.6.1-GitHub.zip) for the application source, XAML, tests and build script. The installer-free Windows package ships the executable. Exit any instance using the binary you intend to rebuild. From the source root, run the command that matches your goal.

| PowerShell | Purpose |
| --- | --- |
| `.\build.ps1` | Compile the Windows x64 application with the .NET Framework compiler and WPF libraries. |
| `.\build.ps1 -Stage` | Build to `build\stage` while keeping the bundled executable in place. |
| `.\build.ps1 -Test` | Compile and run the offline checks and render synthetic views. |
| `.\build.ps1 -Package` | Compile and create `CodexPulse-Windows-x64.zip`. |
| `.\build.ps1 -NoBuild -Package` | Package the existing version-checked executable. |

### Optional local audits

Run the Python checks with Python 3.11 or newer from the source root. Live comparisons may also need the `zstd` CLI, current Codex thread and local state database. Some tests need an uncompressed modern log with event ordinals and timing. Keep real-data renders, reports and logs private.

| Script under `tests` | Checks |
| --- | --- |
| `audit.py` and `audit_live.py` | Recompute local daily, weekly and per-thread totals. The live check also compares event order, desktop route and task state. |
| `audit_p1.py` | Recompute compaction, cache hits and forecasts. Hour-ahead comparisons can overlap. |
| `audit_p2.py` | Verify turn duration, slow calls, recovery, model medians and context forecasts. `--quick` narrows the check to current turn timing and cache data. |
| `audit_p3.py` | Verify project grouping, merged activity, calendar and quota using file boundaries. Backtest disjoint 60–63 minute windows. |
| `audit_p4.py` | Check speed, per-request usage, five-minute bins, anomaly baselines and post-compaction differences. `--verify-ms` selects an additional historical time. |
| `audit_p5.py --history` | Compare live counts and personal forecast history. `measure_p5.py --old OLD --new NEW` compares two builds. |

After `.\build.ps1 -Test`, `.\build\Tests.exe` accepts individual modes. `--notice-replay` quietly tests notification routing. `--live-trends` replays budgets, `--live-smart` checks speed and project alerts, and `--live-pulse` renders real quota and settings. `--bench-append OLD` and `--idle-replay` measure incremental and idle behavior. Replace `OLD` and `NEW` with local build paths.

## Release checks

Use an independent, clean source copy. For the live history audit, use an environment with a suitable current session. Run the commands below in separate steps.

```powershell
.\build.ps1 -Test
.\build.ps1 -Package
python -B tests\test_verify_release.py
python -B tests\audit_p5.py --history
python -B tools\prepare_github.py
```

The last step prepares `release\v1.6.1\GitHub` and its source ZIP, then checks the source snapshot, Windows ZIP and binary metadata. An existing release for the same version is compared and preserved. Use a fresh working copy for changes made since publication. Include the hidden `.agents` and `.codex-plugin` directories when distributing a prepared snapshot. The scripts do not create Git commits or publish files.

Run `python -B tools\verify_release.py PATH` on a staged folder or ZIP to check filenames, common credentials, local paths, session identifiers, readable binary strings and documentation links. Inspect the images separately. Use only synthetic previews under `docs/demo`.

## Changes in v1.6.1

1. Recheck file identity and previously read content when a log is replaced or rewritten at the same path.
2. Keep the compaction history scrollable in shorter windows.
3. Refresh daily and weekly cache rates and tooltips across date boundaries.
4. Display the most constrained valid window in both compact views and skip expired quota readings.
5. Explain offline account statistics separately for a saved preference, a launch flag or a custom directory.
6. Sort sessions by the last usage event within the selected day or week.
7. Recognize log events with long leading fields or a different field order.
8. Update the last incremental read time only after a real incremental update.

## Acknowledgments

This independent Windows implementation draws on [CodexBar's quota and usage documentation](https://github.com/steipete/CodexBar/blob/main/docs/codex.md), [dsh-context's session views](https://github.com/bowenliang123/dsh-context) and [Codex's structured error definitions](https://github.com/openai/codex/blob/main/codex-rs/protocol/src/protocol.rs).

## License

© 2027 **Hanyuan Ma**. Codex Pulse, including v1.6.1, is distributed under the [MIT License](../LICENSE). Keep the copyright and license notices with copies or substantial portions of the software.

The bundled Zstandard 1.5.6 x64 library from MSYS2 UCRT64 retains its [BSD license](../plugins/codex-pulse/bin/LICENSE-zstd.txt).
