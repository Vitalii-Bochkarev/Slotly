# Точечный review BookingService.CreateAsync

## Найдено и исправлено

1. **40001 до SaveChangesAsync уходил наружу.** BeginTransactionAsync и весь вызов
   AvailabilityService находились вне try. Теперь обработчик охватывает открытие,
   чтение, сохранение и COMMIT.
2. **Не учитывалась обёртка стратегии Npgsql EF Core.** Стандартная стратегия может
   обернуть transient-ошибку SELECT в InvalidOperationException. Распознаются только
   известные формы с подтверждённым SQLSTATE 40001: напрямую, внутри DbUpdateException,
   внутри InvalidOperationException и внутри её DbUpdateException. Текст сообщения
   исключения не анализируется.
3. **Любой FK conflict превращался в 409.** Эта ветка удалена. 23503, 23505, CHECK,
   ошибки доступа, сети и неизвестные обёртки не выдаются за конфликт времени.
4. **23P01 проверялся не для всех форм.** И прямая серверная ошибка, и её обёртка
   DbUpdateException обрабатываются только при ConstraintName = EX_Bookings_MasterTime.
   Другой или отсутствующий ConstraintName не соответствует ожидаемому конфликту.
5. **Явный rollback после неудачного COMMIT мог скрыть 40001.** Сервер к этому моменту
   может уже завершить транзакцию, а повторный RollbackAsync бросает InvalidOperationException.
   await using расположен внутри try: до входа в catch выполняется DisposeAsync.
   Npgsql откатывает только ещё активную транзакцию; завершённую повторно не откатывает.
   Ранние бизнес-отказы также освобождают транзакцию. При отказе BeginTransaction,
   когда объект транзакции ещё не возвращён, откат по несуществующему объекту не вызывается.
6. **Отмена могла конкурировать с обработкой 409.** В начале метода проверяется токен;
   OperationCanceledException не соответствует фильтру catch. После очистки ожидаемого
   конфликта токен проверяется повторно. Cleanup не использует отменённый токен запроса.
7. После ожидаемой ошибки созданная сущность отсоединяется от DbContext, в том числе
   если SaveChanges уже перевёл её в Unchanged, а COMMIT затем был отклонён.

## Какие исключения учитываются

| Этап | Существенные формы и поведение |
| --- | --- |
| BeginTransactionAsync | Отмена, сетевые/серверные ошибки открытия и ошибки состояния. Только подтверждённый 40001 превращается в конфликт; наличие серверного BEGIN не предполагается: Npgsql может отправлять его вместе с первым запросом |
| Чтение AvailabilityService | PostgresException либо InvalidOperationException от стандартной стратегии для transient-ошибки. 40001 обрабатывается, отмена и остальные ошибки сохраняются |
| SaveChangesAsync | PostgresException внутри DbUpdateException, возможно с внешней InvalidOperationException для transient-ошибки. Допустимы только 40001 и ожидаемое ограничение 23P01; прочие ошибки не маскируются |
| CommitAsync | Обычно прямая PostgresException, отмена либо NpgsqlException с сетевой/timeout-причиной. 40001 возвращает конфликт; потеря связи не даёт оснований утверждать ни конфликт, ни успешный COMMIT |

Возвращается существующий BookingResultStatus.Conflict с безопасным русским сообщением.
Автоматического повтора нет: после 40001 повторять нужно всю операцию с новым чтением
доступности, а не отдельный INSERT из прежнего снимка. API-контракты, миграция и
бизнес-правила бронирования не изменены.

Npgsql.DisposeAsync сам логирует и подавляет свои ошибки rollback при разрушенном
соединении. Сервис не меняет это поведение драйвера. Если исключение освобождения
ресурса всё же выходит наружу, неизвестная ошибка не преобразуется в обычный 409.

## Файлы

- Изменён `Slotly.Infrastructure/Bookings/BookingService.cs`.
- Добавлен `Slotly.Tests/Bookings/BookingServiceExceptionTests.cs`.
- Добавлен `Slotly.Tests/Bookings/ScriptedBookingDatabase.cs` — тестовый ADO.NET-стенд,
  который не открывает сеть. EF выполняет чтение через настоящий AvailabilityService;
  сохранение и транзакция моделируются для управляемого воспроизведения отказов.
- Добавлен этот отчёт `docs/development-reports/booking-service-review.md`.

## Проверки

```text
dotnet build Slotly.slnx --no-restore -m:1 -p:UseSharedCompilation=false
dotnet test Slotly.slnx --no-build --no-restore -m:1
```

Итог: **0 ошибок и предупреждений сборки; 246 успешных тестов, 0 неуспешных,
0 пропущенных**. Добавлено 30 проверок; прежние 216 продолжают проходить.

Покрыты 40001 на каждом этапе, известные обёртки, ожидаемое/чужое ограничение 23P01,
немаскируемые ошибки FK/unique/CHECK/прав/сети, отмена на каждом этапе и её гонка
с конфликтом, активная и уже завершённая транзакция после отказа COMMIT, очистка
ChangeTracker, ранний отказ и успешное сохранение.

Это проверки управления потоком и ресурсов, а не интеграционные проверки Npgsql
на сервере. Реальная PostgreSQL, SQL-конкуренция и потеря сети во время COMMIT не
тестировались. Новых библиотек нет. Миграции не выполнялись; существующая миграция
и конфигурация подключения не изменялись. Git-команды не выполнялись.

## Основания для обработки

- [Исключения Npgsql](https://www.npgsql.org/doc/diagnostics/exceptions_notices.html).
- [Npgsql EF Core 10.0.3: обёртка стратегии выполнения](https://github.com/npgsql/efcore.pg/blob/v10.0.3/src/EFCore.PG/Storage/Internal/NpgsqlExecutionStrategy.cs).
- [Npgsql 10: DisposeAsync и проверка завершённой транзакции](https://github.com/npgsql/npgsql/blob/v10.0.0/src/Npgsql/NpgsqlTransaction.cs).
- [PostgreSQL: повтор всей транзакции после serialization failure](https://www.postgresql.org/docs/18/mvcc-serialization-failure-handling.html).
