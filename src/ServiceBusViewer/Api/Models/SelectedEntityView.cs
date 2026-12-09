namespace ServiceBusViewer.Api.Models;

/// <summary>Represents the viewer state that belongs to the currently selected entity.</summary>
/// <param name="EntityName">Name of the selected queue or subscription.</param>
/// <param name="TopicName">Parent topic name when the selected entity is a subscription; otherwise null.</param>
/// <param name="RequiresSession">Whether the selected entity requires session-enabled receivers.</param>
/// <param name="Messages">Messages retrieved for display in the selected entity.</param>
/// <param name="HasMoreMessages">Whether additional messages are available beyond the returned list.</param>
/// <param name="DisplayedMessage">Message currently opened for detailed viewing, if any.</param>
/// <param name="ReceiveSessionId">Optional active receive session identifier for a session-enabled entity.</param>
/// <param name="TotalMessageCount">Total number of messages in the selected entity, when known from the management API; otherwise null.</param>
public sealed record SelectedEntityView(
	string EntityName,
	string? TopicName,
	bool RequiresSession,
	IReadOnlyList<ReceivedMessage> Messages,
	bool HasMoreMessages,
	ReceivedMessage? DisplayedMessage,
	string? ReceiveSessionId,
	long? TotalMessageCount);
