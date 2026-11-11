using System.Net;
using System.Net.Http.Json;
using Slotly.Api.Dtos;

namespace Slotly.IntegrationTests.Infrastructure;

/// <summary>Создаёт независимые синтетические данные только через HTTP API.</summary>
public sealed record ApiScenario(int MasterId, int ServiceId, DateOnly Date)
{
    /// <summary>У каждого сценария новый мастер, услуга и дата; схема и справочники пользователя не нужны.</summary>
    public static async Task<ApiScenario> CreateAsync(HttpClient client, PostgresFixture fixture, int duration = 60)
    {
        using var masterResponse = await client.PostAsJsonAsync("/api/masters", new { firstName = "Тестовый", lastName = "Мастер" });
        Assert.Equal(HttpStatusCode.Created, masterResponse.StatusCode);
        Assert.NotNull(masterResponse.Headers.Location);
        var master = (await masterResponse.Content.ReadFromJsonAsync<MasterResponse>())!;
        using var serviceResponse = await client.PostAsJsonAsync("/api/services", new { name = "Тестовая услуга", durationMinutes = duration, price = 100m });
        Assert.Equal(HttpStatusCode.Created, serviceResponse.StatusCode);
        Assert.NotNull(serviceResponse.Headers.Location);
        var service = (await serviceResponse.Content.ReadFromJsonAsync<ServiceResponse>())!;
        using var assign = await client.PostAsync($"/api/masters/{master.Id}/services/{service.Id}", null);
        Assert.Equal(HttpStatusCode.NoContent, assign.StatusCode);
        var date = fixture.NextDate();
        using var schedule = await client.PutAsJsonAsync($"/api/masters/{master.Id}/schedule/{(int)date.DayOfWeek}",
            new { isWorkingDay = true, startTime = "10:00", endTime = "20:00", endDayOffset = 0 });
        Assert.Equal(HttpStatusCode.NoContent, schedule.StatusCode);
        using var salon = await client.PutAsJsonAsync($"/api/salon/schedule-exceptions/{date:yyyy-MM-dd}",
            new { isWorkingDay = true, startTime = "10:00", endTime = "20:00" });
        Assert.Equal(HttpStatusCode.NoContent, salon.StatusCode);
        return new(master.Id, service.Id, date);
    }

    /// <summary>Телефон заведомо синтетический, без реальных данных клиентов.</summary>
    public object Request(string start = "10:00") => new
    {
        masterId = MasterId, serviceId = ServiceId, clientName = "Тестовый клиент", clientPhone = "0000000000",
        date = Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), startTime = start
    };
    public string AvailabilityUrl => $"/api/availability?masterId={MasterId}&serviceId={ServiceId}&date={Date:yyyy-MM-dd}";
}
