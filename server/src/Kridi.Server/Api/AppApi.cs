using System.Security.Cryptography;
using Kridi.Server.Bot;
using Kridi.Server.Domain;
using Microsoft.EntityFrameworkCore;

namespace Kridi.Server.Api;

public record CreateShopRequest(string Name, string OwnerPhone);
public record CreateShopResponse(int Id, string ApiToken);
public record CustomerDto(int Id, string Name, string Phone, decimal Balance, DateTime UpdatedAt, bool Deleted);
public record SaveCustomerRequest(string Name, string? Phone);
public record EntryDto(int Id, int CustomerId, decimal Amount, string Note, string Source, DateTime CreatedAt, DateTime UpdatedAt, bool Deleted);
public record AddEntryRequest(decimal Amount, string? Note);
public record SyncResponse(DateTime ServerTime, List<CustomerDto> Customers, List<EntryDto> Entries);

/// <summary>API utilisée par l'application mobile Kridi (synchronisation du carnet).</summary>
public static class AppApi
{
    public static void MapAppApi(this WebApplication app)
    {
        // Inscription d'un commerce (réservée à l'administrateur du service).
        app.MapPost("/api/shops", async (CreateShopRequest req, HttpRequest http, KridiDb db, IConfiguration config) =>
        {
            var adminKey = config["Admin:Key"];
            if (string.IsNullOrEmpty(adminKey) || http.Headers["X-Admin-Key"] != adminKey) return Results.Unauthorized();
            if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.OwnerPhone))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["shop"] = ["Name and OwnerPhone are required."] });
            var phone = PhoneFormat.ToInternational(req.OwnerPhone);
            if (await db.Shops.AnyAsync(s => s.OwnerPhone == phone)) return Results.Conflict();
            var shop = new Shop
            {
                Name = req.Name.Trim(),
                OwnerPhone = phone,
                ApiToken = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)),
            };
            db.Shops.Add(shop);
            await db.SaveChangesAsync();
            return Results.Created($"/api/shops/{shop.Id}", new CreateShopResponse(shop.Id, shop.ApiToken));
        });

        var api = app.MapGroup("/api").AddEndpointFilter(async (ctx, next) =>
        {
            var http = ctx.HttpContext;
            var header = http.Request.Headers.Authorization.ToString();
            if (!header.StartsWith("Bearer ")) return Results.Unauthorized();
            var db = http.RequestServices.GetRequiredService<KridiDb>();
            var token = header["Bearer ".Length..];
            var shop = await db.Shops.FirstOrDefaultAsync(s => s.ApiToken == token);
            if (shop is null) return Results.Unauthorized();
            http.Items["shop"] = shop;
            return await next(ctx);
        });

        static Shop ShopOf(HttpContext http) => (Shop)http.Items["shop"]!;

        // Tout ce qui a changé depuis « since » (création, modification, suppression).
        api.MapGet("/sync", async (DateTime? since, HttpContext http, KridiDb db, TimeProvider clock) =>
        {
            var shop = ShopOf(http);
            var serverTime = clock.GetUtcNow().UtcDateTime;
            // Le paramètre peut arriver converti en heure locale : on revient en UTC.
            var from = since is { } s0 ? (s0.Kind == DateTimeKind.Local ? s0.ToUniversalTime() : s0) : DateTime.MinValue;
            var customers = await db.Customers.Where(c => c.ShopId == shop.Id && c.UpdatedAt > from).ToListAsync();
            var entries = await db.Entries.Where(e => e.ShopId == shop.Id && e.UpdatedAt > from).ToListAsync();
            var balances = await BalancesAsync(db, shop.Id, customers.Select(c => c.Id).ToList());
            return Results.Ok(new SyncResponse(
                serverTime,
                customers.Select(c => ToDto(c, balances.GetValueOrDefault(c.Id))).ToList(),
                entries.Select(ToDto).ToList()));
        });

        api.MapGet("/customers", async (HttpContext http, KridiDb db) =>
        {
            var shop = ShopOf(http);
            var customers = await db.Customers.Where(c => c.ShopId == shop.Id && c.DeletedAt == null).ToListAsync();
            var balances = await BalancesAsync(db, shop.Id, customers.Select(c => c.Id).ToList());
            return customers.Select(c => ToDto(c, balances.GetValueOrDefault(c.Id)))
                .OrderByDescending(c => c.Balance).ThenBy(c => c.Name).ToList();
        });

        api.MapPost("/customers", async (SaveCustomerRequest req, HttpContext http, KridiDb db, TimeProvider clock) =>
        {
            if (string.IsNullOrWhiteSpace(req.Name))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Name is required."] });
            var c = new Customer
            {
                ShopId = ShopOf(http).Id,
                Name = req.Name.Trim(),
                Phone = req.Phone?.Trim() ?? "",
                UpdatedAt = clock.GetUtcNow().UtcDateTime,
            };
            db.Customers.Add(c);
            await db.SaveChangesAsync();
            return Results.Created($"/api/customers/{c.Id}", ToDto(c, 0));
        });

        api.MapPut("/customers/{id:int}", async (int id, SaveCustomerRequest req, HttpContext http, KridiDb db, TimeProvider clock) =>
        {
            var shopId = ShopOf(http).Id;
            var c = await db.Customers.FirstOrDefaultAsync(x => x.Id == id && x.ShopId == shopId);
            if (c is null) return Results.NotFound();
            c.Name = req.Name.Trim();
            c.Phone = req.Phone?.Trim() ?? "";
            c.UpdatedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync();
            return Results.Ok(ToDto(c, (await BalancesAsync(db, c.ShopId, [c.Id])).GetValueOrDefault(c.Id)));
        });

        api.MapDelete("/customers/{id:int}", async (int id, HttpContext http, KridiDb db, TimeProvider clock) =>
        {
            var shopId = ShopOf(http).Id;
            var c = await db.Customers.FirstOrDefaultAsync(x => x.Id == id && x.ShopId == shopId);
            if (c is null) return Results.NotFound();
            c.DeletedAt = c.UpdatedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        api.MapGet("/customers/{id:int}/entries", async (int id, HttpContext http, KridiDb db) =>
        {
            var shop = ShopOf(http);
            var entries = await db.Entries.Where(e => e.CustomerId == id && e.ShopId == shop.Id && e.DeletedAt == null)
                .OrderByDescending(e => e.CreatedAt).ToListAsync();
            return entries.Select(ToDto).ToList();
        });

        api.MapPost("/customers/{id:int}/entries", async (int id, AddEntryRequest req, HttpContext http, KridiDb db, TimeProvider clock) =>
        {
            var shop = ShopOf(http);
            if (!await db.Customers.AnyAsync(c => c.Id == id && c.ShopId == shop.Id && c.DeletedAt == null)) return Results.NotFound();
            if (req.Amount == 0)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["amount"] = ["Amount must not be zero."] });
            var now = clock.GetUtcNow().UtcDateTime;
            var e = new Entry
            {
                ShopId = shop.Id,
                CustomerId = id,
                Amount = Math.Round(req.Amount, 2),
                Note = req.Note?.Trim() ?? "",
                Source = EntrySource.App,
                CreatedAt = now,
                UpdatedAt = now,
            };
            db.Entries.Add(e);
            await db.SaveChangesAsync();
            return Results.Created($"/api/entries/{e.Id}", ToDto(e));
        });

        api.MapDelete("/entries/{id:int}", async (int id, HttpContext http, KridiDb db, TimeProvider clock) =>
        {
            var shopId = ShopOf(http).Id;
            var e = await db.Entries.FirstOrDefaultAsync(x => x.Id == id && x.ShopId == shopId);
            if (e is null) return Results.NotFound();
            e.DeletedAt = e.UpdatedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync();
            return Results.NoContent();
        });
    }

    private static async Task<Dictionary<int, decimal>> BalancesAsync(KridiDb db, int shopId, List<int> customerIds)
    {
        var rows = await db.Entries.Where(e => e.ShopId == shopId && e.DeletedAt == null && customerIds.Contains(e.CustomerId))
            .Select(e => new { e.CustomerId, e.Amount }).ToListAsync();
        return rows.GroupBy(r => r.CustomerId).ToDictionary(g => g.Key, g => g.Sum(r => r.Amount));
    }

    private static CustomerDto ToDto(Customer c, decimal balance) =>
        new(c.Id, c.Name, c.Phone, balance, c.UpdatedAt, c.DeletedAt != null);

    private static EntryDto ToDto(Entry e) =>
        new(e.Id, e.CustomerId, e.Amount, e.Note, e.Source.ToString(), e.CreatedAt, e.UpdatedAt, e.DeletedAt != null);
}
