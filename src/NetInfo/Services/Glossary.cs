namespace NetInfo.Services;

/// <summary>Ett ord i ordlistan. <paramref name="Key"/> är ordet på svenska och ändras inte med språket.</summary>
public sealed record GlossaryTerm(string Key, string Term, string Group, string Text);

/// <summary>
/// Vad betyder det? Korta förklaringar av orden som NetInfo använder. Visas när man för musen över
/// i-knapparna i programmet, och samlade som ordlista på sidan Om NetInfo.
/// Nyckeln (det man skriver i Term="…" på en i-knapp) är ordet på svenska, oavsett språk i programmet.
/// </summary>
public static class Glossary
{
    public static IReadOnlyList<GlossaryTerm> All { get; } =
    [
        // ----- Wi-Fi
        new("dBm", "dBm", "Wi-Fi",
            L.T("Hur stark Wi-Fi-signalen är. Talet är negativt – ju närmare noll, desto starkare. −50 dBm är utmärkt, −67 dBm räcker för video och samtal, under −75 dBm blir det långsamt och kan bryta.", "How strong the Wi-Fi signal is. The number is negative – the closer to zero, the stronger. −50 dBm is excellent, −67 dBm is enough for video and calls, and below −75 dBm it gets slow and may drop out.")),
        new("Band", "Band", "Wi-Fi",
            L.T("Wi-Fi sänder på 2,4, 5 eller 6 GHz. 2,4 GHz når längst och går bäst genom väggar men är långsamt och trångt. 5 GHz är mycket snabbare men når kortare. 6 GHz (Wi-Fi 6E/7) är snabbast och ledigast men når kortast.", "Wi-Fi uses 2.4, 5 or 6 GHz. 2.4 GHz reaches furthest and passes through walls best but is slow and crowded. 5 GHz is much faster but has a shorter range. 6 GHz (Wi-Fi 6E/7) is the fastest and least crowded but has the shortest range.")),
        new("Kanal", L.T("Kanal", "Channel"), "Wi-Fi",
            L.T("Varje band är uppdelat i kanaler, som filer på en motorväg. Sänder grannarna på samma kanal som du får ni dela på farten. På 2,4 GHz är bara kanal 1, 6 och 11 helt fria från varandra.", "Each band is divided into channels, like lanes on a motorway. If your neighbors use the same channel as you, you share the speed. On 2.4 GHz, only channels 1, 6 and 11 are completely separate from each other.")),
        new("Kanalbredd", L.T("Kanalbredd", "Channel width"), "Wi-Fi",
            L.T("Hur många MHz nätet använder på en gång: 20, 40, 80 eller 160 MHz. Bredare ger mer fart men krockar lättare med grannarna. På 2,4 GHz är 20 MHz bäst, på 5 GHz är 80 MHz ett bra val.", "How many MHz the network uses at once: 20, 40, 80 or 160 MHz. Wider gives more speed but collides more easily with the neighbors. On 2.4 GHz, 20 MHz is best; on 5 GHz, 80 MHz is a good choice.")),
        new("Belastning", L.T("Belastning", "Load"), "Wi-Fi",
            L.T("Hur stor del av tiden kanalen är upptagen av trafik från alla nät som hörs. Över cirka 50 % börjar det märkas – byt då gärna kanal.", "How much of the time the channel is busy with traffic from all networks that are heard. Above about 50 % it starts to be noticeable – consider changing channel.")),
        new("SSID", "SSID", "Wi-Fi",
            L.T("Wi-Fi-nätets namn, det du väljer i listan när du ansluter.", "The name of the Wi-Fi network, the one you choose in the list when you connect.")),
        new("BSSID", "BSSID", "Wi-Fi",
            L.T("Den unika adressen för en viss sändare (åtkomstpunkt). Har du mesh eller en router med flera band har samma nät flera BSSID – en per sändare och band.", "The unique address of a specific transmitter (access point). If you have a mesh system or a router with several bands, the same network has several BSSIDs – one per transmitter and band.")),
        new("Wi-Fi-standard", L.T("Wi-Fi-standard", "Wi-Fi standard"), "Wi-Fi",
            L.T("Vilken generation av Wi-Fi som används: Wi-Fi 4 (802.11n), 5 (ac), 6 (ax), 6E och 7 (be). Nyare är snabbare och klarar fler enheter samtidigt. Både router och dator måste klara standarden.", "Which generation of Wi-Fi is used: Wi-Fi 4 (802.11n), 5 (ac), 6 (ax), 6E and 7 (be). Newer ones are faster and handle more devices at the same time. Both the router and the computer must support the standard.")),
        new("Länkhastighet", L.T("Länkhastighet", "Link speed"), "Wi-Fi",
            L.T("Hur fort datorn och routern pratar med varandra just nu. Den verkliga hastigheten blir ungefär hälften, eftersom Wi-Fi turas om och skickar kontrolldata. Kabel ger nästan full länkhastighet.", "How fast the computer and the router talk to each other right now. The real speed is about half, because Wi-Fi takes turns and sends control data. A cable gives almost the full link speed.")),
        new("Kryptering", L.T("Kryptering", "Encryption"), "Wi-Fi",
            L.T("Hur Wi-Fi-trafiken skyddas mot avlyssning. WPA3 är bäst, WPA2 med AES är bra. WEP, WPA och TKIP är föråldrade och lätta att knäcka, och ett öppet nät har ingen kryptering alls.", "How the Wi-Fi traffic is protected from eavesdropping. WPA3 is best, WPA2 with AES is good. WEP, WPA and TKIP are outdated and easy to crack, and an open network has no encryption at all.")),
        new("Mesh", "Mesh", "Wi-Fi",
            L.T("Flera små routrar (noder) som samarbetar och bildar ett enda Wi-Fi-nät i hela hemmet. Bra i stora hus eller hus med tjocka väggar. En nod ska stå där signalen fortfarande är bra, inte där den redan är dålig.", "Several small routers (nodes) that work together and form a single Wi-Fi network throughout the home. Good in large houses or houses with thick walls. A node should be placed where the signal is still good, not where it is already bad.")),

        // ----- Fart och kvalitet
        new("Ping", "Ping", L.T("Fart och kvalitet", "Speed and quality"),
            L.T("Svarstiden: hur lång tid det tar för ett litet paket att gå fram och tillbaka, i millisekunder (ms). Till routern ska det ta under 10 ms, ut på internet är 10–40 ms normalt.", "The response time: how long it takes for a small packet to travel there and back, in milliseconds (ms). To the router it should take less than 10 ms; out on the internet 10–40 ms is normal.")),
        new("Jitter", "Jitter", L.T("Fart och kvalitet", "Speed and quality"),
            L.T("Hur mycket svarstiden varierar. Jämn svarstid är viktigt för videosamtal och spel – över cirka 30 ms jitter kan ljudet hacka.", "How much the response time varies. An even response time matters for video calls and games – above about 30 ms of jitter, the sound may break up.")),
        new("Paketförlust", L.T("Paketförlust", "Packet loss"), L.T("Fart och kvalitet", "Speed and quality"),
            L.T("Andelen paket som aldrig kommer fram. Redan 1–2 % märks i samtal och spel. Förlust till routern pekar på Wi-Fi, förlust först efter routern pekar på operatören.", "The share of packets that never arrive. Even 1–2 % is noticeable in calls and games. Loss to the router points to the Wi-Fi; loss only after the router points to your provider.")),
        new("Mbit/s", "Mbit/s", L.T("Fart och kvalitet", "Speed and quality"),
            L.T("Megabit per sekund – hur mycket data som hinner skickas varje sekund. 25 Mbit/s räcker för 4K-film, 100 Mbit/s för ett hushåll med många samtidiga användare. 8 Mbit/s = 1 megabyte per sekund.", "Megabits per second – how much data can be sent every second. 25 Mbit/s is enough for a 4K movie, 100 Mbit/s for a household with many simultaneous users. 8 Mbit/s = 1 megabyte per second.")),
        new("Flaskhals", L.T("Flaskhals", "Bottleneck"), L.T("Fart och kvalitet", "Speed and quality"),
            L.T("Den svagaste länken i kedjan dator → router → operatör → internet. Det är den som bestämmer farten – att förbättra något annat hjälper inte.", "The weakest link in the chain computer → router → provider → internet. It determines the speed – improving anything else does not help.")),

        // ----- Adresser
        new("IP-adress", L.T("IP-adress", "IP address"), L.T("Adresser", "Addresses"),
            L.T("Enhetens adress i nätet, t.ex. 192.168.1.23. Alla paket har en avsändar- och en mottagaradress.", "The device's address on the network, for example 192.168.1.23. Every packet has a sender address and a recipient address.")),
        new("Lokal IP", L.T("Lokal IP", "Local IP"), L.T("Adresser", "Addresses"),
            L.T("Datorns adress i ditt eget nät, som routern delat ut. Den börjar oftast med 192.168, 10 eller 172.16–31 och syns inte ute på internet.", "The computer's address in your own network, handed out by the router. It usually starts with 192.168, 10 or 172.16–31 and is not visible on the internet.")),
        new("Offentlig IP", L.T("Offentlig IP", "Public IP"), L.T("Adresser", "Addresses"),
            L.T("Adressen som hela hemmet har ute på internet – det är den webbsidor ser. Alla enheter hemma delar på den genom routern (NAT).", "The address that your whole home has on the internet – it is the one websites see. All devices at home share it through the router (NAT).")),
        new("Router", "Router", L.T("Adresser", "Addresses"),
            L.T("Lådan som kopplar ihop ditt hemnät med internet och oftast även sänder Wi-Fi. Den kallas också gateway eller standard-gateway: dit skickar datorn allt som ska ut på internet.", "The box that connects your home network to the internet and usually also provides Wi-Fi. It is also called the gateway or default gateway: this is where the computer sends everything that is going out to the internet.")),
        new("MAC-adress", L.T("MAC-adress", "MAC address"), L.T("Adresser", "Addresses"),
            L.T("Nätverkskortets fasta hårdvaruadress, t.ex. a4:83:e7:12:34:56. De första sex tecknen visar tillverkaren.", "The network adapter's fixed hardware address, for example a4:83:e7:12:34:56. The first six characters show the manufacturer.")),
        new("Privat MAC", L.T("Privat MAC", "Private MAC"), L.T("Adresser", "Addresses"),
            L.T("Mobiler och nyare datorer hittar på en slumpad MAC-adress för varje Wi-Fi-nät, så att de inte kan spåras mellan nät. Därför går tillverkaren inte att se, och adressen kan bytas ibland.", "Phones and newer computers make up a random MAC address for each Wi-Fi network, so that they cannot be tracked between networks. That is why the manufacturer cannot be seen, and the address may change from time to time.")),
        new("DHCP", "DHCP", L.T("Adresser", "Addresses"),
            L.T("Tjänsten i routern som automatiskt delar ut IP-adresser till enheterna som ansluter. Svarar den inte får datorn en 169.254-adress och kommer inte ut.", "The service in the router that automatically hands out IP addresses to devices that connect. If it does not respond, the computer gets a 169.254 address and cannot get online.")),
        new("DNS", "DNS", L.T("Adresser", "Addresses"),
            L.T("Internets telefonkatalog: översätter namn som rolfit.se till IP-adresser. En långsam DNS-server gör att varje ny sida tar längre tid att börja ladda.", "The phone book of the internet: translates names like rolfit.se into IP addresses. A slow DNS server makes every new page take longer to start loading.")),
        new("Subnät", L.T("Subnät", "Subnet"), L.T("Adresser", "Addresses"),
            L.T("Den del av adresserna som hör till samma lokala nät. /24 (mask 255.255.255.0) betyder att de tre första talen är lika för alla enheter – och att det finns plats för 254 enheter.", "The part of the addresses that belongs to the same local network. /24 (mask 255.255.255.0) means that the first three numbers are the same for all devices – and that there is room for 254 devices.")),
        new("IPv6", "IPv6", L.T("Adresser", "Addresses"),
            L.T("Den nya, mycket längre sortens IP-adress (t.ex. 2a01:…). Den behövs för att adresserna i den gamla sorten (IPv4) har tagit slut. Det fungerar utmärkt med bara IPv4 också.", "The new, much longer kind of IP address (for example 2a01:…). It is needed because the addresses of the old kind (IPv4) have run out. Using only IPv4 also works perfectly well.")),
        new("NAT", "NAT", L.T("Adresser", "Addresses"),
            L.T("Routern låter alla enheter hemma dela på en offentlig adress genom att skriva om adresserna i paketen. Dubbel NAT betyder att två routrar gör det efter varandra – det kan störa spel, VPN och fjärråtkomst.", "The router lets all devices at home share one public address by rewriting the addresses in the packets. Double NAT means that two routers do this one after the other – it can interfere with games, VPN and remote access.")),
        new("CGNAT", "CGNAT", L.T("Adresser", "Addresses"),
            L.T("När operatören låter flera kunder dela på samma offentliga adress. Det märks oftast inte, men gör att du inte kan nå saker hemma (t.ex. en NAS eller kamera) utifrån utan särskilda lösningar.", "When the provider lets several customers share the same public address. You usually do not notice it, but it means that you cannot reach things at home (such as a NAS or a camera) from outside without special solutions.")),

        // ----- Verktyg
        new("Traceroute", "Traceroute", L.T("Verktyg", "Tools"),
            L.T("Visar varje hopp (router) som paketen passerar på vägen till ett mål och hur lång tid varje hopp tar. Bra för att se var på vägen det blir långsamt.", "Shows every hop (router) that the packets pass on the way to a destination and how long each hop takes. Good for seeing where along the way it gets slow.")),
        new("Port", "Port", L.T("Verktyg", "Tools"),
            L.T("Ett nummer som skiljer tjänsterna på en enhet åt, som lägenhetsnummer i ett hus. Webbsidor använder port 80 och 443, fildelning 445 och skrivare 9100.", "A number that tells the services on a device apart, like apartment numbers in a building. Websites use ports 80 and 443, file sharing 445 and printers 9100.")),
        new("Wake-on-LAN", "Wake-on-LAN", L.T("Verktyg", "Tools"),
            L.T("Ett \"magiskt paket\" som väcker en dator eller NAS som sover, om funktionen är påslagen i den.", "A \"magic packet\" that wakes a sleeping computer or NAS, if the feature is turned on in it.")),
        new("Operatör", L.T("Operatör", "Provider"), L.T("Verktyg", "Tools"),
            L.T("Företaget du köper internet av (ISP). Allt efter routern – fibern, kabeln och deras nät – är operatörens ansvar.", "The company you buy your internet connection from (ISP). Everything after the router – the fiber, the cable and their network – is the provider's responsibility.")),
    ];

    private static readonly Dictionary<string, GlossaryTerm> ByKey =
        All.ToDictionary(t => t.Key, StringComparer.CurrentCultureIgnoreCase);

    public static GlossaryTerm? Find(string term) => ByKey.TryGetValue(term, out var t) ? t : null;
}
