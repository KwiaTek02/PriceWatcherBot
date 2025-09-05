using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Reflection;
using Microsoft.Extensions.Configuration;

namespace PriceWatcherBot;

public class BotHostedService : IHostedService
{
    private readonly DiscordSocketClient _client;
    private readonly InteractionService _interactions;
    private readonly IConfiguration _config;
    private readonly ILogger<BotHostedService> _logger;
    private readonly IServiceProvider _services; 

    public BotHostedService(
        DiscordSocketClient client,
        InteractionService interactions,
        IConfiguration config,
        ILogger<BotHostedService> logger,
        IServiceProvider services) 
    {
        _client = client;
        _interactions = interactions;
        _config = config;
        _logger = logger;
        _services = services; 
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _client.Log += m => { _logger.LogInformation("{0}", m.ToString()); return Task.CompletedTask; };
        _interactions.Log += m => { _logger.LogInformation("{0}", m.ToString()); return Task.CompletedTask; };

        _client.Ready += OnReady;
        _client.InteractionCreated += async (socketInteraction) =>
        {
            try
            {
                var age = DateTimeOffset.UtcNow - socketInteraction.CreatedAt;
                _logger.LogInformation("Interaction age before ACK: {AgeMs} ms (type {Type})",
                    age.TotalMilliseconds, socketInteraction.Type);

                if (socketInteraction is SocketSlashCommand slash && !slash.HasResponded)
                {
                    try
                    {
                        await slash.DeferAsync(ephemeral: true); 
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Global defer failed (prawdopodobnie >3s)");
                    }
                }

                var ctx = new SocketInteractionContext(_client, socketInteraction);
                await _interactions.ExecuteCommandAsync(ctx, _services);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Błąd w InteractionCreated");
                if (socketInteraction is SocketInteraction si && !si.HasResponded)
                {
                    try { await si.RespondAsync("Wystąpił błąd podczas obsługi komendy.", ephemeral: true); }
                    catch { }
                }
            }
        };


        _interactions.SlashCommandExecuted += (cmd, ctx, result) =>
        {
            if (!result.IsSuccess)
                _logger.LogError("Slash `{Command}` – ERROR: {Error} | {Reason}",
                    cmd.Name, result.Error, result.ErrorReason);
            else
                _logger.LogInformation("Slash `{Command}` – OK (guild {Guild}, user {User})",
                    cmd.Name, ctx.Guild?.Id, ctx.User?.Id);

            return Task.CompletedTask; 
        };

        await _interactions.AddModulesAsync(Assembly.GetExecutingAssembly(), _services); 

        var token = _config["Discord:Token"];
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("Brak Discord:Token w konfiguracji");

        await _client.LoginAsync(TokenType.Bot, token);
        await _client.StartAsync();
    }

    private async Task OnReady()
    {
        ulong guildId = _config.GetValue<ulong>("Discord:GuildId");
        if (guildId != 0)
            await _interactions.RegisterCommandsToGuildAsync(guildId, true);
        else
            await _interactions.RegisterCommandsGloballyAsync(true);

        _logger.LogInformation("Slash commands zarejestrowane.");
    }

    public async Task StopAsync(CancellationToken cancellationToken)
        => await _client.StopAsync();
}
