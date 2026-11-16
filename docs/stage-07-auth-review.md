# Этап 7 — авторизация и роли

Рабочая копия: `D:\Development\Projects\Slotly-fresh`. Этапы 1–6 сохраняются.
Это этап №7 исходного плана из 17 этапов. Проект не объявляется завершённым;
этап 7 ожидает ручной проверки пользователя через Swagger.

## Что реализовано

Учётные записи Administrator/Master, стандартный PasswordHasher, вход и текущий
пользователь, JWT HS256, проверка актуальности прав через БД, политики доступа,
сервисная проверка владельца Booking, Development bootstrap и Swagger Bearer.
Правила расписаний, расчёт слотов, транзакции и GiST-защита бронирования сохранены.

## Сущности и ограничения

`User` — учётная запись для входа, `Master` — карточка сотрудника салона.
У мастера может не быть аккаунта. Идентификаторы обоих — int. В User хранятся
Login, NormalizedLogin, PasswordHash, Role, IsActive, MasterId и CreatedAtUtc.
Ровно одна роль: Administrator=1 или Master=2; User не является третьей ролью.

Логин: 3–64 символа, без внутренних пробельных и управляющих символов; пробелы
по краям удаляются. Нормализация: Trim → Unicode FormKC → ToUpperInvariant.
Одинаковая функция используется при создании и входе; проверяется также длина
нормализованного результата. Пароль: 12–128 символов .NET string, без Trim и
нормализации; пробелы значимы. Проверяется стандартным IPasswordHasher<User>.
Соль и параметры находятся в хеше. SuccessRehashNeeded обновляет параметры;
условный UPDATE по прежнему хешу предотвращает перезапись параллельного изменения.
Неизвестный логин всё равно запускает проверку фиктивного хеша, созданного один раз.
Неверный пароль, неизвестный и неактивный пользователь получают одинаковый 401.

БД: уникальные IX_Users_NormalizedLogin и IX_Users_MasterId, nullable FK с
ON DELETE RESTRICT, CHECK роли/связи и длины логинов. Несколько NULL MasterId
допускаются. Master требует существующий MasterId, Administrator требует NULL.
Предварительная проверка не заменяет ограничения: известные уникальные/FK-конфликты
при INSERT обрабатываются без DETAIL PostgreSQL. Неожиданные ошибки не маскируются
под дубликат логина. DTO создаётся явной проекцией: PasswordHash не сериализуется.

## Полная матрица фактических маршрутов

«Посетитель» означает доступ без токена. Администратор может также пользоваться
публичными операциями. «Свой» определяется исключительно MasterId проверенного User.

| Метод | Маршрут | Посетитель | Administrator | Master |
|---|---|---|---|---|
| POST | /api/auth/login | Да | Да | Да |
| GET | /api/auth/me | 401 | Свой User | Свой User |
| POST | /api/users | 401 | Да | 403 |
| GET | /api/masters | Да | Да | Да |
| GET | /api/masters/{id} | Да | Да | Да |
| POST | /api/masters | 401 | Да | 403 |
| PUT | /api/masters/{id} | 401 | Да | 403 |
| DELETE | /api/masters/{id} | 401 | Да | 403 |
| GET | /api/masters/{masterId}/services | Да | Да | Да |
| POST | /api/masters/{masterId}/services/{serviceId} | 401 | Да | 403 |
| DELETE | /api/masters/{masterId}/services/{serviceId} | 401 | Да | 403 |
| GET | /api/services | Да | Да | Да |
| GET | /api/services/{id} | Да | Да | Да |
| POST | /api/services | 401 | Да | 403 |
| PUT | /api/services/{id} | 401 | Да | 403 |
| DELETE | /api/services/{id} | 401 | Да | 403 |
| GET | /api/masters/{masterId}/schedule | 401 | Да | 403 |
| PUT | /api/masters/{masterId}/schedule/{dayOfWeek} | 401 | Да | 403 |
| DELETE | /api/masters/{masterId}/schedule/{dayOfWeek} | 401 | Да | 403 |
| GET | /api/masters/{masterId}/schedule-exceptions | 401 | Да | 403 |
| PUT | /api/masters/{masterId}/schedule-exceptions/{date} | 401 | Да | 403 |
| DELETE | /api/masters/{masterId}/schedule-exceptions/{date} | 401 | Да | 403 |
| GET | /api/salon/schedule | 401 | Да | 403 |
| PUT | /api/salon/schedule/{dayOfWeek} | 401 | Да | 403 |
| DELETE | /api/salon/schedule/{dayOfWeek} | 401 | Да | 403 |
| GET | /api/salon/schedule-exceptions | 401 | Да | 403 |
| PUT | /api/salon/schedule-exceptions/{date} | 401 | Да | 403 |
| DELETE | /api/salon/schedule-exceptions/{date} | 401 | Да | 403 |
| GET | /api/salon/schedule/{date} | 401 | Да | 403 |
| GET | /api/availability | Да | Да | Да |
| POST | /api/bookings | Да | Да | Да |
| GET | /api/bookings | 401 | Все | Только свои |
| GET | /api/bookings/{id} | 401 | Любая | Своя; чужая — 404 |
| PATCH | /api/bookings/{id}/cancel | 401 | Любая | Своя; чужая — 404 |
| PATCH | /api/bookings/{id}/complete | 401 | Да | 403 |

У мастера явный фильтр списка с чужим masterId даёт 403, без фильтра автоматически
выбираются только свои записи. Пагинация сохраняется: по умолчанию 20, максимум 100.
Завершение записи оставлено администратору, поскольку полномочия мастера ограничены
чтением и отменой. Политики Administrator и BookingStaff защищают операции MVC;
BookingService независимо проверяет субъекта, фильтрует чтение и включает владельца
в предикат самого UPDATE. Без ICurrentUser прямые закрытые операции сервиса запрещены.
FallbackPolicy требует аутентификацию для новых endpoints; публичные имеют AllowAnonymous.
Swagger и его JSON доступны в Development/Testing как средства локальной разработки.

## Вход и JWT по шагам

1. Login нормализуется; PasswordHasher проверяет пароль. При необходимости обновляется хеш.
2. JwtTokenService через TimeProvider выдаёт подписанный HS256 токен.
3. Claims: sub (User.Id), jti, iat, exp, nbf, iss, aud, role и master_id у мастера.
   Логинов, имён клиентов, телефонов, паролей и хешей в токене нет.
4. JwtBearer проверяет подпись, строго HS256, issuer, audience, lifetime.
   MapInboundClaims=false; NameClaimType=sub, RoleClaimType=role.
5. OnTokenValidated читает User из БД: нужен активный аккаунт, совпадающие role и
   master_id. Удаление/отключение аккаунта либо изменение роли/связи отклоняет прежний
   токен с 401. Сервис дополнительно получает права через тот же DB-валидатор.
6. Policy решает, разрешена ли операция; BookingService проверяет владельца ресурса.

JWT подписан, но не зашифрован. Передавать только по HTTPS и хранить как секрет доступа.
Срок по умолчанию 30 минут, допустимый диапазон 1–120 минут, ClockSkew=15 секунд.
При истечении требуется повторный вход. Серверного logout и refresh tokens нет:
удаление токена клиентом не отзывает украденную копию. Проверка текущей роли/связи
не является журналом изменений: если вернуть прежнее состояние, прежний ещё не
истёкший токен снова будет соответствовать ему. Ротация ключа отвергает все старые токены.
Проверка прав требует доступной БД; при её отказе доступ не выдаётся из кеша токена.

## Конфигурация и локальная подготовка

| Ключ | Назначение |
|---|---|
| ConnectionStrings:DefaultConnection | Существующая локальная PostgreSQL; только User Secrets/окружение |
| Jwt:SigningKeyBase64 | Случайные минимум 32 байта в Base64; секрет |
| Jwt:Issuer | Непустой издатель |
| Jwt:Audience | Непустой получатель |
| Jwt:LifetimeMinutes | 1–120, по умолчанию 30 |
| AdministratorBootstrap:Enabled | По умолчанию false; работает только в Development |
| AdministratorBootstrap:Login | Логин первого администратора из внешней конфигурации |
| AdministratorBootstrap:Password | Пароль 12–128 символов из внешней конфигурации |

В appsettings хранится только пустое место для ключа и несекретные настройки.
Отсутствие/неверный Base64/короткий ключ, пустые issuer/audience и неверный срок
останавливают запуск до bootstrap. Сообщения называют настройки без значений.
User Secrets не шифруются; они находятся вне Git и служат только для разработки.
Локальные секреты во время реализации не создавались и не менялись.

Из корня Slotly-fresh (не печатать user-secrets list):

```powershell
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "<LOCAL_CONNECTION_STRING>" --project Slotly.Api
dotnet user-secrets set "Jwt:SigningKeyBase64" "<RANDOM_BASE64_KEY_AT_LEAST_32_BYTES>" --project Slotly.Api
dotnet user-secrets set "Jwt:Issuer" "<ISSUER>" --project Slotly.Api
dotnet user-secrets set "Jwt:Audience" "<AUDIENCE>" --project Slotly.Api
```

Генерация 32-байтового ключа совместима с Windows PowerShell 5.1; значение не печатается:

```powershell
$jwtBytes = New-Object byte[] 32
$jwtGenerator = [System.Security.Cryptography.RandomNumberGenerator]::Create()
try {
    $jwtGenerator.GetBytes($jwtBytes)
    $jwtKey = [Convert]::ToBase64String($jwtBytes)
    dotnet user-secrets set "Jwt:SigningKeyBase64" "$jwtKey" --project Slotly.Api
} finally {
    $jwtGenerator.Dispose()
    [Array]::Clear($jwtBytes, 0, $jwtBytes.Length)
    Remove-Variable jwtKey -ErrorAction SilentlyContinue
}
```

Для окружения имена с `__`: Jwt__SigningKeyBase64, Jwt__Issuer, Jwt__Audience,
Jwt__LifetimeMinutes, ConnectionStrings__DefaultConnection,
AdministratorBootstrap__Enabled, AdministratorBootstrap__Login, AdministratorBootstrap__Password.
Не помещать настоящие значения в launchSettings, README, shell transcript и общий лог.
Issuer/audience клиента должны соответствовать конфигурации API.

## Миграция и первый администратор

Миграция `20261116085124_AddUsers` добавляет только Users и ограничения этой таблицы.
Старые миграции не изменены. Существующие Master/Service/Booking не изменяются.
Автоматического database update/EnsureCreated нет. После проверки целевой БД и резервной
копии пользователь сам выполняет:

```powershell
dotnet tool restore
dotnet ef database update --project Slotly.Infrastructure --startup-project Slotly.Api
```

Затем в Development:

```powershell
dotnet user-secrets set "AdministratorBootstrap:Enabled" "true" --project Slotly.Api
dotnet user-secrets set "AdministratorBootstrap:Login" "<ADMIN_LOGIN>" --project Slotly.Api
dotnet user-secrets set "AdministratorBootstrap:Password" "<ADMIN_PASSWORD_12_TO_128_CHARACTERS>" --project Slotly.Api
dotnet run --project Slotly.Api
```

Bootstrap берёт pg_advisory_xact_lock внутри ReadCommitted-транзакции и после ожидания
проверяет пустоту Users. Два экземпляра не создадут двух первых администраторов.
Если уже есть любой User, ничего не меняется: нет смены пароля или повышения роли.
В Production механизм отключён независимо от флага; HTTP-маршрута bootstrap нет.
Миграции bootstrap не применяет. После первого успешного входа остановите приложение:

```powershell
dotnet user-secrets set "AdministratorBootstrap:Enabled" "false" --project Slotly.Api
dotnet user-secrets remove "AdministratorBootstrap:Password" --project Slotly.Api
dotnet user-secrets remove "AdministratorBootstrap:Login" --project Slotly.Api
```

Запустите снова; аккаунт сохранится в БД, повторное создание не требуется.
Подготовка первого администратора Production потребует отдельной контролируемой
процедуры будущего развёртывания; включение bootstrap в Production не является обходом.

## Ручная проверка Swagger

1. Настройте JWT, примените AddUsers к выбранной локальной БД и создайте первого
   администратора по инструкции выше. Откройте `/swagger` в Development.
2. POST /api/auth/login с `{ "login": "<ADMIN_LOGIN>", "password": "<ADMIN_PASSWORD>" }`.
3. Нажмите Authorize, вставьте только accessToken без слова Bearer. GET /api/auth/me → 200.
4. Создайте двух мастеров/услугу/назначения и рабочие часы, выберите будущую дату.
   POST /api/users: `{ "login": "<MASTER_LOGIN>", "password": "<MASTER_PASSWORD>",
   "role": "Master", "masterId": <EXISTING_MASTER_ID> }` → 201. Для администратора
   role="Administrator", masterId=null. Числовые значения ролей 1/2 также принимаются.
5. Снимите авторизацию. Каталоги, availability и POST booking работают без токена;
   GET booking и PATCH cancel → 401. Создайте записи обоим мастерам через свободные слоты.
6. Выполните login мастера и замените токен в Authorize. Me → 200; список содержит
   только его записи. Его запись читается и отменяется; повторная отмена → 200.
7. Подставьте bookingId другого мастера: GET и PATCH cancel → 404; список с чужим
   masterId → 403. Проверьте у администратора, что чужая запись не изменилась.
8. POST users, изменения каталога/расписаний и PATCH complete под мастером → 403.
9. Верните токен администратора: доступ ко всем записям, отмена/завершение разрешены.
10. Перезапустите API с выключенным bootstrap: тот же пароль администратора работает.

## Изменения контрактов

Добавлены POST /api/auth/login, GET /api/auth/me, POST /api/users. Role в запросе
создания — строка Administrator/Master (также поддерживается 1/2); в безопасном ответе
это строка. Ответ входа: accessToken, tokenType="Bearer", expiresAtUtc, user.
Управляющие/читающие записи endpoints теперь требуют Bearer и возвращают 401/403;
чужая отдельная запись скрывается 404. GET списка мастера автоматически ограничен им.
POST booking сохраняет 201 и прежний DTO с данными, только что переданными посетителем;
не выдаёт список чужих записей. Его Location указывает на защищённый GET, поэтому
анонимный переход по Location вернёт 401. Прежняя анонимная отмена закрыта.
Структуры прежних DTO расписаний, каталога и бронирований сохранены.

## Проверки и результаты

Финальная проверка 16.11.2026:

| Проверка | Результат |
|---|---|
| dotnet build | Успех; 0 предупреждений, 0 ошибок |
| Slotly.Tests | 284 успешно, 0 ошибок, 0 пропусков |
| Slotly.IntegrationTests | 40 успешно, 0 ошибок, 0 пропусков |
| Из них настоящая PostgreSQL 18 | 27 выполнено, включая 6 проверок конкуренции бронирований |
| HTTP/OpenAPI без БД | 13 выполнено |
| Всего | **324 успешно, 0 ошибок, 0 пропусков** |
| dotnet ef migrations has-pending-model-changes | Изменений модели после AddUsers нет |
| git diff --check | Пройдено |
| Новые реальные секреты в изменённой конфигурации/по доступным шаблонам | Не обнаружены |
| Прежние миграции | Не изменены |

Команды: `dotnet build --nologo --verbosity quiet`, затем `SLOTLY_RUN_POSTGRES_TESTS=1`
и `dotnet test --no-build --nologo --verbosity quiet`. TRX сохранены локально в
`TestResults/stage-07-auth-verified/` (каталог исключён из Git). Эфемерный ключ
для design-time команды создавался только в памяти процесса; значения не печатались.
Новая миграция применялась исключительно в тестовом контейнере.

В первом прогоне было 1 падение нового теста: ожидался общий код FK 23503 вместо
реального RESTRICT 23001. Проверка исправлена и усилена до проверки имени FK_Users_Masters_MasterId;
последующие полные прогоны прошли. Старые тесты конкурентного бронирования сохранены.

Тестовый host использует Testing, собственный случайный JWT-ключ и фиксированную
TimeProvider; User Secrets не загружаются. WebApplicationFactory исполняет настоящий
JwtBearer, MVC и бизнес-сервисы. PostgreSQL 18-alpine создаётся Testcontainers с
временными реквизитами. Миграции применяются только внутри нового контейнера, для
bootstrap — ещё и в отдельной новой базе того же временного контейнера.
После заключительного прогона `docker ps` с фильтром метки Testcontainers не показал
работающих тестовых контейнеров. Контейнеры/ресурсы освобождаются fixture; чужие контейнеры/образы/тома не удаляются.
Локальная slotly не использовалась. История Git не менялась; commit/push не выполнялись.

Новые проверки: нормализация, роли, длина пароля, соль/значимость пробелов, dummy-хеш,
rehash, отсутствие хеша в DTO, claims, неправильные подпись/алгоритм/issuer/audience,
истечение срока и будущее nbf, startup validation, 401/403, все OpenAPI security requirements,
администратор, владение (HTTP и прямой сервис), инвалидирование токенов, ограничения БД,
одновременное создание одинакового логина и bootstrap. Прежние тесты бронирования
работают с реальным входом администратора; проверки валидации защищённых endpoints
перенесены в PostgreSQL-набор, без удаления бизнес-сценариев.

## Созданные и изменённые файлы

Все пути ниже относительно `D:\Development\Projects\Slotly-fresh`.

Создано файлов: 19.

- `Slotly.Api/Authentication/AuthenticationSetup.cs` — JwtBearer, policies, DI и русские 401/403.
- `Slotly.Api/Authentication/AuthorizeOperationFilter.cs` — security requirements и 401/403 в OpenAPI.
- `Slotly.Api/Authentication/HttpCurrentUser.cs` — адаптер HttpContext и имена policies.
- `Slotly.Api/Authentication/JwtSettings.cs` — типизированные настройки и безопасная startup validation.
- `Slotly.Api/Authentication/JwtTokenService.cs` — выдача минимальных подписанных JWT через TimeProvider.
- `Slotly.Api/Controllers/AuthController.cs` — login и me.
- `Slotly.Api/Controllers/UsersController.cs` — создание аккаунта администратором.
- `Slotly.Api/Dtos/AuthDtos.cs` — запросы входа/создания и безопасные ответы.
- `Slotly.Domain/Authentication/UserRules.cs` — общие правила логина, пароля и связи с мастером.
- `Slotly.Domain/Entities/User.cs` — учётная запись и две роли.
- `Slotly.Infrastructure/Authentication/AdministratorBootstrap.cs` — одноразовое создание администратора с блокировкой.
- `Slotly.Infrastructure/Authentication/CurrentUser.cs` — порт субъекта, DB-проверка claims и отказ доступа.
- `Slotly.Infrastructure/Authentication/UserAccountService.cs` — создание аккаунта, PasswordHasher, dummy-проверка и rehash.
- `Slotly.Infrastructure/Persistence/Migrations/20261116085124_AddUsers.Designer.cs` — сгенерированные метаданные новой миграции.
- `Slotly.Infrastructure/Persistence/Migrations/20261116085124_AddUsers.cs` — новая миграция создания Users, без паролей и seed-аккаунтов.
- `Slotly.Infrastructure/Persistence/UserConfiguration.cs` — индексы, CHECK и FK RESTRICT.
- `Slotly.IntegrationTests/AuthenticationTests.cs` — 13 PostgreSQL-тестов входа, ролей, владельца, БД и bootstrap.
- `Slotly.Tests/Authentication/AuthenticationRulesTests.cs` — 33 unit/component-проверки правил и безопасных путей.
- `docs/stage-07-auth-review.md` — подробный отчёт, конфигурация, ручная проверка и ограничения.

Изменено существующих файлов: 19.

- `README.md` — обновлённый запуск, JWT, ссылка на матрицу прав и результаты.
- `Slotly.Api/Controllers/AvailabilityController.cs` — явные права доступа к прежним маршрутам; бизнес-правила сохранены.
- `Slotly.Api/Controllers/BookingsController.cs` — явные права доступа к прежним маршрутам; бизнес-правила сохранены.
- `Slotly.Api/Controllers/MasterSchedulesController.cs` — явные права доступа к прежним маршрутам; бизнес-правила сохранены.
- `Slotly.Api/Controllers/MastersController.cs` — явные права доступа к прежним маршрутам; бизнес-правила сохранены.
- `Slotly.Api/Controllers/SalonSchedulesController.cs` — явные права доступа к прежним маршрутам; бизнес-правила сохранены.
- `Slotly.Api/Controllers/ServicesController.cs` — явные права доступа к прежним маршрутам; бизнес-правила сохранены.
- `Slotly.Api/Program.cs` — подключение middleware, валидации, Swagger и bootstrap.
- `Slotly.Api/Slotly.Api.csproj` — стандартный JwtBearer 10.0.12.
- `Slotly.Api/appsettings.json` — несекретные JWT-настройки, пустой ключ и выключенный bootstrap.
- `Slotly.Infrastructure/Bookings/BookingService.cs` — сервисная защита чтения, изменения статуса и владельца.
- `Slotly.Infrastructure/Persistence/Migrations/SlotlyDbContextModelSnapshot.cs` — текущее состояние модели с Users.
- `Slotly.Infrastructure/Persistence/SlotlyDbContext.cs` — DbSet Users и подключение конфигурации.
- `Slotly.Infrastructure/Slotly.Infrastructure.csproj` — доступ к стандартному PasswordHasher через общий ASP.NET Core framework.
- `Slotly.IntegrationTests/BookingConcurrencyTests.cs` — сохранённые гонки бронирования с реальными правами.
- `Slotly.IntegrationTests/BookingHttpTests.cs` — прежние сценарии через реальный вход администратора.
- `Slotly.IntegrationTests/HttpPipelineTests.cs` — 13 HTTP/OpenAPI-проверок без базы, включая startup validation.
- `Slotly.IntegrationTests/Infrastructure/PostgresFixture.cs` — изолированная база для bootstrap внутри тестового контейнера.
- `Slotly.IntegrationTests/Infrastructure/SlotlyApiFactory.cs` — тестовый ключ, реальные JWT-входы и независимость от User Secrets.

## Простые объяснения для собеседования

- **User** — кто входит в систему; **Master** — кому клиент записывается на услугу.
- **PasswordHash** — проверочное значение с солью; сервер сверяет пароль, не хранит его открытым.
- **JWT** — подписанный пропуск с ограниченным сроком. Подпись не скрывает содержимое.
- **Claims** — утверждения пропуска: идентификатор и снимок роли/связи.
- **Role** — категория полномочий пользователя. Здесь Administrator или Master.
- **Policy** — правило доступа к операции, например только Administrator.
- **Аутентификация** — проверка личности и действительности пропуска.
- **Авторизация** — проверка разрешения на конкретную операцию и конкретный ресурс.
- **401** — действующей аутентификации нет. **403** — пользователь известен, но операция запрещена.
- **404** — ресурс отсутствует либо скрыт от этого пользователя, чтобы не раскрывать чужую запись.

## Ограничения и будущие этапы

Нет refresh tokens, публичной регистрации, восстановления пароля, MFA, управления
аккаунтами сверх создания, полного журнала отзыва JWT и централизованной ротации ключей.
Не добавлялись rate limiting/lockout и защита от автоматизированных массовых входов и
публичных бронирований: перед публичным развёртыванием нужна отдельная работа над ними.
Доступ по токену требует БД. Это локальная выдача JWT для закрытого учебного проекта.
Vue 3, RabbitMQ, Worker, Telegram-бот и Docker Compose остаются в следующих этапах
исходного плана из 17 этапов. Ручная проверка Swagger пользователем ещё не выполнена.
