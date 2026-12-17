var builder = WebApplication.CreateBuilder(args);

var app = builder.Build();

app.MapGet("/api/health", () => Results.Ok(new
{
    Status = "healthy",
    Application = "Rooted Hearths"
}));

app.Run();
public partial class Program { }