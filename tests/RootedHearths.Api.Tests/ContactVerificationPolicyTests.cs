using Microsoft.AspNetCore.Identity;
using RootedHearths.Api.Identity;
using Xunit;

namespace RootedHearths.Api.Tests;

public class ContactVerificationPolicyTests
{
    private const string Email = "Recipient@Example.Test";
    private const string NormalizedEmail = "RECIPIENT@EXAMPLE.TEST";
    private const string Phone = "+15551234567";

    private readonly ILookupNormalizer _normalizer =
        new UpperInvariantLookupNormalizer();

    private static ApplicationUser VerifiedUser() => new()
    {
        Id = Guid.NewGuid(),
        Email = Email,
        NormalizedEmail = NormalizedEmail,
        EmailConfirmed = true,
        PhoneNumber = Phone,
        PhoneNumberConfirmed = true
    };

    [Theory]
    [InlineData(null, null)]
    [InlineData("  Mixed.Case@Example.Test  ", "MIXED.CASE@EXAMPLE.TEST")]
    [InlineData("recipient+invitation@example.test", "RECIPIENT+INVITATION@EXAMPLE.TEST")]
    [InlineData("café@example.test", "CAFÉ@EXAMPLE.TEST")]
    public void EmailNormalization_AcceptsValidOptionalAddresses(
        string? input, string? expected)
    {
        Assert.True(ContactVerificationPolicy.TryNormalizeEmail(
            input, _normalizer, out var normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-an-email")]
    [InlineData("Recipient <recipient@example.test>")]
    [InlineData("recipient@example.test,other@example.test")]
    [InlineData("recipient@example.test\r\nBcc: other@example.test")]
    [InlineData("\trecipient@example.test")]
    [InlineData("recipient@example.test\n")]
    [InlineData("reci\0pient@example.test")]
    [InlineData("recipient@example.test\u0085")]
    [InlineData("recipient@")]
    public void EmailNormalization_RejectsMalformedAndControlCharacterInput(
        string input)
    {
        Assert.False(ContactVerificationPolicy.TryNormalizeEmail(
            input, _normalizer, out var normalized));
        Assert.Null(normalized);
    }

    [Fact]
    public void EmailNormalization_RejectsMalformedUnicode()
    {
        var input = "\uD800@example.test";

        Assert.False(ContactVerificationPolicy.TryNormalizeEmail(
            input, _normalizer, out var normalized));
        Assert.Null(normalized);
    }

    [Fact]
    public void EmailNormalization_RejectsOverlongInput()
    {
        var input = "recipient@" + new string('a', 256) + ".test";

        Assert.False(ContactVerificationPolicy.TryNormalizeEmail(
            input, _normalizer, out var normalized));
        Assert.Null(normalized);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("+12")]
    [InlineData(Phone)]
    [InlineData("+123456789012345")]
    public void PhoneValidation_AcceptsCanonicalOptionalNumbers(string? phone)
    {
        Assert.True(ContactVerificationPolicy.IsCanonicalPhone(phone));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("15551234567")]
    [InlineData(" +15551234567")]
    [InlineData("+15551234567 ")]
    [InlineData("+")]
    [InlineData("+1")]
    [InlineData("+015551234567")]
    [InlineData("+1234567890123456")]
    [InlineData("+1-555-123-4567")]
    [InlineData("+1\u0662")]
    [InlineData("+15551234567\n")]
    public void PhoneValidation_RejectsNoncanonicalNumbers(string phone)
    {
        Assert.False(ContactVerificationPolicy.IsCanonicalPhone(phone));
    }

    [Theory]
    [InlineData(NormalizedEmail, null)]
    [InlineData(null, Phone)]
    [InlineData(NormalizedEmail, Phone)]
    public void RecipientMatching_AcceptsEverySpecifiedVerifiedContact(
        string? email, string? phone)
    {
        var user = VerifiedUser();

        Assert.True(ContactVerificationPolicy.MatchesVerifiedRecipient(
            user, email, phone, _normalizer));
    }

    [Fact]
    public void RecipientMatching_EmailOnlyDoesNotRequirePhoneVerification()
    {
        var user = VerifiedUser();
        user.PhoneNumber = null;
        user.PhoneNumberConfirmed = false;

        Assert.True(ContactVerificationPolicy.MatchesVerifiedRecipient(
            user, NormalizedEmail, null, _normalizer));
    }

    [Fact]
    public void RecipientMatching_PhoneOnlyDoesNotRequireEmailVerification()
    {
        var user = VerifiedUser();
        user.Email = null;
        user.NormalizedEmail = null;
        user.EmailConfirmed = false;

        Assert.True(ContactVerificationPolicy.MatchesVerifiedRecipient(
            user, null, Phone, _normalizer));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData(null, "")]
    [InlineData("OTHER@EXAMPLE.TEST", Phone)]
    [InlineData(NormalizedEmail, "+15551234568")]
    [InlineData(Email, Phone)]
    [InlineData(" RECIPIENT@EXAMPLE.TEST ", Phone)]
    [InlineData(NormalizedEmail, "+1 5551234567")]
    public void RecipientMatching_RejectsAbsentInvalidOrMismatchedTargets(
        string? email, string? phone)
    {
        var user = VerifiedUser();

        Assert.False(ContactVerificationPolicy.MatchesVerifiedRecipient(
            user, email, phone, _normalizer));
    }

    [Theory]
    [InlineData(null, NormalizedEmail, true)]
    [InlineData(Email, null, true)]
    [InlineData(Email, NormalizedEmail, false)]
    [InlineData("changed@example.test", NormalizedEmail, true)]
    [InlineData("not-an-email", NormalizedEmail, true)]
    [InlineData(Email, Email, true)]
    public void RecipientMatching_RequiresCurrentNormalizedAndConfirmedEmail(
        string? email, string? normalizedEmail, bool confirmed)
    {
        var user = VerifiedUser();
        user.Email = email;
        user.NormalizedEmail = normalizedEmail;
        user.EmailConfirmed = confirmed;

        Assert.False(ContactVerificationPolicy.MatchesVerifiedRecipient(
            user, NormalizedEmail, null, _normalizer));

        // A verified phone must not compensate for an unverified or invalid email.
        Assert.False(ContactVerificationPolicy.MatchesVerifiedRecipient(
            user, NormalizedEmail, Phone, _normalizer));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(Phone, false)]
    [InlineData("+15551234568", true)]
    [InlineData("+1 5551234567", true)]
    [InlineData("+15551234567 ", true)]
    public void RecipientMatching_RequiresCurrentCanonicalAndConfirmedPhone(
        string? phone, bool confirmed)
    {
        var user = VerifiedUser();
        user.PhoneNumber = phone;
        user.PhoneNumberConfirmed = confirmed;

        Assert.False(ContactVerificationPolicy.MatchesVerifiedRecipient(
            user, null, Phone, _normalizer));

        // A verified email must not compensate for an unverified or invalid phone.
        Assert.False(ContactVerificationPolicy.MatchesVerifiedRecipient(
            user, NormalizedEmail, Phone, _normalizer));
    }

    [Fact]
    public void RecipientMatching_AcceptsConsistentlyNormalizedUnicodeEmail()
    {
        var user = VerifiedUser();
        user.Email = "café@example.test";
        user.NormalizedEmail = "CAFÉ@EXAMPLE.TEST";

        Assert.True(ContactVerificationPolicy.MatchesVerifiedRecipient(
            user, "CAFÉ@EXAMPLE.TEST", null, _normalizer));
    }
}
