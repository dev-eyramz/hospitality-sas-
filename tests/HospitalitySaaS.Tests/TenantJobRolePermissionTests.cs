using HospitalitySaaS.Application.Auth;
using HospitalitySaaS.Domain.Entities;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class TenantJobRolePermissionTests
{
    [Theory]
    [InlineData(TenantJobRole.Finance, "Finance", "PostJournalEntry", "POST", true)]
    [InlineData(TenantJobRole.Finance, "Payroll", "FinalizeRun", "POST", false)]
    [InlineData(TenantJobRole.GeneralStaff, "MenuItems", "List", "GET", true)]
    [InlineData(TenantJobRole.GeneralStaff, "MenuItems", "Create", "POST", false)]
    [InlineData(TenantJobRole.GeneralStaff, "Payroll", "ListRuns", "GET", false)]
    [InlineData(TenantJobRole.PayrollHr, "Payroll", "FinalizeRun", "POST", true)]
    [InlineData(TenantJobRole.KitchenStaff, "Kitchen", "UpdateTicketStatus", "POST", true)]
    [InlineData(TenantJobRole.KitchenStaff, "Kitchen", "VoidTicket", "POST", false)]
    [InlineData(TenantJobRole.Housekeeping, "HotelPms", "ChangeHousekeepingStatus", "POST", true)]
    [InlineData(TenantJobRole.Housekeeping, "HotelPms", "CreateRoom", "POST", false)]
    [InlineData(TenantJobRole.FrontDesk, "HotelPms", "CheckIn", "POST", true)]
    [InlineData(TenantJobRole.FrontDesk, "HotelPms", "CreateRoom", "POST", false)]
    public void Allows_only_role_scoped_actions(
        TenantJobRole role, string controller, string action, string method, bool expected)
    {
        Assert.Equal(expected, TenantJobRolePermissions.IsAllowed(role, controller, action, method));
    }

    [Theory]
    [InlineData("Finance", "ListAccounts", "GET", false)]
    [InlineData("Payroll", "FinalizeRun", "POST", false)]
    [InlineData("Orders", "UpdateStatus", "POST", true)]
    [InlineData("HotelPms", "CheckIn", "POST", true)]
    [InlineData("", "Unknown", "GET", false)]
    public void Manager_access_excludes_finance_and_payroll(
        string controller, string action, string method, bool expected)
    {
        Assert.Equal(expected, TenantJobRolePermissions.IsManagerAllowed(controller, action, method));
    }

    [Theory]
    [InlineData("Owner", false)]
    [InlineData("Owner,Manager", true)]
    [InlineData("Customer", false)]
    public void Job_roles_cannot_bypass_owner_only_role_requirements(string allowedRoles, bool expected)
    {
        Assert.Equal(
            expected,
            TenantJobRolePermissions.CanJobRoleSatisfyRoleRequirement(allowedRoles.Split(',')));
    }
}
