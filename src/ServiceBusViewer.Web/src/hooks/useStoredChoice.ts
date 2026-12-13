import { useState } from 'react';

export function useStoredChoice<const T extends string>(
	key: string,
	defaultValue: T,
	choices: readonly T[],
	storage: 'localStorage' | 'sessionStorage' = 'localStorage',
) {
	const [value, setValue] = useState<T>(() => {
		try {
			const stored = window[storage].getItem(key);
			return choices.find((choice) => choice === stored) ?? defaultValue;
		} catch {
			return defaultValue;
		}
	});

	const setAndPersist = (nextValue: T) => {
		setValue(nextValue);
		try {
			window[storage].setItem(key, nextValue);
		} catch {
			// Keep the selection available for this session.
		}
	};

	return [value, setAndPersist] as const;
}
