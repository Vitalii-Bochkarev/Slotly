# Этап 10 — RabbitMQ

## Объём и исходное состояние

Работа выполнена в D:\Development\Projects\Slotly-fresh, ветка main,
исходный HEAD b8edb4f (feat: add administrator and master panels).
Начальный git status пуст; HEAD совпадал с локальной ссылкой origin/main (0/0).
Сеть Git/fetch не использовались. Применимых AGENTS.md в проекте и его родителях
не найдено. Прочитаны README, отчёт этапа 9, BookingService, права/контроллеры,
DI, транзакционные/конкурентные тесты и Testing/Testcontainers.

Этап 9 зафиксирован пользователем. Применение миграции
20261123083049_RestrictServiceAssignmentsDeletion к локальной БД подтверждено
пользователем в задании этапа 10; агент не выполнял database update для неё.
Новых миграций/таблиц этап 10 не добавляет.

Реализованы отдельный локальный Compose брокера, контракты трёх событий,
прямая публикация после commit, ограниченная попытка доставки и изолированные
тесты. Frontend, CSS, публичные HTTP-контракты, роли и JWT не изменены.
Новых endpoints, health endpoints или постоянно работающих consumers нет.
В существующем API health endpoints не было; состояние брокера проверяется
отдельно от доступности HTTP API.

## Версии и официальные источники

Проверено 24.11.2026:

- **RabbitMQ.Client 7.3.0**, стабильная версия официального клиента напрямую.
  NuGet указывает targets net8.0/netstandard2.0, совместимые с net10.0;
  совместимость подтверждена restore, сборкой .NET SDK 10.0.402 и реальными AMQP-тестами.
- **rabbitmq:4.4.1-management**, точный официальный тег с management UI.
  В release information 4.4.1 выпущен 16.11.2026, community support ветки 4.4
  до 31.07.2027. Тег проверен в manifest официальных Docker images и в Testcontainers.
  Patch-тег выбран вместо latest; digest не закреплён, содержимое тега может обновляться.
- **Testcontainers.RabbitMq 4.16.0**, та же версия, что существующий модуль PostgreSql.
  PostgreSQL-тесты продолжают использовать временный postgres:18-alpine.

Источники:
[официальный .NET клиент](https://www.rabbitmq.com/client-libraries/dotnet),
[async API и lifecycle](https://www.rabbitmq.com/client-libraries/dotnet-api-guide),
[публикация и unroutable](https://www.rabbitmq.com/docs/publishers),
[confirms](https://www.rabbitmq.com/docs/confirms),
[поддерживаемые версии](https://www.rabbitmq.com/release-information),
[NuGet 7.3.0](https://www.nuget.org/packages/RabbitMQ.Client/7.3.0),
[официальные Docker tags](https://github.com/docker-library/official-images/blob/master/library/rabbitmq),
[исходник confirm tracking v7.3.0](https://github.com/rabbitmq/rabbitmq-dotnet-client/blob/v7.3.0/projects/RabbitMQ.Client/Impl/Channel.PublisherConfirms.cs).

Использованы async CreateConnectionAsync/CreateChannelAsync/BasicPublishAsync API
ветки 7. Publisher confirmation tracking включён вместе с confirms; await publish
ожидает подтверждение, nack/basic.return приводят к исключению. В 7.3 возвращённое
сообщение даёт PublishReturnException, производный от PublishException с IsReturn=true.
Примеры синхронного IModel из клиента 6 не использовались.

## Топология и ресурсы

```text
API → slotly.events (durable topic exchange)
          └─ binding booking.* → slotly.booking-events (durable classic queue)
                                     └─ будущий Worker (этап 11)
```

Exchange распределяет сообщения по routing key; binding задаёт условие маршрута;
queue хранит доставленные ей сообщения до чтения/подтверждения потребителем.
Ключи booking.created, booking.cancelled, booking.completed попадают под booking.*.
Очередь не exclusive, не auto-delete, её тип задан явно x-queue-type=classic.
Classic достаточно для учебного single-node брокера без требований репликации;
высокая доступность не заявляется. Durable топология, persistent сообщения и
именованный volume переживают штатную остановку/запуск, но не заменяют backup/HA.

При создании каждого нового соединения/канала идемпотентно объявляются exchange,
queue и binding. Если существующий объект имеет другие параметры, брокер закрывает
канал с 406: это ошибка публикации (безопасная категория topology-conflict).
Издатель никогда не удаляет/переопределяет такие объекты. Исправлять конфликт нужно
явно с пониманием существующих данных; автоматического удаления очереди нет.

Compose-проект slotly-rabbitmq-stage10, сервис rabbitmq, без container_name.
Порты 127.0.0.1:5672 и 127.0.0.1:15672 доступны только локально.
Том slotly-rabbitmq-stage10_rabbitmq-data сохраняет сообщения, пользователей,
vhosts и топологию. Healthcheck rabbitmq-diagnostics check_running проверяет
приложение брокера. Проверка ping ниже отдельно проверяет Erlang node.
Если локальные порты уже заняты, сначала выясните, чем; чужие контейнеры не удаляйте.

## Контракты

Slotly.Contracts не ссылается на Api, Infrastructure, EF или RabbitMQ.Client.
Будущий Worker сможет ссылаться только на него. Три record-контракта наследуют
BookingEvent; схема 1 имеет ровно семь полей. Явные JsonPropertyName не зависят
от политики имён сериализатора. Имена событий совпадают с routing keys.

Примеры синтетические; EventId каждого факта новый. OccurredAtUtc фиксируется
через TimeProvider после успешного commit и нормализуется в UTC.

```json
{"eventId":"11111111-1111-4111-8111-111111111111","eventType":"booking.created","schemaVersion":1,"occurredAtUtc":"2030-01-07T10:00:00+00:00","bookingId":10,"masterId":2,"serviceId":3}
```

```json
{"eventId":"22222222-2222-4222-8222-222222222222","eventType":"booking.cancelled","schemaVersion":1,"occurredAtUtc":"2030-01-07T11:00:00+00:00","bookingId":10,"masterId":2,"serviceId":3}
```

```json
{"eventId":"33333333-3333-4333-8333-333333333333","eventType":"booking.completed","schemaVersion":1,"occurredAtUtc":"2030-01-07T12:00:00+00:00","bookingId":11,"masterId":2,"serviceId":3}
```

AMQP MessageId = EventId в формате D; Type = EventType = routing key;
ContentType=application/json, ContentEncoding=utf-8, Persistent=true, mandatory=true.
Payload — JSON UTF-8, без EF entities, navigation properties, имени/телефона клиента,
пароля или JWT. Порядок получения событий не гарантирует порядок изменений Booking:
параллельные HTTP-запросы и дальнейшие повторы могут изменить наблюдаемый порядок.
Worker должен получать актуальное состояние записи и учитывать повторную обработку.

## Публикация и транзакции

Граница IBookingEventPublisher расположена в Infrastructure/Messaging рядом
с существующей координацией BookingService: отдельного Application-проекта в решении
нет. Domain не зависит от messaging. BookingEventDispatcher отделяет ограниченную
попытку отправки от бизнес-результата; он не перехватывает ошибки самой операции БД.

- CreateAsync: прежние валидация, RepeatableRead, GiST и обработка 40001/40P01/23P01
  сохранены. BookingCreated отправляется после CommitAsync и DisposeAsync транзакции.
  Внутри PostgreSQL-транзакции ожидания RabbitMQ нет.
- ChangeStatusAsync: сначала читаются доступные пользователю идентификаторы записи,
  затем прежний условный UPDATE Confirmed с предикатом владельца. Его собственная
  транзакция завершена при успешном возврате ExecuteUpdateAsync. Только changed=1
  выпускает Cancelled/Completed. Если changed=0, перечитывается текущее состояние:
  идемпотентный повтор успешен без события, противоположный терминальный статус — 409.
- При validation/conflict/denied/not found/rollback событий нет. Владение Master и
  административное право complete продолжают проверяться сервером.
- После успешного commit RequestAborted не передаётся публикации: отключение клиента
  не прерывает попытку скрыто. Вместо него связаны собственный deadline и
  IHostApplicationLifetime.ApplicationStopping. Никакого Task.Run/fire-and-forget нет:
  операция ожидается в том же async-пути до результата/срока/остановки приложения.

Один singleton издатель переиспользует TCP-соединение и канал. SemaphoreSlim
охватывает подключение, объявления, публикацию, ожидание confirm и reset: канал
не используется конкурентно. Ожидание gate входит в срок попытки; скопившиеся
запросы не ждут бесконечно. Значение PublishTimeoutSeconds по умолчанию 5, допустимо
1–30. Для CloseAsync установлен отдельный срок в одну секунду, затем клиент
освобождает канал и соединение. При сбое одного шага очистка продолжает
выполняться. В лог попадает только имя шага, а исходная ошибка отправки
сохраняется. DI вызывает DisposeAsync под тем же семафором.

AutomaticRecoveryEnabled=false выбран сознательно: после отказа текущий транспорт
сбрасывается, следующий новый факт открывает его заново и обеспечивает топологию.
Это обрабатывает и первоначальную недоступность брокера, и закрытый канал.
Текущий факт не повторяется автоматически. Включение recovery само по себе также
не сохраняло бы неотправленные сообщения. Новая публикация после восстановления
не требует перезапуска API.

## Конфигурация и ограничения доставки

RabbitMq:Enabled=false по умолчанию. Явный singleton NoOpBookingEventPublisher
при старте один раз сообщает об отключении, не подключается к сети и не требует
реквизитов. При Enabled=true options проверяются до обработки HTTP-запросов:
имя хоста или IP-адрес, корректный порт, vhost, непустые логин/пароль, срок 1–30 секунд.
URI и значения вида user:password@host для HostName отклоняются.
AMQP и management UI в этом Compose используют соединения без TLS на loopback.
Для удалённого брокера потребуется отдельная конфигурация TLS.
Проверка не печатает введённые значения. Неправильная конфигурация останавливает
запуск; недоступность корректно настроенного брокера запуску/сохранению Booking
не препятствует. Наличие живого RabbitMQ проверяется первой публикацией.

После commit сбой/timeout публикации сохраняет прежний успешный HTTP-контракт
(201 при создании, 200 при смене статуса). Сохранённая Booking не откатывается.
Структурированный warning содержит EventId, BookingId, EventType и Reason;
exception/payload/URI/реквизиты в лог не передаются. Категории: unroutable,
broker-nack, timeout-unknown-outcome, application-stopping, broker-unreachable,
topology-conflict, amqp-channel-interrupted, publication-failed.

**Это прямая публикация после commit, без атомарности «БД + сообщение».**

- Недоступный брокер может привести к потере события.
- Завершение процесса между commit и publish теряет событие.
- Confirm timeout означает неопределённый исход: брокер мог уже принять сообщение.
- Publisher confirm подтверждает приём брокером, не выполнение Worker или Telegram.
- Exactly-once не гарантируется; порядок фактов тоже не считается гарантией.
- Новое соединение не восстанавливает потерянные сообщения.
- Отключённый режим не накапливает события для последующей отправки.
- UI сообщает об успешной записи; отдельного статуса доставки уведомления пока нет.

Гарантированная доставка событий через Transactional Outbox запланирована на этап 13 вместе с повторами и дедупликацией. Не вводились Worker,
Telegram, scheduler, таблицы напоминаний, production consumer или полный Compose API/БД.

## Напоминания — согласованное требование этапов 11–13

Клиенту, добровольно подключившему Telegram-бота, нужно напоминание за 24 часа
до начала подтверждённой записи. При создании менее чем за 24 часа отдельное
напоминание «за сутки» не требуется; подтверждение записи — отдельное уведомление.
Перед отправкой необходимо проверить актуальный статус: Cancelled и Completed
напоминания не получают. Будущая реализация учитывает перезапуск сервиса, сбои
доставки и повторную обработку. Телефон клиента не является Telegram chatId.
На этапе 10 Telegram-данные не собираются и сообщение не ставится ждать ровно сутки.

## Файлы и ответственность

| Файл/каталог | Ответственность |
| --- | --- |
| compose.rabbitmq.yml | Только локальный брокер, loopback, volume, healthcheck |
| .env.rabbitmq.example, .gitignore | Шаблон placeholders; реальные .env.* игнорируются |
| Slotly.Contracts | Минимальные JSON-контракты без API/EF-зависимостей |
| Infrastructure/Messaging/IBookingEventPublisher.cs | Граница отправки |
| Infrastructure/Messaging/RabbitMqOptions.cs | Типизированные настройки |
| Infrastructure/Messaging/BookingMessaging.cs | DI, проверка options, no-op, post-commit dispatcher и безопасные логи |
| Infrastructure/Messaging/RabbitMqBookingEventPublisher.cs | Соединение, канал, topology, confirm/mandatory, gate, reset/dispose |
| Infrastructure/Bookings/BookingService.cs | Выпуск событий только после реальных committed переходов |
| Api/Program.cs, appsettings.json | Подключение DI и выключенная по умолчанию публикация |
| Slotly.slnx, Infrastructure.csproj | Контракты в решении, точная версия клиента |
| Tests/Messaging/BookingEventsTests.cs | Контракты, commit, отмена запроса, deadline, логирование/no-op/options |
| IntegrationTests/BookingEventHttpTests.cs | HTTP/SQL, права, повторы, конкурентные переходы и настоящий API→AMQP |
| IntegrationTests/RabbitMqPublicationTests.cs | Реальный routing/metadata, параллельность, return, отказ/восстановление, topology conflict |
| IntegrationTests/Infrastructure/RabbitMqFixture.cs | Изолированный RabbitMQ и управляемый stop_app/start_app |
| IntegrationTests/Infrastructure/SlotlyApiFactory.cs | Принудительно выключенный RabbitMQ старых тестов; явные overrides новых |

## Первоначальные автоматические проверки

Команды выполнялись из корня проекта, .NET SDK 10.0.402 / Docker Engine 29.8.0.
Результаты подтверждены TRX в игнорируемом TestResults/stage10.

| Проверка | Фактический результат |
| --- | --- |
| dotnet build Slotly.slnx -c Release --no-restore --verbosity quiet | Успех, 0 ошибок/предупреждений |
| dotnet test Slotly.Tests/Slotly.Tests.csproj -c Release --no-build --no-restore | **299/299**, 0 ошибок/пропусков, без локального RabbitMQ |
| SLOTLY_RUN_POSTGRES_TESTS=1 и SLOTLY_RUN_RABBITMQ_TESTS=1; dotnet test Slotly.IntegrationTests/Slotly.IntegrationTests.csproj -c Release --no-build --no-restore | **56/58**, 2 ошибки новых AMQP-тестов, 0 пропусков; все прежние 49 интеграций прошли |
| SLOTLY_RUN_RABBITMQ_TESTS=1; dotnet test Slotly.IntegrationTests/Slotly.IntegrationTests.csproj -c Release --no-restore --filter FullyQualifiedName~RabbitMqPublicationTests | После исправления стенда **4/4**, 0 ошибок/пропусков |
| Оба флага =1; dotnet test Slotly.IntegrationTests/Slotly.IntegrationTests.csproj -c Release --no-restore --filter 'FullyQualifiedName~RealApiCommit_PublishesThreeKindsToIsolatedRabbitMq\|FullyQualifiedName~IncompatibleQueue_IsReportedWithoutDeletingExistingQueue' | После усиления двух сценариев **2/2**, 0 ошибок/пропусков |
| docker compose -f compose.rabbitmq.yml config --quiet | Успех, exit 0, временные синтетические env-значения, без печати config |
| git diff --check и проверка пробелов новых файлов | Успех |
| Кандидаты коммита и шаблоны секретов | 9 изменённых + 13 новых файлов, staged 0; характерных секретов не обнаружено |

Итог: все **299 unit/component** и все **58 различных интеграционных сценариев**
имеют успешный результат. Это не один общий зелёный прогон: первый полный
интеграционный запуск имел два сбоя, затем повторялись только затронутые тесты.
Предыдущая контрольная точка 334 + 1 из этапа 9 не называется общим прогоном 335;
на этом этапе все прежние 286 unit/component и 49 integration реально выполнены.
Добавлено 13 unit/component и 9 integration сценариев, всего в наборе 357.

Первоначальные ошибки новых тестов исправлены: контракт содержит семь, не восемь
полей; в 7.3 basic.return даёт производный PublishReturnException (тест принимает
семейство PublishException и отдельно проверяет IsReturn); остановленный Docker
контейнер не предоставляет Testcontainers mapped port. Для отказа/восстановления
используются rabbitmqctl stop_app/start_app внутри своего контейнера: тот же TCP-адрес,
реальный отказ AMQP, сохранение durable данных. Тест несовместимой очереди также
сначала создаёт собственную контрольную очередь, чтобы не зависеть от порядка тестов.
Ошибки тестов не обходились отключением проверок.

Успешно проверены: факты трёх видов и метаданные; независимость от HTTP-отмены;
commit/dispose до публикации; отсутствие фактов при SQL-rollback/валидации/конфликте/
отказе доступа; идемпотентность cancel/complete; один факт при конкурирующих INSERT
и UPDATE; реальные mandatory/basic.return, конфликт топологии 406 без её удаления,
18 параллельных публикаций, initial/warm connection failure и восстановление.
Усиленный тест живого API подтвердил HTTP 201 и committed Booking при остановленном
настоящем брокере, затем новый booking.created после восстановления без рестарта API.

Тестовые проверки внутри publisher-probe сохраняют ошибки assertions отдельно:
dispatcher не может скрыть провал проверки своим штатным catch доставки.
Тесты не предполагают порядок сообщений; сравниваются EventId/свойства.
Изолированные ресурсы fixture освобождаются по завершении; пользовательская БД,
User Secrets и рабочая очередь не использовались. RabbitMQ старых HTTP-тестов
принудительно выключен настройкой Testing factory; включение новых — явное.

Frontend не менялся: 95 frontend-тестов, typecheck/build и визуальная проверка из
этапа 9 заново не выполнялись. Запуск образа и AMQP проверены в Testcontainers.
Ручные результаты пользователя зафиксированы ниже. Полный deployment приложения в Docker не проверялся
и не относится к этапу 10. Заблокированных автоматических проверок не осталось:
первая проверка Compose получила таймаут автоматического согласования доступа,
повтор разрешён и завершился успешно.

Индекс Git пуст. Изменения ограничены этапом 10, Slotly.Web и миграции не менялись.
.env.rabbitmq.local, TestResults, bin/obj, artifacts/local-admin-recovery и служебные
скрипты не входят в кандидаты коммита. Новая .env.rabbitmq.example содержит только
placeholders. Результат сканирования — отсутствие обнаруженных характерных шаблонов
в кандидатах, а не утверждение о всех локальных файлах/истории Git. Команды secret-list,
полный Compose config и вывод реальных значений не выполнялись.


## Финальное Code Review — 25.11.2026

- Исправлено освобождение транспорта. Раньше исключение из DisposeAsync канала
  могло остановить очистку до освобождения соединения и заменить исходную ошибку
  публикации. Закрытие соединения, освобождение канала и освобождение соединения
  теперь выполняются независимо под тем же семафором. Диагностика очистки содержит
  только имя шага.
- Усилена проверка HostName. Раньше она отсеивала URI по подстроке ://.
  Теперь принимается только имя хоста или IP-адрес. Тесты проверяют отклонение
  значений с реквизитами и отсутствие этих значений в диагностике.
- Ответ AMQP 406 выделен в категорию topology-conflict. Остальные ошибки канала
  имеют отдельную категорию. Проверены XML-описания контрактов, издателя и тестов.

На штатном пути один singleton переиспользует соединение и канал. Семафор
охватывает подключение, отправку, confirm и очистку. Событие формируется после
фиксации SQL. При повторной смене статуса условный UPDATE возвращает ноль
изменённых строк, поэтому нового события нет. Ошибка доставки остаётся внутри
post-commit dispatcher. Таймаут подтверждения оставляет исход отправки
неопределённым. Гарантированная доставка через Transactional Outbox относится
к этапу 13.

Финальная сборка Release прошла с нулём ошибок и предупреждений.

В едином полном прогоне Release прошли **359 тестов**: 301 unit/component
и 58 интеграционных, без падений и пропусков. Оба набора запускались одной
командой dotnet test, с включёнными Testcontainers PostgreSQL 18 и RabbitMQ 4.4.1.

```powershell
$env:SLOTLY_RUN_POSTGRES_TESTS = '1'
$env:SLOTLY_RUN_RABBITMQ_TESTS = '1'
$env:RabbitMq__Enabled = 'false'
dotnet test Slotly.slnx -c Release --no-build --no-restore
```

Параметры RabbitMQ для интеграционных сценариев задаёт тестовый хост.
TRX сохранены в игнорируемом TestResults/stage10-code-review. Сценарии включают
публикацию после commit, конкурентные запросы, возврат без маршрута,
конфликт топологии и восстановление доставки. Сборка и git diff --check успешны.
Рабочие PostgreSQL и очередь RabbitMQ во время проверки не использовались.

Git остался на main, HEAD b8edb4f. Проверены 9 изменённых и 13 новых файлов.
Рабочие пароли, токены, закрытые ключи и строки подключения с паролем в кандидатах
не обнаружены при просмотре и проверке характерных шаблонов. Пример окружения
содержит заглушки. Локальные настройки, тестовые артефакты и инструмент сброса
пароля исключены из Git. Индекс пуст.

### Ручные результаты пользователя

| Сценарий | Результат |
| --- | --- |
| booking.created, booking.cancelled и booking.completed | Все три вида событий проверены |
| Создание записей №14 и №16 при недоступном RabbitMQ | Обе записи успешно созданы |
| Ошибка публикации | Зафиксирована в логах |
| Перезапуск RabbitMQ | Сообщения сохранились |
| Восстановление RabbitMQ при работающем API | Событие записи №17 доставлено без перезапуска API |

Результаты получены от пользователя 25.11.2026. Автоматический прогон использует
отдельные тестовые контейнеры и собственные данные.

## Ручная проверка Windows / PowerShell

Агент не выполнял эти операции с пользовательскими данными и не запускал
постоянный локальный Compose брокера. Используйте учебные записи и собственные
локальные реквизиты. Порты API 5055/frontend 5173 и Vite /api proxy сохранены.

1. Запустите Docker Desktop в режиме Linux containers. В новом PowerShell:

```powershell
Set-Location 'D:\Development\Projects\Slotly-fresh'
docker version
```

2. Подготовьте настройки **в этом терминале**. Введите локальный логин и пароль
   брокера (пароль скрыт). Строки команд не содержат значений секретов.
   Существующие User Secrets PostgreSQL/JWT не менять и не печатать.

```powershell
$env:SLOTLY_RABBITMQ_USER = Read-Host 'Локальный логин RabbitMQ'
$brokerSecurePassword = Read-Host 'Локальный пароль RabbitMQ' -AsSecureString
$env:SLOTLY_RABBITMQ_PASSWORD = [System.Net.NetworkCredential]::new('', $brokerSecurePassword).Password
$brokerSecurePassword.Dispose()
Remove-Variable brokerSecurePassword
```

Секрет находится в окружении этого процесса и дочерних процессов, не в Git.
Не выводите env-переменные и полный docker compose config/docker inspect в общий лог.
Альтернатива: локальный .env.rabbitmq.local по .env.rabbitmq.example, затем добавлять
`--env-file .env.rabbitmq.local` ко всем Compose-командам; файл игнорируется Git.
В frontend настройки брокера не копировать. Дальнейшие команды используют окружение.

3. Запустите только свой брокер и дождитесь healthcheck:

```powershell
docker compose -f compose.rabbitmq.yml up -d --wait
docker compose -f compose.rabbitmq.yml ps
docker compose -f compose.rabbitmq.yml exec rabbitmq rabbitmq-diagnostics -q ping
```

Начальные RABBITMQ_DEFAULT_* применяются при первом создании пустых данных.
Изменение env не меняет пароль уже существующего пользователя в volume.
После повторного запуска используйте те же реквизиты; не удаляйте volume для
«исправления» входа. Если имя проекта уже занято другим вашим экспериментом,
выясните его назначение до запуска; никаких prune/удалений чужих ресурсов.

4. Откройте http://localhost:15672, войдите введёнными реквизитами, выберите vhost
   slotly. Пока событий нет, приложение ещё могло не создать exchange/queue:
   топология объявляется при первой попытке публикации.

5. В том же терминале задайте несекретные настройки API и передайте реквизиты
   из локального окружения, затем запустите API:

```powershell
$env:RabbitMq__Enabled = 'true'
$env:RabbitMq__HostName = 'localhost'
$env:RabbitMq__Port = '5672'
$env:RabbitMq__VirtualHost = 'slotly'
$env:RabbitMq__UserName = $env:SLOTLY_RABBITMQ_USER
$env:RabbitMq__Password = $env:SLOTLY_RABBITMQ_PASSWORD
$env:RabbitMq__PublishTimeoutSeconds = '5'
dotnet run --project Slotly.Api --no-launch-profile -- --environment Development --urls http://localhost:5055
```

Убедитесь, что штатный AdministratorBootstrap остаётся выключен.
Для постоянной локальной настройки используйте User Secrets RabbitMq:UserName /
RabbitMq:Password либо защищённое окружение; не вписывайте рабочие значения в JSON
проекта. Изменение конфигурации требует нового запуска API; восстановление самого
брокера при неизменной конфигурации перезапуска API не требует.

6. В отдельном терминале запустите прежний frontend:

```powershell
Set-Location 'D:\Development\Projects\Slotly-fresh\Slotly.Web'
npm.cmd run dev
```

Откройте http://localhost:5173 и создайте одну учебную запись прежним публичным
сценарием. Ожидается прежнее подтверждение/201 и новый booking.created.

7. В management UI: Exchanges → slotly.events (topic/durable), затем Queues and
   Streams → slotly.booking-events (classic/durable, binding booking.*).
   Consumers=0 — постоянного обработчика ещё нет. В Get messages выберите
   **Ack mode: Nack message requeue true** для просмотра с возвратом в очередь.
   Режим **Ack message requeue false** удаляет прочитанные сообщения; используйте
   его только осознанно для своих учебных сообщений. При возврате возможна
   повторная выдача того же EventId — это не новая бизнес-публикация.
   Сверьте JSON, routing key, MessageId, content_type, delivery_mode=2.

8. В панели отмените одну учебную запись, а другую завершите администратором.
   Ожидаются booking.cancelled/booking.completed. Для двух действий нужны разные
   Confirmed записи. Повтор того же PATCH не увеличивает число новых EventId;
   попытка противоположного терминального перехода возвращает 409 без события.

9. В третьем PowerShell (без секретов в командах) остановите только этот брокер:

```powershell
Set-Location 'D:\Development\Projects\Slotly-fresh'
$env:SLOTLY_RABBITMQ_USER = 'unused-for-stop'
$env:SLOTLY_RABBITMQ_PASSWORD = 'unused-for-stop'
docker compose -f compose.rabbitmq.yml stop
```

Эти placeholders нужны только интерполяции Compose для stop/ps, не меняют данные
volume и пароль брокера. Пока брокер выключен, создайте ещё одну учебную запись:
после ограниченной задержки она должна сохраниться с обычным успехом. В API будет
warning с безопасными идентификаторами/причиной. Такое событие может быть потеряно.
Для последующего запуска **верните настоящие локальные значения** скрытым вводом
из шага 2 в этом терминале; не запускайте up с placeholders из шага stop.

10. В терминале с настоящими реквизитами:

```powershell
docker compose -f compose.rabbitmq.yml up -d --wait
docker compose -f compose.rabbitmq.yml ps
```

Создайте новую учебную запись, не перезапуская API. Её новый EventId должен попасть
в очередь. Отсутствующее событие шага 9 автоматически не восстанавливается.

11. Остановите API/frontend сочетанием Ctrl+C в их терминалах, а брокер командой
   `docker compose -f compose.rabbitmq.yml stop` в терминале с настройками.
   Повторный запуск — `docker compose -f compose.rabbitmq.yml up -d --wait`.
   Необязательный `docker compose -f compose.rabbitmq.yml down` убирает только
   контейнер/сеть этого проекта и сохраняет named volume. В обычной остановке
   флаг удаления volumes не используется: данные очереди должны сохраниться.
   В терминале API удалите локальные реквизиты после остановки:

```powershell
Remove-Item Env:SLOTLY_RABBITMQ_USER, Env:SLOTLY_RABBITMQ_PASSWORD -ErrorAction SilentlyContinue
Remove-Item Env:RabbitMq__UserName, Env:RabbitMq__Password, Env:RabbitMq__Enabled -ErrorAction SilentlyContinue
```

Автоматические проверки не использовали локальную пользовательскую БД или рабочую очередь.

## Далее

Исходный план из 17 этапов сохранён. После проверки и фиксации этапа 10:
11 — .NET Worker, 12 — Telegram-бот, 13 — надёжность RabbitMQ (Outbox/повторы/дубли),
14 — архитектура и безопасность, 15 — автоматические тесты, 16 — полный Docker/Compose,
17 — финализация. Проект не объявляется завершённым. Commit/push этапа 10 не выполнялись.
