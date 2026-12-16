using GravirGlyph.Api.Glyphs;
using GravirGlyph.Api.Puzzles;

namespace GravirGlyph.Api.Scoring;

public static class AltitudeCalculator
{
    public const int LegacyVersion = 1;
    public const int CurrentVersion = 2;
    public const double MinGlyphDecay = 0.4;
    public const int BasePeakAltitude = 1000;
    public const int ExtraAltitudePerSyllable = 50;
    public const int MaxExtraAltitude = 150;

    public const long EffortTimeThresholdMs = 15_000;
    public const int EffortTimeBonus = 100;
    public const int EffortPerAttemptBonus = 50;
    public const int EffortMaxAttempts = 3;

    public const int FreeListens = 2;
    public const int ListenPenaltyStep = 8;
    public const int MaxListenPenalty = 80;

    public const long FreeSolveTimeMs = 10_000;
    public const long TimePenaltyStepMs = 3_000;
    public const int MaxTimePenalty = 60;

    /// <summary>
    /// Dynamic mountain peak altitude based on puzzle syllable complexity:
    /// 3 or fewer syllables = 1000 m, +50 m per extra syllable up to 1150 m.
    /// Legacy scoring_version = 1 sessions always use a flat 1000 m peak.
    /// </summary>
    public static int MaxAltitudeForSlots(int slotCount, int scoringVersion = CurrentVersion)
    {
        if (scoringVersion <= LegacyVersion)
            return BasePeakAltitude;

        var extra = Math.Clamp(slotCount - 3, 0, MaxExtraAltitude / ExtraAltitudePerSyllable);
        return BasePeakAltitude + extra * ExtraAltitudePerSyllable;
    }

    public static double GlyphDecayForAttempt(int attemptIndex) =>
        Math.Max(MinGlyphDecay, Math.Pow(0.8, attemptIndex));

    /// <summary>
    /// Canonical signature for a glyph submission so duplicate junk checks don't farm the effort floor.
    /// </summary>
    public static string GlyphInputSignature(IReadOnlyList<SlotInput> slots) =>
        string.Join("|", slots.Select(s => $"{s.Onset ?? ""}/{s.Nucleus ?? ""}/{s.Coda ?? ""}"));

    /// <summary>
    /// Effort floor so players who genuinely try (and later give up) don't walk away with 0 m.
    /// Only distinct attempts (unique wrong guesses + unique glyph inputs) count toward the floor.
    /// - Immediate give-up (&lt;15s with &lt;2 distinct attempts) =&gt; 0 m.
    /// - Spending &gt;=15s =&gt; +100 m.
    /// - Each distinct guess or glyph check =&gt; +50 m (up to 3 attempts = +150 m).
    /// Maximum effort floor = 250 m.
    /// </summary>
    public static int ComputeEffortFloor(long elapsedMs, int distinctAttempts)
    {
        var safeAttempts = Math.Max(0, distinctAttempts);
        var hasTimeEffort = elapsedMs >= EffortTimeThresholdMs;

        // Giving up immediately (<15s) after a single quick attempt stays 0 m.
        if (!hasTimeEffort && safeAttempts < 2)
            return 0;

        var timeBonus = hasTimeEffort ? EffortTimeBonus : 0;
        var attemptBonus = Math.Min(EffortMaxAttempts, safeAttempts) * EffortPerAttemptBonus;
        return timeBonus + attemptBonus;
    }

    /// <summary>
    /// Computes monotonic altitude (0..MaxAltitudeForSlots m) from pre-summit glyph checks,
    /// answer evaluations, elapsed session time, and listen count.
    /// Attempts, glyph checks, answers, and elapsed time are server-authoritative;
    /// listen count is client-reported (honor-system).
    /// Honors <paramref name="scoringVersion"/> so in-progress v1 sessions keep v1 math.
    /// </summary>
    public static int Compute(
        int slotCount,
        IReadOnlyList<IReadOnlyList<SlotFeedback>> preSummitGlyphChecks,
        IReadOnlyList<AnswerEvaluation> answers,
        long elapsedMs = 0,
        int listens = 0,
        int? totalGlyphChecksOverride = null,
        int? distinctAttemptsOverride = null,
        int scoringVersion = CurrentVersion)
    {
        if (slotCount <= 0) return 0;

        var isLegacy = scoringVersion <= LegacyVersion;
        var peak = MaxAltitudeForSlots(slotCount, scoringVersion);
        var glyphPool = peak * 0.40;
        var answerPool = peak * 0.60;
        var perSlot = glyphPool / slotCount;
        var glyphMetres = 0.0;
        var claimed = new HashSet<int>();

        for (var attemptIdx = 0; attemptIdx < preSummitGlyphChecks.Count; attemptIdx++)
        {
            var decay = GlyphDecayForAttempt(attemptIdx);
            foreach (var fb in preSummitGlyphChecks[attemptIdx])
            {
                if (fb.Solved && claimed.Add(fb.Index))
                    glyphMetres += perSlot * decay;
            }
        }

        var bestWordMetres = 0.0;
        var wrongCount = 0;
        var solved = false;

        foreach (var attempt in answers)
        {
            if (attempt.Solved)
            {
                solved = true;
                break;
            }

            var targetWords = Math.Max(1, attempt.TargetWordCount > 0 ? attempt.TargetWordCount : attempt.Words.Count);
            var exact = 0;
            var present = 0;
            foreach (var w in attempt.Words)
            {
                if (w.Status == "exact") exact++;
                else if (w.Status == "present") present++;
            }

            var closeness = Math.Min(0.9, (exact + 0.45 * present) / targetWords);
            var attemptPotential = answerPool * Math.Pow(0.85, wrongCount);
            bestWordMetres = Math.Max(bestWordMetres, attemptPotential * closeness);
            wrongCount++;
        }

        var effectiveGlyphChecks = Math.Max(preSummitGlyphChecks.Count, totalGlyphChecksOverride ?? 0);
        var distinctAttempts = distinctAttemptsOverride ?? (wrongCount + effectiveGlyphChecks);
        var effortFloor = isLegacy ? 0 : ComputeEffortFloor(elapsedMs, distinctAttempts);
        var rawPreSummit = (int)Math.Floor(glyphMetres + bestWordMetres);
        var preSummitAltitude = isLegacy
            ? rawPreSummit
            : Math.Min(peak - 100, Math.Max(effortFloor, rawPreSummit));

        if (solved)
        {
            var unclaimedCount = slotCount - claimed.Count;
            var nextDecay = GlyphDecayForAttempt(effectiveGlyphChecks);
            var totalGlyphMetres = glyphMetres + unclaimedCount * perSlot * nextDecay;
            var summitMetres = answerPool * Math.Pow(0.85, wrongCount);

            if (isLegacy)
                return Math.Max(preSummitAltitude, (int)Math.Floor(totalGlyphMetres + summitMetres));

            var listenPenalty = Math.Min(MaxListenPenalty, Math.Max(0, listens - FreeListens) * ListenPenaltyStep);
            var timePenalty = elapsedMs > FreeSolveTimeMs
                ? (int)Math.Min(MaxTimePenalty, (elapsedMs - FreeSolveTimeMs) / TimePenaltyStepMs)
                : 0;

            var dynamicSummit = (int)Math.Floor(totalGlyphMetres + summitMetres) - listenPenalty - timePenalty;
            return Math.Clamp(Math.Max(preSummitAltitude, dynamicSummit), effortFloor, peak);
        }

        return preSummitAltitude;
    }
}
