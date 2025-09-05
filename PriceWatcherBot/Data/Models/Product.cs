namespace PriceWatcherBot.Data.Models;


public class Product
{
    public long Id { get; set; }
    public ulong GuildId { get; set; }
    public ulong ChannelId { get; set; }
    public string Url { get; set; } = string.Empty;
    public string? Title { get; set; }
    public decimal? LastPrice { get; set; }
    public DateTimeOffset? LastChecked { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}