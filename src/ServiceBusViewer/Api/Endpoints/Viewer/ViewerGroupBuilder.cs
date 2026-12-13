namespace ServiceBusViewer.Api.Endpoints.Viewer;

using ServiceBusViewer.Api.Endpoints.Viewer.ClearDisplayedMessage;
using ServiceBusViewer.Api.Endpoints.Viewer.DropDeadLetters;
using ServiceBusViewer.Api.Endpoints.Viewer.GetViewer;
using ServiceBusViewer.Api.Endpoints.Viewer.Receive;
using ServiceBusViewer.Api.Endpoints.Viewer.Refresh;
using ServiceBusViewer.Api.Endpoints.Viewer.RefreshDeadLetter;
using ServiceBusViewer.Api.Endpoints.Viewer.RenewLock;
using ServiceBusViewer.Api.Endpoints.Viewer.RepublishDeadLetter;
using ServiceBusViewer.Api.Endpoints.Viewer.SelectEntity;
using ServiceBusViewer.Api.Endpoints.Viewer.Send;
using ServiceBusViewer.Api.Endpoints.Viewer.Settle;
using ServiceBusViewer.Api.Endpoints.Viewer.UpdatePeekMessageCount;

internal static class ViewerGroupBuilder
{
	/// <summary>Registers the viewer endpoints on the API route builder.</summary>
	public static IEndpointRouteBuilder MapViewerEndpoints(this IEndpointRouteBuilder endpoints)
	{
		RouteGroupBuilder viewerGroup = endpoints.MapGroup("/viewer");

		viewerGroup.MapGet(string.Empty, GetViewerRequestHandler.HandleAsync);
		viewerGroup.MapPost("/refresh", RefreshRequestHandler.HandleAsync);
		viewerGroup.MapPost("/refresh-dlq", RefreshDeadLetterRequestHandler.HandleAsync);
		viewerGroup.MapPost("/republish-dlq", RepublishDeadLetterRequestHandler.HandleAsync);
		viewerGroup.MapPost("/drop-dlq", DropDeadLettersRequestHandler.HandleAsync);
		viewerGroup.MapPost("/select-entity", SelectEntityRequestHandler.HandleAsync);
		viewerGroup.MapPost("/receive", ReceiveRequestHandler.HandleAsync);
		viewerGroup.MapPost("/settle", SettleRequestHandler.HandleAsync);
		viewerGroup.MapPost("/renew-lock", RenewLockRequestHandler.HandleAsync);
		viewerGroup.MapPost("/clear-displayed-message", ClearDisplayedMessageRequestHandler.HandleAsync);
		viewerGroup.MapPost("/peek-message-count", UpdatePeekMessageCountRequestHandler.HandleAsync);
		viewerGroup.MapPost("/send", SendRequestHandler.HandleAsync);

		return endpoints;
	}
}
