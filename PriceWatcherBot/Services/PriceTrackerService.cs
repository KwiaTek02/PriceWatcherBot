using AngleSharp;
using Discord;
using Discord.WebSocket;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PriceWatcherBot.Data.Repositories;
using PriceWatcherBot.Services.PriceProviders;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PriceWatcherBot.Services
{
    public class PriceTrackerService : BackgroundService
    {
        private readonly ProductRepository _products;
        private readonly PriceHistoryRepository _history;
        private readonly IEnumerable<IPriceProvider> _providers;
        private readonly IBrowsingContext _context;
        private readonly DiscordSocketClient _client;
        private readonly EmbedFactory _embeds;
        private readonly ILogger<PriceTrackerService> _logger;
        private readonly TimeSpan _interval;
        private readonly string _ua;

        public PriceTrackerService(
            ProductRepository products,
            PriceHistoryRepository history,
            IEnumerable<IPriceProvider> providers,
            IBrowsingContext context,
            DiscordSocketClient client,
            EmbedFactory embeds,
            Microsoft.Extensions.Configuration.IConfiguration cfg,
            ILogger<PriceTrackerService> logger)
        {
            _products = products;
            _history = history;
            _providers = providers.OrderBy(p => p.Priority).ToArray();
            _context = context;
            _client = client;
            _embeds = embeds;
            _logger = logger;
            _interval = TimeSpan.FromMinutes(cfg.GetValue<int>("Tracker:CheckIntervalMinutes", 60));
            _ua = cfg.GetValue<string>("Tracker:UserAgent") ?? "DiscordPriceBot/1.0";
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken); } catch { }

            _logger.LogInformation("Harmonogram włączony: co {Min} min.", _interval.TotalMinutes);

            var timer = new PeriodicTimer(_interval);
            while (!stoppingToken.IsCancellationRequested)
            {
                var started = DateTimeOffset.Now;
                _logger.LogInformation("===== [{Now}] Start sprawdzania ofert =====",
                    started.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss"));

                try
                {
                    var (checkedCnt, changedCnt, failedCnt) = await CheckAll(stoppingToken);

                    if (changedCnt == 0)
                        _logger.LogInformation("Brak zmian w ofertach (sprawdzono {Checked}).", checkedCnt);

                    _logger.LogInformation(
                        "===== [{Now}] Koniec cyklu. Sprawdzono: {Checked}, zmiany: {Changed}, błędy: {Failed}. Następny cykl za ok. {Min} min. =====",
                        DateTimeOffset.Now.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss"),
                        checkedCnt, changedCnt, failedCnt, _interval.TotalMinutes);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Błąd podczas cyklu sprawdzania cen");
                }

                try
                {
                    await timer.WaitForNextTickAsync(stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private async Task<(int checkedCount, int changedCount, int failedCount)> CheckAll(CancellationToken ct)
        {
            var items = await _products.ListAllAsync();
            _logger.LogInformation("Sprawdzam {Count} ofert...", items.Count);

            int checkedCount = 0, changedCount = 0, failedCount = 0;

            foreach (var p in items)
            {
                if (ct.IsCancellationRequested) break;

                try
                {
                    var (title, price) = await FetchPriceAsync(p.Url, ct);
                    if (title is null && price is null)
                    {
                        continue;
                    }

                    checkedCount++;

                    var now = DateTimeOffset.UtcNow;
                    await _history.InsertAsync(p.Id, price, now);

                    var oldPrice = p.LastPrice;
                    bool changed = price.HasValue && oldPrice.HasValue && price.Value != oldPrice.Value;

                    await _products.UpdateAfterCheckAsync(p.Id, title, price, now);

                    if (changed)
                    {
                        changedCount++;
                        var t = title ?? p.Title ?? p.Url;
                        _logger.LogInformation("[ZMIANA] #{Id} {Title}: {Old} -> {New}",
                            p.Id, t,
                            oldPrice.HasValue ? $"{oldPrice.Value:0.00} PLN" : "—",
                            price.HasValue ? $"{price.Value:0.00} PLN" : "—");

                        var channel = _client.GetChannel(p.ChannelId) as IMessageChannel;
                        if (channel != null)
                        {
                            var embed = _embeds.PriceChanged(p.Url, t, oldPrice, price);
                            await channel.SendMessageAsync(embed: embed);
                        }
                    }
                    else
                    {
                        _logger.LogInformation("[BEZ ZMIAN] #{Id} {Title}: {Price}",
                            p.Id, title ?? p.Title ?? p.Url,
                            price.HasValue ? $"{price.Value:0.00} PLN" : "—");
                    }
                }
                catch (Exception ex)
                {
                    failedCount++;
                    _logger.LogWarning(ex, "Błąd przy {Url}", p.Url);
                }
            }

            return (checkedCount, changedCount, failedCount);
        }

        private async Task<(string? title, decimal? price)> FetchPriceAsync(string url, CancellationToken ct)
        {
            foreach (var prov in _providers)
            {
                if (!prov.CanHandle(url)) continue;
                var r = await prov.TryGetAsync(url, _context, _ua, ct);
                if (r.success) return (r.title, r.price);
            }
            return (null, null);
        }
    }
}
