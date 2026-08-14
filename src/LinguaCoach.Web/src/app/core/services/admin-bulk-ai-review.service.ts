import { Injectable, signal } from '@angular/core';
import { Observable, from, of } from 'rxjs';
import { catchError, concatMap, map, tap, toArray } from 'rxjs/operators';
import { ToastService } from './toast.service';

export interface AdminBulkAiReviewTarget {
  id: string;
  title: string;
}

export interface AdminBulkAiReviewRunOptions {
  /** Every non-archived Lesson (or, for a targeted run, just the selected ones) — filtering by
   *  "already reviewed" happens before this is called, not inside the service. */
  targets: AdminBulkAiReviewTarget[];
  reviewOne: (id: string) => Observable<unknown>;
  /** Called once the run finishes (success or failure) — use it to refresh the calling page's own
   *  list/summary if it's still mounted. Safe to call even after navigating away. */
  onDone?: () => void;
}

/**
 * 2026-08-11 — runs a bulk "Review with AI" pass as a root-provided (app-lifetime) service instead
 * of component-local state, mirroring AdminBulkRepairService exactly: the progress toast (rendered
 * once in AdminAppLayoutComponent) keeps updating even if the admin navigates to a different admin
 * page mid-run, and `running` blocks starting a second sweep while one is already in flight. Used
 * by both the selection-based "Review with AI (selected)" action on the Lesson Library list and
 * the "Review All with AI" action on the Lesson Audit page — the caller decides what `targets` is
 * (a selection, or every unreviewed Lesson); this service only knows how to run the sweep.
 */
@Injectable({ providedIn: 'root' })
export class AdminBulkAiReviewService {
  readonly running = signal(false);

  constructor(private toast: ToastService) {}

  run(options: AdminBulkAiReviewRunOptions): void {
    if (this.running()) return;

    const targets = options.targets;
    if (targets.length === 0) {
      this.toast.info('No Lessons to review.');
      options.onDone?.();
      return;
    }

    this.running.set(true);
    const total = targets.length;
    let current = 0;
    const toastId = this.toast.showProgress(`Reviewing Lessons: 0/${total}…`, 0, total);

    from(targets).pipe(
      concatMap(target => {
        this.toast.updateProgress(toastId, `Reviewing Lessons: ${current}/${total} — "${target.title}"…`, current, total);
        return options.reviewOne(target.id).pipe(
          map(() => ({ success: true, title: target.title, error: null as string | null })),
          catchError((err: { error?: { error?: string } }) =>
            of({ success: false, title: target.title, error: err.error?.error ?? 'failed' })),
          tap(() => {
            current++;
            this.toast.updateProgress(toastId, `Reviewing Lessons: ${current}/${total}…`, current, total);
          }),
        );
      }),
      toArray(),
    ).subscribe(results => {
      this.running.set(false);
      this.toast.dismiss(toastId);
      const succeeded = results.filter(r => r.success).length;
      const failed = results.length - succeeded;
      if (failed > 0) {
        this.toast.warning(
          `Reviewed ${succeeded} of ${results.length} Lesson(s) — ${failed} failed: ` +
          results.filter(r => !r.success).map(r => r.title + ' (' + r.error + ')').join('; '));
      } else {
        this.toast.success(`Reviewed ${succeeded} of ${results.length} Lesson(s).`);
      }
      options.onDone?.();
    });
  }
}
