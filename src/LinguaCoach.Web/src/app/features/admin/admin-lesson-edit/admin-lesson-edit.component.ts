import { Component, ElementRef, OnInit, signal, ViewChild } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { Observable } from 'rxjs';
import { AdminLessonService } from '../../../core/services/admin-lesson.service';
import { AdminGeneratedMediaService } from '../../../core/services/admin-generated-media.service';
import { SpAdminRichTextMediaMeta } from '../../../core/models/generated-media.models';
import { LessonDto, LessonExportJson, LessonAiReviewResult, LessonAiReviewFinding, LessonAiFixProposal, TargetSoundDto, LessonPronunciationVideoDto } from '../../../core/models/admin-lesson.models';
import { downloadJsonFile, readFileAsText, slugifyForFilename } from '../../../shared/utils/file-download.util';
import {
  SpAdminAlertComponent,
  SpAdminAudioEditorComponent,
  SpAdminBadgeComponent,
  SpAdminButtonComponent,
  SpAdminCardComponent,
  SpAdminErrorStateComponent,
  SpAdminFormFieldComponent,
  SpAdminInputComponent,
  SpAdminLoadingStateComponent,
  SpAdminModalComponent,
  SpAdminNumberInputComponent,
  SpAdminPageBodyComponent,
  SpAdminPageHeaderComponent,
  SpAdminRichTextComponent,
  SpAdminRichTextUploadResult,
  SpAdminSectionHeaderComponent,
} from '../../../design-system/admin';
import { SpAdminTextareaComponent } from '../../../design-system/admin/components/textarea/sp-admin-textarea.component';
import { SpLessonStudentPreviewComponent } from '../admin-lesson-detail/lesson-student-preview/sp-lesson-student-preview.component';
import { AdminMediaEditorComponent } from '../admin-media-editor/admin-media-editor.component';

function parseJsonArray(json: string | null | undefined): string[] {
  if (!json) return [];
  try {
    const parsed = JSON.parse(json);
    return Array.isArray(parsed) ? parsed.filter(v => typeof v === 'string') : [];
  } catch {
    return [];
  }
}

/** Mirrors admin-lesson-detail.component.ts's own copy — see that file's doc comment for why
 *  either casing must be accepted (a real bug, fixed 2026-08-10: findings saved before that fix
 *  were PascalCase). */
function normalizeAiReviewFinding(raw: Record<string, unknown>): LessonAiReviewFinding {
  const get = (camel: string, pascal: string) => (raw[camel] ?? raw[pascal]) as string | undefined;
  return {
    category: (get('category', 'Category') ?? 'Content') as LessonAiReviewFinding['category'],
    severity: (get('severity', 'Severity') ?? 'Suggestion') as LessonAiReviewFinding['severity'],
    summary: get('summary', 'Summary') ?? '',
    detail: get('detail', 'Detail') ?? null,
  };
}

/**
 * Phase K5 — Lesson edit as its own routed page (/admin/lesson-library/:id/edit), replacing the
 * earlier in-place modal.
 */
@Component({
  selector: 'app-admin-lesson-edit',
  standalone: true,
  imports: [
    CommonModule,
    FormsModule,
    SpAdminAlertComponent,
    SpAdminAudioEditorComponent,
    SpAdminBadgeComponent,
    SpAdminButtonComponent,
    SpAdminCardComponent,
    SpAdminErrorStateComponent,
    SpAdminFormFieldComponent,
    SpAdminInputComponent,
    SpAdminLoadingStateComponent,
    SpAdminModalComponent,
    SpAdminNumberInputComponent,
    SpAdminPageBodyComponent,
    SpAdminPageHeaderComponent,
    SpAdminRichTextComponent,
    SpAdminSectionHeaderComponent,
    SpAdminTextareaComponent,
    SpLessonStudentPreviewComponent,
    AdminMediaEditorComponent,
  ],
  templateUrl: './admin-lesson-edit.component.html',
})
export class AdminLessonEditComponent implements OnInit {
  itemId = '';
  loading = signal(true);
  saving = signal(false);
  error = signal('');
  item: LessonDto | null = null;

  title = '';
  body = '';
  examples: string[] = [];
  commonMistakes: string[] = [];
  remember: string[] = [];
  usageNotes = '';
  cefrLevel = '';
  skill = '';
  subskill = '';
  contextTagsDraft = '';
  focusTagsDraft = '';
  difficultyBand: number | null = null;
  estimatedMinutes: number | null = null;

  // Phase 3 of video support — draft sound list (edited in place) plus the persisted work-queue
  // rows once saved (status/video url). Two separate arrays because the draft can be mid-edit
  // (AI-proposed, hand-tweaked) without yet matching what's actually saved/queued.
  pronunciationSounds: TargetSoundDto[] = [];
  pronunciationVideoRows = signal<LessonPronunciationVideoDto[]>([]);
  pronunciationSoundsLoading = signal(false);
  pronunciationSoundsProposing = signal(false);
  pronunciationSoundsSaving = signal(false);
  pronunciationSoundsError = signal('');
  pronunciationSoundsSaved = signal(false);

  readonly uploadMedia = (file: File, meta: SpAdminRichTextMediaMeta): Observable<SpAdminRichTextUploadResult> =>
    this.lessonSvc.uploadMedia(file, meta);

  // ── "View as Student" — previews the live, unsaved draft (not just the last-saved item) ─────
  // 2026-08-06: previewLesson used to be a getter, re-invoked (and returning a brand-new object,
  // via the `{...this.item, ...}` spread) on every change-detection pass the template triggered —
  // which fed a *new* Lesson reference into SpLessonStudentPreviewComponent's `[lesson]` input on
  // every tick, re-running its own HTML-trust computation and resetting any interactive state
  // (e.g. an audio embed's "Show transcript" <details>) a moment after a student/admin opened it.
  // Snapshotting the draft once, right when the preview is opened, both fixes that and matches the
  // actual UX — the modal is a "preview what I'd see if I saved now" action, not a live mirror of
  // further edits made while it's open.
  studentPreviewOpen = signal(false);
  previewLesson: LessonDto | null = null;

  openStudentPreview(): void {
    this.previewLesson = this.item ? {
      ...this.item,
      title: this.title,
      body: this.body,
      examplesJson: JSON.stringify(this.examples),
      commonMistakesJson: JSON.stringify(this.commonMistakes),
      rememberJson: JSON.stringify(this.remember),
      usageNotes: this.usageNotes || null,
      cefrLevel: this.cefrLevel || null,
      skill: this.skill || null,
      subskill: this.subskill || null,
      difficultyBand: this.difficultyBand,
    } : null;
    this.studentPreviewOpen.set(true);
  }
  closeStudentPreview(): void { this.studentPreviewOpen.set(false); }

  // ── Edit embedded image (2026-08-07) — the rich-text editor's per-image toolbar emits the
  // clicked image's src; resolve it to a GeneratedMediaAsset id and open the same editor the
  // Media Library uses (upload-replace / AI regenerate / Photopea canvas), in a modal so the
  // admin never leaves the Lesson draft. Replace/regenerate keep the same URL, so the embedded
  // <img> picks up the new bytes with no change to this Lesson's body at all.
  editingImageAssetId = signal<string | null>(null);
  imageEditorLoadError = signal('');
  // The image src being edited — replace/regenerate keep the same URL by design (see
  // AdminMediaEditorComponent.applyAsset's own comment), so on close we tell the Body
  // editor to bust its *live* DOM `<img src>` for that node (not the saved doc attrs — the
  // node stays pointed at the canonical URL either way). Without this the embedded image
  // kept showing the pre-edit bytes until a full page reload, since the URL string itself
  // never changed for the browser's HTTP cache to notice.
  private editingImageSrc: string | null = null;
  @ViewChild('bodyEditor') private bodyEditor?: SpAdminRichTextComponent;

  // ── Edit embedded audio (2026-08-21) — same idea as the image editor above, opening
  // sp-admin-audio-editor (trim / delete-selection / fade / volume) instead of the full media
  // editor's Photopea canvas, since audio has no equivalent "canvas" surface. Shares the same
  // register-existing backward-compat flow below (registerExistingKind picks which of these two
  // gets the resolved/registered asset id).
  editingAudioAssetId = signal<string | null>(null);
  audioEditorLoadError = signal('');
  private editingAudioSrc: string | null = null;

  // ── Backward compatibility (2026-08-19) — an image/audio/video embedded before manual uploads
  // started auto-registering into the Media Library (see AdminLessonController.UploadMedia's
  // 2026-08-19 doc comment) has no GeneratedMediaAsset row, so onEditImage's getByUrl() 404s. That
  // used to be a dead end ("This image was not generated through the Media Library, so it has no
  // editor entry."); now it opens this small prompt (same description/tags/content fields as the
  // rich-text editor's own "Insert media" prompt) and registers the *existing* file — no
  // re-upload, same storage key/URL, so the Lesson body itself never changes — then opens the
  // media editor exactly as if it had resolved on the first try.
  registerExistingOpen = signal(false);
  registerExistingSrc = signal<string | null>(null);
  registerExistingDescription = '';
  registerExistingTags = '';
  registerExistingContent = '';
  registeringExisting = signal(false);
  registerExistingError = signal('');
  private registerExistingKind: 'image' | 'audio' = 'image';

  onEditImage(src: string): void {
    this.imageEditorLoadError.set('');
    this.editingImageSrc = src;
    this.mediaSvc.getByUrl(src).subscribe({
      next: asset => this.editingImageAssetId.set(asset.id),
      error: err => {
        if (err?.status === 404) {
          this.openRegisterExisting(src, 'image');
        } else {
          this.imageEditorLoadError.set(err?.error?.error ?? 'Failed to open the image editor.');
        }
      },
    });
  }
  closeImageEditor(): void {
    this.editingImageAssetId.set(null);
    // Refresh unconditionally, even if the admin made no changes — cheap (just a live <img
    // src> reassignment) and simpler than tracking whether a replace/regenerate actually ran.
    if (this.editingImageSrc) this.bodyEditor?.refreshImage(this.editingImageSrc);
    this.editingImageSrc = null;
  }

  onEditAudio(src: string): void {
    this.audioEditorLoadError.set('');
    this.editingAudioSrc = src;
    this.mediaSvc.getByUrl(src).subscribe({
      next: asset => this.editingAudioAssetId.set(asset.id),
      error: err => {
        if (err?.status === 404) {
          this.openRegisterExisting(src, 'audio');
        } else {
          this.audioEditorLoadError.set(err?.error?.error ?? 'Failed to open the audio editor.');
        }
      },
    });
  }
  closeAudioEditor(): void {
    this.editingAudioAssetId.set(null);
    // Same reasoning as closeImageEditor() — replace-file keeps the same URL, so bust the live
    // <audio src> unconditionally rather than tracking whether a save actually happened.
    if (this.editingAudioSrc) this.bodyEditor?.refreshAudio(this.editingAudioSrc);
    this.editingAudioSrc = null;
  }

  openRegisterExisting(src: string, kind: 'image' | 'audio' = 'image'): void {
    this.registerExistingKind = kind;
    this.registerExistingSrc.set(src);
    this.registerExistingDescription = '';
    this.registerExistingTags = '';
    this.registerExistingContent = '';
    this.registerExistingError.set('');
    this.registerExistingOpen.set(true);
  }

  cancelRegisterExisting(): void {
    this.registerExistingOpen.set(false);
    this.registerExistingSrc.set(null);
  }

  submitRegisterExisting(): void {
    const src = this.registerExistingSrc();
    const description = this.registerExistingDescription.trim();
    if (!src || !description) return;

    const tags = this.registerExistingTags.split(',').map(t => t.trim()).filter(t => t.length > 0);
    this.registeringExisting.set(true);
    this.registerExistingError.set('');
    this.mediaSvc.registerExisting(src, {
      description,
      tags: tags.length > 0 ? tags : undefined,
      content: this.registerExistingContent.trim() || undefined,
    }).subscribe({
      next: asset => {
        this.registeringExisting.set(false);
        this.registerExistingOpen.set(false);
        this.registerExistingSrc.set(null);
        if (this.registerExistingKind === 'audio') this.editingAudioAssetId.set(asset.id);
        else this.editingImageAssetId.set(asset.id);
      },
      error: err => {
        this.registeringExisting.set(false);
        this.registerExistingError.set(err?.error?.error ?? 'Failed to register this file.');
      },
    });
  }

  // ── AI Review + Fix with AI (2026-08-11) — same feature as the Lesson detail page, added here
  // so an admin can audit and apply fixes without leaving the edit form. One behavioral
  // difference from the detail page: Review runs against the last *saved* Lesson (the backend
  // loads it from the DB by id, not from this form's in-progress edits), and "Apply this fix"
  // writes into this form's own fields rather than calling the update endpoint directly — the
  // admin still reviews/tweaks in the form and clicks Save when ready, exactly like any other
  // edit, instead of a fix silently overwriting unsaved changes underneath them.
  aiReviewOpen = signal(false);
  aiReviewing = signal(false);
  aiReviewError = signal('');
  aiReviewResult = signal<LessonAiReviewResult | null>(null);

  aiFixTargetFinding = signal<LessonAiReviewFinding | null>(null);
  aiFixProposal = signal<LessonAiFixProposal | null>(null);
  proposingFix = signal(false);
  aiFixError = signal('');
  fixApplied = signal(false);

  runAiReview(): void {
    if (!this.itemId) return;
    this.aiReviewing.set(true);
    this.aiReviewError.set('');
    this.lessonSvc.aiReview(this.itemId).subscribe({
      next: result => {
        this.aiReviewResult.set(result);
        this.aiReviewOpen.set(true);
        this.aiReviewing.set(false);
        // Patch item's own aiReview* fields for the "Last review" shortcut — deliberately not
        // this.load(), which would overwrite this form's title/body/etc. with the saved values
        // and silently discard any unsaved edits the admin has made.
        if (this.item) {
          this.item = {
            ...this.item,
            aiReviewVerdict: result.verdict,
            aiReviewFindingsJson: JSON.stringify(result.findings),
            aiReviewedAtUtc: result.reviewedAtUtc,
            aiReviewProvider: result.provider,
            aiReviewModel: result.model,
          };
        }
      },
      error: err => {
        this.aiReviewing.set(false);
        this.aiReviewError.set(err?.error?.error ?? 'The AI review failed.');
      },
    });
  }

  openLastAiReview(): void {
    const item = this.item;
    if (!item?.aiReviewVerdict || !item.aiReviewFindingsJson) return;
    let findings: LessonAiReviewResult['findings'] = [];
    try {
      findings = JSON.parse(item.aiReviewFindingsJson).map(normalizeAiReviewFinding);
    } catch {
      findings = [];
    }
    this.aiReviewResult.set({
      lessonId: item.id,
      verdict: item.aiReviewVerdict as LessonAiReviewResult['verdict'],
      findings,
      provider: item.aiReviewProvider ?? 'unknown',
      model: item.aiReviewModel,
      reviewedAtUtc: item.aiReviewedAtUtc ?? '',
    });
    this.aiReviewOpen.set(true);
  }

  closeAiReview(): void {
    this.aiReviewOpen.set(false);
    this.discardFix();
  }

  proposeFix(finding: LessonAiReviewFinding): void {
    if (!this.itemId) return;
    this.proposingFix.set(true);
    this.aiFixError.set('');
    this.aiFixTargetFinding.set(finding);
    this.fixApplied.set(false);
    this.lessonSvc.proposeAiFix(this.itemId, finding).subscribe({
      next: proposal => {
        this.aiFixProposal.set(proposal);
        this.proposingFix.set(false);
      },
      error: err => {
        this.proposingFix.set(false);
        this.aiFixTargetFinding.set(null);
        this.aiFixError.set(err?.error?.error ?? 'Could not propose a fix for this finding.');
      },
    });
  }

  discardFix(): void {
    this.aiFixTargetFinding.set(null);
    this.aiFixProposal.set(null);
    this.aiFixError.set('');
    this.fixApplied.set(false);
  }

  // Writes the proposal into this form's own fields — not saved until the admin clicks Save,
  // same as any other edit made in this form.
  applyFixToForm(): void {
    const proposal = this.aiFixProposal();
    if (!proposal) return;
    this.title = proposal.title;
    this.body = proposal.body;
    this.examples = proposal.examples;
    this.commonMistakes = proposal.commonMistakes;
    this.remember = proposal.remember;
    this.usageNotes = proposal.usageNotes ?? '';
    this.fixApplied.set(true);
  }

  aiReviewVerdictTone(verdict: string): 'success' | 'warning' | 'danger' {
    return verdict === 'Pass' ? 'success' : verdict === 'Fail' ? 'danger' : 'warning';
  }

  aiReviewSeverityTone(severity: string): 'danger' | 'warning' | 'neutral' {
    return severity === 'Critical' ? 'danger' : severity === 'Warning' ? 'warning' : 'neutral';
  }

  // ── Export/Import as JSON (2026-08-25) — lets an admin round-trip this Lesson's editable
  // content (title/body/examples/mistakes/remember/usage notes/classification) through an
  // external tool (e.g. paste into ChatGPT for a rewrite pass) without touching review/generation
  // audit metadata, which stays server-managed. Import only populates this form's fields — it
  // does not save on its own, so the admin reviews the result (rich text renders live, "View as
  // Student" still works) and clicks the existing Save button when happy, same as an AI-proposed
  // fix above.
  @ViewChild('importFileInput') private importFileInput?: ElementRef<HTMLInputElement>;
  importError = signal('');
  importedAt = signal<string | null>(null);

  exportJson(): void {
    if (!this.item) return;
    const payload: LessonExportJson = {
      formatVersion: 1,
      lessonId: this.item.id,
      exportedAtUtc: new Date().toISOString(),
      title: this.title,
      body: this.body,
      examples: this.examples,
      commonMistakes: this.commonMistakes,
      remember: this.remember,
      usageNotes: this.usageNotes,
      cefrLevel: this.cefrLevel,
      skill: this.skill,
      subskill: this.subskill,
      contextTags: this.parseTags(this.contextTagsDraft),
      focusTags: this.parseTags(this.focusTagsDraft),
      difficultyBand: this.difficultyBand,
      estimatedMinutes: this.estimatedMinutes,
    };
    const slug = slugifyForFilename(this.title || 'lesson');
    downloadJsonFile(`lesson-${slug}.json`, payload);
  }

  triggerImportJson(): void {
    this.importError.set('');
    this.importedAt.set(null);
    this.importFileInput?.nativeElement.click();
  }

  async onImportFileSelected(event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0] ?? null;
    input.value = '';
    if (!file) return;

    this.importError.set('');
    try {
      const text = await readFileAsText(file);
      const parsed = JSON.parse(text) as Partial<LessonExportJson>;
      if (typeof parsed.title !== 'string' || typeof parsed.body !== 'string') {
        this.importError.set('This file is missing "title" or "body" — is it a Lesson export?');
        return;
      }
      const asStringArray = (v: unknown): string[] => Array.isArray(v) ? v.filter(x => typeof x === 'string') : [];

      this.title = parsed.title;
      this.body = parsed.body;
      this.examples = asStringArray(parsed.examples);
      this.commonMistakes = asStringArray(parsed.commonMistakes);
      this.remember = asStringArray(parsed.remember);
      this.usageNotes = typeof parsed.usageNotes === 'string' ? parsed.usageNotes : '';
      this.cefrLevel = typeof parsed.cefrLevel === 'string' ? parsed.cefrLevel : '';
      this.skill = typeof parsed.skill === 'string' ? parsed.skill : '';
      this.subskill = typeof parsed.subskill === 'string' ? parsed.subskill : '';
      this.contextTagsDraft = asStringArray(parsed.contextTags).join(', ');
      this.focusTagsDraft = asStringArray(parsed.focusTags).join(', ');
      this.difficultyBand = typeof parsed.difficultyBand === 'number' ? parsed.difficultyBand : null;
      this.estimatedMinutes = typeof parsed.estimatedMinutes === 'number' ? parsed.estimatedMinutes : null;

      this.importedAt.set(new Date().toLocaleTimeString());
    } catch {
      this.importError.set('Could not parse this file as JSON.');
    }
  }

  constructor(
    private lessonSvc: AdminLessonService,
    private mediaSvc: AdminGeneratedMediaService,
    private route: ActivatedRoute,
    private router: Router,
  ) {}

  ngOnInit(): void {
    this.itemId = this.route.snapshot.paramMap.get('id') ?? '';
    if (!this.itemId) return;
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.error.set('');
    this.lessonSvc.get(this.itemId).subscribe({
      next: item => {
        this.loading.set(false);
        this.item = item;
        this.title = item.title;
        this.body = item.body;
        this.examples = parseJsonArray(item.examplesJson);
        this.commonMistakes = parseJsonArray(item.commonMistakesJson);
        this.remember = parseJsonArray(item.rememberJson);
        this.usageNotes = item.usageNotes ?? '';
        this.cefrLevel = item.cefrLevel ?? '';
        this.skill = item.skill ?? '';
        this.subskill = item.subskill ?? '';
        this.contextTagsDraft = parseJsonArray(item.contextTagsJson).join(', ');
        this.focusTagsDraft = parseJsonArray(item.focusTagsJson).join(', ');
        this.difficultyBand = item.difficultyBand;
        this.estimatedMinutes = item.estimatedMinutes;
        if (this.skill === 'pronunciation') this.loadPronunciationSounds();
      },
      error: err => { this.loading.set(false); this.error.set(err.error?.error ?? 'Could not load this Lesson for editing.'); },
    });
  }

  // ── Phase 3 of video support: pronunciation sound list ──────────────────────────────────
  loadPronunciationSounds(): void {
    this.pronunciationSoundsLoading.set(true);
    this.lessonSvc.getTargetSounds(this.itemId).subscribe({
      next: rows => {
        this.pronunciationSoundsLoading.set(false);
        this.pronunciationVideoRows.set(rows);
        this.pronunciationSounds = rows.map(r => ({ ipa: r.ipa, exampleWord: r.exampleWord }));
      },
      error: () => this.pronunciationSoundsLoading.set(false),
    });
  }

  proposePronunciationSounds(): void {
    this.pronunciationSoundsProposing.set(true);
    this.pronunciationSoundsError.set('');
    this.lessonSvc.proposeTargetSounds(this.itemId).subscribe({
      next: sounds => {
        this.pronunciationSoundsProposing.set(false);
        this.pronunciationSounds = sounds;
      },
      error: err => {
        this.pronunciationSoundsProposing.set(false);
        this.pronunciationSoundsError.set(err.error?.error ?? 'Could not extract sounds.');
      },
    });
  }

  addPronunciationSound(): void {
    this.pronunciationSounds = [...this.pronunciationSounds, { ipa: '', exampleWord: '' }];
  }

  removePronunciationSound(index: number): void {
    this.pronunciationSounds = this.pronunciationSounds.filter((_, i) => i !== index);
  }

  savePronunciationSounds(): void {
    this.pronunciationSoundsSaving.set(true);
    this.pronunciationSoundsError.set('');
    this.pronunciationSoundsSaved.set(false);
    const cleaned = this.pronunciationSounds
      .map(s => ({ ipa: s.ipa.trim(), exampleWord: s.exampleWord.trim() }))
      .filter(s => s.ipa && s.exampleWord);
    this.lessonSvc.saveTargetSounds(this.itemId, cleaned).subscribe({
      next: rows => {
        this.pronunciationSoundsSaving.set(false);
        this.pronunciationSoundsSaved.set(true);
        this.pronunciationVideoRows.set(rows);
        this.pronunciationSounds = rows.map(r => ({ ipa: r.ipa, exampleWord: r.exampleWord }));
      },
      error: err => {
        this.pronunciationSoundsSaving.set(false);
        this.pronunciationSoundsError.set(err.error?.error ?? 'Could not save the sound list.');
      },
    });
  }

  pronunciationVideoRowFor(ipa: string): LessonPronunciationVideoDto | null {
    return this.pronunciationVideoRows().find(r => r.ipa === ipa) ?? null;
  }

  retryPronunciationVideo(row: LessonPronunciationVideoDto): void {
    this.lessonSvc.retryPronunciationVideo(row.id).subscribe({
      next: () => this.loadPronunciationSounds(),
      error: err => this.pronunciationSoundsError.set(err.error?.error ?? 'Could not retry this video.'),
    });
  }

  /** Clears this line's attached video (deleting the underlying Media Library asset/file) and
   *  resets it to Pending — the sound itself stays in the list, unlike removePronunciationSound()
   *  which only ever actually deletes a row still Pending server-side (see SaveTargetSoundsAsync's
   *  doc comment): a Generated/Failed row's video previously had no way to be removed at all. */
  deletePronunciationVideo(row: LessonPronunciationVideoDto): void {
    this.pronunciationSoundsError.set('');
    this.lessonSvc.deletePronunciationVideo(row.id).subscribe({
      next: () => this.loadPronunciationSounds(),
      error: err => this.pronunciationSoundsError.set(err.error?.error ?? 'Could not delete this video.'),
    });
  }

  /** Manually attaches (or replaces) this line's video, bypassing AI generation entirely — works
   *  on any saved row regardless of status: a freshly-added-and-saved sound (still Pending, no
   *  video yet) can get one this way without waiting for the batch job, same as swapping out an
   *  already-Generated one. (A sound not yet saved has no row/id to upload against at all — the
   *  template only renders this control once pronunciationVideoRowFor(sound.ipa) resolves.) */
  uploadPronunciationVideo(row: LessonPronunciationVideoDto, event: Event): void {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0] ?? null;
    input.value = '';
    if (!file) return;

    this.pronunciationSoundsError.set('');
    this.lessonSvc.uploadPronunciationVideo(row.id, file).subscribe({
      next: () => this.loadPronunciationSounds(),
      error: err => this.pronunciationSoundsError.set(err.error?.error ?? 'Could not upload this video.'),
    });
  }

  cancel(): void {
    this.router.navigateByUrl(`/admin/lesson-library/${this.itemId}`);
  }

  private parseTags(raw: string): string[] {
    return raw.split(',').map(t => t.trim()).filter(t => t.length > 0);
  }

  addExample(): void { this.examples = [...this.examples, '']; }
  removeExample(index: number): void { this.examples = this.examples.filter((_, i) => i !== index); }

  addCommonMistake(): void { this.commonMistakes = [...this.commonMistakes, '']; }
  removeCommonMistake(index: number): void { this.commonMistakes = this.commonMistakes.filter((_, i) => i !== index); }

  addRemember(): void { this.remember = [...this.remember, '']; }
  removeRemember(index: number): void { this.remember = this.remember.filter((_, i) => i !== index); }

  private nonEmptyHtml(items: string[]): string[] {
    return items.filter(html => html.replace(/<[^>]*>/g, '').trim().length > 0);
  }

  save(): void {
    if (!this.item) return;
    const plainBody = this.body.replace(/<[^>]*>/g, '').trim();
    if (!this.title.trim() || !plainBody) {
      this.error.set('Title and Body are required.');
      return;
    }
    this.saving.set(true);
    this.error.set('');
    this.lessonSvc.update(this.item.id, {
      title: this.title.trim(),
      body: this.body,
      examples: this.nonEmptyHtml(this.examples),
      commonMistakes: this.nonEmptyHtml(this.commonMistakes),
      remember: this.nonEmptyHtml(this.remember),
      usageNotes: this.usageNotes.trim() || null,
      cefrLevel: this.cefrLevel.trim() || null,
      skill: this.skill.trim() || null,
      subskill: this.subskill.trim() || null,
      contextTags: this.parseTags(this.contextTagsDraft),
      focusTags: this.parseTags(this.focusTagsDraft),
      difficultyBand: this.difficultyBand,
      estimatedMinutes: this.estimatedMinutes,
    }).subscribe({
      next: updated => {
        this.saving.set(false);
        this.router.navigateByUrl(`/admin/lesson-library/${updated.id}`);
      },
      error: err => { this.saving.set(false); this.error.set(err.error?.error ?? 'Could not save changes.'); },
    });
  }
}
