namespace ServiceBusViewer.Infrastructure.ClientSession;

using ServiceBusViewer.Business.Viewer.Contracts;
using ServiceBusViewer.Business.Viewer.Contracts.ServiceBus;
using ServiceBusViewer.Business.Viewer.Dependencies;

/// <summary>Holds per-browser-session backend state for the viewer API.</summary>
internal sealed class ClientSessionState : IViewerSessionState
{
	private CancellationTokenSource _connectionCancellationSource = new();

	/// <summary>Creates disconnected session state initialized with the application connection settings.</summary>
	public ClientSessionState(ConnectionSettings connectionSettings)
	{
		ConnectionSettings = connectionSettings;
		ApplicationConfiguredConnectionSettings = connectionSettings;
	}

	/// <summary>Gets the gate that serializes access to the session state.</summary>
	public SemaphoreSlim Gate { get; } = new(1, 1);

	/// <summary>Gets the token used to cancel operations on the current connection.</summary>
	public CancellationToken ConnectionCancellationToken => _connectionCancellationSource.Token;

	/// <summary>Cancels operations on the current connection.</summary>
	public void CancelActiveConnectionOperations() => _connectionCancellationSource.Cancel();

	/// <summary>Gets or sets the connection settings currently used by the viewer.</summary>
	public ConnectionSettings ConnectionSettings { get; set; }

	/// <inheritdoc/>
	public ConnectionSettings ApplicationConfiguredConnectionSettings { get; }

	/// <summary>Gets or sets the current Service Bus connection.</summary>
	public IServiceBusConnection? Connection { get; set; }

	/// <summary>Gets or sets the identifier of the selected Service Bus entity.</summary>
	public EntityId? SelectedEntityId { get; set; }

	/// <summary>Gets or sets the message list currently shown in the viewer.</summary>
	public ReceivedMessageList CurrentMessages { get; set; } = ReceivedMessageList.Empty;

	/// <summary>Gets or sets the message currently open in the details view.</summary>
	public ReceivedMessage? DisplayedMessage { get; set; }

	/// <summary>Gets or sets the selected Service Bus receive session identifier.</summary>
	public string? ReceiveSessionId { get; set; }

	/// <inheritdoc/>
	public int PeekMessageCount { get; set; } = 50;

	/// <summary>Gets or sets the message describing the result of the last send.</summary>
	public string? SendResultMessage { get; set; }

	/// <summary>Gets whether the viewer has a Service Bus connection.</summary>
	public bool IsConnected => Connection is not null;

	/// <summary>Disposes the connection and resets connection-scoped viewer state.</summary>
	public async Task ResetConnectionAsync()
	{
		IServiceBusConnection? connection = Connection;
		Connection = null;

		if (connection is not null)
			await connection.DisposeAsync();

		SelectedEntityId = null;
		CurrentMessages = ReceivedMessageList.Empty;
		DisplayedMessage = null;
		ReceiveSessionId = null;
		SendResultMessage = null;
		_connectionCancellationSource.Dispose();
		_connectionCancellationSource = new CancellationTokenSource();
	}

	/// <summary>Cancels operations, disposes the connection, and releases session resources.</summary>
	public async ValueTask DisposeAsync()
	{
		CancelActiveConnectionOperations();
		await Gate.WaitAsync();

		try {
			await ResetConnectionAsync();
		}
		finally {
			Gate.Release();
			Gate.Dispose();
			_connectionCancellationSource.Dispose();
		}
	}

}
