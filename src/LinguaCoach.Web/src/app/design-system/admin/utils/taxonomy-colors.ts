/**
 * 2026-08-12 — single source of truth for CEFR level / Skill / Subskill color-coding across the
 * ENTIRE admin app. User-mandated rule (persisted to memory as a standing design rule, not just
 * this page): every CEFR level must render in the SAME two colors everywhere it appears — A1/A2 in
 * a green pair (A1 lighter, A2 darker), B1/B2 in a purple pair (B1 lighter, B2 darker), C1/C2 in an
 * orange pair (C1 lighter, C2 darker). Skill gets its own distinct hue per skill (10 known skills,
 * CurriculumSkillConstants.All); Subskill intentionally reuses its parent Skill's hue (not a new
 * color per subskill — there are too many subskills to hand-curate, and a subskill visually
 * "belonging" to its skill's color reads better than an arbitrary 11th+ hue) rendered as a lighter/
 * outline tint of the same color.
 *
 * Use via <sp-admin-taxonomy-badge type="cefr|skill|subskill" [value]="..." /> — do not
 * hand-roll new color logic per page; every admin page showing a CEFR level/Skill/Subskill must
 * import this component so the color stays consistent across the whole app, per the standing rule.
 */

export interface TaxonomyColor {
  bg: string;
  text: string;
}

const CEFR_LEVEL_COLORS: Record<string, TaxonomyColor> = {
  A1: { bg: '#E3FBEA', text: '#15803D' }, // light green
  A2: { bg: '#BBF0CE', text: '#0F6B36' }, // darker green
  B1: { bg: '#F2E9FF', text: '#9333EA' }, // light purple
  B2: { bg: '#E0C3FF', text: '#6B21A8' }, // darker purple
  C1: { bg: '#FFF1DC', text: '#C2650B' }, // light orange
  C2: { bg: '#FCDCAE', text: '#92400E' }, // darker orange
};

const CEFR_FALLBACK: TaxonomyColor = { bg: '#F6F4FB', text: '#8B85A0' };

/** 10 known skills (CurriculumSkillConstants.All) — one distinct hue each, deliberately kept out
 *  of the green/purple/orange families CEFR levels own, so a CEFR badge and a Skill badge sitting
 *  next to each other never look like they're using the same color system. */
const SKILL_COLORS: Record<string, TaxonomyColor> = {
  writing: { bg: '#FEF3C7', text: '#B45309' }, // amber
  reading: { bg: '#CCFBF1', text: '#0F766E' }, // teal
  listening: { bg: '#CFFAFE', text: '#0E7490' }, // cyan
  speaking: { bg: '#FFE4E6', text: '#BE123C' }, // rose
  vocabulary: { bg: '#DBEAFE', text: '#1D4ED8' }, // blue
  grammar: { bg: '#E0E7FF', text: '#4338CA' }, // indigo
  pronunciation: { bg: '#FAE8FF', text: '#A21CAF' }, // fuchsia
  fluency: { bg: '#ECFCCB', text: '#4D7C0F' }, // lime
  confidence: { bg: '#E2E8F0', text: '#475569' }, // slate
  collocation: { bg: '#F0E6D8', text: '#6B4A2B' }, // brown
};

const SKILL_FALLBACK: TaxonomyColor = { bg: '#F6F4FB', text: '#8B85A0' };

export function cefrLevelColor(level: string | null | undefined): TaxonomyColor {
  if (!level) return CEFR_FALLBACK;
  return CEFR_LEVEL_COLORS[level.toUpperCase()] ?? CEFR_FALLBACK;
}

export function skillColor(skill: string | null | undefined): TaxonomyColor {
  if (!skill) return SKILL_FALLBACK;
  return SKILL_COLORS[skill.toLowerCase()] ?? SKILL_FALLBACK;
}

/** Subskill reuses its parent skill's color family — same hue, same lookup. Kept as its own
 *  named function (rather than callers reusing skillColor directly) so the "subskill = its
 *  skill's color" rule is documented at the call site and can change independently later. */
export function subskillColor(skill: string | null | undefined): TaxonomyColor {
  return skillColor(skill);
}
