/**
 * Skills, rules, and agents tools:
 * get_skills_metadata, read_skill_content, get_rules, get_agents.
 */

import * as fs from 'fs';
import * as path from 'path';
import * as os from 'os';
import { SKIP_DIRS, ToolResult } from './types';
import { walkFiles } from './fileUtils';

// ---------------------------------------------------------------------------
// YAML frontmatter parsing (port from C# skill parsing)
// ---------------------------------------------------------------------------

export function parseYamlFrontmatter(lines: string[]): { name: string; description: string; headerLines: number } {
    let name = '';
    let description = '';
    let headerLines = 0;

    if (lines.length === 0) return { name, description, headerLines };

    // Check if first line is "---"
    let idx = 0;
    if (lines[0].trim() !== '---') {
        return { name, description, headerLines };
    }
    idx = 1;

    // Parse until closing "---"
    while (idx < lines.length) {
        const line = lines[idx];
        if (line.trim() === '---') {
            headerLines = idx + 1;
            break;
        }
        const trimmed = line.trim();
        if (trimmed.toLowerCase().startsWith('name:')) {
            name = trimmed.substring(5).trim();
        } else if (trimmed.toLowerCase().startsWith('description:')) {
            description = trimmed.substring(12).trim();
        }
        idx++;
    }

    return { name, description, headerLines };
}

// ---------------------------------------------------------------------------
// Skill file discovery
// ---------------------------------------------------------------------------

/**
 * Maximum folder levels between a search root and the folder that HOLDS a SKILL.md:
 * `.agents/skills/{name}` is 3. The SAME rule and the same number as `ToolCore/SkillDiscovery.cs`
 * in the VS host — the two hosts share no code, so a change to the depth limit, the `skills`
 * segment rule, the SKIP_DIRS list or the name fold must be made in BOTH places.
 *
 * WHY A LIMIT AT ALL: unrestricted discovery pulled vendored and test skills into the prompt, e.g.
 * `.vscode-test/vscode-win32-x64-archive-1.147.0/8a14f0cc1b/resources/app/extensions/copilot/
 * assets/prompts/skills/`, so the model spent context on skills nobody wrote.
 */
const MAX_SKILL_FOLDER_DEPTH = 3;

/**
 * Folds a name to UPPER case, ASCII ONLY, on purpose: that is the one fold Node and the CLR agree
 * on byte for byte. There is no portable Unicode fold to borrow — `toUpperCase()` expands `ß` to
 * `SS` and folds `ı` to `I` while the CLR's `OrdinalIgnoreCase` does neither, and the CLR differs
 * from ITSELF (`ς` vs `σ` is equal on net11, the tests, and not on net48, the VS host), so exact
 * parity for a non-ASCII name is not a thing this pair of hosts can promise. ASCII letters are
 * what skill folder names are actually made of; anything else is compared verbatim.
 */
function foldOrdinal(name: string): string {
    let folded = '';
    for (let i = 0; i < name.length; i++) {
        const code = name.charCodeAt(i);
        folded += code >= 0x61 && code <= 0x7a ? String.fromCharCode(code - 0x20) : name[i];
    }
    return folded;
}

/**
 * Ordinal compare of two names, case-insensitively — the twin of the `StringComparer.OrdinalIgnoreCase`
 * sort in `SkillDiscovery.cs`. The fold is to UPPER case, as in .NET: the ASCII range
 * `[ \\ ] ^ _ ` (0x5B-0x60) sorts before letters when lowercased and after `Z` when uppercased, so
 * a lowercasing comparator would pick a different shadow winner. `localeCompare` differs as well.
 * See `foldOrdinal` for why the fold stops at ASCII.
 */
function compareOrdinalIgnoreCase(a: string, b: string): number {
    const left = foldOrdinal(a);
    const right = foldOrdinal(b);
    return left < right ? -1 : left > right ? 1 : 0;
}

/**
 * Classifies a directory entry BY ITS TARGET, as `Directory.GetDirectories`/`GetFiles` do. Node's
 * `Dirent.isDirectory()` is lstat-based, so a symlink (a Windows junction) to a folder reports
 * `false` and the walk would silently skip a `skills` folder that is a link — while VS finds it.
 */
function isDirectoryEntry(dirPath: string, entry: fs.Dirent): boolean {
    if (!entry.isSymbolicLink()) return entry.isDirectory();
    try {
        return fs.statSync(path.join(dirPath, entry.name)).isDirectory();
    } catch {
        return false;
    }
}

function findSkillFiles(workspaceRoot: string): { name: string; filePath: string }[] {
    const skills: { name: string; filePath: string }[] = [];
    // One seen-set for BOTH roots: a local skill shadows a global one with the same name,
    // otherwise the model gets two entries with one name and the second is unreachable
    // (read_skill_content resolves by name). Keys are ordinal-folded: the comparison is
    // case-insensitive, as in `SkillDiscovery._seen`.
    const seen = new Set<string>();

    // Local skills (priority)
    collectSkillFiles(workspaceRoot, skills, seen);

    // Global skills — from ~/.agents, so .agents/skills/{name} fits the same depth limit
    collectSkillFiles(path.join(os.homedir(), '.agents'), skills, seen);

    return skills;
}

/**
 * Walks `root` up to MAX_SKILL_FOLDER_DEPTH folders deep and collects every `*SKILL.md` whose
 * folder path contains a `skills` segment (case-insensitive). Directories are visited in sorted
 * order so the result does not depend on the filesystem and the two hosts agree on which
 * same-named skill shadows the other.
 */
function collectSkillFiles(root: string, skills: { name: string; filePath: string }[], seen: Set<string>): void {
    if (!fs.existsSync(root)) return;

    const walk = (dirPath: string, segments: string[]): void => {
        let entries: fs.Dirent[];
        try {
            entries = fs.readdirSync(dirPath, { withFileTypes: true }) as fs.Dirent[];
        } catch {
            // An unreadable folder must not lose the rest of the tree.
            return;
        }
        entries = [...entries].sort((a, b) => compareOrdinalIgnoreCase(a.name, b.name));

        const depth = segments.length;
        const inSkillsFolder = segments.some(s => foldOrdinal(s) === 'SKILLS');

        // A SKILL.md in the root itself has no skill folder, and one outside a `skills` folder is
        // not a skill either.
        if (depth > 0 && inSkillsFolder) {
            for (const entry of entries) {
                if (isDirectoryEntry(dirPath, entry) || !foldOrdinal(entry.name).endsWith('SKILL.MD')) continue;
                const folderName = path.basename(dirPath);
                const key = foldOrdinal(folderName);
                if (!seen.has(key)) {
                    seen.add(key);
                    skills.push({ name: folderName, filePath: path.join(dirPath, entry.name) });
                }
            }
        }

        // At MAX_SKILL_FOLDER_DEPTH a child folder would be one level too deep.
        if (depth >= MAX_SKILL_FOLDER_DEPTH) return;

        for (const entry of entries) {
            if (!isDirectoryEntry(dirPath, entry)) continue;
            if (SKIP_DIRS.some(skipped => foldOrdinal(skipped) === foldOrdinal(entry.name))) continue;
            walk(path.join(dirPath, entry.name), [...segments, entry.name]);
        }
    };

    walk(root, []);
}

// ---------------------------------------------------------------------------
// Tool handlers
// ---------------------------------------------------------------------------

// 8. get_skills_metadata
export function getSkillsMetadata(params: any, workspaceRoot: string): ToolResult {
    try {
        const skillFiles = findSkillFiles(workspaceRoot);
        const metadataList: { name: string; description: string; filePath: string }[] = [];

        for (const skill of skillFiles) {
            try {
                const content = fs.readFileSync(skill.filePath, 'utf-8');
                const lines = content.split(/\r\n|\r|\n/);
                const firstLines = lines.slice(0, 10);
                const { name, description } = parseYamlFrontmatter(firstLines);

                if (!name || !description) continue;

                // Абсолютный путь — для кнопки «открыть файл скилла» в настройках:
                // скиллы лежат в разных папках, одной общей не бывает.
                metadataList.push({ name, description, filePath: skill.filePath });
            } catch {
                continue;
            }
        }

        return { success: true, payload: JSON.stringify(metadataList) };
    } catch (e: any) {
        return { success: false, error: e.message ?? String(e) };
    }
}

// 9. read_skill_content
export function readSkillContent(params: any, workspaceRoot: string): ToolResult {
    try {
        const skillName: string = params.skillName;
        const fileName: string | undefined = params.fileName;

        if (!skillName) {
            return { success: false, error: 'Skill name is required.' };
        }

        const skillFiles = findSkillFiles(workspaceRoot);
        const skill = skillFiles.find(s => s.name === skillName);
        if (!skill) {
            return { success: false, error: `Skill file not found: ${skillName}` };
        }

        const skillFolder = path.dirname(skill.filePath);
        if (!skillFolder) {
            return { success: false, error: `Cannot determine skill folder for: ${skillName}` };
        }

        // If fileName is provided — read a specific file from the skill folder
        if (fileName) {
            // Security: resolve path relative to skill folder and verify it stays within
            const resolved = path.resolve(skillFolder, fileName);
            const canonicalSkillFolder = path.resolve(skillFolder);
            if (!resolved.startsWith(canonicalSkillFolder + path.sep)) {
                return { success: false, error: `Invalid file path: '${fileName}' escapes the skill folder.` };
            }

            if (!fs.existsSync(resolved)) {
                return { success: false, error: `File '${fileName}' not found in skill '${skillName}'.` };
            }

            try {
                const content = fs.readFileSync(resolved, 'utf-8');
                return { success: true, payload: content };
            } catch (e: any) {
                return { success: false, error: `Error reading file '${fileName}': ${e.message ?? String(e)}` };
            }
        }

        // No fileName — return SKILL.md content + list of all files in skill folder
        const content = fs.readFileSync(skill.filePath, 'utf-8');
        const lines = content.split(/\r\n|\r|\n/);
        const { name, description, headerLines } = parseYamlFrontmatter(lines);

        const bodyLines = lines.slice(headerLines);
        const bodyContent = bodyLines.join('\n');

        // Recursively scan skill folder for all files except SKILL.md itself
        const files: string[] = [];
        const skillFileName = path.basename(skill.filePath);
        if (fs.existsSync(skillFolder) && fs.statSync(skillFolder).isDirectory()) {
            const allFiles = walkFiles(skillFolder);
            for (const file of allFiles) {
                const relativePath = path.relative(skillFolder, file);
                // Skip SKILL.md itself (case-insensitive)
                if (relativePath.toLowerCase() === skillFileName.toLowerCase())
                    continue;
                files.push(relativePath.split(path.sep).join('/'));
            }
        }

        return {
            success: true,
            payload: JSON.stringify({ name, description, content: bodyContent, files })
        };
    } catch (e: any) {
        return { success: false, error: e.message ?? String(e) };
    }
}

// 10. get_rules
export function getRules(params: any, workspaceRoot: string): ToolResult {
    try {
        const globalRulesPath = path.join(os.homedir(), '.agents', 'rules.md');
        const localRulesPath = path.join(workspaceRoot, '.agents', 'rules.md');

        const globalExists = fs.existsSync(globalRulesPath);
        const localExists = fs.existsSync(localRulesPath);

        if (!globalExists && !localExists) {
            return { success: true, payload: '' };
        }

        let content = '';

        if (globalExists) {
            content += '## Global rules\n' + fs.readFileSync(globalRulesPath, 'utf-8');
        }

        if (localExists) {
            const localContent = fs.readFileSync(localRulesPath, 'utf-8');
            const prefix = globalExists
                ? '\n## Local rules (higher priority) of this project\n'
                : '## Local rules of this project\n';
            content += prefix + localContent;
        }

        return { success: true, payload: content };
    } catch (e: any) {
        return { success: false, error: e.message ?? String(e) };
    }
}

// 16. get_agents
export function getAgents(params: any, workspaceRoot: string): ToolResult {
    try {
        // Case-insensitive search for agents.md (AGENTS.md, Agents.md, etc.)
        const candidates = ['AGENTS.md', 'agents.md', 'Agents.md'];
        const agentsPath = candidates
            .map(c => path.join(workspaceRoot, c))
            .find(p => fs.existsSync(p));
        if (!agentsPath) {
            return { success: false, error: "File agents.md doesn't exist." };
        }
        const content = fs.readFileSync(agentsPath, 'utf-8');
        return { success: true, payload: content };
    } catch (e: any) {
        return { success: false, error: e.message ?? String(e) };
    }
}
