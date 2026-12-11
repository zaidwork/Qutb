import { describe, it } from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import {
  buildClientDirectoryItems,
  buildPrintableMonthlyReportHtml,
  buildTeamDirectoryItems,
  calculateClientFinancials,
  calculateContractProfitability,
  calculateContractProgress,
  canCreateTeamGroup,
  computeElapsedHoursDelta,
  computeTeamWorkload,
  countUnreadMessages,
  createCoalescedRefresher,
  formatIls,
  generateStrongPortalPassword,
  getMessageReadStatus,
  isAudioFileName,
  isImageFileName,
  suggestPortalEmail,
  buildWhatsAppPortalInviteUrl,
  expenseCategoryLabel,
  filterTeamTasks,
  billingCycleLabel,
  calculateExpenseSummary,
  isSafePortalStoragePath,
  normalizeCustomPortalEmail,
  parseCustomFields,
  parseCustomRoles,
  parseMemberCustomRoleMap,
  parsePositiveMoney,
  roundMoney,
  resolveMemberRoleBadge,
  safeDateSlice,
  sanitizeHexColor,
  sanitizePortalFileName,
  validateLoginInputs,
  allocateClientPaymentsToContracts,
  calculateAgencyFinancialSummary,
  calculateMemberMonthlyPayroll,
  canTogglePortalAccount,
  generateSecureTrackingToken,
  validatePortalUploadFile,
} from './portalLogic.ts';

describe('Agency OS Web Portal Logic', () => {
  it('computes client financial totals and remaining balance accurately', () => {
    const res = calculateClientFinancials(
      [{ total_amount: 10000 }, { total_amount: 5500 }],
      [{ amount: 4000, is_confirmed: true }, { amount: 2000, is_confirmed: false }]
    );
    assert.equal(res.totalAgreed, 15500);
    assert.equal(res.totalPaid, 4000);
    assert.equal(res.remainingBalance, 11500);
  });

  it('computes contract progress from tasks or status fallback', () => {
    assert.equal(
      calculateContractProgress(2, [
        { status: 4 },
        { status: 4 },
        { status: 2 },
        { status: 1 },
      ]),
      50
    );
    assert.equal(calculateContractProgress(3, []), 100);
  });

  it('allows creating team groups strictly for admin role', () => {
    assert.equal(canCreateTeamGroup('admin'), true);
    assert.equal(canCreateTeamGroup('team_member'), false);
    assert.equal(canCreateTeamGroup('client'), false);
  });

  it('counts unread messages newer than last_read_at excluding own messages', () => {
    const count = countUnreadMessages(
      [
        { id: '1', sender_id: 'u1', created_at: '2026-11-26T02:00:00Z' },
        { id: '2', sender_id: 'u2', created_at: '2026-11-26T02:05:00Z' },
        { id: '3', sender_id: 'u2', created_at: '2026-11-26T02:10:00Z' },
      ],
      'u1',
      '2026-11-26T02:02:00Z'
    );
    assert.equal(count, 2);
  });

  it('generates strong alphanumeric portal password without weak defaults', () => {
    const pwd = generateStrongPortalPassword(12);
    assert.equal(pwd.length, 12);
    assert.notEqual(pwd, '123456');
  });

  it('suggests valid portal email format and builds clean WhatsApp invite link', () => {
    const suggested = suggestPortalEmail('Khaled Ali', 'client');
    assert.match(suggested, /^[a-z0-9._-]+@client\.agencyos\.local$/);

    const wa = buildWhatsAppPortalInviteUrl(
      '0599123456',
      'https://portal.agency.com',
      suggested,
      'Abc#9922'
    );
    assert.ok(wa.startsWith('https://api.whatsapp.com/send?phone=970599123456&text='));
    assert.ok(formatIls(4500).includes('4,500'));
  });

  it('summarizes company expenses, advances, and normalized monthly subscriptions', () => {
    assert.equal(expenseCategoryLabel(1), 'مستحقات وسلف الفريق');
    assert.equal(billingCycleLabel(2), 'سنوي');

    const summary = calculateExpenseSummary(
      [
        { category: 1, amount: 1200 },
        { category: 3, amount: 800 },
      ],
      [
        { cost: 100, cycle: 1, is_active: true },
        { cost: 1200, cycle: 2, is_active: true },
        { cost: 999, cycle: 1, is_active: false },
      ]
    );

    assert.equal(summary.totalExpenses, 2000);
    assert.equal(summary.totalAdvances, 1200);
    assert.equal(summary.monthlySubscriptions, 200);
  });

  it('validates positive monetary amounts and rejects unsafe portal storage paths', () => {
    assert.equal(parsePositiveMoney('450.5'), 450.5);
    assert.equal(parsePositiveMoney('0'), null);
    assert.equal(parsePositiveMoney('-20'), null);
    assert.equal(parsePositiveMoney('abc'), null);

    const validChatPath = 'chat/550e8400-e29b-41d4-a716-446655440000/1700000_doc.pdf';
    assert.equal(isSafePortalStoragePath(validChatPath, 'chat'), true);
    assert.equal(isSafePortalStoragePath('chat/../admin/secret.txt', 'chat'), false);
    assert.equal(isSafePortalStoragePath('https://evil.com/payload.exe', 'chat'), false);
    assert.equal(isSafePortalStoragePath('deliverables/550e8400-e29b-41d4-a716-446655440000/file.zip', 'deliverables'), true);
  });

  it('normalizes arbitrary invented emails for admin, client, and team roles cleanly', () => {
    assert.equal(normalizeCustomPortalEmail('  Zaid.Boss@Agency.COM ', 'admin'), 'zaid.boss@agency.com');
    assert.equal(normalizeCustomPortalEmail('zaid.boss', 'admin'), 'zaid.boss@admin.agencyos.local');
    assert.equal(normalizeCustomPortalEmail('ahmad@vip', 'client'), 'ahmad@vip.local');
    assert.equal(normalizeCustomPortalEmail('dev@team.agencyos.local', 'team_member'), 'dev@team.agencyos.local');
    assert.equal(normalizeCustomPortalEmail('   ', 'client'), '');
  });

  it('builds client and team directory items with linked portal status and detects images cleanly', () => {
    const clientsDir = buildClientDirectoryItems(
      [{ id: 'c1', full_name: 'خالد', company_name: 'الأفق', phone: '0599000111', email: 'k@x.com' }],
      [{ id: 'ctr1', client_id: 'c1', total_amount: 10000 }],
      [{ client_id: 'c1', amount: 3500, is_confirmed: true }],
      [{ id: 'u1', email: 'khaled@vivid.local', role: 'client', linked_entity_id: 'c1', is_active: true }]
    );
    assert.equal(clientsDir.length, 1);
    assert.equal(clientsDir[0].totalDeals, 10000);
    assert.equal(clientsDir[0].remainingBalance, 6500);
    assert.equal(clientsDir[0].portalAccount?.email, 'khaled@vivid.local');

    const teamDir = buildTeamDirectoryItems(
      [{ id: 'm1', full_name: 'زيد', role_type: 2, monthly_rate_or_salary: 7500, is_active: true }],
      [{ assigned_to_user_id: 'm1', status: 2 }, { assigned_to_user_id: 'm1', status: 4 }],
      [{ id: 'u2', email: 'zaid@team.vivid', role: 'team_member', linked_entity_id: 'm1', is_active: true }]
    );
    assert.equal(teamDir.length, 1);
    assert.equal(teamDir[0].openTasksCount, 1);
    assert.equal(teamDir[0].completedTasksCount, 1);
    assert.equal(teamDir[0].portalAccount?.email, 'zaid@team.vivid');

    assert.equal(validateLoginInputs('', '123456') !== null, true);
    assert.equal(validateLoginInputs('zaid@vivid.com', '123456'), null);
    assert.equal(isImageFileName('photo_01.WEBP'), true);
    assert.equal(isImageFileName('contract.pdf'), false);
    assert.ok(buildWhatsAppPortalInviteUrl('0599123456', 'https://x.com', 'a@b.c', '123').includes('Vivid%20Pulse'));
  });

  it('coalesces burst realtime triggers into single refresh call cleanly', async () => {
    let calls = 0;
    const refresher = createCoalescedRefresher(async () => {
      calls += 1;
      await new Promise((r) => setTimeout(r, 15));
    }, 30);

    for (let i = 0; i < 8; i++) {
      refresher.trigger();
    }
    await new Promise((r) => setTimeout(r, 85));
    assert.equal(calls, 1);

    refresher.dispose();
  });

  it('computes contract profitability, team workload, timer delta, read receipts, audio detection, and safe monthly report HTML', () => {
    const prof = calculateContractProfitability(10000, [
      { actual_hours_spent: 20, hourly_rate: 50 },
      { actual_hours_spent: 10, hourly_rate: 100 },
    ]);
    assert.equal(prof.laborCost, 2000);
    assert.equal(prof.netProfit, 8000);
    assert.equal(prof.marginPct, 80);

    const workload = computeTeamWorkload(
      [{ id: 'm1', full_name: 'زيد' }],
      [
        { assigned_to_user_id: 'm1', status: 2, estimated_hours: 6 },
        { assigned_to_user_id: 'm1', status: 4, estimated_hours: 12 },
      ]
    );
    assert.equal(workload[0].openTasks, 1);
    assert.equal(workload[0].estimatedHours, 6);

    const delta = computeElapsedHoursDelta('2026-11-26T10:00:00Z', '2026-11-26T11:30:00Z');
    assert.equal(delta, 1.5);
    assert.equal(isAudioFileName('voice_170000.webm'), true);
    assert.equal(isAudioFileName('photo.png'), false);

    assert.equal(
      getMessageReadStatus('2026-11-26T10:00:00Z', 'u1', [
        { user_id: 'u1', last_read_at: '2026-11-26T09:00:00Z' },
        { user_id: 'u2', last_read_at: '2026-11-26T10:05:00Z' },
      ]),
      'شوهد'
    );

    const reportHtml = buildPrintableMonthlyReportHtml({
      clientName: 'خالد <script>alert(1)</script>',
      monthLabel: 'نوفمبر 2026',
      totalDeals: 10000,
      totalPaid: 4000,
      remainingBalance: 6000,
      tasks: [{ title: 'تصميم', statusLabel: 'مكتملة', progress_percentage: 100 }],
      payments: [{ payment_date: '2026-11-20', amount: 4000, methodLabel: 'تحويل بنكي' }],
    });
    assert.equal(reportHtml.includes('<script>alert(1)</script>'), false);
    assert.equal(reportHtml.includes('Vivid Pulse'), true);
    assert.equal(reportHtml.includes('نوفمبر 2026'), true);
  });

  it('uses https://vivid-pulsee.netlify.app in portal metadata and keeps all action buttons visibly styled without hover', () => {
    const portalRoot = path.resolve(import.meta.dirname, '..', '..');
    const html = fs.readFileSync(path.join(portalRoot, 'index.html'), 'utf-8');
    assert.equal(html.includes('https://vivid-pulsee.netlify.app/'), true);
    assert.equal(html.includes('https://vivid-pulsee.netlify.app/brand/og-preview.png'), true);
    assert.equal(html.includes('vivid-pulse.netlify.app'), false);

    const css = fs.readFileSync(path.join(portalRoot, 'src', 'index.css'), 'utf-8');
    assert.equal(css.includes('color-scheme: light;'), true);
    assert.match(css, /\.btn-primary\s*\{[^}]*opacity:\s*1;/s);
    assert.match(css, /\.btn-secondary:hover\s*\{/s);
    assert.match(css, /\.btn-success:hover\s*\{/s);
    assert.match(css, /\.btn-danger:hover\s*\{/s);
  });

  it('excludes cancelled contracts, reconciles general payments FIFO, isolates client credits, and computes current-month payroll accurately', () => {
    const clientFin = calculateClientFinancials(
      [
        { total_amount: 10000, status: 2 },
        { total_amount: 9000, status: 4 }, // cancelled must be ignored
      ],
      [{ amount: 10000, is_confirmed: true }]
    );
    assert.equal(clientFin.totalAgreed, 10000);
    assert.equal(clientFin.remainingBalance, 0);

    const alloc = allocateClientPaymentsToContracts(
      [
        { id: 'k1', client_id: 'c1', total_amount: 6000, status: 2, start_date: '2026-10-01' },
        { id: 'k2', client_id: 'c1', total_amount: 4000, status: 2, start_date: '2026-11-01' },
        { id: 'k3', client_id: 'c1', total_amount: 5000, status: 4, start_date: '2026-11-05' },
      ],
      [
        { client_id: 'c1', contract_id: null, amount: 8500, is_confirmed: true },
        { client_id: 'c2', contract_id: 'k1', amount: 1000, is_confirmed: true }, // cross-client must NEVER credit c1's contract
      ]
    );
    assert.equal(alloc.get('k1')?.effectivePaid, 6000);
    assert.equal(alloc.get('k1')?.remainingBalance, 0);
    assert.equal(alloc.get('k2')?.effectivePaid, 2500);
    assert.equal(alloc.get('k2')?.remainingBalance, 1500);
    assert.equal(alloc.get('k3')?.remainingBalance, 0);

    const agency = calculateAgencyFinancialSummary(
      [
        { id: 'c_credit' },
        { id: 'c_debtor' },
      ],
      [
        { id: 'ctr_d', client_id: 'c_debtor', total_amount: 10000, status: 2 },
        { id: 'ctr_x', client_id: 'c_debtor', total_amount: 5000, status: 4 },
      ],
      [
        { client_id: 'c_credit', contract_id: null, amount: 5000, is_confirmed: true },
        { client_id: 'c_debtor', contract_id: 'ctr_d', amount: 4000, is_confirmed: true },
      ]
    );
    assert.equal(agency.totalAgreed, 10000);
    assert.equal(agency.totalPaid, 9000);
    assert.equal(agency.totalOutstandingDebt, 6000);
    assert.equal(agency.totalAdvanceCredit, 5000);

    const payroll = calculateMemberMonthlyPayroll(
      7000,
      [
        { category: 1, amount: 1200, expense_date: '2026-11-10T10:00:00Z' },
        { category: 1, amount: 3000, expense_date: '2026-10-10T10:00:00Z' }, // prior month ignored
        { category: 3, amount: 900, expense_date: '2026-11-12T10:00:00Z' },  // equipment purchase ignored
      ],
      2026,
      11
    );
    assert.equal(payroll.monthAdvances, 1200);
    assert.equal(payroll.netRemaining, 5800);
  });

  it('safely formats nullable dates, strips path traversal in uploaded file names, and guards portal resilience', () => {
    assert.equal(safeDateSlice(null), '—');
    assert.equal(safeDateSlice(undefined), '—');
    assert.equal(safeDateSlice('2026-11-29T10:20:00Z'), '2026-11-29');

    const safeName = sanitizePortalFileName('../../evil..file (v1).png');
    assert.equal(safeName.includes('..'), false);
    assert.equal(isSafePortalStoragePath(`chat/11111111-1111-4111-8111-111111111111/${safeName}`), true);

    const portalSrcRoot = path.resolve(import.meta.dirname, '..');
    const mainTsx = fs.readFileSync(path.join(portalSrcRoot, 'main.tsx'), 'utf-8');
    assert.equal(mainTsx.includes('ErrorBoundary'), true);
  });

  it('prevents disabling own account or the last active admin account while allowing valid toggles', () => {
    const soleAdmin = { id: 'adm-1', role: 'admin', is_active: true };
    const secondAdmin = { id: 'adm-2', role: 'admin', is_active: true };
    const member = { id: 'usr-1', role: 'team_member', is_active: true };
    const inactiveMember = { id: 'usr-2', role: 'team_member', is_active: false };

    // Self cannot be toggled
    assert.equal(canTogglePortalAccount(soleAdmin, 'adm-1', [soleAdmin, member]), false);
    // Sole active admin cannot be disabled even if callerId differs or is unavailable
    assert.equal(canTogglePortalAccount(soleAdmin, 'other-caller', [soleAdmin, member]), false);
    // Regular member can be deactivated
    assert.equal(canTogglePortalAccount(member, 'adm-1', [soleAdmin, member]), true);
    // Inactive member can be re-activated
    assert.equal(canTogglePortalAccount(inactiveMember, 'adm-1', [soleAdmin, inactiveMember]), true);
    // Secondary admin can be deactivated when another active admin exists
    assert.equal(canTogglePortalAccount(secondAdmin, 'adm-1', [soleAdmin, secondAdmin, member]), true);
  });

  it('blocks SVG/HTML/executable uploads, generates 128-bit tracking tokens, and excludes cancelled contracts from profitability', () => {
    // SVG must NOT be treated as a safe inline raster image (Stored XSS defense)
    assert.equal(isImageFileName('logo.svg'), false);
    assert.equal(isImageFileName('photo.png'), true);

    assert.equal(validatePortalUploadFile('payload.svg', 1024, 15 * 1024 * 1024) !== null, true);
    assert.equal(validatePortalUploadFile('page.html', 1024, 15 * 1024 * 1024) !== null, true);
    assert.equal(validatePortalUploadFile('run.exe', 1024, 15 * 1024 * 1024) !== null, true);
    assert.equal(validatePortalUploadFile('huge.pdf', 20 * 1024 * 1024, 15 * 1024 * 1024) !== null, true);
    assert.equal(validatePortalUploadFile('invoice.pdf', 500_000, 15 * 1024 * 1024), null);
    assert.equal(validatePortalUploadFile('voice_123.webm', 250_000, 15 * 1024 * 1024), null);

    // 128-bit CSPRNG tracking token
    const t1 = generateSecureTrackingToken();
    const t2 = generateSecureTrackingToken();
    assert.match(t1, /^[0-9a-f]{32}$/);
    assert.notEqual(t1, t2);

    // Cancelled contract (status 4) MUST NOT report positive profit or 100% margin
    const cancelledProf = calculateContractProfitability(
      10000,
      [{ actual_hours_spent: 5, hourly_rate: 50 }],
      4
    );
    assert.equal(cancelledProf.laborCost, 250);
    assert.equal(cancelledProf.netProfit, -250);
    assert.equal(cancelledProf.marginPct, 0);

    // Negative hourly rate must not turn labor cost negative
    const negRateProf = calculateContractProfitability(1000, [{ actual_hours_spent: 4, hourly_rate: -100 }], 2);
    assert.equal(negRateProf.laborCost, 200);
    assert.equal(negRateProf.netProfit, 800);

    // Expense summary clamps negatives and rounds cleanly
    const expSum = calculateExpenseSummary(
      [
        { category: 1, amount: 100.1 },
        { category: 1, amount: 200.2 },
        { category: 2, amount: -500 },
      ],
      [{ cost: -100, cycle: 1, is_active: true }]
    );
    assert.equal(expSum.totalExpenses, 300.3);
    assert.equal(expSum.totalAdvances, 300.3);
    assert.equal(expSum.monthlySubscriptions, 0);

    // Month-boundary timezone safety: 2026-12-01T00:30:00+02:00 is December 2026, not November!
    const decPayroll = calculateMemberMonthlyPayroll(
      5000,
      [{ category: 1, amount: 1000, expense_date: '2026-12-01T00:30:00+02:00' }],
      2026,
      12
    );
    assert.equal(decPayroll.monthAdvances, 1000);
    assert.equal(decPayroll.netRemaining, 4000);
  });

  it('enforces security headers, non-dismissible forced password change, and Edge Function SSRF/constant-time protections', () => {
    const portalRoot = path.resolve(import.meta.dirname, '..', '..');
    const repoRoot = path.resolve(portalRoot, '..');
    const netlify = fs.readFileSync(path.join(portalRoot, 'netlify.toml'), 'utf-8');
    const vercel = fs.readFileSync(path.join(portalRoot, 'vercel.json'), 'utf-8');
    const indexHtml = fs.readFileSync(path.join(portalRoot, 'index.html'), 'utf-8');
    const swJs = fs.readFileSync(path.join(portalRoot, 'public', 'sw.js'), 'utf-8');
    const appTsx = fs.readFileSync(path.join(portalRoot, 'src', 'App.tsx'), 'utf-8');
    const proxyTs = fs.readFileSync(path.join(repoRoot, 'supabase', 'functions', 'zaid-ai-proxy', 'index.ts'), 'utf-8');
    const adminFnTs = fs.readFileSync(path.join(repoRoot, 'supabase', 'functions', 'admin-manage-users', 'index.ts'), 'utf-8');

    assert.equal(netlify.includes('X-Frame-Options') && netlify.includes('Referrer-Policy'), true);
    assert.equal(vercel.includes('X-Frame-Options') && vercel.includes('Referrer-Policy'), true);
    assert.equal(indexHtml.includes('name="referrer"'), true);
    assert.equal(swJs.includes('url.search'), true);
    assert.equal(appTsx.includes('!profile?.must_change_password'), true);
    assert.equal(proxyTs.includes('replace(/^\\[|\\]$/g') && proxyTs.includes('::ffff:'), true);
    assert.equal(adminFnTs.includes('crypto.subtle.digest') && adminFnTs.includes('UUID_REGEX'), true);
  });

  it('parses synced Zaid custom roles & fields, sanitizes CSS hex colors, and renders custom positions in team directory', () => {
    assert.equal(sanitizeHexColor('#ea580c'), '#EA580C');
    assert.equal(sanitizeHexColor('red; background:url(evil)', '#2563EB'), '#2563EB');

    const exts = [
      {
        id: 'e1',
        extension_type: 'CustomRole',
        key: 'media_buyer',
        display_title: 'مدير إعلانات',
        payload_json: JSON.stringify({
          key: 'media_buyer',
          titleAr: 'مدير إعلانات (Media Buyer)',
          titleEn: 'Media Buyer',
          colorHex: '#EA580C',
          icon: '📣',
          defaultMonthlySalary: 4800,
        }),
        is_enabled: true,
      },
      {
        id: 'e2',
        extension_type: 'CustomField',
        key: 'client.ad_budget',
        display_title: 'ميزانية الإعلانات',
        payload_json: JSON.stringify({
          key: 'ad_budget',
          label: 'ميزانية الإعلانات الشهرية',
          entityType: 'client',
          fieldType: 'currency',
          showInCard: true,
        }),
        is_enabled: true,
      },
      {
        id: 'e3',
        extension_type: 'MemberRoleMap',
        key: 'team_member_custom_roles',
        display_title: 'خريطة',
        payload_json: JSON.stringify({
          m1: { key: 'media_buyer', title: 'مدير إعلانات (Media Buyer)' },
        }),
        is_enabled: true,
      },
    ];

    const roles = parseCustomRoles(exts);
    const fields = parseCustomFields(exts, 'client');
    const roleMap = parseMemberCustomRoleMap(exts);

    assert.equal(roles.length, 1);
    assert.equal(roles[0].colorHex, '#EA580C');
    assert.equal(fields.length, 1);
    assert.equal(fields[0].label, 'ميزانية الإعلانات الشهرية');

    const badge = resolveMemberRoleBadge({ id: 'm1', role_type: 2 }, roles, roleMap);
    assert.equal(badge.isCustom, true);
    assert.equal(badge.title, 'مدير إعلانات (Media Buyer)');
    assert.equal(badge.icon, '📣');

    const team = buildTeamDirectoryItems(
      [
        { id: 'm1', full_name: 'رامي', role_type: 2, monthly_rate_or_salary: 4800, is_active: true },
        { id: 'm2', full_name: 'سارة', role_type: 3, monthly_rate_or_salary: 6000, is_active: true },
      ],
      [],
      [],
      roles,
      roleMap
    );
    assert.equal(team[0].roleLabel, 'مدير إعلانات (Media Buyer)');
    assert.equal(team[0].isCustomRole, true);
    assert.equal(team[1].roleLabel, 'مصمم');
    assert.equal(team[1].isCustomRole, false);
  });

  it('filters team tasks across all/open/pending/in_progress/under_review/blocked/overdue/completed modes and search query', () => {
    const sample = [
      { id: 't1', title: 'تصميم شعار', description: 'هوية كاملة', status: 1, deadline: '2026-12-10' },
      { id: 't2', title: 'برمجة واجهة', description: 'React UI', status: 2, deadline: '2026-11-28' },
      { id: 't3', title: 'مراجعة نهائية', description: 'عميل بانتظار الاعتماد', status: 3, deadline: '2026-12-05' },
      { id: 't4', title: 'مهمة معلقة', description: 'نقص بيانات', status: 5, deadline: '2026-11-25' },
      { id: 't5', title: 'تسليم قديم', description: 'أرشيف', status: 4, deadline: '2026-11-20' },
    ];
    const now = new Date('2026-12-01T12:00:00Z');

    assert.equal(filterTeamTasks(sample, 'all', '', now).length, 5);
    assert.deepEqual(filterTeamTasks(sample, 'open', '', now).map((t) => t.id), ['t1', 't2', 't3']);
    assert.deepEqual(filterTeamTasks(sample, 'pending', '', now).map((t) => t.id), ['t1']);
    assert.deepEqual(filterTeamTasks(sample, 'in_progress', '', now).map((t) => t.id), ['t2']);
    assert.deepEqual(filterTeamTasks(sample, 'under_review', '', now).map((t) => t.id), ['t3']);
    assert.deepEqual(filterTeamTasks(sample, 'blocked', '', now).map((t) => t.id), ['t4']);
    assert.deepEqual(filterTeamTasks(sample, 'completed', '', now).map((t) => t.id), ['t5']);
    assert.deepEqual(filterTeamTasks(sample, 'overdue', '', now).map((t) => t.id), ['t2', 't4']);
    assert.deepEqual(filterTeamTasks(sample, 'all', 'react', now).map((t) => t.id), ['t2']);
    assert.deepEqual(filterTeamTasks(sample, 'overdue', 'معلقة', now).map((t) => t.id), ['t4']);
  });

  it('fixes IEEE-754 money rounding, strips passwords from WhatsApp URLs, and enforces iPhone 14+ Dynamic Island PWA & CSP', () => {
    // IEEE-754 AwayFromZero rounding consistency with C#
    assert.equal(roundMoney(1.005), 1.01);
    assert.equal(roundMoney(35.855), 35.86);
    assert.equal(parsePositiveMoney('1.005'), 1.01);

    // WhatsApp invite URL must NEVER expose plaintext password in query parameters
    const waUrl = buildWhatsAppPortalInviteUrl('0599123456', 'https://vivid-pulsee.netlify.app', 'client@vivid.com', 'SuperSecret#99');
    assert.equal(waUrl.includes('SuperSecret'), false);
    assert.equal(decodeURIComponent(waUrl).includes('https://vivid-pulsee.netlify.app'), true);

    const portalRoot = path.resolve(import.meta.dirname, '..', '..');
    const repoRoot = path.resolve(portalRoot, '..');
    const css = fs.readFileSync(path.join(portalRoot, 'src', 'index.css'), 'utf-8');
    const html = fs.readFileSync(path.join(portalRoot, 'index.html'), 'utf-8');
    const manifest = fs.readFileSync(path.join(portalRoot, 'public', 'manifest.webmanifest'), 'utf-8');
    const netlify = fs.readFileSync(path.join(portalRoot, 'netlify.toml'), 'utf-8');
    const vercel = fs.readFileSync(path.join(portalRoot, 'vercel.json'), 'utf-8');
    const migrationSql = fs.readFileSync(
      path.join(repoRoot, 'supabase', 'migrations', '20261202_security_rls_and_atomic_rpcs.sql'),
      'utf-8'
    );

    assert.equal(html.includes('viewport-fit=cover') && html.includes('black-translucent'), true);
    assert.equal(css.includes('.ios-status-shield') && css.includes('env(safe-area-inset-top') && css.includes('.mobile-bottom-dock'), true);
    assert.equal(manifest.includes('"standalone"') && manifest.includes('"shortcuts"'), true);
    assert.equal(netlify.includes('Content-Security-Policy') && vercel.includes('Content-Security-Policy'), true);
    assert.equal(
      migrationSql.includes('settle_bank_check_atomic') &&
      migrationSql.includes('toggle_task_stopwatch_atomic') &&
      migrationSql.includes('enforce_chat_message_integrity'),
      true
    );
  });

  it('generates branded zero-clipping A4 print reports and wires atomic e-sign and deliverable approval RPCs', () => {
    const html = buildPrintableMonthlyReportHtml({
      clientName: 'عميل اختبار',
      monthLabel: 'ديسمبر 2026',
      totalDeals: 5000,
      totalPaid: 2500,
      remainingBalance: 2500,
      tasks: [{ title: 'تصميم شعار', statusLabel: 'مكتملة', progress_percentage: 100 }],
      payments: [{ payment_date: '2026-12-01', amount: 2500, methodLabel: 'تحويل بنكي' }],
      logoUrl: 'https://vivid-pulsee.netlify.app/brand/vivid-pulse-full.png',
    });

    assert.equal(html.includes('https://vivid-pulsee.netlify.app/brand/vivid-pulse-full.png'), true);
    assert.equal(html.includes('@page { size: A4; margin: 12mm; }'), true);
    assert.equal(html.includes('break-inside: avoid'), true);
    assert.equal(html.includes('display: table-header-group'), true);

    // Unsafe logoUrl falls back to local /brand/vivid-pulse-full.png
    const fallbackHtml = buildPrintableMonthlyReportHtml({
      clientName: 'عميل',
      monthLabel: 'ديسمبر 2026',
      totalDeals: 1000,
      totalPaid: 0,
      remainingBalance: 1000,
      tasks: [],
      payments: [],
      logoUrl: 'javascript:alert(1)',
    });
    assert.equal(fallbackHtml.includes('javascript:'), false);
    assert.equal(fallbackHtml.includes('/brand/vivid-pulse-full.png'), true);

    const portalRoot = path.resolve(import.meta.dirname, '..', '..');
    const css = fs.readFileSync(path.join(portalRoot, 'src', 'index.css'), 'utf-8');
    const clientWs = fs.readFileSync(path.join(portalRoot, 'src', 'components', 'ClientWorkspace.tsx'), 'utf-8');
    const publicTrack = fs.readFileSync(path.join(portalRoot, 'src', 'components', 'PublicTrackView.tsx'), 'utf-8');

    assert.equal(css.includes('@media print') && css.includes('break-inside: avoid'), true);
    assert.equal(clientWs.includes('sign_client_contract_atomic') && clientWs.includes('review_client_deliverable_atomic'), true);
    assert.equal(publicTrack.includes('/brand/vivid-pulse-full.png') && publicTrack.includes('no-print'), true);
  });

  it('aligns contract profitability with desktop live running timers & zero-revenue -100% margin, and keeps PWA sw.js & App.tsx synced with package.json', () => {
    // [LOG-03] Active running stopwatch hours included identically to Desktop AgencyOperationsHelper
    const profLive = calculateContractProfitability(
      5000,
      [
        { actual_hours_spent: 10, hourly_rate: 50, is_timer_running: false },
        {
          actual_hours_spent: 2,
          hourly_rate: 50,
          is_timer_running: true,
          timer_started_at: '2026-12-11T10:00:00Z',
        },
      ],
      2,
      '2026-12-11T12:00:00Z'
    );
    assert.equal(profLive.loggedHours, 14);
    assert.equal(profLive.laborCost, 700);
    assert.equal(profLive.netProfit, 4300);
    assert.equal(profLive.marginPct, 86);

    // Zero agreed amount with positive labor cost => -100% margin (matches Desktop)
    const zeroRevLoss = calculateContractProfitability(
      0,
      [{ actual_hours_spent: 3, hourly_rate: 50 }],
      2,
      '2026-12-11T12:00:00Z'
    );
    assert.equal(zeroRevLoss.laborCost, 150);
    assert.equal(zeroRevLoss.netProfit, -150);
    assert.equal(zeroRevLoss.marginPct, -100);

    // [LOG-04] PWA service worker cache name must match package.json version & App.tsx must use dynamic __APP_VERSION__
    const portalRoot = path.resolve(import.meta.dirname, '..', '..');
    const pkg = JSON.parse(fs.readFileSync(path.join(portalRoot, 'package.json'), 'utf-8')) as { version: string };
    const swSrc = fs.readFileSync(path.join(portalRoot, 'public', 'sw.js'), 'utf-8');
    const appSrc = fs.readFileSync(path.join(portalRoot, 'src', 'App.tsx'), 'utf-8');
    assert.equal(swSrc.includes(`vivid-pulse-pwa-v${pkg.version}`), true);
    assert.equal(appSrc.includes('__APP_VERSION__'), true);
    assert.equal(appSrc.includes('v3.4.2'), false);
  });
});
