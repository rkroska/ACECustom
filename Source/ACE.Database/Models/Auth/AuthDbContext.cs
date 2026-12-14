using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore;

namespace ACE.Database.Models.Auth;

public partial class AuthDbContext : DbContext
{
    public AuthDbContext()
    {
    }

    public AuthDbContext(DbContextOptions<AuthDbContext> options)
        : base(options)
    {
    }

    public virtual DbSet<Accesslevel> Accesslevel { get; set; }

    public virtual DbSet<Account> Account { get; set; }

    public virtual DbSet<AccountQuest> AccountQuest { get; set; }

    public virtual DbSet<Leaderboard> Leaderboard { get; set; }

    public virtual DbSet<LeaderboardPlacementRow> LeaderboardPlacementQuery { get; set; }

    public virtual DbSet<PortalPageAccess> PortalPageAccess { get; set; }

    public virtual DbSet<PatchNote> PatchNotes { get; set; }

    public virtual DbSet<PortalModMenuLayout> PortalModMenuLayout { get; set; }

    public virtual DbSet<PortalPlayerTool> PortalPlayerTool { get; set; }

    public virtual DbSet<PortalFeedbackReport> PortalFeedbackReport { get; set; }

    private static ServerVersion _cachedServerVersion;

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        if (!optionsBuilder.IsConfigured)
        {
            var config = Common.ConfigManager.Config.MySql.Authentication;

            var connectionString = $"server={config.Host};port={config.Port};user={config.Username};password={config.Password};database={config.Database};TreatTinyAsBoolean=False;SslMode=Disabled;AllowPublicKeyRetrieval=true;ApplicationName=ACEmulator";

            _cachedServerVersion ??= ServerVersion.AutoDetect(connectionString);

            optionsBuilder.UseMySql(connectionString, _cachedServerVersion, builder =>
            {
                builder.EnableRetryOnFailure(10);
            });
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder
            .UseCollation("utf8mb4_0900_ai_ci")
            .HasCharSet("utf8mb4");

        modelBuilder.Entity<Accesslevel>(entity =>
        {
            entity.HasKey(e => e.Level).HasName("PRIMARY");

            entity.ToTable("accesslevel");

            entity.HasIndex(e => e.Level, "level").IsUnique();

            entity.Property(e => e.Level)
                .ValueGeneratedNever()
                .HasColumnName("level");
            entity.Property(e => e.Name)
                .IsRequired()
                .HasMaxLength(45)
                .HasColumnName("name");
            entity.Property(e => e.Prefix)
                .HasMaxLength(45)
                .HasDefaultValueSql("''")
                .HasColumnName("prefix");
        });

        modelBuilder.Entity<Account>(entity =>
        {
            entity.HasKey(e => e.AccountId).HasName("PRIMARY");

            entity.ToTable("account");

            entity.HasIndex(e => e.AccessLevel, "accesslevel_idx");

            entity.HasIndex(e => e.AccountName, "accountName_uidx").IsUnique();

            entity.Property(e => e.AccountId).HasColumnName("accountId");
            entity.Property(e => e.AccessLevel).HasColumnName("accessLevel");
            entity.Property(e => e.AccountName)
                .IsRequired()
                .HasMaxLength(50)
                .HasColumnName("accountName");
            entity.Property(e => e.BanExpireTime)
                .HasColumnType("datetime")
                .HasColumnName("ban_Expire_Time");
            entity.Property(e => e.BanReason)
                .HasMaxLength(1000)
                .HasColumnName("ban_Reason");
            entity.Property(e => e.BannedByAccountId).HasColumnName("banned_By_Account_Id");
            entity.Property(e => e.BannedTime)
                .HasColumnType("datetime")
                .HasColumnName("banned_Time");
            entity.Property(e => e.CreateIP)
                .HasMaxLength(16)
                .HasColumnName("create_I_P");
            entity.Property(e => e.CreateIPNtoa)
                .HasMaxLength(45)
                .HasComputedColumnSql("inet6_ntoa(`create_I_P`)", false)
                .HasColumnName("create_I_P_ntoa");
            entity.Property(e => e.CreateTime)
                .HasDefaultValueSql("CURRENT_TIMESTAMP")
                .HasColumnType("datetime")
                .HasColumnName("create_Time");
            entity.Property(e => e.EmailAddress)
                .HasMaxLength(320)
                .HasColumnName("email_Address");
            entity.Property(e => e.LastLoginIP)
                .HasMaxLength(16)
                .HasColumnName("last_Login_I_P");
            entity.Property(e => e.LastLoginIPNtoa)
                .HasMaxLength(45)
                .HasComputedColumnSql("inet6_ntoa(`last_Login_I_P`)", false)
                .HasColumnName("last_Login_I_P_ntoa");
            entity.Property(e => e.LastLoginTime)
                .HasColumnType("datetime")
                .HasColumnName("last_Login_Time");
            entity.Property(e => e.PasswordHash)
                .IsRequired()
                .HasMaxLength(88)
                .HasComment("base64 encoded version of the hashed passwords.  88 characters are needed to base64 encode SHA512 output.")
                .HasColumnName("passwordHash");
            entity.Property(e => e.PasswordSalt)
                .IsRequired()
                .HasMaxLength(88)
                .HasDefaultValueSql("'use bcrypt'")
                .HasComment("This is no longer used, except to indicate if bcrypt is being employed for migration purposes. Previously: base64 encoded version of the password salt.  512 byte salts (88 characters when base64 encoded) are recommend for SHA512.")
                .HasColumnName("passwordSalt");
            entity.Property(e => e.TotalTimesLoggedIn).HasColumnName("total_Times_Logged_In");

            entity.HasOne(d => d.AccessLevelNavigation).WithMany(p => p.Account)
                .HasForeignKey(d => d.AccessLevel)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("fk_accesslevel");
        });

        modelBuilder.Entity<AccountQuest>(entity =>
        {
            entity.HasKey(e => new { e.AccountId, e.Quest })
                .HasName("PRIMARY")
                .HasAnnotation("MySql:IndexPrefixLength", new[] { 0, 0 });

            entity.ToTable("account_quest");

            entity.Property(e => e.AccountId).HasColumnName("accountId");
            entity.Property(e => e.Quest).HasColumnName("quest");
            entity.Property(e => e.NumTimesCompleted).HasColumnName("num_Times_Completed");
        });

        modelBuilder.Entity<Leaderboard>(entity =>
        {
            entity.HasKey(e => e.LeaderboardId).HasName("PRIMARY");

            entity.ToTable("leaderboard");

            entity.Property(e => e.LeaderboardId).HasColumnName("LeaderboardID");
            entity.Property(e => e.Character).HasMaxLength(255);
        });

        modelBuilder.Entity<LeaderboardPlacementRow>(entity =>
        {
            entity.HasNoKey();
            entity.Property(e => e.Character).HasMaxLength(255);
        });

        modelBuilder.Entity<PortalPageAccess>(entity =>
        {
            entity.HasKey(e => e.PageKey).HasName("PRIMARY");

            entity.ToTable("portal_page_access");

            entity.Property(e => e.PageKey)
                .HasMaxLength(64)
                .HasColumnName("page_key");
            entity.Property(e => e.MinLevel).HasColumnName("min_level");
            entity.Property(e => e.UpdatedAt)
                .HasColumnType("datetime")
                .HasColumnName("updated_at");
        });

        modelBuilder.Entity<PortalModMenuLayout>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("portal_mod_menu_layout");

            entity.Property(e => e.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(e => e.Revision).HasColumnName("revision");
            entity.Property(e => e.LayoutJson).HasColumnName("layout_json").HasColumnType("mediumtext").IsRequired();
            entity.Property(e => e.UpdatedBy).HasColumnName("updated_by").HasMaxLength(64);
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("datetime");
        });

        modelBuilder.Entity<PortalPlayerTool>(entity =>
        {
            entity.HasKey(e => e.ToolId).HasName("PRIMARY");

            entity.ToTable("portal_player_tool");

            entity.Property(e => e.ToolId).HasColumnName("tool_id").HasMaxLength(100).ValueGeneratedNever();
            entity.Property(e => e.Revision).HasColumnName("revision");
            entity.Property(e => e.SettingsJson).HasColumnName("settings_json").HasColumnType("text").IsRequired();
            entity.Property(e => e.FileName).HasColumnName("file_name").HasMaxLength(255);
            entity.Property(e => e.Html).HasColumnName("html").HasColumnType("mediumtext");
            entity.Property(e => e.HtmlSize).HasColumnName("html_size");
            entity.Property(e => e.UpdatedBy).HasColumnName("updated_by").HasMaxLength(64);
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("datetime");
        });

        modelBuilder.Entity<PortalFeedbackReport>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("portal_feedback_report");

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.AccountId).HasColumnName("account_id");
            entity.Property(e => e.AccountName).HasColumnName("account_name").HasMaxLength(64);
            entity.Property(e => e.Type).HasColumnName("type").HasMaxLength(8).IsRequired();
            entity.Property(e => e.Title).HasColumnName("title").HasMaxLength(120).IsRequired();
            entity.Property(e => e.Description).HasColumnName("description").HasColumnType("text").IsRequired();
            entity.Property(e => e.CharacterName).HasColumnName("character_name").HasMaxLength(64);
            entity.Property(e => e.Page).HasColumnName("page").HasMaxLength(200);
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(8).IsRequired();
            entity.Property(e => e.Reply).HasColumnName("reply").HasColumnType("text");
            entity.Property(e => e.UpdatedBy).HasColumnName("updated_by").HasMaxLength(64);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at").HasColumnType("datetime");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at").HasColumnType("datetime");
            entity.Property(e => e.ReplyUnread).HasColumnName("reply_unread").HasColumnType("tinyint(1)");
        });

        modelBuilder.Entity<PatchNote>(entity =>
        {
            entity.HasKey(e => e.Id);

            entity.ToTable("patch_notes");

            entity.HasIndex(e => e.Slug, "UX_patch_notes_slug").IsUnique();

            entity.Property(e => e.Slug).HasColumnName("slug").HasMaxLength(128).IsRequired();
            entity.Property(e => e.Title).HasColumnName("title").HasMaxLength(255).IsRequired();
            entity.Property(e => e.Summary).HasColumnName("summary").HasMaxLength(1000);
            entity.Property(e => e.Body).HasColumnName("body").HasColumnType("mediumtext").IsRequired();
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(16).IsRequired();
            entity.Property(e => e.PublishedAt).HasColumnName("published_at").HasColumnType("datetime(6)");
            entity.Property(e => e.PublishedByAccountId).HasColumnName("published_by_account_id");
            entity.Property(e => e.PostToDiscord).HasColumnName("post_to_discord");
            entity.Property(e => e.DiscordMessageId).HasColumnName("discord_message_id");
            entity.Property(e => e.CreatedAt).HasColumnType("datetime(6)").HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnType("datetime(6)").HasColumnName("updated_at");
        });

        OnModelCreatingPartial(modelBuilder);
    }

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder);
}
