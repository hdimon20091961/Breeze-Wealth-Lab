using Catalog = BreezeHoldPosition.Strategies.EventCatalogParameters;
using System.Globalization;
using BreezeRules2;

namespace BreezeVL;

/// <summary>Exact, dated factors used by the frozen Rules2 score.</summary>
internal static class Rules2MarketCatalog
{
    internal static readonly BreezeMarketCatalogSet Current = Build();

    internal static IReadOnlyDictionary<string, double> Values(FeatureRow row) =>
        new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["H01"] = row.EarlyTurn, ["H02"] = row.Failure,
            ["H03"] = row.PullbackResume, ["H04"] = row.Resilience,
            ["H05"] = row.UnconfirmedStress, ["H06"] = row.LowBreadthNewLow,
            ["F01"] = row.BreadthVelocity, ["F02"] = row.EmaFanTrend,
            ["F03"] = row.RecoveryAsymmetry, ["F04"] = row.VolumeConfirmation,
            ["EMA"] = row.EmaContext
        };

    internal static string Describe(BreezeMarketEntry entry)
    {
        BreezeRuleEntry rule = entry.RuntimeRule
            ?? throw new InvalidOperationException($"Rules2 factor {entry.Id} has no runtime detector.");
        string weight = rule.StandardWeight.ToString("+0.##;-0.##;0", CultureInfo.GetCultureInfo("ru-RU"));
        return $"Вес Rules2: {weight}. Профили Soft, Standard и Hard меняют пороги входа/выхода, но не этот вес.\n" +
               $"• Фактическое условие\n{rule.ImplementedFormulaRu}\n" +
               $"• Смысл\n{rule.Meaning}\n" +
               $"• Доступность\nЗначение рассчитывается тем же замороженным движком Rules2, который формирует оценку и целевую позицию. " +
               "Нет значения означает отсутствие исходных данных, а не нулевое срабатывание.\n" +
               $"• Источник\n{rule.Source}";
    }

    private static BreezeMarketCatalogSet Build()
    {
        BreezeRuleSet source = Rules2RuleCatalog.Current.RuleSet;
        using var emptyDocument = System.Text.Json.JsonDocument.Parse("{}");
        using var emptyArrayDocument = System.Text.Json.JsonDocument.Parse("[]");
        var entries = source.Rules.Select(rule => new BreezeMarketEntry(
            Catalog.Entry(rule.Id).GetProperty("number").GetInt32(), rule.Id, rule.NameRu, rule.Family, rule.Kind, rule.ImplementedFormulaRu,
            true, rule.StandardWeight != 0, rule,
            emptyDocument.RootElement.Clone(), emptyArrayDocument.RootElement.Clone(), emptyDocument.RootElement.Clone())).Concat(BreezeMarketCatalog.OperationalEntries("Rules2")).ToArray();
        return new(source.CatalogVersion, entries, entries.Length, entries.Count(item => item.AcceptedNonzero));
    }
}
