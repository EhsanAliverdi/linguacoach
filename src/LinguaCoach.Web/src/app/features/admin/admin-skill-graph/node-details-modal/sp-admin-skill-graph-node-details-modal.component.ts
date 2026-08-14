import { Component, EventEmitter, Input, OnChanges, Output, SimpleChanges } from '@angular/core';
import { CommonModule } from '@angular/common';
import { RouterLink } from '@angular/router';
import { AdminApiService } from '../../../../core/services/admin.api.service';
import { SkillGraphNodeDetail } from '../../../../core/models/admin.models';
import {
  SpAdminBadgeComponent,
  SpAdminButtonComponent,
  SpAdminHelpIconComponent,
  SpAdminLoadingStateComponent,
  SpAdminErrorStateComponent,
  SpAdminModalComponent,
  SpAdminTaxonomyBadgeComponent,
} from '../../../../design-system/admin';

/**
 * 2026-08-12 — "What is this Lesson linked to" (Lesson list + Lesson detail) needed the same node
 * data as the Skill Graph page's context-menu "Details" panel, but as a modal (not a slide-over —
 * a deliberate correction from the slide-over pattern for this lesson-triggered entry point) and
 * scoped to node-only information: the Lesson section is dropped entirely (every caller here IS
 * already on a Lesson's own page/row — showing "Lesson: <the same Lesson>" back is pure noise),
 * and so is the node's own free-text Description — in practice it's routinely authored as the
 * lesson-style explanatory paragraph itself (2026-08-12 correction: this looked identical to
 * "Lesson content" to an admin even though it technically lives on the node row, so it's out too).
 * What's left is genuinely node-only: key, review/CEFR/skill, provenance, hierarchy, prerequisites/
 * unlocks, linked modules. Kept as a separate component from
 * SpAdminSkillGraphNodeDetailsComponent (the Skill Graph page's own slide-over) rather than adding
 * a mode flag to it — the two have different chrome (modal vs. slide-over) and different content
 * (no Lesson section here), and forcing one template to branch on both would be harder to read
 * than two small components sharing nothing but the same GET call.
 *
 * Every field carries a `sp-admin-help-icon` into the central help-content map (see
 * LinguaCoach.Api/HelpContent/help-content.json, keys under `admin.skillGraph.node.*`) — this
 * panel surfaces fields (CEFR provenance, node type, routing eligibility) that have no other
 * admin-facing explanation of what they mean or what they actually gate.
 */
@Component({
  selector: 'sp-admin-skill-graph-node-details-modal',
  standalone: true,
  imports: [
    CommonModule, RouterLink, SpAdminBadgeComponent, SpAdminButtonComponent,
    SpAdminHelpIconComponent, SpAdminLoadingStateComponent, SpAdminErrorStateComponent, SpAdminModalComponent,
    SpAdminTaxonomyBadgeComponent,
  ],
  template: `
    <sp-admin-modal [open]="open" title="Skill Graph node" [subtitle]="item?.title ?? ''" size="lg" (closed)="closed.emit()">
      @if (loading) {
        <sp-admin-loading-state message="Loading node" />
      } @else if (error) {
        <sp-admin-error-state title="Could not load this node" [message]="error" />
      } @else if (item) {
        @let n = item;
        <div class="sp-sgndm-row">
          <sp-admin-badge [tone]="reviewStatusTone(n.reviewStatus)" appearance="soft" size="sm">{{ n.reviewStatus }}</sp-admin-badge>
          <sp-admin-taxonomy-badge type="cefr" [value]="n.cefrLevel" showEmptyDash />
          @if (n.skill) { <sp-admin-taxonomy-badge type="skill" [value]="n.skill" /> } @else { <span class="sp-sgndm-muted">container (no single skill)</span> }
          @if (n.subskill) { <sp-admin-taxonomy-badge type="subskill" [value]="n.subskill" [skill]="n.skill" /> }
          <sp-admin-help-icon key="admin.skillGraph.node.reviewStatus" title="Review status &amp; CEFR level / skill" />
        </div>
        <p class="sp-sgndm-key">{{ n.key }}</p>

        <div class="sp-sgndm-section">
          <div class="sp-sgndm-section-title">
            CEFR provenance
            <sp-admin-help-icon key="admin.skillGraph.node.cefrProvenance" title="CEFR provenance" />
          </div>
          <div class="sp-sgndm-row">
            <sp-admin-badge [tone]="confidenceTone(n.cefrConfidence)" appearance="soft" size="sm">{{ n.cefrConfidence }}</sp-admin-badge>
            @if (n.cefrSource) { <span class="sp-sgndm-muted">source: {{ n.cefrSource }}</span> }
          </div>
          <div class="sp-sgndm-row sp-sgndm-mt">
            <span class="sp-sgndm-muted">Node type:</span>
            <sp-admin-badge tone="neutral" appearance="outline" size="sm">{{ n.nodeType ?? 'Unclassified' }}</sp-admin-badge>
            <sp-admin-help-icon key="admin.skillGraph.node.nodeType" title="Node type" />
            <span class="sp-sgndm-muted">Routing eligible:</span>
            <sp-admin-badge [tone]="n.routingEligible ? 'success' : 'neutral'" appearance="outline" size="sm">{{ n.routingEligible ? 'Yes' : 'No' }}</sp-admin-badge>
            <sp-admin-help-icon key="admin.skillGraph.node.routingEligible" title="Routing eligible" />
          </div>
        </div>

        @if (n.parent || n.children.length > 0) {
          <div class="sp-sgndm-section">
            <div class="sp-sgndm-section-title">
              Hierarchy
              <sp-admin-help-icon key="admin.skillGraph.node.hierarchy" title="Hierarchy" />
            </div>
            @if (n.parent; as parent) {
              <p class="sp-sgndm-muted">Leaf under <a [routerLink]="['/admin/skill-graph/nodes', parent.id]">{{ parent.title }}</a></p>
            }
            @if (n.children.length > 0) {
              <p class="sp-sgndm-muted">{{ n.children.length }} child node(s)</p>
              <ul class="sp-sgndm-list">
                @for (c of n.children; track c.id) {
                  <li><a [routerLink]="['/admin/skill-graph/nodes', c.id]">{{ c.title }}</a></li>
                }
              </ul>
            }
          </div>
        }

        <div class="sp-sgndm-section">
          <div class="sp-sgndm-section-title">
            Prerequisites ({{ n.prerequisites.length }})
            <sp-admin-help-icon key="admin.skillGraph.node.prerequisites" title="Prerequisites" />
          </div>
          @if (n.prerequisites.length === 0) {
            <p class="sp-sgndm-muted">None.</p>
          } @else {
            <ul class="sp-sgndm-list">
              @for (p of n.prerequisites; track p.id) { <li><a [routerLink]="['/admin/skill-graph/nodes', p.id]">{{ p.title }}</a></li> }
            </ul>
          }
        </div>

        <div class="sp-sgndm-section">
          <div class="sp-sgndm-section-title">
            Unlocks ({{ n.dependents.length }})
            <sp-admin-help-icon key="admin.skillGraph.node.unlocks" title="Unlocks" />
          </div>
          @if (n.dependents.length === 0) {
            <p class="sp-sgndm-muted">None.</p>
          } @else {
            <ul class="sp-sgndm-list">
              @for (d of n.dependents; track d.id) { <li><a [routerLink]="['/admin/skill-graph/nodes', d.id]">{{ d.title }}</a></li> }
            </ul>
          }
        </div>

        @if (n.linkedModules.length > 0) {
          <div class="sp-sgndm-section">
            <div class="sp-sgndm-section-title">
              Linked modules ({{ n.linkedModules.length }})
              <sp-admin-help-icon key="admin.skillGraph.node.linkedModules" title="Linked modules" />
            </div>
            <ul class="sp-sgndm-list">
              @for (m of n.linkedModules; track m.id) { <li>{{ m.title }}</li> }
            </ul>
          </div>
        }
      }

      <div slot="footer">
        <sp-admin-button variant="neutral" appearance="outline" (clicked)="closed.emit()">Close</sp-admin-button>
        @if (item) {
          <sp-admin-button variant="primary" appearance="outline" (clicked)="edit.emit(item.id)">Edit</sp-admin-button>
          <sp-admin-button variant="primary" (clicked)="view.emit(item.id)">Open full page</sp-admin-button>
        }
      </div>
    </sp-admin-modal>
  `,
  styles: [`
    .sp-sgndm-row { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
    .sp-sgndm-mt { margin-top: 6px; }
    .sp-sgndm-muted { font-size: 12px; color: var(--sp-admin-text-muted, #64748B); }
    .sp-sgndm-key { font-size: 11px; font-family: monospace; color: var(--sp-admin-text-muted, #64748B); margin: 4px 0 16px; }
    .sp-sgndm-section { margin-top: 18px; padding-top: 14px; border-top: 1px solid var(--sp-admin-border-subtle, #F4F2FC); }
    .sp-sgndm-section-title { display: flex; align-items: center; gap: 6px; font-size: 11px; font-weight: 700; text-transform: uppercase; letter-spacing: .02em; color: var(--sp-admin-text-muted, #64748B); margin-bottom: 6px; }
    .sp-sgndm-list { list-style: none; margin: 0; padding: 0; font-size: 13px; display: flex; flex-direction: column; gap: 4px; }
  `],
})
export class SpAdminSkillGraphNodeDetailsModalComponent implements OnChanges {
  @Input() open = false;
  @Input() nodeId: string | null = null;
  @Output() closed = new EventEmitter<void>();
  @Output() view = new EventEmitter<string>();
  @Output() edit = new EventEmitter<string>();

  item: SkillGraphNodeDetail | null = null;
  loading = false;
  error = '';

  constructor(private readonly api: AdminApiService) {}

  ngOnChanges(changes: SimpleChanges): void {
    if ((changes['open'] || changes['nodeId']) && this.open && this.nodeId) {
      this.load(this.nodeId);
    }
    if (changes['open'] && !this.open) {
      this.item = null;
      this.error = '';
    }
  }

  private load(id: string): void {
    this.loading = true;
    this.error = '';
    this.item = null;
    this.api.getSkillGraphNode(id).subscribe({
      next: n => { this.item = n; this.loading = false; },
      error: err => { this.error = err?.error?.error ?? 'Could not load this node.'; this.loading = false; },
    });
  }

  reviewStatusTone(status: string): 'success' | 'warning' | 'danger' | 'neutral' {
    switch (status) {
      case 'Approved': return 'success';
      case 'PendingReview': return 'warning';
      case 'Rejected': return 'danger';
      default: return 'neutral';
    }
  }

  confidenceTone(confidence: string): 'success' | 'warning' | 'danger' | 'neutral' {
    switch (confidence) {
      case 'Attested':
      case 'Curated':
        return 'success';
      case 'Fallback':
        return 'warning';
      case 'Inherited':
        return 'neutral';
      default:
        return 'danger';
    }
  }
}
