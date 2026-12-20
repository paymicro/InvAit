/**
 * File-based session storage — the VS Code host's half of the contract.
 *
 * WHY THIS EXISTS: sessions used to live in localStorage, whose quota is ~5 MB per origin. A
 * session is written as ONE key, so a session with pasted screenshots already hit the quota, and
 * overflowing it evicted the user's other sessions. One file per session removes the quota.
 *
 * The rules are the SAME as `ToolCore/SessionFileStore.cs` — the two hosts read one directory, so
 * a session saved in Visual Studio must be loadable here and vice versa:
 *  - directory: `<LocalApplicationData>/InvAitChatWebView2/sessions` (the WebView2 profile root,
 *    which is where localStorage lived too — deleting that folder already meant losing sessions);
 *  - id -> file name is a REVERSIBLE mapping (`:` is illegal in a Windows file name, so it becomes
 *    `~`, a character the id alphabet forbids — a `-` replacement would collide with ids that
 *    already contain dashes);
 *  - the id is validated BEFORE it becomes a path: `session_` + `[A-Za-z0-9._:-]` only. `.` is
 *    allowed (the id embeds a timestamp), so `session_..` is a valid id — what keeps it harmless
 *    is the absence of any path separator or drive colon in the alphabet, not a `..` check;
 *  - writes are ATOMIC (temp file in the same directory + rename) and UTF-8 WITHOUT BOM;
 *  - `list` returns only names that map back to a valid id, so a temp file left by a killed host
 *    or a stray file the user created in the folder is not a session.
 */

import * as fs from 'fs';
import * as path from 'path';
import * as os from 'os';
import { ToolResult } from './types';

export const SESSION_ID_PREFIX = 'session_';
export const SESSION_FILE_EXTENSION = '.json';
export const SESSION_TEMP_SUFFIX = '.tmp';
export const SESSION_OK_PAYLOAD = 'OK';
export const SESSION_MAX_ID_LENGTH = 128;
export const SESSION_COLON_REPLACEMENT = '~';

/** `session_` + `[A-Za-z0-9._:-]`, length-capped. Mirrors `SessionFileProtocol.IsValidId`. */
export function isValidSessionId(id: unknown): id is string {
    if (typeof id !== 'string' || id.length === 0 || id.length > SESSION_MAX_ID_LENGTH) {
        return false;
    }
    if (!id.startsWith(SESSION_ID_PREFIX) || id.length === SESSION_ID_PREFIX.length) {
        return false;
    }
    for (let i = SESSION_ID_PREFIX.length; i < id.length; i++) {
        const c = id[i];
        const allowed =
            (c >= 'a' && c <= 'z') ||
            (c >= 'A' && c <= 'Z') ||
            (c >= '0' && c <= '9') ||
            c === '.' || c === '_' || c === '-' || c === ':';
        if (!allowed) {
            return false;
        }
    }
    return true;
}

/** Id -> file name (no directory). Mirrors `SessionFileProtocol.ToFileName`. */
export function toSessionFileName(id: string): string {
    return id.split(':').join(SESSION_COLON_REPLACEMENT) + SESSION_FILE_EXTENSION;
}

/** File name -> id, or null when the name is not a session. Mirrors `SessionFileProtocol.FromFileName`. */
export function fromSessionFileName(fileName: string): string | null {
    if (!fileName || !fileName.endsWith(SESSION_FILE_EXTENSION)) {
        return null;
    }
    const stem = fileName.substring(0, fileName.length - SESSION_FILE_EXTENSION.length);
    const id = stem.split(SESSION_COLON_REPLACEMENT).join(':');
    return isValidSessionId(id) ? id : null;
}

/**
 * `<LocalApplicationData>/InvAitChatWebView2/sessions`.
 *
 * On Windows that is `%LOCALAPPDATA%` — the same folder the Visual Studio host uses, which is what
 * makes a session portable between the two hosts. Elsewhere there is no `LOCALAPPDATA`, so the
 * XDG data directory stands in for it.
 */
export function getSessionsRoot(): string {
    const localAppData = process.env.LOCALAPPDATA
        || (process.platform === 'win32'
            ? path.join(os.homedir(), 'AppData', 'Local')
            : (process.env.XDG_DATA_HOME || path.join(os.homedir(), '.local', 'share')));
    return path.join(localAppData, 'InvAitChatWebView2', 'sessions');
}

function sessionPath(id: string): string {
    return path.join(getSessionsRoot(), toSessionFileName(id));
}

function failure(error: string): ToolResult {
    return { success: false, error };
}

/**
 * `session_save` — payload `{ id, json }`. The json is written VERBATIM: the host neither rebuilds
 * nor reformats the document, so the file is exactly what the UI produced.
 */
export function saveSession(params: any): ToolResult {
    const id = params?.id;
    if (id === undefined || id === null || id === '') {
        // Same words as the C# host: `Invalid session id 'undefined'` would leak a JS literal.
        return failure('Session id is required.');
    }
    if (!isValidSessionId(id)) {
        return failure(`Invalid session id '${String(id)}'.`);
    }
    const json = params?.json;
    if (typeof json !== 'string') {
        return failure('Session content is missing.');
    }

    // Declared OUTSIDE the try: the catch has to be able to clean it up, and a temp file left
    // next to the user's sessions is garbage that outlives the failure.
    let temp: string | undefined;

    try {
        const target = sessionPath(id);
        temp = target + '.' + Date.now().toString(16) + Math.random().toString(16).slice(2) + SESSION_TEMP_SUFFIX;
        const root = getSessionsRoot();
        if (!fs.existsSync(root)) {
            fs.mkdirSync(root, { recursive: true });
        }
        // UTF-8 without BOM: the file is read by a strict JSON parser, for which a BOM is not space.
        fs.writeFileSync(temp, json, { encoding: 'utf-8' });
        // rename replaces the destination atomically on both Windows and POSIX, so a host killed
        // mid-write can never leave a truncated session behind.
        fs.renameSync(temp, target);
        return { success: true, payload: SESSION_OK_PAYLOAD };
    } catch (e: any) {
        try {
            if (temp !== undefined && fs.existsSync(temp)) {
                fs.unlinkSync(temp);
            }
        } catch {
            // cleanup only — must not mask the write error
        }
        return failure(`Error saving session '${id}': ${e?.message ?? String(e)}`);
    }
}

/** `session_load` — payload is the bare session id. */
export function loadSession(id: unknown): ToolResult {
    const normalized = typeof id === 'string' ? id.trim() : id;
    if (!isValidSessionId(normalized)) {
        return failure(`Invalid session id '${String(id)}'.`);
    }
    try {
        // Inside the try on purpose: `getSessionsRoot()` calls `os.homedir()`, which can throw,
        // and an exception escaping here would leave the UI waiting for the whole timeout.
        const file = sessionPath(normalized);
        if (!fs.existsSync(file)) {
            return failure(`Session '${normalized}' not found.`);
        }
        const text = fs.readFileSync(file, 'utf-8');
        // Node does NOT strip a BOM on read, while the C# host does (StreamReader detects it).
        // A file with a BOM would reach the strict JSON.parse in the UI with a leading U+FEFF.
        return { success: true, payload: text.charCodeAt(0) === 0xFEFF ? text.slice(1) : text };
    } catch (e: any) {
        return failure(`Error reading session '${String(id)}': ${e?.message ?? String(e)}`);
    }
}

/** `session_delete` — payload is the bare session id. A missing file is success. */
export function deleteSession(id: unknown): ToolResult {
    const normalized = typeof id === 'string' ? id.trim() : id;
    if (!isValidSessionId(normalized)) {
        return failure(`Invalid session id '${String(id)}'.`);
    }
    try {
        const file = sessionPath(normalized);
        if (fs.existsSync(file)) {
            fs.unlinkSync(file);
        }
        return { success: true, payload: SESSION_OK_PAYLOAD };
    } catch (e: any) {
        return failure(`Error deleting session '${String(id)}': ${e?.message ?? String(e)}`);
    }
}

/** `session_list` — a JSON array of ids; an absent directory is an empty list, not an error. */
export function listSessions(): ToolResult {
    const ids: string[] = [];
    try {
        const root = getSessionsRoot();
        if (fs.existsSync(root)) {
            // `withFileTypes`: a DIRECTORY named `session_x.json` would otherwise pass the name
            // check and be listed as a session, while the C# host (`Directory.GetFiles`) never
            // lists one — the two hosts would disagree about what exists.
            for (const entry of fs.readdirSync(root, { withFileTypes: true }) as fs.Dirent[]) {
                if (!entry.isFile()) {
                    continue;
                }
                const id = fromSessionFileName(entry.name);
                if (id !== null) {
                    ids.push(id);
                }
            }
        }
    } catch (e: any) {
        // A directory read failure is NOT "there are no sessions": the migration uses this
        // list to decide whether a file may be written, and an empty answer would let stale
        // localStorage bytes overwrite a newer file. Answer with a failure instead — the UI
        // reads that as "list unknown" and skips the migration pass.
        return failure(`Error listing sessions: ${e?.message ?? String(e)}`);
    }
    return { success: true, payload: JSON.stringify(ids) };
}
