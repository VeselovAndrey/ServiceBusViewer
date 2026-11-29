import { useState } from 'react';

export function useStoredChoice<const T extends string>(
	key: string,
	defaultValue: T,
	choices: readonly T[],
) {
	const [value, setValue] = useState<T>(() => {
		try {
			const stored = window.localStorage.getItem(key);
			return choices.find((choice) => choice === stored) ?? defaultValue;
		} catch {
			return defaultValue;
		}
	});

	const setAndPersist = (nextValue: T) => {
		setValue(nextValue);
		try {
			window.localStorage.setItem(key, nextValue);
		} catch {
			// Keep the selection available for this session.
		}
	};

	return [value, setAndPersist] as const;
}
