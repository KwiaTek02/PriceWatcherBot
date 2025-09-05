using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using System.IO;


namespace PriceWatcherBot.Data;


public class SqliteDb
{
    private readonly string _path;
    public string ConnectionString => $"Data Source={_path}";


    public SqliteDb(IConfiguration cfg)
    {
        _path = cfg["Database:Path"] ?? "data/tracker.db";
    }


    public void Init()
    {
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
        using var conn = new SqliteConnection(ConnectionString);
        conn.Open();
        conn.Execute(@"CREATE TABLE IF NOT EXISTS products (
id INTEGER PRIMARY KEY AUTOINCREMENT,
guild_id INTEGER NOT NULL,
channel_id INTEGER NOT NULL,
url TEXT NOT NULL,
title TEXT,
last_price REAL,
last_checked TEXT,
created_at TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS idx_products_guild ON products(guild_id);
CREATE UNIQUE INDEX IF NOT EXISTS idx_products_guild_url ON products(guild_id,url);


CREATE TABLE IF NOT EXISTS price_history (
id INTEGER PRIMARY KEY AUTOINCREMENT,
product_id INTEGER NOT NULL,
price REAL,
checked_at TEXT NOT NULL,
FOREIGN KEY(product_id) REFERENCES products(id) ON DELETE CASCADE
);
CREATE INDEX IF NOT EXISTS idx_history_product ON price_history(product_id);
");
    }
}