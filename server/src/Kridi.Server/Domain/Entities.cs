using Microsoft.EntityFrameworkCore;

namespace Kridi.Server.Domain;

/// <summary>Un commerce (hanout). Son propriétaire écrit au bot depuis <see cref="OwnerPhone"/>.</summary>
public class Shop
{
    public int Id { get; set; }
    public string Name { get; set; } = "";

    /// <summary>Numéro WhatsApp du propriétaire au format international sans "+" (ex. 212612345678).</summary>
    public string OwnerPhone { get; set; } = "";

    /// <summary>Jeton utilisé par l'application mobile pour synchroniser.</summary>
    public string ApiToken { get; set; } = "";

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<Customer> Customers { get; set; } = [];
}

public class Customer
{
    public int Id { get; set; }
    public int ShopId { get; set; }
    public Shop? Shop { get; set; }
    public string Name { get; set; } = "";
    public string Phone { get; set; } = "";
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DeletedAt { get; set; }
    public List<Entry> Entries { get; set; } = [];
}

public enum EntrySource { App, WhatsApp }

/// <summary>Mouvement du carnet : montant positif = crédit (kridi), négatif = paiement (khlles).</summary>
public class Entry
{
    public int Id { get; set; }
    public int ShopId { get; set; }
    public int CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public decimal Amount { get; set; }
    public string Note { get; set; } = "";
    public EntrySource Source { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Annulation logique (bouton « إلغاء » ou suppression dans l'app).</summary>
    public DateTime? DeletedAt { get; set; }
}

/// <summary>Messages WhatsApp déjà traités : Meta peut renvoyer le même webhook plusieurs fois.</summary>
public class ProcessedMessage
{
    public string Id { get; set; } = "";
    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
}

public class KridiDb(DbContextOptions<KridiDb> options) : DbContext(options)
{
    public DbSet<Shop> Shops => Set<Shop>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Entry> Entries => Set<Entry>();
    public DbSet<ProcessedMessage> ProcessedMessages => Set<ProcessedMessage>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Shop>().HasIndex(s => s.OwnerPhone).IsUnique();
        b.Entity<Shop>().HasIndex(s => s.ApiToken).IsUnique();
        b.Entity<Customer>().HasIndex(c => new { c.ShopId, c.UpdatedAt });
        b.Entity<Entry>().HasIndex(e => new { e.ShopId, e.UpdatedAt });
        b.Entity<Entry>().HasIndex(e => e.CustomerId);
        // SQLite perd le type « UTC » des dates : on le rétablit à la lecture (sérialisées avec « Z »).
        foreach (var entity in b.Model.GetEntityTypes())
        foreach (var prop in entity.GetProperties().Where(p => p.ClrType == typeof(DateTime) || p.ClrType == typeof(DateTime?)))
        {
            if (prop.ClrType == typeof(DateTime))
                prop.SetValueConverter(new Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTime, DateTime>(
                    v => v.Kind == DateTimeKind.Local ? v.ToUniversalTime() : v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc)));
            else
                prop.SetValueConverter(new Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTime?, DateTime?>(
                    v => v.HasValue && v.Value.Kind == DateTimeKind.Local ? v.Value.ToUniversalTime() : v, v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v));
        }

        // SQLite ne gère pas decimal nativement : stockage en centimes.
        b.Entity<Entry>().Property(e => e.Amount).HasConversion(v => (long)Math.Round(v * 100), v => v / 100m);
    }
}
