using Catalog = BreezeHoldPosition.Strategies.EventCatalogParameters;
using System.IO;
using System.Reflection;
using System.Text.Json;
using BreezeRules2;

namespace BreezeVL;

internal sealed record Rules2ProfileThreshold(double Entry, double Exit);

internal sealed record Rules2Configuration(
    BreezeRuleSet RuleSet,
    ScoreWeights Weights,
    FeatureSettings FeatureSettings,
    PullbackResumeSettings PullbackResumeSettings,
    LowBreadthNewLowSettings LowBreadthNewLowSettings,
    UnconfirmedStressSettings UnconfirmedStressSettings,
    BreadthVelocitySettings BreadthVelocitySettings,
    EmaFanTrendSettings EmaFanTrendSettings,
    RecoveryAsymmetrySettings RecoveryAsymmetrySettings,
    VolumeConfirmationSettings VolumeConfirmationSettings,
    IReadOnlyDictionary<string, Rules2ProfileThreshold> Profiles)
{
    public Rules2ProfileThreshold Profile(int profile) => profile switch
    {
        0 => Profiles["soft"],
        2 => Profiles["hard"],
        _ => Profiles["standard"]
    };
}

/// <summary>
/// Loads the complete Rules2 contract. Algorithms remain compiled, while every
/// accepted weight, threshold, lookback and trading profile comes from JSON.
/// </summary>
internal static class Rules2RuleCatalog
{
    public const string FileName = "BreezeRules2.json";
    private static readonly Lazy<Rules2Configuration> CurrentLazy = new(LoadCore);
    public static Rules2Configuration Current => CurrentLazy.Value;

    private static Rules2Configuration LoadCore()
    {
        Assembly assembly = typeof(Rules2RuleCatalog).Assembly;
        string directory = Path.GetDirectoryName(assembly.Location) ?? AppContext.BaseDirectory;
        string externalPath = Path.Combine(directory, FileName);
        using Stream stream = File.Exists(externalPath)
            ? File.OpenRead(externalPath)
            : OpenEmbedded(assembly, externalPath);
        using JsonDocument document = JsonDocument.Parse(stream);
        JsonElement root = document.RootElement;
        Catalog.ValidateOperationalWeights("Rules2");

        string schema = RequiredString(root, "schema_version");
        string catalog = RequiredString(root, "catalog_version");
        string status = RequiredString(root, "status");
        JsonElement descriptions = root.GetProperty("detector_descriptions_ru");
        JsonElement[] items = root.GetProperty("rules").EnumerateArray().ToArray();
        string[] expected = ["H01", "H02", "H03", "H04", "H05", "H06", "F01", "F02", "F03", "F04", "EMA"];
        if (items.Length != expected.Length)
            throw new InvalidDataException($"{FileName}: expected {expected.Length} Rules2 factors, found {items.Length}.");

        var rules = new List<BreezeRuleEntry>(items.Length);
        var parameters = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        for (int index = 0; index < items.Length; index++)
        {
            JsonElement item = items[index];
            string id = RequiredString(item, "id");
            if (id != expected[index] || item.GetProperty("number").GetInt32() != index + 1)
                throw new InvalidDataException($"{FileName}: factor order/identity mismatch at position {index + 1}.");
            JsonElement names = item.GetProperty("names");
            JsonElement classification = item.GetProperty("classification");
            JsonElement detector = item.GetProperty("detector");
            JsonElement weights = item.GetProperty("breeze").GetProperty("weights");
            JsonElement torch = item.GetProperty("torchsharp");
            JsonElement activation = torch.GetProperty("activation");
            JsonElement documentation = item.GetProperty("documentation");
            JsonElement sourceTime = documentation.GetProperty("source_time");
            string formula = RequiredString(detector, "implemented_formula");
            string formulaRu = RequiredString(Catalog.Entry(id), "definition");
            double soft = Finite(weights, "soft", id);
            double standard = Finite(weights, "standard", id);
            double hard = Finite(weights, "hard", id);
            if (soft != standard || standard != hard)
                throw new InvalidDataException($"{FileName}: frozen Rules2 weight differs between profiles for {id}.");
            if (!string.Equals(RequiredString(detector, "calculation_status"), "implemented", StringComparison.Ordinal))
                throw new InvalidDataException($"{FileName}: {id} is not marked implemented.");
            if (RequiredString(detector, "parameter_ref") != "Rules2." + id)
                throw new InvalidDataException($"{FileName}: invalid parameter reference for {id}.");
            parameters.Add(id, Catalog.Section("Rules2").GetProperty(id));

            rules.Add(new BreezeRuleEntry(
                index + 1, id, RequiredString(names, "ru"), RequiredString(names, "code"),
                RequiredString(classification, "family"), RequiredString(classification, "kind"),
                formula, formulaRu, soft, standard, hard,
                torch.GetProperty("enabled").GetBoolean(), Finite(torch, "weight_threshold_pp", id),
                RequiredString(torch, "weight_status"),
                new BreezeRuleActivation(RequiredString(activation, "mode"), NullableInt(activation, "duration_bars"),
                    activation.GetProperty("duration_candidates").EnumerateArray().Select(v => v.GetInt32()).ToArray(),
                    RequiredString(activation, "retrigger"), RequiredString(activation, "cancellation"),
                    RequiredString(activation, "status")),
                OptionalString(torch, "note"), RequiredString(documentation, "source"),
                OptionalString(sourceTime, "start"), OptionalString(sourceTime, "end"),
                RequiredString(documentation, "meaning"), RequiredString(documentation, "proposed_definition"),
                RequiredString(documentation, "lifecycle"), OptionalString(documentation, "unresolved"))
            { DisplayDirection = detector.GetProperty("display_direction").GetInt32() });
        }

        if (rules.Select(r => r.Id).Distinct(StringComparer.Ordinal).Count() != rules.Count)
            throw new InvalidDataException($"{FileName}: duplicate factor IDs.");
        JsonElement[] additional = root.GetProperty("additional_states").EnumerateArray().ToArray();
        if (additional.Length != 0)
            throw new InvalidDataException($"{FileName}: Rules2 additional_states must currently be empty.");

        JsonElement P(string id) => parameters[id];
        var feature = new FeatureSettings(
            D(P("H01"), "saturation_threshold"), I(P("H01"), "rising_breadths"),
            I(P("H02"), "watch_sessions"), I(P("H02"), "falling_breadths"),
            I(P("H04"), "short_lookback"), I(P("H04"), "long_lookback"),
            D(P("H04"), "b50_level"), D(P("H04"), "b200_level"),
            D(P("H04"), "minimum_b50_decline"), D(P("H04"), "minimum_b200_increase"),
            D(P("H01"), "minimum_bullish_body_fraction"));
        var h03 = new PullbackResumeSettings(I(P("H03"), "hold_sessions"), I(P("H03"), "slope_lookback"),
            D(P("H03"), "minimum_slope_tr"), D(P("H03"), "cross_margin_fraction"),
            D(P("H03"), "ema50_tolerance_fraction"), B(P("H03"), "require_bull_order"));
        var h06 = new LowBreadthNewLowSettings(I(P("H06"), "price_lookback"), D(P("H06"), "breadth_upper_level"),
            D(P("H06"), "participant_tolerance_steps"), D(P("H06"), "extra_tolerance_points"),
            D(P("H06"), "minimum_price_break_fraction"));
        var h05 = new UnconfirmedStressSettings(I(P("H05"), "minimum_age_sessions"), D(P("H05"), "rsi_upper_level"),
            D(P("H05"), "ema20_margin_fraction"), D(P("H05"), "minimum_front_spread_pct"), I(P("H05"), "minimum_m1_days"));
        var f01 = new BreadthVelocitySettings(I(P("F01"), "lookback_sessions"), D(P("F01"), "speed_scale_points_per_session"),
            I(P("F01"), "minimum_agreement_count"), D(P("F01"), "maximum_velocity_spread"), D(P("F01"), "minimum_mean_absolute_speed"));
        var f02 = new EmaFanTrendSettings(I(P("F02"), "slope_lookback_sessions"), D(P("F02"), "strength_scale"),
            D(P("F02"), "slope_multiplier"), I(P("F02"), "minimum_agreement_count"), D(P("F02"), "minimum_strength"));
        var f03 = new RecoveryAsymmetrySettings(D(P("F03"), "minimum_drawdown_fraction"), D(P("F03"), "minimum_recovery_fraction"),
            I(P("F03"), "minimum_fall_age"), I(P("F03"), "maximum_recovery_age"), D(P("F03"), "asymmetry_scale"),
            I(P("F03"), "peak_lookback_sessions"));
        var f04 = new VolumeConfirmationSettings(I(P("F04"), "median_lookback_sessions"), D(P("F04"), "volume_ratio_cap"),
            D(P("F04"), "minimum_price_move_atr"), D(P("F04"), "feature_scale"), D(P("F04"), "minimum_volume_ratio"));
        feature.Validate(); h03.Validate(); h06.Validate(); h05.Validate(); f01.Validate(); f02.Validate(); f03.Validate(); f04.Validate();

        double W(string id) => rules.Single(r => r.Id == id).StandardWeight;
        JsonElement scoring = root.GetProperty("scoring");
        double rawBias = D(scoring, "raw_bias"), rawScale = D(scoring, "raw_scale");
        if (!(rawScale > 0)) throw new InvalidDataException("Rules2 raw_scale must be positive.");
        var scoreWeights = new ScoreWeights(EarlyTurn: W("H01"), Failure: W("H02"), Resilience: W("H04"), EmaContext: W("EMA"),
            PullbackResume: W("H03"), LowBreadthNewLow: W("H06"), UnconfirmedStress: W("H05"),
            BreadthVelocity: W("F01"), EmaFanTrend: W("F02"), RecoveryAsymmetry: W("F03"),
            VolumeConfirmation: W("F04"), RawBias: rawBias, RawScale: rawScale);

        if (RequiredString(scoring, "normalization") != "reachable_raw_range_to_0_100" ||
            RequiredString(scoring, "weights_source") != "rules[].breeze.weights")
            throw new InvalidDataException($"{FileName}: unsupported scoring contract.");
        JsonElement profileJson = scoring.GetProperty("profiles");
        var profiles = new Dictionary<string, Rules2ProfileThreshold>(StringComparer.Ordinal);
        foreach (string name in new[] { "soft", "standard", "hard" })
        {
            JsonElement p = profileJson.GetProperty(name);
            double entry = Finite(p, "entry", name), exit = Finite(p, "exit", name);
            if (entry is < 0 or > 100 || exit is < 0 or > 100)
                throw new InvalidDataException($"{FileName}: profile {name} thresholds must be within 0..100.");
            profiles.Add(name, new(entry, exit));
        }

        var set = new BreezeRuleSet(schema, catalog, status, FileName, rules) { AdditionalStates = [] };
        return new(set, scoreWeights, feature, h03, h06, h05, f01, f02, f03, f04, profiles);
    }

    private static Stream OpenEmbedded(Assembly assembly, string externalPath)
    {
        string? name = assembly.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(FileName, StringComparison.OrdinalIgnoreCase));
        return name is null
            ? throw new FileNotFoundException($"{FileName} was not found beside Breeze.dll and no embedded fallback exists.", externalPath)
            : assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"Embedded resource {name} cannot be opened.");
    }

    private static string RequiredString(JsonElement parent, string name) =>
        parent.GetProperty(name).GetString() is { Length: > 0 } value ? value : throw new InvalidDataException($"{FileName}: {name} is empty.");
    private static string OptionalString(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement value) ? value.GetString() ?? string.Empty : string.Empty;
    private static int? NullableInt(JsonElement parent, string name) =>
        parent.GetProperty(name).ValueKind == JsonValueKind.Null ? null : parent.GetProperty(name).GetInt32();
    private static double Finite(JsonElement parent, string name, string id)
    {
        double value = parent.GetProperty(name).GetDouble();
        return double.IsFinite(value) ? value : throw new InvalidDataException($"{FileName}: {id}.{name} is not finite.");
    }
    private static double D(JsonElement parent, string name) => Finite(parent, name, name);
    private static int I(JsonElement parent, string name) => parent.GetProperty(name).GetInt32();
    private static bool B(JsonElement parent, string name) => parent.GetProperty(name).GetBoolean();
}
