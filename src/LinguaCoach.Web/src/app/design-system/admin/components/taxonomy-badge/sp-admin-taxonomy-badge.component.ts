import { Component, Input, booleanAttribute } from '@angular/core';
import { CommonModule } from '@angular/common';
import { cefrLevelColor, skillColor, subskillColor } from '../../utils/taxonomy-colors';

export type SpAdminTaxonomyBadgeType = 'cefr' | 'skill' | 'subskill';

/**
 * App-wide CEFR level / Skill / Subskill badge — the ONE place that renders these three fields
 * with color, everywhere in the admin app (Lesson/Exercise/Module/Skill Graph/Resource Bank
 * lists+details, etc.). Backed by ../../utils/taxonomy-colors.ts, which holds the actual color
 * rule (a standing design decision, not page-specific) — see that file's doc comment.
 *
 * Usage:
 *   <sp-admin-taxonomy-badge type="cefr" [value]="d.cefrLevel" />
 *   <sp-admin-taxonomy-badge type="skill" [value]="d.skill" />
 *   <sp-admin-taxonomy-badge type="subskill" [value]="d.subskill" [skill]="d.skill" />
 * `skill` is required for type="subskill" (a subskill has no color of its own — it borrows its
 * parent skill's hue, see subskillColor's doc comment) and ignored otherwise.
 */
@Component({
  selector: 'sp-admin-taxonomy-badge',
  standalone: true,
  imports: [CommonModule],
  template: `
    @if (value) {
      <span class="sp-adm-taxbadge" [class.sp-adm-taxbadge-outline]="type === 'subskill'" [ngStyle]="styles">
        {{ value }}
      </span>
    } @else if (showEmptyDash) {
      <span class="sp-adm-taxbadge-empty">—</span>
    }
  `,
  styles: [`
    .sp-adm-taxbadge {
      display: inline-flex;
      align-items: center;
      white-space: nowrap;
      border-radius: 99px;
      padding: 3px 10px;
      font-size: 11.5px;
      line-height: 1.4;
      font-weight: 700;
    }
    .sp-adm-taxbadge-outline {
      background: transparent !important;
      box-shadow: 0 0 0 1px currentColor inset;
    }
    .sp-adm-taxbadge-empty {
      color: var(--sp-admin-text-muted, #8B85A0);
      font-size: 13px;
    }
  `],
})
export class SpAdminTaxonomyBadgeComponent {
  @Input({ required: true }) type!: SpAdminTaxonomyBadgeType;
  @Input() value: string | null | undefined = null;
  /** Only used when type="subskill" — the parent skill whose color this subskill badge borrows. */
  @Input() skill: string | null | undefined = null;
  /** Renders a muted "—" instead of nothing when `value` is empty — off by default so badges used
   *  inline (e.g. next to other content) don't force layout for a value that's simply absent. */
  @Input({ transform: booleanAttribute }) showEmptyDash = false;

  get styles(): Record<string, string> {
    const color =
      this.type === 'cefr' ? cefrLevelColor(this.value)
      : this.type === 'subskill' ? subskillColor(this.skill)
      : skillColor(this.value);
    return { background: color.bg, color: color.text };
  }
}
