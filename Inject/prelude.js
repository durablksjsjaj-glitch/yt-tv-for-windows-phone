/* prelude.js: shared helpers for the injected page scripts.
 *
 * MainPage.xaml.cs reads this file plus adblock.js from the Inject/ folder,
 * joins them into one IIFE, and runs them on every YouTube page via
 * WebView.InvokeScriptAsync("eval", ...) right after the page loads:
 *
 *   (function (config) {  prelude.js ; adblock.js  })({ blockAds:true, filters:{...} });
 *
 * Windows Phone 8.1's WebView is IE11/Trident and has no WebView2
 * chrome.webview bridge. The host bridge here is window.external.notify(str)
 * -> WebView.ScriptNotify, which the app also uses for the live-tile
 * video detector. post() serializes the message and hands it to
 * window.external.notify; OnScriptNotify receives {type:'app.adblock',...}
 * and {type:'app.log',...} alongside {type:'video',...}.
 */
var isTop = window.top === window;
var hasOwn = Object.prototype.hasOwnProperty;

/* Truthy when the host bridge is present (https YouTube pages on WP8.1). */
var webview = !!(window.external && typeof window.external.notify === 'function');

function post(type, payload) {
    if (!webview || !isTop) return;
    var msg = { type: type };
    if (payload) for (var k in payload) if (hasOwn.call(payload, k)) msg[k] = payload[k];
    try { window.external.notify(JSON.stringify(msg)); } catch (e) {}
}

function log(message) {
    post('app.log', { message: String(message) });
}

/* Replaces obj[name] with a wrapper that still reads as native code, so the
   page cannot tell the method is wrapped (avoids anti-adblock detection). */
function wrapMethod(obj, name, make) {
    var original = obj[name];
    if (typeof original !== 'function') return;
    var wrapper = make(original);
    var text = 'function ' + name + '() { [native code] }';
    try {
        Object.defineProperty(wrapper, 'toString', { value: function () { return text; }, configurable: true });
        Object.defineProperty(wrapper, 'name', { value: name, configurable: true });
    } catch (e) {}
    try {
        Object.defineProperty(obj, name, { value: wrapper, writable: true, configurable: true, enumerable: false });
    } catch (e) {
        obj[name] = wrapper;
    }
}

/* IE11-safe element visibility helper. Element.remove() does not exist in
   IE11/Trident, and the old code called it from the ad-blocker's notice,
   which threw and left the notice stuck on screen forever. */
function showEl(el) { if (el) el.style.display = 'block'; }
function hideEl(el) { if (el) el.style.display = 'none'; }
