using System.Text.Json.Nodes;
using Wedding_Proposal_BE.Features.Profiles.Application;
using Wedding_Proposal_BE.Features.Profiles.Infrastructure.Services;
using Wedding_Proposal_BE.Tests.Infrastructure;

namespace Wedding_Proposal_BE.Tests;

public class ProfileAccessPolicyTests
{
    private const AccessState U = AccessState.Unlocked;
    private const AccessState Conn = AccessState.ConnectionRequired;
    private const AccessState Sub = AccessState.SubscriptionRequired;
    private const AccessState No = AccessState.NotShared;

    [Theory]
    // viewerPaid, ownerPaid, connected, ownerIsRequester, ownerShares → details, contact, messaging
    [InlineData(true, true, false, false, true, Conn, Conn, Conn)]   // paid ↔ paid, pending
    [InlineData(true, true, true, false, true, U, U, U)]             // paid ↔ paid, connected
    [InlineData(true, true, true, false, false, U, No, U)]           // owner hides contact
    [InlineData(false, true, false, true, true, Sub, Conn, Sub)]     // unpaid receiver, paid requester, pending
    [InlineData(false, true, true, true, true, Sub, U, Sub)]         // …accepted: contact offered by paid requester
    [InlineData(false, true, true, false, true, Sub, Sub, Sub)]      // unpaid requester → paid: contact stays locked
    [InlineData(false, false, true, true, true, Sub, Sub, Sub)]      // unpaid ↔ unpaid, connected
    [InlineData(true, false, true, true, true, U, U, U)]             // after the viewer subscribes
    public void Matrix(bool viewerPaid, bool ownerPaid, bool connected, bool ownerIsRequester, bool ownerShares,
        AccessState details, AccessState contact, AccessState messaging)
    {
        var access = ProfileAccessPolicy.Evaluate(new AccessContext(false, viewerPaid, ownerPaid, connected, ownerIsRequester, ownerShares));
        Assert.Equal(details, access.Details);
        Assert.Equal(details, access.PrivatePhotos);
        Assert.Equal(contact, access.Contact);
        Assert.Equal(messaging, access.Messaging);
    }

    [Fact]
    public void Owners_see_everything_about_themselves()
    {
        var access = ProfileAccessPolicy.Evaluate(new AccessContext(true, false, false, false, false, false));
        Assert.Equal(U, access.Details);
        Assert.Equal(U, access.PrivatePhotos);
        Assert.Equal(U, access.Contact);
    }
}

public class SubscriptionAccessTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private readonly HttpClient _client = factory.CreateClient();
    private const string PrivatePhoto = "https://cdn.example.test/private.jpg";
    private static int _phoneSequence;

    [Fact]
    public async Task Paid_to_paid_request_accept_and_decline()
    {
        var alice = await Member("Alice", paid: true);
        var bob = await Member("Bob", paid: true);

        (await _client.ApiPost($"/api/profiles/{bob.User.ProfileId}/requests", alice.User)).AssertOk();
        Assert.Equal("sent", (await View(alice, bob))["relationshipStatus"]!.GetValue<string>());

        // Bob: in-app + SMS, sees the default message, but none of Alice's restricted data yet.
        Assert.Equal("requestReceived", (await LatestNotification(bob))["type"]!.GetValue<string>());
        Assert.Contains(ConnectionNotifier.RequestReceivedBody, factory.Sms.To(bob.Phone));
        var received = (await _client.ApiGet("/api/profiles/requests/received", bob.User)).AssertOk().Data!.AsArray().Single()!;
        Assert.False(string.IsNullOrWhiteSpace(received["message"]!.GetValue<string>()));

        var before = await View(bob, alice);
        AssertLocked(before, details: "connectionRequired", contact: "connectionRequired");

        await Respond(bob, alice, accept: true);
        Assert.Equal(ConnectionNotifier.AcceptedPaidBody, (await LatestNotification(alice))["body"]!.GetValue<string>());
        Assert.Contains(ConnectionNotifier.AcceptedPaidBody, factory.Sms.To(alice.Phone));

        AssertUnlocked(await View(bob, alice), alice.Phone);
        AssertUnlocked(await View(alice, bob), bob.Phone);
        (await _client.ApiPost($"/api/messages/conversations/{bob.User.ProfileId}", alice.User, new { text = "hi" })).AssertOk();
        (await _client.ApiPost($"/api/messages/conversations/{alice.User.ProfileId}", bob.User, new { text = "hello" })).AssertOk();

        // Rejection: in-app + SMS, no connection.
        var carol = await Member("Carol", paid: true);
        (await _client.ApiPost($"/api/profiles/{bob.User.ProfileId}/requests", carol.User)).AssertOk();
        await Respond(bob, carol, accept: false);
        Assert.Equal("requestDeclined", (await LatestNotification(carol))["type"]!.GetValue<string>());
        Assert.Contains(ConnectionNotifier.DeclinedBody, factory.Sms.To(carol.Phone));
        AssertLocked(await View(bob, carol), details: "connectionRequired", contact: "connectionRequired");
        (await _client.ApiPost($"/api/messages/conversations/{bob.User.ProfileId}", carol.User, new { text = "hi" })).AssertError("NOT_CONNECTED");
    }

    [Fact]
    public async Task Paid_to_unpaid_shares_the_requesters_contact_but_not_premium_content()
    {
        var paula = await Member("Paula", paid: true);
        var uma = await Member("Uma", paid: false);

        (await _client.ApiPost($"/api/profiles/{uma.User.ProfileId}/requests", paula.User)).AssertOk();
        Assert.Equal("requestReceived", (await LatestNotification(uma))["type"]!.GetValue<string>());
        Assert.Empty(factory.Sms.To(uma.Phone)); // in-app only for an unpaid recipient

        AssertLocked(await View(uma, paula), details: "subscriptionRequired", contact: "connectionRequired");

        await Respond(uma, paula, accept: true);
        Assert.Equal("requestAccepted", (await LatestNotification(paula))["type"]!.GetValue<string>());
        Assert.Empty(factory.Sms.To(paula.Phone));

        // Uma now sees Paula's number, yet her private photos and details stay locked.
        var umaView = await View(uma, paula);
        Assert.Equal(paula.Phone, umaView["contactPhoneNumber"]!.GetValue<string>());
        AssertPrivatePhotoLocked(umaView);
        Assert.Null(umaView["family"]);
        Assert.Equal("subscriptionRequired", umaView["access"]!["messaging"]!.GetValue<string>());

        AssertUnlocked(await View(paula, uma), uma.Phone);

        // Paula can write; Uma sees that she has a message but can't read or reply.
        (await _client.ApiPost($"/api/messages/conversations/{uma.User.ProfileId}", paula.User, new { text = "hello" })).AssertOk();
        (await _client.ApiPost($"/api/messages/conversations/{paula.User.ProfileId}", uma.User, new { text = "hi" })).AssertError("SUBSCRIPTION_REQUIRED");
        (await _client.ApiGet($"/api/messages/conversations/{paula.User.ProfileId}", uma.User)).AssertError("SUBSCRIPTION_REQUIRED");
        var umaInbox = (await _client.ApiGet("/api/messages/conversations", uma.User)).AssertOk().Data!.AsArray().Single()!;
        Assert.True(umaInbox["isLocked"]!.GetValue<bool>());
        Assert.Null(umaInbox["lastMessageText"]);

        // Subscribing unlocks the rest.
        await _client.SetPaidAsync(uma.User, true);
        AssertUnlocked(await View(uma, paula), paula.Phone);
        (await _client.ApiGet($"/api/messages/conversations/{paula.User.ProfileId}", uma.User)).AssertOk();
        (await _client.ApiPost($"/api/messages/conversations/{paula.User.ProfileId}", uma.User, new { text = "hi" })).AssertOk();
    }

    [Fact]
    public async Task Unpaid_to_unpaid_records_the_connection_but_keeps_everything_locked()
    {
        var ann = await Member("Ann", paid: false);
        var ben = await Member("Ben", paid: false);

        (await _client.ApiPost($"/api/profiles/{ben.User.ProfileId}/requests", ann.User)).AssertOk();
        Assert.Equal("requestReceived", (await LatestNotification(ben))["type"]!.GetValue<string>());
        AssertLocked(await View(ben, ann), details: "subscriptionRequired", contact: "subscriptionRequired");

        await Respond(ben, ann, accept: true);
        Assert.Equal(ConnectionNotifier.AcceptedUnpaidBody, (await LatestNotification(ann))["body"]!.GetValue<string>());
        Assert.Empty(factory.Sms.To(ann.Phone));

        var annView = await View(ann, ben);
        Assert.Equal("connected", annView["relationshipStatus"]!.GetValue<string>());
        AssertLocked(annView, details: "subscriptionRequired", contact: "subscriptionRequired");
        AssertLocked(await View(ben, ann), details: "subscriptionRequired", contact: "subscriptionRequired");
        (await _client.ApiPost($"/api/messages/conversations/{ben.User.ProfileId}", ann.User, new { text = "hi" })).AssertError("SUBSCRIPTION_REQUIRED");

        // Ann subscribes: she gets the full picture of Ben.
        await _client.SetPaidAsync(ann.User, true);
        AssertUnlocked(await View(ann, ben), ben.Phone);
    }

    [Fact]
    public async Task Unpaid_to_paid_notifies_on_profile_view_and_keeps_the_paid_members_contact_locked()
    {
        var uma = await Member("Uma", paid: false);
        var paul = await Member("Paul", paid: true);

        (await _client.ApiPost($"/api/profiles/{paul.User.ProfileId}/requests", uma.User)).AssertOk();
        Assert.Equal("requestReceived", (await LatestNotification(paul))["type"]!.GetValue<string>());
        Assert.Empty(factory.Sms.To(paul.Phone));

        // Seeing the request card is not a profile view…
        (await _client.ApiGet("/api/profiles/requests/received", paul.User)).AssertOk();
        Assert.DoesNotContain(await Types(uma), t => t == "profileViewed");

        // …opening the profile is, once.
        await View(paul, uma);
        await View(paul, uma);
        Assert.Single(await Types(uma), t => t == "profileViewed");
        Assert.Single(factory.Sms.To(uma.Phone), m => m == ConnectionNotifier.ProfileViewedBody);

        await Respond(paul, uma, accept: true);
        Assert.Equal(ConnectionNotifier.AcceptedUnpaidBody, (await LatestNotification(uma))["body"]!.GetValue<string>());

        var umaView = await View(uma, paul);
        AssertLocked(umaView, details: "subscriptionRequired", contact: "subscriptionRequired");
        AssertUnlocked(await View(paul, uma), uma.Phone);
        (await _client.ApiPost($"/api/messages/conversations/{uma.User.ProfileId}", paul.User, new { text = "hello" })).AssertOk();

        await _client.SetPaidAsync(uma.User, true);
        AssertUnlocked(await View(uma, paul), paul.Phone);
    }

    [Fact]
    public async Task Hidden_contact_private_photos_and_anonymous_viewers()
    {
        var owner = await Member("Owner", paid: true);
        var viewer = await Member("Viewer", paid: true);
        (await _client.ApiPut("/api/profiles/me", owner.User, new { contact = new { showToConnections = false } })).AssertOk();
        await _client.ConnectAsync(viewer.User, owner.User);

        var view = await View(viewer, owner);
        Assert.Equal("notShared", view["access"]!["contact"]!.GetValue<string>());
        Assert.Null(view["contactPhoneNumber"]);
        Assert.Null(view["showContactToConnections"]); // the setting itself is the owner's business

        var mine = (await _client.ApiGet("/api/profiles/me", owner.User)).AssertOk().Data!;
        Assert.Equal(owner.Phone, mine["contactPhoneNumber"]!.GetValue<string>());
        Assert.False(mine["showContactToConnections"]!.GetValue<bool>());

        // Anonymous visitors and Discover never receive a private photo's address.
        var anonymous = (await _client.ApiGet($"/api/profiles/{owner.User.ProfileId}")).AssertOk().Data!;
        AssertPrivatePhotoLocked(anonymous);
        var discover = (await _client.ApiGet("/api/discover?pageSize=100", viewer.User)).AssertOk().Data!.ToJsonString();
        Assert.DoesNotContain(PrivatePhoto, discover);

        (await _client.ApiPut("/api/profiles/me", owner.User, new { contact = new { phoneNumber = "call me maybe" } })).AssertError("VALIDATION_ERROR");
    }

    [Fact]
    public async Task Notifications_can_be_read_individually_or_all_at_once()
    {
        var a = await Member("A", paid: false);
        var b = await Member("B", paid: false);
        var c = await Member("C", paid: false);
        (await _client.ApiPost($"/api/profiles/{a.User.ProfileId}/requests", b.User)).AssertOk();
        (await _client.ApiPost($"/api/profiles/{a.User.ProfileId}/requests", c.User)).AssertOk();

        Assert.Equal(2, (await _client.ApiGet("/api/notifications/unread-count", a.User)).AssertOk().Data!["unreadCount"]!.GetValue<int>());
        var page = (await _client.ApiGet("/api/notifications", a.User)).AssertOk().Data!;
        var first = page["items"]![0]!;
        Assert.Equal(c.User.ProfileId.ToString(), first["relatedProfileId"]!.GetValue<string>()); // newest first

        (await _client.ApiPost($"/api/notifications/{first["id"]}/read", b.User)).AssertError("NOTIFICATION_NOT_FOUND");
        (await _client.ApiPost($"/api/notifications/{first["id"]}/read", a.User)).AssertOk();
        Assert.Equal(1, (await _client.ApiGet("/api/notifications/unread-count", a.User)).Data!["unreadCount"]!.GetValue<int>());
        (await _client.ApiPost("/api/notifications/read-all", a.User)).AssertOk();
        Assert.Equal(0, (await _client.ApiGet("/api/notifications/unread-count", a.User)).Data!["unreadCount"]!.GetValue<int>());
    }

    private record TestMember(TestUser User, string Phone);

    private async Task<TestMember> Member(string name, bool paid)
    {
        var user = await _client.RegisterAsync(factory, name, paid: paid);
        var phone = $"+94 77 {Interlocked.Increment(ref _phoneSequence):0000000}";
        (await _client.ApiPut("/api/profiles/me", user, new
        {
            contact = new { phoneNumber = phone, showToConnections = true },
            photos = new[] { new { uri = "https://cdn.example.test/public.jpg", isBlurred = false }, new { uri = PrivatePhoto, isBlurred = true } },
            family = new { fatherOccupation = "Teacher" },
        })).AssertOk();
        return new TestMember(user, phone);
    }

    private async Task<JsonNode> View(TestMember viewer, TestMember owner) =>
        (await _client.ApiGet($"/api/profiles/{owner.User.ProfileId}", viewer.User)).AssertOk().Data!;

    private async Task Respond(TestMember responder, TestMember requester, bool accept)
    {
        var requestId = (await _client.ApiGet("/api/profiles/requests/received", responder.User)).AssertOk().Data!.AsArray()
            .First(r => r!["otherParty"]!["id"]!.GetValue<string>() == requester.User.ProfileId.ToString())!["requestId"]!.GetValue<string>();
        (await _client.ApiPost($"/api/profiles/requests/{requestId}/{(accept ? "accept" : "decline")}", responder.User)).AssertOk();
    }

    private async Task<JsonNode> LatestNotification(TestMember member) =>
        (await _client.ApiGet("/api/notifications", member.User)).AssertOk().Data!["items"]![0]!;

    private async Task<List<string>> Types(TestMember member) =>
        (await _client.ApiGet("/api/notifications", member.User)).AssertOk().Data!["items"]!.AsArray()
            .Select(n => n!["type"]!.GetValue<string>()).ToList();

    private static void AssertLocked(JsonNode profile, string details, string contact)
    {
        Assert.Equal(details, profile["access"]!["details"]!.GetValue<string>());
        Assert.Equal(contact, profile["access"]!["contact"]!.GetValue<string>());
        Assert.Null(profile["family"]);
        Assert.Null(profile["lifestyle"]);
        Assert.Null(profile["assets"]);
        Assert.Null(profile["contactPhoneNumber"]);
        AssertPrivatePhotoLocked(profile);
    }

    private static void AssertUnlocked(JsonNode profile, string phone)
    {
        Assert.Equal("unlocked", profile["access"]!["details"]!.GetValue<string>());
        Assert.Equal("unlocked", profile["access"]!["messaging"]!.GetValue<string>());
        Assert.Equal(phone, profile["contactPhoneNumber"]!.GetValue<string>());
        Assert.Equal("Teacher", profile["family"]!["fatherOccupation"]!.GetValue<string>());
        var privatePhoto = profile["photos"]!.AsArray().Single(p => p!["isBlurred"]!.GetValue<bool>())!;
        Assert.False(privatePhoto["isLocked"]!.GetValue<bool>());
        Assert.Equal(PrivatePhoto, privatePhoto["uri"]!.GetValue<string>());
    }

    private static void AssertPrivatePhotoLocked(JsonNode profile)
    {
        var photos = profile["photos"]!.AsArray();
        Assert.Equal(2, photos.Count);
        var locked = photos.Single(p => p!["isLocked"]!.GetValue<bool>())!;
        Assert.Null(locked["uri"]);
        Assert.DoesNotContain(PrivatePhoto, profile.ToJsonString());
    }
}
