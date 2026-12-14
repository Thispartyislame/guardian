export const meta = {
  name: 'review',
  description: 'Review Guardian by area, then have a second agent try to refute each finding',
  whenToUse: 'Before committing a phase, or when asked to review the code. Returns confirmed findings; it does not edit files.',
  phases: [
    { title: 'Review', detail: 'one reviewer per area' },
    { title: 'Verify', detail: 'one skeptic per area tries to refute each finding' },
  ],
}

// args (optional): { focus: "what changed / what to look at", areas: ["service", ...] }
const focus = (args && args.focus) || 'the whole codebase'

const AREAS = [
  {
    key: 'service',
    files: 'src/Guardian.Service/** (Program.cs, GuardianServiceLifetime.cs, SessionMonitor.cs, Native/*.cs, DataDirectoryGuard.cs, RegistryChanges.cs, AccountDirectory.cs, RetentionWorker.cs, Alerts.cs)',
    lens: 'Windows service hosting and P/Invoke correctness: struct layouts, CharSet, handle leaks, SCM session-change semantics, token/SID resolution, ACL code, registry journaling and revert correctness, DI lifetimes and startup/shutdown ordering, exceptions that would crash or hang the service.',
  },
  {
    key: 'ipc-console',
    files: 'src/Guardian.Service/AdminPipeServer.cs, src/Guardian.Ipc/**, src/Guardian.Console/** (MainWindow.xaml(.cs), App.xaml(.cs), ServerCheck.cs, Rows.cs, app.manifest)',
    lens: 'Admin pipe security (ACL, squatting, client verification, DoS by a standard user), protocol robustness, and console behavior: async/UI-thread bugs, wrong bindings, read-only DB usage, validation gaps, misleading UI states.',
  },
  {
    key: 'core-data',
    files: 'src/Guardian.Core/**, src/Guardian.Data/**, tests/Guardian.Tests/**',
    lens: 'Logic and SQL correctness: session tracking, time windows, profile validation/serialization (JSON round-trip of TimeOnly, enum keys), retention, change-journal ordering and MarkReverted semantics, migrations, SQLite read-only/WAL behavior, concurrency, and tests that pass for the wrong reason.',
  },
  {
    key: 'installer-docs',
    files: 'installer/*.ps1, .github/workflows/*.yml, README.md, TESTING.md, ARCHITECTURE.md',
    lens: 'Do the scripts work on Windows PowerShell 5.1 as written (quoting, error handling, $LASTEXITCODE, transcript, idempotent upgrade, uninstall really reverting everything)? Do README/TESTING steps match what the code actually does (wrong commands, wrong expected results)?',
  },
].filter(a => !(args && args.areas) || args.areas.includes(a.key))

const FINDINGS = {
  type: 'object',
  properties: {
    findings: {
      type: 'array',
      items: {
        type: 'object',
        properties: {
          id: { type: 'string', description: 'short unique id, e.g. service-1' },
          file: { type: 'string' },
          line: { type: 'integer' },
          severity: { type: 'string', enum: ['critical', 'major', 'minor'] },
          title: { type: 'string' },
          scenario: { type: 'string', description: 'concrete inputs/state -> wrong result' },
          fix: { type: 'string', description: 'specific change to make' },
        },
        required: ['id', 'file', 'severity', 'title', 'scenario', 'fix'],
      },
    },
  },
  required: ['findings'],
}

const VERDICTS = {
  type: 'object',
  properties: {
    verdicts: {
      type: 'array',
      items: {
        type: 'object',
        properties: {
          id: { type: 'string' },
          verdict: { type: 'string', enum: ['confirmed', 'refuted', 'uncertain'] },
          reason: { type: 'string' },
          fix: { type: 'string', description: 'the fix to apply, corrected if the original proposal was wrong' },
        },
        required: ['id', 'verdict', 'reason'],
      },
    },
  },
  required: ['verdicts'],
}

// Use the repo's specialist agent definitions when the session has loaded them.
async function asReviewer(prompt, opts) {
  try {
    return await agent(prompt, { ...opts, agentType: 'reviewer' })
  } catch (e) {
    return agent(`You are a read-only reviewer: follow .claude/agents/reviewer.md and do not edit files.\n\n${prompt}`, opts)
  }
}

const results = await pipeline(
  AREAS,
  a => asReviewer(
    `Review Guardian (Windows parental control, C#/.NET 8) for real bugs. Focus: ${focus}.\n` +
    `Area: ${a.key}. Files: ${a.files}.\nLook for: ${a.lens}\n` +
    `Read the files fully. Read neighbouring code where a bug crosses into it, but report only findings in your area. ` +
    `Report at most 12 findings, most severe first. An empty list is a fine answer.`,
    { label: `review:${a.key}`, phase: 'Review', schema: FINDINGS }),
  (r, a) => {
    if (!r || !r.findings.length) return { area: a.key, findings: [], verdicts: [] }
    return asReviewer(
      `Adversarially verify these review findings for Guardian's ${a.key} area. For each one, read the code and try to refute it: ` +
      `is the scenario actually reachable, does the cited Win32/.NET/PowerShell behavior really work that way, ` +
      `is it already handled elsewhere? Use "refuted" when it's wrong, "uncertain" if you can't tell, and "confirmed" only when you're convinced. ` +
      `If confirmed but the proposed fix is wrong or incomplete, give the corrected fix.\n\n${JSON.stringify(r.findings, null, 2)}`,
      { label: `verify:${a.key}`, phase: 'Verify', schema: VERDICTS })
      .then(v => ({ area: a.key, findings: r.findings, verdicts: (v && v.verdicts) || [] }),
            e => ({ area: a.key, findings: r.findings, verdicts: [], error: e.message }))
  },
)

const confirmed = [], uncertain = [], refuted = []
for (const r of results.filter(Boolean)) {
  for (const f of r.findings) {
    const v = r.verdicts.find(x => x.id === f.id)
    const item = { ...f, area: r.area, verdict: v ? v.verdict : 'unverified', reason: v ? v.reason : (r.error || 'no verdict returned'), fix: (v && v.fix) || f.fix }
    if (!v || v.verdict === 'uncertain') uncertain.push(item)
    else if (v.verdict === 'confirmed') confirmed.push(item)
    else refuted.push(item)
  }
}
const order = { critical: 0, major: 1, minor: 2 }
confirmed.sort((a, b) => order[a.severity] - order[b.severity])
log(`${confirmed.length} confirmed, ${uncertain.length} uncertain/unverified, ${refuted.length} refuted`)
return { confirmed, uncertain, refuted }
