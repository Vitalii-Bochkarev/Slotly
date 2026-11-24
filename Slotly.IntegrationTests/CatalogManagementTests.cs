using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Slotly.Api.Dtos;
using Slotly.Domain.Entities;
using Slotly.IntegrationTests.Infrastructure;

namespace Slotly.IntegrationTests;

/// <summary>Изолированные HTTP/PostgreSQL-проверки активации и окончательного удаления справочников.</summary>
[Collection("PostgreSQL")]
[Trait("Category", "PostgreSQL")]
public sealed class CatalogManagementTests(PostgresFixture fixture)
{
    /// <summary>Повторная активация сохраняет ID и все связи, не включает связанные Service/Master/User.</summary>
    [PostgresFact]
    public async Task Activation_PreservesIdsLinksSchedulesBookingsAndInactiveUser()
    {
        await using var factory = fixture.CreateFactory();
        using var admin = await factory.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(admin, fixture);
        using var bookingResponse = await admin.PostAsJsonAsync("/api/bookings", scenario.Request());
        Assert.Equal(HttpStatusCode.Created, bookingResponse.StatusCode);
        var booking = (await bookingResponse.Content.ReadFromJsonAsync<BookingResponse>())!;
        using var exceptionResponse = await admin.PutAsJsonAsync($"/api/masters/{scenario.MasterId}/schedule-exceptions/{scenario.Date.AddDays(7):yyyy-MM-dd}",
            new { isWorkingDay = false });
        Assert.Equal(HttpStatusCode.NoContent, exceptionResponse.StatusCode);
        using var createUser = await admin.PostAsJsonAsync("/api/users", new CreateUserRequest("catalog-" + Guid.NewGuid().ToString("N"),
            "Synthetic-only-12345", UserRole.Master, scenario.MasterId));
        var user = (await createUser.Content.ReadFromJsonAsync<UserResponse>())!;
        await using var context = fixture.CreateContext();
        await context.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false));
        var originalUser = await context.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/services/{scenario.ServiceId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/masters/{scenario.MasterId}")).StatusCode);
        for (var attempt = 0; attempt < 2; attempt++)
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PatchAsync($"/api/services/{scenario.ServiceId}/activate", null)).StatusCode);
        Assert.True(await context.Services.Where(s => s.Id == scenario.ServiceId).Select(s => s.IsActive).SingleAsync());
        Assert.False(await context.Masters.Where(m => m.Id == scenario.MasterId).Select(m => m.IsActive).SingleAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/services/{scenario.ServiceId}")).StatusCode);
        for (var attempt = 0; attempt < 2; attempt++)
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PatchAsync($"/api/masters/{scenario.MasterId}/activate", null)).StatusCode);
        Assert.True(await context.Masters.Where(m => m.Id == scenario.MasterId).Select(m => m.IsActive).SingleAsync());
        Assert.False(await context.Services.Where(s => s.Id == scenario.ServiceId).Select(s => s.IsActive).SingleAsync());
        Assert.Equal(1, await context.MasterServices.CountAsync(s => s.ServiceId == scenario.ServiceId && s.MasterId == scenario.MasterId));
        Assert.Equal(1, await context.WorkSchedules.CountAsync(s => s.MasterId == scenario.MasterId));
        Assert.Equal(1, await context.ScheduleExceptions.CountAsync(s => s.MasterId == scenario.MasterId));
        var unchangedUser = await context.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
        Assert.False(unchangedUser.IsActive);
        Assert.Equal(originalUser.PasswordHash, unchangedUser.PasswordHash);
        Assert.Equal(originalUser.Role, unchangedUser.Role);
        Assert.Equal(originalUser.MasterId, unchangedUser.MasterId);
        Assert.Equal(BookingStatus.Confirmed, (await context.Bookings.AsNoTracking().SingleAsync(b => b.Id == booking.Id)).Status);
    }

    /// <summary>Неиспользованная услуга удаляется только после деактивации; повторное удаление и неизвестная активация — 404.</summary>
    [PostgresFact]
    public async Task PermanentDeletion_RequiresInactiveAndRemovesOnlyUnusedService()
    {
        await using var factory = fixture.CreateFactory();
        using var admin = await factory.CreateAdministratorClientAsync();
        using var created = await admin.PostAsJsonAsync("/api/services", new { name = "Удаляемая учебная услуга", durationMinutes = 60, price = 100 });
        var service = (await created.Content.ReadFromJsonAsync<ServiceResponse>())!;
        await AssertConflict(await admin.DeleteAsync($"/api/services/{service.Id}/permanent"), "Сначала деактивируйте услугу.");
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/services/{service.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/services/{service.Id}/permanent")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/services/{service.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/services/{service.Id}/permanent")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PatchAsync($"/api/services/{service.Id}/activate", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PatchAsync("/api/masters/2147483647/activate", null)).StatusCode);
    }

    /// <summary>Любой статус и любая дата записи сохраняют услугу и историю, даже без назначения мастеру.</summary>
    [PostgresFact]
    public async Task PermanentDeletion_BlocksBookingsOfEveryStatusAndPastDates()
    {
        await using var factory = fixture.CreateFactory();
        using var admin = await factory.CreateAdministratorClientAsync();
        foreach (var status in Enum.GetValues<BookingStatus>())
        {
            var scenario = await ApiScenario.CreateAsync(admin, fixture);
            using var response = await admin.PostAsJsonAsync("/api/bookings", scenario.Request());
            var booking = (await response.Content.ReadFromJsonAsync<BookingResponse>())!;
            if (status != BookingStatus.Confirmed)
                Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsync($"/api/bookings/{booking.Id}/{(status == BookingStatus.Cancelled ? "cancel" : "complete")}", null)).StatusCode);
            await using var context = fixture.CreateContext();
            if (status == BookingStatus.Completed)
                await context.Bookings.Where(b => b.Id == booking.Id).ExecuteUpdateAsync(s => s.SetProperty(b => b.Date, new DateOnly(2020, 1, 1)));
            Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/masters/{scenario.MasterId}/services/{scenario.ServiceId}")).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/services/{scenario.ServiceId}")).StatusCode);
            await AssertConflict(await admin.DeleteAsync($"/api/services/{scenario.ServiceId}/permanent"), "Услуга используется в записях.");
            Assert.True(await context.Services.AnyAsync(s => s.Id == scenario.ServiceId));
            Assert.Equal(status, await context.Bookings.Where(b => b.Id == booking.Id).Select(b => b.Status).SingleAsync());
        }
    }

    /// <summary>Назначение не снимается автоматически; RESTRICT защищает связь даже при прямом DELETE в PostgreSQL.</summary>
    [PostgresFact]
    public async Task PermanentDeletion_BlocksAssignmentsAndDatabaseNeverCascadesThem()
    {
        await using var factory = fixture.CreateFactory();
        using var admin = await factory.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(admin, fixture);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/services/{scenario.ServiceId}")).StatusCode);
        await AssertConflict(await admin.DeleteAsync($"/api/services/{scenario.ServiceId}/permanent"), "Сначала снимите назначения услуги мастерам.");
        await using var context = fixture.CreateContext();
        var error = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM \"Services\" WHERE \"Id\" = {scenario.ServiceId}"));
        Assert.Contains(error.SqlState, new[] { PostgresErrorCodes.ForeignKeyViolation, PostgresErrorCodes.RestrictViolation });
        Assert.Equal("FK_MasterServices_Services_ServiceId", error.ConstraintName);
        Assert.True(await context.MasterServices.AnyAsync(s => s.ServiceId == scenario.ServiceId));
        Assert.True(await context.Masters.AnyAsync(m => m.Id == scenario.MasterId));
    }

    /// <summary>Анонимный запрос получает 401, Master — 403 на каждой новой операции; данные не меняются.</summary>
    [PostgresFact]
    public async Task NewOperations_AreAdministratorOnly()
    {
        await using var factory = fixture.CreateFactory();
        using var admin = await factory.CreateAdministratorClientAsync();
        using var anonymous = factory.CreateApiClient();
        var scenario = await ApiScenario.CreateAsync(admin, fixture);
        var login = "catalog-master-" + Guid.NewGuid().ToString("N");
        using var create = await admin.PostAsJsonAsync("/api/users", new CreateUserRequest(login, "Synthetic-only-12345", UserRole.Master, scenario.MasterId));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        using var master = factory.CreateApiClient();
        using var loginResponse = await master.PostAsJsonAsync("/api/auth/login", new LoginRequest(login, "Synthetic-only-12345"));
        var token = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!;
        master.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        await admin.DeleteAsync($"/api/services/{scenario.ServiceId}");
        await admin.DeleteAsync($"/api/masters/{scenario.MasterId}");
        foreach (var client in new[] { anonymous, master })
        foreach (var (method, path) in new[] {
            (HttpMethod.Patch, $"/api/services/{scenario.ServiceId}/activate"),
            (HttpMethod.Patch, $"/api/masters/{scenario.MasterId}/activate"),
            (HttpMethod.Delete, $"/api/services/{scenario.ServiceId}/permanent") })
        {
            using var response = await client.SendAsync(new HttpRequestMessage(method, path));
            Assert.Equal(client == anonymous ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden, response.StatusCode);
        }
        await using var context = fixture.CreateContext();
        Assert.False(await context.Services.Where(s => s.Id == scenario.ServiceId).Select(s => s.IsActive).SingleAsync());
        Assert.False(await context.Masters.Where(s => s.Id == scenario.MasterId).Select(s => s.IsActive).SingleAsync());
        Assert.True(await context.MasterServices.AnyAsync(s => s.ServiceId == scenario.ServiceId));
    }

    /// <summary>Настоящий конфликт FK после ранних проверок переводится в 409; транзакция удаления откатывается.</summary>
    [PostgresFact]
    public async Task ForeignKeyFailureDuringDelete_Is409AndRollsBack()
    {
        foreach (var booking in new[] { false, true })
        {
            await using var seedFactory = fixture.CreateFactory();
            using var seed = await seedFactory.CreateAdministratorClientAsync();
            var scenario = await ApiScenario.CreateAsync(seed, fixture);
            await seed.DeleteAsync($"/api/masters/{scenario.MasterId}/services/{scenario.ServiceId}");
            await seed.DeleteAsync($"/api/services/{scenario.ServiceId}");
            var interceptor = new ReferenceBeforeDelete(scenario, booking);
            await using var factory = fixture.CreateFactory(interceptor);
            using var admin = await factory.CreateAdministratorClientAsync();
            await AssertConflict(await admin.DeleteAsync($"/api/services/{scenario.ServiceId}/permanent"),
                booking ? "Услуга используется в записях." : "Сначала снимите назначения услуги мастерам.");
            Assert.True(interceptor.Inserted);
            await using var context = fixture.CreateContext();
            Assert.True(await context.Services.AnyAsync(s => s.Id == scenario.ServiceId));
            Assert.False(await context.MasterServices.AnyAsync(s => s.ServiceId == scenario.ServiceId));
            Assert.False(await context.Bookings.AnyAsync(s => s.ServiceId == scenario.ServiceId));
        }
    }

    /// <summary>FK нового назначения/бронирования ждёт блокировку DELETE, затем отказывает без потери связанных данных.</summary>
    [PostgresFact]
    public async Task ConcurrentReferenceCreation_CannotSlipThroughDeleteOrCascade()
    {
        foreach (var booking in new[] { false, true })
        {
            await using var seedFactory = fixture.CreateFactory();
            using var seed = await seedFactory.CreateAdministratorClientAsync();
            var scenario = await ApiScenario.CreateAsync(seed, fixture);
            await seed.DeleteAsync($"/api/masters/{scenario.MasterId}/services/{scenario.ServiceId}");
            await seed.DeleteAsync($"/api/services/{scenario.ServiceId}");
            var barrier = new DeleteBarrier();
            await using var factory = fixture.CreateFactory(barrier);
            using var admin = await factory.CreateAdministratorClientAsync();
            var deletion = admin.DeleteAsync($"/api/services/{scenario.ServiceId}/permanent");
            await barrier.Ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
            await using var connection = new NpgsqlConnection(fixture.ConnectionString);
            await connection.OpenAsync();
            await using var command = ReferenceCommand(connection, null, scenario, booking);
            var insertion = command.ExecuteNonQueryAsync();
            try
            {
                await using var observer = new NpgsqlConnection(fixture.ConnectionString);
                await observer.OpenAsync();
                await using var waiting = new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM pg_stat_activity WHERE pid = @pid AND wait_event_type = 'Lock')", observer);
                waiting.Parameters.AddWithValue("pid", connection.ProcessID);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (!((bool)(await waiting.ExecuteScalarAsync(deadline.Token))!))
                    await Task.Delay(20, deadline.Token);
            }
            finally { barrier.Resume.TrySetResult(); }
            Assert.Equal(HttpStatusCode.NoContent, (await deletion).StatusCode);
            var error = await Assert.ThrowsAsync<PostgresException>(async () => await insertion);
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
            await using var context = fixture.CreateContext();
            Assert.False(await context.Services.AnyAsync(s => s.Id == scenario.ServiceId));
            Assert.False(await context.MasterServices.AnyAsync(s => s.ServiceId == scenario.ServiceId));
            Assert.False(await context.Bookings.AnyAsync(s => s.ServiceId == scenario.ServiceId));
            Assert.True(await context.Masters.AnyAsync(s => s.Id == scenario.MasterId));
        }
    }

    /// <summary>Конкурентная активация ждёт DELETE и получает 404, не восстанавливая удалённую строку.</summary>
    [PostgresFact]
    public async Task ConcurrentActivationWaitsForDeletionAndReturns404()
    {
        await using var seedFactory = fixture.CreateFactory();
        using var seed = await seedFactory.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(seed, fixture);
        await seed.DeleteAsync($"/api/masters/{scenario.MasterId}/services/{scenario.ServiceId}");
        await seed.DeleteAsync($"/api/services/{scenario.ServiceId}");
        var barrier = new DeleteBarrier();
        await using var factory = fixture.CreateFactory(barrier);
        using var admin = await factory.CreateAdministratorClientAsync();
        var deletion = admin.DeleteAsync($"/api/services/{scenario.ServiceId}/permanent");
        await barrier.Ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
        var activation = admin.PatchAsync($"/api/services/{scenario.ServiceId}/activate", null);
        try
        {
            var processId = await barrier.ActivationStarted.Task.WaitAsync(TimeSpan.FromSeconds(20));
            await using var observer = new NpgsqlConnection(fixture.ConnectionString);
            await observer.OpenAsync();
            await using var waiting = new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM pg_stat_activity WHERE pid = @pid AND wait_event_type = 'Lock')", observer);
            waiting.Parameters.AddWithValue("pid", processId);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!((bool)(await waiting.ExecuteScalarAsync(deadline.Token))!))
                await Task.Delay(20, deadline.Token);
        }
        finally { barrier.Resume.TrySetResult(); }
        using var deleted = await deletion;
        using var activated = await activation;
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, activated.StatusCode);
        await using var context = fixture.CreateContext();
        Assert.False(await context.Services.AnyAsync(s => s.Id == scenario.ServiceId));
        Assert.False(await context.MasterServices.AnyAsync(s => s.ServiceId == scenario.ServiceId));
        Assert.True(await context.Masters.AnyAsync(m => m.Id == scenario.MasterId));
    }

    private static async Task AssertConflict(HttpResponseMessage response, string message)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(message, (await response.Content.ReadFromJsonAsync<ErrorResponse>())!.Message);
        }
    }

    private static NpgsqlCommand ReferenceCommand(DbConnection connection, DbTransaction? transaction, ApiScenario scenario, bool booking)
    {
        var command = new NpgsqlCommand(booking
            ? "INSERT INTO \"Bookings\" (\"MasterId\",\"ServiceId\",\"ClientName\",\"ClientPhone\",\"Date\",\"StartTime\",\"EndTime\",\"Status\",\"CreatedAtUtc\") VALUES (@master,@service,'Учебный клиент','0000000000',@date,TIME '10:00',TIME '11:00',0,TIMESTAMPTZ '2030-01-01 00:00:00+00')"
            : "INSERT INTO \"MasterServices\" (\"MasterId\",\"ServiceId\") VALUES (@master,@service)", (NpgsqlConnection)connection, (NpgsqlTransaction?)transaction);
        command.Parameters.AddWithValue("master", scenario.MasterId);
        command.Parameters.AddWithValue("service", scenario.ServiceId);
        if (booking) command.Parameters.AddWithValue("date", scenario.Date);
        return command;
    }

    private sealed class ReferenceBeforeDelete(ApiScenario scenario, bool booking) : DbCommandInterceptor
    {
        public bool Inserted { get; private set; }
        /// <summary>Вставляет ссылку после Exists внутри той же транзакции, чтобы проверить реальный отказ RESTRICT.</summary>
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (!Inserted && command.CommandText.Contains("DELETE FROM \"Services\"", StringComparison.Ordinal))
            {
                await using var insert = ReferenceCommand(command.Connection!, command.Transaction, scenario, booking);
                await insert.ExecuteNonQueryAsync(cancellationToken);
                Inserted = true;
            }
            return result;
        }
    }

    private sealed class DeleteBarrier : DbCommandInterceptor
    {
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<int> ActivationStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Сообщает PID реального UPDATE активации для проверки ожидания PostgreSQL-блокировки.</summary>
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("UPDATE \"Services\"", StringComparison.Ordinal)
                && command.Connection is NpgsqlConnection connection)
                ActivationStarted.TrySetResult(connection.ProcessID);
            return ValueTask.FromResult(result);
        }
        /// <summary>Останавливает DELETE после проверок и захвата строки, чтобы конкурентный INSERT дошёл до FK.</summary>
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("DELETE FROM \"Services\"", StringComparison.Ordinal))
            {
                Ready.TrySetResult();
                await Resume.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
            }
            return result;
        }
    }
}
