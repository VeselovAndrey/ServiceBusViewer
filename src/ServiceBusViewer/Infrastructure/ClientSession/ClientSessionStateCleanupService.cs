namespace ServiceBusViewer.Infrastructure.ClientSession;

/// <summary>Periodically evicts and disposes expired client session state buckets.</summary>
internal sealed class ClientSessionStateCleanupService(
	ClientSessionStateRegistry registry,
	ILogger<ClientSessionStateCleanupService> logger) : BackgroundService
{
	private readonly ClientSessionStateRegistry _registry = registry;
	private readonly ILogger<ClientSessionStateCleanupService> _logger = logger;

	/// <summary>Runs periodic session cleanup until the host stops the service.</summary>
	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		using PeriodicTimer timer = new(TimeSpan.FromMinutes(1));

		while (await timer.WaitForNextTickAsync(stoppingToken))
			await _registry.DisposeExpiredSessionsAsync(_logger);
	}
}
