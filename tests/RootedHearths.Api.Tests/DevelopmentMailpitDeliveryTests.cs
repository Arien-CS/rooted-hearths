using System.Net;
using Microsoft.Extensions.DependencyInjection;
using RootedHearths.Api.Identity;
using Xunit;

namespace RootedHearths.Api.Tests;

public class DevelopmentMailpitDeliveryTests
{
    [Fact]
    public void Registration_IsDisabledByDefault()
    {
        var services = new ServiceCollection();
        DevelopmentMailpitDelivery.Register(services, true, false);
        using var provider = services.BuildServiceProvider();
        Assert.Null(provider.GetService<IContactVerificationDelivery>());
    }

    [Fact]
    public void Registration_RequiresDevelopment()
    {
        var services = new ServiceCollection();
        Assert.Throws<InvalidOperationException>(() =>
            DevelopmentMailpitDelivery.Register(services, false, true));
        Assert.Empty(services);
    }

    [Fact]
    public void Registration_ResolvesDevelopmentProvider()
    {
        var services = new ServiceCollection();
        DevelopmentMailpitDelivery.Register(services, true, true);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        Assert.IsType<DevelopmentMailpitDelivery>(
            scope.ServiceProvider.GetRequiredService<IContactVerificationDelivery>());
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("::ffff:127.0.0.1", true)]
    [InlineData("192.0.2.1", false)]
    [InlineData("::ffff:192.0.2.1", false)]
    [InlineData(null, false)]
    public void Loopback_RejectsExternalAddresses(string? address, bool expected)
    {
        Assert.Equal(expected, DevelopmentMailpitDelivery.IsLoopback(
            address is null ? null : IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("recipient@example.test", "+12025550100", true)]
    [InlineData("recipient@EXAMPLE.TEST", "+12025550199", true)]
    [InlineData("recipient@example.com", "+12025550100", false)]
    [InlineData("Recipient <recipient@example.test>", "+12025550100", false)]
    [InlineData("recipient@example.test.evil.test", "+12025550100", false)]
    [InlineData("recipient@example.test", "+12025550200", false)]
    [InlineData("recipient@example.test", "+1202555010A", false)]
    [InlineData(null, "+12025550100", false)]
    [InlineData("recipient@example.test", null, false)]
    public void Registration_RequiresTwoFictionalContacts(
        string? email, string? phone, bool expected)
    {
        Assert.Equal(expected,
            DevelopmentMailpitDelivery.IsTestRegistration(email, phone));
    }

    [Fact]
    public void Email_ContainsTheOriginalSecretInTheLocalMessage()
    {
        var id = Guid.NewGuid();
        using var message = DevelopmentMailpitDelivery.CreateMessage(
            id, ContactVerificationChannel.Email, "recipient@example.test", "fictional-token+/=");
        Assert.Equal("recipient@example.test", Assert.Single(message.To).Address);
        Assert.Contains("fictional-token+/=", message.Body);
        Assert.Contains(id.ToString("N"), message.Body);
        Assert.DoesNotContain("fictional-token", message.Subject);
        Assert.False(message.IsBodyHtml);
    }

    [Fact]
    public void Sms_UsesASyntheticInboxAndPreservesLeadingZeroes()
    {
        using var message = DevelopmentMailpitDelivery.CreateMessage(
            Guid.NewGuid(), ContactVerificationChannel.Phone, "+12025550100", "012345");
        Assert.Equal("sms-12025550100@example.test", Assert.Single(message.To).Address);
        Assert.Contains("012345", message.Body);
        Assert.DoesNotContain("012345", message.Subject);
        Assert.Contains("simulated SMS", message.Subject);
    }

    [Theory]
    [InlineData(ContactVerificationChannel.Email, "recipient@example.com", "test")]
    [InlineData(ContactVerificationChannel.Email, "recipient@example.test", "")]
    [InlineData(ContactVerificationChannel.Phone, "+12025550200", "012345")]
    [InlineData(ContactVerificationChannel.Phone, "+12025550100", "12345")]
    [InlineData(ContactVerificationChannel.Phone, "+12025550100", "12a456")]
    [InlineData((ContactVerificationChannel)99, "recipient@example.test", "test")]
    public void Delivery_RejectsInvalidMessages(
        ContactVerificationChannel channel, string destination, string secret)
    {
        Assert.Throws<ArgumentException>(() =>
            DevelopmentMailpitDelivery.CreateMessage(Guid.NewGuid(), channel, destination, secret));
    }
}
