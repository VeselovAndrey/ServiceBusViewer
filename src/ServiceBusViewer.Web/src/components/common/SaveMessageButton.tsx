import { cx } from '../../lib/cx';
import { downloadJsonFile } from '../../lib/downloadJsonFile';
import { buildFullMessageJson } from '../../lib/messageJson';
import type { ReceivedMessageDto } from '../../types/serviceBus';

interface SaveMessageButtonProps {
	message?: ReceivedMessageDto | null;
	disabled?: boolean;
	className?: string;
}

export function SaveMessageButton({ message, disabled = false, className }: SaveMessageButtonProps) {
	const handleClick = () => {
		if (!message) {
			return;
		}

		const filename = message.properties.messageId?.trim() || 'message';
		downloadJsonFile(buildFullMessageJson(message), `${filename}.json`);
	};

	return (
		<button
			type="button"
			disabled={disabled || !message}
			title={message ? 'Save full message as a JSON file' : 'Receive a message first to save it as a JSON file'}
			className={cx(
				'inline-flex h-8 items-center justify-center gap-1.5 rounded-lg border border-slate-200 bg-white px-2.5 text-[0.6875rem] font-medium text-slate-700 enabled:hover:border-slate-300 enabled:hover:bg-slate-50 disabled:cursor-not-allowed disabled:opacity-50 dark:border-slate-800 dark:bg-slate-900 dark:text-slate-200 dark:enabled:hover:border-slate-700 dark:enabled:hover:bg-slate-800',
				className,
			)}
			onClick={handleClick}
		>
			<span className="material-icons-round text-sm" aria-hidden="true">download</span>
			Save as file
		</button>
	);
}
