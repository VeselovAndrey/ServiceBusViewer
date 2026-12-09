namespace ServiceBusViewer.Api.Endpoints.Viewer.Refresh;

using ServiceBusViewer.Api.Converters;
using ServiceBusViewer.Api.Models;
using ServiceBusViewer.Business.Viewer.Contracts;
using ServiceBusViewer.Infrastructure.ClientSession;

internal static class RefreshRequestHandler
{
	public static async Task<IResult> HandleAsync(HttpContext context, IViewerMessageService service, CancellationToken cancellationToken)
	{
		ServiceBusViewer.Business.Viewer.Contracts.ViewerState state = await service.RefreshAsync(context.GetClientSessionState(), cancellationToken);

		return TypedResults.Ok(ToRefreshResponse(state));
	}

	private static RefreshResponse ToRefreshResponse(ServiceBusViewer.Business.Viewer.Contracts.ViewerState state)
	{
		Models.ViewerState response = state.ToApiModel();

		return new RefreshResponse(
			response.ServiceBusHostName,
			response.IsManagementApiAvailable,
			response.AvailableEntities,
			response.SendResultMessage,
			response.UsesDevelopmentEmulator,
			response.SelectedEntity);
	}
}
