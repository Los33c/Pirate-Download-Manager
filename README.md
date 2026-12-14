<p align="center">
  <img src="extension/icons/icon128.png" width="96" height="96" alt="Pirate Download Manager logo">
</p>

<h1 align="center">Pirate Download Manager</h1>

<p align="center">
  A small, fast download manager for Windows, with IDM's classic layout.<br>
  Version 1.0.5 · Windows 10 (1809) or later, 64-bit · .NET 11 (WinForms) · GPL-3.0
</p>

![Main window in the dark look, with three downloads running](docs/screenshots/main-dark.png)

It splits each file over up to 64 connections, resumes after a pause, a crash or a restart, takes downloads over from your browser, and uses about 19 MB of memory while downloading and about 3 MB in the tray ([measured](#memory-use)).

**Contents:** [Features](#features) · [Screenshots](#screenshots) · [Memory use](#memory-use) · [Install](#install) · [Browser extension](#browser-extension) · [Using it](#using-it) · [Settings](#settings) · [How it works](#how-it-works) · [Privacy and security](#privacy-and-security) · [Build from source](#build-from-source) · [Limitations](#limitations) · [License](#license)

## Features

**Downloading**
- 1 to 64 connections per file (8 by default), with the work shared out again while the download runs
- Pause and resume, also after closing the app or restarting Windows, when the server supports it
- Retries dropped connections, and replaces one that goes silent while the others still receive data
- Detects when a file changed on the server and starts over, so two versions are never mixed
- If a link expires, paste a fresh address into the download's Properties and resume

**Organising**
- Categories (Compressed, Documents, Music, Programs, Video) with their own folders
- A main queue that runs 1 to 20 downloads at the same time (4 by default)
- Speed limits for all downloads together or for a single one
- Search, sorting, descriptions, and moving or renaming finished files

**Fitting in**
- A browser extension that hands over downloads with the cookies and referrer they need
- Light and dark look, following Windows
- 51 languages, following Windows or chosen in Options, including right-to-left ones
- Proxy support: the Windows settings, none, or your own HTTP, HTTPS, SOCKS4, SOCKS4a or SOCKS5 proxy
- Runs in the tray, and can start with Windows

## Screenshots

These show version 1.0.5. The entries are sample data, and the running downloads come from a local test server.

| Light look | Japanese |
| --- | --- |
| ![Main window in the light look](docs/screenshots/main-light.png) | ![Main window in Japanese](docs/screenshots/main-japanese.png) |

**Download progress.** The strip shows where each connection started and how far it got.

![Progress window with eight connections](docs/screenshots/progress.png)

**New download.** The data already starts coming in while you choose the name and folder.

![Download File Info dialog](docs/screenshots/file-info.png)

**Finished**

![Download complete dialog](docs/screenshots/complete.png)

**Options**

| General | Connection |
| --- | --- |
| ![Options, General tab](docs/screenshots/options-general.png) | ![Options, Connection tab](docs/screenshots/options-connection.png) |

## Memory use

Measured on version 1.0.5 on 14 December 2026. **Memory** is the private working set, which is what Task Manager shows in its Memory column.

| State | Memory | Highest seen | Private bytes | CPU (one core = 100%) |
| --- | ---: | ---: | ---: | ---: |
| In the tray, just started | 2.5 MB | 3.8 MB | 15 MB | under 1% |
| In the tray, after a download | 2.3 MB | 2.9 MB | 19 MB | under 1% |
| Main window open, nothing running | 7 MB | 7 MB | 16 MB | under 1% |
| 1 download, 8 connections | 19 MB | 21 MB | 25 MB | 3% |
| 4 downloads, 8 connections each | 25 MB | 29 MB | 32 MB | 10% |
| 1 download, 64 connections | 28 MB | 38 MB | 35 MB | 11% |
| Main window open, after a download | 14 MB | 20 MB | 20 MB | under 1% |

<details>
<summary>How this was measured</summary>

- Self-contained release build on Windows 11 Pro (build 26300), Ryzen 9 7900X3D, 32 GB of memory.
- Each value is the median of three runs. "Highest seen" is the highest sample of all three, including the first 10 seconds of a download, when the connections open. Samples were taken about once a second.
- The downloads came from a local HTTP server limited to about 10 MB/s in total, with the main window and the progress windows open.
- Download rows are from about 35 seconds into the download. "After a download" rows follow one download with 8 connections.
- In the tray, Windows has moved most of the app's memory out of use. Private bytes shows what the app still has reserved.
- The total working set, which also counts system files shared with other programs, was 12 MB in the tray after starting, 44 MB with the window open, and 89 to 100 MB while downloading.
- HTTPS downloads were not measured. Their encryption adds some memory per connection. Faster downloads use more CPU.

</details>

### How it stays small

- **Small buffers.** Each connection has one buffer, 32 KB for HTTPS and 128 KB for HTTP, which it keeps for all its requests.
- **No joining step.** All connections write straight into one file, so finished parts are never held in memory or copied together.
- **Frequent, cheap collections.** On a CPU with a large cache, .NET lets tens of megabytes of garbage pile up before it cleans. [`MemoryKeeper`](src/PDM.Core/MemoryKeeper.cs) collects after about every 4 MB instead.
- **Memory goes back to Windows.** The app compacts its memory once the opening burst of a download is over, and again when nothing is running. In the tray it also releases its working set.

### Size on disk

| | Size |
| --- | ---: |
| Setup file | 38 MB |
| Installed, including the .NET runtime | 119 MB |

## Install

1. Run `PirateDownloadManager-<version>-Setup.exe`. To make one, see [Build from source](#build-from-source).
2. Choose whether to install for everyone or only for yourself. The second needs no administrator rights.
3. Set up the [browser extension](#browser-extension). The app offers this on its first start.

You don't need to install .NET: the runtime comes with the app. Running a newer setup file updates the app. It asks the running app to save its downloads and close first.

Uninstalling asks whether to delete the download list, settings and unfinished downloads too. Finished files are always kept.

## Browser extension

Chrome doesn't let programs add extensions by themselves, so this is done once by hand:

1. Open `chrome://extensions` and turn on **Developer mode**.
2. Click **Load unpacked** and choose the `extension` folder inside the installation folder. **Help > Browser integration** in the app shows the path and can copy it.

Chrome 116 or later is needed. The installer also registers the connector for Microsoft Edge.

From then on:
- Downloads whose file type is in your list go to the app. Everything else stays in the browser.
- **Download with Pirate Download Manager** in the right-click menu of a link, image, video or audio sends it whatever its type.
- The toolbar button shows whether the app is connected and turns capturing on or off.

The browser keeps hold of each download until the app has accepted it, so nothing is lost if the app is missing or says no. Incognito downloads and the results of submitted forms always stay in the browser.

If another download manager such as IDM also captures from Chrome, turn that off there, or it takes the downloads first.

## Using it

Click **Add URL** to start a download by hand; an address you just copied is filled in for you. Closing the main window keeps the app running in the tray. To quit, use **Tasks > Exit** or the tray menu.

| Shortcut | What it does |
| --- | --- |
| `Ctrl+N` | Add a download |
| `Ctrl+F` / `F3` | Find / find next |
| `Ctrl+A` | Select all |
| `Ctrl+M` | Move or rename a finished file |
| `Del` | Remove from the list |

| Command line | What it does |
| --- | --- |
| `PirateDM.exe <address>` | Adds a download, starting the app if needed |
| `PirateDM.exe --background` | Starts in the tray without a window |
| `PirateDM.exe --exit` | Saves everything and closes the running app |

## Settings

| Setting | Default |
| --- | --- |
| Connections per file | 8 (1, 2, 4, 8, 16, 24, 32, 48 or 64) |
| Downloads at the same time in the queue | 4 (1 to 20) |
| Speed limit | Off |
| Proxy | Windows settings |
| Download folder | Your Downloads folder, with a subfolder per category |
| Start while the file info dialog is open | On |
| Look | Follows Windows; **View > Dark Mode support** turns the dark look off |

| What | Where |
| --- | --- |
| Settings | `%APPDATA%\PirateDownloadManager\settings.json` |
| Download list | `%APPDATA%\PirateDownloadManager\downloads.json` |
| Unfinished downloads | `%LOCALAPPDATA%\PirateDownloadManager\Temp` |

A file that goes to another drive keeps its unfinished data in the destination folder instead, so finishing is an instant rename.

Set the environment variable `PDM_DATA_DIR` to run a separate instance with its own settings and list.

## How it works

**Segments.** The first connection starts alone to learn the file's size and whether the server supports ranges. The rest of the file is then cut into one range per connection. A connection that runs out of work takes over part of the range that would finish last, shared by speed, so one slow connection can't hold up the end.

**Writing.** All connections write into one sparse file. While downloading, the resume positions are saved about every 10 seconds, and only for data already flushed to disk.

**Connections.** Requests use HTTP/1.1 on purpose: over HTTP/2 all ranges would share one TCP connection and gain nothing. If the server refuses extra connections, the app backs off and leaves the work to the ones that run.

**Browser hand-over**

```text
Browser extension  ->  PirateDM.Host.exe  ->  PirateDM.exe
                native messaging        named pipe
```

The browser starts `PirateDM.Host.exe` for each message. It checks the capture rules, starts the app if it isn't running and passes the download on.

## Privacy and security

- The code sends no usage data. It contacts only the servers you download from and your proxy, if you use one.
- Cookies and logins are encrypted with Windows data protection for your user account, and deleted from the list once a download finishes.
- When a download is redirected, the browser's cookies and your login are not passed on to a different host.
- Only programs running as your own Windows user can send downloads to the app.
- File names from servers are cleaned, so they can't point to another folder.
- Finished files carry the same "from the internet" mark that browsers leave, so SmartScreen and Office still check them.

The extension asks for these permissions:

| Permission | Why |
| --- | --- |
| `downloads` | To take over a download, and cancel it in the browser |
| `cookies`, `webRequest`, access to all sites | To pass on the cookies, referrer and user agent a download needs |
| `nativeMessaging` | To talk to the app |
| `contextMenus` | For the right-click menu entry |
| `storage` | To remember whether capturing is on |

## Build from source

Needs the .NET 11 SDK and Inno Setup 6.

```powershell
./build.ps1
```

This runs the tests and writes `dist/PirateDownloadManager-<version>-Setup.exe`. Add `-SkipTests` to leave the tests out. The version comes from `Directory.Build.props`; keep `extension/manifest.json` in step.

To run only the tests:

```powershell
dotnet test tests/PDM.Tests
```

There are 111 test cases. They run against a local server that misbehaves on purpose: it drops connections, goes silent, refuses extra connections and changes files halfway. They also cover proxies, encryption of logins, and whether every translation is complete.

### Layout

| Folder | What |
| --- | --- |
| `src/PDM.Core` | Download engine, list and queue, settings, message format |
| `src/PDM.App` | Windows, tray icon (`PirateDM.exe`) |
| `src/PDM.NativeHost` | Connector the browser starts to reach the app (`PirateDM.Host.exe`) |
| `extension` | Browser extension (Manifest V3) |
| `installer` | Inno Setup script and connector manifest |
| `tests` | Engine, proxy and language tests |
| `tools` | Scripts that make the icons and language files. Not needed to build |
| `docs` | Screenshots for this page |

### Extension ID

The extension's ID is fixed by `key` in its manifest and must match `installer/com.piratedm.host.json`. The private key is not in this repository. If the extension is published in the Chrome Web Store under another ID, add that ID to `allowed_origins`.

### Languages

`src/PDM.Core/lang/<culture>.json` maps each English text in the code (`L.T("...")`, `L.F("...")`) to its translation. A new file there adds a language; `python tools/make_lang.py --keys` lists the texts it needs.

After changing any of them, run `python tools/make_lang.py`, which writes the extension's `_locales` and `installer/languages.iss`. A test fails when a translation lacks a text or a placeholder.

### Logo

`tools/ship.frag` is the 3D scene. `node tools/render_ship.mjs` renders it with Chrome, and `python tools/make_icons.py` (needs Pillow) makes the icons.

## Limitations

- Windows only, 64-bit.
- HTTP and HTTPS only: no FTP, torrents or streaming video.
- The extension isn't in the Chrome Web Store, so it has to be loaded by hand.
- Resuming and using several connections need a server that supports ranges. Without that, the app uses one connection and starts over after a pause.
- SOCKS4 proxies ignore the password.

## License

[GNU General Public License v3.0](LICENSE). Made by Los33.
