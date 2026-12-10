using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using WorkSpaceManager.BookingService.Data;
using WorkSpaceManager.Shared.DTOs;
using WorkSpaceManager.Shared.Models;
using Sut = WorkSpaceManager.BookingService.Services.BookingService;

namespace WorkSpaceManager.BookingService.UnitTests;

/// <summary>
/// Pruebas unitarias aisladas: base de datos EF Core InMemory, sin red ni contenedores.
/// </summary>
public sealed class CreateBookingTests : IDisposable
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateTime Day = new(2026, 12, 14);

    private readonly BookingDbContext _db;
    private readonly Sut _sut;
    private readonly Desk _desk;
    private readonly Desk _blockedDesk;

    public CreateBookingTests()
    {
        var options = new DbContextOptionsBuilder<BookingDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _db = new BookingDbContext(options);

        var building = new Building { TenantId = Tenant, Name = "HQ" };
        var floor = new Floor { TenantId = Tenant, BuildingId = building.Id, Name = "Planta 1", FloorNumber = 1 };
        _desk = new Desk { TenantId = Tenant, FloorId = floor.Id, DeskNumber = "D-101" };
        _blockedDesk = new Desk { TenantId = Tenant, FloorId = floor.Id, DeskNumber = "D-102", IsAvailable = false };
        _db.AddRange(building, floor, _desk, _blockedDesk);
        _db.SaveChanges();

        _sut = new Sut(_db, NullLogger<Sut>.Instance);
    }

    public void Dispose() => _db.Dispose();

    private CreateBookingRequest Request(Guid? deskId, int fromHour, int toHour) => new()
    {
        DeskId = deskId,
        BookingDate = Day,
        StartTime = TimeSpan.FromHours(fromHour),
        EndTime = TimeSpan.FromHours(toHour),
        Purpose = "Trabajo"
    };

    [Fact]
    public async Task Creates_confirmed_booking_for_available_desk()
    {
        var result = await _sut.CreateBookingAsync(User, Tenant, Request(_desk.Id, 9, 11));

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Status.Should().Be(BookingStatus.Confirmed);
        result.Data.DeskNumber.Should().Be("D-101");
        (await _db.Bookings.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Rejects_request_without_desk_or_meeting_room()
    {
        var result = await _sut.CreateBookingAsync(User, Tenant, Request(null, 9, 11));

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("DeskId or MeetingRoomId");
    }

    [Fact]
    public async Task Rejects_request_with_both_desk_and_meeting_room()
    {
        var request = Request(_desk.Id, 9, 11);
        request.MeetingRoomId = Guid.NewGuid();

        var result = await _sut.CreateBookingAsync(User, Tenant, request);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("both");
    }

    [Theory]
    [InlineData(11, 9)]
    [InlineData(10, 10)]
    public async Task Rejects_end_time_not_after_start_time(int from, int to)
    {
        var result = await _sut.CreateBookingAsync(User, Tenant, Request(_desk.Id, from, to));

        result.Success.Should().BeFalse();
        result.Message.Should().Be("End time must be after start time");
    }

    [Fact]
    public async Task Rejects_unknown_desk()
    {
        var result = await _sut.CreateBookingAsync(User, Tenant, Request(Guid.NewGuid(), 9, 11));

        result.Success.Should().BeFalse();
        result.Message.Should().Be("Desk not found");
    }

    [Fact]
    public async Task Rejects_desk_from_another_tenant()
    {
        var result = await _sut.CreateBookingAsync(User, Guid.NewGuid(), Request(_desk.Id, 9, 11));

        result.Success.Should().BeFalse();
        result.Message.Should().Be("Desk not found");
    }

    [Fact]
    public async Task Rejects_unavailable_desk()
    {
        var result = await _sut.CreateBookingAsync(User, Tenant, Request(_blockedDesk.Id, 9, 11));

        result.Success.Should().BeFalse();
        result.Message.Should().Be("Desk is not available");
    }

    [Fact]
    public async Task Rejects_overlapping_booking_on_same_desk()
    {
        (await _sut.CreateBookingAsync(User, Tenant, Request(_desk.Id, 9, 11))).Success.Should().BeTrue();

        var result = await _sut.CreateBookingAsync(Guid.NewGuid(), Tenant, Request(_desk.Id, 10, 12));

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("already booked");
    }

    [Fact]
    public async Task Allows_back_to_back_booking_on_same_desk()
    {
        (await _sut.CreateBookingAsync(User, Tenant, Request(_desk.Id, 9, 11))).Success.Should().BeTrue();

        var result = await _sut.CreateBookingAsync(Guid.NewGuid(), Tenant, Request(_desk.Id, 11, 13));

        result.Success.Should().BeTrue(result.Message);
    }

    [Fact]
    public async Task Cancelled_booking_frees_the_slot()
    {
        var first = await _sut.CreateBookingAsync(User, Tenant, Request(_desk.Id, 9, 11));
        var booking = await _db.Bookings.SingleAsync(b => b.Id == first.Data!.Id);
        booking.Status = BookingStatus.Cancelled;
        await _db.SaveChangesAsync();

        var result = await _sut.CreateBookingAsync(Guid.NewGuid(), Tenant, Request(_desk.Id, 9, 11));

        result.Success.Should().BeTrue(result.Message);
    }
}
