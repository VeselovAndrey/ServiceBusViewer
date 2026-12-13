import { app, BrowserWindow, dialog, screen, session } from 'electron';
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { createBackendProcess } from './backend-process.mjs';
import { allowClipboard, isTrustedUrl, protectContents } from './shell-policy.mjs';
import { clampWindowSize, createWindowSizeStore } from './window-size.mjs';

const applicationIcon = fileURLToPath(new URL('../assets/app-logo.png', import.meta.url));
const userData = app.getPath('userData');
const singleInstance = useSingleInstance();
const partition = singleInstance ? 'persist:servicebusviewer' : 'servicebusviewer';

let window;
let backend;
let backendOrigin;
let ready = false;
let quitting = false;
let mayQuit = false;
let cleanup;
let failed = false;
let windowSizeStore;

function useSingleInstance() {
  try {
    const directory = app.isPackaged ? path.dirname(process.execPath) : app.getAppPath();
    const settings = JSON.parse(readFileSync(path.join(directory, 'desktop-settings.json'), 'utf8'));
    return settings?.instanceMode === 'single';
  } catch {
    return false;
  }
}

function stopBackend() {
  // Share one shutdown promise so every quit path waits for the same child.
  cleanup ??= backend?.stop() ?? Promise.resolve();
  return cleanup;
}

async function quit() {
  if (quitting) return;
  quitting = true;
  windowSizeStore?.flush();
  try {
    await stopBackend();
  } catch {
    dialog.showErrorBox(
      'Service Bus Viewer could not stop',
      'The owned backend did not finish stopping. Close this desktop instance before retrying.',
    );
  } finally {
    mayQuit = true;
    app.quit();
  }
}

async function fail(stage) {
  if (failed || quitting) return;
  failed = true;
  ready = false;
  // Never display exception text, process output, URLs or connection settings.
  window?.destroy();
  window = undefined;
  try {
    await stopBackend();
  } catch {
    // quit reports cleanup failures below.
  }
  dialog.showErrorBox(
    'Service Bus Viewer could not continue',
    stage === 'backend'
      ? `The local backend could not start or stopped unexpectedly. ${singleInstance ? 'Check that port 5277 is free. ' : ''}Run npm run stage in the desktop project and retry. Startup must complete within 30 seconds.`
      : 'The application window could not load or its renderer stopped. Close the desktop application, run npm run stage in the desktop project, and retry.',
  );
  await quit();
}

async function openWindow() {
  if (quitting || failed || !ready || window) return;
  // Center the restored size on the display the user is currently working on.
  const workArea = screen.getDisplayNearestPoint(screen.getCursorScreenPoint()).workArea;
  const { width, height } = clampWindowSize(windowSizeStore.load(), workArea);
  const created = new BrowserWindow({
    width,
    height,
    show: false,
    icon: applicationIcon,
    x: workArea.x + Math.floor((workArea.width - width) / 2),
    y: workArea.y + Math.floor((workArea.height - height) / 2),
    webPreferences: {
      partition,
      nodeIntegration: false,
      contextIsolation: true,
      sandbox: true,
      webviewTag: false,
    },
  });
  if (process.platform !== 'darwin') created.removeMenu();
  window = created;
  // Remember user resizes, without replacing the preference when a display clamps it.
  let observedSize = { width, height };
  created.on('resize', () => {
    if (created.isMinimized() || created.isMaximized() || created.isFullScreen()) return;
    const size = created.getNormalBounds();
    if (size.width === observedSize.width && size.height === observedSize.height) return;
    observedSize = { width: size.width, height: size.height };
    windowSizeStore.remember(observedSize);
  });
  created.on('close', () => windowSizeStore.flush());
  protectContents(created.webContents, backendOrigin);
  created.on('closed', () => {
    if (window === created) window = undefined;
  });
  created.webContents.on('render-process-gone', () => {
    void fail('window');
  });
  created.webContents.on('did-fail-load', (_event, code, _description, _url, isMainFrame) => {
    if (isMainFrame && code !== -3) void fail('window');
  });
  try {
    await created.loadURL(backendOrigin);
    if (!quitting && !failed && !created.isDestroyed()) created.show();
  } catch {
    // Closing during loading is ordinary shutdown, including macOS last-window close.
    if (!created.isDestroyed()) await fail('window');
  }
}

if (singleInstance && !app.requestSingleInstanceLock()) {
  app.quit();
} else {
  app.on('second-instance', () => {
    if (quitting || failed) return;
    if (window && !window.isDestroyed()) {
      if (window.isMinimized()) window.restore();
      window.show();
      window.focus();
    } else {
      void openWindow();
    }
  });
  app.on('before-quit', event => {
    // Delay Electron's final exit until the owned backend has finished stopping.
    if (!mayQuit) {
      event.preventDefault();
      void quit();
    }
  });
  app.on('window-all-closed', () => {
    if (process.platform !== 'darwin' && !failed) void quit();
  });
  app.on('activate', () => {
    void openWindow();
  });
  app.whenReady().then(async () => {
    if (quitting) return;
    windowSizeStore = createWindowSizeStore(userData, { shared: !singleInstance });
    if (process.platform === 'darwin') app.dock.setIcon(applicationIcon);

    // Electron checks clipboard access through both hooks; each requires our
    // current window, trusted origin, and top-level frame.
    const browserSession = session.fromPartition(partition);
    const permitted = (contents, permission, requestingUrl, details) => allowClipboard({
      owned: Boolean(window && !window.isDestroyed() && contents === window.webContents),
      currentUrl: contents && !contents.isDestroyed() ? contents.getURL() : '',
      permission,
      requestingUrl,
      embeddingOrigin: details.embeddingOrigin,
      isMainFrame: details.isMainFrame,
    }, backendOrigin);
    browserSession.setPermissionCheckHandler((contents, permission, origin, details) =>
      Boolean(backendOrigin) && isTrustedUrl(origin, backendOrigin) && permitted(contents, permission, details.requestingUrl, details));
    browserSession.setPermissionRequestHandler((contents, permission, callback, details) =>
      callback(permitted(contents, permission, details.requestingUrl, details)));

    backend = createBackendProcess({
      isPackaged: app.isPackaged,
      resourcesPath: process.resourcesPath,
      dynamicPort: !singleInstance,
    });
    backend.onFailure(() => {
      void fail('backend');
    });
    try {
      backendOrigin = await backend.start();
      if (quitting || failed) return;
      ready = true;
      await openWindow();
    } catch {
      await fail('backend');
    }
  }).catch(() => {
    void fail('window');
  });
}
