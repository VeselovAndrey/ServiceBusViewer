namespace ServiceBusViewer.Api.Models;

/// <summary>System properties for a received message.</summary>
/// <param name="MessageId">Message id or null.</param>
/// <param name="SequenceNumber">Exact broker sequence number assigned by Service Bus, serialized as a string to preserve 64-bit values.</param>
/// <param name="PartitionKey">Partition key if present.</param>
/// <param name="SessionId">Session id if present.</param>
/// <param name="CorrelationId">Correlation id if present.</param>
/// <param name="ContentType">Content type if present.</param>
/// <param name="DeliveryCount">Delivery count reported by Service Bus.</param>
/// <param name="EnqueuedTimeUtc">Enqueued time in UTC (ISO-8601).</param>
/// <param name="ScheduledEnqueueTime">Scheduled enqueue time (ISO-8601) or null.</param>
/// <param name="TimeToLive">Time-to-live as string or null.</param>
/// <param name="To">To property or null.</param>
/// <param name="ReplyTo">Reply To property or null.</param>
/// <param name="Subject">Subject or null.</param>
/// <param name="DeadLetterReason">Dead-letter reason as reported by Service Bus or null.</param>
/// <param name="DeadLetterSource">Dead-letter source as reported by Service Bus or null.</param>
/// <param name="DeadLetterErrorDescription">Dead-letter error description reported by Service Bus or null.</param>
/// <param name="State">Current broker state: active, deferred, or scheduled.</param>
public sealed record ReceivedMessageProperties(
	string? MessageId,
	string SequenceNumber,
	string? PartitionKey,
	string? SessionId,
	string? CorrelationId,
	string? ContentType,
	int DeliveryCount,
	string EnqueuedTimeUtc,
	string? ScheduledEnqueueTime,
	string? TimeToLive,
	string? To,
	string? ReplyTo,
	string? Subject,
	string? DeadLetterReason,
	string? DeadLetterSource,
	string? DeadLetterErrorDescription,
	ReceivedMessageState State);
