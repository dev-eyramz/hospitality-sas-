namespace HospitalitySaaS.Application.Staff;

public static class OperationalRoleDefaults
{
    public static IReadOnlyList<(string Key, string Name)> Standard { get; } =
    [
        ("GeneralStaff", "General staff"),
        ("FrontDesk", "Front desk"),
        ("Housekeeping", "Housekeeping"),
        ("Finance", "Finance"),
        ("PayrollHr", "Payroll / HR"),
        ("RestaurantOperations", "Restaurant operations"),
        ("KitchenManager", "Kitchen manager"),
        ("KitchenStaff", "Kitchen staff"),
        ("InventoryPurchasing", "Inventory / purchasing"),
        ("Server", "Server"),
        ("Host", "Host"),
        ("Bartender", "Bartender"),
        ("Cashier", "Cashier"),
        ("Cook", "Cook"),
        ("Chef", "Chef"),
        ("Assistant", "Assistant"),
        ("Receptionist", "Receptionist")
    ];
}
