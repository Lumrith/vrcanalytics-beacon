using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Networking;
using VRC.Core;

// ── VRCAnalytics window (VRCAnalytics → Manager) ───────────────────
// Status first: beacon, rooms, screen and link, each green when ready and, when not, the
// most useful next step. Then the key, then the room test: Play mode with the Client Simulator;
// the Console says when you enter and leave each room and the boxes are drawn
// (VRCAnalyticsPlayMode.cs). Local only.
// The window checks with the server every minute (sending what it sees in the scene, which
// the dashboard shows as the world's setup mark). It never blocks building or uploading.
// ──────────────────────────────────────────────────────────────────
public class VRCAnalyticsManager : EditorWindow
{
    [MenuItem("VRCAnalytics/Manager", false, 0)]
    static void Open()
    {
        var w = GetWindow<VRCAnalyticsManager>(false, "VRCAnalytics", true);
        w.minSize = new Vector2(440, 560);
        w.Show();
    }

    // ── server replies (JsonUtility: missing numbers come back as -1, strings as "") ──
    [Serializable] class WorldInfo { public string name, vrchat_world_id, status, beacon_version, last_beacon_at; }
    [Serializable] class StatusReply { public WorldInfo world; public string link, server_time; }

    enum Problem { None, BadKey, Offline, ServerError }

    // ── state ──
    StatusReply _status;
    Problem _problem; long _problemCode;
    bool _checking;
    double _lastStatusAt = -999, _lastSceneAt = -999;
    bool _editingKey; string _keyDraft = "", _serverDraft = ""; bool _showServer;
    Vector2 _scroll;
    SceneReport _scene;
    readonly List<(UnityWebRequest req, Action<long, string> done)> _pending = new List<(UnityWebRequest, Action<long, string>)>();

    static string Key => EditorPrefs.GetString(VRCAnalyticsMenu.SetupKeyPrefKey, "");
    static string ApiBase => EditorPrefs.GetString(VRCAnalyticsMenu.ApiBasePrefKey, VRCAnalyticsMenu.DefaultApiBase).TrimEnd('/');
    static bool OnLiveServer => ApiBase == VRCAnalyticsMenu.DefaultApiBase;
    static string DashboardUrl => OnLiveServer ? "https://vrcanalytics.com/dashboard" : "http://localhost:3001/dashboard";

    void OnEnable()
    {
        EditorApplication.update += Tick;
        EditorSceneManager.activeSceneChangedInEditMode += OnSceneChanged;
        _lastStatusAt = -999; _lastSceneAt = -999;
    }
    void OnDisable()
    {
        EditorApplication.update -= Tick;
        EditorSceneManager.activeSceneChangedInEditMode -= OnSceneChanged;
        foreach (var p in _pending) p.req.Dispose();
        _pending.Clear();
    }
    void OnSceneChanged(UnityEngine.SceneManagement.Scene a, UnityEngine.SceneManagement.Scene b) { _lastSceneAt = -999; _lastStatusAt = -999; }
    void OnHierarchyChange() { _lastSceneAt = -999; Repaint(); }
    void OnFocus() { _lastSceneAt = -999; }

    void Tick()
    {
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            var (req, done) = _pending[i];
            if (!req.isDone) continue;
            _pending.RemoveAt(i);
            long code = req.result == UnityWebRequest.Result.ConnectionError ? 0 : req.responseCode;
            string body = req.downloadHandler?.text ?? "";
            req.Dispose();
            try { done(code, body); } catch (Exception e) { Debug.LogWarning("[VRCAnalytics] " + e.Message); }
            Repaint();
        }

        double now = EditorApplication.timeSinceStartup;
        if (!EditorApplication.isPlaying && now - _lastSceneAt > 2) { _scene = SceneReport.Build(); _lastSceneAt = now; Repaint(); }
        if (VRCAnalyticsPlayMode.RoomTestRunning && now - _lastSceneAt > 0.5) { _lastSceneAt = now; Repaint(); }
        if (!string.IsNullOrEmpty(Key) && !_checking && now - _lastStatusAt > 60) CheckStatus();
    }

    // ── server ──
    void Post(string path, string json, Action<long, string> done)
    {
        var req = new UnityWebRequest(ApiBase + path, "POST")
        {
            uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json)),
            downloadHandler = new DownloadHandlerBuffer(),
            timeout = 10,
        };
        req.SetRequestHeader("Content-Type", "application/json");
        req.SendWebRequest();
        _pending.Add((req, done));
    }

    static string J(string s) => "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    void CheckStatus()
    {
        _checking = true; _lastStatusAt = EditorApplication.timeSinceStartup;
        var sb = new StringBuilder("{\"key\":" + J(Key));
        if (_scene != null)
        {
            if (!string.IsNullOrEmpty(_scene.WorldId)) sb.Append(",\"vrchat_world_id\":" + J(_scene.WorldId));
            sb.Append($",\"scene\":{{\"beacons\":{_scene.Beacons},\"rooms\":{_scene.RoomCount},\"room_problems\":{_scene.RoomProblems.Count},\"screens\":{_scene.Screens},\"version\":{J(PackageVersion())}}}");
        }
        sb.Append('}');
        Post("/v1/editor/status", sb.ToString(), (code, body) =>
        {
            _checking = false; _problemCode = code;
            if (code == 200) { _status = JsonUtility.FromJson<StatusReply>(body); _problem = Problem.None; }
            else if (code == 401) { _status = null; _problem = Problem.BadKey; }
            else _problem = code == 0 ? Problem.Offline : Problem.ServerError;
        });
    }

    // ── drawing ──
    static readonly Color Purple = new Color(0.616f, 0.361f, 1f), Good = new Color(0.149f, 0.761f, 0.506f),
                          Warn = new Color(1f, 0.702f, 0.361f), Bad = new Color(0.941f, 0.322f, 0.353f), Dim = new Color(1, 1, 1, 0.3f);
    GUIStyle _h, _wrap, _small, _mono;

    void Styles()
    {
        if (_h != null) return;
        _h = new GUIStyle(EditorStyles.boldLabel) { fontSize = 13, margin = new RectOffset(4, 4, 14, 6) };
        _wrap = new GUIStyle(EditorStyles.label) { wordWrap = true, richText = true };
        _small = new GUIStyle(EditorStyles.miniLabel) { wordWrap = true, richText = true };
        _mono = new GUIStyle(EditorStyles.label) { font = EditorStyles.miniFont, richText = true };
    }

    void OnGUI()
    {
        Styles();
        EditorGUI.DrawRect(new Rect(0, 0, position.width, 3), Purple);
        GUILayout.Space(8);
        EditorGUILayout.BeginHorizontal();
        GUILayout.Label("VRCAnalytics", new GUIStyle(EditorStyles.boldLabel) { fontSize = 16 });
        GUILayout.FlexibleSpace();
        GUILayout.Label("beacon " + PackageVersion(), EditorStyles.miniLabel);
        EditorGUILayout.EndHorizontal();

        if (!OnLiveServer)
            Box(Warn, "<b>Testing server:</b> " + ApiBase + "\nEvery world you build on this computer reports there. Switch back before you publish for real.",
                "Use the live server", () => { VRCAnalyticsMenu.SaveKey(Key, VRCAnalyticsMenu.DefaultApiBase); _lastStatusAt = -999; });

        _scroll = EditorGUILayout.BeginScrollView(_scroll);
        DrawStatus();
        DrawKey();
        DrawRoomTest();
        EditorGUILayout.EndScrollView();

        GUILayout.FlexibleSpace();
        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("Open dashboard")) Application.OpenURL(DashboardUrl);
        if (GUILayout.Button("Docs")) Application.OpenURL("https://vrcanalytics.com/docs/unity-setup");
        if (GUILayout.Button("Check again")) { _lastStatusAt = -999; _lastSceneAt = -999; }
        EditorGUILayout.EndHorizontal();
        GUILayout.Space(6);
    }

    // Beacon · Rooms · Screen · Link
    void DrawStatus()
    {
        GUILayout.Label("Status", _h);
        var s = _scene;
        if (s == null) { Row(Dim, EditorApplication.isPlaying ? "Status is read outside Play mode." : "Reading the scene…"); return; }

        // beacon
        if (s.Beacons == 0) Row(Bad, "<b>Beacon:</b> not in this scene, so this world counts nothing.", "Add beacon", VRCAnalyticsMenu.AddBeacon);
        else if (s.Beacons > 1) Row(Bad, $"<b>Beacon:</b> {s.Beacons} in this scene. Every visit would count {s.Beacons} times: delete all but one.", "Select all", () => Selection.objects = s.BeaconObjects);
        else Row(Good, "<b>Beacon:</b> ready.", "Select", () => Selection.activeGameObject = s.BeaconObjects[0]);

        // rooms
        if (!s.HasRooms) Row(Dim, "<b>Rooms:</b> not set up in this scene. Optional: they show where people go in your world.", "Add rooms", VRCAnalyticsMenu.AddZoneHeatmap);
        else if (s.RoomProblems.Count == 0) Row(Good, $"<b>Rooms:</b> {s.RoomCount} ready.", "Select", () => Selection.activeGameObject = s.RoomsObject);
        else
        {
            Row(Warn, $"<b>Rooms:</b> {s.RoomCount} ready, {s.RoomProblems.Count} to fix:");
            foreach (var (msg, go) in s.RoomProblems) Row(Warn, msg, go != null ? "Select" : null, go != null ? (Action)(() => { Selection.activeGameObject = go; EditorGUIUtility.PingObject(go); }) : null, indent: true);
        }

        // stats screen
        if (s.Screens > 0) Row(Good, s.Screens == 1 ? "<b>Screen:</b> ready. It shows live stats in VRChat." : $"<b>Screen:</b> {s.Screens} ready.", "Add another", AddScreenMenu);
        else Row(Dim, "<b>Screen:</b> not set up in this scene. Optional: shows visitors this world's stats.", "Add screen", AddScreenMenu);

        // link: key + world on the server
        if (string.IsNullOrEmpty(Key)) { Row(Warn, "<b>Link:</b> no key yet. Paste the key of this world below (dashboard: ⋯ → Show setup key)."); return; }
        switch (_problem)
        {
            case Problem.BadKey:
                Row(Bad, "<b>Link:</b> this key isn't valid any more. It was replaced or its world was deleted. On the dashboard: ⋯ → Show setup key, and paste it here.", "Change key", BeginKeyEdit); return;
            case Problem.Offline:
                Row(Warn, "<b>Link:</b> can't reach " + ApiBase + ". Check your internet" + (OnLiveServer ? "" : ", and that your test server or tunnel is running") + ". Building and uploading still work."); return;
            case Problem.ServerError:
                Row(Warn, $"<b>Link:</b> the server answered {_problemCode}. Try again in a minute."); return;
        }
        if (_status?.world == null) { Row(Dim, "<b>Link:</b> " + (_checking ? "checking…" : "not checked yet.")); return; }

        var w = _status.world;
        var name = string.IsNullOrEmpty(w.name) ? "your world" : Esc(w.name);
        var last = string.IsNullOrEmpty(w.last_beacon_at) ? "no visits yet" : "last beacon " + Ago(ParseTime(w.last_beacon_at));
        switch (_status.link)
        {
            case "linked": Row(Good, $"<b>Link:</b> {name} · {StateWord(w.status)} · {last}."); break;
            case "will_link": Row(Warn, $"<b>Link:</b> the key is for {name}. Your next Build & Test or Build & Publish links this scene to it."); break;
            case "no_id": Row(Warn, "<b>Link:</b> this scene hasn't been uploaded to VRChat yet, so it has no world ID. Upload it once (Private is fine); the next build links it."); break;
            case "other_world":
                Row(Bad, $"<b>Link:</b> this key belongs to a different world ({w.vrchat_world_id}). Open the dashboard, pick this world (or add it), and copy its key.", "Dashboard", () => Application.OpenURL(DashboardUrl)); break;
            case "taken":
                Row(Bad, $"<b>Link:</b> another VRCAnalytics account already linked {s.WorldId}. If it's yours, use that account's key; if not, contact support@vrcanalytics.com."); break;
            default: Row(Dim, "<b>Link:</b> " + name + "."); break;
        }
    }

    static void AddScreenMenu()
    {
        var m = new GenericMenu();
        m.AddItem(new GUIContent("Wide (16:9), 1.6 m"), false, VRCAnalyticsScreenBuilder.AddWide);
        m.AddItem(new GUIContent("Square (1:1), 0.9 m"), false, VRCAnalyticsScreenBuilder.AddSquare);
        m.ShowAsContext();
    }

    void BeginKeyEdit() { _editingKey = true; _keyDraft = ""; _serverDraft = ApiBase; }

    void DrawKey()
    {
        GUILayout.Label("Setup key", _h);
        if (string.IsNullOrEmpty(Key) || _editingKey)
        {
            GUILayout.Label("The key of this world from your dashboard. It stays on this computer and is never put into your world.", _small);
            _keyDraft = EditorGUILayout.TextField(_keyDraft);
            _showServer = EditorGUILayout.Foldout(_showServer, "Server (only for testing)", true);
            if (_showServer) _serverDraft = EditorGUILayout.TextField(string.IsNullOrEmpty(_serverDraft) ? ApiBase : _serverDraft);
            EditorGUILayout.BeginHorizontal();
            GUI.enabled = _keyDraft.Trim().Length >= 8;
            if (GUILayout.Button("Save key", GUILayout.Width(110)))
            {
                VRCAnalyticsMenu.SaveKey(_keyDraft, _showServer && !string.IsNullOrWhiteSpace(_serverDraft) ? _serverDraft : ApiBase);
                _editingKey = false; _status = null; _problem = Problem.None; _lastStatusAt = -999; GUI.FocusControl(null);
            }
            GUI.enabled = true;
            if (_editingKey && GUILayout.Button("Cancel", GUILayout.Width(80))) { _editingKey = false; GUI.FocusControl(null); }
            EditorGUILayout.EndHorizontal();
            return;
        }
        EditorGUILayout.BeginHorizontal();
        GUILayout.Label(Mask(Key), _mono);
        GUILayout.FlexibleSpace();
        if (GUILayout.Button("Change", GUILayout.Width(80))) BeginKeyEdit();
        EditorGUILayout.EndHorizontal();
    }

    void DrawRoomTest()
    {
        GUILayout.Label("Test rooms", _h);
        if (VRCAnalyticsPlayMode.RoomTestRunning)
        {
            var inside = VRCAnalyticsPlayMode.RoomsInside.ToArray();
            Row(inside.Length > 0 ? Good : Dim, inside.Length > 0 ? "You're in: <b>" + Esc(string.Join(", ", inside)) + "</b>" : "Walk into a room. The Console says when you enter and leave.");
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(VRCAnalyticsPlayMode.BoxesShown ? "Hide room boxes" : "Show room boxes")) VRCAnalyticsPlayMode.BoxesShown = !VRCAnalyticsPlayMode.BoxesShown;
            if (GUILayout.Button("Stop")) EditorApplication.isPlaying = false;
            EditorGUILayout.EndHorizontal();
            GUILayout.Label("Shift+Alt+R shows or hides the boxes (Scene and Game view). Nothing is sent to VRCAnalytics.", _small);
            return;
        }
        if (EditorApplication.isPlaying) { GUILayout.Label("Stop Play mode to start a room test.", _small); return; }
        if (_scene == null || !_scene.HasRooms || _scene.RoomCount == 0) { GUILayout.Label("Add rooms to test them here.", _small); return; }
        GUILayout.Label("Starts Play mode with the Client Simulator. Walk around: the Console says when you enter and leave each room, and the boxes show where each room ends. Only on this computer.", _wrap);
        if (GUILayout.Button("Test rooms in Play mode", GUILayout.Height(26)))
            VRCAnalyticsPlayMode.StartRoomTest(_scene.RoomPaths);
    }

    // ── small drawing helpers: a square status mark, text, optional button ──
    void Row(Color c, string text, string button = null, Action click = null, bool indent = false)
    {
        EditorGUILayout.BeginHorizontal();
        if (indent) GUILayout.Space(14);
        var r = GUILayoutUtility.GetRect(10, 10, GUILayout.Width(10), GUILayout.Height(16));
        EditorGUI.DrawRect(new Rect(r.x + 1, r.y + 5, 7, 7), c);
        GUILayout.Label(text, _wrap);
        if (button != null && click != null && GUILayout.Button(button, GUILayout.Width(96))) click();
        EditorGUILayout.EndHorizontal();
    }

    void Box(Color c, string text, string button, Action click)
    {
        GUILayout.Space(4);
        var r = EditorGUILayout.BeginVertical(EditorStyles.helpBox);
        EditorGUI.DrawRect(new Rect(r.x, r.y, 3, r.height), c);
        GUILayout.Label(text, _wrap);
        if (button != null && GUILayout.Button(button, GUILayout.Width(160))) click();
        EditorGUILayout.EndVertical();
        GUILayout.Space(4);
    }

    // ── words ──
    static string StateWord(string s) => s == "active" ? "live" : s == "pending" ? "waiting for its first beacon" : s == "deleted_on_vrchat" ? "removed from VRChat" : s == "unlisted" ? "unlisted on VRChat" : s;
    static string Mask(string k) => k.Length > 7 ? k.Substring(0, 7) + "…" : k;
    static string Esc(string s) => (s ?? "").Replace("<", "‹").Replace(">", "›");
    static DateTime ParseTime(string iso) =>
        DateTime.TryParse(iso, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t : DateTime.MinValue;
    static string Ago(DateTime utc)
    {
        var s = (DateTime.UtcNow - utc).TotalSeconds;
        if (s < 60) return "just now";
        if (s < 3600) return $"{(int)(s / 60)} min ago";
        if (s < 86400) return $"{(int)(s / 3600)} h ago";
        return $"{(int)(s / 86400)} days ago";
    }
    static string PackageVersion()
    {
        var info = UnityEditor.PackageManager.PackageInfo.FindForAssetPath("Packages/com.vrcanalytics.beacon/package.json");
        return info != null ? info.version : "?";
    }

    // ── what's in the open scene ──
    class SceneReport
    {
        public int Beacons; public GameObject[] BeaconObjects = new GameObject[0];
        public string WorldId;
        public bool HasRooms; public int RoomCount; public GameObject RoomsObject;
        public List<string> RoomPaths = new List<string>();
        public List<(string, GameObject)> RoomProblems = new List<(string, GameObject)>();
        public int Screens;

        public static SceneReport Build()
        {
            var r = new SceneReport();
            var beaconScript = VRCAnalyticsMenu.LoadBeaconScript();
            var zoneScript = VRCAnalyticsMenu.LoadZoneBeaconScript();
            var screenScript = FindScript("VRCAnalyticsScreen"); // the stats screen (later version)
            var all = UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None);
            MonoScript Of(MonoBehaviour m) => m == null ? null : MonoScript.FromMonoBehaviour(m);

            r.BeaconObjects = beaconScript == null ? new GameObject[0] : all.Where(m => Of(m) == beaconScript).Select(m => m.gameObject).ToArray();
            r.Beacons = r.BeaconObjects.Length;
            r.Screens = screenScript == null ? 0 : all.Count(m => Of(m) == screenScript);

            var pm = UnityEngine.Object.FindObjectsByType<PipelineManager>(FindObjectsSortMode.None).FirstOrDefault();
            r.WorldId = pm != null && !string.IsNullOrEmpty(pm.blueprintId) ? pm.blueprintId : null;

            var zb = zoneScript == null ? null : all.FirstOrDefault(m => Of(m) == zoneScript);
            if (zb == null) return r;
            r.HasRooms = true; r.RoomsObject = zb.gameObject;
            var zones = zb.GetType().GetField("zones", BindingFlags.Public | BindingFlags.Instance)?.GetValue(zb) as GameObject[];
            if (zones == null || zones.Length == 0)
            {
                r.RoomProblems.Add(("No rooms in the list yet: drag GameObjects with a Box Collider into the Zones list on \"" + zb.gameObject.name + "\".", zb.gameObject));
                return r;
            }
            var names = new HashSet<string>();
            foreach (var z in zones)
            {
                if (z == null) { r.RoomProblems.Add(("The Zones list has an empty slot. Remove it or drag a room into it.", zb.gameObject)); continue; }
                var col = z.GetComponent<Collider>();
                bool ok = true;
                if (col == null) { r.RoomProblems.Add(($"\"{z.name}\" has no collider, so it's skipped. Add a Box Collider and size it to the room.", z)); ok = false; }
                else if (!(col is BoxCollider)) r.RoomProblems.Add(($"\"{z.name}\" uses a {col.GetType().Name}. Rooms are measured as boxes, so a Box Collider matches what you see.", z));
                if (col != null && Quaternion.Angle(z.transform.rotation, Quaternion.identity) > 0.5f)
                    r.RoomProblems.Add(($"\"{z.name}\" is rotated. Rooms are measured as unrotated boxes, so its corners count a little wide. Test it with Test rooms.", z));
                if (!names.Add(z.name)) { r.RoomProblems.Add(($"Two rooms are called \"{z.name}\". Rename one: names must be unique, so the second is skipped.", z)); ok = false; }
                if (ok) { r.RoomCount++; r.RoomPaths.Add(PathOf(z.transform)); }
            }
            return r;
        }

        static MonoScript FindScript(string name)
        {
            // exact file name: "VRCAnalyticsScreen" must not match "VRCAnalyticsScreenBuilder"
            foreach (var g in AssetDatabase.FindAssets(name + " t:MonoScript"))
            {
                var p = AssetDatabase.GUIDToAssetPath(g);
                if (System.IO.Path.GetFileNameWithoutExtension(p) == name) return AssetDatabase.LoadAssetAtPath<MonoScript>(p);
            }
            return null;
        }

        static string PathOf(Transform t) => t.parent == null ? "/" + t.name : PathOf(t.parent) + "/" + t.name;
    }
}
