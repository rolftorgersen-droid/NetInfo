<p align="center"><img src="src/NetInfo/Assets/Logo.png" height="90" alt="NetInfo"></p>

# NetInfo

Nätverksinformation **och** nätverksverktyg för Windows. Visar allt om ditt eget nätverk – Wi-Fi-signal,
kanaler, enheter, router och operatör – och det som går att se av omgivningen (närliggande Wi-Fi-nät).
När du ansluter till ett nätverk kan NetInfo köra en diagnos som pekar ut flaskhalsen och föreslår förbättringar.

[![Bygg](https://github.com/rolftorgersen-droid/NetInfo/actions/workflows/build.yml/badge.svg)](https://github.com/rolftorgersen-droid/NetInfo/actions/workflows/build.yml)

## Funktioner

| Sida | Innehåll |
|---|---|
| **Översikt** | Internetstatus, offentlig IP och operatör, lokal IP, router, aktuell anslutning och nätverkskort |
| **Wi-Fi & signal** | Signal i dBm (live, varje sekund) med graf, kanal, band, Wi-Fi-standard, länkhastighet, säkerhet |
| **Enheter i nätet** | Alla enheter i det egna nätet: namn, IP, MAC, tillverkare, svarstid och typ |
| **Diagnos & förslag** | Mäter dator → länk → router → operatör → internet, hittar flaskhalsen, betyg 0–100 och konkreta råd |
| **Närliggande nät** | Alla Wi-Fi-nät som hörs, kanaldiagram och förslag på bästa kanal (2,4 / 5 / 6 GHz) |
| **Nätverksverktyg** | Ping, traceroute, DNS-jämförelse, portkontroll, Wake-on-LAN, subnätsräknare |

### Vad diagnosen kontrollerar
- Wi-Fi-signal, band (2,4 vs 5 GHz), kanalträngsel och kanalbredd
- Om det är datorns Wi-Fi-kort eller routern som begränsar standarden (Wi-Fi 4/5/6/7)
- Kabel ansluten i bara 100 Mbit/s
- Svarstid, jitter och paketförlust till routern respektive internet – så att felet kan placeras i hemmet eller hos operatören
- Dubbel NAT och CGNAT
- DNS-serverns svarstid jämfört med Cloudflare, Google och Quad9
- IPv6, kryptering (öppet/WEP/WPA-TKIP) och VPN
- Hastighetstest som jämförs med länkens kapacitet för att se om Wi-Fi/kabeln eller abonnemanget är flaskhalsen

## Krav
- Windows 10 eller 11
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)
- **Windows 11 (24H2 och senare):** för att se kanal och närliggande nät måste *Platstjänster* vara på,
  inklusive *Låt skrivbordsappar komma åt din plats* (Inställningar → Sekretess och säkerhet → Plats).
  Windows räknar Wi-Fi-skanning som platsinformation. NetInfo använder inte din position.

## Installera
Ladda ned `NetInfo-Setup-x.y.z.exe` och kör den. Saknas .NET 10 Desktop Runtime hämtar installationsprogrammet den automatiskt från Microsoft.
NetInfo läggs på Start-menyn. Avinstallera via Inställningar → Appar.

Installationsprogrammet byggs automatiskt: **Actions → senaste körningen → Artifacts → NetInfo-Setup-x.y.z**.
Vill du bygga det själv: installera [Inno Setup 6](https://jrsoftware.org/isinfo.php), publicera till `publish-installer` och kör
`ISCC /DMyAppVersion=1.0.2 installer\NetInfo.iss`.

## Bygga och köra
Öppna `NetInfo.slnx` i Visual Studio 2022 (17.14+) eller Visual Studio 2026 och tryck F5, eller:

```
dotnet run --project src/NetInfo
```

Varje push till `main` byggs automatiskt i GitHub Actions. Färdig exe finns under **Actions → senaste körningen → Artifacts → NetInfo-win-x64**.

## Version
Versionsnumret ändras på ett ställe: `Directory.Build.props`. Se [CHANGELOG.md](CHANGELOG.md).

## Integritet
NetInfo läser bara sådant som datorn redan tar emot: namn och signal från Wi-Fi-nät som sänds öppet, och enheter i ditt eget lokala nät.
Vid tillverkaruppslag skickas bara MAC-adressens första sex tecken (tillverkarkoden) till api.macvendors.com – det kan stängas av.
Hastighetstestet använder Cloudflares öppna mätservrar (speed.cloudflare.com).
