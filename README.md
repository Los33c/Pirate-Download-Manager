<p align="center">
  <img src="extension/icons/icon128.png" width="96" height="96" alt="Pirate Download Manager logo">
</p>

<h1 align="center">Pirate Download Manager</h1>

<p align="center">
  A small, fast download manager for Windows, with IDM's classic layout.<br>
  Version 1.0.14 · Windows 10 (1809) or later, 64-bit · .NET 11 (WinForms) · GPL-3.0
</p>

![Main window in the dark look, with three downloads running](docs/screenshots/main-dark.png)

It splits each file over up to 64 connections, resumes after a pause, a crash or a restart, takes downloads over from your browser, and uses about 19 MB of memory while downloading and about 3 MB in the tray ([measured](#memory-use)).

**Contents:** [Features](#features) · [Screenshots](#screenshots) · [Memory use](#memory-use) · [Install](#install) · [Browser extension](#browser-extension) · [Using it](#using-it) · [File hosts](#file-hosts) · [DDL sites](#ddl-sites) · [Settings](#settings) · [How it works](#how-it-works) · [Privacy and security](#privacy-and-security) · [Build from source](#build-from-source) · [Limitations](#limitations) · [License](#license)

## Features

**Downloading**
- 1 to 64 connections per file (8 by default), with the work shared out again while the download runs
- Pause and resume, also after closing the app or restarting Windows, when the server supports it
- Retries dropped connections, and replaces one that goes silent while the others still receive data
- Detects when a file changed on the server and starts over, so two versions are never mixed
- Many links at once: paste any text and every link in it goes to the queue
- If a link expires, paste a fresh address into the download's Properties and resume

**Organising**
- Categories (Compressed, Documents, Music, Programs, Video) with their own folders
- A main queue that runs 1 to 20 downloads at the same time (4 by default)
- Speed limits for all downloads together or for a single one
- Search, sorting, descriptions, and moving or renaming finished files

**File hosts**
- Turns a link to a file host's page into the file and starts it. Host files for six sites are included, and a wizard makes more
- Reads a page on a DDL site you listed, shows which file hosts its links go to, and queues the ones you choose
- Works out of sight, and only asks for you when a page has a CAPTCHA

**Fitting in**
- Downloads start without opening a window; the file info, progress and completion windows can be turned on
- A browser extension that hands over downloads with the cookies and referrer they need
- Light and dark look, following Windows
- 51 languages, following Windows or chosen in Options, including right-to-left ones
- Proxy support: the Windows settings, none, or your own HTTP, HTTPS, SOCKS4, SOCKS4a or SOCKS5 proxy
- Runs in the tray, and can start with Windows

## Screenshots

These show version 1.0.14. The entries are sample data, and the running downloads come from a local test server.

| Light look | Japanese |
| --- | --- |
| ![Main window in the light look](docs/screenshots/main-light.png) | ![Main window in Japanese](docs/screenshots/main-japanese.png) |

The next three windows are off by default. Turn them on in **Options > Downloads**.

**Download progress.** The strip shows where each connection started and how far it got.

![Progress window with eight connections](docs/screenshots/progress.png)

**New download.** The data already starts coming in while you choose the name and folder.

![Download File Info dialog](docs/screenshots/file-info.png)

**Finished.**

![Download complete dialog](docs/screenshots/complete.png)

**Choosing a file host.** Opens after you add a link to a page on one of your DDL sites.

![Window with three file hosts and the links to one of them](docs/screenshots/choose-host.png)

**Options**

| General | Connection |
| --- | --- |
| ![Options, General tab](docs/screenshots/options-general.png) | ![Options, Connection tab](docs/screenshots/options-connection.png) |

| File hosts | DDL sites |
| --- | --- |
| ![Options, File hosts tab](docs/screenshots/options-hosts.png) | ![Options, DDL sites tab](docs/screenshots/options-ddl.png) |

## Memory use

Measured on version 1.0.5 on 14 December 2026, and not again since. Pages that need a browser run in Microsoft Edge WebView2, which takes its own memory while it is open and is not included here. **Memory** is the private working set, which is what Task Manager shows in its Memory column.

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
| Setup file | 39 MB |
| Installed, including the .NET runtime | 122 MB |

## Install

1. Run `PirateDownloadManager-<version>-Setup.exe`. To make one, see [Build from source](#build-from-source).
2. Choose whether to install for everyone or only for yourself. The second needs no administrator rights.
3. Set up the [browser extension](#browser-extension). The app offers this on its first start.

You don't need to install .NET: the runtime comes with the app. File hosts that need JavaScript or a CAPTCHA use Microsoft Edge WebView2, which is part of Windows 11 and most Windows 10 computers. Running a newer setup file updates the app. It asks the running app to save its downloads and close first.

Uninstalling asks whether to delete the download list, settings and unfinished downloads too. Finished files are always kept.

## Browser extension

Chrome doesn't let programs add extensions by themselves, so this is done once by hand:

1. Open `chrome://extensions` and turn on **Developer mode**.
2. Click **Load unpacked** and choose the `extension` folder inside the installation folder. **Help > Browser integration** in the app shows the path and can copy it.

Chrome 116 or later is needed. The installer also registers the connector for Microsoft Edge.

From then on:
- Downloads whose file type is in your list go to the app. Everything else stays in the browser.
- **Download with Pirate Download Manager** in the right-click menu of a link, image, video or audio sends it whatever its type. On a link to a page of a DDL site, it looks for the file hosts there.
- The toolbar button shows whether the app is connected and turns capturing on or off.

The browser keeps hold of each download until the app has accepted it, so nothing is lost if the app is missing or says no. Incognito downloads and the results of submitted forms always stay in the browser.

If another download manager such as IDM also captures from Chrome, turn that off there, or it takes the downloads first.

## Using it

Click **Add URL** to start a download by hand; an address you just copied is filled in for you. **Add multiple links** takes pasted text, puts every link in it in the main queue and can start the queue right away. Closing the main window keeps the app running in the tray. To quit, use **Tasks > Exit** or the tray menu.

| Shortcut | What it does |
| --- | --- |
| `Ctrl+N` | Add a download |
| `Ctrl+Shift+N` | Add multiple links |
| `Ctrl+F` / `F3` | Find / find next |
| `Ctrl+A` | Select all |
| `Ctrl+M` | Move or rename a finished file |
| `Del` | Remove from the list |

| Command line | What it does |
| --- | --- |
| `PirateDM.exe <address>` | Adds a download, starting the app if needed |
| `PirateDM.exe --background` | Starts in the tray without a window |
| `PirateDM.exe --exit` | Saves everything and closes the running app |

## File hosts

With **Options > File hosts > Find the file behind links to these sites** on, every new link (Add URL, the browser extension, the command line) is checked against the host files in `%APPDATA%\PirateDownloadManager\hosts\*.json`. When one matches, it fetches the site's pages, finds the real download link and starts it at once, with the cookies and referrer the site handed out on the way. If it fails, the app says why and offers to download the address as it is. When a download found this way fails later, resuming looks the link up again, since such links usually expire.

Host files for bzzhr.to, datanodes.to, filekeeper.net, fuckingfast.co, gofile.io and itsfileditchfiles.st come with the app. They are in `src/PDM.Core/hosts`; a `.json` file added there ships with the next build. At startup the app copies each one to the folder above once. It never replaces a host file you already have for the site, and one you delete doesn't come back.

**New host file...** makes one without writing anything: paste a link to a file on the site, click through to the download in the window that opens, and save. **Write by hand...** there opens a commented starting point instead. Most host files are this short:

```json
{
  "name": "Example Files",
  "site": "example.com",
  "click": "Download"
}
```

`site` covers the site and everything below it, such as `www.example.com`. `click` is the text on the link or button as it appears on the page; part of it is enough, capitals don't matter, a file size in it may differ from link to link, and `#id` picks an element by its id. Forms are sent with their fields. For more than one page:

```json
{
  "name": "Example Files",
  "site": "example.com",
  "steps": [
    { "click": "Free download" },
    { "wait": 5, "click": "Download now" }
  ]
}
```

### Referrer

Some links only work when they are opened from a certain page. **New host file...** and **Test...** have a field for that page. The wizard saves it as `"linkReferrer"`, which is used for links that come without a referrer of their own; links from a DDL site or the browser extension bring theirs. When such a link redirects, the wizard fills in the site it ends on. (`"referrer"`, further down, is the one sent with the file itself.)

### CAPTCHA and JavaScript

The app first looks for the file without a browser. When a CAPTCHA or JavaScript is in the way, it loads the page in a browser that stays out of sight (Microsoft Edge WebView2, part of Windows 11 and most Windows 10 computers) and does the clicks from the host file there. As soon as the download starts, the app takes it over and adds it to the list, without opening a window. `"browser": true` goes straight to that browser. Pop-ups are blocked, except the site's own pages and links to files.

The app does not solve CAPTCHAs. When a page waits for one, or the clicks lead nowhere for two minutes (20 seconds if the host file has none), a notification says so. Click it, or the first item in the tray icon's menu, to open the page; after the CAPTCHA the app carries on by itself. Other links are not held up meanwhile. In the queue, links are looked up when their turn comes, and a page waiting for you keeps its place among the downloads that run at the same time. Closing the page gives up on that link. **Test...** always shows the window.

With Microsoft Defender SmartScreen switched on, Edge shows a red page instead of sites it considers unsafe, some file hosts among them. The app never goes past it by itself: it notifies you at once, and you either close the page or continue from it, after which the clicks carry on. With SmartScreen switched off there is no such page and nothing to do. The wizard leaves clicks on the red page out, so a host file made on one computer works the same on the other.

Logins in that window are kept in `%LOCALAPPDATA%\PirateDownloadManager\Browser`. It can't hand over files that a site only gives in answer to a form (POST); files a page builds itself are saved by the window instead.

### Switching off and testing

Each host can be switched off in the list, by clicking its box. Links added while a host was off or had no file yet use it once they are started again. **Test...** runs the host files against an address and shows what they find, without downloading. Files are read for every link, so an edit applies at once. A host file only fetches pages and matches text; nothing in it runs as code.

### Difficult sites

<details>
<summary>The full host file format</summary>

For difficult sites, steps can also fetch addresses and pick values out of pages. `"between": { "link": ["var url = '", "'"] }` takes the text between two others, and `extract` does the same with regular expressions:

```jsonc
{
  "name": "Example Files",
  "hosts": ["examplefiles.com", "*.examplefiles.com"],   // "site" or this; wildcards
  "match": "/file/(?<id>[A-Za-z0-9]+)",                  // optional regex on the whole address; named groups become variables
  "userAgent": null,                                      // optional; default: the browser's or the one in Options
  "steps": [
    {
      "url": "{url}",                                     // default {url}; relative addresses are fine
      "errors": { "File (was )?not found": "The file was removed." },  // regex => message to stop with
      "extract": {                                        // variable => regex: named group of that name, else group 1, else the match
        "token": "name=\"token\" value=\"([^\"]+)\"",
        "name?": "<h1>([^<]+)</h1>"                       // a trailing ? means it may be missing (then it is empty)
      }
    },
    {
      "url": "/api/link",
      "method": "POST",                                   // GET or POST; default POST when there is a form or body
      "wait": 5,                                          // seconds to wait first; "waitFor": "{countdown}" takes it from a variable
      "hiddenFields": true,                               // send the previous page's hidden inputs, like submitting its form
      "form": { "id": "{id}", "token": "{token}" },       // or "body": "{\"id\":\"{id}\"}" with "contentType"
      "headers": { "X-Requested-With": "XMLHttpRequest" },
      "location": "link",                                 // optional: don't follow a redirect, put its target in {link}
      "extract": { "link?": "\"url\":\"([^\"]+)\"" }
    }
  ],
  "download": "{link|unjson}",                            // the file's address; not needed when the last step is a click
  "fileName": "{name}",                                   // optional
  "linkReferrer": "https://example.org/",                 // optional; what to open the link itself with, when it came without a referrer
  "referrer": "{url}"                                     // optional; default: the last page fetched
}
```

- Variables: `{url}` the link, `{host}`, `{path}`, `{page}` the last page fetched, the named groups of `match`, and everything `extract` found (HTML entities such as `&amp;` are already decoded).
- Filters, which can be chained: `{x|url}` escapes for an address, `{x|unurl}`, `{x|unjson}` (`\/`, `\u0026`), `{x|base64}` decodes, `{x|html}`, `{x|trim}`.
- Regular expressions are .NET's, case-insensitive; write every `\` as `\\` in JSON. Comments and trailing commas are allowed.
- If a step gets the file itself instead of a page, that address is downloaded and the remaining steps are skipped.
- The first matching host file (in file name order) is used. Pages are fetched through the proxy from Options.

</details>

## DDL sites

List sites in **Options > DDL sites**. When a link to a page on one of them is added (Add URL, Add multiple links, the command line, or the extension's menu), the app reads the page in the background. No window opens until that is done; then a list shows which known file hosts its links go to. Choose one, untick links you don't want, and the rest are added to the queue. A file host is known when it has a host file that is switched on.

- Links are found in the page's HTML, in plain text on it, and inside other links (`/out?url=https%3A%2F%2F...`, also as base64).
- Links to other sites, and links on the site itself that look like redirects (`/out/123`, `/?go=abc`), are opened to see where they lead. Once several links to another site led nowhere else, the rest to that site are left alone.
- **Send the page as the referrer when opening its links** is on for new sites and can be changed for each. It applies to looking where links lead, to the file host's page, and to the browser window.
- When the site only lets browsers in, or the links need JavaScript, the page is read in a browser out of sight. Only a CAPTCHA that doesn't pass by itself needs you: a notification says so, and the page opens from there or from the tray icon's menu. **Open page...** in the list shows the page in a window, for links that only appear after a click.

## Settings

| Setting | Default |
| --- | --- |
| Connections per file | 8 (1, 2, 4, 8, 16, 24, 32, 48 or 64) |
| Downloads at the same time in the queue | 4 (1 to 20) |
| Speed limit | Off |
| Proxy | Windows settings |
| Download folder | Your Downloads folder, with a subfolder per category |
| File info, progress and completion windows | Off |
| Start while the file info dialog is open | On |
| Find the file behind links to file hosts | On |
| DDL sites | None |
| Look | Follows Windows; **View > Dark Mode support** turns the dark look off |

| What | Where |
| --- | --- |
| Settings | `%APPDATA%\PirateDownloadManager\settings.json` |
| Download list | `%APPDATA%\PirateDownloadManager\downloads.json` |
| Host files | `%APPDATA%\PirateDownloadManager\hosts` |
| Logins made in the browser window | `%LOCALAPPDATA%\PirateDownloadManager\Browser` |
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

- The code sends no usage data. It contacts only the servers you download from, the pages and links you add from file hosts and DDL sites, and your proxy, if you use one.
- Pages that need a browser load in Microsoft Edge WebView2. They run their own scripts there, as in any browser, and Edge's own settings such as SmartScreen apply.
- Host files can't run code. They only say which pages to fetch and which text to look for.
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

There are 167 test cases. They run against a local server that misbehaves on purpose: it drops connections, goes silent, refuses extra connections and changes files halfway. They also cover proxies, encryption of logins, host files, DDL pages, and whether every translation is complete.

### Layout

| Folder | What |
| --- | --- |
| `src/PDM.Core` | Download engine, list and queue, host files, DDL pages, settings, message format |
| `src/PDM.App` | Windows, tray icon, browser for file hosts (`PirateDM.exe`) |
| `src/PDM.NativeHost` | Connector the browser starts to reach the app (`PirateDM.Host.exe`) |
| `extension` | Browser extension (Manifest V3) |
| `installer` | Inno Setup script and connector manifest |
| `tests` | Engine, proxy, file host, DDL and language tests |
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
- CAPTCHAs are not solved for you. File hosts change their pages, so a host file can stop working until it is updated.
- SOCKS4 proxies ignore the password.

## License

[GNU General Public License v3.0](LICENSE). Made by Los33.
