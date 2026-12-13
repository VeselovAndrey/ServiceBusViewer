namespace ServiceBusViewer.Api.Converters;

using System.Globalization;
using ServiceBusViewer.Api.Models;
using BusinessConnectionSettings = ServiceBusViewer.Business.Viewer.Contracts.ConnectionSettings;
using BusinessConnectionSnapshot = ServiceBusViewer.Business.Viewer.Contracts.ViewerConnectionSnapshot;
using BusinessViewerState = ServiceBusViewer.Business.Viewer.Contracts.ViewerState;
using BusinessEntityId = ServiceBusViewer.Business.Viewer.Contracts.ServiceBus.EntityId;
using BusinessReceivedMessage = ServiceBusViewer.Business.Viewer.Contracts.ServiceBus.ReceivedMessage;
using BusinessReceivedMessageState = ServiceBusViewer.Business.Viewer.Contracts.ServiceBus.ReceivedMessageState;
using BusinessEntityMessageCounts = ServiceBusViewer.Business.Viewer.Contracts.ServiceBus.EntityMessageCounts;
using EntityProperties = ServiceBusViewer.Business.Viewer.Contracts.ServiceBus.EntityProperties;
using QueueEntityId = ServiceBusViewer.Business.Viewer.Contracts.ServiceBus.QueueEntityId;
using QueueEntityProperties = ServiceBusViewer.Business.Viewer.Contracts.ServiceBus.QueueEntityProperties;
using SubscriptionEntityId = ServiceBusViewer.Business.Viewer.Contracts.ServiceBus.SubscriptionEntityId;
using SubscriptionEntityProperties = ServiceBusViewer.Business.Viewer.Contracts.ServiceBus.SubscriptionEntityProperties;
using TopicEntityId = ServiceBusViewer.Business.Viewer.Contracts.ServiceBus.TopicEntityId;
using TopicEntityProperties = ServiceBusViewer.Business.Viewer.Contracts.ServiceBus.TopicEntityProperties;

/// <summary>Maps business-contract models to API response models.</summary>
internal static class BusinessModelMapping
{
	/// <summary>Maps business-contract connection settings to an API response model.</summary>
	internal static ConnectionSettings ToApiModel(this BusinessConnectionSettings settings)
		=> new(settings.ConnectionString, settings.EmulatorManagementConnectionString, settings.QueueOrTopicName, settings.SubscriptionName);

	/// <summary>
	/// Maps the business-contract connection snapshot's outward-facing connection settings, returning a value only when the session's current settings match the
	/// application-configured settings 1:1.
	/// </summary>
	internal static ConnectionSettings? ToConnectionApiModel(this BusinessConnectionSnapshot snapshot)
		=> snapshot.IsPreconfiguredConnection ? snapshot.Connection.ToApiModel() : null;

	/// <summary>Maps business-contract entity identifier to an API response model.</summary>
	internal static EntityId ToApiModel(this BusinessEntityId entity)
		=> entity switch {
			QueueEntityId queue => new EntityId("Queue", queue.Name, null),
			TopicEntityId topic => new EntityId("Topic", topic.Name, null),
			SubscriptionEntityId subscription => new EntityId("Subscription", subscription.Name, subscription.TopicName)
		};

	/// <summary>Maps business-contract entity properties to an available-entity API response model, including message counts.</summary>
	internal static AvailableEntity ToApiModel(this EntityProperties entity)
	{
		EntityId id = entity switch {
			QueueEntityProperties queue => new EntityId("Queue", queue.Name, null),
			TopicEntityProperties => new EntityId("Topic", entity.Name, null),
			SubscriptionEntityProperties subscription => new EntityId("Subscription", subscription.Name, subscription.TopicName),
		};

		return new AvailableEntity(id.Type, id.Name, id.TopicName, entity.MessageCounts?.ToApiModel());
	}

	/// <summary>Maps business-contract entity message counts to an API response model.</summary>
	internal static EntityMessageCounts ToApiModel(this BusinessEntityMessageCounts counts)
		=> new(counts.ActiveMessageCount, counts.ScheduledMessageCount, counts.DeadLetterMessageCount);

	/// <summary>Maps a business-contract received message to an API response model.</summary>
	internal static ReceivedMessage ToApiModel(this BusinessReceivedMessage message)
		=> new(
			message.Body,
			new ReceivedMessageProperties(
				message.Properties.MessageId,
				message.Properties.SequenceNumber.ToString(CultureInfo.InvariantCulture),
				message.Properties.PartitionKey,
				message.Properties.SessionId,
				message.Properties.CorrelationId,
				message.Properties.ContentType,
				message.Properties.DeliveryCount,
				message.Properties.EnqueuedTimeUtc.ToString("O", CultureInfo.InvariantCulture),
				message.Properties.ScheduledEnqueueTime?.ToString("O", CultureInfo.InvariantCulture),
				message.Properties.TimeToLive?.ToString("c", CultureInfo.InvariantCulture),
				message.Properties.To,
				message.Properties.ReplyTo,
				message.Properties.Subject,
				message.Properties.DeadLetterReason,
				message.Properties.DeadLetterSource,
				message.Properties.DeadLetterErrorDescription,
				message.Properties.State switch {
					BusinessReceivedMessageState.Active => ReceivedMessageState.Active,
					BusinessReceivedMessageState.Deferred => ReceivedMessageState.Deferred,
					BusinessReceivedMessageState.Scheduled => ReceivedMessageState.Scheduled,
					_ => throw new ArgumentOutOfRangeException(nameof(message), message.Properties.State, "Unknown received message state.")
				}),

			message.ApplicationProperties.ToDictionary(
				pair => pair.Key,
				pair => new ReceivedMessageApplicationProperty(ResponseMapping.NormalizeObjectValue(pair.Value) ?? string.Empty, ResponseMapping.GetApplicationPropertyType(pair.Value))),
			message.LockedUntilUtc);

	/// <summary>Maps business-contract viewer state to an API response model.</summary>
	internal static ViewerState ToApiModel(this BusinessViewerState state)
	{
		SelectedEntityView? selectedEntity = state.EntityName is { } entityName
			? new SelectedEntityView(
				entityName,
				state.TopicName,
				state.RequiresSession,
				[.. state.Messages.Select(message => message.ToApiModel())],
				state.HasMoreMessages,
				state.DisplayedMessage?.ToApiModel(),
				state.ReceiveSessionId,
				state.TotalMessageCount)
			: null;

		return new ViewerState(
			state.ServiceBusHostName,
			state.IsManagementApiAvailable,
			[.. state.AvailableEntities.Select(entity => entity.ToApiModel())],
			state.SendResultMessage,
			state.UsesDevelopmentEmulator,
			selectedEntity);
	}
}
