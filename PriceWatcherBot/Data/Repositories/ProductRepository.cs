using Dapper;
using Microsoft.Data.Sqlite;
using PriceWatcherBot.Data;
using PriceWatcherBot.Data.Models;


public class ProductRepository
{
    private readonly SqliteDb _db;
    public ProductRepository(SqliteDb db) { _db = db; }


    public async Task<Product?> GetByIdAsync(long id, ulong guildId)
    {
        using var conn = new SqliteConnection(_db.ConnectionString);
        return await conn.QuerySingleOrDefaultAsync<Product>(
            "SELECT * FROM products WHERE id=@id AND guild_id=@g",
            new { id, g = (long)guildId });
    }

    public async Task<Product?> GetByUrlAsync(string url, ulong guildId)
    {
        using var conn = new SqliteConnection(_db.ConnectionString);
        var p = await conn.QuerySingleOrDefaultAsync<Product>("SELECT * FROM products WHERE guild_id=@g AND url=@u", new { g = (long)guildId, u = url });
        return p;
    }


    public async Task<long> InsertAsync(Product p)
    {
        using var conn = new SqliteConnection(_db.ConnectionString);
        var id = await conn.ExecuteScalarAsync<long>(@"INSERT INTO products (guild_id, channel_id, url, title, last_price, last_checked, created_at)
VALUES (@GuildId, @ChannelId, @Url, @Title, @LastPrice, @LastChecked, @CreatedAt);
SELECT last_insert_rowid();", p);
        return id;
    }


    public async Task<bool> DeleteAsync(long id, ulong guildId)
    {
        using var conn = new SqliteConnection(_db.ConnectionString);
        var rows = await conn.ExecuteAsync("DELETE FROM products WHERE id=@id AND guild_id=@g", new { id, g = (long)guildId });
        return rows > 0;
    }


    public async Task<bool> UpdateChannelAsync(long id, ulong guildId, ulong channelId)
    {
        using var conn = new SqliteConnection(_db.ConnectionString);
        var rows = await conn.ExecuteAsync("UPDATE products SET channel_id=@c WHERE id=@id AND guild_id=@g", new { c = (long)channelId, id, g = (long)guildId });
        return rows > 0;
    }


    public async Task<List<Product>> ListByGuildAsync(ulong guildId)
    {
        using var conn = new SqliteConnection(_db.ConnectionString);
        var list = await conn.QueryAsync<Product>("SELECT * FROM products WHERE guild_id=@g ORDER BY id DESC", new { g = (long)guildId });
        return list.ToList();
    }


    public async Task<List<Product>> ListAllAsync()
    {
        using var conn = new SqliteConnection(_db.ConnectionString);
        var list = await conn.QueryAsync<Product>("SELECT * FROM products ORDER BY id DESC");
        return list.ToList();
    }


    public async Task UpdateAfterCheckAsync(long id, string? title, decimal? price, DateTimeOffset now)
    {
        using var conn = new SqliteConnection(_db.ConnectionString);
        await conn.ExecuteAsync("UPDATE products SET title=COALESCE(@title,title), last_price=@price, last_checked=@now WHERE id=@id", new { id, title, price, now });
    }
}