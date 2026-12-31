using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NetInfo.Services;

/// <summary>
/// Utbyte med webbversionen på rolfit.se/tackning/. En karta blir en enda JSON-fil med planritningen
/// (som JPEG i base64), mätpunkterna, NetInfos förslag och mobilens mätningar. Formatet läses av app.js på webben.
/// </summary>
public static class HeatmapWeb
{
    public const string Format = "netinfo-tackningskarta";
    public const string WebUrl = "https://rolfit.se/tackning/";
    private const double BlankW = 1200, BlankH = 800;

    // ------------------------------------------------------------------ Export

    public static string Export(HeatProject p, IEnumerable<(string Title, string Text)> advice, PlacementAdvice? placement, MeshAdvice? mesh)
    {
        string? image = null;
        double w = BlankW, h = BlankH;
        if (HeatmapStore.ImagePath(p) is { } path)
        {
            try { (image, w, h) = EncodeImage(path); }
            catch { /* skicka utan bild */ }
        }

        var own = HeatmapMath.OwnSsid(p);
        var points = new JsonArray();
        foreach (var pt in p.Points.OrderBy(q => q.When))
        {
            var bands = new JsonObject();
            if (pt.Networks.Count > 0 || pt.Band.Length > 0)
                foreach (var layer in new[] { HeatLayer.Band24, HeatLayer.Band5, HeatLayer.Band6 })
                    if (HeatmapMath.Value(pt, layer, own) is double v && HeatmapMath.LayerHasData(p, layer, own))
                        bands[HeatmapMath.BandOf(layer)!] = (int)Math.Round(v);
            points.Add(new JsonObject
            {
                ["id"] = pt.Id.ToString(),
                ["x"] = pt.X, ["y"] = pt.Y,
                ["name"] = pt.Name,
                ["when"] = pt.When.ToString("o"),
                ["ssid"] = pt.Ssid, ["band"] = pt.Band, ["channel"] = pt.Channel,
                ["rssi"] = pt.AvgRssi, ["min"] = pt.MinRssi, ["max"] = pt.MaxRssi,
                ["linkMbps"] = Math.Round(pt.LinkMbps),
                ["routerMs"] = pt.RouterMs is double ms ? Math.Round(ms, 1) : null,
                ["localDown"] = pt.LocalDownMbps is double d ? Math.Round(d) : null,
                ["localUp"] = pt.LocalUpMbps is double u ? Math.Round(u) : null,
                ["bands"] = bands,
            });
        }

        var mobile = new JsonArray();
        foreach (var m in p.Mobile)
            mobile.Add(new JsonObject
            {
                ["id"] = m.Id, ["x"] = m.X, ["y"] = m.Y, ["name"] = m.Name, ["when"] = m.When.ToString("o"), ["device"] = m.Device,
                ["pingMs"] = m.PingMs, ["jitterMs"] = m.JitterMs, ["downMbps"] = m.DownMbps, ["upMbps"] = m.UpMbps,
            });

        var suggestions = new JsonObject();
        if (placement is { WorthMoving: true }) suggestions["router"] = new JsonObject { ["x"] = placement.X, ["y"] = placement.Y };
        if (mesh is not null) suggestions["mesh"] = new JsonObject { ["x"] = mesh.X, ["y"] = mesh.Y };

        var adv = new JsonArray();
        foreach (var (title, text) in advice) adv.Add(new JsonObject { ["title"] = title, ["text"] = text });

        var root = new JsonObject
        {
            ["format"] = Format,
            ["version"] = 1,
            ["id"] = p.Id.ToString(),
            ["name"] = p.Name,
            ["created"] = p.Created.ToString("o"),
            ["exported"] = DateTime.Now.ToString("o"),
            ["source"] = $"{AppInfo.Name} {AppInfo.Version}",
            ["image"] = image,
            ["width"] = Math.Round(w), ["height"] = Math.Round(h),
            ["router"] = p.RouterX is double rx && p.RouterY is double ry ? new JsonObject { ["x"] = rx, ["y"] = ry } : null,
            ["ownSsid"] = own,
            ["points"] = points,
            ["mobile"] = mobile,
            ["suggestions"] = suggestions,
            ["advice"] = adv,
        };
        return root.ToJsonString();
    }

    /// <summary>Planritningen som JPEG (högst 1600 bildpunkter), så att filen går att öppna och dela i mobilen.</summary>
    private static (string DataUrl, double Width, double Height) EncodeImage(string path)
    {
        var src = new BitmapImage();
        src.BeginInit();
        src.CacheOption = BitmapCacheOption.OnLoad;
        src.UriSource = new Uri(path);
        src.EndInit();
        src.Freeze();

        double f = Math.Min(1, 1600.0 / Math.Max(src.PixelWidth, src.PixelHeight));
        BitmapSource bmp = f < 1 ? new TransformedBitmap(src, new ScaleTransform(f, f)) : src;
        // JPEG saknar genomskinlighet: lägg bilden på vit bakgrund.
        var flat = new FormatConvertedBitmap(bmp, PixelFormats.Bgr24, null, 0);
        var enc = new JpegBitmapEncoder { QualityLevel = 85 };
        enc.Frames.Add(BitmapFrame.Create(flat));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ("data:image/jpeg;base64," + Convert.ToBase64String(ms.ToArray()), bmp.PixelWidth, bmp.PixelHeight);
    }

    // ------------------------------------------------------------------ Import

    /// <summary>En inläst webbfil.</summary>
    public sealed record WebMap(Guid? Id, string Name, byte[]? Image, string? ImageExtension, double? RouterX, double? RouterY,
        string OwnSsid, List<HeatPoint> Points, List<MobilePoint> Mobile);

    public static WebMap Read(string json)
    {
        var root = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException(L.T("Filen är inte en täckningskarta.", "The file is not a coverage map."));
        if ((string?)root["format"] != Format) throw new InvalidDataException(L.T("Filen är inte en täckningskarta från NetInfo eller rolfit.se.", "The file is not a coverage map from NetInfo or rolfit.se."));

        Guid? id = Guid.TryParse((string?)root["id"], out var g) ? g : null;
        var own = (string?)root["ownSsid"] ?? "";

        byte[]? image = null;
        string? ext = null;
        if ((string?)root["image"] is { } dataUrl && dataUrl.StartsWith("data:image/") && dataUrl.IndexOf(";base64,") is int comma and > 0)
        {
            ext = dataUrl[11..comma] switch { "png" => ".png", "gif" => ".gif", "webp" => ".webp", _ => ".jpg" };
            image = Convert.FromBase64String(dataUrl[(comma + 8)..]);
        }

        var points = new List<HeatPoint>();
        foreach (var n in root["points"] as JsonArray ?? new JsonArray())
        {
            if (n is not JsonObject o) continue;
            var pt = new HeatPoint
            {
                Id = Guid.TryParse((string?)o["id"], out var pid) ? pid : Guid.NewGuid(),
                X = Num(o["x"]) ?? 0, Y = Num(o["y"]) ?? 0,
                Name = (string?)o["name"] ?? "",
                When = Date(o["when"]),
                Ssid = (string?)o["ssid"] ?? "", Band = (string?)o["band"] ?? "", Channel = (int)(Num(o["channel"]) ?? 0),
                AvgRssi = (int)(Num(o["rssi"]) ?? -100), MinRssi = (int)(Num(o["min"]) ?? Num(o["rssi"]) ?? -100), MaxRssi = (int)(Num(o["max"]) ?? Num(o["rssi"]) ?? -100),
                LinkMbps = Num(o["linkMbps"]) ?? 0,
                RouterMs = Num(o["routerMs"]),
                LocalDownMbps = Num(o["localDown"]), LocalUpMbps = Num(o["localUp"]),
            };
            // Signalen per band sparas som det egna nätets åtkomstpunkter, så att banden går att visa.
            if (o["bands"] is JsonObject bands)
                foreach (var (band, value) in bands)
                    if (Num(value) is double v && v > HeatmapMath.Unheard)
                        pt.Networks.Add(new HeatNetwork(own, "", band, 0, (int)v));
            points.Add(pt);
        }

        var mobile = new List<MobilePoint>();
        foreach (var n in root["mobile"] as JsonArray ?? new JsonArray())
        {
            if (n is not JsonObject o) continue;
            mobile.Add(new MobilePoint
            {
                Id = (string?)o["id"] ?? Guid.NewGuid().ToString(),
                X = Num(o["x"]) ?? 0, Y = Num(o["y"]) ?? 0,
                Name = (string?)o["name"] ?? "",
                When = Date(o["when"]),
                Device = (string?)o["device"] ?? "",
                PingMs = Num(o["pingMs"]), JitterMs = Num(o["jitterMs"]),
                DownMbps = Num(o["downMbps"]), UpMbps = Num(o["upMbps"]),
            });
        }

        var router = root["router"] as JsonObject;
        return new WebMap(id, (string?)root["name"] ?? L.T("Karta från webben", "Map from the web"), image, ext,
            router is null ? null : Num(router["x"]), router is null ? null : Num(router["y"]), own, points, mobile);
    }

    private static double? Num(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<long>(out var l)) return l;
        return null;
    }

    private static DateTime Date(JsonNode? n) =>
        (string?)n is { } s && DateTime.TryParse(s, null, System.Globalization.DateTimeStyles.RoundtripKind, out var d) ? d.ToLocalTime() : DateTime.Now;

    /// <summary>Lägger till mobilens nya mätningar i en befintlig karta. Returnerar hur många som var nya.</summary>
    public static int MergeMobile(HeatProject p, IEnumerable<MobilePoint> mobile)
    {
        var known = p.Mobile.Select(m => m.Id).ToHashSet();
        int added = 0;
        foreach (var m in mobile)
            if (known.Add(m.Id)) { p.Mobile.Add(m); added++; }
        return added;
    }
}
