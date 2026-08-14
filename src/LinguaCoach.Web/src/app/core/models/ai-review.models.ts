/**
 * 2026-08-13 — shared AI Review shapes, extracted so Exercise's and Module's own AI Review UI
 * (detail pages, audit pages, list-page issue icons) can reuse the same finding/result shape and
 * normalizer Lesson's AI Review already established, instead of each hand-rolling a duplicate.
 * `LessonAiReviewFinding`/`LessonAiReviewResult` in admin-lesson.models.ts are left untouched
 * (avoid unrelated churn on Lesson's existing call sites) — they structurally match these.
 */
export interface AiReviewFinding {
  category: 'Content' | 'Media' | 'Structure' | 'Style' | 'Pedagogy';
  severity: 'Critical' | 'Warning' | 'Suggestion';
  summary: string;
  detail: string | null;
}

export interface AiReviewResult {
  verdict: 'Pass' | 'NeedsWork' | 'Fail';
  findings: AiReviewFinding[];
  provider: string;
  model: string | null;
  reviewedAtUtc: string;
}

/** Mirrors admin-lesson-detail.component.ts's own copy — see that file's doc comment for why
 *  either casing must be accepted (a real bug, fixed 2026-08-10: findings saved before that fix
 *  were PascalCase). Applies equally to Exercise/Module findings, same persistence path. */
export function normalizeAiReviewFinding(raw: Record<string, unknown>): AiReviewFinding {
  const get = (camel: string, pascal: string) => (raw[camel] ?? raw[pascal]) as string | undefined;
  return {
    category: (get('category', 'Category') ?? 'Content') as AiReviewFinding['category'],
    severity: (get('severity', 'Severity') ?? 'Suggestion') as AiReviewFinding['severity'],
    summary: get('summary', 'Summary') ?? '',
    detail: get('detail', 'Detail') ?? null,
  };
}

export function aiReviewFindings(findingsJson: string | null | undefined): AiReviewFinding[] {
  if (!findingsJson) return [];
  try {
    return (JSON.parse(findingsJson) as Record<string, unknown>[]).map(normalizeAiReviewFinding);
  } catch {
    return [];
  }
}

export function aiReviewHasIssues(verdict: string | null | undefined, findingsJson: string | null | undefined): boolean {
  return !!verdict && verdict !== 'Pass' && aiReviewFindings(findingsJson).length > 0;
}

/** "AI Review: NeedsWork (2 issues)" header + one "[Severity · Category] summary" line per
 *  finding, \n-joined — same format as Lessons list's native `title` tooltip. */
export function aiReviewTooltip(verdict: string | null | undefined, findingsJson: string | null | undefined): string {
  const findings = aiReviewFindings(findingsJson);
  const header = `AI Review: ${verdict} (${findings.length} issue${findings.length === 1 ? '' : 's'})`;
  return [header, ...findings.map(f => `[${f.severity} · ${f.category}] ${f.summary}`)].join('\n');
}

export function aiReviewVerdictTone(verdict: string): 'success' | 'warning' | 'danger' {
  return verdict === 'Pass' ? 'success' : verdict === 'Fail' ? 'danger' : 'warning';
}

export function aiReviewSeverityTone(severity: string): 'danger' | 'warning' | 'neutral' {
  return severity === 'Critical' ? 'danger' : severity === 'Warning' ? 'warning' : 'neutral';
}
