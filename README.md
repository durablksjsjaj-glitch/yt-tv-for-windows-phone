# YouTube TV for Windows Phone

A Windows Phone 8.1 (WinRT XAML / C#) app that runs **youtube.com/tv** full screen on a
phone, with a slide-up remote, a script-level ad blocker and touch gestures for the TV
interface. Built for a Lumia 930 with Visual Studio 2015 Community.

> Not affiliated with Google or YouTube. "YouTube" is a trademark of Google LLC.

## Features

**Playback & loading**
- The TV (leanback) interface is served by spoofing a Samsung Tizen TV user-agent.
- Retry ladder (4 s → 10 s → 20 s → 40 s → 60 s) and a load watchdog, so a failed first
  connection does not end in a dead "connection failed" screen.
- Reconnects when the app comes back to the foreground.
- Reopens the last page you were on when the app is relaunched.
- Keeps the screen on while a page is loaded (can be turned off).
- Playback speed 0.5× / 1× / 1.25× / 1.5× / 2×.

**Ad blocking**
- `Inject/adblock.js` + `filters.json`, with a blocked-ad counter.
- The "ad blocked" notice hides itself after a few seconds.
- Can be switched off in Settings.

**Touch & remote**
- Swipe anywhere on the TV interface to move the selection (swipe = arrow key in that
  direction).
- Tap a tile to open it, tap the video to play / pause.
- Slide-up remote sheet: D-pad, OK, back, play/pause, home. In landscape it shrinks to a
  compact strip so it does not cover what you are navigating to.
- "Go to" shortcuts: Home, Search, Trending, Subscriptions, History, Sign in, Activate,
  Reload, plus a box for typing text into the TV interface or opening a YouTube URL.

**Windows Phone look**
- Metro-style pivot sheet (accent colour, system font, all-caps headers).
- Tile icons that let your Start background show through.
- Status bar hidden; landscape-locked like the TV interface.

## Using it

| Gesture / button | What it does |
|------------------|--------------|
| Swipe on the page | Move the selection up / down / left / right |
| Tap a tile | Open it |
| Tap the video | Play / pause |
| Handle at the bottom edge | Open the remote sheet |
| Drag the sheet's top strip down | Close the remote sheet |
| Phone Back button | Sends Back to the TV interface; closes the sheet if it is open |

## Building

Requires **Visual Studio 2015** (Community is fine) with the **Windows Phone 8.1 tools**.
VS 2017 and later cannot build WP8.1 projects.

Command line (Git Bash — note the doubled slashes):

```sh
"/c/Program Files (x86)/MSBuild/14.0/Bin/MSBuild.exe" YouTubeTVWP.csproj \
  //p:Configuration=Release //p:Platform=ARM //t:Rebuild \
  //p:GenerateAppxPackage=true //v:m //nologo
```

The package lands in `AppPackages\YouTubeTVWP_<version>_ARM_Test\`.

## Installing on a phone

The phone must be **developer unlocked** (Windows Phone Developer Registration tool).
Then deploy from Visual Studio with **ARM** + **Device**, or install the built package
with the Windows Phone Application Deployment tool (`...\bin\WinPhoneAppDeploy.exe`).

## Project layout

```
MainPage.xaml(.cs)     WebView host, remote sheet, settings, retry logic
Inject/prelude.js      helpers shared by the injected scripts
Inject/adblock.js      ad blocker
Inject/filters.json    ad-block filter data
Inject/page.js         touch gestures, key injection, TV scaling, video control
FilterList.cs          filter loading
Assets/                tiles, store logo, splash
TOUCH.md, ADBLOCK.md   notes on those parts
```

## Known limitations

- Sub-resource requests (video segments, images) carry the phone's normal user-agent;
  only the first page request is spoofed. That is a WP8.1 WebView limitation.
- Google sign-in inside the embedded browser may be refused by Google; **Activate**
  (the code shown on the TV screen, entered on a phone or PC) is the fallback.
- Tested on a Lumia 930 only.

## License

[MIT](LICENSE)
