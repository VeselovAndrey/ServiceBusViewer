namespace ServiceBusViewer.UnitTests.Infrastructure.ClientSession;

using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using ServiceBusViewer.Business.Viewer.Contracts;
using ServiceBusViewer.Business.Viewer.Dependencies;
using ServiceBusViewer.Infrastructure.ClientSession;
using ServiceBusViewer.Infrastructure.ClientSession.Dependencies;
using Xunit;

/// <summary>Tests session issuance, admission limits, and idle cleanup.</summary>
public sealed class ClientSessionStateRegistryTests
{
	[Fact]
	/// <summary>Verifies that an issued token reuses its state and configured connection settings.</summary>
	public void ClientSessionStateRegistry_Acquire_IssuedToken_ReturnsSameStateWithConfiguredSettings()
	{
		// Arrange
		IClientSessionSettings settings = Substitute.For<IClientSessionSettings>();
		settings.ConnectionString.Returns("Endpoint=sb://test/");
		settings.EmulatorManagementConnectionString.Returns("Endpoint=sb://management/");
		settings.QueueOrTopicName.Returns("orders");
		settings.SubscriptionName.Returns("processing");

		var registry = new ClientSessionStateRegistry(settings);
		ClientSessionStateRegistry.Session firstSession = registry.Acquire(null, out _, out _)!;

		// Act
		ClientSessionStateRegistry.Session? secondSession = registry.Acquire(firstSession.Token, out bool issued, out _);

		// Assert
		Assert.False(issued);
		Assert.Same(firstSession, secondSession);
		Assert.Equal(new ConnectionSettings("Endpoint=sb://test/", "Endpoint=sb://management/", "orders", "processing"), firstSession.State.ConnectionSettings);
	}

	[Fact]
	/// <summary>Verifies that the same unissued token cannot recover a previously created session.</summary>
	public void ClientSessionStateRegistry_Acquire_UnissuedToken_ReturnsIsolatedStateWithNewToken()
	{
		// Arrange
		const string unissuedToken = "11111111111111111111111111111111";

		IClientSessionSettings settings = Substitute.For<IClientSessionSettings>();
		settings.ConnectionString.Returns("Endpoint=sb://test/");

		var registry = new ClientSessionStateRegistry(settings);
		ClientSessionStateRegistry.Session firstSession = registry.Acquire(unissuedToken, out _, out _)!;

		// Act
		ClientSessionStateRegistry.Session secondSession = registry.Acquire(unissuedToken, out bool issued, out _)!;

		// Assert
		Assert.True(issued);
		Assert.NotEqual(unissuedToken, secondSession.Token);
		Assert.NotSame(firstSession.State, secondSession.State);
	}

	[Theory]
	[InlineData(1, 16)]
	[InlineData(8, 128)]
	/// <summary>Verifies that issued tokens still work when new-session admission is limited.</summary>
	public async Task ClientSessionStateRegistry_Acquire_AdmissionOrCapacityLimit_RejectsOnlyNewSessions(int windows, int expected)
	{
		// Arrange
		var clock = new TestClock();
		var registry = new ClientSessionStateRegistry(Substitute.For<IClientSessionSettings>(), clock);
		List<ClientSessionStateRegistry.Session> sessions = [];
		for (int window = 0; window < windows; window++) {
			if (window > 0)
				clock.Advance(TimeSpan.FromMinutes(1));

			for (int attempt = 0; attempt < 16; attempt++) {
				ClientSessionStateRegistry.Session session = registry.Acquire(null, out _, out _)!;
				sessions.Add(session);
				await registry.ReleaseAsync(session);
			}
		}

		if (windows > 1)
			clock.Advance(TimeSpan.FromMinutes(1));

		// Act
		ClientSessionStateRegistry.Session? rejected = registry.Acquire(null, out _, out TimeSpan retryAfter);
		ClientSessionStateRegistry.Session? existing = registry.Acquire(sessions[0].Token, out _, out _);

		// Assert
		Assert.Equal(expected, sessions.Count);
		Assert.Null(rejected);
		Assert.True(retryAfter > TimeSpan.Zero);
		Assert.Same(sessions[0], existing);
	}

	[Fact]
	/// <summary>Verifies that an expired token cannot recover its state and cleanup disposes its connection.</summary>
	public async Task ClientSessionStateRegistry_DisposeExpiredSessionsAsync_IdleSession_DisposesConnection()
	{
		// Arrange
		var clock = new TestClock();
		var registry = new ClientSessionStateRegistry(Substitute.For<IClientSessionSettings>(), clock);
		IServiceBusConnection connection = Substitute.For<IServiceBusConnection>();
		ClientSessionStateRegistry.Session initial = registry.Acquire(null, out _, out _)!;
		initial.State.Connection = connection;
		await registry.ReleaseAsync(initial);
		clock.Advance(TimeSpan.FromHours(1));
		ClientSessionStateRegistry.Session? replacement = registry.Acquire(initial.Token, out _, out _);

		// Act
		await registry.DisposeExpiredSessionsAsync(NullLogger.Instance);

		// Assert
		Assert.NotNull(replacement);
		Assert.NotEqual(initial.Token, replacement.Token);
		Assert.False(replacement.State.IsConnected);
		await connection.Received(1).DisposeAsync();
	}

	private sealed class TestClock : TimeProvider
	{
		private DateTimeOffset _utcNow = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

		/// <inheritdoc/>
		public override DateTimeOffset GetUtcNow() => _utcNow;

		/// <summary>Advances the test clock by the specified duration.</summary>
		public void Advance(TimeSpan duration) => _utcNow += duration;
	}
}
