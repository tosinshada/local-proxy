using LocalApiProxy.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace LocalApiProxy.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    internal DbSet<ProfileEntity> Profiles => Set<ProfileEntity>();
    internal DbSet<OriginEntity> Origins => Set<OriginEntity>();
    internal DbSet<SettingsEntity> Settings => Set<SettingsEntity>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        var profiles = model.Entity<ProfileEntity>();
        profiles.ToTable("ProxyProfiles", table =>
        {
            table.HasCheckConstraint("CK_Profile_Ports",
                "(PreferredPort IS NULL OR PreferredPort BETWEEN 1 AND 65535) AND (LastPort IS NULL OR LastPort BETWEEN 1 AND 65535) AND (PortMode <> 'Fixed' OR PreferredPort IS NOT NULL)");
            table.HasCheckConstraint("CK_Profile_Limits",
                "ConnectTimeoutSeconds BETWEEN 1 AND 3600 AND ActivityTimeoutSeconds BETWEEN 1 AND 86400 AND MaxRequestBodyBytes > 0");
            table.HasCheckConstraint("CK_Profile_Enums",
                "Protocol IN ('Https', 'Http') AND PortMode IN ('Automatic', 'Fixed')");
            table.HasCheckConstraint("CK_Profile_Name", "length(trim(Name)) BETWEEN 1 AND 200");
        });
        profiles.HasKey(x => x.Id);
        profiles.HasIndex(x => x.CreatedUtc);
        profiles.Property(x => x.Name).IsRequired().HasMaxLength(200);
        profiles.Property(x => x.UpstreamBaseUrl).IsRequired();
        profiles.Property(x => x.Protocol).HasConversion<string>();
        profiles.Property(x => x.PortMode).HasConversion<string>();
        profiles.Property(x => x.AllowedMethods).HasDefaultValue("GET,HEAD,POST,PUT,PATCH,DELETE,OPTIONS");
        profiles.Property(x => x.AllowedRequestHeaders).HasDefaultValue("Authorization,Content-Type");
        profiles.Property(x => x.ExposedResponseHeaders).HasDefaultValue("Location,Retry-After,X-Request-Id");
        profiles.HasMany(x => x.Origins).WithOne().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade);

        var origins = model.Entity<OriginEntity>();
        origins.ToTable("ProfileAllowedOrigins");
        origins.HasKey(x => new { x.ProfileId, x.Origin });
        origins.Property(x => x.Origin).IsRequired();

        var settings = model.Entity<SettingsEntity>();
        settings.ToTable("AppSettings", table => table.HasCheckConstraint("CK_Settings_Singleton", "Id = 1"));
        settings.HasKey(x => x.Id);
        settings.Property(x => x.Id).ValueGeneratedNever();
        settings.Property(x => x.CertificateThumbprint).HasMaxLength(128);
    }
}

internal sealed class ProfileEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string UpstreamBaseUrl { get; set; } = "";
    public LocalProtocol Protocol { get; set; }
    public PortMode PortMode { get; set; }
    public int? PreferredPort { get; set; }
    public int? LastPort { get; set; }
    public bool AutoStart { get; set; }
    public int ConnectTimeoutSeconds { get; set; }
    public int ActivityTimeoutSeconds { get; set; }
    public long MaxRequestBodyBytes { get; set; }
    public bool RewriteRedirects { get; set; }
    public bool ForwardedHeaders { get; set; }
    public bool LocalCorsEnabled { get; set; }
    public bool AllowCredentials { get; set; }
    public string AllowedMethods { get; set; } = "GET,HEAD,POST,PUT,PATCH,DELETE,OPTIONS";
    public string AllowedRequestHeaders { get; set; } = "Authorization,Content-Type";
    public string ExposedResponseHeaders { get; set; } = "Location,Retry-After,X-Request-Id";
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public List<OriginEntity> Origins { get; set; } = [];
}

internal sealed class OriginEntity
{
    public Guid ProfileId { get; set; }
    public string Origin { get; set; } = "";
}

internal sealed class SettingsEntity
{
    public int Id { get; set; } = 1;
    public string? CertificateThumbprint { get; set; }
}

public sealed class DesignTimeContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        return new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite("Data Source=design-time.db").Options);
    }
}
