using EFCore.NamingConventions;
using HospitalitySaaS.Application.Hotel;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class HotelPmsPostgresFactAttribute : FactAttribute
{
    public HotelPmsPostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HOTEL_PMS_TEST_CONNECTION_STRING")))
            Skip = "Set HOTEL_PMS_TEST_CONNECTION_STRING to a disposable migrated PostgreSQL database.";
    }
}

public sealed class HotelPmsWorkflowTests
{
    [HotelPmsPostgresFact]
    public async Task ReservationLifecycleIsIdempotentAndCreatesHousekeepingOnCheckout()
    {
        var connectionString = Environment.GetEnvironmentVariable("HOTEL_PMS_TEST_CONNECTION_STRING")!;
        var tenantId = Guid.NewGuid();
        var venueId = Guid.NewGuid();
        var subdomain = $"hotel-{Guid.NewGuid():N}";
        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();
            await using (var tenantCommand = new NpgsqlCommand(
                """
                INSERT INTO tenants (id, name, subdomain, currency_code)
                VALUES (@tenantId, 'Hotel PMS workflow test', @subdomain, 'USD');
                """,
                connection))
            {
                tenantCommand.Parameters.AddWithValue("tenantId", tenantId);
                tenantCommand.Parameters.AddWithValue("subdomain", subdomain);
                await tenantCommand.ExecuteNonQueryAsync();
            }
            await using (var venueCommand = new NpgsqlCommand(
                """
                INSERT INTO venues (id, tenant_id, name, venue_type)
                VALUES (@venueId, @tenantId, 'PMS test venue', 'Restaurant');
                """,
                connection))
            {
                venueCommand.Parameters.AddWithValue("tenantId", tenantId);
                venueCommand.Parameters.AddWithValue("venueId", venueId);
                await venueCommand.ExecuteNonQueryAsync();
            }
        }

        var tenantContext = new TenantContext();
        tenantContext.Set(tenantId, subdomain);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention()
            .Options;

        Guid roomTypeId;
        Guid roomId;
        Guid guestId;
        Guid reservationId;
        var checkIn = DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(10));
        var checkOut = checkIn.AddDays(2);
        await using (var db = new AppDbContext(options, tenantContext))
        {
            var service = new HotelPmsService(db, tenantContext);
            var roomType = await service.CreateRoomTypeAsync(
                new CreateRoomTypeRequest(Guid.NewGuid(), venueId, "Standard", 180m, 2),
                CancellationToken.None);
            Assert.True(roomType.Success, roomType.Error);
            roomTypeId = roomType.EntityId!.Value;

            var guest = await service.CreateGuestAsync(
                new CreateHotelGuestRequest(
                    Guid.NewGuid(), "Ada", "Guest", "ada@example.test", "+233200000000",
                    "Passport", "1234", "Ghana"),
                CancellationToken.None);
            Assert.True(guest.Success, guest.Error);
            guestId = guest.EntityId!.Value;

            var room = await service.CreateRoomAsync(
                new CreateHotelRoomRequest(Guid.NewGuid(), venueId, roomTypeId, "101", "1", "VacantClean"),
                CancellationToken.None);
            Assert.True(room.Success, room.Error);
            roomId = room.EntityId!.Value;

            var available = await service.GetAvailabilityAsync(
                venueId, roomTypeId, checkIn, checkOut, 2, 0, CancellationToken.None);
            Assert.Single(available);
            Assert.Equal(roomId, available[0].RoomId);

            var request = new CreateHotelReservationRequest(
                Guid.NewGuid(), venueId, guestId, roomId, checkIn, checkOut, 2, 0);
            var reservation = await service.CreateReservationAsync(request, CancellationToken.None);
            Assert.True(reservation.Success, reservation.Error);
            reservationId = reservation.EntityId!.Value;

            var replay = await service.CreateReservationAsync(request, CancellationToken.None);
            Assert.True(replay.Success, replay.Error);
            Assert.True(replay.AlreadyApplied);
            Assert.Equal(reservationId, replay.EntityId);

            Assert.Empty(await service.GetAvailabilityAsync(
                venueId, roomTypeId, checkIn, checkOut, 1, 0, CancellationToken.None));

            var checkedIn = await service.CheckInAsync(reservationId, CancellationToken.None);
            Assert.True(checkedIn.Success, checkedIn.Error);
            Assert.True((await service.CheckInAsync(reservationId, CancellationToken.None)).AlreadyApplied);

            var checkedOut = await service.CheckOutAsync(reservationId, CancellationToken.None);
            Assert.True(checkedOut.Success, checkedOut.Error);
            Assert.True((await service.CheckOutAsync(reservationId, CancellationToken.None)).AlreadyApplied);

            var task = await db.HousekeepingTasks.AsNoTracking()
                .SingleAsync(item => item.SourceReservationId == reservationId);
            Assert.Equal("Pending", task.Status);
            Assert.Equal("VacantDirty", await db.HotelRooms
                .Where(item => item.Id == roomId)
                .Select(item => item.Status)
                .SingleAsync());

            Assert.True((await service.ChangeHousekeepingStatusAsync(
                task.Id, "InProgress", CancellationToken.None)).Success);
            Assert.True((await service.ChangeHousekeepingStatusAsync(
                task.Id, "Clean", CancellationToken.None)).Success);
            Assert.True((await service.ChangeHousekeepingStatusAsync(
                task.Id, "Inspected", CancellationToken.None)).Success);
            Assert.Equal("VacantClean", await db.HotelRooms
                .Where(item => item.Id == roomId)
                .Select(item => item.Status)
                .SingleAsync());

            var folio = await db.GuestFolios.AsNoTracking()
                .SingleAsync(item => item.ReservationId == reservationId);
            Assert.Equal("Open", folio.Status);
            Assert.Equal(0m, folio.Balance);
        }

        var firstTenantContext = new TenantContext();
        firstTenantContext.Set(tenantId, subdomain);
        var secondTenantContext = new TenantContext();
        secondTenantContext.Set(tenantId, subdomain);
        await using var firstDb = new AppDbContext(options, firstTenantContext);
        await using var secondDb = new AppDbContext(options, secondTenantContext);
        var firstService = new HotelPmsService(firstDb, firstTenantContext);
        var secondService = new HotelPmsService(secondDb, secondTenantContext);
        var competingStart = checkOut.AddDays(2);
        var firstRequest = new CreateHotelReservationRequest(
            Guid.NewGuid(), venueId, guestId, roomId, competingStart, competingStart.AddDays(2), 1, 0);
        var secondRequest = firstRequest with { IdempotencyKey = Guid.NewGuid() };
        var competingResults = await Task.WhenAll(
            firstService.CreateReservationAsync(firstRequest, CancellationToken.None),
            secondService.CreateReservationAsync(secondRequest, CancellationToken.None));
        Assert.Single(competingResults, result => result.Success);
        Assert.Single(competingResults, result => !result.Success);
    }
}
