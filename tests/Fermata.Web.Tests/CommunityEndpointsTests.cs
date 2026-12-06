using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Fermata.Core.Abstractions;
using Fermata.Core.Models;
using Fermata.Core.Storage;
using Fermata.Core.Stores;
using Microsoft.Extensions.DependencyInjection;
using static Fermata.Web.Tests.FermataFactory;

namespace Fermata.Web.Tests;

public sealed class CommunityEndpointsTests
{
    [Fact]
    public async Task Community_page_is_public_but_feed_requires_sign_in()
    {
        await using var app = new FermataFactory();
        using var client = app.CreateClient();
        using var page = await client.GetAsync("/community");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
        Assert.Contains("/js/community.js", await page.Content.ReadAsStringAsync());
        using var feed = await client.GetAsync("/api/community");
        Assert.Equal(HttpStatusCode.Unauthorized, feed.StatusCode);
    }

    [Fact]
    public async Task Shared_page_reuses_the_owner_player_without_requiring_sign_in()
    {
        await using var app = new FermataFactory();
        using var owner = await app.SignInAsync("owner", default);
        using var anonymous = app.CreateClient();
        var lesson = await SeedAsync(app);
        var id = lesson.Session.SessionId;
        var token = await PublishAsync(owner, $"/api/lessons/{id}/visibility", "unlisted");
        using var shared = await anonymous.GetAsync($"/share/{token}");
        Assert.Equal(HttpStatusCode.OK, shared.StatusCode);
        Assert.Equal("text/html", shared.Content.Headers.ContentType?.MediaType);
        var html = await shared.Content.ReadAsStringAsync();
        Assert.Contains("id=\"lesson-drawer\"", html);
        Assert.Equal(await owner.GetStringAsync($"/lessons/{id}/player"), html);
    }

    [Fact]
    public async Task Community_feed_matches_lessons_with_only_an_instrument_profile()
    {
        await using var app = new FermataFactory();
        using var owner = await app.SignInAsync("owner", default);
        var lesson = await SeedAsync(app, instrument: null);
        await PublishAsync(owner, $"/api/lessons/{lesson.Session.SessionId}/visibility", "community");
        var feed = await GetJsonAsync(owner, "/api/community?instrument=violin", default);
        Assert.Equal("violin", Assert.Single(feed.EnumerateArray()).GetProperty("instrument").GetString());
    }

    [Fact]
    public async Task Publishing_preserves_token_and_private_revokes_every_public_route()
    {
        await using var app = new FermataFactory();
        using var owner = await app.SignInAsync("owner", default);
        using var viewer = await app.SignInAsync("viewer", default);
        using var anonymous = app.CreateClient();
        var lesson = await SeedAsync(app, hasScore: true);
        var path = $"/api/lessons/{lesson.Session.SessionId}/visibility";
        var token = await PublishAsync(owner, path, "unlisted");
        Assert.Matches("^[A-Za-z0-9_-]{22}$", token);
        await AssertLibrarySharingAsync("unlisted", $"/api/share/{token}");
        Assert.Empty((await GetJsonAsync(viewer, "/api/community", default)).EnumerateArray());
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync($"/api/share/{token}")).StatusCode);
        Assert.Equal(token, await PublishAsync(owner, path, "community"));
        await AssertLibrarySharingAsync("community", $"/api/share/{token}");
        var community = await GetJsonAsync(viewer, "/api/community?instrument=VIOLIN&q=prelude&limit=100", default);
        Assert.Equal(token, Assert.Single(community.EnumerateArray()).GetProperty("share_token").GetString());
        using var revoked = await owner.PutAsJsonAsync(path, new { visibility = "private" });
        revoked.EnsureSuccessStatusCode();
        var privateView = await revoked.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, privateView.GetProperty("share_token").ValueKind);
        Assert.Equal(JsonValueKind.Null, privateView.GetProperty("share_url").ValueKind);
        await AssertLibrarySharingAsync("private", null);
        Assert.Null(await app.Services.GetRequiredService<ICommunityIndex>().FindByTokenAsync(token));
        foreach (var suffix in new[] { "", "/comments", "/video", "/score-map", "/score-prep", "/intonation", "/score-page/1", "/peer-comments" })
        {
            using var response = await anonymous.GetAsync($"/api/share/{token}{suffix}");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        }
        Assert.Empty((await GetJsonAsync(viewer, "/api/community", default)).EnumerateArray());

        async Task AssertLibrarySharingAsync(string visibility, string? shareUrl)
        {
            var library = await GetJsonAsync(owner, "/api/lessons", default);
            var item = Assert.Single(library.GetProperty("items").EnumerateArray());
            Assert.Equal(lesson.Session.SessionId, item.GetProperty("session_id").GetString());
            Assert.Equal(visibility, item.GetProperty("visibility").GetString());
            Assert.Equal(shareUrl, item.GetProperty("share_url").GetString());
        }
    }

    [Fact]
    public async Task Non_ready_or_foreign_lessons_cannot_be_published_and_visibility_is_strict()
    {
        await using var app = new FermataFactory();
        using var owner = await app.SignInAsync("owner", default);
        using var viewer = await app.SignInAsync("viewer", default);
        var lesson = await SeedAsync(app, state: JobState.Teaching);
        var path = $"/api/lessons/{lesson.Session.SessionId}/visibility";
        foreach (var visibility in new[] { "community", "unlisted" })
        {
            using var response = await owner.PutAsJsonAsync(path, new { visibility });
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        }
        using var foreign = await viewer.PutAsJsonAsync(path, new { visibility = "community" });
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using var invalid = await owner.PutAsJsonAsync(path, new { visibility = "0" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var privateResponse = await owner.PutAsJsonAsync(path, new { visibility = "private" });
        privateResponse.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Sharing_does_not_grant_private_access_and_peer_deletion_requires_author_or_owner()
    {
        await using var app = new FermataFactory();
        using var owner = await app.SignInAsync("owner", default);
        using var viewer = await app.SignInAsync("viewer", default);
        using var stranger = await app.SignInAsync("stranger", default);
        await SetKeyAsync(viewer, "viewer-private-key", default);
        var lesson = await SeedAsync(app);
        var token = await PublishAsync(owner, $"/api/lessons/{lesson.Session.SessionId}/visibility", "community");
        var share = $"/api/share/{token}";
        using var shared = await viewer.GetAsync(share);
        shared.EnsureSuccessStatusCode();
        foreach (var suffix in new[] { "/manifest", "/chat" })
        {
            using var denied = await viewer.GetAsync($"/lessons/{lesson.Session.SessionId}{suffix}");
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        }
        using var rerun = await viewer.PostAsync($"/lessons/{lesson.Session.SessionId}/rerun", null);
        Assert.Equal(HttpStatusCode.NotFound, rerun.StatusCode);
        using var chat = await viewer.PostAsJsonAsync($"/lessons/{lesson.Session.SessionId}/chat", new { message = "Secret?" });
        Assert.Equal(HttpStatusCode.NotFound, chat.StatusCode);

        using var posted = await viewer.PostAsJsonAsync($"{share}/peer-comments", new { body = "Try slowly", timestamp_sec = 2, measure = 1 });
        Assert.Equal(HttpStatusCode.Created, posted.StatusCode);
        var comment = await posted.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("viewer", comment.GetProperty("author_display_name").GetString());
        Assert.True(comment.GetProperty("can_delete").GetBoolean());
        var id = comment.GetProperty("comment_id").GetString();
        using var anonymous = app.CreateClient();
        foreach (var client in new[] { owner, viewer, stranger, anonymous })
        {
            var peers = await GetJsonAsync(client, $"{share}/peer-comments", default);
            var peer = Assert.Single(peers.EnumerateArray());
            Assert.Equal(client == owner || client == viewer,
                peer.TryGetProperty("can_delete", out var canDelete) && canDelete.GetBoolean());
            Assert.False(peer.TryGetProperty("author_user_id", out _));
        }
        Assert.Equal(1, (await GetJsonAsync(owner, share, default)).GetProperty("peer_comment_count").GetInt32());
        using var forbidden = await stranger.DeleteAsync($"{share}/peer-comments/{id}");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var deleted = await owner.DeleteAsync($"{share}/peer-comments/{id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(0, (await GetJsonAsync(owner, share, default)).GetProperty("peer_comment_count").GetInt32());
        using var own = await viewer.PostAsJsonAsync($"{share}/peer-comments", new { body = "Another" });
        var ownId = (await own.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("comment_id").GetString();
        using var ownDeleted = await viewer.DeleteAsync($"{share}/peer-comments/{ownId}");
        Assert.Equal(HttpStatusCode.NoContent, ownDeleted.StatusCode);
        using var ownerComment = await owner.PostAsJsonAsync($"{share}/peer-comments", new { body = "Owner's feedback" });
        var ownerCommentId = (await ownerComment.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("comment_id").GetString();
        using var viewerDelete = await viewer.DeleteAsync($"{share}/peer-comments/{ownerCommentId}");
        Assert.Equal(HttpStatusCode.Forbidden, viewerDelete.StatusCode);
    }

    [Fact]
    public async Task Public_projections_strip_private_metadata_and_artifact_paths()
    {
        await using var app = new FermataFactory();
        using var owner = await app.SignInAsync("owner", default);
        using var anonymous = app.CreateClient();
        var lesson = await SeedAsync(app, hasScore: true);
        var token = await PublishAsync(owner, $"/api/lessons/{lesson.Session.SessionId}/visibility", "community");
        foreach (var suffix in new[] { "", "/comments", "/score-map", "/score-prep", "/intonation", "/peer-comments" })
        {
            using var response = await anonymous.GetAsync($"/api/share/{token}{suffix}");
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync();
            foreach (var forbidden in new[] { "_meta", "llm_usage", "tenant_id", "owner_user_id", "tool_calls",
                "dropped", "errors", "private-api-key", "private-chat", "tenant/owner", "music_xml_key", "page_keys" })
                Assert.DoesNotContain(forbidden, json);
        }
        var comments = await GetJsonAsync(anonymous, $"/api/share/{token}/comments", default);
        Assert.Equal("Clear tone", comments.GetProperty("summary").GetString());
        Assert.Equal("Practice softly", comments.GetProperty("comments")[0].GetProperty("text").GetString());
        using var video = await anonymous.GetAsync($"/api/share/{token}/video");
        Assert.Equal("video/mp4", video.Content.Headers.ContentType?.MediaType);
        Assert.Equal("preview", await video.Content.ReadAsStringAsync());
        using var page = await anonymous.GetAsync($"/api/share/{token}/score-page/1");
        Assert.Equal("image/png", page.Content.Headers.ContentType?.MediaType);
        Assert.Equal("page", await page.Content.ReadAsStringAsync());
        using var community = await owner.GetAsync("/api/community");
        Assert.DoesNotContain("owner_user_id", await community.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Authentication_validation_and_score_gates_are_enforced()
    {
        await using var app = new FermataFactory();
        using var owner = await app.SignInAsync("owner", default);
        using var anonymous = app.CreateClient();
        var lesson = await SeedAsync(app);
        var path = $"/api/lessons/{lesson.Session.SessionId}/visibility";
        var token = await PublishAsync(owner, path, "unlisted");
        using var community = await anonymous.GetAsync("/api/community");
        Assert.Equal(HttpStatusCode.Unauthorized, community.StatusCode);
        using var publish = await anonymous.PutAsJsonAsync(path, new { visibility = "community" });
        Assert.Equal(HttpStatusCode.Unauthorized, publish.StatusCode);
        using var post = await anonymous.PostAsJsonAsync($"/api/share/{token}/peer-comments", new { body = "Nice" });
        Assert.Equal(HttpStatusCode.Unauthorized, post.StatusCode);
        using var delete = await anonymous.DeleteAsync($"/api/share/{token}/peer-comments/missing");
        Assert.Equal(HttpStatusCode.Unauthorized, delete.StatusCode);
        foreach (var body in new object[] { new { body = "" }, new { body = "  " }, new { body = new string('x', 2001) },
            new { body = "Nice", timestamp_sec = -1 }, new { body = "Nice", measure = 0 } })
        {
            using var invalid = await owner.PostAsJsonAsync($"/api/share/{token}/peer-comments", body);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
        foreach (var suffix in new[] { "/score-map", "/score-prep", "/intonation", "/score-page/1" })
        {
            using var missing = await owner.GetAsync($"/api/share/{token}{suffix}");
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
        await app.Services.GetRequiredService<UserProfileStore>().SaveAsync(new()
        {
            GoogleSub = "owner", Email = "owner@example.com", DisplayName = "Lesson owner"
        });
        using var valid = await owner.PostAsJsonAsync($"/api/share/{token}/peer-comments",
            new { body = new string('x', 2000), timestamp_sec = 0, measure = 1 });
        Assert.Equal(HttpStatusCode.Created, valid.StatusCode);
        var comment = await valid.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Lesson owner", comment.GetProperty("author_display_name").GetString());
        Assert.Equal(0, comment.GetProperty("timestamp_sec").GetDouble());
    }

    [Fact]
    public async Task Concurrent_peer_writes_keep_count_and_revocation_blocks_later_writes()
    {
        await using var app = new FermataFactory();
        using var owner = await app.SignInAsync("owner", default);
        var lesson = await SeedAsync(app);
        var path = $"/api/lessons/{lesson.Session.SessionId}/visibility";
        var token = await PublishAsync(owner, path, "community");
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            owner.PostAsJsonAsync($"/api/share/{token}/peer-comments", new { body = $"Comment {i}", timestamp_sec = i })));
        foreach (var response in responses)
        {
            using (response) Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }
        Assert.Equal(8, (await GetJsonAsync(owner, $"/api/share/{token}", default)).GetProperty("peer_comment_count").GetInt32());
        using var revoked = await owner.PutAsJsonAsync(path, new { visibility = "private" });
        revoked.EnsureSuccessStatusCode();
        using var blocked = await owner.PostAsJsonAsync($"/api/share/{token}/peer-comments", new { body = "Late" });
        Assert.Equal(HttpStatusCode.NotFound, blocked.StatusCode);
    }

    private static async Task<string> PublishAsync(HttpClient client, string path, string visibility)
    {
        using var response = await client.PutAsJsonAsync(path, new { visibility });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("share_token").GetString()!;
    }

    private static async Task<SessionManifest> SeedAsync(FermataFactory app, bool hasScore = false, JobState state = JobState.Ready,
        string? instrument = "Violin")
    {
        var sessions = app.Services.GetRequiredService<SessionStore>();
        var pieces = app.Services.GetRequiredService<MasterclassStore>();
        var storage = app.Services.GetRequiredService<IObjectStorage>();
        var tenant = new TenantContext("owner", "owner");
        var piece = await pieces.CreateAsync(tenant, "Prelude");
        await pieces.SaveAsync(piece with { Instrument = instrument });
        var session = await sessions.CreateAsync(tenant);
        var artifacts = new Dictionary<string, string>();
        async Task ArtifactAsync<T>(string relative, T document)
        {
            var key = StorageKeys.SessionArtifact(session.Session, relative);
            artifacts[relative] = key;
            await storage.WriteJsonAsync(key, document);
        }
        var secret = JsonSerializer.SerializeToElement(new { api_key = "private-api-key", chat = "private-chat" });
        await ArtifactAsync("lesson/comments_enriched.json", new TeacherLessonOutput
        {
            Summary = "Clear tone", Lesson = new() { ArtisticSummary = "Musical", SuggestedEtudes = [secret] },
            Comments = [new() { Id = "c", Category = "tone", Summary = "Tone", Text = "Practice softly" }],
            Metadata = new Dictionary<string, JsonElement> { ["secret"] = secret }, Dropped = [secret]
        });
        await ArtifactAsync("score/score_map.json", new ScoreMap
        {
            Metadata = new Dictionary<string, JsonElement> { ["secret"] = secret },
            Bars = [new() { Measure = 1, Image = "tenant/owner/private.png" }],
            Systems = [new() { FirstMeasure = 1, LastMeasure = 2, Image = "tenant/owner/private.png" }]
        });
        await ArtifactAsync("reference/score_prep.json", new ScorePrepResult
        {
            MusicXmlKey = "tenant/owner/music.xml", PageKeys = ["tenant/owner/page.png"], Movements = [secret],
            Usage = new() { Provider = "private-api-key", Model = "model" }
        });
        await ArtifactAsync("analysis/polyphonic_intonation.json", new IntonationResult { EstimatedA4Hz = 440, GlobalOffsetCents = 0 });
        var preview = StorageKeys.SessionArtifact(session.Session, "artifacts/video_480p.mp4");
        await storage.WriteBytesAsync(preview, "preview"u8.ToArray());
        artifacts["artifacts/video_480p.mp4"] = preview;
        await storage.WriteBytesAsync(StorageKeys.MasterclassArtifact(piece.Masterclass, "reference/score_pages/page-001.png"), "page"u8.ToArray());
        session = session with
        {
            State = state, HasScore = hasScore, MasterclassId = piece.Masterclass.MasterclassId, Artifacts = artifacts,
            InstrumentProfile = "violin",
            Metadata = new Dictionary<string, JsonElement> { ["secret"] = secret },
            LlmUsage = [new() { Provider = "private-api-key", Model = "model" }],
            Errors = [new() { Stage = "private", Message = "private-chat" }]
        };
        await sessions.SaveAsync(session);
        return session;
    }
}
