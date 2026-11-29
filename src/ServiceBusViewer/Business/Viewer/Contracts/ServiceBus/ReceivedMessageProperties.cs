namespace ServiceBusViewer.Business.Viewer.Contracts.ServiceBus;

/// <summary>Represents the system properties of a received message.</summary>
/// <param name="MessageId">The message id, if any.</param>
/// <param name="SequenceNumber">The exact broker sequence number assigned by Service Bus, unique within the entity's dead-letter queue.</param>
/// <param name="PartitionKey">The partition key, if any.</param>
/// <param name="SessionId">The session id, if any.</param>
/// <param name="CorrelationId">The correlation id, if any.</param>
/// <param name="ContentType">The content type, if any.</param>
/// <param name="DeliveryCount">The number of delivery attempts reported by Service Bus.</param>
/// <param name="EnqueuedTimeUtc">The enqueue time in UTC.</param>
/// <param name="ScheduledEnqueueTime">The scheduled enqueue time, if any.</param>
/// <param name="TimeToLive">The time to live, if any.</param>
/// <param name="To">The To property, if any.</param>
/// <param name="ReplyTo">The Reply To property, if any.</param>
/// <param name="Subject">The subject, if any.</param>
/// <param name="DeadLetterReason">The dead-letter reason reported by Service Bus, if any.</param>
/// <param name="DeadLetterSource">The dead-letter source reported by Service Bus, if any.</param>
/// <param name="DeadLetterErrorDescription">The dead-letter error description reported by Service Bus, if any.</param>
/// <param name="State">Current broker state.</param>
public sealed record ReceivedMessageProperties(
	string? MessageId,
	long SequenceNumber,
	string? PartitionKey,
	string? SessionId,
	string? CorrelationId,
	string? ContentType,
	int DeliveryCount,
	DateTimeOffset EnqueuedTimeUtc,
	DateTimeOffset? ScheduledEnqueueTime,
	TimeSpan? TimeToLive,
	string? To,
	string? ReplyTo,
	string? Subject,
	string? DeadLetterReason,
	string? DeadLetterSource,
	string? DeadLetterErrorDescription,
	ReceivedMessageState State);

/// <summary>The broker state of a received message.</summary>
public enum ReceivedMessageState
{
	/// <summary>The message is active.</summary>
	Active,

	/// <summary>The message was deferred.</summary>
	Deferred,

	/// <summary>The message is scheduled for future delivery.</summary>
	Scheduled
}
