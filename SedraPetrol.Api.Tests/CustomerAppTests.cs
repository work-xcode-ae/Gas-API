using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;

namespace SedraPetrol.Api.Tests;

[Collection("api")]
public class CustomerAppTests
{
    private const string Auth = "/api/customer/auth";
    private readonly ApiFixture _api;
    public CustomerAppTests(ApiFixture api) => _api = api;

    private static async Task<string?> ErrorCode(HttpResponseMessage r) => JsonNode.Parse(await r.Content.ReadAsStringAsync())?["code"]?.GetValue<string>();

    // ------------------------------------------------------------ own data only

    [Fact]
    public async Task Tenant_sees_only_their_own_readings_invoices_and_contract()
    {
        var (http, _) = await _api.SignIn(ApiFixture.NewTenantEmail);

        var profile = await ApiFixture.Get(http, "/api/customer/profile");
        Assert.Equal("New Tenant", profile["name"]!.GetValue<string>());
        Assert.Equal("784-••••-•••••••-1", profile["emiratesId"]!.GetValue<string>());

        var contract = Assert.Single((await ApiFixture.Get(http, "/api/customer/contracts")).AsArray())!;
        Assert.Equal("101", contract["unit"]!.GetValue<string>());
        Assert.Equal(10m, contract["fees"]!.AsArray().Single(f => f!["type"]!.GetValue<string>() == "gas_price")!["amount"]!.GetValue<decimal>());

        // the flat's meter also has the earlier tenant's readings (100 → 110): they must not appear
        var meter = Assert.Single((await ApiFixture.Get(http, "/api/customer/meters")).AsArray())!;
        Assert.Equal("GM-TEST-101", meter["meterNo"]!.GetValue<string>());
        var readings = meter["readings"]!.AsArray();
        Assert.Equal(122.5m, readings[0]!["value"]!.GetValue<decimal>());
        Assert.All(readings, r => Assert.True(r!["value"]!.GetValue<decimal>() >= 110));

        var invoice = Assert.Single((await ApiFixture.Get(http, "/api/customer/invoices"))["items"]!.AsArray())!;
        var detail = await ApiFixture.Get(http, $"/api/customer/invoices/{invoice["id"]}");
        Assert.Equal(110m, detail["reading"]!["previous"]!.GetValue<decimal>());
        Assert.Equal(12.5m, detail["reading"]!["consumption"]!.GetValue<decimal>());
        Assert.Equal((12.5m * 10 + 20) * 1.05m, detail["total"]!.GetValue<decimal>());
        Assert.Equal(detail["total"]!.GetValue<decimal>(), profile["amountDue"]!.GetValue<decimal>());
    }

    [Fact]
    public async Task Tenant_cannot_open_another_tenants_invoice()
    {
        var (http, _) = await _api.SignIn(ApiFixture.NewTenantEmail);
        var other = (await ApiFixture.Get(_api.Staff, $"/api/invoices?tenantId={_api.OldTenantId}&from=2000-01-01"))["items"]![0]!["id"]!.GetValue<long>();
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/api/customer/invoices/{other}")).StatusCode);
        var (owner, _) = await _api.SignIn(ApiFixture.OldTenantEmail);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/customer/invoices/{other}")).StatusCode);
    }

    [Fact]
    public async Task Printed_forms_are_for_the_owner_only()
    {
        var (http, _) = await _api.SignIn(ApiFixture.NewTenantEmail);
        var invoice = (await ApiFixture.Get(http, "/api/customer/invoices"))["items"]![0]!;
        var contract = (await ApiFixture.Get(http, "/api/customer/contracts"))[0]!;
        var form = await ApiFixture.Get(http, $"/api/customer/invoices/{invoice["id"]}/print");
        Assert.Equal(invoice["invoiceNo"]!.GetValue<string>(), form["invoice"]!["invoiceNo"]!.GetValue<string>());
        Assert.False(form["invoice"]!.AsObject().ContainsKey("notes"));
        Assert.Equal(contract["contractNo"]!.GetValue<string>(), (await ApiFixture.Get(http, $"/api/customer/contracts/{contract["id"]}/print"))["contract"]!["contractNo"]!.GetValue<string>());

        var (other, _) = await _api.SignIn(ApiFixture.OldTenantEmail);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/customer/invoices/{invoice["id"]}/print")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/customer/contracts/{contract["id"]}/print")).StatusCode);
    }

    [Fact]
    public async Task Draft_invoice_is_hidden_and_paid_filter_works()
    {
        var (http, _) = await _api.SignIn(ApiFixture.OldTenantEmail);
        var items = new[] { new { itemType = "service", description = "x", quantity = 1m, unitPrice = 50m } };
        var draft = (await ApiFixture.Post(_api.Staff, "/api/invoices", new { tenantId = _api.OldTenantId, type = "maintenance", items, issue = false }))["id"]!.GetValue<long>();
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/api/customer/invoices/{draft}")).StatusCode);

        var issued = await ApiFixture.Post(_api.Staff, "/api/invoices", new { tenantId = _api.OldTenantId, type = "maintenance", items, issue = true });
        var id = issued["id"]!.GetValue<long>();
        await ApiFixture.Post(_api.Staff, "/api/payments", new { tenantId = _api.OldTenantId, amount = issued["totalAmount"]!.GetValue<decimal>(), method = "cash", allocations = new[] { new { invoiceId = id, amount = issued["totalAmount"]!.GetValue<decimal>() } } });
        var paid = (await ApiFixture.Get(http, "/api/customer/invoices?status=paid"))["items"]!.AsArray();
        var unpaid = (await ApiFixture.Get(http, "/api/customer/invoices?status=unpaid"))["items"]!.AsArray();
        Assert.All(paid, i => Assert.Equal("paid", i!["status"]!.GetValue<string>()));
        Assert.All(unpaid, i => Assert.NotEqual("paid", i!["status"]!.GetValue<string>()));
        Assert.NotEmpty(paid);
        Assert.DoesNotContain(unpaid.Concat(paid), i => i!["id"]!.GetValue<long>() == draft);
    }

    [Fact]
    public async Task Tenant_without_a_contract_can_sign_in_and_gets_empty_lists()
    {
        var (http, _) = await _api.SignIn(ApiFixture.NoContractEmail);
        Assert.Empty((await ApiFixture.Get(http, "/api/customer/contracts")).AsArray());
        Assert.Empty((await ApiFixture.Get(http, "/api/customer/meters")).AsArray());
        Assert.Empty((await ApiFixture.Get(http, "/api/customer/invoices"))["items"]!.AsArray());
        Assert.Equal(0m, (await ApiFixture.Get(http, "/api/customer/profile"))["amountDue"]!.GetValue<decimal>());
    }

    // ------------------------------------------------------------ staff and customers are separate

    [Theory]
    [InlineData("/api/invoices")]
    [InlineData("/api/tenants")]
    [InlineData("/api/lookups")]
    [InlineData("/api/auth/me")]
    [InlineData("/api/documents?entityType=tenant&entityId=1")]
    [InlineData("/api/notifications")]
    public async Task Customer_token_is_refused_by_the_staff_api(string url)
    {
        var (http, _) = await _api.SignIn(ApiFixture.NewTenantEmail);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Staff_token_and_no_token_are_refused_by_the_customer_api()
    {
        foreach (var path in new[] { "profile", "contracts", "meters", "invoices", "invoices/1" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await _api.Staff.GetAsync($"/api/customer/{path}")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await _api.CreateClient().GetAsync($"/api/customer/{path}")).StatusCode);
        }
    }

    // ------------------------------------------------------------ sign-in and password reset

    [Fact]
    public async Task Login_needs_the_right_password_and_locks_after_five_wrong_ones()
    {
        await _api.Tenant("Lock Test", "اختبار القفل", "lock@example.com");
        await _api.SignIn("lock@example.com");
        var http = _api.CreateClient();
        Task<HttpResponseMessage> Login(string pw) => http.PostAsJsonAsync($"{Auth}/login", new { email = " LOCK@example.com ", password = pw });
        Assert.Equal(HttpStatusCode.OK, (await Login("Tenant-pass-1")).StatusCode);
        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.Unauthorized, (await Login("wrong-pass-1")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Login("Tenant-pass-1")).StatusCode);
        await _api.SignIn("lock@example.com", "Another-pass-2");   // a reset unlocks
        Assert.Equal(HttpStatusCode.OK, (await Login("Another-pass-2")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login("Tenant-pass-1")).StatusCode);
    }

    [Fact]
    public async Task Unknown_shared_and_known_emails_get_the_same_answer_but_only_the_known_one_gets_a_code()
    {
        await _api.Tenant("Known", "معروف", "known@example.com");
        var http = _api.CreateClient();
        foreach (var email in new[] { "nobody@example.com", ApiFixture.SharedEmail, "known@example.com" })
            Assert.Equal(HttpStatusCode.Accepted, (await http.PostAsJsonAsync($"{Auth}/send-code", new { email })).StatusCode);
        await _api.Email.CodeAsync("known@example.com");
        Assert.Equal(0, _api.Email.CountTo("nobody@example.com"));
        Assert.Equal(0, _api.Email.CountTo(ApiFixture.SharedEmail));
        Assert.Equal("invalid_credentials", await ErrorCode(await http.PostAsJsonAsync($"{Auth}/login", new { email = "known@example.com", password = "" })));
    }

    [Fact]
    public async Task Code_works_once_expires_and_stops_after_five_wrong_tries()
    {
        const string email = "code@example.com";
        await _api.Tenant("Code Test", "اختبار الرمز", email);
        var http = _api.CreateClient();
        async Task<string> NewCode()
        {
            await _api.Db(ApiFixture.Backdate);
            var n = _api.Email.CountTo(email);
            await http.PostAsJsonAsync($"{Auth}/send-code", new { email });
            return await _api.Email.CodeAsync(email, n + 1);
        }
        Task<HttpResponseMessage> Reset(string c, string pw = "Tenant-pass-1") => http.PostAsJsonAsync($"{Auth}/reset-password", new { email, code = c, newPassword = pw });

        var code = await NewCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await Reset(code, "short")).StatusCode);   // weak password does not use the code up
        Assert.Equal(HttpStatusCode.OK, (await Reset(code)).StatusCode);
        Assert.Equal("invalid_code", await ErrorCode(await Reset(code)));

        code = await NewCode();
        await _api.Db(db => db.CustomerAccounts.ExecuteUpdateAsync(u => u.SetProperty(a => a.CodeExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));
        Assert.Equal("invalid_code", await ErrorCode(await Reset(code)));

        code = await NewCode();
        var wrong = code == "000000" ? "000001" : "000000";
        for (var i = 0; i < 5; i++) Assert.Equal("invalid_code", await ErrorCode(await Reset(wrong)));
        Assert.Equal("invalid_code", await ErrorCode(await Reset(code)));
    }

    [Fact]
    public async Task Only_one_code_is_sent_per_minute()
    {
        const string email = "limit@example.com";
        await _api.Tenant("Limit Test", "اختبار الحد", email);
        var http = _api.CreateClient();
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => http.PostAsJsonAsync($"{Auth}/send-code", new { email })));
        await _api.Email.CodeAsync(email);
        await Task.Delay(300);
        Assert.Equal(1, _api.Email.CountTo(email));
    }

    // ------------------------------------------------------------ sessions

    [Fact]
    public async Task Refresh_replaces_the_token_and_reuse_of_an_old_one_ends_the_session()
    {
        await _api.Tenant("Refresh Test", "اختبار التجديد", "refresh@example.com");
        var (http, tokens) = await _api.SignIn("refresh@example.com");
        Task<HttpResponseMessage> Refresh(string t) => http.PostAsJsonAsync($"{Auth}/refresh", new { refreshToken = t });
        var first = tokens["refreshToken"]!.GetValue<string>();

        var second = JsonNode.Parse(await (await Refresh(first)).Content.ReadAsStringAsync())!;
        // the phone lost the answer and tries again with the token it still has
        Assert.Equal(HttpStatusCode.OK, (await Refresh(first)).StatusCode);

        await _api.Db(db => db.CustomerSessions.ExecuteUpdateAsync(u => u.SetProperty(s => s.RotatedAt, DateTimeOffset.UtcNow.AddMinutes(-5))));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Refresh(first)).StatusCode);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", second["token"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/customer/profile")).StatusCode);
    }

    [Fact]
    public async Task Logout_password_reset_and_deactivation_end_access_at_once()
    {
        const string email = "ends@example.com";
        var id = await _api.Tenant("Ends Test", "اختبار الخروج", email);
        async Task<HttpStatusCode> Profile(HttpClient c) => (await c.GetAsync("/api/customer/profile")).StatusCode;

        var (a, tokens) = await _api.SignIn(email);
        Assert.Equal(HttpStatusCode.OK, await Profile(a));
        await a.PostAsJsonAsync($"{Auth}/logout", new { refreshToken = tokens["refreshToken"]!.GetValue<string>() });
        Assert.Equal(HttpStatusCode.Unauthorized, await Profile(a));

        var (b, _) = await _api.SignIn(email);
        var (c, _) = await _api.SignIn(email, "Another-pass-2");
        Assert.Equal(HttpStatusCode.Unauthorized, await Profile(b));
        Assert.Equal(HttpStatusCode.OK, await Profile(c));

        await _api.Db(db => db.Tenants.Where(t => t.Id == id).ExecuteUpdateAsync(u => u.SetProperty(t => t.IsActive, false)));
        Assert.Equal(HttpStatusCode.Unauthorized, await Profile(c));
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsJsonAsync($"{Auth}/login", new { email, password = "Another-pass-2" })).StatusCode);
    }
}
