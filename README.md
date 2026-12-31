<p align="center"><img src="src/NetInfo/Assets/Logo.png" height="90" alt="NetInfo"></p>

# NetInfo

Nätverksinformation **och** nätverksverktyg för Windows. Visar allt om ditt eget nätverk – Wi-Fi-signal,
kanaler, enheter, router och operatör – och det som går att se av omgivningen (närliggande Wi-Fi-nät).
När du ansluter till ett nätverk kan NetInfo köra en diagnos som pekar ut flaskhalsen och föreslår förbättringar.

[![Bygg](https://github.com/rolftorgersen-droid/NetInfo/actions/workflows/build.yml/badge.svg)](https://github.com/rolftorgersen-droid/NetInfo/actions/workflows/build.yml)

## Funktioner

| Sida | Innehåll |
|---|---|
| **Översikt** | Internetstatus, offentlig IP och operatör, lokal IP, router (modell och länk till inställningarna), anslutning och nätverkskort |
| **Hastighetstest** | Ping, jitter, nedladdning och uppladdning med mätare – jämförs med länkens kapacitet och tidigare mätningar |
| **Wi-Fi & signal** | Signal i dBm (live, varje sekund) med graf, kanal, band, Wi-Fi-standard, länkhastighet, säkerhet |
| **Täckningskarta** | Planritning med värmekarta: markera routern, mät på olika ställen och se täckningen per band och hastigheten mot NAS:en, med förslag på routerplacering, mesh-nod och kanal samt före/efter-jämförelse. Kan öppnas och kompletteras med mobilen på rolfit.se/tackning |
| **Enheter i nätet** | Alla enheter i det egna nätet: namn, IP, MAC, tillverkare, modell, svarstid och typ. Nya enheter sedan förra sökningen markeras med NY, och egna namn delas med NetLens, NatVakt och NetTester via `%AppData%\RolfIT\enheter.json` |
| **Diagnos & förslag** | Mäter dator → länk → router → operatör → internet, hittar flaskhalsen, betyg 0–100, råd med knappar som tar dig rätt (Gör så här), historik och rapport (HTML/PDF) |
| **Närliggande nät** | Alla Wi-Fi-nät som hörs, kanaldiagram och förslag på bästa kanal (2,4 / 5 / 6 GHz) |
| **Nätverksverktyg** | Ping, traceroute, DNS-jämförelse, portkontroll, Wake-on-LAN, subnätsräknare |
| **Avbrottslogg** | Bevakar anslutningen en kväll eller ett dygn, loggar avbrott och hög svarstid med klockslag och visar om felet ligger i Wi-Fi, routern eller hos operatören |
| **Inställningar** | Språk (svenska eller engelska), uppdateringar, förslag vid nya nätverk, tillverkaruppslag, sparade mätningar |
| **Om NetInfo** | Version, nyheter och en sökbar ordlista. Samma förklaringar visas vid i-knapparna i programmet |

### Vad diagnosen kontrollerar
- Wi-Fi-signal, band (2,4 vs 5 GHz), kanalträngsel och kanalbredd
- Om det är datorns Wi-Fi-kort eller routern som begränsar standarden (Wi-Fi 4/5/6/7)
- Kabel ansluten i bara 100 Mbit/s
- Svarstid, jitter och paketförlust till routern respektive internet – så att felet kan placeras i hemmet eller hos operatören
- Dubbel NAT och CGNAT (säkert via routerns UPnP, annars en försiktig bedömning)
- Säkerhet: inloggningssida (captive portal), Privat/Offentligt i Windows, okrypterat Wi-Fi
- DNS-serverns svarstid jämfört med Cloudflare, Google och Quad9
- IPv6, kryptering och VPN
- Hastighetstest som jämförs med länkens kapacitet och med tidigare mätningar på samma nät

När datorn ansluter till ett nät som NetInfo inte har sett förut föreslås en **snabbkoll** (cirka 15 sekunder).

## Krav
- Windows 10 eller 11
- **Windows 11 (24H2 och senare):** för att se kanal och närliggande nät måste *Platstjänster* vara på,
  inklusive *Låt skrivbordsappar komma åt din plats* (Inställningar → Sekretess och säkerhet → Plats).
  Windows räknar Wi-Fi-skanning som platsinformation. Knappen *Tillåt åtkomst* i programmet visar Windows egen fråga. NetInfo läser aldrig din position.

## Installera
Ladda ned installationsprogrammet från **[rolfit.se/program/netinfo](https://rolfit.se/program/netinfo/)** och kör det.
Det installeras för den egna användaren utan administratörsrättigheter, och .NET följer med.
Från version 1.1.0 uppdaterar NetInfo sig självt (*Installera nu* överst i fönstret).

## Publicering (automatisk)
Bygget i GitHub Actions körs **bara vid släpp**: när en commit på `main` har `[släpp]` i meddelandet. Vanliga ändringar kontrolleras automatiskt (arbetsflödet *Kontroll*) men publiceras inte.

Höj versionsnumret i `Directory.Build.props` inför släppet. Då gör bygget så här:
1. bygger programmet och installationsprogrammet (`NetInfo-Setup-x.y.z.exe`) med Inno Setup,
2. skapar en release på GitHub med ändringarna från `CHANGELOG.md`,
3. laddar upp installationsfilen, nedladdningssidan och `version.json` till **rolfit.se/program/netinfo/** via FTP.

FTP-uppgifterna läggs in en gång under *Settings → Secrets and variables → Actions*:
`ROLFIT_FTP_HOST`, `ROLFIT_FTP_USER` och `ROLFIT_FTP_PASSWORD` (samma som för CaptureScreen och Looper2).
Saknas de finns filerna i stället som `rolfit-netinfo.zip` på releasen och kan laddas upp för hand.

## Bygga och köra
Öppna `NetInfo.slnx` i Visual Studio 2022 (17.14+) eller Visual Studio 2026 och tryck F5, eller:

```
dotnet run --project src/NetInfo
```

Färdigt installationsprogram finns på [rolfit.se/program/netinfo](https://rolfit.se/program/netinfo/) och under [Releases](https://github.com/rolftorgersen-droid/NetInfo/releases/latest).

## Version
Versionsnumret ändras på ett ställe: `Directory.Build.props`. Se [CHANGELOG.md](CHANGELOG.md).

## Integritet
NetInfo läser bara sådant som datorn redan tar emot: namn och signal från Wi-Fi-nät som sänds öppet, och enheter i ditt eget lokala nät.
Vid tillverkaruppslag skickas bara MAC-adressens första sex tecken (tillverkarkoden) till api.macvendors.com – det kan stängas av.
Hastighetstestet använder Cloudflares öppna mätservrar (speed.cloudflare.com).
För att visa din offentliga IP-adress och operatör frågar NetInfo Cloudflare och vid behov ipinfo.io, ipwho.is och api.ipify.org. De tjänsterna ser då din offentliga IP-adress, precis som alla webbplatser du besöker.

## Licens

NetInfo är fritt att använda, ändra och sprida enligt [MIT-licensen](LICENSE). © 2026 Rolf Torgersen.
