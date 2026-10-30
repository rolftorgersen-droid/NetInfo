# Ändringslogg

Alla viktiga ändringar i NetInfo dokumenteras här.
Versionsnumret sätts i `Directory.Build.props` och följer [Semantic Versioning](https://semver.org/lang/sv/).

## [1.0.2] – 2026-10-30

### Ändrat
- Installationsprogrammet är nu litet (några MB i stället för 45 MB). Om .NET 10 Desktop Runtime saknas hämtas och installeras den automatiskt från Microsoft under installationen.

## [1.0.1] – 2026-10-30

### Nytt
- Installationsprogram (`NetInfo-Setup-1.0.1.exe`) byggt med Inno Setup. Programmet är fristående och kräver inte att .NET är installerat. Skapar genväg på Start-menyn (och valfritt på skrivbordet) och kan avinstalleras via Inställningar → Appar.
- GitHub Actions bygger installationsprogrammet automatiskt vid varje push.

## [1.0.0] – 2026-10-30

Första versionen.

### Nytt
- **Översikt** – internetstatus, offentlig IP och operatör, lokal IP, router med svarstid, aktuell anslutning (Wi-Fi med signal eller kabel med länkhastighet) och alla nätverkskort. Rapport kan kopieras.
- **Wi-Fi & signal** – signalstyrka i dBm som uppdateras varje sekund, graf över de senaste två minuterna, kanal, band, Wi-Fi-standard, länkhastighet, säkerhet och kryptering.
- **Enheter i nätet** – söker igenom det egna subnätet med ping och ARP, visar namn, IP, MAC, tillverkare, svarstid och gissad enhetstyp (router, skrivare, mobil, TV, NAS …). Länk till enhetens webbsida när den finns.
- **Diagnos & förslag** – mäter dator → Wi-Fi/kabel → router → operatör → internet, hittar flaskhalsen och ger förbättringsförslag: svag signal, fel band, trång kanal, gammal Wi-Fi-standard, Wi-Fi-kort som begränsar, 100 Mbit-kabel, paketförlust, jitter, dubbel NAT, CGNAT, långsam DNS, IPv6-problem och osäker kryptering. Betyg 0–100 och rapport som kan sparas.
- **Närliggande nät** – alla åtkomstpunkter som hörs med signal, kanal, band, kanalbredd, standard, säkerhet och belastning. Kanaldiagram för 2,4/5/6 GHz och förslag på bästa kanal.
- **Nätverksverktyg** – ping med graf, traceroute, DNS-uppslag med jämförelse av DNS-servrar, portkontroll, Wake-on-LAN och subnätsräknare.
- Mörkt tema med sidomeny, egen ikon (även i aktivitetsfältet), versionsnummer i titelrad, sidomeny och Om-sidan.
- Automatiskt bygge med GitHub Actions vid varje push.
