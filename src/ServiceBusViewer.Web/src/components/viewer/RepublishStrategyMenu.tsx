import {
	useEffect,
	useLayoutEffect,
	useId,
	useRef,
	useState,
	type CSSProperties,
	type ReactNode,
} from 'react';
import { cx } from '../../lib/cx';
import type { RepublishMessageIdStrategy } from '../../types/serviceBus';

export interface RepublishStrategyOption {
	description: string;
	value: RepublishMessageIdStrategy;
}

export interface ActionMenuOption<T extends string> {
	description?: string;
	disabled?: boolean;
	label?: string;
	value: T;
}

export const republishStrategyOptions: RepublishStrategyOption[] = [
	{ value: 'KeepOriginal', description: 'Keep the original id.' },
	{ value: 'AutoGenerate', description: 'Let Service Bus generate a new id.' },
	{ value: 'Guid', description: 'Use a new random GUID.' },
	{ value: 'GuidV7', description: 'Use a new time-ordered GUID v7.' },
	{ value: 'Manual', description: 'Type an id for this message.' },
];

interface ActionDropdownMenuProps<T extends string> {
	align: 'left' | 'right';
	ariaBusy?: boolean;
	buttonClassName: string;
	buttonContent: ReactNode;
	buttonTitle?: string;
	disabled?: boolean;
	menuTitle?: string;
	options: ActionMenuOption<T>[];
	selectionLabel?: string;
	selectionOptions?: ActionMenuOption<string>[];
	selectionValue?: string;
	onPick: (value: T) => void;
	onSelectionPick?: (value: string) => void;
}

type RepublishStrategyMenuProps = ActionDropdownMenuProps<RepublishMessageIdStrategy>;

const EDGE_OFFSET_PX = 4;

export function ActionDropdownMenu<T extends string>({
	align,
	ariaBusy = false,
	buttonClassName,
	buttonContent,
	buttonTitle,
	disabled = false,
	menuTitle,
	options,
	selectionLabel,
	selectionOptions,
	selectionValue,
	onPick,
	onSelectionPick,
}: ActionDropdownMenuProps<T>) {
	const triggerId = useId();
	const menuId = useId();
	const buttonRef = useRef<HTMLButtonElement>(null);
	const menuRef = useRef<HTMLDivElement>(null);
	const focusMenuOnOpenRef = useRef(false);
	const [open, setOpen] = useState(false);
	const [position, setPosition] = useState<CSSProperties | null>(null);
	const supportsNativeFocusgroup = () => 'focusGroup' in HTMLElement.prototype;

	const focusMenuItem = (item: HTMLButtonElement | null) => {
		if (item === null) {
			return;
		}

		if (!supportsNativeFocusgroup()) {
			menuRef.current?.querySelectorAll<HTMLButtonElement>('button').forEach((button) => {
				button.tabIndex = button === item ? 0 : -1;
			});
		}

		item.focus({ preventScroll: true });
	};

	const toggleOpen = () => {
		if (open) {
			setOpen(false);
			return;
		}

		const rect = buttonRef.current?.getBoundingClientRect();
		if (rect === undefined) {
			return;
		}

		setPosition({
			top: rect.bottom + EDGE_OFFSET_PX,
			...(align === 'right' ? { right: window.innerWidth - rect.right } : { left: rect.left }),
		});
		setOpen(true);
	};

	const handleTriggerKeyDown = (event: React.KeyboardEvent<HTMLButtonElement>) => {
		if (event.key === 'ArrowDown') {
			event.preventDefault();
			if (!open) {
				focusMenuOnOpenRef.current = true;
				toggleOpen();
			} else {
				focusMenuItem(menuRef.current?.querySelector<HTMLButtonElement>('button:not(:disabled)') ?? null);
			}
			return;
		}

		if (!open && (event.key === 'Enter' || event.key === ' ')) {
			focusMenuOnOpenRef.current = true;
		}
	};

	useLayoutEffect(() => {
		if (!open || menuRef.current === null) {
			return;
		}

		if (!supportsNativeFocusgroup()) {
			const menu = menuRef.current;
			menu.setAttribute('role', 'menu');
			const buttons = [...menu.querySelectorAll<HTMLButtonElement>('button')];
			buttons.forEach((button, index) => {
				if (!button.hasAttribute('role')) {
					button.setAttribute('role', 'menuitem');
				}
				button.tabIndex = index === 0 && !button.disabled ? 0 : -1;
			});
		}

		if (focusMenuOnOpenRef.current) {
			focusMenuOnOpenRef.current = false;
			focusMenuItem(menuRef.current.querySelector<HTMLButtonElement>('button:not(:disabled)'));
		}
	}, [open]);

	// Flip the menu above the button when it would overflow the viewport bottom.
	useLayoutEffect(() => {
		if (!open || position === null || menuRef.current === null) {
			return;
		}

		const menuRect = menuRef.current.getBoundingClientRect();
		if (menuRect.bottom > window.innerHeight - EDGE_OFFSET_PX) {
			const rect = buttonRef.current?.getBoundingClientRect();
			if (rect !== undefined) {
				setPosition({ ...position, top: rect.top - menuRect.height - EDGE_OFFSET_PX });
			}
		}
	}, [open, position]);

	useEffect(() => {
		if (!open) {
			return;
		}

		const close = () => setOpen(false);
		const handleKeyDown = (event: KeyboardEvent) => {
			if (event.key === 'Escape') {
				event.stopPropagation();
				setOpen(false);
				buttonRef.current?.focus();
			}
		};
		const handlePointerDown = (event: Event) => {
			const target = event.target as Node;
			if (menuRef.current?.contains(target) || buttonRef.current?.contains(target)) {
				return;
			}

			setOpen(false);
		};
		const handleFocusIn = (event: FocusEvent) => {
			const target = event.target;
			if (!(target instanceof Node) || menuRef.current?.contains(target) || buttonRef.current?.contains(target)) {
				return;
			}

			setOpen(false);
		};
		const handleMenuKeyDown = (event: KeyboardEvent) => {
			if (supportsNativeFocusgroup() || !['ArrowDown', 'ArrowUp', 'Home', 'End'].includes(event.key)) {
				return;
			}

			const buttons = [...(menuRef.current?.querySelectorAll<HTMLButtonElement>('button:not(:disabled)') ?? [])];
			const currentIndex = buttons.indexOf(document.activeElement as HTMLButtonElement);
			if (currentIndex < 0 || buttons.length === 0) {
				return;
			}

			const nextIndex = event.key === 'Home'
				? 0
				: event.key === 'End'
					? buttons.length - 1
					: (currentIndex + (event.key === 'ArrowUp' ? -1 : 1) + buttons.length) % buttons.length;
			event.preventDefault();
			event.stopImmediatePropagation();
			focusMenuItem(buttons[nextIndex]);
		};

		const menu = menuRef.current;
		menu?.addEventListener('keydown', handleMenuKeyDown, true);

		window.addEventListener('scroll', close, true);
		window.addEventListener('resize', close);
		document.addEventListener('keydown', handleKeyDown, true);
		document.addEventListener('pointerdown', handlePointerDown, true);
		document.addEventListener('focusin', handleFocusIn, true);
		return () => {
			menu?.removeEventListener('keydown', handleMenuKeyDown, true);
			window.removeEventListener('scroll', close, true);
			window.removeEventListener('resize', close);
			document.removeEventListener('keydown', handleKeyDown, true);
			document.removeEventListener('pointerdown', handlePointerDown, true);
			document.removeEventListener('focusin', handleFocusIn, true);
		};
	}, [open]);

	return (
		<>
			<button
				ref={buttonRef}
				id={triggerId}
				type="button"
				aria-busy={ariaBusy || undefined}
				aria-expanded={open}
				aria-haspopup="menu"
				aria-controls={menuId}
				aria-label={buttonTitle}
				className={cx(buttonClassName, open ? 'ring-2 ring-brand-500/40' : '')}
				disabled={disabled}
				title={buttonTitle}
				onClick={toggleOpen}
				onKeyDown={handleTriggerKeyDown}
			>
				{buttonContent}
			</button>

			{open && position !== null ? (
				<div
					ref={menuRef}
					id={menuId}
					role="menu"
					aria-labelledby={triggerId}
					{...({ focusgroup: 'menu nomemory' } as Record<string, string>)}
					className={cx(
						'fixed z-50 w-72 overflow-hidden rounded-2xl border border-slate-200 bg-white py-1.5 shadow-xl',
						'dark:border-slate-800 dark:bg-slate-900',
					)}
					style={position}
				>
					{menuTitle ? (
						<div role="presentation" className="border-b border-slate-200 px-4 py-2 text-[0.6875rem] font-bold uppercase tracking-[0.18em] text-slate-400 dark:border-slate-800 dark:text-slate-500">
							{menuTitle}
						</div>
					) : null}
					{selectionOptions && selectionOptions.length > 0 ? (
						<>
							<div role="group" aria-label={selectionLabel ?? 'Options'}>
								{selectionOptions.map((option) => (
									<button
										key={option.value}
										type="button"
										role="menuitemradio"
										aria-checked={selectionValue === option.value}
										disabled={option.disabled}
										className="action-menu-radio block w-full px-4 py-2.5 text-left text-xs font-semibold text-slate-700 transition hover:bg-slate-50 focus-visible:bg-slate-50 focus-visible:outline-none dark:text-slate-200 dark:hover:bg-slate-800/60 dark:focus-visible:bg-slate-800/60"
										onPointerMove={(event) => focusMenuItem(event.currentTarget)}
										onClick={() => onSelectionPick?.(option.value)}
									>
										{option.label ?? option.value}
									</button>
								))}
							</div>
							<hr aria-hidden="true" className="my-1.5 border-0 border-t border-slate-200 dark:border-slate-800" />
						</>
					) : null}
					{options.map((option) => (
						<button
							key={option.value}
							type="button"
							role="menuitem"
							disabled={option.disabled}
							className="block w-full px-4 py-2.5 text-left transition hover:bg-slate-50 focus-visible:bg-slate-50 focus-visible:outline-none dark:hover:bg-slate-800/60 dark:focus-visible:bg-slate-800/60"
							onPointerMove={(event) => focusMenuItem(event.currentTarget)}
							onClick={() => {
								setOpen(false);
								onPick(option.value);
							}}
						>
							<span className="block text-xs font-semibold text-slate-700 dark:text-slate-200">
								{option.label ?? option.value}
							</span>
							{option.description ? (
								<span className="mt-0.5 block text-xs text-slate-500 dark:text-slate-400">
									{option.description}
								</span>
							) : null}
						</button>
					))}
				</div>
			) : null}
		</>
	);
}

export function RepublishStrategyMenu(props: RepublishStrategyMenuProps) {
	return <ActionDropdownMenu {...props} />;
}
