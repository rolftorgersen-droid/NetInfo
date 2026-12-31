using System.Globalization;
using System.Net;
using System.Text;
using NetInfo.Infrastructure;

namespace NetInfo.Services;

/// <summary>
/// Diagnosrapport som en fristående HTML-sida. Öppnas i webbläsaren och kan skrivas ut eller sparas
/// som PDF (Skriv ut → Microsoft Print to PDF).
/// </summary>
public static class ReportHtml
{
    private static CultureInfo Culture => L.Culture;

    public static string Build(DiagnosisResult r)
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        string color = r.Score >= 85 ? "#059669" : r.Score >= 65 ? "#0891b2" : r.Score >= 45 ? "#d97706" : "#dc2626";

        var sb = new StringBuilder();
        sb.Append($$"""
<!doctype html>
<html lang="{{L.T("sv", "en")}}">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>NetInfo – {{L.T("nätverksrapport", "network report")}} {{r.When.ToString("yyyy-MM-dd HH:mm", Culture)}}</title>
<style>
  :root { --text:#0f172a; --muted:#475569; --line:#e2e8f0; --bg:#f8fafc; --card:#fff;
          --good:#059669; --info:#0891b2; --warn:#d97706; --bad:#dc2626; }
  * { box-sizing:border-box; }
  body { margin:0; background:var(--bg); color:var(--text); font:15px/1.55 "Segoe UI", system-ui, sans-serif; }
  .wrap { max-width:960px; margin:0 auto; padding:32px 20px 48px; }
  header { display:flex; justify-content:space-between; align-items:flex-end; gap:16px; flex-wrap:wrap; border-bottom:3px solid #3b82f6; padding-bottom:14px; }
  h1 { margin:0; font-size:28px; } h1 span { color:#3b82f6; }
  h2 { font-size:18px; margin:30px 0 10px; }
  .muted { color:var(--muted); }
  .top { display:grid; grid-template-columns:180px 1fr; gap:16px; margin-top:22px; }
  .card { background:var(--card); border:1px solid var(--line); border-radius:12px; padding:18px; }
  .score { text-align:center; }
  .score b { display:block; font-size:52px; line-height:1; color:{{color}}; }
  .chain { display:grid; grid-template-columns:repeat(5,1fr); gap:8px; }
  .seg { background:var(--card); border:1px solid var(--line); border-top:4px solid var(--line); border-radius:10px; padding:10px 12px; font-size:13.5px; }
  .seg .t { font-size:11px; font-weight:700; letter-spacing:.04em; color:var(--muted); text-transform:uppercase; }
  .seg .v { font-weight:600; margin-top:4px; }
  .seg.Good { border-top-color:var(--good); } .seg.Info { border-top-color:var(--info); }
  .seg.Warning { border-top-color:var(--warn); } .seg.Problem { border-top-color:var(--bad); }
  .seg.bn { outline:2px solid var(--warn); }
  .f { background:var(--card); border:1px solid var(--line); border-left:5px solid var(--line); border-radius:10px; padding:12px 16px; margin:8px 0; page-break-inside:avoid; }
  .f.Good { border-left-color:var(--good); } .f.Info { border-left-color:var(--info); }
  .f.Warning { border-left-color:var(--warn); } .f.Problem { border-left-color:var(--bad); }
  .f .a { font-size:11px; font-weight:700; color:var(--muted); text-transform:uppercase; margin-right:8px; }
  .f p { margin:4px 0 0; color:var(--muted); }
  .f .adv { margin-top:8px; padding:8px 12px; background:#fef3c7; border-radius:8px; color:#78350f; }
  table { width:100%; border-collapse:collapse; background:var(--card); border:1px solid var(--line); border-radius:10px; overflow:hidden; }
  td, th { padding:7px 12px; border-top:1px solid var(--line); text-align:left; vertical-align:top; font-size:14px; }
  tr:first-child td, tr:first-child th { border-top:0; }
  td:first-child { color:var(--muted); width:34%; }
  th { background:#f1f5f9; font-size:12px; text-transform:uppercase; color:var(--muted); }
  footer { margin-top:36px; color:var(--muted); font-size:13px; text-align:center; }
  @media (max-width:700px) { .top { grid-template-columns:1fr; } .chain { grid-template-columns:1fr; } }
  @media print { body { background:#fff; } .wrap { padding:0; } }
</style>
</head>
<body>
<div class="wrap">
<header>
  <div><h1>Net<span>Info</span> – {{L.T("nätverksrapport", "network report")}}</h1>
  <div class="muted">{{E(r.Facts.FirstOrDefault(f => f.Label == DiagnosisService.NetworkLabel).Value)}}</div></div>
  <div class="muted">{{r.When.ToString(L.T("d MMMM yyyy 'kl.' HH:mm", "d MMMM yyyy 'at' HH:mm"), Culture)}}</div>
</header>
<div class="top">
  <div class="card score"><b>{{r.Score}}</b><span class="muted">{{L.T("av 100", "out of 100")}}</span><div style="margin-top:6px;font-weight:600">{{E(r.Verdict)}}</div></div>
  <div class="card"><div class="muted" style="font-size:12px;font-weight:700;text-transform:uppercase">{{L.T("Flaskhals", "Bottleneck")}}</div><div style="font-size:16px;margin-top:6px">{{E(r.Bottleneck)}}</div></div>
</div>
""");

        if (r.Segments.Count > 0)
        {
            sb.Append(L.T("<h2>Vägen ut på internet</h2><div class=\"chain\">", "<h2>The way out to the internet</h2><div class=\"chain\">"));
            foreach (var s in r.Segments)
                sb.Append(L.T($"<div class=\"seg {s.Status}{(s.IsBottleneck ? " bn" : "")}\"><div class=\"t\">{E(s.Title)}{(s.IsBottleneck ? " · flaskhals" : "")}</div><div class=\"v\">{E(s.Value)}</div><div class=\"muted\">{E(s.Sub)}</div></div>", $"<div class=\"seg {s.Status}{(s.IsBottleneck ? " bn" : "")}\"><div class=\"t\">{E(s.Title)}{(s.IsBottleneck ? " · bottleneck" : "")}</div><div class=\"v\">{E(s.Value)}</div><div class=\"muted\">{E(s.Sub)}</div></div>"));
            sb.Append("</div>");
        }

        sb.Append(L.T("<h2>Fynd och förslag</h2>", "<h2>Findings and suggestions</h2>"));
        foreach (var f in r.Findings)
        {
            sb.Append($"<div class=\"f {f.Severity}\"><span class=\"a\">{E(f.Area)}</span><b>{E(f.Title)}</b><p>{E(f.Detail)}</p>");
            if (f.Advice is not null) sb.Append($"<div class=\"adv\">→ {E(f.Advice)}</div>");
            sb.Append("</div>");
        }

        sb.Append(L.T("<h2>Mätvärden</h2><table>", "<h2>Measurements</h2><table>"));
        foreach (var (label, value) in r.Facts)
            sb.Append($"<tr><td>{E(label)}</td><td>{E(value)}</td></tr>");
        sb.Append("</table>");

        if (r.History is { } h)
        {
            var past = HistoryStore.ForNetwork(h.NetworkKey).Where(e => e.When < r.When.AddSeconds(-5)).Take(10).ToList();
            if (past.Count > 0)
            {
                sb.Append(L.T("<h2>Tidigare mätningar på samma nät</h2><table><tr><th>Datum</th><th>Betyg</th><th>Ned/upp Mbit/s</th><th>Router</th><th>Internet</th><th>Signal</th></tr>", "<h2>Earlier measurements on the same network</h2><table><tr><th>Date</th><th>Score</th><th>Down/up Mbit/s</th><th>Router</th><th>Internet</th><th>Signal</th></tr>"));
                foreach (var e in past)
                    sb.Append($"<tr><td>{e.When.ToString("yyyy-MM-dd HH:mm", Culture)}</td><td>{(e.SpeedOnly ? "–" : e.Score.ToString())}</td><td>{(e.DownMbps is null ? "–" : $"{Format.Mbps(e.DownMbps.Value)} / {Format.Mbps(e.UpMbps ?? 0)}")}</td><td>{Format.Ms(e.RouterMs)}</td><td>{Format.Ms(e.InternetMs)}</td><td>{(e.Rssi is null ? "–" : $"{e.Rssi} dBm")}</td></tr>");
                sb.Append("</table>");
            }
        }

        sb.Append(L.T($"<footer>Skapad med NetInfo {E(AppInfo.Version)} · <a href=\"{AppInfo.DownloadPage}\">{AppInfo.DownloadPage}</a></footer></div></body></html>", $"<footer>Created with NetInfo {E(AppInfo.Version)} · <a href=\"{AppInfo.DownloadPage}\">{AppInfo.DownloadPage}</a></footer></div></body></html>"));
        return sb.ToString();
    }
}
