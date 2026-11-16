using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Slotly.Infrastructure.Persistence;
using Slotly.Api.Dtos;
using Slotly.Domain.Entities;
using Slotly.IntegrationTests.Infrastructure;

namespace Slotly.IntegrationTests;

/// <summary>HTTP, сериализация, DI и EF Core работают вместе с временной настоящей PostgreSQL.</summary>
[Collection("PostgreSQL")]
[Trait("Category", "PostgreSQL")]
public sealed class BookingHttpTests(PostgresFixture fixture)
{
    [PostgresFact]
    public async Task DbContext_UsesOnlyContainerConnectionNotLocalUserSecrets()
    {
        await using var factory = fixture.CreateFactory();
        using var client = await factory.CreateAdministratorClientAsync();
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SlotlyDbContext>();
        Assert.True(string.Equals(fixture.ConnectionString, context.Database.GetConnectionString(), StringComparison.Ordinal),
            "Соединение API должно точно совпадать со строкой созданного контейнера; значения не выводятся.");
        Assert.Equal("slotly_integration", context.Database.GetDbConnection().Database);
        Assert.True(await context.Database.CanConnectAsync());
    }

    [PostgresFact]
    public async Task MasterAndServiceManagement_DeactivationAndUnlinkingKeepBookingHistory()
    {
        await using var factory = fixture.CreateFactory();
        using var client = await factory.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(client, fixture);
        using var created = await client.PostAsJsonAsync("/api/bookings", scenario.Request());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var booking = (await created.Content.ReadFromJsonAsync<BookingResponse>())!;
        Assert.Equal(scenario.MasterId, (await client.GetFromJsonAsync<MasterResponse>($"/api/masters/{scenario.MasterId}"))!.Id);
        Assert.Equal(scenario.ServiceId, (await client.GetFromJsonAsync<ServiceResponse>($"/api/services/{scenario.ServiceId}"))!.Id);
        Assert.Contains((await client.GetFromJsonAsync<List<MasterResponse>>("/api/masters"))!, master => master.Id == scenario.MasterId);
        Assert.Contains((await client.GetFromJsonAsync<List<ServiceResponse>>("/api/services"))!, service => service.Id == scenario.ServiceId);
        Assert.Single((await client.GetFromJsonAsync<List<ServiceResponse>>($"/api/masters/{scenario.MasterId}/services"))!);
        using var duplicate = await client.PostAsync($"/api/masters/{scenario.MasterId}/services/{scenario.ServiceId}", null);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        using var updateMaster = await client.PutAsJsonAsync($"/api/masters/{scenario.MasterId}", new { firstName = "Изменённый", lastName = "Тестовый" });
        Assert.Equal(HttpStatusCode.OK, updateMaster.StatusCode);
        Assert.Equal("Изменённый", (await updateMaster.Content.ReadFromJsonAsync<MasterResponse>())!.FirstName);
        using var updateService = await client.PutAsJsonAsync($"/api/services/{scenario.ServiceId}", new { name = "Изменённая тестовая услуга", durationMinutes = 90, price = 150m });
        Assert.Equal(HttpStatusCode.OK, updateService.StatusCode);
        using var unlink = await client.DeleteAsync($"/api/masters/{scenario.MasterId}/services/{scenario.ServiceId}");
        Assert.Equal(HttpStatusCode.NoContent, unlink.StatusCode);
        using var unlinkAgain = await client.DeleteAsync($"/api/masters/{scenario.MasterId}/services/{scenario.ServiceId}");
        Assert.Equal(HttpStatusCode.NotFound, unlinkAgain.StatusCode);
        using var unlinkedAvailability = await client.GetAsync(scenario.AvailabilityUrl);
        Assert.Equal(HttpStatusCode.Conflict, unlinkedAvailability.StatusCode);
        using var deactivateMaster = await client.DeleteAsync($"/api/masters/{scenario.MasterId}");
        using var deactivateService = await client.DeleteAsync($"/api/services/{scenario.ServiceId}");
        Assert.Equal(HttpStatusCode.NoContent, deactivateMaster.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, deactivateService.StatusCode);
        Assert.False((await client.GetFromJsonAsync<MasterResponse>($"/api/masters/{scenario.MasterId}"))!.IsActive);
        Assert.False((await client.GetFromJsonAsync<ServiceResponse>($"/api/services/{scenario.ServiceId}"))!.IsActive);
        // История связана с мастером/услугой через Restrict, а не с изменяемой связью MasterService.
        Assert.Equal(booking, await client.GetFromJsonAsync<BookingResponse>($"/api/bookings/{booking.Id}"));
    }

    [PostgresFact]
    public async Task CreateReadListCancelAndRebook_PreserveContractAndPrivacy()
    {
        await using var factory = fixture.CreateFactory();
        using var client = await factory.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(client, fixture);
        using var created = await client.PostAsJsonAsync("/api/bookings", scenario.Request());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var booking = (await created.Content.ReadFromJsonAsync<BookingResponse>())!;
        Assert.Equal(new TimeOnly(11, 0), booking.EndTime);
        Assert.Equal(BookingStatus.Confirmed, booking.Status);
        Assert.Equal(TimeSpan.Zero, booking.CreatedAtUtc.Offset);
        Assert.EndsWith($"/api/bookings/{booking.Id}", created.Headers.Location!.ToString());
        var fetched = await client.GetFromJsonAsync<BookingResponse>(created.Headers.Location);
        Assert.Equal(booking, fetched);
        var page = await client.GetFromJsonAsync<BookingPageResponse>($"/api/bookings?masterId={scenario.MasterId}&date={scenario.Date:yyyy-MM-dd}&status=Confirmed&page=1&pageSize=1");
        Assert.Equal(1, page!.TotalCount);
        Assert.Equal(booking.Id, Assert.Single(page.Items).Id);
        using var listResponse = await client.GetAsync($"/api/bookings?masterId={scenario.MasterId}");
        var listJson = await listResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("clientName", listJson);
        Assert.DoesNotContain("clientPhone", listJson);
        var occupied = await client.GetFromJsonAsync<AvailabilityResponse>(scenario.AvailabilityUrl);
        Assert.DoesNotContain(occupied!.Slots, slot => slot.StartTime == new TimeOnly(10, 0));
        foreach (var _ in Enumerable.Range(0, 2))
        {
            using var cancelled = await client.PatchAsync($"/api/bookings/{booking.Id}/cancel", null);
            Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
            Assert.Equal(BookingStatus.Cancelled, (await cancelled.Content.ReadFromJsonAsync<BookingResponse>())!.Status);
        }
        var free = await client.GetFromJsonAsync<AvailabilityResponse>(scenario.AvailabilityUrl);
        Assert.Contains(free!.Slots, slot => slot.StartTime == new TimeOnly(10, 0));
        using var recreated = await client.PostAsJsonAsync("/api/bookings", scenario.Request());
        Assert.Equal(HttpStatusCode.Created, recreated.StatusCode);
        var history = await client.GetFromJsonAsync<BookingPageResponse>($"/api/bookings?masterId={scenario.MasterId}&pageSize=1&page=2");
        Assert.Equal(2, history!.TotalCount);
        Assert.Single(history.Items);
    }

    [PostgresFact]
    public async Task CompletedBooking_RemainsOccupiedAndCannotBeCancelled()
    {
        await using var factory = fixture.CreateFactory();
        using var client = await factory.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(client, fixture);
        using var created = await client.PostAsJsonAsync("/api/bookings", scenario.Request());
        var booking = (await created.Content.ReadFromJsonAsync<BookingResponse>())!;
        foreach (var _ in Enumerable.Range(0, 2))
        {
            using var complete = await client.PatchAsync($"/api/bookings/{booking.Id}/complete", null);
            Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
        }
        using var cancel = await client.PatchAsync($"/api/bookings/{booking.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.Conflict, cancel.StatusCode);
        using var conflict = await client.PostAsJsonAsync("/api/bookings", scenario.Request());
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var availability = await client.GetFromJsonAsync<AvailabilityResponse>(scenario.AvailabilityUrl);
        Assert.DoesNotContain(availability!.Slots, slot => slot.StartTime == new TimeOnly(10, 0));
    }

    [PostgresFact]
    public async Task ExceptionsAndBreaks_ChangeActualAvailability()
    {
        await using var factory = fixture.CreateFactory();
        using var client = await factory.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(client, fixture);
        var masterUrl = $"/api/masters/{scenario.MasterId}/schedule-exceptions/{scenario.Date:yyyy-MM-dd}";
        using var shift = await client.PutAsJsonAsync(masterUrl, new
        {
            isWorkingDay = true, startTime = "10:00", endTime = "20:00", endDayOffset = 0,
            breakStartTime = "13:00", breakEndTime = "14:00"
        });
        Assert.Equal(HttpStatusCode.NoContent, shift.StatusCode);
        var availability = await client.GetFromJsonAsync<AvailabilityResponse>(scenario.AvailabilityUrl);
        Assert.DoesNotContain(availability!.Slots, slot => slot.StartTime == new TimeOnly(12, 30));
        using var blocked = await client.PostAsJsonAsync("/api/bookings", scenario.Request("12:30"));
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        using var dayOff = await client.PutAsJsonAsync(masterUrl, new { isWorkingDay = false });
        Assert.Equal(HttpStatusCode.NoContent, dayOff.StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<AvailabilityResponse>(scenario.AvailabilityUrl))!.Slots);
        using var restored = await client.DeleteAsync(masterUrl);
        Assert.Equal(HttpStatusCode.NoContent, restored.StatusCode);
        Assert.NotEmpty((await client.GetFromJsonAsync<AvailabilityResponse>(scenario.AvailabilityUrl))!.Slots);
        using var salonOff = await client.PutAsJsonAsync($"/api/salon/schedule-exceptions/{scenario.Date:yyyy-MM-dd}", new { isWorkingDay = false });
        Assert.Equal(HttpStatusCode.NoContent, salonOff.StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<AvailabilityResponse>(scenario.AvailabilityUrl))!.Slots);
    }

    [PostgresFact]
    public async Task PreviousNightShiftAndBreak_AreRespectedByBooking()
    {
        await using var factory = fixture.CreateFactory();
        using var client = await factory.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(client, fixture);
        using var salon = await client.PutAsJsonAsync($"/api/salon/schedule-exceptions/{scenario.Date:yyyy-MM-dd}",
            new { isWorkingDay = true, startTime = "00:00", endTime = "06:00" });
        Assert.Equal(HttpStatusCode.NoContent, salon.StatusCode);
        using var currentOff = await client.PutAsJsonAsync($"/api/masters/{scenario.MasterId}/schedule-exceptions/{scenario.Date:yyyy-MM-dd}", new { isWorkingDay = false });
        Assert.Equal(HttpStatusCode.NoContent, currentOff.StatusCode);
        using var previous = await client.PutAsJsonAsync($"/api/masters/{scenario.MasterId}/schedule-exceptions/{scenario.Date.AddDays(-1):yyyy-MM-dd}",
            new { isWorkingDay = true, startTime = "20:00", endTime = "04:00", endDayOffset = 1, breakStartTime = "01:00", breakEndTime = "02:00" });
        Assert.Equal(HttpStatusCode.NoContent, previous.StatusCode);
        var availability = await client.GetFromJsonAsync<AvailabilityResponse>(scenario.AvailabilityUrl);
        Assert.DoesNotContain(availability!.Slots, slot => slot.StartTime == new TimeOnly(0, 30));
        using var created = await client.PostAsJsonAsync("/api/bookings", scenario.Request("02:00"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(new TimeOnly(3, 0), (await created.Content.ReadFromJsonAsync<BookingResponse>())!.EndTime);
    }

    [PostgresFact]
    public async Task ValidationMissingEntitiesAndInactiveService_Return400404409()
    {
        await using var factory = fixture.CreateFactory();
        using var client = await factory.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(client, fixture);
        using var missing = await client.GetAsync("/api/bookings/2147483647");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using var missingMaster = await client.PostAsJsonAsync("/api/bookings", (scenario with { MasterId = int.MaxValue }).Request());
        Assert.Equal(HttpStatusCode.NotFound, missingMaster.StatusCode);
        using var invalid = await client.PostAsJsonAsync("/api/bookings", scenario.Request("10:15"));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var deactivated = await client.DeleteAsync($"/api/services/{scenario.ServiceId}");
        Assert.Equal(HttpStatusCode.NoContent, deactivated.StatusCode);
        using var conflict = await client.PostAsJsonAsync("/api/bookings", scenario.Request());
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var error = JsonDocument.Parse(await conflict.Content.ReadAsStringAsync());
        Assert.True(error.RootElement.TryGetProperty("message", out _));
        Assert.False(error.RootElement.TryGetProperty("detail", out _));
    }

    [PostgresFact]
    public async Task ServiceDurationChange_DoesNotAlterBookingHistory()
    {
        await using var factory = fixture.CreateFactory();
        using var client = await factory.CreateAdministratorClientAsync();
        var scenario = await ApiScenario.CreateAsync(client, fixture);
        using var created = await client.PostAsJsonAsync("/api/bookings", scenario.Request());
        var booking = (await created.Content.ReadFromJsonAsync<BookingResponse>())!;
        using var update = await client.PutAsJsonAsync($"/api/services/{scenario.ServiceId}", new { name = "Изменённая тестовая услуга", durationMinutes = 90, price = 100m });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.Equal(new TimeOnly(11, 0), (await client.GetFromJsonAsync<BookingResponse>($"/api/bookings/{booking.Id}"))!.EndTime);
    }
}
