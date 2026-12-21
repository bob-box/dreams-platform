using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Borderland.Dreams.Models;
using Borderland.Dreams.Interfaces;
using System.Security.Claims;
using System.Text.Json;

namespace Borderland.Dreams.Data;

public class ApplicationDbContext : IdentityDbContext<User>, IDataProtectionKeyContext
{
    private readonly IAppTime _appTime;
    private readonly IHttpContextAccessor _httpContextAccessor;

    public ApplicationDbContext(
        DbContextOptions options,
        IAppTime appTime,
        IHttpContextAccessor httpContextAccessor)
        : base(options)
    {
        _appTime = appTime;
        _httpContextAccessor = httpContextAccessor;
        ValidateCreatedAtInterfaces();
    }

    // Holds the data protection keys so they survive deploys and are shared between Fly machines.
    public DbSet<DataProtectionKey> DataProtectionKeys { get; set; } = null!;

    public DbSet<Cloud> Cloud { get; set; } = default!;
    public DbSet<Dream> Dream { get; set; } = default!;
    public DbSet<DreamApplicationField> DreamApplicationField { get; set; } = default!;
    public DbSet<DreamApplicationAnswer> DreamApplicationAnswer { get; set; } = default!;
    public DbSet<Comment> Comment { get; set; } = default!;
    public DbSet<BudgetItem> BudgetItem { get; set; } = default!;
    public DbSet<Dreamer> Dreamer { get; set; } = default!;
    public DbSet<Wallet> Wallet { get; set; } = default!;
    public DbSet<FundingRound> FundingRound { get; set; } = default!;
    public DbSet<Fund> Fund { get; set; } = default!;
    public DbSet<Tag> Tag { get; set; } = default!;
    public DbSet<CloudInfo> CloudInfo { get; set; } = default!;
    public DbSet<AuditLogEntry> AuditLog { get; set; } = default!;
    public DbSet<EmailSettings> EmailSettings { get; set; } = default!;
    public DbSet<Email> Email { get; set; } = default!;
    public DbSet<FavoriteDream> FavoriteDream { get; set; } = default!;

    protected override async void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Hide soft-deleted Clouds and Dreams from normal queries; CloudInfo and Comment follow their parent's visibility.
        modelBuilder.Entity<Cloud>().HasQueryFilter(x => !x.IsDeleted);
        modelBuilder.Entity<Dream>().HasQueryFilter(x => !x.IsDeleted && !x.Cloud.IsDeleted);
        modelBuilder.Entity<CloudInfo>().HasQueryFilter(x => !x.Cloud.IsDeleted);
        modelBuilder.Entity<Comment>().HasQueryFilter(comment => !comment.Dream.IsDeleted && !comment.Dream.Cloud.IsDeleted);

        // Exclude Identity phone fields because the application does not use phone-number functionality.
        modelBuilder.Entity<User>()
            .Ignore(u => u.PhoneNumber)
            .Ignore(u => u.PhoneNumberConfirmed);

        // Load a user's wallets without requiring callers to explicitly Include the navigation.
        modelBuilder.Entity<User>()
            .Navigation(e => e.Wallets)
            .AutoInclude();

        // Dreams and tags can be associated many-to-many without a separate join entity in the model.
        modelBuilder.Entity<Dream>()
            .HasMany(e => e.Tags)
            .WithMany();

        // A tag belongs to one Cloud; remove its tags on a physical Cloud delete.
        modelBuilder.Entity<Tag>()
            .HasOne(t => t.Cloud)
            .WithMany(c => c.Tags)
            .HasForeignKey(t => t.CloudID)
            .OnDelete(DeleteBehavior.Cascade);

        // Prevent duplicate Cloud names and route slugs across the database.
        modelBuilder.Entity<Cloud>()
            .HasIndex(e => e.Name)
            .IsUnique();
        modelBuilder.Entity<Cloud>()
            .HasIndex(e => e.Slug)
            .IsUnique();

        // Keep fields owned by a Cloud; a physical Cloud delete cascades to its field definitions.
        modelBuilder.Entity<DreamApplicationField>()
            .HasOne(field => field.Cloud)
            .WithMany(cloud => cloud.DreamApplicationFields)
            .HasForeignKey(field => field.CloudID)
            .OnDelete(DeleteBehavior.Cascade);

        // Supports retrieving a Cloud's fields in their configured order.
        modelBuilder.Entity<DreamApplicationField>()
            .HasIndex(field => new { field.CloudID, field.DisplayOrder });

        // Answers reference both parents; physically deleting a Dream or field also deletes its answers.
        modelBuilder.Entity<DreamApplicationAnswer>()
            .HasOne(answer => answer.Dream)
            .WithMany(dream => dream.ApplicationAnswers)
            .HasForeignKey(answer => answer.DreamID)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<DreamApplicationAnswer>()
            .HasOne(answer => answer.Field)
            .WithMany(field => field.Answers)
            .HasForeignKey(answer => answer.FieldID)
            .OnDelete(DeleteBehavior.Cascade);

        // A Dream can have only one answer for each configured field.
        modelBuilder.Entity<DreamApplicationAnswer>()
            .HasIndex(answer => new { answer.DreamID, answer.FieldID })
            .IsUnique();

        // Supports lookups and deletes of all answers for a field.
        modelBuilder.Entity<DreamApplicationAnswer>()
            .HasIndex(answer => answer.FieldID);

        // New Clouds do not send dream welcome messages until an admin enables the option.
        modelBuilder.Entity<Cloud>()
            .Property(cloud => cloud.SendDreamWelcomeEmail)
            .HasDefaultValue(false);
            
        // Each Cloud has at most one info record; remove it if the Cloud is physically deleted.
        modelBuilder.Entity<CloudInfo>()
            .HasOne(e => e.Cloud)
            .WithOne(e => e.Info)
            .HasForeignKey<CloudInfo>(e => e.CloudID)
            .OnDelete(DeleteBehavior.Cascade);

        // Enforce one wallet per user in each Cloud.
        modelBuilder.Entity<Wallet>()
            .HasIndex(x => new { x.UserID, x.CloudID })
            .IsUnique();

        // Keep funding records when their funder account is removed.
        modelBuilder.Entity<Fund>()
            .HasOne(fund => fund.User)
            .WithMany()
            .HasForeignKey(fund => fund.UserID)
            .OnDelete(DeleteBehavior.SetNull);

        // Support audit history queries by Cloud/time and by the audited entity and action.
        modelBuilder.Entity<AuditLogEntry>()
            .HasIndex(x => new { x.CloudID, x.CreatedAtUtc });
        modelBuilder.Entity<AuditLogEntry>()
            .HasIndex(x => new { x.EntityType, x.EntityID, x.Action });

        // Bound comment size and efficiently load a Dream's comments in chronological order.
        modelBuilder.Entity<Comment>()
            .Property(comment => comment.Body)
            .HasMaxLength(1000);
        modelBuilder.Entity<Comment>()
            .HasIndex(comment => new { comment.DreamID, comment.CreatedAtUtc });

        // Preserve comments if an author is removed, and preserve reply threads by blocking parent deletion.
        modelBuilder.Entity<Comment>()
            .HasOne(comment => comment.Author)
            .WithMany()
            .HasForeignKey(comment => comment.AuthorID)
            .OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<Comment>()
            .HasOne(comment => comment.ParentComment)
            .WithMany(comment => comment.Replies)
            .HasForeignKey(comment => comment.ParentCommentID)
            .OnDelete(DeleteBehavior.Restrict);

        // Keep private user favorites hidden when the Dream or its Cloud is soft-deleted,
        // and omit FavoriteDream from GetAuditEntityInfo so favorites remain private.
        modelBuilder.Entity<FavoriteDream>()
            .HasQueryFilter(favorite => !favorite.Dream.IsDeleted && !favorite.Dream.Cloud.IsDeleted);
        modelBuilder.Entity<FavoriteDream>()
            .HasIndex(favorite => new { favorite.UserID, favorite.DreamID })
            .IsUnique();
        modelBuilder.Entity<FavoriteDream>()
            .HasIndex(favorite => new { favorite.UserID, favorite.CreatedAtUtc });
        modelBuilder.Entity<FavoriteDream>()
            .HasOne(favorite => favorite.Dream)
            .WithMany()
            .HasForeignKey(favorite => favorite.DreamID)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<FavoriteDream>()
            .HasOne(favorite => favorite.User)
            .WithMany()
            .HasForeignKey(favorite => favorite.UserID)
            .OnDelete(DeleteBehavior.Cascade);

        base.OnModelCreating(modelBuilder);
    }

    /// <summary>
    /// Ensures every entity with a <c>CreatedAtUtc</c> property has the interface for auto populating that field.
    /// </summary>
    private void ValidateCreatedAtInterfaces()
    {
        var entityTypes = Model.GetEntityTypes();

        var violations = entityTypes
            .Where(e => !e.ClrType.IsAssignableTo(typeof(IAutoPopulateCreatedAtOnAdd))
                     && e.GetProperties().Any(p => p.Name == nameof(IAutoPopulateCreatedAtOnAdd.CreatedAtUtc)));

        if (violations.Any())
        {
            var names = string.Join(", ", violations.Select(e => e.ClrType.Name));
            throw new InvalidOperationException(
                $"The following entities have a CreatedAt property but are missing IAutoPopulateCreatedAtOnAdd: {names}");
        }
    }

    /// <summary>
    /// Applies creation timestamps and saves tracked entity changes, recording their audit entries when needed.
    /// </summary>
    /// <returns>The total number of state entries written, including audit entries.</returns>
    /// <remarks>
    /// Entity changes are saved first so generated keys are available to the audit rows. For relational providers,
    /// both saves use the current transaction or a new transaction, preventing a failed audit write from leaving
    /// unaudited entity changes. If there are no auditable changes, EF Core saves once without a second save.
    /// </remarks>
    public override int SaveChanges()
    {
        ApplyCreatedAt();
        ChangeTracker.DetectChanges();
        var dreamCloudIds = ResolveDreamCloudIds();
        var pendingAudit = CreatePendingAuditEntries(dreamCloudIds);
        if (pendingAudit.Count == 0)
            return base.SaveChanges();

        // Save entity changes and their audit rows atomically; generated entity IDs are known after the first save.
        using var transaction = Database.IsRelational() && Database.CurrentTransaction == null
            ? Database.BeginTransaction()
            : null;

        var result = base.SaveChanges();
        AddAuditEntries(pendingAudit, dreamCloudIds);
        result += base.SaveChanges();
        transaction?.Commit();
        return result;
    }

    /// <summary>
    /// Asynchronously applies creation timestamps and saves tracked entity changes, recording audit entries when needed.
    /// </summary>
    /// <param name="cancellationToken">A token that can cancel the save operation.</param>
    /// <returns>The total number of state entries written, including audit entries.</returns>
    /// <remarks>
    /// Entity changes are saved first so generated keys are available to the audit rows. For relational providers,
    /// both saves use the current transaction or a new transaction, preventing a failed audit write from leaving
    /// unaudited entity changes. If there are no auditable changes, EF Core saves once without a second save.
    /// </remarks>
    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        ApplyCreatedAt();
        ChangeTracker.DetectChanges();
        var dreamCloudIds = await ResolveDreamCloudIdsAsync(cancellationToken);
        var pendingAudit = CreatePendingAuditEntries(dreamCloudIds);
        if (pendingAudit.Count == 0)
            return await base.SaveChangesAsync(cancellationToken);

        // Save entity changes and their audit rows atomically; generated entity IDs are known after the first save.
        await using var transaction = Database.IsRelational() && Database.CurrentTransaction == null
            ? await Database.BeginTransactionAsync(cancellationToken)
            : null;

        var result = await base.SaveChangesAsync(cancellationToken);
        AddAuditEntries(pendingAudit, dreamCloudIds);
        result += await base.SaveChangesAsync(cancellationToken);
        if (transaction != null)
            await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private static readonly IReadOnlyDictionary<int, int> EmptyDreamCloudIds = new Dictionary<int, int>();

    /// <summary>
    /// Collects positive dream IDs referenced by tracked auditable changes whose parent dreams are not tracked.
    /// </summary>
    private HashSet<int> GetMissingAuditDreamIds()
    {
        var trackedDreamIds = ChangeTracker.Entries<Dream>()
            .Select(entry => entry.Entity.ID)
            .ToHashSet();
        var missingDreamIds = new HashSet<int>();

        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
                continue;

            int dreamId;
            if (entry.Metadata.Name == "DreamTag")
            {
                if (entry.Property("DreamID").CurrentValue is not int tagDreamId)
                    continue;
                dreamId = tagDreamId;
            }
            else
            {
                dreamId = entry.Entity switch
                {
                    BudgetItem item => item.DreamID,
                    Dreamer dreamer => dreamer.DreamID,
                    Fund fund => fund.DreamID,
                    Comment comment => comment.DreamID,
                    Expense expense => expense.DreamID,
                    _ => 0
                };
            }

            if (dreamId > 0 && !trackedDreamIds.Contains(dreamId))
                missingDreamIds.Add(dreamId);
        }

        return missingDreamIds;
    }

    private IReadOnlyDictionary<int, int> ResolveDreamCloudIds()
    {
        var missingDreamIds = GetMissingAuditDreamIds();
        if (missingDreamIds.Count == 0)
            return EmptyDreamCloudIds;

        return Dream.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(dream => missingDreamIds.Contains(dream.ID))
            .Select(dream => new { dream.ID, dream.CloudID })
            .ToDictionary(dream => dream.ID, dream => dream.CloudID);
    }

    private async Task<IReadOnlyDictionary<int, int>> ResolveDreamCloudIdsAsync(CancellationToken cancellationToken)
    {
        var missingDreamIds = GetMissingAuditDreamIds();
        if (missingDreamIds.Count == 0)
            return EmptyDreamCloudIds;

        return await Dream.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(dream => missingDreamIds.Contains(dream.ID))
            .Select(dream => new { dream.ID, dream.CloudID })
            .ToDictionaryAsync(dream => dream.ID, dream => dream.CloudID, cancellationToken);
    }

    /// <summary>
    /// Converts the current tracked entity changes into audit data before the changes are persisted.
    /// </summary>
    /// <returns>Audit entries containing the action and changed values for supported entity types.</returns>
    /// <remarks>
    /// Many-to-many tag join rows are represented as Dream tag changes, and soft-delete state transitions are
    /// represented as delete or restore actions rather than ordinary updates. Unchanged updates are omitted, and
    /// multiple changes for the same entity and action are combined into one audit entry.
    /// </remarks>
    private List<PendingAuditEntry> CreatePendingAuditEntries(IReadOnlyDictionary<int, int> dreamCloudIds)
    {
        var changes = new List<PendingAuditChange>();

        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
                continue;

            // EF tracks many-to-many tag links as shared join rows, so translate them into dream-level changes.
            if (entry.Metadata.Name == "DreamTag")
            {
                var dreamId = (int)entry.Property("DreamID").CurrentValue!;
                var tagId = (int)entry.Property("TagsID").CurrentValue!;
                var tagName = ChangeTracker.Entries<Tag>()
                    .FirstOrDefault(tag => tag.Entity.ID == tagId)?.Entity.Title ?? $"Tag {tagId}";
                var isAdded = entry.State == EntityState.Added;
                changes.Add(new PendingAuditChange(
                    "Dream",
                    entry.Entity,
                    dreamId,
                    GetDreamCloudID(dreamId, dreamCloudIds),
                    ChangeTracker.Entries<Dream>()
                        .FirstOrDefault(dream => dream.Entity.ID == dreamId)?.Entity.Name ?? "Dream",
                    "Updated",
                    new Dictionary<string, AuditChange>
                    {
                        ["Tags"] = new AuditChange(isAdded ? null : tagName, isAdded ? tagName : null)
                    },
                    IsDreamTag: true));
                continue;
            }

            var entity = entry.Entity;
            var (entityType, entityId, cloudId, entityName, prefix) = GetAuditEntityInfo(entity, dreamCloudIds);

            if (entityType == null)
                continue;

            var (actionOverride, omittedProperty) = GetCommentAuditRule(entry);

            // Soft-deleted entities remain Modified in EF, but should read as deletions in the log.
            var deleted = entry.State == EntityState.Deleted ||
                          (entry.State == EntityState.Modified &&
                           entry.Properties.Any(p => p.Metadata.Name == "IsDeleted" &&
                               p.IsModified && p.CurrentValue is true));
            // A soft-delete reversal is a distinct lifecycle event, not an ordinary edit.
            var restored = entry.State == EntityState.Modified &&
                           entry.Properties.Any(p => p.Metadata.Name == "IsDeleted" &&
                               p.IsModified && p.OriginalValue is true && p.CurrentValue is false);
            var action = actionOverride ?? (entry.State == EntityState.Added
                ? "Created"
                : deleted ? "Deleted" : restored ? "Restored" : "Updated");

            var values = new Dictionary<string, AuditChange>();
            foreach (var property in entry.Properties)
            {
                if (property.Metadata.IsPrimaryKey() || property.Metadata.Name == omittedProperty)
                    continue;

                if (entry.State == EntityState.Added)
                {
                    values[PropertyName(prefix, property.Metadata.Name)] = new AuditChange(null, FormatValue(property.CurrentValue));
                }
                else if (entry.State == EntityState.Deleted || property.IsModified)
                {
                    var oldValue = property.OriginalValue;
                    var newValue = entry.State == EntityState.Deleted ? null : property.CurrentValue;
                    values[PropertyName(prefix, property.Metadata.Name)] =
                        new AuditChange(FormatValue(oldValue), FormatValue(newValue));
                }
            }

            if (values.Count == 0 && action == "Updated")
                continue;

            changes.Add(new PendingAuditChange(
                entityType,
                entity,
                entityId,
                cloudId,
                entityName ?? entityType,
                action,
                values));
        }

        return changes
            .GroupBy(x => new { x.EntityType, x.Entity, x.Action })
            .Select(group => new PendingAuditEntry(
                group.Key.EntityType,
                group.Key.Entity,
                group.First().EntityID,
                group.First().CloudID,
                group.First().EntityName,
                group.Key.Action,
                group.SelectMany(x => x.Changes).ToDictionary(x => x.Key, x => x.Value),
                group.First().IsDreamTag))
            .ToList();
    }

    private static (string? Action, string? OmittedProperty) GetCommentAuditRule(
        EntityEntry entry)
    {
        if (entry.Entity is not Models.Comment || entry.State != EntityState.Modified)
            return default;

        var deletedUtc = entry.Property(nameof(Models.Comment.DeletedUtc));
        // Omit the body from the deletion entry. Earlier create and edit entries retain their text.
        return deletedUtc.IsModified && deletedUtc.OriginalValue is null && deletedUtc.CurrentValue is DateTime
            ? ("Deleted", nameof(Models.Comment.Body))
            : default;
    }

    /// <summary>
    /// Adds the captured audit data to the context after entity changes have been saved.
    /// </summary>
    /// <param name="pendingAudit">The audit data captured before persistence.</param>
    /// <remarks>
    /// Entity metadata is resolved again after saving so generated IDs and current names are available; captured
    /// values are retained as fallbacks. The actor comes from the current HTTP user, with the identity ID used
    /// when no display name is available and System used when there is no user ID.
    /// </remarks>
    private void AddAuditEntries(
        IReadOnlyList<PendingAuditEntry> pendingAudit,
        IReadOnlyDictionary<int, int> dreamCloudIds)
    {
        var user = _httpContextAccessor.HttpContext?.User;
        var userId = user?.FindFirstValue(ClaimTypes.NameIdentifier);
        var userName = user?.Identity?.Name;
        if (string.IsNullOrWhiteSpace(userName))
            userName = userId ?? "System";

        foreach (var pending in pendingAudit)
        {
            if (pending.IsDreamTag)
            {
                var resolvedDreamId = pending.Entity is IDictionary<string, object> joinEntity
                    && joinEntity.TryGetValue("DreamID", out var rawDreamId)
                    && rawDreamId is int dreamId
                    ? dreamId
                    : pending.EntityID;
                var trackedDream = ChangeTracker.Entries<Dream>()
                    .FirstOrDefault(dream => dream.Entity.ID == resolvedDreamId)?.Entity;
                var resolvedCloudId = trackedDream?.CloudID
                    ?? (dreamCloudIds.TryGetValue(resolvedDreamId, out var cachedCloudId) ? cachedCloudId : pending.CloudID);
                var resolvedEntityName = trackedDream?.Name ?? pending.EntityName;

                AuditLog.Add(new AuditLogEntry
                {
                    CreatedAtUtc = _appTime.UtcNow,
                    CloudID = resolvedCloudId,
                    EntityType = pending.EntityType,
                    EntityID = resolvedDreamId,
                    EntityName = resolvedEntityName,
                    Action = pending.Action,
                    UserID = userId,
                    UserName = userName,
                    Changes = JsonSerializer.Serialize(pending.Changes)
                });
                continue;
            }

            var (entityType, entityId, cloudId, entityName, _) = GetAuditEntityInfo(pending.Entity, dreamCloudIds);

            AuditLog.Add(new AuditLogEntry
            {
                CreatedAtUtc = _appTime.UtcNow,
                CloudID = entityType == null ? pending.CloudID : cloudId,
                EntityType = entityType ?? pending.EntityType,
                EntityID = entityType == null ? pending.EntityID : entityId,
                EntityName = entityType == null ? pending.EntityName : entityName ?? pending.EntityName,
                Action = pending.Action,
                UserID = userId,
                UserName = userName,
                Changes = JsonSerializer.Serialize(pending.Changes)
            });
        }
    }

    /// <summary>
    /// Maps a supported entity to the identifying information needed for a cloud-scoped audit row.
    /// </summary>
    /// <param name="entity">The changed entity.</param>
    /// <param name="dreamCloudIds">Preloaded dream-to-cloud mappings for untracked dreams.</param>
    /// <returns>
    /// The audit type, entity ID, owning cloud ID, optional display name, and optional property-name prefix;
    /// an unsupported entity has a null type.
    /// </returns>
    private (string? EntityType, int EntityID, int CloudID, string? EntityName, string? Prefix)
        GetAuditEntityInfo(object entity, IReadOnlyDictionary<int, int> dreamCloudIds)
    {
        return entity switch
        {
            Dream dream => ("Dream", dream.ID, dream.CloudID, dream.Name, null),
            Cloud cloud => ("Cloud", cloud.ID, cloud.ID, cloud.Name, null),
            FundingRound round => ("Funding round", round.ID, round.CloudID, null, null),
            CloudInfo info => ("Cloud", info.CloudID, info.CloudID, "Cloud info", "Info"),
            BudgetItem item => ("Budget item", item.ID, GetDreamCloudID(item.DreamID, dreamCloudIds), item.Name, null),
            Dreamer dreamer => ("Dreamer", dreamer.ID, GetDreamCloudID(dreamer.DreamID, dreamCloudIds),
                GetTrackedUserName(dreamer.UserID) ?? dreamer.UserID, null),
            Wallet wallet => ("Wallet", wallet.ID, wallet.CloudID,
                GetTrackedUserName(wallet.UserID) ?? wallet.UserID, null),
            Fund fund => ("Fund", fund.ID, GetFundCloudID(fund, dreamCloudIds),
                $"Fund for {GetDreamName(fund.DreamID)}", null),
            Tag tag => ("Tag", tag.ID, tag.CloudID, tag.Title, null),
            Comment comment => ("Comment", comment.ID, GetDreamCloudID(comment.DreamID, dreamCloudIds),
                $"Comment on {GetDreamName(comment.DreamID)}", null),
            Expense expense => ("Expense", expense.ID, GetDreamCloudID(expense.DreamID, dreamCloudIds),
                expense.Description, null),
            _ => (null, 0, 0, null, null)
        };
    }

    /// <summary>
    /// Resolves a dream's cloud from tracked entities or the preloaded dream-to-cloud lookup.
    /// </summary>
    /// <param name="dreamId">The dream whose owning cloud is needed.</param>
    /// <param name="dreamCloudIds">Preloaded dream-to-cloud mappings for untracked dreams.</param>
    /// <returns>The owning cloud ID, or zero if the dream cannot be found.</returns>
    private int GetDreamCloudID(int dreamId, IReadOnlyDictionary<int, int> dreamCloudIds)
    {
        var trackedDream = ChangeTracker.Entries<Dream>()
            .FirstOrDefault(dream => dream.Entity.ID == dreamId)?.Entity;
        if (trackedDream != null)
            return trackedDream.CloudID;

        return dreamCloudIds.GetValueOrDefault(dreamId);
    }

    /// <summary>
    /// Gets a dream's tracked name for use in a related entity's audit label.
    /// </summary>
    /// <param name="dreamId">The dream whose name is needed.</param>
    /// <returns>The tracked dream name, or a readable ID-based label when the dream is not tracked.</returns>
    private string GetDreamName(int dreamId) =>
        ChangeTracker.Entries<Dream>()
            .FirstOrDefault(dream => dream.Entity.ID == dreamId)?.Entity.Name ?? $"Dream {dreamId}";

    /// <summary>
    /// Resolves a fund's cloud through its tracked dream, preloaded dream lookup, funding round, or wallet relationship.
    /// </summary>
    /// <param name="fund">The fund being audited.</param>
    /// <param name="dreamCloudIds">Preloaded dream-to-cloud mappings for untracked dreams.</param>
    /// <returns>The related cloud ID, or zero if it cannot be resolved.</returns>
    private int GetFundCloudID(Fund fund, IReadOnlyDictionary<int, int> dreamCloudIds)
    {
        var dreamCloudId = GetDreamCloudID(fund.DreamID, dreamCloudIds);
        if (dreamCloudId != 0)
            return dreamCloudId;

        var fundingRound = fund.FundingRoundID.HasValue
            ? ChangeTracker.Entries<FundingRound>()
                .FirstOrDefault(round => round.Entity.ID == fund.FundingRoundID.Value)?.Entity
            : null;
        if (fundingRound != null)
            return fundingRound.CloudID;

        return ChangeTracker.Entries<Wallet>()
            .FirstOrDefault(wallet => wallet.Entity.UserID == fund.UserID)?.Entity.CloudID ?? 0;
    }

    /// <summary>
    /// Looks up a user's display name without issuing a database query.
    /// </summary>
    /// <param name="userId">The user's identity ID.</param>
    /// <returns>The tracked user's name, or <see langword="null"/> when the user is not tracked.</returns>
    private string? GetTrackedUserName(string userId) =>
        ChangeTracker.Entries<User>().FirstOrDefault(user => user.Entity.Id == userId)?.Entity.Name;

    /// <summary>
    /// Adds a parent-property prefix for changes originating from a nested entity.
    /// </summary>
    /// <param name="prefix">The optional parent-property name.</param>
    /// <param name="propertyName">The changed property name.</param>
    private static string PropertyName(string? prefix, string propertyName) =>
        prefix == null ? propertyName : $"{prefix}.{propertyName}";

    /// <summary>
    /// Formats a property value consistently for storage in the audit log.
    /// </summary>
    /// <returns>
    /// <see langword="null"/> for a null value, an ISO 8601 string for date/time values, or an invariant string
    /// for other values.
    /// </returns>
    private static string? FormatValue(object? value) =>
        value switch
        {
            null => null,
            DateTime dateTime => dateTime.ToString("O"),
            DateTimeOffset dateTimeOffset => dateTimeOffset.ToString("O"),
            _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)
        };

    private sealed record AuditChange(string? OldValue, string? NewValue);
    private sealed record PendingAuditChange(
        string EntityType,
        object Entity,
        int EntityID,
        int CloudID,
        string EntityName,
        string Action,
        Dictionary<string, AuditChange> Changes,
        bool IsDreamTag = false);
    private sealed record PendingAuditEntry(
        string EntityType,
        object Entity,
        int EntityID,
        int CloudID,
        string EntityName,
        string Action,
        Dictionary<string, AuditChange> Changes,
        bool IsDreamTag = false);

    /// <summary>
    /// Sets <c>CreatedAtUtc</c> on added entities that implement <see cref="IAutoPopulateCreatedAtOnAdd"/>
    /// and prevents the timestamp from being changed on existing entities.
    /// </summary>
    private void ApplyCreatedAt()
    {
        var entries = ChangeTracker
            .Entries<IAutoPopulateCreatedAtOnAdd>()
            .Where(e => e.State == EntityState.Added);

        foreach (var entry in entries)
        {
            entry.Entity.CreatedAtUtc = _appTime.UtcNow;
        }

        // Prevent modification of CreatedAt on existing entities
        var modifiedEntries = ChangeTracker
            .Entries<IAutoPopulateCreatedAtOnAdd>()
            .Where(e => e.State == EntityState.Modified);

        foreach (var entry in modifiedEntries)
        {
            var property = entry.Property(e => e.CreatedAtUtc);
            if (property.IsModified)
            {
                property.CurrentValue = property.OriginalValue;
                property.IsModified = false;
            }
        }
    }
}