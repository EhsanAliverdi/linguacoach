using LinguaCoach.Domain.Entities;
using LinguaCoach.Persistence.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace LinguaCoach.Persistence;

public sealed class LinguaCoachDbContext : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>
{
    public LinguaCoachDbContext(DbContextOptions<LinguaCoachDbContext> options) : base(options) { }

    public DbSet<Language> Languages => Set<Language>();
    public DbSet<LanguagePair> LanguagePairs => Set<LanguagePair>();
    public DbSet<CareerProfile> CareerProfiles => Set<CareerProfile>();
    public DbSet<StudentProfile> StudentProfiles => Set<StudentProfile>();
    public DbSet<AiPrompt> AiPrompts => Set<AiPrompt>();
    public DbSet<AiUsageLog> AiUsageLogs => Set<AiUsageLog>();
    public DbSet<AiProviderConfig> AiProviderConfigs => Set<AiProviderConfig>();
    public DbSet<AiConfigCategory> AiConfigCategories => Set<AiConfigCategory>();
    public DbSet<AiProviderCredential> AiProviderCredentials => Set<AiProviderCredential>();
    public DbSet<GeneratedMediaAsset> GeneratedMediaAssets => Set<GeneratedMediaAsset>();
    public DbSet<LessonPronunciationVideo> LessonPronunciationVideos => Set<LessonPronunciationVideo>();
    public DbSet<VocabularyEntry> VocabularyEntries => Set<VocabularyEntry>();
    public DbSet<CurriculumWordList> CurriculumWordLists => Set<CurriculumWordList>();
    public DbSet<UserLearningSummary> UserLearningSummaries => Set<UserLearningSummary>();
    public DbSet<StudentSkillProfile> StudentSkillProfiles => Set<StudentSkillProfile>();
    public DbSet<SpeakingScenario> SpeakingScenarios => Set<SpeakingScenario>();
    public DbSet<SpeakingSession> SpeakingSessions => Set<SpeakingSession>();
    public DbSet<SpeakingTurn> SpeakingTurns => Set<SpeakingTurn>();
    public DbSet<WritingScenario> WritingScenarios => Set<WritingScenario>();
    public DbSet<LessonVocabularyLog> LessonVocabularyLogs => Set<LessonVocabularyLog>();
    public DbSet<LearningPath> LearningPaths => Set<LearningPath>();
    public DbSet<LearningModule> LearningModules => Set<LearningModule>();
    public DbSet<LearningActivity> LearningActivities => Set<LearningActivity>();
    public DbSet<ActivityAttempt> ActivityAttempts => Set<ActivityAttempt>();
    public DbSet<StudentVocabularyItem> StudentVocabularyItems => Set<StudentVocabularyItem>();
    public DbSet<PlacementAssessment> PlacementAssessments => Set<PlacementAssessment>();
    public DbSet<LearningSession> LearningSessions => Set<LearningSession>();
    public DbSet<SessionExercise> SessionExercises => Set<SessionExercise>();
    public DbSet<ExercisePatternDefinition> ExercisePatterns => Set<ExercisePatternDefinition>();
    public DbSet<ExerciseTypeDefinition> ExerciseTypeDefinitions => Set<ExerciseTypeDefinition>();
    public DbSet<AudioAsset> AudioAssets => Set<AudioAsset>();
    public DbSet<LessonGenerationSettings> LessonGenerationSettings => Set<LessonGenerationSettings>();
    public DbSet<RuntimeSettingOverride> RuntimeSettingOverrides => Set<RuntimeSettingOverride>();
    public DbSet<StudentResetLog> StudentResetLogs => Set<StudentResetLog>();
    public DbSet<GenerationBatch> GenerationBatches => Set<GenerationBatch>();
    public DbSet<GenerationJobItem> GenerationJobItems => Set<GenerationJobItem>();
    public DbSet<GenerationValidationFailure> GenerationValidationFailures => Set<GenerationValidationFailure>();
    public DbSet<StudentLearningEvent> StudentLearningEvents => Set<StudentLearningEvent>();

    // T47 — Onboarding v2
    public DbSet<StudentFlowTemplate> StudentFlowTemplates => Set<StudentFlowTemplate>();
    public DbSet<StudentFlowTemplateVersion> StudentFlowTemplateVersions => Set<StudentFlowTemplateVersion>();
    public DbSet<StudentFlowSubmission> StudentFlowSubmissions => Set<StudentFlowSubmission>();

    // Phase 10K — Curriculum syllabus foundation
    // CurriculumObjective retired in Adaptive Curriculum Sprint 7 — replaced by SkillGraphNode.
    public DbSet<CefrResourceSource> CefrResourceSources => Set<CefrResourceSource>();
    public DbSet<CefrDescriptor> CefrDescriptors => Set<CefrDescriptor>();

    // Phase I0 — physical Resource Bank consolidation. Replaces CefrVocabularyEntry/
    // CefrGrammarProfileEntry/CefrReadingReference/CefrReadingPassage (dropped this phase).
    public DbSet<ResourceBankItem> ResourceBankItems => Set<ResourceBankItem>();

    // Phase B — Repetition/novelty foundation (real content-usage history)
    public DbSet<StudentActivityUsageLog> StudentActivityUsageLogs => Set<StudentActivityUsageLog>();

    // Phase B2 — Activity feedback / repeat policy / calibration signals
    public DbSet<ActivityFeedbackSignal> ActivityFeedbackSignals => Set<ActivityFeedbackSignal>();

    // Phase 12D — Learning Plan orchestrator
    public DbSet<StudentLearningPlan> StudentLearningPlans => Set<StudentLearningPlan>();
    public DbSet<StudentLearningPlanObjective> StudentLearningPlanObjectives => Set<StudentLearningPlanObjective>();

    // Phase 13A — Adaptive Placement Engine
    public DbSet<PlacementAssessmentItem> PlacementAssessmentItems => Set<PlacementAssessmentItem>();
    public DbSet<PlacementSkillResult> PlacementSkillResults => Set<PlacementSkillResult>();

    // Phase 20I-4 — Admin-configurable placement item bank
    public DbSet<PlacementItemDefinition> PlacementItemDefinitions => Set<PlacementItemDefinition>();

    // Phase 10R — Usage governance, token tracking & quota enforcement
    public DbSet<FeatureDefinition> FeatureDefinitions => Set<FeatureDefinition>();
    public DbSet<UsagePolicy> UsagePolicies => Set<UsagePolicy>();
    public DbSet<UsagePolicyRule> UsagePolicyRules => Set<UsagePolicyRule>();
    public DbSet<StudentPolicyAssignment> StudentPolicyAssignments => Set<StudentPolicyAssignment>();
    public DbSet<UsageEvent> UsageEvents => Set<UsageEvent>();
    public DbSet<StudentUsageDaily> StudentUsageDaily => Set<StudentUsageDaily>();
    public DbSet<AdminAuditLog> AdminAuditLogs => Set<AdminAuditLog>();
    public DbSet<AiModelPricingOverride> AiModelPricingOverrides => Set<AiModelPricingOverride>();

    // Phase 10Auth-F — Auth event audit log
    public DbSet<AuthSecurityEvent> AuthSecurityEvents => Set<AuthSecurityEvent>();

    // Phase 10Auth-F-4 — Refresh tokens / session management
    public DbSet<UserRefreshToken> UserRefreshTokens => Set<UserRefreshToken>();

    // Phase 16F — Speaking evaluation foundation
    public DbSet<SpeakingEvaluation> SpeakingEvaluations => Set<SpeakingEvaluation>();
    // Phase 16I — Speaking evaluation mastery signal integration
    public DbSet<SpeakingEvaluationAppliedSignal> SpeakingEvaluationAppliedSignals => Set<SpeakingEvaluationAppliedSignal>();

    // Phase 17A — Writing evaluation foundation
    public DbSet<WritingEvaluation> WritingEvaluations => Set<WritingEvaluation>();
    // Phase 17C — Writing evaluation mastery signal integration
    public DbSet<WritingEvaluationAppliedSignal> WritingEvaluationAppliedSignals => Set<WritingEvaluationAppliedSignal>();

    // Phase E1 — English resource import staging (source → run → raw record → candidate)
    public DbSet<ResourceImportRun> ResourceImportRuns => Set<ResourceImportRun>();
    public DbSet<ResourceRawRecord> ResourceRawRecords => Set<ResourceRawRecord>();
    public DbSet<ResourceCandidate> ResourceCandidates => Set<ResourceCandidate>();

    // Phase 4 — large-scale AI import packages (package → asset inventory → sample-driven Import
    // Profile → deterministic full-package processing, feeding the ResourceImportRun pipeline above)
    public DbSet<ImportPackage> ImportPackages => Set<ImportPackage>();
    public DbSet<ImportAsset> ImportAssets => Set<ImportAsset>();
    public DbSet<ImportCandidateAssetLink> ImportCandidateAssetLinks => Set<ImportCandidateAssetLink>();
    public DbSet<ImportProfile> ImportProfiles => Set<ImportProfile>();

    // Phase 4.4 — durable, retry-safe billable-operation ledger (STT scope for this phase)
    public DbSet<ImportSttOperation> ImportSttOperations => Set<ImportSttOperation>();

    // Phase 4.4B — immutable, append-only audit trail of admin-approved cost ceiling increases
    public DbSet<ImportCostCeilingAmendment> ImportCostCeilingAmendments => Set<ImportCostCeilingAmendment>();

    // Phase 4.4D — durable, retry-safe billable-operation ledger (AI candidate-enrichment scope)
    public DbSet<ImportAiEnrichmentOperation> ImportAiEnrichmentOperations => Set<ImportAiEnrichmentOperation>();

    // Phase 4.7 — resumable, chunked-upload session lifecycle for large Import Package archives
    public DbSet<ImportUploadSession> ImportUploadSessions => Set<ImportUploadSession>();
    public DbSet<ImportUploadSessionPart> ImportUploadSessionParts => Set<ImportUploadSessionPart>();

    // Phase H3 — Lesson foundation (reviewable teaching/explanation blocks generated from
    // published Resource Bank rows; the "Learn" half of a future Module)
    public DbSet<Lesson> Lessons => Set<Lesson>();
    public DbSet<LessonResourceLink> LessonResourceLinks => Set<LessonResourceLink>();

    // Phase H4 — Activity foundation (reviewable, editable practice task designs generated from
    // published Resource Bank rows or a Lesson; the "Practice" half of a future Module)
    public DbSet<Exercise> Exercises => Set<Exercise>();
    public DbSet<ExerciseResourceLink> ExerciseResourceLinks => Set<ExerciseResourceLink>();

    // Phase H5 — Module foundation (reusable, reviewable learning units combining
    // Lessons + Exercises + a module-level feedback plan; not wired into any
    // runtime path — see Module's doc comment for the distinction from LearningModule)
    public DbSet<Module> Modules => Set<Module>();
    public DbSet<ModuleLessonLink> ModuleLessonLinks => Set<ModuleLessonLink>();
    public DbSet<ModuleExerciseLink> ModuleExerciseLinks => Set<ModuleExerciseLink>();

    // Adaptive Curriculum Sprint 1 — skill/prerequisite graph (AI-drafted, admin-batch-approved),
    // replacement for CurriculumObjective (retired in Sprint 7). See
    // docs/architecture/adaptive-curriculum-skill-graph.md.
    public DbSet<SkillGraphNode> SkillGraphNodes => Set<SkillGraphNode>();
    public DbSet<SkillGraphPrerequisiteEdge> SkillGraphPrerequisiteEdges => Set<SkillGraphPrerequisiteEdge>();

    // Adaptive Curriculum Sprint 2 — Module-to-node coverage (AI re-tagged, auto-applied). See
    // docs/architecture/adaptive-curriculum-skill-graph.md. Still additive — Today/Practice Gym
    // selection does not consume this yet.
    public DbSet<ModuleSkillGraphNodeLink> ModuleSkillGraphNodeLinks => Set<ModuleSkillGraphNodeLink>();

    // Adaptive Curriculum Sprint 3 — per-student weighted goal vector (explicit + implicit blend).
    // See docs/architecture/adaptive-curriculum-skill-graph.md. Still additive — Today/Practice Gym
    // selection does not consume this yet.
    public DbSet<StudentGoalWeight> StudentGoalWeights => Set<StudentGoalWeight>();

    // Phase H6 (renamed I4 Pass 3) — Today Plan Module Pipeline (additive bookkeeping: which
    // Module, if any, the deterministic selector chose for a student on a given date)
    public DbSet<StudentTodayPlanModuleAssignment> StudentTodayPlanModuleAssignments => Set<StudentTodayPlanModuleAssignment>();

    // Phase H7 — Practice Gym Module Pipeline (additive bookkeeping: which Module, if
    // any, the deterministic selector suggested to a student)
    public DbSet<StudentPracticeGymModuleAssignment> StudentPracticeGymModuleAssignments => Set<StudentPracticeGymModuleAssignment>();

    // Phase H10 — Exercise Runtime Launch Path / Attempt Bridge (traceability: which
    // Module/Exercise/Lesson a materialized LearningActivity came from)
    public DbSet<StudentExerciseLaunch> StudentExerciseLaunches => Set<StudentExerciseLaunch>();

    // Phase 10W — Enterprise notification platform
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<NotificationOutboxItem> NotificationOutboxItems => Set<NotificationOutboxItem>();
    public DbSet<NotificationTemplate> NotificationTemplates => Set<NotificationTemplate>();
    public DbSet<NotificationPreference> NotificationPreferences => Set<NotificationPreference>();
    public DbSet<NotificationChannelConfig> NotificationChannelConfigs => Set<NotificationChannelConfig>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(LinguaCoachDbContext).Assembly);

        if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
        {
            modelBuilder.Entity<LearningPath>()
                .Property<uint>("xmin")
                .HasColumnName("xmin")
                .HasColumnType("xid")
                .ValueGeneratedOnAddOrUpdate()
                .IsConcurrencyToken();
        }
    }
}
