using Fermata.Core.Models;
using Fermata.Core.Storage;
using Fermata.Core.Stores;

namespace Fermata.Core.Tests;

public sealed class StoreTests : IDisposable
{
    private static readonly TenantContext Tenant = new("tenant", "user");
    private readonly StorageWorkspace workspace = new();

    [Fact]
    public async Task Masterclasses_are_scoped_by_tenant_and_delete_owned_artifacts()
    {
        var storage = workspace.Storage;
        var store = new MasterclassStore(storage);
        var manifest = await store.CreateAsync(Tenant, "Prelude");
        var other = await store.CreateAsync(new("tenant-other", "user"), "Sonata");
        var key = $"tenant/tenant/users/user/masterclasses/{manifest.Masterclass.MasterclassId}";
        await storage.WriteBytesAsync($"{key}/reference/masterclass.json", new byte[] { 1 });
        await store.SaveAsync(manifest with { Movement = "Adagio" });

        Assert.True(await storage.ExistsAsync($"{key}/masterclass.json"));
        Assert.Equal("Adagio", (await store.LoadAsync(manifest.Masterclass))?.Movement);
        Assert.Equal(manifest.Masterclass, Assert.Single(await store.ListAsync(Tenant)).Masterclass);
        Assert.Equal(2, await store.DeleteAsync(manifest.Masterclass));
        Assert.Empty(await storage.ListKeysAsync(key + "/"));
        Assert.Null(await store.LoadAsync(manifest.Masterclass));
        Assert.NotNull(await store.LoadAsync(other.Masterclass));
    }

    [Fact]
    public async Task Sessions_list_only_user_manifests_and_delete_only_the_selected_take()
    {
        var storage = workspace.Storage;
        var store = new SessionStore(storage);
        var drill = await store.CreateAsync(Tenant, SessionKind.Drill);
        var sibling = await store.CreateAsync(Tenant);
        var otherUser = await store.CreateAsync(new("tenant", "other-user"));
        await store.SaveAsync(drill with { State = JobState.Ready });
        var key = $"tenant/tenant/users/user/sessions/{drill.Session.SessionId}";
        await storage.WriteBytesAsync($"{key}/analysis/session.json", new byte[] { 1 });

        Assert.True(await storage.ExistsAsync($"{key}/session.json"));
        Assert.Equal(JobState.Ready, (await store.LoadAsync(Tenant, drill.Session.SessionId))?.State);
        Assert.Equal(SessionKind.Drill, (await store.LoadAsync(drill.Session))?.Kind);
        Assert.Equal(2, (await store.ListAsync(Tenant)).Count);
        Assert.Equal(2, await store.DeleteAsync(drill.Session));
        Assert.Null(await store.LoadAsync(drill.Session));
        Assert.Equal(sibling.Session, Assert.Single(await store.ListAsync(Tenant)).Session);
        Assert.NotNull(await store.LoadAsync(otherUser.Session));
    }

    [Fact]
    public async Task Profiles_use_google_subject_as_the_document_key()
    {
        var storage = workspace.Storage;
        var store = new UserProfileStore(storage);
        var profile = new UserProfile { GoogleSub = "001", Email = "user@example.com", DisplayName = "Student" };
        await store.SaveAsync(profile);
        Assert.Equal(profile, await store.LoadAsync("001"));
        await store.SaveAsync(profile with { PreferredModel = "custom-model" });

        Assert.True(await storage.ExistsAsync("user_profiles/001.json"));
        Assert.Equal("custom-model", Assert.Single(await store.ListAsync()).PreferredModel);
        await store.DeleteAsync("001");
        Assert.Null(await store.LoadAsync("001"));
        Assert.Empty(await store.ListAsync());
    }

    [Fact]
    public async Task Sponsorship_invites_and_records_support_updates_and_teacher_scoped_listing()
    {
        var storage = workspace.Storage;
        var store = new SponsorshipStore(storage);
        var invite = new SponsorshipInvite { InviteId = "invite", TeacherId = "teacher" };
        var record = new SponsorshipRecord { StudentId = "student", TeacherId = "teacher", InviteId = "invite" };
        await store.SaveInviteAsync(invite);
        await store.SaveInviteAsync(invite with { InviteId = "other", TeacherId = "other" });
        await store.SaveRecordAsync(record);
        await store.SaveRecordAsync(record with { StudentId = "other", TeacherId = "other" });
        await store.SaveInviteAsync(invite with { Redemptions = 1 });
        await store.SaveRecordAsync(record with { Status = "revoked" });

        Assert.Equal(1, (await store.LoadInviteAsync("invite"))?.Redemptions);
        Assert.Equal("revoked", (await store.LoadRecordAsync("student"))?.Status);
        Assert.Equal("invite", Assert.Single(await store.ListInvitesAsync("teacher")).InviteId);
        Assert.Equal("student", Assert.Single(await store.ListRecordsAsync("teacher")).StudentId);
        Assert.True(await storage.ExistsAsync("sponsorships/invites/invite.json"));
        Assert.True(await storage.ExistsAsync("sponsorships/by_student/student.json"));
        await store.DeleteInviteAsync("invite");
        await store.DeleteRecordAsync("student");
        Assert.Null(await store.LoadInviteAsync("invite"));
        Assert.Null(await store.LoadRecordAsync("student"));
    }

    [Fact]
    public async Task Sponsorship_usage_is_partitioned_by_exact_student_and_utc_date()
    {
        var storage = workspace.Storage;
        var store = new SponsorshipStore(storage);
        var ledger = new DailyUsageLedger { StudentId = "student", DateUtc = new(2026, 12, 3), Lessons = 1 };
        await store.SaveUsageAsync(ledger);
        await store.SaveUsageAsync(ledger with { StudentId = "student_other" });
        await store.SaveUsageAsync(ledger with { Lessons = 2 });

        Assert.Equal(2, (await store.LoadUsageAsync(ledger.StudentId, ledger.DateUtc))?.Lessons);
        Assert.Equal(ledger.DateUtc, Assert.Single(await store.ListUsageAsync(ledger.StudentId)).DateUtc);
        Assert.True(await storage.ExistsAsync("sponsorships/_usage/student_2026-12-03.json"));
        await store.DeleteUsageAsync(ledger.StudentId, ledger.DateUtc);
        Assert.Null(await store.LoadUsageAsync(ledger.StudentId, ledger.DateUtc));
    }

    [Fact]
    public async Task Chat_conversations_round_trip_only_for_the_owning_session()
    {
        var store = new ChatStore(workspace.Storage);
        var reference = new SessionRef("t", "u", "s");
        var other = new SessionRef("t", "u", "other");
        var conversation = await store.CreateAsync(reference);
        var message = new ChatMessage { Role = "user", Content = "How is my pulse?" };
        var updated = conversation with { Messages = [message] };
        await store.SaveAsync(reference, updated);

        Assert.True(await workspace.Storage.ExistsAsync($"tenant/t/users/u/sessions/s/chat/{conversation.ConversationId}.json"));
        Assert.Equal(message.Content, Assert.Single(Assert.Single(await store.ListAsync(reference)).Messages).Content);
        Assert.NotNull(await store.LoadAsync(reference, conversation.ConversationId));
        Assert.Null(await store.LoadAsync(other, conversation.ConversationId));
        await Assert.ThrowsAsync<ArgumentException>(async () => await store.SaveAsync(other, updated));
        await store.DeleteAsync(reference, conversation.ConversationId);
        Assert.Null(await store.LoadAsync(reference, conversation.ConversationId));
        Assert.Empty(await store.ListAsync(reference));
    }

    [Fact]
    public void Artifact_catalog_uses_session_overrides_and_masterclass_fallbacks()
    {
        var masterclass = new MasterclassManifest
        {
            Masterclass = new("t", "u", "m"), PieceName = "Prelude",
            Artifacts = new Dictionary<string, string> { ["reference/musicxml.musicxml"] = "reference.xml" }
        };
        var session = new SessionManifest
        {
            Session = new("t", "u", "s"),
            Artifacts = new Dictionary<string, string> { ["analysis/audio_truth_notes.json"] = "raw.json" }
        };
        var catalog = new ArtifactCatalog(session, masterclass);
        Assert.Equal("reference.xml", catalog.Require("musicxml"));
        Assert.Equal("raw.json", catalog.Require("aligned_notes"));
        Assert.Null(catalog.Resolve("score_map"));
        Assert.Throws<KeyNotFoundException>(() => catalog.Require("score_map"));
    }

    public void Dispose() => workspace.Dispose();
}
