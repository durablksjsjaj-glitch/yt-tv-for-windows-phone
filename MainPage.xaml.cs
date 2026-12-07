using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Data.Json;
using Windows.Data.Xml.Dom;
using Windows.Graphics.Display;
using Windows.Phone.UI.Input;
using Windows.Storage;
using Windows.System;
using Windows.System.Display;
using Windows.UI.Core;
using Windows.UI.Notifications;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using Windows.Web.Http;

namespace YouTubeTVWP
{
    // ===================================================================
    //  YouTube TV for Windows Phone 8.1  (C# / WinRT XAML)
    //  -----------------------------------------------------------------
    //  Hosts https://www.youtube.com/tv inside the built-in IE11 Trident
    //  WebView and makes Trident present itself as a 2015-era Samsung
    //  Tizen Smart TV so YouTube serves the "leanback" TV UI instead of
    //  redirecting to the desktop/mobile site.
    //
    //  UA spoofing on WP8.1 (which has no WebView.Settings.UserAgent):
    //    1. Every navigation uses NavigateWithHttpRequestMessage() with a
    //       spoofed User-Agent HTTP header  -> server-side gate.
    //    2. After each successful load, navigator.* is overridden via the
    //       injected page script (Inject/page.js)  -> client-side gate.
    //    Sign-in pages (accounts.google.com, youtube.com/activate) get a
    //    plain Windows Phone UA instead: Google's account pages check the
    //    browser and the TV UA steers them to flows Trident can't run.
    //
    //  Stability:
    //    - A 45s load watchdog and a bounded auto-retry ladder (4s, 10s,
    //      20s, 40s, 60s) recover from failed/slow loads, including the
    //      "connection failed on relaunch" case: regaining app visibility
    //      after a failure retries immediately.
    //
    //  On-screen remote (Metro pivot bottom sheet):
    //    Swipe up the bottom grabber (48px touch target) to reveal a pivot
    //    with three pages — REMOTE (D-pad + BACK/PLAY/HOME), GO TO
    //    (shortcut tiles + a text row that types into the page) and
    //    SETTINGS (ad blocker on/off, keep-screen-on, content size,
    //    ads-blocked counter). Swipe the sheet's top strip down to dismiss
    //    (it follows the finger, springs back if the drag is short).
    //
    //  Page touch gestures (Inject/page.js):
    //    Swipe = the D-pad arrow in the same direction, tap a card =
    //    focus + Enter (= the OK button), tap the video = play/pause.
    //
    //  Ad blocker: JSON-prune + JS URL block + 16x speed-through +
    //  stall-aware reload fallback (Inject/adblock.js), with the filter
    //  list auto-updater (FilterList.cs, inert until a URL is configured).
    //
    //  Live tile: the page script bubbles the current video id/title
    //  through window.external.notify -> ScriptNotify; the manifest
    //  whitelists youtube.com in ApplicationContentUriRules (required on
    //  8.1-style apps for ScriptNotify to fire at all).
    //
    //  External (non-YouTube) links are cancelled in NavigationStarting
    //  and handed to Windows.System.Launcher.
    // ===================================================================
    public sealed partial class MainPage : Page
    {
        // ---- Spoofed User-Agent: Samsung Tizen Smart TV, ~2015-2016 ------
        private const string SpoofedUA =
            "Mozilla/5.0 (Linux; Tizen 2.3.2) AppleWebKit/537.36 (KHTML, like Gecko) " +
            "SamsungBrowser/1.0 TVS/2.0.0 Safari/537.36";
        private const string SpoofedPlatform = "Linux armv7l";
        private const string StartUrl = "https://www.youtube.com/tv";

        // Plain Windows Phone UA for sign-in / activation pages: Google
        // serves Trident-compatible flows when it sees a phone browser.
        private const string SignInUA =
            "Mozilla/5.0 (Windows Phone 8.1; ARM; Trident/7.0; Touch; rv:11.0; " +
            "IEMobile/11.0; NOKIA; Lumia 930) like Gecko";

        // Hosts that may load inside the app. Anything else is treated as
        // an external link and opened by the OS browser.
        private static readonly string[] YtDomains =
        {
            "youtube.com",
            "youtu.be",
            "googlevideo.com",
            "youtubei.googleapis.com",
            "ytimg.com",
            "ggpht.com",
            "googleusercontent.com",
            "googleapis.com",
            "gstatic.com",
            "google.com"
        };

        // ---- D-pad press-and-hold repeat state ---------------------------
        private DispatcherTimer _repeatTimer;
        private string _repeatKey;
        private bool _repeatArmed;

        // ---- Adblocker: combined page script, cached per settings value --
        private static string _adblockScript;
        private static bool _adblockScriptForBlockAds;
        private static string _pageScriptRaw;   // Inject/page.js, placeholders in place

        // ---- Settings -----------------------------------------------------
        private const string KeyBlockAds = "blockAds";
        private const string KeyKeepScreenOn = "keepScreenOn";
        private const string KeyAdblockCount = "adblockCount";
        private const string KeyTvBoost = "tvBoost";
        private const string KeyPlaybackRate = "playbackRate";
        private const string KeyLastUrl = "lastUrl";
        private bool _blockAds = true;
        private bool _keepScreenOn = true;
        private int _adblockCount;
        private double _tvBoost = 1.15; // content size (S 1.0 / M 1.15 / L 1.3)
        private double _playbackRate = 1.0; // video speed (0.5 .. 2)
        private bool _suppressUiEvents;

        // ---- Stability: load watchdog + bounded auto-retry ----------------
        private readonly int[] _retryDelaysSec = { 4, 10, 20, 40, 60 };
        private DispatcherTimer _watchdogTimer;
        private DispatcherTimer _retryTimer;
        private int _retryAttempts;
        private bool _loadCompletedOk;
        private string _lastError = "";
        private bool _navInFlight;

        // ---- Keep screen on while visible ---------------------------------
        private readonly DisplayRequest _displayRequest = new DisplayRequest();
        private bool _displayOn;

        public MainPage()
        {
            InitializeComponent();

            browser.NavigationStarting += OnNavigationStarting;
            browser.LoadCompleted += OnLoadCompleted;
            browser.NavigationFailed += OnNavigationFailed;
            browser.UnviewableContentIdentified += OnUnviewableContent;
            // Live tile + adblock telemetry: youtube.com/tv bubbles JSON
            // messages up via window.external.notify -> OnScriptNotify.
            browser.ScriptNotify += OnScriptNotify;

            HardwareButtons.BackPressed += OnBackPressed;

            // Let the user rotate the phone to landscape for a proper
            // TV-style 16:9 view of the leanback UI (the WebView reflows
            // automatically). Portrait is still supported.
            DisplayInformation.AutoRotationPreferences =
                DisplayOrientations.Portrait | DisplayOrientations.Landscape |
                DisplayOrientations.LandscapeFlipped;

            EnsureRepeatTimer();
            EnsureStabilityTimers();

            // Retry immediately when the app becomes visible again (covers
            // "relaunch after connection failed"), and manage the
            // keep-screen-on request around visibility.
            Window.Current.VisibilityChanged += OnWindowVisibilityChanged;

            LoadSettings();
            ApplyKeepScreenOn();

            // Resume where the user left off: navigate to the last YouTube
            // page (a video, a browse page, search results — whatever was on
            // screen). HOME in GO TO always returns to the TV home.
            string start = LoadString(KeyLastUrl, StartUrl);
            if (!IsYouTubeRelated(start) || !start.ToLowerInvariant().Contains("youtube.com"))
                start = StartUrl;

            // Restore the recently-played list and refresh the pinned tile so
            // it shows the last few videos even on a cold launch.
            LoadRecent();
            UpdateTileFromRecent();

            NavigateWithSpoofedUA(start);
        }

        private string LoadString(string key, string fallback)
        {
            try
            {
                var v = ApplicationData.Current.LocalSettings.Values[key] as string;
                if (!string.IsNullOrEmpty(v)) return v;
            }
            catch { }
            return fallback;
        }

        // --- settings ------------------------------------------------------

        private void LoadSettings()
        {
            try
            {
                var s = ApplicationData.Current.LocalSettings.Values;
                object v;
                if (s.TryGetValue(KeyBlockAds, out v)) _blockAds = (v is bool && (bool)v);
                if (s.TryGetValue(KeyKeepScreenOn, out v)) _keepScreenOn = (v is bool && (bool)v);
                if (s.TryGetValue(KeyAdblockCount, out v)) _adblockCount = v is int ? (int)v : 0;
                if (s.TryGetValue(KeyTvBoost, out v)) _tvBoost = v is double ? (double)v : 1.15;
                if (s.TryGetValue(KeyPlaybackRate, out v)) _playbackRate = v is double ? (double)v : 1.0;
            }
            catch { }
            if (_tvBoost < 1.0 || _tvBoost > 1.6) _tvBoost = 1.15;
            if (_playbackRate < 0.25 || _playbackRate > 4.0) _playbackRate = 1.0;
            _suppressUiEvents = true;
            try
            {
                BlockAdsToggle.IsChecked = _blockAds;
                KeepScreenOnToggle.IsChecked = _keepScreenOn;
                UpdateAdsCountText();
                UpdateBoostButtons();
                UpdateSpeedButtons();
            }
            finally
            {
                _suppressUiEvents = false;
            }
        }

        private void SaveBool(string key, bool value)
        {
            try { ApplicationData.Current.LocalSettings.Values[key] = value; } catch { }
        }

        private void SaveDouble(string key, double value)
        {
            try { ApplicationData.Current.LocalSettings.Values[key] = value; } catch { }
        }

        private void SaveCount()
        {
            try { ApplicationData.Current.LocalSettings.Values[KeyAdblockCount] = _adblockCount; } catch { }
        }

        private void UpdateAdsCountText()
        {
            AdsCountText.Text = "Ads blocked so far: " + _adblockCount;
        }

        private void BlockAdsToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_suppressUiEvents) return;
            _blockAds = BlockAdsToggle.IsChecked == true;
            SaveBool(KeyBlockAds, _blockAds);
            // Invalidate the cached script; the page reloads with the new
            // config (a plain Reload() would not re-send our spoofed UA).
            _adblockScript = null;
            NavigateWithSpoofedUA(CurrentUrlOrStart());
            CloseRemote();
        }

        private void KeepScreenOnToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_suppressUiEvents) return;
            _keepScreenOn = KeepScreenOnToggle.IsChecked == true;
            SaveBool(KeyKeepScreenOn, _keepScreenOn);
            ApplyKeepScreenOn();
        }

        private void ApplyKeepScreenOn()
        {
            bool visible = true;
            try { visible = Window.Current.Visible; } catch { }
            bool want = visible && _keepScreenOn;
            try
            {
                if (want && !_displayOn) { _displayRequest.RequestActive(); _displayOn = true; }
                else if (!want && _displayOn) { _displayRequest.RequestRelease(); _displayOn = false; }
            }
            catch { }
        }

        // --- content size (bigger = easier touch targets on the page) ------

        private void UpdateBoostButtons()
        {
            BoostS.Opacity = Math.Abs(_tvBoost - 1.0) < 0.01 ? 1.0 : 0.45;
            BoostM.Opacity = Math.Abs(_tvBoost - 1.15) < 0.01 ? 1.0 : 0.45;
            BoostL.Opacity = Math.Abs(_tvBoost - 1.3) < 0.01 ? 1.0 : 0.45;
        }

        private void Boost_Tapped(object sender, TappedRoutedEventArgs e)
        {
            double boost;
            if (!double.TryParse((string)((FrameworkElement)sender).Tag,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out boost)) return;
            _tvBoost = boost;
            SaveDouble(KeyTvBoost, boost);
            UpdateBoostButtons();
            // Apply live: update the boost and refit the page immediately.
            FireAndForget("try{window.__tvBoost=" + boost.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture) +
                ";if(window.__fitTv)window.__fitTv();}catch(e){}");
            e.Handled = true;
        }

        private async void FireAndForget(string js)
        {
            if (browser == null) return;
            try { await browser.InvokeScriptAsync("eval", new[] { js }); }
            catch { /* page not ready */ }
        }

        // --- playback speed (0.5x .. 2x, persisted, applied to each video) --

        private void UpdateSpeedButtons()
        {
            Speed05.Opacity = Math.Abs(_playbackRate - 0.5) < 0.01 ? 1.0 : 0.45;
            Speed10.Opacity = Math.Abs(_playbackRate - 1.0) < 0.01 ? 1.0 : 0.45;
            Speed125.Opacity = Math.Abs(_playbackRate - 1.25) < 0.01 ? 1.0 : 0.45;
            Speed15.Opacity = Math.Abs(_playbackRate - 1.5) < 0.01 ? 1.0 : 0.45;
            Speed20.Opacity = Math.Abs(_playbackRate - 2.0) < 0.01 ? 1.0 : 0.45;
        }

        private void Speed_Tapped(object sender, TappedRoutedEventArgs e)
        {
            double rate;
            if (!double.TryParse((string)((FrameworkElement)sender).Tag,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out rate)) return;
            _playbackRate = rate;
            SaveDouble(KeyPlaybackRate, rate);
            UpdateSpeedButtons();
            ApplyPlaybackRate();
            e.Handled = true;
        }

        // Apply the chosen rate to the on-screen video right away.
        private void ApplyPlaybackRate()
        {
            FireAndForget(
                "try{var v=document.querySelector('video');" +
                "if(v){" +
                  "var __appRate=" + _playbackRate.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture) + ";" +
                  // Don't fight the ad speed-through: it owns playbackRate
                  // while the player is showing an ad (it sets 16).
                  "if(v.playbackRate!==16)v.playbackRate=__appRate;" +
                  "if(!v.__appRateHooked){" +
                    "v.__appRateHooked=true;" +
                    "v.addEventListener('playing',function(){try{if(v.playbackRate!==16)v.playbackRate=__appRate;}catch(e){}},false);" +
                  "}" +
                "}else{" +
                  // No video yet: hook every future one the same way.
                  "if(!window.__appRateWatch){" +
                    "window.__appRateWatch=" + _playbackRate.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture) + ";" +
                    "document.addEventListener('playing',function(e){try{var v=e.target;if(v&&v.tagName==='video'&&v.playbackRate!==16)v.playbackRate=window.__appRateWatch;}catch(x){}},true);" +
                  "}" +
                  "window.__appRateWatch=" + _playbackRate.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture) + ";" +
                "}" +
                "}catch(e){}");
        }

        // --- "open this page in the real browser" escape hatch --------------

        private async void OpenInBrowser_Tapped(object sender, TappedRoutedEventArgs e)
        {
            try
            {
                await Launcher.LaunchUriAsync(new System.Uri(CurrentUrlOrStart()));
            }
            catch { }
            CloseRemote();
            e.Handled = true;
        }

        // --- helpers -------------------------------------------------------

        private static bool IsYouTubeRelated(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;
            string host;
            try
            {
                host = new System.Uri(url).Host.ToLowerInvariant();
            }
            catch
            {
                return false;
            }
            if (string.IsNullOrEmpty(host)) return false;
            foreach (var d in YtDomains)
            {
                if (host == d || host == "www." + d || host.EndsWith("." + d))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsSignInUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;
            string lower = url.ToLowerInvariant();
            return lower.Contains("accounts.google.com") ||
                   lower.Contains("accounts.youtube.com") ||
                   lower.Contains("youtube.com/activate") ||
                   lower.Contains("myaccount.google.com");
        }

        private string CurrentUrlOrStart()
        {
            try
            {
                if (browser.Source != null && !string.IsNullOrEmpty(browser.Source.AbsoluteUri))
                    return browser.Source.AbsoluteUri;
            }
            catch { }
            return StartUrl;
        }

        private static async void LaunchExternal(string url)
        {
            try
            {
                await Launcher.LaunchUriAsync(new System.Uri(url));
            }
            catch
            {
                // Bad URI — silently drop.
            }
        }

        // Navigate the webview to a URI carrying the right User-Agent:
        // the TV UA for YouTube pages, a phone UA for sign-in pages.
        private void NavigateWithSpoofedUA(string uri)
        {
            _navInFlight = true;
            _loadCompletedOk = false;
            _retryTimer.Stop();
            _watchdogTimer.Stop();
            _watchdogTimer.Start(); // 45s load watchdog
            var request = new HttpRequestMessage(HttpMethod.Get, new System.Uri(uri));
            request.Headers.TryAppendWithoutValidation("User-Agent", IsSignInUrl(uri) ? SignInUA : SpoofedUA);
            browser.NavigateWithHttpRequestMessage(request);
        }

        // Build (once, per setting) the adblocker page script: join
        // Inject/prelude.js and Inject/adblock.js into one IIFE parameterised
        // by config (blockAds + the prune/URL filters, resolved by FilterList
        // — bundled copy, or a newer cached remote copy if one was configured).
        // Returns "" if the files are missing, so a packaging error disables
        // ad blocking cleanly instead of breaking the page load.
        private static async Task<string> EnsureAdblockScriptAsync(bool blockAds)
        {
            if (_adblockScript != null && _adblockScriptForBlockAds == blockAds) return _adblockScript;
            try
            {
                StorageFolder install = Package.Current.InstalledLocation;
                string prelude = await FileIO.ReadTextAsync(await install.GetFileAsync(@"Inject\prelude.js"));
                string adblock = await FileIO.ReadTextAsync(await install.GetFileAsync(@"Inject\adblock.js"));

                // Resolve the filters (bundled, or a newer cached remote copy
                // via FilterList — see FilterList.cs / ADBLOCK.md).
                await FilterList.LoadAsync();
                JsonObject filters = FilterList.Current;
                if (filters == null)
                {
                    string filtersText = await FileIO.ReadTextAsync(await install.GetFileAsync(@"Inject\filters.json"));
                    filters = JsonObject.Parse(filtersText).GetObject();
                }

                var config = new JsonObject();
                config["blockAds"] = JsonValue.CreateBooleanValue(blockAds);
                var f = new JsonObject();
                if (filters.ContainsKey("pruneKeys")) f["pruneKeys"] = filters["pruneKeys"];
                if (filters.ContainsKey("pruneItems")) f["pruneItems"] = filters["pruneItems"];
                if (filters.ContainsKey("blockUrls")) f["blockUrls"] = filters["blockUrls"];
                config["filters"] = f;

                _adblockScript =
                    "(function(config){'use strict';" +
                    "if(!/(^|\\.)youtube\\.com$/.test(location.hostname))return;" +
                    prelude + "\n" + adblock + "\n" +
                    "})(" + config.Stringify() + ");";
                _adblockScriptForBlockAds = blockAds;
            }
            catch
            {
                _adblockScript = "";
                _adblockScriptForBlockAds = blockAds;
            }
            return _adblockScript;
        }

        // The core page script lives in Inject\page.js (UA override, fit,
        // live-tile scan, __pressKey, touch gestures) — kept as a packaged
        // file so it can be syntax-checked and behavior-tested directly.
        // C# only substitutes the three values marked with __PLACEHOLDER__.
        private async Task<string> EnsurePageScriptAsync()
        {
            if (_pageScriptRaw == null)
            {
                try
                {
                    StorageFolder install = Package.Current.InstalledLocation;
                    _pageScriptRaw = await FileIO.ReadTextAsync(await install.GetFileAsync(@"Inject\page.js"));
                }
                catch
                {
                    // Packaging error — disable cleanly instead of breaking the page.
                    _pageScriptRaw = "";
                }
            }
            return _pageScriptRaw
                .Replace("__UA__", SpoofedUA)
                .Replace("__PLATFORM__", SpoofedPlatform)
                .Replace("__BOOST__", _tvBoost.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture));
        }

        // --- stability: watchdog, retry ladder, resume recovery -----------

        private void EnsureStabilityTimers()
        {
            if (_watchdogTimer == null)
            {
                _watchdogTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
                _watchdogTimer.Tick += OnWatchdogTick;
            }
            if (_retryTimer == null)
            {
                _retryTimer = new DispatcherTimer();
                _retryTimer.Tick += OnRetryTick;
            }
        }

        private void OnWatchdogTick(object sender, object e)
        {
            _watchdogTimer.Stop();
            if (!_loadCompletedOk && !_retryTimer.IsEnabled)
            {
                // The page never signalled completion (slow network, hung
                // request). Treat it as a failure and start the retry ladder.
                _navInFlight = false;
                _lastError = "the page took too long to load";
                ShowError("Connection problem — " + _lastError);
                ScheduleRetry();
            }
        }

        private void OnNavigationFailed(object sender, WebViewNavigationFailedEventArgs e)
        {
            // Ignore failures from superseded navigations (e.g. a retry that
            // cancelled a still-pending load) and don't stack retries.
            if (!_navInFlight || _retryTimer.IsEnabled) return;
            _navInFlight = false;
            _loadCompletedOk = false;
            _watchdogTimer.Stop();
            _lastError = DescribeWebError(e != null ? e.WebErrorStatus.ToString() : "");
            ShowError("Connection problem — " + _lastError);
            ScheduleRetry();
        }

        private static string DescribeWebError(string status)
        {
            switch (status)
            {
                case "NotFound": return "server not found (check your connection)";
                case "ConnectionAborted": return "connection aborted";
                case "ConnectionCanceled": return "connection cancelled";
                case "CannotConnect": return "cannot connect";
                case "Timeout": return "timed out";
                case "HostNameNotResolved": return "could not reach the site (DNS)";
                case "UnexpectedStatus": return "unexpected server response";
                default: return status.Length == 0 ? "unknown network error" : status.ToLowerInvariant();
            }
        }

        private void ScheduleRetry()
        {
            if (_retryAttempts >= _retryDelaysSec.Length)
            {
                // Ladder exhausted: leave the error card + RETRY button up.
                SetStatus("Auto-retry paused. Check your connection, then tap RETRY.");
                return;
            }
            int delay = _retryDelaysSec[_retryAttempts];
            _retryAttempts++;
            _retryTimer.Stop();
            _retryTimer.Interval = TimeSpan.FromSeconds(delay);
            _retryTimer.Start();
            SetStatus("Retrying in " + delay + "s… (attempt " + _retryAttempts + ")");
        }

        private void OnRetryTick(object sender, object e)
        {
            _retryTimer.Stop();
            SetStatus("Retrying now…");
            NavigateWithSpoofedUA(CurrentUrlOrStart());
        }

        private void OnWindowVisibilityChanged(object sender, VisibilityChangedEventArgs args)
        {
            if (!args.Visible)
            {
                try { if (_displayOn) { _displayRequest.RequestRelease(); _displayOn = false; } } catch { }
                return;
            }
            ApplyKeepScreenOn();
            // "Relaunch after connection failed": if the last load failed
            // (or never completed), retry right away instead of waiting for
            // the ladder — this is the case the user hit after a video
            // failed and they closed/reopened the app.
            if (!_loadCompletedOk && !_navInFlight && !_retryTimer.IsEnabled)
            {
                _retryAttempts = 0;
                SetStatus("Reconnecting…");
                NavigateWithSpoofedUA(StartUrl);
            }
        }

        // --- WebView event handlers ---------------------------------------

        private void OnNavigationStarting(object sender, WebViewNavigationStartingEventArgs args)
        {
            if (args.Uri == null) return;
            string url = args.Uri.AbsoluteUri;
            // A new navigation (user tap inside the page) ends any pending
            // auto-retry so it can't yank the page away mid-browse.
            if (_retryTimer.IsEnabled)
            {
                _retryTimer.Stop();
                HideStatus();
                _retryAttempts = 0;
            }
            if (!IsYouTubeRelated(url))
            {
                args.Cancel = true;
                LaunchExternal(url);
                return;
            }
        }

        private async void OnLoadCompleted(object sender, NavigationEventArgs e)
        {
            _navInFlight = false;
            _loadCompletedOk = true;
            _retryAttempts = 0;
            _watchdogTimer.Stop();
            _retryTimer.Stop();
            errorPanel.Visibility = Visibility.Collapsed;
            HideStatus();

            // Sign-in / activation pages: do not inject anything — Google's
            // account pages run their own scripts and the TV-UA override
            // would only confuse them.
            bool isYtPage = e.Uri != null &&
                e.Uri.Host.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase);

            if (!isYtPage) return;

            // Remember the page for resume-on-next-launch (the URI's own
            // hash/query makes a video resume exactly where it was).
            try
            {
                string abs = e.Uri.AbsoluteUri;
                if (!string.IsNullOrEmpty(abs))
                    ApplicationData.Current.LocalSettings.Values[KeyLastUrl] = abs;
            }
            catch { }

            string script = await EnsurePageScriptAsync();

            try
            {
                // Inject the adblocker (JSON-prune + URL block + 16x speed-through
                // + stall-aware reload fallback) BEFORE the core page script, so
                // it wraps JSON.parse before the leanback app fetches the player
                // response.
                string adblock = await EnsureAdblockScriptAsync(_blockAds);
                await browser.InvokeScriptAsync("eval", new[] { adblock + script });
                // Apply the user's playback speed (page.js hooks the 'playing'
                // event, so this also covers videos that start later).
                ApplyPlaybackRate();
            }
            catch
            {
                // Page blocked eval or script context not ready — non-fatal.
            }
        }

        private void OnUnviewableContent(object sender, WebViewUnviewableContentIdentifiedEventArgs e)
        {
            if (e.Uri != null)
            {
                LaunchExternal(e.Uri.AbsoluteUri);
            }
        }

        // --- Remote overlay: open / close ---------------------------------

        private void OpenRemote()
        {
            if (remoteOverlay.Visibility == Visibility.Visible) return;
            // Portrait: a tall sheet (480px) with everything at natural size.
            // Landscape: a compact sheet (~260px) so the page being navigated
            // stays visible above the remote; the Viewbox shrinks the D-pad to
            // fit (cells stay ~50px, still tappable), and the user can always
            // swipe the sheet away entirely to watch.
            var b = Window.Current.Bounds;
            remotePanel.Height = b.Width > b.Height ? Math.Min(260, Math.Max(200, b.Height - 220)) : 480;
            remoteTransform.Y = remotePanel.Height;
            remoteOverlay.Opacity = 0;
            remoteOverlay.Visibility = Visibility.Visible;
            openRemote.Begin();
        }

        private void CloseRemote()
        {
            if (remoteOverlay.Visibility != Visibility.Visible) return;
            // Stop any in-flight key repeat before animating away.
            _repeatTimer.Stop();
            closeRemote.Begin();
        }

        private void CloseRemote_Completed(object sender, object e)
        {
            remoteOverlay.Visibility = Visibility.Collapsed;
        }

        // --- Grabber: swipe down to dismiss the remote ---------------------

        // Follow the finger: drag the panel down as the user pulls the
        // grabber, but never let it rise above its open rest spot (Y = 0).
        private void Grabber_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
        {
            double y = remoteTransform.Y + e.Delta.Translation.Y;
            if (y < 0) y = 0;
            remoteTransform.Y = y;
            e.Handled = true;
        }

        // A deliberate downward swipe (>80px) dismisses the remote; anything
        // less springs back to fully open so the panel never sits half-off.
        private void Grabber_ManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
        {
            if (e.Cumulative.Translation.Y > 80)
                CloseRemote();
            else
                snapRemote.Begin();
            e.Handled = true;
        }

        // --- Peek handle (swipe up / tap to open) -------------------------

        private void Peek_Tapped(object sender, TappedRoutedEventArgs e)
        {
            OpenRemote();
            e.Handled = true;
        }

        private void Peek_ManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
        {
            // A deliberate upward swipe reveals the remote.
            if (e.Cumulative.Translation.Y < -16)
            {
                OpenRemote();
            }
            e.Handled = true;
        }

        private void Backdrop_Tapped(object sender, TappedRoutedEventArgs e)
        {
            CloseRemote();
            e.Handled = true;
        }

        // --- D-pad: press-and-hold key repeat -----------------------------

        private void EnsureRepeatTimer()
        {
            if (_repeatTimer != null) return;
            _repeatTimer = new DispatcherTimer();
            _repeatTimer.Tick += (s, e) =>
            {
                InjectKey(_repeatKey);
                if (!_repeatArmed)
                {
                    // First repeat fires after a longer initial delay; subsequent
                    // repeats stream faster for smooth continuous navigation.
                    _repeatArmed = true;
                    _repeatTimer.Interval = TimeSpan.FromMilliseconds(110);
                }
            };
        }

        private void Dpad_Pressed(object sender, PointerRoutedEventArgs e)
        {
            var b = (FrameworkElement)sender;
            _repeatKey = (string)b.Tag;

            // Fire immediately for instant feedback.
            InjectKey(_repeatKey);
            SetPressed(b, true);
            b.CapturePointer(e.Pointer);

            // Only the four directional arrows auto-repeat; Enter is a
            // single shot so it never double-activates a focused item.
            if (_repeatKey == "up" || _repeatKey == "down" ||
                _repeatKey == "left" || _repeatKey == "right")
            {
                _repeatArmed = false;
                _repeatTimer.Interval = TimeSpan.FromMilliseconds(360);
                _repeatTimer.Start();
            }
            e.Handled = true;
        }

        private void Dpad_Released(object sender, PointerRoutedEventArgs e)
        {
            _repeatTimer.Stop();
            SetPressed((FrameworkElement)sender, false);
            e.Handled = true;
        }

        // --- Action row: Back / Play / Home / Close ------------------------

        private void Action_Pressed(object sender, PointerRoutedEventArgs e)
        {
            var b = (FrameworkElement)sender;
            SetPressed(b, true);
            switch ((string)b.Tag)
            {
                case "home":
                    NavigateWithSpoofedUA(StartUrl);
                    CloseRemote();
                    break;
                case "back":
                    InjectKey("back"); // Escape -> YouTube TV's own back.
                    break;
                case "play":
                    TogglePlay();
                    break;
                case "close":
                    CloseRemote();
                    break;
            }
            e.Handled = true;
        }

        private void Action_Released(object sender, PointerRoutedEventArgs e)
        {
            SetPressed((FrameworkElement)sender, false);
            e.Handled = true;
        }

        // Play/pause through the page's __togglePlay (media element — works
        // whatever keys the player binds); falls back to the Space key.
        private async void TogglePlay()
        {
            if (browser == null) return;
            try
            {
                string r = await browser.InvokeScriptAsync("eval", new[]
                {
                    "(function(){try{return window.__togglePlay?'1':'0';}catch(e){return '0';}})()"
                });
                if (r == "1") return;
            }
            catch { }
            InjectKey("space");
        }

        // --- GO TO: shortcut tiles -----------------------------------------

        private void NavTile_Tapped(object sender, TappedRoutedEventArgs e)
        {
            var b = (FrameworkElement)sender;
            string route = (string)b.Tag;
            NavigateRoute(route);
            e.Handled = true;
        }

        private void NavigateRoute(string route)
        {
            string text = "";
            try { text = GoToInput.Text == null ? "" : GoToInput.Text.Trim(); } catch { }

            string url = null;
            switch (route)
            {
                case "home":
                    url = StartUrl;
                    break;
                case "search":
                    // The leanback app reads its page from the hash route.
                    // With text, deep-link the query; without, land on the
                    // search page (its on-screen keyboard still works).
                    url = text.Length > 0
                        ? StartUrl + "#/search?query=" + Uri.EscapeDataString(text)
                        : StartUrl + "#/search";
                    break;
                case "trending":
                    url = StartUrl + "#/browse?bp=FEwhat_to_watch";
                    break;
                case "subs":
                    url = StartUrl + "#/browse?bp=FEsubscriptions";
                    break;
                case "history":
                    url = StartUrl + "#/browse?bp=FEhistory";
                    break;
                case "signin":
                    // The leanback sign-in lives in the profile row: go home
                    // and tell the user how. Sign-in itself opens Google's
                    // account pages, which get a phone UA (see NavigateWithSpoofedUA).
                    url = StartUrl;
                    SetStatus("On the TV screen: open the profile row and pick Sign in. Use GO TO's text row to type your email.");
                    break;
                case "activate":
                    // youtube.com/activate: enter the pairing/activation code
                    // shown by the TV UI (loaded with the phone UA).
                    url = "https://www.youtube.com/activate";
                    break;
                case "reload":
                    url = CurrentUrlOrStart();
                    break;
            }
            if (url != null)
            {
                NavigateWithSpoofedUA(url);
                CloseRemote();
            }
        }

        // --- GO TO: typing into the page ------------------------------------

        private async void TypeSend_Tapped(object sender, TappedRoutedEventArgs e)
        {
            SetPressed((FrameworkElement)sender, true);
            await TypeSendAsync();
            SetPressed((FrameworkElement)sender, false);
            e.Handled = true;
        }

        private async Task TypeSendAsync()
        {
            string text;
            try { text = GoToInput.Text == null ? "" : GoToInput.Text; } catch { text = ""; }
            foreach (char c in text)
            {
                InjectChar(c);
                await Task.Delay(35); // let the page process each keystroke
            }
        }

        private void TypeEnter_Tapped(object sender, TappedRoutedEventArgs e)
        {
            SetPressed((FrameworkElement)sender, true);
            InjectKey("enter");
            SetPressed((FrameworkElement)sender, false);
            e.Handled = true;
        }

        private void TypeBksp_Tapped(object sender, TappedRoutedEventArgs e)
        {
            SetPressed((FrameworkElement)sender, true);
            InjectKey("backspace");
            SetPressed((FrameworkElement)sender, false);
            e.Handled = true;
        }

        // The SIP's Enter key submits: send the typed text, then Enter.
        private async void GoToInput_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            await TypeSendAsync();
            InjectKey("enter");
        }

        // --- Settings rows --------------------------------------------------

        private void AdsReset_Tapped(object sender, TappedRoutedEventArgs e)
        {
            _adblockCount = 0;
            SaveCount();
            UpdateAdsCountText();
            e.Handled = true;
        }

        // --- Shared press visual + key injection --------------------------

        private static void SetPressed(FrameworkElement b, bool pressed)
        {
            var s = b.RenderTransform as ScaleTransform;
            if (s != null)
            {
                s.ScaleX = s.ScaleY = pressed ? 0.9 : 1.0;
            }
        }

        // Self-contained key dispatch fallback: builds a KeyboardEvent that
        // looks like a real key press and dispatches it on the focused element.
        // Evaluated fresh on every press; the fast path delegates to the page
        // script's __pressKey (same event shape) when it is installed.
        private const string KeyDispatchTemplate =
            "(function(){try{" +
            "if(window.__pressKey){window.__pressKey('__N__');return;}" +
            "var M={up:['ArrowUp','ArrowUp',38],down:['ArrowDown','ArrowDown',40],left:['ArrowLeft','ArrowLeft',37],right:['ArrowRight','ArrowRight',39],enter:['Enter','Enter',13],back:['Escape','Escape',27],space:[' ','Space',32],backspace:['Backspace','Backspace',8]};" +
            "var m=M['__N__'];if(!m)return;var key=m[0],code=m[1],kc=m[2],cc=0;" +
            "function mk(t){var ev=null;" +
              "try{ev=new KeyboardEvent(t,{bubbles:true,cancelable:true,key:key,code:code,view:window});}catch(e){}" +
              "if(!ev){try{ev=document.createEvent('KeyboardEvent');ev.initKeyboardEvent(t,true,true,window,key,0,false,false,false,false);}catch(e){}}" +
              "if(!ev)return null;" +
              "try{Object.defineProperty(ev,'keyCode',{get:function(){return kc;}});}catch(e){}" +
              "try{Object.defineProperty(ev,'which',{get:function(){return kc;}});}catch(e){}" +
              "try{Object.defineProperty(ev,'charCode',{get:function(){return cc;}});}catch(e){}" +
              "try{Object.defineProperty(ev,'location',{get:function(){return 0;}});}catch(e){}" +
              "return ev;" +
            "}" +
            "function send(t){var ev=mk(t);if(!ev)return;var tgt=document.activeElement;if(!tgt||tgt===document)tgt=document.body||document.documentElement||document;try{tgt.dispatchEvent(ev);}catch(e){}}" +
            "send('keydown');send('keyup');" +
            "}catch(e){}})()";

        // Character dispatch for the GO TO typing row: same shape but carries
        // the printable character (and a charCode) so text lands in YouTube
        // TV's search box and in Google's sign-in fields. keypress is
        // dispatched too — text inputs read it.
        private const string CharDispatchTemplate =
            "(function(){try{" +
            "var key=\"__K__\",code=\"__CODE__\",kc=__KC__,cc=__CC__;" +
            "function mk(t){var ev=null;" +
              "try{ev=new KeyboardEvent(t,{bubbles:true,cancelable:true,key:key,code:code,view:window});}catch(e){}" +
              "if(!ev){try{ev=document.createEvent('KeyboardEvent');ev.initKeyboardEvent(t,true,true,window,key,0,false,false,false,false);}catch(e){}}" +
              "if(!ev)return null;" +
              "try{Object.defineProperty(ev,'keyCode',{get:function(){return kc;}});}catch(e){}" +
              "try{Object.defineProperty(ev,'which',{get:function(){return kc;}});}catch(e){}" +
              "try{Object.defineProperty(ev,'charCode',{get:function(){return cc;}});}catch(e){}" +
              "try{Object.defineProperty(ev,'location',{get:function(){return 0;}});}catch(e){}" +
              "return ev;" +
            "}" +
            "function send(t){var ev=mk(t);if(!ev)return;var tgt=document.activeElement;if(!tgt||tgt===document)tgt=document.body||document.documentElement||document;try{tgt.dispatchEvent(ev);}catch(e){}}" +
            "send('keydown');send('keypress');send('keyup');" +
            "}catch(e){}})()";

        private async void InjectKey(string name)
        {
            if (browser == null) return;
            try
            {
                await browser.InvokeScriptAsync("eval", new[] { KeyDispatchTemplate.Replace("__N__", name) });
            }
            catch
            {
                // Script context not ready (page still loading) — drop silently.
            }
        }

        private void InjectChar(char c)
        {
            if (browser == null) return;
            string key = c.ToString();
            int kc = c;
            string code = "";
            if (c >= 'a' && c <= 'z') { kc = char.ToUpper(c); code = "Key" + kc; }
            else if (c >= 'A' && c <= 'Z') { code = "Key" + c; }
            else if (c >= '0' && c <= '9') { code = "Digit" + c; }
            else if (c == ' ') { code = "Space"; }
            try
            {
                string script = CharDispatchTemplate
                    .Replace("__K__", JsonQuote(key))
                    .Replace("__CODE__", JsonQuote(code))
                    .Replace("__KC__", kc.ToString())
                    .Replace("__CC__", kc.ToString());
                var ignored = browser.InvokeScriptAsync("eval", new[] { script });
            }
            catch
            {
                // Page not ready — drop silently.
            }
        }

        // --- Hardware back button (phone only) ----------------------------

        private void OnBackPressed(object sender, BackPressedEventArgs e)
        {
            // Close the remote first if it is open.
            if (remoteOverlay.Visibility == Visibility.Visible)
            {
                CloseRemote();
                e.Handled = true;
                return;
            }
            // Then walk back through the webview's own history.
            if (browser.CanGoBack)
            {
                browser.GoBack();
                e.Handled = true;
                return;
            }
            // No history to go back to — leave Handled = false so the app
            // exits to Start.
        }

        private void Retry_Tapped(object sender, TappedRoutedEventArgs e)
        {
            errorPanel.Visibility = Visibility.Collapsed;
            _retryAttempts = 0; // manual retry restarts the ladder
            HideStatus();
            NavigateWithSpoofedUA(StartUrl);
            e.Handled = true;
        }

        // --- Status / error cards ------------------------------------------

        private void ShowError(string message)
        {
            ErrorText.Text = message;
            errorPanel.Visibility = Visibility.Visible;
        }

        private void SetStatus(string message)
        {
            StatusMessage.Text = message;
            StatusText.Visibility = Visibility.Visible;
            // Toasts hide themselves after a few seconds (the retry ladder
            // re-raises its own text as it progresses; the error card, if
            // any, stays up independently).
            EnsureStatusHideTimer();
            _statusHide.Stop();
            _statusHide.Interval = TimeSpan.FromSeconds(6);
            _statusHide.Start();
        }

        private DispatcherTimer _statusHide;

        private void EnsureStatusHideTimer()
        {
            if (_statusHide != null) return;
            _statusHide = new DispatcherTimer();
            _statusHide.Tick += (s, e) => { _statusHide.Stop(); HideStatus(); };
        }

        private void HideStatus()
        {
            if (_statusHide != null) _statusHide.Stop();
            StatusText.Visibility = Visibility.Collapsed;
        }

        // ===================================================================
        //  Live tile — recently played videos
        //  -----------------------------------------------------------------
        //  The injected page script watches the leanback page for the
        //  current video (poster/src/URL -> 11-char id, plus the document
        //  title) and bubbles it to C# via window.external.notify.
        //  OnScriptNotify keeps a deduped, most-recent-first list (max 5) in
        //  LocalSettings and pushes one notification per video onto the tile
        //  queue, so the pinned tile cycles through the last few videos you
        //  played. Thumbnails are fetched from i.ytimg.com into LocalFolder
        //  and referenced via ms-appdata; if a fetch fails the tile falls
        //  back to a text-only template.
        //  ScriptNotify only fires at all because package.appxmanifest
        //  whitelists youtube.com under ApplicationContentUriRules.
        // ===================================================================

        private const int MaxRecent = 5;
        private const string RecentSettingKey = "recentVideos";

        private class VideoEntry
        {
            public string Id { get; set; }    // may be null (title-only)
            public string Title { get; set; } // may be null
            public string Key { get { return string.IsNullOrEmpty(Id) ? ("t:" + (Title ?? "")) : Id; } }
        }

        private readonly List<VideoEntry> _recent = new List<VideoEntry>();

        private void OnScriptNotify(object sender, NotifyEventArgs e)
        {
            try
            {
                // Only honour notifications sourced from a YouTube page.
                if (e.CallingUri != null && !IsYouTubeRelated(e.CallingUri.AbsoluteUri)) return;

                var obj = JsonValue.Parse(e.Value).GetObject();
                string type = obj.ContainsKey("type") && obj["type"].ValueType == JsonValueType.String
                              ? obj["type"].GetString() : null;

                if (type == "video")
                {
                    string id = obj.ContainsKey("id") && obj["id"].ValueType == JsonValueType.String
                                ? obj["id"].GetString() : null;
                    string title = obj.ContainsKey("title") && obj["title"].ValueType == JsonValueType.String
                                   ? obj["title"].GetString() : null;
                    AddRecentVideo(id, title);
                    return;
                }

                // Adblocker telemetry (posted by Inject/adblock.js via prelude's
                // post() -> window.external.notify). Counted and surfaced in
                // SETTINGS ("Ads blocked so far").
                if (type == "app.adblock")
                {
                    int removed = obj.ContainsKey("removed") && obj["removed"].ValueType == JsonValueType.Number
                                  ? (int)obj["removed"].GetNumber() : 0;
                    int skipped = obj.ContainsKey("skipped") && obj["skipped"].ValueType == JsonValueType.Number
                                  ? (int)obj["skipped"].GetNumber() : 0;
                    int total = removed + skipped;
                    if (total != 0)
                    {
                        _adblockCount += total;
                        SaveCount();
                        UpdateAdsCountText();
                    }
                    Debug.WriteLine("[adblock] removed=" + removed + " skipped=" + skipped);
                    return;
                }

                if (type == "app.log")
                {
                    string msg = obj.ContainsKey("message") && obj["message"].ValueType == JsonValueType.String
                                 ? obj["message"].GetString() : "";
                    if (!string.IsNullOrEmpty(msg))
                        Debug.WriteLine("[page] " + msg);
                    return;
                }
            }
            catch
            {
                // Malformed payload — ignore.
            }
        }

        private void AddRecentVideo(string id, string title)
        {
            if (string.IsNullOrEmpty(id) && string.IsNullOrEmpty(title)) return;
            var entry = new VideoEntry
            {
                Id = string.IsNullOrEmpty(id) ? null : id,
                Title = string.IsNullOrEmpty(title) ? null : title
            };
            string key = entry.Key;
            _recent.RemoveAll(x => x.Key == key);
            _recent.Insert(0, entry);
            if (_recent.Count > MaxRecent)
                _recent.RemoveRange(MaxRecent, _recent.Count - MaxRecent);
            SaveRecent();
            UpdateTileFromRecent();
        }

        private void LoadRecent()
        {
            try
            {
                var raw = ApplicationData.Current.LocalSettings.Values[RecentSettingKey] as string;
                if (string.IsNullOrEmpty(raw)) return;
                var arr = JsonValue.Parse(raw).GetArray();
                _recent.Clear();
                foreach (var item in arr)
                {
                    var obj = item.GetObject();
                    _recent.Add(new VideoEntry
                    {
                        Id = obj.ContainsKey("id") && obj["id"].ValueType == JsonValueType.String ? obj["id"].GetString() : null,
                        Title = obj.ContainsKey("title") && obj["title"].ValueType == JsonValueType.String ? obj["title"].GetString() : null
                    });
                }
            }
            catch { }
        }

        private void SaveRecent()
        {
            try
            {
                var arr = new JsonArray();
                foreach (var x in _recent)
                {
                    var o = new JsonObject();
                    if (x.Id != null) o["id"] = JsonValue.CreateStringValue(x.Id);
                    if (x.Title != null) o["title"] = JsonValue.CreateStringValue(x.Title);
                    arr.Add(o);
                }
                ApplicationData.Current.LocalSettings.Values[RecentSettingKey] = arr.Stringify();
            }
            catch { }
        }

        private async void UpdateTileFromRecent()
        {
            try
            {
                var updater = TileUpdateManager.CreateTileUpdaterForApplication();
                updater.Clear();
                if (_recent.Count == 0) return;
                updater.EnableNotificationQueue(true);
                for (int i = 0; i < _recent.Count; i++)
                {
                    var x = _recent[i];
                    string thumb = null;
                    if (!string.IsNullOrEmpty(x.Id))
                        thumb = await GetThumbnailAsync(x.Id);
                    XmlDocument xml = BuildTileXml(x, thumb);
                    var notif = new TileNotification(xml);
                    // Tile tags are capped (alphanumeric, short) — video ids fit;
                    // title-only entries get a slot index so updates dedupe.
                    notif.Tag = string.IsNullOrEmpty(x.Id) ? ("t" + i) : x.Id;
                    updater.Update(notif);
                }
            }
            catch { }
        }

        private async Task<string> GetThumbnailAsync(string id)
        {
            try
            {
                StorageFolder root = ApplicationData.Current.LocalFolder;
                StorageFolder tdir = await root.CreateFolderAsync("tiles", CreationCollisionOption.OpenIfExists);
                try
                {
                    await tdir.GetFileAsync(id + ".jpg");
                    return "ms-appdata:///local/tiles/" + id + ".jpg";
                }
                catch { /* not cached yet */ }

                using (var client = new HttpClient())
                {
                    client.DefaultRequestHeaders.TryAppendWithoutValidation("User-Agent", SpoofedUA);
                    var resp = await client.GetAsync(new System.Uri("https://i.ytimg.com/vi/" + id + "/mqdefault.jpg"));
                    if (!resp.IsSuccessStatusCode) return null;
                    var buf = await resp.Content.ReadAsBufferAsync();
                    if (buf == null || buf.Length == 0) return null;
                    StorageFile file = await tdir.CreateFileAsync(id + ".jpg", CreationCollisionOption.ReplaceExisting);
                    await FileIO.WriteBufferAsync(file, buf);
                    return "ms-appdata:///local/tiles/" + id + ".jpg";
                }
            }
            catch { return null; }
        }

        private XmlDocument BuildTileXml(VideoEntry e, string thumbRef)
        {
            string title = string.IsNullOrEmpty(e.Title)
                ? (string.IsNullOrEmpty(e.Id) ? "YouTube TV" : "Video " + e.Id)
                : e.Title;
            string header = "Recently played";
            string h = XmlEscape(header);
            string t = XmlEscape(title);
            string visual;
            if (thumbRef != null)
            {
                visual =
                    "<binding template=\"TileWide310x150ImageAndText02\">" +
                      "<image id=\"1\" src=\"" + thumbRef + "\"/>" +
                      "<text id=\"1\">" + h + "</text>" +
                      "<text id=\"2\">" + t + "</text>" +
                    "</binding>" +
                    "<binding template=\"TileSquare150x150Image\">" +
                      "<image id=\"1\" src=\"" + thumbRef + "\"/>" +
                    "</binding>";
            }
            else
            {
                visual =
                    "<binding template=\"TileWide310x150Text02\">" +
                      "<text id=\"1\">" + h + "</text>" +
                      "<text id=\"2\">" + t + "</text>" +
                    "</binding>" +
                    "<binding template=\"TileSquare150x150Text02\">" +
                      "<text id=\"1\">" + h + "</text>" +
                      "<text id=\"2\">" + t + "</text>" +
                    "</binding>";
            }
            var doc = new XmlDocument();
            doc.LoadXml("<tile><visual>" + visual + "</visual></tile>");
            return doc;
        }

        private static string XmlEscape(string s)
        {
            if (s == null) return "";
            var sb = new StringBuilder();
            foreach (char c in s)
            {
                switch (c)
                {
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '&': sb.Append("&amp;"); break;
                    case '"': sb.Append("&quot;"); break;
                    case '\'': sb.Append("&apos;"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        // Minimal JSON string quoting, used to safely embed values into the
        // injected eval scripts (handles quotes, backslashes, control chars).
        private static string JsonQuote(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default: sb.Append(c); break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
    }
}
