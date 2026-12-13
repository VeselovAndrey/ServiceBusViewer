import { Fragment, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Navigate, useNavigate } from 'react-router-dom';
import { serviceBusApi } from '../api/serviceBusApi';
import { Alert } from '../components/common/Alert';
import { CopyFullMessageButton } from '../components/common/CopyFullMessageButton';
import { JsonMessageBody } from '../components/common/JsonMessageBody';
import { SaveMessageButton } from '../components/common/SaveMessageButton';
import { EntitySidebar } from '../components/entities/EntitySidebar';
import { AppLayout } from '../components/layout/AppLayout';
import { DropConfirmPrompt, DropSingleConfirmPrompt } from '../components/viewer/DropPrompts';
import { PromptDialogShell, RepublishConfirmPrompt, RepublishManualIdPrompt } from '../components/viewer/RepublishPrompts';
import {
	ActionDropdownMenu,
	RepublishStrategyMenu,
	republishStrategyOptions,
} from '../components/viewer/RepublishStrategyMenu';
import { SendMessageForm } from '../components/viewer/SendMessageForm';
import { PeekMessageCountSelector } from '../components/viewer/PeekMessageCountSelector';
import { usePeekMessageCount } from '../hooks/usePeekMessageCount';
import { useStoredBoolean } from '../hooks/useStoredBoolean';
import { useStoredChoice } from '../hooks/useStoredChoice';
import { cx } from '../lib/cx';
import {
	buildPeekedMessageSummary,
	createMessageRowKey,
	formatDateTime,
	formatDateTimeShort,
	formatNullable,
	formatUnknownValue,
	getEntityKey,
	getViewerEntityMeta,
} from '../lib/formatters';
import { matchesPeekedMessageSearch } from '../lib/messageSearch';
import {
	comparePeekedMessages,
	type PeekedMessageSort,
	type PeekedMessageSortColumn,
} from '../lib/messageSorting';
import { getErrorMessages } from '../lib/problemDetails';
import { useAppState } from '../state/AppStateContext';
import type {
	DropDeadLettersResponseDto,
	EntityIdDto,
	MessageReceiveMode,
	ReceivedMessageApplicationPropertyDto,
	RepublishDeadLetterRequestDto,
	RepublishDeadLetterResponseDto,
	RepublishMessageIdStrategy,
	SendMessageRequestDto,
	SettleAction,
	ViewerState,
} from '../types/serviceBus';

type ViewerAction = 'clear-displayed-message' | 'disconnect' | 'drop' | 'receive' | 'refresh' | 'republish' | 'send' | 'settle' | 'renew-lock' | 'peek-count';
const settlementActions: ReadonlyArray<{ action: SettleAction; label: string; colorClassName: string }> = [
	{
		action: 'complete',
		label: 'Complete',
		colorClassName: 'border-slate-200 bg-white text-slate-700 enabled:hover:bg-slate-100 dark:border-slate-800 dark:bg-slate-900 dark:text-slate-200 dark:enabled:hover:bg-slate-800',
	},
	{
		action: 'abandon',
		label: 'Abandon',
		colorClassName: 'border-amber-200 bg-amber-50 text-amber-900 enabled:hover:bg-amber-100 dark:border-amber-900/70 dark:bg-amber-950/40 dark:text-amber-300 dark:enabled:hover:bg-amber-950/70',
	},
	{
		action: 'deadLetter',
		label: 'Dead-letter',
		colorClassName: 'border-red-200 bg-red-50 text-red-800 enabled:hover:bg-red-100 dark:border-red-900/70 dark:bg-red-950/40 dark:text-red-300 dark:enabled:hover:bg-red-950/70',
	},
];

function SettlementButtons({
	disabled,
	onRefreshLock,
	onSettle,
}: {
	disabled: boolean;
	onRefreshLock?: () => void;
	onSettle: (action: SettleAction) => void;
}) {
	const buttonClassName = 'inline-flex h-8 items-center rounded-lg border px-2.5 text-xs font-medium transition focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-brand-500 disabled:cursor-not-allowed disabled:opacity-50';

	return settlementActions.map(({ action, label, colorClassName }) => (
		<Fragment key={action}>
			<button
				type="button"
				disabled={disabled}
				className={cx(buttonClassName, colorClassName)}
				onClick={() => onSettle(action)}
			>
				{label}
			</button>
			{action === 'complete' && onRefreshLock && (
				<button
					type="button"
					disabled={disabled}
					className={cx(buttonClassName, colorClassName)}
					onClick={onRefreshLock}
				>
					Refresh lock
				</button>
			)}
		</Fragment>
	));
}

type RepublishTargetScope = 'all' | 'loaded';

// Number of dead-letter messages each bounded bulk step processes per request (decided in Task 25-01).
const BULK_STEP_SIZE = 100;

const yieldToBrowser = () => new Promise<void>((resolve) => window.setTimeout(resolve, 0));

const MESSAGE_ROW_BASE_CLASS = 'align-top transition hover:bg-slate-50 dark:hover:bg-slate-950/40';

interface BulkOperationProgress {
	operation: 'drop' | 'republish';
	processed: number;
	failed: number;
	totalTargets?: number;
}

interface DropConfirmation {
	sequenceNumbers: string[] | null;
}

interface RepublishConfirmation {
	strategy: RepublishMessageIdStrategy;
	sequenceNumbers: string[] | null;
}

function buildSendResultMessage(request: SendMessageRequestDto) {
	const { messageId } = request.sendMessageProperties;

	return messageId.trim()
		? `Message '${messageId}' sent successfully.`
		: 'Message sent successfully.';
}

function buildRepublishOutcomeMessages(outcome: RepublishDeadLetterResponseDto, cancelled: boolean) {
	const messages = [
		`${cancelled ? 'Republish cancelled.' : outcome.succeeded ? 'Republish succeeded.' : 'Republish finished with failures.'} ${outcome.affectedCount} republished, ${outcome.failedCount} failed.`,
	];
	if (outcome.detail) {
		messages.push(outcome.detail);
	}
	return messages;
}

function buildDropOutcomeMessages(outcome: DropDeadLettersResponseDto, cancelled: boolean) {
	const messages = [
		`${cancelled ? 'Drop cancelled.' : outcome.succeeded ? 'Drop succeeded.' : 'Drop finished with failures.'} ${outcome.affectedCount} dropped, ${outcome.failedCount} failed.`,
	];
	if (outcome.detail) {
		messages.push(outcome.detail);
	}
	return messages;
}

export function ViewerPage() {
	const navigate = useNavigate();
	const {
		sessionState,
		getConnectionGeneration,
		invalidateConnectionGeneration,
		refreshSessionState,
		setViewerState,
	} = useAppState();
	const viewer = sessionState?.viewer;
	const selectionRequestRef = useRef(0);
	const initialRefreshRequestRef = useRef(0);
	const currentViewer = viewer;
	const selectedEntity = currentViewer?.selectedEntity;
	const displayedMessage = selectedEntity?.displayedMessage;
	const lockExpiration = Date.parse(displayedMessage?.lockedUntilUtc ?? '');
	const [observedLock, setObservedLock] = useState<{ expiration: number; seconds: number } | null>(null);
	const lockSeconds = observedLock?.expiration === lockExpiration ? observedLock.seconds : null;
	const canSettleDisplayedMessage = lockSeconds !== null && lockSeconds > 0;
	const displayedLockExpired = lockSeconds === 0;
	const lockCountdown = lockSeconds === null
		? null
		: [Math.floor(lockSeconds / 60), lockSeconds % 60].map((value) => String(value).padStart(2, '0')).join(':');
	const [receiveWarningLock, setReceiveWarningLock] = useState<{ expiration: number } | null>(null);
	const lockNotice = displayedLockExpired
		? 'Message lock expired.'
		: receiveWarningLock?.expiration === lockExpiration
			? 'Settle the locked message before receiving another one.'
			: null;

	useEffect(() => {
		if (receiveWarningLock === null) {
			return;
		}

		const timeout = window.setTimeout(() => setReceiveWarningLock(null), 30_000);
		return () => window.clearTimeout(timeout);
	}, [receiveWarningLock]);

	useEffect(() => {
		if (!Number.isFinite(lockExpiration)) {
			return;
		}

		let timer: number;
		const updateCountdown = () => {
			const remaining = Math.max(0, lockExpiration - Date.now());
			const seconds = Math.ceil(remaining / 1_000);
			setObservedLock({ expiration: lockExpiration, seconds });

			if (seconds > 0) {
				timer = window.setTimeout(updateCountdown, remaining - (seconds - 1) * 1_000);
			}
		};

		timer = window.setTimeout(updateCountdown, 0);
		return () => window.clearTimeout(timer);
	}, [lockExpiration]);
	// Pending count per action: every in-flight operation is tracked independently, so a shorter
	// action finishing (e.g. a Refresh) can never clear the busy state of a longer one that is still
	// running (e.g. a bulk drop/republish). Counts stay balanced when the same action type overlaps.
	const [pendingActions, setPendingActions] = useState<Map<ViewerAction, number>>(new Map());
	const startAction = useCallback((action: ViewerAction) => {
		setPendingActions((current) => {
			const next = new Map(current);
			next.set(action, (next.get(action) ?? 0) + 1);
			return next;
		});
	}, []);
	const finishAction = useCallback((action: ViewerAction) => {
		setPendingActions((current) => {
			const count = current.get(action) ?? 0;
			if (count <= 1) {
				if (current.size === 1) {
					return new Map();
				}
				const next = new Map(current);
				next.delete(action);
				return next;
			}
			const next = new Map(current);
			next.set(action, count - 1);
			return next;
		});
	}, []);
	const isActionPending = (action: ViewerAction) => (pendingActions.get(action) ?? 0) > 0;
	const [errorMessages, setErrorMessages] = useState<string[]>([]);
	const [sendErrorMessages, setSendErrorMessages] = useState<string[]>([]);
	const [selectionKey, setSelectionKey] = useState<string | null>(null);
	const [pendingEntitySwitch, setPendingEntitySwitch] = useState<EntityIdDto | null>(null);
	const entitySwitchRef = useRef<EntityIdDto | null>(null);
	const [expandedRows, setExpandedRows] = useState<Set<string>>(new Set());
	const [receiveMode, setReceiveMode] = useStoredChoice<MessageReceiveMode>(
		'receiveMode',
		'receiveAndDelete',
		['receiveAndDelete', 'peekLock'],
		'sessionStorage',
	);
	const [receiveSessionId, setReceiveSessionId] = useState(selectedEntity?.receiveSessionId ?? '');
	const [deadLetterMode, setDeadLetterMode] = useState(false);
	const [deadLetterViewer, setDeadLetterViewer] = useState<ViewerState | null>(null);
	const [isInitialActiveRefreshPending, setIsInitialActiveRefreshPending] = useState(true);
	const [isInitialActiveRefreshInFlight, setIsInitialActiveRefreshInFlight] = useState(true);
	const anyActionPending = pendingActions.size > 0 || isInitialActiveRefreshInFlight;
	const isMessageListLoading =
		isInitialActiveRefreshInFlight || isActionPending('refresh') || isActionPending('peek-count');
	const [republishOutcome, setRepublishOutcome] = useState<RepublishDeadLetterResponseDto | null>(
		null,
	);
	const [republishCancelled, setRepublishCancelled] = useState(false);
	const [republishErrorMessages, setRepublishErrorMessages] = useState<string[]>([]);
	const [republishPrompt, setRepublishPrompt] = useState<{
		kind: 'manual';
		messageId: string | null;
		sequenceNumber: string;
	} | null>(null);
	const [republishTargetRequiresDuplicateDetection, setRepublishTargetRequiresDuplicateDetection] =
		useState<boolean | null>(null);
	const [dropOutcome, setDropOutcome] = useState<DropDeadLettersResponseDto | null>(null);
	const [dropCancelled, setDropCancelled] = useState(false);
	const [dropErrorMessages, setDropErrorMessages] = useState<string[]>([]);
	const [dropConfirmation, setDropConfirmation] = useState<DropConfirmation | null>(null);
	const [republishConfirmation, setRepublishConfirmation] = useState<RepublishConfirmation | null>(null);
	const [republishTargetScope, setRepublishTargetScope] = useStoredChoice<RepublishTargetScope>(
		'republishTargetScope',
		'all',
		['all', 'loaded'],
	);
	const [dropSingleTarget, setDropSingleTarget] = useState<{
		messageId: string | null;
		sequenceNumber: string;
	} | null>(null);
	const [bulkProgress, setBulkProgress] = useState<BulkOperationProgress | null>(null);
	const bulkCancelRequestedRef = useRef(false);
	const [bulkCancelling, setBulkCancelling] = useState(false);
	const bulkAbortControllerRef = useRef<AbortController | null>(null);
	// Lock entity selection and property navigation synchronously from bulk confirmation through the final step.
	const bulkOperationLockRef = useRef(false);
	const [isEntitySelectionLocked, setIsEntitySelectionLocked] = useState(false);
	const setBulkOperationLock = (locked: boolean) => {
		bulkOperationLockRef.current = locked;
		setIsEntitySelectionLocked(locked);
	};
	// Rows animating out of the list after a successful single drop/republish, keyed by the exact broker
	// sequence number so duplicate message ids never remove more than the processed row.
	const [removingSequenceNumbers, setRemovingSequenceNumbers] = useState<Map<string, 'drop' | 'republish'>>(new Map());
	const [bulkSuccessMessage, setBulkSuccessMessage] = useState<string | null>(null);
	const [peekMessageCount, setPeekMessageCount] = usePeekMessageCount();
	const [messageSort, setMessageSort] = useState<PeekedMessageSort | null>(null);
	// The search text intentionally survives new message-set loads (unlike the active sort) and is
	// re-applied to each newly loaded set; only the clear control or the user empties it.
	const [messageSearchText, setMessageSearchText] = useState('');
	const [messageStateFilter, setMessageStateFilter] = useStoredChoice('messageStateFilter', 'all', ['all', 'active', 'scheduled']);
	// The last-received-message block uses the same persisted collapse-state pattern as the
	// send-message form; a newly received message always re-expands it (see handleReceive).
	const [isReceivedMessageOpen, setIsReceivedMessageOpen] = useStoredBoolean('receivedMessageOpen', true);
	const receivedContentRef = useRef<HTMLDivElement | null>(null);
	const receivedCollapseToggleRef = useRef<HTMLButtonElement | null>(null);

	useEffect(() => {
		return () => {
			// Route changes must not leave bulk steps running against a different selected entity.
			bulkCancelRequestedRef.current = true;
		};
	}, []);

	useEffect(() => {
		if (!sessionState?.isConnected) {
			return;
		}

		let isDisposed = false;
		const requestId = ++initialRefreshRequestRef.current;
		const connectionGeneration = getConnectionGeneration();
		void serviceBusApi
			.refreshViewer()
			.then((nextViewer) => {
				if (isDisposed || connectionGeneration !== getConnectionGeneration()) {
					return;
				}

				setViewerState(nextViewer, connectionGeneration);
				setIsInitialActiveRefreshPending(false);
			})
			.catch((error: unknown) => {
				if (!isDisposed) {
					setErrorMessages(getErrorMessages(error));
				}
			})
			.finally(() => {
				if (requestId === initialRefreshRequestRef.current) {
					setIsInitialActiveRefreshInFlight(false);
				}
			});

		return () => {
			isDisposed = true;
		};
	}, [getConnectionGeneration, sessionState?.isConnected, setViewerState]);

	useEffect(() => {
		setReceiveSessionId(selectedEntity?.receiveSessionId ?? '');
	}, [selectedEntity?.receiveSessionId]);

	const sendResultMessage = viewer?.sendResultMessage ?? null;

	useEffect(() => {
		if (!sendResultMessage || sendErrorMessages.length > 0) {
			return;
		}

		const timerId = window.setTimeout(() => {
			setViewerState((currentViewer) => {
				if (!currentViewer) {
					return currentViewer;
				}

				return {
					...currentViewer,
					sendResultMessage: null,
				};
			});
		}, 5000);

		return () => window.clearTimeout(timerId);
	}, [sendResultMessage, sendErrorMessages.length, setViewerState]);

	useEffect(() => {
		setRepublishTargetRequiresDuplicateDetection(null);

		if (!deadLetterMode) {
			return;
		}

		const detailsType = selectedEntity?.topicName ? 'Topic' : 'Queue';
		const detailsName = selectedEntity?.topicName ?? selectedEntity?.entityName;
		if (!detailsName) {
			return;
		}

		let isDisposed = false;
		void serviceBusApi
			.getEntityDetails(detailsType, detailsName, null)
			.then((details) => {
				if (isDisposed || details.properties === null) {
					return;
				}

				const requiresDuplicateDetection =
					'requiresDuplicateDetection' in details.properties
						? Boolean(details.properties.requiresDuplicateDetection)
						: false;
				setRepublishTargetRequiresDuplicateDetection(requiresDuplicateDetection);
			})
			.catch(() => {
				if (!isDisposed) {
					setRepublishTargetRequiresDuplicateDetection(null);
				}
			});

		return () => {
			isDisposed = true;
		};
	}, [deadLetterMode, selectedEntity?.topicName, selectedEntity?.entityName]);

	const syncViewer = useCallback(
		(nextViewer: ViewerState, connectionGeneration: number) => {
			if (connectionGeneration !== getConnectionGeneration()) {
				return false;
			}

			setViewerState(nextViewer, connectionGeneration);
			setIsInitialActiveRefreshPending(false);
			return true;
		},
		[getConnectionGeneration, setViewerState],
	);

	const runAction = useCallback(
		async (action: ViewerAction, work: () => Promise<void>) => {
			startAction(action);
			setErrorMessages([]);
			setSendErrorMessages([]);

			try {
				await work();
				return true;
			} catch (error: unknown) {
				const messages = getErrorMessages(error);
				if (action === 'send') {
					setSendErrorMessages(messages);
				} else {
					setErrorMessages(messages);
				}
				return false;
			} finally {
				finishAction(action);
			}
		},
		[startAction, finishAction],
	);

	const refreshedExpiredLockRef = useRef<string | null>(null);
	const expiredLockKey = displayedLockExpired && displayedMessage && selectedEntity
		? JSON.stringify([
			getConnectionGeneration(),
			selectedEntity.topicName,
			selectedEntity.entityName,
			displayedMessage.properties.sequenceNumber,
			lockExpiration,
		])
		: null;

	useEffect(() => {
		if (!expiredLockKey) {
			refreshedExpiredLockRef.current = null;
			return;
		}

		if (anyActionPending || selectionKey !== null || refreshedExpiredLockRef.current === expiredLockKey) {
			return;
		}

		refreshedExpiredLockRef.current = expiredLockKey;
		const connectionGeneration = getConnectionGeneration();
		const selectionRequest = selectionRequestRef.current;
		void runAction('refresh', async () => {
			const nextViewer = await serviceBusApi.refreshViewer();
			if (selectionRequest === selectionRequestRef.current) {
				syncViewer(nextViewer, connectionGeneration);
			}
		});
	}, [anyActionPending, expiredLockKey, getConnectionGeneration, runAction, selectionKey, syncViewer]);

	const lockedSequenceNumber = !deadLetterMode && canSettleDisplayedMessage
		? displayedMessage?.properties.sequenceNumber
		: undefined;

	const activeMessagePropertyRows = useMemo(() => {
		if (!displayedMessage) {
			return [];
		}

		const properties = displayedMessage.properties;
		return [
			['Content Type', formatNullable(properties.contentType, 'not set')],
			['Time To Live', formatNullable(properties.timeToLive)],
			['Scheduled Enqueue', formatDateTime(properties.scheduledEnqueueTime)],
			['Correlation ID', formatNullable(properties.correlationId)],
			['Subject', formatNullable(properties.subject)],
			['To', formatNullable(properties.to)],
			['Reply To', formatNullable(properties.replyTo)]
		];
	}, [displayedMessage]);

	const activeMessageSource = deadLetterMode
		? deadLetterViewer
		: isInitialActiveRefreshPending
			? null
			: currentViewer;
	const entityMeta = currentViewer
		? getViewerEntityMeta(currentViewer)
		: {
			icon: 'view_headline',
			subtitle: 'Loading viewer state...',
			typeLabel: 'Queue' as const,
		};
	const isTopic = entityMeta.typeLabel === 'Topic';
	const showMessageStateFilter = Boolean(currentViewer) && !isTopic && !deadLetterMode;
	const effectiveStateFilter = showMessageStateFilter ? messageStateFilter : 'all';

	// Preserve each message's original load index so row keys stay stable across filters and sorting.
	const stateFilteredRows = useMemo(() =>
		(activeMessageSource?.selectedEntity?.messages ?? [])
			.map((message, loadIndex) => ({ loadIndex, message }))
			.filter(({ message }) => effectiveStateFilter === 'all' || message.properties.state === effectiveStateFilter),
	[activeMessageSource, effectiveStateFilter]);
	const displayedMessageRows = useMemo(() => {
		const rows = stateFilteredRows.filter(({ message }) => matchesPeekedMessageSearch(message, messageSearchText));
		if (messageSort !== null) {
			rows.sort((left, right) => comparePeekedMessages(left.message, right.message, messageSort));
		}

		return rows;
	}, [stateFilteredRows, messageSort, messageSearchText]);

	if (!sessionState) {
		return null;
	}

	if (!sessionState.isConnected) {
		return <Navigate replace to="/connect" />;
	}
	const activeMessages = stateFilteredRows.map(({ message }) => message);
	const loadedDeadLetterCount = deadLetterViewer?.selectedEntity?.messages.length ?? 0;
	// Drop/republish buttons stay disabled while any operation runs, including the row-removal
	// animation window after a single republish succeeds (its pending actions are cleared by then).
	const deadLetterOperationInProgress =
		selectionKey !== null || anyActionPending || removingSequenceNumbers.size > 0;
	// With management access, the total count comes from runtime properties, so no full read is needed; it covers the live list and the dead-letter list alike.
	const totalMessageCount = activeMessageSource?.selectedEntity?.totalMessageCount ?? null;
	const loadingMessage = isTopic ? 'Loading scheduled messages...' : 'Loading active messages...';
	const peekedMessageSummary = isInitialActiveRefreshPending && !deadLetterMode
		? loadingMessage
		: effectiveStateFilter !== 'all'
			? `${activeMessages.length} matching loaded messages`
			: totalMessageCount !== null && activeMessageSource?.selectedEntity?.hasMoreMessages
				? `Showing first ${activeMessages.length} of ${totalMessageCount}${deadLetterMode ? ' dead-lettered' : ''}`
				: buildPeekedMessageSummary(activeMessages, activeMessageSource?.selectedEntity?.hasMoreMessages ?? false);
	const showScheduledEnqueue = activeMessages.some((message) =>
		Boolean(message.properties.scheduledEnqueueTime),
	);
	const showPartitionKey = activeMessages.some((message) =>
		Boolean(message.properties.partitionKey),
	);
	// Content Type shows only for peeked messages and Dead Letter Reason only in dead-letter mode, so they cancel out.
	const peekedMessageColumnCount =
		6 + (showScheduledEnqueue ? 1 : 0) + (showPartitionKey ? 1 : 0);

	const handleDisconnect = async () => {
		invalidateConnectionGeneration();
		selectionRequestRef.current += 1;
		setSelectionKey(null);
		await runAction('disconnect', async () => {
			await serviceBusApi.disconnect();
			await refreshSessionState();
			navigate('/connect', { replace: true });
		});
	};

	const selectEntity = async (entity: EntityIdDto) => {
		const requestId = ++selectionRequestRef.current;
		const connectionGeneration = getConnectionGeneration();
		const nextSelectionKey = getEntityKey(entity);
		setSelectionKey(nextSelectionKey);
		setErrorMessages([]);
		setSendErrorMessages([]);

		try {
			const nextViewer = await serviceBusApi.selectEntity(entity);
			if (
				requestId !== selectionRequestRef.current ||
				!syncViewer(nextViewer, connectionGeneration)
			) {
				return;
			}

			setExpandedRows(new Set());
			setMessageSort(null);
			setReceiveSessionId(nextViewer.selectedEntity?.receiveSessionId ?? '');
			setDeadLetterMode(false);
			setDeadLetterViewer(null);
			setRepublishPrompt(null);
			setRepublishConfirmation(null);
			setRepublishOutcome(null);
			setRepublishCancelled(false);
			setRepublishErrorMessages([]);
			setDropConfirmation(null);
			setDropSingleTarget(null);
			setDropOutcome(null);
			setDropCancelled(false);
			setDropErrorMessages([]);
			setBulkSuccessMessage(null);
			navigate('/viewer', { replace: true });
		} catch (error: unknown) {
			if (
				requestId === selectionRequestRef.current &&
				connectionGeneration === getConnectionGeneration()
			) {
				setErrorMessages(getErrorMessages(error));
			}
		} finally {
			if (requestId === selectionRequestRef.current) {
				setSelectionKey(null);
			}
		}
	};

	const handleSelectEntity = async (entity: EntityIdDto) => {
		if (bulkOperationLockRef.current || isActionPending('receive') || isActionPending('settle') || isActionPending('renew-lock')) {
			return;
		}

		if (lockExpiration > Date.now()) {
			if (
				entity.name === selectedEntity?.entityName &&
				entity.topicName === selectedEntity.topicName &&
				entity.type === entityMeta.typeLabel
			) {
				return;
			}

			setErrorMessages([]);
			entitySwitchRef.current = entity;
			setPendingEntitySwitch(entity);
			return;
		}

		await selectEntity(entity);
	};

	const cancelEntitySwitch = () => {
		entitySwitchRef.current = null;
		setPendingEntitySwitch(null);
	};

	const handleRefresh = async () => {
		setBulkSuccessMessage(null);
		await runAction('refresh', async () => {
			const connectionGeneration = getConnectionGeneration();
			if (deadLetterMode) {
				setDeadLetterViewer(await serviceBusApi.refreshDeadLetterList());
				setExpandedRows(new Set());
				setMessageSort(null);
				return;
			}

			const nextViewer = await serviceBusApi.refreshViewer();
			if (!syncViewer(nextViewer, connectionGeneration)) {
				return;
			}

			setReceiveSessionId(nextViewer.selectedEntity?.receiveSessionId ?? '');
			setExpandedRows(new Set());
			setMessageSort(null);
		});
	};

	const handleToggleDeadLetter = async () => {
		setBulkSuccessMessage(null);
		if (!deadLetterMode) {
			await runAction('refresh', async () => {
				setDeadLetterViewer(await serviceBusApi.refreshDeadLetterList());
				setDeadLetterMode(true);
				setExpandedRows(new Set());
				setMessageSort(null);
			});
			return;
		}

		setDeadLetterMode(false);
		setDeadLetterViewer(null);
		setExpandedRows(new Set());
		setMessageSort(null);
	};

	const handlePeekMessageCountApply = async (count: number) => {
		await runAction('peek-count', async () => {
			const connectionGeneration = getConnectionGeneration();
			const nextViewer = await serviceBusApi.updatePeekMessageCount({ peekMessageCount: count });
			if (connectionGeneration !== getConnectionGeneration()) {
				return;
			}

			setPeekMessageCount(count);

			if (deadLetterMode) {
				setDeadLetterViewer(await serviceBusApi.refreshDeadLetterList());
			}
			// A new message-set load (peek-count change) must drop stale expansion and active sort in
			// both message modes, matching the refresh/receive/entity-selection paths; search text
			// intentionally survives and filters the new set.

			setExpandedRows(new Set());
			setMessageSort(null);

			syncViewer(nextViewer, connectionGeneration);
		});
	};

	const handleReceive = async () => {
		if (lockExpiration > Date.now()) {
			setReceiveWarningLock({ expiration: lockExpiration });
			return;
		}

		setReceiveWarningLock(null);
		await runAction('receive', async () => {
			const connectionGeneration = getConnectionGeneration();
			const nextViewer = await serviceBusApi.receive({
				receiveSessionId: selectedEntity?.requiresSession ? receiveSessionId : null,
				receiveMode,
			});
			if (!syncViewer(nextViewer, connectionGeneration)) {
				return;
			}

			// A newly received message must be visible even when the block is collapsed. Only an
			// actually completed receive re-expands; session restores, refetches, and redisplays of
			// the already displayed message never override a user-initiated collapse.
			if (nextViewer.selectedEntity?.displayedMessage) {
				setIsReceivedMessageOpen(true);
			}

			setReceiveSessionId(nextViewer.selectedEntity?.receiveSessionId ?? '');
			setExpandedRows(new Set());
			setMessageSort(null);
		});
	};

	const handleSettle = async (action: SettleAction) => {
		setReceiveWarningLock(null);
		if (selectionKey !== null || anyActionPending || !(lockExpiration > Date.now())) {
			return false;
		}

		return runAction('settle', async () => {
			const connectionGeneration = getConnectionGeneration();
			const nextViewer = await serviceBusApi.settle(action);
			if (syncViewer(nextViewer, connectionGeneration)) {
				setExpandedRows(new Set());
				setMessageSort(null);
			}
		});
	};

	const handleRenewLock = async () => {
		if (selectionKey !== null || anyActionPending || !(lockExpiration > Date.now())) {
			return;
		}

		await runAction('renew-lock', async () => {
			const connectionGeneration = getConnectionGeneration();
			const nextViewer = await serviceBusApi.renewLock();
			if (syncViewer(nextViewer, connectionGeneration)) {
				setReceiveWarningLock(null);
			}
		});
	};

	const finishEntitySwitch = async (target: EntityIdDto, action: SettleAction) => {
		const connectionGeneration = getConnectionGeneration();
		if (!await handleSettle(action)) {
			return;
		}

		if (entitySwitchRef.current !== target || connectionGeneration !== getConnectionGeneration()) {
			return;
		}

		cancelEntitySwitch();
		await selectEntity(target);
	};

	const handleClearDisplayedMessage = async () => {
		await runAction('clear-displayed-message', async () => {
			const connectionGeneration = getConnectionGeneration();
			const nextViewer = await serviceBusApi.clearDisplayedMessage();
			syncViewer(nextViewer, connectionGeneration);
		});
	};

	const handleSend = async (request: SendMessageRequestDto) => {
		if (currentViewer) {
			setViewerState({
				...currentViewer,
				sendResultMessage: null,
			});
		}

		const succeeded = await runAction('send', async () => {
			const connectionGeneration = getConnectionGeneration();
			await serviceBusApi.send(request);
			if (connectionGeneration !== getConnectionGeneration()) {
				return;
			}

			const sendResultMessage = buildSendResultMessage(request);

			try {
				const nextViewer = await serviceBusApi.refreshViewer();
				if (!syncViewer(nextViewer, connectionGeneration)) {
					return;
				}

				setReceiveSessionId(nextViewer.selectedEntity?.receiveSessionId ?? '');
				setExpandedRows(new Set());
				setMessageSort(null);
				setViewerState(
					{
						...nextViewer,
						sendResultMessage,
					},
					connectionGeneration,
				);
			} catch {
				if (connectionGeneration === getConnectionGeneration()) {
					setSendErrorMessages([
						'The message was sent successfully, but the message list could not be refreshed. Use Refresh to try again.',
					]);
				}
			}
		});
		if (!succeeded) {
			throw new Error('The message was not sent.');
		}
	};

	const runRepublish = async (request: RepublishDeadLetterRequestDto, isBulk: boolean) => {
		const selectedSequenceNumbers = request.sequenceNumbers == null ? null : [...request.sequenceNumbers];
		const connectionGeneration = getConnectionGeneration();
		startAction('republish');
		setRepublishOutcome(null);
		setRepublishCancelled(false);
		setRepublishErrorMessages([]);
		bulkCancelRequestedRef.current = false;
		setBulkCancelling(false);

		// Cancellation aborts the in-flight step request; the controller is owned by this run and
		// cleared in the finally block once the run has finished or failed.
		const bulkAbortController = isBulk ? new AbortController() : null;
		if (isBulk) {
			setBulkOperationLock(true);
			setBulkProgress({
				operation: 'republish',
				processed: 0,
				failed: 0,
				...(selectedSequenceNumbers !== null ? { totalTargets: selectedSequenceNumbers.length } : {}),
			});
			bulkAbortControllerRef.current = bulkAbortController;
		}

		let totalAffected = 0;
		let totalFailed = 0;
		let detail: string | null = null;
		let allStepsSucceeded = true;
		let cancelled = false;
		// All-message republish is scoped to the known queue count so new or re-dead-lettered copies
		// are not picked up by later steps. Loaded republish instead uses the frozen sequence set size.
		const bulkRunScope = isBulk
			? selectedSequenceNumbers !== null
				? selectedSequenceNumbers.length
				: deadLetterViewer?.selectedEntity?.totalMessageCount ?? null
			: null;
		let selectedSequenceOffset = 0;

		try {
			// Bulk republish stops at the run limit, an empty step, a failed step, or cancellation.
			// Stopping on failure prevents a later step from resending a copy with uncertain settlement.
			while (true) {
				const runScopeRemaining =
					isBulk && bulkRunScope !== null
						? bulkRunScope - (selectedSequenceNumbers !== null ? selectedSequenceOffset : totalAffected + totalFailed)
						: null;
				if (runScopeRemaining !== null && runScopeRemaining <= 0) {
					break;
				}

				const selectedSequenceBatch = selectedSequenceNumbers === null
					? null
					: selectedSequenceNumbers.slice(selectedSequenceOffset, selectedSequenceOffset + BULK_STEP_SIZE);
				if (selectedSequenceBatch !== null && selectedSequenceBatch.length === 0) {
					break;
				}

				let step: RepublishDeadLetterResponseDto;
				try {
					step = await serviceBusApi.republishDeadLetter(
						selectedSequenceBatch !== null
							? { ...request, sequenceNumbers: selectedSequenceBatch }
							: isBulk
							? {
								...request,
								maxCount:
									runScopeRemaining === null
										? BULK_STEP_SIZE
										: Math.min(BULK_STEP_SIZE, runScopeRemaining),
							}
							: request,
						bulkAbortController?.signal,
					);
				} catch (error) {
					// A cancelled in-flight step aborts its request instead of running to
					// completion; the run then ends with the counts gathered so far.
					if (bulkCancelRequestedRef.current) {
						cancelled = true;
						break;
					}
					throw error;
				}
				totalAffected += step.affectedCount;
				totalFailed += step.failedCount;
				if (selectedSequenceBatch !== null) {
					selectedSequenceOffset += selectedSequenceBatch.length;
				}
				allStepsSucceeded = allStepsSucceeded && step.succeeded;
				detail = step.detail ?? detail;

				if (!isBulk) {
					break;
				}

				setBulkProgress({
					operation: 'republish',
					processed: totalAffected + totalFailed,
					failed: totalFailed,
					...(selectedSequenceNumbers !== null ? { totalTargets: selectedSequenceNumbers.length } : {}),
				});

				if (bulkCancelRequestedRef.current) {
					cancelled = true;
					break;
				}

				if (step.affectedCount + step.failedCount === 0) {
					break;
				}

				// A failed step cannot make progress: the messages remain dead-lettered and retrying them can
				// only repeat the failure, so stop and surface the accurate outcome instead.
				if (!step.succeeded) {
					break;
				}

				if (selectedSequenceNumbers !== null && selectedSequenceOffset < selectedSequenceNumbers.length) {
					await yieldToBrowser();
					if (bulkCancelRequestedRef.current) {
						cancelled = true;
						break;
					}
				}
			}

			const republishSucceeded = !cancelled && allStepsSucceeded;

			// Only a genuinely processed single message animates out; with nothing affected, fall through
			// to the list refresh so the displayed rows stay in sync with the dead-letter queue.
			if (!isBulk && republishSucceeded && totalAffected > 0 && request.sequenceNumber !== null && request.sequenceNumber !== undefined) {
				animateAndRemoveMessage(request.sequenceNumber, 'republish');
				return;
			}

			if (isBulk && republishSucceeded) {
				setBulkSuccessMessage(
					selectedSequenceNumbers === null
						? 'All dead-lettered messages republished.'
						: `${selectedSequenceNumbers.length} loaded dead-lettered message${selectedSequenceNumbers.length === 1 ? '' : 's'} republished.`,
				);
			} else {
				setRepublishCancelled(cancelled);
				setRepublishOutcome({
					succeeded: republishSucceeded,
					affectedCount: totalAffected,
					failedCount: totalFailed,
					detail,
				});
			}

			try {
				setDeadLetterViewer(await serviceBusApi.refreshDeadLetterList());
				setExpandedRows(new Set());
				setMessageSort(null);
			} catch {
				setRepublishErrorMessages([
					'The republish completed, but the dead-letter list could not be refreshed. Use Refresh to try again.',
				]);
			}
		} catch (error: unknown) {
			if (isBulk && totalAffected + totalFailed > 0) {
				setRepublishOutcome({
					succeeded: false,
					affectedCount: totalAffected,
					failedCount: totalFailed,
					detail,
				});
			}
			setRepublishErrorMessages(getErrorMessages(error));
		} finally {
			try {
				if (connectionGeneration === getConnectionGeneration()) {
					const nextViewer = await serviceBusApi.refreshViewer();
					syncViewer(nextViewer, connectionGeneration);
				}
			} catch {
				setRepublishErrorMessages((current) => [
					...current,
					'Entity counts could not be refreshed. Use the entity count refresh control to try again.',
				]);
			}
			if (isBulk) {
				setBulkOperationLock(false);
			}
			setBulkCancelling(false);
			bulkAbortControllerRef.current = null;
			setBulkProgress(null);
			finishAction('republish');
		}
	};

	const startSingleRepublish = (
		sequenceNumber: string,
		messageId: string | null,
		strategy: RepublishMessageIdStrategy,
		manualMessageId: string | null = null,
	) => {
		// The broker sequence number pins the exact message, so a null message id no longer blocks the
		// single-message operation; only the Manual strategy still requires the current id.
		if (strategy === 'Manual' && (messageId === null || messageId.trim().length === 0)) {
			setRepublishOutcome(null);
			setRepublishCancelled(false);
			setRepublishErrorMessages(['Single-message republish requires a message ID.']);
			return;
		}

		void runRepublish({ messageId, sequenceNumber, strategy, manualMessageId }, false);
	};

	const singleRepublishStrategyOptions =
		republishTargetRequiresDuplicateDetection === false
			? republishStrategyOptions
			: republishStrategyOptions.filter((option) => option.value !== 'KeepOriginal');

	const bulkRepublishStrategyOptions = singleRepublishStrategyOptions.filter(
		(option) => option.value !== 'Manual',
	);

	const handleSingleStrategyPick = (sequenceNumber: string, messageId: string | null, strategy: RepublishMessageIdStrategy) => {
		if (strategy === 'Manual' && messageId === null) {
			setRepublishOutcome(null);
			setRepublishCancelled(false);
			setRepublishErrorMessages(['Single-message republish requires a message ID.']);
			return;
		}

		if (strategy === 'Manual') {
			setRepublishPrompt({ kind: 'manual', messageId, sequenceNumber });
			return;
		}

		startSingleRepublish(sequenceNumber, messageId, strategy);
	};

	const handleRepublishScopePick = (scope: RepublishTargetScope) => {
		setRepublishTargetScope(scope);
	};

	const handleRepublishStrategyPick = (strategy: RepublishMessageIdStrategy) => {
		const sequenceNumbers = republishTargetScope === 'loaded'
			? (deadLetterViewer?.selectedEntity?.messages ?? []).map((message) => message.properties.sequenceNumber)
			: null;
		if (sequenceNumbers !== null && sequenceNumbers.length === 0) {
			return;
		}

		setBulkOperationLock(true);
		setRepublishConfirmation({ strategy, sequenceNumbers });
	};

	const handleRepublishConfirm = () => {
		const confirmation = republishConfirmation;
		setRepublishConfirmation(null);

		if (confirmation === null) {
			setBulkOperationLock(false);
			return;
		}

		void runRepublish(
			confirmation.sequenceNumbers === null
				? { messageId: null, strategy: confirmation.strategy, manualMessageId: null }
				: {
					messageId: null,
					strategy: confirmation.strategy,
					manualMessageId: null,
					sequenceNumbers: confirmation.sequenceNumbers,
				},
			true,
		);
	};

	const handleRepublishCancel = () => {
		setBulkOperationLock(false);
		setRepublishConfirmation(null);
	};

	const handleRepublishPromptCancel = () => {
		setRepublishPrompt(null);
	};

	const handleManualPromptConfirm = (manualMessageId: string) => {
		const prompt = republishPrompt;
		if (prompt === null) {
			return;
		}

		setRepublishPrompt(null);
		startSingleRepublish(prompt.sequenceNumber, prompt.messageId, 'Manual', manualMessageId);
	};

	const runDrop = async (
		messageId: string | null,
		sequenceNumber: string | null = null,
		requestedSequenceNumbers: readonly string[] | null = null,
	) => {
		const selectedSequenceNumbers = requestedSequenceNumbers === null ? null : [...requestedSequenceNumbers];
		// The exact broker sequence number marks a single-message drop, so a null message id no longer
		// turns a row action into a bulk drop.
		const isBulk = sequenceNumber === null;
		const connectionGeneration = getConnectionGeneration();
		startAction('drop');
		setDropOutcome(null);
		setDropCancelled(false);
		setDropErrorMessages([]);
		bulkCancelRequestedRef.current = false;
		setBulkCancelling(false);

		// Cancellation aborts the in-flight step request; the controller is owned by this run and
		// cleared in the finally block once the run has finished or failed.
		const bulkAbortController = isBulk ? new AbortController() : null;
		if (isBulk) {
			setBulkOperationLock(true);
			setBulkProgress({
				operation: 'drop',
				processed: 0,
				failed: 0,
				...(selectedSequenceNumbers !== null ? { totalTargets: selectedSequenceNumbers.length } : {}),
			});
			bulkAbortControllerRef.current = bulkAbortController;
		}

		let totalAffected = 0;
		let totalFailed = 0;
		let detail: string | null = null;
		let allStepsSucceeded = true;
		let cancelled = false;
		let selectedSequenceOffset = 0;

		try {
			// A bulk drop runs as a sequence of bounded requests; the loop stops when a step processes
			// zero messages, when a step fails (its messages remain in the dead-letter queue, so further
			// retries cannot make progress), or when the user cancels. Single-message drop stays one
			// unbounded request.
			while (true) {
				const selectedSequenceBatch = selectedSequenceNumbers === null
					? null
					: selectedSequenceNumbers.slice(selectedSequenceOffset, selectedSequenceOffset + BULK_STEP_SIZE);
				if (selectedSequenceBatch !== null && selectedSequenceBatch.length === 0) {
					break;
				}

				let step: DropDeadLettersResponseDto;
				try {
					step = await serviceBusApi.dropDeadLetters(
						selectedSequenceBatch !== null
							? { messageId: null, sequenceNumbers: selectedSequenceBatch }
							: isBulk
							? { messageId: null, sequenceNumber: null, maxCount: BULK_STEP_SIZE }
							: { messageId, sequenceNumber },
						bulkAbortController?.signal,
					);
				} catch (error) {
					// A cancelled in-flight step aborts its request instead of running to
					// completion; the run then ends with the counts gathered so far.
					if (bulkCancelRequestedRef.current) {
						cancelled = true;
						break;
					}
					throw error;
				}
				totalAffected += step.affectedCount;
				totalFailed += step.failedCount;
				if (selectedSequenceBatch !== null) {
					selectedSequenceOffset += selectedSequenceBatch.length;
				}
				allStepsSucceeded = allStepsSucceeded && step.succeeded;
				detail = step.detail ?? detail;

				if (!isBulk) {
					break;
				}

				setBulkProgress({
					operation: 'drop',
					processed: totalAffected + totalFailed,
					failed: totalFailed,
					...(selectedSequenceNumbers !== null ? { totalTargets: selectedSequenceNumbers.length } : {}),
				});

				if (bulkCancelRequestedRef.current) {
					cancelled = true;
					break;
				}

				if (step.affectedCount + step.failedCount === 0) {
					break;
				}

				// A failed step cannot make progress: the messages remain dead-lettered and retrying them can
				// only repeat the failure, so stop and surface the accurate outcome instead.
				if (!step.succeeded) {
					break;
				}

				if (selectedSequenceNumbers !== null && selectedSequenceOffset < selectedSequenceNumbers.length) {
					await yieldToBrowser();
					if (bulkCancelRequestedRef.current) {
						cancelled = true;
						break;
					}
				}
			}

			const dropSucceeded = !cancelled && allStepsSucceeded;

			// Only a genuinely processed single message animates out; with nothing affected, fall through
			// to the list refresh so the displayed rows stay in sync with the dead-letter queue.
			if (!isBulk && dropSucceeded && totalAffected > 0 && sequenceNumber !== null) {
				animateAndRemoveMessage(sequenceNumber, 'drop');
				return;
			}

			if (isBulk && dropSucceeded) {
				setBulkSuccessMessage(
					selectedSequenceNumbers === null
						? 'All dead-lettered messages dropped.'
						: `${selectedSequenceNumbers.length} loaded dead-lettered message${selectedSequenceNumbers.length === 1 ? '' : 's'} dropped.`,
				);
			} else {
				setDropCancelled(cancelled);
				setDropOutcome({
					succeeded: dropSucceeded,
					affectedCount: totalAffected,
					failedCount: totalFailed,
					detail,
				});
			}

			try {
				setDeadLetterViewer(await serviceBusApi.refreshDeadLetterList());
				setExpandedRows(new Set());
				setMessageSort(null);
			} catch {
				setDropErrorMessages([
					'The drop completed, but the dead-letter list could not be refreshed. Use Refresh to try again.',
				]);
			}
		} catch (error: unknown) {
			if (isBulk && totalAffected + totalFailed > 0) {
				setDropOutcome({
					succeeded: false,
					affectedCount: totalAffected,
					failedCount: totalFailed,
					detail,
				});
			}
			setDropErrorMessages(getErrorMessages(error));
		} finally {
			try {
				if (connectionGeneration === getConnectionGeneration()) {
					const nextViewer = await serviceBusApi.refreshViewer();
					syncViewer(nextViewer, connectionGeneration);
				}
			} catch {
				setDropErrorMessages((current) => [
					...current,
					'Entity counts could not be refreshed. Use the entity count refresh control to try again.',
				]);
			}
			if (isBulk) {
				setBulkOperationLock(false);
			}
			setBulkCancelling(false);
			bulkAbortControllerRef.current = null;
			setBulkProgress(null);
			finishAction('drop');
		}
	};

	const handleBulkCancel = () => {
		// The first click owns the cancellation: the pending flag plus the disabled button keep
		// later clicks from re-issuing it, and aborting stops the in-flight step request instead
		// of waiting for the step to complete.
		if (bulkCancelRequestedRef.current) {
			return;
		}
		bulkCancelRequestedRef.current = true;
		setBulkCancelling(true);
		bulkAbortControllerRef.current?.abort();
	};

	// Removes exactly the one row carrying the given broker sequence number (never all rows sharing a
	// message id) and decrements the displayed total by the single processed message.
	const removeMessageFromList = (sequenceNumber: string) => {
		setDeadLetterViewer((current) => {
			const selectedEntity = current?.selectedEntity;
			if (!current || !selectedEntity) {
				return current;
			}

			const index = selectedEntity.messages.findIndex(
				(message) => message.properties.sequenceNumber === sequenceNumber,
			);
			if (index === -1) {
				return current;
			}

			return {
				...current,
				selectedEntity: {
					...selectedEntity,
					messages: [
						...selectedEntity.messages.slice(0, index),
						...selectedEntity.messages.slice(index + 1),
					],
					totalMessageCount:
						selectedEntity.totalMessageCount !== null ? selectedEntity.totalMessageCount - 1 : null,
				},
			};
		});
	};

	// A successfully dropped or republished single message animates out of the list instead of a full
	// refresh: drop turns the row gray and soft before shrinking it to zero; republish shrinks directly.
	const animateAndRemoveMessage = (sequenceNumber: string, variant: 'drop' | 'republish') => {
		setRemovingSequenceNumbers((current) => new Map(current).set(sequenceNumber, variant));
		window.setTimeout(() => {
			removeMessageFromList(sequenceNumber);
			setRemovingSequenceNumbers((current) => {
				const next = new Map(current);
				next.delete(sequenceNumber);
				return next;
			});
		}, 300);
	};

	const dismissRepublishFeedback = () => {
		setRepublishOutcome(null);
		setRepublishCancelled(false);
		setRepublishErrorMessages([]);
	};

	const dismissDropFeedback = () => {
		setDropOutcome(null);
		setDropCancelled(false);
		setDropErrorMessages([]);
	};

	const handleDropSingle = (messageId: string | null, sequenceNumber: string) => {
		setDropSingleTarget({ messageId, sequenceNumber });
	};

	const handleDropSingleConfirm = () => {
		const target = dropSingleTarget;
		setDropSingleTarget(null);

		if (target !== null) {
			void runDrop(target.messageId, target.sequenceNumber);
		}
	};

	const handleDropSingleCancel = () => {
		setDropSingleTarget(null);
	};

	const handleDropConfirm = () => {
		const confirmation = dropConfirmation;
		setDropConfirmation(null);

		if (confirmation === null) {
			setBulkOperationLock(false);
			return;
		}

		if (confirmation.sequenceNumbers === null) {
			void runDrop(null);
		} else {
			void runDrop(null, null, confirmation.sequenceNumbers);
		}
	};

	const handleDropCancel = () => {
		setBulkOperationLock(false);
		setDropConfirmation(null);
	};

	const handleDropScopePick = (target: 'all' | 'loaded') => {
		const sequenceNumbers = target === 'loaded'
			? (deadLetterViewer?.selectedEntity?.messages ?? []).map((message) => message.properties.sequenceNumber)
			: null;
		if (sequenceNumbers !== null && sequenceNumbers.length === 0) {
			return;
		}
		setBulkOperationLock(true);
		setDropConfirmation({ sequenceNumbers });
	};

	const renderApplicationPropertiesTable = (
		applicationProperties: Record<string, ReceivedMessageApplicationPropertyDto> | null,
		emptyClassName: string,
	) => {
		if (applicationProperties && Object.keys(applicationProperties).length > 0) {
			return (
				<div className="overflow-hidden rounded-xl border border-slate-200 dark:border-slate-800">
					<table className="min-w-full divide-y divide-slate-200 text-sm dark:divide-slate-800">
						<thead className="bg-slate-50 text-slate-500 dark:bg-slate-950/40 dark:text-slate-400">
							<tr>
								<th className="px-4 py-2 text-left font-medium">Custom Property</th>
								<th className="px-4 py-2 text-left font-medium">Value</th>
								<th className="px-4 py-2 text-left font-medium">Type</th>
							</tr>
						</thead>
						<tbody className="divide-y divide-slate-100 dark:divide-slate-800">
							{Object.entries(applicationProperties)
								.sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0))
								.map(([key, property]) => (
									<tr key={key}>
										<td className="px-4 py-2 font-mono text-xs text-slate-700 dark:text-slate-200">
											{key}
										</td>
										<td className="px-4 py-2 text-xs text-slate-600 dark:text-slate-300">
											{formatUnknownValue(property.value)}
										</td>
										<td className="px-4 py-2 text-xs text-slate-600 dark:text-slate-300">
											{property.type}
										</td>
									</tr>
								))}
						</tbody>
					</table>
				</div>
			);
		}

		return <div className={emptyClassName}>No custom properties on this message.</div>;
	};

	const handleSortHeaderClick = (column: PeekedMessageSortColumn) => {
		setMessageSort((current) => {
			if (current?.column !== column) {
				return { column, direction: 'ascending' };
			}

			return current.direction === 'ascending' ? { column, direction: 'descending' } : null;
		});
	};

	const renderSortableHeader = (column: PeekedMessageSortColumn, label: string) => {
		const isActive = messageSort?.column === column;
		const direction = isActive && messageSort !== null ? messageSort.direction : null;
		const indicator =
			direction === 'ascending'
				? 'arrow_upward'
				: direction === 'descending'
					? 'arrow_downward'
					: 'unfold_more';
		const stateLabel =
			direction === 'ascending'
				? 'sorted ascending'
				: direction === 'descending'
					? 'sorted descending'
					: 'not sorted';

		return (
			<button
				type="button"
				className={`inline-flex items-center gap-1 rounded font-medium transition hover:text-slate-700 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-brand-500 dark:hover:text-slate-200${isActive ? ' text-brand-600 dark:text-brand-400' : ''
					}`}
				aria-label={`Sort by ${label} (${stateLabel})`}
				title={`Sort by ${label} (${stateLabel})`}
				onClick={() => handleSortHeaderClick(column)}
			>
				{label}
				<span aria-hidden="true" className="material-icons-round text-sm">
					{indicator}
				</span>
			</button>
		);
	};

	// Block-header controls are shared between the single-row layout and the dead-letter
	// small-screen two-line layout, so they are built once and placed per breakpoint.
	const refreshButton = (
		<button
			type="button"
			className="inline-flex items-center gap-1.5 rounded-lg border border-slate-200 bg-white px-3 py-1.5 text-xs shadow-sm transition hover:bg-slate-100 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-brand-500 dark:border-zinc-800 dark:bg-zinc-900 dark:hover:bg-zinc-800"
			aria-busy={isMessageListLoading}
			disabled={anyActionPending}
			onClick={() => {
				void handleRefresh();
			}}
		>
			<span
				className={`material-icons-round text-sm${isMessageListLoading ? ' animate-spin' : ''}`}
			>
				refresh
			</span>
			Refresh
		</button>
	);

	const switchModeButton = (
		<button
			type="button"
			className={`inline-flex items-center gap-1.5 rounded-lg border px-3 py-1.5 text-xs shadow-sm transition focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-brand-500 ${deadLetterMode
					? 'border-brand-500 bg-brand-50 text-brand-700 dark:border-brand-500 dark:bg-brand-950/30 dark:text-brand-300'
					: 'border-slate-200 bg-white hover:bg-slate-100 dark:border-zinc-800 dark:bg-zinc-900 dark:hover:bg-zinc-800'
				}`}
			aria-pressed={deadLetterMode}
			aria-busy={deadLetterMode && isActionPending('refresh')}
			disabled={Boolean(currentViewer) && anyActionPending}
			onClick={() => {
				void handleToggleDeadLetter();
			}}
		>
			<span className="material-icons-round text-sm">{deadLetterMode ? 'inbox' : 'archive'}</span>
			<span className="inline-grid">
				<span className="col-start-1 row-start-1 invisible">To Dead Letter</span>
				<span className="col-start-1 row-start-1 text-left">{deadLetterMode ? 'To Active' : 'To Dead Letter'}</span>
			</span>
		</button>
	);

	const deadLetterBulkActions = (
		<>
			<RepublishStrategyMenu
				align="right"
				ariaBusy={isActionPending('republish')}
				buttonClassName="inline-flex items-center gap-1.5 rounded-lg border border-slate-200 bg-white px-3 py-1.5 text-xs font-medium shadow-sm transition hover:bg-slate-100 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-brand-500 disabled:cursor-not-allowed disabled:opacity-60 dark:border-zinc-800 dark:bg-zinc-900 dark:hover:bg-zinc-800"
				buttonContent={
					<>
						<span className="material-icons-round text-sm">upload</span>
						{isActionPending('republish') ? 'Republishing...' : 'Republish'}
						<span className="material-icons-round text-sm">arrow_drop_down</span>
					</>
				}
				buttonTitle="Republish"
				disabled={deadLetterOperationInProgress || activeMessages.length === 0}
				menuTitle="Republish dead-letter messages"
				selectionLabel="Republish scope"
				selectionOptions={[
					{ value: 'all', label: 'All' },
					{ value: 'loaded', label: `Loaded (${loadedDeadLetterCount})` },
				]}
				selectionValue={republishTargetScope}
				onSelectionPick={(value) => handleRepublishScopePick(value as RepublishTargetScope)}
				options={bulkRepublishStrategyOptions}
				onPick={handleRepublishStrategyPick}
			/>
			<ActionDropdownMenu<'all' | 'loaded'>
				align="right"
				ariaBusy={isActionPending('drop')}
				buttonClassName="inline-flex items-center gap-1.5 rounded-lg border border-slate-200 bg-white px-3 py-1.5 text-xs font-medium text-slate-600 shadow-sm transition hover:border-rose-300 hover:bg-rose-50 hover:text-rose-700 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-rose-500 disabled:cursor-not-allowed disabled:opacity-60 dark:border-slate-700 dark:bg-slate-900 dark:text-slate-300 dark:hover:border-rose-900 dark:hover:bg-rose-950/30 dark:hover:text-rose-300"
				buttonContent={
					<>
						<span className="material-icons-round inline-block rotate-180 text-sm">upload</span>
						{isActionPending('drop') ? 'Dropping...' : 'Drop'}
						<span className="material-icons-round text-sm">arrow_drop_down</span>
					</>
				}
				buttonTitle="Drop"
				disabled={deadLetterOperationInProgress || activeMessages.length === 0}
				menuTitle="Drop dead-letter messages"
				options={[
					{ value: 'all', label: 'All', description: 'Drop every message in the dead-letter queue.' },
					{
						value: 'loaded',
						label: `Loaded (${loadedDeadLetterCount})`,
						description: 'Drop only messages currently loaded in the viewer.',
						disabled: loadedDeadLetterCount === 0,
					},
				]}
				onPick={handleDropScopePick}
			/>
		</>
	);

	const peekCountSelector = (
		<PeekMessageCountSelector
			value={peekMessageCount}
			disabled={anyActionPending}
			onApply={(count) => {
				void handlePeekMessageCountApply(count);
			}}
		/>
	);

	const searchControl = (
		<div className="inline-flex items-stretch overflow-hidden rounded-lg border border-slate-200 bg-white shadow-sm dark:border-zinc-800 dark:bg-zinc-900">
			<span className="inline-flex items-center border-0 pl-3 pr-1 text-slate-400 dark:text-slate-500">
				<span aria-hidden="true" className="material-icons-round text-sm">
					search
				</span>
			</span>			<input
				type="text"
				className="w-44 border-0 bg-transparent py-1.5 pl-1 pr-3 text-xs text-slate-700 transition placeholder:text-slate-400 focus:ring-0 dark:text-slate-100 dark:placeholder:text-slate-500"
				placeholder={deadLetterMode ? 'Search dead-lettered messages' : 'Search peeked messages'}
				aria-label={deadLetterMode ? 'Search dead-lettered messages' : 'Search peeked messages'}
				value={messageSearchText}
				onChange={(event) => setMessageSearchText(event.target.value)}
			/>
			<button
				type="button"
				className="inline-flex items-center border-l border-slate-200 px-2 py-1.5 text-xs transition hover:bg-slate-100 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-brand-500 disabled:cursor-not-allowed disabled:opacity-40 dark:border-zinc-800 dark:hover:bg-zinc-800"
				aria-label="Clear search"
				title="Clear search"
				disabled={messageSearchText.length === 0}
				onClick={() => setMessageSearchText('')}
			>
				<span aria-hidden="true" className="material-icons-round text-sm">
					close
				</span>
			</button>
		</div>
	);

	const toggleExpandedRow = (rowKey: string) => {
		setExpandedRows((current) => {
			const next = new Set(current);
			if (next.has(rowKey)) {
				next.delete(rowKey);
			} else {
				next.add(rowKey);
			}
			return next;
		});
	};

	return (
		<AppLayout
			applicationVersion={sessionState.applicationVersion}
			footerStatus={
				selectedEntity?.requiresSession
					? 'Session-aware receive enabled'
					: 'Standard receive mode'
			}
			headerAction={{
				busy: isActionPending('disconnect'),
				icon: 'logout',
				kind: 'button',
				label: 'Disconnect',
				onClick: handleDisconnect,
			}}
			headerStatus={{
				text: 'Connected to',
				tone: 'connected',
				value: currentViewer?.serviceBusHostName ?? '',
			}}
			title={selectedEntity?.entityName ?? 'Viewer'}
		>
			<div className="flex flex-1 flex-col bg-slate-100 text-slate-800 dark:bg-slate-950 dark:text-slate-100">
				<div className="flex flex-1 flex-col overflow-hidden lg:flex-row">
					<EntitySidebar
						activeSelectionKey={selectionKey}
						availableEntities={currentViewer?.availableEntities ?? []}
						displayPropertyLinks={Boolean(currentViewer?.isManagementApiAvailable)}
						entityName={selectedEntity?.entityName ?? null}
						onSelectEntity={handleSelectEntity}
						selectionDisabled={isEntitySelectionLocked || isActionPending('receive') || isActionPending('settle') || isActionPending('renew-lock')}
						topicName={selectedEntity?.topicName ?? null}
					/>

					<main className="flex min-w-0 flex-1 flex-col overflow-hidden">
						<div className="flex flex-col gap-4 border-b border-slate-200 bg-white px-4 py-3 dark:border-zinc-800 dark:bg-zinc-900 lg:flex-row lg:items-center lg:justify-between lg:px-4">
							<div className="min-w-0">
								<div className="flex items-center gap-3">
									<span className="material-icons-round text-brand-500">{entityMeta.icon}</span>

									<div className="min-w-0">
										<h1 className="truncate text-sm font-semibold text-slate-900 dark:text-white">
											{selectedEntity?.entityName ?? 'No entity selected'}
										</h1>
										<p className="text-sm text-slate-500 dark:text-slate-400">
											{entityMeta.typeLabel} - {entityMeta.subtitle}
										</p>
									</div>
								</div>
							</div>
						</div>

						<div className="custom-scrollbar flex-1 overflow-y-auto p-4 lg:p-6">
							<Alert className="mb-6" messages={errorMessages} tone="error" />

							<SendMessageForm
								canSend={Boolean(selectedEntity?.entityName)}
								entityName={selectedEntity?.entityName ?? null}
								isSubmitting={isActionPending('send')}
								requiresSession={Boolean(selectedEntity?.requiresSession)}
								sendResultMessage={currentViewer?.sendResultMessage ?? null}
								sendErrorMessages={sendErrorMessages}
								topicName={selectedEntity?.topicName ?? null}
								onSubmit={handleSend}
								onValidationError={setSendErrorMessages}
							/>

							{!isTopic && <section className="mb-6 overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm shadow-slate-200/40 dark:border-slate-800 dark:bg-slate-900 dark:shadow-black/20">
								<div className="flex flex-wrap items-center justify-between gap-2 border-b border-slate-200 bg-slate-50/80 px-4 py-3 dark:border-slate-800 dark:bg-slate-950/40">
									<h2 className="text-xs font-bold uppercase tracking-[0.2em] text-slate-500 dark:text-slate-400">
										Last Received Message
									</h2>
									<div className="ml-auto flex min-w-0 flex-wrap items-center justify-end gap-2">
										<CopyFullMessageButton
											message={displayedMessage ?? null}
											disabled={!displayedMessage}
										/>
										<SaveMessageButton message={displayedMessage} />
										<button
											type="button"
											aria-label="Clear last received message"
											title="Clear the displayed received message"
											disabled={!displayedMessage || isActionPending('clear-displayed-message') || isActionPending('settle') || isActionPending('renew-lock')}
											className={cx(
												'inline-flex h-8 items-center gap-1.5 rounded-lg border px-2.5 text-[0.6875rem] font-medium transition focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-brand-500',
												!displayedMessage
													? 'cursor-not-allowed border-slate-200 bg-slate-50 text-slate-400 dark:border-slate-800 dark:bg-slate-950/40 dark:text-slate-600'
													: 'border-slate-200 bg-white text-slate-700 hover:border-slate-300 hover:bg-slate-50 dark:border-slate-800 dark:bg-slate-900 dark:text-slate-200 dark:hover:border-slate-700 dark:hover:bg-slate-800',
											)}
											onClick={handleClearDisplayedMessage}
										>
											<span className="material-icons-round text-sm" aria-hidden="true">
												delete_sweep
											</span>
											Clear
										</button>
										<div className="inline-flex max-w-full items-stretch overflow-hidden rounded-lg border border-slate-200 bg-white shadow-sm dark:border-zinc-800 dark:bg-zinc-900">
											<input
												type="text"
												className="w-44 min-w-0 border-0 bg-transparent px-3 py-1.5 text-xs text-slate-700 transition placeholder:text-slate-400 focus:ring-0 disabled:cursor-not-allowed disabled:bg-slate-100 disabled:text-slate-400 dark:text-slate-100 dark:placeholder:text-slate-500 dark:disabled:bg-zinc-950"
												placeholder="Session ID"
												value={receiveSessionId}
												disabled={!selectedEntity?.requiresSession}
												onChange={(event) => setReceiveSessionId(event.target.value)}
											/>
											<div className="relative inline-flex shrink-0 border-l border-slate-200 dark:border-zinc-800">
												<select
													aria-label="Receive mode"
													className="appearance-none whitespace-nowrap border-0 bg-white pl-2 pr-8 text-xs text-slate-700 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-inset focus-visible:ring-brand-500 disabled:cursor-not-allowed dark:bg-zinc-900 dark:text-slate-100"
													value={receiveMode}
													disabled={isActionPending('receive') || isActionPending('settle') || isActionPending('renew-lock')}
													onChange={(event) => setReceiveMode(event.target.value === 'peekLock' ? 'peekLock' : 'receiveAndDelete')}
												>
													<option value="receiveAndDelete">Receive and delete</option>
													<option value="peekLock">Peek lock</option>
												</select>
												<span className="material-icons-round pointer-events-none absolute right-2 top-1/2 -translate-y-1/2 text-base text-slate-500 dark:text-slate-400" aria-hidden="true">
													keyboard_arrow_down
												</span>
											</div>
											<button
												type="button"
												className="inline-flex w-28 shrink-0 items-center justify-center gap-1.5 whitespace-nowrap border-l border-slate-200 px-3 py-1.5 text-xs transition hover:bg-slate-100 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-brand-500 dark:border-zinc-800 dark:hover:bg-zinc-800 disabled:cursor-not-allowed"
												disabled={isActionPending('receive') || isActionPending('settle') || isActionPending('renew-lock')}
												onClick={() => {
													void handleReceive();
												}}
											>
												<span className="material-icons-round text-sm">download</span>
												{isActionPending('receive') ? 'Receiving...' : 'Receive'}
											</button>
										</div>
										<button
											type="button"
											ref={receivedCollapseToggleRef}
											aria-expanded={isReceivedMessageOpen}
											aria-controls="lastReceivedMessageContent"
											aria-label={
												isReceivedMessageOpen
													? 'Collapse last received message block'
													: 'Expand last received message block'
											}
											className="inline-flex h-7 w-24 items-center justify-center gap-1 rounded-lg bg-slate-100 px-2 text-[0.6875rem] font-medium text-slate-500 transition hover:bg-slate-200 hover:text-slate-700 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-brand-500 dark:bg-slate-800 dark:text-slate-300 dark:hover:bg-slate-700 dark:hover:text-white"
											onClick={() => {
												if (isReceivedMessageOpen && receivedContentRef.current?.contains(document.activeElement)) {
													receivedCollapseToggleRef.current?.focus();
												}
												setIsReceivedMessageOpen((current) => !current);
											}}
										>
											<span className="material-icons-round text-sm">
												{isReceivedMessageOpen ? 'keyboard_arrow_up' : 'keyboard_arrow_down'}
											</span>
											<span className="w-14 text-center">{isReceivedMessageOpen ? 'Collapse' : 'Expand'}</span>
										</button>
									</div>
								</div>

								{(canSettleDisplayedMessage || displayedLockExpired) && (
									<div className="flex items-center gap-2 border-b border-slate-200 px-4 py-2 dark:border-slate-800">
										{canSettleDisplayedMessage && (
											<span
												role="timer"
												aria-label="Time remaining on message lock"
												title="Time remaining on message lock"
												className="shrink-0 whitespace-nowrap text-xs text-slate-600 dark:text-slate-300"
											>
												<span className="max-sm:sr-only">Lock expires in </span>
												<span className="font-mono tabular-nums">{lockCountdown}</span>
											</span>
										)}
										{lockNotice && (
											<div
												role={displayedLockExpired ? 'status' : 'alert'}
												title={lockNotice}
												className={cx(
													'flex h-8 min-w-0 flex-1 items-center justify-end gap-1.5 rounded-lg border border-amber-200 bg-amber-50 px-2 text-xs font-medium text-amber-900 dark:border-amber-900/70 dark:bg-amber-950/40 dark:text-amber-200',
													displayedLockExpired
														? 'motion-safe:animate-[settlement-warning-enter_140ms_ease-out]'
														: '[--settlement-warning-offset:-32px] motion-safe:animate-[settlement-warning-enter_220ms_ease-out]',
												)}
											>
												<span className="material-icons-round shrink-0 text-sm" aria-hidden="true">
													warning_amber
												</span>
												<span className="truncate">{lockNotice}</span>
												{!displayedLockExpired && (
													<button
														type="button"
														aria-label="Dismiss receive warning"
														className="inline-flex h-6 w-6 shrink-0 items-center justify-center rounded-md hover:bg-black/5 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-current dark:hover:bg-white/10"
														onClick={() => setReceiveWarningLock(null)}
													>
														<span className="material-icons-round text-sm" aria-hidden="true">close</span>
													</button>
												)}
											</div>
										)}
										{canSettleDisplayedMessage && (
											<div role="group" aria-label="Locked message actions" className="ml-auto flex flex-wrap justify-end gap-2">
												<SettlementButtons
													disabled={selectionKey !== null || anyActionPending}
													onRefreshLock={handleRenewLock}
													onSettle={handleSettle}
												/>
											</div>
										)}
									</div>
								)}

								<div
									id="lastReceivedMessageContent"
									ref={receivedContentRef}
									inert={!isReceivedMessageOpen}
									className={cx(
										'send-form-transition',
										!isReceivedMessageOpen && 'js-send-form-hidden',
									)}
								>
									<div className="p-4 lg:p-6">
									{displayedMessage ? (
										<>
											<div className="grid gap-4 border-b border-dashed border-slate-200 pb-4 dark:border-slate-800 lg:grid-cols-2 xl:grid-cols-5">
												<div>
													<div className="text-[0.6875rem] font-bold uppercase tracking-[0.18em] text-slate-400 dark:text-slate-500">
														Enqueued Time
													</div>
													<div className="mt-1 font-mono text-xs text-slate-700 dark:text-slate-200">
														{formatDateTime(displayedMessage.properties.enqueuedTimeUtc)}
													</div>
												</div>
												<div>
													<div className="text-[0.6875rem] font-bold uppercase tracking-[0.18em] text-slate-400 dark:text-slate-500">
														Message ID
													</div>
													<div className="mt-1 font-mono text-xs text-slate-700 dark:text-slate-200">
														{displayedMessage.properties.messageId}
													</div>
												</div>
												<div>
													<div className="text-[0.6875rem] font-bold uppercase tracking-[0.18em] text-slate-400 dark:text-slate-500">
														Partition Key
													</div>
													<div className="mt-1 font-mono text-xs text-slate-700 dark:text-slate-200">
														{formatNullable(displayedMessage.properties.partitionKey)}
													</div>
												</div>
												<div>
													<div className="text-[0.6875rem] font-bold uppercase tracking-[0.18em] text-slate-400 dark:text-slate-500">
														Session ID
													</div>
													<div className="mt-1 font-mono text-xs text-slate-700 dark:text-slate-200">
														{formatNullable(displayedMessage.properties.sessionId)}
													</div>
												</div>
												<div>
													<div className="text-[0.6875rem] font-bold uppercase tracking-[0.18em] text-slate-400 dark:text-slate-500">
														Delivery Count
													</div>
													<div className="mt-1 font-mono text-xs text-slate-700 dark:text-slate-200">
														{displayedMessage.properties.deliveryCount}
													</div>
												</div>
											</div>

											<div className="mt-4 grid gap-6 xl:grid-cols-[minmax(0,0.95fr)_minmax(0,1.05fr)]">
												<div className="overflow-hidden rounded-xl border border-slate-200 dark:border-slate-800">
													<table className="min-w-full divide-y divide-slate-200 text-sm dark:divide-slate-800">
														<thead className="bg-slate-50 text-slate-500 dark:bg-slate-950/40 dark:text-slate-400">
															<tr>
																<th className="px-4 py-2 text-left font-medium">Message Property</th>
																<th className="px-4 py-2 text-left font-medium">Value</th>
															</tr>
														</thead>
														<tbody className="divide-y divide-slate-100 dark:divide-slate-800">
															{activeMessagePropertyRows.map(([label, value]) => (
																<tr key={label}>
																	<th className="w-44 whitespace-nowrap bg-white px-4 py-2 text-xs font-medium text-slate-700 dark:bg-slate-900 dark:text-slate-200">
																		{label}
																	</th>
																	<td className="px-4 py-2 text-xs text-slate-600 dark:text-slate-300">
																		{value}
																	</td>
																</tr>
															))}
														</tbody>
													</table>
												</div>

												<div>
													{renderApplicationPropertiesTable(
														displayedMessage.applicationProperties,
														'rounded-xl border border-dashed border-slate-300 bg-slate-50 px-4 py-6 text-center text-sm text-slate-500 dark:border-slate-700 dark:bg-slate-950/50 dark:text-slate-400',
													)}
												</div>
											</div>

											<JsonMessageBody
												body={displayedMessage.body}
												className="mt-6"
											/>
										</>
									) : (
										<div className="rounded-xl border border-dashed border-slate-300 bg-slate-50 px-4 py-8 text-center text-sm text-slate-500 dark:border-slate-700 dark:bg-slate-950/50 dark:text-slate-400">
											Use{' '}
											<span className="font-medium text-slate-700 dark:text-slate-200">
												Receive
											</span>{' '}
											to lock and inspect the next available message.
										</div>
									)}
									</div>
								</div>
							</section>}

							<section className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm shadow-slate-200/40 dark:border-slate-800 dark:bg-slate-900 dark:shadow-black/20">
								<div className="flex flex-wrap items-center gap-x-4 gap-y-3 border-b border-slate-200 bg-slate-50/80 px-4 py-3 dark:border-slate-800 dark:bg-slate-950/40">
									{/* The two blocks share one row while they fit; when space runs out the actions
									   block wraps to a second line and ml-auto keeps it right-aligned. */}
									<div className="flex items-center gap-2">
										<h2 className="text-xs font-bold uppercase tracking-[0.2em] text-slate-500 dark:text-slate-400">
											{deadLetterMode ? 'Dead-Lettered Messages' : isTopic ? 'Scheduled messages' : 'Peeked Messages'}
										</h2>
										<span className="rounded-xl bg-slate-100 px-2 py-1 text-[0.6875rem] text-slate-500 dark:bg-slate-800 dark:text-slate-400">
											{peekedMessageSummary}
										</span>
										{peekCountSelector}
									</div>

									<div className="ml-auto flex flex-wrap items-center justify-end gap-2">
										{showMessageStateFilter && (
											<div>
												<label htmlFor="message-state-filter" className="sr-only">Message state</label>
												<select
													id="message-state-filter"
													className="rounded-lg border border-slate-200 bg-white px-3 py-1.5 text-xs shadow-sm focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-brand-500 dark:border-zinc-800 dark:bg-zinc-900"
													value={messageStateFilter}
													onChange={(event) => {
														const value = event.currentTarget.value;
														setMessageStateFilter(value === 'active' || value === 'scheduled' ? value : 'all');
													}}
												>
													<option value="all">All</option>
													<option value="active">Active only</option>
													<option value="scheduled">Scheduled only</option>
												</select>
											</div>
										)}
										{!isTopic && switchModeButton}
										{searchControl}
										{refreshButton}
									</div>

									{deadLetterMode ? (
										<div className="flex w-full flex-wrap items-center justify-end gap-2 border-t border-slate-200 pt-3 dark:border-slate-800">
											{deadLetterBulkActions}
										</div>
									) : null}
								</div>

								{deadLetterMode &&
									((republishOutcome !== null && !republishOutcome.succeeded) ||
										republishErrorMessages.length > 0 ||
										(dropOutcome !== null && !dropOutcome.succeeded) ||
										dropErrorMessages.length > 0) ? (
									<div className="flex flex-col gap-2 border-b border-slate-200 bg-slate-50/60 px-4 py-3 dark:border-slate-800 dark:bg-slate-950/30">
										{republishOutcome && !republishOutcome.succeeded ? (
											<Alert
												messages={buildRepublishOutcomeMessages(republishOutcome, republishCancelled)}
												tone="error"
												onDismiss={dismissRepublishFeedback}
											/>
										) : null}
										{republishErrorMessages.length > 0 ? (
											<Alert messages={republishErrorMessages} tone="error" onDismiss={dismissRepublishFeedback} />
										) : null}
										{dropOutcome && !dropOutcome.succeeded ? (
											<Alert
												messages={buildDropOutcomeMessages(dropOutcome, dropCancelled)}
												tone="error"
												onDismiss={dismissDropFeedback}
											/>
										) : null}
										{dropErrorMessages.length > 0 ? (
											<Alert messages={dropErrorMessages} tone="error" onDismiss={dismissDropFeedback} />
										) : null}
									</div>
								) : null}

								{deadLetterMode && bulkProgress ? (
									<div
										aria-live="polite"
										className="flex flex-wrap items-center justify-between gap-2 border-b border-slate-200 bg-brand-50/60 px-4 py-3 dark:border-slate-800 dark:bg-brand-950/20"
									>
										<div className="flex items-center gap-2 text-xs text-slate-600 dark:text-slate-300">
											<span className="material-icons-round animate-spin text-sm text-brand-500">
												refresh
											</span>
											{bulkProgress.operation === 'republish' ? 'Republishing' : 'Dropping'}
											{bulkProgress.totalTargets !== undefined
												? ` loaded messages: ${bulkProgress.processed} of ${bulkProgress.totalTargets} targeted, ${bulkProgress.failed} failed`
												: ` dead-lettered messages: ${bulkProgress.processed} processed, ${bulkProgress.failed} failed`}
										</div>
										<button
											type="button"
											className="inline-flex items-center gap-1.5 rounded-lg border border-slate-200 bg-white px-3 py-1.5 text-xs font-medium text-slate-600 shadow-sm transition hover:border-rose-300 hover:bg-rose-50 hover:text-rose-700 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-rose-500 disabled:cursor-not-allowed disabled:opacity-60 dark:border-slate-700 dark:bg-slate-900 dark:text-slate-300 dark:hover:border-rose-900 dark:hover:bg-rose-950/30 dark:hover:text-rose-300"
											disabled={bulkCancelling}
											onClick={handleBulkCancel}
										>
											<span className="material-icons-round text-sm">close</span>
											{bulkCancelling ? 'Cancelling…' : 'Cancel'}
										</button>
									</div>
								) : null}

								{activeMessages.length ? (
									<div className={`message-table-container overflow-x-auto${deadLetterMode ? ' dead-letter' : ''}`}>
										<table className="min-w-full text-left text-sm">
											<thead className="border-b border-slate-200 bg-slate-50 text-slate-500 dark:border-slate-800 dark:bg-slate-950/40 dark:text-slate-400">
												<tr>
													<th className="px-4 py-3 font-medium">{renderSortableHeader('messageId', 'Message ID')}</th>
													{showPartitionKey && <th className="col-partition-key px-4 py-3 font-medium">Partition Key</th>}
													<th className="col-session px-4 py-3 font-medium">{renderSortableHeader('session', 'Session')}</th>
													<th className="col-delivery-count px-4 py-3 font-medium">{renderSortableHeader('deliveryCount', 'Delivery Count')}</th>
													<th className="col-enqueued-time px-4 py-3 font-medium">{renderSortableHeader('enqueuedTime', 'Enqueued Time / TTL')}</th>
													{showScheduledEnqueue && <th className="col-scheduled-enqueue px-4 py-3 font-medium">Scheduled Enqueue</th>}
													{!deadLetterMode && <th className="col-content-type px-4 py-3 font-medium">{renderSortableHeader('contentType', 'Content Type')}</th>}
													{deadLetterMode && <th className="px-4 py-3 font-medium">{renderSortableHeader('deadLetterReason', 'Dead Letter Reason')}</th>}
													<th className="px-4 py-3 text-center font-medium">Actions</th>
												</tr>
											</thead>
											<tbody className="divide-y divide-slate-100 dark:divide-slate-800">
												{displayedMessageRows.map(({ loadIndex, message }) => {
													const rowKey = createMessageRowKey(message, loadIndex);
													const isExpanded = expandedRows.has(rowKey);
													const isLockedByViewer = message.properties.sequenceNumber === lockedSequenceNumber;
													const deadLetterPropertyRows: Array<[string, string]> = deadLetterMode
														? [
															['Dead Letter Reason', formatNullable(message.properties.deadLetterReason)],
															['Dead Letter Source', formatNullable(message.properties.deadLetterSource)],
															[
																'Dead Letter Error Description',
																formatNullable(message.properties.deadLetterErrorDescription),
															],
														]
														: [];
													const propertyRows: Array<[string, string, string?]> = [
														...deadLetterPropertyRows,
														['Scheduled Enqueue', formatDateTime(message.properties.scheduledEnqueueTime)],
														['Correlation ID', formatNullable(message.properties.correlationId)],
														[
															'Content Type',
															formatNullable(message.properties.contentType, 'not set'),
															deadLetterMode ? undefined : 'prop-content-type',
														],
														['Subject', formatNullable(message.properties.subject)],
														['To', formatNullable(message.properties.to)],
														['Reply To', formatNullable(message.properties.replyTo)],
														...(showPartitionKey
															? ([[
																'Partition Key',
																formatNullable(message.properties.partitionKey),
																'prop-partition-key',
															]] as Array<[string, string, string?]>)
															: []),
														['Session', formatNullable(message.properties.sessionId, 'No session'), 'prop-session'],
														['Delivery Count', String(message.properties.deliveryCount), 'prop-delivery-count'],
														[
															'Enqueued Time / TTL',
															`${formatDateTime(message.properties.enqueuedTimeUtc)} (TTL: ${formatNullable(message.properties.timeToLive)})`,
															'prop-enqueued-time',
														],
													];

													return (
														<Fragment key={rowKey}>
															<tr className={`${MESSAGE_ROW_BASE_CLASS}${showMessageStateFilter && effectiveStateFilter === 'all' && message.properties.state === 'scheduled' ? ' bg-brand-50/60 dark:bg-brand-950/20' : ''}${removingSequenceNumbers.get(message.properties.sequenceNumber) === 'drop' ? ' message-row-dropping' : removingSequenceNumbers.has(message.properties.sequenceNumber) ? ' message-row-removing' : ''}`}>
																<td className="px-4 py-3">
																	<div className="flex items-center gap-1 font-mono text-xs text-slate-700 dark:text-slate-200">
																		{isLockedByViewer && (
																			<span
																				className="material-icons-round shrink-0 text-sm text-brand-700 dark:text-brand-300"
																				role="img"
																				aria-label="Locked by this viewer"
																				title="Locked by this viewer"
																			>
																				lock
																			</span>
																		)}
																		<span>{message.properties.messageId}</span>
																	</div>
																	{isLockedByViewer && (
																		<div className="mt-1 text-xs text-slate-600 dark:text-slate-300">
																			Lock expires {formatDateTime(displayedMessage?.lockedUntilUtc)} (local time)
																		</div>
																	)}
																</td>
																{showPartitionKey && (
																	<td className="col-partition-key px-4 py-3 font-mono text-xs text-slate-700 dark:text-slate-200">
																		{formatNullable(message.properties.partitionKey)}
																	</td>
																)}
																<td className="col-session px-4 py-3 text-xs text-slate-600 dark:text-slate-300">
																	{formatNullable(message.properties.sessionId, 'No session')}
																</td>
																<td className="col-delivery-count px-4 py-3 text-xs text-slate-600 dark:text-slate-300">
																	{message.properties.deliveryCount}
																</td>
																<td className="col-enqueued-time px-4 py-3 text-xs text-slate-600 dark:text-slate-300">
																	{formatDateTimeShort(message.properties.enqueuedTimeUtc)}
																	<div className="mt-1 text-[0.6875rem] text-slate-400 dark:text-slate-500">
																		TTL: {formatNullable(message.properties.timeToLive)}
																	</div>
																</td>
																{showScheduledEnqueue && (
																	<td className="col-scheduled-enqueue px-4 py-3 text-xs text-slate-600 dark:text-slate-300">
																		{message.properties.scheduledEnqueueTime
																			? formatDateTimeShort(message.properties.scheduledEnqueueTime)
																			: 'n/a'}
																	</td>
																)}
																{!deadLetterMode && (
																	<td className="col-content-type px-4 py-3 text-xs text-slate-600 dark:text-slate-300">
																		{formatNullable(message.properties.contentType, 'not set')}
																	</td>
																)}
																{deadLetterMode && (
																	<td className="px-4 py-3 text-xs text-slate-600 dark:text-slate-300">
																		{formatNullable(message.properties.deadLetterReason)}
																	</td>
																)}
																<td className="px-4 py-3">
																	<div className="flex items-center justify-end gap-2">
																		<CopyFullMessageButton message={message} />
																		<SaveMessageButton message={message} />
																		{deadLetterMode ? (
																			<RepublishStrategyMenu
																				align="right"
																				ariaBusy={isActionPending('republish')}
																				buttonClassName="inline-flex h-7 items-center gap-1 rounded-lg bg-slate-100 px-2 text-[0.6875rem] font-medium text-slate-500 transition hover:bg-slate-200 hover:text-slate-700 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-brand-500 disabled:cursor-not-allowed disabled:opacity-60 dark:bg-slate-800 dark:text-slate-300 dark:hover:bg-slate-700 dark:hover:text-white"
																				buttonContent={
																					<>
																						<span className="material-icons-round text-sm">
																							upload
																						</span>
																						<span className="material-icons-round text-sm">
																							arrow_drop_down
																						</span>
																					</>
																				}
																				buttonTitle="Republish"
																				disabled={deadLetterOperationInProgress}
																				menuTitle="Republish"
																				options={singleRepublishStrategyOptions}
																				onPick={(strategy) =>
																					handleSingleStrategyPick(
																						message.properties.sequenceNumber,
																						message.properties.messageId,
																						strategy,
																					)
																				}
																			/>
																		) : null}
																		{deadLetterMode ? (
																			<button
																				type="button"
																				aria-label="Drop"
																				className="inline-flex h-7 items-center rounded-lg bg-slate-100 px-2 text-[0.6875rem] font-medium text-slate-500 transition hover:bg-rose-100 hover:text-rose-700 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-rose-500 disabled:cursor-not-allowed disabled:opacity-60 dark:bg-slate-800 dark:text-slate-400 dark:hover:bg-rose-950/40 dark:hover:text-rose-300"
																				disabled={deadLetterOperationInProgress}
																				title="Drop"
																				onClick={() =>
																					handleDropSingle(
																						message.properties.messageId,
																						message.properties.sequenceNumber,
																					)
																				}
																			>
																				<span className="material-icons-round inline-block rotate-180 text-sm">
																					upload
																				</span>
																			</button>
																		) : null}
																		<button
																			type="button"
																			aria-label={isExpanded ? 'Collapse message details' : 'Expand message details'}
																			title={isExpanded ? 'Collapse' : 'Expand'}
																			className="inline-flex h-7 items-center rounded-lg bg-slate-100 px-2 text-[0.6875rem] font-medium text-slate-500 transition hover:bg-slate-200 hover:text-slate-700 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-brand-500 dark:bg-slate-800 dark:text-slate-300 dark:hover:bg-slate-700 dark:hover:text-white"
																			onClick={() => toggleExpandedRow(rowKey)}
																		>
																			<span className="material-icons-round text-sm">
																				{isExpanded ? 'keyboard_arrow_up' : 'keyboard_arrow_down'}
																			</span>
																		</button>
																	</div>
																</td>
															</tr>
															{isExpanded ? (
																<tr className="bg-slate-50/70 dark:bg-slate-950/50">
																	<td colSpan={peekedMessageColumnCount} className="max-w-0 px-4 py-4">
																		<div className="grid gap-6 xl:grid-cols-[minmax(0,0.95fr)_minmax(0,1.05fr)]">
																			<div className="overflow-hidden rounded-xl border border-slate-200 dark:border-slate-800">
																				<table className="min-w-full divide-y divide-slate-200 text-sm dark:divide-slate-800">
																					<thead className="bg-slate-50 text-slate-500 dark:bg-slate-950/40 dark:text-slate-400">
																						<tr>
																							<th className="px-4 py-2 text-left font-medium">Message Property</th>
																							<th className="px-4 py-2 text-left font-medium">Value</th>
																						</tr>
																					</thead>
																					<tbody className="divide-y divide-slate-100 dark:divide-slate-800">
																						{[...propertyRows]
																							.sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0))
																							.map(([label, value, rowClassName]) => (
																								<tr key={`${rowKey}-${label}`} className={rowClassName}>
																									<th className="w-44 whitespace-nowrap bg-white px-4 py-2 text-xs font-medium text-slate-700 dark:bg-slate-900 dark:text-slate-200">
																										{label}
																									</th>
																									<td className="px-4 py-2 text-xs text-slate-600 dark:text-slate-300">
																										{value}
																									</td>
																								</tr>
																							))}
																					</tbody>
																				</table>
																			</div>

																			<div>
																				{renderApplicationPropertiesTable(
																					message.applicationProperties,
																					'rounded-xl border border-dashed border-slate-300 bg-white px-4 py-6 text-center text-sm text-slate-500 dark:border-slate-700 dark:bg-slate-900 dark:text-slate-400',
																				)}
																			</div>
																		</div>

																		<JsonMessageBody body={message.body} className="mt-4" />
																	</td>
																</tr>
															) : null}
														</Fragment>
													);
												})}
											</tbody>
										</table>
									</div>
								) : (
									<div className="p-6">
										<div className="rounded-xl border border-dashed border-slate-300 bg-slate-50 px-4 py-8 text-center text-sm text-slate-500 dark:border-slate-700 dark:bg-slate-950/50 dark:text-slate-400">
											{bulkSuccessMessage ?? (isInitialActiveRefreshPending && !deadLetterMode
												? loadingMessage
												: deadLetterMode
													? 'No dead-lettered messages found.'
													: isTopic ? 'No scheduled messages found.' : 'No messages found.')}
										</div>
									</div>
								)}
							</section>
						</div>
					</main>
				</div>

				{pendingEntitySwitch && (
					<PromptDialogShell
						cancelClassName="mr-auto"
						title="Settle the locked message before switching"
						onCancel={cancelEntitySwitch}
						footerActions={
							<div className="ml-2 flex flex-wrap gap-2">
								<SettlementButtons
									disabled={!canSettleDisplayedMessage || anyActionPending}
									onSettle={(action) => void finishEntitySwitch(pendingEntitySwitch, action)}
								/>
							</div>
						}
					>
						<p className="mb-3 break-words text-sm text-slate-700 dark:text-slate-200">
							Switch to <strong>{pendingEntitySwitch.name}</strong>
						</p>
						<p className="text-sm text-slate-700 dark:text-slate-200">
							{canSettleDisplayedMessage
								? 'Choose how to settle the locked message, or cancel to stay on the current queue or subscription.'
								: 'The message lock expired. Close this dialog to select another queue or subscription.'}
						</p>
						<Alert className="mt-3" messages={errorMessages} tone="error" />
					</PromptDialogShell>
				)}

				{republishPrompt ? (
					<RepublishManualIdPrompt
						messageId={republishPrompt.messageId}
						onCancel={handleRepublishPromptCancel}
						onConfirm={handleManualPromptConfirm}
					/>
				) : null}

				{republishConfirmation !== null ? (
					<RepublishConfirmPrompt
						onCancel={handleRepublishCancel}
						onConfirm={handleRepublishConfirm}
						target={republishConfirmation.sequenceNumbers === null ? 'all' : 'loaded'}
						targetCount={republishConfirmation.sequenceNumbers?.length ?? loadedDeadLetterCount}
					/>
				) : null}

				{dropConfirmation !== null ? (
					<DropConfirmPrompt
						onCancel={handleDropCancel}
						onConfirm={handleDropConfirm}
						target={dropConfirmation.sequenceNumbers === null ? 'all' : 'loaded'}
						targetCount={dropConfirmation.sequenceNumbers?.length ?? loadedDeadLetterCount}
					/>
				) : null}

				{dropSingleTarget !== null ? (
					<DropSingleConfirmPrompt
						messageId={dropSingleTarget.messageId}
						onCancel={handleDropSingleCancel}
						onConfirm={handleDropSingleConfirm}
					/>
				) : null}
			</div>
		</AppLayout>
	);
}
