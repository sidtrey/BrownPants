using System;
using System.Collections.Generic;

namespace CheckoutFixture;

// Models a provider that commits the first charge but loses the response.
internal sealed class FakeProvider
{
    private readonly HashSet<string> keys = new();
    public int Attempts { get; private set; }
    public int Charges => keys.Count;

    public void Charge(string key)
    {
        keys.Add(key);
        if (++Attempts == 1) throw new TimeoutException();
    }
}

internal sealed class LegacyAdapter(FakeProvider provider)
{
    public void RetryPayment(string paymentKey)
    {
        try { provider.Charge(paymentKey); }
        catch (TimeoutException) { provider.Charge(paymentKey + "-retry"); }
    }
}

internal sealed class CandidateAdapter(FakeProvider provider)
{
    public void RetryPayment(string paymentKey)
    {
        try { provider.Charge(paymentKey); }
        catch (TimeoutException) { provider.Charge(paymentKey); }
    }
}
