# Whitelist Lock In

Whitelist Lock In is a Windows 10/11 focus utility for choosing desktop apps and websites to keep available during a timed focus session. It is local-first: configuration and session state are stored in SQLite on the PC.

## Use

The window works like a short checklist, one step per tab in the header: **Whitelist → Websites → Duration → Breaks → Summary**, with **Settings** to the left. The footer buttons move to the next or previous step.

1. **Whitelist** — choose **Add recently opened apps** or **Add exe file…** and tick the apps you need. Search, **Import…**/**Export…** a whitelist file, or save the selection as a named setup.
2. **Websites** — add and tick the sites to allow in browsers that have the extension. The guided setup for the extension lives here too.
3. **Duration** — a **Timer** (quick picks from 15 minutes to 8 hours, or 1–1440 custom minutes), **Until a time** (for example 17:30), or **Until restart**.
4. **Breaks** — **No breaks**, **Pomodoro** (block for N minutes, then an M minute break, repeating) or **Allowance** (every app is allowed for the first N minutes, then blocking starts). Every app and website is allowed during a break.
5. **Summary** — check what will be allowed and until when, then press **Start**.

While a session runs, the window shows a live countdown (or elapsed time for until-restart sessions), whether you're locked in or on a break, a progress bar, the whitelisted apps and how many apps have been blocked. Closing the window keeps the session running from the notification area, and Exit stays disabled until the session ends. Opening the app again brings the existing window forward.

**Settings** chooses whether non-whitelisted apps are **closed** or **minimized**, whether sessions can be ended early (**Prevent ending sessions early**, only changeable between sessions), which notifications to show (app blocked, break start/end, session end) and the theme (System, Light or Dark).

App discovery considers visible, titled desktop windows and excludes Windows components, background processes without a normal window, hardware utilities, and Whitelist Lock In itself. Duplicate paths are matched case-insensitively. Self-updating apps that install into versioned `app-x.y.z` folders (Discord, GitHub Desktop, Slack and similar) stay whitelisted after they update; saved paths that no longer exist are marked **not found on this PC**.

## Enforcement limits

Windows does not provide a safe per-user API for an ordinary desktop app to guarantee a locked application whitelist. This implementation is best-effort user-mode enforcement: it checks visible top-level processes every two seconds and closes (or minimizes, depending on Settings) recognized, non-protected apps outside the selected list. It does not prevent a process from starting between checks, does not enforce on hidden/background processes, and a user with control of the PC can stop the app. Windows system locations, known critical processes, and Whitelist Lock In itself are protected from termination. Browsers are handled like other desktop apps: include the browser in the whitelist if it should stay open and its website rules should apply. Do not treat this as a security boundary or parental-control tool.

The app stores an active session end time and allowed apps/sites in SQLite, resumes the session when the app next starts, and keeps running when its main window is closed. If the process is forcibly stopped, desktop enforcement is suspended until it is relaunched. Session expiry is still recorded from the saved end time. While the desktop is running, an ended session clears browser rules on the next extension sync (normally within 30 seconds). If the desktop is stopped unexpectedly, the extension retains its last rules until the original session expiry.

## Website extension

The included Manifest V3 extension uses Chrome's dynamic `declarativeNetRequest` rules. It applies rules to top-level HTTP/HTTPS page navigations, allows the selected domain (and subdomains when enabled), and redirects disallowed pages to the bundled focus page. The blocked page and popup follow the browser's system light/dark theme. It does not inspect browsing history or collect page contents. Dynamic rules survive browser restarts; when the desktop is unreachable, the last valid session keeps being enforced, including its break schedule, until the saved session end. [Chrome documents that dynamic DNR rules persist across browser sessions.](https://developer.chrome.com/docs/extensions/reference/api/declarativeNetRequest)

Browsers are not globally exempt from application filtering. If you want to browse during a session, whitelist your browser on the **Whitelist** step and connect the extension. The extension then limits browser navigation to the websites selected for that session. If the browser is not selected, app filtering may close it; if the extension is disconnected, website rules cannot be guaranteed.

Installed releases use a Chrome Native Messaging host to read the current session from the desktop database. The per-user installer registers the host for Chrome, Edge, Brave and Chromium under `HKCU`; it only accepts messages from the pinned extension ID. The desktop app reports connection activity through a local heartbeat file. Unpacked development builds also retain the loopback endpoint on `127.0.0.1:47837` as a fallback.

To install the extension, open **Websites** in the app (the installer's last page offers to open it there for you):

1. Under **Browser extension**, choose **Set up in Chrome** (or Edge, Brave, Vivaldi — whichever are installed). The app opens that browser's extensions page and the extension folder, and copies the folder path to the clipboard. It also registers the Native Messaging bridge if needed.
2. In the browser, turn on **Developer mode**, choose **Load unpacked**, press Ctrl+V in the folder box and choose **Select Folder**.
3. A welcome page opens and connects to the desktop app on its own. The badge in the app turns green once connected.

The toolbar icon shows minutes left (or **BRK** during a break). The popup shows a live countdown, break state and the allowed sites. Blocked pages name the site that was blocked, show time left and link to the sites you can still open. When a break starts, a blocked tab reloads the original page.

For a portable release build without the installer, run `WhitelistLockIn.exe --register-native-host` once, then reload the extension. Re-run that command after moving the application folder because the registered host path is absolute.

The folder is included beside the executable in the release. A store listing is not part of this repository, so the installer cannot silently install a consumer browser extension. Browser policy based force installation is an administrator-managed enterprise mechanism that requires a published/hosted extension and policy configuration; the supported user flow here is the explicit unpacked install. See [Chrome distribution options](https://developer.chrome.com/docs/extensions/how-to/distribute) and [Microsoft Edge extension management](https://learn.microsoft.com/en-us/deployedge/microsoft-edge-manage-extensions-ref-guide).

Website blocking covers top-level navigation in Chromium browsers where the extension is installed and enabled. It cannot block other browsers, non-HTTP(S) browser pages, or traffic from other desktop applications. Each saved setup contains one website allowlist alongside its app selection; separate website-only lists, blocklist mode, page-level exceptions, and schedules are not implemented.

## Architecture

- `FocusGuard.Core` — domain models and domain matching.
- `FocusGuard.Infrastructure` — SQLite persistence and Windows app discovery.
- `FocusGuard.Enforcement` — visible process enforcement and loopback browser session API.
- `FocusGuard.NativeHost` — Native Messaging protocol host for installed Chrome/Edge integration.
- `FocusGuard.UI` — WPF desktop interface, session countdown, and tray lifecycle.
- `FocusGuard.BrowserExtension` — Manifest V3 network rules and blocked page.
- `tests/FocusGuard.Tests` — domain and discovery checks, break schedules, until-restart sessions, versioned app folders, legacy database migration, duplicate app paths, saved profile edits, active-session recovery, and loopback API tests.
- `tests/extension-tests.mjs` — rule generation, blocked-page redirect, pomodoro and allowance breaks (online and offline), desktop disconnect, rule expiry, and session-clear tests for the extension worker.

The historical `%LOCALAPPDATA%\FocusGuard\focusguard.db` path is intentionally retained to preserve existing local data.

## Build, test, and run

Prerequisites: .NET 9 SDK (the repository targets .NET 9), Node.js 18 or newer for extension tests, Windows 10/11 x64 for the WPF app, and Inno Setup 6 to produce the installer.

```powershell
dotnet restore .\FocusGuard.sln
dotnet build .\FocusGuard.sln
dotnet test .\FocusGuard.sln
node --test .\tests\extension-tests.mjs
dotnet run --project .\src\FocusGuard.UI\FocusGuard.UI.csproj
```

To publish the self-contained executable and compile the installer:

```powershell
pwsh -ExecutionPolicy Bypass -File .\scripts\build-release.ps1
```

Outputs:

- `artifacts\publish\win-x64-v2.1.0\WhitelistLockIn.exe` — single-file, self-contained x64 executable.
- `artifacts\publish\win-x64-v2.1.0\BrowserExtension\` — unpacked browser extension.
- `artifacts\installer\WhitelistLockIn-Setup-2.1.0-x64.exe` — per-user installer.

The installer creates Start Menu and optional desktop shortcuts. Uninstall removes the installed application and shortcuts; it intentionally preserves `%LOCALAPPDATA%\FocusGuard\focusguard.db`. The release is unsigned; clean-machine SmartScreen behavior, installation, and uninstall should be verified before public distribution.
