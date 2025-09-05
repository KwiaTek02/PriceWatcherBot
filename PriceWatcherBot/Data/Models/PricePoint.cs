namespace PriceWatcherBot.Data.Models;


public class PricePoint
{
    public long Id { get; set; }
    public long ProductId { get; set; }
    public decimal? Price { get; set; }
    public DateTimeOffset CheckedAt { get; set; }
}