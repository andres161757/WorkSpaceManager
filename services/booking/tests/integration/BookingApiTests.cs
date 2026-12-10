using System.Net;
using FluentAssertions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using WorkSpaceManager.BookingService.Data;
using WorkSpaceManager.Shared.DTOs;
using WorkSpaceManager.Shared.Models;

namespace WorkSpaceManager.BookingService.IntegrationTests;

[Collection(nameof(BookingApiCollection))]
public sealed class BookingApiTests(BookingApiFactory factory)
{
    [Fact]
    public async Task Health_endpoint_reports_healthy_with_real_database()
    {
        var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("Healthy");
    }

    [Fact]
    public async Task Bookings_api_requires_authentication()
    {
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/bookings/my-bookings");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Booking_service_persists_and_detects_conflicts_in_sql_server()
    {
        // BD dedicada: Program.cs ejecuta Migrate() al arrancar sobre la BD por defecto,
        // así que el esquema de este test se crea en una base de datos aparte.
        var connection = new SqlConnectionStringBuilder(factory.ConnectionString) { InitialCatalog = "BookingIT" };
        var options = new DbContextOptionsBuilder<BookingDbContext>()
            .UseSqlServer(connection.ConnectionString)
            .Options;
        await using var db = new BookingDbContext(options);
        await db.Database.EnsureDeletedAsync();
        await db.Database.EnsureCreatedAsync();

        var tenant = Guid.NewGuid();
        var building = new Building { TenantId = tenant, Name = "HQ" };
        var floor = new Floor { TenantId = tenant, BuildingId = building.Id, Name = "P1", FloorNumber = 1 };
        var desk = new Desk { TenantId = tenant, FloorId = floor.Id, DeskNumber = "IT-1" };
        db.AddRange(building, floor, desk);
        await db.SaveChangesAsync();

        var logger = new CapturingLogger<Services.BookingService>();
        var service = new Services.BookingService(db, logger);
        var request = new CreateBookingRequest
        {
            DeskId = desk.Id,
            BookingDate = DateTime.UtcNow.Date.AddDays(1),
            StartTime = TimeSpan.FromHours(9),
            EndTime = TimeSpan.FromHours(12),
        };

        var first = await service.CreateBookingAsync(Guid.NewGuid(), tenant, request);
        var second = await service.CreateBookingAsync(Guid.NewGuid(), tenant, request);

        first.Success.Should().BeTrue(string.Join("\n", logger.Errors));
        second.Success.Should().BeFalse();
        (await db.Bookings.CountAsync(b => b.TenantId == tenant)).Should().Be(1);
    }
}
