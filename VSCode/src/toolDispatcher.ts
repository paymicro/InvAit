import * as vscode from 'vscode';
import * as path from 'path';
import * as fs from 'fs';
import * as os from 'os';
import { exec, spawn } from 'child_process';
import { dispatchTool, ToolResult } from './toolHandlers';
import { resolveTimeoutMs, MIN_MCP_TIMER_MS } from './toolHandlers/timeout';
import { McpClientRegistry } from './mcpClientRegistry';
import { invalidateContextCache } from './contextPublisher';
import { log, logError } from './logger';
import { saveSession, loadSession, deleteSession, listSessions } from './toolHandlers/sessionStore';

const mcpRegistry = new McpClientRegistry((msg: string) => log('[mcp] ' + msg));

/**
 * Fallback for an MCP call when the payload carries no timeout. Mirror of
 * `ToolTimeout.DefaultMcpCallMs` (Shared/Contracts/ToolTimeout.cs) — the Node host
 * shares no code with the C# one.
 */
const DEFAULT_MCP_CALL_TIMEOUT_MS = 600_000;

/**
 * Resolves the MCP call limit. The rule itself lives in `./toolHandlers/timeout` (shared with
 * the bash handler) so a fix cannot land in one channel only. `MIN_MCP_TIMER_MS` matches the
 * floor `McpClientRegistry` applies before building its timer: resolving to the same floor
 * keeps the limit that kills the call equal to the limit we applied on the client side.
 */
function resolveMcpTimeoutMs(raw: unknown): number {
    return resolveTimeoutMs(raw, DEFAULT_MCP_CALL_TIMEOUT_MS, MIN_MCP_TIMER_MS);
}

/**
 * Resolves the path an open request points at: absolute paths pass through,
 * relative ones join the workspace root, and a `.agents/` path falls back to the
 * global `~/.agents/` copy when the workspace one is missing (mirrors the VS
 * extension). Shared by `open_file` and `open_existing_file` so the two cannot
 * disagree about WHICH file they mean.
 */
function resolveOpenFilePath(filePath: string, workspaceRoot: string): string {
    let absPath = path.isAbsolute(filePath) ? filePath : path.join(workspaceRoot, filePath);

    if (filePath.replace(/\\/g, '/').startsWith('.agents/')) {
        const globalPath = path.join(os.homedir(), filePath.replace(/\\/g, '/'));
        if (!fs.existsSync(absPath) && fs.existsSync(globalPath)) {
            absPath = globalPath;
        }
    }

    return absPath;
}

export interface VsRequestLike {
    action: string;
    correlationId: string;
    payload?: string;
}

export interface VsResponsePayload {
    correlationId: string;
    success: boolean;
    /**
     * Bimodal payload discriminated by `success` (same shape as MCP
     * `CallToolResult { content, isError }`): on success it is the result content,
     * on failure it is the human-readable reason. There is no separate error channel.
     */
    payload?: string;
}

/**
 * Dispatches a VsRequest to the appropriate handler.
 * VS Code-specific tools (read_open_file, open_file, build, etc.) are handled here.
 * All other tools are delegated to toolHandlers.ts.
 */
export async function handleVsRequest(
    panel: vscode.WebviewPanel,
    message: VsRequestLike
): Promise<void> {
    const workspaceRoot = vscode.workspace.workspaceFolders?.[0]?.uri.fsPath || '';

    // ui_ready — push initial context
    if (message.action === 'ui_ready') {
        // Context publisher handles this via a callback
        onUiReady?.(workspaceRoot);
        sendResponse(panel, message.correlationId, true, 'OK');
        return;
    }

    // read_open_file — requires VS Code API
    if (message.action === 'read_open_file') {
        const editor = vscode.window.activeTextEditor;
        if (editor && editor.document.fileName) {
            const content = fs.readFileSync(editor.document.fileName, 'utf-8');
            const lines = content.split(/\r\n|\r|\n/);
            if (lines.length > 0 && lines[lines.length - 1] === '') lines.pop();
            const maxLines = 2000;
            const truncated = lines.length > maxLines;
            const fileContent = {
                path: editor.document.fileName,
                lines: lines.slice(0, maxLines),
                totalLines: truncated ? lines.length : undefined
            };
            sendResponse(panel, message.correlationId, true, JSON.stringify([fileContent]));
        } else {
            sendResponse(panel, message.correlationId, false, 'No active document');
        }
        return;
    }

    // open_file — requires VS Code API. Creates the file (and its folder) when missing.
    if (message.action === 'open_file') {
        const filePath = message.payload || '';
        const absPath = resolveOpenFilePath(filePath, workspaceRoot);

        const dir = path.dirname(absPath);
        if (dir && !fs.existsSync(dir)) {
            fs.mkdirSync(dir, { recursive: true });
        }
        if (!fs.existsSync(absPath)) {
            fs.writeFileSync(absPath, '');
        }
        vscode.workspace.openTextDocument(absPath).then(doc => {
            vscode.window.showTextDocument(doc);
        });
        sendResponse(panel, message.correlationId, true, `Opened ${filePath}`);
        return;
    }

    // open_existing_file — open_file WITHOUT the create-if-missing step. A path taken
    // from a CACHE (skill metadata lives for 2 minutes) must not resurrect a file the
    // user deleted; the create-on-open behaviour stays on open_file, which the
    // "Open rules" button and freshly created files rely on.
    if (message.action === 'open_existing_file') {
        const filePath = message.payload || '';
        // Same sentence as the VS host and the UI helper: a refusal the user can be
        // shown must not contradict itself across hosts.
        if (!filePath.trim()) {
            sendResponse(panel, message.correlationId, false, 'File path is empty');
            return;
        }
        const absPath = resolveOpenFilePath(filePath, workspaceRoot);
        if (!fs.existsSync(absPath)) {
            sendResponse(panel, message.correlationId, false, `File not found: ${filePath}`);
            return;
        }
        // Answered AFTER the open resolves: the file can vanish between existsSync and
        // here, and reporting `Opened` up front would leave the caller with a success
        // for a document that never opened (plus an unhandled rejection).
        try {
            const doc = await vscode.workspace.openTextDocument(absPath);
            await vscode.window.showTextDocument(doc);
            sendResponse(panel, message.correlationId, true, `Opened ${filePath}`);
        } catch (err) {
            sendResponse(panel, message.correlationId, false,
                `Failed to open ${filePath}: ${err instanceof Error ? err.message : String(err)}`);
        }
        return;
    }

    // open_folder — requires OS-specific command
    if (message.action === 'open_folder') {
        const folderPath = message.payload || '';
        let absPath = folderPath
            ? (path.isAbsolute(folderPath) ? folderPath : path.join(workspaceRoot, folderPath))
            : workspaceRoot;

        // Fallback to global ~/.agents/ for .agents/ paths (mirrors VS extension logic)
        if (folderPath.replace(/\\/g, '/').startsWith('.agents/')) {
            const globalPath = path.join(os.homedir(), folderPath.replace(/\\/g, '/'));
            if (!fs.existsSync(absPath) && fs.existsSync(globalPath)) {
                absPath = globalPath;
            }
        }

        if (process.platform === 'win32') {
            spawn('explorer.exe', [absPath], { detached: true, stdio: 'ignore' }).unref();
        } else if (process.platform === 'darwin') {
            spawn('open', [absPath], { detached: true, stdio: 'ignore' }).unref();
        } else {
            spawn('xdg-open', [absPath], { detached: true, stdio: 'ignore' }).unref();
        }
        sendResponse(panel, message.correlationId, true, `Folder ${absPath} opened`);
        return;
    }

    // get_error_list — use VS Code diagnostics API
    if (message.action === 'get_error_list') {
        const diagnostics = vscode.languages.getDiagnostics();
        const errors: string[] = [];
        for (const [uri, diags] of diagnostics) {
            for (const d of diags) {
                if (d.severity === vscode.DiagnosticSeverity.Error) {
                    errors.push(` - ${uri.fsPath} | line:${d.range.start.line + 1}\n${d.message}\n`);
                }
            }
        }
        sendResponse(panel, message.correlationId, true, errors.length === 0 ? 'No errors' : errors.join('\n'));
        return;
    }

    // build — use dotnet build
    if (message.action === 'build') {
        exec('dotnet build', { cwd: workspaceRoot, maxBuffer: 1024 * 1024 * 10 }, (error: any, stdout: string, stderr: string) => {
            const output = (stdout + stderr).substring(0, 30000);
            sendResponse(panel, message.correlationId, !error, error ? output : 'Build successful.\n' + output);
        });
        return;
    }

    // run_tests — use dotnet test
    if (message.action === 'run_tests') {
        exec('dotnet test --nologo --logger "console;verbosity=normal"', { cwd: workspaceRoot, maxBuffer: 1024 * 1024 * 10, timeout: 300000 }, (error: any, stdout: string, stderr: string) => {
            const output = (stdout + stderr).substring(0, 30000);
            sendResponse(panel, message.correlationId, !error, output);
        });
        return;
    }

    // open_mcp_settings — open the MCP settings file in the editor
    if (message.action === 'open_mcp_settings') {
        const mcpDir = path.join(os.homedir(), '.agents');
        const mcpFilePath = path.join(mcpDir, 'mcp.json');
        if (!fs.existsSync(mcpDir)) {
            fs.mkdirSync(mcpDir, { recursive: true });
        }
        if (!fs.existsSync(mcpFilePath)) {
            fs.writeFileSync(mcpFilePath, '{\n  "mcp": {}\n}');
        }
        vscode.workspace.openTextDocument(mcpFilePath).then(doc => {
            vscode.window.showTextDocument(doc);
        });
        sendResponse(panel, message.correlationId, true, `Opened ${mcpFilePath}`);
        return;
    }

    // read_mcp_settings_file — read the MCP settings file content
    if (message.action === 'read_mcp_settings_file') {
        // Stop all MCP servers before reading settings
        await mcpRegistry.stopAll();
        const mcpFilePath = path.join(os.homedir(), '.agents', 'mcp.json');
        if (!fs.existsSync(mcpFilePath)) {
            sendResponse(panel, message.correlationId, true, '{"mcpServers":{}}');
            return;
        }
        const content = fs.readFileSync(mcpFilePath, 'utf-8');
        sendResponse(panel, message.correlationId, true, content);
        return;
    }

    // write_mcp_settings — write raw JSON content to the MCP settings file
    if (message.action === 'write_mcp_settings') {
        const content = message.payload || '';
        if (!content || content.trim() === '') {
            sendResponse(panel, message.correlationId, false, 'Content is empty');
            return;
        }
        // Stop all MCP servers before writing settings
        await mcpRegistry.stopAll();
        const mcpDir = path.join(os.homedir(), '.agents');
        const mcpFilePath = path.join(mcpDir, 'mcp.json');
        if (!fs.existsSync(mcpDir)) {
            fs.mkdirSync(mcpDir, { recursive: true });
        }
        fs.writeFileSync(mcpFilePath, content, 'utf-8');
        sendResponse(panel, message.correlationId, true, 'OK');
        return;
    }

    // mcp_get_tools — list tools from an MCP server
    if (message.action === 'mcp_get_tools') {
        try {
            const args = message.payload ? JSON.parse(message.payload) : {};
            const params = {
                serverId: args.serverId || '',
                command: args.command || '',
                args: args.args || [],
                env: args.env || undefined,
                url: args.url || undefined,
                headers: args.headers || undefined,
                workingDirectory: vscode.workspace.workspaceFolders?.[0]?.uri.fsPath,
            };
            if (!params.serverId) {
                sendResponse(panel, message.correlationId, false, 'serverId is required');
                return;
            }
            const result = await mcpRegistry.listTools(params);
            sendResponse(panel, message.correlationId, true, JSON.stringify(result));
        } catch (e: any) {
            sendResponse(panel, message.correlationId, false, e.message);
        }
        return;
    }

    // mcp_call_tool — call a tool on an MCP server
    if (message.action === 'mcp_call_tool') {
        try {
            const args = message.payload ? JSON.parse(message.payload) : {};
            const params = {
                serverId: args.serverId || '',
                command: args.command || '',
                args: args.args || [],
                env: args.env || undefined,
                url: args.url || undefined,
                headers: args.headers || undefined,
                workingDirectory: vscode.workspace.workspaceFolders?.[0]?.uri.fsPath,
                toolName: args.toolName || '',
                arguments: args.arguments,
                timeoutMs: resolveMcpTimeoutMs(args.timeoutMs),
            };
            if (!params.serverId || !params.toolName) {
                sendResponse(panel, message.correlationId, false, 'serverId and toolName are required');
                return;
            }
            const result = await mcpRegistry.callTool(params);
            sendResponse(panel, message.correlationId, true, JSON.stringify(result));
        } catch (e: any) {
            sendResponse(panel, message.correlationId, false, e.message);
        }
        return;
    }

    // mcp_stop_all — stop all MCP servers
    if (message.action === 'mcp_stop_all') {
        try {
            const stopped = await mcpRegistry.stopAll();
            sendResponse(panel, message.correlationId, true, `Stopped ${stopped} MCP server(s).`);
        } catch (e: any) {
            sendResponse(panel, message.correlationId, false, e.message);
        }
        return;
    }

    // find_declarations — use VS Code LSP workspace symbol provider
    if (message.action === 'find_declarations') {
        try {
            const args = message.payload ? JSON.parse(message.payload) : {};
            const symbol: string = args.symbol || '';
            if (!symbol) {
                sendResponse(panel, message.correlationId, false, 'Symbol name is required.');
                return;
            }

            const symbols = await vscode.commands.executeCommand<vscode.SymbolInformation[]>(
                'vscode.executeWorkspaceSymbolProvider', symbol
            );

            if (!symbols || symbols.length === 0) {
                sendResponse(panel, message.correlationId, false, `Symbol '${symbol}' isn't found.`);
                return;
            }

            const maxResults = 50;
            const limited = symbols.length > maxResults;
            const header = limited
                ? `Found ${symbols.length} declarations (showing first ${maxResults}):\n\n`
                : `Found ${symbols.length} declarations:\n\n`;

            const lines: string[] = [];
            for (let i = 0; i < Math.min(symbols.length, maxResults); i++) {
                const s = symbols[i];
                const filePath = s.location.uri.fsPath;
                const lineNum = s.location.range.start.line + 1;
                const kind = vscode.SymbolKind[s.kind] || String(s.kind);
                const container = s.containerName || '';
                lines.push(`${s.name} | ${kind} | ${container} | ${filePath}:${lineNum}`);
            }

            if (limited) {
                lines.push(`\n+${symbols.length - maxResults} more results. Limited to ${maxResults}.`);
            }

            sendResponse(panel, message.correlationId, true, header + lines.join('\n'));
        } catch (e: any) {
            sendResponse(panel, message.correlationId, false, e.message);
        }
        return;
    }

    // find_references — use VS Code LSP reference provider
    if (message.action === 'find_references') {
        try {
            const args = message.payload ? JSON.parse(message.payload) : {};
            const symbol: string = args.symbol || '';
            if (!symbol) {
                sendResponse(panel, message.correlationId, false, 'Symbol name is required.');
                return;
            }

            // Step 1: Find the declaration via workspace symbol provider
            const symbols = await vscode.commands.executeCommand<vscode.SymbolInformation[]>(
                'vscode.executeWorkspaceSymbolProvider', symbol
            );

            if (!symbols || symbols.length === 0) {
                sendResponse(panel, message.correlationId, false, `Symbol '${symbol}' isn't found.`);
                return;
            }

            // Use the first declaration found to locate references
            const firstSymbol = symbols[0];
            const uri = firstSymbol.location.uri;
            const position = firstSymbol.location.range.start;

            // Step 2: Find all references at the declaration position
            const refs = await vscode.commands.executeCommand<vscode.Location[]>(
                'vscode.executeReferenceProvider', uri, position
            );

            if (!refs || refs.length === 0) {
                sendResponse(panel, message.correlationId, true, `No references found for '${symbol}'.`);
                return;
            }

            const maxResults = 50;
            const limited = refs.length > maxResults;
            const header = limited
                ? `Found ${refs.length} references (showing first ${maxResults}):\n\n`
                : `Found ${refs.length} references:\n\n`;

            const lines: string[] = [];
            for (let i = 0; i < Math.min(refs.length, maxResults); i++) {
                const ref = refs[i];
                const filePath = ref.uri.fsPath;
                const lineNum = ref.range.start.line + 1;

                // Try to read the surrounding code line for context
                let codeLine = '';
                try {
                    const doc = await vscode.workspace.openTextDocument(ref.uri);
                    const lineText = doc.lineAt(Math.min(ref.range.start.line, doc.lineCount - 1)).text;
                    codeLine = lineText.length > 200 ? lineText.substring(0, 200) : lineText;
                } catch {
                    // skip if file can't be read
                }

                lines.push(`${filePath}:${lineNum} | ${codeLine}`);
            }

            if (limited) {
                lines.push(`\n+${refs.length - maxResults} more results. Limited to ${maxResults}.`);
            }

            sendResponse(panel, message.correlationId, true, header + lines.join('\n'));
        } catch (e: any) {
            sendResponse(panel, message.correlationId, false, e.message);
        }
        return;
    }

    // session_* — file-based session storage (see toolHandlers/sessionStore.ts).
    // The payload shapes differ on purpose: save carries a JSON object, load/delete carry the bare
    // id (it is not JSON), list carries nothing.
    if (message.action === 'session_save') {
        sendSessionResponse(panel, message.correlationId, () => {
            const params = message.payload ? JSON.parse(message.payload) : {};
            return saveSession(params);
        });
        return;
    }

    if (message.action === 'session_load') {
        sendSessionResponse(panel, message.correlationId, () => loadSession(message.payload));
        return;
    }

    if (message.action === 'session_delete') {
        sendSessionResponse(panel, message.correlationId, () => deleteSession(message.payload));
        return;
    }

    if (message.action === 'session_list') {
        sendSessionResponse(panel, message.correlationId, () => listSessions());
        return;
    }

    // All other tools — delegate to toolHandlers
    try {
        const result: ToolResult = dispatchTool(message.action, message.payload, workspaceRoot);
        // Одно поле на провод: дискриминатор — success. error остаётся внутренним
        // полем toolHandlers (payload — контент, error — причина), но не идёт в VsResponse.
        sendResponse(panel, message.correlationId, result.success, result.success ? result.payload : (result.error ?? result.payload));
    } catch (e: any) {
        sendResponse(panel, message.correlationId, false, e.message);
    }

    // Invalidate solution structure cache for filesystem-modifying tools
    // so that subsequent get_solution_structure calls reflect the latest state.
    const fsModifyingActions = ['create_file', 'edit_file', 'delete_file'];
    if (fsModifyingActions.includes(message.action)) {
        invalidateContextCache();
    }
}

// Callback for ui_ready — set by extension.ts
let onUiReady: ((workspaceRoot: string) => void) | null = null;

export function setOnUiReady(callback: (workspaceRoot: string) => void): void {
    onUiReady = callback;
}

/**
 * Runs a session-storage handler and ALWAYS answers.
 *
 * A throw escaping `handleVsRequest` is an unhandled rejection: the caller
 * (`webviewMessageHandler.ts`) does not await it, so no `VsResponse` is ever sent and the UI
 * waits for the full timeout instead of seeing the reason. The C# host wraps its whole switch
 * for the same reason.
 */
function sendSessionResponse(
    panel: vscode.WebviewPanel,
    correlationId: string,
    run: () => ToolResult
): void {
    try {
        const result = run();
        sendResponse(panel, correlationId, result.success, result.success ? result.payload : (result.error ?? result.payload));
    } catch (e: any) {
        sendResponse(panel, correlationId, false, e?.message ?? String(e));
    }
}

function sendResponse(
    panel: vscode.WebviewPanel,
    correlationId: string,
    success: boolean,
    payload?: string
): void {
    const response: VsResponsePayload = { correlationId, success };
    if (payload !== undefined) response.payload = payload;

    panel.webview.postMessage({
        type: 'VsResponse',
        payload: response
    });
}

/**
 * Dispose the MCP registry and stop all MCP servers.
 * Call this on extension deactivation.
 */
export async function disposeMcpRegistry(): Promise<void> {
    try {
        await mcpRegistry.dispose();
    } catch (e: any) {
        logError('[mcp] Error disposing registry: ' + e.message);
    }
}
