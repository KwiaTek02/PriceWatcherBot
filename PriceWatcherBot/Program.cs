using System.Reflection;
using AngleSharp;
using Dapper;
using Discord;
using Discord.WebSocket;
using Discord.Interactions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PriceWatcherBot;
using PriceWatcherBot.Commands;
using PriceWatcherBot.Data;
using PriceWatcherBot.Data.Repositories;
using PriceWatcherBot.Services;
using PriceWatcherBot.Services.PriceProviders;
using Microsoft.Playwright;


var builder = Host.CreateApplicationBuilder(args);


builder.Configuration.AddJsonFile("appsettings.json", optional: false, reloadOnChange: true)
.AddEnvironmentVariables();


builder.Services.AddLogging(cfg => cfg.AddConsole());

builder.Services.AddSingleton(new DiscordSocketClient(new DiscordSocketConfig
{
    GatewayIntents = GatewayIntents.Guilds | GatewayIntents.GuildMessages,
    AlwaysDownloadUsers = false,
}));


builder.Services.AddSingleton(sp =>
    new InteractionService(
        sp.GetRequiredService<DiscordSocketClient>(),
        new InteractionServiceConfig
        {
            DefaultRunMode = RunMode.Async, 
            UseCompiledLambda = true
        }
    )
);

builder.Services.AddLogging(cfg =>
{
    cfg.AddSimpleConsole(o =>
    {
        o.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
        o.SingleLine = true;
    });
});

builder.Services.AddSingleton(CreateBrowsingContext());

builder.Services.AddSingleton<SqliteDb>();
builder.Services.AddSingleton<ProductRepository>();
builder.Services.AddSingleton<PriceHistoryRepository>();

builder.Services.AddSingleton<IPriceProvider, MediaMarktPlaywrightProvider>();
builder.Services.AddSingleton<IPriceProvider, XKomPlaywrightProvider>();
builder.Services.AddSingleton<IPriceProvider, RtvEuroAgdPlaywrightProvider>();
builder.Services.AddSingleton<IPriceProvider, MediaExpertPlaywrightProvider>();
builder.Services.AddSingleton<IPriceProvider, GenericJsonLdProvider>();

builder.Services.AddSingleton<EmbedFactory>();
builder.Services.AddHostedService<BotHostedService>();
builder.Services.AddHostedService<PriceTrackerService>();

DefaultTypeMap.MatchNamesWithUnderscores = true;

SqlMapper.AddTypeHandler(new DapperDateTimeOffsetHandler());

var host = builder.Build();

var db = host.Services.GetRequiredService<SqliteDb>();
db.Init();


await host.RunAsync();



static IBrowsingContext CreateBrowsingContext()
{
    var cfg = AngleSharp.Configuration.Default
        .WithDefaultLoader()
        .WithCss();   
    return BrowsingContext.New(cfg);
}