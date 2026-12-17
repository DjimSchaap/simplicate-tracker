# Simplicate Time Tracker

Track time from the Windows system tray or macOS menu bar. Start before you know the project, switch between tasks, and save bookings directly to Simplicate.

**[Download the latest release](https://github.com/DjimSchaap/simplicate-tracker/releases/latest)** · [Install](#install) · [Connect](#connect-to-simplicate) · [Track time](#track-time) · [Overviews](#review-your-hours) · [Pending entries](#pending-entries) · [Updates](#settings-and-updates) · [Build from source](#build-from-source)

![Daily overview with a running timer, four saved entries and a 30-minute gap](docs/images/daily-overview.png)

*Screenshots use sample bookings from the `main` branch. The timer’s collapse arrow was added after v2.1.1.*

## Install

Open [GitHub Releases](https://github.com/DjimSchaap/simplicate-tracker/releases/latest) and expand **Assets**. Each download includes the .NET runtime.

| Computer | Download | How to install |
| --- | --- | --- |
| Windows 10 or 11 | `SimplicateTimeTracker-Setup-<version>.exe` | Run Setup. Open the desktop shortcut or search for **Simplicate Time Tracker** in Start. |
| Mac with Apple silicon | File ending in `-osx-arm64.dmg` | Open the DMG and drag the app into **Applications**. |
| Mac with Intel | File ending in `-osx-x64.dmg` | Open the DMG and drag the app into **Applications**. |

Unsure which Mac download to choose? **Apple menu → About This Mac** lists either an Apple chip or an Intel processor. Open the installed app with Spotlight.

> [!NOTE]
> Windows may warn about an unknown publisher. macOS may block downloads labelled **unnotarized**. First verify that the download came from this repository. If you trust the Mac download, try opening it once, then choose **System Settings → Privacy & Security → Open Anyway**. [Apple’s installation guidance](https://support.apple.com/en-us/102445)

## Connect to Simplicate

1. In Simplicate, open **Settings → API → New** (*Instellingen → API → Nieuw*). Choose your own user and an expiry date. If you cannot access this menu, ask your administrator. [How to create an API key](https://support.simplicate.nl/en/articles/6693108-creating-and-deleting-an-api-key)
2. Open **Settings** in the tracker. Enter your workspace, such as `example.simplicate.app` or `example.simplicate.nl`, and paste the **API key** and **API secret**. Keep both private.
3. Click **Find employees** and select your own record. You can also enter your employee ID directly. It starts with `employee:`.
4. Choose **Save settings**. Check today’s hours in **Daily overview** or open the project picker to see your available bookings.

Your [API key inherits your Simplicate permissions](https://developer.simplicate.com/docs/api/v2/getting_started/). The tracker needs project, service and hours access, plus employee, schedule and team data to check which bookings are available.

## Track time

Click **Start** right away or pick a booking first. While the timer runs you can change the **Project**, **Service and hour type** and **Description**. Use **Edit start** to correct the start date or time.

| Task | What to do |
| --- | --- |
| Save the time | Choose **Stop and save**. The tracker sends the entry to Simplicate for the day you worked. |
| Decide on a project later | Choose **Stop for later**. The time stays on this device. Select its daily row and choose **Assign entry** to finish it. |
| Take a call mid-task | Choose **Interrupt** to save the current segment and start a separate timer. **Finish & resume** returns you to the original task. You can assign an unbooked call later. |
| Drop an accidental start | Choose **Discard timer** on an unassigned timer and confirm. |

Closing the window keeps the timer running. Use the tray or menu bar icon to reopen the tracker, stop the timer or quit. On Windows, clicking a pinned shortcut brings the running tracker back.

### Reuse a booking

- **Search** by any part of a project name or number. Only projects with a bookable hour type for the employee and dates appear. Use the arrow keys and **Enter** to choose a result or **Esc** to cancel.
- **Recent choices.** The tracker reuses the last service and hour type you chose for each project if they’re still available. Click **Description** to reuse up to five recent, distinct descriptions from finished timers and days you’ve viewed for that project.
- **Favourites → Pin current booking** saves the full booking, including the description. Pick a favourite to start or switch tasks. On an unassigned timer it keeps your start time and any description you already typed. Click **×** to unpin.
- **▶ on a daily row** starts a new timer with that row’s details. The tracker saves the current timer first, so finish selecting its project and hour type before switching. The selected booking must still be available today.

## Review your hours

### Daily overview

Pick today or an earlier date. Entries appear in time order, with untimed entries last. Hover over a row to see full details and any restrictions.

- Choose **Add entry** for a missed booking or use **+ Add** between entries to prefill the times. For example, **+ Add 30m** in the [daily screenshot](docs/images/daily-overview.png) fills in `12:30` and `13:00`. The tracker skips gaps between the last entry and a running timer.
- Choose **Edit entry** or double-click an editable row to correct its start, end or description. Use 24-hour times such as `09:00` and `10:30`. An end time of `00:00` means midnight at the end of that day.
- **Delete entry** removes the saved registration from Simplicate after confirmation. Simplicate controls which entries you can edit or delete.

The tracker records whole minutes in **Amsterdam time**. A timer from `23:50` to `00:15` records 10 minutes on one day and 15 on the next. If a daylight saving change makes the clock range disagree with elapsed time, the tracker saves the duration for that date.

### Weekly overview

Choose the ISO week number and year, step through weeks with the arrows or select **This week**. Each column shows a day’s saved total and entries in time order. Click today’s heading or an earlier day to open it in **Daily overview**.

The week runs from Monday to Sunday by default. Turn off **Weekend** to show Monday through Friday and recalculate both the total and the target for those five days. The tracker remembers your choice.

![Weekly overview in dark mode with weekday columns, a progress bar and a folded timer](docs/images/weekly-overview.png)

**Compact timer.** Click the arrow on the right of the timer to hide or show the booking fields. The clock and Start/Stop stay visible. The tracker remembers the layout.

**Progress bars** count saved Simplicate hours, including leave. Pending and running time appear separately until saved. Targets follow your schedule. If hours are missing, the tracker uses **Settings → Daily hours if schedule is unavailable** (8 hours by default). The weekly view uses this fallback only on weekdays and respects scheduled days off and weekend shifts.

### Five-minute rounding

Enable **Round time entries to the nearest 5 minutes** in **Settings** to round new entries when they sync and corrections when you change the times. For existing entries, use **Round day to 5 min** in the daily view, even with automatic rounding off. Confirming applies changes to saved entries in Simplicate.

For example, `09:06–09:27` becomes `09:05–09:25` when neighbouring entries allow it. Rounding avoids overlaps with other work. Entries Simplicate marks as leave keep their original times and can overlap work.

## Pending entries

If a save fails, open **Daily overview** on the day you worked. The **pending on other dates** button takes you to the next day with local entries.

| Status | What to do |
| --- | --- |
| **Unassigned** | Choose **Assign entry** and complete the booking. |
| **Pending sync** or **Rejected** | Hover over the row for details. Correct the entry or your connection, then choose **Sync entry**. |
| **Check save** | The request may have reached Simplicate. Choose **Check save** to look for a match. Check your timesheet before confirming a retry to avoid a duplicate. |

**Discard local entry** removes only the copy on this device. Finish your timer and resolve pending entries before switching workspace or employee.

## Settings and updates

- Set **Appearance** to **System default**, **Light** or **Dark**.
- **Start with computer (minimized)** opens the tracker in the tray or menu bar when you sign in.

The tracker checks GitHub Releases at startup and every hour while running. To check now, use **Check for updates** in the tray or menu bar. You can update during a timer or interruption. Reopen the tracker after installing to continue from the original start time.

- **Windows** — Choose **Install update** and confirm. The tracker verifies the download and closes when Setup opens.
- **macOS** — A manual check opens the matching DMG in your browser when an update is available. For a background notification, choose **Download DMG**. Quit the tracker, open the disk image, replace the app in **Applications** and reopen it.

### Local data

The tracker encrypts your credentials, settings, timers, pending entries, favourites and recent choices on this device. Windows protects the data with your Windows account. On macOS, Keychain holds the encryption key.

| Platform | Local state file |
| --- | --- |
| Windows | `%LOCALAPPDATA%\SimplicateTimeTracker\state.dat` |
| macOS | `~/Library/Application Support/SimplicateTimeTracker/state.dat` |

### Troubleshooting

- **Cannot connect?** Check the workspace, key expiry and user permissions. If you replace the API key or secret, select the employee again before saving.
- **Missing a project or hour type?** Click **Refresh**. Check your schedule, project or team membership, and whether the service accepts hours on the dates you’re booking.
- **Stop button disabled?** Finish selecting a project and hour type, or press **Esc** in the project search to restore your previous booking.

## Build from source

Windows and macOS share one C# codebase and the same Avalonia UI. Install the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) and Git. Quit any running copy before starting a development build. Development builds share your installed app’s settings and can write to the same Simplicate workspace.

```sh
git clone https://github.com/DjimSchaap/simplicate-tracker.git
cd simplicate-tracker
dotnet run
```

Run the following commands from the repository root on the target platform.

| Build | Command | Output |
| --- | --- | --- |
| Standalone Windows executable | `./Build.ps1` in PowerShell | `SimplicateTimeTracker.exe` |
| Windows installer | `./Build-Installer.ps1` in PowerShell with [NSIS 3](https://nsis.sourceforge.io/Download) installed | Setup EXE in `dist/` |
| Apple silicon disk image | `bash installer/Build-Mac.sh osx-arm64` | DMG in `dist/` |
| Intel disk image | `bash installer/Build-Mac.sh osx-x64` | DMG in `dist/` |

Install the Xcode Command Line Tools for Mac builds. Local builds use ad hoc signing by default.

The [release workflow](.github/workflows/windows-release.yml) packages all three downloads together when a version tag such as `v2.1.1` is pushed. It can also run manually for an existing tag. Match the tag to the [project version](SimplicateTimeTracker.csproj). A push to `main` alone does not publish a release.

## License

[MIT](LICENSE)
