using System.Linq;
using System.Reflection;
using System.Text;
using System.Net.Http;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using VRC.Core;
using VRC.SDKBase;
using VRC.SDKBase.Editor.BuildPipeline;

// Runs just before VRChat builds the world's asset bundle. Reads the scene's
// PipelineManager.blueprintId, calls /v1/register-build to bind it to the user's
// account, then bakes the beacon URLs containing only ?w=wrld_xxx — the setup key
// is never embedded in the world.
public class VRCAnalyticsBuildHook : IVRCSDKBuildRequestedCallback
{
    // Run late so URL patches land after UdonSharpBuildCompile (order 100).
    public int callbackOrder => 1000;

    const string DefaultApiBase   = "https://api.vrcanalytics.com";
    const string ApiBasePrefKey   = "VRCAnalytics.ApiBase";
    const string SetupKeyPrefKey  = "VRCAnalytics.SetupKey";

    static readonly HttpClient HttpClient = new HttpClient();

    public bool OnBuildRequested(VRCSDKRequestedBuildType requestedBuildType)
    {
        if (requestedBuildType != VRCSDKRequestedBuildType.Scene) return true;

        // Stats screens only need the world ID (no key), so they're baked even without a beacon.
        var pm0 = Object.FindObjectsByType<PipelineManager>(FindObjectsSortMode.None).FirstOrDefault();
        if (pm0 != null && !string.IsNullOrEmpty(pm0.blueprintId))
            BakeScreenUrls(EditorPrefs.GetString(ApiBasePrefKey, DefaultApiBase), pm0.blueprintId);

        var beacon = FindBeaconComponent();
        if (beacon == null) return true; // no beacon in scene, nothing to bake

        // Never stand between a creator and their upload: a missing key, a rejected key or our API
        // being down each explain themselves and let the upload go ahead. The baked URLs only contain
        // the world ID, so a world that's already linked keeps reporting either way.
        var key = EditorPrefs.GetString(SetupKeyPrefKey, "");
        if (string.IsNullOrEmpty(key) &&
            !EditorUtility.DisplayDialog("VRCAnalytics",
                "There's no setup key on this computer, so this upload can't be linked to your VRCAnalytics account.\n\n" +
                "If the world is already linked (for example a teammate set it up), analytics keep working.\n\n" +
                "To add your key: VRCAnalytics → Enter Setup Key.",
                "Upload anyway", "Cancel upload"))
            return false;

        var pm = Object.FindObjectsByType<PipelineManager>(FindObjectsSortMode.None).FirstOrDefault();
        string blueprintId = pm != null ? pm.blueprintId : null;

        if (string.IsNullOrEmpty(blueprintId))
        {
            Debug.LogWarning("[VRCAnalytics] PipelineManager has no blueprintId yet — first-time upload will run without world binding. Re-upload after VRChat assigns an ID.");
            // Don't bake URLs without a wrld_id — they'd be useless. Continue the build silently.
            return true;
        }

        var apiBase = EditorPrefs.GetString(ApiBasePrefKey, DefaultApiBase);

        // Register the build with the API. Server binds wrld_id ↔ key (first time)
        // or verifies they match (subsequent builds). 409 = key bound to a different world.
        if (!string.IsNullOrEmpty(key))
        {
            var reg = TryRegisterBuild(apiBase, key, blueprintId);
            if (reg.ok)
                Debug.Log($"[VRCAnalytics] Build registered: world={blueprintId} ({reg.message})");
            else if (reg.unreachable)
            {
                // Our outage must never block an upload.
                Debug.LogWarning($"[VRCAnalytics] Couldn't reach VRCAnalytics ({reg.message}) — uploading anyway.");
                EditorUtility.DisplayDialog("VRCAnalytics",
                    "Couldn't reach VRCAnalytics right now, so the world uploads without checking in.\n\n" +
                    "If this world is already linked to your account, analytics keep working. " +
                    "If this is its first upload with VRCAnalytics, upload once more when you're online to link it.",
                    "Upload");
            }
            else if (!EditorUtility.DisplayDialog("VRCAnalytics",
                "VRCAnalytics didn't accept this upload:\n\n" + reg.message + "\n\n" +
                "Check your key in VRCAnalytics → Enter Setup Key, and the world on your dashboard. " +
                "You can still upload; analytics just won't be linked to this key.",
                "Upload anyway", "Cancel upload"))
                return false;
        }

        // Bake URL arrays. Udon can't build URLs at runtime, so we pre-compute every
        // (platform × bucket) combo we might want to fire.
        // Order matters: the runtime indexes these arrays by platform (0 pcvr, 1 android/Quest,
        // 2 desktop, 3 phone). Phone was added in 1.3.0 — never reorder, only append.
        var platforms = new string[] { "pcvr", "android", "desktop", "phone" };
        // bv: which beacon version baked these URLs (1.3.0+; older builds send none).
        var bv = "&bv=" + System.Uri.EscapeDataString(BeaconVersion());

        // Join URLs: 4 platforms × 5 instance-size buckets = 20 URLs.
        // `n` param carries a representative player count that lands cleanly in the
        // server-side bucket query (<=4, <=8, <=16, <=32, else 33+).
        var nBucketValues = new string[] { "4", "8", "16", "32", "40" };
        var joinUrls = new VRCUrl[platforms.Length * 5];
        for (int p = 0; p < platforms.Length; p++)
        {
            for (int b = 0; b < nBucketValues.Length; b++)
            {
                var url = $"{apiBase}/v1/beacon?w={blueprintId}&e=join&p={platforms[p]}&n={nBucketValues[b]}{bv}";
                joinUrls[p * 5 + b] = new VRCUrl(url);
            }
        }
        SetField(beacon, "_joinUrls", joinUrls);

        // Leave URLs: one per platform.
        var leaveUrls = new VRCUrl[platforms.Length];
        for (int p = 0; p < platforms.Length; p++)
            leaveUrls[p] = new VRCUrl($"{apiBase}/v1/beacon?w={blueprintId}&e=leave&p={platforms[p]}{bv}");
        SetField(beacon, "_leaveUrls", leaveUrls);

        // FPS URLs: 4 platforms × 8 FPS buckets = 32 URLs.
        // Values are bucket midpoints so AVG(fps_avg) server-side stays meaningful.
        var fpsMidpoints = new string[] { "10", "25", "37.5", "52.5", "67.5", "82.5", "105", "130" };
        var fpsUrls = new VRCUrl[platforms.Length * 8];
        for (int p = 0; p < platforms.Length; p++)
        {
            for (int b = 0; b < fpsMidpoints.Length; b++)
            {
                var url = $"{apiBase}/v1/beacon?w={blueprintId}&e=fps&p={platforms[p]}&fps={fpsMidpoints[b]}{bv}";
                fpsUrls[p * 8 + b] = new VRCUrl(url);
            }
        }
        SetField(beacon, "_fpsUrls", fpsUrls);

        // Sync proxy fields → UdonBehaviour heap so the baked URLs survive the build.
        CopyProxyToUdon(beacon);

        EditorUtility.SetDirty(beacon);
        EditorSceneManager.MarkSceneDirty(beacon.gameObject.scene);

        Debug.Log($"[VRCAnalytics] Baked {joinUrls.Length + leaveUrls.Length + fpsUrls.Length} beacon URLs for world={blueprintId}.");

        // Zone heatmap: bake per-zone URLs if a Zone Beacon is present.
        BakeZoneUrls(apiBase, blueprintId);

        return true;
    }

    // POSTs to /v1/register-build and waits up to 8 s, with a progress bar so Unity doesn't look frozen.
    // unreachable = network error, timeout or a 5xx on our side: never a reason to stop an upload.
    static (bool ok, bool unreachable, string message) TryRegisterBuild(string apiBase, string key, string blueprintId)
    {
        try
        {
            EditorUtility.DisplayProgressBar("VRCAnalytics", "Linking this upload to your account…", 0.5f);
            var json = $"{{\"key\":\"{key}\",\"vrchat_world_id\":\"{blueprintId}\"}}";
            var content = new StringContent(json, Encoding.UTF8, "application/json");
            var task = HttpClient.PostAsync($"{apiBase}/v1/register-build", content);
            if (!task.Wait(8_000)) return (false, true, "timed out");
            var res = task.Result;
            var body = res.Content.ReadAsStringAsync().Result;
            if (res.IsSuccessStatusCode) return (true, false, body);
            if ((int)res.StatusCode >= 500) return (false, true, $"HTTP {(int)res.StatusCode}");
            return (false, false, Explain((int)res.StatusCode, body));
        }
        catch (System.Exception ex)
        {
            return (false, true, (ex.InnerException ?? ex).Message);
        }
        finally
        {
            EditorUtility.ClearProgressBar();
        }
    }

    // Plain words for the API's refusals.
    static string Explain(int status, string body)
    {
        if (body.Contains("key_bound_to_different_world")) return "This setup key belongs to a different world. Use the key for this world (or make a new one on your dashboard).";
        if (body.Contains("world_already_taken")) return "Another VRCAnalytics account has already linked this VRChat world.";
        if (body.Contains("invalid_key")) return "The setup key isn't valid. It may have been replaced on your dashboard.";
        if (status == 429) return "Too many uploads in a short time. Wait a minute and try again.";
        return $"HTTP {status}: {body}";
    }

    // The installed package's version, from its package.json (falls back to the version this file shipped with).
    static string BeaconVersion()
    {
        var info = UnityEditor.PackageManager.PackageInfo.FindForAssetPath("Packages/com.vrcanalytics.beacon/package.json");
        return info != null && !string.IsNullOrEmpty(info.version) ? info.version : "1.3.0";
    }

    // One address per screen: /v1/screen for this world, reply shape v1.
    static void BakeScreenUrls(string apiBase, string blueprintId)
    {
        var screens = Object.FindObjectsByType<VRCAnalyticsScreen>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        foreach (var s in screens)
        {
            s._screenUrl = new VRCUrl($"{apiBase}/v1/screen?w={blueprintId}&v=1");
            CopyProxyToUdon(s);
            EditorUtility.SetDirty(s);
        }
        if (screens.Length > 0) Debug.Log($"[VRCAnalytics] Stats screen{(screens.Length == 1 ? "" : "s")} set up for world={blueprintId}.");
    }

    static void BakeZoneUrls(string apiBase, string blueprintId)
    {
        var zoneBeacon = VRCAnalyticsMenu.FindZoneBeaconComponent();
        if (zoneBeacon == null) return;

        var zonesField = zoneBeacon.GetType().GetField("zones", BindingFlags.Public | BindingFlags.Instance);
        var zones = zonesField?.GetValue(zoneBeacon) as GameObject[];
        if (zones == null || zones.Length == 0)
        {
            Debug.LogWarning("[VRCAnalytics] Zone Beacon is in scene but has no zones configured — skipping.");
            return;
        }

        // Filter valid zones (non-null, has a collider), derive unique zone names from GameObject names.
        var validZones = new System.Collections.Generic.List<GameObject>();
        var names      = new System.Collections.Generic.List<string>();
        var seenNames  = new System.Collections.Generic.HashSet<string>();
        foreach (var go in zones)
        {
            if (go == null) continue;
            var col = go.GetComponent<Collider>();
            if (col == null)
            {
                Debug.LogWarning($"[VRCAnalytics] Zone '{go.name}' has no Collider — skipped. Add a BoxCollider.");
                continue;
            }
            if (!col.isTrigger)
            {
                col.isTrigger = true; // polling doesn't strictly need this, but matches user expectation
                EditorUtility.SetDirty(col);
            }
            var name = go.name;
            if (seenNames.Contains(name))
            {
                Debug.LogWarning($"[VRCAnalytics] Duplicate zone name '{name}' — skipped. Zone names must be unique.");
                continue;
            }
            seenNames.Add(name);
            validZones.Add(go);
            names.Add(name);
        }

        if (validZones.Count == 0)
        {
            Debug.LogWarning("[VRCAnalytics] No valid zones to bake.");
            return;
        }

        var enterUrls = new VRCUrl[validZones.Count];
        var exitUrls  = new VRCUrl[validZones.Count];
        for (int i = 0; i < validZones.Count; i++)
        {
            var zName = System.Uri.EscapeDataString(names[i]);
            // Keyless: only wrld_id and zone name in the URL.
            var baseUrl = $"{apiBase}/v1/beacon?w={blueprintId}&z={zName}";
            var bv = "&bv=" + System.Uri.EscapeDataString(BeaconVersion());
            enterUrls[i] = new VRCUrl(baseUrl + "&e=zone_enter" + bv);
            exitUrls[i]  = new VRCUrl(baseUrl + "&e=zone_exit" + bv);
        }

        // Write the derived arrays onto the proxy via reflection.
        SetField(zoneBeacon, "zones",           validZones.ToArray());
        SetField(zoneBeacon, "_zoneNames",      names.ToArray());
        SetField(zoneBeacon, "_zoneEnterUrls",  enterUrls);
        SetField(zoneBeacon, "_zoneExitUrls",   exitUrls);

        CopyProxyToUdon(zoneBeacon);
        EditorUtility.SetDirty(zoneBeacon);
        EditorSceneManager.MarkSceneDirty(zoneBeacon.gameObject.scene);

        Debug.Log($"[VRCAnalytics] Baked {validZones.Count} zone(s): {string.Join(", ", names)}");
    }

    internal static void SetField(Component target, string fieldName, object value)
    {
        var field = target.GetType().GetField(fieldName, BindingFlags.Public | BindingFlags.Instance);
        if (field == null)
        {
            Debug.LogWarning($"[VRCAnalytics] Field '{fieldName}' not found on {target.GetType().Name}.");
            return;
        }
        field.SetValue(target, value);
    }

    static Component FindBeaconComponent()
    {
        var scriptGuids = AssetDatabase.FindAssets("VRCAnalyticsBeacon t:MonoScript");
        if (scriptGuids.Length == 0) return null;
        var script = AssetDatabase.LoadAssetAtPath<MonoScript>(
            AssetDatabase.GUIDToAssetPath(scriptGuids[0]));
        if (script == null) return null;

        foreach (var mb in Object.FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
            if (MonoScript.FromMonoBehaviour(mb) == script)
                return mb;
        return null;
    }

    static void SetVRCUrl(Component beacon, string fieldName, string urlValue)
    {
        var field = beacon.GetType().GetField(fieldName,
            BindingFlags.Public | BindingFlags.Instance);
        if (field == null) return;
        field.SetValue(beacon, new VRCUrl(urlValue));
    }

    internal static void CopyProxyToUdon(Component beacon)
    {
        System.Type utilType = null;
        foreach (var asm in System.AppDomain.CurrentDomain.GetAssemblies())
        {
            try { utilType = asm.GetType("UdonSharpEditor.UdonSharpEditorUtility"); }
            catch { }
            if (utilType != null) break;
        }
        if (utilType == null) return;

        var method = utilType.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .FirstOrDefault(m => m.Name == "CopyProxyToUdon" && m.GetParameters().Length == 1);
        method?.Invoke(null, new object[] { beacon });
    }
}

// ── After VRChat has built the world, take the addresses out of the scene again ──
// They're only needed inside the built world. Keeping them out of the saved scene means
// pressing Play in Unity has nothing to send (Play mode is local only; see VRCAnalyticsPlayMode).
[InitializeOnLoad]
static class VRCAnalyticsBuildCleanup
{
    static VRCAnalyticsBuildCleanup()
    {
        VRCSdkControlPanel.OnSdkPanelEnable += (sender, e) =>
        {
            if (VRCSdkControlPanel.TryGetBuilder<VRC.SDK3.Editor.IVRCSdkWorldBuilderApi>(out var builder))
            {
                builder.OnSdkBuildFinish -= OnBuilt;
                builder.OnSdkBuildFinish += OnBuilt;
            }
        };
    }

    static void OnBuilt(object sender, string result) => EditorApplication.delayCall += Clear;

    internal static void Clear()
    {
        foreach (var c in new[] { VRCAnalyticsMenu.FindBeaconComponent(), VRCAnalyticsMenu.FindZoneBeaconComponent() })
        {
            if (c == null) continue;
            foreach (var f in new[] { "_joinUrls", "_leaveUrls", "_fpsUrls", "_zoneEnterUrls", "_zoneExitUrls" })
                if (c.GetType().GetField(f, BindingFlags.Public | BindingFlags.Instance) != null)
                    VRCAnalyticsBuildHook.SetField(c, f, new VRCUrl[0]);
            VRCAnalyticsBuildHook.CopyProxyToUdon(c);
            EditorUtility.SetDirty(c);
        }
        foreach (var s in Object.FindObjectsByType<VRCAnalyticsScreen>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            s._screenUrl = new VRCUrl("");
            VRCAnalyticsBuildHook.CopyProxyToUdon(s);
            EditorUtility.SetDirty(s);
        }
    }
}
