using System.Text.Json;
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

[Collection(PostgresIntegrationCollection.Name)]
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
                INSERT INTO venues
                    (id, tenant_id, name, venue_type, timezone, hotel_early_check_in_minutes)
                VALUES (@venueId, @tenantId, 'PMS test venue', 'Restaurant', NULL, 1440);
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
        var checkIn = DateOnly.FromDateTime(DateTime.UtcNow.Date);
        var checkOut = checkIn.AddDays(2);
        await using (var db = new AppDbContext(options, tenantContext))
        {
            var service = new HotelPmsService(db, tenantContext, new HotelLedgerService(db, tenantContext));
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
            var receivableAccountId = Guid.NewGuid();
            var feeRevenueAccountId = Guid.NewGuid();
            var depositAssetAccountId = Guid.NewGuid();
            var depositLiabilityAccountId = Guid.NewGuid();
            await using (var financeConnection = new NpgsqlConnection(connectionString))
            {
                await financeConnection.OpenAsync();
                await using var financeCommand = new NpgsqlCommand(
                    """
                    INSERT INTO chart_of_accounts
                        (id, tenant_id, venue_id, code, name, account_type, normal_balance)
                    VALUES
                        (@receivableId, @tenantId, @venueId, 'HOTEL-AR', 'Hotel Receivable', 'Asset', 'Debit'),
                        (@revenueId, @tenantId, @venueId, 'HOTEL-FEE', 'Hotel Fee Revenue', 'Revenue', 'Credit'),
                        (@depositAssetId, @tenantId, @venueId, 'HOTEL-CASH', 'Hotel Cash', 'Asset', 'Debit'),
                        (@depositLiabilityId, @tenantId, @venueId, 'HOTEL-DEPOSIT', 'Guest Deposits', 'Liability', 'Credit');
                    INSERT INTO accounting_periods
                        (tenant_id, venue_id, period_start, period_end, status)
                    VALUES (@tenantId, @venueId, @periodStart, @periodEnd, 'Open');
                    """, financeConnection);
                financeCommand.Parameters.AddWithValue("receivableId", receivableAccountId);
                financeCommand.Parameters.AddWithValue("revenueId", feeRevenueAccountId);
                financeCommand.Parameters.AddWithValue("depositAssetId", depositAssetAccountId);
                financeCommand.Parameters.AddWithValue("depositLiabilityId", depositLiabilityAccountId);
                financeCommand.Parameters.AddWithValue("tenantId", tenantId);
                financeCommand.Parameters.AddWithValue("venueId", venueId);
                financeCommand.Parameters.AddWithValue("periodStart", DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(-30)));
                financeCommand.Parameters.AddWithValue("periodEnd", DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(365)));
                await financeCommand.ExecuteNonQueryAsync();
            }
            foreach (var (code, name) in new[]
                     {
                         ("CANCEL_FEE", "Cancellation Fee"),
                         ("NO_SHOW", "No-show Fee")
                     })
            {
                var feeCode = await propertySetup.CreateChargeCodeAsync(
                    new CreateHotelChargeCodeRequest(
                        venueId, feeRevenueAccountId, code, name,
                        HotelChargeCategory.OtherRevenue, false, true),
                    CancellationToken.None);
                Assert.True(feeCode.Success, feeCode.Error);
            }
            var depositLiabilityCode = await propertySetup.CreateChargeCodeAsync(
                new CreateHotelChargeCodeRequest(
                    venueId, depositLiabilityAccountId, "DEPOSIT", "Guest Deposit",
                    HotelChargeCategory.DepositLiability, false, false),
                CancellationToken.None);
            Assert.True(depositLiabilityCode.Success, depositLiabilityCode.Error);
            var ratePlan = await propertySetup.CreateRatePlanAsync(
                new CreateHotelRatePlanRequest(
                    venueId, "FLEX", "Flexible",
                    checkIn.AddDays(-30), null,
                    """{"version":1,"freeCancellationDaysBeforeCheckIn":1,"cancellationFee":{"type":"FirstNight"},"noShowFee":{"type":"FullStay"}}""",
                    null),
                CancellationToken.None);
            Assert.True(ratePlan.Success, ratePlan.Error);
            var seasonalRate = await propertySetup.CreateSeasonalRateAsync(
                new CreateHotelSeasonalRateRequest(
                    ratePlan.EntityId!.Value, roomTypeId, checkIn, checkOut.AddDays(-1), 220m, 1),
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
            Assert.Equal(0m, reservationPolicy.DepositRequiredAmount);
            Assert.Null(reservationPolicy.DepositDueDate);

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
            var financeCustomerId = Guid.NewGuid();
            db.Customers.Add(new Customer
            {
                Id = financeCustomerId,
                TenantId = tenantId,
                FirstName = "Corporate",
                LastName = "Billing",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync(CancellationToken.None);
            var corporate = await guestProfileService.CreateCorporateAccountAsync(
                new CreateHotelCorporateAccountRequest(
                    "CORP", "Corporate Account", "billing@example.test", financeCustomerId),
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

            var policyCheckIn = checkIn;
            var policyCheckOut = checkOut;
            var boundaryCheckIn = policyCheckIn.AddDays(1);
            var boundaryReservation = await service.CreateReservationAsync(
                new CreateHotelReservationRequest(
                    Guid.NewGuid(), venueId, guestId, spareRoom.EntityId.Value,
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
                    Guid.NewGuid(), venueId, guestId, spareRoom.EntityId.Value,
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
            var cancellationFolioId = await db.GuestFolios.AsNoTracking()
                .Where(folio => folio.ReservationId == lateCancellation.EntityId)
                .Select(folio => folio.Id)
                .SingleAsync();
            var cancellationCharge = await db.FolioCharges.AsNoTracking()
                .SingleAsync(charge => charge.FolioId == cancellationFolioId &&
                                       charge.ChargeType == "CancellationFee");
            Assert.NotNull(cancellationCharge.JournalEntryId);
            Assert.Equal("Posted", await db.JournalEntries.AsNoTracking()
                .Where(entry => entry.Id == cancellationCharge.JournalEntryId)
                .Select(entry => entry.Status)
                .SingleAsync());
            Assert.Equal(220m, await db.JournalLines.AsNoTracking()
                .Where(line => line.JournalEntryId == cancellationCharge.JournalEntryId)
                .SumAsync(line => line.Debit));
            Assert.Equal(220m, await db.JournalLines.AsNoTracking()
                .Where(line => line.JournalEntryId == cancellationCharge.JournalEntryId)
                .SumAsync(line => line.Credit));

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
            Assert.Equal("Closed", folio.Status);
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

            var checkInDate = DateOnly.FromDateTime(DateTime.UtcNow);
            var depositRatePlan = await propertySetup.CreateRatePlanAsync(
                new CreateHotelRatePlanRequest(
                    venueId, "DEPOSIT", "Deposit Required",
                    checkInDate, null,
                    null,
                    """{"version":1,"calculationType":"Fixed","amount":50,"collectionTiming":"AtCheckIn"}"""),
                CancellationToken.None);
            Assert.True(depositRatePlan.Success, depositRatePlan.Error);
            var depositSeasonalRate = await propertySetup.CreateSeasonalRateAsync(
                new CreateHotelSeasonalRateRequest(
                    depositRatePlan.EntityId!.Value, roomTypeId, checkInDate, checkInDate, 180m, 1),
                CancellationToken.None);
            Assert.True(depositSeasonalRate.Success, depositSeasonalRate.Error);
            var depositRoom = await service.CreateRoomAsync(
                new CreateHotelRoomRequest(Guid.NewGuid(), venueId, roomTypeId, "103", "1", "VacantClean"),
                CancellationToken.None);
            Assert.True(depositRoom.Success, depositRoom.Error);
            var depositReservation = await service.CreateReservationAsync(
                new CreateHotelReservationRequest(
                    Guid.NewGuid(), venueId, guestId, depositRoom.EntityId!.Value,
                    checkInDate, checkInDate.AddDays(1), 1, 0, depositRatePlan.EntityId),
                CancellationToken.None);
            Assert.True(depositReservation.Success, depositReservation.Error);
            var checkInBeforeDeposit = await service.CheckInAsync(
                depositReservation.EntityId!.Value, CancellationToken.None);
            Assert.False(checkInBeforeDeposit.Success);
            Assert.Contains("deposit", checkInBeforeDeposit.Error, StringComparison.OrdinalIgnoreCase);
            var nightAuditService = new HotelNightAuditService(
                db, tenantContext, new HotelLedgerService(db, tenantContext));
            var unresolvedAudit = await nightAuditService.CloseAsync(
                venueId, checkInDate, Guid.NewGuid(), null, CancellationToken.None);
            Assert.False(unresolvedAudit.Success);
            Assert.Contains("pending arrival", unresolvedAudit.Error, StringComparison.OrdinalIgnoreCase);

            var depositFolio = await db.GuestFolios.AsNoTracking()
                .SingleAsync(item => item.ReservationId == depositReservation.EntityId);
            var folioService = new HotelFolioService(
                db, tenantContext, new HotelLedgerService(db, tenantContext),
                new HospitalitySaaS.Application.Finance.FinanceService(db, tenantContext));
            var depositAccounting = new HotelDepositAccountingService(db, tenantContext);
            var savedDepositMapping = await depositAccounting.SaveMappingAsync(
                new SaveHotelDepositAccountingMappingRequest(
                    venueId, depositAssetAccountId, depositLiabilityCode.EntityId!.Value),
                CancellationToken.None);
            Assert.True(savedDepositMapping.Success, savedDepositMapping.Error);
            var heldReservation = await db.HotelReservations
                .SingleAsync(item => item.Id == depositReservation.EntityId);
            heldReservation.Status = "PaymentPending";
            heldReservation.PaymentHoldExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10);
            var providerAttempt = new BookingPaymentAttempt
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                VenueId = venueId,
                BookingType = BookingPaymentType.HotelReservation,
                HotelReservationId = depositReservation.EntityId.Value,
                Provider = "test",
                Channel = "card",
                Amount = 50m,
                CurrencyCode = "USD",
                Status = BookingPaymentAttemptStatus.Pending,
                HoldExpiresAt = heldReservation.PaymentHoldExpiresAt.Value,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            db.BookingPaymentAttempts.Add(providerAttempt);
            await db.SaveChangesAsync(CancellationToken.None);
            var collectedDeposit = await folioService.CollectBookingDepositAsync(
                providerAttempt, CancellationToken.None);
            Assert.True(collectedDeposit.Success, collectedDeposit.Error);
            Assert.True((await folioService.CollectBookingDepositAsync(
                providerAttempt, CancellationToken.None)).AlreadyApplied);
            Assert.Equal(BookingPaymentAttemptStatus.Succeeded, providerAttempt.Status);
            Assert.Equal(50m, heldReservation.DepositCollectedAmount);
            Assert.Equal(130m, heldReservation.Balance);
            Assert.Equal("Reserved", heldReservation.Status);
            Assert.True((await service.CheckInAsync(
                depositReservation.EntityId.Value, CancellationToken.None)).Success);
            var depositPayment = await db.FolioPayments.AsNoTracking()
                .SingleAsync(payment => payment.Id == collectedDeposit.Id);
            Assert.True(depositPayment.IsDeposit);
            Assert.NotNull(depositPayment.JournalEntryId);
            Assert.Equal(50m, await db.JournalLines.AsNoTracking()
                .Where(line => line.JournalEntryId == depositPayment.JournalEntryId)
                .SumAsync(line => line.Debit));
            Assert.Equal(50m, await db.JournalLines.AsNoTracking()
                .Where(line => line.JournalEntryId == depositPayment.JournalEntryId)
                .SumAsync(line => line.Credit));

            var closedAudit = await nightAuditService.CloseAsync(
                venueId, checkInDate, Guid.NewGuid(), null, CancellationToken.None);
            Assert.True(closedAudit.Success, closedAudit.Error);
            var closedAuditRecord = await db.HotelNightAudits.AsNoTracking()
                .SingleAsync(audit => audit.Id == closedAudit.AuditId);
            Assert.Equal("Closed", closedAuditRecord.Status);
            Assert.NotNull(closedAuditRecord.JournalEntryId);
            Assert.Contains("revPar", closedAuditRecord.ReportSnapshotJson);
            Assert.Equal(189m, await db.FolioCharges.AsNoTracking()
                .Where(charge => charge.BusinessDate == checkInDate &&
                                 charge.FolioId == depositFolio.Id)
                .SumAsync(charge => charge.Amount));
            var unsettledCheckout = await service.CheckOutAsync(
                depositReservation.EntityId.Value, CancellationToken.None);
            Assert.False(unsettledCheckout.Success);
            Assert.Contains("settle", unsettledCheckout.Error, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("CheckedIn", await db.HotelReservations.AsNoTracking()
                .Where(item => item.Id == depositReservation.EntityId)
                .Select(item => item.Status)
                .SingleAsync());
            var reportService = new HotelPmsReportService(db);
            var occupancyReport = JsonSerializer.SerializeToElement(
                await reportService.GetOccupancyAsync(venueId, checkInDate, checkInDate, CancellationToken.None));
            Assert.Equal(180m, occupancyReport.GetProperty("roomRevenue").GetDecimal());
            Assert.Equal(180m, occupancyReport.GetProperty("adr").GetDecimal());
            Assert.Equal(4, (await reportService.GetRevenueByChargeCodeAsync(
                venueId, checkInDate, checkInDate, CancellationToken.None)).Count);
            Assert.Single(await reportService.GetInHouseAsync(
                venueId, checkInDate, CancellationToken.None));
            var cancellationReport = JsonSerializer.SerializeToElement(
                await reportService.GetCancellationAndNoShowAsync(
                    venueId, checkInDate, checkInDate, CancellationToken.None));
            Assert.Equal(3, cancellationReport.GetProperty("cancelled").GetArrayLength());
            Assert.Single(cancellationReport.GetProperty("noShows").EnumerateArray());
            Assert.NotEmpty(await reportService.GetHousekeepingProductivityAsync(
                venueId, DateOnly.FromDateTime(DateTime.UtcNow), DateOnly.FromDateTime(DateTime.UtcNow),
                CancellationToken.None));
            Assert.NotNull(await reportService.GetFlashReportAsync(
                venueId, checkInDate, CancellationToken.None));

            var primaryWindow = await db.HotelFolioWindows.AsNoTracking()
                .SingleAsync(window => window.FolioId == depositFolio.Id && window.WindowNumber == 1);
            var depositApplicationRequest = new ApplyHotelDepositRequest(
                depositFolio.Id, depositPayment.Id, Guid.NewGuid(), 30m);
            var depositApplication = await folioService.ApplyDepositAsync(
                depositApplicationRequest, CancellationToken.None);
            Assert.True(depositApplication.Success, depositApplication.Error);
            Assert.True((await folioService.ApplyDepositAsync(
                depositApplicationRequest, CancellationToken.None)).AlreadyApplied);
            Assert.False((await folioService.ApplyDepositAsync(
                depositApplicationRequest with { Amount = 31m },
                CancellationToken.None)).Success);
            var depositRefundRequest = new RefundHotelFolioPaymentRequest(
                depositPayment.Id, Guid.NewGuid(), 20m, depositAssetAccountId, "Unused deposit release");
            var depositRefund = await folioService.RefundPaymentAsync(
                depositRefundRequest, CancellationToken.None);
            Assert.True(depositRefund.Success, depositRefund.Error);
            Assert.True((await folioService.RefundPaymentAsync(
                depositRefundRequest, CancellationToken.None)).AlreadyApplied);
            var depositSettlementDue = await db.GuestFolios.AsNoTracking()
                .Where(item => item.Id == depositFolio.Id)
                .Select(item => item.Balance)
                .SingleAsync();
            var firstFolioPayment = await folioService.CollectPaymentAsync(
                new CollectHotelFolioPaymentRequest(
                    depositFolio.Id, primaryWindow.Id, Guid.NewGuid(), depositSettlementDue,
                    depositAssetAccountId, "Card"),
                CancellationToken.None);
            Assert.True(firstFolioPayment.Success, firstFolioPayment.Error);
            var paymentRefundRequest = new RefundHotelFolioPaymentRequest(
                firstFolioPayment.Id!.Value, Guid.NewGuid(), 10m, depositAssetAccountId,
                "Partial folio payment refund");
            var paymentRefund = await folioService.RefundPaymentAsync(
                paymentRefundRequest, CancellationToken.None);
            Assert.True(paymentRefund.Success, paymentRefund.Error);
            Assert.True((await folioService.RefundPaymentAsync(
                paymentRefundRequest, CancellationToken.None)).AlreadyApplied);
            var replacementPayment = await folioService.CollectPaymentAsync(
                new CollectHotelFolioPaymentRequest(
                    depositFolio.Id, primaryWindow.Id, Guid.NewGuid(), 10m,
                    depositAssetAccountId, "Card"),
                CancellationToken.None);
            Assert.True(replacementPayment.Success, replacementPayment.Error);
            Assert.True((await folioService.CloseSettledFolioAsync(
                new CloseHotelFolioRequest(depositFolio.Id, Guid.NewGuid(), Guid.NewGuid()),
                CancellationToken.None)).Success);
            Assert.Equal("Closed", await db.GuestFolios.AsNoTracking()
                .Where(item => item.Id == depositFolio.Id)
                .Select(item => item.Status)
                .SingleAsync());
            Assert.True((await service.CheckOutAsync(
                depositReservation.EntityId.Value, CancellationToken.None)).Success);

            var cityLedgerRoom = await service.CreateRoomAsync(
                new CreateHotelRoomRequest(Guid.NewGuid(), venueId, roomTypeId, "104", "1", "VacantClean"),
                CancellationToken.None);
            Assert.True(cityLedgerRoom.Success, cityLedgerRoom.Error);
            var cityLedgerReservation = await service.CreateReservationAsync(
                new CreateHotelReservationRequest(
                    Guid.NewGuid(), venueId, guestId, cityLedgerRoom.EntityId!.Value,
                    checkInDate.AddDays(1), checkInDate.AddDays(2), 1, 0, ratePlan.EntityId),
                CancellationToken.None);
            Assert.True(cityLedgerReservation.Success, cityLedgerReservation.Error);
            var cityLedgerFolio = await db.GuestFolios.AsNoTracking()
                .SingleAsync(item => item.ReservationId == cityLedgerReservation.EntityId);
            var cityLedgerWindow = await db.HotelFolioWindows.AsNoTracking()
                .SingleAsync(item => item.FolioId == cityLedgerFolio.Id && item.WindowNumber == 1);
            var cityCharge = await folioService.PostChargeAsync(
                new PostHotelFolioChargeRequest(
                    cityLedgerFolio.Id, cityLedgerWindow.Id, roomChargeCode.EntityId!.Value,
                    Guid.NewGuid(), "Room charge", 120m, checkInDate.AddDays(1)),
                CancellationToken.None);
            Assert.True(cityCharge.Success, cityCharge.Error);
            var requesterId = Guid.NewGuid();
            var approverId = Guid.NewGuid();
            var adjustmentRequest = new RequestHotelFolioAdjustmentRequest(
                cityLedgerFolio.Id, "Adjustment", cityLedgerWindow.Id, roomChargeCode.EntityId,
                null, Guid.NewGuid(), 10m, "Approved add-on", "Correct omitted room item", requesterId);
            var adjustment = await folioService.RequestAdjustmentAsync(
                adjustmentRequest, CancellationToken.None);
            Assert.True(adjustment.Success, adjustment.Error);
            Assert.True((await folioService.RequestAdjustmentAsync(
                adjustmentRequest, CancellationToken.None)).AlreadyApplied);
            Assert.False((await folioService.DecideAdjustmentAsync(
                new DecideHotelFolioAdjustmentRequest(
                    adjustment.Id!.Value, true, null, requesterId),
                CancellationToken.None)).Success);
            var approvedAdjustment = new DecideHotelFolioAdjustmentRequest(
                adjustment.Id.Value, true, null, approverId);
            Assert.True((await folioService.DecideAdjustmentAsync(
                approvedAdjustment, CancellationToken.None)).Success);
            Assert.True((await folioService.DecideAdjustmentAsync(
                approvedAdjustment, CancellationToken.None)).AlreadyApplied);
            var approvedCharge = await db.FolioCharges.AsNoTracking()
                .SingleAsync(item => item.FolioId == cityLedgerFolio.Id && item.ChargeType == "Adjustment");
            var voidRequest = await folioService.RequestAdjustmentAsync(
                new RequestHotelFolioAdjustmentRequest(
                    cityLedgerFolio.Id, "Void", null, null, approvedCharge.Id,
                    Guid.NewGuid(), 0m, "Void approved add-on", "Duplicate item", Guid.NewGuid()),
                CancellationToken.None);
            Assert.True(voidRequest.Success, voidRequest.Error);
            var approvedVoid = new DecideHotelFolioAdjustmentRequest(
                voidRequest.Id!.Value, true, null, Guid.NewGuid());
            Assert.True((await folioService.DecideAdjustmentAsync(
                approvedVoid, CancellationToken.None)).Success);
            Assert.True((await folioService.DecideAdjustmentAsync(
                approvedVoid, CancellationToken.None)).AlreadyApplied);
            Assert.NotNull(await db.FolioCharges.AsNoTracking()
                .Where(item => item.Id == approvedCharge.Id)
                .Select(item => item.VoidedAt)
                .SingleAsync());
            var citySettlementRequest = new SettleHotelFolioToCityLedgerRequest(
                cityLedgerFolio.Id, Guid.NewGuid(), checkInDate.AddDays(31), Guid.NewGuid());
            var citySettlement = await folioService.SettleToCityLedgerAsync(
                citySettlementRequest, CancellationToken.None);
            Assert.True(citySettlement.Success, citySettlement.Error);
            var replayedCitySettlement = await folioService.SettleToCityLedgerAsync(
                citySettlementRequest, CancellationToken.None);
            Assert.True(replayedCitySettlement.AlreadyApplied);
            Assert.Equal(citySettlement.Id, replayedCitySettlement.Id);
            var cityInvoiceId = await db.HotelFolioSettlements.AsNoTracking()
                .Where(item => item.Id == citySettlement.Id)
                .Select(item => item.ArInvoiceId)
                .SingleAsync();
            var cityInvoice = await db.ArInvoices.AsNoTracking()
                .SingleAsync(invoice => invoice.Id == cityInvoiceId);
            Assert.Equal(120m, cityInvoice.Total);
            Assert.Null(cityInvoice.JournalEntryId);
            Assert.Equal("Closed", await db.GuestFolios.AsNoTracking()
                .Where(item => item.Id == cityLedgerFolio.Id)
                .Select(item => item.Status)
                .SingleAsync());
            var folioJournalIds = new HashSet<Guid>();
            folioJournalIds.UnionWith(await db.HotelFolioDepositApplications.AsNoTracking()
                .Select(item => item.JournalEntryId).ToListAsync());
            folioJournalIds.UnionWith(await db.HotelFolioRefunds.AsNoTracking()
                .Select(item => item.JournalEntryId).ToListAsync());
            folioJournalIds.UnionWith(await db.HotelFolioAdjustmentRequests.AsNoTracking()
                .Where(item => item.JournalEntryId != null)
                .Select(item => item.JournalEntryId!.Value).ToListAsync());
            foreach (var journalId in folioJournalIds)
            {
                var journalLines = db.JournalLines.AsNoTracking()
                    .Where(line => line.JournalEntryId == journalId);
                Assert.Equal(
                    await journalLines.SumAsync(line => line.Debit),
                    await journalLines.SumAsync(line => line.Credit));
            }

            var attemptedAuditRewrite = await db.HotelNightAudits
                .SingleAsync(audit => audit.Id == closedAudit.AuditId);
            attemptedAuditRewrite.ReportSnapshotJson = "{}";
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(CancellationToken.None));
            Assert.False((await nightAuditService.CloseAsync(
                venueId, checkInDate, Guid.NewGuid(), null, CancellationToken.None)).Success);
        }

        await using (var db = new AppDbContext(options, tenantContext))
        {
            var service = new HotelPmsService(db, tenantContext);
            var futureRoom = await service.CreateRoomAsync(
                new CreateHotelRoomRequest(Guid.NewGuid(), venueId, roomTypeId, "105", "1", "VacantClean"),
                CancellationToken.None);
            Assert.True(futureRoom.Success, futureRoom.Error);
            var futureArrival = checkOut.AddDays(20);
            var futureReservation = await service.CreateReservationAsync(
                new CreateHotelReservationRequest(
                    Guid.NewGuid(), venueId, guestId, futureRoom.EntityId!.Value,
                    futureArrival, futureArrival.AddDays(1), 1, 0),
                CancellationToken.None);
            Assert.True(futureReservation.Success, futureReservation.Error);
            var earlyArrival = await service.CheckInAsync(
                futureReservation.EntityId!.Value, CancellationToken.None);
            Assert.False(earlyArrival.Success);
            Assert.Contains("not available before", earlyArrival.Error, StringComparison.OrdinalIgnoreCase);

            var departingRoom = await service.CreateRoomAsync(
                new CreateHotelRoomRequest(Guid.NewGuid(), venueId, roomTypeId, "106", "1", "VacantClean"),
                CancellationToken.None);
            Assert.True(departingRoom.Success, departingRoom.Error);
            var currentDate = DateOnly.FromDateTime(DateTime.UtcNow);
            var departingStay = await service.CreateReservationAsync(
                new CreateHotelReservationRequest(
                    Guid.NewGuid(), venueId, guestId, departingRoom.EntityId!.Value,
                    currentDate.AddDays(-1), currentDate, 1, 0),
                CancellationToken.None);
            Assert.True(departingStay.Success, departingStay.Error);
            Assert.True((await service.CheckInAsync(
                departingStay.EntityId!.Value, CancellationToken.None)).Success);
            var venue = await db.Venues.SingleAsync(item => item.Id == venueId);
            venue.HotelCheckOutTime = TimeOnly.MinValue;
            venue.HotelLateCheckOutMinutes = 0;
            await db.SaveChangesAsync(CancellationToken.None);
            var lateDeparture = await service.CheckOutAsync(
                departingStay.EntityId.Value, CancellationToken.None);
            Assert.False(lateDeparture.Success);
            Assert.Contains("late check-out", lateDeparture.Error, StringComparison.OrdinalIgnoreCase);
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
