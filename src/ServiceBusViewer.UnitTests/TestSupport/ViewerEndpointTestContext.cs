namespace ServiceBusViewer.UnitTests.TestSupport;

using Microsoft.AspNetCore.Http;
using NSubstitute;
using ServiceBusViewer.Infrastructure.ClientSession;
using ServiceBusViewer.Infrastructure.ClientSession.Dependencies;

/// <summary>Creates session-aware request contexts for endpoint tests.</summary>
internal static class ViewerEndpointTestContext
{
	/// <summary>Runs the endpoint delegate with browser-session state initialized by the middleware.</summary>
	public static async Task<IResult> ExecuteWithClientSessionAsync(Func<HttpContext, Task<IResult>> endpoint)
	{
		IResult? result = null;
		IClientSessionSettings settings = Substitute.For<IClientSessionSettings>();
		settings.ConnectionString.Returns("Endpoint=sb://localhost/;SharedAccessKeyName=Root;SharedAccessKey=test");

		ClientSessionStateMiddleware middleware = new(async context => {
			result = await endpoint(context);
		});
		await middleware.InvokeAsync(CreateContext(), new ClientSessionStateRegistry(settings));

		return result ?? throw new InvalidOperationException("The endpoint did not return a result.");
	}

	/// <summary>Creates a request context with endpoint metadata that requires a browser session.</summary>
	public static DefaultHttpContext CreateContext()
	{
		var context = new DefaultHttpContext();
		context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new ClientSessionRequired()), null));
		return context;
	}
}
