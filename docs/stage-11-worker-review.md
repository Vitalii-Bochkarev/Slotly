# Этап 11 — .NET Worker Service

Работа начата на чистой ветке main с HEAD ba83267. Slotly.Worker — отдельный
Generic Host на .NET 10 с RabbitMQ.Client 7.3.0. Ему достаточно RabbitMQ.
Он использует типы Slotly.Contracts и общую AMQP-топологию Infrastructure.
Worker не создаёт DbContext. API использует тот же helper объявления
топологии. Exchange `slotly.events`, durable classic queue
`slotly.booking-events` и binding `booking.*` сохранены. AMQP 406 завершает
Worker с сообщением `topology-conflict` и кодом 1. Топология остаётся на месте.

| Компонент | Назначение |
| --- | --- |
| Slotly.Worker/Program.cs | Запуск и код завершения Generic Host |
| Slotly.Worker/Configuration/WorkerRabbitMqOptions.cs | Настройки, DI и валидация |
| Slotly.Worker/Consumers/BookingConsumer.cs | Подписка, QoS, подтверждения, остановка и восстановление |
| Slotly.Worker/Consumers/DeliveryProcessor.cs | Валидация сообщения, выбор обработчика и решение об ACK |
| Slotly.Worker/Handlers/BookingHandlers.cs | Обработчики created, cancelled и completed |
| Slotly.Worker/appsettings.json | Параметры запуска без реквизитов |
| Slotly.Infrastructure/Messaging/BookingEventTopology.cs | Общее объявление топологии Worker и API |
| Slotly.Tests/Worker/DeliveryProcessorTests.cs | Контракты, решение об ACK, отмена и настройки |
| Slotly.IntegrationTests/BookingWorkerTests.cs | Реальный AMQP, восстановление, подтверждения и остановка |

## Работа с доставками

AsyncEventingBasicConsumer получает сообщения с autoAck=false. Callback
копирует тело до возврата управления клиенту. Копия ограничена 16 КиБ.
Буфер ограничен prefetch. Callback передаёт доставки в буфер, а подписку,
ACK, NACK и отмену подписки выполняет один цикл. Обработчик не получает
AMQP-канал. Prefetch больше единицы допускает несколько доставок в полёте
при одном активном обработчике.

Проверяются exchange, согласованность routing key и AMQP Type,
ContentType application/json, ContentEncoding utf-8 и MessageId в формате
GUID D. Тело проверяется как строгий UTF-8. В JSON проверяются тип, явно заданная
schemaVersion 1, совпадение
eventId с MessageId, положительные bookingId/masterId/serviceId и время UTC.
Лог успеха содержит EventId, EventType, BookingId, MasterId, ServiceId
и Result=processed.

| Исход | Действие |
| --- | --- |
| Handler завершился успешно | Индивидуальный ACK |
| Неверный формат, тип, версия или обязательные поля | Безопасная причина и NACK с requeue=false |
| Неожиданное исключение Handler | Без ACK, закрытие сессии, возврат unacked, выход с кодом 1 |
| Обрыв или отмена до подтверждения | Брокер возвращает unacked при закрытии или обнаружении обрыва |

При текущей топологии без DLQ отклонённое с requeue=false сообщение
удаляется брокером. После сбоя Handler этот процесс прекращает работу
до повторной подписки. Перед перезапуском нужно разобраться в причине.
Ручной перезапуск или другой экземпляр может получить ту же доставку.

## Восстановление и остановка

Worker держит одно соединение и одну подписку на сессию. При недоступности
брокера или потере подписки он освобождает ресурсы, выдерживает паузу и
подключается заново. Автоматическое recovery клиента отключено.
При обрыве активный Handler получает отмену. Worker ждёт его завершения
перед повторной подпиской и останавливается, если обработчик не успел.

Ctrl+C прекращает приём в локальный буфер. Владелец канала отменяет подписку
через BasicCancel и даёт текущему Handler завершиться в пределах
DrainTimeoutSeconds. Только успешная доставка подтверждается. По истечении
срока Handler получает отмену. Закрытие транспорта возвращает остаток
unacked, включая буфер prefetch. CloseAsync имеет отдельный секундный срок.
Хост даёт службе 40 секунд на остановку.

| Ключ секции RabbitMq | Значение по умолчанию и границы |
| --- | --- |
| Enabled | false. Отключённый потребитель не подключается |
| HostName | localhost. Имя или IP без URI |
| Port | 5672, 1–65535 |
| VirtualHost | slotly |
| UserName, Password | Обязательны при Enabled=true |
| PrefetchCount | 8, 1–128 |
| ConnectionTimeoutSeconds | 5, 1–30. Подключение и обычное подтверждение |
| ReconnectDelaySeconds | 3, 1–30 |
| DrainTimeoutSeconds | 10, 1–30 |

Задавайте реквизиты в окружении или User Secrets проекта Worker
в Development. Прикладная диагностика не выводит payload, реквизиты и текст
исключения клиента. Локальный Compose публикует AMQP на loopback без TLS.

## Ручной запуск через PowerShell

1. Запустите локальный RabbitMQ по инструкции этапа 10. В Management UI
   на порту 15672 создайте отдельный vhost `slotly-stage11-check` и выдайте
   тестовому пользователю права configure/write/read на него. Используйте этот
   vhost во всех шагах проверки.

2. В отдельном PowerShell запустите Worker. Для этого сценария API не требуется.

```powershell
Set-Location 'D:\Development\Projects\Slotly-fresh\Slotly.Worker'
$env:RabbitMq__Enabled = 'true'
$env:RabbitMq__HostName = 'localhost'
$env:RabbitMq__Port = '5672'
$env:RabbitMq__VirtualHost = 'slotly-stage11-check'
$env:RabbitMq__UserName = Read-Host 'Логин тестового RabbitMQ'
$workerSecret = Read-Host 'Пароль тестового RabbitMQ' -AsSecureString
$env:RabbitMq__Password = [System.Net.NetworkCredential]::new('', $workerSecret).Password
$workerSecret.Dispose()
Remove-Variable workerSecret
try { dotnet run -c Release --no-launch-profile }
finally { Remove-Item Env:RabbitMq__Password -ErrorAction SilentlyContinue }
```

3. В Queues and Streams откройте `slotly.booking-events` тестового vhost.
   Ожидается Consumers=1. В Exchanges откройте `slotly.events` и в
   Publish message задайте routing key `booking.created`. Добавьте свойства
   `type=booking.created`, `content_type=application/json`,
   `content_encoding=utf-8`, `message_id` равный eventId из тела.

```json
{"eventId":"18e8fd70-c4eb-4d0b-b08e-e15563986614","eventType":"booking.created","schemaVersion":1,"occurredAtUtc":"2030-01-01T12:00:00Z","bookingId":1,"masterId":2,"serviceId":3}
```

4. Сверьте EventId и Result=processed в логе. Ready и Unacked должны вернуться
   к нулю. Повторите для cancelled и completed с новым GUID и одинаковым типом
   в routing key, AMQP Type и JSON. Для отрицательной проверки задайте
   правильные AMQP-свойства и тело `{`. Worker пишет `invalid-json`,
   а брокер удаляет отклонённое сообщение без повторной доставки.
5. Нажмите Ctrl+C и проверьте Consumers=0. В отдельном тестовом экземпляре
   брокера можно остановить и запустить RabbitMQ при работающем Worker.
   После восстановления ожидается одна подписка и обработка нового события.
   Сценарии остановки во время Handler проверены автоматическими тестами
   с управляемой задержкой.

## Ограничения и дальнейшие этапы

Обработчики пишут результат в журнал. Уведомления через Telegram,
подтверждение визита, защищённые ссылки, самостоятельная отмена и перенос
относятся к дальнейшим этапам. Напоминания за 24 часа и возможные напоминания
за час потребуют долговечного расписания. Перед отправкой нужно проверять
актуальный статус записи, учитывать отмену и повторную обработку, а после
перезапуска восстанавливать запланированную работу.

Потерянный ACK допускает повторную обработку. Прямая публикация этапа 10
допускает потерю события после фиксации записи. Transactional Outbox,
устойчивая дедупликация, Retry и DLQ запланированы на этап 13. Порядок
доставки при повторной постановке может меняться.

## Code Review и результаты

Проверены границы конкуренции. Канал использует один цикл, а сигналы
завершения буфера допускаются с нескольких потоков. Проверка JSON учитывает
отложенное декодирование строк в JsonDocument. Повреждённый UTF-8 и ошибочный
Unicode escape классифицируются как некорректная доставка, отдельные тесты
проверяют оба случая. Точка входа Worker помещена в собственное пространство
имён, чтобы тестовые проекты могли ссылаться на Worker и API одновременно.

Проверки выполнены 26.11.2026 с .NET SDK 10.0.402. Итоговая сборка Release
прошла с 0 ошибок и 0 предупреждений. Полный backend-прогон дал **391/391**
без падений и пропусков. Из них 328 unit/component и 63 интеграционных.
К 359 проверкам этапа 10 добавились 27 unit/component и 5 интеграционных.
TRX сохранены в игнорируемом TestResults/stage11-verified.

```powershell
dotnet build Slotly.slnx -c Release
$env:SLOTLY_RUN_POSTGRES_TESTS = '1'
$env:SLOTLY_RUN_RABBITMQ_TESTS = '1'
$env:RabbitMq__Enabled = 'false'
dotnet test Slotly.slnx -c Release --no-build --no-restore
git diff --check
```

Интеграционные тесты поднимают собственные PostgreSQL и RabbitMQ через
Testcontainers. Тестовый хост Worker получает настройки контейнера
из памяти. Проверены доставка трёх событий штатным обработчикам и ACK,
удаление некорректного JSON, восстановление после первого отказа и
обрыва с одной подпиской, ACK завершившегося Handler при остановке,
возврат неподтверждённой доставки по сроку и при исключении Handler.
Отдельный запуск исполняемого Worker с Enabled=false показал запуск
Generic Host и отключённого потребителя.

### Ручная проверка пользователя — 27.11.2026

| Сценарий | Подтверждённый результат |
| --- | --- |
| `booking.created`, `booking.cancelled`, `booking.completed` | Worker обработал все три типа событий |
| Подтверждение доставки | ACK после успешной обработки проверен |
| Некорректные AMQP-метаданные | Worker отклонил доставку |
| Перезапуск RabbitMQ при работающем Worker | Подписка восстановилась без перезапуска Worker |

Эти результаты предоставлены пользователем. При финализации повторно
проверены состав изменений, пробелы и признаки секретов в кандидатах
коммита. Изменения финализации ограничены документацией. Результаты
автоматических проверок относятся к полному прогону 26.11.2026.

Git diff --check прошёл. Начальный HEAD ba83267 сохранён. В рабочем дереве
6 изменённых и 11 новых файлов, индекс пуст. Рабочие реквизиты в кандидатах
не обнаружены. Сборка, тесты и локальные реквизиты исключены из Git.
Для проверки использовались тестовые БД и очередь. Commit и push не выполнялись.
