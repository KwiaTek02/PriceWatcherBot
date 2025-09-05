# PriceWatcherBot

Discord bot do automatycznego śledzenia cen produktów w popularnych polskich sklepach internetowych.  
Bot cyklicznie sprawdza oferty, zapisuje historię cen w bazie SQLite i informuje o zmianach cen na wskazanych kanałach Discord.  

## ✨ Funkcje

- 📊 Śledzenie ofert z wielu sklepów (MediaMarkt, X-Kom, RTV Euro AGD, Media Expert, inne dzięki ogólnemu parserowi JSON-LD).  
- ⏱️ Automatyczne sprawdzanie cen w interwałach (domyślnie co 60 minut).  
- 💾 Historia cen zapisywana w bazie SQLite.  
- 📩 Powiadomienia o zmianach cen w formie osadzonych wiadomości (embedów).  
- 🖥️ Komendy slash dla łatwej obsługi.  

## ⚙️ Wymagania

- .NET 9.0  
- SQLite  
- Token Discord Bota  
- Node.js + [Playwright](https://playwright.dev/) (do obsługi dynamicznych stron sklepów)  

## 📦 Instalacja i uruchomienie

1. Sklonuj repozytorium:  
   ```bash
   git clone https://github.com/KwiaTek02/PriceWatcherBot.git
   cd PriceWatcherBot
   ```

2. Przywróć zależności NuGet:  
   ```bash
   dotnet restore
   ```

3. Skonfiguruj plik **appsettings.json** (przykład w repo):  
   ```json
   {
     "Discord": {
       "Token": "TWÓJ_TOKEN_BOTA",
       "GuildId": 123456789012345678
     },
     "Database": {
       "Path": "data/tracker.db"
     },
     "Tracker": {
       "CheckIntervalMinutes": 60,
       "UserAgent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) DiscordPriceBot/1.0"
     }
   }
   ```

   ⚠️ Plik `appsettings.json` jest automatycznie kopiowany do katalogu wyjściowego (`bin/Debug/net9.0/`).

4. Zainstaluj zależności Playwright:  
   ```bash
   pwsh bin/Debug/net9.0/playwright.ps1 install
   ```

5. Uruchom bota:  
   ```bash
   dotnet run
   ```

## 💬 Dostępne komendy

- `/track <url>` – dodaje link do śledzenia  
- `/list` – wyświetla listę śledzonych ofert  
- `/checknow <id>` – ręcznie sprawdza cenę  
- `/untrack <id>` – usuwa śledzenie produktu  
- `/setchannel <id> <kanał>` – zmienia kanał powiadomień dla oferty  

## 🗄️ Struktura projektu

- `Commands/TrackModule.cs` – obsługa komend slash  
- `Services/PriceTrackerService.cs` – cykliczne sprawdzanie cen  
- `Services/PriceProviders/*` – integracje z poszczególnymi sklepami  
- `Data/*` – repozytoria i modele danych (SQLite + Dapper)  
- `EmbedFactory.cs` – generowanie powiadomień embed  

## 📜 Licencja

Projekt open-source na licencji MIT.  
