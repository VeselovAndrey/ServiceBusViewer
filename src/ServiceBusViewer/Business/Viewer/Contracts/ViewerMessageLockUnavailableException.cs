namespace ServiceBusViewer.Business.Viewer.Contracts;

/// <summary>Indicates that the viewer has no displayed message with a valid lock to settle.</summary>
internal sealed class ViewerMessageLockUnavailableException() : Exception("There is no valid lock on the displayed message.");
