using Microsoft.EntityFrameworkCore;
using RootedHearths.Api.Data;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<RootedHearthsDbContext>(
    options =>
    {
        var connectionString =
            builder.Configuration.GetConnectionString(
                "RootedHearths");

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Database connection is not configured.");
        }

        options.UseNpgsql(connectionString);
    });

var app = builder.Build();

app.MapGet("/api/health", () => Results.Ok(new
{
    Status = "healthy",
    Application = "Rooted Hearths"
}));

app.Run();

public partial class Program { }