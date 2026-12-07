# Touch-friendly UI

The remote control overlay is the app's own UI (the WebView renders YouTube's
leanback TV UI, which is navigated with arrow keys). This file documents the
touch-friendly controls and gestures.

## Opening / closing the remote

| Action | Gesture |
| --- | --- |
| Open the remote | **Tap** the bottom "REMOTE" grabber, or **swipe up** on it. |
| Close the remote | **Tap** the dim backdrop, **tap** the ✕ (top-right), or **swipe down** on the grabber strip at the top of the panel. |
| Back (phone) | Hardware **Back** button: closes the remote first, then walks the WebView back, then exits to Start. |

The bottom grabber is a 48px strip (a real touch target, not the 24px sliver it
was before). The top grabber strip on the panel is a bottom-sheet handle: drag
it down and the panel follows your finger; release past ~80px to dismiss, or
shorter and it springs back to fully open — it never sits half-off.

## The remote panel

All targets are at or above the 48px touch minimum (was: a 34px close button,
56px D-pad cells, 48×96 function buttons):

| Control | Size | Notes |
| --- | --- | --- |
| D-pad cells (▲ ◀ ▶ ▼) | 80px slots, ~76px visible, 4px gaps | Bigger and spaced so each is a distinct hit. |
| Select / OK (center, red) | 80px | Single shot — never auto-repeats, so it won't double-activate. |
| BACK / PLAY / HOME | 64 × 128 each | Wider and taller than before. |
| Close (✕) | 48 × 48 | Was 34 × 34. |
| Grabber strips | 48px (bottom) / 36px (top) | Bottom opens; top is the swipe-down-to-dismiss handle. |

Every button gives press feedback: it scales to 90% while pressed
(`PointerPressed` → `PointerReleased`/`PointerCanceled`), so you see the tap
land. `PointerCanceled` is wired so the button doesn't stay "stuck down" if the
finger slides off.

## Press-and-hold key repeat

Hold any **directional** arrow (▲ ◀ ▶ ▼) and it auto-repeats: the first repeat
fires after 360ms, then streams every 110ms for smooth continuous scrolling
through YouTube TV's grids. **Select/OK**, **BACK**, **PLAY** and **HOME** are
single-shot — they fire once per press and never repeat.

The key is dispatched into the WebView as a real `KeyboardEvent` (keydown +
keyup, with matching `key`/`code`/`keyCode`), so YouTube TV's leanback key
handler fires exactly as if a physical remote/keyboard were used.

## Non-touch input still works

The buttons use `Pointer*` events, which cover **touch, mouse, and pen** in one
path, so a mouse or stylus works identically. The hardware Back button, the
hold-to-repeat timer, the spoofed-UA navigation, the ad-blocker injection, and
the live-tile feed are all unchanged.
