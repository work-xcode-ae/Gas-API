using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SedraPetrol.Api.Data;
using SedraPetrol.Api.Services;

namespace SedraPetrol.Api.Tests;

/// <summary>Keeps the emails instead of sending them.</summary>
public class FakeEmail : IEmailSender
{
    public ConcurrentQueue<(string To, string Body)> Sent { get; } = new();

    public Task SendAsync(string to, string subject, string body, CancellationToken ct = default)
    {
        Sent.Enqueue((to, body));
        return Task.CompletedTask;
    }

    public int CountTo(string email) => Sent.Count(m => m.To == email);

    /// <summary>The newest code sent to this address (the email is sent in the background, so wait for it).</summary>
    public async Task<string> CodeAsync(string email, int expectedCount = 1)
    {
        for (var i = 0; i < 100 && CountTo(email) < expectedCount; i++) await Task.Delay(50);
        return Regex.Match(Sent.Last(m => m.To == email).Body, @"\b\d{6}\b").Value;
    }
}

/// <summary>
/// The real API on a SQL Server database that is dropped and created again for the run. The staff API creates two tenants who lived in the
/// same flat one after the other (so they share a meter), each with a reading and an invoice.
/// Server: environment variable TEST_SQL, a connection string without a database (default: localhost with Windows sign-in).
/// </summary>
public class ApiFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    private const string Database = "SedraPetrol_CustomerAppTests";
    private static readonly string Server = Environment.GetEnvironmentVariable("TEST_SQL") ?? "Server=localhost;Trusted_Connection=True;TrustServerCertificate=True";

    public const string OldTenantEmail = "old.tenant@example.com", NewTenantEmail = "new.tenant@example.com", SharedEmail = "shared@example.com",
        NoContractEmail = "no.contract@example.com";
    public FakeEmail Email { get; } = new();
    public HttpClient Staff { get; private set; } = null!;
    public long OldTenantId { get; private set; }
    public long NewTenantId { get; private set; }
    public long BranchId { get; private set; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:SedraPetrol", $"{Server};Database={Database}");
        builder.UseSetting("Jwt:Key", "test-only-key-test-only-key-test-only-key");
        builder.UseSetting("Seed:AdminEmail", "admin@example.com");
        builder.UseSetting("Seed:AdminPassword", "Staff-pass-1");
        builder.ConfigureServices(s => { s.RemoveAll<IEmailSender>(); s.AddSingleton<IEmailSender>(Email); });
    }

    public async Task InitializeAsync()
    {
        await using (var c = new SqlConnection($"{Server};Database=master"))
        {
            await c.OpenAsync();
            var cmd = c.CreateCommand();
            cmd.CommandText = $"IF DB_ID('{Database}') IS NOT NULL BEGIN ALTER DATABASE [{Database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{Database}]; END";
            await cmd.ExecuteNonQueryAsync();
        }
        Staff = CreateClient();
        var login = await Post(Staff, "/api/auth/login", new { email = "admin@example.com", password = "Staff-pass-1" });
        Staff.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login["token"]!.GetValue<string>());

        BranchId = (await Get(Staff, "/api/branches?pageSize=0"))["items"]![0]!["id"]!.GetValue<long>();
        var cityId = (await Get(Staff, "/api/cities?pageSize=0"))["items"]![0]!["id"]!.GetValue<long>();
        var building = await Post(Staff, "/api/buildings", new
        {
            branchId = BranchId, nameEn = "Test Tower", nameAr = "برج الاختبار", cityId, totalFloors = 3, status = "active",
            owners = new[] { new { party = new { partyType = "individual", nameEn = "Test Owner", nameAr = "مالك الاختبار", phone = "0501112233", cityId }, isPrimary = true, ownershipPercentage = 100m } },
            tanks = new[] { new { tankNo = "T-1", gasType = "LPG", capacityLitres = 4000m, currentLevelLitres = 2600m, serialNo = "TNK-TEST-1" } },
            units = new[] { new { no = "101", floor = 1, type = "residential" } },
        });
        var buildingId = building["id"]!.GetValue<long>();
        var unitId = (await Get(Staff, $"/api/units?buildingId={buildingId}&pageSize=0"))["items"]![0]!["id"]!.GetValue<long>();
        var meterId = (await Post(Staff, "/api/meters", new { branchId = BranchId, meterNo = "GM-TEST-101", serial = "SER-101", unitId, type = "smart", installDate = new DateOnly(2024, 1, 10), initialReading = 0m }))["id"]!.GetValue<long>();

        var month = new DateOnly(DateTime.Today.Year, DateTime.Today.Month, 1);
        OldTenantId = await Lease("Old Tenant", "مستأجر سابق", OldTenantEmail, unitId, meterId, month.AddMonths(-6), 100, 110);
        var oldContract = (await Get(Staff, $"/api/supply-contracts?buildingId={buildingId}&pageSize=0"))["items"]![0]!["id"]!.GetValue<long>();
        await Post(Staff, $"/api/supply-contracts/{oldContract}/terminate", new { date = month.AddMonths(-4), reason = "moved out", closingReading = 110m });
        NewTenantId = await Lease("New Tenant", "مستأجر جديد", NewTenantEmail, unitId, meterId, month.AddMonths(-3), 110, 122.5m);

        await Tenant("No Contract", "بلا عقد", NoContractEmail);
        await Tenant("Shared One", "مشترك واحد", SharedEmail);
        await Tenant("Shared Two", "مشترك اثنان", SharedEmail);
    }

    public async Task<long> Tenant(string en, string ar, string email) =>
        (await Post(Staff, "/api/tenants", new { branchId = BranchId, nameEn = en, nameAr = ar, email }))["id"]!.GetValue<long>();

    private async Task<long> Lease(string en, string ar, string email, long unitId, long meterId, DateOnly start, decimal opening, decimal reading)
    {
        var t = await Post(Staff, "/api/tenants", new
        {
            branchId = BranchId, nameEn = en, nameAr = ar, email, emiratesId = $"784-1990-{opening:0000000}-1", unitId,
            contract = new
            {
                unitId, startDate = start, durationMonths = 24, openingReading = opening, openingReadingDate = At(start), depositAmount = 500m, status = "active",
                fees = new object[] { new { type = "gas_price", cycle = "per_m3", amount = 10m, effectiveFrom = start }, new { type = "service", cycle = "monthly", amount = 20m, effectiveFrom = start } },
            },
        });
        var end = start.AddMonths(1).AddDays(-1);
        await Post(Staff, $"/api/meters/{meterId}/readings", new { readingValue = reading, readingDate = At(end) });
        await Post(Staff, "/api/invoices/generate", new { contractIds = new[] { t["contractId"]!.GetValue<long>() }, periodStart = start, periodEnd = end });
        return t["id"]!.GetValue<long>();
    }

    private static DateTimeOffset At(DateOnly d) => new(d.ToDateTime(new TimeOnly(10, 0)), TimeSpan.FromHours(4));

    public static async Task<JsonNode> Get(HttpClient http, string url) => await Read(await http.GetAsync(url), url);
    public static async Task<JsonNode> Post(HttpClient http, string url, object body) => await Read(await http.PostAsJsonAsync(url, body), url);

    private static async Task<JsonNode> Read(HttpResponseMessage r, string url)
    {
        var text = await r.Content.ReadAsStringAsync();
        if (!r.IsSuccessStatusCode) throw new InvalidOperationException($"{url}: {(int)r.StatusCode} {text}");
        return JsonNode.Parse(text)!;
    }

    /// <summary>Runs SQL on the test database, to move times back.</summary>
    public async Task Db(Func<AppDbContext, Task> work)
    {
        using var scope = Services.CreateScope();
        await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    /// <summary>A client signed in as the customer, with a password set through an emailed code.</summary>
    public async Task<(HttpClient Client, JsonNode Tokens)> SignIn(string email, string password = "Tenant-pass-1")
    {
        var http = CreateClient();
        await Db(db => Backdate(db));
        var before = Email.CountTo(email);
        (await http.PostAsJsonAsync("/api/customer/auth/send-code", new { email })).EnsureSuccessStatusCode();
        var code = await Email.CodeAsync(email, before + 1);
        var tokens = await Post(http, "/api/customer/auth/reset-password", new { email, code, newPassword = password });
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens["token"]!.GetValue<string>());
        http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        return (http, tokens);
    }

    /// <summary>Forget the code limits, as if the last codes were sent long ago.</summary>
    public static Task Backdate(AppDbContext db) =>
        Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.ExecuteSqlRawAsync(db.Database, "UPDATE customer_account SET code_sent_at = NULL, code_window_start = NULL, codes_in_window = 0");

    Task IAsyncLifetime.DisposeAsync() => Task.CompletedTask;
}

[CollectionDefinition("api")]
public class ApiCollection : ICollectionFixture<ApiFixture> { }
