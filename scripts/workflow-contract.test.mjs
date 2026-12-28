import assert from 'node:assert/strict';
import { readFileSync, mkdtempSync, writeFileSync, existsSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { spawnSync } from 'node:child_process';
import test from 'node:test';

const workflow = name => readFileSync(new URL(`../.github/workflows/${name}.yml`, import.meta.url), 'utf8');

test('three-source acceptance is manual, fixed, serial and stops at the first failure', t => {
  const directory = mkdtempSync(join(tmpdir(), 'onlyipo-three-sources-'));
  t.after(() => rmSync(directory, { recursive: true, force: true }));
  const trace = join(directory, 'calls');
  writeFileSync(join(directory, 'dotnet'), '#!/usr/bin/env bash\ntest "${Financials__RequireReviewedCoverage:-}" = true || exit 91\nprintf "%s|%s\\n" "$Financials__Slug" "$*" >> "$TEST_TRACE"\nif [ "$Financials__Slug" = "${TEST_FAIL_SLUG:-}" ]; then exit 7; fi\n', { mode: 0o700 });
  writeFileSync(join(directory, 'sleep'), '#!/usr/bin/env bash\nprintf "sleep|%s\\n" "$*" >> "$TEST_TRACE"\n', { mode: 0o700 });
  const slugs = ['integris-medtech-limited-ipo', 'tmc-transformers-india-limited-ipo', 'travelstack-tech-limited-ipo'];
  const invoke = (overrides = {}, args = []) => {
    rmSync(trace, { force: true });
    const result = spawnSync('bash', [new URL('./financials-three-sources.sh', import.meta.url).pathname, ...args], {
      encoding: 'utf8', env: { ...process.env, PATH: `${directory}:${process.env.PATH}`, TEST_TRACE: trace,
        GITHUB_EVENT_NAME: 'workflow_dispatch', GITHUB_REF: 'refs/heads/main', TEST_FAIL_SLUG: '', ...overrides }
    });
    return { ...result, calls: existsSync(trace) ? readFileSync(trace, 'utf8').trim().split('\n') : [] };
  };
  const full = invoke();
  assert.equal(full.status, 0);
  assert.deepEqual(full.calls, slugs.flatMap((slug, i) => [...(i ? ['sleep|1'] : []), `${slug}|IPOOnly.Scheduler.dll --financials-once`]));
  assert.match(full.stdout, /not scheduled full recovery/);
  const failed = invoke({ TEST_FAIL_SLUG: slugs[1] });
  assert.equal(failed.status, 7);
  assert.deepEqual(failed.calls, full.calls.slice(0, 3));
  for (const blocked of [invoke({ GITHUB_EVENT_NAME: 'schedule' }), invoke({ GITHUB_REF: 'refs/heads/feature' }), invoke({}, ['arbitrary-slug'])]) {
    assert.equal(blocked.status, 1); assert.deepEqual(blocked.calls, []);
  }
});

test('bounded acceptance keeps environment credentials, existing production guard and full schedule partitions', () => {
  for (const name of ['staging-refresh', 'production-refresh']) {
    const source = workflow(name);
    assert.match(source, /options: \[.*financials-three-sources\]/);
    // refresh-matrix.test.mjs evaluates each real workflow expression for
    // scheduled, full-recovery and targeted dispatch inputs.
    assert.ok(source.includes("github.event_name == 'schedule'"));
    assert.ok(source.includes('["open","upcoming","closed","listed","tracking","financials"]'));
    assert.ok(source.includes("Financials__Enabled: ${{ (matrix.status == 'financials' || matrix.status == 'financials-audited-sources' || matrix.status == 'financials-three-sources') && 'true' || 'false' }}"));
    assert.ok(source.includes('financials-three-sources) bash ../scripts/financials-three-sources.sh ;;'));
    assert.match(source, /^          Financials__SkipFresh: 'true'$/m);
  }
  assert.match(workflow('staging-refresh'), /^        default: ipo$/m);
  assert.match(workflow('production-refresh'), /^        default: open$/m);
  assert.match(workflow('production-refresh'), /^          DeploymentTarget: production$/m);
  const program = readFileSync(new URL('../src/IPOOnly.Scheduler/Program.cs', import.meta.url), 'utf8');
  assert.ok(program.includes('ProductionConnectionGuard.Validate(builder.Configuration.GetConnectionString("IPOOnlyDatabase"))'));
  assert.match(program, /AddHttpClient<IPOOnly\.Scheduler\.Financials\.FinancialEnrichmentService>[^;]+AllowAutoRedirect = false/s);
});

for (const [name, selector] of [['production-refresh', 'matrix.status'], ['staging-refresh', 'matrix.status']]) {
  test(`${name} bounds listed refresh at 20 minutes without changing other task budgets`, () => {
    const expected = `    timeout-minutes: \${{ ${selector} == 'financials' && 50 || ${selector} == 'financials-audited-sources' && 15 || ${selector} == 'tracking' && 30 || ${selector} == 'listed' && 20 || 10 }}`;
    // This is an exact workflow-source contract, not a general YAML parser.
    assert.ok(workflow(name).split('\n').includes(expected));
  });

  test(`${name} retains non-cancelling concurrency and disables document enrichment`, () => {
    const source = workflow(name);
    assert.match(source, /^  cancel-in-progress: false$/m);
    assert.match(source, /^          DocumentEnrichment__Enabled: 'false'$/m);
    assert.match(source, /^          Financials__SkipFresh: 'true'$/m);
    assert.match(source, /^          Tracking__IncludeWatchlisted: 'false'$/m);
  });
}

test('production is opt-in, main-only and isolated from staging credentials', () => {
  const source = workflow('production-refresh');
  assert.match(source, /^  workflow_dispatch:$/m);
  assert.ok(source.includes("- cron: '7 7,16 * * *'"));
  assert.ok(source.includes("if: always() && !cancelled() && github.ref == 'refs/heads/main' && (github.event_name == 'workflow_dispatch' || vars.PRODUCTION_SCHEDULER_ENABLED == 'true')"));
  assert.match(source, /^      max-parallel: 1$/m);
  assert.match(source, /^      fail-fast: false$/m);
  assert.ok(source.includes('options: [all, open, upcoming, closed, listed, tracking, financials, financials-audited-sources, financials-three-sources]'));
  assert.ok(source.includes("github.event_name == 'schedule' && '[\"open\",\"upcoming\",\"closed\",\"listed\",\"tracking\",\"financials\"]'"));
  assert.match(source, /^    environment: production$/m);
  assert.match(source, /^  group: youripo-production-refresh$/m);
  assert.ok(source.includes('secrets.PRODUCTION_DATABASE_CONNECTION'));
  assert.ok(source.includes('secrets.PRODUCTION_UPSTOX_TOKEN'));
  assert.doesNotMatch(source, /secrets\.STAGING_/);
});

test('production watchdog cannot confuse staging success or read production secrets', () => {
  const source = workflow('production-refresh-watchdog');
  assert.ok(source.includes("if: github.ref == 'refs/heads/main' && vars.PRODUCTION_SCHEDULER_ENABLED == 'true'"));
  assert.ok(source.includes("workflows: ['Production data refresh (opt-in)']"));
  assert.ok(source.includes('REFRESH_ENVIRONMENT: production'));
  assert.ok(source.includes('group: production-refresh-watchdog'));
  assert.ok(source.includes('persist-credentials: false'));
  assert.doesNotMatch(source, /secrets\.|environment: production|curl|onrender\.com/);
  assert.match(source, /^    timeout-minutes: 5$/m);
  const checker = readFileSync(new URL('./check-refresh.mjs', import.meta.url), 'utf8');
  assert.ok(checker.includes('actions/workflows/${policy.workflow}/runs?branch=main&event=schedule'));
  assert.ok(checker.includes('const marker = policy.marker'));
});

test('staging remains serial with independent concurrency and credentials', () => {
  const source = workflow('staging-refresh');
  assert.match(source, /^      max-parallel: 1$/m);
  assert.match(source, /^      fail-fast: false$/m);
  assert.match(source, /^    environment: staging$/m);
  assert.match(source, /^  group: onlyipo-staging-refresh$/m);
  assert.ok(source.includes('secrets.STAGING_DATABASE_CONNECTION'));
  assert.doesNotMatch(source, /secrets\.PRODUCTION_/);
});

test('source metadata is manual main-only, pinned, read-only and secret-minimal', () => {
  const source = workflow('financial-source-metadata');
  assert.match(source, /^  workflow_dispatch:$/m);
  assert.doesNotMatch(source, /schedule:|workflow_run:|pull_request:|inputs:|upload-artifact|issues:|actions:|:\s*write\b|write-all|PRODUCTION_|UPSTOX_TOKEN/i);
  assert.ok(source.includes("if: github.ref == 'refs/heads/main' && github.event_name == 'workflow_dispatch'"));
  assert.match(source, /^    environment: staging$/m);
  assert.match(source, /^  group: onlyipo-staging-refresh$/m);
  assert.match(source, /^  cancel-in-progress: false$/m);
  assert.match(source, /^  contents: read$/m);
  assert.match(source, /^    timeout-minutes: 5$/m);
  assert.deepEqual([...source.matchAll(/secrets\.([A-Z_]+)/g)].map(match => match[1]), ['STAGING_DATABASE_CONNECTION']);
  assert.ok(source.includes('actions/checkout@11d5960a326750d5838078e36cf38b85af677262'));
  assert.ok(source.includes('actions/setup-dotnet@67a3573c9a986a3f9c594539f4ab511d57bb3ce9'));
  assert.ok(source.includes('ref: ${{ github.sha }}'));
  assert.ok(source.includes('test "$(git rev-parse HEAD)" = "$GITHUB_SHA"'));
  assert.ok(source.includes('persist-credentials: false'));
  assert.ok(source.includes('dotnet IPOOnly.Scheduler.dll --financial-source-metadata'));
  assert.ok(source.includes('700723581420dd1ac98fd7e9ac529f0ef210eadcaf87fc868a3ad7d114c2f3b7'));
  assert.doesNotMatch(source, /--financials-backfill|--run-once|--tracking-once/);
  const program = readFileSync(new URL('../src/IPOOnly.Scheduler/Program.cs', import.meta.url), 'utf8');
  assert.ok(program.indexOf('FinancialSourceMetadata.RunAsync') < program.indexOf('Host.CreateApplicationBuilder'));
});

// A staging merge cannot silently deploy a different production worker.
test('production requires an immutable accepted worker revision', () => {
  const source = workflow('production-refresh');
  assert.ok(source.includes("vars.PRODUCTION_SCHEDULER_REVISION || 'de41d2e48e35ca50b8221363a058c6f52bd63030'"));
  assert.ok(source.includes('[[ "$APPROVED_WORKER_REVISION" =~ ^[0-9a-f]{40}$ ]]'));
  assert.ok(source.includes('persist-credentials: false'));
});

test('audited-source acceptance is manual, fixed, serial and stops at the first failure', t => {
  const directory = mkdtempSync(join(tmpdir(), 'onlyipo-three-sources-'));
  t.after(() => rmSync(directory, { recursive: true, force: true }));
  const trace = join(directory, 'calls');
  writeFileSync(join(directory, 'dotnet'), `#!/usr/bin/env bash
if [ "$*" = 'IPOOnly.Scheduler.dll --verify-reviewed-data' ]; then
  test -z "\${Financials__Slug:-}" || exit 92
  printf 'readback|%s\\n' "$*" >> "$TEST_TRACE"
  exit "\${TEST_READBACK_EXIT:-0}"
fi
test "\${Financials__RequireReviewedCoverage:-}" = true || exit 91
printf "%s|%s\\n" "$Financials__Slug" "$*" >> "$TEST_TRACE"
if [ "$Financials__Slug" = "\${TEST_FAIL_SLUG:-}" ]; then exit 7; fi
`, { mode: 0o700 });
  writeFileSync(join(directory, 'sleep'), '#!/usr/bin/env bash\nprintf "sleep|%s\\n" "$*" >> "$TEST_TRACE"\n', { mode: 0o700 });
  const slugs = ['atomberg-technologies-limited-ipo', 'social-worth-technologies-limited-ipo', 'oyo-ipo', 'govindah-nutrition-limited-ipo', 'appl-containers-limited-ipo'];
  const invoke = (overrides = {}, args = []) => {
    rmSync(trace, { force: true });
    const result = spawnSync('bash', [new URL('./financials-audited-sources.sh', import.meta.url).pathname, ...args], {
      encoding: 'utf8', env: { ...process.env, PATH: `${directory}:${process.env.PATH}`, TEST_TRACE: trace,
        GITHUB_EVENT_NAME: 'workflow_dispatch', GITHUB_REF: 'refs/heads/main', TEST_FAIL_SLUG: '', ...overrides }
    });
    return { ...result, calls: existsSync(trace) ? readFileSync(trace, 'utf8').trim().split('\n') : [] };
  };
  const full = invoke();
  assert.equal(full.status, 0);
  assert.deepEqual(full.calls, [...slugs.flatMap((slug, i) => [...(i ? ['sleep|1'] : []), `${slug}|IPOOnly.Scheduler.dll --financials-once`]), 'readback|IPOOnly.Scheduler.dll --verify-reviewed-data']);
  assert.match(full.stdout, /not scheduled full recovery/);
  const failed = invoke({ TEST_FAIL_SLUG: slugs[1] });
  assert.equal(failed.status, 7);
  assert.deepEqual(failed.calls, full.calls.slice(0, 3));
  const readbackFailed = invoke({ TEST_READBACK_EXIT: '8' });
  assert.equal(readbackFailed.status, 8);
  assert.deepEqual(readbackFailed.calls, full.calls);
  for (const blocked of [invoke({ GITHUB_EVENT_NAME: 'schedule' }), invoke({ GITHUB_REF: 'refs/heads/feature' }), invoke({}, ['arbitrary-slug'])]) {
    assert.equal(blocked.status, 1); assert.deepEqual(blocked.calls, []);
  }
});

for (const environment of ['staging', 'production']) {
  test(`${environment}: reviewed PDF cache is bounded, public-only and saved after manual acceptance`, () => {
    const source = workflow(`${environment}-refresh`);
    const restore = source.split('      - name: Restore reviewed public PDFs\n')[1].split('      - name: Publish')[0];
    const save = source.split('      - name: Save accepted public PDFs\n')[1];
    assert.ok(restore.includes("if: matrix.status == 'financials' || matrix.status == 'financials-audited-sources'"));
    assert.ok(save.includes("if: success() && matrix.status == 'financials-audited-sources' && steps.reviewed-pdfs.outputs.cache-hit != 'true'"));
    assert.ok(restore.includes('actions/cache/restore@0057852bfaa89a56745cba8c7296529d2fc39830'));
    assert.ok(save.includes('actions/cache/save@0057852bfaa89a56745cba8c7296529d2fc39830'));
    const paths = block => [...block.matchAll(/\$\{\{ runner.temp \}\}\/reviewed-public-pdfs\/([0-9a-f]{64})\.pdf/g)].map(x => x[1]);
    assert.equal(paths(restore).length, 5);
    assert.equal(new Set(paths(restore)).size, 5);
    assert.deepEqual(paths(save), paths(restore));
    const reviewedSources = readFileSync(new URL('../src/IPOOnly.Scheduler/Financials/ReviewedRhpSources.cs', import.meta.url), 'utf8');
    for (const hash of paths(save)) assert.ok(reviewedSources.includes(hash));
    assert.ok(restore.includes("hashFiles('src/IPOOnly.Scheduler/Financials/ReviewedRhpSources.cs')"));
    assert.ok(save.includes('steps.reviewed-pdfs.outputs.cache-primary-key'));
    assert.doesNotMatch(restore + save, /restore-keys|continue-on-error|secrets\.|\.age|\.env|\.dump|\.zip|actions: write/);
    assert.ok(source.includes('Financials__ReviewedPdfCacheDirectory: ${{ runner.temp }}/reviewed-public-pdfs'));
  });
}

for (const environment of ['staging', 'production']) {
  test(`${environment}: TMC restore uses the single reviewed file and only manual acceptance can save it`, () => {
    const source = workflow(`${environment}-refresh`);
    const step = label => source.split('      - name: ' + label + '\n')[1].split('      - name: ')[0];
    const restore = step('Restore reviewed TMC prospectus');
    const save = step('Save accepted TMC prospectus');
    const manifest = readFileSync(new URL('../src/IPOOnly.Scheduler/Financials/ReviewedRhpSources.cs', import.meta.url), 'utf8');
    const tmc = manifest.split('new("tmc-transformers-india-limited-ipo",')[1].split('new("')[0];
    const digest = tmc.match(/"([0-9a-f]{64})"/)[1];
    assert.ok(restore.includes("if: matrix.status == 'financials' || matrix.status == 'financials-three-sources'\n"));
    assert.ok(restore.includes("key: reviewed-tmc-v1-${{ hashFiles('src/IPOOnly.Scheduler/Financials/ReviewedRhpSources.cs') }}"));
    assert.ok(save.includes("if: success() && github.event_name == 'workflow_dispatch' && matrix.status == 'financials-three-sources' && steps.tmc-pdf.outputs.cache-hit != 'true'\n"));
    assert.ok(save.includes('key: ${{ steps.tmc-pdf.outputs.cache-primary-key }}'));
    for (const block of [restore, save]) {
      assert.deepEqual(block.split('\n').filter(line => line.includes('path:')).map(s => s.trim()),
        ['path: ${{ runner.temp }}/reviewed-public-pdfs/' + digest + '.pdf']);
      assert.doesNotMatch(block, /restore-keys|continue-on-error|secrets\.|actions: write|\*|\.env|\.dump/);
    }
    assert.ok(source.indexOf('Save accepted TMC prospectus') > source.indexOf('bash ../scripts/financials-three-sources.sh'));
  });
}
