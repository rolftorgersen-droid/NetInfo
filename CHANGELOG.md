# Ändringslogg

Alla viktiga ändringar i NetInfo dokumenteras här.
Versionsnumret sätts i `Directory.Build.props` och följer [Semantic Versioning](https://semver.org/lang/sv/).

## [1.11.2] – 2026-12-31

- **Nytt**: **NetInfo på engelska.** Välj *Svenska* eller *English* överst under *Inställningar*. Allt följer med: sidorna, diagnosen och dess förslag, ordlistan, avbrottsloggen och rapporterna. Första gången väljs språket efter Windows. Mätningarna är precis som förut, och historik, täckningskartor och enhetsnamn finns kvar när du byter språk.
- **Nytt**: installationsprogrammet och nedladdningssidan finns också på engelska.
- **Rättat**: *Inställningar* och *Om NetInfo* längst ner i menyn kunde hamna utanför fönstret. Menyn är nu tätare, och på låga skärmar går den att rulla.

## [1.10.0] – 2026-12-25

- **Förbättrat**: sidan *Router* är enklare och fungerar likadant för alla märken: modell, adresser och knappen till routerns webbsida. Styrningen av VPN Fusion på ASUS-routrar är borttagen, så NetInfo behöver inte längre någon inloggning till routern.
- **Förbättrat**: texten om integritet under *Om NetInfo* berättar nu vilka tjänster som frågas för att visa din offentliga IP-adress och operatör.

## [1.9.1] – 2026-12-20

- **Förbättrat**: Avbrottsloggen har fått knappen **Spara rapport**. Den sparar en snygg rapport med slutsats, graf och alla händelser som webbsida – i webbläsaren väljer du *Skriv ut → Spara som PDF* och får en PDF att bifoga till operatören. Knappen **Kopiera** finns kvar för att klistra in texten i ett mejl.

## [1.9.0] – 2026-12-20

- **Nytt**: **Avbrottslogg** – låt NetInfo bevaka anslutningen i 30 minuter, 2 timmar, till midnatt eller ett dygn. Varje avbrott och varje period med hög svarstid sparas med klockslag, och programmet visar om felet ligger i Wi-Fi, routern eller hos operatören. Rapporten kan kopieras och skickas till operatören. Datorn hålls vaken medan bevakningen pågår.
- **Nytt**: **Enheter i nätet** minns vad som har setts. Nya enheter sedan förra sökningen markeras med **NY**, och du ser vilka kända enheter som inte svarade.
- **Nytt**: ge enheter egna namn med pennan i listan, t.ex. "TV:n i vardagsrummet". Namnen delas med NetLens, NatVakt och NetTester.
- **Nytt**: **Gör så här** – förslagen i diagnosen har fått knappar som tar dig rätt: till routerns sida, bästa kanal, Täckningskartan, avbrottsloggen eller rätt inställning i Windows.
- **Nytt**: **Vad betyder det?** – små i-knappar vid ord som dBm, kanalbredd, jitter, DNS, DHCP och NAT förklarar ordet när du för musen över dem. Alla förklaringar finns som sökbar ordlista under *Om NetInfo*.
- **Förbättrat**: sidan Signalvandring är borttagen – **Täckningskartan** gör samma sak och mer. Gamla mätpunkter flyttas automatiskt till en egen karta, "Signalvandring (flyttad)".
- **Förbättrat**: *Om NetInfo* är kortare: funktionslistan har ersatts av ordlistan.

## [1.8.0] – 2026-12-19

- **Nytt**: nytt utseende, **Mjuk**: ljus pastellbakgrund, halvgenomskinliga kort med mjuk skugga och rundade hörn, och lila markering för vald sida, valda flikar och huvudknappar. Sidomenyn svävar som en rundad panel, och poängringen och hastighetsmätaren har ljusa spår.
- **Nytt**: statusrutorna i översikten ligger i pastellrutor: Internet i grönt, offentlig IP i blått, lokal IP i lila och router i rosa. Rutorna lyfter mjukt när du för musen över dem, och sidorna glider in när du byter sida.
- **Nytt**: under *Inställningar → Utseende* väljer du **Mjuk (ljus)** eller **Mörk**. Programmet startar om när du byter. Mjuk är standard, och det mörka guldtemat är som tidigare.
- **Förbättrat**: när Windows döljer Wi-Fi-uppgifterna (platstjänster avstängda) visar diagnosen det även när det bara gäller den egna anslutningen.

## [1.7.2] – 2026-12-12

- **Förbättrat**: nytt guldtema som matchar programikonen, med varm grafitgrå bakgrund. Varningar visas nu i orange så att de syns tydligt.
- **Förbättrat**: Ramen längst upp (titelraden) har samma färger som programmet i Windows 11.

## [1.7.1] – 2026-12-12

- **Förbättrat**: NetInfo har fått en ny, gul programikon och logotyp, så att programmet är lättare att känna igen på skrivbordet och i aktivitetsfältet.

## [1.7.0] – 2026-12-08

- **Nytt**: Till webben – spara täckningskartan som en fil och öppna den på rolfit.se/tackning i mobilen eller på en annan dator. Planritning, signal per band, hastighet och förslag följer med.
- **Nytt**: Från webben – hämta in mätningar som gjorts med mobilen på rolfit.se/tackning, eller en karta som skapats där.
- **Nytt**: lagret Mobil på täckningskartan visar mobilens mätningar (hastighet ut till rolfit.se).

## [1.6.0] – 2026-12-08

- **Nytt**: förslag på Täckningskartan – NetInfo räknar fram en bättre plats för routern utifrån dina mätningar och visar den som en ring på kartan, med hur många platser som väntas få bra signal.
- **Nytt**: förslag på var en mesh-nod gör mest nytta när det finns svaga platser kvar.
- **Nytt**: kanalråd för 2,4 och 5 GHz utifrån alla grannät som hördes i hemmet.
- **Nytt**: före och efter – spara mätningen, ändra något (t.ex. flytta routern) och mät om på samma platser för att se skillnaden i signal och hastighet.

## [1.5.0] – 2026-12-08

- **Nytt**: Hastighet i hemnätet på Täckningskartan – mät Wi-Fi-nätets verkliga hastighet mot en delad mapp på din NAS (t.ex. Synology). Bredbandet påverkar inte resultatet.
- **Nytt**: varje mätpunkt kan också mäta upp- och nedladdning mot NAS:en, och kartan har fått lagret Hastighet som visar var nätet är snabbt och var det är långsamt.
- **Förbättrat**: punktdetaljerna och sammanfattningen visar hastigheten – snabbast, långsammast och hur stor del av ytan som klarar minst 100 Mbit/s.

## [1.4.0] – 2026-12-08

- **Nytt**: sidan Täckningskarta – lägg in en planritning (eller börja med en tom ruta), markera routern och mät på olika ställen. NetInfo ritar en värmekarta över hela ytan som visar var Wi-Fi är starkt och var det är svagt.
- **Nytt**: kartan kan visas för den anslutning datorn faktiskt fick, eller per band (2,4, 5 och 6 GHz) – varje mätning skannar också närliggande nät.
- **Nytt**: klicka på en mätpunkt för att se signal, länkhastighet, åtkomstpunkt, ditt nät per band och hur många grannät som ligger på samma kanal.
- **Nytt**: sammanfattning med hur stor del av ytan som har bra signal, var det är svagast och åt vilket håll från routern de svaga platserna ligger.
- **Nytt**: flera kartor, t.ex. en per våning, och kartan kan sparas som bild (PNG).

## [1.3.0] – 2026-11-28

- **Nytt**: sidan Router – modell och adresser för din router, och på ASUS-routrar även VPN Fusion: slå på och av direkt i NetInfo, utan att logga in i routerns webbsida.
- **Nytt**: välj vilka enheter i nätet som ska gå via VPN, med en bock per enhet.
- **Nytt**: jämför hastigheten med och utan VPN med ett klick – NetInfo växlar själv, mäter båda och säger om VPN är flaskhalsen.

## [1.2.3] – 2026-11-28

- **Rättat**: operatören saknades i hastighetstestet och historiken, så VPN kunde inte kännas igen. Operatören hämtas nu även från reservtjänster om Cloudflare inte lämnar den.
- **Förbättrat**: VPN känns igen redan vid första mätningen när trafiken går ut via en känd VPN-tjänst eller ett serverbolag, och markeras med **troligen VPN** i historiken.

## [1.2.2] – 2026-11-28

- **Förbättrat**: historiken under *Hastighetstest* har en bredare kolumn för nätverk och operatör. Nätets namn klipps inte längre av, och operatören visas på en egen rad – med **troligen VPN** när mätningen gått ut via en annan operatör än vanligt.

## [1.2.1] – 2026-11-28

- **Rättat**: hastighetstestet visade för låg slutsiffra jämfört med mätaren under testet. Tiden det tog att stänga anslutningarna efter mätningen räknades med – via VPN kunde det dra ner resultatet rejält. Nu räknas bara själva mätningen.
- **Förbättrat**: uppstarten räknas inte med i resultatet förrän hastigheten hunnit stabilisera sig, vilket ger rättvisare värden via VPN och med lång svarstid.
- **Nytt**: resultatet visar både **snitt** och **topp** (bästa sekunden), och förklarar om hastigheten varierade mycket under testet.
- **Nytt**: hastighetstestet känner igen när trafiken går ut via en annan operatör än vanligt – till exempel **VPN i routern** – och jämför bara med tidigare mätningar som gått samma väg.

## [1.2.0] – 2026-11-14

- **Nytt**: sidan **Hastighetstest** – mät ping, jitter, nedladdning och uppladdning med en mätare som visar hastigheten medan testet pågår.
- **Nytt**: hastighetstestet visar vad som begränsar: jämför resultatet med vad **Wi-Fi-länken eller kabeln** klarar och säger om det är den eller internetabonnemanget som sätter gränsen.
- **Nytt**: resultatet jämförs med **tidigare mätningar på samma nät** ("20 % långsammare än vanligt") och sparas i historiken – syns även under *Diagnos & förslag*.
- **Nytt**: *Om NetInfo* visar **Nytt i den här versionen**.

## [1.1.0] – 2026-11-05

- **Nytt**: NetInfo uppdaterar sig självt. Vid start och var tolfte timme letar programmet efter en ny version på **rolfit.se/program/netinfo**. Finns en visas en rad överst i fönstret med *Installera nu*, *Nyheter*, *Senare* och *Hoppa över*. Kan stängas av under *Inställningar*.
- **Nytt**: förslag på **snabbkoll när datorn ansluter till ett nytt nätverk** (hotell, café, hos någon annan). Snabbkollen tar cirka 15 sekunder.
- **Nytt**: **säkerhetskoll av nätet** – upptäcker inloggningssidor (captive portal), varnar om ett främmande eller öppet nät är satt som *Privat* i Windows och påminner om okrypterat Wi-Fi.
- **Nytt**: **Signalvandring** – mät i varje rum och få en tabell över var signalen är svag, vilken åtkomstpunkt som används och råd om var en mesh-nod gör mest nytta.
- **Nytt**: **historik per nätverk** – varje diagnos sparas, och diagnossidan jämför med tidigare mätningar ("20 % långsammare än vanligt").
- **Nytt**: rapporten kan sparas som **webbsida** (snygg, kan skrivas ut eller sparas som PDF) eller som textfil.
- **Nytt**: **Öppna routerns inställningar** och routerns modell (via UPnP) på Översikt.
- **Nytt**: sidan **Inställningar** med uppdateringar, nya nätverk, tillverkaruppslag och sparade mätningar.
- **Förbättrat**: **enhetssökningen** går mycket snabbare (alla adresser pingas samtidigt och Windows ARP-lista läses i stället för att vänta på varje adress). Fler enheter får namn via NetBIOS, Bonjour/mDNS och UPnP, och modell visas för t.ex. TV, högtalare och skrivare. Tillverkaren hämtas från en **inbyggd lista** i stället för att slås upp online en i taget.
- **Förbättrat**: **dubbel NAT** avgörs nu säkert genom att fråga routern om dess adress mot internet (UPnP). Operatörers privata 10.x-adresser ger inte längre en felaktig varning.
- **Rättat**: på bärbara datorer med liten skärm eller hög skalning kunde fönstret hamna utanför skärmen så att titelraden inte syntes. Fönstret anpassar sig nu till skärmen.
- **Rättat**: i Windows 11 24H2 och senare visades "inte ansluten" när Windows dolde Wi-Fi-uppgifterna. Nu förklaras det, och knappen *Tillåt åtkomst* visar Windows egen fråga om platsåtkomst.
- **Ändrat**: installeras för den egna användaren utan administratörsrättigheter och är fristående (.NET behövs inte). En äldre version installerad för alla användare tas bort automatiskt.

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
