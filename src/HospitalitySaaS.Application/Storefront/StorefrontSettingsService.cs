using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Storefront;

public record StorefrontSettingsDto(
    string? Tagline, string? Description, string? LogoUrl, string? PrimaryColor,
    string? ContactPhone, string? ContactEmail, string? Address, string? OpeningHours,
    decimal MinOrderAmount, bool OrderingPaused, string? PausedMessage,
    string? ShopName = null, string? TermsAndConditions = null, string? PrivacyPolicy = null,
    string? WallpaperUrl = null, string ProductHoverEffect = "lift",
    string? StorefrontSlug = null, string? BannerImageUrl = null,
    string? HeaderContent = null, string? FooterContent = null,
    string ProductTransition = "smooth", StorefrontPageBuilderDto? PageBuilder = null);

public sealed record StorefrontPageBuilderDto(
    int Version, IReadOnlyList<StorefrontPageSectionDto> Sections);

public sealed record StorefrontPageSectionDto(
    string Id, string Name, bool Visible, IReadOnlyList<StorefrontPageBlockDto> Blocks);

public sealed record StorefrontPageBlockDto(
    string Id, string Type, int Column, int Row, int ColumnSpan, int RowSpan,
    string? Title = null, string? Text = null, string? ImageUrl = null,
    string? ButtonLabel = null, string? ButtonUrl = null, string? ProductCategory = null);

public record SettingsResult(bool Success, string? Error);

/// <summary>
/// Branding + ordering switches for a tenant's storefront (063).
/// Read is public (the storefront needs it before login); write is staff
/// (Owner/Manager) via StorefrontSettingsController. Inputs are validated
/// here as well as by DB CHECK constraints: the logo must be an https URL
/// (never a data: or javascript: URI) and the colour a plain #rrggbb, since
/// both end up in the public page.
/// </summary>
public class StorefrontSettingsService
{
    private static readonly Regex Hex = new("^#[0-9a-fA-F]{6}$", RegexOptions.Compiled);
    private static readonly Regex Slug = new("^[a-z0-9]+(?:-[a-z0-9]+)*$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions PageBuilderJsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> ReservedSlugs = new(StringComparer.OrdinalIgnoreCase)
    {
        "terms", "privacy", "register", "login", "join", "forgot-password",
        "reset-password", "verify-email", "team", "orders", "reservations",
        "communications", "marketplace"
    };

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;

    public StorefrontSettingsService(AppDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    private Guid TenantId => _tenantContext.TenantId
        ?? throw new InvalidOperationException("No tenant resolved for this request.");

    public async Task<StorefrontSettingsDto> GetAsync(CancellationToken ct)
    {
        var s = await _db.StorefrontSettings.AsNoTracking().FirstOrDefaultAsync(x => x.TenantId == TenantId, ct);
        return s is null ? Defaults : ToDto(s);
    }

    public static StorefrontSettingsDto Defaults { get; } =
        new(null, null, null, null, null, null, null, null, 0m, false, null);

    public async Task<SettingsResult> UpsertAsync(StorefrontSettingsDto dto, CancellationToken ct)
    {
        var error = Validate(dto);
        if (error is not null) return new SettingsResult(false, error);

        var s = await _db.StorefrontSettings.FirstOrDefaultAsync(x => x.TenantId == TenantId, ct);
        var isNew = s is null;
        s ??= new StorefrontSettings { TenantId = TenantId };

        s.StorefrontSlug = Clean(dto.StorefrontSlug)?.ToLowerInvariant();
        s.Tagline = Clean(dto.Tagline);
        s.ShopName = Clean(dto.ShopName);
        s.Description = Clean(dto.Description);
        s.HeaderContent = Clean(dto.HeaderContent);
        s.FooterContent = Clean(dto.FooterContent);
        s.LogoUrl = Clean(dto.LogoUrl);
        s.BannerImageUrl = Clean(dto.BannerImageUrl);
        s.PrimaryColor = Clean(dto.PrimaryColor);
        s.WallpaperUrl = Clean(dto.WallpaperUrl);
        s.ProductHoverEffect = dto.ProductHoverEffect;
        s.ProductTransition = dto.ProductTransition;
        if (dto.PageBuilder is not null)
            s.PageBuilderJson = JsonSerializer.Serialize(dto.PageBuilder, PageBuilderJsonOptions);
        s.TermsAndConditions = Clean(dto.TermsAndConditions);
        s.PrivacyPolicy = Clean(dto.PrivacyPolicy);
        s.ContactPhone = Clean(dto.ContactPhone);
        s.ContactEmail = Clean(dto.ContactEmail);
        s.Address = Clean(dto.Address);
        s.OpeningHours = Clean(dto.OpeningHours);
        s.MinOrderAmount = dto.MinOrderAmount;
        s.OrderingPaused = dto.OrderingPaused;
        s.PausedMessage = Clean(dto.PausedMessage);
        s.UpdatedAt = DateTimeOffset.UtcNow;

        if (isNew) _db.StorefrontSettings.Add(s);
        await _db.SaveChangesAsync(ct);
        return new SettingsResult(true, null);
    }

    private static string? Validate(StorefrontSettingsDto d)
    {
        if (d.PrimaryColor is { Length: > 0 } c && !Hex.IsMatch(c)) return "Colour must look like #1a2b3c.";
        if (!IsSafeImageUrl(d.LogoUrl))
            return "Logo must use an https:// link or a same-site uploaded image.";
        if (!IsSafeImageUrl(d.BannerImageUrl))
            return "Banner image must use an https:// link or a same-site uploaded image.";
        if (!IsSafeImageUrl(d.WallpaperUrl))
            return "Wallpaper must use an https:// link or a same-site uploaded image.";
        if (d.ProductHoverEffect is not ("none" or "lift" or "reveal" or "scale" or "glow"))
            return "Choose a supported product hover effect.";
        if (d.ProductTransition is not ("none" or "fast" or "smooth" or "slow"))
            return "Choose a supported product transition.";
        if (d.MinOrderAmount < 0 || d.MinOrderAmount > 1_000_000) return "Minimum order must be between 0 and 1,000,000.";
        var slug = Clean(d.StorefrontSlug)?.ToLowerInvariant();
        if (slug is { Length: > 80 } || (slug is not null && (!Slug.IsMatch(slug) || ReservedSlugs.Contains(slug))))
            return "Storefront slug can contain lowercase letters, numbers, and single hyphens, and cannot use a reserved storefront page name.";
        if (d.Tagline?.Length > 160) return "Tagline is limited to 160 characters.";
        if (d.ShopName?.Length > 120) return "Shop name is limited to 120 characters.";
        if (d.Description?.Length > 2000) return "Description is limited to 2000 characters.";
        if (d.HeaderContent?.Length > 1000 || d.FooterContent?.Length > 4000)
            return "Header content is limited to 1000 characters and footer content to 4000 characters.";
        if (d.TermsAndConditions?.Length > 12000 || d.PrivacyPolicy?.Length > 12000)
            return "Terms and privacy text are limited to 12000 characters each.";
        if (d.ContactPhone?.Length > 32 || d.ContactEmail?.Length > 254 || d.Address?.Length > 300 ||
            d.OpeningHours?.Length > 500 || d.PausedMessage?.Length > 300) return "One of the fields is too long.";
        var pageBuilderError = ValidatePageBuilder(d.PageBuilder);
        if (pageBuilderError is not null) return pageBuilderError;
        return null;
    }

    private static string? ValidatePageBuilder(StorefrontPageBuilderDto? page)
    {
        if (page is null)
            return null;
        if (page.Version != 1 || page.Sections is null || page.Sections.Count > 20)
            return "The storefront layout must use version 1 and contain no more than 20 sections.";

        var sectionIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var section in page.Sections)
        {
            if (section is null)
                return "Storefront sections cannot be empty.";
            if (string.IsNullOrWhiteSpace(section.Id) || section.Id.Length > 80 || !sectionIds.Add(section.Id))
                return "Each storefront section needs a unique identifier.";
            if (string.IsNullOrWhiteSpace(section.Name) || section.Name.Length > 100)
                return "Section names must contain 1 to 100 characters.";
            if (section.Blocks is null || section.Blocks.Count > 20)
                return "Each storefront section can contain no more than 20 blocks.";

            var blockIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var block in section.Blocks)
            {
                if (block is null)
                    return "Storefront blocks cannot be empty.";
                if (string.IsNullOrWhiteSpace(block.Id) || block.Id.Length > 80 || !blockIds.Add(block.Id))
                    return "Each storefront block needs a unique identifier within its section.";
                if (block.Type is not ("hero" or "text" or "image" or "menu" or "cta"))
                    return "Choose a supported storefront block type.";
                if (block.Column is < 0 or > 11 || block.Row < 0
                    || block.ColumnSpan is < 1 or > 12 || block.RowSpan is < 1 or > 20
                    || block.Column + block.ColumnSpan > 12
                    || block.Row + block.RowSpan > 20)
                    return "Storefront block placement is outside the supported 12-column, 20-row layout.";
                if (block.Title?.Length > 200 || block.Text?.Length > 2000
                    || block.ButtonLabel?.Length > 80 || block.ProductCategory?.Length > 100)
                    return "Storefront block content exceeds its supported length.";
                if (!IsSafeImageUrl(block.ImageUrl))
                    return "Block images must use an https:// link or a same-site uploaded image.";
                if (!IsSafePageUrl(block.ButtonUrl))
                    return "Block links must use an https:// link or a same-site path.";
            }
        }

        var json = JsonSerializer.Serialize(page, PageBuilderJsonOptions);
        if (Encoding.UTF8.GetByteCount(json) > 100_000)
            return "The storefront layout exceeds the supported size.";
        return null;
    }

    private static bool IsSafePageUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;
        if (value.StartsWith("#", StringComparison.Ordinal))
            return value.Length > 1 && value[1..].All(character =>
                char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri))
            return uri.Scheme == Uri.UriSchemeHttps;
        return value.StartsWith("/", StringComparison.Ordinal)
            && !value.StartsWith("//", StringComparison.Ordinal)
            && !value.Contains('\\')
            && !value.Any(char.IsWhiteSpace);
    }

    private static string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

    private static bool IsSafeImageUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;
        if (value.Length > 500) return false;
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri))
            return uri.Scheme == Uri.UriSchemeHttps;
        return value.StartsWith("/", StringComparison.Ordinal)
            && !value.StartsWith("//", StringComparison.Ordinal)
            && !value.Contains('\\')
            && !value.Any(char.IsWhiteSpace);
    }

    private static StorefrontSettingsDto ToDto(StorefrontSettings s) => new(
        s.Tagline, s.Description, s.LogoUrl, s.PrimaryColor, s.ContactPhone, s.ContactEmail,
        s.Address, s.OpeningHours, s.MinOrderAmount, s.OrderingPaused, s.PausedMessage,
        s.ShopName, s.TermsAndConditions, s.PrivacyPolicy, s.WallpaperUrl, s.ProductHoverEffect,
        s.StorefrontSlug, s.BannerImageUrl, s.HeaderContent, s.FooterContent, s.ProductTransition,
        DeserializePageBuilder(s.PageBuilderJson));

    private static StorefrontPageBuilderDto? DeserializePageBuilder(string? json) =>
        string.IsNullOrWhiteSpace(json)
            ? null
            : JsonSerializer.Deserialize<StorefrontPageBuilderDto>(json, PageBuilderJsonOptions)
                ?? throw new InvalidOperationException("Stored storefront page-builder data is invalid.");
}
