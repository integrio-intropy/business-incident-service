using Intropy.BusinessIncidentService.Outbox;

namespace Intropy.BusinessIncidentService.Test.Outbox;

public class OutboxBackoffTests
{
    [Theory]
    [InlineData(1, 30)]
    [InlineData(2, 60)]
    [InlineData(3, 120)]
    [InlineData(8, 3600)]
    [InlineData(9, 3600)]
    public void After_DoublesFrom30SecondsUpToAnHour(int attempts, int seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), OutboxBackoff.After(attempts));
    }
}
