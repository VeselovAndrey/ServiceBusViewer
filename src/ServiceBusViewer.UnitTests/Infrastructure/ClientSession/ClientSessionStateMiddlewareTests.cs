namespace ServiceBusViewer.UnitTests.Infrastructure.ClientSession;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using NSubstitute;
using ServiceBusViewer.Business.Viewer.Contracts;
using ServiceBusViewer.Business.Viewer.Dependencies;
using ServiceBusViewer.Infrastructure.ClientSession;
using ServiceBusViewer.Infrastructure.ClientSession.Dependencies;
using Xunit;

/// <summary>Tests browser-session cookie handling, endpoint scoping, and token rotation.</summary>
public sealed class ClientSessionStateMiddlewareTests
{
	[Fact]
	/// <summary>Verifies that a server-issued cookie reuses its state without reissuing the cookie.</summary>
	public async Task ClientSessionStateMiddleware_InvokeAsync_ValidSessionCookie_ReusesSessionState()
	{
		// Arrange
		IClientSessionSettings settings = Substitute.For<IClientSessionSettings>();
		settings.ConnectionString.Returns("Endpoint=sb://test/");
		var registry = new ClientSessionStateRegistry(settings);
		var middleware = new ClientSessionStateMiddleware(_ => Task.CompletedTask);
		string sessionId = registry.Acquire(null, out _, out _)!.Token;
		DefaultHttpContext firstContext = CreateContext($"sbv-session={sessionId}");
		DefaultHttpContext secondContext = CreateContext($"sbv-session={sessionId}");

		// Act
		await InvokeAsync(middleware, firstContext, registry);
		await InvokeAsync(middleware, secondContext, registry);

		// Assert
		IViewerSessionState firstState = ClientSessionStateMiddleware.GetClientSessionState(firstContext);
		IViewerSessionState secondState = ClientSessionStateMiddleware.GetClientSessionState(secondContext);
		Assert.Same(firstState, secondState);
		Assert.Equal(0, firstContext.Response.Headers.SetCookie.Count);
	}

	[Fact]
	/// <summary>Verifies that a request without a cookie receives a server-issued session.</summary>
	public async Task ClientSessionStateMiddleware_InvokeAsync_MissingSessionCookie_CreatesSessionAndSetsCookie()
	{
		// Arrange
		IClientSessionSettings settings = Substitute.For<IClientSessionSettings>();
		settings.ConnectionString.Returns("Endpoint=sb://test/");
		var registry = new ClientSessionStateRegistry(settings);
		var middleware = new ClientSessionStateMiddleware(_ => Task.CompletedTask);
		DefaultHttpContext context = CreateContext(null);

		// Act
		await InvokeAsync(middleware, context, registry);

		// Assert
		Assert.IsAssignableFrom<IViewerSessionState>(ClientSessionStateMiddleware.GetClientSessionState(context));
		Assert.Matches("sbv-session=[0-9a-f]{32}", context.Response.Headers.SetCookie.ToString());
	}

	[Fact]
	/// <summary>Verifies that accessing uninitialized session state throws.</summary>
	public void ClientSessionStateMiddleware_GetClientSessionState_StateWasNotInitialized_ThrowsInvalidOperationException()
	{
		// Arrange
		var context = new DefaultHttpContext();

		// Act
		Action action = () => ClientSessionStateMiddleware.GetClientSessionState(context);

		// Assert
		Assert.Throws<InvalidOperationException>(action);
	}

	[Theory]
	[InlineData("invalid")]
	[InlineData("11111111111111111111111111111111")]
	/// <summary>Verifies that malformed or unissued tokens are replaced with server-issued tokens.</summary>
	public async Task ClientSessionStateMiddleware_InvokeAsync_UnrecognizedCookie_ReplacesCookieWithNewSessionId(string token)
	{
		// Arrange
		IClientSessionSettings settings = Substitute.For<IClientSessionSettings>();
		settings.ConnectionString.Returns("Endpoint=sb://test/");
		var registry = new ClientSessionStateRegistry(settings);
		var middleware = new ClientSessionStateMiddleware(_ => Task.CompletedTask);
		DefaultHttpContext context = CreateContext($"sbv-session={token}");

		// Act
		await InvokeAsync(middleware, context, registry);

		// Assert
		string setCookie = context.Response.Headers.SetCookie.ToString();
		Assert.Matches("sbv-session=[0-9a-f]{32}", setCookie);
		Assert.DoesNotContain(token, setCookie);
	}

	[Fact]
	/// <summary>Verifies that HTTPS responses set a Secure session cookie.</summary>
	public async Task ClientSessionStateMiddleware_InvokeAsync_HttpsRequest_SetsSecureCookie()
	{
		// Arrange
		IClientSessionSettings settings = Substitute.For<IClientSessionSettings>();
		settings.ConnectionString.Returns("Endpoint=sb://test/");
		var registry = new ClientSessionStateRegistry(settings);
		var middleware = new ClientSessionStateMiddleware(_ => Task.CompletedTask);
		DefaultHttpContext context = CreateContext(null);
		context.Request.IsHttps = true;

		// Act
		await InvokeAsync(middleware, context, registry);

		// Assert
		Assert.Contains("secure", context.Response.Headers.SetCookie.ToString(), StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	/// <summary>Verifies that endpoints without the session marker do not acquire state or set a cookie.</summary>
	public async Task ClientSessionStateMiddleware_InvokeAsync_EndpointWithoutSessionMetadata_SkipsSessionCreation()
	{
		// Arrange
		var registry = new ClientSessionStateRegistry(Substitute.For<IClientSessionSettings>());
		var context = new DefaultHttpContext();
		var middleware = new ClientSessionStateMiddleware(_ => Task.CompletedTask);

		// Act
		await InvokeAsync(middleware, context, registry);

		// Assert
		Assert.Equal(0, context.Response.Headers.SetCookie.Count);
		Assert.Throws<InvalidOperationException>(() => ClientSessionStateMiddleware.GetClientSessionState(context));
	}

	[Fact]
	/// <summary>Verifies that old-token requests cannot disconnect the newly connected session.</summary>
	public async Task ClientSessionStateMiddleware_ConnectClientSessionAsync_SuccessfulConnect_IsolatesPreviouslyAdmittedRequests()
	{
		// Arrange
		var registry = new ClientSessionStateRegistry(Substitute.For<IClientSessionSettings>());
		var settings = new ConnectionSettings("Endpoint=sb://test/", null, null, null);
		IServiceBusConnection connection = Substitute.For<IServiceBusConnection>();
		IViewerConnectionService service = Substitute.For<IViewerConnectionService>();
		var viewer = new ViewerState("test", null, null, false, false, [], [], false, null, null, null, null, false);
		service.ConnectAsync(Arg.Any<IViewerSessionState>(), settings, 50, Arg.Any<CancellationToken>())
			.Returns(call => {
				call.Arg<IViewerSessionState>().Connection = connection;
				return Task.FromResult(viewer);
			});
		ClientSessionStateRegistry.Session initial = registry.Acquire(null, out _, out _)!;
		await registry.ReleaseAsync(initial);
		string oldCookie = $"sbv-session={initial.Token}";
		DefaultHttpContext connectContext = CreateContext(oldCookie);
		var disconnectAdmitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var finishDisconnect = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var disconnectMiddleware = new ClientSessionStateMiddleware(async context => {
			IViewerSessionState state = ClientSessionStateMiddleware.GetClientSessionState(context);
			disconnectAdmitted.SetResult();
			await finishDisconnect.Task;
			await state.ResetConnectionAsync();
		});
		Task pendingDisconnect = disconnectMiddleware.InvokeAsync(CreateContext(oldCookie), registry);
		await disconnectAdmitted.Task;
		var connectMiddleware = new ClientSessionStateMiddleware(async context => {
			await ClientSessionStateMiddleware.ConnectClientSessionAsync(context, service, settings, 50, TestContext.Current.CancellationToken);
		});

		// Act
		try {
			await InvokeAsync(connectMiddleware, connectContext, registry);
		}
		finally {
			finishDisconnect.SetResult();
			await pendingDisconnect;
		}

		// Assert
		string newCookie = Assert.Single(connectContext.Response.Headers.SetCookie)!;
		string newToken = newCookie.Split(';')[0]["sbv-session=".Length..];
		Assert.NotEqual(initial.Token, newToken);
		ClientSessionStateRegistry.Session connected = registry.Acquire(newToken, out bool issued, out _)!;
		Assert.False(issued);
		Assert.Same(connection, connected.State.Connection);
		ClientSessionStateRegistry.Session stale = registry.Acquire(initial.Token, out issued, out _)!;
		Assert.True(issued);
		Assert.False(stale.State.IsConnected);
		await connection.DidNotReceive().DisposeAsync();
	}

	private static async Task InvokeAsync(ClientSessionStateMiddleware middleware, HttpContext context, ClientSessionStateRegistry registry)
	{
		await middleware.InvokeAsync(context, registry);
		if (context.Features.Get<IHttpResponseFeature>() is TestResponseFeature response)
			await response.StartAsync();
	}

	private static DefaultHttpContext CreateContext(string? cookie)
	{
		var context = new DefaultHttpContext();
		context.Features.Set<IHttpResponseFeature>(new TestResponseFeature());
		context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new ClientSessionRequired()), null));
		if (cookie is not null)
			context.Request.Headers.Cookie = cookie;

		return context;
	}

	private sealed class TestResponseFeature : HttpResponseFeature
	{
		private readonly Stack<(Func<object, Task> Callback, object State)> _callbacks = new();

		/// <inheritdoc/>
		public override void OnStarting(Func<object, Task> callback, object state) => _callbacks.Push((callback, state));

		/// <summary>Runs the registered response callbacks in reverse registration order.</summary>
		public async Task StartAsync()
		{
			while (_callbacks.TryPop(out (Func<object, Task> Callback, object State) pending))
				await pending.Callback(pending.State);
		}
	}
}
