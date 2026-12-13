namespace ServiceBusViewer.Business.Viewer.Contracts.ServiceBus;

/// <summary>Represents a message received from Service Bus.</summary>
/// <param name="Body">The message body.</param>
/// <param name="Properties">The system properties.</param>
/// <param name="ApplicationProperties">The application properties.</param>
/// <param name="LockedUntilUtc">The broker lock expiration, or null if the viewer did not retain a lock.</param>
public sealed record ReceivedMessage(
	string Body,
	ReceivedMessageProperties Properties,
	IReadOnlyDictionary<string, object> ApplicationProperties,
	DateTimeOffset? LockedUntilUtc = null);
