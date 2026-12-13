using GravirGlyph.Api.Glyphs;
using GravirGlyph.Api.Puzzles;

namespace GravirGlyph.Api.Scoring;

public static class AltitudeCalculator
{
    public const int CurrentVersion = 1;
    public const double MinGlyphDecay = 0.4;

    public static double GlyphDecayForAttempt(int attemptIndex) =>
        Math.Max(MinGlyphDecay, Math.Pow(0.8, attemptIndex));

    /// <summary>
    /// Computes monotonic altitude (0..1000 m) from pre-summit glyph checks and answer evaluations.
    /// Matches the client preview formula 1-to-1 while remaining strictly server-authoritative.
    /// </summary>
    public static int Compute(
        int slotCount,
        IReadOnlyList<IReadOnlyList<SlotFeedback>> preSummitGlyphChecks,
        IReadOnlyList<AnswerEvaluation> answers)
    {
        if (slotCount <= 0) return 0;

        var perSlot = 400.0 / slotCount;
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
            var attemptPotential = 600.0 * Math.Pow(0.85, wrongCount);
            bestWordMetres = Math.Max(bestWordMetres, attemptPotential * closeness);
            wrongCount++;
        }

        var preSummitAltitude = (int)Math.Floor(glyphMetres + bestWordMetres);

        if (solved)
        {
            var unclaimedCount = slotCount - claimed.Count;
            var nextDecay = GlyphDecayForAttempt(preSummitGlyphChecks.Count);
            var totalGlyphMetres = glyphMetres + unclaimedCount * perSlot * nextDecay;
            var summitMetres = 600.0 * Math.Pow(0.85, wrongCount);
            return Math.Max(preSummitAltitude, (int)Math.Floor(totalGlyphMetres + summitMetres));
        }

        return preSummitAltitude;
    }
}
