# AppGroup fork — notification badges

Fork of [iandiv/AppGroup](https://github.com/iandiv/AppGroup) v1.6.0 (branch `notification-badges`).
Everything works exactly like upstream, plus:

- **Taskbar badge** on a pinned group when any app inside it (including nested groups) has
  notifications: a red count (1–9, then "9+") hanging off the top-right corner of the group icon,
  so the group's top-right app stays mostly visible.
- **Red dot** on the specific app inside the popup.
- **Settings › Others › Notification badges** toggle (on by default).

## How notifications are detected (read-only)

1. Windows' notification store (`%LOCALAPPDATA%\Microsoft\Windows\Notifications\wpndatabase.db`):
   toasts still in Action Center that arrived after you last focused/launched that app, plus app
   badge counts (Phone Link, Mail, etc.). Opened read-only through Windows' built-in `winsqlite3.dll`.
2. Window titles of the app's processes, including windows hidden in the tray —
   e.g. Slack's `… - 3 new items - Slack`, or `(3) Discord`.

A badge clears when the app has nothing unseen: you focus it, launch it from the group, or
it clears its own counter.

## How the badge is drawn

Windows 11 does not reliably repaint a pinned shortcut when its icon changes (v1.6.1 of this fork
tried rewriting the pinned `.lnk` icons and the taskbar kept showing stale images). Since v1.6.2 the
badge is a tiny click-through, always-on-top layered window placed over the group's taskbar button,
found by name through UI Automation (`"Work pinned"` → `Work.lnk`). Pinned shortcuts are never
modified; on first start v1.6.2 also points any pin left over from v1.6.1 back at its original icon.
Badges hide when the taskbar is auto-hidden or a full-screen app covers it, and follow buttons as
they move. Works on secondary-monitor taskbars too.

## Files changed

- `NotificationBadgeManager.cs` (new) — detection, counting, seen-tracking, diagnostics
- `TaskbarBadgeOverlay.cs` (new) — UI Automation lookup of taskbar buttons + layered badge windows
- `App.xaml.cs` — start the badge worker; remove badges on Exit
- `PopupWindow.xaml.cs` — per-item dot in all three item templates; live refresh; mark launched apps seen
- `SettingsHelper.cs`, `SettingsDialog.xaml(.cs)` — `ShowNotificationBadges` setting + toggle
- `Program.cs` — `--badge-diag` (writes `Badges\diag.txt`) and `--badge-overlay-test [sec]` (sample badges)
- `AppPaths.cs` — `UsePortableMode = false`, matching the installer build (data in `%LOCALAPPDATA%\AppGroup`)
- `AppGroup.csproj` — `Interop.UIAutomationClient` package

## Build / install

```powershell
dotnet publish AppGroup\AppGroup.csproj -c Release -r win-x64 --self-contained true -p:Platform=x64 -p:PublishProfile= -p:ReleaseVersion=1.6.2 -p:Version=1.6.2 -p:AssemblyVersion=1.6.2.0 -p:FileVersion=1.6.2.0 -o dist\AppGroup-badges-x64
.\install-fork.ps1          # backs up, swaps files in C:\Program Files\App Group (one UAC prompt)
.\rollback-to-upstream.ps1  # restores the original 1.6.0 from the newest backup that has it
```
