using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using RootedHearths.Api.Calendar;
using RootedHearths.Api.Data;
using RootedHearths.Api.Households;
using RootedHearths.Api.Identity;
using Xunit;

namespace RootedHearths.Api.Tests;

[Collection("PostgreSQL integration")]
public class CalendarIntegrationTests
{
    private const string TestPassword = "FictionalCalendarPassword-2026";

    private static WebApplicationFactory<Program> CreateFactory(WebApplicationFactory<Program> factory)
    {
        var connectionString = Environment.GetEnvironmentVariable("ROOTED_HEARTHS_TEST_CONNECTION")
            ?? throw new InvalidOperationException("Test database connection is missing.");
        var connection = new NpgsqlConnectionStringBuilder(connectionString);
        if (connection.Database != "rooted_hearths_test"
            || connection.Username != "rooted_hearths_test_app"
            || connection.Host is not ("localhost" or "127.0.0.1" or "::1"))
            throw new InvalidOperationException("Calendar tests require the isolated test database.");

        return factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration(
            (_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:RootedHearths"] = connectionString
            })));
    }

    private static HttpClient Client(WebApplicationFactory<Program> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false, HandleCookies = true
        });

    private static async Task<string> CsrfAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/auth/csrf");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var cookie = response.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("XSRF-TOKEN="));
        return Uri.UnescapeDataString(cookie.Split(';')[0]["XSRF-TOKEN=".Length..]);
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string url, object body, bool csrf = true)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        if (csrf) request.Headers.Add("X-XSRF-TOKEN", await CsrfAsync(client));
        return await client.SendAsync(request);
    }

    private static async Task SignInAsync(HttpClient client, string email)
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/auth/login",
            new { Email = email, Password = TestPassword });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private sealed record Fixture(Guid HouseholdId, Guid OtherHouseholdId,
        ApplicationUser Owner, ApplicationUser Member, ApplicationUser Outsider);

    private static async Task<Fixture> SeedAsync(WebApplicationFactory<Program> factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
        await db.Database.MigrateAsync();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        async Task<ApplicationUser> UserAsync()
        {
            var email = $"calendar-{Guid.NewGuid():N}@example.test";
            var user = new ApplicationUser
            {
                Id = Guid.NewGuid(), UserName = email, Email = email,
                EmailConfirmed = true, DisplayName = "Fictional calendar test user"
            };
            Assert.True((await manager.CreateAsync(user, TestPassword)).Succeeded);
            return user;
        }

        var owner = await UserAsync();
        var member = await UserAsync();
        var outsider = await UserAsync();
        var home = new Household { Name = "Fictional calendar household" };
        var other = new Household { Name = "Fictional other household" };
        db.Households.AddRange(home, other);
        db.HouseholdMemberships.AddRange(
            new HouseholdMembership { HouseholdId = home.Id, UserId = owner.Id, Role = HouseholdRole.Owner, Status = MembershipStatus.Active },
            new HouseholdMembership { HouseholdId = home.Id, UserId = member.Id, Role = HouseholdRole.Member, Status = MembershipStatus.Active },
            new HouseholdMembership { HouseholdId = other.Id, UserId = outsider.Id, Role = HouseholdRole.Owner, Status = MembershipStatus.Active });
        await db.SaveChangesAsync();
        return new(home.Id, other.Id, owner, member, outsider);
    }

    private static async Task CleanupAsync(WebApplicationFactory<Program> factory, Fixture fixture)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
        var households = new[] { fixture.HouseholdId, fixture.OtherHouseholdId };
        var users = new[] { fixture.Owner.Id, fixture.Member.Id, fixture.Outsider.Id };
        await db.CalendarEvents.Where(e => households.Contains(e.HouseholdId)).ExecuteDeleteAsync();
        await db.HouseholdMemberships.Where(m => households.Contains(m.HouseholdId)).ExecuteDeleteAsync();
        await db.Households.Where(h => households.Contains(h.Id)).ExecuteDeleteAsync();
        await db.Users.Where(u => users.Contains(u.Id)).ExecuteDeleteAsync();
    }

    private static Task ExpectAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        using (response)
        {
            Assert.Equal(status, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore == true);
        }
        return Task.CompletedTask;
    }

    private static string Base(Guid household) => $"/api/households/{household}/calendar/events";
    private const string Window = "?startsAtUtc=2027-03-14T06:00:00Z&endsAtUtc=2027-03-15T05:00:00Z"
        + "&startDate=2027-03-14&endDateExclusive=2027-03-15";

    private static CalendarEventRequest Timed() => new("Fictional meeting", null, null, false,
        "2027-03-14T05:00:00Z", "2027-03-14T08:00:00Z", "America/Chicago", null, null, null);

    private static async Task<CalendarEventDto> BodyAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        using (response)
        {
            Assert.Equal(status, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore == true);
            return Assert.IsType<CalendarEventDto>(await response.Content.ReadFromJsonAsync<CalendarEventDto>());
        }
    }

    private static async Task<CalendarEventDto[]> ListAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore == true);
        return Assert.IsType<CalendarEventDto[]>(await response.Content.ReadFromJsonAsync<CalendarEventDto[]>());
    }

    [Fact]
    public async Task Calendar_SharedLifecycleRequiresActiveMembershipCsrfAndMatchingRevision()
    {
        using var root = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(root);
        using var owner = Client(factory);
        using var member = Client(factory);
        using var outsider = Client(factory);
        using var anonymous = Client(factory);
        var fixture = await SeedAsync(factory);
        var url = Base(fixture.HouseholdId);
        var otherUrl = Base(fixture.OtherHouseholdId);

        try
        {
            await ExpectAsync(await anonymous.GetAsync(url + Window), HttpStatusCode.Unauthorized);
            await SignInAsync(owner, fixture.Owner.Email!);
            await SignInAsync(member, fixture.Member.Email!);
            await SignInAsync(outsider, fixture.Outsider.Email!);
            await ExpectAsync(await outsider.GetAsync(url + Window), HttpStatusCode.NotFound);
            await ExpectAsync(await SendAsync(outsider, HttpMethod.Post, url, Timed()), HttpStatusCode.NotFound);
            await ExpectAsync(await SendAsync(member, HttpMethod.Post, url, Timed(), false), HttpStatusCode.BadRequest);
            await ExpectAsync(await SendAsync(member, HttpMethod.Post, url,
                Timed() with { TimeZoneId = "Not/AZone" }), HttpStatusCode.BadRequest);
            await ExpectAsync(await SendAsync(member, HttpMethod.Post, url,
                Timed() with { Color = "#ff0000" }), HttpStatusCode.BadRequest);
            await ExpectAsync(await member.GetAsync(url), HttpStatusCode.BadRequest);

            var timed = await BodyAsync(await SendAsync(member, HttpMethod.Post, url, Timed()), HttpStatusCode.Created);
            Assert.Equal(fixture.Member.Id, timed.CreatedByUserId);
            Assert.Equal(fixture.HouseholdId, timed.HouseholdId);
            Assert.Equal(1L, timed.Revision);
            Assert.Equal(CalendarEventColors.Default, timed.Color);
            Assert.Equal(CalendarEventVisibility.Shared, timed.Visibility);
            var eventUrl = url + "/" + timed.Id;

            var allDay = await BodyAsync(await SendAsync(owner, HttpMethod.Post, url,
                new CalendarEventRequest("Fictional all-day", null, null, true, null, null, null,
                    "2027-03-14", "2027-03-15", null, "rose")), HttpStatusCode.Created);
            Assert.Equal("rose", allDay.Color);
            // Bypassing the HTTP validator must still fail at the database.
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
                var violation = await Assert.ThrowsAsync<PostgresException>(() =>
                    db.CalendarEvents.Where(e => e.Id == allDay.Id)
                        .ExecuteUpdateAsync(setters => setters.SetProperty(e => e.Color, "invalid")));
                Assert.Equal(PostgresErrorCodes.CheckViolation, violation.SqlState);
                Assert.Equal("ck_calendar_event_color", violation.ConstraintName);
            }
            var boundary = await BodyAsync(await SendAsync(owner, HttpMethod.Post, url,
                Timed() with { StartsAtUtc = "2027-03-15T05:00:00Z", EndsAtUtc = "2027-03-15T06:00:00Z" }),
                HttpStatusCode.Created);
            var visible = await ListAsync(owner, url + Window);
            Assert.Contains(visible, e => e.Id == timed.Id);
            Assert.Contains(visible, e => e.Id == allDay.Id && e.Color == "rose");
            Assert.DoesNotContain(visible, e => e.Id == boundary.Id);

            await ExpectAsync(await outsider.GetAsync(eventUrl), HttpStatusCode.NotFound);
            await ExpectAsync(await outsider.GetAsync(otherUrl + "/" + timed.Id), HttpStatusCode.NotFound);
            await ExpectAsync(await SendAsync(outsider, HttpMethod.Put, otherUrl + "/" + timed.Id,
                Timed() with { ExpectedRevision = 1, Color = "amber" }), HttpStatusCode.NotFound);
            await ExpectAsync(await SendAsync(outsider, HttpMethod.Post, eventUrl + "/delete",
                new CalendarRevisionRequest(1)), HttpStatusCode.NotFound);

            // Shared records are editable by any active member; no ownership escalation.
            await ExpectAsync(await SendAsync(owner, HttpMethod.Put, eventUrl,
                Timed() with { ExpectedRevision = 1 }, false), HttpStatusCode.BadRequest);
            await ExpectAsync(await SendAsync(member, HttpMethod.Post, eventUrl + "/delete",
                new CalendarRevisionRequest(1), false), HttpStatusCode.BadRequest);
            await ExpectAsync(await SendAsync(owner, HttpMethod.Put, eventUrl,
                Timed() with { Color = "invalid", ExpectedRevision = 1 }), HttpStatusCode.BadRequest);
            var edited = await BodyAsync(await SendAsync(owner, HttpMethod.Put, eventUrl,
                Timed() with { Title = "Updated meeting", ExpectedRevision = 1, Color = "sage" }), HttpStatusCode.OK);
            Assert.Equal(2L, edited.Revision);
            Assert.Equal(fixture.Member.Id, edited.CreatedByUserId);
            Assert.Equal("sage", edited.Color);
            Assert.Equal("sage", (await BodyAsync(await member.GetAsync(eventUrl), HttpStatusCode.OK)).Color);
            await ExpectAsync(await SendAsync(member, HttpMethod.Put, eventUrl,
                Timed() with { ExpectedRevision = 1, Color = "amber" }), HttpStatusCode.Conflict);
            await ExpectAsync(await SendAsync(member, HttpMethod.Post, eventUrl + "/delete",
                new CalendarRevisionRequest(1)), HttpStatusCode.Conflict);
            var deleted = await BodyAsync(await SendAsync(member, HttpMethod.Post, eventUrl + "/delete",
                new CalendarRevisionRequest(2)), HttpStatusCode.OK);
            Assert.NotNull(deleted.DeletedAtUtc);
            Assert.Equal(3L, deleted.Revision);
            Assert.Equal("sage", deleted.Color);
            await ExpectAsync(await owner.GetAsync(eventUrl), HttpStatusCode.NotFound);
            Assert.DoesNotContain(await ListAsync(owner, url + Window), e => e.Id == timed.Id);
            Assert.Contains(await ListAsync(owner, url + Window + "&deleted=true"), e => e.Id == timed.Id && e.Color == "sage");
            await ExpectAsync(await SendAsync(outsider, HttpMethod.Post, eventUrl + "/restore",
                new CalendarRevisionRequest(3)), HttpStatusCode.NotFound);
            await ExpectAsync(await SendAsync(owner, HttpMethod.Post, eventUrl + "/restore",
                new CalendarRevisionRequest(2)), HttpStatusCode.Conflict);
            await ExpectAsync(await SendAsync(owner, HttpMethod.Post, eventUrl + "/restore",
                new CalendarRevisionRequest(3), false), HttpStatusCode.BadRequest);
            var restored = await BodyAsync(await SendAsync(owner, HttpMethod.Post, eventUrl + "/restore",
                new CalendarRevisionRequest(3)), HttpStatusCode.OK);
            Assert.Equal(4L, restored.Revision);
            Assert.Null(restored.DeletedAtUtc);
            Assert.Equal("Updated meeting", restored.Title);
            Assert.Equal("sage", restored.Color);

            // Keep the authenticated cookie; changing the membership must still deny access.
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
                var membership = await db.HouseholdMemberships.SingleAsync(m =>
                    m.HouseholdId == fixture.HouseholdId && m.UserId == fixture.Member.Id);
                membership.Status = MembershipStatus.Revoked;
                await db.SaveChangesAsync();
            }
            await ExpectAsync(await member.GetAsync(url + Window), HttpStatusCode.NotFound);
            await ExpectAsync(await member.GetAsync(eventUrl), HttpStatusCode.NotFound);
            await ExpectAsync(await SendAsync(member, HttpMethod.Put, eventUrl,
                Timed() with { ExpectedRevision = 4, Color = "teal" }), HttpStatusCode.NotFound);
            await ExpectAsync(await SendAsync(member, HttpMethod.Post, url, Timed()), HttpStatusCode.NotFound);

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
                var household = await db.Households.SingleAsync(h => h.Id == fixture.HouseholdId);
                household.DeletedAtUtc = DateTimeOffset.UtcNow;
                household.DeletedByUserId = fixture.Owner.Id;
                await db.SaveChangesAsync();
            }
            await ExpectAsync(await owner.GetAsync(url + Window), HttpStatusCode.NotFound);
            await ExpectAsync(await SendAsync(owner, HttpMethod.Post, eventUrl + "/delete",
                new CalendarRevisionRequest(4)), HttpStatusCode.NotFound);
        }
        finally
        {
            await CleanupAsync(factory, fixture);
        }
    }

    [Fact]
    public async Task Calendar_PrivateEventsAreCreatorOnlyAcrossListsReadsWritesAndRecovery()
    {
        using var root = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(root);
        using var owner = Client(factory);
        using var member = Client(factory);
        using var outsider = Client(factory);
        var fixture = await SeedAsync(factory);
        var url = Base(fixture.HouseholdId);

        try
        {
            await SignInAsync(owner, fixture.Owner.Email!);
            await SignInAsync(member, fixture.Member.Email!);
            await SignInAsync(outsider, fixture.Outsider.Email!);

            await ExpectAsync(await SendAsync(member, HttpMethod.Post, url,
                Timed() with { Visibility = "public" }), HttpStatusCode.BadRequest);
            var personal = await BodyAsync(await SendAsync(member, HttpMethod.Post, url,
                Timed() with { Title = "Private fictional member event", Visibility = "private", Color = "rose" }),
                HttpStatusCode.Created);
            Assert.Equal(fixture.Member.Id, personal.CreatedByUserId);
            Assert.Equal("private", personal.Visibility);
            var personalUrl = url + "/" + personal.Id;

            var ownerPersonal = await BodyAsync(await SendAsync(owner, HttpMethod.Post, url,
                new CalendarEventRequest("Private fictional all-day event", null, null, true,
                    null, null, null, "2027-03-14", "2027-03-15", null, Visibility: "private")),
                HttpStatusCode.Created);
            var ownerPersonalUrl = url + "/" + ownerPersonal.Id;

            var shared = await BodyAsync(await SendAsync(member, HttpMethod.Post, url, Timed()),
                HttpStatusCode.Created);
            var sharedUrl = url + "/" + shared.Id;
            Assert.Equal("shared", shared.Visibility);

            var ownerList = await ListAsync(owner, url + Window);
            Assert.Equal(2, ownerList.Length);
            Assert.Contains(ownerList, e => e.Id == shared.Id);
            Assert.Contains(ownerList, e => e.Id == ownerPersonal.Id && e.Visibility == "private");
            Assert.DoesNotContain(ownerList, e => e.Id == personal.Id);
            var memberList = await ListAsync(member, url + Window);
            Assert.Equal(2, memberList.Length);
            Assert.Contains(memberList, e => e.Id == personal.Id && e.Visibility == "private");
            Assert.DoesNotContain(memberList, e => e.Id == ownerPersonal.Id);

            Assert.Equal("private", (await BodyAsync(await member.GetAsync(personalUrl),
                HttpStatusCode.OK)).Visibility);
            await ExpectAsync(await owner.GetAsync(personalUrl), HttpStatusCode.NotFound);
            await ExpectAsync(await member.GetAsync(ownerPersonalUrl), HttpStatusCode.NotFound);
            await ExpectAsync(await outsider.GetAsync(personalUrl), HttpStatusCode.NotFound);
            await ExpectAsync(await outsider.GetAsync(Base(fixture.OtherHouseholdId) + "/" + personal.Id),
                HttpStatusCode.NotFound);

            // A guessed ID and even the exact revision cannot bypass visibility.
            await ExpectAsync(await SendAsync(owner, HttpMethod.Put, personalUrl,
                Timed() with { ExpectedRevision = 1, Visibility = "shared" }), HttpStatusCode.NotFound);
            await ExpectAsync(await SendAsync(owner, HttpMethod.Put, personalUrl,
                Timed() with { ExpectedRevision = 999, Visibility = "shared" }), HttpStatusCode.NotFound);
            await ExpectAsync(await SendAsync(owner, HttpMethod.Post, personalUrl + "/delete",
                new CalendarRevisionRequest(1)), HttpStatusCode.NotFound);

            // An owner may still edit shared contents, but not change its creator's visibility.
            await ExpectAsync(await SendAsync(owner, HttpMethod.Put, sharedUrl,
                Timed() with { ExpectedRevision = 1, Visibility = "private" }), HttpStatusCode.Forbidden);
            var sharedEdit = await BodyAsync(await SendAsync(owner, HttpMethod.Put, sharedUrl,
                Timed() with { ExpectedRevision = 1, Title = "Shared update" }), HttpStatusCode.OK);
            Assert.Equal("shared", sharedEdit.Visibility);
            Assert.Equal(fixture.Member.Id, sharedEdit.CreatedByUserId);

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
                var violation = await Assert.ThrowsAsync<PostgresException>(() =>
                    db.CalendarEvents.Where(e => e.Id == personal.Id)
                        .ExecuteUpdateAsync(setters => setters.SetProperty(e => e.Visibility, "unknown")));
                Assert.Equal(PostgresErrorCodes.CheckViolation, violation.SqlState);
                Assert.Equal("ck_calendar_event_visibility", violation.ConstraintName);
            }

            // Null or omitted visibility (older clients) must not publish an event.
            var privateEdit = await BodyAsync(await SendAsync(member, HttpMethod.Put, personalUrl,
                Timed() with { ExpectedRevision = 1, Title = "Private edit" }), HttpStatusCode.OK);
            Assert.Equal("private", privateEdit.Visibility);
            Assert.Equal("rose", privateEdit.Color);
            await ExpectAsync(await SendAsync(member, HttpMethod.Put, personalUrl,
                Timed() with { ExpectedRevision = 1, Visibility = "shared" }), HttpStatusCode.Conflict);
            await ExpectAsync(await SendAsync(member, HttpMethod.Put, personalUrl,
                Timed() with { ExpectedRevision = 2, Visibility = "shared" }, false), HttpStatusCode.BadRequest);

            var deleted = await BodyAsync(await SendAsync(member, HttpMethod.Post, personalUrl + "/delete",
                new CalendarRevisionRequest(2)), HttpStatusCode.OK);
            Assert.Equal("private", deleted.Visibility);
            Assert.NotNull(deleted.DeletedAtUtc);
            Assert.DoesNotContain(await ListAsync(member, url + Window), e => e.Id == personal.Id);
            Assert.Empty(await ListAsync(owner, url + Window + "&deleted=true"));
            Assert.Equal(personal.Id, Assert.Single(await ListAsync(member, url + Window + "&deleted=true")).Id);
            await ExpectAsync(await SendAsync(owner, HttpMethod.Post, personalUrl + "/restore",
                new CalendarRevisionRequest(3)), HttpStatusCode.NotFound);

            var restored = await BodyAsync(await SendAsync(member, HttpMethod.Post, personalUrl + "/restore",
                new CalendarRevisionRequest(3)), HttpStatusCode.OK);
            Assert.Equal("private", restored.Visibility);
            Assert.Null(restored.DeletedAtUtc);
            await ExpectAsync(await owner.GetAsync(personalUrl), HttpStatusCode.NotFound);

            // Sharing and unsharing are explicit creator-controlled revisioned edits.
            var published = await BodyAsync(await SendAsync(member, HttpMethod.Put, personalUrl,
                Timed() with { ExpectedRevision = 4, Visibility = "shared" }), HttpStatusCode.OK);
            Assert.Equal("shared", published.Visibility);
            Assert.Contains(await ListAsync(owner, url + Window), e => e.Id == personal.Id);
            Assert.Equal("shared", (await BodyAsync(await owner.GetAsync(personalUrl), HttpStatusCode.OK)).Visibility);
            var hiddenAgain = await BodyAsync(await SendAsync(member, HttpMethod.Put, personalUrl,
                Timed() with { ExpectedRevision = 5, Visibility = "private" }), HttpStatusCode.OK);
            Assert.Equal("private", hiddenAgain.Visibility);
            Assert.DoesNotContain(await ListAsync(owner, url + Window), e => e.Id == personal.Id);
            await ExpectAsync(await owner.GetAsync(personalUrl), HttpStatusCode.NotFound);
            await ExpectAsync(await SendAsync(owner, HttpMethod.Put, personalUrl,
                Timed() with { ExpectedRevision = 5, Visibility = "shared" }), HttpStatusCode.NotFound);

            // Neither administrator nor owner privileges override personal privacy,
            // and even a private event's creator must retain active membership.
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
                var membership = await db.HouseholdMemberships.SingleAsync(m =>
                    m.HouseholdId == fixture.HouseholdId && m.UserId == fixture.Member.Id);
                membership.Role = HouseholdRole.Administrator;
                await db.SaveChangesAsync();
            }
            await ExpectAsync(await member.GetAsync(ownerPersonalUrl), HttpStatusCode.NotFound);
            await ExpectAsync(await SendAsync(member, HttpMethod.Post, ownerPersonalUrl + "/delete",
                new CalendarRevisionRequest(1)), HttpStatusCode.NotFound);

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
                var membership = await db.HouseholdMemberships.SingleAsync(m =>
                    m.HouseholdId == fixture.HouseholdId && m.UserId == fixture.Member.Id);
                membership.Status = MembershipStatus.Revoked;
                await db.SaveChangesAsync();
            }
            await ExpectAsync(await member.GetAsync(url + Window), HttpStatusCode.NotFound);
            await ExpectAsync(await member.GetAsync(personalUrl), HttpStatusCode.NotFound);
            await ExpectAsync(await SendAsync(member, HttpMethod.Post, personalUrl + "/delete",
                new CalendarRevisionRequest(6)), HttpStatusCode.NotFound);

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
                var household = await db.Households.SingleAsync(h => h.Id == fixture.HouseholdId);
                household.DeletedAtUtc = DateTimeOffset.UtcNow;
                household.DeletedByUserId = fixture.Owner.Id;
                await db.SaveChangesAsync();
            }
            await ExpectAsync(await owner.GetAsync(ownerPersonalUrl), HttpStatusCode.NotFound);
            await ExpectAsync(await owner.GetAsync(url + Window + "&deleted=true"), HttpStatusCode.NotFound);
        }
        finally
        {
            await CleanupAsync(factory, fixture);
        }
    }

    [Fact]
    public async Task Calendar_RecurrenceStorageIsAdditiveAndUnreleasedSeriesAreNotAccessible()
    {
        using var root = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(root);
        using var owner = Client(factory);
        using var member = Client(factory);
        var fixture = await SeedAsync(factory);
        var url = Base(fixture.HouseholdId);

        try
        {
            await SignInAsync(owner, fixture.Owner.Email!);
            await SignInAsync(member, fixture.Member.Email!);
            // Long ordinary events still work; the duration cap is only for repeating events.
            var normal = await BodyAsync(await SendAsync(owner, HttpMethod.Post, url,
                Timed() with { EndsAtUtc = "2027-05-01T00:00:00Z" }), HttpStatusCode.Created);
            var series = await BodyAsync(await SendAsync(owner, HttpMethod.Post, url,
                Timed() with { Visibility = "private", Color = "sage" }), HttpStatusCode.Created);
            var seriesUrl = url + "/" + series.Id;

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
                var initial = await db.CalendarEvents.AsNoTracking().SingleAsync(e => e.Id == series.Id);
                Assert.Null(initial.RecurrenceFrequency);
                Assert.Null(initial.RecurrenceInterval);
                Assert.Null(initial.RecurrenceCount);
                Assert.Null(initial.RecurrenceUntilDate);

                var query = db.CalendarEvents.Where(e => e.Id == series.Id);

                static async Task ExpectConstraintAsync(Func<Task<int>> update, string constraint)
                {
                    var error = await Assert.ThrowsAsync<PostgresException>(update);
                    Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
                    Assert.Equal(constraint, error.ConstraintName);
                }

                // A database write must not be able to bypass the rule shape,
                // including SQL CHECK's three-valued logic for nulls.
                await ExpectConstraintAsync(() => query.ExecuteUpdateAsync(setters =>
                    setters.SetProperty(e => e.RecurrenceInterval, (int?)1)),
                    "ck_calendar_event_recurrence");
                await ExpectConstraintAsync(() => query.ExecuteUpdateAsync(setters =>
                    setters.SetProperty(e => e.RecurrenceFrequency, "weekly")),
                    "ck_calendar_event_recurrence");
                await ExpectConstraintAsync(() => query.ExecuteUpdateAsync(setters =>
                    setters.SetProperty(e => e.RecurrenceFrequency, "hourly")
                        .SetProperty(e => e.RecurrenceInterval, (int?)1)),
                    "ck_calendar_event_recurrence");
                await ExpectConstraintAsync(() => query.ExecuteUpdateAsync(setters =>
                    setters.SetProperty(e => e.RecurrenceFrequency, "weekly")
                        .SetProperty(e => e.RecurrenceInterval, (int?)0)),
                    "ck_calendar_event_recurrence");
                await ExpectConstraintAsync(() => query.ExecuteUpdateAsync(setters =>
                    setters.SetProperty(e => e.RecurrenceFrequency, "weekly")
                        .SetProperty(e => e.RecurrenceInterval, (int?)1)
                        .SetProperty(e => e.RecurrenceCount, (int?)1001)),
                    "ck_calendar_event_recurrence");
                await ExpectConstraintAsync(() => query.ExecuteUpdateAsync(setters =>
                    setters.SetProperty(e => e.RecurrenceFrequency, "weekly")
                        .SetProperty(e => e.RecurrenceInterval, (int?)1)
                        .SetProperty(e => e.RecurrenceCount, (int?)3)
                        .SetProperty(e => e.RecurrenceUntilDate, (DateOnly?)new DateOnly(2027, 4, 1))),
                    "ck_calendar_event_recurrence");
                await ExpectConstraintAsync(() => query.ExecuteUpdateAsync(setters =>
                    setters.SetProperty(e => e.RecurrenceFrequency, "weekly")
                        .SetProperty(e => e.RecurrenceInterval, (int?)1)
                        .SetProperty(e => e.EndsAtUtc, (DateTimeOffset?)new DateTimeOffset(
                            2027, 5, 1, 0, 0, 0, TimeSpan.Zero))),
                    "ck_calendar_event_recurrence_duration");

                // Only a fixture directly stores a series in this increment.
                // API creation and expansion will be added in the next step.
                Assert.Equal(1, await query.ExecuteUpdateAsync(setters =>
                    setters.SetProperty(e => e.RecurrenceFrequency, "weekly")
                        .SetProperty(e => e.RecurrenceInterval, (int?)2)
                        .SetProperty(e => e.RecurrenceCount, (int?)3)));

                var stored = await query.AsNoTracking().SingleAsync();
                Assert.Equal("weekly", stored.RecurrenceFrequency);
                Assert.Equal(2, stored.RecurrenceInterval);
                Assert.Equal(3, stored.RecurrenceCount);
                Assert.Equal("private", stored.Visibility);
                Assert.Equal("sage", stored.Color);
                Assert.Equal(fixture.Owner.Id, stored.CreatedByUserId);
                Assert.True(CalendarRecurrenceEngine.IsValid(stored));
            }

            // Before series endpoints exist, the ordinary paths must not
            // accidentally read, mutate or expose the recurrence anchor.
            Assert.Equal(normal.Id, Assert.Single(await ListAsync(owner, url + Window)).Id);
            Assert.Equal(normal.Id, Assert.Single(await ListAsync(member, url + Window)).Id);
            await ExpectAsync(await owner.GetAsync(seriesUrl), HttpStatusCode.NotFound);
            await ExpectAsync(await member.GetAsync(seriesUrl), HttpStatusCode.NotFound);
            await ExpectAsync(await SendAsync(owner, HttpMethod.Put, seriesUrl,
                Timed() with { ExpectedRevision = 1, Visibility = "shared" }), HttpStatusCode.NotFound);
            await ExpectAsync(await SendAsync(owner, HttpMethod.Post, seriesUrl + "/delete",
                new CalendarRevisionRequest(1)), HttpStatusCode.NotFound);

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
                var stored = await db.CalendarEvents.SingleAsync(e => e.Id == series.Id);
                Assert.Equal(1L, stored.Revision);
                Assert.Equal("private", stored.Visibility);
                stored.DeletedAtUtc = stored.UpdatedAtUtc;
                stored.DeletedByUserId = fixture.Owner.Id;
                await db.SaveChangesAsync();
            }
            Assert.Empty(await ListAsync(owner, url + Window + "&deleted=true"));
            await ExpectAsync(await SendAsync(owner, HttpMethod.Post, seriesUrl + "/restore",
                new CalendarRevisionRequest(1)), HttpStatusCode.NotFound);
        }
        finally
        {
            await CleanupAsync(factory, fixture);
        }
    }
}
