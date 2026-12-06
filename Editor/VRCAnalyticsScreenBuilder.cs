using System.IO;
using TMPro;
using UdonSharpEditor;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

// ── Builds the stats screen (VRCAnalytics → Add Stats Screen, or the Manager's button) ──
// A world-space canvas of flat rectangles and text, laid out like mockups/stats-screen.html:
// wide 1.6 × 0.9 m or square 0.9 × 0.9 m. Text uses the bundled JetBrains Mono and Inter
// (SIL OFL) with TextMeshPro's mobile shader, so it's light on Quest. In the editor it shows
// sample numbers to help with placement; in VRChat VRCAnalyticsScreen loads the real ones.
// ──────────────────────────────────────────────────────────────────
public static class VRCAnalyticsScreenBuilder
{
    const string Pkg = "Packages/com.vrcanalytics.beacon/Runtime/Screen/";
    const string Gen = "Assets/VRCAnalytics/Screen/"; // generated font assets live in the project

    static readonly Color Ground = Hex("060608"), Ink = Hex("ece6f5"), Ink2 = Hex("aaa3b8"), Ink3 = Hex("847d92"),
                          Rule = new Color(0.925f, 0.902f, 0.961f, 0.16f), Cross = new Color(0.925f, 0.902f, 0.961f, 0.5f),
                          Bar = new Color(0.616f, 0.361f, 1f, 0.45f), BarNow = Hex("9d5cff");
    static readonly int[] Sample = { 9, 6, 4, 3, 2, 2, 3, 5, 7, 9, 12, 14, 15, 17, 19, 22, 26, 31, 36, 41, 38, 33, 29, 24 };

    [MenuItem("VRCAnalytics/Add Stats Screen/Wide (16:9)", false, 3)]
    public static void AddWide() => Build(true);

    [MenuItem("VRCAnalytics/Add Stats Screen/Square (1:1)", false, 4)]
    public static void AddSquare() => Build(false);

    static TMP_FontAsset _mono, _monoMed, _sans;
    static Texture2D _logo;

    static void Build(bool wide)
    {
        if (Shader.Find("TextMeshPro/Mobile/Distance Field") == null)
        {
            if (EditorUtility.DisplayDialog("VRCAnalytics", "The stats screen uses TextMeshPro, which isn't set up in this project yet. Import its essential files now?", "Import", "Cancel"))
                EditorApplication.ExecuteMenuItem("Window/TextMeshPro/Import TMP Essential Resources");
            return;
        }
        if (!LoadAssets()) return;

        int W = wide ? 1600 : 900, H = 900;
        var root = new GameObject(wide ? "VRCAnalytics Stats Screen (wide)" : "VRCAnalytics Stats Screen (square)");
        Undo.RegisterCreatedObjectUndo(root, "Add VRCAnalytics Stats Screen");
        var rt = root.AddComponent<RectTransform>();
        var canvas = root.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        rt.sizeDelta = new Vector2(W, H);
        rt.localScale = Vector3.one * 0.001f; // 1000 px = 1 m
        var sv = SceneView.lastActiveSceneView;
        if (sv != null) { root.transform.position = sv.pivot; root.transform.rotation = Quaternion.LookRotation(Vector3.ProjectOnPlane(sv.rotation * Vector3.forward, Vector3.up).normalized + Vector3.forward * 1e-4f); }

        // frame: ground, 2 px border, crosshair corners
        Box(root, "Background", 0, 0, W, H, Ground);
        Box(root, "Border top", 0, 0, W, 2, Rule); Box(root, "Border bottom", 0, H - 2, W, 2, Rule);
        Box(root, "Border left", 0, 0, 2, H, Rule); Box(root, "Border right", W - 2, 0, 2, H, Rule);
        foreach (var (x, y) in new[] { (22, 22), (W - 40, 22), (22, H - 40), (W - 40, H - 40) })
        {
            Box(root, "Corner", x + 8, y, 2, 18, Cross);
            Box(root, "Corner", x, y + 8, 18, 2, Cross);
        }

        var screen = UdonSharpUndo.AddComponent<VRCAnalyticsScreen>(root);
        screen.wide = wide;

        var numbers = Group(root, "Numbers", W, H);
        var state = Group(root, "State", W, H);
        state.SetActive(false);

        if (wide)
        {
            screen.nameText = Text(root, "World name", "Your world", _mono, 76, Ink, 90, 64, 960, 112, TextAlignmentOptions.TopLeft, ellipsis: true);
            Logo(root, 1100, 74, 40);
            Text(root, "Brand", "Tracked by VRCAnalytics", _mono, 26, Ink, 1152, 78, 360, 40, TextAlignmentOptions.TopLeft);

            screen.nowText = Text(numbers, "Players now", "24", _mono, 230, Ink, 84, 205, 720, 250, TextAlignmentOptions.TopLeft);
            screen.nowLabel = Text(numbers, "Players now label", "players in this world right now", _sans, 32, Ink2, 90, 474, 720, 48, TextAlignmentOptions.TopLeft);
            Box(numbers, "Divider", 860, 210, 650, 2, Rule);
            screen.weekText = Text(numbers, "Visits this week", "1,284", _mono, 86, Ink, 860, 226, 650, 96, TextAlignmentOptions.TopLeft);
            screen.weekLabel = Text(numbers, "Visits this week label", "visits this week · <color=#26c281>+12%</color>", _sans, 28, Ink2, 860, 322, 650, 40, TextAlignmentOptions.TopLeft);
            Box(numbers, "Divider", 860, 384, 650, 2, Rule);
            screen.totalText = Text(numbers, "Visits total", "12,940", _mono, 86, Ink, 860, 400, 650, 96, TextAlignmentOptions.TopLeft);
            screen.totalLabel = Text(numbers, "Visits total label", "visits since March 2026", _sans, 28, Ink2, 860, 496, 650, 40, TextAlignmentOptions.TopLeft);
            Box(numbers, "Divider", 90, 562, 1420, 2, Rule);
            Text(numbers, "Chart title", "PLAYERS · LAST 24 HOURS", _monoMed, 20, Ink3, 90, 584, 700, 30, TextAlignmentOptions.TopLeft);
            screen.peakText = Text(numbers, "Busiest hour", "busiest: 41 at 21:00", _monoMed, 20, Ink3, 810, 584, 700, 30, TextAlignmentOptions.TopRight);
            Text(numbers, "Axis start", "24 h ago", _monoMed, 18, Ink3, 90, 756, 300, 26, TextAlignmentOptions.TopLeft);
            Text(numbers, "Axis middle", "12 h ago", _monoMed, 18, Ink3, 650, 756, 300, 26, TextAlignmentOptions.Top);
            Text(numbers, "Axis end", "now", _monoMed, 18, Ink3, 1210, 756, 300, 26, TextAlignmentOptions.TopRight);
            screen.updatedText = Text(root, "Updated", "Updated 3 min ago", _monoMed, 18, Ink3, 90, 812, 600, 26, TextAlignmentOptions.TopLeft);
            Text(root, "Site", "vrcanalytics.com", _monoMed, 18, Ink3, 910, 812, 600, 26, TextAlignmentOptions.TopRight);
            Bars(root, screen, 90, 624, 1420, 120, 8);

            screen.stateText = Text(state, "State", "Loading world stats…", _sans, 44, Ink, 90, 300, 1100, 120, TextAlignmentOptions.TopLeft);
            screen.stateSubText = Text(state, "State detail", "", _sans, 30, Ink2, 90, 430, 1100, 110, TextAlignmentOptions.TopLeft);
        }
        else
        {
            Logo(root, 70, 70, 40);
            Text(root, "Brand", "Tracked by VRCAnalytics", _mono, 26, Ink, 124, 74, 600, 40, TextAlignmentOptions.TopLeft);
            screen.nameText = Text(root, "World name", "Your world", _mono, 52, Ink, 70, 136, 760, 80, TextAlignmentOptions.TopLeft, ellipsis: true);

            screen.nowText = Text(numbers, "Players now", "24", _mono, 180, Ink, 64, 225, 760, 200, TextAlignmentOptions.TopLeft);
            screen.nowLabel = Text(numbers, "Players now label", "players in this world right now", _sans, 26, Ink2, 70, 432, 760, 40, TextAlignmentOptions.TopLeft);
            Box(numbers, "Divider", 70, 494, 760, 2, Rule);
            screen.weekText = Text(numbers, "Visits this week", "1,284", _mono, 46, Ink, 70, 510, 300, 56, TextAlignmentOptions.TopLeft);
            screen.weekLabel = Text(numbers, "Visits this week label", "visits this week", _sans, 21, Ink2, 70, 566, 300, 30, TextAlignmentOptions.TopLeft);
            screen.totalText = Text(numbers, "Visits total", "12,940", _mono, 46, Ink, 380, 510, 400, 56, TextAlignmentOptions.TopLeft);
            screen.totalLabel = Text(numbers, "Visits total label", "since March 2026", _sans, 21, Ink2, 380, 566, 400, 30, TextAlignmentOptions.TopLeft);
            screen.updatedText = Text(root, "Updated", "Updated 3 min ago", _monoMed, 17, Ink3, 70, 788, 450, 26, TextAlignmentOptions.TopLeft);
            Text(numbers, "Axis", "last 24 h", _monoMed, 17, Ink3, 530, 788, 300, 26, TextAlignmentOptions.TopRight);
            Bars(root, screen, 70, 640, 760, 120, 6);

            screen.stateText = Text(state, "State", "Loading world stats…", _sans, 38, Ink, 70, 280, 760, 160, TextAlignmentOptions.TopLeft);
            screen.stateSubText = Text(state, "State detail", "", _sans, 26, Ink2, 70, 450, 760, 160, TextAlignmentOptions.TopLeft);
        }

        screen.numbersRoot = numbers;
        screen.stateRoot = state;
        UdonSharpEditorUtility.CopyProxyToUdon(screen);
        EditorUtility.SetDirty(root);

        Selection.activeGameObject = root;
        EditorGUIUtility.PingObject(root);
        Debug.Log("[VRCAnalytics] Stats screen added. Place it on a wall; it shows sample numbers here and the real ones in VRChat.");
    }

    // ── assets: fonts (generated once into the project) and the logo ──
    static bool LoadAssets()
    {
        _mono = FontAsset("JetBrainsMono-ExtraBold");
        _monoMed = FontAsset("JetBrainsMono-Medium");
        _sans = FontAsset("Inter");
        _logo = AssetDatabase.LoadAssetAtPath<Texture2D>(Pkg + "logo.png");
        if (_mono && _monoMed && _sans) return true;
        EditorUtility.DisplayDialog("VRCAnalytics", "The screen's fonts couldn't be prepared. Try reimporting the VRCAnalytics package.", "OK");
        return false;
    }

    static TMP_FontAsset FontAsset(string name)
    {
        string path = Gen + name + " SDF.asset";
        var existing = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(path);
        if (existing != null) return existing;
        var font = AssetDatabase.LoadAssetAtPath<Font>(Pkg + name + ".ttf");
        if (font == null) return null;

        Directory.CreateDirectory(Gen);
        var fa = TMP_FontAsset.CreateFontAsset(font); // dynamic: any character in the font renders
        if (fa == null) return null;
        fa.name = name + " SDF";
        AssetDatabase.CreateAsset(fa, path);
        fa.atlasTexture.name = name + " Atlas";
        AssetDatabase.AddObjectToAsset(fa.atlasTexture, fa);
        var mobile = Shader.Find("TextMeshPro/Mobile/Distance Field");
        if (mobile != null) fa.material.shader = mobile; // lighter on Quest
        fa.material.name = name + " Material";
        AssetDatabase.AddObjectToAsset(fa.material, fa);
        EditorUtility.SetDirty(fa);
        AssetDatabase.SaveAssets();
        return AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(path);
    }

    // ── layout helpers: pixel coordinates from the top-left, like the mockup ──
    static RectTransform Place(GameObject go, GameObject parent, float x, float y, float w, float h)
    {
        go.transform.SetParent(parent.transform, false);
        var r = go.GetComponent<RectTransform>() ?? go.AddComponent<RectTransform>();
        r.anchorMin = r.anchorMax = new Vector2(0, 1);
        r.pivot = new Vector2(0, 1);
        r.anchoredPosition = new Vector2(x, -y);
        r.sizeDelta = new Vector2(w, h);
        return r;
    }

    static GameObject Group(GameObject parent, string name, float w, float h)
    {
        var go = new GameObject(name, typeof(RectTransform));
        Place(go, parent, 0, 0, w, h);
        return go;
    }

    static Image Box(GameObject parent, string name, float x, float y, float w, float h, Color c)
    {
        var go = new GameObject(name, typeof(RectTransform));
        Place(go, parent, x, y, w, h);
        var img = go.AddComponent<Image>();
        img.color = c;
        img.raycastTarget = false;
        return img;
    }

    static void Logo(GameObject parent, float x, float y, float size)
    {
        var go = new GameObject("Logo", typeof(RectTransform));
        Place(go, parent, x, y, size, size);
        var img = go.AddComponent<RawImage>();
        img.texture = _logo;
        img.raycastTarget = false;
    }

    static TextMeshProUGUI Text(GameObject parent, string name, string text, TMP_FontAsset font, float size, Color c,
                                float x, float y, float w, float h, TextAlignmentOptions align, bool ellipsis = false)
    {
        var go = new GameObject(name, typeof(RectTransform));
        Place(go, parent, x, y, w, h);
        var t = go.AddComponent<TextMeshProUGUI>();
        t.font = font;
        t.fontSize = size;
        t.color = c;
        t.alignment = align;
        t.richText = true;
        t.raycastTarget = false;
        t.enableWordWrapping = !ellipsis;
        t.overflowMode = ellipsis ? TextOverflowModes.Ellipsis : TextOverflowModes.Overflow;
        t.text = text;
        return t;
    }

    // 24 bars along the bottom of an area; the script sets each bar's height (its top anchor)
    static void Bars(GameObject parent, VRCAnalyticsScreen screen, float x, float y, float w, float h, float gap)
    {
        var area = new GameObject("Last 24 hours", typeof(RectTransform));
        screen.barsArea = Place(area, parent, x, y, w, h);
        screen.bars = new Image[24];
        float bw = (w - gap * 23) / 24f;
        int max = 0; foreach (var v in Sample) max = Mathf.Max(max, v);
        for (int i = 0; i < 24; i++)
        {
            var go = new GameObject("Hour " + (i + 1), typeof(RectTransform));
            go.transform.SetParent(area.transform, false);
            var r = go.GetComponent<RectTransform>();
            float x0 = i * (bw + gap) / w, x1 = (i * (bw + gap) + bw) / w;
            r.anchorMin = new Vector2(x0, 0);
            r.anchorMax = new Vector2(x1, Mathf.Max(0.04f, Sample[i] / (float)max));
            r.offsetMin = r.offsetMax = Vector2.zero;
            var img = go.AddComponent<Image>();
            img.color = i == 23 ? BarNow : Bar;
            img.raycastTarget = false;
            screen.bars[i] = img;
        }
    }

    static Color Hex(string h) { ColorUtility.TryParseHtmlString("#" + h, out var c); return c; }
}
