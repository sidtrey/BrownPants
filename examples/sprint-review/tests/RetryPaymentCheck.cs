using System;
using CheckoutFixture;

var provider = new FakeProvider();
if (args is ["legacy"])
    new LegacyAdapter(provider).RetryPayment("order-42");
else if (args is ["candidate"])
    new CandidateAdapter(provider).RetryPayment("order-42");
else
    return 2;

Console.WriteLine($"AC-002 {args[0]} attempts={provider.Attempts} charges={provider.Charges} expected=1");
return provider.Attempts == 2 && provider.Charges == 1 ? 0 : 1;
