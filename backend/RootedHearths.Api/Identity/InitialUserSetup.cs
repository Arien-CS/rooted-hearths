using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using RootedHearths.Api.Data;

namespace RootedHearths.Api.Identity;

public static class InitialUserSetup
{
    public static async Task<int> RunAsync(
        IServiceProvider services)
    {
        if (Console.IsInputRedirected)
        {
            Console.Error.WriteLine(
                "An interactive terminal is required.");

            return 1;
        }

        await using var scope = services.CreateAsyncScope();

        var userManager = scope.ServiceProvider
            .GetRequiredService<UserManager<ApplicationUser>>();

        var database = scope.ServiceProvider
            .GetRequiredService<RootedHearthsDbContext>();

        if (await userManager.Users.AnyAsync())
        {
            Console.Error.WriteLine(
                "Initial account setup has already been completed.");

            return 1;
        }

        Console.WriteLine("Rooted Hearths Initial Account Setup");
        Console.WriteLine("-----------------------------------");

        Console.Write("Email address: ");
        var email = Console.ReadLine()?.Trim() ?? string.Empty;

        Console.Write("Display name: ");
        var displayName = Console.ReadLine()?.Trim() ?? string.Empty;

        if (email.Length > 256
            || !new EmailAddressAttribute().IsValid(email)
            || string.IsNullOrWhiteSpace(email)
            || string.IsNullOrWhiteSpace(displayName)
            || displayName.Length > 100)
        {
            Console.Error.WriteLine(
                "Invalid email address or display name.");

            return 1;
        }

        var password = ReadPassword("Password: ");
        var confirmation = ReadPassword("Confirm password: ");

        if (password != confirmation)
        {
            Console.Error.WriteLine("Passwords do not match.");
            return 1;
        }

        if (password.Length < 15 || password.Length > 128)
        {
            Console.Error.WriteLine(
                "Password must contain 15 to 128 characters.");

            return 1;
        }

        await using var transaction = await database.Database
            .BeginTransactionAsync(IsolationLevel.Serializable);

        // Prevent concurrent initial account creation.
        if (await userManager.Users.AnyAsync())
        {
            Console.Error.WriteLine(
                "Initial account setup has already been completed.");

            return 1;
        }

        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = email,
            Email = email,
            DisplayName = displayName,
            EmailConfirmed = true
        };

        var result = await userManager.CreateAsync(
            user, password);

        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
            {
                Console.Error.WriteLine(error.Description);
            }

            return 1;
        }

        await transaction.CommitAsync();

        Console.WriteLine(
            "Initial account created successfully.");

        return 0;
    }

    private static string ReadPassword(string prompt)
    {
        Console.Write(prompt);

        var password = new StringBuilder();

        while (true)
        {
            var key = Console.ReadKey(intercept: true);

            if (key.Key == ConsoleKey.Enter)
            {
                break;
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (password.Length > 0)
                {
                    password.Length--;
                }
            }
            else if (!char.IsControl(key.KeyChar))
            {
                password.Append(key.KeyChar);
            }
        }

        Console.WriteLine();

        return password.ToString();
    }
}