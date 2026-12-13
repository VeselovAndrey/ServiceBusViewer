namespace ServiceBusViewer.Api.Endpoints.Viewer.GetViewer;

using ServiceBusViewer.Api.Models;

/// <summary>
/// Response for the GetViewer endpoint containing the current viewer state.
/// </summary>
/// <param name="ServiceBusHostName">Host name of the connected Service Bus.</param>
/// <param name="IsManagementApiAvailable">Whether management API is available.</param>
/// <param name="AvailableEntities">Available entities to choose from.</param>
/// <param name="SendResultMessage">Result message from the last send operation or null.</param>
/// <param name="UsesDevelopmentEmulator">Whether the connection targets the local Service Bus emulator, whose runtime message counts are unavailable.</param>
/// <param name="SelectedEntity">Data belonging to the selected entity, or null when no entity is selected.</param>
public sealed record GetViewerResponse(
	string ServiceBusHostName,
	bool IsManagementApiAvailable,
	IReadOnlyList<AvailableEntity> AvailableEntities,
	string? SendResultMessage,
	bool UsesDevelopmentEmulator,
	SelectedEntityView? SelectedEntity)
	: ViewerState(
		ServiceBusHostName,
		IsManagementApiAvailable,
		AvailableEntities,
		SendResultMessage,
		UsesDevelopmentEmulator,
		SelectedEntity);
