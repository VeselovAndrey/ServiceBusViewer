namespace ServiceBusViewer.Api.Endpoints.Viewer.Settle;

using ServiceBusViewer.Api.Converters;
using ServiceBusViewer.Business.Viewer.Contracts;
using ServiceBusViewer.Business.Viewer.Contracts.Models;
using ServiceBusViewer.Infrastructure.ClientSession;

internal static class SettleRequestHandler
{
	/// <summary>Applies the requested settlement action and returns the updated viewer state.</summary>
	/// <param name="context">The request context containing the current viewer session.</param>
	/// <param name="request">The requested message disposition.</param>
	/// <param name="service">The viewer message service for settling the displayed message.</param>
	/// <param name="cancellationToken">The token that signals request cancellation.</param>
	/// <returns>The updated viewer state or a validation error for an invalid action.</returns>
	public static async Task<IResult> HandleAsync(HttpContext context, SettleRequest request, IViewerMessageService service, CancellationToken cancellationToken)
	{
		if (!SettleRequestValidator.Validate(request, out IReadOnlyDictionary<string, string[]>? errors))
			return Results.ValidationProblem(errors);

		MessageSettlement settlement = SettleActionMapper.ToBusinessModel(request.Action);

		ViewerState result = await service.SettleAsync(context.GetClientSessionState(), settlement, cancellationToken);

		return TypedResults.Ok(result.ToApiModel());
	}
}
