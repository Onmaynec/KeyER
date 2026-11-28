'use strict';

const crypto = require('node:crypto');
const MAX_SOURCE = 250000;
const MAX_DOCUMENT = 500000;

function normalize(text) { return text.replace(/\r\n?/g, '\n'); }
function digest(text) { return crypto.createHash('sha256').update(text, 'utf8').digest('hex'); }

// Offsets are raw UTF-16 document offsets, including CRLF. Source hashes use
// normalized LF. The prefix and suffix are immutable throughout the session.
function createSession(editor, payload) {
    if (!payload || payload.protocol !== 3 ||
        typeof payload.sessionId !== 'string' ||
        !/^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(payload.sessionId) ||
        !Number.isSafeInteger(payload.sourceLength) ||
        payload.sourceLength <= 0 || payload.sourceLength > MAX_SOURCE ||
        typeof payload.sourceHash !== 'string' || !/^[a-f0-9]{64}$/.test(payload.sourceHash))
        return { error: 'Неверные параметры сессии. Требуется KeyER 1.4.0.' };
    const doc = editor.document;
    const text = doc.getText();
    const selections = editor.selections;
    if (doc.isClosed || doc.isReadonly || selections.length !== 1 || !selections[0].isEmpty ||
        text.length > MAX_DOCUMENT)
        return { error: 'Нужен доступный текстовый документ до 500 000 символов, один курсор без выделения.' };
    const start = doc.offsetAt(selections[0].active);
    if (!Number.isSafeInteger(start) || start < 0 || start > text.length ||
        !safeBoundary(text, start))
        return { error: 'Курсор находится вне допустимой границы текста.' };
    if (text.length !== 0 && payload.allowExisting !== true)
        return { error: 'Откройте пустой документ или явно разрешите проверку диапазона в профиле.' };
    return {
        id: payload.sessionId, editor, document: doc, uri: doc.uri.toString(),
        start, end: start, prefix: text.slice(0, start), suffix: text.slice(start),
        version: doc.version, sourceLength: payload.sourceLength, sourceHash: payload.sourceHash,
        allowRepair: payload.allowRepair === true, inspection: null, existing: text.length !== 0
    };
}

// Only edits wholly inside the growing insertion interval are admissible.
// A multi-change event uses offsets in the same pre-event document. Undo/redo,
// edits after inspection, unexpected version or changes outside the range fail closed.
function trackChange(session, event) {
    if (event.document !== session.document) return true;
    const changes = event.contentChanges;
    if (!Array.isArray(changes)) return false;
    if (changes.length === 0) return event.document.version === session.version;
    if (event.reason !== undefined || session.inspection ||
        event.document.version <= session.version) return false;
    let delta = 0;
    for (const change of changes) {
        if (!Number.isSafeInteger(change.rangeOffset) || !Number.isSafeInteger(change.rangeLength) ||
            change.rangeLength < 0 || typeof change.text !== 'string' ||
            change.rangeOffset < session.start || change.rangeOffset + change.rangeLength > session.end)
            return false;
        delta += change.text.length - change.rangeLength;
    }
    const end = session.end + delta;
    if (end < session.start || end - session.start > MAX_SOURCE * 2 || end + session.suffix.length > MAX_DOCUMENT * 2)
        return false;
    session.end = end;
    session.version = event.document.version;
    return true;
}

function snapshot(session) {
    const text = session.document.getText();
    if (session.document.version !== session.version ||
        session.end + session.suffix.length !== text.length ||
        text.slice(0, session.start) !== session.prefix ||
        text.slice(session.end) !== session.suffix ||
        !safeBoundary(text, session.start) || !safeBoundary(text, session.end))
        return null;
    return text.slice(session.start, session.end);
}

function validSource(session, source) {
    return typeof source === 'string' && source.length === session.sourceLength &&
        normalize(source) === source && digest(source) === session.sourceHash;
}

function safeBoundary(text, offset) {
    if (offset <= 0 || offset >= text.length) return true;
    const a = text.charCodeAt(offset - 1), b = text.charCodeAt(offset);
    return !(a >= 0xD800 && a <= 0xDBFF && b >= 0xDC00 && b <= 0xDFFF) &&
        !(a === 13 && b === 10);
}

// Minimal contiguous edit, never splitting a surrogate pair or CRLF.
function minimalEdit(actual, expected) {
    let start = 0;
    while (start < actual.length && start < expected.length && actual[start] === expected[start]) start++;
    while (!safeBoundary(actual, start) || !safeBoundary(expected, start)) start--;
    let a = actual.length, b = expected.length;
    while (a > start && b > start && actual[a - 1] === expected[b - 1]) { a--; b--; }
    while (!safeBoundary(actual, a) || !safeBoundary(expected, b)) { a++; b++; }
    return { start, end: a, text: expected.slice(start, b) };
}

module.exports = { createSession, trackChange, snapshot, validSource, normalize, digest, minimalEdit };
