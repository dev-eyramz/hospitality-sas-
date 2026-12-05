using System.Text.RegularExpressions;
using HospitalitySaaS.Domain.Entities;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class P3ContractSynchronizationTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();

    [Fact]
    public void Built_in_job_roles_match_database_constraint_and_ui_fallback()
    {
        var roles = Enum.GetNames<TenantJobRole>();
        var migration = ReadMigration("086_tenant_job_roles.sql");
        var ui = ReadSource("ui/src/pages/settings/UserAccessPage.tsx");
        var api = ReadSource("src/HospitalitySaaS.Api/Controllers/TenantJobRolePermissionsController.cs");
        var fallback = Regex.Match(ui, @"const BUILT_IN_JOB_ROLES:[\s\S]*?\[(?<roles>[\s\S]*?)\];");
        var displayNames = Regex.Match(api, @"RoleDisplayName\(TenantJobRole role\)[\s\S]*?=> role switch\s*\{(?<cases>[\s\S]*?)_ =>");

        Assert.True(fallback.Success, "Built-in UI role fallback was not found.");
        Assert.True(displayNames.Success, "API job-role display names were not found.");
        Assert.Equal(roles, ReadSqlValues(migration, @"job_role\s+TEXT NOT NULL CHECK \(job_role IN \((?<values>[\s\S]*?)\)\)"));
        Assert.Equal(roles, Regex.Matches(fallback.Groups["roles"].Value, @"roleKey:\s*'([^']+)'")
            .Select(match => match.Groups[1].Value));
        var uiLabels = Regex.Matches(fallback.Groups["roles"].Value, @"\{\s*roleKey:\s*'([^']+)'.*?name:\s*'([^']+)'")
            .ToDictionary(match => match.Groups[1].Value, match => match.Groups[2].Value);
        var apiLabels = Regex.Matches(displayNames.Groups["cases"].Value, @"TenantJobRole\.(\w+)\s*=>\s*""([^""]+)""")
            .ToDictionary(match => match.Groups[1].Value, match => match.Groups[2].Value);
        Assert.Equal(uiLabels, apiLabels);
    }

    [Fact]
    public void Reservation_and_waitlist_statuses_match_database_constraints()
    {
        var initialMigration = ReadMigration("028_reservations_and_waitlist.sql");
        var paymentMigration = ReadMigration("153_booking_deposits_and_service_packages.sql");

        Assert.Equal(
            Enum.GetNames<ReservationStatus>(),
            ReadSqlValues(
                paymentMigration,
                @"ADD CONSTRAINT reservations_status_check\s+CHECK \(status IN \((?<values>[^)]*)\)\)"));
        Assert.Equal(
            Enum.GetNames<WaitlistStatus>(),
            ReadTableStatusValues(initialMigration, "waitlist_entries", "Waiting"));
    }

    [Fact]
    public void Storefront_effect_choices_match_validation_and_database_constraints()
    {
        var service = ReadSource("src/HospitalitySaaS.Application/Storefront/StorefrontSettingsService.cs");
        var migration = ReadMigration("136_storefront_preferences.sql");
        var ui = ReadSource("ui/src/pages/storefront/StorefrontSettingsPage.tsx");

        Assert.Equal(
            ReadAlternatives(service, @"ProductHoverEffect is not \((?<values>[^)]*)\)"),
            ReadSqlValues(migration, @"product_hover_effect IN \((?<values>[^)]*)\)"));
        Assert.Equal(
            ReadAlternatives(service, @"ProductTransition is not \((?<values>[^)]*)\)"),
            ReadSqlValues(migration, @"product_transition IN \((?<values>[^)]*)\)"));
        Assert.Equal(
            ReadUiOptions(ui, "Product hover effect"),
            ReadSqlValues(migration, @"product_hover_effect IN \((?<values>[^)]*)\)"));
        Assert.Equal(
            ReadUiOptions(ui, "Product transition"),
            ReadSqlValues(migration, @"product_transition IN \((?<values>[^)]*)\)"));
    }

    private static string[] ReadTableStatusValues(string migration, string tableName, string defaultStatus)
    {
        var table = Regex.Match(
            migration,
            $@"CREATE TABLE {Regex.Escape(tableName)}\s*\((?<definition>[\s\S]*?)\n\);",
            RegexOptions.IgnoreCase);
        Assert.True(table.Success, $"Table definition for {tableName} was not found.");
        return ReadSqlValues(
            table.Groups["definition"].Value,
            $@"status\s+TEXT NOT NULL DEFAULT '{Regex.Escape(defaultStatus)}'\s+CHECK \(status IN \((?<values>[^)]*)\)\)");
    }

    private static string[] ReadAlternatives(string source, string pattern)
    {
        var match = Regex.Match(source, pattern, RegexOptions.IgnoreCase);
        Assert.True(match.Success, $"Allowed-value expression was not found: {pattern}");
        return Regex.Matches(match.Groups["values"].Value, @"""([^""]+)""")
            .Select(value => value.Groups[1].Value)
            .ToArray();
    }

    private static string[] ReadSqlValues(string source, string pattern)
    {
        var match = Regex.Match(source, pattern, RegexOptions.IgnoreCase);
        Assert.True(match.Success, $"SQL value constraint was not found: {pattern}");
        return Regex.Matches(match.Groups["values"].Value, @"'([^']+)'")
            .Select(value => value.Groups[1].Value)
            .ToArray();
    }

    private static string[] ReadUiOptions(string source, string label)
    {
        var select = Regex.Match(
            source,
            $@"{Regex.Escape(label)}[\s\S]*?<select\b(?<options>[\s\S]*?)</select>",
            RegexOptions.IgnoreCase);
        Assert.True(select.Success, $"Select for '{label}' was not found.");
        return Regex.Matches(select.Groups["options"].Value, @"<option\s+value=""([^""]+)""")
            .Select(option => option.Groups[1].Value)
            .ToArray();
    }

    private static string ReadMigration(string filename) =>
        File.ReadAllText(Path.Combine(RepositoryRoot, "db", "migrations", filename));

    private static string ReadSource(string relativePath) =>
        File.ReadAllText(Path.Combine(RepositoryRoot, relativePath));

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "db", "migrations", "086_tenant_job_roles.sql")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException("Could not locate the repository root for contract synchronization tests.");
    }
}
