import { Component, ElementRef, OnInit, ViewChild, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { AdminExerciseService } from '../../../core/services/admin-exercise.service';
import { ExerciseDto, ExerciseExportJson } from '../../../core/models/admin-exercise.models';
import { FormioBuilderComponent } from '../../../shared/formio/formio-builder.component';
import { FormioRendererComponent } from '../../../shared/formio/formio-renderer.component';
import { countScoredComponents, finalizeQuizAnnotations } from '../../../shared/formio/quiz-scoring-rule.model';
import { downloadJsonFile, readFileAsText, slugifyForFilename } from '../../../shared/utils/file-download.util';
import {
  SpAdminAlertComponent,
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
  SpAdminSectionHeaderComponent,
  SpAdminTextareaComponent,
} from '../../../design-system/admin';

function parseJsonArray(json: string | null | undefined): string[] {
  if (!json) return [];
  try {
    const parsed = JSON.parse(json);
    return Array.isArray(parsed) ? parsed.filter(v => typeof v === 'string') : [];
  } catch {
    return [];
  }
}

/**
 * Phase K5 — Exercise edit as its own routed page (/admin/exercises/:id/edit), replacing the
 * earlier in-place modal.
 *
 * 2026-08-12 — redesigned to mirror admin-lesson-edit's card layout (sp-admin-card +
 * sp-admin-section-header, a Classification card with a 3-col CEFR/Skill/Subskill row) instead of
 * the older flat sp-admin-section-card blocks, and added a "Preview as Student" modal for the live
 * unsaved form draft, matching the Lesson edit page's own "View as Student" action.
 *
 * 2026-08-12 — wired up the Form.io builder's Quiz tab (already shared with Placement/Onboarding,
 * but never connected here): the builder now seeds from the saved authoringSchemaJson (falling
 * back to formSchemaJson for Exercises authored before this existed) and Save sends the
 * finalized authoring schema as authoringSchemaJson — the backend's IFormIoQuizSchemaSplitter is
 * the sole authority that derives the student-safe formSchemaJson + backend-only scoringRulesJson
 * from it, same as AdminUpdatePlacementItemHandler. Setting a correct answer in the builder used
 * to silently do nothing; it now actually saves.
 */
@Component({
  selector: 'app-admin-exercise-edit',
  standalone: true,
  imports: [
    CommonModule,
    FormsModule,
    SpAdminAlertComponent,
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
    SpAdminSectionHeaderComponent,
    SpAdminTextareaComponent,
    FormioBuilderComponent,
    FormioRendererComponent,
  ],
  templateUrl: './admin-exercise-edit.component.html',
})
export class AdminExerciseEditComponent implements OnInit {
  itemId = '';
  loading = signal(true);
  saving = signal(false);
  error = signal('');
  item: ExerciseDto | null = null;

  title = '';
  description = '';
  cefrLevel = '';
  skill = '';
  subskill = '';
  contextTagsDraft = '';
  focusTagsDraft = '';
  difficultyBand: number | null = null;
  estimatedMinutes: number | null = null;

  formSchema: any = null;

  // 2026-08-25 — the builder only seeds itself once (see FormioBuilderComponent.ngOnChanges's own
  // doc comment: re-pushing its `schema` input after the first build is a deliberate no-op, so it
  // doesn't fight an admin mid-edit). Imports need to land in the live canvas, so they go through
  // this builder's own rebuild() — a full teardown+recreate — same path "Edit as JSON" uses.
  @ViewChild(FormioBuilderComponent) private builder?: FormioBuilderComponent;

  // ── Preview as Student (2026-08-12) — same read-only formio-renderer the detail page's own
  // preview uses, but against this form's in-progress `formSchema` rather than a saved Exercise.
  // No scoring/submit here — there's no saved answer key to score an unsaved draft against; it's
  // purely a "does this render the way I expect" check before Save.
  previewModalOpen = signal(false);
  previewSchema = signal<any>(null);

  openPreview(): void {
    this.previewSchema.set(this.formSchema);
    this.previewModalOpen.set(true);
  }
  closePreview(): void { this.previewModalOpen.set(false); }

  // ── Export/Import as JSON (2026-08-25) — mirrors admin-lesson-edit's own pair. Round-trips this
  // Exercise's editable content (title/description/classification/tags/Form schema) through an
  // external tool without touching review/generation audit metadata, which stays server-managed.
  // Import only populates this form's fields (including the live Form.io builder) — it does not
  // save on its own, so the admin reviews the result and clicks Save when happy. activityType/
  // rendererType are exported (informational — this page can't edit either) but ignored on
  // import here; they only matter to the Lesson detail page's separate "Import Exercise", which
  // creates a brand-new Exercise rather than patching this one.
  @ViewChild('importFileInput') private importFileInput?: ElementRef<HTMLInputElement>;
  importError = signal('');
  importedAt = signal<string | null>(null);

  exportJson(): void {
    if (!this.item) return;
    const payload: ExerciseExportJson = {
      formatVersion: 1,
      exerciseId: this.item.id,
      exportedAtUtc: new Date().toISOString(),
      title: this.title,
      description: this.description,
      activityType: this.item.activityType,
      rendererType: this.item.rendererType,
      authoringSchemaJson: JSON.stringify(finalizeQuizAnnotations(this.formSchema)),
      cefrLevel: this.cefrLevel,
      skill: this.skill,
      subskill: this.subskill,
      contextTags: this.parseTags(this.contextTagsDraft),
      focusTags: this.parseTags(this.focusTagsDraft),
      difficultyBand: this.difficultyBand,
      estimatedMinutes: this.estimatedMinutes,
    };
    const slug = slugifyForFilename(this.title || 'exercise');
    downloadJsonFile(`exercise-${slug}.json`, payload);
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
      const parsed = JSON.parse(text) as Partial<ExerciseExportJson>;
      if (typeof parsed.title !== 'string' || typeof parsed.authoringSchemaJson !== 'string') {
        this.importError.set('This file is missing "title" or "authoringSchemaJson" — is it an Exercise export?');
        return;
      }
      const asStringArray = (v: unknown): string[] => Array.isArray(v) ? v.filter(x => typeof x === 'string') : [];

      try {
        this.formSchema = JSON.parse(parsed.authoringSchemaJson);
      } catch {
        this.importError.set('Could not parse "authoringSchemaJson" as JSON.');
        return;
      }
      this.builder?.rebuild(this.formSchema);
      this.title = parsed.title;
      this.description = typeof parsed.description === 'string' ? parsed.description : '';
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
    private exerciseSvc: AdminExerciseService,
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
    this.exerciseSvc.get(this.itemId).subscribe({
      next: item => {
        this.loading.set(false);
        this.item = item;
        this.title = item.title;
        this.description = item.description ?? '';
        this.cefrLevel = item.cefrLevel ?? '';
        this.skill = item.skill ?? '';
        this.subskill = item.subskill ?? '';
        this.contextTagsDraft = parseJsonArray(item.contextTagsJson).join(', ');
        this.focusTagsDraft = parseJsonArray(item.focusTagsJson).join(', ');
        this.difficultyBand = item.difficultyBand;
        this.estimatedMinutes = item.estimatedMinutes;
        // 2026-08-12 — seed from the admin-authored schema (carries the Quiz tab's per-component
        // answers) when present, falling back to the student-safe formSchemaJson for Exercises
        // saved before authoringSchemaJson existed — same fallback admin-placement-item-editor uses.
        const seedSchema = item.authoringSchemaJson ?? item.formSchemaJson;
        try {
          this.formSchema = seedSchema ? JSON.parse(seedSchema) : { display: 'form', components: [] };
        } catch {
          this.formSchema = { display: 'form', components: [] };
        }
      },
      error: err => { this.loading.set(false); this.error.set(err.error?.error ?? 'Could not load this Exercise for editing.'); },
    });
  }

  onSchemaChange(schema: any): void {
    this.formSchema = schema;
  }

  /** "X of Y questions scored" — surfaced under the Form card so the admin can tell at a glance
   *  whether they've actually set correct answers via the Quiz tab before saving. */
  scoredSummary(): { scored: number; total: number } {
    return countScoredComponents(this.formSchema);
  }

  cancel(): void {
    this.router.navigateByUrl(`/admin/exercises/${this.itemId}`);
  }

  private parseTags(raw: string): string[] {
    return raw.split(',').map(t => t.trim()).filter(t => t.length > 0);
  }

  save(): void {
    if (!this.item) return;
    if (!this.title.trim()) {
      this.error.set('Title is required.');
      return;
    }
    this.saving.set(true);
    this.error.set('');
    const authoringSchema = finalizeQuizAnnotations(this.formSchema);
    this.exerciseSvc.update(this.item.id, {
      title: this.title.trim(),
      description: this.description.trim() || null,
      // 2026-08-12 — authoringSchemaJson is now the source of truth for formSchemaJson/
      // scoringRulesJson: the backend splits it (IFormIoQuizSchemaSplitter) into the student-safe
      // schema + backend-only scoring rules, so those two are no longer sent from here.
      // answerKeyJson/feedbackPlanJson aren't editable in this UI yet — pass through unchanged or
      // the backend's full-replace PUT would null them out.
      authoringSchemaJson: JSON.stringify(authoringSchema),
      answerKeyJson: this.item.answerKeyJson,
      feedbackPlanJson: this.item.feedbackPlanJson,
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
        this.router.navigateByUrl(`/admin/exercises/${updated.id}`);
      },
      error: err => { this.saving.set(false); this.error.set(err.error?.error ?? 'Could not save changes.'); },
    });
  }
}
