using HospitalitySaaS.Application.Payments;
using Xunit;

namespace HospitalitySaaS.Tests;

public class PaymentReconciliationPolicyTests
{
    [Fact]
    public void Pending_transaction_times_out_at_ten_minutes()
    {
        var now = DateTimeOffset.UtcNow;

        Assert.False(PaymentReconciliationPolicy.HasTimedOut(
            now - PaymentReconciliationPolicy.PendingTransactionTimeout + TimeSpan.FromTicks(1), now));
        Assert.True(PaymentReconciliationPolicy.HasTimedOut(
            now - PaymentReconciliationPolicy.PendingTransactionTimeout, now));
    }
}
