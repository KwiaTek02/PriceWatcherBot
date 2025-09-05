using AngleSharp;
using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Microsoft.Extensions.Logging;
using PriceWatcherBot.Data.Models;
using PriceWatcherBot.Data.Repositories;
using PriceWatcherBot.Services;
using PriceWatcherBot.Services.PriceProviders;
using System.Diagnostics;
using Microsoft.Extensions.Configuration;

namespace PriceWatcherBot.Commands;


public class TrackModule : InteractionModuleBase<SocketInteractionContext>
{
    private readonly ProductRepository _products;
    private readonly PriceHistoryRepository _history;
    private readonly IEnumerable<IPriceProvider> _providers;
    private readonly IBrowsingContext _context;
    private readonly EmbedFactory _embeds;
    private readonly Microsoft.Extensions.Configuration.IConfiguration _cfg;
    private readonly ILogger<TrackModule> _logger;

    public TrackModule(
        ProductRepository products,
        PriceHistoryRepository history,
        IEnumerable<IPriceProvider> providers,
        IBrowsingContext context,
        EmbedFactory embeds,
        Microsoft.Extensions.Configuration.IConfiguration cfg,
        ILogger<TrackModule> logger)
    {
        _products = products;
        _history = history;
        _providers = providers;
        _context = context;
        _embeds = embeds;
        _cfg = cfg;
        _logger = logger;
    }


    private async Task SafeEditAsync(Action<MessageProperties> edit, string fallbackText)
    {
        try { await Context.Interaction.ModifyOriginalResponseAsync(edit); }
        catch (Discord.Net.HttpException ex) when ((int?)ex.DiscordCode == 10015)
        {
            await Context.Channel.SendMessageAsync(fallbackText);
            _logger.LogWarning("Fallback channel message used (Unknown Webhook).");
        }
    }
    [SlashCommand("checknow", "Ręcznie sprawdź cenę i zaktualizuj ofertę")]
    public async Task CheckNow(long id)
    {
        var sw = Stopwatch.StartNew();
        _logger.LogInformation("CHECKNOW start: guild {G} user {U} id {Id}", Context.Guild?.Id, Context.User?.Id, id);

        var prod = await _products.GetByIdAsync(id, Context.Guild!.Id);
        if (prod is null)
        {
            await SafeEditAsync(m => m.Content = "Nie znaleziono oferty o tym ID.", "Nie znaleziono oferty o tym ID.");
            return;
        }

        var ua = _cfg.GetValue<string>("Tracker:UserAgent") ?? "DiscordPriceBot/1.0";
        string? title = null; decimal? price = null;

        foreach (var prov in _providers.OrderBy(p => p.Priority))
        {
            if (!prov.CanHandle(prod.Url)) continue;
            var r = await prov.TryGetAsync(prod.Url, _context, ua, CancellationToken.None);
            if (r.success) { title = r.title; price = r.price; break; }
        }

        var now = DateTimeOffset.UtcNow;
        await _history.InsertAsync(prod.Id, price, now);

        var oldPrice = prod.LastPrice;
        bool changed = price.HasValue && oldPrice.HasValue && price.Value != oldPrice.Value;

        await _products.UpdateAfterCheckAsync(prod.Id, title, price, now);
        _logger.LogInformation("CHECKNOW: zapis do DB id={Id} price={Price}", prod.Id, price);

        
        prod.LastPrice = price;
        prod.LastChecked = now;
        if (!string.IsNullOrWhiteSpace(title))
            prod.Title = title;

        var embed = _embeds.PriceChanged(prod.Url, prod.Title ?? prod.Url, oldPrice, price);

        
        if (changed)
        {
            var sg = Context.Guild as SocketGuild;
            var ch = sg?.GetTextChannel(prod.ChannelId);
            if (ch is not null)
                await ch.SendMessageAsync(embed: embed);
        }

        await SafeEditAsync(m => { m.Content = ""; m.Embed = embed; },
            $"Sprawdzono. {(price.HasValue ? $"Aktualna cena: {price.Value:0.00} PLN" : "Nie udało się odczytać ceny.")}");

        _logger.LogInformation("CHECKNOW done in {Ms} ms (changed={Changed})", sw.ElapsedMilliseconds, changed);
    }


    [SlashCommand("track", "Dodaj link do śledzenia ceny")]
    public async Task Track([Summary(description: "URL produktu")] string url)
    {
        var sw = Stopwatch.StartNew();
        _logger.LogInformation("TRACK start: guild {Guild} user {User} url {Url}",
            Context.Guild?.Id, Context.User?.Id, url);

        var existing = await _products.GetByUrlAsync(url, Context.Guild.Id);
        if (existing is not null)
        {
            await SafeEditAsync(m => m.Content = $"Ten link już jest śledzony jako ID **{existing.Id}**.",
                $"Ten link już jest śledzony jako ID {existing.Id}.");
            _logger.LogInformation("TRACK istniejący: #{Id} ({Ms}ms)", existing.Id, sw.ElapsedMilliseconds);
            return;
        }

        var product = new Product
        {
            GuildId = Context.Guild.Id,
            ChannelId = Context.Channel.Id,
            Url = url,
            CreatedAt = DateTimeOffset.UtcNow
        };
        var id = await _products.InsertAsync(product);

        await SafeEditAsync(m => m.Content = $"Dodano śledzenie (ID **{id}**). Cena zostanie sprawdzona w następnym cyklu.",
            $"Dodano śledzenie (ID {id}). Cena zostanie sprawdzona w następnym cyklu.");
        _logger.LogInformation("TRACK OK: nowy #{Id} ({Ms}ms)", id, sw.ElapsedMilliseconds);
    }





    [SlashCommand("list", "Lista śledzonych ofert na tym serwerze")]
    public async Task List()
    {
        var items = await _products.ListByGuildAsync(Context.Guild!.Id);
        if (items.Count == 0)
        {
            await Context.Interaction.ModifyOriginalResponseAsync(m => m.Content = "Brak ofert.");
            return;
        }

        var eb = new EmbedBuilder().WithTitle("Śledzone oferty");

        var sg = Context.Guild as SocketGuild; 
        foreach (var p in items)
        {
            var ch = sg?.GetTextChannel(p.ChannelId);
            var channelLabel = ch?.Mention ?? $"<#{p.ChannelId}>"; 
            var last = p.LastPrice.HasValue ? $"{p.LastPrice.Value:0.00} PLN" : "—";
            var when = p.LastChecked.HasValue ? $" ({p.LastChecked.Value.LocalDateTime:g})" : "";
            eb.AddField($"#{p.Id}", $"{p.Url}\nKanał: {channelLabel}\nOstatnia cena: {last}{when}");
        }

        await Context.Interaction.ModifyOriginalResponseAsync(m =>
        {
            m.Content = "";
            m.Embed = eb.Build();
        });
    }




    [SlashCommand("untrack", "Usuń śledzenie po ID")]
    public async Task Untrack(long id)
    {
        var ok = await _products.DeleteAsync(id, Context.Guild.Id);
        await SafeEditAsync(m => m.Content = ok ? $"Usunięto #{id}." : "Nie znaleziono.",
            ok ? $"Usunięto #{id}." : "Nie znaleziono.");
        _logger.LogInformation("UNTRACK #{Id}: {Res}", id, ok ? "OK" : "NOT FOUND");
    }

    [SlashCommand("setchannel", "Ustaw kanał do powiadomień dla oferty")]
    public async Task SetChannel(long id, ITextChannel channel)
    {
        var ok = await _products.UpdateChannelAsync(id, Context.Guild.Id, channel.Id);
        await SafeEditAsync(m => m.Content = ok ? $"Zmieniono kanał dla #{id} na {channel.Mention}." : "Nie znaleziono.",
            ok ? $"Zmieniono kanał dla #{id} na <#{channel.Id}>." : "Nie znaleziono.");
        _logger.LogInformation("SETCHANNEL #{Id} -> {Ch}: {Res}", id, channel.Id, ok ? "OK" : "NOT FOUND");
    }



}