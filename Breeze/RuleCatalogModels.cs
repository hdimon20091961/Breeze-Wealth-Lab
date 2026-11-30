namespace BreezeVL;

internal sealed record EmaStateParameters(double AtrpMaxPercent, double[] Breadths, int ConfirmationBars);

internal sealed record BreezeRuleActivation(
    string Mode,
    int? DurationBars,
    int[] DurationCandidates,
    string Retrigger,
    string Cancellation,
    string Status);

internal sealed record BreezeRuleEntry(
    int Number,
    string Id,
    string NameRu,
    string NameCode,
    string Family,
    string Kind,
    string ImplementedFormula,
    string ImplementedFormulaRu,
    double SoftWeight,
    double StandardWeight,
    double HardWeight,
    bool TorchEnabled,
    double TorchWeightThresholdPp,
    string TorchWeightStatus,
    BreezeRuleActivation TorchActivation,
    string TorchNote,
    string Source,
    string SourceStart,
    string SourceEnd,
    string Meaning,
    string ProposedDefinition,
    string Lifecycle,
    string Unresolved)
{
    public bool IsActiveInBreeze => SoftWeight != 0.0 || StandardWeight != 0.0 || HardWeight != 0.0;
    public int DisplayDirection { get; init; } = 1;
    public EmaStateParameters? Parameters { get; init; }
}

internal sealed record BreezeRuleSet(
    string SchemaVersion,
    string CatalogVersion,
    string Status,
    string Source,
    IReadOnlyList<BreezeRuleEntry> Rules)
{
    public IReadOnlyList<BreezeRuleEntry> AdditionalStates { get; init; } = [];
    public IReadOnlyList<BreezeRuleEntry> AllRules => Rules.Concat(AdditionalStates).ToArray();
    public BreezeRuleEntry ById(string id) =>
        AllRules.First(rule => string.Equals(rule.Id, id, StringComparison.Ordinal));

    public double[] BreezeWeights(int profile)
    {
        if (profile is < 0 or > 2)
            throw new ArgumentOutOfRangeException(nameof(profile));
        return Rules.Select(rule => profile switch
        {
            0 => rule.SoftWeight,
            1 => rule.StandardWeight,
            _ => rule.HardWeight
        }).ToArray();
    }
}
