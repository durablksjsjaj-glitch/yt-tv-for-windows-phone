# Ad-blocker

YouTubeTVWP strips YouTube's ads with an injected page script, modeled on the
[uBlock Origin][uBO] YouTube filters and ported from the [TubeBox UWP][tubebox]
reference app (`TubeBox/Inject/adblock.js`). This file documents how it works,
how to keep it effective, and how to verify it.

[uBO]: https://github.com/gorhill/uBlock
[tubebox]: https://github.com/scottbez1/tubebox

## Files

| File | Role |
| --- | --- |
| `Inject/prelude.js` | Shared helpers (`post`, `log`, `wrapMethod`). The host bridge is `window.external.notify` -> `WebView.ScriptNotify` (WP8.1 WebView has no `chrome.webview`). |
| `Inject/adblock.js` | The ad-blocker itself: JSON-prune + JS URL block + 16x speed-through + bounded reload fallback. |
| `Inject/filters.json` | The filter list: `pruneKeys`, `pruneItems`, `blockUrls`. Update this when ads start getting through. |
| `FilterList.cs` | Resolves the filters to use each session and (optionally) auto-updates them from a remote URL. |
| `MainPage.xaml.cs` | `EnsureAdblockScriptAsync` joins prelude + adblock + the resolved filters into one IIFE and `eval`s it into the WebView on every `OnLoadCompleted`, before the UA/zoom/tile script. `OnScriptNotify` receives `app.adblock` / `app.log` telemetry. |
| `scripts/test_adblock.js` (repo root) | Offline test: builds the same IIFE, evals it in a mocked IE11 page, and asserts the prune + URL block + version logic. |

## How it works (three layers)

YouTube's ads ride inside `youtube.com`'s own JSON responses alongside the
video, so blocking ad servers alone is not enough. The ad-blocker runs in the
page, before the leanback TV player reads its data:

1. **JSON-prune (the core).** `adblock.js` wraps `JSON.parse` (and
   `Response.prototype.json` / `XMLHttpRequest.prototype.response` where the
   engine has them) so that ad fields (`adPlacements`, `adSlots`, `playerAds`)
   and sponsored list entries (`adSlotRenderer`,
   `promotedSparklesWebRenderer`, ...) are deleted from every response before
   the player parses it. What to remove comes from `filters.json` (`pruneKeys`
   delete by key, `pruneItems` drop any list entry whose object has that key).
   The wrapper is disguised as native code (`wrapMethod`) so anti-adblock
   checks can't see it.

2. **JS URL block.** WP8.1's WebView (IE11/Trident) has no host-side request
   interception (TubeBox does this in C# with WebView2, which we don't have), so
   `adblock.js` wraps `XMLHttpRequest.open`/`send` (and `fetch` where present)
   to refuse ad / tracking URLs (`doubleclick.net`, `googlesyndication.com`, the
   IMA SDK at `imasdk.googleapis.com`, `youtube.com/pagead`, `/api/stats/ads`,
   ...). `open` flags the URL; `send` aborts without touching the network, so
   the IMA ad SDK fails to load and no IMA ad is scheduled.

3. **Safety net.** If an ad still plays (the player gains the `ad-showing`
   class), it is muted and run at 16x until the real video starts. If YouTube
   then holds the real video back at 0:00 (its server-side response to
   ad-blockers on some videos), the script reloads the video element's source up
   to three times to try to land an ad-free session - the "reload the video so
   the ad doesn't appear" approach - but only when `src` is a real URL (never a
   MSE/blob src, where `load()` would break the player), and bounded so it can't
   loop. A notice explains the wait if it stays stuck.

The whole script is gated by `config.blockAds` and only runs on `youtube.com`
hosts, so it never touches other pages.

## Keeping it effective (updating filters)

YouTube rotates its ad fields over time, so the prune list will eventually go
stale. Two ways to update:

- **Manual (rebuild):** edit `Inject/filters.json` (bump `version`, add the new
  ad key to `pruneKeys` / `pruneItems`), rebuild. Keep it in step with uBlock
  Origin's `youtube.txt` annotations.
- **Auto-update (no rebuild):** host your own `filters.json` (same shape:
  `version`, `pruneKeys`, `pruneItems`, `blockUrls`) at an HTTPS URL and point
  the app at it. Set it by editing `FilterList.DefaultFilterUrl` (one rebuild) or
  `FilterList.SetConfiguredUrl("https://...")` at runtime (stored in
  `LocalSettings`, overrides the constant). On each launch `FilterList` fetches
  it in the background, caches it in `LocalFolder`, and adopts it only if its
  `version` is higher than the bundled copy. Any failure (offline, bad URL, bad
  JSON, older version) silently keeps the bundled filters. The remote copy
  applies on the next launch (TubeBox applies remote filters the same way).

## Verification

`scripts/test_adblock.js` builds the exact IIFE `MainPage.EnsureAdblockScriptAsync`
builds and evals it in a mocked IE11 page environment. It checks:

- `adPlacements`/`adSlots` pruned, `adSlotRenderer`/`compactPromotedVideoRenderer`
  list entries dropped, real `streamingData`/`videoRenderer` kept.
- Every `blockUrls` pattern blocks a matching URL; real YouTube/CDN URLs
  (`youtubei/v1/player`, `i.ytimg.com`, `manifest.googlevideo.com`) are **not**
  blocked.
- Remote-version comparison: higher `version` wins; missing = 0.

Run it from the repo root:

```
node scripts/test_adblock.js
```

All checks must pass. The combined script also passes `node --check` (syntax).

## Limitations (honest)

- **WP8.1 WebView = IE11/Trident.** No `fetch`/`Response` (those wraps no-op),
  no host-side request interception (URL blocking is done in JS instead), and
  scripts are injected on `OnLoadCompleted` (after the page loads), not before
  page scripts as WebView2's `AddScriptToEvaluateOnNewDocument` allows. So the
  very first inline-rendered response may already be parsed before the wrap is
  in place; the player's subsequent API calls (where the ads are) are caught,
  and anything that slips through is handled by the 16x / reload safety net.
- **Reload fallback is best-effort.** It reloads the `<video>` source a limited
  number of times for the held-back case. It cannot force YouTube's server to
  drop an ad, and it deliberately does nothing for MSE/blob sources (DASH),
  where reloading the element would break playback.
- **The prune list is not a full adblock engine.** It covers YouTube's known ad
  fields; novel ad surfaces need new entries in `filters.json`.
