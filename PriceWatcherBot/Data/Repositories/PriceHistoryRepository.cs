using Dapper;
using Microsoft.Data.Sqlite;


namespace PriceWatcherBot.Data.Repositories;


public class PriceHistoryRepository
{
    private readonly SqliteDb _db;
    public PriceHistoryRepository(SqliteDb db) { _db = db; }


    public async Task InsertAsync(long productId, decimal? price, DateTimeOffset at)
    {
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection(_db.ConnectionString);
        await conn.ExecuteAsync("INSERT INTO price_history (product_id, price, checked_at) VALUES (@pid, @price, @at)", new { pid = productId, price, at });
    }
}