using Microsoft.Extensions.Configuration;
using Twilio;
using Twilio.Rest.Api.V2010.Account;
using Twilio.Types;

namespace HospitalitySaaS.Infrastructure.Notifications;

/// <summary>
/// Real Twilio SDK integration, same category of confidence as
/// StripePaymentGateway: written to Twilio's documented, long-stable
/// .NET SDK API shape (TwilioClient.Init + MessageResource.CreateAsync),
/// NOT run against a live Twilio account or a real phone number here —
/// no network access, no test credentials in this environment. Verify
/// the installed Twilio package version's exact API before relying on
/// this, and test against a real Twilio trial account before any
/// production use.
/// </summary>
public class TwilioSmsSender : ISmsSender
{
    private readonly string _fromNumber;

    public TwilioSmsSender(IConfiguration config)
    {
        var accountSid = config["Twilio:AccountSid"]
            ?? throw new InvalidOperationException("Twilio:AccountSid is not configured.");
        var authToken = config["Twilio:AuthToken"]
            ?? throw new InvalidOperationException("Twilio:AuthToken is not configured.");
        _fromNumber = config["Twilio:FromPhoneNumber"]
            ?? throw new InvalidOperationException("Twilio:FromPhoneNumber is not configured.");

        // Twilio's client configuration is process-global by design,
        // same pattern (and same single-account limitation) as
        // StripeConfiguration.ApiKey in StripePaymentGateway.
        TwilioClient.Init(accountSid, authToken);
    }

    public async Task<SmsSendResult> SendAsync(string toPhoneNumber, string message, CancellationToken ct)
    {
        try
        {
            await MessageResource.CreateAsync(
                body: message,
                from: new PhoneNumber(_fromNumber),
                to: new PhoneNumber(toPhoneNumber));

            return new SmsSendResult(true, null);
        }
        catch (Exception ex)
        {
            // Twilio's SDK throws Twilio.Exceptions.ApiException for
            // provider-side failures (invalid number, unverified trial
            // account destination, etc). Caught broadly here rather
            // than naming that specific type, since this class's
            // correctness can't be verified by compiling it in this
            // environment — a broad catch is the safer choice than
            // risking a wrong exception type name compiling clean but
            // never actually catching what it's meant to.
            return new SmsSendResult(false, ex.Message);
        }
    }
}
