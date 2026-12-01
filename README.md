# Glimpse

**Rest the mouse on any link for a glimpse of the page.**

See where a link goes without opening a tab. Rest the mouse on a link in a browser, Discord, a chat or a
PDF: a small purple ring fills beside the cursor, and a moment later the page opens in a card next to the
link. **Scroll** to read it, move the mouse away and it's gone. Or hold **Ctrl+Alt+D** over a link for an
instant preview.

Free and open source (MIT) · Windows 10 and 11 · by [p4rkr](https://p4rkr.online)

## Get it

1. Download **Glimpse-…-win-x64.zip** from the [latest release](../../releases/latest) and unzip it.
2. Run **Glimpse.exe**. A note says Glimpse is running in the tray.

Nothing to install and no account. It's one file; put it wherever you like (for example
`Documents\Apps\Glimpse.exe`) before the first run. Glimpse **starts with Windows** from the first run
(tray → *Start with Windows* to turn that off).

> **"Windows protected your PC"?** New downloads that aren't code-signed yet get that screen. Click
> **More info → Run anyway**. Every line of the code is in this repository if you'd like to check first.

Glimpse shows pages with Microsoft Edge WebView2, which comes with Windows 11 and with Edge on Windows 10.
If it's missing, Glimpse says so and links to Microsoft's free download.

## Using it

- **Rest on a link** (1.5 seconds by default): the ring fills, then the preview opens. Move the mouse
  before the ring is full and nothing happens. The preview stays while the mouse is on the link, the card
  or between them; move away, press **Esc** or click outside it to close it.
- **Hold Ctrl+Alt+D** over a link: the preview opens straight away and closes when you let go. A quick
  tap keeps it up until **Esc**, a click outside it, or the key again.
- **Scroll** moves through the page (over the card, or anywhere while you hold the key).
- **Ctrl+Enter** or **Open ↗** on the card opens the page in your browser.

It won't pop up while you're typing, clicking or scrolling with the mouse parked on a link (move the mouse
a little and it's armed again), while a mouse button is held, or while an app is full screen.

## How it finds the link

UI Automation, the tree screen readers use: the link under the cursor gives its address (Chromium browsers,
Firefox, Electron apps like Discord, PDF readers, plain Windows link labels). If there's no link element,
Glimpse reads the line of text under the cursor and takes the `http(s)://` or `www.` address the cursor is on,
so a plain-text address in a chat or editor works too.

Chromium-based apps switch their accessibility tree on the first time anything asks for it, so the very
first preview in a freshly opened browser can take a moment longer.

## Privacy

- A page is only loaded when you preview its link: that's the only thing Glimpse sends online.
- Pages load in a separate **in-private** profile (`%LOCALAPPDATA%\Glimpse\WebView`): none of your browser's
  cookies or logins, so you see what a stranger would, and nothing is kept after Glimpse quits.
  Tray → **Clear cache** empties it now.
- Popups, new windows, downloads, permission prompts (camera, location…), page dialogs and links to other
  apps (`mailto:`, `zoommtg:`…) are all refused. Sound is muted and autoplay needs a click (tray → *Sound*
  to allow it).
- No history: the log (`%APPDATA%\Glimpse\glimpse.log`, capped at 500 KB) only ever says "a link".
- Clicks on the card never reach the page (only **Open** works), so it can't take the focus from what
  you're doing.

## Tray menu

How to use it · **On** · **Rest on a link** (Off, 1.5, 3 or 5 seconds) · **Key** (Ctrl+Alt+D, Ctrl+Alt+F,
Ctrl+Alt+E or Off) · **Size** (small, medium, large) · **Sound** · **Clear cache** · **Start with Windows**
· **Open the log** · **About** · **Quit**

## Uninstall

Tray → untick **Start with Windows** → **Quit Glimpse**. Delete `Glimpse.exe` and, if you like, the
`%APPDATA%\Glimpse` and `%LOCALAPPDATA%\Glimpse` folders.

## For tinkerers

- `%APPDATA%\Glimpse\settings.json`: `On`, `Key` (any combination like `Ctrl+Shift+F9`, or `Off`), `Hover`
  (seconds to rest on a link, `0` = off), `Size` (25–70, % of the screen's width) and `Sound`. Edit it,
  then run `Glimpse.exe --reload`.
- `Glimpse.exe --quit` and `--reload` talk to the running copy (only your own Windows user can).

## Building

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
cd src\Glimpse
dotnet build                  # quick debug build
dotnet publish -c Release     # one self-contained Glimpse.exe in bin\Release\net10.0-windows\win-x64\publish
```

C# / .NET 10 Windows Forms with the WebView2 package.

- `Program.cs`: resting on links, the key, the tray, the pipe, and the mouse while a preview is up.
- `LinkFinder.cs`: finds the link under the cursor (UI Automation).
- `Card.cs`: the preview card (WebView2) and its scrolling.
- `Ghost.cs`: the card's open and close motion, the ring and the hint.

Built with help from AI coding tools; designed, tested and released by p4rkr.

## License

[MIT](LICENSE) © 2026 p4rkr
