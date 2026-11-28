using System.Security.Cryptography;
using System.Text;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HospitalitySaaS.Application.Storefront;

public record CreateTeamInviteRequest(string? Label, string? InvitedEmail, int ExpiresInDays = 7);
public record TeamInviteCreated(Guid InviteId, string Token, DateTimeOffset ExpiresAt);
public record TeamInviteDto(Guid Id, string? Label, string? InvitedEmail, DateTimeOffset ExpiresAt, int? MaxUses, int CurrentUses, bool IsActive, DateTimeOffset CreatedAt);
public record TeamMemberDto(Guid AccountId, string Email, string? FirstName, string? LastName, string TeamRole, string Status, bool IsActive);
public record InviteOperationResult<T>(bool Success, string? Error, T? Value);

public record RedeemTeamInviteRequest(
    string Token, string Email, string? Phone, string FirstName, string LastName,
    bool AcceptedTerms, bool AcceptedPrivacy,
    bool EmailMarketingOptIn = false, bool SmsMarketingOptIn = false);

/// <summary>
/// Team-member self-registration for the tenant-scoped storefront.
///
/// An approved Team admin (CustomerAccount with TeamRole = Admin) creates
/// an invite; people who receive its link register themselves into the
/// SAME ContractEntity with no separate KYB, because the team as a whole
/// was already KYB-approved. Everything is tenant-scoped through the
/// request's resolved tenant (subdomain) — an invite token minted on one
/// tenant's storefront cannot be redeemed on another's, because every
/// lookup here filters on TenantId (plus RLS underneath).
///
/// Self-contained on purpose (see 060 migration header): touches only
/// storefront-owned tables, plus INSERTs one EntityMember row — the same
/// row shape CustomerAccountService.ApproveAsync already inserts for the
/// team admin.
/// </summary>
public class TeamInviteService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly TenantSessionCommandInterceptor _interceptor;
    private readonly CustomerRecoveryService _recovery;

    public TeamInviteService(AppDbContext db, ITenantContext tenantContext, TenantSessionCommandInterceptor interceptor, CustomerRecoveryService recovery)
    {
        _db = db;
        _tenantContext = tenantContext;
        _interceptor = interceptor;
        _recovery = recovery;
    }

    private Guid TenantId => _tenantContext.TenantId
        ?? throw new InvalidOperationException("No tenant resolved for this request.");

    private const string GenericInviteError = "This invite link is invalid, expired, or has already been used.";

    /// Loads the calling account and confirms it is an approved, active Team admin.
    private async Task<CustomerAccount?> LoadTeamAdminAsync(Guid accountId, CancellationToken ct)
    {
        var account = await _db.CustomerAccounts
            .FirstOrDefaultAsync(a => a.Id == accountId && a.TenantId == TenantId, ct);
        if (account is null) return null;
        if (account.EntityType != CustomerEntityType.Team) return null;
        if (account.TeamRole != "Admin") return null;
        if (account.Status != CustomerAccountStatus.Approved || !account.IsActive) return null;
        if (account.ContractEntityId is null) return null;
        return account;
    }

    public async Task<InviteOperationResult<TeamInviteCreated>> CreateInviteAsync(
        Guid adminAccountId, CreateTeamInviteRequest request, CancellationToken ct)
    {
        var admin = await LoadTeamAdminAsync(adminAccountId, ct);
        if (admin is null)
            return new(false, "Only an approved team administrator can invite members.", null);

        if (request.ExpiresInDays < 1 || request.ExpiresInDays > 30)
            return new(false, "Invites can be valid for 1 to 30 days.", null);
        if (string.IsNullOrWhiteSpace(request.InvitedEmail)
            || !System.Net.Mail.MailAddress.TryCreate(request.InvitedEmail.Trim(), out var parsedEmail)
            || !string.Equals(parsedEmail.Address, request.InvitedEmail.Trim(), StringComparison.OrdinalIgnoreCase))
            return new(false, "A valid member email is required for a one-time enrollment link.", null);
        var invitedEmail = request.InvitedEmail.Trim().ToLowerInvariant();
        if (await _db.CustomerAccounts.AnyAsync(account => account.TenantId == TenantId && account.Email == invitedEmail, ct))
            return new(false, "An account with this email already exists.", null);

        var now = DateTimeOffset.UtcNow;
        var rawToken = GenerateToken();
        var invite = new TeamMemberInvite
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            ContractEntityId = admin.ContractEntityId!.Value,
            CreatedByAccountId = admin.Id,
            TokenHash = HashToken(rawToken),
            InvitedEmail = invitedEmail,
            Label = request.Label?.Trim(),
            ExpiresAt = now.AddDays(request.ExpiresInDays),
            MaxUses = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };
        _db.TeamMemberInvites.Add(invite);
        await _db.SaveChangesAsync(ct);

        // The raw token leaves the server exactly once, here.
        return new(true, null, new TeamInviteCreated(invite.Id, rawToken, invite.ExpiresAt));
    }

    public async Task<InviteOperationResult<List<TeamInviteDto>>> ListInvitesAsync(Guid adminAccountId, CancellationToken ct)
    {
        var admin = await LoadTeamAdminAsync(adminAccountId, ct);
        if (admin is null) return new(false, "Only an approved team administrator can view invites.", null);

        var items = await _db.TeamMemberInvites
            .Where(i => i.TenantId == TenantId && i.ContractEntityId == admin.ContractEntityId)
            .OrderByDescending(i => i.CreatedAt)
            .Select(i => new TeamInviteDto(i.Id, i.Label, i.InvitedEmail, i.ExpiresAt, i.MaxUses, i.CurrentUses, i.IsActive, i.CreatedAt))
            .ToListAsync(ct);
        return new(true, null, items);
    }

    public async Task<InviteOperationResult<bool>> RevokeInviteAsync(Guid adminAccountId, Guid inviteId, CancellationToken ct)
    {
        var admin = await LoadTeamAdminAsync(adminAccountId, ct);
        if (admin is null) return new(false, "Only an approved team administrator can revoke invites.", false);

        var invite = await _db.TeamMemberInvites.FirstOrDefaultAsync(
            i => i.Id == inviteId && i.TenantId == TenantId && i.ContractEntityId == admin.ContractEntityId, ct);
        if (invite is null) return new(false, "Invite not found.", false);

        invite.IsActive = false;
        invite.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return new(true, null, true);
    }

    public async Task<InviteOperationResult<List<TeamMemberDto>>> ListMembersAsync(Guid adminAccountId, CancellationToken ct)
    {
        var admin = await LoadTeamAdminAsync(adminAccountId, ct);
        if (admin is null) return new(false, "Only an approved team administrator can view members.", null);

        var items = await _db.CustomerAccounts
            .Where(a => a.TenantId == TenantId && a.ContractEntityId == admin.ContractEntityId)
            .OrderBy(a => a.CreatedAt)
            .Select(a => new TeamMemberDto(a.Id, a.Email, a.FirstName ?? a.AdminName, a.LastName, a.TeamRole, a.Status.ToString(), a.IsActive))
            .ToListAsync(ct);
        return new(true, null, items);
    }

    /// <summary>
    /// Anonymous. Atomically consumes one use of the invite and creates the
    /// member's EntityMember + an already-Approved Team CustomerAccount in
    /// one transaction, so a failure at any step (duplicate email, admin
    /// since deactivated, DB error) rolls the use back too.
    /// </summary>
    public async Task<RegistrationResult> RedeemAsync(RedeemTeamInviteRequest request, CancellationToken ct)
    {
        if (!request.AcceptedTerms || !request.AcceptedPrivacy)
            return new RegistrationResult(false, "Terms and privacy policy must be accepted.", null);
        if (request.SmsMarketingOptIn && string.IsNullOrWhiteSpace(request.Phone))
            return new RegistrationResult(false, "A phone number is required to opt in to SMS marketing.", null);
        if (string.IsNullOrWhiteSpace(request.Token) || string.IsNullOrWhiteSpace(request.Email))
            return new RegistrationResult(false, GenericInviteError, null);

        var email = request.Email.Trim().ToLowerInvariant();
        var tokenHash = HashToken(request.Token.Trim());

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            // Atomic claim: the WHERE clause is the whole validation, so two
            // concurrent redeems of a max_uses=1 invite cannot both succeed.
            var claimed = await _db.Database.ExecuteSqlInterpolatedAsync($@"
                UPDATE team_member_invites
                   SET current_uses = current_uses + 1,
                       is_active = CASE
                           WHEN max_uses IS NOT NULL AND current_uses + 1 >= max_uses THEN false
                           ELSE is_active
                       END,
                       updated_at = NOW()
                 WHERE token_hash = {tokenHash}
                   AND tenant_id = {TenantId}
                   AND is_active
                   AND expires_at > NOW()
                   AND (max_uses IS NULL OR current_uses < max_uses)
                   AND (invited_email IS NULL OR invited_email = {email})", ct);
            if (claimed == 0)
            {
                await transaction.RollbackAsync(ct);
                return new RegistrationResult(false, GenericInviteError, null);
            }

            var invite = await _db.TeamMemberInvites
                .AsNoTracking()
                .FirstAsync(i => i.TokenHash == tokenHash && i.TenantId == TenantId, ct);

            var admin = await LoadTeamAdminAsync(invite.CreatedByAccountId, ct);
            var entityActive = admin is not null && await _db.ContractEntities
                .AnyAsync(c => c.Id == invite.ContractEntityId && c.TenantId == TenantId && c.Status == "ACTIVE", ct);
            if (admin is null || !entityActive)
            {
                // The team (or the admin who issued this) is no longer in good standing.
                await transaction.RollbackAsync(ct);
                return new RegistrationResult(false, GenericInviteError, null);
            }

            if (await _db.CustomerAccounts.AnyAsync(a => a.TenantId == TenantId && a.Email == email, ct))
            {
                await transaction.RollbackAsync(ct);
                return new RegistrationResult(false, "An account with this email already exists. Try logging in instead.", null);
            }

            var now = DateTimeOffset.UtcNow;
            var member = new EntityMember
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                ContractEntityId = invite.ContractEntityId,
                FirstName = request.FirstName.Trim(),
                LastName = request.LastName.Trim(),
                Email = email,
                Phone = request.Phone,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now,
            };
            var account = new CustomerAccount
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                ContractEntityId = invite.ContractEntityId,
                EntityMemberId = member.Id,
                EntityType = CustomerEntityType.Team,
                TeamKind = admin.TeamKind,
                TeamName = admin.TeamName,
                TeamRole = "Member",
                Email = email,
                Phone = request.Phone,
                EmailMarketingOptIn = request.EmailMarketingOptIn,
                EmailMarketingConsentAt = request.EmailMarketingOptIn ? now : null,
                EmailMarketingConsentSource = request.EmailMarketingOptIn ? "TeamInviteRegistration" : null,
                SmsMarketingOptIn = request.SmsMarketingOptIn,
                SmsMarketingConsentAt = request.SmsMarketingOptIn ? now : null,
                SmsMarketingConsentSource = request.SmsMarketingOptIn ? "TeamInviteRegistration" : null,
                FirstName = member.FirstName,
                LastName = member.LastName,
                // Team members authenticate with email codes after proving
                // mailbox ownership through the verification link.
                PasswordHash = null,
                MustChangePassword = false,
                Status = CustomerAccountStatus.Approved,
                ApprovedAt = now,
                TermsAcceptedAt = now,
                PrivacyAcceptedAt = now,
                IsActive = true,
                Metadata = new Dictionary<string, object> { ["joinedViaInvite"] = invite.Id.ToString() },
                CreatedAt = now,
                UpdatedAt = now,
            };
            _db.EntityMembers.Add(member);
            _db.CustomerAccounts.Add(account);

            // Two INSERTs batched in one SaveChanges: same RLS GUC workaround
            // CustomerAccountService.ApproveAsync uses (see its comments).
            var conn = _db.Database.GetDbConnection();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText =
                    $"SET LOCAL app.current_tenant_id = '{TenantId:D}';\n" +
                    $"SET LOCAL app.current_user_id = '{account.Id:D}';\n" +
                    $"SET LOCAL app.correlation_id = '{Guid.NewGuid():D}';\n" +
                    $"SET LOCAL app.request_id = '{Guid.NewGuid():D}';\n";
                await cmd.ExecuteNonQueryAsync(ct);
            }
            _interceptor.SkipPrependForNextCommand();
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            // The member picked their own password, so the mailbox is not
            // yet proven theirs: login stays blocked until they click this.
            // A delivery failure must not undo the (committed) join — they
            // can request another link from the login page.
            try { await _recovery.SendVerificationEmailAsync(account, ct); } catch { /* resend available */ }
            return new RegistrationResult(true, null, account.Id);
        }
        catch (DbUpdateException)
        {
            // e.g. UNIQUE (tenant_id, email) lost a race with another redeem.
            await transaction.RollbackAsync(ct);
            return new RegistrationResult(false, "Could not create this account. If you already registered, try logging in.", null);
        }
        catch
        {
            await transaction.RollbackAsync(ct);
            throw;
        }
    }

    private static string GenerateToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static string HashToken(string rawToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));
}
