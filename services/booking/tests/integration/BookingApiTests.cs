using System.Net;
using System.Text.Json;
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
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("status").GetString().Should().Be("Healthy");
        body.RootElement.GetProperty("entries").GetProperty("BookingDbContext")
            .GetProperty("status").GetString().Should().Be("Healthy");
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
        // Bookings.UserId tiene FK a Users en SQL Server (InMemory no la comprueba)
        var alice = NewUser(tenant, "alice");
        var bob = NewUser(tenant, "bob");
        db.AddRange(building, floor, desk, alice, bob);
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

        var first = await service.CreateBookingAsync(alice.Id, tenant, request);
        var second = await service.CreateBookingAsync(bob.Id, tenant, request);

        first.Success.Should().BeTrue(string.Join("\n", logger.Errors));
        second.Success.Should().BeFalse();
        (await db.Bookings.CountAsync(b => b.TenantId == tenant)).Should().Be(1);
    }

    [Fact]
    public async Task Booking_for_unknown_user_is_rejected_by_database_constraint()
    {
        // Hallazgo de la integración: el servicio no valida que el usuario exista;
        // la FK de SQL Server lo impide y el servicio devuelve un error genérico.
        var connection = new SqlConnectionStringBuilder(factory.ConnectionString) { InitialCatalog = "BookingIT2" };
        var options = new DbContextOptionsBuilder<BookingDbContext>().UseSqlServer(connection.ConnectionString).Options;
        await using var db = new BookingDbContext(options);
        await db.Database.EnsureDeletedAsync();
        await db.Database.EnsureCreatedAsync();

        var tenant = Guid.NewGuid();
        var building = new Building { TenantId = tenant, Name = "HQ" };
        var floor = new Floor { TenantId = tenant, BuildingId = building.Id, Name = "P1", FloorNumber = 1 };
        var desk = new Desk { TenantId = tenant, FloorId = floor.Id, DeskNumber = "IT-2" };
        db.AddRange(building, floor, desk);
        await db.SaveChangesAsync();

        var logger = new CapturingLogger<Services.BookingService>();
        var service = new Services.BookingService(db, logger);

        var result = await service.CreateBookingAsync(Guid.NewGuid(), tenant, new CreateBookingRequest
        {
            DeskId = desk.Id,
            BookingDate = DateTime.UtcNow.Date.AddDays(1),
            StartTime = TimeSpan.FromHours(9),
            EndTime = TimeSpan.FromHours(10),
        });

        result.Success.Should().BeFalse();
        logger.Errors.Should().ContainSingle().Which.Should().Contain("FK_Bookings_Users_UserId");
    }

    private static User NewUser(Guid tenant, string name) => new()
    {
        TenantId = tenant,
        EmployeeId = $"EMP-{name}",
        FirstName = name,
        LastName = "Test",
        Email = $"{name}@example.com",
        KeycloakUserId = Guid.NewGuid().ToString(),
    };
}
