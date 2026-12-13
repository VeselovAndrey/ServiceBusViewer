namespace ServiceBusViewer.Api.Endpoints.Viewer.RenewLock;

using ServiceBusViewer.Api.Converters;
using ServiceBusViewer.Business.Viewer.Contracts;
using ServiceBusViewer.Infrastructure.ClientSession;

/// <summary>Handles requests to renew the lock on the displayed message.</summary>
internal static class RenewLockRequestHandler
{
	/// <summary>Renews the lock and returns the viewer state with the new expiration.</summary>
	/// <param name="context">The request context containing the viewer session.</param>
	/// <param name="service">The viewer message service that owns the lock.</param>
	/// <param name="cancellationToken">The token that signals request cancellation.</param>
	/// <returns>The viewer state after renewal.</returns>
	public static async Task<IResult> HandleAsync(HttpContext context, IViewerMessageService service, CancellationToken cancellationToken)
	{
		ViewerState result = await service.RenewLockAsync(context.GetClientSessionState(), cancellationToken);

		return TypedResults.Ok(result.ToApiModel());
	}
}
