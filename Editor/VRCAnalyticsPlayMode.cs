using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.SDKBase;
using VRC.Udon;

// ── Play mode in Unity is local only ───────────────────────────────
// 1. Nothing reaches VRCAnalytics from Play mode. The VRChat SDK makes real web requests in
//    the editor, so a scene holding beacon addresses (built with 1.2.0, or before the build
//    hook removes them) would otherwise count Play sessions as real visits. On entering Play
//    mode every beacon address in the temporary play copy of the scene is emptied. The saved
//    scene isn't touched.
// 2. Room test (VRCAnalytics window → Test rooms): walk around with the Client Simulator; the
//    Console says when you enter and leave each room, and the room boxes are drawn in the Scene
//    and Game views (toggle: VRCAnalytics → Show/Hide Room Boxes, Shift+Alt+R). Editor only.
// ──────────────────────────────────────────────────────────────────
[InitializeOnLoad]
public static class VRCAnalyticsPlayMode
{
    const string TestFlag = "VRCAnalytics.RoomTest";        // SessionState: room test requested
    const string PathsKey = "VRCAnalytics.RoomTestPaths";   // SessionState: room object paths
    const string BoxesKey = "VRCAnalytics.RoomBoxes";       // EditorPrefs: boxes shown

    static readonly string[] UrlFields = { "_joinUrls", "_leaveUrls", "_fpsUrls", "_zoneEnterUrls", "_zoneExitUrls" };

    // room test state (play mode only)
    class Room { public string Name; public Collider Col; public bool Inside; public double Since; }
    static List<Room> _rooms;
    static Material _lineMat;

    public static bool RoomTestRunning => EditorApplication.isPlaying && SessionState.GetBool(TestFlag, false);
    public static bool BoxesShown { get => EditorPrefs.GetBool(BoxesKey, true); set { EditorPrefs.SetBool(BoxesKey, value); SceneView.RepaintAll(); } }
    public static IEnumerable<string> RoomsInside => _rooms == null ? Enumerable.Empty<string>() : _rooms.Where(r => r.Inside).Select(r => r.Name);

    static VRCAnalyticsPlayMode()
    {
        EditorApplication.playModeStateChanged += OnPlayModeChanged;
        EditorApplication.update += Tick;
        SceneView.duringSceneGui += DrawSceneBoxes;
        Camera.onPostRender += DrawGameBoxes;
    }

    // Starts Play mode with the room test on. paths = the room objects' hierarchy paths.
    public static void StartRoomTest(IEnumerable<string> roomPaths)
    {
        SessionState.SetBool(TestFlag, true);
        SessionState.SetString(PathsKey, string.Join("\n", roomPaths));
        EditorApplication.isPlaying = true;
    }

    [MenuItem("VRCAnalytics/Show or Hide Room Boxes #&r", false, 30)]
    static void ToggleBoxes() => BoxesShown = !BoxesShown;

    static void OnPlayModeChanged(PlayModeStateChange s)
    {
        if (s == PlayModeStateChange.EnteredPlayMode)
        {
            Silence();
            if (SessionState.GetBool(TestFlag, false)) BeginRoomTest();
        }
        else if (s == PlayModeStateChange.ExitingPlayMode && _rooms != null)
        {
            foreach (var r in _rooms.Where(r => r.Inside))
                Debug.Log($"[VRCAnalytics] Room test: left \"{r.Name}\" after {Secs(r)} (Play mode stopped)");
            Debug.Log("[VRCAnalytics] Room test finished. Nothing was sent to VRCAnalytics.");
        }
        else if (s == PlayModeStateChange.EnteredEditMode)
        {
            SessionState.SetBool(TestFlag, false);
            _rooms = null;
        }
    }

    // Empty every beacon address in the play copy of the scene.
    static void Silence()
    {
        int n = 0;
        foreach (var ub in Object.FindObjectsByType<UdonBehaviour>(FindObjectsSortMode.None))
        {
            foreach (var f in UrlFields)
            {
                try
                {
                    if (ub.GetProgramVariableType(f) == null) continue;
                    ub.SetProgramVariable(f, new VRCUrl[0]);
                    n++;
                }
                catch { /* program not loaded yet or variable missing: nothing to send either way */ }
            }
        }
        // the stats screen's single address
        foreach (var ub in Object.FindObjectsByType<UdonBehaviour>(FindObjectsSortMode.None))
        {
            try { if (ub.GetProgramVariableType("_screenUrl") == typeof(VRCUrl)) { ub.SetProgramVariable("_screenUrl", new VRCUrl("")); n++; } }
            catch { }
        }
        if (n > 0) Debug.Log("[VRCAnalytics] Play mode: the beacon stays quiet here. Nothing is sent to VRCAnalytics from Unity.");
    }

    static void BeginRoomTest()
    {
        _rooms = new List<Room>();
        foreach (var path in SessionState.GetString(PathsKey, "").Split('\n').Where(p => p.Length > 0))
        {
            var go = GameObject.Find(path);
            var col = go != null ? go.GetComponent<Collider>() : null;
            if (col == null) { Debug.LogWarning($"[VRCAnalytics] Room test: \"{path}\" has no collider, so it isn't tested."); continue; }
            _rooms.Add(new Room { Name = go.name, Col = col });
        }
        Debug.Log(_rooms.Count == 0
            ? "[VRCAnalytics] Room test: no rooms with a collider to test."
            : $"[VRCAnalytics] Room test: walk around. Testing {_rooms.Count} room(s): {string.Join(", ", _rooms.Select(r => r.Name))}. Shift+Alt+R shows or hides the boxes.");
    }

    static void Tick()
    {
        if (!RoomTestRunning || _rooms == null) return;
        var lp = Networking.LocalPlayer;
        if (lp == null || !Utilities.IsValid(lp)) return;
        var pos = lp.GetPosition();
        double now = EditorApplication.timeSinceStartup;
        bool changed = false;
        foreach (var r in _rooms)
        {
            if (r.Col == null) continue;
            // same test the beacon uses in VRChat: the collider's unrotated box contains the player's feet
            bool inside = r.Col.bounds.Contains(pos);
            if (inside == r.Inside) continue;
            changed = true;
            if (inside) { r.Inside = true; r.Since = now; Debug.Log($"[VRCAnalytics] Room test: entered \"{r.Name}\""); }
            else { Debug.Log($"[VRCAnalytics] Room test: left \"{r.Name}\" after {Secs(r)}"); r.Inside = false; }
        }
        if (changed) SceneView.RepaintAll();
    }

    static string Secs(Room r) => $"{(int)(EditorApplication.timeSinceStartup - r.Since)} s";

    // ── boxes ──
    static readonly Color Out = new Color(0.616f, 0.361f, 1f, 0.9f), In = new Color(0.149f, 0.761f, 0.506f, 1f);

    static void DrawSceneBoxes(SceneView view)
    {
        if (!RoomTestRunning || !BoxesShown || _rooms == null) return;
        foreach (var r in _rooms)
        {
            if (r.Col == null) continue;
            var b = r.Col.bounds;
            Handles.color = r.Inside ? In : Out;
            Edges(b, (p, q) => Handles.DrawAAPolyLine(r.Inside ? 5f : 3f, p, q));
            Handles.Label(b.center + Vector3.up * b.extents.y, r.Inside ? r.Name + "  (you're here)" : r.Name, EditorStyles.whiteBoldLabel);
        }
    }

    static void DrawGameBoxes(Camera cam)
    {
        if (!RoomTestRunning || !BoxesShown || _rooms == null || cam.cameraType != CameraType.Game) return;
        if (_lineMat == null)
        {
            _lineMat = new Material(Shader.Find("Hidden/Internal-Colored")) { hideFlags = HideFlags.HideAndDontSave };
            _lineMat.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
        }
        _lineMat.SetPass(0);
        GL.PushMatrix();
        GL.Begin(GL.LINES);
        foreach (var r in _rooms)
        {
            if (r.Col == null) continue;
            GL.Color(r.Inside ? In : Out);
            Edges(r.Col.bounds, (p, q) => { GL.Vertex(p); GL.Vertex(q); });
        }
        GL.End();
        GL.PopMatrix();
    }

    static void Edges(Bounds b, System.Action<Vector3, Vector3> line)
    {
        Vector3 mn = b.min, mx = b.max;
        var c = new[]
        {
            new Vector3(mn.x, mn.y, mn.z), new Vector3(mx.x, mn.y, mn.z), new Vector3(mx.x, mn.y, mx.z), new Vector3(mn.x, mn.y, mx.z),
            new Vector3(mn.x, mx.y, mn.z), new Vector3(mx.x, mx.y, mn.z), new Vector3(mx.x, mx.y, mx.z), new Vector3(mn.x, mx.y, mx.z),
        };
        for (int i = 0; i < 4; i++) { line(c[i], c[(i + 1) % 4]); line(c[i + 4], c[(i + 1) % 4 + 4]); line(c[i], c[i + 4]); }
    }
}
