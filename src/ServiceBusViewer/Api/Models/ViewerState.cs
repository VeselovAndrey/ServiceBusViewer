namespace ServiceBusViewer.Api.Models;

/// <summary>Common viewer state returned by viewer-related endpoints.</summary>
/// <param name="ServiceBusHostName">Host name of the connected Service Bus namespace.</param>
/// <param name="IsManagementApiAvailable">Whether management API is available for entity discovery.</param>
/// <param name="AvailableEntities">List of available entities.</param>
/// <param name="SendResultMessage">Result message from the last send operation or null.</param>
/// <param name="UsesDevelopmentEmulator">Whether the connection targets the local Service Bus emulator, whose runtime message counts are unavailable.</param>
/// <param name="SelectedEntity">Data belonging to the selected entity, or null when no entity is selected.</param>
public record ViewerState(
	string ServiceBusHostName,
	bool IsManagementApiAvailable,
	IReadOnlyList<AvailableEntity> AvailableEntities,
	string? SendResultMessage,
	bool UsesDevelopmentEmulator,
	SelectedEntityView? SelectedEntity);
