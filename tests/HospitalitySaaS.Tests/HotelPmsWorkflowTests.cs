using EFCore.NamingConventions;
using HospitalitySaaS.Application.Hotel;
using HospitalitySaaS.Domain.Entities;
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
                INSERT INTO venues (id, tenant_id, name, venue_type, timezone)
                VALUES (@venueId, @tenantId, 'PMS test venue', 'Restaurant', 'UTC');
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
                new CreateRoomTypeRequest(Guid.NewGuid(), venueId, "Standard", 180m, 2, ["Wi-Fi", "Air conditioning"]),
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
                new CreateHotelRoomRequest(Guid.NewGuid(), venueId, roomTypeId, "101", "1", "VacantClean", ["Balcony"]),
                CancellationToken.None);
            Assert.True(room.Success, room.Error);
            roomId = room.EntityId!.Value;
            Assert.Contains("Wi-Fi", (await db.RoomTypes.AsNoTracking().SingleAsync(item => item.Id == roomTypeId)).AmenitiesJson);
            Assert.Contains("Balcony", (await db.HotelRooms.AsNoTracking().SingleAsync(item => item.Id == roomId)).FeaturesJson);

            var propertySetup = new HotelPropertySetupService(db, tenantContext);
            var ratePlan = await propertySetup.CreateRatePlanAsync(
                new CreateHotelRatePlanRequest(
                    venueId, "FLEX", "Flexible",
                    checkIn.AddDays(-30), null,
                    """{"version":1,"freeCancellationDaysBeforeCheckIn":1,"cancellationFee":{"type":"FirstNight"},"noShowFee":{"type":"FullStay"}}""",
                    """{"version":1,"calculationType":"Fixed","amount":100,"collectionTiming":"DaysBeforeCheckIn","dueDaysBeforeCheckIn":3}"""),
                CancellationToken.None);
            Assert.True(ratePlan.Success, ratePlan.Error);
            var seasonalRate = await propertySetup.CreateSeasonalRateAsync(
                new CreateHotelSeasonalRateRequest(
                    ratePlan.EntityId!.Value, roomTypeId, checkIn, checkOut.AddDays(-1), 220m, 2),
                CancellationToken.None);
            Assert.True(seasonalRate.Success, seasonalRate.Error);

            var available = await service.GetAvailabilityAsync(
                venueId, roomTypeId, checkIn, checkOut, 2, 0, CancellationToken.None, ratePlan.EntityId);
            Assert.Single(available);
            Assert.Equal(roomId, available[0].RoomId);
            Assert.Equal(220m, available[0].NightlyRate);
            Assert.Equal(440m, available[0].StayTotal);

            var request = new CreateHotelReservationRequest(
                Guid.NewGuid(), venueId, guestId, roomId, checkIn, checkOut, 2, 0, ratePlan.EntityId);
            var reservation = await service.CreateReservationAsync(request, CancellationToken.None);
            Assert.True(reservation.Success, reservation.Error);
            reservationId = reservation.EntityId!.Value;
            var reservationSnapshot = await db.HotelReservations.AsNoTracking()
                .Where(item => item.Id == reservationId)
                .Select(item => new { item.RoomRate, item.RatePlanId, item.RateSnapshotJson })
                .SingleAsync();
            Assert.Equal(220m, reservationSnapshot.RoomRate);
            Assert.Equal(ratePlan.EntityId, reservationSnapshot.RatePlanId);
            Assert.Contains("440", reservationSnapshot.RateSnapshotJson);
            var reservationPolicy = await db.HotelReservations.AsNoTracking()
                .Where(item => item.Id == reservationId)
                .Select(item => new { item.DepositRequiredAmount, item.DepositDueDate, item.DepositPolicySnapshotJson })
                .SingleAsync();
            Assert.Equal(100m, reservationPolicy.DepositRequiredAmount);
            Assert.Equal(checkIn.AddDays(-3), reservationPolicy.DepositDueDate);
            Assert.Contains("DaysBeforeCheckIn", reservationPolicy.DepositPolicySnapshotJson);

            var spareRoom = await service.CreateRoomAsync(
                new CreateHotelRoomRequest(Guid.NewGuid(), venueId, roomTypeId, "102", "1", "VacantClean"),
                CancellationToken.None);
            Assert.True(spareRoom.Success, spareRoom.Error);
            var duplicateGuest = await service.CreateGuestAsync(
                new CreateHotelGuestRequest(
                    Guid.NewGuid(), "Ada", "Duplicate", "ada.duplicate@example.test", null,
                    null, null, null),
                CancellationToken.None);
            Assert.True(duplicateGuest.Success, duplicateGuest.Error);
            var guestProfileService = new HotelGuestProfileService(db, tenantContext);
            var corporate = await guestProfileService.CreateCorporateAccountAsync(
                new CreateHotelCorporateAccountRequest("CORP", "Corporate Account", "billing@example.test"),
                CancellationToken.None);
            Assert.True(corporate.Success, corporate.Error);
            var profileUpdated = await guestProfileService.UpdateGuestProfileAsync(
                duplicateGuest.EntityId!.Value,
                new UpdateHotelGuestProfileRequest("""{"room":{"floor":"high"}}""", corporate.EntityId),
                CancellationToken.None);
            Assert.True(profileUpdated.Success, profileUpdated.Error);
            var groupService = new HotelReservationGroupService(db, tenantContext);
            var groupRequest = new CreateHotelReservationGroupRequest(
                Guid.NewGuid(), venueId, guestId, "CONF-1", "Conference group");
            var group = await groupService.CreateAsync(groupRequest, CancellationToken.None);
            Assert.True(group.Success, group.Error);
            Assert.True((await groupService.CreateAsync(groupRequest, CancellationToken.None)).AlreadyApplied);
            var duplicateReservation = await service.CreateReservationAsync(
                new CreateHotelReservationRequest(
                    Guid.NewGuid(), venueId, duplicateGuest.EntityId.Value, spareRoom.EntityId!.Value,
                    checkIn, checkOut, 1, 0, ratePlan.EntityId, group.EntityId),
                CancellationToken.None);
            Assert.True(duplicateReservation.Success, duplicateReservation.Error);
            Assert.Equal(group.EntityId, (await db.HotelReservations.AsNoTracking()
                .SingleAsync(item => item.Id == duplicateReservation.EntityId)).ReservationGroupId);
            var mergedGuest = await guestProfileService.MergeGuestsAsync(
                duplicateGuest.EntityId.Value, guestId, CancellationToken.None);
            Assert.True(mergedGuest.Success, mergedGuest.Error);
            Assert.Equal(guestId, (await db.HotelReservations.AsNoTracking()
                .SingleAsync(item => item.Id == duplicateReservation.EntityId)).GuestId);
            var survivingGuest = await db.HotelGuests.AsNoTracking().SingleAsync(item => item.Id == guestId);
            Assert.Equal(corporate.EntityId, survivingGuest.CorporateAccountId);
            Assert.Contains("high", survivingGuest.PreferencesJson);
            Assert.Equal(guestId, (await db.HotelGuests.AsNoTracking()
                .SingleAsync(item => item.Id == duplicateGuest.EntityId)).MergedIntoGuestId);
            Assert.False((await service.CreateReservationAsync(
                new CreateHotelReservationRequest(
                    Guid.NewGuid(), venueId, duplicateGuest.EntityId.Value, spareRoom.EntityId.Value,
                    checkIn.AddDays(3), checkOut.AddDays(3), 1, 0, ratePlan.EntityId),
                CancellationToken.None)).Success);
            var duplicateCancellation = await service.CancelAsync(
                duplicateReservation.EntityId!.Value, CancellationToken.None);
            Assert.True(duplicateCancellation.Success, duplicateCancellation.Error);

            var policyCheckIn = DateOnly.FromDateTime(DateTime.UtcNow);
            var policyCheckOut = policyCheckIn.AddDays(2);
            var policyRate = await propertySetup.CreateSeasonalRateAsync(
                new CreateHotelSeasonalRateRequest(
                    ratePlan.EntityId.Value, roomTypeId, policyCheckIn, policyCheckOut.AddDays(-1), 220m, 1),
                CancellationToken.None);
            Assert.True(policyRate.Success, policyRate.Error);
            var boundaryCheckIn = policyCheckIn.AddDays(1);
            var boundaryReservation = await service.CreateReservationAsync(
                new CreateHotelReservationRequest(
                    Guid.NewGuid(), venueId, guestId, roomId,
                    boundaryCheckIn, policyCheckOut, 1, 0, ratePlan.EntityId),
                CancellationToken.None);
            Assert.True(boundaryReservation.Success, boundaryReservation.Error);
            var boundaryCancellation = await service.CancelAsync(
                boundaryReservation.EntityId!.Value, CancellationToken.None);
            Assert.True(boundaryCancellation.Success, boundaryCancellation.Error);
            Assert.Equal(0m, await db.HotelReservations.AsNoTracking()
                .Where(item => item.Id == boundaryReservation.EntityId)
                .Select(item => item.CancellationFeeAmount)
                .SingleAsync());

            var lateCancellation = await service.CreateReservationAsync(
                new CreateHotelReservationRequest(
                    Guid.NewGuid(), venueId, guestId, roomId,
                    policyCheckIn, policyCheckOut, 1, 0, ratePlan.EntityId),
                CancellationToken.None);
            Assert.True(lateCancellation.Success, lateCancellation.Error);
            var lateCancellationResult = await service.CancelAsync(
                lateCancellation.EntityId!.Value, CancellationToken.None);
            Assert.True(lateCancellationResult.Success, lateCancellationResult.Error);
            Assert.Equal(220m, await db.HotelReservations.AsNoTracking()
                .Where(item => item.Id == lateCancellation.EntityId)
                .Select(item => item.CancellationFeeAmount)
                .SingleAsync());

            var noShowReservation = await service.CreateReservationAsync(
                new CreateHotelReservationRequest(
                    Guid.NewGuid(), venueId, guestId, spareRoom.EntityId!.Value,
                    policyCheckIn, policyCheckOut, 1, 0, ratePlan.EntityId),
                CancellationToken.None);
            Assert.True(noShowReservation.Success, noShowReservation.Error);
            var noShowResult = await service.MarkNoShowAsync(
                noShowReservation.EntityId!.Value, CancellationToken.None);
            Assert.True(noShowResult.Success, noShowResult.Error);
            Assert.Equal(440m, await db.HotelReservations.AsNoTracking()
                .Where(item => item.Id == noShowReservation.EntityId)
                .Select(item => item.CancellationFeeAmount)
                .SingleAsync());

            var replay = await service.CreateReservationAsync(request, CancellationToken.None);
            Assert.True(replay.Success, replay.Error);
            Assert.True(replay.AlreadyApplied);
            Assert.Equal(reservationId, replay.EntityId);

            var remainingAvailability = await service.GetAvailabilityAsync(
                venueId, roomTypeId, checkIn, checkOut, 1, 0, CancellationToken.None);
            Assert.Single(remainingAvailability);
            Assert.Equal(spareRoom.EntityId, remainingAvailability[0].RoomId);

            var modified = await service.ModifyReservationAsync(
                reservationId,
                new ModifyHotelReservationRequest(checkIn, checkOut, 1, 1, ratePlan.EntityId),
                CancellationToken.None);
            Assert.True(modified.Success, modified.Error);
            var modifiedReservation = await db.HotelReservations.AsNoTracking()
                .SingleAsync(item => item.Id == reservationId);
            Assert.Equal(1, modifiedReservation.Adults);
            Assert.Equal(1, modifiedReservation.Children);

            var checkedIn = await service.CheckInAsync(reservationId, CancellationToken.None);
            Assert.True(checkedIn.Success, checkedIn.Error);
            Assert.True((await service.CheckInAsync(reservationId, CancellationToken.None)).AlreadyApplied);

            var moved = await service.MoveReservationRoomAsync(reservationId, spareRoom.EntityId!.Value, CancellationToken.None);
            Assert.True(moved.Success, moved.Error);
            Assert.True((await service.MoveReservationRoomAsync(
                reservationId, spareRoom.EntityId.Value, CancellationToken.None)).AlreadyApplied);
            Assert.Equal("VacantDirty", (await db.HotelRooms.AsNoTracking().SingleAsync(item => item.Id == roomId)).Status);
            Assert.Equal("Occupied", (await db.HotelRooms.AsNoTracking().SingleAsync(item => item.Id == spareRoom.EntityId)).Status);
            var moveHousekeepingTask = await db.HousekeepingTasks.AsNoTracking()
                .SingleAsync(item => item.RoomId == roomId && item.SourceReservationId == null);
            Assert.True((await service.ChangeHousekeepingStatusAsync(
                moveHousekeepingTask.Id, "InProgress", CancellationToken.None)).Success);
            Assert.True((await service.ChangeHousekeepingStatusAsync(
                moveHousekeepingTask.Id, "Clean", CancellationToken.None)).Success);
            Assert.True((await service.ChangeHousekeepingStatusAsync(
                moveHousekeepingTask.Id, "Inspected", CancellationToken.None)).Success);

            var checkedOut = await service.CheckOutAsync(reservationId, CancellationToken.None);
            Assert.True(checkedOut.Success, checkedOut.Error);
            Assert.True((await service.CheckOutAsync(reservationId, CancellationToken.None)).AlreadyApplied);

            var task = await db.HousekeepingTasks.AsNoTracking()
                .SingleAsync(item => item.SourceReservationId == reservationId);
            Assert.Equal("Pending", task.Status);
            Assert.Equal("VacantDirty", await db.HotelRooms
                .Where(item => item.Id == spareRoom.EntityId)
                .Select(item => item.Status)
                .SingleAsync());

            Assert.True((await service.ChangeHousekeepingStatusAsync(
                task.Id, "InProgress", CancellationToken.None)).Success);
            Assert.True((await service.ChangeHousekeepingStatusAsync(
                task.Id, "Clean", CancellationToken.None)).Success);
            Assert.True((await service.ChangeHousekeepingStatusAsync(
                task.Id, "Inspected", CancellationToken.None)).Success);
            Assert.Equal("VacantClean", await db.HotelRooms
                .Where(item => item.Id == spareRoom.EntityId)
                .Select(item => item.Status)
                .SingleAsync());

            var folio = await db.GuestFolios.AsNoTracking()
                .SingleAsync(item => item.ReservationId == reservationId);
            Assert.Equal("Open", folio.Status);
            Assert.Equal(0m, folio.Balance);

            var revenueAccountId = Guid.NewGuid();
            await using (var accountConnection = new NpgsqlConnection(connectionString))
            {
                await accountConnection.OpenAsync();
                await using var accountCommand = new NpgsqlCommand(
                    """
                    INSERT INTO chart_of_accounts
                        (id, tenant_id, venue_id, code, name, account_type, normal_balance)
                    VALUES (@id, @tenantId, @venueId, 'HOTEL-ROOM', 'Hotel Room Revenue', 'Revenue', 'Credit')
                    """, accountConnection);
                accountCommand.Parameters.AddWithValue("id", revenueAccountId);
                accountCommand.Parameters.AddWithValue("tenantId", tenantId);
                accountCommand.Parameters.AddWithValue("venueId", venueId);
                await accountCommand.ExecuteNonQueryAsync();
            }

            var roomChargeCode = await propertySetup.CreateChargeCodeAsync(
                new CreateHotelChargeCodeRequest(
                    venueId, revenueAccountId, "ROOM", "Room Revenue",
                    HotelChargeCategory.RoomRevenue, true, true),
                CancellationToken.None);
            Assert.True(roomChargeCode.Success, roomChargeCode.Error);
            var serviceChargeCode = await propertySetup.CreateChargeCodeAsync(
                new CreateHotelChargeCodeRequest(
                    venueId, revenueAccountId, "SERVICE", "Service Charge",
                    HotelChargeCategory.ServiceCharge, true, true),
                CancellationToken.None);
            Assert.True(serviceChargeCode.Success, serviceChargeCode.Error);
            var mismatchedRule = await propertySetup.CreateChargeRuleAsync(
                new CreateHotelChargeRuleRequest(
                    venueId, serviceChargeCode.EntityId!.Value,
                    HotelChargeRuleType.Tax,
                    HotelChargeCalculationType.Percentage,
                    HotelChargeCalculationBasis.RoomRevenue,
                    5m, checkIn, null, false, 1),
                CancellationToken.None);
            Assert.False(mismatchedRule.Success);
            var serviceChargeRule = await propertySetup.CreateChargeRuleAsync(
                new CreateHotelChargeRuleRequest(
                    venueId, serviceChargeCode.EntityId!.Value,
                    HotelChargeRuleType.ServiceCharge,
                    HotelChargeCalculationType.Percentage,
                    HotelChargeCalculationBasis.RoomRevenue,
                    5m, checkIn, null, false, 1),
                CancellationToken.None);
            Assert.True(serviceChargeRule.Success, serviceChargeRule.Error);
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
