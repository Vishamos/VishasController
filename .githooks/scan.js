#!/usr/bin/env node
'use strict';
// 프로젝트 파일에서 비밀 값으로 의심되는 패턴을 찾는다.
// 출력은 "파일:줄 [규칙]" 뿐이며, 일치한 값은 절대 출력하지 않는다.
// 사용법: node <이 파일 경로> [검사할 폴더]
//         node <이 파일 경로> --staged   (git pre-commit 훅용: 스테이징된 내용만 검사)

const fs = require('fs');
const path = require('path');
const { execFileSync } = require('child_process');

const args = process.argv.slice(2);
const staged = args.includes('--staged');
const root = path.resolve(args.find((a) => a !== '--staged') || '.');
const self = path.resolve(__filename);

// 생성·의존성 폴더(git 제외 대상)는 건너뛴다: Node, Unity, Python, 빌드 결과
const SKIP_DIRS = new Set([
    'node_modules', '.git',
    'Library', 'Temp', 'Logs', 'obj', 'Build', 'Builds', 'UserSettings',
    '.venv', 'venv', '__pycache__',
]);
const BINARY_EXT = new Set(['.png', '.jpg', '.jpeg', '.gif', '.ico', '.webp', '.zip', '.gz', '.exe', '.dll', '.ttf', '.woff', '.woff2', '.pdf']);
const MAX_SIZE = 1024 * 1024;
// 패키지 잠금 파일의 긴 hex는 패키지 커밋 해시다. 이 파일들은 long-hex-literal만 건너뛴다.
const LOCK_FILES = new Set(['packages-lock.json', 'package-lock.json']);

const RULES = [
    ['naver-cookie', /NID_(AUT|SES)\s*=\s*(?!\$\{)[A-Za-z0-9+/=_%-]{8,}/],
    ['password-literal', /\b(pass(word)?|pwd|secret|token)\b\s*[:=]\s*['"`][^'"`\s$]{4,}['"`]/i],
    ['private-ip', /\b(10\.\d{1,3}|192\.168|172\.(1[6-9]|2\d|3[01]))\.\d{1,3}\.\d{1,3}\b/],
    ['private-key', /-----BEGIN [A-Z ]*PRIVATE KEY-----/],
    ['long-hex-literal', /['"`][0-9a-fA-F]{32,}['"`]/],
    ['db-url', /\b(mysql|mariadb|postgres(ql)?|mongodb(\+srv)?):\/\/[^\s'"/]*:[^\s'"@/]+@/i],
];

// .env 계열 파일은 열지 않는다.
function isEnvFile(name) {
    return name === '.env' || name.startsWith('.env.') || name.endsWith('.env');
}

const findings = [];
const envFiles = [];
let scanned = 0;

function walk(dir) {
    let entries;
    try {
        entries = fs.readdirSync(dir, { withFileTypes: true });
    } catch (err) {
        console.error(`폴더 읽기 실패: ${path.relative(root, dir) || '.'} (${err.code})`);
        return;
    }
    for (const entry of entries) {
        const full = path.join(dir, entry.name);
        if (entry.isDirectory()) {
            if (!SKIP_DIRS.has(entry.name)) walk(full);
            continue;
        }
        if (!entry.isFile()) continue;
        if (isEnvFile(entry.name)) {
            envFiles.push(path.relative(root, full));
            continue;
        }
        if (full === self || BINARY_EXT.has(path.extname(entry.name).toLowerCase())) continue;
        scanFile(full);
    }
}

function scanFile(file) {
    let text;
    try {
        if (fs.statSync(file).size > MAX_SIZE) return;
        text = fs.readFileSync(file, 'utf8');
    } catch (err) {
        console.error(`파일 읽기 실패: ${path.relative(root, file)} (${err.code})`);
        return;
    }
    scanText(path.relative(root, file), text);
}

function scanText(rel, text) {
    scanned++;
    const isLock = LOCK_FILES.has(path.basename(rel));
    const lines = text.split(/\r?\n/);
    lines.forEach((line, i) => {
        for (const [name, re] of RULES) {
            if (isLock && name === 'long-hex-literal') continue;
            if (re.test(line)) findings.push(`${rel}:${i + 1} [${name}]`);
        }
    });
}

// git 저장소면 커밋될 수 있는 파일(추적 중 + 무시되지 않은 새 파일)만 검사한다.
// git이 무시하는 파일(로컬 설정, IDE 파일)은 커밋되지 않으므로 오탐으로 진짜 발견을 가리지 않게 뺀다.
function gitFiles() {
    try {
        const out = execFileSync('git', ['ls-files', '--cached', '--others', '--exclude-standard', '-z'],
            { cwd: root, encoding: 'utf8', stdio: ['ignore', 'pipe', 'ignore'], maxBuffer: 64 * 1024 * 1024 });
        return out.split('\0').filter(Boolean);
    } catch {
        return null; // git 없음 또는 저장소 아님
    }
}

// 스테이징된 내용을 작업 폴더가 아니라 git 인덱스에서 읽는다(커밋에 실제로 들어갈 내용).
// git 실행이 실패하면 예외로 끝나 종료 코드가 0이 아니므로 훅이 커밋을 막는다.
function scanStaged() {
    const git = (a) => execFileSync('git', a, { cwd: root, encoding: 'utf8', maxBuffer: 256 * 1024 * 1024 });
    const files = git(['diff', '--cached', '--name-only', '--no-renames', '--diff-filter=ACM', '--ignore-submodules', '-z']).split('\0').filter(Boolean);
    for (const rel of files) {
        const name = path.basename(rel);
        if (isEnvFile(name)) { envFiles.push(rel); continue; }
        if (path.join(root, rel) === self || BINARY_EXT.has(path.extname(name).toLowerCase())) continue;
        const text = git(['show', `:${rel}`]);
        if (Buffer.byteLength(text) > MAX_SIZE) continue;
        scanText(rel, text);
    }
}

const listed = staged ? null : gitFiles();
if (staged) {
    scanStaged();
} else if (listed) {
    for (const rel of listed) {
        const full = path.join(root, rel);
        const parts = rel.split('/');
        if (parts.some((p) => SKIP_DIRS.has(p))) continue;
        const name = parts[parts.length - 1];
        if (isEnvFile(name)) { envFiles.push(path.relative(root, full)); continue; }
        if (full === self || BINARY_EXT.has(path.extname(name).toLowerCase())) continue;
        if (!fs.existsSync(full)) continue; // 지운 뒤 아직 커밋 안 한 파일
        scanFile(full);
    }
} else {
    walk(root);
}

console.log(`검사한 파일: ${scanned}개${staged ? ' (스테이징된 내용만)' : listed ? ' (git이 무시하는 파일 제외)' : ''}`);
if (envFiles.length > 0) {
    console.log(`경고: 프로젝트 안에 .env 계열 파일이 있습니다 (내용은 읽지 않음). .gitignore 포함 여부를 확인하세요.`);
    envFiles.forEach((f) => console.log(`  ${f}`));
}
if (findings.length === 0) {
    console.log('의심 항목 없음');
    process.exit(0);
}
console.log(`의심 항목 ${findings.length}건:`);
findings.forEach((f) => console.log(`  ${f}`));
process.exit(1);
