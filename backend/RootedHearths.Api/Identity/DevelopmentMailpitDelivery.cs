using System.Net;
using System.Net.Mail;

namespace RootedHearths.Api.Identity;

/// <summary>
/// Local development only. Never sends to real contacts or confirms ownership.
/// Both channels are captured in Mailpit's loopback-only SMTP inbox.
/// </summary>
public sealed class DevelopmentMailpitDelivery : IContactVerificationDelivery
{
    public const string ConfigurationKey = "Registration:DevelopmentMailpitEnabled";

    public static void Register(
        IServiceCollection services, bool isDevelopment, bool enabled)
    {
        if (!enabled)
        {
            return;
        }

        if (!isDevelopment)
        {
            throw new InvalidOperationException(
                "Development Mailpit delivery cannot be enabled outside Development.");
        }

        services.AddScoped<DevelopmentMailpitDelivery>();
        services.AddScoped<IContactVerificationDelivery>(provider =>
            provider.GetRequiredService<DevelopmentMailpitDelivery>());
    }

    public static bool IsLoopback(IPAddress? address) =>
        address is not null && IPAddress.IsLoopback(
            address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);

    public static bool IsTestRegistration(string? email, string? phone) =>
        IsTestEmail(email) && IsTestPhone(phone);

    private static bool IsTestEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Any(char.IsControl))
        {
            return false;
        }

        var value = email.Trim();
        return MailAddress.TryCreate(value, out var address)
            && string.Equals(address.Address, value, StringComparison.Ordinal)
            && string.Equals(address.Host, "example.test", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsTestPhone(string? phone) =>
        phone is not null
        && phone.Length == 12
        && phone.StartsWith("+120255501", StringComparison.Ordinal)
        && phone.Skip(10).All(char.IsAsciiDigit);

    public static MailMessage CreateMessage(
        Guid challengeId, ContactVerificationChannel channel,
        string destination, string verificationSecret)
    {
        if (challengeId == Guid.Empty
            || string.IsNullOrWhiteSpace(verificationSecret)
            || verificationSecret.Length > 4096
            || verificationSecret.Any(char.IsControl))
        {
            throw new ArgumentException("Invalid development verification message.");
        }

        var recipient = channel switch
        {
            ContactVerificationChannel.Email when IsTestEmail(destination) =>
                destination.Trim(),
            ContactVerificationChannel.Phone when IsTestPhone(destination)
                && verificationSecret.Length == 6
                && verificationSecret.All(char.IsAsciiDigit) =>
                $"sms-{destination[1..]}@example.test",
            _ => throw new ArgumentException("Invalid development verification destination.")
        };

        return new MailMessage("noreply@example.test", recipient)
        {
            Subject = channel == ContactVerificationChannel.Email
                ? "Rooted Hearths development email verification"
                : "Rooted Hearths simulated SMS verification",
            Body = $"Development only. Enter the following code in Rooted Hearths:\n\n{verificationSecret}\n\nChallenge: {challengeId:N}",
            IsBodyHtml = false
        };
    }

    public async Task DeliverAsync(
        Guid challengeId, ContactVerificationChannel channel,
        string destination, string verificationSecret,
        CancellationToken cancellationToken = default)
    {
        using var message = CreateMessage(
            challengeId, channel, destination, verificationSecret);
        using var client = new SmtpClient("127.0.0.1", 1025)
        {
            DeliveryMethod = SmtpDeliveryMethod.Network,
            UseDefaultCredentials = false,
            EnableSsl = false
        };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await client.SendMailAsync(message, timeout.Token);
    }
}
