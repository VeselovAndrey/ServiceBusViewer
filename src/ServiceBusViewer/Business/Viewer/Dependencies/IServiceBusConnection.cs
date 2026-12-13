namespace ServiceBusViewer.Business.Viewer.Dependencies;

using ServiceBusViewer.Business.Viewer.Contracts;
using ServiceBusViewer.Business.Viewer.Contracts.Models;
using ServiceBusViewer.Business.Viewer.Contracts.ServiceBus;

/// <summary>
/// Represents an open Service Bus connection scoped to a single browser session. The connection exposes a management-capable view of available entities and operations for peeking,
/// receiving and sending messages against an explicitly selected entity.
/// </summary>
public interface IServiceBusConnection : IAsyncDisposable
{
	/// <summary>
	/// The host name of the Service Bus namespace (e.g. "{namespace}.servicebus.windows.net").
	/// </summary>
	string NamespaceHost { get; }

	/// <summary>Indicates whether the Service Bus management API is available for this connection (used for entity discovery, management operations, etc.).</summary>
	bool IsManagementApiAvailable { get; }

	/// <summary>Indicates whether this connection targets the local Service Bus emulator, whose runtime message counts are unavailable.</summary>
	bool UsesDevelopmentEmulator { get; }

	/// <summary>
	/// A read-only list of discovered entities in the connected namespace. Empty when discovery is unavailable or none found.
	/// </summary>
	IReadOnlyList<EntityProperties> AvailableEntities { get; }

	/// <summary>Refreshes the catalog of available entities from the management API.</summary>
	/// <param name="cancellationToken">Optional <seealso cref="CancellationToken"/> to propagate notifications that the operation should be cancelled.</param>
	/// <returns>A task that completes when the refresh finishes.</returns>
	Task RefreshEntitiesAsync(CancellationToken cancellationToken);

	/// <summary>
	/// Refreshes the runtime message counts of a single discovered entity from the management API without loading messages; for a topic, refreshes the counts of
	/// its subscriptions. Best-effort: the affected counts become <c>null</c> when retrieval is unavailable or fails.
	/// </summary>
	/// <param name="entityId">The identity of the entity whose message counts are refreshed.</param>
	/// <param name="cancellationToken">Optional <seealso cref="CancellationToken"/> to propagate notifications that the operation should be cancelled.</param>
	/// <returns>A task that completes when the refresh finishes.</returns>
	Task RefreshEntityMessageCountsAsync(EntityId entityId, CancellationToken cancellationToken);

	/// <summary>Retrieves the properties for a specific entity previously discovered.</summary>
	/// <param name="entityId">The identity of the entity whose properties are requested.</param>
	/// <returns>The <see cref="EntityProperties"/> for the requested entity.</returns>
	EntityProperties GetEntityProperties(EntityId entityId);

	/// <summary>Peeks up to <paramref name="maxMessages"/> messages from the requested entity without removing them. A topic exposes only scheduled messages.</summary>
	/// <param name="entityId">Identifier of the entity to peek.</param>
	/// <param name="maxMessages">Maximum number of messages to peek. Defaults to 50.</param>
	/// <param name="cancellationToken">Optional <seealso cref="CancellationToken"/> to propagate notifications that the operation should be cancelled.</param>
	/// <returns>A task that completes with the list of peeked messages.</returns>
	Task<ReceivedMessageList> PeekMessagesAsync(EntityId entityId, int maxMessages, CancellationToken cancellationToken);

	/// <summary>Peeks up to <paramref name="maxMessages"/> messages from the requested entity's $DeadLetterQueue without removing them.</summary>
	/// <param name="entityId">Identifier of the entity whose dead-letter queue is peeked (queue, or subscription with its parent topic).</param>
	/// <param name="maxMessages">Maximum number of messages to peek. Defaults to 50.</param>
	/// <param name="cancellationToken">Optional <seealso cref="CancellationToken"/> to propagate notifications that the operation should be cancelled.</param>
	/// <returns>A task that completes with the list of dead-lettered messages.</returns>
	Task<ReceivedMessageList> PeekDeadLetterMessagesAsync(EntityId entityId, int maxMessages, CancellationToken cancellationToken);

	/// <summary>
	/// Republishes dead-lettered messages from the requested entity's $DeadLetterQueue to its original entity - the entity's own queue, or the parent topic when the
	/// entity is a subscription. Each message is removed from the dead-letter queue only after its content-unchanged copy (message id adjusted per the strategy) has
	/// been delivered to the original entity; messages that fail remain in the dead-letter queue.
	/// </summary>
	/// <param name="entityId">Identifier of the entity whose dead-letter queue is republished from.</param>
	/// <param name="messageIds">Message ids of the dead-lettered messages to republish, or <c>null</c> to republish every message currently in the dead-letter queue.</param>
	/// <param name="sequenceNumber">
	/// The exact broker sequence number of the single dead-lettered message to republish, or <c>null</c> to keep the message-id-based or bulk behavior.
	/// When set, it selects exactly one message independently of its message id and takes precedence over <paramref name="messageIds"/>.
	/// </param>
	/// <param name="strategy">Message id strategy applied to each republished copy.</param>
	/// <param name="manualMessageId">The message id assigned to the republished copy when the strategy is Manual; required for a single-message manual republish and not
	/// supported for bulk republish.</param>
	/// <param name="maxMessages">
	/// Maximum number of messages a bulk republish processes in this call, returning the partial outcome; <c>null</c> keeps the unbounded behavior.
	/// Applies only to bulk republishes (<paramref name="messageIds"/> is <c>null</c>); explicit message-id lists already bound the work.
	/// </param>
	/// <param name="cancellationToken">Optional <seealso cref="CancellationToken"/> to propagate notifications that the operation should be cancelled.</param>
	/// <returns>A task that completes with the outcome summary reporting how many messages were moved and how many failed and remain in the dead-letter queue.</returns>
	Task<DeadLetterOperationResult> RepublishDeadLetterMessagesAsync(EntityId entityId, IReadOnlyCollection<string>? messageIds, long? sequenceNumber, RepublishMessageIdStrategy strategy, string? manualMessageId, int? maxMessages, CancellationToken cancellationToken);

	/// <summary>
	/// Permanently deletes dead-lettered messages from the requested entity's $DeadLetterQueue without re-delivering them.
	/// </summary>
	/// <param name="entityId">Identifier of the entity whose dead-letter queue is dropped from.</param>
	/// <param name="messageIds">Message ids of the dead-lettered messages to drop, or <c>null</c> to drop every message currently in the dead-letter queue.</param>
	/// <param name="sequenceNumber">
	/// The exact broker sequence number of the single dead-lettered message to drop, or <c>null</c> to keep the message-id-based or bulk behavior.
	/// When set, it selects exactly one message independently of its message id and takes precedence over <paramref name="messageIds"/>.
	/// </param>
	/// <param name="maxMessages">
	/// Maximum number of messages a bulk drop processes in this call, returning the partial outcome; <c>null</c> keeps the unbounded behavior.
	/// Applies only to bulk drops (<paramref name="messageIds"/> is <c>null</c>); explicit message-id lists already bound the work.
	/// </param>
	/// <param name="cancellationToken">Optional <seealso cref="CancellationToken"/> to propagate notifications that the operation should be cancelled.</param>
	/// <returns>A task that completes with the outcome summary reporting how many messages were dropped and how many failed and remain in the dead-letter queue.</returns>
	Task<DeadLetterOperationResult> DropDeadLetterMessagesAsync(EntityId entityId, IReadOnlyCollection<string>? messageIds, long? sequenceNumber, int? maxMessages, CancellationToken cancellationToken);

	/// <summary>Republishes only the dead-lettered messages identified by the requested broker sequence numbers.</summary>
	/// <param name="entityId">Identifier of the entity whose dead-letter queue is republished from.</param>
	/// <param name="sequenceNumbers">Exact Service Bus sequence numbers captured from the currently loaded dead-letter message list.</param>
	/// <param name="strategy">Message id strategy applied to each republished copy.</param>
	/// <param name="cancellationToken">Optional <seealso cref="CancellationToken"/> to propagate notifications that the operation should be cancelled.</param>
	/// <returns>A task that completes with the outcome summary for the explicitly selected messages.</returns>
	Task<DeadLetterOperationResult> RepublishDeadLetterMessagesAsync(EntityId entityId, IReadOnlyCollection<long> sequenceNumbers, RepublishMessageIdStrategy strategy, CancellationToken cancellationToken);

	/// <summary>Permanently deletes only the dead-lettered messages identified by the requested broker sequence numbers.</summary>
	/// <param name="entityId">Identifier of the entity whose dead-letter queue is dropped from.</param>
	/// <param name="sequenceNumbers">Exact Service Bus sequence numbers captured from the currently loaded dead-letter message list.</param>
	/// <param name="cancellationToken">Optional <seealso cref="CancellationToken"/> to propagate notifications that the operation should be cancelled.</param>
	/// <returns>A task that completes with the outcome summary for the explicitly selected messages.</returns>
	Task<DeadLetterOperationResult> DropDeadLetterMessagesAsync(EntityId entityId, IReadOnlyCollection<long> sequenceNumbers, CancellationToken cancellationToken);

	/// <summary>Receives the next available message from the requested entity.</summary>
	/// <param name="entityId">Identifier of the entity to receive from.</param>
	/// <param name="sessionId">Session id to receive from, or <c>null</c> for non-session receive or next available session.</param>
	/// <param name="cancellationToken">Optional <seealso cref="CancellationToken"/> to propagate notifications that the operation should be cancelled.</param>
	/// <returns>A task that completes with the received message or <c>null</c> if none available.</returns>
	Task<ReceivedMessage?> ReceiveMessageAsync(EntityId entityId, string? sessionId, MessageReceiveMode receiveMode, CancellationToken cancellationToken);

	/// <summary>Settles the retained message using the receiver that acquired its lock.</summary>
	/// <param name="entityId">The entity from which the retained message was received.</param>
	/// <param name="settlement">The disposition to apply to the message.</param>
	/// <param name="cancellationToken">The token that cancels the operation.</param>
	/// <returns><c>true</c> after settlement, or <c>false</c> if the entity has no valid retained lock.</returns>
	Task<bool> SettleLockedMessageAsync(EntityId entityId, MessageSettlement settlement, CancellationToken cancellationToken);

	/// <summary>Renews the retained message or session lock for the requested entity.</summary>
	/// <param name="entityId">The entity that owns the retained message.</param>
	/// <param name="cancellationToken">The token that cancels the operation.</param>
	/// <returns>The renewed broker expiration, or null if the lock is unavailable.</returns>
	Task<DateTimeOffset?> RenewLockedMessageAsync(EntityId entityId, CancellationToken cancellationToken);

	/// <summary>Sends a message to the requested entity.</summary>
	/// <param name="entityId">Identifier of the entity to send to.</param>
	/// <param name="command">Command containing the message body and associated properties.</param>
	/// <param name="cancellationToken">Optional <seealso cref="CancellationToken"/> to propagate notifications that the operation should be cancelled.</param>
	/// <returns>A task that completes when the send operation completes.</returns>
	Task SendMessageAsync(EntityId entityId, SendCommand command, CancellationToken cancellationToken);
}
