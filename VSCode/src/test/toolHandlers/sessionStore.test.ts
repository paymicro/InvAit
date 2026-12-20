/**
 * Unit tests for the file-based session storage (toolHandlers/sessionStore.ts).
 *
 * The rules pinned here are the ones the two hosts must agree on, because they read ONE directory:
 * the id -> file name mapping is reversible (`:` is illegal in a Windows file name), a bad id never
 * reaches a path, writes are atomic and UTF-8 without BOM, and a temp file left by a killed host is
 * not a session.
 */
import * as chai from 'chai';
import * as sinon from 'sinon';
import * as path from 'path';
import { fsStub, resetStubs } from './setup';
import {
    isValidSessionId,
    toSessionFileName,
    fromSessionFileName,
    getSessionsRoot,
    saveSession,
    loadSession,
    deleteSession,
    listSessions,
    SESSION_FILE_EXTENSION,
    SESSION_OK_PAYLOAD,
    SESSION_TEMP_SUFFIX,
} from '../../toolHandlers/sessionStore';

const expect = chai.expect;

const ID = 'session_2026-01-02T03:04:05_abcdef0123456789';
const OTHER_ID = 'session_2026-01-01T00:00:00_0000000000000000';

interface VirtualTree {
    files: Record<string, Buffer | string>;
    reads: string[];
    writes: { path: string; bytes: Buffer }[];
    renames: { from: string; to: string }[];
    unlinked: string[];
    /** When set, `writeFileSync` throws it — the write-failure path. */
    failWrite: Error | null;
    /** When set, `readdirSync` returns these entries instead of the tree's own. */
    readdirEntries: { name: string; isFile: () => boolean; isDirectory: () => boolean }[] | null;
}

/**
 * Points BOTH `fs` module identities at one virtual tree. `sessionStore.ts` captured the `fs`
 * object at load time and which object that is depends on the order mocha loads the test files.
 */
function stubTree(files: Record<string, Buffer | string>): VirtualTree {
    const tree: VirtualTree = {
        files, reads: [], writes: [], renames: [], unlinked: [],
        failWrite: null, readdirEntries: null,
    };

    // A path is "existing" when it is a file in the tree OR a directory that holds one: the
    // sessions folder itself is never a key, exactly like on a real disk.
    const exists = (p: unknown): boolean => {
        const key = String(p);
        return Object.prototype.hasOwnProperty.call(files, key)
            || Object.keys(files).some(f => f.startsWith(key + path.sep));
    };

    const read = (p: unknown): Buffer | string => {
        const key = String(p);
        tree.reads.push(key);
        if (!Object.prototype.hasOwnProperty.call(files, key)) {
            const error = new Error(`ENOENT: no such file or directory, open '${key}'`) as Error & { code?: string };
            error.code = 'ENOENT';
            throw error;
        }
        return files[key];
    };

    const write = (p: unknown, data: unknown): void => {
        const bytes = Buffer.from(data as Buffer);
        tree.writes.push({ path: String(p), bytes });
        files[String(p)] = bytes;
        // Throws AFTER the bytes landed: a half-written temp is exactly the case the cleanup
        // exists for — a write that fails before creating anything has nothing to clean up.
        if (tree.failWrite !== null) {
            throw tree.failWrite;
        }
    };

    const rename = (from: unknown, to: unknown): void => {
        tree.renames.push({ from: String(from), to: String(to) });
        files[String(to)] = files[String(from)];
        delete files[String(from)];
    };

    const unlink = (p: unknown): void => {
        tree.unlinked.push(String(p));
        delete files[String(p)];
    };

    const mkdir = (): undefined => undefined;

    // `withFileTypes` is honoured: `listSessions` uses it to skip directories, and a fake that
    // ignored the option would make that check untestable.
    const readdir = (p: unknown, options?: { withFileTypes?: boolean }): unknown[] => {
        if (tree.readdirEntries !== null) {
            return options?.withFileTypes ? tree.readdirEntries : tree.readdirEntries.map(e => e.name);
        }
        const prefix = String(p) + path.sep;
        const names = Object.keys(files)
            .filter(k => k.startsWith(prefix))
            .map(k => k.substring(prefix.length))
            .filter(name => !name.includes(path.sep));
        if (!options?.withFileTypes) {
            return names;
        }
        return names.map(name => ({
            name,
            isFile: () => true,
            isDirectory: () => false,
        }));
    };

    // The toolHandlers keep a late-bound view of the `fs` object they captured at load time, and
    // which object that is depends on the order mocha loads the test files: `setup.ts` swaps 'fs'
    // for `fsStub` before importing the barrel, so it is usually `fsStub`, but not guaranteed.
    // Patching both keeps these tests independent of that order.
    (fsStub.existsSync as sinon.SinonStub).callsFake(exists);
    (fsStub.readFileSync as sinon.SinonStub).callsFake(read);
    (fsStub.writeFileSync as sinon.SinonStub).callsFake(write);
    (fsStub.mkdirSync as sinon.SinonStub).callsFake(mkdir);
    (fsStub.renameSync as sinon.SinonStub).callsFake(rename);
    (fsStub.unlinkSync as sinon.SinonStub).callsFake(unlink);
    (fsStub.readdirSync as sinon.SinonStub).callsFake(readdir);

    const realFs = require('fs');
    (sinon.stub(realFs, 'existsSync') as unknown as sinon.SinonStub).callsFake(exists);
    (sinon.stub(realFs, 'readFileSync') as unknown as sinon.SinonStub).callsFake(read);
    (sinon.stub(realFs, 'writeFileSync') as unknown as sinon.SinonStub).callsFake(write);
    (sinon.stub(realFs, 'mkdirSync') as unknown as sinon.SinonStub).callsFake(mkdir);
    (sinon.stub(realFs, 'renameSync') as unknown as sinon.SinonStub).callsFake(rename);
    (sinon.stub(realFs, 'unlinkSync') as unknown as sinon.SinonStub).callsFake(unlink);
    (sinon.stub(realFs, 'readdirSync') as unknown as sinon.SinonStub).callsFake(readdir);

    return tree;
}

function sessionFile(id: string): string {
    return path.join(getSessionsRoot(), toSessionFileName(id));
}

describe('sessionStore', () => {
    afterEach(() => resetStubs());

    describe('id validation', () => {
        it('accepts the generated shape', () => {
            expect(isValidSessionId(ID)).to.be.true;
            expect(isValidSessionId('session_2026-01-02T03:04:05_abcdef')).to.be.true;
        });

        it('refuses anything that could become a path', () => {
            for (const bad of ['', 'not_a_session', 'session_', 'session_../secret', 'session_a/b', 'session_a\\b', 'session_a b', 'session_a~b']) {
                expect(isValidSessionId(bad), bad).to.be.false;
            }
        });
    });

    describe('file name mapping', () => {
        it('round-trips through the colon replacement', () => {
            const name = toSessionFileName(ID);
            expect(name).to.not.include(':');
            expect(name.endsWith(SESSION_FILE_EXTENSION)).to.be.true;
            expect(fromSessionFileName(name)).to.equal(ID);
        });

        it('does not collide ids that differ only by colon vs dash', () => {
            const withColons = 'session_2026-01-02T03:04:05_aa';
            const withDashes = 'session_2026-01-02T03-04-05_aa';
            expect(toSessionFileName(withColons)).to.not.equal(toSessionFileName(withDashes));
            expect(fromSessionFileName(toSessionFileName(withColons))).to.equal(withColons);
            expect(fromSessionFileName(toSessionFileName(withDashes))).to.equal(withDashes);
        });

        it('returns null for a name that is not a session', () => {
            expect(fromSessionFileName('notes.json')).to.be.null;
            expect(fromSessionFileName('session_a.json.tmp')).to.be.null;
        });
    });

    describe('save', () => {
        it('writes the json verbatim and renames the temp file onto the target', () => {
            const tree = stubTree({});
            const json = '{"messages":[{"content":"привет"}]}';

            const result = saveSession({ id: ID, json });

            expect(result.success).to.be.true;
            expect(result.payload).to.equal(SESSION_OK_PAYLOAD);
            const rename = tree.renames[0];
            expect(rename.to).to.equal(sessionFile(ID));
            expect(rename.from.endsWith(SESSION_TEMP_SUFFIX)).to.be.true;
            expect(tree.files[sessionFile(ID)].toString('utf-8')).to.equal(json);
        });

        it('writes UTF-8 without a BOM', () => {
            const tree = stubTree({});

            saveSession({ id: ID, json: '{"a":"привет"}' });

            const bytes = tree.writes[0].bytes;
            expect(bytes[0] === 0xEF && bytes[1] === 0xBB && bytes[2] === 0xBF).to.be.false;
        });

        it('refuses an invalid id without touching the disk', () => {
            const tree = stubTree({});

            const result = saveSession({ id: 'session_../evil', json: '{}' });

            expect(result.success).to.be.false;
            expect(tree.writes).to.be.empty;
        });

        it('refuses a missing json', () => {
            stubTree({});
            expect(saveSession({ id: ID }).success).to.be.false;
        });

        it('says "id is required" instead of leaking the undefined literal', () => {
            stubTree({});
            const result = saveSession({ json: '{}' });
            expect(result.success).to.be.false;
            expect(result.error).to.equal('Session id is required.');
        });

        it('cleans up the temp file when the write fails', () => {
            // A temp file left next to the user's sessions is garbage that outlives the failure.
            const tree = stubTree({});
            tree.failWrite = new Error('ENOSPC: no space left on device');

            const result = saveSession({ id: ID, json: '{}' });

            expect(result.success).to.be.false;
            expect(tree.unlinked.length).to.equal(1);
            expect(tree.unlinked[0].endsWith(SESSION_TEMP_SUFFIX)).to.be.true;
        });

        it('keeps the temp file in the SAME directory as the target', () => {
            // rename only works within one volume, so a temp in the system temp dir would make
            // the atomic swap fail on another drive.
            const tree = stubTree({});

            saveSession({ id: ID, json: '{}' });

            const rename = tree.renames[0];
            expect(path.dirname(rename.from)).to.equal(path.dirname(rename.to));
        });
    });

    describe('load', () => {
        it('returns the stored json', () => {
            stubTree({ [sessionFile(ID)]: '{"v":1}' });
            const result = loadSession(ID);
            expect(result.success).to.be.true;
            expect(result.payload).to.equal('{"v":1}');
        });

        it('fails with not found for a missing session', () => {
            stubTree({});
            const result = loadSession(ID);
            expect(result.success).to.be.false;
            expect(result.error).to.include('not found');
        });

        it('strips a BOM the way the C# host does', () => {
            // Node does NOT strip a BOM on read; the UI parses the payload as strict JSON.
            stubTree({ [sessionFile(ID)]: '\uFEFF{"v":1}' });
            const result = loadSession(ID);
            expect(result.success).to.be.true;
            expect(result.payload).to.equal('{"v":1}');
        });

        it('trims the id the way the C# host does', () => {
            stubTree({ [sessionFile(ID)]: '{"v":1}' });
            const result = loadSession(` ${ID} `);
            expect(result.success).to.be.true;
        });

        it('refuses an invalid id without touching the disk', () => {
            const tree = stubTree({});
            const result = loadSession('session_../evil');
            expect(result.success).to.be.false;
            expect(tree.reads).to.be.empty;
        });
    });

    describe('delete', () => {
        it('removes the file', () => {
            const tree = stubTree({ [sessionFile(ID)]: '{}' });
            expect(deleteSession(ID).success).to.be.true;
            expect(tree.unlinked).to.deep.equal([sessionFile(ID)]);
        });

        it('treats a missing session as success', () => {
            stubTree({});
            expect(deleteSession(ID).success).to.be.true;
        });

        it('refuses an invalid id without touching the disk', () => {
            const tree = stubTree({});
            expect(deleteSession('session_../evil').success).to.be.false;
            expect(tree.unlinked).to.be.empty;
        });
    });

    describe('list', () => {
        it('returns only session files', () => {
            stubTree({
                [sessionFile(ID)]: '{}',
                [sessionFile(OTHER_ID)]: '{}',
                [path.join(getSessionsRoot(), 'notes.json')]: '{}',
                [sessionFile(ID) + '.deadbeef' + SESSION_TEMP_SUFFIX]: '{}',
            });

            const result = listSessions();

            expect(result.success).to.be.true;
            expect(JSON.parse(result.payload as string).sort()).to.deep.equal([OTHER_ID, ID].sort());
        });

        it('is an empty list when the folder does not exist', () => {
            stubTree({});
            const result = listSessions();
            expect(result.success).to.be.true;
            expect(JSON.parse(result.payload as string)).to.deep.equal([]);
        });

        it('skips a directory that happens to be named like a session', () => {
            // `Directory.GetFiles` in the C# host never lists a directory, so listing one here
            // would make the two hosts disagree about what exists.
            const tree = stubTree({ [sessionFile(ID)]: '{}' });
            tree.readdirEntries = [
                { name: toSessionFileName(ID), isFile: () => true, isDirectory: () => false },
                { name: toSessionFileName(OTHER_ID), isFile: () => false, isDirectory: () => true },
            ];

            const result = listSessions();

            expect(JSON.parse(result.payload as string)).to.deep.equal([ID]);
        });

        it('fails instead of answering an empty list when the folder cannot be read', () => {
            // A read failure is NOT "there are no sessions": the migration uses this list to
            // decide whether a file may be written, and an empty answer would let stale
            // localStorage bytes overwrite a newer file.
            stubTree({ [sessionFile(ID)]: '{}' });
            // Both module identities: sessionStore captured one of them at load time.
            (fsStub.readdirSync as sinon.SinonStub).throws(new Error('EACCES: permission denied'));
            (require('fs').readdirSync as sinon.SinonStub).throws(new Error('EACCES: permission denied'));

            const result = listSessions();

            expect(result.success).to.be.false;
            expect(String(result.error)).to.contain('Error listing sessions');
        });
    });
});
