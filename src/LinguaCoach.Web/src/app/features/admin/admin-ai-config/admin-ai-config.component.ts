import { Component, OnInit, signal, computed } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute } from '@angular/router';
import { forkJoin } from 'rxjs';
import { AdminApiService } from '../../../core/services/admin.api.service';
import {
  AiConfigCategoryItem, AiModelPricingItem, AiModelPricingOverrideItem,
  AiProviderCatalogItem, ModelTestStatus,
  CreatePricingOverrideRequest, UpdatePricingOverrideRequest,
} from '../../../core/models/admin.models';
import {
  SpAdminAlertComponent,
  SpAdminBadgeComponent,
  SpAdminButtonComponent,
  SpAdminButtonGroupComponent,
  SpAdminCardComponent,
  SpAdminConfigCategoryCardComponent,
  SpAdminEmptyStateComponent,
  SpAdminNotImplementedStateComponent,
  SpAdminIconComponent,
  SpAdminProviderAvatarComponent,
  SpAdminErrorStateComponent,
  SpAdminFormFieldComponent,
  SpAdminInputComponent,
  SpAdminKpiCardComponent,
  SpAdminLoadingStateComponent,
  SpAdminNumberInputComponent,
  SpAdminPageBodyComponent,
  SpAdminPageHeaderComponent,
  SpAdminSectionHeaderComponent,
  SpAdminSlideOverComponent,
  SpAdminTableActionsComponent,
  SpAdminTableComponent,
  SpAdminTabItem,
  SpAdminTabsComponent,
} from '../../../design-system/admin';
import type { SpAdminTableColumn } from '../../../design-system/admin';

type AiConfigTab = 'llm' | 'tts' | 'image' | 'video' | 'credentials' | 'pricing' | 'rate-limits';

interface CategoryState {
  item: AiConfigCategoryItem;
  saving: boolean;
  saved: boolean;
  error: string;
  editingProvider: string | null;
  editingModel: string | null;
  editingVoice: string | null;
  testBusy: boolean;
  testResult: string;
  testResultOk: boolean | null;
}

interface OverrideFormState {
  mode: 'create' | 'edit';
  id: string | null;
  providerName: string;
  modelName: string;
  inputPricePer1KTokens: number | null;
  outputPricePer1KTokens: number | null;
  /** Per-character price for non-token-billed models (TTS) — blank/null for LLM rows. */
  inputPricePer1KCharacters: number | null;
  /** Per-image price for image generation models — blank/null for LLM/TTS rows. */
  pricePerImage: number | null;
  currency: string;
  effectiveFromUtc: string;
  effectiveToUtc: string;
  notes: string;
  busy: boolean;
  error: string;
}

interface ProviderState {
  catalog: AiProviderCatalogItem;
  editingKey: boolean;
  editKeyValue: string;
  saveKeyBusy: boolean;
  saveKeyError: string;
  editingEndpoint: boolean;
  editEndpointValue: string;
  saveEndpointBusy: boolean;
  saveEndpointError: string;
  testBusy: boolean;
  newModelName: string;
  addModelBusy: boolean;
  addModelError: string;
}

const CATEGORY_DESCRIPTIONS: Record<string, string> = {
  'llm.default':    'Fallback for all LLM features without a category-specific override.',
  'llm.generation': 'Builds content: writing, listening, speaking, role-play, email reply.',
  'llm.evaluation': 'Evaluates attempts: scoring, feedback, placement assessment.',
  'llm.memory':     'Builds and updates the student learning path and memory profile.',
  'tts.listening':  'Audio for learning activities. Supports openai, gemini, qwen voices.',
  'tts.placement':  'Audio for placement assessment. Anthropic has no TTS API.',
  'tts.media-generation':   'Admin-triggered "Generate with AI" audio (e.g. in the Lesson editor). Independent of the automated listening pipeline above.',
  'tts.media-generation-prompt': 'Admin-triggered "Generate with AI" audio in Prompt mode — the prompt is a generation brief (purpose/script/delivery instructions) followed as direction, not read aloud literally. OpenAI needs gpt-4o-mini-tts (its `instructions` field); Gemini passes the brief straight to its TTS model.',
  'image.media-generation': 'Admin-triggered "Generate with AI" images (e.g. in the Lesson editor). Supports openai and gemini.',
  'video.media-generation': 'Admin-triggered "Generate with AI" videos (e.g. in the Lesson editor) and the pronunciation-sound batch pipeline. Gemini (Veo) only. Testing this category runs a real, paid generation and can take several minutes.',
};

@Component({
  selector: 'app-admin-ai-config',
  standalone: true,
  imports: [
    CommonModule, FormsModule,
    SpAdminAlertComponent, SpAdminBadgeComponent, SpAdminButtonComponent,
    SpAdminCardComponent, SpAdminConfigCategoryCardComponent,
    SpAdminEmptyStateComponent, SpAdminErrorStateComponent,
    SpAdminFormFieldComponent, SpAdminInputComponent,
    SpAdminKpiCardComponent, SpAdminLoadingStateComponent,
    SpAdminNumberInputComponent,
    SpAdminPageBodyComponent, SpAdminPageHeaderComponent, SpAdminSectionHeaderComponent, SpAdminSlideOverComponent,
    SpAdminTableActionsComponent, SpAdminTableComponent,
    SpAdminNotImplementedStateComponent, SpAdminButtonGroupComponent, SpAdminIconComponent, SpAdminProviderAvatarComponent,
    SpAdminTabsComponent,
  ],
  templateUrl: './admin-ai-config.component.html',
  styleUrl: './admin-ai-config.component.css',
})
export class AdminAiConfigComponent implements OnInit {
  readonly pricingColumns: SpAdminTableColumn[] = [
    { key: 'modelName', label: 'Model', titleColumn: true },
    { key: 'inputPer1KTokens', label: 'Input /K' },
    { key: 'outputPer1KTokens', label: 'Output /K' },
    { key: 'perImage', label: 'Price/Image' },
    { key: 'status', label: 'Status', align: 'center' },
  ];

  readonly overrideColumns: SpAdminTableColumn[] = [
    { key: 'modelName', label: 'Model', titleColumn: true },
    { key: 'providerName', label: 'Group' },
    { key: 'inputPricePer1KTokens', label: 'Input /K' },
    { key: 'outputPricePer1KTokens', label: 'Output /K' },
    { key: 'inputPricePer1KCharacters', label: 'Chars /K' },
    { key: 'pricePerImage', label: 'Price/Image' },
    { key: 'effectiveFromUtc', label: 'Effective' },
    { key: 'actions', label: 'Actions' },
  ];

  categories = signal<CategoryState[]>([]);
  providers = signal<ProviderState[]>([]);
  pricing = signal<AiModelPricingItem[]>([]);
  overrides = signal<AiModelPricingOverrideItem[]>([]);
  overrideForm = signal<OverrideFormState | null>(null);
  deactivateBusy = signal<string | null>(null);
  loading = signal(true);
  loadError = signal('');
  testAllBusy = signal(false);

  configuringCategory = signal<CategoryState | null>(null);

  readonly tabItems: SpAdminTabItem[] = [
    { value: 'llm',         label: 'LLM Categories' },
    { value: 'tts',         label: 'Text-to-Speech' },
    { value: 'image',       label: 'Image Generation' },
    { value: 'video',       label: 'Video Generation' },
    { value: 'credentials', label: 'Provider Credentials' },
    { value: 'pricing',     label: 'Model Pricing' },
    { value: 'rate-limits', label: 'Rate Limits' },
  ];
  activeTab = signal<AiConfigTab>('llm');

  readonly overrideTableHeaders = ['Model', 'Group', 'Input /K', 'Output /K', 'Effective', 'Note'];

  readonly configSummary = computed(() => {
    const cats = this.categories();
    const llm = cats.filter(cs => cs.item.categoryKey.startsWith('llm.'));
    const tts = cats.filter(cs => cs.item.categoryKey.startsWith('tts.'));
    const image = cats.filter(cs => cs.item.categoryKey.startsWith('image.'));
    const video = cats.filter(cs => cs.item.categoryKey.startsWith('video.'));
    const isSet = (cs: CategoryState) => !!cs.item.providerName && cs.item.providerName !== 'fake';
    return {
      llmConfigured: llm.filter(isSet).length,
      llmTotal: llm.length,
      ttsConfigured: tts.filter(isSet).length,
      ttsTotal: tts.length,
      imageConfigured: image.filter(isSet).length,
      imageTotal: image.length,
      videoConfigured: video.filter(isSet).length,
      videoTotal: video.length,
      providersWithKey: this.providers().filter(ps => ps.catalog.hasApiKey).length,
      pricingModels: this.pricing().length,
    };
  });

  constructor(private adminApi: AdminApiService, private route: ActivatedRoute) {}

  ngOnInit(): void {
    const tab = this.route.snapshot.queryParamMap.get('tab');
    if (tab === 'pricing' || tab === 'llm' || tab === 'tts' || tab === 'image' || tab === 'video' || tab === 'credentials' || tab === 'rate-limits') {
      this.activeTab.set(tab);
    }
    forkJoin({
      categories: this.adminApi.listAiCategories(),
      catalog: this.adminApi.listAiProviders(),
      pricing: this.adminApi.listAiPricing(),
      overrides: this.adminApi.listAiPricingOverrides(),
    }).subscribe({
      next: ({ categories, catalog, pricing, overrides }) => {
        this.categories.set(categories.map(item => ({
          item,
          saving: false, saved: false, error: '',
          editingProvider: item.providerName,
          editingModel: item.modelName,
          editingVoice: item.voiceName,
          testBusy: false,
          testResult: '',
          testResultOk: null,
        })));
        this.providers.set(catalog.map(c => ({
          catalog: c,
          editingKey: false, editKeyValue: '',
          saveKeyBusy: false, saveKeyError: '',
          editingEndpoint: false, editEndpointValue: '',
          saveEndpointBusy: false, saveEndpointError: '',
          testBusy: false,
          newModelName: '',
          addModelBusy: false,
          addModelError: '',
        })));
        this.pricing.set(pricing);
        this.overrides.set(overrides);
        this.loading.set(false);
      },
      error: err => {
        this.loadError.set(err.error?.error ?? 'Could not load AI configuration.');
        this.loading.set(false);
      },
    });
  }

  // ── Configure drawer ───────────────────────────────────────────────────────

  openConfigureDrawer(cs: CategoryState): void {
    this.configuringCategory.set(cs);
  }

  closeConfigureDrawer(): void {
    this.configuringCategory.set(null);
  }

  saveConfigureDrawer(): void {
    const cs = this.configuringCategory();
    if (!cs) return;
    this.saveCategory(cs);
  }

  isTtsKey(key: string): boolean {
    return key.startsWith('tts.');
  }

  isConfigured(cs: CategoryState): boolean {
    return !!cs.item.providerName && cs.item.providerName !== 'fake';
  }

  // ── Override management ────────────────────────────────────────────────────

  private toDateLocal(utcStr: string | null): string {
    if (!utcStr) return '';
    return utcStr.slice(0, 10);
  }

  overrideProviderOptions(): string[] {
    return this.providers().map(p => p.catalog.providerName).sort((a, b) => a.localeCompare(b));
  }

  overrideModelOptions(providerName: string): string[] {
    const credentialModels = this.modelsFor(providerName);
    const configModels = this.pricing().filter(r => r.providerName === providerName).map(r => r.modelName);
    return Array.from(new Set([...credentialModels, ...configModels])).sort((a, b) => a.localeCompare(b));
  }

  baseConfigPricing(modelName: string): { input: string; output: string; perImage: string | null } | null {
    const row = this.pricing().find(r => r.modelName === modelName);
    if (!row) return null;
    return {
      input: row.inputPer1KTokens.toFixed(5),
      output: row.outputPer1KTokens.toFixed(5),
      perImage: row.perImage != null ? row.perImage.toFixed(5) : null,
    };
  }

  openCreateOverride(): void {
    this.overrideForm.set({
      mode: 'create', id: null,
      providerName: '', modelName: '',
      inputPricePer1KTokens: null, outputPricePer1KTokens: null,
      inputPricePer1KCharacters: null,
      pricePerImage: null,
      currency: 'USD',
      effectiveFromUtc: '',
      effectiveToUtc: '', notes: '',
      busy: false, error: '',
    });
  }

  openEditOverride(o: AiModelPricingOverrideItem): void {
    this.overrideForm.set({
      mode: 'edit', id: o.id,
      providerName: o.providerName, modelName: o.modelName,
      inputPricePer1KTokens: o.inputPricePer1KTokens,
      outputPricePer1KTokens: o.outputPricePer1KTokens,
      inputPricePer1KCharacters: o.inputPricePer1KCharacters ?? null,
      pricePerImage: o.pricePerImage ?? null,
      currency: o.currency,
      effectiveFromUtc: this.toDateLocal(o.effectiveFromUtc),
      effectiveToUtc: this.toDateLocal(o.effectiveToUtc),
      notes: o.notes ?? '',
      busy: false, error: '',
    });
  }

  cancelOverrideForm(): void {
    this.overrideForm.set(null);
  }

  configureFooterActions = computed(() => {
    const cs = this.configuringCategory();
    return [
      { id: 'save', label: cs?.saved ? 'Saved' : 'Save changes', variant: 'primary' as const, appearance: 'solid' as const, loading: cs?.saving ?? false, disabled: cs?.saving ?? false },
      { id: 'cancel', label: 'Cancel', variant: 'neutral' as const, appearance: 'outline' as const },
    ];
  });

  onConfigureFooterAction(id: string): void {
    if (id === 'save') this.saveConfigureDrawer();
    else this.closeConfigureDrawer();
  }

  overrideFooterActions = computed(() => {
    const f = this.overrideForm();
    return [
      { id: 'save', label: f?.mode === 'create' ? 'Save override' : 'Save changes', variant: 'primary' as const, appearance: 'solid' as const, loading: f?.busy ?? false, disabled: f?.busy ?? false },
      { id: 'cancel', label: 'Cancel', variant: 'neutral' as const, appearance: 'outline' as const },
    ];
  });

  onOverrideFooterAction(id: string): void {
    if (id === 'save') this.saveOverride();
    else this.cancelOverrideForm();
  }

  saveOverride(): void {
    const f = this.overrideForm();
    if (!f) return;
    if (f.mode === 'create' && !f.providerName.trim()) {
      this.overrideForm.set({ ...f, error: 'Select a provider.' });
      return;
    }
    if (!f.modelName.trim()) {
      this.overrideForm.set({ ...f, error: 'Enter a model name.' });
      return;
    }
    if (f.inputPricePer1KTokens === null || f.outputPricePer1KTokens === null ||
        f.inputPricePer1KTokens < 0 || f.outputPricePer1KTokens < 0) {
      this.overrideForm.set({ ...f, error: 'Prices must be >= 0.' });
      return;
    }
    if (f.inputPricePer1KCharacters !== null && f.inputPricePer1KCharacters < 0) {
      this.overrideForm.set({ ...f, error: 'Character price must be >= 0.' });
      return;
    }
    if (f.pricePerImage !== null && f.pricePerImage < 0) {
      this.overrideForm.set({ ...f, error: 'Per-image price must be >= 0.' });
      return;
    }
    this.overrideForm.set({ ...f, busy: true, error: '' });

    const toUtc = (d: string): string => d ? new Date(d).toISOString() : '';

    if (f.mode === 'create') {
      const cmd: CreatePricingOverrideRequest = {
        providerName: f.providerName.trim() || '',
        modelName: f.modelName.trim(),
        inputPricePer1KTokens: f.inputPricePer1KTokens,
        outputPricePer1KTokens: f.outputPricePer1KTokens,
        inputPricePer1KCharacters: f.inputPricePer1KCharacters,
        pricePerImage: f.pricePerImage,
        currency: f.currency || 'USD',
        effectiveFromUtc: toUtc(f.effectiveFromUtc),
        effectiveToUtc: f.effectiveToUtc ? toUtc(f.effectiveToUtc) : null,
        notes: f.notes || null,
      };
      this.adminApi.createAiPricingOverride(cmd).subscribe({
        next: created => { this.overrides.update(list => [created, ...list]); this.overrideForm.set(null); },
        error: err => this.overrideForm.set({ ...f, busy: false, error: err.error?.error ?? err.error?.title ?? 'Failed to create override.' }),
      });
    } else {
      const cmd: UpdatePricingOverrideRequest = {
        inputPricePer1KTokens: f.inputPricePer1KTokens,
        outputPricePer1KTokens: f.outputPricePer1KTokens,
        inputPricePer1KCharacters: f.inputPricePer1KCharacters,
        pricePerImage: f.pricePerImage,
        currency: f.currency || 'USD',
        effectiveFromUtc: toUtc(f.effectiveFromUtc),
        effectiveToUtc: f.effectiveToUtc ? toUtc(f.effectiveToUtc) : null,
        notes: f.notes || null,
      };
      this.adminApi.updateAiPricingOverride(f.id!, cmd).subscribe({
        next: updated => { this.overrides.update(list => list.map(o => o.id === updated.id ? updated : o)); this.overrideForm.set(null); },
        error: err => this.overrideForm.set({ ...f, busy: false, error: err.error?.error ?? err.error?.title ?? 'Failed to update override.' }),
      });
    }
  }

  deactivateOverride(id: string): void {
    if (!confirm('Deactivate this pricing override?')) return;
    this.deactivateBusy.set(id);
    this.adminApi.deactivateAiPricingOverride(id).subscribe({
      next: () => { this.overrides.update(list => list.map(o => o.id === id ? { ...o, isActive: false } : o)); this.deactivateBusy.set(null); },
      error: () => this.deactivateBusy.set(null),
    });
  }

  pricingByProvider(): { provider: string; rows: AiModelPricingItem[] }[] {
    const map = new Map<string, AiModelPricingItem[]>();
    for (const row of this.pricing()) {
      const list = map.get(row.providerName) ?? [];
      list.push(row);
      map.set(row.providerName, list);
    }
    return Array.from(map.entries())
      .sort(([a], [b]) => a.localeCompare(b))
      .map(([provider, rows]) => ({ provider, rows }));
  }

  llmCategories(): CategoryState[] {
    return this.categories().filter(cs => cs.item.categoryKey.startsWith('llm.'));
  }

  ttsCategories(): CategoryState[] {
    return this.categories().filter(cs => cs.item.categoryKey.startsWith('tts.'));
  }

  imageCategories(): CategoryState[] {
    return this.categories().filter(cs => cs.item.categoryKey.startsWith('image.'));
  }

  videoCategories(): CategoryState[] {
    return this.categories().filter(cs => cs.item.categoryKey.startsWith('video.'));
  }

  categoryDesc(key: string): string {
    return CATEGORY_DESCRIPTIONS[key] ?? '';
  }

  modelsFor(providerName: string): string[] {
    return this.providers().find(p => p.catalog.providerName === providerName)?.catalog.models ?? [];
  }

  private static readonly TTS_MODELS: Record<string, string[]> = {
    openai: ['tts-1', 'tts-1-hd'],
    gemini: ['gemini-2.5-flash-preview-tts', 'gemini-2.5-pro-preview-tts', 'gemini-3.1-flash-tts-preview'],
    qwen: ['cosyvoice-v2'],
  };

  ttsModelsFor(providerName: string): string[] {
    const staticModels = AdminAiConfigComponent.TTS_MODELS[providerName] ?? [];
    const providerModels = this.modelsFor(providerName).filter(m => this.isTtsModel(providerName, m));
    return Array.from(new Set([...staticModels, ...providerModels]));
  }

  onCategoryProviderChange(cs: CategoryState, provider: string | null): void {
    cs.editingProvider = provider;
    if (!provider || provider === 'fake') {
      cs.editingModel = null;
    } else if (!cs.editingModel || !this.modelsFor(provider).includes(cs.editingModel)) {
      cs.editingModel = this.modelsFor(provider)[0] ?? null;
    }
  }

  onTtsProviderChange(cs: CategoryState, provider: string | null): void {
    cs.editingProvider = provider;
    if (!provider || provider === 'fake') {
      cs.editingModel = null;
      cs.editingVoice = null;
    } else if (!cs.editingModel || !this.ttsModelsFor(provider).includes(cs.editingModel)) {
      cs.editingModel = this.ttsModelsFor(provider)[0] ?? null;
    }
  }

  private isTtsModel(providerName: string, modelName: string): boolean {
    const provider = providerName.toLowerCase();
    const model = modelName.toLowerCase();
    if (provider === 'openai') return model.startsWith('tts-');
    if (provider === 'gemini') return model.includes('-tts');
    if (provider === 'qwen') return model === 'cosyvoice-v2';
    return false;
  }

  saveCategory(cs: CategoryState): void {
    cs.saving = true; cs.error = '';
    this.adminApi.updateAiCategory(cs.item.categoryKey, {
      providerName: cs.editingProvider || null,
      modelName: cs.editingModel || null,
      voiceName: cs.editingVoice || null,
    }).subscribe({
      next: updated => {
        cs.item = updated;
        cs.editingProvider = updated.providerName;
        cs.editingModel = updated.modelName;
        cs.editingVoice = updated.voiceName;
        cs.saving = false; cs.saved = true;
        this.categories.update(list => [...list]);
        setTimeout(() => { cs.saved = false; this.closeConfigureDrawer(); }, 1000);
      },
      error: err => { cs.error = err.error?.error ?? 'Failed.'; cs.saving = false; },
    });
  }

  testCategory(cs: CategoryState): void {
    cs.testBusy = true;
    cs.testResult = '';
    cs.testResultOk = null;
    this.adminApi.testAiCategory(cs.item.categoryKey).subscribe({
      next: result => {
        cs.testBusy = false;
        cs.testResultOk = result.ok;
        cs.testResult = result.ok ? `OK (${result.latencyMs}ms)` : (result.error ?? 'Test failed.');
      },
      error: err => {
        cs.testBusy = false;
        cs.testResultOk = false;
        cs.testResult = err.error?.error ?? 'Test failed.';
      },
    });
  }

  testAllConnections(): void {
    this.testAllBusy.set(true);
    const providers = this.providers();
    let remaining = providers.length;
    if (remaining === 0) { this.testAllBusy.set(false); return; }
    for (const ps of providers) {
      this.adminApi.testProvider(ps.catalog.providerName).subscribe({
        next: updated => {
          ps.catalog = updated;
          remaining--;
          if (remaining === 0) this.testAllBusy.set(false);
        },
        error: () => {
          remaining--;
          if (remaining === 0) this.testAllBusy.set(false);
        },
      });
    }
  }

  // ── Model chip helpers ─────────────────────────────────────────────────────

  hasBeenTested(m: ModelTestStatus): boolean {
    return m.testedAt !== '0001-01-01T00:00:00' && m.testedAt !== null;
  }

  modelChipTone(m: ModelTestStatus): 'neutral' | 'success' | 'danger' {
    if (!this.hasBeenTested(m)) return 'neutral';
    return m.ok ? 'success' : 'danger';
  }

  modelChipTitle(m: ModelTestStatus): string {
    if (!this.hasBeenTested(m)) return 'Not tested yet';
    if (m.ok) return `OK -- ${m.latencyMs}ms`;
    return m.error ?? 'Failed';
  }

  // ── Provider credentials ───────────────────────────────────────────────────

  keyPlaceholder(provider: string): string {
    return ({ openai: 'sk-...', gemini: 'AIza...', anthropic: 'sk-ant-...', qwen: 'sk-...' } as Record<string, string>)[provider] ?? '...';
  }

  hasEndpointConfig(provider: string): boolean {
    return provider === 'qwen';
  }



  toggleKeyEdit(ps: ProviderState): void {
    ps.editingKey = !ps.editingKey;
    ps.editKeyValue = '';
    ps.saveKeyError = '';
  }

  toggleQwenConfig(ps: ProviderState): void {
    ps.editingKey = !ps.editingKey;
    ps.editKeyValue = '';
    ps.editEndpointValue = ps.catalog.apiEndpoint ?? '';
    ps.saveKeyError = '';
    ps.saveEndpointError = '';
  }

  saveQwenConfig(ps: ProviderState): void {
    ps.saveKeyBusy = true;
    ps.saveKeyError = '';
    ps.saveEndpointError = '';
    this.adminApi.setProviderApiKey(ps.catalog.providerName, ps.editKeyValue || null).subscribe({
      next: updated => {
        ps.catalog = updated;
        ps.saveKeyBusy = false;
        ps.saveEndpointBusy = true;
        this.adminApi.setProviderEndpoint(ps.catalog.providerName, ps.editEndpointValue || null).subscribe({
          next: updated2 => { ps.catalog = updated2; ps.editingKey = false; ps.saveEndpointBusy = false; },
          error: err => { ps.saveEndpointError = err.error?.error ?? 'Failed to save endpoint.'; ps.saveEndpointBusy = false; },
        });
      },
      error: err => { ps.saveKeyError = err.error?.error ?? 'Failed to save key.'; ps.saveKeyBusy = false; },
    });
  }

  saveKey(ps: ProviderState): void {
    ps.saveKeyBusy = true; ps.saveKeyError = '';
    this.adminApi.setProviderApiKey(ps.catalog.providerName, ps.editKeyValue || null).subscribe({
      next: updated => { ps.catalog = updated; ps.editingKey = false; ps.saveKeyBusy = false; },
      error: err => { ps.saveKeyError = err.error?.error ?? 'Failed.'; ps.saveKeyBusy = false; },
    });
  }

  clearKey(ps: ProviderState): void {
    ps.saveKeyBusy = true;
    this.adminApi.setProviderApiKey(ps.catalog.providerName, null).subscribe({
      next: updated => { ps.catalog = updated; ps.editingKey = false; ps.saveKeyBusy = false; },
      error: err => { ps.saveKeyError = err.error?.error ?? 'Failed.'; ps.saveKeyBusy = false; },
    });
  }

  saveEndpoint(ps: ProviderState): void {
    ps.saveEndpointBusy = true; ps.saveEndpointError = '';
    this.adminApi.setProviderEndpoint(ps.catalog.providerName, ps.editEndpointValue || null).subscribe({
      next: updated => { ps.catalog = updated; ps.editingEndpoint = false; ps.saveEndpointBusy = false; },
      error: err => { ps.saveEndpointError = err.error?.error ?? 'Failed.'; ps.saveEndpointBusy = false; },
    });
  }

  clearEndpoint(ps: ProviderState): void {
    ps.saveEndpointBusy = true;
    this.adminApi.setProviderEndpoint(ps.catalog.providerName, null).subscribe({
      next: updated => { ps.catalog = updated; ps.editingEndpoint = false; ps.saveEndpointBusy = false; },
      error: err => { ps.saveEndpointError = err.error?.error ?? 'Failed.'; ps.saveEndpointBusy = false; },
    });
  }

  runTest(ps: ProviderState): void {
    ps.testBusy = true;
    this.adminApi.testProvider(ps.catalog.providerName).subscribe({
      next: updated => { ps.catalog = updated; ps.testBusy = false; },
      error: err => {
        ps.catalog = {
          ...ps.catalog,
          modelTests: ps.catalog.modelTests.map(m => ({
            ...m, ok: false,
            error: err.error?.error ?? 'Request failed.',
            testedAt: new Date().toISOString(),
          }))
        };
        ps.testBusy = false;
      },
    });
  }

  addModel(ps: ProviderState): void {
    const modelName = ps.newModelName.trim();
    if (!modelName) return;
    ps.addModelBusy = true;
    ps.addModelError = '';
    this.adminApi.addProviderModel(ps.catalog.providerName, modelName).subscribe({
      next: updated => { ps.catalog = updated; ps.newModelName = ''; ps.addModelBusy = false; },
      error: err => { ps.addModelError = err.error?.error ?? 'Failed to add model.'; ps.addModelBusy = false; },
    });
  }

  testOneModel(ps: ProviderState): void {
    const modelName = ps.newModelName.trim();
    if (!modelName) return;
    ps.testBusy = true;
    ps.addModelError = '';
    this.adminApi.testProviderModel(ps.catalog.providerName, modelName).subscribe({
      next: updated => { ps.catalog = updated; ps.testBusy = false; },
      error: err => { ps.addModelError = err.error?.error ?? 'Model test failed.'; ps.testBusy = false; },
    });
  }
}
