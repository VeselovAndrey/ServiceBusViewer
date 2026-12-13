namespace ServiceBusViewer.Infrastructure.ServiceBus;

using System.Globalization;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using ServiceBusViewer.Business.Viewer.Contracts;
using ServiceBusViewer.Business.Viewer.Contracts.Models;
using ServiceBusViewer.Business.Viewer.Contracts.ServiceBus;
using ServiceBusViewer.Business.Viewer.Dependencies;

/// <summary>Manages a single browser-session-scoped Service Bus connection and entity cache.</summary>
internal sealed class ServiceBusConnection : IServiceBusConnection
{
	private const int _deadLetterBatchSize = 10;
	private const int _deadLetterScanLimit = 1000;

	private static readonly TimeSpan _emptyReceiveWaitTime = TimeSpan.FromSeconds(1);

	// ReceiveMessagesAsync requires a positive wait. Use the same bounded wait as ordinary receives so the initial dead-letter receive has enough time to return messages.
	private static readonly TimeSpan _deadLetterReceiveWaitTime = TimeSpan.FromSeconds(1);

	private readonly ServiceBusClient _client;
	private readonly ServiceBusAdministrationClient? _adminClient;
	private readonly bool _usesDevelopmentEmulator;
	private readonly List<EntityProperties> _availableEntities = [];
	private (EntityId EntityId, ServiceBusReceiver Receiver, ServiceBusReceivedMessage Message)? _lockedMessage;
	private bool _disposed;

	public ServiceBusConnection(
		ServiceBusClient client,
		ServiceBusAdministrationClient? adminClient,
		string namespaceHost,
		bool usesDevelopmentEmulator = false,
		IEnumerable<EntityProperties>? availableEntities = null)
	{
		_client = client;
		_adminClient = adminClient;
		_usesDevelopmentEmulator = usesDevelopmentEmulator;
		NamespaceHost = namespaceHost;

		if (availableEntities is not null)
			_availableEntities.AddRange(availableEntities);
	}

	public string NamespaceHost { get; }

	public bool IsManagementApiAvailable => _adminClient is not null;

	public bool UsesDevelopmentEmulator => _usesDevelopmentEmulator;

	public IReadOnlyList<EntityProperties> AvailableEntities => _availableEntities;

	public EntityProperties GetEntityProperties(EntityId entityId)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);

		EntityProperties? properties = FindEntity(entityId);

		return properties
			?? throw new InvalidOperationException($"Entity properties for '{entityId.Name}' not found in cache. Please refresh the entity list.");
	}

	public async Task<ReceivedMessageList> PeekMessagesAsync(EntityId entityId, int maxMessages, CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);

		EntityProperties entity = GetEntityProperties(entityId);

		await using ServiceBusReceiver receiver = entity is TopicEntityProperties topic
			? _client.CreateReceiver(topic.Name)
			: GetReceiver(entity);
		IReadOnlyList<ServiceBusReceivedMessage> messages = await receiver.PeekMessagesAsync(maxMessages + 1, cancellationToken: cancellationToken);
		if (entity is TopicEntityProperties)
			messages = [.. messages.Where(message => message.State == ServiceBusMessageState.Scheduled)];

		bool hasMore = messages.Count > maxMessages;
		IEnumerable<ServiceBusReceivedMessage> messagesToReturn = hasMore ? messages.Take(maxMessages) : messages;
		long? totalCount = await GetRuntimeMessageCountAsync(entity, deadLetter: false, cancellationToken);

		// Sanity fallback: a reported total below the number of messages actually peeked is unreliable (the emulator always reports zero counts).
		if (totalCount < messages.Count)
			totalCount = null;

		return new ReceivedMessageList([.. messagesToReturn.Select(ConvertToReceivedMessage)], hasMore, totalCount);
	}

	public async Task<ReceivedMessageList> PeekDeadLetterMessagesAsync(EntityId entityId, int maxMessages, CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);

		EntityProperties entity = GetEntityProperties(entityId);

		if (entity is TopicEntityProperties)
			return ReceivedMessageList.Empty;

		await using ServiceBusReceiver receiver = GetDeadLetterReceiver(entity);
		IReadOnlyList<ServiceBusReceivedMessage> messages = await receiver.PeekMessagesAsync(maxMessages + 1, cancellationToken: cancellationToken);
		bool hasMore = messages.Count > maxMessages;
		IEnumerable<ServiceBusReceivedMessage> messagesToReturn = hasMore ? messages.Take(maxMessages) : messages;
		long? totalCount = await GetRuntimeMessageCountAsync(entity, deadLetter: true, cancellationToken);

		// Sanity fallback: a reported total below the number of messages actually peeked is unreliable (the emulator always reports zero counts).
		if (totalCount < messages.Count)
			totalCount = null;

		return new ReceivedMessageList([.. messagesToReturn.Select(ConvertToReceivedMessage)], hasMore, totalCount);
	}

	// The message count comes from the management runtime properties when management access is available; any failure falls back to an unknown count.
	private async Task<long?> GetRuntimeMessageCountAsync(EntityProperties entity, bool deadLetter, CancellationToken cancellationToken)
	{
		if (_adminClient is null)
			return null;

		try {
			long? count = entity switch {
				QueueEntityProperties queue => await GetQueueCountAsync(queue.Name),
				SubscriptionEntityProperties subscription => await GetSubscriptionCountAsync(subscription.TopicName, subscription.Name),
				TopicEntityProperties => null
			};

			return count;

			async Task<long> GetQueueCountAsync(string queueName)
			{
				QueueRuntimeProperties properties = await _adminClient.GetQueueRuntimePropertiesAsync(queueName, cancellationToken);

				return deadLetter ? properties.DeadLetterMessageCount : properties.ActiveMessageCount;
			}

			async Task<long> GetSubscriptionCountAsync(string topicName, string subscriptionName)
			{
				SubscriptionRuntimeProperties properties = await _adminClient.GetSubscriptionRuntimePropertiesAsync(topicName, subscriptionName, cancellationToken);

				return deadLetter ? properties.DeadLetterMessageCount : properties.ActiveMessageCount;
			}
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
			throw;
		}
		catch (Exception) {
			return null;
		}
	}

	// Best-effort batched runtime count retrieval: any failure leaves the counts unknown (null) instead of failing entity discovery.
	// The emulator reports zero counts even for non-empty entities, so its all-zero results are treated as unavailable.
	private async Task<Dictionary<string, EntityMessageCounts>> GetRuntimeQueueCountsAsync(CancellationToken cancellationToken)
	{
		Dictionary<string, EntityMessageCounts> counts = new(StringComparer.Ordinal);

		try {
			await foreach (QueueRuntimeProperties properties in _adminClient!.GetQueuesRuntimePropertiesAsync(cancellationToken)) {
				EntityMessageCounts entityCounts = new(properties.ActiveMessageCount, properties.ScheduledMessageCount, properties.DeadLetterMessageCount);

				if (_usesDevelopmentEmulator && entityCounts is { ActiveMessageCount: 0, ScheduledMessageCount: 0, DeadLetterMessageCount: 0 })
					continue;

				counts[properties.Name] = entityCounts;
			}
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
			throw;
		}
		catch (Exception) {
			counts.Clear();
		}

		return counts;
	}

	// Best-effort batched runtime count retrieval: any failure leaves the counts unknown (null) instead of failing entity discovery.
	// The emulator reports zero counts even for non-empty entities, so its all-zero results are treated as unavailable.
	private async Task<Dictionary<string, EntityMessageCounts>> GetRuntimeSubscriptionCountsAsync(string topicName, CancellationToken cancellationToken)
	{
		Dictionary<string, EntityMessageCounts> counts = new(StringComparer.Ordinal);

		try {
			await foreach (SubscriptionRuntimeProperties properties in _adminClient!.GetSubscriptionsRuntimePropertiesAsync(topicName, cancellationToken)) {
				// Subscriptions expose no scheduled count: scheduled messages reside at the topic level until their enqueue time.
				EntityMessageCounts entityCounts = new(properties.ActiveMessageCount, 0, properties.DeadLetterMessageCount);

				if (_usesDevelopmentEmulator && entityCounts is { ActiveMessageCount: 0, DeadLetterMessageCount: 0 })
					continue;

				counts[properties.SubscriptionName] = entityCounts;
			}
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
			throw;
		}
		catch (Exception) {
			counts.Clear();
		}

		return counts;
	}

	public async Task RefreshEntityMessageCountsAsync(EntityId entityId, CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);

		EntityProperties entity = GetEntityProperties(entityId);

		switch (entity) {
			case QueueEntityProperties queue:
				UpdateMessageCounts(entity, await GetQueueRuntimeCountsAsync(queue.Name, cancellationToken));
				break;
			case SubscriptionEntityProperties subscription:
				UpdateMessageCounts(entity, await GetSubscriptionRuntimeCountsAsync(subscription.TopicName, subscription.Name, cancellationToken));
				break;
			case TopicEntityProperties topic:
				// A topic holds no directly consumable messages: refresh the counts of its subscriptions instead.
				Dictionary<string, EntityMessageCounts> subscriptionCounts = await GetRuntimeSubscriptionCountsAsync(topic.Name, cancellationToken);

				foreach (SubscriptionEntityProperties subscription in _availableEntities.OfType<SubscriptionEntityProperties>().Where(s => s.TopicName == topic.Name).ToList())
					UpdateMessageCounts(subscription, subscriptionCounts.TryGetValue(subscription.Name, out EntityMessageCounts counts) ? counts : null);
				break;
		}
	}

	// Best-effort single-entity runtime count retrieval: any failure leaves the counts unknown (null).
	// The emulator reports zero counts even for non-empty entities, so its all-zero results are treated as unavailable.
	private async Task<EntityMessageCounts?> GetQueueRuntimeCountsAsync(string queueName, CancellationToken cancellationToken)
	{
		if (_adminClient is null)
			return null;

		try {
			QueueRuntimeProperties properties = await _adminClient.GetQueueRuntimePropertiesAsync(queueName, cancellationToken);
			EntityMessageCounts counts = new(properties.ActiveMessageCount, properties.ScheduledMessageCount, properties.DeadLetterMessageCount);

			if (_usesDevelopmentEmulator && counts is { ActiveMessageCount: 0, ScheduledMessageCount: 0, DeadLetterMessageCount: 0 })
				return null;

			return counts;
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
			throw;
		}
		catch (Exception) {
			return null;
		}
	}

	// Best-effort single-entity runtime count retrieval: any failure leaves the counts unknown (null).
	// Subscriptions expose no scheduled count: scheduled messages reside at the topic level until their enqueue time.
	// The emulator reports zero counts even for non-empty entities, so its all-zero results are treated as unavailable.
	private async Task<EntityMessageCounts?> GetSubscriptionRuntimeCountsAsync(string topicName, string subscriptionName, CancellationToken cancellationToken)
	{
		if (_adminClient is null)
			return null;

		try {
			SubscriptionRuntimeProperties properties = await _adminClient.GetSubscriptionRuntimePropertiesAsync(topicName, subscriptionName, cancellationToken);
			EntityMessageCounts counts = new(properties.ActiveMessageCount, 0, properties.DeadLetterMessageCount);

			if (_usesDevelopmentEmulator && counts is { ActiveMessageCount: 0, DeadLetterMessageCount: 0 })
				return null;

			return counts;
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
			throw;
		}
		catch (Exception) {
			return null;
		}
	}

	// Records are immutable: replace the cached entry with a copy carrying the refreshed counts.
	private void UpdateMessageCounts(EntityProperties entity, EntityMessageCounts? counts)
	{
		int index = _availableEntities.IndexOf(entity);

		if (index >= 0)
			_availableEntities[index] = entity with { MessageCounts = counts };
	}

	public async Task<DeadLetterOperationResult> RepublishDeadLetterMessagesAsync(
		EntityId entityId,
		IReadOnlyCollection<string>? messageIds,
		long? sequenceNumber,
		RepublishMessageIdStrategy strategy,
		string? manualMessageId,
		int? maxMessages,
		CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);

		if (maxMessages <= 0)
			throw new ArgumentOutOfRangeException(nameof(maxMessages), maxMessages, "The message bound must be a positive integer when set.");

		EntityProperties entity = GetEntityProperties(entityId);
		await using ServiceBusReceiver receiver = GetDeadLetterReceiver(entity);
		await using ServiceBusSender sender = GetSender(entity);

		return await ProcessDeadLetterMessagesAsync(
			receiver,
			sequenceNumber is long sequence
				? [sequence]
				: null,
			messageIds,
			maxMessages,
			"republished",
			(message, token) => RepublishMessageAsync(receiver, sender, message, strategy, manualMessageId, token),
			cancellationToken);
	}


	public async Task<DeadLetterOperationResult> DropDeadLetterMessagesAsync(
		EntityId entityId,
		IReadOnlyCollection<string>? messageIds,
		long? sequenceNumber,
		int? maxMessages,
		CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);

		if (maxMessages <= 0)
			throw new ArgumentOutOfRangeException(nameof(maxMessages), maxMessages, "The message bound must be a positive integer when set.");

		EntityProperties entity = GetEntityProperties(entityId);
		await using ServiceBusReceiver receiver = GetDeadLetterReceiver(entity);

		return await ProcessDeadLetterMessagesAsync(
			receiver,
			sequenceNumber is { } sequence
				? [sequence]
				: null,
			messageIds,
			maxMessages,
			"dropped",
			(message, token) => DropDeadLetterMessageAsync(receiver, message, token),
			cancellationToken);
	}


	public async Task<DeadLetterOperationResult> RepublishDeadLetterMessagesAsync(
		EntityId entityId,
		IReadOnlyCollection<long> sequenceNumbers,
		RepublishMessageIdStrategy strategy,
		CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);

		if (sequenceNumbers.Count is 0)
			throw new ArgumentException("At least one sequence number is required.", nameof(sequenceNumbers));

		if (strategy is RepublishMessageIdStrategy.Manual)
			throw new ArgumentException("A custom message id strategy is not supported when republishing selected messages.", nameof(strategy));

		EntityProperties entity = GetEntityProperties(entityId);
		await using ServiceBusReceiver receiver = GetDeadLetterReceiver(entity);
		await using ServiceBusSender sender = GetSender(entity);

		return await ProcessDeadLetterMessagesAsync(
			receiver,
			sequenceNumbers,
			null,
			null,
			"republished",
			(message, token) => RepublishMessageAsync(receiver, sender, message, strategy, null, token),
			cancellationToken);
	}

	public async Task<DeadLetterOperationResult> DropDeadLetterMessagesAsync(
		EntityId entityId,
		IReadOnlyCollection<long> sequenceNumbers,
		CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);

		if (sequenceNumbers.Count is 0)
			throw new ArgumentException("At least one sequence number is required.", nameof(sequenceNumbers));

		EntityProperties entity = GetEntityProperties(entityId);
		await using ServiceBusReceiver receiver = GetDeadLetterReceiver(entity);

		return await ProcessDeadLetterMessagesAsync(
			receiver,
			sequenceNumbers,
			null,
			null,
			"dropped",
			(message, token) => DropDeadLetterMessageAsync(receiver, message, token),
			cancellationToken);
	}

	/// <inheritdoc/>
	/// <remarks>Peek-lock mode retains the receiver and message for later settlement on this connection.</remarks>
	public async Task<ReceivedMessage?> ReceiveMessageAsync(EntityId entityId, string? sessionId, MessageReceiveMode receiveMode, CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);

		EntityProperties entity = GetEntityProperties(entityId);

		await ReleaseLockedMessageAsync();

		ServiceBusReceiver? receiver = entity.RequiresSession
			? await TryGetSessionReceiverAsync(entity, sessionId, cancellationToken)
			: GetReceiver(entity);

		if (receiver is null)
			return null;

		try {
			ServiceBusReceivedMessage? message = await receiver.ReceiveMessageAsync(_emptyReceiveWaitTime, cancellationToken);
			if (message is null)
				return null;

			if (receiveMode == MessageReceiveMode.ReceiveAndDelete)
				await receiver.CompleteMessageAsync(message, cancellationToken);

			ReceivedMessage receivedMessage = ConvertToReceivedMessage(message);
			if (receiveMode == MessageReceiveMode.PeekLock) {
				receivedMessage = receivedMessage with { LockedUntilUtc = GetLockExpiration(receiver, message) };
				_lockedMessage = (entityId, receiver, message);
			}

			return receivedMessage;
		}
		finally {
			if (_lockedMessage is null)
				await receiver.DisposeAsync();
		}
	}

	/// <inheritdoc/>
	public async Task<bool> SettleLockedMessageAsync(EntityId entityId, MessageSettlement settlement, CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);

		if (_lockedMessage is not { } lockedMessage || lockedMessage.EntityId != entityId)
			return false;

		ServiceBusReceiver receiver = lockedMessage.Receiver;
		ServiceBusReceivedMessage message = lockedMessage.Message;
		if (GetLockExpiration(receiver, message) <= DateTimeOffset.UtcNow) {
			await ReleaseLockedMessageAsync();
			return false;
		}

		try {
			await (settlement switch {
				MessageSettlement.Complete => receiver.CompleteMessageAsync(message, cancellationToken),
				MessageSettlement.Abandon => receiver.AbandonMessageAsync(message, cancellationToken: cancellationToken),
				MessageSettlement.DeadLetter => receiver.DeadLetterMessageAsync(message, cancellationToken: cancellationToken),
				_ => throw new ArgumentOutOfRangeException(nameof(settlement))
			});
		}
		catch (ServiceBusException exception) when (exception.Reason is ServiceBusFailureReason.MessageLockLost or ServiceBusFailureReason.SessionLockLost) {
			await ReleaseLockedMessageAsync();
			return false;
		}

		await ReleaseLockedMessageAsync();
		return true;
	}

	/// <inheritdoc/>
	public async Task<DateTimeOffset?> RenewLockedMessageAsync(EntityId entityId, CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);

		if (_lockedMessage is not { } lockedMessage || lockedMessage.EntityId != entityId)
			return null;

		ServiceBusReceiver receiver = lockedMessage.Receiver;
		ServiceBusReceivedMessage message = lockedMessage.Message;
		if (GetLockExpiration(receiver, message) <= DateTimeOffset.UtcNow) {
			await ReleaseLockedMessageAsync();
			return null;
		}

		try {
			if (receiver is ServiceBusSessionReceiver sessionReceiver)
				await sessionReceiver.RenewSessionLockAsync(cancellationToken);
			else
				await receiver.RenewMessageLockAsync(message, cancellationToken);
		}
		catch (ServiceBusException exception) when (exception.Reason is ServiceBusFailureReason.MessageLockLost or ServiceBusFailureReason.SessionLockLost) {
			await ReleaseLockedMessageAsync();
			return null;
		}

		return GetLockExpiration(receiver, message);
	}

	public async Task SendMessageAsync(EntityId entityId, SendCommand command, CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);

		EntityProperties entity = GetEntityProperties(entityId);
		await using ServiceBusSender sender = GetSender(entity);
		ServiceBusMessage message = new(command.Body);
		MessageProperties messageProperties = command.MessageProperties;

		if (!string.IsNullOrWhiteSpace(messageProperties.MessageId))
			message.MessageId = messageProperties.MessageId;

		if (!string.IsNullOrWhiteSpace(messageProperties.ContentType))
			message.ContentType = messageProperties.ContentType;

		if (!string.IsNullOrWhiteSpace(messageProperties.SessionId))
			message.SessionId = messageProperties.SessionId;

		if (!string.IsNullOrWhiteSpace(messageProperties.PartitionKey))
			message.PartitionKey = messageProperties.PartitionKey;

		if (!string.IsNullOrWhiteSpace(messageProperties.CorrelationId))
			message.CorrelationId = messageProperties.CorrelationId;

		if (messageProperties.ScheduledEnqueueTime is not null)
			message.ScheduledEnqueueTime = messageProperties.ScheduledEnqueueTime.Value;

		if (messageProperties.TimeToLive is not null)
			message.TimeToLive = messageProperties.TimeToLive.Value;

		if (!string.IsNullOrWhiteSpace(messageProperties.To))
			message.To = messageProperties.To;

		if (!string.IsNullOrWhiteSpace(messageProperties.ReplyTo))
			message.ReplyTo = messageProperties.ReplyTo;

		if (!string.IsNullOrWhiteSpace(messageProperties.Subject))
			message.Subject = messageProperties.Subject;

		foreach (ApplicationProperty property in command.ApplicationProperties) {
			if (!string.IsNullOrWhiteSpace(property.Key))
				message.ApplicationProperties[property.Key] = ConvertApplicationPropertyValue(property.Value, property.Type);
		}

		await sender.SendMessageAsync(message, cancellationToken);
	}

	public async Task RefreshEntitiesAsync(CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);

		if (_adminClient is null)
			throw new InvalidOperationException("Entity list refresh is only available when management access is available.");

		_availableEntities.Clear();

		Dictionary<string, EntityMessageCounts> queueCounts = await GetRuntimeQueueCountsAsync(cancellationToken);

		await foreach (QueueProperties queue in _adminClient.GetQueuesAsync(cancellationToken)) {
			_availableEntities.Add(new QueueEntityProperties(
				queue.Name,
				queue.RequiresSession,
				queue.LockDuration,
				queue.MaxDeliveryCount, queue.DefaultMessageTimeToLive, queue.RequiresDuplicateDetection, queue.DuplicateDetectionHistoryTimeWindow, queue.DeadLetteringOnMessageExpiration, queue.EnableBatchedOperations, queue.EnablePartitioning, queue.AutoDeleteOnIdle) {
				MessageCounts = queueCounts.TryGetValue(queue.Name, out EntityMessageCounts counts) ? counts : null
			});
		}

		await foreach (TopicProperties topic in _adminClient.GetTopicsAsync(cancellationToken)) {
			_availableEntities.Add(new TopicEntityProperties(
				topic.Name,
				topic.DefaultMessageTimeToLive,
				topic.RequiresDuplicateDetection,
				topic.DuplicateDetectionHistoryTimeWindow,
				topic.EnableBatchedOperations,
				topic.EnablePartitioning,
				topic.AutoDeleteOnIdle));

			Dictionary<string, EntityMessageCounts> subscriptionCounts = await GetRuntimeSubscriptionCountsAsync(topic.Name, cancellationToken);

			await foreach (SubscriptionProperties subscription in _adminClient.GetSubscriptionsAsync(topic.Name, cancellationToken)) {
				List<SubscriptionFilterRule> rules = [];

				await foreach (RuleProperties rule in _adminClient.GetRulesAsync(topic.Name, subscription.SubscriptionName, cancellationToken)) {
					rules.Add(ConvertToSubscriptionRule(rule));
				}

				_availableEntities.Add(new SubscriptionEntityProperties(
					subscription.SubscriptionName,
					subscription.TopicName,
					subscription.RequiresSession,
					subscription.LockDuration,
					subscription.MaxDeliveryCount,
					subscription.DefaultMessageTimeToLive, subscription.DeadLetteringOnMessageExpiration, subscription.EnableBatchedOperations, subscription.AutoDeleteOnIdle, rules) {
					MessageCounts = subscriptionCounts.TryGetValue(subscription.SubscriptionName, out EntityMessageCounts counts) ? counts : null
				});
			}
		}
	}

	public async ValueTask DisposeAsync()
	{
		if (_disposed)
			return;

		_disposed = true;
		_availableEntities.Clear();
		try {
			await ReleaseLockedMessageAsync();
		}
		finally {
			await _client.DisposeAsync();
		}
	}

	private ServiceBusReceiver GetReceiver(EntityProperties entity)
		=> entity switch {
			SubscriptionEntityProperties subscription => _client.CreateReceiver(subscription.TopicName, subscription.Name, new ServiceBusReceiverOptions { ReceiveMode = ServiceBusReceiveMode.PeekLock }),
			QueueEntityProperties queue => _client.CreateReceiver(queue.Name, new ServiceBusReceiverOptions { ReceiveMode = ServiceBusReceiveMode.PeekLock }),
			TopicEntityProperties => throw new InvalidOperationException("Topics do not support receiving messages directly. Please select a subscription.")
		};

	private ServiceBusReceiver GetDeadLetterReceiver(EntityProperties entity)
		=> entity switch {
			SubscriptionEntityProperties subscription => _client.CreateReceiver(subscription.TopicName, subscription.Name, new ServiceBusReceiverOptions { ReceiveMode = ServiceBusReceiveMode.PeekLock, SubQueue = SubQueue.DeadLetter }),
			QueueEntityProperties queue => _client.CreateReceiver(queue.Name, new ServiceBusReceiverOptions { ReceiveMode = ServiceBusReceiveMode.PeekLock, SubQueue = SubQueue.DeadLetter }),
			TopicEntityProperties => throw new InvalidOperationException("Topics do not support dead-letter peeks. Please select a queue or a subscription.")
		};

	private static async Task<(string? Failure, bool SettlementUncertain)> RepublishMessageAsync(
		ServiceBusReceiver receiver,
		ServiceBusSender sender,
		ServiceBusReceivedMessage source,
		RepublishMessageIdStrategy strategy,
		string? manualMessageId,
		CancellationToken cancellationToken)
	{
		try {
			ServiceBusMessage copy = BuildRepublishedMessage(source, strategy, manualMessageId);
			await sender.SendMessageAsync(copy, cancellationToken);
		}
		catch (Exception exception) when (!cancellationToken.IsCancellationRequested) {
			return (DescribeDeadLetterFailure(source, exception), false);
		}

		try {
			await receiver.CompleteMessageAsync(source, cancellationToken);
			return (null, false);
		}
		catch (Exception exception) {
			return ($"The copy was sent, but removal of the original could not be confirmed. {DescribeDeadLetterFailure(source, exception)}", true);
		}
	}

	private static async Task<(string? Failure, bool SettlementUncertain)> DropDeadLetterMessageAsync(
		ServiceBusReceiver receiver,
		ServiceBusReceivedMessage message,
		CancellationToken cancellationToken)
	{
		try {
			await receiver.CompleteMessageAsync(message, cancellationToken);
			return (null, false);
		}
		catch (Exception exception) when (!cancellationToken.IsCancellationRequested) {
			return (DescribeDeadLetterFailure(message, exception), false);
		}
	}

	private static string DescribeDeadLetterFailure(ServiceBusReceivedMessage message, Exception exception)
		=> $"Message '{message.MessageId ?? "(no message id)"}' (sequence {message.SequenceNumber}): {exception.Message}";

	private static async Task<DeadLetterOperationResult> ProcessDeadLetterMessagesAsync(
		ServiceBusReceiver receiver,
		IReadOnlyCollection<long>? sequenceNumbers,
		IReadOnlyCollection<string>? messageIds,
		int? maxMessages,
		string operationVerb,
		Func<ServiceBusReceivedMessage, CancellationToken, Task<(string? Failure, bool SettlementUncertain)>> processMessageAsync,
		CancellationToken cancellationToken)
	{
		bool isBulk = sequenceNumbers is null && messageIds is null;
		HashSet<long> unresolvedSequences = sequenceNumbers is null ? [] : [.. sequenceNumbers];
		var missingIds = new HashSet<string>(messageIds ?? [], StringComparer.Ordinal);
		var requestedIds = new HashSet<string>(missingIds, StringComparer.Ordinal);
		Dictionary<long, ServiceBusReceivedMessage> retainedMessages = [];
		IReadOnlyList<ServiceBusReceivedMessage> batch = [];
		int batchIndex = 0;
		int remainingScan = _deadLetterScanLimit;
		int repeatedReceives = 0;
		int affectedCount = 0;
		int failedCount = 0;
		string? firstFailure = null;
		string? uncertainSettlement = null;
		bool limitReached = false;

		try {
			while (!limitReached && CanProcessMore() && (sequenceNumbers is not null || messageIds is null || requestedIds.Count > 0)) {
				int remainingCapacity = isBulk ? _deadLetterScanLimit - retainedMessages.Count : remainingScan;
				int receiveCount = Math.Min(_deadLetterBatchSize, remainingCapacity);
				batch = await receiver.ReceiveMessagesAsync(receiveCount, maxWaitTime: _deadLetterReceiveWaitTime, cancellationToken: cancellationToken);
				batchIndex = 0;
				if (batch.Count is 0)
					break;

				if (!isBulk)
					remainingScan -= batch.Count;

				while (batchIndex < batch.Count && CanProcessMore()) {
					ServiceBusReceivedMessage message = batch[batchIndex++];
					bool alreadyRetained = retainedMessages.ContainsKey(message.SequenceNumber);
					retainedMessages[message.SequenceNumber] = message;
					cancellationToken.ThrowIfCancellationRequested();

					if (alreadyRetained) {
						repeatedReceives++;
						continue;
					}

					bool requested = sequenceNumbers is not null
						? unresolvedSequences.Remove(message.SequenceNumber)
						: isBulk || requestedIds.Contains(message.MessageId);

					if (!requested)
						continue;

					missingIds.Remove(message.MessageId);
					(string? failure, bool settlementUncertain) = await processMessageAsync(message, cancellationToken);
					if (failure is null) {
						affectedCount++;
						retainedMessages.Remove(message.SequenceNumber);
					}
					else {
						failedCount++;
						firstFailure ??= failure;
						if (settlementUncertain)
							uncertainSettlement = failure;
					}
				}

				limitReached = isBulk
					? retainedMessages.Count >= _deadLetterScanLimit || repeatedReceives >= _deadLetterScanLimit
					: remainingScan <= 0 && (sequenceNumbers is null || unresolvedSequences.Count > 0);
			}
		}
		finally {
			for (; batchIndex < batch.Count; batchIndex++) {
				ServiceBusReceivedMessage message = batch[batchIndex];
				retainedMessages[message.SequenceNumber] = message;
			}

			await ReleaseDeadLetterLocksAsync(receiver, retainedMessages.Values);
		}

		List<string> details = [];
		if (uncertainSettlement is not null)
			details.Add($"Republish stopped. {uncertainSettlement}");
		if (failedCount > 0)
			details.Add($"{failedCount} message(s) could not be {operationVerb} completely.");

		if (firstFailure != uncertainSettlement)
			details.Add($"First failure: {firstFailure}");

		if (limitReached)
			details.Add(isBulk
				? "Processing stopped at the limit for retained or repeatedly received locks."
				: $"The search stopped after inspecting {_deadLetterScanLimit} messages.");

		if (unresolvedSequences.Count > 0 || missingIds.Count > 0) {
			string status = limitReached || uncertainSettlement is not null ? "not reached" : "not found";
			if (unresolvedSequences.Count is 1 && sequenceNumbers?.Count is 1)
				details.Add($"The message with sequence number {unresolvedSequences.Single()} was {status} in the dead-letter queue.");
			else if (unresolvedSequences.Count > 0)
				details.Add($"Message sequence number(s) were {status} in the dead-letter queue: {string.Join(", ", unresolvedSequences.Order())}.");
			if (missingIds.Count > 0)
				details.Add($"Message id(s) were {status} in the dead-letter queue: {string.Join(", ", missingIds)}.");
		}

		return new DeadLetterOperationResult(details.Count is 0, affectedCount, failedCount, details.Count is 0 ? null : string.Join(" ", details));

		bool CanProcessMore()
			=> uncertainSettlement is null
				&& (sequenceNumbers is null || unresolvedSequences.Count > 0)
				&& (!isBulk || (retainedMessages.Count < _deadLetterScanLimit && affectedCount + failedCount < (maxMessages ?? int.MaxValue)));
	}

	private static async Task ReleaseDeadLetterLocksAsync(ServiceBusReceiver receiver, IEnumerable<ServiceBusReceivedMessage> messages)
	{
		// Use a separate budget so request cancellation does not prevent lock cleanup.
		using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		foreach (ServiceBusReceivedMessage[] batch in messages.Chunk(_deadLetterBatchSize)) {
			if (cleanup.IsCancellationRequested)
				break;

			await Task.WhenAll(batch.Select(ReleaseAsync));
		}

		async Task ReleaseAsync(ServiceBusReceivedMessage message)
		{
			try {
				await receiver.AbandonMessageAsync(message, propertiesToModify: null, cleanup.Token);
			}
			catch (Exception) {
				// Settlement may already have succeeded, or the broker will release the lock on expiry.
			}
		}
	}

	private static ServiceBusMessage BuildRepublishedMessage(
		ServiceBusReceivedMessage source,
		RepublishMessageIdStrategy strategy,
		string? manualMessageId)
	{
		ServiceBusMessage copy = new(source.Body.ToArray());

		// AutoGenerate and KeepOriginal with a null source id leave the id unset: the client rejects assigning null and auto-generates it at send time.
		string? republishedMessageId = strategy switch {
			RepublishMessageIdStrategy.AutoGenerate => null,
			RepublishMessageIdStrategy.KeepOriginal => source.MessageId,
			RepublishMessageIdStrategy.Guid => Guid.NewGuid().ToString(),
			RepublishMessageIdStrategy.GuidV7 => Guid.CreateVersion7().ToString(),
			_ => manualMessageId
		};

		if (republishedMessageId is not null)
			copy.MessageId = republishedMessageId;

		copy.ContentType = source.ContentType;
		copy.Subject = source.Subject;
		copy.To = source.To;
		copy.ReplyTo = source.ReplyTo;
		copy.ReplyToSessionId = source.ReplyToSessionId;
		copy.SessionId = source.SessionId;
		copy.PartitionKey = source.PartitionKey;
		copy.CorrelationId = source.CorrelationId;

		if (source.TimeToLive != TimeSpan.MaxValue)
			copy.TimeToLive = source.TimeToLive;

		if (source.ScheduledEnqueueTime != DateTimeOffset.MinValue)
			copy.ScheduledEnqueueTime = source.ScheduledEnqueueTime;

		foreach (KeyValuePair<string, object> applicationProperty in source.ApplicationProperties)
			copy.ApplicationProperties[applicationProperty.Key] = applicationProperty.Value;

		return copy;
	}

	private static DateTimeOffset GetLockExpiration(ServiceBusReceiver receiver, ServiceBusReceivedMessage message)
		=> receiver is ServiceBusSessionReceiver sessionReceiver ? sessionReceiver.SessionLockedUntil : message.LockedUntil;

	private async Task ReleaseLockedMessageAsync()
	{
		if (_lockedMessage is not { } lockedMessage)
			return;

		_lockedMessage = null;
		await lockedMessage.Receiver.DisposeAsync();
	}

	private async Task<ServiceBusSessionReceiver?> TryGetSessionReceiverAsync(EntityProperties entity, string? sessionId, CancellationToken cancellationToken)
	{
		using CancellationTokenSource timeoutCancellationSource = new(_emptyReceiveWaitTime);
		using CancellationTokenSource linkedCancellationSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCancellationSource.Token);

		try {
			return entity switch {
				SubscriptionEntityProperties subscription => string.IsNullOrWhiteSpace(sessionId)
					? await _client.AcceptNextSessionAsync(subscription.TopicName, subscription.Name, cancellationToken: linkedCancellationSource.Token)
					: await _client.AcceptSessionAsync(subscription.TopicName, subscription.Name, sessionId, cancellationToken: linkedCancellationSource.Token),
				QueueEntityProperties queue => string.IsNullOrWhiteSpace(sessionId)
					? await _client.AcceptNextSessionAsync(queue.Name, cancellationToken: linkedCancellationSource.Token)
					: await _client.AcceptSessionAsync(queue.Name, sessionId, cancellationToken: linkedCancellationSource.Token),
				TopicEntityProperties => throw new InvalidOperationException("Topics do not support receiving messages directly. Please select a subscription.")
			};
		}
		catch (OperationCanceledException) when (timeoutCancellationSource.IsCancellationRequested && !cancellationToken.IsCancellationRequested) {
			return null;
		}
		catch (ServiceBusException exception) when (exception.Reason == ServiceBusFailureReason.ServiceTimeout && !cancellationToken.IsCancellationRequested) {
			return null;
		}
	}

	private ServiceBusSender GetSender(EntityProperties entity)
		=> entity switch {
			QueueEntityProperties queue => _client.CreateSender(queue.Name),
			SubscriptionEntityProperties subscription => _client.CreateSender(subscription.TopicName),
			TopicEntityProperties topic => _client.CreateSender(topic.Name),
		};

	private EntityProperties? FindEntity(EntityId entityId)
		=> entityId switch {
			QueueEntityId queueId => _availableEntities.FirstOrDefault(p => p is QueueEntityProperties && p.Name == queueId.Name),
			TopicEntityId topicId => _availableEntities.FirstOrDefault(p => p is TopicEntityProperties && p.Name == topicId.Name),
			SubscriptionEntityId subscriptionId => _availableEntities.FirstOrDefault(p => p is SubscriptionEntityProperties subscription && subscription.Name == subscriptionId.Name && subscription.TopicName == subscriptionId.TopicName)
		};

	private static ReceivedMessage ConvertToReceivedMessage(ServiceBusReceivedMessage message)
	{
		ReceivedMessageProperties properties = new(
			message.MessageId,
			message.SequenceNumber,
			message.PartitionKey,
			message.SessionId,
			message.CorrelationId,
			message.ContentType,
			message.DeliveryCount,
			message.EnqueuedTime,
			message.ScheduledEnqueueTime != DateTimeOffset.MinValue ? message.ScheduledEnqueueTime : null,
			message.TimeToLive != TimeSpan.MaxValue ? message.TimeToLive : null,
			message.To,
			message.ReplyTo,
			message.Subject,
			message.DeadLetterReason,
			message.DeadLetterSource,
			message.DeadLetterErrorDescription,
			message.State switch {
				ServiceBusMessageState.Scheduled => ReceivedMessageState.Scheduled,
				ServiceBusMessageState.Deferred => ReceivedMessageState.Deferred,
				_ => ReceivedMessageState.Active
			});

		return new ReceivedMessage(
			message.Body.ToString(),
			properties,
			message.ApplicationProperties.ToDictionary(static pair => pair.Key, static pair => pair.Value));
	}

	private static object ConvertApplicationPropertyValue(string value, ApplicationPropertyType type)
	{
		ArgumentNullException.ThrowIfNull(value);

		try {
			return type switch {
				ApplicationPropertyType.String => value,
				ApplicationPropertyType.Bool => bool.Parse(value),
				ApplicationPropertyType.Byte => byte.Parse(value, CultureInfo.InvariantCulture),
				ApplicationPropertyType.ByteArray => throw new FormatException("ByteArray application properties are not supported for sending."),
				ApplicationPropertyType.SByte => sbyte.Parse(value, CultureInfo.InvariantCulture),
				ApplicationPropertyType.Short => short.Parse(value, CultureInfo.InvariantCulture),
				ApplicationPropertyType.UShort => ushort.Parse(value, CultureInfo.InvariantCulture),
				ApplicationPropertyType.Int => int.Parse(value, CultureInfo.InvariantCulture),
				ApplicationPropertyType.UInt => uint.Parse(value, CultureInfo.InvariantCulture),
				ApplicationPropertyType.Long => long.Parse(value, CultureInfo.InvariantCulture),
				ApplicationPropertyType.ULong => ulong.Parse(value, CultureInfo.InvariantCulture),
				ApplicationPropertyType.Float => float.Parse(value, CultureInfo.InvariantCulture),
				ApplicationPropertyType.Double => double.Parse(value, CultureInfo.InvariantCulture),
				ApplicationPropertyType.Decimal => decimal.Parse(value, CultureInfo.InvariantCulture),
				ApplicationPropertyType.Char => value.Length == 1 ? value[0] : throw new FormatException("Char value must be a single character."),
				ApplicationPropertyType.Guid => Guid.Parse(value),
				ApplicationPropertyType.DateTime => DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
				ApplicationPropertyType.DateTimeOffset => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
				ApplicationPropertyType.TimeSpan => TimeSpan.Parse(value, CultureInfo.InvariantCulture),
				ApplicationPropertyType.Null => throw new FormatException("Null application properties are not supported for sending."),
				ApplicationPropertyType.Unknown => throw new FormatException("Unknown application property types are not supported for sending."),
				_ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unsupported application property type.")
			};
		}
		catch (FormatException ex) {
			throw new FormatException($"Cannot convert value '{value}' to type {type}. {ex.Message}", ex);
		}
		catch (OverflowException ex) {
			throw new FormatException($"Value '{value}' is out of range for type {type}. {ex.Message}", ex);
		}
	}

	private static SubscriptionFilterRule ConvertToSubscriptionRule(RuleProperties rule)
	{
		return rule.Filter switch {
			SqlRuleFilter sqlFilter => ConvertSqlRule(rule, sqlFilter),
			CorrelationRuleFilter correlationFilter => ConvertCorrelationRule(rule, correlationFilter),
			_ => ConvertUnknownRule(rule)
		};

		static SqlSubscriptionFilterRule ConvertSqlRule(RuleProperties source, SqlRuleFilter filter)
		{
			string? actionExpression = source.Action is SqlRuleAction sqlAction
				? sqlAction.SqlExpression
				: null;

			return new SqlSubscriptionFilterRule(source.Name, filter.SqlExpression, actionExpression);
		}

		static CorrelationSubscriptionFilterRule ConvertCorrelationRule(RuleProperties source, CorrelationRuleFilter filter)
		{
			string? actionExpression = source.Action is SqlRuleAction sqlAction
				? sqlAction.SqlExpression
				: null;

			IReadOnlyDictionary<string, object> applicationProperties = filter.ApplicationProperties
				.ToDictionary(static pair => pair.Key, static pair => pair.Value);

			return new CorrelationSubscriptionFilterRule(
				source.Name,
				filter.CorrelationId,
				filter.MessageId,
				filter.To,
				filter.ReplyTo,
				filter.Subject,
				filter.SessionId,
				filter.ReplyToSessionId,
				filter.ContentType,
				applicationProperties,
				actionExpression);
		}

		static UnknownSubscriptionFilterRule ConvertUnknownRule(RuleProperties source)
			=> new UnknownSubscriptionFilterRule(source.Name, source.Filter?.GetType().Name ?? "null", "Unknown filter type");
	}
}
