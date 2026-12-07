using System;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Data.Json;
using Windows.Storage;
using Windows.Web.Http;

namespace YouTubeTVWP
{
    // ===================================================================
    //  Ad-blocker filter list  (mirrors TubeBox/Blocking/FilterList.cs)
    //  -----------------------------------------------------------------
    //  Keeps the adblocker's filter list (Inject/filters.json) fresh without
    //  an app update. The copy bundled in the appx is the baseline; if a
    //  remote URL is configured, the app fetches it in the background, caches
    //  it in LocalFolder, and adopts it only when its "version" is higher than
    //  the bundled copy's. Any failure (no URL, offline, bad JSON, older
    //  version, missing pruneKeys) silently falls back to the bundled filters,
    //  so ad blocking never breaks because of a bad fetch.
    //
    //  The remote copy is written to the cache during the session and picked up
    //  by the next launch (TubeBox applies remote filters the same way); the
    //  in-memory list is also swapped immediately so anything that reads
    //  Current later in the session sees the newer list.
    //
    //  Configuring the URL (one of):
    //    * Edit DefaultFilterUrl below and rebuild once (simplest).
    //    * FilterList.SetConfiguredUrl("https://...") at runtime, e.g. from a
    //      settings page you add (stored in LocalSettings, overrides the
    //      constant). GetConfiguredUrl() returns the LocalSettings value if
    //      set, otherwise DefaultFilterUrl.
    //  The URL must serve a JSON file with the same shape as Inject/filters.json
    //  (version, pruneKeys, pruneItems, blockUrls) over HTTPS.
    // ===================================================================
    internal static class FilterList
    {
        // To enable remote filter auto-update, set this to an HTTPS URL that
        // serves your own filters.json (a GitHub raw URL, a gist, etc.). Leave
        // empty to use only the copy bundled in the appx.
        private const string DefaultFilterUrl = "";

        private const string UrlSettingKey = "filterUrl";
        private const string CacheFile = "filters.json";

        private static JsonObject _filters;
        private static bool _loaded;

        // The resolved filters for this session (bundled, or a newer cached
        // remote copy). Never null after LoadAsync (empty JsonObject if the
        // bundled file is missing).
        public static JsonObject Current { get { return _filters; } }

        public static string GetConfiguredUrl()
        {
            try
            {
                object v = ApplicationData.Current.LocalSettings.Values[UrlSettingKey];
                string s = v as string;
                if (!string.IsNullOrEmpty(s)) return s;
            }
            catch { }
            return DefaultFilterUrl;
        }

        public static void SetConfiguredUrl(string url)
        {
            try
            {
                ApplicationData.Current.LocalSettings.Values[UrlSettingKey] =
                    string.IsNullOrEmpty(url) ? null : url;
            }
            catch { }
        }

        // Resolve the filters for this session: bundled copy, upgraded to the
        // cached remote copy if it is newer; then kick off a background refresh.
        // Idempotent (safe to call from EnsureAdblockScriptAsync on each load).
        public static async Task LoadAsync()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                string bundled = await FileIO.ReadTextAsync(
                    await Package.Current.InstalledLocation.GetFileAsync(@"Inject\filters.json"));
                _filters = JsonObject.Parse(bundled).GetObject();

                try
                {
                    StorageFile cache = await ApplicationData.Current.LocalFolder.GetFileAsync(CacheFile);
                    string cachedText = await FileIO.ReadTextAsync(cache);
                    JsonObject cached = JsonObject.Parse(cachedText).GetObject();
                    if (cached.ContainsKey("pruneKeys") && VersionOf(cached) > VersionOf(_filters))
                        _filters = cached;
                }
                catch { /* no cache yet, or corrupt — use bundled */ }
            }
            catch
            {
                if (_filters == null) _filters = new JsonObject();  // bundled missing — empty filters
            }

            // Best-effort remote refresh; never awaited, never throws out.
#pragma warning disable 4014
            RefreshAsync();
#pragma warning restore 4014
        }

        private static async Task RefreshAsync()
        {
            string url = GetConfiguredUrl();
            if (string.IsNullOrEmpty(url)) return;
            try
            {
                using (var client = new HttpClient())
                {
                    client.DefaultRequestHeaders.TryAppendWithoutValidation(
                        "User-Agent", "YouTubeTVWP/1.5 (filter update)");
                    HttpResponseMessage resp = await client.GetAsync(new Uri(url));
                    if (!resp.IsSuccessStatusCode) return;
                    string text = await resp.Content.ReadAsStringAsync();
                    JsonObject remote = JsonObject.Parse(text).GetObject();
                    if (!remote.ContainsKey("pruneKeys")) return;              // not a filters file
                    if (VersionOf(remote) <= VersionOf(_filters)) return;      // not newer
                    StorageFile cache = await ApplicationData.Current.LocalFolder.CreateFileAsync(
                        CacheFile, CreationCollisionOption.ReplaceExisting);
                    await FileIO.WriteTextAsync(cache, text);
                    _filters = remote;  // adopted now; also picked up next launch
                }
            }
            catch
            {
                // Offline / bad URL / bad JSON / older version — keep bundled.
            }
        }

        // "version" is an integer (1, 2, ...); missing or non-numeric -> 0.
        private static int VersionOf(JsonObject o)
        {
            if (o == null) return 0;
            try
            {
                return o.ContainsKey("version") && o["version"].ValueType == JsonValueType.Number
                       ? (int)o["version"].GetNumber() : 0;
            }
            catch { return 0; }
        }
    }
}
