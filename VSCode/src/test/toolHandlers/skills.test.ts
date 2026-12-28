/**
 * Unit tests for skills, rules, and agents tools:
 * getSkillsMetadata, readSkillContent, getRules, getAgents
 * (toolHandlers/skills.ts).
 */
import * as chai from 'chai';
import chaiAsPromised = require('chai-as-promised');
import * as sinon from 'sinon';
import * as path from 'path';
import { fsStub, osStub, toolHandlers, dirent, WORKSPACE, resetStubs } from './setup';

chai.use(chaiAsPromised);
const expect = chai.expect;

// Mirrors the code under test: the global root is built from os.homedir(), whose stub default
// (`/fake/home`, see setup.ts `resetStubs`) is read here rather than copied as a literal.
const GLOBAL_ROOT = path.join(osStub.homedir(), '.agents');

const SKILL = '---\nname: My Skill\ndescription: A test skill\n---\n# Content';

/**
 * Builds a virtual tree out of `{ absoluteFilePath: content }`: every ancestor folder becomes a
 * directory, so `existsSync`, `statSync`, `readdirSync` (withFileTypes) and `readFileSync` answer
 * for the same tree — exactly like the real filesystem would.
 *
 * `links` maps a link path to the directory it points at (a symlink or a Windows junction): the
 * link is reported as a link, NOT as a directory, and following it is the caller's job through
 * `statSync` — exactly what Node's lstat-based `Dirent` does.
 *
 * NOTE: patches `fsStub` only (unlike `stubFsTree`, which swaps both module identities). The
 * skills handler is bound to `fsStub` because `setup.ts` intercepts 'fs' before importing the
 * toolHandlers barrel; a test that needs the other identity must use `stubFsTree`.
 */
function stubSkillTree(files: Record<string, string>, links: Record<string, string> = {}): void {
    const dirs = new Set<string>();
    const addDir = (dir: string): void => {
        while (dir && !dirs.has(dir)) {
            dirs.add(dir);
            const parent = path.dirname(dir);
            if (parent === dir) break;
            dir = parent;
        }
    };
    for (const file of Object.keys(files)) addDir(path.dirname(file));

    // Following links, one hop: a path under a link lives under the link's target instead.
    const resolve = (p: string): string => {
        for (const [link, target] of Object.entries(links)) {
            if (p === link) return target;
            if (p.startsWith(link + path.sep)) return path.join(target, p.slice(link.length + 1));
        }
        return p;
    };

    (fsStub.existsSync as sinon.SinonStub).callsFake((p: unknown) => {
        const key = String(p);
        return key in files || dirs.has(resolve(key));
    });
    (fsStub.statSync as sinon.SinonStub).callsFake((p: unknown) => ({
        isDirectory: () => dirs.has(resolve(String(p))),
    }));
    (fsStub.readFileSync as sinon.SinonStub).callsFake((p: unknown) => {
        const key = resolve(String(p));
        if (!(key in files)) throw new Error(`ENOENT: no such file or directory, open '${key}'`);
        return files[key];
    });
    (fsStub.readdirSync as sinon.SinonStub).callsFake((p: unknown) => {
        const raw = String(p);
        const dir = resolve(raw);
        const names = new Set<string>();
        for (const d of dirs) {
            if (path.dirname(d) === dir) names.add(path.basename(d));
        }
        for (const f of Object.keys(files)) {
            if (path.dirname(f) === dir) names.add(path.basename(f));
        }
        // A link is an entry of its PARENT folder, which is where a walker sees it.
        for (const link of Object.keys(links)) {
            if (path.dirname(link) === raw) names.add(path.basename(link));
        }
        return [...names].map(name => {
            const full = path.join(raw, name);
            const isLink = full in links;
            return dirent(name, !isLink && dirs.has(resolve(full)), isLink);
        });
    });
}

describe('skills', () => {
    afterEach(() => resetStubs());

    // -----------------------------------------------------------------------
    // getSkillsMetadata
    // -----------------------------------------------------------------------

    describe('getSkillsMetadata', () => {
        it('should parse YAML frontmatter and return name+description', () => {
            stubSkillTree({
                [path.join(WORKSPACE, '.agents', 'skills', 'my-skill', 'SKILL.md')]: SKILL,
            });

            const result = toolHandlers.dispatchTool('get_skills_metadata', '{}', WORKSPACE);

            expect(result.success).to.be.true;
            const parsed = JSON.parse(result.payload!);
            expect(parsed).to.have.length(1);
            expect(parsed[0].name).to.equal('My Skill');
            expect(parsed[0].description).to.equal('A test skill');
            // Абсолютный путь — для кнопки «открыть файл скилла» в настройках:
            // скиллы лежат в разных папках, одной общей не бывает. Абсолютность
            // обязательна: относительный путь хост резолвил бы от воркспейса,
            // а глобальный скилл лежит в ~/.agents/skills.
            expect(parsed[0].filePath).to.be.a('string').and.not.be.empty;
            expect(path.isAbsolute(parsed[0].filePath)).to.be.true;
        });

        it('should skip skills without name or description', () => {
            stubSkillTree({
                [path.join(WORKSPACE, '.agents', 'skills', 'bad-skill', 'SKILL.md')]:
                    '---\nname: Only Name\n---\n# Content',
            });

            const result = toolHandlers.dispatchTool('get_skills_metadata', '{}', WORKSPACE);

            expect(result.success).to.be.true;
            const parsed = JSON.parse(result.payload!);
            expect(parsed).to.have.length(0);
        });

        it('should return empty array when no skills found', () => {
            stubSkillTree({});

            const result = toolHandlers.dispatchTool('get_skills_metadata', '{}', WORKSPACE);

            expect(result.success).to.be.true;
            const parsed = JSON.parse(result.payload!);
            expect(parsed).to.deep.equal([]);
        });

        it('should find a global skill under ~/.agents/skills', () => {
            stubSkillTree({
                [path.join(GLOBAL_ROOT, 'skills', 'deploy', 'SKILL.md')]: SKILL,
            });

            const result = toolHandlers.dispatchTool('get_skills_metadata', '{}', WORKSPACE);

            expect(result.success).to.be.true;
            const parsed = JSON.parse(result.payload!);
            expect(parsed).to.have.length(1);
            expect(parsed[0].filePath).to.include(path.join('.agents', 'skills', 'deploy'));
        });

        it('should ignore a folder one level deeper than the limit', () => {
            // `.agents/skills/{name}` = 3, so `.agents/skills/a/b` = 4 is already outside.
            stubSkillTree({
                [path.join(WORKSPACE, '.agents', 'skills', 'a', 'b', 'SKILL.md')]: SKILL,
            });

            const result = toolHandlers.dispatchTool('get_skills_metadata', '{}', WORKSPACE);

            expect(result.success).to.be.true;
            const parsed = JSON.parse(result.payload!);
            expect(parsed).to.have.length(0);
        });

        it('should match the skills segment case-insensitively', () => {
            stubSkillTree({
                [path.join(WORKSPACE, '.agents', 'Skills', 'upper', 'SKILL.md')]: SKILL,
            });

            const result = toolHandlers.dispatchTool('get_skills_metadata', '{}', WORKSPACE);

            expect(result.success).to.be.true;
            const parsed = JSON.parse(result.payload!);
            expect(parsed).to.have.length(1);
        });

        it('should ignore a SKILL.md in the search root itself', () => {
            // No skill folder at all — its name would be the root's name.
            stubSkillTree({
                [path.join(WORKSPACE, 'SKILL.md')]: SKILL,
            });

            const result = toolHandlers.dispatchTool('get_skills_metadata', '{}', WORKSPACE);

            expect(result.success).to.be.true;
            const parsed = JSON.parse(result.payload!);
            expect(parsed).to.have.length(0);
        });

        it('should skip a skills folder inside node_modules or bin', () => {
            // Without SKIP_DIRS `node_modules/skills/{name}` reaches the prompt — the same class of
            // noise the depth limit exists for.
            stubSkillTree({
                [path.join(WORKSPACE, 'node_modules', 'skills', 'pkg', 'SKILL.md')]: SKILL,
                [path.join(WORKSPACE, 'bin', 'skills', 'pkg2', 'SKILL.md')]: SKILL,
            });

            const result = toolHandlers.dispatchTool('get_skills_metadata', '{}', WORKSPACE);

            expect(result.success).to.be.true;
            const parsed = JSON.parse(result.payload!);
            expect(parsed).to.have.length(0);
        });

        it('should skip a skill whose folder name differs only in case', () => {
            stubSkillTree({
                [path.join(WORKSPACE, '.agents', 'skills', 'Deploy', 'SKILL.md')]: SKILL,
                [path.join(WORKSPACE, 'vendor', 'skills', 'deploy', 'SKILL.md')]: SKILL,
            });

            const result = toolHandlers.dispatchTool('get_skills_metadata', '{}', WORKSPACE);

            expect(result.success).to.be.true;
            const parsed = JSON.parse(result.payload!);
            expect(parsed).to.have.length(1);
        });

        it('should pick the same-named skill deterministically, ordinal by folder name', () => {
            // `vendor` is inserted FIRST, so the raw readdir order would give it the win: the
            // assertion holds only because the walk sorts the entries.
            stubSkillTree({
                [path.join(WORKSPACE, 'vendor', 'skills', 'dup', 'SKILL.md')]: SKILL,
                [path.join(WORKSPACE, '.agents', 'skills', 'dup', 'SKILL.md')]: SKILL,
            });

            const result = toolHandlers.dispatchTool('get_skills_metadata', '{}', WORKSPACE);

            expect(result.success).to.be.true;
            const parsed = JSON.parse(result.payload!);
            expect(parsed).to.have.length(1);
            expect(parsed[0].filePath).to.include(path.join('.agents', 'skills', 'dup'));
        });

        it('should fold only ASCII letters, unlike JS toUpperCase', () => {
            // The fold is ASCII-only on purpose: that is the one fold Node and the CLR agree on
            // (see foldOrdinal). `ı` stays a different letter and a file named SKıLL.md is not a
            // skill at all — JS toUpperCase would fold both and break parity with the VS host.
            stubSkillTree({
                [path.join(WORKSPACE, '.agents', 'skills', 'deploy', 'SKILL.md')]: SKILL,
                [path.join(WORKSPACE, 'vendor', 'skills', 'depıoy', 'SKILL.md')]: SKILL,
                [path.join(WORKSPACE, 'vendor', 'skills', 'dotless', 'SKıLL.md')]: SKILL,
            });

            const result = toolHandlers.dispatchTool('get_skills_metadata', '{}', WORKSPACE);

            expect(result.success).to.be.true;
            const parsed = JSON.parse(result.payload!);
            expect(parsed).to.have.length(2);
            expect(parsed[0].filePath).to.include(path.join('.agents', 'skills', 'deploy'));
            expect(parsed[1].filePath).to.include(path.join('skills', 'depıoy'));
        });

        it('should fold the name to UPPER case, as StringComparer.OrdinalIgnoreCase does', () => {
            // `Apps` vs `_vendor`: under an upper fold `APPS` < `_VENDOR` (underscore is 0x5F,
            // after `Z`), under a lower fold `_` < `a` and the winner flips. Insertion order
            // favours `_vendor` too, so both a missing sort and a lower fold fail here.
            stubSkillTree({
                [path.join(WORKSPACE, '_vendor', 'skills', 'dup', 'SKILL.md')]: SKILL,
                [path.join(WORKSPACE, 'Apps', 'skills', 'dup', 'SKILL.md')]: SKILL,
            });

            const result = toolHandlers.dispatchTool('get_skills_metadata', '{}', WORKSPACE);

            expect(result.success).to.be.true;
            const parsed = JSON.parse(result.payload!);
            expect(parsed).to.have.length(1);
            expect(parsed[0].filePath).to.include(path.join('Apps', 'skills', 'dup'));
        });

        it('should descend into a skills folder that is a symlink to a directory', () => {
            // On Windows a junction reports Dirent.isDirectory() === false; classifying by lstat
            // would lose a linked skills folder that the VS host finds.
            const skillsLink = path.join(WORKSPACE, '.agents', 'skills');
            const realSkills = path.join(WORKSPACE, 'real-skills');
            stubSkillTree(
                {
                    [path.join(WORKSPACE, '.agents', '.gitkeep')]: '',
                    [path.join(realSkills, 'linked', 'SKILL.md')]: SKILL,
                },
                { [skillsLink]: realSkills });

            const result = toolHandlers.dispatchTool('get_skills_metadata', '{}', WORKSPACE);

            expect(result.success).to.be.true;
            const parsed = JSON.parse(result.payload!);
            expect(parsed).to.have.length(1);
            expect(parsed[0].name).to.equal('My Skill');
        });

        it('should ignore skill files far beyond the depth limit', () => {
            // `.agents/skills/{name}` = 3 (canonical); `.agents/skills/a/b/deeper/{name}` = 5.
            stubSkillTree({
                [path.join(WORKSPACE, '.agents', 'skills', 'at-limit', 'SKILL.md')]: SKILL,
                [path.join(WORKSPACE, '.agents', 'skills', 'a', 'b', 'deeper', 'SKILL.md')]: SKILL,
            });

            const result = toolHandlers.dispatchTool('get_skills_metadata', '{}', WORKSPACE);

            expect(result.success).to.be.true;
            const parsed = JSON.parse(result.payload!);
            expect(parsed).to.have.length(1);
            expect(parsed[0].filePath).to.include('at-limit');
        });

        it('should ignore vendored skills from IDE resources', () => {
            // The real tree that used to leak into the prompt.
            stubSkillTree({
                [path.join(WORKSPACE, '.vscode-test', 'vscode-win32-x64-archive-1.147.0', '8a14f0cc1b',
                    'resources', 'app', 'extensions', 'copilot', 'assets', 'prompts', 'skills', 'vendor', 'SKILL.md')]: SKILL,
                [path.join(WORKSPACE, '.agents', 'skills', 'mine', 'SKILL.md')]: SKILL,
            });

            const result = toolHandlers.dispatchTool('get_skills_metadata', '{}', WORKSPACE);

            expect(result.success).to.be.true;
            const parsed = JSON.parse(result.payload!);
            expect(parsed).to.have.length(1);
            expect(parsed[0].filePath).to.include('mine');
        });

        it('should ignore a SKILL.md outside a skills folder', () => {
            stubSkillTree({
                [path.join(WORKSPACE, 'docs', 'SKILL.md')]: SKILL,
                [path.join(WORKSPACE, 'docs', 'sub', 'SKILL.md')]: SKILL,
            });

            const result = toolHandlers.dispatchTool('get_skills_metadata', '{}', WORKSPACE);

            expect(result.success).to.be.true;
            const parsed = JSON.parse(result.payload!);
            expect(parsed).to.have.length(0);
        });

        it('should let a local skill shadow a global one with the same name', () => {
            stubSkillTree({
                [path.join(WORKSPACE, '.agents', 'skills', 'deploy', 'SKILL.md')]: SKILL,
                [path.join(GLOBAL_ROOT, 'skills', 'deploy', 'SKILL.md')]: SKILL,
            });

            const result = toolHandlers.dispatchTool('get_skills_metadata', '{}', WORKSPACE);

            expect(result.success).to.be.true;
            const parsed = JSON.parse(result.payload!);
            expect(parsed).to.have.length(1);
            expect(parsed[0].filePath).to.include(WORKSPACE);
        });
    });

    // -----------------------------------------------------------------------
    // readSkillContent
    // -----------------------------------------------------------------------

    describe('readSkillContent', () => {
        const skillFile = path.join(WORKSPACE, '.agents', 'skills', 'my-skill', 'SKILL.md');

        it('should return skill content with frontmatter stripped', () => {
            stubSkillTree({ [skillFile]: SKILL });

            const payload = JSON.stringify({ skillName: 'my-skill' });
            const result = toolHandlers.dispatchTool('read_skill_content', payload, WORKSPACE);

            expect(result.success).to.be.true;
            const parsed = JSON.parse(result.payload!);
            expect(parsed.content).to.include('# Content');
            // Frontmatter should be stripped
            expect(parsed.content).to.not.include('---');
            expect(parsed.content).to.not.include('name:');
        });

        it('should return error when skill not found', () => {
            stubSkillTree({});

            const payload = JSON.stringify({ skillName: 'nonexistent' });
            const result = toolHandlers.dispatchTool('read_skill_content', payload, WORKSPACE);

            expect(result.success).to.be.false;
            expect(result.error).to.include('Skill file not found');
            expect(result.error).to.include('nonexistent');
        });

        it('should include name and description from frontmatter', () => {
            stubSkillTree({ [skillFile]: SKILL });

            const payload = JSON.stringify({ skillName: 'my-skill' });
            const result = toolHandlers.dispatchTool('read_skill_content', payload, WORKSPACE);

            expect(result.success).to.be.true;
            const parsed = JSON.parse(result.payload!);
            expect(parsed.name).to.equal('My Skill');
            expect(parsed.description).to.equal('A test skill');
        });

        it('should include files list when no fileName provided', () => {
            stubSkillTree({
                [skillFile]: SKILL,
                [path.join(WORKSPACE, '.agents', 'skills', 'my-skill', 'references', 'api.md')]: 'API spec',
            });

            const payload = JSON.stringify({ skillName: 'my-skill' });
            const result = toolHandlers.dispatchTool('read_skill_content', payload, WORKSPACE);

            expect(result.success).to.be.true;
            const parsed = JSON.parse(result.payload!);
            expect(parsed.files).to.be.an('array');
            expect(parsed.files).to.include('references/api.md');
            // SKILL.md should NOT be in the files list
            expect(parsed.files).to.not.include('SKILL.md');
        });
    });

    // -----------------------------------------------------------------------
    // readSkillContent with fileName (merged read_skill_reference)
    // -----------------------------------------------------------------------

    describe('readSkillContent with fileName', () => {
        const skillFile = path.join(WORKSPACE, '.agents', 'skills', 'my-skill', 'SKILL.md');

        it('should read a specific file from the skill folder', () => {
            stubSkillTree({
                [skillFile]: SKILL,
                [path.join(WORKSPACE, '.agents', 'skills', 'my-skill', 'references', 'api.md')]: 'Reference file content here',
            });

            const payload = JSON.stringify({ skillName: 'my-skill', fileName: 'references/api.md' });
            const result = toolHandlers.dispatchTool('read_skill_content', payload, WORKSPACE);

            expect(result.success).to.be.true;
            expect(result.payload).to.equal('Reference file content here');
        });

        it('should read a file from a subdirectory (references/api-spec.md)', () => {
            stubSkillTree({
                [skillFile]: SKILL,
                [path.join(WORKSPACE, '.agents', 'skills', 'my-skill', 'references', 'api-spec.md')]: 'API spec content',
            });

            const payload = JSON.stringify({ skillName: 'my-skill', fileName: 'references/api-spec.md' });
            const result = toolHandlers.dispatchTool('read_skill_content', payload, WORKSPACE);

            expect(result.success).to.be.true;
            expect(result.payload).to.equal('API spec content');
        });

        it('should block path traversal attempts (../../etc/passwd)', () => {
            stubSkillTree({ [skillFile]: SKILL });

            const payload = JSON.stringify({ skillName: 'my-skill', fileName: '../../etc/passwd' });
            const result = toolHandlers.dispatchTool('read_skill_content', payload, WORKSPACE);

            expect(result.success).to.be.false;
            expect(result.error).to.include('escapes the skill folder');
        });

        it('should return error when file not found', () => {
            stubSkillTree({ [skillFile]: SKILL });

            const payload = JSON.stringify({ skillName: 'my-skill', fileName: 'nonexistent.md' });
            const result = toolHandlers.dispatchTool('read_skill_content', payload, WORKSPACE);

            expect(result.success).to.be.false;
            expect(result.error).to.include('not found');
        });
    });

    // -----------------------------------------------------------------------
    // getRules
    // -----------------------------------------------------------------------

    describe('getRules', () => {
        beforeEach(() => {
            (osStub.homedir as sinon.SinonStub).returns('/fake/home');
        });

        it('should return empty string when no rules files exist', () => {
            (fsStub.existsSync as sinon.SinonStub).returns(false);

            const result = toolHandlers.dispatchTool('get_rules', '{}', WORKSPACE);

            expect(result.success).to.be.true;
            expect(result.payload).to.equal('');
        });

        it('should return global rules only when local doesn\'t exist', () => {
            // First call: globalRulesPath exists → true; second: localRulesPath → false
            (fsStub.existsSync as sinon.SinonStub)
                .onCall(0).returns(true)
                .onCall(1).returns(false);
            (fsStub.readFileSync as sinon.SinonStub).returns('Global rule content');

            const result = toolHandlers.dispatchTool('get_rules', '{}', WORKSPACE);

            expect(result.success).to.be.true;
            expect(result.payload).to.include('## Global rules');
            expect(result.payload).to.include('Global rule content');
            // Should NOT include local rules header
            expect(result.payload).to.not.include('Local rules');
        });

        it('should return local rules only when global doesn\'t exist', () => {
            (fsStub.existsSync as sinon.SinonStub)
                .onCall(0).returns(false)
                .onCall(1).returns(true);
            (fsStub.readFileSync as sinon.SinonStub).returns('Local rule content');

            const result = toolHandlers.dispatchTool('get_rules', '{}', WORKSPACE);

            expect(result.success).to.be.true;
            expect(result.payload).to.include('## Local rules of this project');
            expect(result.payload).to.include('Local rule content');
            // Should NOT include global rules header
            expect(result.payload).to.not.include('## Global rules');
        });

        it('should combine global and local rules with proper headers', () => {
            (fsStub.existsSync as sinon.SinonStub)
                .onCall(0).returns(true)
                .onCall(1).returns(true);
            (fsStub.readFileSync as sinon.SinonStub)
                .onCall(0).returns('Global content')
                .onCall(1).returns('Local content');

            const result = toolHandlers.dispatchTool('get_rules', '{}', WORKSPACE);

            expect(result.success).to.be.true;
            expect(result.payload).to.include('## Global rules');
            expect(result.payload).to.include('Global content');
            expect(result.payload).to.include('## Local rules (higher priority) of this project');
            expect(result.payload).to.include('Local content');
            // Global should come before local
            expect(result.payload!.indexOf('Global content')).to.be.lessThan(result.payload!.indexOf('Local content'));
        });
    });

    // -----------------------------------------------------------------------
    // getAgents
    // -----------------------------------------------------------------------

    describe('getAgents', () => {
        it('should read AGENTS.md when it exists', () => {
            (fsStub.existsSync as sinon.SinonStub)
                .onCall(0).returns(true); // AGENTS.md exists
            (fsStub.readFileSync as sinon.SinonStub).returns('# Agents\nRules here');

            const result = toolHandlers.dispatchTool('get_agents', '{}', WORKSPACE);

            expect(result.success).to.be.true;
            expect(result.payload).to.include('Rules here');
        });

        it('should return error when no agents.md file found', () => {
            (fsStub.existsSync as sinon.SinonStub).returns(false);

            const result = toolHandlers.dispatchTool('get_agents', '{}', WORKSPACE);

            expect(result.success).to.be.false;
            expect(result.error).to.include("agents.md doesn't exist");
        });
    });
});
