export function downloadJsonFile(json: string, filename: string): void {
	const url = URL.createObjectURL(new Blob([json], { type: 'application/json' }));
	const link = document.createElement('a');
	link.href = url;
	link.download = filename;
	link.hidden = true;

	try {
		document.body.append(link);
		link.click();
	} finally {
		link.remove();
		// Give the browser time to start the download before releasing the URL.
		window.setTimeout(() => URL.revokeObjectURL(url), 1000);
	}
}
