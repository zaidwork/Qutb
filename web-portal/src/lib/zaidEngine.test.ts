import { describe, it } from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import {
  buildStoredImagePreviewsJson,
  buildThreadSummaries,
  buildZaidLiveSnapshot,
  buildZaidSystemPrompt,
  extractLearnableFacts,
  fuzzyFindBestMatch,
  isSafeZaidRasterDataUrl,
  isSensitiveZaidToolInvocation,
  isUntrustedSourceZaidWriteInvocation,
  nextZaidAckPhrase,
  normalizeArabic,
  parseStoredImagePreviews,
  rankRelevantMemories,
  stripReasoningTags,
  stripToolMarkupForDisplay,
  tryExtractInlineToolCalls,
  validateZaidImageAttachment,
  ZAID_MOBILE_TOOL_DEFINITIONS,
} from './zaidEngine.ts';
import { parsePositiveMoney } from './portalLogic.ts';
import type { ZaidChatMessageRow, ZaidMemoryRow } from '../types/portal.ts';

describe('Zaid Mobile AI Engine (Desktop Parity & Security)', () => {
  it('enforces strict sensitivity gates for deletes, checks, contracts, portal mutations, and evolutions', () => {
    assert.equal(isSensitiveZaidToolInvocation('delete_record', { entity_type: 'client' }), true);
    assert.equal(isSensitiveZaidToolInvocation('delete_client', {}), true);
    assert.equal(isSensitiveZaidToolInvocation('manage_check', { action: 'clear' }), true);
    assert.equal(isSensitiveZaidToolInvocation('manage_check', { action: 'bounce' }), true);
    assert.equal(isSensitiveZaidToolInvocation('manage_check', { action: 'in_vault' }), true);
    assert.equal(isSensitiveZaidToolInvocation('manage_check', { action: 'add' }), false);
    assert.equal(isSensitiveZaidToolInvocation('manage_contract', { action: 'update_status', status: 'cancelled' }), true);
    assert.equal(isSensitiveZaidToolInvocation('manage_contract', { action: 'add' }), false);
    assert.equal(isSensitiveZaidToolInvocation('manage_cloud_portal', { action: 'provision_account' }), true);
    assert.equal(isSensitiveZaidToolInvocation('manage_cloud_portal', { action: 'review_advance' }), true);
    assert.equal(isSensitiveZaidToolInvocation('manage_cloud_portal', { action: 'list_profiles' }), false);
    assert.equal(isSensitiveZaidToolInvocation('manage_team_member', { action: 'add', full_permissions: true }), true);
    assert.equal(isSensitiveZaidToolInvocation('evolve_system', { action: 'delete_extension' }), true);
    assert.equal(isSensitiveZaidToolInvocation('evolve_system', { action: 'upsert_role' }), false);
  });

  it('auto-learns workflow/pricing/correction facts while filtering out passwords, PINs, and secrets', () => {
    const valid = extractLearnableFacts('من اليوم وطالع: الحد الأدنى لأي عقد موشن هو 3500 شيكل');
    assert.equal(valid.length, 1);
    assert.equal(valid[0].category, 'workflow');
    assert.ok(valid[0].content.includes('3500'));

    const secretRejected = extractLearnableFacts(
      'احفظ انه: password تبع الأدمن هو MySecret123!\nقاعدة شغل: api_key هو sbp_1234567890'
    );
    assert.equal(secretRejected.length, 0);

    const questionIgnored = extractLearnableFacts('هل يوجد عملاء متأخرين اليوم؟');
    assert.equal(questionIgnored.length, 0);
  });

  it('normalizes Arabic text, performs fuzzy matching, and ranks relevant memories', () => {
    assert.equal(normalizeArabic('أَحمَد عَبدُ اللهِ'), 'احمد عبد الله');
    const clients = [
      { id: '1', name: 'شركة النخبة للتسويق' },
      { id: '2', name: 'متجر الأفق الحديث' },
    ];
    const hit = fuzzyFindBestMatch('النخبه تسويق', clients, (c) => c.name);
    assert.equal(hit?.id, '1');

    const memories: ZaidMemoryRow[] = [
      {
        id: 'm1',
        category: 'preference',
        key: 'general',
        content: 'رد باختصار',
        importance: 3,
        usage_count: 1,
        created_at: '2026-12-01T00:00:00Z',
        last_used_at: '2026-12-01T00:00:00Z',
      },
      {
        id: 'm2',
        category: 'client_note',
        key: 'نخبة',
        content: 'شركة النخبة تفضل التواصل صباحاً عبر واتساب',
        importance: 4,
        usage_count: 3,
        created_at: '2026-12-01T00:00:00Z',
        last_used_at: '2026-12-02T00:00:00Z',
      },
    ];
    const ranked = rankRelevantMemories(memories, 'ابعت رسالة لعميل النخبة');
    assert.equal(ranked[0].id, 'm2');
  });

  it('extracts inline XML/JSON tool calls and strips reasoning tags safely', () => {
    const raw = `<think>hidden thought</think>سأفحص الآن <tool_call><function=get_agency_overview></function></tool_call>`;
    assert.equal(stripReasoningTags(raw).includes('hidden thought'), false);
    const { calls, cleanedContent } = tryExtractInlineToolCalls(raw);
    assert.equal(calls.length, 1);
    assert.equal(calls[0].name, 'get_agency_overview');
    assert.equal(cleanedContent, 'سأفحص الآن');
    assert.equal(stripToolMarkupForDisplay('مرحبا <function=test></function>'), 'مرحبا');
  });

  it('groups threads with pinned priority, builds system prompt, and avoids duplicate consecutive acks', () => {
    const a1 = nextZaidAckPhrase(null);
    const a2 = nextZaidAckPhrase(a1);
    assert.notEqual(a1, a2);

    const msgs: ZaidChatMessageRow[] = [
      {
        id: '1',
        thread_id: 't1',
        thread_title: 'مراجعة الشيكات',
        is_pinned: false,
        role: 'user',
        ack_phrase: '',
        content: 'فحص شيكات الشهر',
        provider_used: '',
        model_used: '',
        image_previews_json: '[]',
        action_logs_json: '[]',
        pending_confirmations_json: '[]',
        created_at: '2026-12-02T10:00:00Z',
      },
      {
        id: '2',
        thread_id: 't2',
        thread_title: 'خطة الربع الأول',
        is_pinned: true,
        role: 'user',
        ack_phrase: '',
        content: 'تخطيط',
        provider_used: '',
        model_used: '',
        image_previews_json: '[]',
        action_logs_json: '[]',
        pending_confirmations_json: '[]',
        created_at: '2026-12-01T10:00:00Z',
      },
    ];
    const threads = buildThreadSummaries(msgs);
    assert.equal(threads[0].threadId, 't2');
    assert.equal(threads[0].isPinned, true);

    const snap = buildZaidLiveSnapshot({
      clients: [],
      members: [],
      contracts: [],
      tasks: [],
      payments: [],
      checks: [],
      expenses: [],
      subscriptions: [],
      advances: [],
      leads: [],
      extensions: [],
    });
    const prompt = buildZaidSystemPrompt({
      adminName: 'زيد',
      memories: [],
      liveSnapshot: snap,
      verbosity: 'balanced',
    });
    assert.ok(prompt.includes('https://vivid-pulsee.netlify.app/'));
    assert.ok(prompt.includes('منع قاطع للهجة الخليجية'));
    assert.ok(prompt.includes('Expert Vision OCR'));
    assert.ok(prompt.includes('التفقيط بالكلمات'));
    assert.ok(prompt.includes('غير واضح بالصورة'));
  });

  it('validates image attachments and enforces admin-only guards in zaidTools & ZaidAiWorkspace', () => {
    assert.equal(validateZaidImageAttachment('check.png', 'image/png', 1024), null);
    assert.ok(validateZaidImageAttachment('evil.svg', 'image/svg+xml', 512));
    assert.ok(validateZaidImageAttachment('huge.jpg', 'image/jpeg', 6 * 1024 * 1024));

    const libDir = path.dirname(new URL(import.meta.url).pathname).replace(/^\/([A-Za-z]:)/, '$1');
    const toolsSrc = fs.readFileSync(path.join(libDir, 'zaidTools.ts'), 'utf8');
    const uiSrc = fs.readFileSync(path.resolve(libDir, '..', 'components', 'ZaidAiWorkspace.tsx'), 'utf8');
    const clientWsSrc = fs.readFileSync(path.resolve(libDir, '..', 'components', 'ClientWorkspace.tsx'), 'utf8');
    const teamWsSrc = fs.readFileSync(path.resolve(libDir, '..', 'components', 'TeamWorkspace.tsx'), 'utf8');

    assert.ok(toolsSrc.includes("ctx.profile.role !== 'admin' || !ctx.profile.is_active"));
    assert.ok(uiSrc.includes("props.profile.role !== 'admin' || !props.profile.is_active"));
    assert.equal(clientWsSrc.includes('ZaidAiWorkspace') || clientWsSrc.includes('zaidTools'), false);
    assert.equal(teamWsSrc.includes('ZaidAiWorkspace') || teamWsSrc.includes('zaidTools'), false);
  });

  it('prefers exact match over partial substring match and parses Arabic-Indic money digits (v3.2.2 regression)', () => {
    const members = [
      { id: 'ahmed-id', full_name: 'أحمد مصطفى', username: 'ahmed' },
      { id: 'mustafa-id', full_name: 'مصطفى', username: 'mustafa' },
    ];
    const matched = fuzzyFindBestMatch('مصطفى', members, (m) => m.full_name, (m) => m.username);
    assert.equal(matched?.id, 'mustafa-id');

    const tighter = fuzzyFindBestMatch(
      'مصطفى',
      [
        { id: 'long', full_name: 'أحمد محمد مصطفى السالم' },
        { id: 'short', full_name: 'مصطفى علي' },
      ],
      (m) => m.full_name
    );
    assert.equal(tighter?.id, 'short');

    assert.equal(parsePositiveMoney('٢٠٠٠'), 2000);
    assert.equal(parsePositiveMoney('٣٬٥٠٠٫٥'), 3500.5);
    assert.equal(parsePositiveMoney('٢٠٠٠ شيكل'), 2000);
    assert.equal(parsePositiveMoney('2,500 ₪'), 2500);
    assert.equal(parsePositiveMoney('abc'), null);
    assert.equal(parsePositiveMoney('-500'), null);

    const libDir = path.dirname(new URL(import.meta.url).pathname).replace(/^\/([A-Za-z]:)/, '$1');
    const toolsSrc = fs.readFileSync(path.join(libDir, 'zaidTools.ts'), 'utf8');
    assert.ok(toolsSrc.includes('export async function refreshToolContextFromSupabase'));
    assert.ok(toolsSrc.includes('await refreshToolContextFromSupabase(liveCtx)'));
    assert.ok(toolsSrc.includes('executeZaidToolCall(inv.name, parsedArgs, liveCtx, false, attachments.length > 0)'));
    assert.equal(toolsSrc.includes('executeZaidToolCall(inv.name, parsedArgs, { ...ctx, memories:'), false);
    assert.ok(toolsSrc.includes('assigned_to_user_id: nextAssigneeId'));
    assert.ok(toolsSrc.includes("eq('assigned_to_user_id', m.id)"));
    assert.ok(toolsSrc.includes('Client has financial history'));
  });

  it('stores/parses safe raster image previews, blocks SVG/XSS, preserves legacy filenames, and uses optimistic UI (v3.5.0)', () => {
    const tinyPng = 'data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=';
    assert.equal(isSafeZaidRasterDataUrl(tinyPng), true);
    assert.equal(isSafeZaidRasterDataUrl('data:image/svg+xml;base64,PHN2Zz4='), false);
    assert.equal(isSafeZaidRasterDataUrl('javascript:alert(1)'), false);

    const json = buildStoredImagePreviewsJson([{ fileName: 'receipt.png', dataUrl: tinyPng }]);
    const parsed = parseStoredImagePreviews(json);
    assert.equal(parsed.length, 1);
    assert.equal(parsed[0].name, 'receipt.png');
    assert.equal(parsed[0].dataUrl, tinyPng);

    const legacy = parseStoredImagePreviews('["legacy_check.jpg"]');
    assert.equal(legacy.length, 1);
    assert.equal(legacy[0].name, 'legacy_check.jpg');
    assert.equal(legacy[0].dataUrl, null);

    const hostile = parseStoredImagePreviews(JSON.stringify([{ name: 'x.svg', dataUrl: 'data:image/svg+xml;base64,PHN2Zz4=' }]));
    assert.equal(hostile.length, 1);
    assert.equal(hostile[0].dataUrl, null);

    const libDir = path.dirname(new URL(import.meta.url).pathname).replace(/^\/([A-Za-z]:)/, '$1');
    const uiSrc = fs.readFileSync(path.resolve(libDir, '..', 'components', 'ZaidAiWorkspace.tsx'), 'utf8');
    const toolsSrc = fs.readFileSync(path.join(libDir, 'zaidTools.ts'), 'utf8');
    assert.ok(uiSrc.includes('optimisticRow'));
    assert.ok(uiSrc.includes('parseStoredImagePreviews'));
    assert.ok(uiSrc.includes('zaid-web-lightbox-overlay'));
    assert.ok(toolsSrc.includes('buildStoredImagePreviewsJson(attachments)'));
    assert.ok(toolsSrc.includes('history.slice(-20)'));
    assert.ok(toolsSrc.includes('rankRelevantMemories(liveCtx.memories, cleanPrompt, 40)'));
  });

  it('achieves Desktop v3.5+ tool parity and enforces Prompt Injection Shield on untrusted image writes', () => {
    const toolNames = ZAID_MOBILE_TOOL_DEFINITIONS.map((t) => t.function.name);
    assert.ok(toolNames.includes('manage_memory'));
    assert.ok(toolNames.includes('manage_contract_templates'));
    assert.ok(toolNames.includes('get_project_profitability'));
    assert.ok(toolNames.includes('prepare_whatsapp_message'));

    // [SEC-07] Financial & memory writes from untrusted images require confirmation; read-only calls pass
    assert.equal(isUntrustedSourceZaidWriteInvocation('manage_payment', { action: 'add', amount: 500 }), true);
    assert.equal(isUntrustedSourceZaidWriteInvocation('manage_expense', { action: 'add', amount: 300 }), true);
    assert.equal(isUntrustedSourceZaidWriteInvocation('manage_memory', { action: 'save', key: 'k', content: 'v' }), true);
    assert.equal(isUntrustedSourceZaidWriteInvocation('manage_memory', { action: 'list' }), false);
    assert.equal(isUntrustedSourceZaidWriteInvocation('get_project_profitability', {}), false);

    const prompt = buildZaidSystemPrompt({
      adminName: 'كمال',
      memories: [],
      liveSnapshot: '',
      verbosity: 'balanced',
    });
    assert.ok(prompt.includes('Prompt Injection Shield'));
    assert.ok(prompt.includes('بيانات غير موثوقة'));
  });
});
