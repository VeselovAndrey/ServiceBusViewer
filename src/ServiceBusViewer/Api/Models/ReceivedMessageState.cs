namespace ServiceBusViewer.Api.Models;

/// <summary>Serialized broker state of a received message.</summary>
public enum ReceivedMessageState
{
	/// <summary>The message is active.</summary>
	Active,

	/// <summary>The message was deferred.</summary>
	Deferred,

	/// <summary>The message is scheduled for future delivery.</summary>
	Scheduled
}
