namespace ServiceBusViewer.Business.Viewer.Contracts.Models;

/// <summary>Controls whether a received message is consumed or held for settlement.</summary>
public enum MessageReceiveMode
{
	/// <summary>Consumes the message before returning it to the viewer.</summary>
	ReceiveAndDelete,

	/// <summary>Retains the message lock for settlement by the viewer session.</summary>
	PeekLock
}
