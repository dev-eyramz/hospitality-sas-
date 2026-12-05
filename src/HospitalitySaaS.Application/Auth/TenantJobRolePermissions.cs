using HospitalitySaaS.Domain.Entities;

namespace HospitalitySaaS.Application.Auth;

public static class TenantJobRolePermissions
{
    public static bool CanJobRoleSatisfyRoleRequirement(
        IReadOnlyCollection<string> allowedRoles,
        bool hasExplicitDeny = false) =>
        !hasExplicitDeny && allowedRoles.Contains(nameof(UserRole.Manager), StringComparer.Ordinal);

    public static bool IsManagerAllowed(string controller, string action, string method) =>
        IsController(controller, "GlobalSearch")
            && string.Equals(action, "Search", StringComparison.Ordinal)
            && string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)
        || IsController(controller, "StorefrontSettings")
            && (string.Equals(method, "PUT", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(action, "Put", StringComparison.Ordinal)
                || string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase)
                    && IsAnyAction(action, "UploadLogo", "UploadWallpaper", "UploadBanner"))
        || IsController(controller, "StorefrontChannels")
            && (string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)
                || string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase)
                    && IsAnyAction(action, "Approve", "Reject", "Retry"));

    public static bool IsAllowed(TenantJobRole role, string controller, string action, string method)
    {
        if (IsUniversalAllowed(controller, action, method))
            return true;

        var isRead = string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase);
        return role switch
        {
            TenantJobRole.GeneralStaff =>
                IsController(controller, "Dashboard")
                || IsController(controller, "MenuItems") && isRead
                || IsController(controller, "Orders") && IsAnyAction(action, "Place", "Get", "List", "SetTip", "UpdateStatus"),
            TenantJobRole.FrontDesk =>
                IsController(controller, "Finance") && action == "ListAccounts" && isRead
                || IsController(controller, "Customers") && IsAnyAction(action, "List", "Get") && isRead
                || IsController(controller, "HotelPms") && (
                    IsAnyAction(action, "ListRoomTypes", "ListRatePlans", "ListSeasonalRates", "ListChargeCodes",
                        "ListChargeRules", "ListRooms", "Availability", "ListGuests", "GetGuest", "ListCorporateAccounts",
                        "ListReservationGroups", "ListReservations", "GetReservation", "ListHousekeepingTasks",
                        "ListFolioWindows", "GetFolio") && isRead
                    || IsAnyAction(action, "CreateGuest", "UpdateGuestProfile", "CreateReservationGroup",
                        "CreateReservation", "ModifyReservation", "MoveReservationRoom", "CheckIn", "CollectDeposit",
                        "CreateFolioWindow", "PostFolioCharge", "CollectFolioPayment", "ApplyDeposit",
                        "RequestFolioAdjustment", "CheckOut", "Cancel", "NoShow")),
            TenantJobRole.Housekeeping =>
                IsController(controller, "HotelPms") && IsAnyAction(action, "ListRoomTypes", "ListRooms", "ChangeRoomStatus",
                    "ListHousekeepingTasks", "ChangeHousekeepingStatus", "HousekeepingProductivityReport"),
            TenantJobRole.Finance =>
                IsController(controller, "Finance")
                || IsController(controller, "HotelPms") && (isRead || IsAnyAction(action, "ListFolioWindows", "GetFolio",
                    "CollectFolioPayment", "ApplyDeposit", "RefundFolioPayment", "RequestFolioAdjustment",
                    "DecideFolioAdjustment", "SettleFolioToCityLedger", "CloseFolio", "TransferFolioCharge",
                    "RevenueByChargeCodeReport", "ListNightAudits", "CloseNightAudit")),
            TenantJobRole.PayrollHr =>
                IsController(controller, "Payroll") || IsController(controller, "StaffMembers"),
            TenantJobRole.RestaurantOperations =>
                IsController(controller, "Orders") || IsController(controller, "Payments")
                    && IsAnyAction(action, "List", "Get", "Initiate", "Refund", "RefundSplit", "Update")
                || IsController(controller, "DiningTables") || IsController(controller, "DiningSections")
                || IsController(controller, "Reservations") || IsController(controller, "Waitlist")
                || IsController(controller, "MenuItems") || IsController(controller, "MenuCategories")
                || IsController(controller, "Promotions") || IsController(controller, "Customers")
                || IsController(controller, "GiftCards") || IsController(controller, "Loyalty"),
            TenantJobRole.KitchenManager => IsController(controller, "Kitchen"),
            TenantJobRole.KitchenStaff =>
                IsController(controller, "Kitchen") && IsAnyAction(action, "ListStations", "GetStation",
                    "ListTickets", "GetTicket", "UpdateTicketStatus", "ListProduction", "SaveProduction",
                    "ListManualTickets", "CreateManualTicket", "UpdateManualTicketStatus",
                    "ListTeamMessages", "CreateTeamMessage", "AdjustKitchenInventory"),
            TenantJobRole.InventoryPurchasing =>
                IsController(controller, "Inventory") || IsController(controller, "InventoryCounts")
                || IsController(controller, "InventoryCategories") || IsController(controller, "Suppliers")
                || IsController(controller, "Deliveries"),
            TenantJobRole.Server =>
                IsController(controller, "Orders") && IsAnyAction(action, "Place", "Get", "List", "SetTip", "UpdateStatus")
                || IsController(controller, "Payments") && IsAnyAction(action, "List", "Get", "Initiate")
                || IsController(controller, "DiningTables") && (isRead || IsAnyAction(action, "AssignSection")),
            TenantJobRole.Host =>
                IsController(controller, "Reservations") || IsController(controller, "Waitlist")
                || IsController(controller, "DiningTables") && isRead
                || IsController(controller, "DiningSections") && isRead,
            TenantJobRole.Bartender =>
                IsController(controller, "Orders") && IsAnyAction(action, "Place", "Get", "List", "SetTip", "UpdateStatus")
                || IsController(controller, "MenuItems") && isRead
                || IsController(controller, "Payments") && IsAnyAction(action, "Initiate"),
            TenantJobRole.Cashier =>
                IsController(controller, "Payments") && IsAnyAction(action, "List", "Get", "Initiate", "RecordManualPayment")
                || IsController(controller, "Orders")
                    && IsAnyAction(action, "Get", "List", "SetTip", "UpdateStatus")
                || IsController(controller, "GiftCards"),
            _ => false
        };
    }

    public static bool IsUniversalAllowed(string controller, string action, string method)
    {
        var isRead = string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase);
        if (IsController(controller, "GlobalSearch") && action == "Search" && isRead
            || IsController(controller, "Auth") && IsAnyAction(action, "Me", "Logout", "ChangePassword")
            || IsController(controller, "Mfa")
            || IsController(controller, "Notifications")
            || IsController(controller, "OAuth")
            || IsController(controller, "Venues") && isRead
            || IsController(controller, "TimeClock") && IsAnyAction(action, "ClockIn", "ClockOut", "BreakStart", "BreakEnd", "List")
            || IsController(controller, "TimeOff") && IsAnyAction(action, "Submit", "List", "Cancel")
            || IsController(controller, "TenantJobRolePermissions") && action == "MyPermissions" && isRead)
            return true;
        return false;
    }

    private static bool IsController(string actual, string expected) =>
        string.Equals(actual, expected, StringComparison.Ordinal);

    private static bool IsAnyAction(string actual, params string[] expected) =>
        expected.Contains(actual, StringComparer.Ordinal);
}
