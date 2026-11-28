# Audyt Cyberbezpieczeństwa — Smart Factory CMMS (Wdrożenie Produkcyjne na VPS)

> [!WARNING]
> **POUFNE — NIE COMMITUJ NA PUBLICZNY GITHUB PRZED ZAŁATANIEM PODATNOŚCI!**
> Ten dokument zawiera gotową mapę krytycznych luk w publicznym repozytorium `NiCodem0S/smart-factory-cmms`. Przechowuj go lokalnie (lub dodaj `docs/SECURITY_AUDIT_VPS.md` do `.gitignore`) dopóki blokery z sekcji **C1–C4** i **H1–H8** nie zostaną usunięte i zweryfikowane.

**Data audytu:** 2026-11-28  
**Zakres:** Backend ASP.NET Core 8 (`api/`), Frontend React/Vite (`ui/`), SignalR (`TelemetryHub`), Redis (`compose.simulation.yaml`), SQL Server, ingestia IoT (`/api/telemetry/ingest`), historia Git, zależności (NuGet / npm) oraz architektura wdrożenia na Linux VPS.  
**Metoda:** Scalony audyt white-box (pełny przegląd kodu, weryfikacja historii Git i modelowanie zagrożeń VPS). Kod aplikacji nie był modyfikowany.

---

## 1. Podsumowanie Wykonawcze

| ID | Poziom | Zagrożenie | Skutek na produkcji |
| --- | :---: | --- | --- |
| **C1** | 🔴 Krytyczne | `DatabaseSeeder` uruchamia się bezwarunkowo przy każdym starcie i resetuje hasła 5 kont (w tym `SuperAdmin`) na publiczne `TestPassword123!` + awansuje `Role IS NULL` do `SuperAdmin` | Natychmiastowe przejęcie pełnej kontroli po każdym restarcie aplikacji |
| **C2** | 🔴 Krytyczne | `Jwt:SecretKey` wyciekł do publicznej historii Gita (`7a71ab0`) i nadal jest używany lokalnie w `appsettings.Development.json` | Podrobienie ważnego JWT z dowolną rolą (`SuperAdmin`) bez logowania |
| **C3** | 🔴 Krytyczne | Krytyczny IDOR/BOLA i brak ról w legacy `WorkOrdersController` (`/api/workorders`) | Dowolny `Technician` czyta, edytuje i **usuwa** zlecenia ze wszystkich hal |
| **C4** | 🔴 Krytyczne | Brak rate-limitingu + podatności L7 DDoS (CPU na `login`, anonimowy SQL hit na `ingest`, OOM w `PredictiveHealthController`, omijanie cache w `AnalyticsController`) | Brute-force haseł, zalanie SQL i `OutOfMemoryException` na małym VPS |
| **H1** | 🟠 Wysokie | Brak obsługi reverse proxy (`UseForwardedHeaders`, `UseHsts`) i sztywny CORS `localhost:5173` + pułapka `SameSite=Lax` między domenami | Zepsute HTTPS/sesje/IP logów, zablokowanie wszystkich użytkowników przez rate-limiter, presja na niebezpieczny CORS |
| **H2** | 🟠 Wysokie | Redis bez hasła (`requirepass`/ACL) i bez `--maxmemory`, brak izolacji sieciowej, SQL Server + pułapka Docker omijającego UFW | Pełny dostęp do stanu fabryki z sieci lub OOM Killer na VPS |
| **H3** | 🟠 Wysokie | Brak natychmiastowego unieważniania JWT (10 min) i połączeń SignalR po dezaktywacji, zmianie roli lub zmianie hali | Dezaktywowany/zdegradowany pracownik nadal steruje fabryką i podsłuchuje starą halę |
| **H4** | 🟠 Wysokie | Luki izolacji między halami (multi-tenancy) w `MaintenanceController` i `PlanningController` | Edycja produktów obcych hal, wyciek nazw linii, wolumenów zmian i listy `SuperAdminów`, enumeracja GUID kont |
| **H5** | 🟠 Wysokie | Wyciek JWT w query stringu SignalR (`?access_token=`) | Aktywne tokeny dostępu zapisują się jawnie w `access.log` Nginx/Caddy |
| **H6** | 🟠 Wysokie | Brak nagłówków bezpieczeństwa HTTP (`CSP`, `X-Frame-Options`, `nosniff`, `Referrer-Policy`) + CSRF same-site z subdomen na `/api/auth/*` | Clickjacking panelu sterowania fabryką, brak warstwy obrony przed XSS, wylogowywanie/odświeżanie z subdomeny |
| **H7** | 🟠 Wysokie | Potencjalny SSRF na `SlackWebhookUrl` (`SettingsController`) przy podpinaniu wysyłki alertów | Odczyt metadanych chmury (`169.254.169.254`) i skanowanie wewnętrznych usług VPS |
| **H8** | 🟠 Wysokie | Znane podatności High CVE w `AutoMapper 16.1.1` (2× `NU1903`), starszy `JwtBearer 8.0.13`, beta `vite@8.0.0-beta.13`, brak limitu rozmiaru logów Seriloga | DoS w bibliotece mapowania, ryzyko zapełnienia dysku VPS logami, niezałatane pakiety |
| **M1–M6** | 🟡 Średnie | Integralność IoT (backfill 7 dni, brak limitu `TotalProduced`, `OverflowException`), brak walidacji części DTO (`Dashboard`, `Maintenance`), wyciek wyjątków SQL/Redis do `HallAdmin`, niesprzątana tabela `RefreshTokens`, brak audit logu, Google Fonts (RODO/CSP) | Fałszowanie incydentów i liczników, HTTP 500 / log flooding, puchnięcie bazy, wycieki diagnostyki |
| **L1–L6** | 🟢 Niskie | Timing oracle na `/api/auth/login` (enumeracja e-maili), słaba polityka haseł (tylko `min 8`), brak MFA dla `SuperAdmin`, `AllowedHosts: "*"`, brak `AddServerHeader = false`, artefakty robocze w katalogu (`.github/workflows/*.zip`, nazwa hosta w `c266e2f`) | Enumeracja kont, słabe hasła, fingerprinting serwera |

> [!CAUTION]
> **Blokery bezwzględne:** **C1 + C2 + C3** sprawiają, że w obecnej postaci aplikacja wystawiona na VPS może zostać w pełni przejęta w kilkanaście sekund przez każdego, kto zajrzy do publicznego repozytorium.

---

## 2. Podatności KRYTYCZNE (Blokery Wdrożenia)

### C1. Bezwarunkowy `DatabaseSeeder` na produkcji — stały backdoor i eskalacja uprawnień
- **Lokalizacja:** [Program.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Program.cs#L193-L206), [DatabaseSeeder.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Data/DatabaseSeeder.cs#L12-L172)
- **Opis:**
  - `DatabaseSeeder.Seed(context)` uruchamia się na **każdym starcie**, również gdy `ASPNETCORE_ENVIRONMENT=Production`.
  - Dla 5 kont (`admin@smartfactory.com`, `kierownik.hala1@smartfactory.com`, `kierownik.hala2@smartfactory.com`, `technician@smartfactory.com`, `technician.hala2@smartfactory.com`) gałęzie `else` **nadpisują hasło** jawnym hasłem z publicznego repo (`TestPassword123!`), przywracają rolę oraz `IsActive = true`. Każda zmiana hasła lub dezaktywacja konta przepada przy restarcie VPS/kontenera.
  - Linie [DatabaseSeeder.cs:52-54](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Data/DatabaseSeeder.cs#L52-L54) wykonują przy każdym starcie:
    `UPDATE [Users] SET [Role] = 'SuperAdmin' WHERE [Role] = 'Admin' OR [Role] IS NULL;` — ukryta ścieżka eskalacji do `SuperAdmin` dla dowolnego rekordu z brakującą rolą.
- **Naprawa:**
  1. Uruchamiać seeder danych demo wyłącznie warunkowo:
     ```csharp
     if (app.Environment.IsDevelopment() || builder.Configuration.GetValue<bool>("Seed:Enabled"))
     {
         DatabaseSeeder.Seed(context);
         SimulationProfileSeeder.Seed(context);
     }
     ```
  2. Usunąć wszystkie gałęzie `else` nadpisujące `PasswordHash`, `Role` i `IsActive` istniejących użytkowników.
  3. Usunąć raw SQL `UPDATE [Users] SET [Role] = 'SuperAdmin' ...` z kodu startowego (jednorazowe korekty danych przenosić do migracji EF).
  4. Na produkcji tworzyć pierwszego `SuperAdmina` wyłącznie, gdy `Users` jest puste — z hasłem pobieranym ze zmiennej środowiskowej (np. `Bootstrap__AdminPassword`) i wymuszeniem zmiany przy pierwszym logowaniu.

### C2. Wyciek klucza podpisującego `Jwt:SecretKey` do publicznej historii Gita
- **Lokalizacja:** Commit `7a71ab0` (`api/appsettings.json`), usunięty w `55379ae`, lecz **nadal obecny w publicznej historii repozytorium** oraz identyczny z aktualnym lokalnym [appsettings.Development.json](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/appsettings.Development.json#L2-L4). Konfiguracja walidacji: [Program.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Program.cs#L83-L115), [JwtService.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Services/JwtService.cs#L21-L31).
- **Scenariusz ataku:** Ponieważ `Jwt:Issuer` (`SmartFactoryCMMS.Api`) i `Jwt:Audience` (`SmartFactoryCMMS.UI`) są jawne w [appsettings.json](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/appsettings.json#L36-L40), każdy kto wyciągnie sekret z `git show 7a71ab0:api/appsettings.json`, może lokalnie podpisać dowolny token HMAC-SHA256 z `Role: SuperAdmin` i dowolnym `NameIdentifier`, przejmując API i SignalR bez logowania.
- **Naprawa:**
  1. Traktować stary klucz jako trwale skompromitowany — wygenerować nowy klucz o entropii min. 256 bitów (`openssl rand -base64 48`), podmienić go lokalnie oraz na VPS przekazywać **wyłącznie** przez zmienną środowiskową `Jwt__SecretKey` (plik `/etc/smartfactory/api.env` z `chmod 600`).
  2. Dodać przy starcie aplikacji twardą walidację: `if (Encoding.UTF8.GetByteCount(jwtSecretKey) < 32) throw new InvalidOperationException(...)` oraz blokadę znanych kluczy deweloperskich w `Production`.
  3. Opcjonalnie wyczyścić historię (`git filter-repo`), pamiętając że nie zastępuje to rotacji klucza.

### C3. Krytyczny IDOR / BOLA i brak autoryzacji ról w `WorkOrdersController` (`/api/workorders`)
- **Lokalizacja:** [WorkOrdersController.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Controllers/WorkOrdersController.cs#L10-L93), [WorkOrderRepository.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Repositories/WorkOrderRepository.cs#L21-L114)
- **Opis:** W przeciwieństwie do nowego `MaintenanceController`, starszy `/api/workorders` ma wyłącznie `[Authorize]` (bez ról), a `WorkOrderRepository` nie wstrzykuje `IUserContext` i nie sprawdza przynależności do hali.
- **Skutek:** Zalogowany `Technician` z Hali B może:
  - `GET /api/workorders` / `GET /api/workorders/{id}` — czytać wszystkie zlecenia Hali A (wyciek danych między halami),
  - `POST /api/workorders` — tworzyć zlecenia dla maszyn w obcych halach,
  - `PUT /api/workorders/{id}` — nadpisywać dowolne pola (`Status`, `Type`, `AssignedUserId`) bez whitelisty (mass assignment),
  - `DELETE /api/workorders/{id}` — **usuwać dowolne zlecenia w całej fabryce** (w `MaintenanceController` usuwanie mają tylko `SuperAdmin` i `HallAdmin` swojej hali).
- **Naprawa:** Usunąć nieużywany legacy `WorkOrdersController` + `WorkOrderRepository` (UI korzysta wyłącznie z `/api/maintenance/workorders`), albo natychmiast wdrożyć w nim izolację hal przez `IUserContext`, ograniczenie `DELETE` do `SuperAdmin,HallAdmin` oraz ścisłą walidację DTO.

### C4. Brak Rate Limitingu + wektory L7 DDoS (CPU, DB, OOM) i Brute-Force
- **Lokalizacje:** [Program.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Program.cs#L171-L208), [AuthController.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Controllers/AuthController.cs#L72-L106), [TelemetryIngestController.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Controllers/TelemetryIngestController.cs#L14-L24), [TelemetryIngestionService.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Services/TelemetryIngestionService.cs#L80-L101), [AnalyticsController.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Controllers/AnalyticsController.cs#L54-L83), [PredictiveHealthController.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Controllers/PredictiveHealthController.cs#L40-L54) i [L187-L195](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Controllers/PredictiveHealthController.cs#L187-L195), [IncidentsController.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Controllers/IncidentsController.cs#L59-L63)
- **Konkretne wektory ataku:**
  1. **Brute-force i CPU Exhaustion na `POST /api/auth/login`:** Brak rate-limitingu i blokady konta (lockout). Każde żądanie dla istniejącego e-maila uruchamia PBKDF2 (`PasswordHasher<User>`), więc 50–100 równoczesnych żądań wysyca 100% vCPU małego VPS-a.
  2. **Anonimowy DB-DoS na `POST /api/telemetry/ingest` (`[AllowAnonymous]`):** Limit 180 próbek/min działa dopiero **po** zapytaniu SQL `SingleOrDefaultAsync(m => m.DeviceKeyHash == keyHash)`. Każdy bot z losowym nagłówkiem `X-Device-Key` uderza bezpośrednio w SQL Server i może wysyłać payload do domyślnych ~30 MB (brak `[RequestSizeLimit]`), a limit 100 próbek sprawdzany jest dopiero po pełnej deserializacji JSON.
  3. **Bomba OOM + DB Flooding w `POST /api/predictive/recalculate`:** Każdy `Technician` może wywoływać `POST /api/predictive/recalculate` w pętli, bez końca dopisując rekordy do `MachinePredictions`. Co krytyczne, linie [187–191](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Controllers/PredictiveHealthController.cs#L187-L191) wykonują `.Where(p => machineIds.Contains(p.MachineId)).ToListAsync()` **bez `.Take()` i bez grupowania w SQL**, ładując **całą historię tabeli do RAM** — po napompowaniu tabeli każde otwarcie Analytics / Machine Details kończy się `OutOfMemoryException`.
  4. **Omijanie cache i ciężkie skany SQL:** Każdy `Technician` może wywoływać `GET /api/analytics?range=90d&refresh=true` (omija 30-sekundowy `IMemoryCache`), `GET /api/analytics/export?range=90d` (w ogóle nie używa cache) oraz `GET /api/incidents?range=all` (timeout 60 s) równolegle, blokując SQL Server na VPS-ie z 2–4 GB RAM.
  5. **Brak limitu połączeń SignalR:** Zalogowany użytkownik może otworzyć setki/tysiące WebSocketów do `/hubs/telemetry`, a każde `JoinHall`/`JoinMachine` robi zapytanie do DB.
- **Naprawa:**
  - Skonfigurować wbudowany `AddRateLimiter()` / `UseRateLimiter()` (kod `429`):
    - `login` / `refresh`: np. 5–10 req/min/IP + licznik nieudanych prób per konto (blokada 15 min po 10 błędach),
    - `ingest`: limit per IP przed zapytaniem do DB + lekki cache z krótkim TTL (np. 15–30 s) dla błędnych/poprawnych hashy kluczy + `[RequestSizeLimit(65_536)]`,
    - `reports`: restrykcyjny limit na `/api/analytics*`, `/api/incidents?range=all`, `/api/predictive/recalculate`,
    - globalny limit `MaxRequestBodySize` w Kestrelu (np. 512 KB – 1 MB).
  - W `PredictiveHealthController`: ograniczyć `POST /api/predictive/recalculate` do `SuperAdmin,HallAdmin` (plus cooldown np. 1 zapis/min na halę) i przepisać pobieranie `storedPredictions` tak, by SQL zwracał wyłącznie **najnowszy 1 wiersz per maszyna**.
  - W `AnalyticsController`: ograniczyć parametr `refresh=true` do `SuperAdmin,HallAdmin` (z minimalnym odstępem) i korzystać z cache także dla `/export`.
  - Ograniczyć liczbę równoczesnych połączeń SignalR per użytkownik (np. max 5–10) i skonfigurować `MaximumReceiveMessageSize`.

---

## 3. Podatności WYSOKIE

### H1. Brak gotowości do pracy za Reverse Proxy (`UseForwardedHeaders`, `UseHsts`, CORS, `SameSite`)
- **Lokalizacja:** [Program.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Program.cs#L93), [L119-L128](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Program.cs#L119-L128), [L179-L186](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Program.cs#L179-L186), [AuthController.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Controllers/AuthController.cs#L49-L56)
- **Problemy:**
  - **Brak `app.UseForwardedHeaders()`:** Za Nginx/Caddy `RemoteIpAddress` wynosi zawsze `127.0.0.1` — psuje to IP w `Settings → Active Login Sessions`, a rate-limiter po IP po jednym ataku zablokuje **wszystkich** użytkowników. Dodatkowo `Request.IsHttps` jest `false`, przez co `UseHttpsRedirection` może wpadać w pętlę przekierowań.
  - **Sztywny CORS:** `WithOrigins("http://localhost:5173", "https://localhost:5173")` z `AllowAnyHeader()` i `AllowAnyMethod()`. Na VPS przestanie działać i prowokuje do groźnego „szybkiego fixa” (`SetIsOriginAllowed(_ => true)` + `AllowCredentials()` = pełny cross-origin takeover).
  - **Pułapka `SameSite=Lax` + `Secure=true`:** Jeśli UI i API zostaną umieszczone na **różnych domenach rejestrowalnych**, przeglądarka zablokuje ciasteczko `cmms_refresh_token` i wyloguje użytkownika. Najbezpieczniejszy wariant to wspólna domena: `/` (statyczne `dist/`) i `/api` + `/hubs` (proxy do Kestrela) za tym samym Nginx/Caddy.
  - **Brak `app.UseHsts()`** w `Production` i `RequireHttpsMetadata = false` w `AddJwtBearer`.
- **Naprawa:**
  - Dodać `UseForwardedHeaders()` jako pierwszy middleware z jawnie wpisanym `KnownProxies` (wyłącznie `IPAddress.Loopback` / IP kontenera proxy, nigdy „zaufaj wszystkim”, by uniknąć spoofingu `X-Forwarded-For`).
  - Przenieść listę originów do konfiguracji `Cors:AllowedOrigins` i zawęzić metody/nagłówki.
  - Włączyć `if (!app.Environment.IsDevelopment()) app.UseHsts();`.

### H2. Niezabezpieczony Redis, SQL Server i pułapka Docker + UFW
- **Lokalizacja:** [compose.simulation.yaml](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/compose.simulation.yaml#L1-L17), [appsettings.json](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/appsettings.json#L2-L4), [RedisConnectionProvider.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Services/RedisConnectionProvider.cs#L33-L43)
- **Problemy:**
  - Redis działa bez `--requirepass` / ACL i bez `--maxmemory`. Mimo obecnego bindowania do `127.0.0.1`, każdy lokalny proces na VPS ma pełny dostęp do stanu fabryki, a niekontrolowany wzrost danych może uruchomić OOM Killera.
  - **Docker omija UFW:** Docker dodaje reguły bezpośrednio do łańcucha `DOCKER` w `iptables` przed regułami UFW. Wystawienie `"6379:6379"` lub `"1433:1433"` bez prefiksu `127.0.0.1:` (lub publikacji w wewnętrznej sieci) wystawi Redis/SQL publicznie mimo włączonego `ufw deny`. Otwarty Redis to natychmiastowy cel botów (RCE / `FLUSHALL`).
  - SQL Server na Linuksie nie użyje `Integrated Security` — ryzyko użycia konta `sa`, braku `Encrypt=True` lub `TrustServerCertificate=True`.
- **Naprawa:**
  - Redis: `--requirepass` / ACL + wyłączenie komend administracyjnych (`CONFIG`, `FLUSHALL`, `EVAL`) + `--maxmemory 256mb --maxmemory-policy noeviction` + wewnętrzna sieć Dockera bez publikowania portu na hosta.
  - SQL Server: dedykowany login aplikacyjny z uprawnieniami wyłącznie `db_datareader` + `db_datawriter` (osobny login do migracji), port 1433 wyłącznie wewnętrznie, szyfrowane połączenie (`Encrypt=True`).

### H3. Brak natychmiastowego unieważniania Access Tokenów JWT i sesji SignalR
- **Lokalizacja:** [Program.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Program.cs#L86-L115), [JwtService.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Services/JwtService.cs#L33-L58), [TelemetryHub.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Hubs/TelemetryHub.cs#L9-L38)
- **Opis:** Przy dezaktywacji użytkownika, zmianie jego roli, zmianie hali lub resecie hasła w `TeamController` (oraz przy wylogowaniu) odwoływane są wyłącznie `RefreshTokens`. Wydany wcześniej JWT pozostaje ważny do 10 minut, a aktywne połączenie WebSocket w `TelemetryHub` nadal odbiera telemetrię ze starej hali aż do wygaśnięcia połączenia.
- **Naprawa:** Przechowywać w Redis lekki `user:sec-stamp:{userId}` (lub `jti` revocations z TTL 10 min) sprawdzany w `JwtBearerEvents.OnTokenValidated`, inkrementować go przy dezaktywacji/zmianie roli/hali/hasła oraz zrywać aktywne połączenia SignalR danego użytkownika.

### H4. Luki izolacji między halami (Multi-Tenancy) w `MaintenanceController` i `PlanningController`
- **Lokalizacje:**
  1. [MaintenanceController.cs:417-426, 532-537](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Controllers/MaintenanceController.cs#L417-L426): `AssignedUserId` sprawdza wyłącznie `u.IsActive`, bez weryfikacji przynależności użytkownika do hali maszyny. Pozwala to przypisywać zlecenia pracownikom obcej hali i enumerować GUID-y użytkowników (`"Assigned user not found"`).
  2. [MaintenanceController.cs:171](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Controllers/MaintenanceController.cs#L171): `usersQuery.Where(u => u.FactoryHallId == hallId || u.Role == UserRole.SuperAdmin)` ujawnia zwykłym `Technikom` listę wszystkich `SuperAdminów` (ID + pełne nazwiska).
  3. [PlanningController.cs:187-214](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Controllers/PlanningController.cs#L187-L214): `HallAdmin` z Hali A może edytować (`PUT`) globalny produkt używany przez linie w Hali B (ochrona istnieje tylko na `DELETE`), a odpowiedź zwraca nazwy wszystkich przypisanych linii z obcych hal (`product.ProductionLines.Select(l => l.Name)`).
  4. [PlanningController.cs:103-106](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Controllers/PlanningController.cs#L103-L106): `shiftTotalLogs` agreguje `db.ProductionLogs` ze **wszystkich hal** zamiast z `effectiveHallId`, ujawniając wolumen produkcji innych hal.
- **Naprawa:** Egzekwować przynależność `AssignedUserId` do hali maszyny, odfiltrować `SuperAdminów` z widoku obciążenia dla `Technician`, ograniczyć edycję produktów wielohalowych do `SuperAdmin` oraz zawsze filtrować zwracane nazwy linii i `shiftTotalLogs` przez `effectiveHallId`.

### H5. Wyciek Access Tokenu JWT w query stringu SignalR (`?access_token=...`)
- **Lokalizacja:** [Program.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Program.cs#L97-L102), [useTelemetrySubscription.ts](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/ui/src/hooks/useTelemetrySubscription.ts#L28-L29)
- **Ryzyko:** Połączenie WebSocket przesyła ważny JWT w parametrze URL `?access_token=...`. Domyślny `access.log` Nginx/Caddy loguje pełny `$request_uri`, zapisując ważne tokeny w plikach logów, systemach monitoringu i kopiach zapasowych.
- **Naprawa:**
  - Minimalnie (natychmiast): w Nginx wyłączyć logowanie query stringa na `location /hubs/` (`access_log off;` lub własny `log_format` używający `$uri` zamiast `$request_uri`).
  - Docelowo: zastąpić pełny JWT w URL jednorazowym, krótkowiecznym (15 s) ticketem z Redis (`POST /api/auth/ws-ticket`).

### H6. Brak nagłówków bezpieczeństwa HTTP i luka CSRF same-site z subdomen
- **Lokalizacja:** [Program.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Program.cs#L171-L189), [AuthController.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Controllers/AuthController.cs#L49-L56)
- **Ryzyko:**
  - Brak `Content-Security-Policy`, `X-Frame-Options: DENY` / `frame-ancestors 'none'` (Clickjacking panelu sterowania fabryką), `X-Content-Type-Options: nosniff` (jest tylko na CSV), `Referrer-Policy`, `Permissions-Policy`.
  - Choć Access Token jest w pamięci JS (świetnie!), przy XSS nadal można go ukraść — CSP jest główną warstwą ochronną.
  - `SameSite=Lax` nie chroni przed **inną subdomeną tej samej domeny** (np. skompromitowane `blog.twojadomena.pl` może wysłać `POST /api/auth/logout` lub `/api/auth/refresh` z ciasteczkiem sesyjnym).
- **Naprawa:** Dodać nagłówki w Nginx/Caddy i middleware API oraz na endpointach cookie-based (`/api/auth/refresh`, `/api/auth/logout`, `/api/auth/sessions/*`, `/api/auth/change-password`) weryfikować nagłówek `Origin` lub wymagać niestandardowego nagłówka (np. `X-Requested-With: SmartFactoryCMMS`), który wymusza CORS preflight.
  ```nginx
  add_header Content-Security-Policy "default-src 'self'; connect-src 'self' wss://twojadomena.pl; img-src 'self' data:; style-src 'self' 'unsafe-inline'; font-src 'self'; frame-ancestors 'none'; base-uri 'self'" always;
  add_header X-Content-Type-Options "nosniff" always;
  add_header X-Frame-Options "DENY" always;
  add_header Referrer-Policy "strict-origin-when-cross-origin" always;
  add_header Permissions-Policy "geolocation=(), microphone=(), camera=()" always;
  add_header Strict-Transport-Security "max-age=31536000; includeSubDomains" always;
  ```

### H7. Potencjalny SSRF na `SlackWebhookUrl`
- **Lokalizacja:** [SettingsController.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Controllers/SettingsController.cs#L406-L415)
- **Ryzyko:** Walidacja akceptuje dowolny URL `https://`. Gdy zostanie podpięta realna wysyłka webhooków, brak białej listy hosta i blokady sieci prywatnych (`127.0.0.0/8`, `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, `169.254.169.254`, `::1`) oraz DNS rebindingu otworzy klasyczny SSRF do wewnętrznych usług VPS i metadanych chmury.
- **Naprawa:** Ograniczyć host do białej listy (`hooks.slack.com`), zablokować przekierowania (`AllowAutoRedirect = false`), a przy implementacji klienta HTTP weryfikować rozwiązany adres IP w `SocketsHttpHandler.ConnectCallback`.

### H8. Podatne i nieaktualne zależności + brak limitu rozmiaru logów Seriloga
- **Lokalizacje:** [Api.csproj](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Api.csproj#L19-L20), [package.json](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/ui/package.json#L39-L43), [Program.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Program.cs#L23-L27)
- **Problemy:**
  - `AutoMapper 16.1.1` ma 2 znane wysokie podatności (`GHSA-6vhm-j9h7-f9gh`, `GHSA-gpwp-5797-mjff` — DoS przez rekurencję / StackOverflow, plus licencja komercyjna w v15+).
  - `Microsoft.AspNetCore.Authentication.JwtBearer 8.0.13` odstaje od EF Core `8.0.25`.
  - Frontend używa `vite ^8.0.0-beta.13` (wersja beta w `overrides`). **Nigdy** nie wystawiać `vite dev` ani `vite preview` publicznie na VPS — serwować wyłącznie statyczny build `dist/` przez Nginx/Caddy.
  - Serilog zapisuje logi w `Logs/cmms-log-.txt` z retencją 14 dni, ale bez `fileSizeLimitBytes` / `rollOnFileSizeLimit` → podatność na zapełnienie dysku VPS przy floodzie błędów.
- **Naprawa:** Zaktualizować `AutoMapper` do `>= 16.3.0` (lub usunąć na rzecz jawnego mapowania), wyrównać pakiety .NET 8 do najnowszych patchy, przejść na stabilne `Vite`, ustawić `fileSizeLimitBytes: 50_000_000, rollOnFileSizeLimit: true, retainedFileCountLimit: 10` w Serilogu i dodać `dotnet list package --vulnerable` + `npm audit` do CI.

---

## 4. Podatności ŚREDNIE

### M1. Integralność danych IoT — 7-dniowy backfill, brak limitu skoku `TotalProduced` i `OverflowException`
- **Lokalizacja:** [TelemetryIngestionService.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Services/TelemetryIngestionService.cs#L120-L127), [L341-L356](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Services/TelemetryIngestionService.cs#L341-L356)
- **Opis:**
  - Posiadacz skompromitowanego klucza urządzenia może wysyłać dane z timestampem do **7 dni wstecz** (`now.AddDays(-7)`), tworząc fałszywe incydenty historyczne i przełączając linie produkcyjne w stan `Halted`.
  - Brak górnego limitu przyrostu `TotalProduced` / `ProducedDelta` per próbka — skrajna wartość w `checked(currentProduced + sample.ProducedDelta.Value)` rzuca `OverflowException` (HTTP 500 + stack trace w logach).
  - Brak walidacji zakresu `NetworkLatencyMs` (może być ujemne lub `int.MaxValue`).
  - Bez wymuszonego TLS (i najlepiej VPN / mTLS / IP allowlist) klucz `X-Device-Key` przesyłany z urządzeń OT jest podatny na podsłuch.
- **Naprawa:** Skrócić dopuszczalne okno backfillu (np. do 1 godziny), dodać walidację `ProducedDelta` (`0..10_000`), `NetworkLatencyMs` (`0..60_000`) i sanity-check skoku `TotalProduced`, a ruch urządzeń kierować po HTTPS przez VPN (WireGuard/Tailscale) lub subdomenę z allowlistą IP bramy fabrycznej.

### M2. Brak walidacji długości i wartości pól w części DTO
- **Lokalizacje:**
  - [DashboardController.cs:261-282](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Controllers/DashboardController.cs#L261-L282): `dto.Type` nie jest walidowany przeciw białej liście (`Routine`/`Predictive`/`Critical`), brak `[MaxLength]` na `Title`.
  - [MaintenanceController.cs:441-442](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Controllers/MaintenanceController.cs#L441-L442): `dto.Title.Trim()` bez sprawdzenia null/blank i limitu długości `Description`.
- **Naprawa:** Dodać `[Required]`, `[StringLength]` i walidację białej listy na wszystkich DTO wejściowych.

### M3. Wyciek wewnętrznych komunikatów błędów dla `HallAdmin` i z `GlobalExceptionHandler`
- **Lokalizacja:** [SimulationController.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Controllers/SimulationController.cs#L89-L93), [GlobalExceptionHandler.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Middleware/GlobalExceptionHandler.cs#L35-L41)
- **Opis:** `SimulationController.List` maskuje `runtime.ServiceError` i `diagnostics.LastHistoryError` przed `Technician`, lecz zwraca surowe komunikaty wyjątków SQL/Redis dla `HallAdmin`. `GlobalExceptionHandler` zwraca surowe `exception.Message` dla `ValidationException` i `DbUpdateConcurrencyException`.
- **Naprawa:** Maskować wewnętrzne komunikaty infrastruktury również przed `HallAdmin` (ew. zostawić szczegóły wyłącznie w logach z `traceId`) i zwracać wystandaryzowane komunikaty błędów.

### M4. Niesprzątana tabela `RefreshTokens` (wzrost bazy i retencja RODO)
- **Lokalizacja:** [RefreshTokenService.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Services/RefreshTokenService.cs#L94-L100)
- **Opis:** Rotacja co 10 minut generuje nowe wiersze z IP i User-Agentem, ale stare/unieważnione tokeny nigdy nie są usuwane. Tabela rośnie w nieskończoność i bezterminowo przechowuje dane osobowe (IP).
- **Naprawa:** Dodać cykliczne usuwanie wygasłych i odwołanych rekordów `RefreshTokens` starszych niż 30 dni (np. w istniejącym `TelemetryRetentionService`).

### M5. Brak dedykowanego Audit Logu zdarzeń bezpieczeństwa
- **Opis:** Brak ustrukturyzowanego, niezmiennego logu audytowego operacji krytycznych (nieudane logowania z IP, zmiana roli/dezaktywacja konta, reset hasła, rotacja klucza urządzenia IoT, zatrzymanie/uruchomienie linii, zmiana ustawień zakładu). Utrudnia to wykrycie włamania i analizę powłamaniową (IR).
- **Naprawa:** Dodać strukturalne zdarzenia audytowe (Serilog / tabela `AuditLogs`) z `ActorUserId`, `Action`, `TargetId`, `ClientIp`, `TimestampUtc`.

### M6. Zewnętrzne ładowanie Google Fonts (RODO + CSP)
- **Lokalizacja:** [index.css](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/ui/src/index.css#L1)
- **Opis:** `@import url('https://fonts.googleapis.com/...')` przekazuje IP każdego operatora do serwerów Google (wymóg RODO w UE) i zmusza do otwierania zewnętrznych domen w CSP.
- **Naprawa:** Hostować czcionkę `Inter` lokalnie w `ui/public/fonts/` (`font-src 'self'`).

---

## 5. Ustalenia NISKIE

| ID | Opis | Lokalizacja | Rekomendacja |
| --- | --- | --- | --- |
| **L1** | **Timing oracle na `POST /api/auth/login`** — dla nieistniejącego e-maila omijany jest PBKDF2 (~2 ms vs ~60 ms), co pozwala anonimowo enumerować konta. Dodatkowo `409 Conflict` w `UpdateProfile` / `CreateUser` pozwala zalogowanym sprawdzać istnienie cudzych e-maili. | [AuthController.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Controllers/AuthController.cs#L75-L87), [SettingsController.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Controllers/SettingsController.cs#L211-L215) | W `Login` zawsze wykonywać `VerifyHashedPassword` na stałym dummy-hashu, gdy konto nie istnieje. |
| **L2** | **Słaba polityka haseł i brak MFA dla `SuperAdmin`** — backend wymaga jedynie `>= 8` znaków (przejdzie `12345678`). | [SettingsController.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Controllers/SettingsController.cs#L265), [TeamDtos.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/DTOs/TeamDtos.cs#L49) | Wymusić min. 10–12 znaków + klasy znaków (lub sprawdzanie HIBP) oraz TOTP MFA dla `SuperAdmin`. |
| **L3** | **`AllowedHosts: "*"`** — podatność na Host Header Injection i cache poisoning. | [appsettings.json](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/appsettings.json#L27) | Ustawić konkretną domenę w produkcji (`twojadomena.pl`). |
| **L4** | **Nagłówek `Server: Kestrel`** ujawnia technologię backendu. | [Program.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Program.cs#L30) | Dodać `builder.WebHost.ConfigureKestrel(o => o.AddServerHeader = false);`. |
| **L5** | **Artefakty deweloperskie w katalogu roboczym i historii** — lokalnie leżą ignorowane `.github/workflows/*.zip`, `.vs/`; w historii (`c266e2f`) widoczna nazwa hosta stacji roboczej. | Katalog roboczy, commit `c266e2f` | Na VPS publikować **wyłącznie** czyste buildy (`dotnet publish -c Release`, `npm run build`), nigdy nie kopiować `.git/`, `appsettings.Development.json`, `launchSettings.json`, `docs/`. |
| **L6** | **Ryzyko włączenia Swaggera przy złym `ASPNETCORE_ENVIRONMENT`** — przypadkowe pozostawienie `Development` wystawia Swagger UI i szczegółowe błędy. | [Program.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Program.cs#L173-L177) | Wymusić `ASPNETCORE_ENVIRONMENT=Production` w unit-file systemd / Dockerfile. |

---

## 6. Co już jest zrobione dobrze ✅

- **Bezpieczne przechowywanie tokenów na froncie:** Access Token wyłącznie w pamięci JS ([apiClient.ts](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/ui/src/services/apiClient.ts#L6)), brak tokenów w `localStorage`/`sessionStorage`; Refresh Token w `HttpOnly; Secure; SameSite=Lax; Path=/api/auth` ([AuthController.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Controllers/AuthController.cs#L49-L56)).
- **Ochrona przed kradzieżą Refresh Tokenu:** Rotacja tokenu + detekcja ponownego użycia z automatycznym unieważnieniem wszystkich sesji użytkownika ([RefreshTokenService.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Services/RefreshTokenService.cs#L77-L83)) oraz poprawne rozpoznawanie i ochrona bieżącej sesji w `Settings`.
- **Hashowanie sekretów w bazie:** Zarówno refresh tokeny, jak i klucze urządzeń IoT (`sf_dev_*`, 256-bit losowości z `RandomNumberGenerator`) są zapisywane wyłącznie jako hashe SHA-256.
- **Brak klasycznego XSS i SQL Injection:** Brak `dangerouslySetInnerHTML`/`innerHTML`/`eval` w `ui/src/`; wszystkie zapytania biznesowe w EF Core są parametryzowane.
- **Ochrona eksportu CSV przed Formula Injection:** [AnalyticsController.cs](file:///c:/Users/Nikodem/source/repos/cmms/smart-factory-cmms/api/Controllers/AnalyticsController.cs#L697-L707) neutralizuje `=`, `+`, `-`, `@`, `\t`, `\r` i dodaje `X-Content-Type-Options: nosniff`.
- **Dobry RBAC w nowych kontrolerach:** `TeamController`, `SettingsController`, `IncidentsController`, `DashboardController`, `SimulationController`, `MachinesController`, `ProductionLinesController` i `TelemetryHub` poprawnie sprawdzają uprawnienia i izolują hale (z wyjątkami opisanymi w C3 i H4).
- **Bezpieczny `.gitignore`:** Pliki `.env` i `appsettings.Development.json` są ignorowane (problemem była wyłącznie stara historia C2).

---

## 7. Checklista Hardeningu VPS i Infrastruktury

| Obszar | Zagrożenie | Konkretne zabezpieczenie |
| --- | --- | --- |
| **SSH i dostęp OS** | Brute-force SSH, przejęcie `root` | Wyłącznie klucze Ed25519 (`PasswordAuthentication no`, `PermitRootLogin no`), dedykowany użytkownik z `sudo`, `fail2ban` lub `CrowdSec`, automatyczne aktualizacje (`unattended-upgrades`), opcjonalnie dostęp SSH wyłącznie przez WireGuard/Tailscale. |
| **Firewall + Docker** | Wystawione porty 1433 / 6379 / 5231 | `ufw default deny incoming`, otwarte wyłącznie 22/80/443 (najlepiej 80/443 tylko z pul IP Cloudflare). **Uwaga: Docker omija UFW** — wszystkie porty kontenerów publikuj wyłącznie jako `127.0.0.1:port:port` lub trzymaj w prywatnej sieci Dockera bez `ports:`. |
| **Reverse Proxy i TLS** | Podsłuch haseł/JWT/kluczy IoT, brak działania `Secure` cookie | Nginx lub Caddy z automatycznym TLS 1.2/1.3 (Let's Encrypt), przekierowanie 80 → 443, HSTS, wspólna domena dla UI (`/`) i API (`/api`, `/hubs`), maskowanie `?access_token=` w logach `/hubs/`, Kestrel słuchający wyłącznie na `127.0.0.1:5231`. |
| **Ochrona L3/L4/L7 DDoS** | Zalanie pasma lub zasobów małego VPS | 1) **Cloudflare** (proxy DNS + ukrycie IP VPS + WAF + ochrona L3/L4);<br>2) Nginx: `limit_req_zone`, `limit_conn_zone`, `client_max_body_size 1m`, timeouty anty-Slowloris (`client_header_timeout 10s`, `client_body_timeout 10s`, `keepalive_timeout 15s`);<br>3) ASP.NET Core `AddRateLimiter`. |
| **Izolacja procesu** | Eskalacja po ewentualnym RCE | Jeśli systemd: dedykowany użytkownik bez powłoki + `NoNewPrivileges=yes`, `ProtectSystem=strict`, `ProtectHome=yes`, `PrivateTmp=yes`, `ReadWritePaths=/var/log/smartfactory`. Jeśli Docker: `USER app` (non-root), `read_only: true`, limity `mem_limit`, `cpus`, `pids_limit`, rotacja logów (`max-size: 10m`, `max-file: 5`). |
| **Sekrety i środowisko** | Wyciek haseł i kluczy | `ASPNETCORE_ENVIRONMENT=Production`, sekrety (`Jwt__SecretKey`, `ConnectionStrings__DefaultConnection`, hasło Redis) w `/etc/smartfactory/api.env` (`chmod 600`, właściciel: user aplikacji) lub Docker secrets. Zero sekretów w repozytorium i obrazach. |
| **Ruch IoT** | Publiczny atak na `/api/telemetry/ingest` | Kierowanie urządzeń przez VPN (WireGuard/Tailscale) lub osobną subdomenę z allowlistą IP bramy zakładowej / mTLS. |
| **Kopie zapasowe i monitoring** | Ransomware, awaria dysku, niezauważony atak | Codzienne zaszyfrowane backupy SQL Servera wysyłane poza VPS (np. Backblaze B2 / S3) z okresowym testem odtwarzania; alerty na: falę 401/429 na `/api/auth/login`, wpis `Refresh token reuse detected`, wzrost 5xx, zajętość dysku/RAM/CPU. |

---

## 8. Plan Naprawczy (Zalecana Kolejność Wdrożenia)

### Faza 1 — Blokery bezwzględne (przed pierwszym uruchomieniem na VPS)
1. **C1:** Zabezpieczyć `DatabaseSeeder` (tylko `Development`, usunąć nadpisywanie haseł w `else` oraz `UPDATE ... Role IS NULL`, dodać jednorazowy bootstrap admina z env).
2. **C2:** Wygenerować nowy 256-bitowy `Jwt:SecretKey`, podmienić lokalnie i dodać walidację minimalnej długości klucza przy starcie.
3. **C3:** Usunąć legacy `WorkOrdersController` (lub wdrożyć w nim pełny RBAC + izolację hal + walidację DTO).
4. **C4 (OOM + podstawowe limity):** Naprawić nieograniczone zapytanie `MachinePredictions` w `PredictiveHealthController`, ograniczyć `POST /api/predictive/recalculate` i `Analytics?refresh=true`, włączyć `AddRateLimiter()` oraz limity rozmiaru żądań (`MaxRequestBodySize`, `[RequestSizeLimit]`).

### Faza 2 — Konfiguracja produkcyjna, izolacja hal i ochrona przed wyciekami
5. **H1 + L3 + L4:** Dodać `UseForwardedHeaders` z `KnownProxies`, `UseHsts()`, `Cors:AllowedOrigins` z konfiguracji, `AllowedHosts` i `AddServerHeader = false`.
6. **H2:** Zabezpieczyć Redis (`requirepass`/ACL, `--maxmemory`, brak publikacji portu na świat) i skonfigurować konto aplikacyjne SQL z minimalnymi uprawnieniami.
7. **H4:** Załatać luki międzyhalowe w `MaintenanceController` (`AssignedUserId`, filtrowanie `SuperAdminów`) i `PlanningController` (`PUT products`, nazwy linii, `shiftTotalLogs`).
8. **H5 + H6:** Skonfigurować nagłówki bezpieczeństwa i maskowanie `?access_token=` w Nginx/Caddy + ochronę CSRF na `/api/auth/*`.

### Faza 3 — Odporność, higiena i hardening długoterminowy
9. **H3:** Dodać natychmiastowe unieważnianie JWT (`SecurityStamp` / Redis) i rozłączanie sesji SignalR przy dezaktywacji lub zmianie hali.
10. **H7 + H8:** Zawęzić walidację `SlackWebhookUrl` (SSRF), zaktualizować/usunąć `AutoMapper 16.1.1`, zaktualizować `JwtBearer` i przejść na stabilny `Vite`, dodać limit rozmiaru plików Seriloga.
11. **M1–M6 + L1–L2:** Uszczelnić backfill/limity IoT, walidację DTO, maskowanie wyjątków przed `HallAdmin`, cykliczne czyszczenie `RefreshTokens`, timing oracle w `Login`, silniejszą politykę haseł, lokalny font `Inter`, audit log i (docelowo) MFA dla `SuperAdmina`.
