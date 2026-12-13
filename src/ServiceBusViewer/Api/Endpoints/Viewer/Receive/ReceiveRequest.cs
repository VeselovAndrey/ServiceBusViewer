namespace ServiceBusViewer.Api.Endpoints.Viewer.Receive;

/// <summary>
/// Request to receive messages; optionally specifies a session id to receive from.
/// </summary>
/// <param name="ReceiveSessionId">Optional session id to receive from.</param>
/// <param name="ReceiveMode">Optional mode: receiveAndDelete (default) or peekLock.</param>
public sealed record ReceiveRequest(string? ReceiveSessionId, ReceiveMode? ReceiveMode);

/// <summary>Specifies how the receive endpoint should handle the message.</summary>
public enum ReceiveMode
{
	/// <summary>Consumes the received message.</summary>
	ReceiveAndDelete,

	/// <summary>Holds the received message for settlement.</summary>
	PeekLock
}
