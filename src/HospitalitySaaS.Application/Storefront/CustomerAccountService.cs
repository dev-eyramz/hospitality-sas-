using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using HospitalitySaaS.Application.Files;
using HospitalitySaaS.Domain.Entities;
using HospitalitySaaS.Infrastructure.Notifications;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

namespace HospitalitySaaS.Application.Storefront;

public record RegisterIndividualRequest(
    string Email, string? Phone, string FirstName, string LastName,
    Dictionary<string, object>? KycData, bool AcceptedTerms, bool AcceptedPrivacy,
    bool EmailMarketingOptIn = false, bool SmsMarketingOptIn = false);

public record RegisterTeamRequest(
    string Email, string? Phone, string TeamName, string AdminName, CustomerTeamKind TeamKind,
    Dictionary<string, object>? KybData, bool AcceptedTerms, bool AcceptedPrivacy,
    bool EmailMarketingOptIn = false, bool SmsMarketingOptIn = false);

public record RegistrationResult(bool Success, string? Error, Guid? CustomerAccountId);
public record ApprovalResult(bool Success, string? Error);

public record CustomerLoginRequest(string Email, string Password, string? DeviceInfo, string? IpAddress);
public record CustomerLoginResult(bool Success, string? Error, string? Token, DateTimeOffset? ExpiresAt, string? RefreshToken, bool MustChangePassword);
public record CustomerRefreshResult(bool Success, string? Error, string? Token, DateTimeOffset? ExpiresAt, string? RefreshToken);
public record CustomerMarketingPreferences(
    bool EmailMarketingOptIn, DateTimeOffset? EmailMarketingConsentAt,
    bool SmsMarketingOptIn, DateTimeOffset? SmsMarketingConsentAt, bool CanUseSms);

/// <summary>
/// Registration -> tenant-admin KYC/KYB review -> approval -> credential
/// issuance -> forced first-login password change -> ordinary login, for
/// the tenant-scoped storefront. See 058_storefront_customer_accounts.sql
/// for the schema rationale and PHASE3_STOREFRONT_NOTES.md for why this
/// is a second, deliberately separate auth/token stack from AuthService
/// (which is for tenant staff/admins, a different subject type).
///
/// Every method here operates within whatever tenant
/// TenantResolutionMiddleware already resolved from the request's Host
/// header (subdomain) — there is no tenant parameter anywhere in this
/// class, by design: a storefront customer's registration/login is
/// scoped to the one tenant whose URL they're on, full stop.
/// </summary>
public class CustomerAccountService
{
    private readonly AppDbContext _db;
    private readonly TenantStorageQuotaService _storageQuota;
    private readonly ITenantContext _tenantContext;
    private readonly IConfiguration _config;
    private readonly IEmailSenderFactory _emailSenderFactory;
    private readonly TenantSessionCommandInterceptor _interceptor;
    private readonly ILogger<CustomerAccountService> _logger;

    public CustomerAccountService(
        AppDbContext db, TenantStorageQuotaService storageQuota, ITenantContext tenantContext, IConfiguration config,
        IEmailSenderFactory emailSenderFactory,
        TenantSessionCommandInterceptor interceptor, ILogger<CustomerAccountService> logger)
    {
        _db = db;
        _storageQuota = storageQuota;
        _tenantContext = tenantContext;
        _config = config;
        _emailSenderFactory = emailSenderFactory;
        _interceptor = interceptor;
        _logger = logger;
    }

    private Guid TenantId => _tenantContext.TenantId
        ?? throw new InvalidOperationException("No tenant resolved for this request.");

    public async Task<RegistrationResult> RegisterIndividualAsync(RegisterIndividualRequest request, CancellationToken ct)
    {
        if (!request.AcceptedTerms || !request.AcceptedPrivacy)
            return new RegistrationResult(false, "Terms and privacy policy must be accepted.", null);
        if (request.SmsMarketingOptIn && string.IsNullOrWhiteSpace(request.Phone))
            return new RegistrationResult(false, "A phone number is required to opt in to SMS marketing.", null);

        var account = await UpsertPendingAsync(
            request.Email, request.Phone,
            entityType: CustomerEntityType.Individual, teamKind: null,
            firstName: request.FirstName, lastName: request.LastName,
            teamName: null, adminName: null,
            kycKybData: request.KycData,
            emailMarketingOptIn: request.EmailMarketingOptIn,
            smsMarketingOptIn: request.SmsMarketingOptIn,
            ct: ct);

        if (account is null)
            return new RegistrationResult(false, "An account with this email already exists or is pending review.", null);

        return new RegistrationResult(true, null, account.Id);
    }

    public async Task<RegistrationResult> RegisterTeamAsync(RegisterTeamRequest request, CancellationToken ct)
    {
        if (!request.AcceptedTerms || !request.AcceptedPrivacy)
            return new RegistrationResult(false, "Terms and privacy policy must be accepted.", null);
        if (request.SmsMarketingOptIn && string.IsNullOrWhiteSpace(request.Phone))
            return new RegistrationResult(false, "A phone number is required to opt in to SMS marketing.", null);

        var account = await UpsertPendingAsync(
            request.Email, request.Phone,
            entityType: CustomerEntityType.Team, teamKind: request.TeamKind,
            firstName: null, lastName: null,
            teamName: request.TeamName, adminName: request.AdminName,
            kycKybData: request.KybData,
            emailMarketingOptIn: request.EmailMarketingOptIn,
            smsMarketingOptIn: request.SmsMarketingOptIn,
            ct: ct);

        if (account is null)
            return new RegistrationResult(false, "An account with this email already exists or is pending review.", null);

        return new RegistrationResult(true, null, account.Id);
    }

    /// <summary>
    /// Shared by both entity-type registration paths. A re-application
    /// after a prior rejection UPDATEs the existing row (fresh KYC/KYB
    /// data, back to PendingApproval) rather than inserting a second
    /// one — the (tenant_id, email) unique index means a second insert
    /// would fail anyway, but this also means the applicant doesn't
    /// lose their history of a prior rejection reason for the admin
    /// reviewing it again. Returns null (not an exception) for the
    /// "already exists and not rejected" case since that's an ordinary,
    /// expected user-facing outcome, not a server error.
    /// </summary>
    private async Task<CustomerAccount?> UpsertPendingAsync(
        string email, string? phone, CustomerEntityType entityType, CustomerTeamKind? teamKind,
        string? firstName, string? lastName, string? teamName, string? adminName,
        Dictionary<string, object>? kycKybData, bool emailMarketingOptIn,
        bool smsMarketingOptIn, CancellationToken ct)
    {
        var normalizedEmail = email.Trim().ToLowerInvariant();
        var existing = await _db.CustomerAccounts
            .FirstOrDefaultAsync(a => a.TenantId == TenantId && a.Email == normalizedEmail, ct);

        if (existing is not null && existing.Status != CustomerAccountStatus.Rejected)
            return null;

        var now = DateTimeOffset.UtcNow;
        if (existing is not null)
        {
            existing.EntityType = entityType;
            existing.TeamKind = teamKind;
            existing.Phone = phone;
            existing.FirstName = firstName;
            existing.LastName = lastName;
            existing.TeamName = teamName;
            existing.AdminName = adminName;
            existing.KycKybData = kycKybData;
            existing.Status = CustomerAccountStatus.PendingApproval;
            existing.RejectedReason = null;
            existing.TermsAcceptedAt = now;
            existing.PrivacyAcceptedAt = now;
            SetMarketingConsent(existing, emailMarketingOptIn, smsMarketingOptIn, now);
            existing.UpdatedAt = now;
            await _db.SaveChangesAsync(ct);
            return existing;
        }

        var account = new CustomerAccount
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            EntityType = entityType,
            TeamKind = teamKind,
            Email = normalizedEmail,
            Phone = phone,
            FirstName = firstName,
            LastName = lastName,
            TeamName = teamName,
            AdminName = adminName,
            KycKybData = kycKybData,
            Status = CustomerAccountStatus.PendingApproval,
            MustChangePassword = true,
            TermsAcceptedAt = now,
            PrivacyAcceptedAt = now,
            CreatedAt = now,
            UpdatedAt = now,
        };
        SetMarketingConsent(account, emailMarketingOptIn, smsMarketingOptIn, now);
        _db.CustomerAccounts.Add(account);
        await _db.SaveChangesAsync(ct);
        return account;
    }

    private static void SetMarketingConsent(
        CustomerAccount account, bool emailOptIn, bool smsOptIn, DateTimeOffset now)
    {
        account.EmailMarketingOptIn = emailOptIn;
        account.EmailMarketingConsentAt = emailOptIn ? now : null;
        account.EmailMarketingConsentSource = emailOptIn ? "StorefrontRegistration" : null;
        account.SmsMarketingOptIn = smsOptIn;
        account.SmsMarketingConsentAt = smsOptIn ? now : null;
        account.SmsMarketingConsentSource = smsOptIn ? "StorefrontRegistration" : null;
    }

    public async Task<RegistrationResult> AttachDocumentAsync(Guid customerAccountId, Guid fileUploadId, string documentType, CancellationToken ct)
    {
        var account = await _db.CustomerAccounts.FirstOrDefaultAsync(a => a.Id == customerAccountId && a.TenantId == TenantId, ct);
        if (account is null) return new RegistrationResult(false, "Registration not found.", null);
        if (account.Status != CustomerAccountStatus.PendingApproval)
            return new RegistrationResult(false, "Documents can only be attached to a pending registration.", null);

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        await _storageQuota.AcquireTenantWriteLockAsync(TenantId, ct);

        // This endpoint is [AllowAnonymous] (an applicant isn't logged
        // in yet — that's the whole point of KYC/KYB review), so the
        // only things standing between "attach my own ID photo" and
        // "attach an arbitrary file_upload_id belonging to someone
        // else" are these two checks:
        var fileUpload = await _db.Set<FileUpload>().FirstOrDefaultAsync(f => f.Id == fileUploadId, ct);
        if (fileUpload is null || fileUpload.TenantId != TenantId)
            return new RegistrationResult(false, "File not found.", null);

        // A file already attached to a DIFFERENT registration can't be
        // re-attached here — otherwise a caller who merely guesses or
        // observes another applicant's file_upload_id could splice it
        // into their own KYC/KYB submission. Re-attaching to the SAME
        // registration (e.g. a retried request) is fine and idempotent.
        var alreadyAttachedElsewhere = await _db.CustomerAccountDocuments
            .AnyAsync(d => d.FileUploadId == fileUploadId && d.CustomerAccountId != customerAccountId, ct);
        if (alreadyAttachedElsewhere)
            return new RegistrationResult(false, "This file is already attached to a different registration.", null);

        _db.CustomerAccountDocuments.Add(new CustomerAccountDocument
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            CustomerAccountId = customerAccountId,
            FileUploadId = fileUploadId,
            DocumentType = documentType,
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new RegistrationResult(true, null, customerAccountId);
    }

    /// <summary>
    /// Tenant-admin action: reviews the KYC/KYB submission and approves
    /// it. For Team, provisions the ContractEntity (Institution ->
    /// Corporate, Group -> Family) and an EntityMember for the
    /// registrant as that entity's admin — reusing 055's existing
    /// meal-booking/credit-ledger machinery rather than building a
    /// parallel one. Generates a temporary password and emails/texts it
    /// together with the storefront login URL (the tenant's subdomain
    /// for Individual; per the product spec, the URL is only sent for
    /// Team/Institution since the individual customer is already on
    /// that URL when they registered).
    /// </summary>
    public async Task<ApprovalResult> ApproveAsync(Guid customerAccountId, Guid approvedByUserId, CancellationToken ct)
    {
        // Production-readiness fix: the status check used to happen
        // outside any lock, so two concurrent approve calls on the
        // same pending registration (double-click, a retried request)
        // could both read PendingApproval, both pass the check, and
        // each provision its OWN ContractEntity for the same Team
        // application. The transaction now starts here, and the first
        // read takes a row lock (`FOR UPDATE`) via raw SQL so the
        // interceptor still prepends the tenant GUC (SkipPrependForNextCommand
        // isn't set yet at this point) — a second concurrent caller
        // blocks on this SELECT until the first transaction commits,
        // then sees the now-Approved status and exits cleanly instead
        // of double-provisioning.
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        CustomerAccount? account;
        try
        {
            account = await _db.CustomerAccounts
                .FromSqlInterpolated($"SELECT * FROM customer_accounts WHERE id = {customerAccountId} AND tenant_id = {TenantId} FOR UPDATE")
                .FirstOrDefaultAsync(ct);

            if (account is null)
            {
                await transaction.RollbackAsync(ct);
                return new ApprovalResult(false, "Registration not found.");
            }
            if (account.Status != CustomerAccountStatus.PendingApproval)
            {
                await transaction.RollbackAsync(ct);
                return new ApprovalResult(false, $"Registration is {account.Status}, not pending.");
            }
        }
        catch
        {
            await transaction.RollbackAsync(ct);
            throw;
        }
        // Both early-exit branches above return before reaching here,
        // so `account` is always non-null below — this just keeps the
        // compiler's nullable flow analysis (which can't see across
        // the try/catch boundary) as honest as the runtime guarantee.
        if (account is null) return new ApprovalResult(false, "Registration not found.");

        var now = DateTimeOffset.UtcNow;
        var tempPassword = GenerateTemporaryPassword();

        if (account.EntityType == CustomerEntityType.Team)
        {
            var contractEntity = new ContractEntity
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                Name = account.TeamName ?? "Unnamed Team",
                EntityType = account.TeamKind == CustomerTeamKind.Institution
                    ? ContractEntityType.Corporate
                    : ContractEntityType.Family,
                AdminName = account.AdminName,
                AdminEmail = account.Email,
                AdminPhone = account.Phone,
                Status = "ACTIVE",
                CreatedAt = now,
                UpdatedAt = now,
            };
            _db.ContractEntities.Add(contractEntity);

            var entityMember = new EntityMember
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                ContractEntityId = contractEntity.Id,
                FirstName = account.AdminName ?? account.TeamName ?? "Admin",
                LastName = string.Empty,
                Email = account.Email,
                Phone = account.Phone,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now,
            };
            _db.EntityMembers.Add(entityMember);

            account.ContractEntityId = contractEntity.Id;
            account.EntityMemberId = entityMember.Id;
        }

        account.PasswordHash = BCrypt.Net.BCrypt.HashPassword(tempPassword);
        account.MustChangePassword = true;
        account.Status = CustomerAccountStatus.Approved;
        account.ApprovedBy = approvedByUserId;
        account.ApprovedAt = now;
        account.UpdatedAt = now;

        // Same RLS-under-multi-statement-SaveChanges workaround as
        // AuthService.IssueTokensForCompletedLoginAsync — this save can
        // batch an INSERT (ContractEntity/EntityMember) with an UPDATE
        // (this account row), which the interceptor's per-command SET
        // LOCAL prepend doesn't survive under Npgsql's extended query
        // protocol. Reuses the SAME transaction opened above for the
        // row-locking read (opening a second one here would throw —
        // Npgsql doesn't support nested transactions on one connection).
        try
        {
            var conn = _db.Database.GetDbConnection();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText =
                    $"SET LOCAL app.current_tenant_id = '{TenantId:D}';\n" +
                    $"SET LOCAL app.current_user_id = '{approvedByUserId:D}';\n" +
                    $"SET LOCAL app.correlation_id = '{Guid.NewGuid():D}';\n" +
                    $"SET LOCAL app.request_id = '{Guid.NewGuid():D}';\n";
                await cmd.ExecuteNonQueryAsync(ct);
            }
            _interceptor.SkipPrependForNextCommand();
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch
        {
            await transaction.RollbackAsync(ct);
            throw;
        }

        // Credential delivery happens after commit — the approval
        // itself is already durable at this point, so a downstream
        // email/SMS hiccup doesn't roll back a real approval decision
        // (same posture as the original design; see SendCredentialsAsync).
        await SendCredentialsAsync(account, tempPassword, ct);

        account.CredentialsSentAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);

        return new ApprovalResult(true, null);
    }

    public async Task<ApprovalResult> RejectAsync(Guid customerAccountId, string reason, CancellationToken ct)
    {
        // Same row-lock reasoning as ApproveAsync: without it, a
        // reject racing an approve (or two reject clicks) could both
        // read PendingApproval before either writes. This is a single
        // UPDATE with no INSERT batched alongside it, so — unlike
        // ApproveAsync — it doesn't need the SkipPrependForNextCommand
        // workaround; the interceptor's normal per-command GUC prepend
        // covers both the locking SELECT and the subsequent UPDATE.
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        CustomerAccount? account;
        try
        {
            account = await _db.CustomerAccounts
                .FromSqlInterpolated($"SELECT * FROM customer_accounts WHERE id = {customerAccountId} AND tenant_id = {TenantId} FOR UPDATE")
                .FirstOrDefaultAsync(ct);

            if (account is null)
            {
                await transaction.RollbackAsync(ct);
                return new ApprovalResult(false, "Registration not found.");
            }
            if (account.Status != CustomerAccountStatus.PendingApproval)
            {
                await transaction.RollbackAsync(ct);
                return new ApprovalResult(false, $"Registration is {account.Status}, not pending.");
            }

            account.Status = CustomerAccountStatus.Rejected;
            account.RejectedReason = reason;
            account.UpdatedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch
        {
            await transaction.RollbackAsync(ct);
            throw;
        }

        return new ApprovalResult(true, null);
    }

    private async Task SendCredentialsAsync(CustomerAccount account, string tempPassword, CancellationToken ct)
    {
        // Per product spec: the login URL is only sent for
        // Institution/Team accounts (an individual is, by definition,
        // already standing on the tenant's storefront URL when they
        // register — there's nothing new to hand them).
        var loginUrl = account.EntityType == CustomerEntityType.Team && _tenantContext.Subdomain is not null
            ? $"https://{_tenantContext.Subdomain}.hospitality-sas.com/login"
            : null;

        var displayName = account.EntityType == CustomerEntityType.Individual
            ? account.FirstName
            : account.AdminName ?? account.TeamName;

        var body = $"Hi {displayName},\n\n" +
            "Your registration has been approved. Your login details:\n\n" +
            $"Email: {account.Email}\n" +
            $"Temporary password: {tempPassword}\n" +
            (loginUrl is not null ? $"Login URL: {loginUrl}\n\n" : "\n") +
            "You'll be asked to set a new password the first time you log in.";

        var emailSender = await _emailSenderFactory.GetSenderAsync(ct);
        var emailResult = await emailSender.SendAsync(account.Email, "Your account has been approved", body, ct);
        // Same "log and move on, don't fail the approval over a
        // downstream notification hiccup" posture as
        // AuthService.SendVerificationEmailAsync — approval already
        // committed; the tenant admin can always resend manually.
        _ = emailResult;

    }

    public async Task<CustomerLoginResult> LoginAsync(CustomerLoginRequest request, CancellationToken ct)
    {
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var account = await _db.CustomerAccounts.FirstOrDefaultAsync(a => a.TenantId == TenantId && a.Email == normalizedEmail, ct);

        if (account is null || account.PasswordHash is null)
            return new CustomerLoginResult(false, "Invalid email or password.", null, null, null, false);

        if (account.Status != CustomerAccountStatus.Approved || !account.IsActive)
            return new CustomerLoginResult(false, "This account is not active.", null, null, null, false);

        if (account.TeamRole == "Member")
            return new CustomerLoginResult(false,
                account.EmailVerifiedAt is null
                    ? "Verify your email address before signing in."
                    : "Team members sign in with an emailed verification code.",
                null, null, null, false);

        if (!BCrypt.Net.BCrypt.Verify(request.Password, account.PasswordHash))
            return new CustomerLoginResult(false, "Invalid email or password.", null, null, null, false);

        if (BCrypt.Net.BCrypt.PasswordNeedsRehash(account.PasswordHash, 12))
            account.PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password);

        account.LastLoginAt = DateTimeOffset.UtcNow;

        var (token, expiresAt) = IssueAccessToken(account);
        var rawRefreshToken = GenerateUrlSafeToken();
        _db.CustomerRefreshTokens.Add(new CustomerRefreshToken
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            CustomerAccountId = account.Id,
            TokenHash = HashToken(rawRefreshToken),
            DeviceInfo = request.DeviceInfo,
            CreatedIp = request.IpAddress,
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(30),
            CreatedAt = DateTimeOffset.UtcNow,
        });

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            var conn = _db.Database.GetDbConnection();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText =
                    $"SET LOCAL app.current_tenant_id = '{TenantId:D}';\n" +
                    $"SET LOCAL app.correlation_id = '{Guid.NewGuid():D}';\n" +
                    $"SET LOCAL app.request_id = '{Guid.NewGuid():D}';\n";
                await cmd.ExecuteNonQueryAsync(ct);
            }
            _interceptor.SkipPrependForNextCommand();
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch
        {
            await transaction.RollbackAsync(ct);
            throw;
        }

        return new CustomerLoginResult(true, null, token, expiresAt, rawRefreshToken, account.MustChangePassword);
    }

    public async Task<ApprovalResult> RequestTeamMemberLoginCodeAsync(string email, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(email))
            return new(false, "Enter a valid email address.");
        var normalizedEmail = email.Trim().ToLowerInvariant();
        var account = await _db.CustomerAccounts.FirstOrDefaultAsync(candidate =>
            candidate.TenantId == TenantId
            && candidate.Email == normalizedEmail
            && candidate.EntityType == CustomerEntityType.Team
            && candidate.TeamRole == "Member"
            && candidate.Status == CustomerAccountStatus.Approved
            && candidate.IsActive
            && candidate.EmailVerifiedAt != null, ct);
        if (account is null) return new(true, null);

        var now = DateTimeOffset.UtcNow;
        const string purpose = "TeamMemberLoginOtp";
        var recentCode = await _db.CustomerAuthTokens.AnyAsync(token =>
            token.TenantId == TenantId && token.CustomerAccountId == account.Id
            && token.Purpose == purpose && token.CreatedAt > now.AddSeconds(-60), ct);
        if (recentCode) return new(true, null);

        await _db.CustomerAuthTokens
            .Where(token => token.TenantId == TenantId && token.CustomerAccountId == account.Id
                && token.Purpose == purpose && token.UsedAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(token => token.UsedAt, now), ct);

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var authTokenId = Guid.NewGuid();
        var authToken = new CustomerAuthToken
        {
            Id = authTokenId,
            TenantId = TenantId,
            CustomerAccountId = account.Id,
            Purpose = purpose,
            TokenHash = HashToken($"{authTokenId:D}:{account.Id:D}:{code}"),
            ExpiresAt = now.AddMinutes(10),
            CreatedAt = now,
        };
        _db.CustomerAuthTokens.Add(authToken);
        await _db.SaveChangesAsync(ct);

        var emailSender = await _emailSenderFactory.GetSenderAsync(ct);
        var result = await emailSender.SendAsync(account.Email, "Your sign-in code",
            $"Your sign-in code is {code}. It expires in 10 minutes. If you did not request it, you can ignore this email.", ct);
        if (!result.Success)
        {
            _logger.LogWarning("Team member sign-in code delivery failed for account {CustomerAccountId}: {Error}",
                account.Id, result.Error);
            authToken.UsedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
            return new(false, "We couldn't send a sign-in code. Please try again.");
        }

        return new(true, null);
    }

    public async Task<CustomerLoginResult> VerifyTeamMemberLoginCodeAsync(
        string email, string code, string? deviceInfo, string? ipAddress, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(code))
            return new(false, "The sign-in code is invalid or expired.", null, null, null, false);
        var normalizedEmail = email.Trim().ToLowerInvariant();
        var account = await _db.CustomerAccounts.FirstOrDefaultAsync(candidate =>
            candidate.TenantId == TenantId
            && candidate.Email == normalizedEmail
            && candidate.EntityType == CustomerEntityType.Team
            && candidate.TeamRole == "Member"
            && candidate.Status == CustomerAccountStatus.Approved
            && candidate.IsActive
            && candidate.EmailVerifiedAt != null, ct);
        if (account is null || code.Length != 6 || code.Any(character => !char.IsAsciiDigit(character)))
            return new(false, "The sign-in code is invalid or expired.", null, null, null, false);

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var entityActive = account.ContractEntityId.HasValue && await _db.ContractEntities
            .FromSqlInterpolated($"SELECT * FROM contract_entities WHERE tenant_id = {TenantId} AND id = {account.ContractEntityId.Value} FOR UPDATE")
            .AnyAsync(entity => entity.Status == "ACTIVE", ct);
        var accountStillActive = await _db.CustomerAccounts.AnyAsync(candidate =>
            candidate.Id == account.Id && candidate.TenantId == TenantId
            && candidate.Status == CustomerAccountStatus.Approved && candidate.IsActive
            && candidate.EmailVerifiedAt != null && candidate.TeamRole == "Member", ct);
        if (!entityActive || !accountStillActive)
        {
            await transaction.RollbackAsync(ct);
            return new(false, "The sign-in code is invalid or expired.", null, null, null, false);
        }
        var activeCodeToken = await _db.CustomerAuthTokens.AsNoTracking()
            .Where(candidate => candidate.TenantId == TenantId
                && candidate.CustomerAccountId == account.Id
                && candidate.Purpose == "TeamMemberLoginOtp"
                && candidate.UsedAt == null
                && candidate.ExpiresAt > DateTimeOffset.UtcNow)
            .OrderByDescending(candidate => candidate.CreatedAt)
            .Select(candidate => new { candidate.Id })
            .FirstOrDefaultAsync(ct);
        if (activeCodeToken is null)
        {
            await transaction.RollbackAsync(ct);
            return new(false, "The sign-in code is invalid or expired.", null, null, null, false);
        }

        var hash = HashToken($"{activeCodeToken.Id:D}:{account.Id:D}:{code}");
        var accountId = await _db.Database.SqlQuery<Guid>($@"
            UPDATE customer_auth_tokens SET used_at = NOW()
             WHERE id = {activeCodeToken.Id} AND token_hash = {hash} AND tenant_id = {TenantId}
               AND customer_account_id = {account.Id}
               AND purpose = 'TeamMemberLoginOtp'
               AND used_at IS NULL AND expires_at > NOW()
            RETURNING customer_account_id AS ""Value""").ToListAsync(ct);
        if (accountId.Count != 1)
        {
            await transaction.RollbackAsync(ct);
            return new(false, "The sign-in code is invalid or expired.", null, null, null, false);
        }

        var now = DateTimeOffset.UtcNow;
        account.LastLoginAt = now;
        var (token, expiresAt) = IssueAccessToken(account);
        var refreshToken = GenerateUrlSafeToken();
        _db.CustomerRefreshTokens.Add(new CustomerRefreshToken
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            CustomerAccountId = account.Id,
            TokenHash = HashToken(refreshToken),
            DeviceInfo = deviceInfo,
            CreatedIp = ipAddress,
            ExpiresAt = now.AddDays(30),
            CreatedAt = now,
        });

        try
        {
            var connection = _db.Database.GetDbConnection();
            using (var command = connection.CreateCommand())
            {
                command.CommandText =
                    $"SET LOCAL app.current_tenant_id = '{TenantId:D}';\n" +
                    $"SET LOCAL app.correlation_id = '{Guid.NewGuid():D}';\n" +
                    $"SET LOCAL app.request_id = '{Guid.NewGuid():D}';\n";
                await command.ExecuteNonQueryAsync(ct);
            }
            _interceptor.SkipPrependForNextCommand();
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch
        {
            await transaction.RollbackAsync(ct);
            throw;
        }

        return new(true, null, token, expiresAt, refreshToken, false);
    }

    public async Task<CustomerRefreshResult> RefreshAsync(string rawRefreshToken, string? deviceInfo, string? ipAddress, CancellationToken ct)
    {
        var tokenHash = HashToken(rawRefreshToken);
        var existing = await _db.CustomerRefreshTokens
            .FirstOrDefaultAsync(t => t.TokenHash == tokenHash && t.TenantId == TenantId, ct);

        if (existing is null || existing.ExpiresAt < DateTimeOffset.UtcNow)
            return new CustomerRefreshResult(false, "Invalid or expired refresh token.", null, null, null);

        if (existing.RevokedAt is not null)
        {
            // Reuse of a revoked/rotated token — same "revoke the whole
            // chain" response as AuthService.RefreshAsync's reuse
            // detection: treat as a stolen-token signal.
            await _db.CustomerRefreshTokens
                .Where(t => t.CustomerAccountId == existing.CustomerAccountId && t.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, DateTimeOffset.UtcNow), ct);
            return new CustomerRefreshResult(false, "Refresh token already used. All sessions have been revoked.", null, null, null);
        }

        var account = await _db.CustomerAccounts.FirstOrDefaultAsync(a => a.Id == existing.CustomerAccountId, ct);
        if (account is null || account.Status != CustomerAccountStatus.Approved || !account.IsActive)
            return new CustomerRefreshResult(false, "This account is not active.", null, null, null);

        var (token, expiresAt) = IssueAccessToken(account);
        var newRawToken = GenerateUrlSafeToken();
        var newTokenEntity = new CustomerRefreshToken
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            CustomerAccountId = account.Id,
            TokenHash = HashToken(newRawToken),
            DeviceInfo = deviceInfo,
            CreatedIp = ipAddress,
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(30),
            CreatedAt = DateTimeOffset.UtcNow,
        };
        _db.CustomerRefreshTokens.Add(newTokenEntity);
        existing.RevokedAt = DateTimeOffset.UtcNow;
        existing.ReplacedByTokenId = newTokenEntity.Id;

        await _db.SaveChangesAsync(ct);
        return new CustomerRefreshResult(true, null, token, expiresAt, newRawToken);
    }

    public async Task<ApprovalResult> ChangePasswordAsync(Guid customerAccountId, string currentPassword, string newPassword, CancellationToken ct)
    {
        var account = await _db.CustomerAccounts.FirstOrDefaultAsync(a => a.Id == customerAccountId && a.TenantId == TenantId, ct);
        if (account is null || account.PasswordHash is null) return new ApprovalResult(false, "Account not found.");
        if (!BCrypt.Net.BCrypt.Verify(currentPassword, account.PasswordHash))
            return new ApprovalResult(false, "Current password is incorrect.");

        account.PasswordHash = BCrypt.Net.BCrypt.HashPassword(newPassword);
        account.MustChangePassword = false;
        account.EmailVerifiedAt ??= DateTimeOffset.UtcNow;
        account.UpdatedAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);
        return new ApprovalResult(true, null);
    }

    public async Task<CustomerMarketingPreferences?> GetMarketingPreferencesAsync(
        Guid customerAccountId, CancellationToken ct)
    {
        var account = await _db.CustomerAccounts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == customerAccountId && a.TenantId == TenantId, ct);
        return account is null
            ? null
            : new CustomerMarketingPreferences(
                account.EmailMarketingOptIn, account.EmailMarketingConsentAt,
                account.SmsMarketingOptIn, account.SmsMarketingConsentAt,
                !string.IsNullOrWhiteSpace(account.Phone));
    }

    public async Task<ApprovalResult> UpdateMarketingPreferencesAsync(
        Guid customerAccountId, bool emailOptIn, bool smsOptIn, CancellationToken ct)
    {
        var account = await _db.CustomerAccounts
            .FirstOrDefaultAsync(a => a.Id == customerAccountId && a.TenantId == TenantId, ct);
        if (account is null)
            return new(false, "Customer account not found.");
        if (smsOptIn && string.IsNullOrWhiteSpace(account.Phone))
            return new(false, "Add a phone number before opting in to SMS marketing.");

        var now = DateTimeOffset.UtcNow;
        if (account.EmailMarketingOptIn != emailOptIn)
        {
            account.EmailMarketingOptIn = emailOptIn;
            account.EmailMarketingConsentAt = now;
            account.EmailMarketingConsentSource = "StorefrontPreferences";
        }
        if (account.SmsMarketingOptIn != smsOptIn)
        {
            account.SmsMarketingOptIn = smsOptIn;
            account.SmsMarketingConsentAt = now;
            account.SmsMarketingConsentSource = "StorefrontPreferences";
        }
        account.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        return new(true, null);
    }

    private static string GenerateTemporaryPassword()
    {
        // 12 URL-safe-ish random chars — handed to the customer once,
        // then forced to be rotated on first login (MustChangePassword).
        // Not meant to be memorable; it's meant to be replaced.
        var bytes = RandomNumberGenerator.GetBytes(9);
        return Convert.ToBase64String(bytes).Replace('+', 'A').Replace('/', '9').Replace('=', 'x');
    }

    private static string GenerateUrlSafeToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    private static string HashToken(string rawToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));

    /// <summary>
    /// Customer JWTs carry Role=Customer, which is deliberately never a
    /// value any staff [Authorize(Roles = "...")] attribute checks for
    /// (those all list Owner/Manager/Staff) — so a storefront customer
    /// token simply falls through staff-only endpoints' authorization
    /// with a 403, and storefront endpoints declare
    /// [Authorize(Roles = "Customer")] to reject staff tokens the same
    /// way. One JWT issuer/signing key, two non-overlapping role
    /// vocabularies — see PHASE3_STOREFRONT_NOTES.md for why this was
    /// chosen over a second auth scheme.
    /// </summary>
    private (string Token, DateTimeOffset ExpiresAt) IssueAccessToken(CustomerAccount account)
    {
        var signingKey = _config["Jwt:SigningKey"]
            ?? throw new InvalidOperationException("Jwt:SigningKey is not configured.");
        var issuer = _config["Jwt:Issuer"] ?? "hospitality-saas";
        var audience = _config["Jwt:Audience"] ?? "hospitality-saas";
        var expiryMinutes = int.TryParse(_config["Jwt:ExpiryMinutes"], out var m) ? m : 60;

        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(expiryMinutes);

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, account.Id.ToString()),
            new("tenant_id", account.TenantId.ToString()),
            new(ClaimTypes.Email, account.Email),
            new(ClaimTypes.Role, "Customer"),
            new("entity_type", account.EntityType.ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };
        if (account.ContractEntityId is not null)
            claims.Add(new Claim("contract_entity_id", account.ContractEntityId.Value.ToString()));

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: issuer, audience: audience, claims: claims,
            expires: expiresAt.UtcDateTime, signingCredentials: credentials);

        return (new JwtSecurityTokenHandler().WriteToken(token), expiresAt);
    }
}
