namespace ServiceBusViewer.UnitTests.Infrastructure.ServiceBus;

using Azure;
using Azure.Core;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ServiceBusViewer.Business.Viewer.Contracts.ServiceBus;
using ServiceBusViewer.Infrastructure.ServiceBus;
using ServiceBusViewer.UnitTests.Assets;
using Xunit;

public sealed class ServiceBusConnectionTests
{
	[Fact]
	public async Task ServiceBusConnection_GetEntityProperties_EntityExists_ReturnsCachedProperties()
	{
		// Arrange
		const string queueName = "default-queue";
		QueueEntityProperties queue = EntitiesData.CreateQueueProperties(queueName);
		await using var connection = CreateConnection(queue);

		// Act
		EntityProperties properties = connection.GetEntityProperties(new QueueEntityId(queueName));

		// Assert
		Assert.Same(queue, properties);
	}

	[Fact]
	public async Task ServiceBusConnection_PeekMessagesAsync_TopicEntity_ReturnsOnlyScheduledMessages()
	{
		// Arrange
		const string topicName = "events";
		const int maxMessages = 50;
		ServiceBusClient client = Substitute.For<ServiceBusClient>();
		ServiceBusReceiver receiver = Substitute.For<ServiceBusReceiver>();
		ServiceBusReceivedMessage active = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "active");
		ServiceBusReceivedMessage scheduled = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "scheduled", serviceBusMessageState: ServiceBusMessageState.Scheduled);
		IReadOnlyList<ServiceBusReceivedMessage> batch = [active, scheduled];
		client.CreateReceiver(topicName).Returns(receiver);
		receiver.PeekMessagesAsync(maxMessages + 1, cancellationToken: CancellationToken.None).Returns(batch);
		await using var connection = CreateConnection(client, CreateTopicProperties(topicName));

		// Act
		ReceivedMessageList result = await connection.PeekMessagesAsync(new TopicEntityId(topicName), maxMessages, CancellationToken.None);

		// Assert
		ReceivedMessage message = Assert.Single(result.Messages);
		Assert.Equal("scheduled", message.Properties.MessageId);
		Assert.Equal(ReceivedMessageState.Scheduled, message.Properties.State);
		await receiver.Received(1).PeekMessagesAsync(maxMessages + 1, cancellationToken: CancellationToken.None);
	}

	[Fact]
	public async Task ServiceBusConnection_GetEntityProperties_EntityIsMissing_ThrowsInvalidOperationException()
	{
		// Arrange
		const string queueName = "default-queue";
		await using var connection = CreateConnection(EntitiesData.CreateQueueProperties(queueName));

		// Act
		Action action = () => connection.GetEntityProperties(new QueueEntityId("missing"));

		// Assert
		Assert.Throws<InvalidOperationException>(action);
	}

	[Fact]
	public async Task ServiceBusConnection_DisposeAsync_ConnectionIsDisposed_RejectsFurtherOperations()
	{
		// Arrange
		const string queueName = "default-queue";
		var connection = CreateConnection(EntitiesData.CreateQueueProperties(queueName));

		// Act
		await connection.DisposeAsync();

		// Assert
		Assert.Throws<ObjectDisposedException>(() => connection.GetEntityProperties(new QueueEntityId(queueName)));
	}

	[Fact]
	public async Task ServiceBusConnection_RefreshEntityMessageCountsAsync_QueueEntity_UpdatesAffectedCountsOnly()
	{
		// Arrange
		const string affectedName = "queue-a";
		QueueEntityProperties affected = EntitiesData.CreateQueueProperties(affectedName);
		QueueEntityProperties untouched = EntitiesData.CreateQueueProperties("queue-b") with { MessageCounts = new EntityMessageCounts(7, 0, 0) };
		ServiceBusAdministrationClient adminClient = Substitute.For<ServiceBusAdministrationClient>();
		QueueRuntimeProperties runtime = ServiceBusModelFactory.QueueRuntimeProperties(affectedName, activeMessageCount: 5, scheduledMessageCount: 2, deadLetterMessageCount: 1);
		adminClient.GetQueueRuntimePropertiesAsync(affectedName, Arg.Any<CancellationToken>())
			.Returns(Response.FromValue(runtime, Substitute.For<Response>()));
		await using var connection = CreateConnection([affected, untouched], adminClient);

		// Act
		await connection.RefreshEntityMessageCountsAsync(new QueueEntityId(affectedName), CancellationToken.None);

		// Assert
		Assert.Equal(new EntityMessageCounts(5, 2, 1), connection.GetEntityProperties(new QueueEntityId(affectedName)).MessageCounts);
		Assert.Equal(new EntityMessageCounts(7, 0, 0), connection.GetEntityProperties(new QueueEntityId("queue-b")).MessageCounts);
	}

	[Fact]
	public async Task ServiceBusConnection_RefreshEntityMessageCountsAsync_SubscriptionEntity_UpdatesCounts()
	{
		// Arrange
		const string topicName = "events";
		const string subscriptionName = "sub-a";
		TopicEntityProperties topic = CreateTopicProperties(topicName);
		SubscriptionEntityProperties subscription = CreateSubscriptionProperties(subscriptionName, topicName);
		ServiceBusAdministrationClient adminClient = Substitute.For<ServiceBusAdministrationClient>();
		SubscriptionRuntimeProperties runtime = ServiceBusModelFactory.SubscriptionRuntimeProperties(topicName, subscriptionName, activeMessageCount: 3, deadLetterMessageCount: 1);
		adminClient.GetSubscriptionRuntimePropertiesAsync(topicName, subscriptionName, Arg.Any<CancellationToken>())
			.Returns(Response.FromValue(runtime, Substitute.For<Response>()));
		await using var connection = CreateConnection([topic, subscription], adminClient);

		// Act
		await connection.RefreshEntityMessageCountsAsync(new SubscriptionEntityId(subscriptionName, topicName), CancellationToken.None);

		// Assert
		Assert.Equal(new EntityMessageCounts(3, 0, 1), connection.GetEntityProperties(new SubscriptionEntityId(subscriptionName, topicName)).MessageCounts);
	}

	[Fact]
	public async Task ServiceBusConnection_RefreshEntityMessageCountsAsync_TopicEntity_RefreshesItsSubscriptionsOnly()
	{
		// Arrange
		const string topicName = "events";
		TopicEntityProperties topic = CreateTopicProperties(topicName);
		SubscriptionEntityProperties affected = CreateSubscriptionProperties("sub-a", topicName);
		SubscriptionEntityProperties untouched = CreateSubscriptionProperties("sub-b", "other") with { MessageCounts = new EntityMessageCounts(9, 0, 0) };
		ServiceBusAdministrationClient adminClient = Substitute.For<ServiceBusAdministrationClient>();
		SubscriptionRuntimeProperties runtime = ServiceBusModelFactory.SubscriptionRuntimeProperties(topicName, "sub-a", activeMessageCount: 4, deadLetterMessageCount: 2);
		adminClient.GetSubscriptionsRuntimePropertiesAsync(topicName, Arg.Any<CancellationToken>())
			.Returns(new TestAsyncPageable<SubscriptionRuntimeProperties>([runtime]));
		await using var connection = CreateConnection([topic, affected, untouched], adminClient);

		// Act
		await connection.RefreshEntityMessageCountsAsync(new TopicEntityId(topicName), CancellationToken.None);

		// Assert
		Assert.Equal(new EntityMessageCounts(4, 0, 2), connection.GetEntityProperties(new SubscriptionEntityId("sub-a", topicName)).MessageCounts);
		Assert.Equal(new EntityMessageCounts(9, 0, 0), connection.GetEntityProperties(new SubscriptionEntityId("sub-b", "other")).MessageCounts);
		Assert.Null(connection.GetEntityProperties(new TopicEntityId(topicName)).MessageCounts);
	}

	[Fact]
	public async Task ServiceBusConnection_RefreshEntityMessageCountsAsync_RetrievalFails_SetsCountsToNull()
	{
		// Arrange
		const string queueName = "queue-a";
		QueueEntityProperties queue = EntitiesData.CreateQueueProperties(queueName) with { MessageCounts = new EntityMessageCounts(5, 0, 0) };
		ServiceBusAdministrationClient adminClient = Substitute.For<ServiceBusAdministrationClient>();
		adminClient.GetQueueRuntimePropertiesAsync(queueName, Arg.Any<CancellationToken>())
			.ThrowsAsync(new InvalidOperationException("Management endpoint unavailable."));
		await using var connection = CreateConnection([queue], adminClient);

		// Act
		await connection.RefreshEntityMessageCountsAsync(new QueueEntityId(queueName), CancellationToken.None);

		// Assert
		Assert.Null(connection.GetEntityProperties(new QueueEntityId(queueName)).MessageCounts);
	}

	[Fact]
	public async Task ServiceBusConnection_RefreshEntityMessageCountsAsync_ManagementUnavailable_SetsCountsToNull()
	{
		// Arrange
		const string queueName = "queue-a";
		QueueEntityProperties queue = EntitiesData.CreateQueueProperties(queueName) with { MessageCounts = new EntityMessageCounts(5, 0, 0) };
		await using var connection = CreateConnection(queue);

		// Act
		await connection.RefreshEntityMessageCountsAsync(new QueueEntityId(queueName), CancellationToken.None);

		// Assert
		Assert.Null(connection.GetEntityProperties(new QueueEntityId(queueName)).MessageCounts);
	}

	[Theory]
	[InlineData("duplicate")]
	[InlineData(null)]
	public async Task ServiceBusConnection_DropDeadLetterMessagesAsync_SequenceNumberMatchesDuplicateOrNullIds_CompletesOnlySelectedMessage(string? messageId)
	{
		// Arrange
		const string queueName = "queue-a";
		ServiceBusClient client = Substitute.For<ServiceBusClient>();
		ServiceBusReceiver receiver = Substitute.For<ServiceBusReceiver>();
		ServiceBusReceivedMessage first = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: messageId, sequenceNumber: 1, body: BinaryData.FromString("first"));
		ServiceBusReceivedMessage second = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: messageId, sequenceNumber: 2, body: BinaryData.FromString("second"));
		IReadOnlyList<ServiceBusReceivedMessage> batch = [first, second];
		IReadOnlyCollection<string>? messageIds = messageId is null ? null : [messageId];
		client.CreateReceiver(queueName, Arg.Any<ServiceBusReceiverOptions>()).Returns(receiver);
		receiver.ReceiveMessagesAsync(10, Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>()).Returns(batch);
		await using var connection = CreateConnection(client, EntitiesData.CreateQueueProperties(queueName));

		// Act
		DeadLetterOperationResult result = await connection.DropDeadLetterMessagesAsync(new QueueEntityId(queueName), messageIds, 2, null, CancellationToken.None);

		// Assert
		Assert.Equal(new DeadLetterOperationResult(true, 1, 0, null), result);
		await receiver.Received(1).CompleteMessageAsync(second, Arg.Any<CancellationToken>());
		await receiver.DidNotReceive().CompleteMessageAsync(first, Arg.Any<CancellationToken>());
	}

	[Theory]
	[InlineData("duplicate")]
	[InlineData(null)]
	public async Task ServiceBusConnection_RepublishDeadLetterMessagesAsync_SequenceNumberMatchesDuplicateOrNullIds_RepublishesOnlySelectedMessage(string? messageId)
	{
		// Arrange
		const string queueName = "queue-a";
		ServiceBusClient client = Substitute.For<ServiceBusClient>();
		ServiceBusReceiver receiver = Substitute.For<ServiceBusReceiver>();
		ServiceBusSender sender = Substitute.For<ServiceBusSender>();
		ServiceBusReceivedMessage first = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: messageId, sequenceNumber: 1, body: BinaryData.FromString("first"));
		ServiceBusReceivedMessage second = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: messageId, sequenceNumber: 2, body: BinaryData.FromString("second"));
		IReadOnlyList<ServiceBusReceivedMessage> batch = [first, second];
		IReadOnlyCollection<string>? messageIds = messageId is null ? null : [messageId];
		client.CreateReceiver(queueName, Arg.Any<ServiceBusReceiverOptions>()).Returns(receiver);
		client.CreateSender(queueName).Returns(sender);
		receiver.ReceiveMessagesAsync(10, Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>()).Returns(batch);
		await using var connection = CreateConnection(client, EntitiesData.CreateQueueProperties(queueName));

		// Act
		DeadLetterOperationResult result = await connection.RepublishDeadLetterMessagesAsync(new QueueEntityId(queueName), messageIds, 2, RepublishMessageIdStrategy.KeepOriginal, null, null, CancellationToken.None);

		// Assert
		Assert.Equal(new DeadLetterOperationResult(true, 1, 0, null), result);
		await sender.Received(1).SendMessageAsync(Arg.Is<ServiceBusMessage>(message => message.Body.ToString() == "second"), Arg.Any<CancellationToken>());
		await receiver.Received(1).CompleteMessageAsync(second, Arg.Any<CancellationToken>());
		await receiver.DidNotReceive().CompleteMessageAsync(first, Arg.Any<CancellationToken>());
	}

	[Fact]
	public async Task ServiceBusConnection_DropDeadLetterMessagesAsync_SequenceTargetInLaterBatch_ScansUntilSelectedMessage()
	{
		// Arrange
		const string queueName = "queue-a";
		ServiceBusClient client = Substitute.For<ServiceBusClient>();
		ServiceBusReceiver receiver = Substitute.For<ServiceBusReceiver>();
		ServiceBusReceivedMessage first = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "duplicate", sequenceNumber: 1);
		ServiceBusReceivedMessage second = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "duplicate", sequenceNumber: 2);
		IReadOnlyList<ServiceBusReceivedMessage> firstBatch = [first];
		IReadOnlyList<ServiceBusReceivedMessage> secondBatch = [second];
		client.CreateReceiver(queueName, Arg.Any<ServiceBusReceiverOptions>()).Returns(receiver);
		receiver.ReceiveMessagesAsync(10, Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>()).Returns(firstBatch, secondBatch);
		await using var connection = CreateConnection(client, EntitiesData.CreateQueueProperties(queueName));

		// Act
		DeadLetterOperationResult result = await connection.DropDeadLetterMessagesAsync(new QueueEntityId(queueName), ["duplicate"], 2, null, CancellationToken.None);

		// Assert
		Assert.Equal(new DeadLetterOperationResult(true, 1, 0, null), result);
		await receiver.Received(1).CompleteMessageAsync(second, Arg.Any<CancellationToken>());
		await receiver.DidNotReceive().CompleteMessageAsync(first, Arg.Any<CancellationToken>());
		await receiver.Received(1).AbandonMessageAsync(first, propertiesToModify: null, Arg.Any<CancellationToken>());
	}

	[Fact]
	public async Task ServiceBusConnection_DropDeadLetterMessagesAsync_SequenceTargetNotFound_ReleasesNonmatchesAndReportsNotFound()
	{
		// Arrange
		const string queueName = "queue-a";
		ServiceBusClient client = Substitute.For<ServiceBusClient>();
		ServiceBusReceiver receiver = Substitute.For<ServiceBusReceiver>();
		ServiceBusReceivedMessage message = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "duplicate", sequenceNumber: 1);
		IReadOnlyList<ServiceBusReceivedMessage> nonmatchingBatch = [message];
		IReadOnlyList<ServiceBusReceivedMessage> emptyBatch = [];
		client.CreateReceiver(queueName, Arg.Any<ServiceBusReceiverOptions>()).Returns(receiver);
		receiver.ReceiveMessagesAsync(10, Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>()).Returns(nonmatchingBatch, emptyBatch);
		await using var connection = CreateConnection(client, EntitiesData.CreateQueueProperties(queueName));

		// Act
		DeadLetterOperationResult result = await connection.DropDeadLetterMessagesAsync(new QueueEntityId(queueName), ["duplicate"], 2, null, CancellationToken.None);

		// Assert
		Assert.False(result.Succeeded);
		Assert.Equal(0, result.AffectedCount);
		Assert.Contains("sequence number 2 was not found", result.Detail);
		await receiver.Received(1).AbandonMessageAsync(message, propertiesToModify: null, Arg.Any<CancellationToken>());
	}

	[Fact]
	public async Task ServiceBusConnection_DropDeadLetterMessagesAsync_SelectedSequencesSpanningBatches_CompletesOnlyRequestedSequences()
	{
		// Arrange
		const string queueName = "queue-a";
		ServiceBusClient client = Substitute.For<ServiceBusClient>();
		ServiceBusReceiver receiver = Substitute.For<ServiceBusReceiver>();
		ServiceBusReceivedMessage[] messages = [
			ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "duplicate", sequenceNumber: 1),
			ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "duplicate", sequenceNumber: 2),
			ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: null, sequenceNumber: 3),
			ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "duplicate", sequenceNumber: 4),
			ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: null, sequenceNumber: 5),
			ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "other", sequenceNumber: 6),
			ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: null, sequenceNumber: 7),
			ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "duplicate", sequenceNumber: 8),
			ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: null, sequenceNumber: 9),
			ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "duplicate", sequenceNumber: 10),
			ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "duplicate", sequenceNumber: 11),
			ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: null, sequenceNumber: 12)
		];
		IReadOnlyList<ServiceBusReceivedMessage> firstBatch = messages[..10];
		IReadOnlyList<ServiceBusReceivedMessage> secondBatch = messages[10..];
		IReadOnlyCollection<long> sequenceNumbers = [2, 2, 12];
		client.CreateReceiver(queueName, Arg.Any<ServiceBusReceiverOptions>()).Returns(receiver);
		receiver.ReceiveMessagesAsync(10, Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>()).Returns(firstBatch, secondBatch);
		await using var connection = CreateConnection(client, EntitiesData.CreateQueueProperties(queueName));

		// Act
		DeadLetterOperationResult result = await connection.DropDeadLetterMessagesAsync(new QueueEntityId(queueName), sequenceNumbers, CancellationToken.None);

		// Assert
		Assert.Equal(new DeadLetterOperationResult(true, 2, 0, null), result);
		await receiver.Received(2).ReceiveMessagesAsync(10, Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>());
		for (int index = 0; index < messages.Length; index++) {
			if (index is 1 or 11)
				await receiver.Received(1).CompleteMessageAsync(messages[index], Arg.Any<CancellationToken>());
			else
				await receiver.Received(1).AbandonMessageAsync(messages[index], propertiesToModify: null, Arg.Any<CancellationToken>());
		}
	}

	[Fact]
	public async Task ServiceBusConnection_RepublishDeadLetterMessagesAsync_SelectedSequencesWithDuplicateAndNullIds_RepublishesOnlyRequestedSequences()
	{
		// Arrange
		const string queueName = "queue-a";
		ServiceBusClient client = Substitute.For<ServiceBusClient>();
		ServiceBusReceiver receiver = Substitute.For<ServiceBusReceiver>();
		ServiceBusSender sender = Substitute.For<ServiceBusSender>();
		ServiceBusReceivedMessage first = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "duplicate", sequenceNumber: 1, body: BinaryData.FromString("unselected-duplicate"));
		ServiceBusReceivedMessage second = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "duplicate", sequenceNumber: 2, body: BinaryData.FromString("selected-duplicate"));
		ServiceBusReceivedMessage third = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: null, sequenceNumber: 3, body: BinaryData.FromString("unselected-null"));
		ServiceBusReceivedMessage fourth = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: null, sequenceNumber: 4, body: BinaryData.FromString("selected-null"));
		IReadOnlyList<ServiceBusReceivedMessage> batch = [first, second, third, fourth];
		IReadOnlyCollection<long> sequenceNumbers = [2, 4];
		List<ServiceBusMessage> sentMessages = [];
		client.CreateReceiver(queueName, Arg.Any<ServiceBusReceiverOptions>()).Returns(receiver);
		client.CreateSender(queueName).Returns(sender);
		receiver.ReceiveMessagesAsync(10, Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>()).Returns(batch);
		sender.SendMessageAsync(Arg.Any<ServiceBusMessage>(), Arg.Any<CancellationToken>()).Returns(callInfo => {
			sentMessages.Add(callInfo.Arg<ServiceBusMessage>());
			return Task.CompletedTask;
		});
		await using var connection = CreateConnection(client, EntitiesData.CreateQueueProperties(queueName));

		// Act
		DeadLetterOperationResult result = await connection.RepublishDeadLetterMessagesAsync(new QueueEntityId(queueName), sequenceNumbers, RepublishMessageIdStrategy.GuidV7, CancellationToken.None);

		// Assert
		Assert.Equal(new DeadLetterOperationResult(true, 2, 0, null), result);
		string[] expectedBodies = ["selected-duplicate", "selected-null"];
		Assert.Equal(expectedBodies, sentMessages.Select(message => message.Body.ToString()));
		Assert.All(sentMessages, message => Assert.False(string.IsNullOrWhiteSpace(message.MessageId)));
		Assert.NotEqual(sentMessages[0].MessageId, sentMessages[1].MessageId);
		await receiver.Received(1).CompleteMessageAsync(second, Arg.Any<CancellationToken>());
		await receiver.Received(1).CompleteMessageAsync(fourth, Arg.Any<CancellationToken>());
		await receiver.Received(1).AbandonMessageAsync(first, propertiesToModify: null, Arg.Any<CancellationToken>());
		await receiver.Received(1).AbandonMessageAsync(third, propertiesToModify: null, Arg.Any<CancellationToken>());
	}

	[Fact]
	public async Task ServiceBusConnection_DropDeadLetterMessagesAsync_SelectedSequencesMissing_DoesNotProcessReplacementMessages()
	{
		// Arrange
		const string queueName = "queue-a";
		ServiceBusClient client = Substitute.For<ServiceBusClient>();
		ServiceBusReceiver receiver = Substitute.For<ServiceBusReceiver>();
		ServiceBusReceivedMessage earlierMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "duplicate", sequenceNumber: 1);
		ServiceBusReceivedMessage replacementMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "duplicate", sequenceNumber: 3);
		IReadOnlyList<ServiceBusReceivedMessage> firstBatch = [earlierMessage];
		IReadOnlyList<ServiceBusReceivedMessage> replacementBatch = [replacementMessage];
		IReadOnlyList<ServiceBusReceivedMessage> emptyBatch = [];
		IReadOnlyCollection<long> sequenceNumbers = [2, 999];
		client.CreateReceiver(queueName, Arg.Any<ServiceBusReceiverOptions>()).Returns(receiver);
		receiver.ReceiveMessagesAsync(10, Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>()).Returns(firstBatch, replacementBatch, emptyBatch);
		await using var connection = CreateConnection(client, EntitiesData.CreateQueueProperties(queueName));

		// Act
		DeadLetterOperationResult result = await connection.DropDeadLetterMessagesAsync(new QueueEntityId(queueName), sequenceNumbers, CancellationToken.None);

		// Assert
		Assert.False(result.Succeeded);
		Assert.Equal(0, result.AffectedCount);
		Assert.Equal(0, result.FailedCount);
		Assert.Contains("2, 999", result.Detail);
		await receiver.DidNotReceive().CompleteMessageAsync(Arg.Any<ServiceBusReceivedMessage>(), Arg.Any<CancellationToken>());
		await receiver.Received(1).AbandonMessageAsync(earlierMessage, propertiesToModify: null, Arg.Any<CancellationToken>());
		await receiver.Received(1).AbandonMessageAsync(replacementMessage, propertiesToModify: null, Arg.Any<CancellationToken>());
	}

	[Fact]
	public async Task ServiceBusConnection_DropDeadLetterMessagesAsync_LegacyMessageIdRequest_CompletesEveryMatchAcrossUnrelatedBatches()
	{
		// Arrange
		const string queueName = "queue-a";
		ServiceBusClient client = Substitute.For<ServiceBusClient>();
		ServiceBusReceiver receiver = Substitute.For<ServiceBusReceiver>();
		ServiceBusReceivedMessage unrelated = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "unrelated", sequenceNumber: 1);
		ServiceBusReceivedMessage first = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "duplicate", sequenceNumber: 2);
		ServiceBusReceivedMessage second = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "duplicate", sequenceNumber: 3);
		client.CreateReceiver(queueName, Arg.Any<ServiceBusReceiverOptions>()).Returns(receiver);
		receiver.ReceiveMessagesAsync(10, Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>()).Returns([unrelated], [first], [second], []);
		await using var connection = CreateConnection(client, EntitiesData.CreateQueueProperties(queueName));

		// Act
		DeadLetterOperationResult result = await connection.DropDeadLetterMessagesAsync(new QueueEntityId(queueName), ["duplicate"], null, null, CancellationToken.None);

		// Assert
		Assert.Equal(new DeadLetterOperationResult(true, 2, 0, null), result);
		await receiver.Received(1).CompleteMessageAsync(first, Arg.Any<CancellationToken>());
		await receiver.Received(1).CompleteMessageAsync(second, Arg.Any<CancellationToken>());
		await receiver.Received(1).AbandonMessageAsync(unrelated, propertiesToModify: null, Arg.Any<CancellationToken>());
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ServiceBusConnection_DropDeadLetterMessagesAsync_SequenceSearchLimit_ReportsPartialResultsAndReleasesLocks(bool selectMultiple)
	{
		// Arrange
		const string queueName = "queue-a";
		ServiceBusClient client = Substitute.For<ServiceBusClient>();
		ServiceBusReceiver receiver = Substitute.For<ServiceBusReceiver>();
		client.CreateReceiver(queueName, Arg.Any<ServiceBusReceiverOptions>()).Returns(receiver);
		int nextSequence = 1;
		receiver.ReceiveMessagesAsync(10, Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>()).Returns(_ => {
			IReadOnlyList<ServiceBusReceivedMessage> messages = [.. Enumerable.Range(nextSequence, 10)
				.Select(sequence => ServiceBusModelFactory.ServiceBusReceivedMessage(sequenceNumber: sequence))];
			nextSequence += 10;
			return messages;
		});
		await using var connection = CreateConnection(client, EntitiesData.CreateQueueProperties(queueName));

		// Act
		DeadLetterOperationResult result = selectMultiple
			? await connection.DropDeadLetterMessagesAsync(new QueueEntityId(queueName), [1, 1001], CancellationToken.None)
			: await connection.DropDeadLetterMessagesAsync(new QueueEntityId(queueName), null, 1001, null, CancellationToken.None);

		// Assert
		Assert.False(result.Succeeded);
		Assert.Equal(selectMultiple ? 1 : 0, result.AffectedCount);
		Assert.Equal(0, result.FailedCount);
		Assert.Contains("search stopped after inspecting 1000 messages", result.Detail);
		Assert.Contains("1001", result.Detail);
		await receiver.Received(100).ReceiveMessagesAsync(10, Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>());
		await receiver.Received(selectMultiple ? 999 : 1000).AbandonMessageAsync(Arg.Any<ServiceBusReceivedMessage>(), propertiesToModify: null, Arg.Any<CancellationToken>());
	}

	[Fact]
	public async Task ServiceBusConnection_DropDeadLetterMessagesAsync_SearchCancelled_ReleasesPreviouslyReceivedLocks()
	{
		// Arrange
		const string queueName = "queue-a";
		using var cancellation = new CancellationTokenSource();
		ServiceBusClient client = Substitute.For<ServiceBusClient>();
		ServiceBusReceiver receiver = Substitute.For<ServiceBusReceiver>();
		ServiceBusReceivedMessage first = ServiceBusModelFactory.ServiceBusReceivedMessage(sequenceNumber: 1);
		ServiceBusReceivedMessage second = ServiceBusModelFactory.ServiceBusReceivedMessage(sequenceNumber: 2);
		client.CreateReceiver(queueName, Arg.Any<ServiceBusReceiverOptions>()).Returns(receiver);
		receiver.ReceiveMessagesAsync(10, Arg.Any<TimeSpan?>(), cancellation.Token).Returns(
			_ => Task.FromResult<IReadOnlyList<ServiceBusReceivedMessage>>([first]),
			_ => Task.FromResult<IReadOnlyList<ServiceBusReceivedMessage>>([second]),
			_ => {
				cancellation.Cancel();
				return Task.FromCanceled<IReadOnlyList<ServiceBusReceivedMessage>>(cancellation.Token);
			});
		await using var connection = CreateConnection(client, EntitiesData.CreateQueueProperties(queueName));

		// Act
		Task<DeadLetterOperationResult> operation = connection.DropDeadLetterMessagesAsync(new QueueEntityId(queueName), [99], cancellation.Token);

		// Assert
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
		await receiver.Received(2).AbandonMessageAsync(Arg.Any<ServiceBusReceivedMessage>(), propertiesToModify: null, Arg.Is<CancellationToken>(token => !token.IsCancellationRequested));
	}

	[Fact]
	public async Task ServiceBusConnection_RepublishDeadLetterMessagesAsync_SettlementFailsAfterSend_ReportsUncertaintyAndStops()
	{
		// Arrange
		const string queueName = "queue-a";
		ServiceBusClient client = Substitute.For<ServiceBusClient>();
		ServiceBusReceiver receiver = Substitute.For<ServiceBusReceiver>();
		ServiceBusSender sender = Substitute.For<ServiceBusSender>();
		ServiceBusReceivedMessage first = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "duplicate", sequenceNumber: 1, body: BinaryData.FromString("first"));
		ServiceBusReceivedMessage second = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "duplicate", sequenceNumber: 2, body: BinaryData.FromString("second"));
		ServiceBusReceivedMessage third = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "duplicate", sequenceNumber: 3, body: BinaryData.FromString("third"));
		IReadOnlyList<ServiceBusReceivedMessage> batch = [first, second, third];
		client.CreateReceiver(queueName, Arg.Any<ServiceBusReceiverOptions>()).Returns(receiver);
		client.CreateSender(queueName).Returns(sender);
		receiver.ReceiveMessagesAsync(10, Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>()).Returns(batch);
		receiver.CompleteMessageAsync(second, Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("Lock lost."));
		await using var connection = CreateConnection(client, EntitiesData.CreateQueueProperties(queueName));

		// Act
		DeadLetterOperationResult result = await connection.RepublishDeadLetterMessagesAsync(new QueueEntityId(queueName), null, null, RepublishMessageIdStrategy.Guid, null, null, CancellationToken.None);

		// Assert
		Assert.False(result.Succeeded);
		Assert.Equal(1, result.AffectedCount);
		Assert.Equal(1, result.FailedCount);
		Assert.Contains("The copy was sent, but removal of the original could not be confirmed.", result.Detail);
		Assert.Contains("sequence 2", result.Detail);
		await sender.Received(2).SendMessageAsync(Arg.Any<ServiceBusMessage>(), Arg.Any<CancellationToken>());
		await sender.Received(1).SendMessageAsync(Arg.Is<ServiceBusMessage>(message => message.Body.ToString() == "second"), Arg.Any<CancellationToken>());
		await receiver.Received(1).AbandonMessageAsync(second, propertiesToModify: null, Arg.Any<CancellationToken>());
		await receiver.Received(1).AbandonMessageAsync(third, propertiesToModify: null, Arg.Any<CancellationToken>());
	}

	[Fact]
	public async Task ServiceBusConnection_DropDeadLetterMessagesAsync_BulkRequestWithoutSequenceNumber_HonorsMessageBound()
	{
		// Arrange
		const string queueName = "queue-a";
		ServiceBusClient client = Substitute.For<ServiceBusClient>();
		ServiceBusReceiver receiver = Substitute.For<ServiceBusReceiver>();
		ServiceBusReceivedMessage first = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "first", sequenceNumber: 1);
		ServiceBusReceivedMessage second = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "second", sequenceNumber: 2);
		IReadOnlyList<ServiceBusReceivedMessage> batch = [first, second];
		client.CreateReceiver(queueName, Arg.Any<ServiceBusReceiverOptions>()).Returns(receiver);
		receiver.ReceiveMessagesAsync(10, Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>()).Returns(batch);
		await using var connection = CreateConnection(client, EntitiesData.CreateQueueProperties(queueName));

		// Act
		DeadLetterOperationResult result = await connection.DropDeadLetterMessagesAsync(new QueueEntityId(queueName), null, null, 1, CancellationToken.None);

		// Assert
		Assert.Equal(new DeadLetterOperationResult(true, 1, 0, null), result);
		await receiver.Received(1).CompleteMessageAsync(first, Arg.Any<CancellationToken>());
		await receiver.DidNotReceive().CompleteMessageAsync(second, Arg.Any<CancellationToken>());
	}

	[Fact]
	public async Task ServiceBusConnection_DropDeadLetterMessagesAsync_SequenceTargetFails_DoesNotAlsoReportNotFound()
	{
		// Arrange
		const string queueName = "queue-a";
		ServiceBusClient client = Substitute.For<ServiceBusClient>();
		ServiceBusReceiver receiver = Substitute.For<ServiceBusReceiver>();
		ServiceBusReceivedMessage message = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "duplicate", sequenceNumber: 2, body: BinaryData.FromString("second"));
		IReadOnlyList<ServiceBusReceivedMessage> batch = [message];
		client.CreateReceiver(queueName, Arg.Any<ServiceBusReceiverOptions>()).Returns(receiver);
		receiver.ReceiveMessagesAsync(10, Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>()).Returns(batch);
		receiver.CompleteMessageAsync(message, Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("Lock lost."));
		await using var connection = CreateConnection(client, EntitiesData.CreateQueueProperties(queueName));

		// Act
		DeadLetterOperationResult result = await connection.DropDeadLetterMessagesAsync(new QueueEntityId(queueName), ["duplicate"], 2, null, CancellationToken.None);

		// Assert
		Assert.False(result.Succeeded);
		Assert.Equal(1, result.FailedCount);
		Assert.Contains("could not be dropped", result.Detail);
		Assert.DoesNotContain("not found", result.Detail);
	}

	private static TopicEntityProperties CreateTopicProperties(string name)
		=> new(name, TimeSpan.FromDays(1), false, TimeSpan.FromMinutes(10), true, false, TimeSpan.FromDays(30));

	private static SubscriptionEntityProperties CreateSubscriptionProperties(string name, string topicName)
		=> new(name, topicName, false, TimeSpan.FromMinutes(1), 10, TimeSpan.FromDays(1), false, true, TimeSpan.FromDays(30), []);

	private static ServiceBusConnection CreateConnection(ServiceBusClient client, params EntityProperties[] entities)
		=> new(client, null, "localhost", availableEntities: entities);

	private static ServiceBusConnection CreateConnection(EntityProperties[] entities, ServiceBusAdministrationClient adminClient)
		=> new(
			new ServiceBusClient("Endpoint=sb://localhost/;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;"),
			adminClient,
			"localhost",
			availableEntities: entities);

	private sealed class TestAsyncPageable<T>(IReadOnlyList<T> items) : AsyncPageable<T> where T : notnull
	{
		private readonly IReadOnlyList<T> _items = items;

		public override async IAsyncEnumerable<Page<T>> AsPages(string? continuationToken = null, int? pageSizeHint = null)
		{
			await Task.CompletedTask;
			yield return Page<T>.FromValues(_items, null, Substitute.For<Response>());
		}
	}

	private static ServiceBusConnection CreateConnection(params EntityProperties[] entities)
		=> new(
			new ServiceBusClient("Endpoint=sb://localhost/;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;"),
			null,
			"localhost",
			availableEntities: entities);
}
