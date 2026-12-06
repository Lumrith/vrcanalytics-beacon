using TMPro;
using UdonSharp;
using UnityEngine;
using UnityEngine.UI;
using VRC.SDK3.Data;
using VRC.SDK3.StringLoading;
using VRC.SDKBase;
using VRC.Udon.Common.Interfaces;

// ── VRCAnalytics Stats Screen (1.3.0) ──────────────────────────────
// Shows a few general numbers about the world: players inside now, visits this week, all
// visits since the world joined VRCAnalytics, and the last 24 hours.
//
// Loading: one player (the object's owner) loads /v1/screen every 5 minutes and shares the
// reply with everyone through a synced string, so only one player per instance needs
// "Allow Untrusted URLs". If the owner can't load it, they say so and another player who can
// takes over. The screen does nothing per frame: it redraws when new numbers arrive and
// refreshes "updated N min ago" once a minute.
//
// Built by VRCAnalytics → Manager → Add screen; the URL is baked by the build hook, like the
// beacon's (only the world ID, never a key). Never rename or remove serialized fields.
// ──────────────────────────────────────────────────────────────────
[AddComponentMenu("VRCAnalytics/Stats Screen")]
[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
public class VRCAnalyticsScreen : UdonSharpBehaviour
{
    [Header("━━ VRCAnalytics Stats Screen ━━━━━━━━━━━")]
    [Tooltip("Wide screens show the change on last week and the busiest hour; square ones keep it short.")]
    public bool wide = true;

    [Header("Parts (set up by VRCAnalytics → Add screen)")]
    public TextMeshProUGUI nameText;
    public TextMeshProUGUI nowText, nowLabel;
    public TextMeshProUGUI weekText, weekLabel;
    public TextMeshProUGUI totalText, totalLabel;
    public TextMeshProUGUI peakText, updatedText;
    public TextMeshProUGUI stateText, stateSubText;
    public GameObject numbersRoot, stateRoot;
    public RectTransform barsArea;
    public Image[] bars;
    public Color barColor = new Color(0.616f, 0.361f, 1f, 0.45f);
    public Color barNowColor = new Color(0.616f, 0.361f, 1f, 1f);
    public Color barEmptyColor = new Color(0.925f, 0.902f, 0.961f, 0.10f);

    [HideInInspector] public VRCUrl _screenUrl; // baked by the build hook

    [UdonSynced] private string _data = "";        // the last good reply, shared with everyone
    [UdonSynced] private bool _ownerFailed;         // the owner can't load it (untrusted URLs off)
    private bool _triedSelf, _loading;
    private const float RefreshSec = 300f;

    private string[] Months = { "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December" };

    void Start()
    {
        ShowState("Loading world stats…", "", true);
        if (!HasUrl())
        {
            // Unity's Play mode, or a scene that hasn't been built for VRChat: the address is
            // only added while building, so nothing is loaded here.
            ShowState("Live stats show here in VRChat.", "", false);
            return;
        }
        if (Networking.IsOwner(gameObject)) SendCustomEventDelayedSeconds(nameof(Load), 3f);
        SendCustomEventDelayedSeconds(nameof(Tick), 60f);
    }

    private bool HasUrl() => _screenUrl != null && !string.IsNullOrEmpty(_screenUrl.Get());

    // ── loading (owner, or a player taking over) ──
    public void Load()
    {
        if (!HasUrl() || _loading) return;
        _loading = true;
        VRCStringDownloader.LoadUrl(_screenUrl, (IUdonEventReceiver)this);
    }

    public void LoadAgain()
    {
        if (Networking.IsOwner(gameObject)) Load();
    }

    public override void OnStringLoadSuccess(IVRCStringDownload result)
    {
        _loading = false;
        string json = result.Result;
        if (json == null || json.Length > 8000 || !VRCJson.TryDeserializeFromJson(json, out DataToken parsed) || parsed.TokenType != TokenType.DataDictionary)
        {
            Retry();
            return;
        }
        if (!Networking.IsOwner(gameObject)) Networking.SetOwner(Networking.LocalPlayer, gameObject);
        _data = json;
        _ownerFailed = false;
        RequestSerialization();
        Render();
        SendCustomEventDelayedSeconds(nameof(LoadAgain), RefreshSec);
    }

    public override void OnStringLoadError(IVRCStringDownload result)
    {
        _loading = false;
        if (!Networking.IsOwner(gameObject)) return; // a take-over attempt that didn't work: stay quiet
        _ownerFailed = true;
        RequestSerialization();
        if (string.IsNullOrEmpty(_data)) ShowUntrusted();
        Retry();
    }

    private void Retry() { if (Networking.IsOwner(gameObject)) SendCustomEventDelayedSeconds(nameof(LoadAgain), RefreshSec); }

    public override void OnDeserialization()
    {
        if (!string.IsNullOrEmpty(_data)) Render();
        else if (_ownerFailed) ShowUntrusted();
        // the owner can't load it: one try from here, at a random moment so not everyone asks at once
        if (_ownerFailed && !_triedSelf && HasUrl())
        {
            _triedSelf = true;
            SendCustomEventDelayedSeconds(nameof(TryTakeOver), Random.Range(1f, 15f));
        }
    }

    public void TryTakeOver()
    {
        if (_ownerFailed && !Networking.IsOwner(gameObject)) Load();
    }

    public override void OnOwnershipTransferred(VRCPlayerApi player)
    {
        // the owner left: the new owner keeps it fresh
        if (player != null && player.isLocal && HasUrl()) SendCustomEventDelayedSeconds(nameof(Load), 2f);
    }

    public void Tick()
    {
        if (!string.IsNullOrEmpty(_data)) SetUpdated();
        SendCustomEventDelayedSeconds(nameof(Tick), 60f);
    }

    // ── drawing ──
    private void ShowUntrusted()
    {
        ShowState("Stats need one player with Allow Untrusted URLs on.",
            "It's in VRChat's settings. When anyone here turns it on, everyone sees the stats.", false);
    }

    private void ShowState(string title, string sub, bool emptyBars)
    {
        if (numbersRoot != null) numbersRoot.SetActive(false);
        if (stateRoot != null) stateRoot.SetActive(true);
        if (stateText != null) stateText.text = title;
        if (stateSubText != null) stateSubText.text = sub;
        if (barsArea != null) barsArea.gameObject.SetActive(emptyBars);
        if (emptyBars) for (int i = 0; i < Count(); i++) SetBar(i, 0.3f, barEmptyColor);
        if (updatedText != null) updatedText.text = "";
    }

    private void Render()
    {
        if (!VRCJson.TryDeserializeFromJson(_data, out DataToken root) || root.TokenType != TokenType.DataDictionary) return;
        DataDictionary d = root.DataDictionary;

        string name = Str(d, "name");
        if (nameText != null && name.Length > 0) nameText.text = name;

        string state = Str(d, "state");
        if (state == "hidden") { ShowState("The creator has hidden this world's stats.", "", false); return; }
        if (state != "ok") { ShowState("No visits counted yet.", "The stats fill in after the first visits.", false); return; }

        if (numbersRoot != null) numbersRoot.SetActive(true);
        if (stateRoot != null) stateRoot.SetActive(false);
        if (barsArea != null) barsArea.gameObject.SetActive(true);

        int now = Num(d, "now"), week = Num(d, "week"), prev = Num(d, "week_prev"), total = Num(d, "total");
        if (nowText != null) nowText.text = Group(now);
        if (nowLabel != null) nowLabel.text = now == 1 ? "player in this world right now" : "players in this world right now";
        if (weekText != null) weekText.text = Group(week);
        if (weekLabel != null)
        {
            string change = "";
            if (wide && prev > 0)
            {
                int pct = Mathf.RoundToInt((week - prev) * 100f / prev);
                change = pct >= 0 ? " · <color=#26c281>+" + pct + "%</color>" : " · <color=#ffb35c>" + pct + "%</color>";
            }
            weekLabel.text = (week == 1 ? "visit this week" : "visits this week") + change;
        }
        if (totalText != null) totalText.text = Group(total);
        if (totalLabel != null) totalLabel.text = (wide ? "visits since " : "since ") + MonthYear(Num(d, "since"));

        // the last 24 hours, oldest first; the current hour is the bright one
        int max = 1, peakAt = 0, peak = 0;
        DataList h = null;
        if (d.TryGetValue("h", out DataToken ht) && ht.TokenType == TokenType.DataList) h = ht.DataList;
        int n = h == null ? 0 : h.Count;
        for (int i = 0; i < n; i++) { int v = (int)h[i].Number; if (v > max) max = v; if (v >= peak) { peak = v; peakAt = i; } }
        for (int i = 0; i < Count(); i++)
        {
            int idx = n - Count() + i;
            float v = idx >= 0 && idx < n ? (float)h[idx].Number : 0f;
            SetBar(i, Mathf.Max(0.04f, v / max), i == Count() - 1 ? barNowColor : barColor);
        }
        if (peakText != null)
            peakText.text = peak > 0 ? "busiest: " + peak + " at " + LocalHour(Num(d, "h0") + peakAt * 3600) : "";
        SetUpdated();
    }

    private void SetUpdated()
    {
        if (updatedText == null || !VRCJson.TryDeserializeFromJson(_data, out DataToken root) || root.TokenType != TokenType.DataDictionary) return;
        int t = Num(root.DataDictionary, "t");
        int mins = Mathf.Max(0, (UnixNow() - t) / 60);
        updatedText.text = mins < 1 ? "Updated just now" : mins == 1 ? "Updated 1 min ago" : "Updated " + mins + " min ago";
    }

    private int Count() => bars == null ? 0 : bars.Length;

    private void SetBar(int i, float frac, Color c)
    {
        Image b = bars[i];
        if (b == null) return;
        b.color = c;
        RectTransform rt = b.rectTransform;
        rt.anchorMax = new Vector2(rt.anchorMax.x, Mathf.Clamp01(frac));
    }

    // ── small helpers (plain maths: no date APIs needed) ──
    private string Str(DataDictionary d, string k) =>
        d.TryGetValue(k, out DataToken v) && v.TokenType == TokenType.String ? v.String : "";

    private int Num(DataDictionary d, string k)
    {
        if (!d.TryGetValue(k, out DataToken v)) return 0;
        return v.TokenType == TokenType.Double ? (int)v.Double : v.TokenType == TokenType.Int ? v.Int : v.TokenType == TokenType.Long ? (int)v.Long : 0;
    }

    // 12940 -> "12,940"
    private string Group(int v)
    {
        string s = Mathf.Abs(v).ToString(), o = "";
        for (int i = 0; i < s.Length; i++) { if (i > 0 && (s.Length - i) % 3 == 0) o += ","; o += s[i]; }
        return v < 0 ? "-" + o : o;
    }

    private int UnixNow()
    {
        System.DateTime u = System.DateTime.UtcNow;
        return DaysFromCivil(u.Year, u.Month, u.Day) * 86400 + u.Hour * 3600 + u.Minute * 60 + u.Second;
    }

    // the viewer's own time zone, from their clock: local minus UTC, in minutes
    private int LocalOffsetMinutes()
    {
        System.DateTime l = System.DateTime.Now, u = System.DateTime.UtcNow;
        int diff = (DaysFromCivil(l.Year, l.Month, l.Day) - DaysFromCivil(u.Year, u.Month, u.Day)) * 1440 + (l.Hour - u.Hour) * 60 + (l.Minute - u.Minute);
        return Mathf.RoundToInt(diff / 15f) * 15;
    }

    private string LocalHour(int unix)
    {
        int m = ((unix / 60 + LocalOffsetMinutes()) % 1440 + 1440) % 1440;
        int hh = m / 60, mm = m % 60;
        return (hh < 10 ? "0" : "") + hh + ":" + (mm < 10 ? "0" : "") + mm;
    }

    private string MonthYear(int unix)
    {
        int z = unix / 86400 + 719468, era = (z >= 0 ? z : z - 146096) / 146097;
        int doe = z - era * 146097, yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;
        int doy = doe - (365 * yoe + yoe / 4 - yoe / 100), mp = (5 * doy + 2) / 153;
        int month = mp < 10 ? mp + 3 : mp - 9, year = yoe + era * 400 + (month <= 2 ? 1 : 0);
        return Months[month - 1] + " " + year;
    }

    private int DaysFromCivil(int y, int m, int d)
    {
        y -= m <= 2 ? 1 : 0;
        int era = (y >= 0 ? y : y - 399) / 400, yoe = y - era * 400;
        int doy = (153 * (m + (m > 2 ? -3 : 9)) + 2) / 5 + d - 1, doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
        return era * 146097 + doe - 719468;
    }
}
