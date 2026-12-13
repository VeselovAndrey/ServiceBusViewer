namespace ServiceBusViewer.Business.Viewer.Contracts.Models;

/// <summary>Specifies how to settle a peek-locked message.</summary>
public enum MessageSettlement
{
	/// <summary>Removes the message from the entity.</summary>
	Complete,

	/// <summary>Releases the message for delivery again.</summary>
	Abandon,

	/// <summary>Moves the message to the entity's dead-letter queue.</summary>
	DeadLetter
}
