using System.Collections.ObjectModel;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NetInfo.Infrastructure;
using NetInfo.Services;

namespace NetInfo.Views;

public partial class ToolsView : UserControl
{
    private string _tool = "Ping";
    private CancellationTokenSource? _cts;
    private readonly ObservableCollection<double?> _pingValues = [];
    private readonly Dictionary<string, string> _inputs = new()
    {
        ["Ping"] = "1.1.1.1", ["Trace"] = "google.com", ["Dns"] = "google.com", ["Ports"] = "", ["Wol"] = "", ["Subnet"] = "",
    };

    public ToolsView()
    {
        InitializeComponent();
        PingGraph.Values = _pingValues;
        var gw = NetworkInfoService.GetDefaultGateway();
        _inputs["Ports"] = gw ?? "192.168.1.1";
        var range = DeviceScanService.GetLocalRange();
        _inputs["Subnet"] = range is null ? "192.168.1.10/24" : $"{range.Self}/{range.Prefix}";
        Input2.Text = "21, 22, 23, 53, 80, 139, 443, 445, 554, 631, 1900, 3389, 5000, 8080, 8443, 9100";
        ApplyTool();
        Unloaded += (_, _) => _cts?.Cancel();
    }

    private void Tool_Checked(object sender, RoutedEventArgs e)
    {
        if (Input is null) return;
        _inputs[_tool] = Input.Text;
        _cts?.Cancel();
        if (sender is RadioButton { Tag: string t }) _tool = t;
        ApplyTool();
    }

    private void ApplyTool()
    {
        Input.Text = _inputs[_tool];
        Output.Text = "";
        PingPanel.Visibility = _tool == "Ping" ? Visibility.Visible : Visibility.Collapsed;
        Input2.Visibility = _tool == "Ports" ? Visibility.Visible : Visibility.Collapsed;
        (InputLabel.Text, HintText.Text, RunButton.Content) = _tool switch
        {
            "Ping" => (L.T("VÄRD ELLER IP-ADRESS", "HOST OR IP ADDRESS"), L.T("Pingar en gång per sekund tills du trycker Stopp. Prova routern för att se om Wi-Fi är stabilt.", "Pings once per second until you click Stop. Try the router to see whether the Wi-Fi is stable."), L.T("Starta", "Start")),
            "Trace" => (L.T("VÄRD ELLER IP-ADRESS", "HOST OR IP ADDRESS"), L.T("Visar varje router på vägen dit och hur lång tid varje hopp tar.", "Shows every router on the way there and how long each hop takes."), L.T("Starta", "Start")),
            "Dns" => (L.T("DOMÄNNAMN ELLER IP-ADRESS", "DOMAIN NAME OR IP ADDRESS"), L.T("Slår upp namnet och jämför hur snabbt olika DNS-servrar svarar.", "Looks up the name and compares how quickly different DNS servers respond."), L.T("Slå upp", "Look up")),
            "Ports" => (L.T("VÄRD (DIN EGEN ENHET) OCH PORTAR", "HOST (YOUR OWN DEVICE) AND PORTS"), L.T("Kontrollera bara enheter du själv äger eller ansvarar för, t.ex. routern, skrivaren eller en NAS.", "Only check devices that you own or are responsible for, such as the router, the printer or a NAS."), L.T("Kontrollera", "Check")),
            "Wol" => (L.T("MAC-ADRESS", "MAC ADDRESS"), L.T("Väcker en dator i nätverket som har Wake-on-LAN påslaget. Format: AA-BB-CC-DD-EE-FF.", "Wakes a computer on the network that has Wake-on-LAN turned on. Format: AA-BB-CC-DD-EE-FF."), L.T("Skicka", "Send")),
            _ => (L.T("IP-ADRESS/PREFIX", "IP ADDRESS/PREFIX"), L.T("T.ex. 192.168.1.10/24 eller 10.0.0.5 255.255.255.0", "For example 192.168.1.10/24 or 10.0.0.5 255.255.255.0"), L.T("Räkna", "Calculate")),
        };
    }

    private void Input_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Run_Click(sender, e);
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is not null) { _cts.Cancel(); return; }
        var target = Input.Text.Trim();
        if (target.Length == 0) return;

        _cts = new CancellationTokenSource();
        var label = RunButton.Content;
        RunButton.Content = L.T("Stopp", "Stop");
        try
        {
            switch (_tool)
            {
                case "Ping": await PingAsync(target, _cts.Token); break;
                case "Trace": await TraceAsync(target, _cts.Token); break;
                case "Dns": await DnsAsync(target, _cts.Token); break;
                case "Ports": await PortsAsync(target, Input2.Text, _cts.Token); break;
                case "Wol": Wol(target); break;
                default: Subnet(target); break;
            }
        }
        catch (OperationCanceledException) { Append(L.T("Avbrutet.", "Canceled.")); }
        catch (Exception ex) { Append(L.T($"Fel: {ex.Message}", $"Error: {ex.Message}")); }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            RunButton.Content = label;
        }
    }

    // ------------------------------------------------------------------ Ping

    private async Task PingAsync(string host, CancellationToken ct)
    {
        _pingValues.Clear();
        Output.Text = "";
        var times = new List<double>();
        int sent = 0;
        while (!ct.IsCancellationRequested)
        {
            var r = await PingService.PingAsync(host, 2000, ct: ct);
            sent++;
            if (r.Success && r.RoundtripMs is double ms)
            {
                times.Add(ms);
                _pingValues.Add(ms);
                Append(L.T($"{DateTime.Now:HH:mm:ss}  svar från {r.Address}: {Format.Ms(ms)}", $"{DateTime.Now:HH:mm:ss}  reply from {r.Address}: {Format.Ms(ms)}"));
            }
            else
            {
                _pingValues.Add(null);
                Append($"{DateTime.Now:HH:mm:ss}  {PingService.Describe(r.Status)}");
            }
            while (_pingValues.Count > 90) _pingValues.RemoveAt(0);

            PSent.Text = sent.ToString();
            PLoss.Text = Format.Percent((sent - times.Count) * 100.0 / sent);
            if (times.Count > 0)
            {
                PAvg.Text = Format.Ms(times.Average());
                PMin.Text = Format.Ms(times.Min());
                PMax.Text = Format.Ms(times.Max());
                PJit.Text = Format.Ms(times.Count < 2 ? 0 : times.Zip(times.Skip(1), (a, b) => Math.Abs(a - b)).Average());
            }
            await Task.Delay(1000, ct);
        }
    }

    // ------------------------------------------------------------------ Traceroute

    private async Task TraceAsync(string host, CancellationToken ct)
    {
        Output.Text = L.T($"Traceroute till {host} (max 30 hopp)\n\n HOPP   TID 1     TID 2     TID 3     ADRESS\n", $"Traceroute to {host} (max 30 hops)\n\n HOP    TIME 1    TIME 2    TIME 3    ADDRESS\n");
        var progress = new Progress<TraceHop>(h =>
        {
            string T(double? v) => (v is null ? "*" : Format.Ms(v)).PadRight(10);
            var addr = h.Address is null ? L.T("Inget svar", "No response") : h.HostName is null ? h.Address : $"{h.HostName} [{h.Address}]";
            Append($" {h.Hop,3}    {T(h.Times[0])}{T(h.Times[1])}{T(h.Times[2])}{addr}");
        });
        await TracerouteService.TraceAsync(host, 30, progress, ct);
        Append(L.T("\nKlart.", "\nDone."));
    }

    // ------------------------------------------------------------------ DNS

    private async Task DnsAsync(string query, CancellationToken ct)
    {
        Output.Text = "";
        var r = await DnsService.LookupAsync(query, ct);
        Append(L.T($"Uppslag av {query} via Windows ({Format.Ms(r.Ms)}):", $"Lookup of {query} via Windows ({Format.Ms(r.Ms)}):"));
        if (r.Error is not null) Append($"  {r.Error}");
        foreach (var a in r.Addresses) Append($"  {a}");

        if (IPAddress.TryParse(query, out _)) return;
        Append("");
        Append(L.T("Svarstid per DNS-server (bästa av 3):", "Response time per DNS server (best of 3):"));
        var servers = NetworkInfoService.GetDnsServers()
            .Where(s => IPAddress.TryParse(s, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
            .Select(s => (L.T($"Din DNS ({s})", $"Your DNS ({s})"), s)).ToList();
        servers.AddRange([("Cloudflare (1.1.1.1)", "1.1.1.1"), ("Google (8.8.8.8)", "8.8.8.8"), ("Quad9 (9.9.9.9)", "9.9.9.9"), ("OpenDNS (208.67.222.222)", "208.67.222.222")]);
        foreach (var (name, ip) in servers)
        {
            double? best = null;
            for (int i = 0; i < 3; i++)
            {
                var ms = await DnsService.QueryServerAsync(IPAddress.Parse(ip), query, 2000, ct);
                if (ms is double v) best = best is null ? v : Math.Min(best.Value, v);
            }
            Append($"  {name,-30} {(best is null ? "svarar inte" : Format.Ms(best))}");
        }
    }

    // ------------------------------------------------------------------ Portar

    private async Task PortsAsync(string host, string portText, CancellationToken ct)
    {
        var ports = PortScanService.ParsePorts(portText);
        Output.Text = L.T($"Kontrollerar {ports.Count} portar på {host}…\n\n", $"Checking {ports.Count} ports on {host}…\n\n");
        var open = new List<PortResult>();
        var progress = new Progress<PortResult>(p =>
        {
            if (p.Open)
            {
                open.Add(p);
                Append(L.T($"  {p.Port,5}/tcp  ÖPPEN   {p.Service}  ({Format.Ms(p.Ms)})", $"  {p.Port,5}/tcp  OPEN    {p.Service}  ({Format.Ms(p.Ms)})"));
            }
        });
        await PortScanService.ScanAsync(host, ports, 800, progress, ct);
        Append(L.T($"\n{open.Count} öppna av {ports.Count} kontrollerade portar. Övriga är stängda eller filtrerade.", $"\n{open.Count} of {ports.Count} checked ports are open. The others are closed or filtered."));
    }

    // ------------------------------------------------------------------ Wake-on-LAN

    private void Wol(string macText)
    {
        var hex = new string(macText.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length != 12) throw new FormatException(L.T("Ange en MAC-adress med 12 hexadecimala tecken, t.ex. AA-BB-CC-DD-EE-FF.", "Enter a MAC address with 12 hexadecimal characters, for example AA-BB-CC-DD-EE-FF."));
        var mac = Enumerable.Range(0, 6).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();
        var packet = new byte[102];
        for (int i = 0; i < 6; i++) packet[i] = 0xFF;
        for (int r = 0; r < 16; r++) Array.Copy(mac, 0, packet, 6 + r * 6, 6);

        using var udp = new UdpClient { EnableBroadcast = true };
        var targets = new List<IPAddress> { IPAddress.Broadcast };
        var range = DeviceScanService.GetLocalRange();
        if (range is not null)
        {
            var net = range.Network.GetAddressBytes();
            uint n = (uint)(net[0] << 24 | net[1] << 16 | net[2] << 8 | net[3]);
            uint bc = n | (uint.MaxValue >> range.Prefix);
            targets.Add(new IPAddress(new byte[] { (byte)(bc >> 24), (byte)(bc >> 16), (byte)(bc >> 8), (byte)bc }));
        }
        foreach (var t in targets)
            foreach (var port in new[] { 9, 7 })
                udp.Send(packet, packet.Length, new IPEndPoint(t, port));

        Output.Text = L.T($"Magiskt paket skickat till {string.Join("-", mac.Select(b => b.ToString("X2")))} ({string.Join(", ", targets)} port 9 och 7).\n\n", $"Magic packet sent to {string.Join("-", mac.Select(b => b.ToString("X2")))} ({string.Join(", ", targets)} ports 9 and 7).\n\n") +
                      L.T("Datorn måste ha Wake-on-LAN påslaget i BIOS/UEFI och i nätverkskortets energiinställningar, och vara ansluten med kabel.", "The computer must have Wake-on-LAN turned on in BIOS/UEFI and in the network adapter's power settings, and be connected by cable.");
    }

    // ------------------------------------------------------------------ Subnät

    private void Subnet(string text)
    {
        var parts = text.Split(['/', ' '], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !IPAddress.TryParse(parts[0], out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
            throw new FormatException(L.T("Ange en IPv4-adress, t.ex. 192.168.1.10/24.", "Enter an IPv4 address, for example 192.168.1.10/24."));

        int prefix = 24;
        if (parts.Length > 1)
        {
            if (parts[1].Contains('.'))
            {
                var m = IPAddress.Parse(parts[1]).GetAddressBytes();
                uint mv = (uint)(m[0] << 24 | m[1] << 16 | m[2] << 8 | m[3]);
                prefix = System.Numerics.BitOperations.PopCount(mv);
            }
            else prefix = int.Parse(parts[1], CultureInfo.InvariantCulture);
        }
        if (prefix is < 0 or > 32) throw new FormatException(L.T("Prefixet måste vara 0–32.", "The prefix must be 0–32."));

        var b = ip.GetAddressBytes();
        uint a = (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
        uint mask = prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);
        uint net = a & mask, bc = net | ~mask;
        long hosts = prefix >= 31 ? (prefix == 32 ? 1 : 2) : (long)(bc - net) - 1;
        static string S(uint v) => $"{v >> 24}.{(v >> 16) & 255}.{(v >> 8) & 255}.{v & 255}";

        var sb = new StringBuilder();
        sb.AppendLine(L.T($"Adress:            {S(a)}", $"Address:           {S(a)}"));
        sb.AppendLine(L.T($"Nätmask:           {S(mask)}  (/{prefix})", $"Netmask:           {S(mask)}  (/{prefix})"));
        sb.AppendLine($"Wildcard:          {S(~mask)}");
        sb.AppendLine(L.T($"Nätverk:           {S(net)}/{prefix}", $"Network:           {S(net)}/{prefix}"));
        sb.AppendLine($"Broadcast:         {(prefix >= 31 ? "–" : S(bc))}");
        sb.AppendLine(L.T($"Första värd:       {(prefix >= 31 ? S(net) : S(net + 1))}", $"First host:        {(prefix >= 31 ? S(net) : S(net + 1))}"));
        sb.AppendLine(L.T($"Sista värd:        {(prefix >= 31 ? S(bc) : S(bc - 1))}", $"Last host:         {(prefix >= 31 ? S(bc) : S(bc - 1))}"));
        sb.AppendLine(L.T($"Antal värdar:      {hosts.ToString("N0", L.Culture)}", $"Number of hosts:   {hosts.ToString("N0", L.Culture)}"));
        sb.AppendLine(L.T($"Typ:               {(DiagnosisService.IsPrivate(S(a)) ? "Privat adress (används i lokala nät)" : "Publik adress")}", $"Type:              {(DiagnosisService.IsPrivate(S(a)) ? "Private address (used in local networks)" : "Public address")}"));
        Output.Text = sb.ToString();
    }

    private void Append(string line)
    {
        Output.AppendText(line + "\n");
        Output.ScrollToEnd();
    }
}
