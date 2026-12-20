namespace NetInfo.Services;

/// <summary>Ett ord i ordlistan.</summary>
public sealed record GlossaryTerm(string Term, string Group, string Text);

/// <summary>
/// Vad betyder det? Korta förklaringar av orden som NetInfo använder. Visas när man för musen över
/// i-knapparna i programmet, och samlade som ordlista på sidan Om NetInfo.
/// Nyckeln (det man skriver i Term="…" på en i-knapp) är ordet självt.
/// </summary>
public static class Glossary
{
    public static IReadOnlyList<GlossaryTerm> All { get; } =
    [
        // ----- Wi-Fi
        new("dBm", "Wi-Fi",
            "Hur stark Wi-Fi-signalen är. Talet är negativt – ju närmare noll, desto starkare. −50 dBm är utmärkt, −67 dBm räcker för video och samtal, under −75 dBm blir det långsamt och kan bryta."),
        new("Band", "Wi-Fi",
            "Wi-Fi sänder på 2,4, 5 eller 6 GHz. 2,4 GHz når längst och går bäst genom väggar men är långsamt och trångt. 5 GHz är mycket snabbare men når kortare. 6 GHz (Wi-Fi 6E/7) är snabbast och ledigast men når kortast."),
        new("Kanal", "Wi-Fi",
            "Varje band är uppdelat i kanaler, som filer på en motorväg. Sänder grannarna på samma kanal som du får ni dela på farten. På 2,4 GHz är bara kanal 1, 6 och 11 helt fria från varandra."),
        new("Kanalbredd", "Wi-Fi",
            "Hur många MHz nätet använder på en gång: 20, 40, 80 eller 160 MHz. Bredare ger mer fart men krockar lättare med grannarna. På 2,4 GHz är 20 MHz bäst, på 5 GHz är 80 MHz ett bra val."),
        new("Belastning", "Wi-Fi",
            "Hur stor del av tiden kanalen är upptagen av trafik från alla nät som hörs. Över cirka 50 % börjar det märkas – byt då gärna kanal."),
        new("SSID", "Wi-Fi",
            "Wi-Fi-nätets namn, det du väljer i listan när du ansluter."),
        new("BSSID", "Wi-Fi",
            "Den unika adressen för en viss sändare (åtkomstpunkt). Har du mesh eller en router med flera band har samma nät flera BSSID – en per sändare och band."),
        new("Wi-Fi-standard", "Wi-Fi",
            "Vilken generation av Wi-Fi som används: Wi-Fi 4 (802.11n), 5 (ac), 6 (ax), 6E och 7 (be). Nyare är snabbare och klarar fler enheter samtidigt. Både router och dator måste klara standarden."),
        new("Länkhastighet", "Wi-Fi",
            "Hur fort datorn och routern pratar med varandra just nu. Den verkliga hastigheten blir ungefär hälften, eftersom Wi-Fi turas om och skickar kontrolldata. Kabel ger nästan full länkhastighet."),
        new("Kryptering", "Wi-Fi",
            "Hur Wi-Fi-trafiken skyddas mot avlyssning. WPA3 är bäst, WPA2 med AES är bra. WEP, WPA och TKIP är föråldrade och lätta att knäcka, och ett öppet nät har ingen kryptering alls."),
        new("Mesh", "Wi-Fi",
            "Flera små routrar (noder) som samarbetar och bildar ett enda Wi-Fi-nät i hela hemmet. Bra i stora hus eller hus med tjocka väggar. En nod ska stå där signalen fortfarande är bra, inte där den redan är dålig."),

        // ----- Fart och kvalitet
        new("Ping", "Fart och kvalitet",
            "Svarstiden: hur lång tid det tar för ett litet paket att gå fram och tillbaka, i millisekunder (ms). Till routern ska det ta under 10 ms, ut på internet är 10–40 ms normalt."),
        new("Jitter", "Fart och kvalitet",
            "Hur mycket svarstiden varierar. Jämn svarstid är viktigt för videosamtal och spel – över cirka 30 ms jitter kan ljudet hacka."),
        new("Paketförlust", "Fart och kvalitet",
            "Andelen paket som aldrig kommer fram. Redan 1–2 % märks i samtal och spel. Förlust till routern pekar på Wi-Fi, förlust först efter routern pekar på operatören."),
        new("Mbit/s", "Fart och kvalitet",
            "Megabit per sekund – hur mycket data som hinner skickas varje sekund. 25 Mbit/s räcker för 4K-film, 100 Mbit/s för ett hushåll med många samtidiga användare. 8 Mbit/s = 1 megabyte per sekund."),
        new("Flaskhals", "Fart och kvalitet",
            "Den svagaste länken i kedjan dator → router → operatör → internet. Det är den som bestämmer farten – att förbättra något annat hjälper inte."),

        // ----- Adresser
        new("IP-adress", "Adresser",
            "Enhetens adress i nätet, t.ex. 192.168.1.23. Alla paket har en avsändar- och en mottagaradress."),
        new("Lokal IP", "Adresser",
            "Datorns adress i ditt eget nät, som routern delat ut. Den börjar oftast med 192.168, 10 eller 172.16–31 och syns inte ute på internet."),
        new("Offentlig IP", "Adresser",
            "Adressen som hela hemmet har ute på internet – det är den webbsidor ser. Alla enheter hemma delar på den genom routern (NAT)."),
        new("Router", "Adresser",
            "Lådan som kopplar ihop ditt hemnät med internet och oftast även sänder Wi-Fi. Den kallas också gateway eller standard-gateway: dit skickar datorn allt som ska ut på internet."),
        new("MAC-adress", "Adresser",
            "Nätverkskortets fasta hårdvaruadress, t.ex. a4:83:e7:12:34:56. De första sex tecknen visar tillverkaren."),
        new("Privat MAC", "Adresser",
            "Mobiler och nyare datorer hittar på en slumpad MAC-adress för varje Wi-Fi-nät, så att de inte kan spåras mellan nät. Därför går tillverkaren inte att se, och adressen kan bytas ibland."),
        new("DHCP", "Adresser",
            "Tjänsten i routern som automatiskt delar ut IP-adresser till enheterna som ansluter. Svarar den inte får datorn en 169.254-adress och kommer inte ut."),
        new("DNS", "Adresser",
            "Internets telefonkatalog: översätter namn som rolfit.se till IP-adresser. En långsam DNS-server gör att varje ny sida tar längre tid att börja ladda."),
        new("Subnät", "Adresser",
            "Den del av adresserna som hör till samma lokala nät. /24 (mask 255.255.255.0) betyder att de tre första talen är lika för alla enheter – och att det finns plats för 254 enheter."),
        new("IPv6", "Adresser",
            "Den nya, mycket längre sortens IP-adress (t.ex. 2a01:…). Den behövs för att adresserna i den gamla sorten (IPv4) har tagit slut. Det fungerar utmärkt med bara IPv4 också."),
        new("NAT", "Adresser",
            "Routern låter alla enheter hemma dela på en offentlig adress genom att skriva om adresserna i paketen. Dubbel NAT betyder att två routrar gör det efter varandra – det kan störa spel, VPN och fjärråtkomst."),
        new("CGNAT", "Adresser",
            "När operatören låter flera kunder dela på samma offentliga adress. Det märks oftast inte, men gör att du inte kan nå saker hemma (t.ex. en NAS eller kamera) utifrån utan särskilda lösningar."),

        // ----- Verktyg
        new("Traceroute", "Verktyg",
            "Visar varje hopp (router) som paketen passerar på vägen till ett mål och hur lång tid varje hopp tar. Bra för att se var på vägen det blir långsamt."),
        new("Port", "Verktyg",
            "Ett nummer som skiljer tjänsterna på en enhet åt, som lägenhetsnummer i ett hus. Webbsidor använder port 80 och 443, fildelning 445 och skrivare 9100."),
        new("Wake-on-LAN", "Verktyg",
            "Ett \"magiskt paket\" som väcker en dator eller NAS som sover, om funktionen är påslagen i den."),
        new("Operatör", "Verktyg",
            "Företaget du köper internet av (ISP). Allt efter routern – fibern, kabeln och deras nät – är operatörens ansvar."),
    ];

    private static readonly Dictionary<string, GlossaryTerm> ByKey =
        All.ToDictionary(t => t.Term, StringComparer.CurrentCultureIgnoreCase);

    public static GlossaryTerm? Find(string term) => ByKey.TryGetValue(term, out var t) ? t : null;
}
