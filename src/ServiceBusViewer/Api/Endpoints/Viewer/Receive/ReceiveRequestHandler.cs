namespace ServiceBusViewer.Api.Endpoints.Viewer.Receive;

using ServiceBusViewer.Api.Converters;
using ServiceBusViewer.Api.Models;
using ServiceBusViewer.Business.Viewer.Contracts;
using ServiceBusViewer.Business.Viewer.Contracts.Models;
using ServiceBusViewer.Infrastructure.ClientSession;

internal static class ReceiveRequestHandler
{
	public static async Task<IResult> HandleAsync(HttpContext context, ReceiveRequest request, IViewerMessageService service, CancellationToken cancellationToken)
	{
		MessageReceiveMode receiveMode = request.ReceiveMode switch {
			null or ReceiveMode.ReceiveAndDelete => MessageReceiveMode.ReceiveAndDelete,
			ReceiveMode.PeekLock => MessageReceiveMode.PeekLock,
			_ => throw new ArgumentOutOfRangeException(nameof(request), "Unsupported receive mode.")
		};
		ServiceBusViewer.Business.Viewer.Contracts.ViewerState result = await service.ReceiveAsync(
			context.GetClientSessionState(), request.ReceiveSessionId, receiveMode, cancellationToken);
		return TypedResults.Ok(ToReceiveResponse(result));
	}

	private static ReceiveResponse ToReceiveResponse(ServiceBusViewer.Business.Viewer.Contracts.ViewerState state)
	{
		Models.ViewerState response = state.ToApiModel();

		return new ReceiveResponse(
			response.ServiceBusHostName,
			response.IsManagementApiAvailable,
			response.AvailableEntities,
			response.SendResultMessage,
			response.UsesDevelopmentEmulator,
			response.SelectedEntity);
	}
}
