export type EntityType = 'Queue' | 'Topic' | 'Subscription';

export interface ConnectionSettingsDto {
	connectionString: string;
	emulatorManagementConnectionString: string | null;
	queueOrTopicName: string | null;
	subscriptionName: string | null;
}

export interface EntityIdDto {
	type: EntityType;
	name: string;
	topicName: string | null;
}

export interface EntityMessageCountsDto {
	activeMessageCount: number;
	scheduledMessageCount: number;
	deadLetterMessageCount: number;
}

export interface AvailableEntityDto {
	type: EntityType;
	name: string;
	topicName: string | null;
	messageCounts: EntityMessageCountsDto | null;
}

export interface ReceivedMessagePropertiesDto {
	messageId: string | null;
	sequenceNumber: string;
	partitionKey: string | null;
	sessionId: string | null;
	correlationId: string | null;
	contentType: string | null;
	deliveryCount: number;
	enqueuedTimeUtc: string;
	scheduledEnqueueTime: string | null;
	timeToLive: string | null;
	to: string | null;
	replyTo: string | null;
	subject: string | null;
	deadLetterReason: string | null;
	deadLetterSource: string | null;
	deadLetterErrorDescription: string | null;
	state: 'active' | 'deferred' | 'scheduled';
}

export interface ReceivedMessageApplicationPropertyDto {
	value: unknown;
	type: ApplicationPropertyType;
}

export interface ReceivedMessageDto {
	body: string;
	properties: ReceivedMessagePropertiesDto;
	applicationProperties: Record<string, ReceivedMessageApplicationPropertyDto> | null;
	lockedUntilUtc?: string | null;
}

export interface SelectedEntityView {
	entityName: string;
	topicName: string | null;
	requiresSession: boolean;
	messages: ReceivedMessageDto[];
	hasMoreMessages: boolean;
	displayedMessage: ReceivedMessageDto | null;
	receiveSessionId: string | null;
	totalMessageCount: number | null;
}

export interface ViewerState {
	serviceBusHostName: string;
	isManagementApiAvailable: boolean;
	availableEntities: AvailableEntityDto[];
	sendResultMessage: string | null;
	usesDevelopmentEmulator: boolean;
	selectedEntity: SelectedEntityView | null;
}

export interface SessionStateDto {
	applicationVersion: string;
	isRunningInContainer: boolean;
	showEmulatorConnectHint: boolean;
	connection: ConnectionSettingsDto | null;
	viewer: ViewerState | null;
	isConnected: boolean;
	entityCountAutoRefreshEnabled: boolean;
}

export interface ConnectRequestDto {
	connectionString: string;
	emulatorManagementConnectionString: string | null;
	queueOrTopicName: string | null;
	subscriptionName: string | null;
	peekMessageCount: number;
}

export interface UpdatePeekMessageCountRequestDto {
	peekMessageCount: number;
}

export type MessageReceiveMode = 'receiveAndDelete' | 'peekLock';

export interface ReceiveRequestDto {
	receiveSessionId: string | null;
	receiveMode?: MessageReceiveMode;
}

export type SettleAction = 'complete' | 'abandon' | 'deadLetter';

export type ApplicationPropertyType =
	| 'String'
	| 'Bool'
	| 'Byte'
	| 'ByteArray'
	| 'SByte'
	| 'Short'
	| 'UShort'
	| 'Int'
	| 'UInt'
	| 'Long'
	| 'ULong'
	| 'Float'
	| 'Double'
	| 'Decimal'
	| 'Char'
	| 'Guid'
	| 'DateTime'
	| 'DateTimeOffset'
	| 'TimeSpan'
	| 'Null'
	| 'Unknown';

export interface ApplicationPropertyInputDto {
	key: string;
	type: ApplicationPropertyType;
	value: string;
}

export interface SendMessagePropertiesDto {
	messageId: string;
	sessionId: string;
	correlationId: string;
	contentType: string;
	scheduledEnqueueTime: string | null;
	timeToLive: string;
	to: string;
	replyTo: string;
	subject: string;
	partitionKey: string;
}

export interface SendMessageRequestDto {
	sendMessageBody: string;
	sendMessageProperties: SendMessagePropertiesDto;
	sendMessageApplicationProperties: ApplicationPropertyInputDto[];
}

export interface EntityDetailsDto {
	serviceBusHostName: string;
	isManagementApiAvailable: boolean;
	availableEntities: AvailableEntityDto[];
	type: EntityType;
	name: string;
	topicName: string | null;
	properties: EntityPropertiesDto | null;
}

export interface QueueEntityPropertiesDto {
	name: string;
	lockDuration: string;
	maxDeliveryCount: number;
	defaultMessageTimeToLive: string;
	requiresDuplicateDetection: boolean;
	duplicateDetectionHistoryTimeWindow: string;
	deadLetteringOnMessageExpiration: boolean;
	enableBatchedOperations: boolean;
	requiresSession: boolean;
	enablePartitioning: boolean;
	autoDeleteOnIdle: string;
}

export interface TopicEntityPropertiesDto {
	name: string;
	defaultMessageTimeToLive: string;
	requiresDuplicateDetection: boolean;
	duplicateDetectionHistoryTimeWindow: string;
	enableBatchedOperations: boolean;
	enablePartitioning: boolean;
	autoDeleteOnIdle: string;
}

export interface SqlSubscriptionRuleDto {
	kind: 'Sql';
	name: string;
	sqlExpression: string;
	actionExpression: string | null;
}

export interface CorrelationSubscriptionRuleDto {
	kind: 'Correlation';
	name: string;
	correlationId: string | null;
	messageId: string | null;
	to: string | null;
	replyTo: string | null;
	subject: string | null;
	sessionId: string | null;
	replyToSessionId: string | null;
	contentType: string | null;
	applicationProperties: Record<string, unknown>;
	actionExpression: string | null;
}

export interface UnknownSubscriptionRuleDto {
	kind: 'Unknown';
	name: string;
	filterTypeName: string;
	filterExpression: string;
}

export type SubscriptionRuleDto =
	| SqlSubscriptionRuleDto
	| CorrelationSubscriptionRuleDto
	| UnknownSubscriptionRuleDto
	| Record<string, unknown>;

export interface SubscriptionEntityPropertiesDto {
	name: string;
	topicName: string;
	lockDuration: string;
	maxDeliveryCount: number;
	defaultMessageTimeToLive: string;
	deadLetteringOnMessageExpiration: boolean;
	requiresSession: boolean;
	enableBatchedOperations: boolean;
	autoDeleteOnIdle: string;
	rules: SubscriptionRuleDto[];
}

export type EntityPropertiesDto =
	| QueueEntityPropertiesDto
	| TopicEntityPropertiesDto
	| SubscriptionEntityPropertiesDto
	| Record<string, unknown>;

export type RepublishMessageIdStrategy = 'KeepOriginal' | 'AutoGenerate' | 'Guid' | 'GuidV7' | 'Manual';

export interface RepublishDeadLetterRequestDto {
	messageId: string | null;
	sequenceNumber?: string | null;
	strategy: RepublishMessageIdStrategy;
	manualMessageId: string | null;
	maxCount?: number | null;
	sequenceNumbers?: string[] | null;
}

export interface RepublishDeadLetterResponseDto {
	succeeded: boolean;
	affectedCount: number;
	failedCount: number;
	detail: string | null;
}

export interface DropDeadLettersRequestDto {
	messageId: string | null;
	sequenceNumber?: string | null;
	maxCount?: number | null;
	sequenceNumbers?: string[] | null;
}

export interface DropDeadLettersResponseDto {
	succeeded: boolean;
	affectedCount: number;
	failedCount: number;
	detail: string | null;
}
