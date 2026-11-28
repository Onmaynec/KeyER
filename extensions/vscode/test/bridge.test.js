'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const { EventEmitter } = require('node:events');
const Module = require('node:module');
const crypto = require('node:crypto');
const ranges = require('../range-session');

test('VS Code v3: tracked insertion, minimal repair, conflict detection and focus protection', async () => {
    let editorText = '';
    let activeEditor;
    let activeEditorChanged = () => {};
    let windowStateChanged = () => {};
    let selectionChanged = () => {};
    let changed = () => {};
    let closed = () => {};
    let socket;
    let editCount = 0;
    let lastEdit;
    let rejectEdit = false;
    const document = {
        uri: { scheme: 'untitled', toString: () => 'untitled:KeyER-test' },
        languageId: 'csharp', version: 1, isClosed: false, isReadonly: false, eol: 1,
        getText: () => editorText,
        offsetAt: position => position.character,
        positionAt: offset => ({ line: 0, character: offset })
    };
    const editor = {
        document,
        selections: [],
        options: { tabSize: 4, insertSpaces: true },
        edit: async callback => {
            if (rejectEdit) return false;
            callback({ replace: (range, text) => {
                lastEdit = { start: range.start.character, end: range.end.character, text };
                editCount++;
                change(lastEdit.start, lastEdit.end - lastEdit.start, text);
            } });
            return true;
        }
    };
    activeEditor = editor;

    function setCursor(offset) {
        const point = { line: 0, character: offset };
        editor.selections = [{ isEmpty: true, start: point, end: point, active: point }];
    }
    function reset(text = '', offset = 0) {
        editorText = text;
        document.version++;
        document.eol = 1;
        setCursor(offset);
        activeEditor = editor;
    }
    function change(offset, length, text, reason) {
        editorText = editorText.slice(0, offset) + text + editorText.slice(offset + length);
        document.version++;
        changed({ document, reason, contentChanges: [{ rangeOffset: offset, rangeLength: length, text }] });
        setCursor(offset + text.length);
    }
    const subscribe = callback => { callback(); return { dispose() {} }; };
    const vscode = {
        EndOfLine: { LF: 1, CRLF: 2 },
        TextEditorSelectionChangeKind: { Keyboard: 1, Mouse: 2, Command: 3 },
        StatusBarAlignment: { Left: 1 },
        Position: class Position { constructor(line, character) { this.line = line; this.character = character; } },
        Range: class Range { constructor(start, end) { this.start = start; this.end = end; } },
        window: {
            state: { focused: true },
            get activeTextEditor() { return activeEditor; },
            createOutputChannel: () => ({ appendLine() {}, dispose() {} }),
            createStatusBarItem: () => ({ text: '', tooltip: '', show() {}, dispose() {} }),
            showInformationMessage: async () => {},
            onDidChangeActiveTextEditor: listener => subscribe(() => activeEditorChanged = listener),
            onDidChangeWindowState: listener => subscribe(() => windowStateChanged = listener),
            onDidChangeTextEditorSelection: listener => subscribe(() => selectionChanged = listener)
        },
        workspace: {
            fs: { isWritableFileSystem: () => true },
            getConfiguration: () => ({ get: (_name, fallback) => fallback }),
            onDidCloseTextDocument: listener => subscribe(() => closed = listener),
            onDidChangeTextDocument: listener => subscribe(() => changed = listener)
        },
        commands: { registerCommand: () => ({ dispose() {} }) }
    };
    class Socket extends EventEmitter {
        constructor() {
            super(); this.destroyed = false; this.writable = true; this.messages = [];
        }
        setEncoding() { return this; }
        write(data) { this.messages.push(JSON.parse(data.trim())); return true; }
        destroy() { this.destroyed = true; this.writable = false; this.emit('close'); }
    }
    const net = { createConnection: () => { socket = new Socket(); return socket; } };
    const originalLoad = Module._load;
    Module._load = function (name, parent, isMain) {
        if (name === 'vscode') return vscode;
        if (name === 'node:net') return net;
        return originalLoad.call(this, name, parent, isMain);
    };
    let extension;
    try {
        delete require.cache[require.resolve('../extension.js')];
        extension = require('../extension.js');
    } finally { Module._load = originalLoad; }

    let id = 0;
    async function request(type, payload) {
        const requestId = ++id;
        socket.emit('data', JSON.stringify({ id: requestId, type, payload }) + '\n');
        for (let i = 0; i < 100; i++) {
            await new Promise(resolve => setImmediate(resolve));
            const response = socket.messages.find(m => m.replyTo === requestId);
            if (response) return response;
        }
        throw new Error('No response for request ' + requestId);
    }
    const prepare = (source, options = {}) => request('prepare', {
        protocol: 3, sessionId: crypto.randomUUID(), sourceLength: source.length,
        sourceHash: ranges.digest(source), ...options
    });
    const inspect = (session, source) => request('inspect', { sessionId: session.sessionId, source });
    const complete = (session, source, inspection, strategy = 'repair') => request('complete', {
        sessionId: session.sessionId, source, strategy,
        expectedVersion: inspection.version, inspectionId: inspection.inspectionId
    });
    const cancel = session => request('cancel', { sessionId: session.sessionId });
    const invalidated = session => socket.messages.some(x => x.type === 'invalidated' && x.sessionId === session.sessionId);

    try {
        extension.activate({ subscriptions: [] });
        socket.emit('connect');
        assert.equal(socket.messages[0].version, 3);

        // A new empty file can be repaired, but only after an actual inspection.
        reset();
        const hello = 'Hello, мир!\n';
        const p1 = await prepare(hello, { allowRepair: true });
        assert.equal(p1.ok, true);
        assert.equal(p1.protocol, 3);
        change(0, 0, 'Hello, мир! }\n');
        const i1 = await inspect(p1, hello);
        assert.equal(i1.matched, false);
        assert.equal(editorText, 'Hello, мир! }\n');
        assert.ok(i1.inspectionId);
        assert.equal((await complete(p1, hello, i1)).repaired, true);
        assert.equal(editorText, hello);
        assert.deepEqual(lastEdit, { start: 11, end: 13, text: '' });

        reset('before\nafter', 7);
        assert.equal((await prepare('test')).ok, false);
        const p2 = await prepare('test', { allowExisting: true, allowRepair: true });
        assert.equal(p2.existing, true);
        change(7, 0, 'teXXst');
        let check = await inspect(p2, 'test');
        assert.equal(check.rangeLength, 6);
        const editsBefore = editCount;
        assert.equal((await complete(p2, 'test', check)).matched, true);
        assert.equal(editorText, 'before\ntestafter');
        assert.equal(editCount, editsBefore + 1);
        assert.deepEqual(lastEdit, { start: 9, end: 11, text: '' });

        // CRLF offsets and Unicode are preserved around the insertion.
        reset('α\r\nΩ', 3);
        document.eol = 2;
        const p3 = await prepare('👩\n', { allowExisting: true, allowRepair: true });
        change(3, 0, '👨\r\n');
        check = await inspect(p3, '👩\n');
        assert.equal((await complete(p3, '👩\n', check)).repaired, true);
        assert.deepEqual(lastEdit, { start: 3, end: 5, text: '👩' });
        assert.equal(editorText, 'α\r\n👩\r\nΩ');

        // Existing text cannot be selected, deleted or edited during the session.
        reset('left|right', 4);
        const p4 = await prepare('abc', { allowExisting: true, allowRepair: true });
        change(4, 0, 'abc');
        change(0, 1, 'L');
        assert.ok(invalidated(p4));
        assert.equal((await inspect(p4, 'abc')).ok, false);
        assert.equal(editorText, 'Leftabc|right');
        reset('left|right', 4);
        const p5 = await prepare('abc', { allowExisting: true, allowRepair: true });
        setCursor(1);
        selectionChanged({ textEditor: editor, selections: editor.selections, kind: 1 });
        assert.ok(invalidated(p5));

        // Edits within the range after inspection invalidate it too.
        reset();
        const p6 = await prepare('abcd', { allowRepair: true });
        change(0, 0, 'wrong');
        check = await inspect(p6, 'abcd');
        change(0, 5, 'new user content');
        assert.ok(invalidated(p6));
        assert.equal((await complete(p6, 'abcd', check)).ok, false);
        assert.equal(editorText, 'new user content');

        // The client's approved source and inspection are bound by hash and nonce.
        reset();
        const p7 = await prepare('abcd', { allowRepair: true });
        change(0, 0, 'wrong');
        assert.equal((await inspect(p7, 'xxxx')).ok, false);
        check = await inspect(p7, 'abcd');
        assert.equal((await complete(p7, 'abcd', { ...check, inspectionId: 'stale' })).ok, false);
        assert.equal(editorText, 'wrong');

        reset();
        const p8 = await prepare('abcd');
        change(0, 0, 'wrong');
        check = await inspect(p8, 'abcd');
        assert.equal((await complete(p8, 'abcd', check)).ok, false);
        assert.equal(editorText, 'wrong');

        reset();
        const p9 = await prepare('abcd');
        change(0, 0, 'abcd');
        assert.equal((await inspect(p9, 'abcd')).matched, true);
        await cancel(p9);
        assert.equal((await inspect(p9, 'abcd')).ok, false);

        // Same document in another split editor is not the original target.
        reset();
        const p10 = await prepare('abcd');
        activeEditor = { ...editor };
        activeEditorChanged();
        assert.ok(invalidated(p10));

        reset();
        const p11 = await prepare('abcd');
        vscode.window.state.focused = false;
        windowStateChanged({ focused: false });
        assert.ok(invalidated(p11));
        vscode.window.state.focused = true;
        reset();
        const p12 = await prepare('abcd');
        closed(document);
        assert.ok(invalidated(p12));

        reset();
        const p13 = await prepare('abcd', { allowRepair: true });
        await cancel(p13);
        const p14 = await prepare('abcd', { allowRepair: true });
        change(0, 0, 'wrong');
        check = await inspect(p14, 'abcd');
        assert.equal((await complete(p13, 'abcd', check)).ok, false);
        await cancel(p13);
        rejectEdit = true;
        assert.equal((await complete(p14, 'abcd', check)).ok, false);
        assert.equal(editorText, 'wrong');
        rejectEdit = false;

        reset();
        const p15 = await prepare('abcd');
        change(0, 0, 'a');
        change(0, 1, '', 1); // Undo/redo, even within range.
        assert.ok(invalidated(p15));

        reset();
        const p16 = await prepare('abcd', { allowRepair: true });
        change(0, 0, 'wrong');
        editorText = 'untracked'; // no change event; snapshot still fails closed
        assert.equal((await inspect(p16, 'abcd')).ok, false);
        await cancel(p16);

    } finally { extension.deactivate(); }
});

test('minimal UTF-16 edit roundtrips thousands of deterministic pairs', () => {
    const samples = ['', 'abc', 'a\r\nb', 'абв', '👩🏽‍💻', '👨', 'x👩\r\nY', 'x👨\r\nZ', 'e\u0301'];
    let count = 0;
    for (const prefix of samples)
        for (const suffix of samples)
            for (const oldValue of samples)
                for (const newValue of samples) {
                    const actual = prefix + oldValue + suffix;
                    const expected = prefix + newValue + suffix;
                    const edit = ranges.minimalEdit(actual, expected);
                    assert.equal(actual.slice(0, edit.start) + edit.text + actual.slice(edit.end), expected);
                    count++;
                }
    assert.equal(count, 6561);
});
