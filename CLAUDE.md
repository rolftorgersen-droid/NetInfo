# NetInfo – instruktioner för Claude

NetInfo är ett WPF-program (.NET 10, Windows 10/11) av Rolf Torgersen som visar allt om nätverket – Wi-Fi-signal, enheter, närliggande nät – och gör en diagnos med förbättringsförslag.
All text i programmet, i commits och i dokumentation skrivs på **svenska**. Användaren skriver ofta från telefonen.

## Önskemål om ändringar: gör hela kedjan själv

Rolf har gett klartecken till att ändringar publiceras **utan förhandsgranskning**. När han ber om en ändring
eller ny funktion i programmet ska du göra allt nedan utan att fråga om lov för varje steg. Fråga bara om
önskemålet är oklart eller skulle ta bort/förändra befintlig funktion på ett sätt han kanske inte menar.

1. **Gör ändringen** i koden. Följ befintlig stil (se `src/NetInfo/`): svenska texter, tema i `Themes/Theme.xaml`,
   fel ska ge begripliga meddelanden – aldrig krasch.
2. **Höj versionen** i `Directory.Build.props` (`VersionPrefix`, enda stället versionen anges):
   rättningar → PATCH (1.1.0 → 1.1.1), nya funktioner → MINOR (1.1.0 → 1.2.0).
   Höj **alltid** – utan ny version når ändringen inte de installerade programmen.
3. **Skriv i `CHANGELOG.md`** ett nytt avsnitt överst: `## [X.Y.Z] – ÅÅÅÅ-MM-DD` med punkter som börjar med
   `**Nytt**:`, `**Förbättrat**:` eller `**Rättat**:`. Skriv för användaren, inte för utvecklare. Första punkten
   visas i programmets uppdateringsrad, och avsnittet blir text i releasen och på nedladdningssidan.
   Står versionen i `README.md` (`<b>Version X.Y.Z</b>`), uppdatera den också.
4. **Commit, push och PR** mot `main`. Vänta tills arbetsflödet **Bygg** (Windows) är grönt på PR:en.
   Är det rött: läs loggen, rätta och pusha igen. Hoppa aldrig över eller stäng av kontroller.
5. **Merga PR:en** när bygget är grönt. Bygget på `main` publicerar då automatiskt release `vX.Y.Z` på GitHub
   och laddar upp installationsfilen och `version.json` till `rolfit.se/program/netinfo/`.
6. **Kontrollera** att `https://rolfit.se/program/netinfo/version.json` visar den nya versionen (bygget tar
   några minuter efter merge). Svara sedan Rolf kort: vad som ändrades, ny version och länken
   https://rolfit.se/program/netinfo/.

Säg ärligt att programmet inte har körts – det finns ingen Windows-dator i molnmiljön, så kontrollen är att
koden kompilerar och att installationsfilen byggs. Ett fel som bara syns vid körning rättas med en ny version.

## Bra att veta

- Uppdateringar i programmet: `src/NetInfo/Services/Updater.cs` läser `version.json` på rolfit.se (reserv: GitHub-release).
  Samma lösning i alla Rolfs program (CaptureScreen, IPTV Player, Looper2, NetInfo, NetTester, PcCleaner, PcInfo) – håll dem lika.
- Bygget och publiceringen: `.github/workflows/build.yml`. FTP-uppgifterna finns som hemligheter
  (`ROLFIT_FTP_HOST`, `ROLFIT_FTP_USER`, `ROLFIT_FTP_PASSWORD`).
- Nedladdningssidan: `web/template.html` + `web/build_page.py` (byggs och laddas upp automatiskt).
- Kortet på programsidan `rolfit.se/program/`: `web/card.json` (namn, ikon, beskrivning) + `web/program_card.py`.
  Vid publicering hämtar bygget sidan från servern och lägger in/uppdaterar kortet; andra programs kort lämnas orörda.
  Versionen på kortet läses automatiskt från `version.json`.
- `tools/make_oui.py` bygger tillverkarlistan för MAC-adresser.
