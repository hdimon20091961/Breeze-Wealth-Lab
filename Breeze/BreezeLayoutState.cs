using System.IO;
using System.Text.Json;

namespace BreezeVL;

internal sealed class BreezeLayoutState
{
    public int Version { get; set; } = 1;
    public string SelectedScoreModel { get; set; } = "Rules1";
    public int SelectedMainTabIndex { get; set; }
    public int SelectedAllBreezeTabIndex { get; set; }
    public bool OverviewEma { get; set; }
    public bool OverviewFull { get; set; } = true;
    public bool OverviewSp50 { get; set; }
    public bool OverviewSp100 { get; set; }
    public bool OverviewSp200 { get; set; }
    public bool OverviewNasdaq100 { get; set; }
    public bool OverviewLogBreadth { get; set; }
    public bool OverviewAtrp { get; set; } = true;
    public int TitanicPersistentDays { get; set; } = TitanicSyndromeCalculator.PersistentDays;
    public bool TitanicShowActive { get; set; } = true;
    public bool TitanicShowPersistent { get; set; } = true;
    public bool TitanicShowHold { get; set; } = true;
    public bool TitanicShowNewHigh { get; set; } = true;
    public bool TitanicShowNewLow { get; set; } = true;
    public bool TitanicShowValue { get; set; } = true;
    public bool ZweigShowHold { get; set; } = true;
    public bool ZweigWorkingMode { get; set; }
    public double Sp500RecoverySliderThreshold { get; set; } = Sp500Recovery.Three;
    public bool StockDrawdownsShowEma { get; set; }
    public int StockDrawdownsPeak { get; set; } = Sp500StockDrawdowns.Settings.Default.PeakSessions;
    public int StockDrawdownsDepth { get; set; } = Sp500StockDrawdowns.Settings.Default.DrawdownDepth;
    public int StockDrawdownsEntry { get; set; } = Sp500StockDrawdowns.Settings.Default.EntryLevel;
    public bool StockDrawdownsConfirm { get; set; } = Sp500StockDrawdowns.Settings.Default.Confirm;
    public bool StockDrawdownsUseTop { get; set; } = Sp500StockDrawdowns.Settings.Default.UseTop;
    public int StockDrawdownsTop { get; set; } = Sp500StockDrawdowns.Settings.Default.TopLevel;
    public bool StockDrawdownsUseLow { get; set; } = Sp500StockDrawdowns.Settings.Default.UseLow;
    public int StockDrawdownsLow { get; set; } = Sp500StockDrawdowns.Settings.Default.LowLevel;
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
    public double TitanicAnalysisRatio { get; set; } = 0.25;
    public double ZweigAnalysisRatio { get; set; } = 0.25;
    public double NasdaqRepairPriceShare { get; set; } = 0.58;
    public double NasdaqRepairIssuesShare { get; set; } = 0.21;
    public double NasdaqRepairAnalysisRatio { get; set; } = 0.25;
    public bool NasdaqRepairShowSpy { get; set; } = true;
    public bool NasdaqRepairShowQqq { get; set; }
    public bool NasdaqRepairShowEma { get; set; }
    public bool NasdaqRepairUseFirst70 { get; set; } = true;
    public bool VxnReversalShowSpy { get; set; }
    public bool VxnReversalShowQqq { get; set; } = true;
    public bool VxnReversalShowEma { get; set; }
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
