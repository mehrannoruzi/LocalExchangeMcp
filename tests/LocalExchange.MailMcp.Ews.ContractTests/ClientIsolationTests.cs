using LocalExchange.MailMcp.Application.Exchange;
using LocalExchange.MailMcp.Infrastructure.Ews;
using Xunit;

namespace LocalExchange.MailMcp.Ews.ContractTests;

public sealed class ClientIsolationTests
{
    [Fact]
    public void AuthenticationHandlersAreIsolatedAndInvalidationIsVersionSpecific()
    {
        using var factory = new EwsHttpClientFactory(FixtureExchange.ReadOptions(), TimeProvider.System,
            _ => new HttpClient());
        var first = new EwsCredential(Guid.NewGuid(), Guid.NewGuid(), "fixture-user-one", "fixture-credential");
        var second = new EwsCredential(Guid.NewGuid(), Guid.NewGuid(), "fixture-user-two", "fixture-credential");
        var rotated = new EwsCredential(first.UserId, Guid.NewGuid(), first.Username, "fixture-rotated-credential");
        using var firstLease = factory.Rent(first);
        using var secondLease = factory.Rent(second);
        using var reused = factory.Rent(first);
        using var rotatedLease = factory.Rent(rotated);

        factory.Invalidate(first);
        using var stillRotated = factory.Rent(rotated);
        using var newFirst = factory.Rent(first);

        Assert.Same(firstLease.Client, reused.Client);
        Assert.NotSame(firstLease.Client, secondLease.Client);
        Assert.NotSame(firstLease.Client, rotatedLease.Client);
        Assert.Same(rotatedLease.Client, stillRotated.Client);
        Assert.NotSame(firstLease.Client, newFirst.Client);
    }
}
