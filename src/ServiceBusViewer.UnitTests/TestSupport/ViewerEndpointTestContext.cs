namespace ServiceBusViewer.UnitTests.TestSupport;

using Microsoft.AspNetCore.Http;
using NSubstitute;
using ServiceBusViewer.Infrastructure.ClientSession;
using ServiceBusViewer.Infrastructure.ClientSession.Dependencies;

internal static class ViewerEndpointTestContext
{
	public static async Task<IResult> ExecuteWithClientSessionAsync(Func<HttpContext, Task<IResult>> endpoint)
	{
		IResult? result = null;
		IClientSessionSettings settings = Substitute.For<IClientSessionSettings>();
		settings.ConnectionString.Returns("Endpoint=sb://localhost/;SharedAccessKeyName=Root;SharedAccessKey=test");

		ClientSessionStateMiddleware middleware = new(async context => {
			result = await endpoint(context);
		});
		await middleware.InvokeAsync(new DefaultHttpContext(), new ClientSessionStateRegistry(settings));

		return result ?? throw new InvalidOperationException("The endpoint did not return a result.");
	}
}
