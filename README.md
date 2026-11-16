# كريدي — Kridi

Application mobile (Flutter) bach mol l7anout ysiyer **lkridi dyal zboun** b sohoula, bla internet.

## Fonctionnalités
- Liste dyal zboun b recherche o ch7al ba9i 3la kol wa7d
- Tsjil «كريدي» (khda) o «خلص» (khlles) m3a l'historique
- Rappel b **WhatsApp** f click wa7d
- Interface b l3arbia (RTL)
- Freemium: 15 zboun fabor, Premium bla limite
- **Kridi f WhatsApp** 🎙️: mol l7anout kaysifet message wla vocal b darija
  («zid 50 l mohamed khda zit»), o l'carnet kayt3mmer bo7do. Kolchi kaytsynchronisa m3a l'app.

## Lancer l'app
```bash
flutter pub get
flutter run
```

## Tests
```bash
flutter test
```

## Serveur WhatsApp (.NET)

Dossier [`server/`](server/README.md): ASP.NET Core (.NET 10), webhook WhatsApp Cloud API,
transcription Azure Speech (ar-MA), fhem dyal darija (règles + Claude), o API dyal synchronisation.

```bash
cd server
dotnet test
dotnet run --project src/Kridi.Server
```

## Roadmap
- [ ] Paiement Premium (Google Play Billing)
- [ ] Backup (Google Drive / Firebase)
- [ ] Rapports chhariya
