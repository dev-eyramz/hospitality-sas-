using System.Text;
using System.Threading.RateLimiting;
using EFCore.NamingConventions;
using HospitalitySaaS.Api.Authorization;
using HospitalitySaaS.Api.BackgroundServices;
using HospitalitySaaS.Api.Security;
using HospitalitySaaS.Api.Storefront;
using Microsoft.AspNetCore.RateLimiting;
using HospitalitySaaS.Application.Auth;
using HospitalitySaaS.Application.Customers;
using HospitalitySaaS.Application.Deliveries;
using HospitalitySaaS.Application.GiftCards;
using HospitalitySaaS.Application.Inventory;
using HospitalitySaaS.Application.Kitchen;
using HospitalitySaaS.Application.Loyalty;
using HospitalitySaaS.Application.Ordering;
using HospitalitySaaS.Application.Payments;
using HospitalitySaaS.Application.Payroll;
using HospitalitySaaS.Application.Reporting;
using HospitalitySaaS.Application.Reservations;
using HospitalitySaaS.Application.Shifts;
using HospitalitySaaS.Application.Staff;
using HospitalitySaaS.Application.Suppliers;
using HospitalitySaaS.Application.Finance;
using HospitalitySaaS.Application.Hotel;
using HospitalitySaaS.Infrastructure.Notifications;
using HospitalitySaaS.Infrastructure.Observability;
using HospitalitySaaS.Infrastructure.Outbox;
using HospitalitySaaS.Infrastructure.Payments;
using HospitalitySaaS.Infrastructure.Persistence;
using HospitalitySaaS.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using Npgsql.EntityFrameworkCore;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Formatting.Compact;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Authentication;

// Two-stage Serilog initialization (the documented, standard pattern):
// a minimal "bootstrap" logger exists before the host is built, so a
// failure during configuration/DI setup itself still gets logged
// somewhere instead of disappearing silently. Replaced by the fully
// configured logger (with LogContext enrichment, correlation ids,
// etc.) once builder.Host.UseSerilog runs below.
Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);
    var dataProtection = builder.Services.AddDataProtection();
    var dataProtectionApplicationName = builder.Configuration["DataProtection:ApplicationName"];
    if (string.IsNullOrWhiteSpace(dataProtectionApplicationName))
        throw new InvalidOperationException("DataProtection:ApplicationName is not configured.");
    dataProtection.SetApplicationName(dataProtectionApplicationName);

    var dataProtectionKeyRingPath = builder.Configuration["DataProtection:KeyRingPath"];
    if (builder.Environment.IsProduction() && string.IsNullOrWhiteSpace(dataProtectionKeyRingPath))
        throw new InvalidOperationException("DataProtection:KeyRingPath must point to a persistent shared volume in production.");
    if (!string.IsNullOrWhiteSpace(dataProtectionKeyRingPath))
    {
        Directory.CreateDirectory(dataProtectionKeyRingPath);
        dataProtection.PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeyRingPath));
    }

    builder.Host.UseSerilog((context, services, configuration) => configuration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext() // picks up CorrelationId/TenantId/ActorUserId/RequestId pushed by the middleware in Tenancy/
        .Enrich.WithMachineName()
        .Enrich.WithThreadId()
        .Enrich.WithProperty("Application", "HospitalitySaaS.Api")
        .WriteTo.Console(new CompactJsonFormatter())); // structured JSON — greppable/parseable by any log aggregator, not free-text

    // --- Tenancy & request audit context ---
    builder.Services.AddScoped<ITenantContext, TenantContext>();
    builder.Services.AddScoped<IRequestAuditContext, RequestAuditContext>();
    builder.Services.AddMemoryCache();

    // --- Primary database (request-serving path, app_user role) ---
    // NOTE: this connection string must point at the `app_user` role
    // (no BYPASSRLS). Migrations run separately via `app_migrator` — see
    // db/migrations and the note in 007_roles_and_grants.sql.
    var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
    if (string.IsNullOrWhiteSpace(connectionString))
        throw new InvalidOperationException("ConnectionStrings:DefaultConnection is not configured.");
    var workerConnectionString = builder.Configuration.GetConnectionString("OutboxWorkerConnection");
    if (string.IsNullOrWhiteSpace(workerConnectionString))
        throw new InvalidOperationException("ConnectionStrings:OutboxWorkerConnection is not configured.");

    var fileStorageProvider = builder.Configuration["FileStorage:Provider"];
    if (builder.Environment.IsProduction())
    {
        if (string.Equals(fileStorageProvider, "S3", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(builder.Configuration["FileStorage:S3:Bucket"]))
                throw new InvalidOperationException("FileStorage:S3:Bucket is required when using S3 in production.");
        }
        else if (string.Equals(fileStorageProvider, "Local", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(builder.Configuration["FileStorage:LocalRootPath"]))
                throw new InvalidOperationException("FileStorage:LocalRootPath must point to persistent storage when using local file storage in production.");
        }
        else
        {
            throw new InvalidOperationException("FileStorage:Provider must be explicitly set to S3 or Local in production.");
        }
    }

    builder.Services.AddScoped<TenantSessionCommandInterceptor>();
    builder.Services.AddDbContext<AppDbContext>((sp, options) =>
    {
        options.UseSnakeCaseNamingConvention();
        options.UseNpgsql(connectionString);
        // Prepends SET LOCAL app.current_tenant_id + audit GUCs (now
        // including app.current_user_id, once auth resolves it) to every
        // command — see TenantSessionCommandInterceptor's doc comment.
        options.AddInterceptors(sp.GetRequiredService<TenantSessionCommandInterceptor>());
    });

    // --- Outbox worker database (background path, app_worker role) ---
    // Deliberately a DIFFERENT connection string and role than above — see
    // OutboxDbContext's and OutboxDispatcherService's doc comments.
    builder.Services.AddDbContext<OutboxDbContext>(options =>
    {
        options.UseNpgsql(workerConnectionString);
    });
    // Real Twilio SMS when configured; fail closed otherwise.
    // See NotificationOutboxEventSender's doc
    // comment for which outbox event types actually trigger an SMS.
    // The default sender is also captured by DefaultSmsSenderHolder
    // for ISmsSenderFactory's fallback — per-tenant SMS configs in
    // tenant_integration_configs override this at request time.
    if (!string.IsNullOrWhiteSpace(builder.Configuration["Twilio:AccountSid"]))
    {
        builder.Services.AddSingleton<ISmsSender, TwilioSmsSender>();
    }
    else
    {
        builder.Services.AddSingleton<ISmsSender, UnconfiguredSmsSender>();
    }
    builder.Services.AddSingleton<DefaultSmsSenderHolder>(sp =>
        new DefaultSmsSenderHolder(sp.GetRequiredService<ISmsSender>()));
    builder.Services.AddScoped<ISmsSenderFactory, SmsSenderFactory>();
    // Same conditional pattern as ISmsSender/Stripe above. Used by
    // AuthService.ForgotPasswordAsync — see SmtpEmailSender's doc
    // comment for why plain SmtpClient rather than MailKit here.
    // The default sender is also captured by DefaultEmailSenderHolder
    // for IEmailSenderFactory's fallback — per-tenant email configs in
    // tenant_integration_configs override this at request time.
    if (!string.IsNullOrWhiteSpace(builder.Configuration["Smtp:Host"]))
    {
        builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
    }
    else
    {
        builder.Services.AddSingleton<IEmailSender, UnconfiguredEmailSender>();
    }
    builder.Services.AddSingleton<DefaultEmailSenderHolder>(sp =>
        new DefaultEmailSenderHolder(sp.GetRequiredService<IEmailSender>()));
    builder.Services.AddHttpClient("LettrEmail");
    builder.Services.AddScoped<IEmailSenderFactory, EmailSenderFactory>();
    // WebhookOutboxEventSender needs OutboxDbContext (scoped, per
    // migration 045's app_worker grant) — see
    // OutboxDispatcherService.ProcessBatchAsync's doc comment on why
    // senders are resolved per-batch, never captured at this
    // singleton-hosted-service's own construction time. Registered as
    // scoped (via the typed-HttpClient registration below) rather
    // than singleton for exactly that reason.
    builder.Services.AddHttpClient<HospitalitySaaS.Infrastructure.Outbox.WebhookOutboxEventSender>()
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = HospitalitySaaS.Infrastructure.Outbox.WebhookDestinationPolicy.ConnectAsync
        });
    builder.Services.AddScoped<IOutboxEventSender>(sp =>
        sp.GetRequiredService<HospitalitySaaS.Infrastructure.Outbox.WebhookOutboxEventSender>());

    // --- Real-time (SignalR) ---
    // Closes "WebSocket / real-time updates (Kitchen display, order
    // status push)". See TenantEventsHub and RealtimeOutboxEventSender
    // — a third IOutboxEventSender, reusing the same outbox delivery
    // this codebase already has (see OutboxDispatcherService's
    // "MULTIPLE SENDERS" doc comment) rather than a parallel push
    // mechanism.
    builder.Services.AddSignalR();
    builder.Services.AddSingleton<IOutboxEventSender, HospitalitySaaS.Api.Realtime.RealtimeOutboxEventSender>();

    // --- Phase 2: Notifications (push, in-app, DB-backed templates) ---
    builder.Services.AddHttpClient("fcm-push");
    builder.Services.AddHttpClient("apns-push");
    builder.Services.AddSingleton<DefaultPushSenderHolder>(sp =>
    {
        var httpClientFactory = sp.GetRequiredService<IHttpClientFactory>();
        var loggerFactory = sp.GetRequiredService<ILoggerFactory>();
        var config = builder.Configuration;

        IPushSender? fcm = null;
        if (!string.IsNullOrWhiteSpace(config["Push:Fcm:ProjectId"]))
        {
            fcm = new FcmPushSender(
                httpClientFactory.CreateClient("fcm-push"),
                config["Push:Fcm:ProjectId"] ?? "",
                config["Push:Fcm:ClientEmail"] ?? "",
                config["Push:Fcm:PrivateKeyPem"] ?? "",
                loggerFactory.CreateLogger<FcmPushSender>());
        }

        IPushSender? apns = null;
        if (!string.IsNullOrWhiteSpace(config["Push:Apns:TeamId"]))
        {
            apns = new ApnsPushSender(
                httpClientFactory.CreateClient("apns-push"),
                config["Push:Apns:TeamId"] ?? "",
                config["Push:Apns:KeyId"] ?? "",
                config["Push:Apns:BundleId"] ?? "",
                config["Push:Apns:PrivateKeyPem"] ?? "",
                bool.TryParse(config["Push:Apns:UseSandbox"], out var sandbox) && sandbox,
                loggerFactory.CreateLogger<ApnsPushSender>());
        }

        var unavailable = new UnconfiguredPushSender();
        return new DefaultPushSenderHolder(fcm, apns, unavailable);
    });
    builder.Services.AddScoped<IPushSenderFactory, PushSenderFactory>();
    builder.Services.AddScoped<IBackgroundEmailSenderResolver, BackgroundEmailSenderResolver>();
    builder.Services.AddScoped<IBackgroundSmsSenderResolver, BackgroundSmsSenderResolver>();
    builder.Services.AddScoped<IOutboxEventSender, CustomerCampaignOutboxEventSender>();
    builder.Services.AddScoped<IOutboxEventSender, CustomerTransactionalOutboxEventSender>();
    builder.Services.AddScoped<IOutboxEventSender, HospitalitySaaS.Infrastructure.Notifications.UnifiedNotificationDispatcher>();
    builder.Services.AddScoped<IOutboxEventSender, HospitalitySaaS.Api.Outbox.PaymentSettlementOutboxEventSender>();
    builder.Services.AddScoped<IOutboxEventSender, StorefrontChannelOutboxEventSender>();
    builder.Services.AddSingleton<IOutboxEventSender, HospitalitySaaS.Api.Realtime.UserNotificationRealtimeSender>();

    builder.Services.AddScoped<HospitalitySaaS.Application.Notifications.InAppNotificationService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.Notifications.PushDeviceService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.Notifications.NotificationPreferenceService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.Notifications.NotificationTemplateService>();
    // Local-disk storage — see LocalFileStorage's doc comment for the
    // single-instance-only caveat that makes this NOT what a scaled
    // production deployment should run. IFileStorage is the seam to
    // swap in an S3/Azure Blob implementation without touching
    // FileUploadService or its callers.
    if (string.Equals(fileStorageProvider, "S3", StringComparison.OrdinalIgnoreCase))
        builder.Services.AddSingleton<HospitalitySaaS.Infrastructure.Storage.IFileStorage, HospitalitySaaS.Infrastructure.Storage.S3FileStorage>();
    else
        builder.Services.AddSingleton<HospitalitySaaS.Infrastructure.Storage.IFileStorage, HospitalitySaaS.Infrastructure.Storage.LocalFileStorage>();
    builder.Services.AddScoped<HospitalitySaaS.Application.Files.FileUploadService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.Files.TenantStorageQuotaService>();
    builder.Services.AddHostedService<OutboxDispatcherService>();
    builder.Services.AddHostedService<DataRetentionCleanupService>();
    builder.Services.AddHostedService<OrphanedUploadCleanupService>();

    // --- Auth ---
    // See AuthService's doc comment for the signing-key/secret-store and
    // refresh-token caveats — this is a working baseline, not a finished
    // production auth system.
    var jwtSigningKey = builder.Configuration["Jwt:SigningKey"]
        ?? throw new InvalidOperationException("Jwt:SigningKey is not configured.");
    if (string.IsNullOrWhiteSpace(jwtSigningKey) || Encoding.UTF8.GetByteCount(jwtSigningKey) < 32)
        throw new InvalidOperationException("Jwt:SigningKey must contain at least 32 UTF-8 bytes.");
    var jwtIssuer = builder.Configuration["Jwt:Issuer"] ?? "hospitality-saas";
    var jwtAudience = builder.Configuration["Jwt:Audience"] ?? "hospitality-saas";

    builder.Services.AddAuthentication(options =>
        {
            // Tenant requests select JWT or API-key authentication;
            // platform-admin routes always select the server-side
            // session scheme. Each scheme emits the claims expected by
            // the shared authorization and audit middleware.
            options.DefaultScheme = "Selector";
            options.DefaultChallengeScheme = "Selector";
        })
        .AddPolicyScheme("Selector", "Platform-admin session, JWT, or API Key", options =>
        {
            options.ForwardDefaultSelector = context =>
            {
                if (context.Request.Path.StartsWithSegments("/api/v1/platform-admin"))
                    return PlatformAdminSessionDefaults.AuthenticationScheme;

                return context.Request.Headers.ContainsKey("X-Api-Key")
                    ? ApiKeyAuthenticationHandler.SchemeName
                    : JwtBearerDefaults.AuthenticationScheme;
            };
        })
        .AddScheme<AuthenticationSchemeOptions, PlatformAdminSessionAuthenticationHandler>(
            PlatformAdminSessionDefaults.AuthenticationScheme, _ => { })
        .AddScheme<ApiKeyAuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(ApiKeyAuthenticationHandler.SchemeName, null)
        .AddJwtBearer(options =>
        {
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = jwtIssuer,
                ValidateAudience = true,
                ValidAudience = jwtAudience,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSigningKey)),
                ClockSkew = TimeSpan.FromMinutes(1)
            };

            // SignalR-specific: a browser's WebSocket handshake can't
            // carry a custom Authorization header, so the SignalR JS
            // client instead appends the token as a query string param
            // (?access_token=...) on the negotiate/connect request.
            // Scoped to ONLY the /hubs path — every other endpoint
            // still requires the token in the actual Authorization
            // header, this doesn't loosen that anywhere else (a token
            // in a URL query string ends up in server access logs and
            // browser history, which is exactly why this isn't done
            // for the REST API generally).
            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    var accessToken = context.Request.Query["access_token"];
                    if (!string.IsNullOrEmpty(accessToken) && context.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                        context.Token = accessToken;

                    return Task.CompletedTask;
                }
            };
        });

    // Secure by default: tenant endpoints require a valid, tenant-matching
    // identity unless explicitly marked [AllowAnonymous]. Platform-admin
    // endpoints use their separate session scheme and named policies.
    builder.Services.AddScoped<IAuthorizationHandler, TenantJobRoleAuthorizationHandler>();
    builder.Services.AddSingleton<IAuthorizationHandler, HospitalitySaaS.Api.Security.PlatformAdminRoleAuthorizationHandler>();
    builder.Services.AddAuthorization(options =>
    {
        var tenantAccessPolicy = new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .AddRequirements(new TenantJobRolePermissionRequirement())
            .Build();
        options.DefaultPolicy = tenantAccessPolicy;
        options.FallbackPolicy = tenantAccessPolicy;

        // Gates the platform-owner back office (PlatformAdminTenantsController).
        // Claim-based, not Roles-based, because "PlatformAdmin" is not a
        // UserRole value — see PlatformAdminAuthService's doc comment for
        // why platform admins are a wholly separate identity space from
        // tenant UserAccounts.
        options.AddPolicy("PlatformAdminOnly", policy =>
            policy.RequireClaim("token_type", "platform_admin"));

        options.AddPolicy("PlatformAdminAccess", policy =>
        {
            policy.RequireClaim("token_type", "platform_admin");
            policy.AddRequirements(new HospitalitySaaS.Api.Security.PlatformAdminRoleRequirement(allowReadOnly: true));
        });

        options.AddPolicy("PlatformAdminWrite", policy =>
        {
            policy.RequireClaim("token_type", "platform_admin");
            policy.AddRequirements(new HospitalitySaaS.Api.Security.PlatformAdminRoleRequirement(allowReadOnly: false));
        });

        options.AddPolicy("PlatformAdminSuperOnly", policy =>
        {
            policy.RequireClaim("token_type", "platform_admin");
            policy.RequireClaim("platform_admin_role", HospitalitySaaS.Domain.Entities.PlatformAdminRoles.SuperAdmin);
        });
    });

    // --- Observability: structured logging is configured above;
    // this wires up distributed tracing (OTLP export — needs a
    // collector like Jaeger/Tempo/an OTel Collector to actually send
    // to, configured via standard OTEL_EXPORTER_OTLP_ENDPOINT env var
    // or OpenTelemetry:OtlpEndpoint config) and metrics (both generic
    // ASP.NET Core/HTTP instrumentation AND the custom business
    // metrics in BusinessMetrics, scraped via Prometheus at /metrics).
    // NEVER RUN AGAINST A REAL COLLECTOR/SCRAPER HERE — same honest
    // caveat as Stripe: written to documented OpenTelemetry .NET SDK
    // API shape, not verified by execution.
    builder.Services.AddSingleton<BusinessMetrics>();
    builder.Services.AddMetrics(); // standard ASP.NET Core metrics registration — not required by BusinessMetrics itself (it constructs its own Meter directly, see that class's doc comment), but harmless and conventional to have present alongside OpenTelemetry's metrics wiring below

    builder.Services.AddOpenTelemetry()
        .ConfigureResource(resource => resource.AddService(
            serviceName: "HospitalitySaaS.Api",
            serviceVersion: typeof(Program).Assembly.GetName().Version?.ToString() ?? "unknown"))
        .WithTracing(tracing =>
        {
            tracing.AddAspNetCoreInstrumentation()
                   .AddHttpClientInstrumentation();

            var otlpEndpoint = builder.Configuration["OpenTelemetry:OtlpEndpoint"];
            if (!string.IsNullOrWhiteSpace(otlpEndpoint))
                tracing.AddOtlpExporter(otlp => otlp.Endpoint = new Uri(otlpEndpoint));
        })
        .WithMetrics(metrics => metrics
            .AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            .AddMeter(BusinessMetrics.MeterName)
            .AddPrometheusExporter());

    // --- Application services ---
    builder.Services.AddScoped<AuthService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.Storefront.CustomerAccountService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.Storefront.CustomerOrderService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.Storefront.StorefrontProductReviewService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.Storefront.TeamInviteService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.Storefront.CustomerRecoveryService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.Storefront.RegistrationFileService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.Storefront.StorefrontSettingsService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.Storefront.TeamOrderService>();
    builder.Services.AddScoped<StorefrontChannelSyncService>();
    builder.Services.AddScoped<StorefrontChannelWebhookService>();
    builder.Services.AddScoped<ShiftSchedulingRules>();
    builder.Services.AddScoped<ShiftAssignmentService>();
    builder.Services.AddScoped<ShiftSwapPolicy>();
    builder.Services.AddScoped<ShiftSwapService>();
    builder.Services.AddScoped<TimeClockService>();
    builder.Services.AddScoped<TimeOffService>();
    builder.Services.AddScoped<StaffManagementService>();
    builder.Services.AddScoped<PayrollService>();
    builder.Services.AddScoped<PayrollSalaryPaymentService>();
    builder.Services.AddScoped<InventoryService>();
    builder.Services.AddScoped<OrderService>();
    builder.Services.AddScoped<TaxService>();
    builder.Services.AddScoped<KitchenTicketService>();
    builder.Services.AddScoped<ReservationService>();
    builder.Services.AddScoped<WaitlistService>();
    builder.Services.AddScoped<ReportingService>();
    builder.Services.AddScoped<OrderSplitService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.Marketing.PromotionService>();
    builder.Services.AddScoped<CustomerService>();
    builder.Services.AddScoped<CustomerCommunicationService>();
    builder.Services.AddScoped<LoyaltyService>();
    builder.Services.AddScoped<GiftCardService>();
    builder.Services.AddScoped<SupplierService>();
    builder.Services.AddScoped<FinanceService>();
    builder.Services.AddScoped<HotelLedgerService>();
    builder.Services.AddScoped<HotelFolioService>();
    builder.Services.AddScoped<HotelDepositAccountingService>();
    builder.Services.AddScoped<HotelNightAuditService>();
    builder.Services.AddScoped<HotelPmsReportService>();
    builder.Services.AddScoped<HotelPmsService>();
    builder.Services.AddScoped<HotelPropertySetupService>();
    builder.Services.AddScoped<HotelGuestProfileService>();
    builder.Services.AddScoped<HotelReservationGroupService>();
    builder.Services.AddScoped<DeliveryService>();
    builder.Services.AddScoped<DeliveryRiderService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.PlatformAdmin.PlatformAdminAuditLogger>();
    builder.Services.AddScoped<HospitalitySaaS.Application.PlatformAdmin.PlatformAdminAuthService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.PlatformAdmin.PlatformAdminTenantService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.PlatformAdmin.PlatformAdminManagementService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.PlatformAdmin.PlatformAdminPaymentGatewayService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.PlatformAdmin.PlatformAdminIntegrationService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.PlatformAdmin.PlatformSubscriptionService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.PlatformAdmin.PlatformModuleBillingService>();

    // --- Payments ---
    // Real Stripe integration when configured; fail closed otherwise.
    // See StripePaymentGateway and UnconfiguredPaymentGateway.
    // This remains the PLATFORM-WIDE gateway — used for any tenant that
    // has no active pluggable config — resolved once here and handed to
    // PaymentGatewayFactory as its fallback.
    if (!string.IsNullOrWhiteSpace(builder.Configuration["Stripe:SecretKey"]))
    {
        builder.Services.AddScoped<IPaymentGateway, StripePaymentGateway>();
    }
    else
    {
        builder.Services.AddScoped<IPaymentGateway, UnconfiguredPaymentGateway>();
    }

    // Pluggable per-tenant gateways (Eganow/Hubtel/Paystack) are never
    // DI singletons/scoped services themselves — each one is built
    // fresh per call with a specific tenant's credentials by
    // PaymentGatewayFactory, which is why they need their own
    // HttpClient (via IHttpClientFactory) rather than the SDK-managed,
    // process-global client pattern Stripe.net/Twilio use. See
    // IPaymentGatewayFactory's doc comment.
    builder.Services.AddHttpClient("EganowGateway");
    builder.Services.AddHttpClient("HubtelGateway");
    builder.Services.AddHttpClient("PaystackGateway");
    builder.Services.AddHttpClient("storefront-channel-sync")
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        });
    builder.Services.AddScoped<IPaymentGatewayFactory, PaymentGatewayFactory>();
    builder.Services.AddScoped<TenantPaymentAccountsService>();
    builder.Services.AddScoped<PaymentAccountingService>();
    builder.Services.AddScoped<BookingPaymentService>();
    builder.Services.AddScoped<PaymentService>();
    // Reconciles pending tenant and platform collections/payouts every
    // 25 seconds. Provider bearer tokens are separately cached for 50 minutes.
    builder.Services.AddHostedService<PaymentStatusPoller>();

    // --- Meal Booking ---
    builder.Services.AddScoped<HospitalitySaaS.Application.MealBooking.ContractEntityService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.MealBooking.ContractMealPlanService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.MealBooking.ContractInvoiceService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.MealBooking.EntityMemberService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.MealBooking.MealTypeCatalogService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.MealBooking.MealPlanScheduleService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.MealBooking.MealOrderService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.MealBooking.AccessLinkService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.MealBooking.CreditLedgerService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.MealBooking.MealPortalOtpService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.MealBooking.EntityAdminPortalService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.MealBooking.EntityAdminOperationsService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.MealBooking.EntityContractProposalService>();
    builder.Services.AddScoped<HospitalitySaaS.Application.MealBooking.EntityCreditTopUpService>();

    // --- MFA/2FA & OAuth/SSO ---
    builder.Services.AddScoped<HospitalitySaaS.Application.Auth.MfaService>();
    builder.Services.AddSingleton<HospitalitySaaS.Infrastructure.OAuth.OidcIdTokenValidator>();
    builder.Services.AddScoped<HospitalitySaaS.Infrastructure.OAuth.IOAuthProviderFactory, HospitalitySaaS.Infrastructure.OAuth.OAuthProviderFactory>();
    builder.Services.AddScoped<HospitalitySaaS.Application.Auth.OAuthLoginService>();
    builder.Services.AddHttpClient("OAuthJwks");
    builder.Services.AddHttpClient("OAuthGoogle");
    builder.Services.AddHttpClient("OAuthApple");

    // --- Rate limiting ---
    // Closes the audit's "Rate limiting on auth" gap AND the
    // separately-tracked "Rate limiting middleware — not implemented"
    // item: what exists now is a full named-policy setup, every limit
    // driven by appsettings (RateLimiting section below) rather than
    // hardcoded, so ops can retune without a redeploy. Five policies:
    //   - Global: partitioned by tenant (falls back to per-IP for
    //     tenant-exempt paths) — catches a runaway client or a broad
    //     DoS across ANY endpoint, not a meaningful per-feature
    //     throttle on its own.
    //   - auth: per-IP, tight — register/login/refresh/forgot-password
    //     credential-stuffing/enumeration surface.
    //   - mfa: per-IP, tighter still — a 6-digit TOTP code has a MUCH
    //     smaller keyspace (~10^6) than a password, so brute-forcing a
    //     specific challenge/backup code is the realistic threat here.
    //   - oauth: per-IP — the OAuth authorize-url/callback surface.
    //   - sensitive: per-user (falls back to per-IP if unauthenticated)
    //     — for write-heavy or otherwise abuse-prone authenticated
    //     endpoints that need a tighter budget than the 300/min global
    //     one but don't fit "auth"/"mfa"/"oauth" (e.g. GDPR export
    //     requests, bulk operations) — opted into per-controller via
    //     [EnableRateLimiting("sensitive")], not applied by default.
    var rateLimitConfig = builder.Configuration.GetSection("RateLimiting");
    int RateLimit(string key, int fallback) => int.TryParse(rateLimitConfig[$"{key}:PermitLimit"], out var v) ? v : fallback;
    int RateWindowSeconds(string key, int fallback) => int.TryParse(rateLimitConfig[$"{key}:WindowSeconds"], out var v) ? v : fallback;

    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

        // Applies to EVERY request (the audit's broader "per-endpoint
        // and per-tenant limits" item, distinct from the narrower
        // "auth" policy below) — partitioned by tenant when one has
        // been resolved (see TenantResolutionMiddleware, which MUST
        // run before app.UseRateLimiter() for this to see a populated
        // ITenantContext — see that call site's doc comment), falling
        // back to per-IP for the handful of tenant-exempt paths
        // (/health, /api/signup, platform-admin routes) where there's
        // no tenant to key on.
        var globalPermitLimit = RateLimit("Global", 300);
        var globalWindow = TimeSpan.FromSeconds(RateWindowSeconds("Global", 60));

        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        {
            var tenantContext = context.RequestServices.GetService<ITenantContext>();
            var partitionKey = tenantContext?.TenantId?.ToString()
                ?? context.Connection.RemoteIpAddress?.ToString()
                ?? "unknown";

            return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = globalPermitLimit,
                Window = globalWindow,
                QueueLimit = 0
            });
        });

        options.AddPolicy("auth", context =>
            RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = RateLimit("Auth", 10),
                    Window = TimeSpan.FromSeconds(RateWindowSeconds("Auth", 60)),
                    QueueLimit = 0 // reject immediately over the limit rather than queueing — a queued auth request just delays the same brute-force attempt, it doesn't help a legitimate user
                }));

        // Tighter than "auth" — see policy list above. Partitioned by
        // IP only (not IP+user) because the challenge/backup codes
        // being brute-forced are themselves the identity being
        // attacked; an attacker with many IPs is still capped per-IP,
        // and the underlying challenge also self-limits via
        // AuthService.VerifyMfaChallengeAsync's AttemptCount<5 check
        // (defense in depth, not a substitute for this).
        options.AddPolicy("mfa", context =>
            RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = RateLimit("Mfa", 8),
                    Window = TimeSpan.FromSeconds(RateWindowSeconds("Mfa", 60)),
                    QueueLimit = 0
                }));

        // OAuth: per-IP on authorize/callback endpoints
        options.AddPolicy("oauth", context =>
            RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = RateLimit("OAuth", 20),
                    Window = TimeSpan.FromSeconds(RateWindowSeconds("OAuth", 60)),
                    QueueLimit = 0
                }));

        // Per-authenticated-user (NameIdentifier claim) when available,
        // so one abusive user on a busy shared tenant doesn't need to
        // exhaust the whole tenant's global budget to get noticed/capped
        // individually — falls back to per-IP pre-authentication.
        options.AddPolicy("sensitive", context =>
        {
            var userId = context.User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            var partitionKey = userId ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

            return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = RateLimit("Sensitive", 30),
                Window = TimeSpan.FromSeconds(RateWindowSeconds("Sensitive", 60)),
                QueueLimit = 0
            });
        });
    });

    // --- CORS ---
    // In development the Vite dev-server proxies /api requests to
    // localhost:5000, so CORS isn't needed. For production or when
    // the frontend is served from a different origin, allow the
    // configured origins. Falls back to allowing all origins in
    // development for convenience.
    //
    // The storefront app is a second, DYNAMIC-origin case a fixed
    // WithOrigins() list can't express: every tenant gets its own
    // subdomain (mama-cordelia.hospitality-sas.com, ...), so there's
    // no way to enumerate them ahead of time the way the single
    // staff-facing ui/ origin can be. Cors:StorefrontApexDomains
    // (e.g. ["hospitality-sas.com"]) lists the apex domain(s) whose
    // *.{apex} subdomains — and the bare apex/www itself, for any
    // future marketplace surface — are allowed, checked via
    // SetIsOriginAllowed rather than a static list. Custom domains
    // (a tenant's own domain, per the storefront's "or a custom
    // domain later" design note) are NOT covered by this — they'd
    // need to be added to Cors:AllowedOrigins explicitly per tenant,
    // same as any other origin, since there's no shared suffix to
    // pattern-match against.
    var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
        ?? (builder.Environment.IsDevelopment()
            ? ["http://localhost:5173", "http://localhost:3000", "http://localhost:5174"]
            : []);
    var storefrontApexDomains = builder.Configuration.GetSection("Cors:StorefrontApexDomains").Get<string[]>()
        ?? (builder.Environment.IsDevelopment() ? ["hospitality-sas.local"] : ["hospitality-sas.com"]);

    bool IsAllowedStorefrontOrigin(string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttps &&
            !(builder.Environment.IsDevelopment() && uri.Scheme == Uri.UriSchemeHttp &&
              (uri.Host == "localhost" || uri.Host == "127.0.0.1")))
            return false;
        var host = uri.Host;
        foreach (var apex in storefrontApexDomains)
        {
            if (string.Equals(host, apex, StringComparison.OrdinalIgnoreCase)) return true;
            if (host.EndsWith("." + apex, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    builder.Services.AddCors(options =>
    {
        options.AddDefaultPolicy(policy =>
        {
            if (allowedOrigins.Length > 0 || storefrontApexDomains.Length > 0)
            {
                policy.SetIsOriginAllowed(origin =>
                        allowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase) ||
                        IsAllowedStorefrontOrigin(origin))
                      .AllowAnyHeader()
                      .AllowAnyMethod()
                      .AllowCredentials();
            }
            else
            {
                // No origins configured — block all cross-origin requests
                // (same-origin requests, e.g. when the frontend is served
                // from the same host, are always allowed).
                policy.AllowAnyHeader().AllowAnyMethod();
            }
        });
    });

    builder.Services.AddControllers();
    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen(options =>
    {
        options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
        {
            Name = "Authorization",
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            In = ParameterLocation.Header,
            Description = "Enter a tenant or platform-admin JWT."
        });
        options.AddSecurityRequirement(new OpenApiSecurityRequirement
        {
            [new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            }] = Array.Empty<string>()
        });
    });

    var app = builder.Build();

    if (app.Environment.IsDevelopment())
    {
        app.UseSwagger();
        app.UseSwaggerUI();
    }

    // Verifies actual DB connectivity (via a lightweight raw query, not a
    // full EF model load), not just "the process is running" — an
    // earlier version of this returned 200 even if Postgres was
    // completely unreachable, which is close to useless for a real
    // load-balancer or orchestrator health check. Deliberately does NOT
    // go through TenantResolutionMiddleware/tenant-scoped AppDbContext —
    // this needs to answer "is the database reachable at all," a
    // question that shouldn't depend on any particular tenant resolving
    // correctly first. Uses a raw connection with a short timeout so a
    // struggling DB fails the health check quickly rather than hanging.
    app.MapGet("/health", async (IConfiguration config, ILogger<Program> logger, CancellationToken ct) =>
    {
        try
        {
            var connectionString = config.GetConnectionString("DefaultConnection");
            var builder = new Npgsql.NpgsqlConnectionStringBuilder(connectionString)
            {
                Timeout = 3
            };
            await using var connection = new Npgsql.NpgsqlConnection(builder.ConnectionString);
            await connection.OpenAsync(ct);
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT 1";
            await cmd.ExecuteScalarAsync(ct);

            return Results.Ok(new { status = "ok", database = "reachable" });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Database health check failed.");
            return Results.Json(new { status = "unhealthy", database = "unreachable" }, statusCode: 503);
        }
    }).AllowAnonymous();

    // Prometheus is anonymous for scrapers, so only expose it when the
    // deployment explicitly enables it and restricts access at ingress.
    if (builder.Configuration.GetValue<bool>("OpenTelemetry:PrometheusEnabled"))
        app.MapPrometheusScrapingEndpoint().AllowAnonymous();

    // Order matters:
    //  0. Global exception handling FIRST — must wrap literally
    //     everything downstream, including the middleware below, so an
    //     unhandled exception anywhere still gets a structured log
    //     entry and a safe response instead of a bare framework 500.
    //  1. Serilog request logging — wraps the rest of the pipeline to
    //     log one structured summary line per request (method, path,
    //     status, duration), enriched with whatever LogContext
    //     properties downstream middleware pushes.
    //  2. Correlation — establishes correlation/request id and pushes
    //     them onto LogContext before anything else needs them.
    //  3. Tenant resolution — populates ITenantContext, enforces
    //     lifecycle status, pushes tenant_id onto LogContext.
    //  4. UseAuthentication — validates the JWT signature/expiry and
    //     populates HttpContext.User. Runs after tenant resolution
    //     because AuthContextMiddleware (next) needs ITenantContext
    //     already set to cross-check the token's tenant_id claim.
    //  5. AuthContextMiddleware — the tenant/token cross-check plus
    //     actor attribution, pushed onto LogContext too.
    //  6. UseAuthorization — enforces the global "must be
    //     authenticated" fallback policy plus [Authorize(Roles=...)].
    app.UseMiddleware<GlobalExceptionHandlingMiddleware>();
    app.UseSerilogRequestLogging();
    app.UseCors();
    app.Use(async (context, next) =>
    {
        context.Response.OnStarting(() =>
        {
            context.Response.Headers.XFrameOptions = "SAMEORIGIN";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers.XXSSProtection = "1; mode=block";
            return Task.CompletedTask;
        });
        await next();
    });
    // Serves LocalFileStorage's saved files back out — see its doc
    // comment. Placed before auth middleware since uploaded photo
    // URLs (staff photos, menu item photos) are meant to be directly
    // loadable by <img> tags without an Authorization header attached.
    app.UseDefaultFiles();
    app.Use(async (context, next) =>
    {
        var path = context.Request.Path;
        var isSpaNavigation = (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
            && context.Request.Headers.Accept.Any(value => value?.Contains("text/html", StringComparison.OrdinalIgnoreCase) == true)
            && !Path.HasExtension(path.Value)
            && !path.StartsWithSegments("/api")
            && !path.StartsWithSegments("/health")
            && !path.StartsWithSegments("/hubs")
            && !path.StartsWithSegments("/swagger")
            && !path.StartsWithSegments("/metrics");

        if (isSpaNavigation)
            context.Request.Path = path.StartsWithSegments("/shop")
                ? "/shop/index.html"
                : "/index.html";

        await next();
    });
    if (!string.Equals(fileStorageProvider, "S3", StringComparison.OrdinalIgnoreCase))
    {
        var localUploadsPath = Path.GetFullPath(
            builder.Configuration["FileStorage:LocalRootPath"]
            ?? Path.Combine(AppContext.BaseDirectory, "wwwroot", "uploads"));
        Directory.CreateDirectory(localUploadsPath);
        var imageContentTypes = new FileExtensionContentTypeProvider();
        imageContentTypes.Mappings.Clear();
        imageContentTypes.Mappings[".jpg"] = "image/jpeg";
        imageContentTypes.Mappings[".jpeg"] = "image/jpeg";
        imageContentTypes.Mappings[".png"] = "image/png";
        imageContentTypes.Mappings[".webp"] = "image/webp";
        imageContentTypes.Mappings[".gif"] = "image/gif";
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(localUploadsPath),
            RequestPath = "/uploads",
            ContentTypeProvider = imageContentTypes
        });
    }
    app.UseStaticFiles();
    app.UseMiddleware<CorrelationMiddleware>();
    app.UseMiddleware<TenantResolutionMiddleware>();
    app.UseMiddleware<PlatformAdminCsrfMiddleware>();
    // MUST run after TenantResolutionMiddleware, not before — the
    // global limiter (configured above, in AddRateLimiter) partitions
    // by tenant, which only exists once that middleware has populated
    // ITenantContext. This used to sit directly after UseCors, back
    // when the only policy was the IP-based "auth" one that doesn't
    // need tenant context — moved down when the tenant-based global
    // limiter was added.
    app.UseRateLimiter();
    app.UseAuthentication();
    app.UseMiddleware<AuthContextMiddleware>();
    app.UseAuthorization();
    app.MapControllers();
    app.MapHub<HospitalitySaaS.Api.Realtime.TenantEventsHub>("/hubs/tenant-events");

    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Application terminated unexpectedly during startup");
}
finally
{
    Log.CloseAndFlush();
}

// Exposes the implicit Program class generated from top-level
// statements so WebApplicationFactory<Program> in the integration
// test project can reference it.
public partial class Program { }
