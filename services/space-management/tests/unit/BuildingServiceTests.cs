using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using WorkSpaceManager.Shared.DTOs;
using WorkSpaceManager.Shared.Models;
using WorkSpaceManager.SpaceManagementService.Data;
using WorkSpaceManager.SpaceManagementService.Services;

namespace WorkSpaceManager.SpaceManagementService.UnitTests;

public sealed class BuildingServiceTests : IDisposable
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private readonly SpaceDbContext _db;
    private readonly BuildingService _sut;

    public BuildingServiceTests()
    {
        var options = new DbContextOptionsBuilder<SpaceDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _db = new SpaceDbContext(options);
        _sut = new BuildingService(_db, NullLogger<BuildingService>.Instance);
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Creates_building_for_tenant()
    {
        var result = await _sut.CreateBuildingAsync(Tenant, new CreateBuildingRequest { Name = "HQ", TotalFloors = 3 });

        result.Success.Should().BeTrue(result.Message);
        result.Data!.Name.Should().Be("HQ");
        (await _db.Buildings.SingleAsync()).TenantId.Should().Be(Tenant);
    }

    [Fact]
    public async Task Get_building_from_another_tenant_is_not_found()
    {
        var created = await _sut.CreateBuildingAsync(Tenant, new CreateBuildingRequest { Name = "HQ" });

        var result = await _sut.GetBuildingByIdAsync(created.Data!.Id, Guid.NewGuid());

        result.Success.Should().BeFalse();
        result.Message.Should().Be("Building not found");
    }

    [Fact]
    public async Task Cannot_delete_building_with_floors()
    {
        var building = new Building { TenantId = Tenant, Name = "HQ" };
        _db.Buildings.Add(building);
        _db.Floors.Add(new Floor { TenantId = Tenant, BuildingId = building.Id, Name = "P1" });
        await _db.SaveChangesAsync();

        var result = await _sut.DeleteBuildingAsync(building.Id, Tenant);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("existing floors");
    }

    [Fact]
    public async Task Deleting_empty_building_is_soft_delete()
    {
        var created = await _sut.CreateBuildingAsync(Tenant, new CreateBuildingRequest { Name = "Anexo" });

        var result = await _sut.DeleteBuildingAsync(created.Data!.Id, Tenant);

        result.Success.Should().BeTrue(result.Message);
        (await _db.Buildings.IgnoreQueryFilters().SingleAsync()).IsDeleted.Should().BeTrue();
    }
}
