namespace HospitalitySaaS.Application.Payments;

public static class PaymentReconciliationPolicy
{
    public static readonly TimeSpan PendingTransactionTimeout = TimeSpan.FromMinutes(10);
    public const string TimedOutFailureReason =
        "Transaction timed out after 10 minutes; manual status reconciliation is available.";

    public static bool HasTimedOut(DateTimeOffset createdAt, DateTimeOffset now) =>
        createdAt <= now - PendingTransactionTimeout;

    public static bool IsTimedOut(string? failureReason) =>
        string.Equals(failureReason, TimedOutFailureReason, StringComparison.Ordinal);
}
