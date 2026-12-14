export const meta = {
  name: 'build-phase',
  description: 'Orchestrate a Guardian phase: plan, specialists implement in order, review, fix',
  whenToUse: 'To build the next phase from ARCHITECTURE.md (args: { phase: "2" }), or just to review and fix (args: { reviewOnly: true }). Leaves changes uncommitted for the main session to check and commit.',
  phases: [
    { title: 'Plan', detail: 'break the phase into tasks owned by specialists' },
    { title: 'Implement', detail: 'core-data, windows-service, console-wpf, installer-docs, in that order' },
    { title: 'Review', detail: 'nested review workflow' },
    { title: 'Fix', detail: 'apply confirmed findings, rebuild, retest' },
  ],
}

// args: { phase?: "2", goal?: "extra instructions", reviewOnly?: boolean, focus?: "for reviewOnly" }
const A = args || {}
const OWNERS = ['core-data', 'windows-service', 'console-wpf', 'installer-docs'] // dependency order

// Run with a specialist definition from .claude/agents when the session has it loaded,
// otherwise tell a default agent to follow that file.
async function specialist(type, prompt, opts) {
  try {
    return await agent(prompt, { ...opts, agentType: type })
  } catch (e) {
    return agent(`Act as the "${type}" specialist: follow .claude/agents/${type}.md.\n\n${prompt}`, opts)
  }
}

const PLAN = {
  type: 'object',
  properties: {
    summary: { type: 'string' },
    tasks: {
      type: 'array',
      items: {
        type: 'object',
        properties: {
          id: { type: 'string' },
          owner: { type: 'string', enum: OWNERS },
          title: { type: 'string' },
          detail: { type: 'string', description: 'what to build, the Windows mechanism to use, and how to test it' },
          files: { type: 'array', items: { type: 'string' } },
        },
        required: ['id', 'owner', 'title', 'detail'],
      },
    },
    acceptance: { type: 'array', items: { type: 'string' }, description: 'checks that prove the phase works' },
  },
  required: ['summary', 'tasks', 'acceptance'],
}

const REPORT = {
  type: 'object',
  properties: {
    summary: { type: 'string' },
    filesChanged: { type: 'array', items: { type: 'string' } },
    buildPassed: { type: 'boolean' },
    testsPassed: { type: 'boolean' },
    testCount: { type: 'integer' },
    openQuestions: { type: 'array', items: { type: 'string' }, description: 'decisions only the owner can make' },
  },
  required: ['summary', 'filesChanged', 'buildPassed', 'testsPassed'],
}

const reports = []
let plan = null

if (!A.reviewOnly) {
  if (!A.phase) throw new Error('Pass args.phase (e.g. "2"), or args.reviewOnly: true')

  phase('Plan')
  plan = await agent(
    `Plan Phase ${A.phase} of Guardian. Read ARCHITECTURE.md (phase plan, mechanisms, bypass list), CLAUDE.md (settled decisions, status) ` +
    `and the existing code. Break the phase into tasks, each owned by one specialist: ` +
    `core-data (Core/Data/Ipc logic + tests), windows-service (service + Win32), console-wpf (admin console / agent UI), ` +
    `installer-docs (scripts, CI, README/ARCHITECTURE/TESTING/CLAUDE.md status). Put testable logic in core-data tasks. ` +
    `Specialists run one after another in that order, so later tasks may rely on earlier ones. ` +
    `Respect the settled decisions; don't re-choose them.${A.goal ? `\nExtra instructions: ${A.goal}` : ''}`,
    { label: 'plan', phase: 'Plan', schema: PLAN })
  if (!plan) throw new Error('Planner returned nothing')
  log(`Plan: ${plan.tasks.length} tasks. ${plan.summary}`)

  // Sequential on purpose: specialists share one working tree and one build.
  for (const owner of OWNERS) {
    const mine = plan.tasks.filter(t => t.owner === owner)
    if (!mine.length) continue
    const done = reports.map(r => `- ${r.owner}: ${r.summary}`).join('\n') || '(none yet)'
    const r = await specialist(owner,
      `Implement your part of Guardian Phase ${A.phase}.\nPhase summary: ${plan.summary}\n` +
      `Your tasks:\n${JSON.stringify(mine, null, 2)}\n` +
      `Already done by earlier specialists:\n${done}\n` +
      `Phase acceptance checks:\n${plan.acceptance.map(c => `- ${c}`).join('\n')}\n` +
      `Finish by running \`dotnet build Guardian.sln\` and \`dotnet test tests/Guardian.Tests\` and fixing anything you broke. Don't commit.`,
      { label: `implement:${owner}`, phase: 'Implement', schema: REPORT })
    if (r) reports.push({ owner, ...r })
    if (r && (!r.buildPassed || !r.testsPassed)) log(`${owner} reports build/tests failing; later stages will see it`)
  }
}

phase('Review')
const focus = A.reviewOnly
  ? (A.focus || 'the whole codebase')
  : `Phase ${A.phase} changes: ${reports.flatMap(r => r.filesChanged || []).join(', ')}. Summary: ${plan.summary}`
const review = await workflow('review', { focus })
const confirmed = (review && review.confirmed) || []

let fix = null
if (confirmed.length) {
  phase('Fix')
  fix = await agent(
    `Fix these confirmed review findings in Guardian. Each has the reason it was confirmed and the fix to apply; ` +
    `if a fix is wrong on closer reading, do the right fix and say so. Add or update unit tests for any Core/Data logic you change, ` +
    `and TESTING.md steps for Windows-only behavior you change. Follow the conventions in CLAUDE.md. ` +
    `Finish with \`dotnet build Guardian.sln\` and \`dotnet test tests/Guardian.Tests\` passing. Don't commit.\n\n` +
    JSON.stringify(confirmed, null, 2),
    { label: 'fix', phase: 'Fix', schema: REPORT })
}

return {
  plan,
  implementation: reports,
  review: { confirmed, uncertain: (review && review.uncertain) || [], refutedCount: ((review && review.refuted) || []).length },
  fix,
  openQuestions: [...reports.flatMap(r => r.openQuestions || []), ...((fix && fix.openQuestions) || [])],
}
