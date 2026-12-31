using System.Runtime.InteropServices;
using System.Text.Json;

namespace NetInfo.Services;

/// <summary>Var felet låg vid ett avbrott eller en period med hög svarstid.</summary>
public enum OutageWhere
{
    /// <summary>Datorn tappade nätverket helt (Wi-Fi frånkopplat eller kabeln ute).</summary>
    Computer,
    /// <summary>Routern svarade inte – oftast Wi-Fi-signalen eller routern själv.</summary>
    Router,
    /// <summary>Routern svarade men inte internet – oftast hos operatören.</summary>
    Internet,
}

/// <summary>En händelse i avbrottsloggen: ett avbrott eller en period med hög svarstid.</summary>
public sealed class OutageEvent
{
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public OutageWhere Where { get; set; }
    /// <summary>True = helt avbrott, false = hög svarstid (det "hackar").</summary>
    public bool IsOutage { get; set; }
    /// <summary>Wi-Fi-signalen i dBm när det hände (null vid kabel eller om den inte kunde läsas).</summary>
    public int? Rssi { get; set; }
    public double? WorstMs { get; set; }

    public TimeSpan Duration => End - Start;
}

/// <summary>En minut i loggen – det som ritas i grafen.</summary>
public sealed class OutageMinute
{
    public DateTime Time { get; set; }
    public double? RouterMs { get; set; }
    public double? InternetMs { get; set; }
    public double? InternetMax { get; set; }
    /// <summary>Andel prov utan svar från internet (0–1).</summary>
    public double Loss { get; set; }
    public int? Rssi { get; set; }
}

/// <summary>En bevakning från start till stopp.</summary>
public sealed class OutageSession
{
    public DateTime Start { get; set; }
    public DateTime? End { get; set; }
    public string Network { get; set; } = "";
    public bool IsWifi { get; set; }
    public int Samples { get; set; }
    public int RouterLost { get; set; }
    public int InternetLost { get; set; }
    public List<OutageEvent> Events { get; set; } = [];
    public List<OutageMinute> Minutes { get; set; } = [];

    public TimeSpan Length => (End ?? DateTime.Now) - Start;
}

/// <summary>
/// Bevakar anslutningen i bakgrunden: varannan sekund pingas routern och två adresser på internet
/// (Cloudflare 1.1.1.1 och Google 8.8.8.8 – svarar någon av dem fungerar internet). Avbrott och perioder
/// med hög svarstid sparas med klockslag, och programmet räknar ut om felet låg i datorn, Wi-Fi/routern
/// eller hos operatören. Fortsätter när man byter sida och håller datorn vaken medan den pågår.
///
/// Logiken:
///   routern svarar inte                    → felet ligger i Wi-Fi-signalen eller routern
///   routern svarar men inte internet       → felet ligger hos operatören (eller i routerns internetdel)
///   datorn har inget nät alls              → Wi-Fi tappades eller kabeln är ute
/// Ett avbrott räknas först efter två missade prov i rad (4 sekunder), så att ett enstaka tappat
/// paket inte syns som ett avbrott.
/// </summary>
public static class OutageMonitor
{
    public const int IntervalMs = 2000;
    /// <summary>Svarstid mot internet som räknas som hög (märks i spel och videosamtal).</summary>
    public const double HighInternetMs = 150;
    /// <summary>Svarstid mot routern som räknas som hög (i ett friskt hemnät ligger den under 10 ms).</summary>
    public const double HighRouterMs = 60;

    private static readonly string[] InternetHosts = ["1.1.1.1", "8.8.8.8"];
    private static readonly string FilePath = Path.Combine(AppInfo.DataFolder, "avbrottslogg.json");

    private static CancellationTokenSource? _cts;
    private static List<OutageSession>? _history;

    /// <summary>Pågående (eller senaste) bevakning.</summary>
    public static OutageSession? Current { get; private set; }
    public static bool IsRunning => _cts is not null;
    public static DateTime? StopAt { get; private set; }

    /// <summary>Senaste provet (för livevisningen).</summary>
    public static (double? RouterMs, double? InternetMs, int? Rssi, bool Connected) Last { get; private set; }

    /// <summary>Något ändrades – anropas på UI-tråden.</summary>
    public static event Action? Changed;

    /// <summary>Sparade bevakningar, nyaste först (högst 15).</summary>
    public static List<OutageSession> History => _history ??= Load();

    public static void Start(TimeSpan? duration)
    {
        if (IsRunning) return;
        var id = NetworkIdentity.Current();
        Current = new OutageSession
        {
            Start = DateTime.Now,
            Network = id?.Name ?? L.T("Okänt nät", "Unknown network"),
            IsWifi = id?.IsWifi ?? false,
        };
        StopAt = duration is { } d ? DateTime.Now + d : null;
        _cts = new CancellationTokenSource();
        KeepAwake(true);
        var ui = SynchronizationContext.Current;
        _ = Task.Run(() => RunAsync(Current, ui, _cts.Token));
        Changed?.Invoke();
    }

    public static void Stop()
    {
        if (_cts is null) return;
        _cts.Cancel();
        _cts = null;
        KeepAwake(false);
        if (Current is { } s)
        {
            lock (s)
            {
                s.End = DateTime.Now;
                CloseOpenEvent(s);
            }
            History.RemoveAll(h => h.Start == s.Start);
            History.Insert(0, s);
            while (History.Count > 15) History.RemoveAt(History.Count - 1);
            Save();
        }
        StopAt = null;
        Changed?.Invoke();
    }

    public static void ClearHistory()
    {
        History.Clear();
        Save();
        Changed?.Invoke();
    }

    /// <summary>Kopior av listorna, säkra att läsa medan bevakningen pågår.</summary>
    public static List<OutageEvent> EventsOf(OutageSession s) { lock (s) return s.Events.ToList(); }
    public static List<OutageMinute> MinutesOf(OutageSession s) { lock (s) return s.Minutes.ToList(); }

    // ---------------------------------------------------------------- Mätningen

    private static OutageEvent? _open;
    private static int _routerMiss, _internetMiss, _slowRouter, _slowInternet;

    private static async Task RunAsync(OutageSession s, SynchronizationContext? ui, CancellationToken ct)
    {
        _open = null;
        _routerMiss = _internetMiss = _slowRouter = _slowInternet = 0;
        var minute = new List<(double? R, double? I, int? Rssi)>();
        DateTime minuteStart = Truncate(DateTime.Now);
        int? rssi = null;
        int tick = 0;

        while (!ct.IsCancellationRequested)
        {
            var started = DateTime.Now;
            try
            {
                var gw = NetworkInfoService.GetDefaultGateway();
                bool connected = gw is not null;

                // Wi-Fi-signalen var tionde sekund räcker.
                if (s.IsWifi && tick++ % 5 == 0)
                {
                    try { rssi = WlanService.ReadCurrentConnection().Connection?.Rssi; } catch { rssi = null; }
                }

                double? routerMs = null, internetMs = null;
                if (connected)
                {
                    var routerTask = PingService.PingAsync(gw!, 1500, ct: ct);
                    var netTasks = InternetHosts.Select(h => PingService.PingAsync(h, 1500, ct: ct)).ToArray();
                    var r = await routerTask;
                    var nets = await Task.WhenAll(netTasks);
                    routerMs = r.Success ? r.RoundtripMs : null;
                    internetMs = nets.Where(n => n.Success).Select(n => n.RoundtripMs).Min();
                }

                lock (s)
                {
                    s.Samples++;
                    if (routerMs is null) s.RouterLost++;
                    if (internetMs is null) s.InternetLost++;
                    Classify(s, connected, routerMs, internetMs, rssi);
                }

                // Sammanfatta per minut för grafen.
                var now = DateTime.Now;
                if (Truncate(now) != minuteStart && minute.Count > 0)
                {
                    lock (s) s.Minutes.Add(Summarize(minuteStart, minute));
                    minute.Clear();
                    minuteStart = Truncate(now);
                }
                minute.Add((routerMs, internetMs, rssi));

                Last = (routerMs, internetMs, rssi, connected);
                if (StopAt is { } stop && now >= stop)
                {
                    if (minute.Count > 0) lock (s) s.Minutes.Add(Summarize(minuteStart, minute));
                    Post(ui, Stop);
                    return;
                }
                Post(ui, () => Changed?.Invoke());

                // Spara då och då, så att loggen finns kvar om datorn startas om.
                if (s.Samples % 60 == 0) Post(ui, SaveRunning);
            }
            catch (OperationCanceledException) { break; }
            catch { /* ett misslyckat prov stoppar inte bevakningen */ }

            var wait = IntervalMs - (int)(DateTime.Now - started).TotalMilliseconds;
            try { await Task.Delay(Math.Max(200, wait), ct); } catch (OperationCanceledException) { break; }
        }
        if (minute.Count > 0) lock (s) s.Minutes.Add(Summarize(minuteStart, minute));
    }

    private static void Classify(OutageSession s, bool connected, double? routerMs, double? internetMs, int? rssi)
    {
        var now = DateTime.Now;
        _routerMiss = routerMs is null ? _routerMiss + 1 : 0;
        _internetMiss = internetMs is null ? _internetMiss + 1 : 0;
        _slowRouter = routerMs is > HighRouterMs ? _slowRouter + 1 : 0;
        _slowInternet = internetMs is > HighInternetMs ? _slowInternet + 1 : 0;

        // Vad är läget just nu? Avbrott går före hög svarstid, och felet närmast datorn går först.
        (OutageWhere Where, bool Outage)? state = null;
        if (!connected && _internetMiss >= 2) state = (OutageWhere.Computer, true);
        else if (_routerMiss >= 2 && _internetMiss >= 2) state = (OutageWhere.Router, true);
        else if (_internetMiss >= 2) state = (OutageWhere.Internet, true);
        else if (_slowRouter >= 3) state = (OutageWhere.Router, false);
        else if (_slowInternet >= 3) state = (OutageWhere.Internet, false);

        double? worst = internetMs ?? routerMs;
        if (state is null)
        {
            // Läget är bra igen – avsluta en pågående händelse när ett prov har gått bra.
            if (_open is not null && _routerMiss == 0 && _internetMiss == 0) CloseOpenEvent(s);
            return;
        }

        if (_open is not null && (_open.Where != state.Value.Where || _open.IsOutage != state.Value.Outage))
        {
            // Ett avbrott som blir "bara långsamt" (eller tvärtom) blir en ny händelse.
            CloseOpenEvent(s);
        }
        if (_open is null)
        {
            // Händelsen började när de missade/långsamma proven började.
            int back = state.Value.Outage ? Math.Max(_internetMiss, _routerMiss) : Math.Max(_slowRouter, _slowInternet);
            _open = new OutageEvent
            {
                Start = now - TimeSpan.FromMilliseconds(IntervalMs * Math.Max(0, back - 1)),
                End = now,
                Where = state.Value.Where,
                IsOutage = state.Value.Outage,
                Rssi = rssi,
            };
            s.Events.Add(_open);
        }
        _open.End = now;
        if (rssi is not null) _open.Rssi = _open.Rssi is { } r ? Math.Min(r, rssi.Value) : rssi;
        if (!state.Value.Outage && worst is not null) _open.WorstMs = Math.Max(_open.WorstMs ?? 0, worst.Value);
    }

    private static void CloseOpenEvent(OutageSession s)
    {
        if (_open is null) return;
        _open.End = DateTime.Now;
        _open = null;
    }

    private static OutageMinute Summarize(DateTime time, List<(double? R, double? I, int? Rssi)> samples)
    {
        var r = samples.Where(x => x.R is not null).Select(x => x.R!.Value).ToList();
        var i = samples.Where(x => x.I is not null).Select(x => x.I!.Value).ToList();
        var w = samples.Where(x => x.Rssi is not null).Select(x => x.Rssi!.Value).ToList();
        return new OutageMinute
        {
            Time = time,
            RouterMs = r.Count > 0 ? Math.Round(r.Average(), 1) : null,
            InternetMs = i.Count > 0 ? Math.Round(i.Average(), 1) : null,
            InternetMax = i.Count > 0 ? i.Max() : null,
            Loss = 1 - i.Count / (double)samples.Count,
            Rssi = w.Count > 0 ? (int)Math.Round(w.Average()) : null,
        };
    }

    private static DateTime Truncate(DateTime t) => new(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0);

    private static void Post(SynchronizationContext? ui, Action a)
    {
        if (ui is null) a(); else ui.Post(_ => a(), null);
    }

    // ---------------------------------------------------------------- Slutsats

    /// <summary>En sammanfattning i klartext: hur gick det och var låg felet?</summary>
    public static (string Title, string Text, int Level) Conclusion(OutageSession s)
    {
        var events = EventsOf(s);
        var outages = events.Where(e => e.IsOutage).ToList();
        var slow = events.Where(e => !e.IsOutage).ToList();
        var length = Format(s.Length);

        if (s.Samples < 15)
            return (L.T("För kort mätning", "Measurement too short"), L.T("Låt bevakningen gå minst några minuter – helst en hel kväll – för att fånga problem som kommer och går.", "Let the monitoring run for at least a few minutes – preferably a whole evening – to catch problems that come and go."), 0);

        if (events.Count == 0)
            return (L.T("Inga avbrott", "No outages"), L.T($"Anslutningen fungerade hela tiden under {length}. Svarstiden var jämn både till routern och ut på internet.", $"The connection worked the whole time during {length}. The response time was even both to the router and out on the internet."), 0);

        var downtime = TimeSpan.FromSeconds(outages.Sum(e => e.Duration.TotalSeconds));
        string Count(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";
        var title = outages.Count > 0
            ? L.T($"{Count(outages.Count, "avbrott", "avbrott")} på {length} (sammanlagt {Format(downtime)})", $"{Count(outages.Count, "outage", "outages")} in {length} ({Format(downtime)} in total)")
            : L.T($"Inga avbrott, men {Count(slow.Count, "period", "perioder")} med hög svarstid", $"No outages, but {Count(slow.Count, "period", "periods")} with a high response time");

        // Vilken del av kedjan står för mest tid?
        var byWhere = events.GroupBy(e => e.Where)
            .Select(g => (Where: g.Key, Seconds: g.Sum(e => e.Duration.TotalSeconds + (e.IsOutage ? 30 : 0))))
            .OrderByDescending(x => x.Seconds).First().Where;

        var rssis = events.Where(e => e.Rssi is not null).Select(e => e.Rssi!.Value).ToList();
        int? worstRssi = rssis.Count > 0 ? rssis.Min() : null;
        string text = byWhere switch
        {
            OutageWhere.Computer =>
                L.T("Datorn tappade nätverket helt. Är den ansluten via Wi-Fi tappade den kontakten med routern – oftast för att signalen är svag eller för att ", "The computer lost the network completely. If it is connected via Wi-Fi, it lost contact with the router – usually because the signal is weak or because ") +
                L.T("datorns energisparläge stänger av Wi-Fi-kortet. Prova att sätta datorn närmare routern, eller stäng av energisparläget för Wi-Fi-kortet i Enhetshanteraren.", "the computer's power saving turns off the Wi-Fi adapter. Try moving the computer closer to the router, or turn off power saving for the Wi-Fi adapter in Device Manager."),
            OutageWhere.Router when s.IsWifi =>
                (worstRssi is < -70
                    ? L.T($"Felet låg mellan datorn och routern, och Wi-Fi-signalen var svag ({worstRssi} dBm) när det hände. Flytta närmare routern, flytta routern mer centralt eller lägg till en mesh-nod – se Täckningskartan. ", $"The fault was between the computer and the router, and the Wi-Fi signal was weak ({worstRssi} dBm) when it happened. Move closer to the router, move the router to a more central place or add a mesh node – see the Coverage map. ")
                    : L.T("Felet låg mellan datorn och routern, trots att signalen var hyfsad. Det kan vara störningar från grannarnas nät (byt kanal – se Närliggande nät) eller att routern hänger sig. ", "The fault was between the computer and the router, even though the signal was decent. It may be interference from your neighbors' networks (change channel – see Nearby networks) or the router freezing. ")) +
                L.T("Startar du om routern och problemet försvinner en tid är routern trolig boven.", "If you restart the router and the problem goes away for a while, the router is the likely culprit."),
            OutageWhere.Router =>
                L.T("Felet låg mellan datorn och routern, trots att datorn sitter med kabel. Prova en annan nätverkskabel och en annan port i routern, och starta om routern.", "The fault was between the computer and the router, even though the computer is connected by cable. Try another network cable and another port on the router, and restart the router."),
            _ =>
                L.T("Routern svarade, men internet gjorde det inte. Felet ligger alltså utanför ditt hem – hos operatören, i fibern eller i modemet. ", "The router responded, but the internet did not. The fault is therefore outside your home – at your provider, in the fiber or in the modem. ") +
                L.T("Spara rapporten (som PDF) och skicka den till operatören: klockslagen visar exakt när det hände.", "Save the report (as PDF) and send it to your provider: the times show exactly when it happened."),
        };
        // Fanns det fel på flera ställen? Nämn de andra också.
        var others = events.Where(e => e.Where != byWhere).GroupBy(e => e.Where).ToList();
        if (others.Count > 0)
            text += L.T(" Dessutom ", " In addition, ") + string.Join(L.T(" och ", " and "), others.Select(g =>
            {
                var times = g.Count() == 1 ? L.T("1 gång", "once") : L.T($"{g.Count()} gånger", $"{g.Count()} times");
                return g.Key switch
                {
                    OutageWhere.Computer => L.T($"tappade datorn nätet {times}", $"the computer lost the network {times}"),
                    OutageWhere.Router => L.T($"låg felet {times} mellan datorn och routern", $"the fault was between the computer and the router {times}"),
                    _ => L.T($"låg felet {times} hos operatören", $"the fault was at your provider {times}"),
                };
            })) + ".";
        int level = outages.Count > 0 ? 2 : 1;
        return (title, text, level);
    }

    public static string WhereText(OutageWhere w, bool wifi) => w switch
    {
        OutageWhere.Computer => wifi ? L.T("Datorn tappade Wi-Fi", "The computer lost Wi-Fi") : L.T("Datorn tappade nätet", "The computer lost the network"),
        OutageWhere.Router => wifi ? L.T("Wi-Fi / routern", "Wi-Fi / the router") : L.T("Kabeln / routern", "The cable / the router"),
        _ => L.T("Internet / operatören", "The internet / your provider"),
    };

    public static string Format(TimeSpan t) =>
        t.TotalSeconds < 60 ? $"{Math.Max(1, (int)t.TotalSeconds)} s"
        : t.TotalMinutes < 60 ? $"{(int)t.TotalMinutes} min {t.Seconds} s"
        : $"{(int)t.TotalHours} h {t.Minutes} min";

    // ---------------------------------------------------------------- Lagring

    private static void SaveRunning()
    {
        if (Current is not { } s || !IsRunning) return;
        // Spara en kopia av den pågående bevakningen som "avbruten" – ersätts när den stoppas.
        string json;
        lock (s) json = JsonSerializer.Serialize(s);
        var copy = JsonSerializer.Deserialize<OutageSession>(json)!;
        copy.End = DateTime.Now;
        History.RemoveAll(h => h.Start == s.Start);
        History.Insert(0, copy);
        Save();
    }

    private static void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(History)); }
        catch { /* inte kritiskt */ }
    }

    private static List<OutageSession> Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<List<OutageSession>>(File.ReadAllText(FilePath)) ?? [];
        }
        catch { /* börja om */ }
        return [];
    }

    // ---------------------------------------------------------------- Håll datorn vaken

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);

    private const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x00000001;

    /// <summary>Hindrar viloläge medan bevakningen pågår (skärmen får släckas).</summary>
    private static void KeepAwake(bool on)
    {
        try
        {
            // Anropet gäller tråden det görs från – därför alltid från UI-tråden (Start/Stop).
            SetThreadExecutionState(on ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED : ES_CONTINUOUS);
        }
        catch { /* inte kritiskt */ }
    }
}
