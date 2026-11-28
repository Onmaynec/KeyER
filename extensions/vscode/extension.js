'use strict';

const vscode = require('vscode');
const net = require('node:net');
const crypto = require('node:crypto');
const ranges = require('./range-session');

const PIPE = '\\\\.\\pipe\\KeyER.IdeBridge.v3';
const MAX_LINE = 2_000_000;
const RECONNECT_MS = 1600;

let socket = null;
let buffer = '';
let pendingChain = Promise.resolve();
let activeSession = null;
let disposed = false;
let reconnectTimer = null;
let output;
let status;

function setStatus(connected) {
    if (!status) return;
    status.text = connected ? '$(check) KeyER IDE' : '$(debug-disconnect) KeyER IDE';
    status.tooltip = connected
        ? 'KeyER: соединение с Windows-приложением установлено'
        : 'KeyER: нет соединения с приложением, проверьте его запуск';
}

function send(message) {
    if (!socket || socket.destroyed || !socket.writable) return false;
    const line = JSON.stringify(message);
    if (line.length > MAX_LINE) return false;
    socket.write(line + '\n', 'utf8');
    return true;
}

function reply(id, ok, result = {}) {
    send({ replyTo: id, ok, ...result });
}

function invalidate(reason) {
    if (!activeSession) return;
    const sessionId = activeSession.id;
    activeSession = null;
    send({ type: 'invalidated', sessionId, reason });
}

function currentEditor() {
    if (!vscode.window.state.focused) return undefined;
    return vscode.window.activeTextEditor;
}

function isSameSessionEditor() {
    const editor = currentEditor();
    return activeSession && editor &&
        editor === activeSession.editor && editor.document === activeSession.document &&
        editor.document.uri.toString() === activeSession.uri;
}

function takeConfig(editor) {
    const config = vscode.workspace.getConfiguration('editor', editor.document.uri);
    return {
        language: editor.document.languageId,
        autoIndent: config.get('autoIndent', 'advanced'),
        autoClosingBrackets: config.get('autoClosingBrackets', 'languageDefined'),
        autoClosingQuotes: config.get('autoClosingQuotes', 'languageDefined'),
        formatOnType: config.get('formatOnType', false),
        formatOnPaste: config.get('formatOnPaste', false),
        acceptSuggestionOnEnter: config.get('acceptSuggestionOnEnter', 'on'),
        tabSize: editor.options.tabSize,
        insertSpaces: editor.options.insertSpaces,
        eol: editor.document.eol
    };
}

function prepare(id, payload) {
    if (activeSession) {
        reply(id, false, { error: 'Другая IDE-сессия ещё не завершена.' });
        return;
    }
    const editor = currentEditor();
    if (!editor) {
        reply(id, false, { error: 'Окно VS Code должно быть активным.' });
        return;
    }
    const document = editor.document;
    if (vscode.workspace.fs?.isWritableFileSystem(document.uri.scheme) === false) {
        reply(id, false, { error: 'Целевой документ доступен только для чтения.' });
        return;
    }
    const session = ranges.createSession(editor, payload);
    if (session.error) { reply(id, false, { error: session.error }); return; }
    activeSession = session;
    reply(id, true, {
        sessionId: session.id, protocol: 3, existing: session.existing,
        editor: takeConfig(editor),
        message: session.existing ? 'Диапазон вставки подтверждён.' : 'Пустой редактор подтверждён.'
    });
}

function validateSession(id, payload) {
    // A late request must never invalidate a different, newer session.
    if (!activeSession || !payload || payload.sessionId !== activeSession.id) {
        reply(id, false, { error: 'Сессия уже завершена или не совпадает.' });
        return undefined;
    }
    if (!isSameSessionEditor()) {
        invalidate('active-editor-changed');
        reply(id, false, { error: 'Активный редактор изменился, сверка отменена.' });
        return undefined;
    }
    if (!ranges.validSource(activeSession, payload.source)) {
        reply(id, false, { error: 'Исходник не совпадает с подготовленной сессией.' });
        return undefined;
    }
    return activeSession;
}

function inspect(id, payload) {
    const session = validateSession(id, payload);
    if (!session) return;
    const actual = ranges.snapshot(session);
    if (actual === null) {
        invalidate('protected-document-changed');
        reply(id, false, { error: 'Защищённый текст или версия документа изменились.' });
        return;
    }
    const matched = ranges.normalize(actual) === payload.source;
    const inspectionId = crypto.randomUUID();
    session.inspection = { id: inspectionId, version: session.version, actual };
    reply(id, true, { matched, repaired: false, version: session.version,
        inspectionId, length: payload.source.length, rangeLength: actual.length });
}

async function complete(id, payload, connection) {
    const session = validateSession(id, payload);
    if (!session) return;
    const editor = session.editor;
    const document = session.document;
    const actual = ranges.snapshot(session);
    const inspected = session.inspection;
    if (actual === null || !inspected || inspected.id !== payload.inspectionId ||
        inspected.version !== payload.expectedVersion || session.version !== inspected.version ||
        inspected.actual !== actual || connection !== socket || connection.destroyed ||
        !isSameSessionEditor() || document.isReadonly ||
        vscode.workspace.fs?.isWritableFileSystem(document.uri.scheme) === false) {
        invalidate('stale-inspection');
        reply(id, false, { error: 'Документ или сверка изменились. Исправление отменено.' });
        return;
    }
    const expected = payload.source;
    const matched = ranges.normalize(actual) === expected;
    if (matched || payload.strategy !== 'repair') {
        activeSession = null;
        reply(id, true, { matched, repaired: false, length: expected.length });
        return;
    }
    if (!session.allowRepair) {
        activeSession = null;
        reply(id, false, { error: 'Исправление не было разрешено при подготовке сессии.' });
        return;
    }
    const documentEol = document.eol === vscode.EndOfLine.CRLF ? '\r\n' : '\n';
    const fixedText = expected.replace(/\n/g, documentEol);
    const edit = ranges.minimalEdit(actual, fixedText);
    const start = document.positionAt(session.start + edit.start);
    const end = document.positionAt(session.start + edit.end);
    // editor.edit binds the operation to its current document version. Retire
    // the session before the asynchronous edit event; do not retry on conflict.
    activeSession = null;
    const applied = await editor.edit(builder => {
        builder.replace(new vscode.Range(start, end), edit.text);
    }, { undoStopBefore: true, undoStopAfter: true });

    if (connection !== socket || connection.destroyed) return;
    if (!applied) {
        reply(id, false, { error: 'VS Code отклонил исправление. Повторной попытки не будет.' });
        return;
    }
    const verified = document.getText() === session.prefix + fixedText + session.suffix;
    reply(id, true, { matched: verified, repaired: verified, length: expected.length });
}

async function handle(message, connection) {
    if (!message || !Number.isSafeInteger(message.id) || typeof message.type !== 'string')
        return;
    try {
        if (message.type === 'prepare') {
            prepare(message.id, message.payload);
        } else if (message.type === 'inspect') {
            inspect(message.id, message.payload);
        } else if (message.type === 'complete') {
            await complete(message.id, message.payload, connection);
        } else if (message.type === 'cancel') {
            if (activeSession && message.payload &&
                activeSession.id === message.payload.sessionId) activeSession = null;
            reply(message.id, true);
        } else if (message.type === 'ping') {
            reply(message.id, true, { extension: 'KeyER VS Code', version: 3 });
        } else {
            reply(message.id, false, { error: 'Unknown request.' });
        }
    } catch (error) {
        output.appendLine('IDE bridge error: ' + (error && error.name ? error.name : 'unknown'));
        reply(message.id, false, { error: 'Не удалось выполнить операцию в VS Code.' });
    }
}

function connect() {
    if (disposed || socket) return;

    const connection = net.createConnection(PIPE);
    connection.setEncoding('utf8'); // Preserve Unicode across network chunk boundaries.
    socket = connection;
    buffer = '';

    connection.on('connect', () => {
        setStatus(true);
        send({ type: 'hello', version: 3 });
    });

    connection.on('data', chunk => {
        buffer += chunk.toString('utf8');
        if (buffer.length > MAX_LINE) {
            connection.destroy();
            return;
        }
        let newline;
        while ((newline = buffer.indexOf('\n')) >= 0) {
            const line = buffer.slice(0, newline);
            buffer = buffer.slice(newline + 1);
            if (!line.trim()) continue;
            try {
                const message = JSON.parse(line);
                pendingChain = pendingChain.then(() => {
                    if (socket === connection && !connection.destroyed) return handle(message, connection);
                }).catch(error => {
                    output.appendLine('Protocol error: ' + (error && error.name ? error.name : 'unknown'));
                });
            } catch (_) {
                connection.destroy();
                return;
            }
        }
    });

    connection.on('error', error => {
        if (error.code !== 'ENOENT' && error.code !== 'ECONNREFUSED')
            output.appendLine('Connection error: ' + (error.code || 'unknown'));
    });

    connection.on('close', () => {
        if (socket === connection) socket = null;
        buffer = '';
        activeSession = null;
        setStatus(false);
        if (!disposed) reconnectTimer = setTimeout(connect, RECONNECT_MS);
    });
}

function activate(context) {
    output = vscode.window.createOutputChannel('KeyER IDE');
    status = vscode.window.createStatusBarItem(vscode.StatusBarAlignment.Left, 30);
    setStatus(false);
    status.show();
    context.subscriptions.push(output, status);

    context.subscriptions.push(
        vscode.commands.registerCommand('keyerBridge.showStatus', () => {
            vscode.window.showInformationMessage(socket && !socket.destroyed
                ? 'KeyER подключён. Выберите разрешённое поле и запустите набор через глобальную клавишу KeyER.'
                : 'KeyER не подключён. Запустите KeyER и убедитесь, что права процессов совпадают.');
        }),
        vscode.window.onDidChangeActiveTextEditor(() => {
            if (activeSession && !isSameSessionEditor()) invalidate('active-editor-changed');
        }),
        vscode.window.onDidChangeWindowState(state => {
            if (!state.focused) invalidate('window-deactivated');
        }),
        vscode.window.onDidChangeTextEditorSelection(event => {
            const session = activeSession;
            if (!session || event.textEditor !== session.editor) return;
            const document = session.document;
            if ((event.kind !== undefined && event.kind === vscode.TextEditorSelectionChangeKind?.Mouse) ||
                event.selections.length !== 1 ||
                document.version !== session.version ||
                event.selections.some(selection =>
                    document.offsetAt(selection.start) < session.start ||
                    document.offsetAt(selection.end) > session.end))
                invalidate('selection-outside-insertion');
        }),
        vscode.workspace.onDidChangeTextDocument(event => {
            if (activeSession && !ranges.trackChange(activeSession, event))
                invalidate('protected-document-changed');
        }),
        vscode.workspace.onDidCloseTextDocument(document => {
            if (activeSession && activeSession.document === document)
                invalidate('document-closed');
        })
    );

    connect();
}

function deactivate() {
    disposed = true;
    clearTimeout(reconnectTimer);
    activeSession = null;
    if (socket) socket.destroy();
    socket = null;
}

module.exports = { activate, deactivate };
