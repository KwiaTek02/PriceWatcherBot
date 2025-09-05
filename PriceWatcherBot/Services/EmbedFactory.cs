using Discord;


namespace PriceWatcherBot.Services;


public class EmbedFactory
{
    public Embed PriceChanged(string url, string title, decimal? oldPrice, decimal? newPrice)
    {
        var eb = new EmbedBuilder()
            .WithTitle(title)
            .WithUrl(url)
            .WithCurrentTimestamp();


        if (oldPrice.HasValue && newPrice.HasValue)
        {
            var diff = newPrice.Value - oldPrice.Value;
            string arrow = diff < 0 ? "📉" : "📈";
            eb.WithDescription($"{arrow} Cena zmieniona: **{oldPrice.Value:0.00} PLN** → **{newPrice.Value:0.00} PLN** (Δ {diff:+0.00;-0.00} PLN)");
            eb.WithColor(diff < 0 ? Color.Green : Color.Orange);
        }
        else if (newPrice.HasValue)
        {
            eb.WithDescription($"Aktualna cena: **{newPrice.Value:0.00} PLN**").WithColor(Color.Blue);
        }
        else
        {
            eb.WithDescription("Nie udało się odczytać ceny.").WithColor(Color.DarkGrey);
        }


        return eb.Build();
    }
}