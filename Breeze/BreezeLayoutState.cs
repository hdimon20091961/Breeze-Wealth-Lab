using System.IO;
using System.Text.Json;

namespace BreezeVL;

internal sealed class BreezeLayoutState
{
    public int Version { get; set; } = 1;
    public string SelectedScoreModel { get; set; } = "Rules1";
    public int ScoreProfile { get; set; } = 1;
    public bool[] TradingCollapsed { get; set; } = new bool[4];
    public bool TradingShowGpuZz1 { get; set; } = true;
    public bool TradingShowGpuZz2 { get; set; } = true;
    public bool TradingShowGpuZz3 { get; set; } = true;
    public bool TradingShowTorchZz1 { get; set; } = true;
    public bool TradingShowTorchZz2 { get; set; } = true;
    public bool TradingShowTorchZz1Jordan { get; set; } = true;
    public bool TradingShowTorchZz2Jordan { get; set; } = true;
    public bool TradingShowEncogZz1 { get; set; } = true;
    public bool TradingShowEncogZz2 { get; set; } = true;
    public bool TradingShowEma { get; set; }
    public double FuzzyAnalysisRatio { get; set; } = 0.25;
    public double TradingAnalysisRatio { get; set; } = 0.25;
    public double TradingPriceBoundary { get; set; } = 0.52;
    public double TradingEnsembleBoundary { get; set; } = 0.63;
    public double TradingDecileBoundary { get; set; } = 0.91;
    public double OverviewCombinedRatio { get; set; } = 2.0 / 3.0;
    public double OverviewFullLeftRatio { get; set; } = 0.50;
    public double OverviewFullTopRatio { get; set; } = 0.50;
    public double ContangoLeftRatio { get; set; } = 0.50;
    public double ContangoTopRatio { get; set; } = 2.0 / 3.0;
    public double TitanicTopRatio { get; set; } = 0.68;
    public double ZweigTopRatio { get; set; } = 0.68;
    public double NasdaqRepairPriceShare { get; set; } = 0.58;
    public double NasdaqRepairIssuesShare { get; set; } = 0.21;
    public double NasdaqRepairAnalysisRatio { get; set; } = 0.25;
    public bool NasdaqRepairShowSpy { get; set; } = true;
    public bool NasdaqRepairShowQqq { get; set; }
    public bool NasdaqRepairShowEma { get; set; }
    public bool NasdaqRepairUseFirst70 { get; set; } = true;
    public string NasdaqRepairMode { get; set; } = "Repair";
    public double StockDrawdownsPriceShare { get; set; } = 0.58;
    public double StockDrawdownsAnalysisRatio { get; set; } = 0.25;
    public double SentimentTopRatio { get; set; } = 2.0 / 3.0;
    public double MarketSetupAnalysisRatio { get; set; } = 0.42;
    public double MarketSetupTopRatio { get; set; } = 2.0 / 3.0;
    public double MarketSetupIndicatorsRatio { get; set; } = 0.62;
    public double MarketSetupIndicatorsShare { get; set; } = 0.30;
    public double MarketSetupRulesShare { get; set; } = 0.325;
}

internal static class BreezeLayoutStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    internal static string? FilePathOverride { get; set; }

    public static string FilePath => FilePathOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "WealthLab8",
        "BreezeLayout.json");

    public static bool TryLoad(out BreezeLayoutState state)
    {
        state = new BreezeLayoutState();
        try
        {
            if (!File.Exists(FilePath))
                return false;
            BreezeLayoutState? loaded = JsonSerializer.Deserialize<BreezeLayoutState>(
                File.ReadAllText(FilePath), JsonOptions);
            if (loaded is null || loaded.Version != 1)
                return false;
            state = loaded;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TrySave(BreezeLayoutState state)
    {
        try
        {
            string? directory = Path.GetDirectoryName(FilePath);
            if (string.IsNullOrWhiteSpace(directory))
                return false;
            Directory.CreateDirectory(directory);
            string temporaryPath = FilePath + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(state, JsonOptions));
            File.Move(temporaryPath, FilePath, true);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
