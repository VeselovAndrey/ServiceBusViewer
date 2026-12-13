namespace ServiceBusViewer.Infrastructure.ClientSession;

using ServiceBusViewer.Business.Viewer.Contracts;
using ServiceBusViewer.Infrastructure.ClientSession.Dependencies;

/// <summary>Issues and tracks browser sessions and coordinates their request lifetimes.</summary>
internal sealed class ClientSessionStateRegistry(IClientSessionSettings settings, TimeProvider? timeProvider = null)
{
	private const int _maximumSessions = 128;
	private const int _admissionsPerWindow = 16;
	private static readonly TimeSpan _idleTimeout = TimeSpan.FromHours(1);
	private static readonly TimeSpan _admissionWindow = TimeSpan.FromMinutes(1);

	private readonly Lock _lock = new();
	private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
	private readonly IClientSessionSettings _settings = settings;
	private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
	private DateTimeOffset _windowStart;
	private int _admissions;
	private int _disposingSessions;

	/// <summary>Acquires an issued session or admits a fresh session with a server-issued token.</summary>
	/// <param name="token">The browser's token, if supplied.</param>
	/// <param name="issued">Whether the registry issued a new token.</param>
	/// <param name="retryAfter">When new-session admission can be retried after a rejection.</param>
	/// <returns>The acquired session, or <see langword="null"/> if admission was denied.</returns>
	public Session? Acquire(string? token, out bool issued, out TimeSpan retryAfter)
	{
		lock (_lock) {
			DateTimeOffset now = _timeProvider.GetUtcNow();
			issued = false;
			retryAfter = TimeSpan.Zero;

			if (token is not null && _sessions.TryGetValue(token, out Session? existing) && !HasExpired(existing, now)) {
				existing.ActiveRequests++;
				return existing;
			}

			if (_sessions.Count + _disposingSessions >= _maximumSessions) {
				retryAfter = _admissionWindow;
				return null;
			}

			if (now - _windowStart >= _admissionWindow) {
				_windowStart = now;
				_admissions = 0;
			}

			if (_admissions >= _admissionsPerWindow) {
				retryAfter = _admissionWindow - (now - _windowStart);
				return null;
			}

			var state = new ClientSessionState(new ConnectionSettings(
				_settings.ConnectionString,
				_settings.EmulatorManagementConnectionString,
				_settings.QueueOrTopicName,
				_settings.SubscriptionName));
			Session session = AddSession(state, now);
			session.ActiveRequests = 1;
			_admissions++;
			issued = true;
			return session;
		}
	}

	/// <summary>Checks whether an acquired session can still establish a connection.</summary>
	public bool IsCurrent(Session session)
	{
		lock (_lock)
			return !session.Retired;
	}

	/// <summary>Replaces the token and state while the caller holds the previous state's gate.</summary>
	public string Replace(Session previous, ClientSessionState replacement)
	{
		lock (_lock) {
			Session session = AddSession(replacement, _timeProvider.GetUtcNow());
			_sessions.Remove(previous.Token);
			previous.Retired = true;
			return session.Token;
		}
	}

	/// <summary>Releases a request and disposes retired state once its final request finishes.</summary>
	public async ValueTask ReleaseAsync(Session session)
	{
		lock (_lock) {
			session.ActiveRequests--;
			session.LastAccessUtc = _timeProvider.GetUtcNow();
			if (!session.Retired || session.ActiveRequests > 0)
				return;
		}

		await session.State.DisposeAsync();
	}

	/// <summary>Removes idle sessions from lookup before disposing their state.</summary>
	public async Task DisposeExpiredSessionsAsync(ILogger logger)
	{
		List<ClientSessionState> expired = [];

		lock (_lock) {
			DateTimeOffset now = _timeProvider.GetUtcNow();
			foreach ((string token, Session session) in _sessions) {
				if (!HasExpired(session, now))
					continue;

				_sessions.Remove(token);
				expired.Add(session.State);
			}

			_disposingSessions += expired.Count;
		}

		foreach (ClientSessionState state in expired) {
			try {
				await state.DisposeAsync();
			}
			catch (Exception ex) {
				logger.LogWarning(ex, "Failed to dispose expired client session state.");
			}
			finally {
				lock (_lock)
					_disposingSessions--;
			}
		}
	}

	private Session AddSession(ClientSessionState state, DateTimeOffset now)
	{
		string token;
		do {
			token = Guid.NewGuid().ToString("N");
		} while (_sessions.ContainsKey(token));

		var session = new Session(token, state, now);
		_sessions.Add(token, session);
		return session;
	}

	private static bool HasExpired(Session session, DateTimeOffset now)
		=> session.ActiveRequests == 0 && now - session.LastAccessUtc >= _idleTimeout;

	/// <summary>Tracks an issued token, its viewer state, and the requests using it.</summary>
	internal sealed class Session(string token, ClientSessionState state, DateTimeOffset lastAccessUtc)
	{
		/// <summary>Gets the token issued for this session.</summary>
		public string Token { get; } = token;

		/// <summary>Gets the viewer state associated with the token.</summary>
		public ClientSessionState State { get; } = state;

		/// <summary>Gets or sets the UTC time used to calculate idle expiration.</summary>
		public DateTimeOffset LastAccessUtc { get; set; } = lastAccessUtc;

		/// <summary>Gets or sets the number of requests that still hold the session state.</summary>
		public int ActiveRequests { get; set; }

		/// <summary>Gets or sets whether token rotation has removed the session from lookup.</summary>
		public bool Retired { get; set; }
	}
}
