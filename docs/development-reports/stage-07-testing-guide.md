# Этап 7 — руководство по тестированию

## Требования

.NET 10 SDK; для PostgreSQL-тестов дополнительно Docker Desktop с Linux Engine.
Рабочая локальная PostgreSQL не требуется. Никакие инструкции тестирования здесь
не применяют миграции к существующей базе пользователя.

Перед запуском из корня репозитория:

```powershell
dotnet restore
dotnet build -m:1 -p:UseSharedCompilation=false
```

Один узел MSBuild и отключение shared compiler помогают избежать проблем именованных
каналов Roslyn в ограниченной среде. В обычном терминале допустим `dotnet build`.
Если запущенный API блокирует DLL, остановите свою отладочную сессию либо используйте
отдельную копию проекта; тесты сами процессы API не завершают.

## Unit/component-тесты

```powershell
dotnet test Slotly.Tests/Slotly.Tests.csproj --no-build --no-restore
```

Они проверяют функции Domain, отображение результатов контроллером и обработку ошибок
через управляемый стенд. Это не доказательство работы SQL на PostgreSQL.
Тесты контроллера с подменённым IBookingService не проходят настоящий HTTP pipeline.

## HTTP без PostgreSQL

```powershell
dotnet test Slotly.IntegrationTests/Slotly.IntegrationTests.csproj --no-build --filter Category=HttpWithoutDatabase
```

WebApplicationFactory запускает настоящий TestServer, маршрутизацию, модель привязки,
JSON formatter, контроллеры и Swagger middleware. HttpClient обращается к нему через
тестовый транспорт, без публичного сетевого сервера. Проверяются OpenAPI и отказы,
которые должны происходить до БД. Interceptor запрещает открытие любого соединения.

Это интеграционные HTTP-проверки, но их нужно считать отдельно от настоящих
PostgreSQL integration tests.

## Подготовка Docker на Windows

1. Запустите уже установленный Docker Desktop вручную.
2. Дождитесь Running/Engine running и выберите Linux containers.
3. Проверьте в том же терминале:

```powershell
docker info
docker context show
```

Если отсутствует `dockerDesktopLinuxEngine`, установлен только CLI или Engine ещё
не запущен. Проверьте состояние Docker Desktop/WSL 2 по сообщениям самой программы.
Не заменяйте адрес тестовой БД локальной строкой подключения.
Тесты не устанавливают Docker, не меняют его глобальные настройки и не выполняют prune.

## Полный PostgreSQL-набор

```powershell
$env:SLOTLY_RUN_POSTGRES_TESTS = '1'
try {
    dotnet test Slotly.IntegrationTests/Slotly.IntegrationTests.csproj --no-build --no-restore
} finally {
    Remove-Item Env:SLOTLY_RUN_POSTGRES_TESTS -ErrorAction SilentlyContinue
}
```

Без флага PostgreSQL-тесты получают явный Skip с причиной. С флагом недоступность
Engine, ошибка pull образа или миграции — ошибка инфраструктуры. Не нужно превращать
такой результат в фиктивный успех. Учтите время первого скачивания образов PostgreSQL
и служебного reaper-контейнера Testcontainers.

Fixture создаёт новый `postgres:18-alpine`, базу `slotly_integration`, случайный пароль
и динамический порт. Миграции выполняются через EF только по созданной контейнером
строке. Её нельзя переопределить на локальную базу. Пользовательские конфигурации
DbContext удаляются из тестового DI вместе с callbacks EF 10 и заменяются тестовыми.
Бизнес-сервисы и контроллеры остаются настоящими. Часы фиксированы на 2030-01-01 UTC.
После проверки секретов host использует Testing, где User Secrets не загружаются
автоматически. Swagger доступен в Development и Testing, но не включён в Production.

На коллекцию выделяется контейнер; у каждого сценария новые мастер, услуга и дата.
Нет TRUNCATE, очистки пользовательских таблиц и зависимости от существующих данных.
После fixture контейнер освобождается, а Resource Reaper Testcontainers страхует
очистку при аварийном завершении. Чужие контейнеры, образы и тома не удаляются.

## Почему тесты конкуренции устроены отдельно

Два последовательно отправленных запроса подтверждают только предварительный SELECT,
но не проверяют гонку. BookingInsertBarrier задерживает два настоящих INSERT после
чтения доступности: оба запроса видят свободное время. Затем PostgreSQL разрешает
только допустимые сочетания интервалов.

Проверяются одинаковые и пересекающиеся интервалы, соседние интервалы, разные мастера,
отмена, завершение и гонка cancel/complete. После HTTP-гонки отдельно проверяется
число активных записей через новый DbContext.

Прямой SQL-тест держит две независимые транзакции. Третье соединение проверяет
`pg_blocking_pids`: это подтверждает, что вторая вставка действительно ждёт первую.
Только после этого первая фиксируется и ожидается именно 23P01 с именем
EX_Bookings_MasterTime. Используются таймауты и опрос условия, а не Thread.Sleep
или предположение, что некоторой случайной задержки достаточно.

## Покрытие

```powershell
./scripts/Measure-Coverage.ps1
./scripts/Measure-Coverage.ps1 -Postgres
```

Второй вариант требует Engine. Скрипт временно устанавливает флаг PostgreSQL и
восстанавливает прежнее значение при выходе. Unit и integration выполняются отдельно,
а для каждого запуска создаётся новый каталог `artifacts/coverage/<timestamp>`.

Аналог базовой команды:

```powershell
dotnet test Slotly.Tests/Slotly.Tests.csproj --collect 'XPlat Code Coverage' --settings coverage.runsettings --results-directory artifacts/coverage/manual/unit
```

XML `coverage.cobertura.xml` подходит инструментам Cobertura. Markdown создаётся так:

```powershell
./scripts/Summarize-Coverage.ps1 -ResultsDirectory artifacts/coverage/manual
```

Line coverage показывает исполненные строки, branch coverage — пройденные ветви условий.
Большой процент не доказывает правильность всех сценариев и не означает, что проверена
реальная база. Например, высокий процент BookingService в компонентных тестах может
сочетаться с отсутствием проверки конкурентного SQL.

Исключены миграции, Designer, ModelSnapshot и obj/bin. CompilerGeneratedAttribute
не исключается целиком: это могло бы спрятать async-логику. При сводке компонента
учитываются и state machines вида `<CreateAsync>d__N`. Проценты разных запусков не
складываются; корректного объединённого branch coverage этот скрипт не обещает.

## Диагностика

- Restore не проходит: проверьте доступ к NuGet и настройки сети; не удаляйте рабочие данные.
- VSTest не соединяется с testhost: повторите в обычном терминале вне ограниченной
  песочницы. Не объявляйте прерванный запуск успешным.
- Docker CLI есть, но Engine недоступен: запустите Desktop вручную и дождитесь `docker info`.
- Ошибка подготовки fixture: это инфраструктура; проверьте Engine, доступ к образам,
  возможность создания контейнеров и timeout. К локальной slotly fallback не предусмотрен.
- Падают HTTP-ожидания 201/409 или SQLSTATE: изучайте бизнес-логику/транзакции;
  не заменяйте assert на skip и не увеличивайте задержки вслепую.
- Миграция не проходит в контейнере: это тоже полезный результат. Не удаляйте миграции
  и не пытайтесь «починить» пользовательскую базу вместо воспроизведения проблемы в контейнере.

Фактические результаты конкретного запуска находятся в
[отчёте качества](stage-07-quality-review.md). Инструкции запуска сами по себе не являются результатом теста.
