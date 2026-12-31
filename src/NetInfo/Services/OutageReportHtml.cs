using System.Globalization;
using System.Net;
using System.Text;

namespace NetInfo.Services;

/// <summary>
/// Avbrottsloggen som en fristående HTML-sida, i samma stil som diagnosrapporten (<see cref="ReportHtml"/>).
/// Öppnas i webbläsaren och kan skrivas ut eller sparas som PDF (Skriv ut → Spara som PDF) – bra att
/// bifoga till operatören. Grafen ritas som SVG, så den blir skarp även i PDF:en.
/// </summary>
public static class OutageReportHtml
{
    private static CultureInfo Culture => L.Culture;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Build(OutageSession s)
    {
        static string E(string? t) => WebUtility.HtmlEncode(t ?? "");
        var events = OutageMonitor.EventsOf(s).OrderBy(e => e.Start).ToList();
        var minutes = OutageMonitor.MinutesOf(s);
        var end = s.End ?? DateTime.Now;
        var (title, text, level) = OutageMonitor.Conclusion(s);
        string color = level switch { 0 => "#059669", 1 => "#d97706", _ => "#dc2626" };
        int outages = events.Count(e => e.IsOutage);
        string Pct(int lost) => s.Samples == 0 ? "–" : (100.0 * (s.Samples - lost) / s.Samples).ToString("0.#", Culture) + " %";

        var sb = new StringBuilder();
        sb.Append($$"""
<!doctype html>
<html lang="{{L.T("sv", "en")}}">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>NetInfo – {{L.T("avbrottslogg", "outage log")}} {{s.Start.ToString("yyyy-MM-dd HH:mm", Culture)}}</title>
<style>
  :root { --text:#0f172a; --muted:#475569; --line:#e2e8f0; --bg:#f8fafc; --card:#fff;
          --good:#059669; --warn:#d97706; --bad:#dc2626; --accent:#7c6cf0; --accent2:#5b8def; }
  * { box-sizing:border-box; }
  body { margin:0; background:var(--bg); color:var(--text); font:15px/1.55 "Segoe UI", system-ui, sans-serif; }
  .wrap { max-width:960px; margin:0 auto; padding:32px 20px 48px; }
  header { display:flex; justify-content:space-between; align-items:flex-end; gap:16px; flex-wrap:wrap; border-bottom:3px solid var(--accent); padding-bottom:14px; }
  h1 { margin:0; font-size:28px; } h1 span { color:var(--accent); }
  h2 { font-size:18px; margin:28px 0 10px; }
  .muted { color:var(--muted); }
  .card { background:var(--card); border:1px solid var(--line); border-radius:12px; padding:18px; }
  .tiles { display:grid; grid-template-columns:repeat(4,1fr); gap:10px; margin-top:22px; }
  .tile { background:var(--card); border:1px solid var(--line); border-radius:12px; padding:12px 14px; }
  .tile .t { font-size:11px; font-weight:700; letter-spacing:.04em; color:var(--muted); text-transform:uppercase; }
  .tile .v { font-size:22px; font-weight:600; margin-top:4px; }
  .verdict { margin-top:14px; border-left:6px solid {{color}}; }
  .verdict b { display:block; font-size:17px; color:{{color}}; }
  .verdict p { margin:6px 0 0; }
  .legend { display:flex; gap:16px; flex-wrap:wrap; font-size:13px; color:var(--muted); margin-top:8px; }
  .legend i { display:inline-block; width:14px; height:10px; border-radius:2px; margin-right:6px; vertical-align:middle; }
  table { width:100%; border-collapse:collapse; background:var(--card); border:1px solid var(--line); }
  td, th { padding:7px 12px; border-top:1px solid var(--line); text-align:left; font-size:14px; }
  th { background:#f1f5f9; font-size:12px; text-transform:uppercase; color:var(--muted); }
  tr { page-break-inside:avoid; }
  .dot { display:inline-block; width:9px; height:9px; border-radius:50%; margin-right:8px; }
  footer { margin-top:36px; color:var(--muted); font-size:13px; text-align:center; }
  @media (max-width:700px) { .tiles { grid-template-columns:1fr 1fr; } }
  @media print { body { background:#fff; } .wrap { padding:0; } }
</style>
</head>
<body>
<div class="wrap">
<header>
  <div><h1>Net<span>Info</span> – {{L.T("avbrottslogg", "outage log")}}</h1>
  <div class="muted">{{E(s.Network)}} · {{(s.IsWifi ? "Wi-Fi" : L.T("kabel", "cable"))}}</div></div>
  <div class="muted">{{E(s.Start.ToString(L.T("d MMMM yyyy 'kl.' HH:mm", "d MMMM yyyy 'at' HH:mm"), Culture))}} – {{E(end.ToString(end.Date == s.Start.Date ? "HH:mm" : L.T("d MMMM 'kl.' HH:mm", "d MMMM 'at' HH:mm"), Culture))}}</div>
</header>

<div class="tiles">
  <div class="tile"><div class="t">{{L.T("Bevakad tid", "Monitored time")}}</div><div class="v">{{E(OutageMonitor.Format(s.Length))}}</div></div>
  <div class="tile"><div class="t">{{L.T("Avbrott", "Outages")}}</div><div class="v" style="color:{{(outages > 0 ? "var(--bad)" : "var(--good)")}}">{{outages}}</div></div>
  <div class="tile"><div class="t">{{L.T("Routern svarade", "Router responded")}}</div><div class="v">{{Pct(s.RouterLost)}}</div></div>
  <div class="tile"><div class="t">{{L.T("Internet svarade", "Internet responded")}}</div><div class="v">{{Pct(s.InternetLost)}}</div></div>
</div>

<div class="card verdict"><b>{{E(title)}}</b><p>{{E(text)}}</p></div>

<h2>{{L.T("Svarstid per minut", "Response time per minute")}}</h2>
<div class="card">
{{Chart(minutes, events, s.Start, end)}}
<div class="legend">
  <span><i style="background:var(--accent)"></i>Internet</span>
  <span><i style="background:var(--accent2)"></i>{{L.T("Routern", "Router")}}</span>
  <span><i style="background:#e0445f;opacity:.45"></i>{{L.T("Avbrott", "Outage")}}</span>
  <span><i style="background:#d08420;opacity:.4"></i>{{L.T("Långsamt", "Slow")}}</span>
</div>
<p class="muted" style="margin:8px 0 0;font-size:13px">{{L.T("Lägre är bättre. Till routern ska det ta under 10 ms. Ut på internet är 10–40 ms normalt; över 150 ms märks det i spel och videosamtal.", "Lower is better. To the router it should take less than 10 ms. Out on the internet, 10–40 ms is normal; above 150 ms it is noticeable in games and video calls.")}}</p>
</div>

<h2>{{L.T("Händelser", "Events")}}</h2>
""");

        if (events.Count == 0)
        {
            sb.Append(L.T("<div class=\"card muted\">Inga avbrott och inga perioder med hög svarstid under bevakningen.</div>\n", "<div class=\"card muted\">No outages and no periods with a high response time during the monitoring.</div>\n"));
        }
        else
        {
            sb.Append(L.T("<table><tr><th>Start</th><th>Slut</th><th>Längd</th><th>Vad</th><th>Var låg felet?</th></tr>\n", "<table><tr><th>Start</th><th>End</th><th>Length</th><th>What</th><th>Where was the fault?</th></tr>\n"));
            foreach (var e in events)
            {
                string fmt = e.Start.Date == s.Start.Date ? "HH:mm:ss" : "d MMM HH:mm:ss";
                string what = e.IsOutage ? L.T("Avbrott", "Outage") : e.WorstMs is { } w ? L.T($"Långsamt ({w:0} ms)", $"Slow ({w:0} ms)") : L.T("Långsamt", "Slow");
                string where = OutageMonitor.WhereText(e.Where, s.IsWifi) + (e.Rssi is { } r ? $" · signal {r} dBm" : "");
                sb.Append($"<tr><td>{E(e.Start.ToString(fmt, Culture))}</td><td>{E(e.End.ToString("HH:mm:ss", Culture))}</td>" +
                          $"<td>{E(OutageMonitor.Format(e.Duration))}</td>" +
                          $"<td><span class=\"dot\" style=\"background:{(e.IsOutage ? "var(--bad)" : "var(--warn)")}\"></span>{E(what)}</td>" +
                          $"<td>{E(where)}</td></tr>\n");
            }
            sb.Append("</table>\n");
        }

        sb.Append($$"""

<h2>{{L.T("Så mättes det", "How it was measured")}}</h2>
<div class="card muted" style="font-size:14px">
{{HowMeasured(s)}}
</div>

<footer>{{L.T("Skapad med", "Created with")}} NetInfo {{E(AppInfo.DisplayVersion)}} · {{DateTime.Now.ToString("yyyy-MM-dd HH:mm", Culture)}} · {{L.T("rolfit.se/program/netinfo", "rolfit.se/program/netinfo/en.html")}}</footer>
</div>
</body>
</html>
""");
        return sb.ToString();
    }

    private static string HowMeasured(OutageSession s) => L.T(
        $"Var {OutageMonitor.IntervalMs / 1000}:e sekund skickades ett ping till routern och till två adresser på internet (Cloudflare 1.1.1.1 och Google 8.8.8.8) – svarade någon av dem räknades internet som uppe.\n" +
        $"Totalt {s.Samples.ToString("N0", Culture)} prov. Ett avbrott räknas när två prov i rad blir utan svar (cirka 4 sekunder).\n" +
        "Svarade routern men inte internet låg felet utanför hemmet; svarade inte heller routern låg felet i Wi-Fi, kabeln eller routern.",
        $"Every {OutageMonitor.IntervalMs / 1000} seconds, a ping was sent to the router and to two addresses on the internet (Cloudflare 1.1.1.1 and Google 8.8.8.8) – if either of them responded, the internet was counted as up.\n" +
        $"{s.Samples.ToString("N0", Culture)} probes in total. An outage is counted when two probes in a row get no response (about 4 seconds).\n" +
        "If the router responded but not the internet, the fault was outside the home; if the router did not respond either, the fault was in the Wi-Fi, the cable or the router.");

    /// <summary>Grafen som SVG: samma innehåll som i programmet.</summary>
    private static string Chart(List<OutageMinute> minutes, List<OutageEvent> events, DateTime from, DateTime to)
    {
        const double W = 900, H = 220, L = 46, R = 8, T = 8, B = 24;
        double pw = W - L - R, ph = H - T - B;
        if (to <= from.AddMinutes(1)) to = from.AddMinutes(1);
        double span = (to - from).TotalSeconds;
        double max = minutes.Select(m => Math.Max(m.InternetMs ?? 0, m.RouterMs ?? 0)).DefaultIfEmpty(0).Max();
        max = max <= 50 ? 50 : max <= 100 ? 100 : 200;
        string N(double v) => v.ToString("0.#", Inv);
        double X(DateTime t) => L + pw * Math.Clamp((t - from).TotalSeconds / span, 0, 1);
        double Y(double ms) => T + ph * (1 - Math.Min(ms, max) / max);

        var sb = new StringBuilder();
        sb.Append($"<svg viewBox=\"0 0 {N(W)} {N(H)}\" width=\"100%\" xmlns=\"http://www.w3.org/2000/svg\" font-family=\"Segoe UI, sans-serif\" font-size=\"11\" fill=\"#475569\">");
        foreach (var f in new[] { 0.0, 0.5, 1.0 })
        {
            double y = T + ph * (1 - f);
            sb.Append($"<line x1=\"{N(L)}\" x2=\"{N(L + pw)}\" y1=\"{N(y)}\" y2=\"{N(y)}\" stroke=\"#e2e8f0\"/>");
            sb.Append($"<text x=\"{N(L - 6)}\" y=\"{N(y + 4)}\" text-anchor=\"end\">{N(max * f)} ms</text>");
        }
        foreach (var e in events)
        {
            double x1 = X(e.Start), x2 = Math.Max(X(e.End), x1 + 2);
            sb.Append($"<rect x=\"{N(x1)}\" y=\"{N(T)}\" width=\"{N(x2 - x1)}\" height=\"{N(ph)}\" fill=\"{(e.IsOutage ? "#e0445f" : "#d08420")}\" fill-opacity=\"{(e.IsOutage ? "0.35" : "0.28")}\"/>");
        }
        string Path(Func<OutageMinute, double?> value)
        {
            var d = new StringBuilder();
            bool open = false;
            foreach (var m in minutes)
            {
                if (value(m) is not double v) { open = false; continue; }
                d.Append(open ? " L" : " M").Append(N(X(m.Time.AddSeconds(30)))).Append(' ').Append(N(Y(v)));
                open = true;
            }
            return d.ToString();
        }
        sb.Append($"<path d=\"{Path(m => m.RouterMs)}\" fill=\"none\" stroke=\"#5b8def\" stroke-width=\"1.5\" stroke-linejoin=\"round\"/>");
        sb.Append($"<path d=\"{Path(m => m.InternetMs)}\" fill=\"none\" stroke=\"#7c6cf0\" stroke-width=\"2.2\" stroke-linejoin=\"round\"/>");

        string Fmt(DateTime t) => span > 20 * 3600 ? t.ToString("ddd HH:mm", Culture) : t.ToString("HH:mm", Culture);
        sb.Append($"<text x=\"{N(L)}\" y=\"{N(H - 6)}\">{Fmt(from)}</text>");
        sb.Append($"<text x=\"{N(L + pw / 2)}\" y=\"{N(H - 6)}\" text-anchor=\"middle\">{Fmt(from.AddSeconds(span / 2))}</text>");
        sb.Append($"<text x=\"{N(L + pw)}\" y=\"{N(H - 6)}\" text-anchor=\"end\">{Fmt(to)}</text>");
        sb.Append("</svg>");
        return sb.ToString();
    }
}
