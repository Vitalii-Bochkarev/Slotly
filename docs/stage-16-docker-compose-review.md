# Этап 16 — локальный Docker Compose

Стенд запускается из `compose.slotly.yml` в отдельном проекте
`slotly-stage16`. PostgreSQL 18 и RabbitMQ 4.4.1 используют именованные
тома `postgres-data` и `rabbitmq-data` с префиксом проекта. Их адреса
`postgres:5432` и `rabbitmq:5672` доступны внутри сети Compose.
У брокера отдельный vhost `slotly-compose`. Существующий
`compose.rabbitmq.yml` можно оставить запущенным. Новый стенд не публикует
порты 5432, 5672 и 15672. На хосте открыт только web-порт на loopback.
Если 8080 занят, задайте другой `SLOTLY_WEB_PORT`.

Контейнер `migrate` запускает EF Core `MigrateAsync` без API и Worker.
Он получает только параметры подключения к PostgreSQL. В Postgres проверяется
готовность TCP, в RabbitMQ — доступность портов брокера. API и Worker ждут
готовности этих сервисов и успешного завершения `migrate`. Повторный запуск
использует историю EF в сохранённой БД. [Порядок запуска Compose](https://docs.docker.com/compose/how-tos/startup-order/)

Многостадийные Dockerfile публикуют .NET приложения в Release и собирают
Vue с `npm ci` и `npm run build`. nginx отдаёт сборку и сохраняет
SPA-маршруты при прямом переходе. Относительные запросы `/api` проксируются
в API в той же сети, с исходным URI и Host. Для локального HTTP-стенда
браузер использует один origin. Healthcheck web проверяет и HTML, и
`/api/salon/info`. Образы SDK и runtime используют ветку .NET 10,
frontend собирается на Node 24, nginx — stable Alpine.

## Локальные настройки и запуск

Из корня репозитория подготовьте настройки.

```powershell
Copy-Item docker/.env.example .env.slotly.local
```

Заполните пустые обязательные поля в игнорируемом Git `.env.slotly.local`.
Для PostgreSQL используйте случайный пароль в hex. Он подставляется в
строку Npgsql и не содержит разделителей. Для RabbitMQ тоже подойдёт
случайная hex-строка. Для JWT сгенерируйте 64 случайных байта и закодируйте их в Base64.
Пустые обязательные настройки останавливают Compose до запуска.

```powershell
# В PowerShell 7 можно записать сгенерированные значения прямо в локальный файл.
$localEnvPath = '.env.slotly.local'
$localLines = Get-Content -LiteralPath $localEnvPath
$localLines = $localLines | ForEach-Object {
    if ($_ -match '^SLOTLY_(POSTGRES|RABBITMQ)_PASSWORD=$') {
        $_ + [Convert]::ToHexString([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(24))
    } elseif ($_ -eq 'SLOTLY_JWT_SIGNING_KEY_BASE64=') {
        $_ + [Convert]::ToBase64String([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(64))
    } else { $_ }
}
Set-Content -LiteralPath $localEnvPath -Value $localLines
Remove-Variable localLines
```

Для запуска и наблюдения:

```powershell
$slotly = @('compose','--env-file','.env.slotly.local','-f','compose.slotly.yml')
docker @slotly config --quiet
docker @slotly up -d --build --wait --wait-timeout 120
docker @slotly ps -a
docker @slotly logs --tail 100 migrate api worker web
```

Ожидается, что `migrate` завершится с кодом 0 и остальные сервисы будут
запущены. Если нужно выполнить только шаг EF до запуска приложения:

```powershell
docker @slotly run --rm --build migrate
```

Откройте http://127.0.0.1:8080 или порт из локального файла. Для проверки:

```powershell
Invoke-RestMethod http://127.0.0.1:8080/api/salon/info
docker @slotly exec rabbitmq rabbitmqctl -q list_queues -p slotly-compose name consumers
```

У `slotly.booking-events` ожидается один consumer. RabbitMQ Management
начального отдельного стенда остаётся на его прежнем порту. Команда
`docker compose config --quiet` проверяет конфигурацию без вывода секретов.
Пароли PostgreSQL и RabbitMQ действуют при инициализации пустых томов.
Редактирование env-файла само по себе не меняет уже созданные учётные записи.

## Первый администратор

Пока таблица пользователей пуста, заполните в локальном env-файле
`SLOTLY_BOOTSTRAP_LOGIN` и `SLOTLY_BOOTSTRAP_PASSWORD`. Запустите временный
overlay, который пересоздаёт только API. Bootstrap использует штатный
механизм API и разрешён в окружении Development.

```powershell
$slotlyBootstrap = $slotly + @('-f','compose.slotly.bootstrap.yml')
docker @slotlyBootstrap up -d --no-deps --force-recreate api
docker @slotlyBootstrap logs --tail 50 api
```

После создания администратора пересоздайте API с базовой конфигурацией.
Она возвращает Production и отключает bootstrap. Удалите значения
`SLOTLY_BOOTSTRAP_LOGIN` и `SLOTLY_BOOTSTRAP_PASSWORD` из локального
env-файла и войдите в панель через `/staff/login` на том же origin.

```powershell
docker @slotly up -d --no-deps --force-recreate api
```

## Остановка и повторный запуск

```powershell
docker @slotly stop
docker @slotly up -d --wait --wait-timeout 120
docker @slotly down
```

`stop` оставляет контейнеры, `down` удаляет контейнеры и сеть. Обе
команды сохраняют именованные тома. При следующем `up` используется
та же БД, если имя проекта и настройки подключения совпадают. Для второго
экземпляра задайте другое имя проекта через `-p`, отдельный env-файл
и свободный `SLOTLY_WEB_PORT`.

## Тестовый Telegram

Используйте отдельного тестового бота. В локальном env-файле задайте
`SLOTLY_TELEGRAM_ENABLED=true`, укажите имя бота без `@` через
`SLOTLY_TELEGRAM_BOT_USERNAME` и токен через `SLOTLY_TELEGRAM_BOT_TOKEN`.
API получает имя бота и флаг для выдачи ссылки, Worker дополнительно
получает токен для polling и отправки уведомлений.

```powershell
docker @slotly up -d --force-recreate api worker
docker @slotly logs --tail 100 api worker
```

Откройте веб-интерфейс и создайте тестовую запись. Перейдите по ссылке
к боту и проверьте привязку и подтверждение. После проверки верните
`SLOTLY_TELEGRAM_ENABLED=false`, очистите значение токена в локальном
файле и снова пересоздайте API и Worker указанной командой.

## Результаты проверки

Стенд собран и запущен через Docker Compose в отдельных проектах
`slotly-stage16-smoke-96db1654` и `slotly-stage16-smoke-dbed69dc`
со случайными локальными паролями и отдельными томами. Проверочный
скрипт использовал временный env-файл вне репозитория.

| Сценарий | Результат |
| --- | --- |
| Сборка | Release-публикация API, Worker и мигратора. Production-сборка Vue с `npm ci`. |
| Пустой том PostgreSQL | Сервисы дождались готовности БД и брокера. Мигратор завершился с кодом 0. В истории 8 миграций, последняя — `AddBookingOutboxAndInbox`. До bootstrap пользователей 0. |
| Браузер и reverse proxy | Headless Chrome отрисовал приложение Vue. nginx отдал стартовый HTML, production JavaScript и SPA-маршрут `/staff/login` с HTTP 200. `GET /api/salon/info` вернул JSON с часовым поясом из настроек стенда. |
| Worker | У `slotly.booking-events` один consumer в vhost `slotly-compose` после свежего старта и после повторного запуска. |
| Первый администратор | Overlay создал одного администратора. После возврата к базовой конфигурации проверены Production, выключенный bootstrap и отсутствие его реквизитов в API. Вход и создание тестовой услуги выполнены через nginx. Заголовок `Location` при создании услуги сохранил внешний origin. |
| Повторный запуск | После `down` и `up --wait` мигратор завершился с кодом 0. История EF осталась прежней. Администратор снова вошёл, тестовая услуга осталась доступной по прежнему ID. |
| Изоляция и настройки | Проверены базовая конфигурация и overlay через `config --quiet`. На хосте опубликован только web-порт. Telegram выключен по умолчанию. В конфигурации с включённым Telegram синтетический токен был передан только Worker. Ключ JWT в тестовом запуске передавался только в API. |
| Git | `git diff --check` и проверка пробелов в новых файлах прошли. Содержимое исходных изменений этапов 13–15 сверено по SHA-256. |

Тестовые Compose-контейнеры остановлены через `down` с сохранением
именованных томов. Проверки использовали тестовые БД и брокеры Compose.

В общий ручной прогон входят запись клиента через интерфейс, роли и
основные операции панели, доставка всех трёх событий, восстановление
публикации после сбоя RabbitMQ, обработка повторов и DLQ, а также
привязка, отмена и напоминания с тестовым Telegram-ботом. В проверке
этапа 16 Telegram запускался с выключенным флагом.
