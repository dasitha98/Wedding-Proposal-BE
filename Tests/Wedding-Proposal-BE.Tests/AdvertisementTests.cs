using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Wedding_Proposal_BE.Tests.Infrastructure;

namespace Wedding_Proposal_BE.Tests;

/// The left-menu ads: managed by super admins at /api/admin/advertisements, shown to everyone
/// (guests included) at /api/advertisements.
public class AdvertisementTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Admin = "/api/admin/advertisements";
    private const string Public = "/api/advertisements";
    private readonly HttpClient _client = factory.CreateClient();

    private Task<TestUser> SuperAdminAsync() => _client.LoginAsync(ApiFactory.AdminEmail, ApiFactory.AdminPassword);

    private static object Ad(string headline, bool isActive = true, int order = 0, string? startsOn = null, string? endsOn = null,
        string linkUrl = "https://example.com/offer") => new
    {
        advertiser = "Test Studio",
        headline,
        imageUrl = "https://cdn.example.test/advertisements/a.jpg",
        linkUrl,
        ctaLabel = "Book now",
        displayOrder = order,
        isActive,
        startsOn,
        endsOn,
    };

    private static string Today(int addDays = 0) => DateTime.UtcNow.Date.AddDays(addDays).ToString("yyyy-MM-dd");

    private async Task<ApiResult> UploadAsync(TestUser user, byte[] bytes, string fileName)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Admin}/images");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", user.AccessToken);
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", fileName);
        request.Content = form;
        using var response = await _client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return new ApiResult(response.StatusCode, string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text));
    }

    [Fact]
    public async Task Only_super_admins_can_manage_ads()
    {
        var super = await SuperAdminAsync();
        var member = await _client.RegisterAsync(factory, "Plain");
        var email = $"admin-{Guid.NewGuid():N}@example.test";
        (await _client.ApiPost("/api/admin/users", super, new { firstName = "Only", lastName = "Admin", email, password = "AdminPass123", roles = new[] { "Admin" } })).AssertOk();
        var admin = await _client.LoginAsync(email, "AdminPass123");
        var id = (await _client.ApiPost(Admin, super, Ad("Existing"))).AssertOk().Data!["id"]!.GetValue<string>();

        foreach (var refused in new[] { admin, member })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.ApiGet(Admin, refused)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.ApiPost(Admin, refused, Ad("Nope"))).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.ApiPut($"{Admin}/{id}", refused, Ad("Nope"))).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await _client.ApiDelete($"{Admin}/{id}", refused)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(refused, Png, "a.png")).Status);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.ApiGet(Admin)).Status);
        (await _client.ApiGet(Public)).AssertOk(); // guests still see the ads
    }

    [Fact]
    public async Task Ads_can_be_created_edited_and_deleted_and_are_audited()
    {
        var super = await SuperAdminAsync();

        var created = (await _client.ApiPost(Admin, super, Ad("First headline"))).AssertOk().Data!;
        var id = created["id"]!.GetValue<string>();
        Assert.Equal("live", created["status"]!.GetValue<string>());

        var updated = (await _client.ApiPut($"{Admin}/{id}", super, Ad("Second headline", isActive: false))).AssertOk().Data!;
        Assert.Equal("Second headline", updated["headline"]!.GetValue<string>());
        Assert.Equal("paused", updated["status"]!.GetValue<string>());

        var listed = (await _client.ApiGet(Admin, super)).AssertOk().Data!.AsArray();
        Assert.Contains(listed, a => a!["id"]!.GetValue<string>() == id);

        (await _client.ApiDelete($"{Admin}/{id}", super)).AssertOk();
        (await _client.ApiDelete($"{Admin}/{id}", super)).AssertError("ADVERTISEMENT_NOT_FOUND");
        (await _client.ApiPut($"{Admin}/{id}", super, Ad("Gone"))).AssertError("ADVERTISEMENT_NOT_FOUND");

        var log = (await _client.ApiGet("/api/admin/audit-logs?pageSize=50", super)).AssertOk().Data!["items"]!.AsArray();
        var actions = log.Where(e => e!["entityId"]?.GetValue<string>() == id).Select(e => e!["action"]!.GetValue<string>()).ToList();
        Assert.Contains("AdminAdvertisements.Create", actions);
        Assert.Contains("AdminAdvertisements.Update", actions);
        Assert.Contains("AdminAdvertisements.Delete", actions);
    }

    [Fact]
    public async Task Members_see_only_live_ads_in_display_order()
    {
        var super = await SuperAdminAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        foreach (var ad in new[]
                 {
                     Ad($"{tag} second", order: 2),
                     Ad($"{tag} first", order: 1, startsOn: Today(), endsOn: Today()),
                     Ad($"{tag} paused", isActive: false),
                     Ad($"{tag} scheduled", startsOn: Today(1)),
                     Ad($"{tag} ended", endsOn: Today(-1)),
                 })
        {
            (await _client.ApiPost(Admin, super, ad)).AssertOk();
        }

        var live = (await _client.ApiGet(Public)).AssertOk().Data!.AsArray()
            .Select(a => a!["headline"]!.GetValue<string>()).Where(h => h.StartsWith(tag)).ToList();
        Assert.Equal([$"{tag} first", $"{tag} second"], live);

        var statuses = (await _client.ApiGet(Admin, super)).AssertOk().Data!.AsArray()
            .Where(a => a!["headline"]!.GetValue<string>().StartsWith(tag))
            .ToDictionary(a => a!["headline"]!.GetValue<string>()[(tag.Length + 1)..], a => a!["status"]!.GetValue<string>());
        Assert.Equal("paused", statuses["paused"]);
        Assert.Equal("scheduled", statuses["scheduled"]);
        Assert.Equal("ended", statuses["ended"]);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,hi")]
    [InlineData("not a url")]
    public async Task Links_must_be_web_addresses(string linkUrl)
    {
        var super = await SuperAdminAsync();
        (await _client.ApiPost(Admin, super, Ad("Bad link", linkUrl: linkUrl))).AssertError("VALIDATION_ERROR");
    }

    [Fact]
    public async Task Ads_need_an_image_and_sensible_dates()
    {
        var super = await SuperAdminAsync();
        (await _client.ApiPost(Admin, super, new { advertiser = "A", headline = "B", linkUrl = "https://example.com" })).AssertError("VALIDATION_ERROR");
        (await _client.ApiPost(Admin, super, Ad("Backwards", startsOn: Today(2), endsOn: Today(1)))).AssertError("VALIDATION_ERROR");
    }

    [Fact]
    public async Task Image_upload_checks_the_real_file_type()
    {
        var super = await SuperAdminAsync();

        var url = (await UploadAsync(super, Png, "banner.png")).AssertOk().Data!["url"]!.GetValue<string>();
        Assert.StartsWith("https://cdn.example.test/advertisements/", url);
        Assert.EndsWith(".png", url);

        // Named and labelled as a PNG, but it's HTML.
        (await UploadAsync(super, "<html><script>alert(1)</script></html>"u8.ToArray(), "evil.png")).AssertError("UNSUPPORTED_FILE_TYPE");
        (await UploadAsync(super, [], "empty.png")).AssertError("EMPTY_FILE");
    }

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 0x49, 0x48, 0x44, 0x52];
}
