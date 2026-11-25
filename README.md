# Slotly

Учебный сервис онлайн-записи в один салон красоты: ASP.NET Core API и Vue 3.
Проект показывает работу с EF Core, PostgreSQL, расписаниями, транзакциями и
конкурентными запросами и публичным сценарием записи на Vue 3.

**Этап 7: авторизация и роли вручную проверены пользователем.** Administrator управляет
салоном и аккаунтами, Master читает и отменяет только свои бронирования. Каталоги,
свободные слоты и создание записи остаются публичными. Проект учебный: используйте
синтетические данные. Исходный план сохраняет 17 этапов; проект не объявляется завершённым.

[Настройка JWT, первый администратор, полная матрица прав и проверка Swagger](docs/stage-07-auth-review.md).

## Этап 8 — публичный интерфейс Vue 3

Реализован `Slotly.Web`: услуга → мастер → дата/свободное время → контакты →
проверка → подтверждение. Публичный сценарий проверен пользователем; исходный план из
17 этапов сохраняется. Подробные команды Windows, контракты, ограничения и
результаты: [отчёт Vue](docs/stage-08-vue-review.md).

Два терминала PowerShell. Первый — backend (существующие User Secrets не менять):

```powershell
Set-Location 'D:\Development\Projects\Slotly-fresh'
dotnet run --project Slotly.Api --no-launch-profile -- --environment Development --urls http://localhost:5055
```

Второй — Node.js совместимой версии (проверено 24.19.0, npm 11.17.0) и frontend:

```powershell
Set-Location 'D:\Development\Projects\Slotly-fresh\Slotly.Web'
node --version
npm.cmd --version
npm.cmd ci
npm.cmd run dev
```

Откройте **http://localhost:5173/**. Остановить каждый процесс — Ctrl+C в его терминале.
Порт 5173 фиксирован strictPort; `/api` проксируется в `http://localhost:5055`.
Несекретный `API_PROXY_TARGET` настраивает другой origin только для dev proxy.
Production reverse proxy настраивается отдельно; Vite proxy не входит в dist.
Новый публичный `GET /api/salon/info` передаёт часовой пояс и дату салона.
Контакты при конфликте сохраняются, POST автоматически не повторяется.

Проверки: `npm.cmd run typecheck`, `npm.cmd test`, `npm.cmd run build` из Slotly.Web.
Заключительный полный `npm.cmd audit` от 19.11.2026 — 0 уязвимостей.
Пользователь подтвердил создание записи, исключение занятых интервалов, конфликт
в двух вкладках и запись на другое время. Результаты проверок приведены в отчёте.

## Этап 9 — панель сотрудников

Вход: **http://localhost:5173/staff/login** или «Вход для сотрудников» внизу
публичной страницы. Administrator управляет записями, мастерами, услугами,
назначениями и расписаниями; Master читает и отменяет только свои записи.
Используются существующие JWT и серверные ограничения. Добавлены фильтры активности,
повторная активация и окончательное удаление только неиспользованных неактивных услуг.
Для защиты назначений требуется миграция `20261123083049_RestrictServiceAssignmentsDeletion`;
она не применяется автоматически. Подготовка и ручная проверка описаны в отчёте этапа 9.
Сессия одной вкладки хранит токен в sessionStorage, после обновления проверяется
через /api/auth/me. Учётные данные вводит пользователь; bootstrap не включается.

Для frontend нужен Node **^22.22.2, ^24.15.0 или >=26** (минимумы jsdom для
компонентных тестов); проверено Node 24.19.0. Обычные команды запуска и порты
выше сохранены. Production-сервер должен отдавать index.html для frontend-путей,
а /api направлять в backend. Vite dev server делает это локально.

[Отчёт этапа 9: маршруты, решения, проверки и пошаговый сценарий](docs/stage-09-panel-review.md).
Этап 9 завершён и зафиксирован пользователем. Этап 10 описан ниже.
Проект остаётся в разработке.

## Этап 10 — RabbitMQ

Добавлены контракты BookingCreated/Cancelled/Completed и прямая публикация после
фиксации PostgreSQL. RabbitMQ по умолчанию выключен (`RabbitMq:Enabled=false`),
старый запуск не требует брокера. Отдельный `compose.rabbitmq.yml` поднимает только
RabbitMQ 4.4.1 с management UI и loopback-портами 5672/15672; реквизиты задаются
локально. RabbitMQ.Client закреплён на 7.3.0, используются async API, persistent
сообщения, confirms и mandatory. Consumer/Worker пока отсутствует.

Сбой брокера сохраняет успешный HTTP-результат уже записанной Booking, но событие
может потеряться. Надёжная доставка через Transactional Outbox запланирована на этап 13.
Ручная проверка этапа 10 подтверждена пользователем: все три события получены,
записи сохраняются при недоступном брокере, сообщения переживают перезапуск,
публикация новых событий восстанавливается без перезапуска API.
[Отчёт этапа 10 и точные PowerShell-команды](docs/stage-10-rabbitmq-review.md).
После проверки этапа 10 следующий этап — **11. .NET Worker**.

## Возможности

- Мастера и услуги: фильтры активности, деактивация и повторная активация.
- Назначения услуг мастерам; окончательное удаление только неиспользованных неактивных услуг.
- Регулярные часы салона и мастеров, исключения на даты, перерывы и ночные смены.
- Свободные варианты начала на календарной сетке 30 минут.
- Создание, отмена и завершение записи; фильтры и пагинация истории.
- Защита PostgreSQL от пересечений: GiST exclusion constraint для одного мастера.
- JWT HS256, Administrator/Master, PasswordHasher, проверка актуальных прав и владельца записи.
- Swagger Bearer, unit/component-тесты, HTTP-тесты и Testcontainers PostgreSQL 18.

## Стек и структура

C# / .NET 10, ASP.NET Core Web API, EF Core 10, Npgsql, PostgreSQL 18,
xUnit, Microsoft.AspNetCore.Mvc.Testing, Testcontainers и coverlet.collector.
Версии пакетов закреплены в файлах проектов.

| Проект | Назначение |
| --- | --- |
| Slotly.Contracts | Независимые JSON-контракты событий для API и будущего Worker |
| Slotly.Domain | Сущности и чистые правила времени, расписаний и бронирования |
| Slotly.Infrastructure | EF Core, конфигурация PostgreSQL и координация операций |
| Slotly.Api | Контроллеры, DTO, DI и Swagger |
| Slotly.Web | Публичный Vue 3/TypeScript интерфейс записи, отдельные npm-команды |
| Slotly.Tests | Unit/component-проверки без PostgreSQL, включая тестовый стенд ошибок |
| Slotly.IntegrationTests | Реальный HTTP pipeline и отдельная временная PostgreSQL |

## Решения, которые стоит посмотреть в коде

Интервалы полуоткрытые: `[start, end)`. Запись 10:00–11:00 не конфликтует с 11:00–12:00.
Расчёт учитывает смену предыдущего дня, поскольку мастер может работать после полуночи.
Booking хранит зафиксированные часы, а не пересчитывает историю после изменения услуги.

Confirmed и Completed блокируют время, Cancelled освобождает его. Предварительный
SELECT доступности не защищает от гонки: PostgreSQL дополнительно применяет
`EX_Bookings_MasterTime`. RepeatableRead обеспечивает согласованный снимок графика,
а не заменяет это ограничение. Статус меняется условным UPDATE по Confirmed.

## Локальный запуск

Нужны .NET 10 SDK и PostgreSQL 18. Docker Desktop требуется только для контейнерных
интеграционных тестов; обычные unit-тесты работают без него.

1. Проверьте `dotnet --version` и выполните `dotnet restore`.
2. Создайте свою локальную учебную базу и роль PostgreSQL. Для установки
   `btree_gist` учётной записи миграций нужны соответствующие права.
3. Сохраните строку подключения в User Secrets, не в README или Git:

```powershell
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "<ваша локальная строка подключения>" --project Slotly.Api
```

В отслеживаемом appsettings.json значение DefaultConnection намеренно пустое.
В Development WebApplication.CreateBuilder автоматически загружает User Secrets
по UserSecretsId из проекта; launchSettings использует Development. В других средах
задайте ConnectionStrings__DefaultConnection через защищённую конфигурацию окружения.
User Secrets хранятся вне репозитория, но не шифруются и предназначены только для разработки.

Не вставляйте реальные значения в публичные примеры, логи или снимки экрана.
История ранее содержала строку с паролем; по контексту проекта её очистка выполнена
до этапа авторизации. Настоящий этап историю не переписывает. Очистка истории не
заменяет ручную смену ранее раскрытых реквизитов. Не используйте `dotnet user-secrets list` в общих логах:
эта команда выводит значения. Проверка без значений: `./scripts/Review-ConfigurationSecrets.ps1`.

Часовой пояс задаётся явно через `Salon:TimeZoneId` (например, `Asia/Barnaul`),
а не берётся с компьютера, где запущен API. Переопределение:

```powershell
$env:Salon__TimeZoneId = 'Asia/Barnaul'
```

**До запуска/миграций настройте Jwt:SigningKeyBase64** (случайные минимум 32 байта
в Base64), Jwt:Issuer и Jwt:Audience. Пустой/неверный ключ останавливает старт.
Срок Jwt:LifetimeMinutes по умолчанию 30, диапазон 1–120 минут, ClockSkew 15 секунд.
Инструкции генерации ключа без печати и User Secrets с placeholders, безопасного
Development bootstrap и его отключения приведены в [отчёте авторизации](docs/stage-07-auth-review.md#конфигурация-и-локальная-подготовка).
Новая миграция: `20261116085124_AddUsers`. Bootstrap не применяет миграции автоматически.

Применение миграций ниже выполняется **вами вручную только к выбранной учебной БД**,
после проверки её назначения и резервной копии. Код приложения не применяет их автоматически:

```powershell
dotnet tool restore
dotnet ef database update --project Slotly.Infrastructure --startup-project Slotly.Api
dotnet run --project Slotly.Api
```

Откройте адрес из консоли с путём `/swagger` в Development. Базовые маршруты:
`/api/masters`, `/api/services`, `/api/salon/schedule`, `/api/availability`, `/api/bookings`.
Примеры и правила графиков: [мастера](docs/master-schedules.md), [салон](docs/salon-schedules.md).

## Тестирование

```powershell
# Не требует БД или Docker
dotnet test Slotly.Tests/Slotly.Tests.csproj

# Настоящий HTTP pipeline; подключения к БД в этих проверках запрещены
dotnet test Slotly.IntegrationTests/Slotly.IntegrationTests.csproj --filter Category=HttpWithoutDatabase

# Полные HTTP + EF Core + PostgreSQL 18 в новом контейнере
docker info
$env:SLOTLY_RUN_POSTGRES_TESTS = '1'
try { dotnet test Slotly.IntegrationTests/Slotly.IntegrationTests.csproj }
finally { Remove-Item Env:SLOTLY_RUN_POSTGRES_TESTS -ErrorAction SilentlyContinue }
```

Без флага PostgreSQL-проверки явно пропускаются. При установленном флаге отсутствие
Engine или ошибка подготовки контейнера — падение инфраструктуры, а не скрытый skip.
Строка подключения создаётся самим Testcontainers; fallback к локальной базе отсутствует.
Host тестов работает в Testing, поэтому локальные User Secrets не загружаются автоматически.
После завершения освобождается только контейнер этого запуска, без prune чужих ресурсов.

## Покрытие

```powershell
./scripts/Measure-Coverage.ps1
# Если Engine запущен: покрытие с PostgreSQL-сценариями
./scripts/Measure-Coverage.ps1 -Postgres
```

Результат — Cobertura XML и `summary.md` в новом каталоге `artifacts/coverage`.
Миграции и сгенерированные файлы исключены; бизнес-логика, в том числе async-методы,
не скрывается. Unit и integration отчёты представлены отдельно, без сложения процентов.

Подробные команды, диагностика Docker и объяснение результатов:
[руководство по тестированию](docs/development-reports/stage-07-testing-guide.md).

## Ограничения MVP и результаты review

- Один салон, один настраиваемый часовой пояс; без филиалов и часового пояса на каждую запись.
- Нет клиентских кабинетов, оплаты, уведомлений и переноса записи.
- Нет refresh tokens, публичной регистрации, восстановления пароля и rate limiting входа.
- GET availability не резервирует слот; защита выполняется повторно при POST.
- Нет idempotency key POST; после сетевой ошибки исход commit может быть неизвестен.
- Административное изменение графика не перепланирует уже созданные записи.
- Полные результаты тестов и непроверенные сценарии фиксируются в отчёте;
  наличие кода интеграционных тестов само по себе не подтверждает их успешный запуск.

Последняя проверка авторизации: `dotnet build` — 0 ошибок и предупреждений;
`dotnet test` — **324 успешно, 0 ошибок, 0 пропусков**: 284 unit/component и 40
интеграционных (27 с PostgreSQL 18, включая конкуренцию; 13 HTTP/OpenAPI без БД).
Ручная проверка авторизации пользователем завершена после этапа 7.

Этап №7 исходного плана: [Авторизация и роли](docs/stage-07-auth-review.md).
Прежний [quality review](docs/development-reports/stage-07-quality-review.md) — исторический
отчёт по тестам и качеству; его заголовок не меняет нумерацию исходного плана.
