namespace ServiceBusViewer.Infrastructure.ClientSession;

using System.Globalization;
using ServiceBusViewer.Business.Viewer.Contracts;
using ServiceBusViewer.Business.Viewer.Dependencies;

/// <summary>Associates session-aware API requests with server-issued browser sessions.</summary>
internal sealed class ClientSessionStateMiddleware(RequestDelegate next)
{
	private const string _sessionCookieName = "sbv-session";
	private static readonly object _sessionItemKey = new();
	private readonly RequestDelegate _next = next;

	/// <summary>Acquires browser session state for a matched endpoint that requires it.</summary>
	public async Task InvokeAsync(HttpContext context, ClientSessionStateRegistry registry)
	{
		if (context.GetEndpoint()?.Metadata.GetMetadata<ClientSessionRequired>() is null) {
			await _next(context);
			return;
		}

		ClientSessionStateRegistry.Session? session = registry.Acquire(
			context.Request.Cookies[_sessionCookieName], out bool issued, out TimeSpan retryAfter);

		if (session is null) {
			context.Response.Headers.RetryAfter = Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
			await Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Browser session limit reached")
				.ExecuteAsync(context);

			return;
		}

		var requestSession = new RequestSession(session, registry) { Cookie = issued ? session.Token : null };
		context.Items[_sessionItemKey] = requestSession;

		context.Response.OnStarting(() => {
			if (requestSession.Cookie is { } token) {
				context.Response.Cookies.Append(_sessionCookieName, token, new CookieOptions {
					HttpOnly = true,
					IsEssential = true,
					Path = "/",
					SameSite = SameSiteMode.Lax,
					Secure = context.Request.IsHttps
				});
			}

			return Task.CompletedTask;
		});

		try {
			await _next(context);
		}
		finally {
			await registry.ReleaseAsync(session);
		}
	}

	/// <summary>Returns the state acquired for the current API request.</summary>
	public static IViewerSessionState GetClientSessionState(HttpContext context)
		=> GetRequestSession(context).Session.State;

	/// <summary>Connects in fresh state and publishes it under a new token only after success.</summary>
	/// <param name="context">The request carrying the current browser session.</param>
	/// <param name="service">The service that establishes the Service Bus connection.</param>
	/// <param name="settings">The connection settings submitted by the browser.</param>
	/// <param name="peekMessageCount">The number of messages to request in the initial peek.</param>
	/// <param name="cancellationToken">The token that cancels the connection request.</param>
	/// <returns>The viewer state for the newly connected session.</returns>
	public static async Task<ViewerState> ConnectClientSessionAsync(
		HttpContext context,
		IViewerConnectionService service,
		ConnectionSettings settings,
		int peekMessageCount,
		CancellationToken cancellationToken)
	{
		RequestSession request = GetRequestSession(context);
		ClientSessionState previous = request.Session.State;
		await previous.Gate.WaitAsync(cancellationToken);

		try {
			if (!request.Registry.IsCurrent(request.Session) || previous.IsConnected)
				throw new ViewerAlreadyConnectedException();

			// Requests already admitted under the previous token continue to see only the previous state.
			var replacement = new ClientSessionState(previous.ApplicationConfiguredConnectionSettings);
			try {
				using var connectCancellation = CancellationTokenSource.CreateLinkedTokenSource(
					cancellationToken, previous.ConnectionCancellationToken);
				ViewerState result = await service.ConnectAsync(replacement, settings, peekMessageCount, connectCancellation.Token);
				connectCancellation.Token.ThrowIfCancellationRequested();
				request.Cookie = request.Registry.Replace(request.Session, replacement);

				return result;
			}
			catch {
				await replacement.DisposeAsync();
				throw;
			}
		}
		finally {
			previous.Gate.Release();
		}
	}

	private static RequestSession GetRequestSession(HttpContext context)
		=> context.Items.TryGetValue(_sessionItemKey, out object? value) && value is RequestSession session
			? session
			: throw new InvalidOperationException("Browser session state was not initialized for this request.");

	/// <summary>Tracks the acquired session and its pending response cookie.</summary>
	private sealed class RequestSession(ClientSessionStateRegistry.Session session, ClientSessionStateRegistry registry)
	{
		/// <summary>Gets the session acquired for the incoming request.</summary>
		public ClientSessionStateRegistry.Session Session { get; } = session;

		/// <summary>Gets the registry that owns the acquired session.</summary>
		public ClientSessionStateRegistry Registry { get; } = registry;

		/// <summary>Gets or sets the token to send when a session is issued or rotated.</summary>
		public string? Cookie { get; set; }
	}
}

/// <summary>Marks an endpoint that needs browser-session state.</summary>
internal sealed class ClientSessionRequired;

/// <summary>Provides pipeline registration and request access for browser-session state.</summary>
internal static class ClientSessionStateMiddlewareExtensions
{
	/// <summary>Adds browser-session request handling to the pipeline.</summary>
	public static IApplicationBuilder UseClientSessionState(this IApplicationBuilder app)
		=> app.UseMiddleware<ClientSessionStateMiddleware>();

	/// <summary>Returns the state acquired for the current API request.</summary>
	public static IViewerSessionState GetClientSessionState(this HttpContext context)
		=> ClientSessionStateMiddleware.GetClientSessionState(context);

	/// <summary>Connects the current browser session and rotates its token after success.</summary>
	public static Task<ViewerState> ConnectClientSessionAsync(
		this HttpContext context,
		IViewerConnectionService service,
		ConnectionSettings settings,
		int peekMessageCount,
		CancellationToken cancellationToken)
		=> ClientSessionStateMiddleware.ConnectClientSessionAsync(context, service, settings, peekMessageCount, cancellationToken);
}
