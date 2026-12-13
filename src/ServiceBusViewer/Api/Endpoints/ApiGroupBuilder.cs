namespace ServiceBusViewer.Api.Endpoints;

using ServiceBusViewer.Api.Endpoints.Connection;
using ServiceBusViewer.Api.Endpoints.Entities;
using ServiceBusViewer.Api.Endpoints.SessionState;
using ServiceBusViewer.Api.Endpoints.Viewer;
using ServiceBusViewer.Infrastructure.ClientSession;

/// <summary>Registers the viewer API routes and their browser-session requirement.</summary>
internal static class ApiGroupBuilder
{
	/// <summary>Maps the viewer API routes as endpoints that require browser-session state.</summary>
	public static IEndpointRouteBuilder MapApiEndpoints(this IEndpointRouteBuilder endpoints)
	{
		RouteGroupBuilder api = endpoints.MapGroup("/api").WithMetadata(new ClientSessionRequired());

		api.MapSessionStateEndpoints();
		api.MapConnectionEndpoints();
		api.MapViewerEndpoints();
		api.MapEntitiesEndpoints();

		return endpoints;
	}
}
