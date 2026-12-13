import { backendOrigin } from './backend-process.mjs';

export function isTrustedUrl(value, origin = backendOrigin) {
  // Check the literal host first; URL parsing can normalize alternative loopback forms.
  if (typeof value !== 'string' || !value.startsWith(origin)
    || !/^(?:[/?#]|$)/.test(value.slice(origin.length))) return false;
  try {
    const url = new URL(value);
    return url.origin === origin && !url.username && !url.password;
  } catch {
    return false;
  }
}

export function allowClipboard({ owned, currentUrl, permission, requestingUrl, embeddingOrigin, isMainFrame }, origin) {
  const allowedPermissions = ['clipboard-read', 'clipboard-sanitized-write'];
  return owned === true
    && isMainFrame === true
    && allowedPermissions.includes(permission)
    && isTrustedUrl(currentUrl, origin)
    && isTrustedUrl(requestingUrl, origin)
    && (embeddingOrigin === undefined || isTrustedUrl(embeddingOrigin, origin));
}

export function protectContents(contents, origin) {
  // Keep renderer navigation inside the backend origin and deny embedded content.
  contents.setWindowOpenHandler(() => ({ action: 'deny' }));
  contents.on('will-attach-webview', event => event.preventDefault());
  for (const name of ['will-navigate', 'will-frame-navigate', 'will-redirect']) {
    contents.on(name, (event, url) => {
      if (!isTrustedUrl(event.url ?? url, origin)) event.preventDefault();
    });
  }
}
