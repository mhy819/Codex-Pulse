<p align="center"><a href="README.md">简体中文</a> · <strong>English</strong></p>

<h1 align="center">Codex Pulse</h1>

<p align="center">See Codex quota and estimated speed on your taskbar. Track tokens by project and session.</p>

<p align="center">
  <a href="https://github.com/mhy819/Codex-Pulse/releases/download/v1.6.1/CodexPulse-Windows-x64.zip"><img src="docs/demo/download-en.svg" width="366" alt="Download Codex Pulse v1.6.1 for Windows x64, portable ZIP"></a>
</p>

<p align="center">
  <a href="https://github.com/mhy819/Codex-Pulse/releases/tag/v1.6.1">Release notes</a> ·
  <a href="https://github.com/mhy819/Codex-Pulse/releases/download/v1.6.1/CodexPulse-v1.6.1-GitHub.zip">MIT source ZIP</a> ·
  <a href="docs/guide.en.md">User guide</a>
</p>

<p align="center"><strong>Windows 10 / 11 x64</strong> · .NET Framework 4.8 · Extract the ZIP and run <code>start.cmd</code></p>

<p align="center">
  <a href="docs/demo/dashboard.png"><img src="docs/demo/dashboard.png" width="29%" alt="Floating dashboard with session status, speed, context, quota and weekly usage"></a>
  <a href="docs/demo/calendar.png"><img src="docs/demo/calendar.png" width="68%" alt="Usage calendar showing the selected day's token count by project"></a>
</p>

<p align="center"><sub>Dashboard and calendar · Sample data only. Click to enlarge.</sub></p>

## Quick start

1. Download [CodexPulse-Windows-x64.zip](https://github.com/mhy819/Codex-Pulse/releases/download/v1.6.1/CodexPulse-Windows-x64.zip) and **extract the entire archive**. Keep the `plugins` folder and `libzstd.dll` in place so Pulse can read compressed history.
2. Double-click **`start.cmd`**. The first run indexes your local Codex sessions. Watch the progress at the bottom of the dashboard. The desktop app runs without administrator rights, Python, a separate API key or the chat plugin.
3. Click the gear → **常规** (General) → **设置中心语言** (Settings language) → **English** → **Save**. In v1.6.1, the dashboard and diagnostic messages remain in Chinese. The [guide](docs/guide.en.md#finding-your-way-around) pairs the Chinese controls with their English meanings.

Click **今日 Token** (Today) or **本周 Token** (This week) to see sessions. For a fresh account quota reading, sign in to Codex on this PC, make sure the Codex CLI is available and press `F5`.

**Prefer the taskbar alone?** Press `Esc` to hide the dashboard. The strip keeps updating. Click the tray icon to restore the dashboard or right-click it to quit. If the taskbar has no free space, the strip moves to the edge of the work area.

<p align="center"><img src="docs/demo/taskbar.png" width="275" alt="Example taskbar showing 11% remaining in the five-hour window, an estimated 90 tokens per second and 49.5% context usage"></p>

<details>
<summary>Start offline using only local records</summary>

Exit any running instance from the tray. Open PowerShell in the extracted folder and run the following command.

```powershell
.\plugins\codex-pulse\bin\CodexPulse.exe --offline
```

The `--offline` flag locks the switch for this run. To save a preference, quit Pulse, launch it normally and enable **General → Offline mode**. Pulse can still show quota snapshots in local logs and flags stale or missing readings.

</details>

## Trace a usage spike to a session

In the calendar above, April 25 is the busiest day at 5.06M tokens. To find the session behind that peak, open **日历** (Calendar) → **定位峰值日** (Find peak day) → **查看当日项目** (Projects for this day). Select a project and double-click a session to open **任务复盘** (Turn review).

| Project usage | Usage breakdown |
| --- | --- |
| [![Project ranking with a 14-day trend and the sessions behind it](docs/demo/projects.png)](docs/demo/projects.png) | [![Five-minute usage bins and a spike in uncached input](docs/demo/attribution.png)](docs/demo/attribution.png) |
| Open **项目** (Projects) to sort by tokens, uncached input or active time. **拆分子会话** shows each thread separately. | Open **消耗归因** (Usage breakdown) → **定位峰值** (Find peak). Expand sessions and turns to investigate spikes or drops in cache hit rate. |

| To check | Where to look |
| --- | --- |
| Will my quota last until reset? | Click the quota percentage to compare heavy, normal and light usage. Pulse tests a personal forecast against local history and uses the normal scenario when samples are sparse. |
| Why did the speed change? | Hover over the speed to check timing quality. Pulse can switch to rolling or whole-turn throughput. A timer appears while tools run or approval is pending. |
| Which session am I watching? | Open **实时会话** (Live sessions) → **锁定到桌面** (Pin session). Choose **恢复跟随** to follow the desktop again. |
| What changed after compaction? | In **压缩与缓存** (Compaction and cache), select an event to compare context freed and cache hits, then choose **缓存恢复** (Cache recovery). |
| How do I reduce background work? | Open **Performance → Eco** in Settings. Pulse switches to Eco on battery by default. |

<details>
<summary>See quota forecasts, compaction history and English settings</summary>

### Quota forecast

![Quota cycle, next-hour estimates, historical errors and three usage scenarios](docs/demo/forecast.png)

### Compaction and cache

![Context size and cache hit rate before and after a compaction](docs/demo/cache.png)

### English settings

![General settings with offline mode, language, shortcut and throughput window](docs/demo/settings-en.png)

</details>

## Data and privacy

- **The desktop monitor makes no model generation requests.** It analyzes local logs and, by default, asks the signed-in Codex CLI for read-only quota and usage data. Check **Health check** for request counts. Asking Codex a question or using the optional chat skill still uses conversation tokens.
- **Local usage and account quota have different scopes.** Pulse uses your Windows time zone and starts the week on Monday. Input includes cached tokens and output includes reasoning tokens. Activity on other devices can affect account quota. Token counts cannot predict a quota percentage on their own.
- **Check what you share.** Pulse does not upload your conversations. Screenshots and ordinary JSON reports can reveal session names, file paths or IDs. Choose **Data & privacy → Export JSON** for a redacted health report when [reporting an issue](https://github.com/mhy819/Codex-Pulse/issues).

## Troubleshooting

**No sessions yet?** Let the first scan finish and check that you have used Codex on this PC. Pulse reads `CODEX_HOME` or `%USERPROFILE%\.codex`. In **Data & privacy**, select the parent folder containing `sessions` or `archived_sessions`. A custom folder automatically enables offline mode.

**Why does the speed show a dash?** A turn may have no output yet, or the log may lack enough timing data. Pulse estimates tokens per second from recorded events. Click the speed to inspect the timeline and tool durations.

**Building from source or using the chat plugin?** See [CLI and builds](docs/guide.en.md#cli-and-builds), the [optional plugin](docs/guide.en.md#chat-plugin) and [data sources](docs/guide.en.md#data-sources-and-privacy). The original v1.6.1 tag predates the license file. Use the MIT source ZIP linked above for that release.

---

© 2027 **Hanyuan Ma** · [MIT License](LICENSE) · [libzstd BSD license](plugins/codex-pulse/bin/LICENSE-zstd.txt) · [Acknowledgments](docs/guide.en.md#acknowledgments)
