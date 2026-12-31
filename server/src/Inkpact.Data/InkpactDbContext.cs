using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Data;

public class InkpactDbContext(DbContextOptions<InkpactDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();

    public DbSet<Workspace> Workspaces => Set<Workspace>();

    public DbSet<Page> Pages => Set<Page>();

    public DbSet<Session> Sessions => Set<Session>();

    public DbSet<WorkspaceMember> WorkspaceMembers => Set<WorkspaceMember>();

    public DbSet<WorkspaceInvite> WorkspaceInvites => Set<WorkspaceInvite>();

    public DbSet<PageShare> PageShares => Set<PageShare>();

    public DbSet<LinkShare> LinkShares => Set<LinkShare>();

    public DbSet<LinkSession> LinkSessions => Set<LinkSession>();

    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    public DbSet<LoginThrottle> LoginThrottles => Set<LoginThrottle>();

    public DbSet<PasswordReset> PasswordResets => Set<PasswordReset>();

    public DbSet<EmailChange> EmailChanges => Set<EmailChange>();

    public DbSet<PageUpdate> PageUpdates => Set<PageUpdate>();

    public DbSet<PageSnapshot> PageSnapshots => Set<PageSnapshot>();

    public DbSet<PageVersion> PageVersions => Set<PageVersion>();

    public DbSet<PageVersionAuthor> PageVersionAuthors => Set<PageVersionAuthor>();

    public DbSet<PageHistoryState> PageHistoryStates => Set<PageHistoryState>();

    public DbSet<PageTitleChange> PageTitleChanges => Set<PageTitleChange>();

    public DbSet<PageRestore> PageRestores => Set<PageRestore>();

    public DbSet<PageActivity> PageActivities => Set<PageActivity>();

    public DbSet<ArchivedPageUpdate> ArchivedPageUpdates => Set<ArchivedPageUpdate>();

    public DbSet<PageLink> PageLinks => Set<PageLink>();

    public DbSet<PageFile> PageFiles => Set<PageFile>();

    public DbSet<PageVersionFile> PageVersionFiles => Set<PageVersionFile>();

    public DbSet<Attachment> Attachments => Set<Attachment>();

    public DbSet<StoredFileRecord> StoredFiles => Set<StoredFileRecord>();

    public DbSet<Tag> Tags => Set<Tag>();

    public DbSet<PageTag> PageTags => Set<PageTag>();

    public DbSet<Favorite> Favorites => Set<Favorite>();

    public DbSet<PageVisit> PageVisits => Set<PageVisit>();

    public DbSet<Reminder> Reminders => Set<Reminder>();

    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();

    public DbSet<PushKey> PushKeys => Set<PushKey>();

    public DbSet<ImportRun> Imports => Set<ImportRun>();

    public DbSet<ImportItem> ImportItems => Set<ImportItem>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>(user =>
        {
            user.ToTable("users", table =>
            {
                table.HasCheckConstraint("ck_users_oidc_issuer_and_subject", "(oidc_issuer IS NULL) = (oidc_subject IS NULL)");
                // Nobody could unblock them.
                table.HasCheckConstraint("ck_users_administrator_not_blocked", "NOT (is_admin AND blocked_at IS NOT NULL)");
                table.HasCheckConstraint("ck_users_quota_not_negative", "quota_bytes >= 0");
            });
            user.Property(u => u.Email).HasMaxLength(320).IsRequired();
            user.Property(u => u.NormalizedEmail).HasMaxLength(320).IsRequired();
            user.Property(u => u.DisplayName).HasMaxLength(200).IsRequired();
            user.Property(u => u.OidcIssuer).HasMaxLength(512);
            user.Property(u => u.OidcSubject).HasMaxLength(512);
            user.Property(u => u.Locale).HasMaxLength(35);
            user.Property(u => u.TimeZone).HasMaxLength(64);
            user.HasIndex(u => u.NormalizedEmail).IsUnique();
            user.HasIndex(u => new { u.OidcIssuer, u.OidcSubject }).IsUnique().HasFilter("oidc_subject IS NOT NULL");
        });

        modelBuilder.Entity<Workspace>(workspace =>
        {
            workspace.ToTable("workspaces");
            workspace.Property(w => w.Name).HasMaxLength(200).IsRequired();
            workspace.Property(w => w.HistoryEnabled).HasDefaultValue(true);
            workspace.Property(w => w.HistoryGranularHours).HasDefaultValue(Workspace.DefaultHistoryGranularHours);
            workspace.Property(w => w.HistoryDailyDays).HasDefaultValue(Workspace.DefaultHistoryDailyDays);
            workspace.Property(w => w.HistoryExpiryDays).HasDefaultValue(Workspace.DefaultHistoryExpiryDays);
            workspace.HasOne(w => w.Owner).WithMany().HasForeignKey(w => w.OwnerId).OnDelete(DeleteBehavior.Restrict);
            workspace.HasIndex(w => w.OwnerId);
        });

        modelBuilder.Entity<Page>(page =>
        {
            page.ToTable("pages", table => table.HasCheckConstraint("ck_pages_kind", "kind IN ('page', 'folder')"));
            // Stored as text ("page", "folder"), as the roles are.
            page.Property(p => p.Kind)
                .HasConversion(kind => kind.ToString().ToLowerInvariant(), text => Enum.Parse<PageKind>(text, true))
                .HasMaxLength(16)
                .HasDefaultValue(PageKind.Page);
            page.Property(p => p.Title).HasMaxLength(500).IsRequired();
            page.Property(p => p.Icon).HasMaxLength(32);
            // Fractional index keys must sort byte by byte, whatever the database locale is.
            page.Property(p => p.SortKey).HasMaxLength(100).UseCollation("C").IsRequired();
            page.Property(p => p.ExternalSourceType).HasMaxLength(50);
            page.Property(p => p.ExternalId).HasMaxLength(200);
            page.Property(p => p.ContentText).HasDefaultValue("").IsRequired();
            page.Property(p => p.TagText).HasDefaultValue("").IsRequired();
            page.Property(p => p.FileText).HasDefaultValue("").IsRequired();
            page.Property(p => p.LinksIndexed).HasDefaultValue(0);
            // The search vectors (generated columns: search_vector over title, tag_text, content_text and file_text, and
            // title_vector over title and tag_text), their GIN indexes, the unaccent extension, the inkpact_search
            // configuration and the tag_text triggers are in the AddSearch and AddFileText migrations and not in this
            // model: EF would ask the database for a vector, up to a megabyte, after every write of a page.
            page.HasOne(p => p.Workspace).WithMany().HasForeignKey(p => p.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            page.HasOne(p => p.Parent).WithMany().HasForeignKey(p => p.ParentId).OnDelete(DeleteBehavior.Restrict);
            // Two live siblings never share a key, also at the top level (where the parent is null).
            page.HasIndex(p => new { p.WorkspaceId, p.ParentId, p.SortKey })
                .IsUnique()
                .AreNullsDistinct(false)
                .HasFilter("deleted_at IS NULL");
            page.HasIndex(p => new { p.WorkspaceId, p.ExternalSourceType, p.ExternalId })
                .IsUnique()
                .HasFilter("external_id IS NOT NULL");
        });

        modelBuilder.Entity<Session>(session =>
        {
            session.ToTable("sessions");
            session.HasKey(s => s.Id);
            session.Property(s => s.Id).HasMaxLength(64);
            session.Property(s => s.UserAgent).HasMaxLength(256);
            session.HasOne(s => s.User).WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
            session.HasIndex(s => s.UserId);
            session.HasIndex(s => s.ExpiresAt);
        });

        modelBuilder.Entity<WorkspaceMember>(member =>
        {
            member.ToTable("workspace_members");
            member.HasKey(m => new { m.WorkspaceId, m.UserId });
            // Stored as text ("owner", "editor", "viewer"), so the table reads without a key to the numbers.
            member.Property(m => m.Role)
                .HasConversion(role => role.ToString().ToLowerInvariant(), text => Enum.Parse<WorkspaceRole>(text, true))
                .HasMaxLength(16);
            member.HasOne(m => m.Workspace).WithMany().HasForeignKey(m => m.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            member.HasOne(m => m.User).WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Cascade);
            member.HasIndex(m => m.UserId);
        });

        modelBuilder.Entity<WorkspaceInvite>(invite =>
        {
            invite.ToTable("workspace_invites");
            invite.Property(i => i.Email).HasMaxLength(320).IsRequired();
            invite.Property(i => i.Role)
                .HasConversion(role => role.ToString().ToLowerInvariant(), text => Enum.Parse<WorkspaceRole>(text, true))
                .HasMaxLength(16);
            invite.Property(i => i.TokenHash).HasMaxLength(32).IsRequired();
            invite.HasIndex(i => i.TokenHash).IsUnique();
            invite.HasOne(i => i.Workspace).WithMany().HasForeignKey(i => i.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            invite.HasOne(i => i.CreatedBy).WithMany().HasForeignKey(i => i.CreatedById).OnDelete(DeleteBehavior.Cascade);
            invite.HasOne<User>().WithMany().HasForeignKey(i => i.AcceptedById).OnDelete(DeleteBehavior.SetNull);
            // One open invite per address and workspace: a new one revokes the one before it in the same transaction.
            invite.HasIndex(i => new { i.WorkspaceId, i.Email })
                .IsUnique()
                .HasFilter("accepted_at IS NULL AND revoked_at IS NULL");
            invite.HasIndex(i => i.CreatedById);
            invite.HasIndex(i => i.AcceptedById);
        });

        modelBuilder.Entity<PageShare>(share =>
        {
            share.ToTable("page_shares");
            share.Property(s => s.Role)
                .HasConversion(role => role.ToString().ToLowerInvariant(), text => Enum.Parse<WorkspaceRole>(text, true))
                .HasMaxLength(16);
            share.HasOne(s => s.Page).WithMany().HasForeignKey(s => s.PageId).OnDelete(DeleteBehavior.Cascade);
            share.HasOne(s => s.User).WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
            share.HasOne(s => s.CreatedBy).WithMany().HasForeignKey(s => s.CreatedById).OnDelete(DeleteBehavior.Cascade);
            // One share per person per page: sharing again changes its role.
            share.HasIndex(s => new { s.PageId, s.UserId }).IsUnique();
            // The shares a person has, which every permission check of someone who is not an editor starts from.
            share.HasIndex(s => s.UserId);
            share.HasIndex(s => s.CreatedById);
        });

        modelBuilder.Entity<LinkShare>(link =>
        {
            link.ToTable("link_shares");
            link.Property(l => l.Role)
                .HasConversion(role => role.ToString().ToLowerInvariant(), text => Enum.Parse<WorkspaceRole>(text, true))
                .HasMaxLength(16);
            link.Property(l => l.TokenHash).HasMaxLength(32).IsRequired();
            link.Property(l => l.PasswordHash).HasMaxLength(256);
            link.HasOne(l => l.Page).WithMany().HasForeignKey(l => l.PageId).OnDelete(DeleteBehavior.Cascade);
            link.HasOne(l => l.CreatedBy).WithMany().HasForeignKey(l => l.CreatedById).OnDelete(DeleteBehavior.Cascade);
            link.HasIndex(l => l.TokenHash).IsUnique();
            link.HasIndex(l => l.PageId);
            link.HasIndex(l => l.CreatedById);
        });

        modelBuilder.Entity<LinkSession>(session =>
        {
            session.ToTable("link_sessions");
            session.HasKey(s => s.KeyHash);
            session.Property(s => s.KeyHash).HasMaxLength(32);
            session.HasOne(s => s.Link).WithMany().HasForeignKey(s => s.LinkId).OnDelete(DeleteBehavior.Cascade);
            session.HasIndex(s => s.LinkId);
            session.HasIndex(s => s.ExpiresAt);
        });

        modelBuilder.Entity<AuditEvent>(audit =>
        {
            audit.ToTable("audit_events");
            audit.Property(a => a.Type).HasMaxLength(64).IsRequired();
            audit.Property(a => a.Email).HasMaxLength(320);
            audit.Property(a => a.Ip).HasMaxLength(64);
            audit.Property(a => a.UserAgent).HasMaxLength(256);
            // A deleted user leaves their history behind, without the link.
            audit.HasOne<User>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.SetNull);
            audit.HasIndex(a => a.OccurredAt);
            audit.HasIndex(a => new { a.UserId, a.OccurredAt });
            audit.HasOne<Workspace>().WithMany().HasForeignKey(a => a.WorkspaceId).OnDelete(DeleteBehavior.SetNull);
            audit.HasOne<Page>().WithMany().HasForeignKey(a => a.PageId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<LoginThrottle>(throttle =>
        {
            throttle.ToTable("login_throttles");
            throttle.HasKey(t => t.Key);
            throttle.Property(t => t.Key).HasMaxLength(64);
        });

        modelBuilder.Entity<PasswordReset>(reset =>
        {
            reset.ToTable("password_resets");
            reset.HasKey(r => r.TokenHash);
            reset.Property(r => r.TokenHash).HasMaxLength(32);
            reset.HasOne(r => r.User).WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
            reset.HasIndex(r => r.UserId);
        });

        modelBuilder.Entity<EmailChange>(change =>
        {
            change.ToTable("email_changes");
            change.HasKey(c => c.TokenHash);
            change.Property(c => c.TokenHash).HasMaxLength(32);
            change.Property(c => c.NewEmail).HasMaxLength(320).IsRequired();
            change.HasOne(c => c.User).WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
            change.HasIndex(c => c.UserId);
        });

        modelBuilder.Entity<PageUpdate>(update =>
        {
            update.ToTable("page_updates");
            update.HasKey(u => u.Seq);
            update.Property(u => u.Seq).UseIdentityAlwaysColumn();
            update.Property(u => u.Data).IsRequired();
            update.HasOne<Page>().WithMany().HasForeignKey(u => u.PageId).OnDelete(DeleteBehavior.Cascade);
            update.HasOne<User>().WithMany().HasForeignKey(u => u.UserId).OnDelete(DeleteBehavior.SetNull);
            // A page is loaded as its updates in order.
            update.HasIndex(u => new { u.PageId, u.Seq });
        });

        modelBuilder.Entity<PageSnapshot>(snapshot =>
        {
            snapshot.ToTable("page_snapshots");
            snapshot.HasKey(s => s.PageId);
            snapshot.Property(s => s.State).IsRequired();
            snapshot.Property(s => s.StateVector).IsRequired();
            snapshot.Property(s => s.HistoryComplete).HasDefaultValue(true);
            snapshot.HasIndex(s => s.PageId).HasFilter("NOT files_read");
            snapshot.HasOne<Page>().WithOne().HasForeignKey<PageSnapshot>(s => s.PageId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PageVersion>(version =>
        {
            version.ToTable("page_versions");
            version.Property(v => v.State).IsRequired();
            version.Property(v => v.Title).HasMaxLength(500).IsRequired();
            version.Property(v => v.FileText).IsRequired();
            version.Property(v => v.Kind)
                .HasConversion(kind => kind.ToString().ToLowerInvariant(), text => Enum.Parse<PageVersionKind>(text, true))
                .HasMaxLength(32)
                .IsRequired();
            version.HasOne<Page>().WithMany().HasForeignKey(v => v.PageId).OnDelete(DeleteBehavior.Cascade);
            version.HasOne<User>().WithMany().HasForeignKey(v => v.CreatedBy).OnDelete(DeleteBehavior.SetNull);
            version.HasIndex(v => new { v.PageId, v.CreatedAt, v.Id }).IsDescending(false, true, true);
            version.HasIndex(v => v.CreatedAt);
            version.Property(v => v.Fingerprint).IsRequired().HasDefaultValueSql("'\\x'::bytea");
            version.Property(v => v.ContentSeq).HasDefaultValue(0L);
            version.HasIndex(v => v.PageId).HasFilter("NOT files_read");
        });

        modelBuilder.Entity<PageVersionAuthor>(author =>
        {
            author.ToTable("page_version_authors", table =>
                table.HasCheckConstraint("ck_page_version_authors_guest", "not (is_guest and user_id is not null)"));
            author.HasOne<PageVersion>().WithMany().HasForeignKey(a => a.VersionId).OnDelete(DeleteBehavior.Cascade);
            author.HasOne<User>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.SetNull);
            // A person once per version. Nulls are distinct: two people whose accounts are deleted later leave two rows.
            author.HasIndex(a => new { a.VersionId, a.UserId }).IsUnique();
        });

        modelBuilder.Entity<PageHistoryState>(state =>
        {
            state.ToTable("page_history_state");
            state.HasKey(s => s.PageId);
            state.Property(s => s.Failure).HasMaxLength(32);
            state.HasOne<Page>().WithOne().HasForeignKey<PageHistoryState>(s => s.PageId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PageRestore>(restore =>
        {
            restore.ToTable("page_restores");
            restore.HasKey(r => r.OperationId);
            restore.Property(r => r.OperationId).ValueGeneratedNever();
            restore.Property(r => r.Title).HasMaxLength(500).IsRequired();
            restore.HasOne<Page>().WithMany().HasForeignKey(r => r.PageId).OnDelete(DeleteBehavior.Cascade);
            restore.HasOne<User>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<PageActivity>(activity =>
        {
            activity.ToTable("page_activity");
            activity.Property(a => a.Kind).HasMaxLength(32).IsRequired();
            activity.Property(a => a.TagName).HasMaxLength(200);
            activity.Property(a => a.Icon).HasMaxLength(32);
            activity.HasOne<Page>().WithMany().HasForeignKey(a => a.PageId).OnDelete(DeleteBehavior.Cascade);
            activity.HasOne<User>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.SetNull);
            // The list, newest first, as page_versions has it.
            activity.HasIndex(a => new { a.PageId, a.At, a.Id }).IsDescending(false, true, true);
        });

        modelBuilder.Entity<PageTitleChange>(change =>
        {
            change.ToTable("page_title_changes");
            change.Property(c => c.Id).UseIdentityAlwaysColumn();
            change.Property(c => c.Title).HasMaxLength(500).IsRequired();
            change.HasOne<Page>().WithMany().HasForeignKey(c => c.PageId).OnDelete(DeleteBehavior.Cascade);
            change.HasOne<User>().WithMany().HasForeignKey(c => c.ChangedBy).OnDelete(DeleteBehavior.SetNull);
            change.HasIndex(c => new { c.PageId, c.Id });
        });

        modelBuilder.Entity<PageLink>(link =>
        {
            link.ToTable("page_links");
            link.HasKey(l => new { l.SourcePageId, l.TargetPageId });
            link.HasOne<Page>().WithMany().HasForeignKey(l => l.SourcePageId).OnDelete(DeleteBehavior.Cascade);
            // The pages that link to a page: its backlinks. No foreign key on the target: see PageLink.
            link.HasIndex(l => l.TargetPageId);
        });

        modelBuilder.Entity<PageFile>(file =>
        {
            file.ToTable("page_files");
            file.HasKey(f => new { f.PageId, f.AttachmentId });
            file.HasOne<Page>().WithMany().HasForeignKey(f => f.PageId).OnDelete(DeleteBehavior.Cascade);
            file.HasIndex(f => f.AttachmentId);
        });

        modelBuilder.Entity<PageVersionFile>(file =>
        {
            file.ToTable("page_version_files");
            file.HasKey(f => new { f.VersionId, f.AttachmentId });
            file.HasOne<PageVersion>().WithMany().HasForeignKey(f => f.VersionId).OnDelete(DeleteBehavior.Cascade);
            file.HasIndex(f => f.AttachmentId);
        });

        modelBuilder.Entity<ArchivedPageUpdate>(archived =>
        {
            archived.ToTable("page_updates_archive");
            archived.HasKey(a => a.Seq);
            archived.Property(a => a.Seq).ValueGeneratedNever();
            archived.Property(a => a.Data).IsRequired();
            archived.HasOne<Page>().WithMany().HasForeignKey(a => a.PageId).OnDelete(DeleteBehavior.Cascade);
            archived.HasOne<User>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.SetNull);
            // The full-history check reads one page's archive in order; the purge finds the old rows.
            archived.HasIndex(a => new { a.PageId, a.Seq });
            archived.HasIndex(a => a.ArchivedAt);
            // The refused ones are a handful among very many (run 2.9: the administrator's page counts and lists them).
            archived.HasIndex(a => a.RefusedAt).HasFilter("refused_at IS NOT NULL");
        });

        modelBuilder.Entity<StoredFileRecord>(file =>
        {
            file.ToTable("stored_files");
            file.HasKey(f => f.Sha256);
            file.Property(f => f.Sha256).HasMaxLength(64);
            file.HasIndex(f => f.UnusedSince).HasFilter("unused_since IS NOT NULL");
        });

        modelBuilder.Entity<Attachment>(attachment =>
        {
            attachment.ToTable("attachments");
            attachment.Property(a => a.FileName).HasMaxLength(255).IsRequired();
            attachment.Property(a => a.ContentType).HasMaxLength(127).IsRequired();
            attachment.Property(a => a.Sha256).HasMaxLength(64).IsRequired();
            // The stored file stays when its rows go; the daily look at the stored files deals with it.
            attachment.HasOne<Page>().WithMany().HasForeignKey(a => a.PageId).OnDelete(DeleteBehavior.Cascade);
            attachment.HasOne<User>().WithMany().HasForeignKey(a => a.CreatedBy).OnDelete(DeleteBehavior.SetNull);
            attachment.HasIndex(a => a.PageId);
            // Which rows share a stored file, for the cleanup and the export.
            attachment.HasIndex(a => a.Sha256);
            attachment.HasIndex(a => a.UnusedSince).HasFilter("unused_since IS NOT NULL");
            attachment.Property(a => a.ExternalSourceType).HasMaxLength(50);
            attachment.Property(a => a.ExternalId).HasMaxLength(200);
            // An imported file is on a page once; a page that uses it again finds this row instead of adding another.
            attachment.HasIndex(a => new { a.PageId, a.ExternalSourceType, a.ExternalId })
                .IsUnique()
                .HasFilter("external_id IS NOT NULL");
            // A page has one copy of another page's file: adopting it again finds this row.
            attachment.HasIndex(a => new { a.PageId, a.AdoptedFromId })
                .IsUnique()
                .HasFilter("adopted_from_id IS NOT NULL");
        });

        modelBuilder.Entity<Tag>(tag =>
        {
            tag.ToTable("tags");
            tag.Property(t => t.Name).HasMaxLength(200).IsRequired();
            tag.Property(t => t.NormalizedName).HasMaxLength(200).IsRequired();
            tag.Property(t => t.ExternalSourceType).HasMaxLength(50);
            tag.Property(t => t.ExternalId).HasMaxLength(200);
            tag.HasOne<Workspace>().WithMany().HasForeignKey(t => t.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            tag.HasIndex(t => new { t.WorkspaceId, t.NormalizedName }).IsUnique();
            tag.HasIndex(t => new { t.WorkspaceId, t.ExternalSourceType, t.ExternalId })
                .IsUnique()
                .HasFilter("external_id IS NOT NULL");
        });

        modelBuilder.Entity<PageTag>(pageTag =>
        {
            pageTag.ToTable("page_tags");
            pageTag.HasKey(t => new { t.PageId, t.TagId });
            pageTag.HasOne<Page>().WithMany().HasForeignKey(t => t.PageId).OnDelete(DeleteBehavior.Cascade);
            pageTag.HasOne<Tag>().WithMany().HasForeignKey(t => t.TagId).OnDelete(DeleteBehavior.Cascade);
            // The pages that have a tag.
            pageTag.HasIndex(t => t.TagId);
        });

        modelBuilder.Entity<Favorite>(favorite =>
        {
            favorite.ToTable("favorites");
            favorite.HasKey(f => new { f.UserId, f.PageId });
            favorite.HasOne<User>().WithMany().HasForeignKey(f => f.UserId).OnDelete(DeleteBehavior.Cascade);
            favorite.HasOne<Page>().WithMany().HasForeignKey(f => f.PageId).OnDelete(DeleteBehavior.Cascade);
            favorite.HasIndex(f => f.PageId);
        });

        modelBuilder.Entity<PageVisit>(visit =>
        {
            visit.ToTable("page_visits");
            visit.HasKey(v => new { v.UserId, v.PageId });
            visit.HasOne<User>().WithMany().HasForeignKey(v => v.UserId).OnDelete(DeleteBehavior.Cascade);
            visit.HasOne<Page>().WithMany().HasForeignKey(v => v.PageId).OnDelete(DeleteBehavior.Cascade);
            visit.HasIndex(v => new { v.UserId, v.OpenedAt });
            visit.HasIndex(v => v.PageId);
        });

        modelBuilder.Entity<Reminder>(reminder =>
        {
            reminder.ToTable("reminders");
            reminder.HasOne<Page>().WithMany().HasForeignKey(r => r.PageId).OnDelete(DeleteBehavior.Cascade);
            reminder.HasOne<User>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
            // One per person per page (run 2.6): the bell is on or off.
            reminder.HasIndex(r => new { r.PageId, r.UserId }).IsUnique();
            reminder.HasIndex(r => r.UserId);
            // What the reminder job looks for: undelivered reminders by time.
            reminder.HasIndex(r => r.RemindAt).HasFilter("delivered_at IS NULL");
            // The same for the mails (run 2.10).
            reminder.HasIndex(r => r.RemindAt, "ix_reminders_remind_at_mail").HasFilter("mail_delivered_at IS NULL");
        });

        modelBuilder.Entity<PushSubscription>(subscription =>
        {
            subscription.ToTable("push_subscriptions");
            subscription.Property(s => s.SessionId).HasMaxLength(64).IsRequired();
            subscription.Property(s => s.Endpoint).HasMaxLength(2048).IsRequired();
            subscription.Property(s => s.P256dh).HasMaxLength(65).IsRequired();
            subscription.Property(s => s.Auth).HasMaxLength(16).IsRequired();
            subscription.Property(s => s.Locale).HasMaxLength(35).IsRequired();
            subscription.Property(s => s.Origin).HasMaxLength(2048).IsRequired();
            subscription.HasOne<User>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
            // Every way a session ends also ends the device's reminders, with no code in each of them.
            subscription.HasOne<Session>().WithMany().HasForeignKey(s => s.SessionId).OnDelete(DeleteBehavior.Cascade);
            subscription.HasIndex(s => s.SessionId).IsUnique();
            subscription.HasIndex(s => s.Endpoint).IsUnique();
            subscription.HasIndex(s => s.UserId);
        });

        modelBuilder.Entity<PushKey>(key =>
        {
            key.ToTable("push_keys", table => table.HasCheckConstraint("ck_push_keys_single", "id = 1"));
            key.Property(k => k.Id).ValueGeneratedNever();
            key.Property(k => k.PublicKey).HasMaxLength(65).IsRequired();
            key.Property(k => k.PrivateKey).HasMaxLength(32).IsRequired();
        });

        modelBuilder.Entity<ImportRun>(import =>
        {
            import.ToTable("imports");
            import.Property(i => i.SourceType).HasMaxLength(50).IsRequired();
            import.Property(i => i.FileName).HasMaxLength(255).IsRequired();
            import.Property(i => i.State).HasMaxLength(16).IsRequired();
            import.Property(i => i.ErrorCode).HasMaxLength(64);
            import.Property(i => i.Counts).HasColumnType("jsonb").IsRequired();
            import.Property(i => i.Report).HasColumnType("jsonb").IsRequired();
            import.Property(i => i.CopyTitle).HasMaxLength(100);
            import.HasOne<Workspace>().WithMany().HasForeignKey(i => i.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            // A person's imports keep their report when they are removed, without the link.
            import.HasOne<User>().WithMany().HasForeignKey(i => i.UserId).OnDelete(DeleteBehavior.SetNull);
            import.HasIndex(i => new { i.WorkspaceId, i.CreatedAt });
            import.HasIndex(i => i.UserId);
            // One waiting or running import per workspace; the upload claims its place by inserting its row.
            import.HasIndex(i => i.WorkspaceId)
                .IsUnique()
                .HasFilter("state IN ('queued', 'running')");
        });

        modelBuilder.Entity<ImportItem>(item =>
        {
            item.ToTable("import_items");
            item.Property(i => i.SourceType).HasMaxLength(50).IsRequired();
            item.Property(i => i.ExternalId).HasMaxLength(200).IsRequired();
            item.Property(i => i.Kind).HasMaxLength(16).IsRequired();
            item.Property(i => i.ContentHash).HasMaxLength(64).IsRequired();
            item.Property(i => i.PageFingerprint).HasMaxLength(32);
            item.Property(i => i.Base).HasColumnType("jsonb");
            item.Property(i => i.ConverterVersion).HasDefaultValue(1);
            item.HasOne<Workspace>().WithMany().HasForeignKey(i => i.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            // What later imports compare against must outlive the report of the import that made it.
            item.HasOne<ImportRun>().WithMany().HasForeignKey(i => i.ImportId).OnDelete(DeleteBehavior.Restrict);
            // An item of the other app is imported once into a workspace: this is how it is found again, and the database
            // refuses a second one.
            item.HasIndex(i => new { i.WorkspaceId, i.SourceType, i.ExternalId }).IsUnique();
            item.HasIndex(i => i.ImportId);
            item.HasIndex(i => i.InkpactId);
        });

        modelBuilder.UseSnakeCaseNames();
    }
}
