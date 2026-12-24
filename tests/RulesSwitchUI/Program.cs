using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BreezeVL;
using BreezeRules2;

internal static class Program
{
    const BindingFlags Private=BindingFlags.NonPublic|BindingFlags.Instance;
    [STAThread] static void Main(string[] args)
    {
        if (string.Equals(Environment.GetEnvironmentVariable("BREEZE_ONLY_CHANDELIER_TEST"), "1",
                StringComparison.Ordinal))
        {
            CheckChandelierSimulation();
            return;
        }
        AssemblyLoadContext.Default.Resolving += (_,name) =>
        {
            string file=Path.Combine(@"C:\Program Files\Quantacula, LLC\WealthLab 8",name.Name+".dll");
            return File.Exists(file)?AssemblyLoadContext.Default.LoadFromAssemblyPath(file):null;
        };
        string layoutDirectory=Path.GetFullPath(Path.Combine("tests","outputs","layout-tests"));
        Directory.CreateDirectory(layoutDirectory);
        string layoutPath=Path.Combine(layoutDirectory,"breeze-layout-"+Guid.NewGuid().ToString("N")+".json");
        BreezeLayoutStore.FilePathOverride=layoutPath;
        try
        {
            if (args.Contains("--stock-drawdowns"))
                CheckStockDrawdowns();
            else
                Run(Path.GetFullPath(args.ElementAtOrDefault(0)??"."));
        }
        finally
        {
            BreezeLayoutStore.FilePathOverride=null;
            if(File.Exists(layoutPath))File.Delete(layoutPath);
            if(File.Exists(layoutPath+".tmp"))File.Delete(layoutPath+".tmp");
        }
    }
    static void Set(object o,string name,object? v)=>o.GetType().GetField(name,Private)!.SetValue(o,v);
    static T Field<T>(object o,string name)=>(T)o.GetType().GetField(name,Private|BindingFlags.Public)!.GetValue(o)!;
    static object? Call(object o,string name,params object?[] args)=>o.GetType().GetMethod(name,Private)!.Invoke(o,args);
    static void Check(bool condition,string message){if(!condition)throw new Exception(message);}

    static void CheckStockDrawdowns()
    {
        var app = new Application();
        app.Resources["BlueBackground"] = Brushes.White;
        app.Resources["ContainerBackground"] = Brushes.White;
        var surface = new BreezeWindow();
        var tabs = Field<TabControl>(surface, "BreadthTabs");
        var inner = Field<TabControl>(surface, "AllBreezeTabs");
        string Header(object item) => ((TabItem)item).Header is TextBlock text
            ? text.Text : ((TabItem)item).Header.ToString()!;
        Check(tabs.Items.Cast<TabItem>().Select(Header).SequenceEqual(
            new[] { "Fuzzy map", "Trading Ensemble", "Contango", "All Breeze", "Sentiment", "Market Setup" }),
            "The main tabs must have the approved order.");
        Check(inner.Items.Cast<TabItem>().Select(Header).SequenceEqual(
            new[] { "S&P Breadths", "Titanic", "Zweig", "Nasdaq Repair", "VXN Reversal", "S&P 500 Stock Drawdowns", "S&P 500 Recovery" }),
            "All Breeze tabs must have the approved order.");
        var repair = Field<TabItem>(surface, "NasdaqRepairTab");
        var vxn = Field<TabItem>(surface, "_vxnReversalTab");
        var mode = Field<ComboBox>(surface, "NasdaqRepairMode");
        tabs.SelectedItem = Field<TabItem>(surface, "AllBreezeTab");
        surface.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() => { }));
        inner.SelectedItem = vxn;
        Check(vxn.Content is UIElement && repair.Content is null && mode.SelectedIndex == 1, "VXN page did not activate.");
        inner.SelectedItem = repair;
        Check(repair.Content is UIElement && vxn.Content is null && mode.SelectedIndex == 0, "Nasdaq Repair page did not restore.");

        var settings = Sp500StockDrawdowns.Settings.Default;
        var presets = Field<ComboBox>(surface, "StockDrawdownsPreset");
        Check(presets.Items.Count == 4, "Expected four drawdowns presets.");
        presets.SelectedIndex = 3;
        Check((int)Field<ComboBox>(surface, "StockDrawdownsPeak").SelectedItem == 48 &&
              (int)Field<ComboBox>(surface, "StockDrawdownsDepth").SelectedItem == 20 &&
              (int)Field<ComboBox>(surface, "StockDrawdownsEntry").SelectedItem == 40 &&
              Field<CheckBox>(surface, "StockDrawdownsConfirm").IsChecked == false &&
              Field<CheckBox>(surface, "StockDrawdownsUseTop").IsChecked == false &&
              Field<CheckBox>(surface, "StockDrawdownsUseLow").IsChecked == false,
            "Sentiment Trader 20%/40% preset did not apply.");
        presets.SelectedIndex = 0;
        Check((int)Field<ComboBox>(surface, "StockDrawdownsEntry").SelectedItem == 60 &&
              Field<CheckBox>(surface, "StockDrawdownsConfirm").IsChecked == true,
            "Wealth-Lab Optimization preset did not restore.");
        var fixture = new WealthLab.Core.BarHistory("FIXTURE", WealthLab.Core.HistoryScale.Daily);
        var fixtureDates = Enumerable.Range(0, 51).Select(i => new DateTime(2026, 1, 1).AddDays(i)).ToArray();
        for (int i = 0; i < fixtureDates.Length; i++)
        {
            double close = i < 48 ? 100 : 94;
            fixture.Add(fixtureDates[i], close, close, close, close, 1);
        }
        var fixtureSource = new Sp500StockDrawdowns.Source(new[] { fixture },
            new Dictionary<string, WealthLab.Core.DateRange[]>(), fixtureDates[0], fixtureDates[^1]);
        var eventResult = typeof(BreezeWindow).GetMethod("CalculateStockPresets", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, new object[] { fixtureSource, new Dictionary<DateTime, Sp500StockDrawdowns.Counts>(), fixtureDates });
        Set(surface, "_stockPresetResult", eventResult);
        foreach (DateTime date in fixtureDates[48..50])
        {
            string message = (string)Call(surface, "BuildStockDrawdownsWarning", date)!;
            Check(message.Contains("Sentiment Trader 5%/85%") && message.Contains("85%") &&
                  !message.Contains("Исследовательский вес"), "Drawdowns warning must show the signal and execution dates with the threshold.");
        }
        Check(Call(surface, "BuildStockDrawdownsWarning", fixtureDates[50]) is null,
            "Drawdowns warning must end after the entry date.");
        Check(settings == new Sp500StockDrawdowns.Settings(48, 6, 60, true, true, 99, true, 17) &&
              Sp500StockDrawdowns.DefaultPoints(3) == 0 && Sp500StockDrawdowns.DefaultPoints(2) == 0 &&
              Sp500StockDrawdowns.DefaultPoints(1) == 0, "Drawdowns defaults or neutral Rules 1 contribution changed.");
        DateTime[] sessions = Enumerable.Range(0, 60).Select(offset => new DateTime(2026, 1, 1).AddDays(offset)).ToArray();
        var counts = sessions.ToDictionary(date => date, _ => new Sp500StockDrawdowns.Counts(500, 60, 400));
        counts[sessions[0]] = new(500, 61, 300);
        counts[sessions[1]] = new(500, 58, 301);
        var days = Sp500StockDrawdowns.BuildDays(sessions, counts, settings);
        Check(days[sessions[1]].TargetLots == 0 && days[sessions[2]].TargetLots == 3 &&
              days[sessions[2]].Lots == 0 && days[sessions[3]].Lots == 3 &&
              days[sessions[19]].Lots == 2 && days[sessions[35]].Lots == 1 &&
              days[sessions[51]].Lots == 0, "Confirmation or stepped next-open position timing is wrong.");
        counts[sessions[20]] = new(500, 20, 496);
        counts[sessions[25]] = new(500, 100, 84);
        days = Sp500StockDrawdowns.BuildDays(sessions, counts, settings);
        Check(days[sessions[21]].Lots == 3 && days[sessions[21]].PositionEvent.StartsWith("Докупка") &&
              days[sessions[25]].TargetLots == 0 && days[sessions[26]].PositionEvent == "Выход LOW",
            "TOP must refill the position and LOW must close it on the next bar.");

        var price = new PriceSeries("SPY", sessions.Select((date, index) =>
            new PricePoint(date, 100 + index, 102 + index, 99 + index, 101 + index, 0)).ToArray());
        var chart = Field<NasdaqRepairChart>(surface, "StockDrawdownsChart");
        chart.Measure(new Size(960, 520));
        chart.Arrange(new Rect(0, 0, 960, 520));
        chart.SetStockDrawdowns(price, days, settings);
        chart.SetViewport(sessions[17], sessions[39]);
        chart.SetCursorDate(sessions[21]);
        chart.Refresh();
        var visibleDates = Field<IReadOnlyList<DateTime>>(chart, "_renderedDates");
        Check(visibleDates.SequenceEqual(sessions[17..40]) &&
              Field<System.Windows.Shapes.Line>(chart, "_cursorLine") is not null,
            "Drawdowns chart did not respect the shared viewport and cursor.");
        var plotLabels = Field<Canvas>(chart, "_canvas").Children.OfType<TextBlock>().Select(x => x.Text).ToArray();
        Check(plotLabels.Any(label => label.Contains("TOP 99%")) && plotLabels.Contains("SPY"),
            "Drawdowns chart did not render SPY and the configured thresholds.");
        Console.WriteLine("All Breeze navigation, Drawdowns defaults, next-open stages, TOP/LOW and chart synchronization passed.");
    }

    static void Run(string root)
    {
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        File.WriteAllText(BreezeLayoutStore.FilePath,"{\"Version\":1}");
        Check(BreezeLayoutStore.TryLoad(out BreezeLayoutState legacyLayout) &&
              legacyLayout.TradingShowGpuZz1 && legacyLayout.TradingShowGpuZz2 &&
              legacyLayout.TradingShowGpuZz3 && legacyLayout.TradingShowTorchZz1 &&
              legacyLayout.TradingShowTorchZz2 && legacyLayout.TradingShowTorchZz1Jordan &&
              legacyLayout.TradingShowTorchZz2Jordan && legacyLayout.TradingShowEncogZz1 &&
              legacyLayout.TradingShowEncogZz2 && !legacyLayout.TradingShowEma,
            "Legacy layout without Trading Ensemble selections must retain defaults");
        File.Delete(BreezeLayoutStore.FilePath);
        WealthLab.Core.DataSet DataSet(string name,string provider) => new() { Name=name, PreferredDataProviderName=provider };
        var spDefault=DataSet("S&P 500","WealthData");
        var nasdaqDefault=DataSet("NASDAQ 100","WealthData");
        Check(spDefault.QualifiedName=="S&P 500;WealthData","Wealth-Lab qualified identifier changed");
        var sources=new[]{DataSet("S&P 500","OtherProvider"),DataSet("S&P 500 Technology","WealthData"),spDefault,nasdaqDefault};
        Check(ReferenceEquals(DefaultDataSets.FindIndex(sources,"S&P 500"),spDefault),"S&P default/provider selection failed");
        Check(ReferenceEquals(DefaultDataSets.FindIndex(sources,"NASDAQ 100"),nasdaqDefault),"Nasdaq default selection failed");
        Check(DefaultDataSets.FindIndex(sources.Take(2),"S&P 500")==null,"Wrong provider/sector selected as default");
        var alias=DataSet("Nasdaq-100","WealthData");
        Check(ReferenceEquals(DefaultDataSets.FindIndex(new[]{alias},"NASDAQ 100"),alias),"Index punctuation prevented default selection");
        Check(DefaultDataSets.FindIndex(Array.Empty<WealthLab.Core.DataSet>(),"S&P 500")==null,"Empty source list must stay missing");
        Console.WriteLine("Default DataSets: real Wealth-Lab identifiers, provider, aliases and missing-source checks passed.");
        var app=new Application();
        app.Resources["BlueBackground"]=Brushes.White;
        app.Resources["ContainerBackground"]=Brushes.White;
        var surface=new BreezeWindow();
        var readinessSpy=new WealthLab.Core.BarHistory("SPY",WealthLab.Core.HistoryScale.Daily);
        var readinessHighs=new WealthLab.Core.BarHistory("$NASDAQ_NEWHI",WealthLab.Core.HistoryScale.Daily);
        var readinessLows=new WealthLab.Core.BarHistory("$NASDAQ_NEWLO",WealthLab.Core.HistoryScale.Daily);
        var readinessExternal=new WealthLab.Core.BarHistory("EXTERNAL",WealthLab.Core.HistoryScale.Daily);
        DateTime readinessFirst=new(2026,12,1),readinessSecond=new(2026,12,2);
        foreach(var history in new[]{readinessSpy,readinessHighs,readinessLows,readinessExternal})
            history.Add(readinessFirst,1,1,1,1,1);
        readinessSpy.Add(readinessSecond,1,1,1,1,1);
        readinessExternal.Add(readinessSecond,1,1,1,1,1);
        MethodInfo breadthFreshnessMethod=typeof(BreezeWindow).GetMethod(
            "EvaluateNasdaqBreadthFreshness",BindingFlags.NonPublic|BindingFlags.Static)!;
        object breadthFreshness=breadthFreshnessMethod.Invoke(null,[readinessSpy,readinessHighs,readinessLows])!;
        Check(!(bool)breadthFreshness.GetType().GetProperty("IsCurrent")!.GetValue(breadthFreshness)! &&
              ((string)breadthFreshness.GetType().GetProperty("Message")!.GetValue(breadthFreshness)!)
                  .Contains("Trading Ensemble и Contango не блокируются"),
            "Stale Nasdaq High/Low must produce a separate non-blocking breadth warning");
        MethodInfo tradingReadinessMethod=typeof(BreezeWindow).GetMethod(
            "EvaluateTradingInputReadiness",BindingFlags.NonPublic|BindingFlags.Static)!;
        var currentTradingInputs=new (string Name,WealthLab.Core.BarHistory History,int MaximumCalendarLagDays)[]
        {
            ("EXTERNAL",readinessExternal,0)
        };
        object tradingReadiness=tradingReadinessMethod.Invoke(null,[readinessSpy,currentTradingInputs])!;
        Check((bool)tradingReadiness.GetType().GetProperty("IsReady")!.GetValue(tradingReadiness)!,
            "Stale Nasdaq High/Low must not block otherwise-current Trading Ensemble inputs");
        Set(surface,"_nasdaqBreadthFreshness",breadthFreshness);
        Set(surface,"_nasdaqNewHighDates",new HashSet<DateTime>{readinessFirst});
        Set(surface,"_nasdaqNewLowDates",new HashSet<DateTime>{readinessFirst});
        Type readinessProgressType=typeof(BreezeWindow).Assembly.GetType("BreezeVL.BreadthProgressLevel")!;
        typeof(BreezeWindow).GetMethod("SetStatus",Private)!.Invoke(
            surface,["Models ready",Enum.Parse(readinessProgressType,"Normal")]);
        var readinessStatus=Field<TextBlock>(surface,"StatusText");
        var readinessToolTip=(ToolTip)readinessStatus.ToolTip;
        var readinessToolTipPanel=(StackPanel)readinessToolTip.Content;
        var redFreshnessText=(TextBlock)readinessToolTipPanel.Children[0];
        Check(redFreshnessText.Foreground?.ToString()==Brushes.Red.ToString() &&
              redFreshnessText.FontWeight==FontWeights.Bold &&
              redFreshnessText.Text.Contains("New Highs 2026-12-01") &&
              redFreshnessText.Text.Contains("New Lows 2026-12-01"),
            "The shared status tooltip must place stale Nasdaq inputs first in red bold text");
        Call(surface,"UpdateFuzzyDataFreshnessWarning",readinessSecond);
        var fuzzyFreshnessBorder=Field<Border>(surface,"FuzzyDataFreshnessWarningBorder");
        var fuzzyFreshnessText=Field<TextBlock>(surface,"FuzzyDataFreshnessWarningText");
        Check(fuzzyFreshnessBorder.Visibility==Visibility.Visible &&
              fuzzyFreshnessText.Foreground?.ToString()==new SolidColorBrush(Color.FromRgb(198,40,40)).ToString() &&
              fuzzyFreshnessText.Text.StartsWith("НЕПОЛНЫЕ ДАННЫЕ НА 2026-12-02") &&
              fuzzyFreshnessText.Text.Contains("нельзя полностью доверять"),
            "Phase Map must show a red date-specific warning above Rules1/Rules2 when breadth inputs are missing");
        Call(surface,"UpdateFuzzyDataFreshnessWarning",readinessFirst);
        Check(fuzzyFreshnessBorder.Visibility==Visibility.Collapsed,
            "Phase Map freshness warning must disappear on a date with complete Nasdaq inputs");
        readinessHighs.Add(readinessSecond,1,1,1,1,1);
        readinessLows.Add(readinessSecond,1,1,1,1,1);
        object currentBreadthFreshness=breadthFreshnessMethod.Invoke(
            null,[readinessSpy,readinessHighs,readinessLows])!;
        Set(surface,"_nasdaqBreadthFreshness",currentBreadthFreshness);
        Set(surface,"_nasdaqNewHighDates",new HashSet<DateTime>{readinessFirst,readinessSecond});
        Set(surface,"_nasdaqNewLowDates",new HashSet<DateTime>{readinessFirst,readinessSecond});
        Console.WriteLine("Nasdaq High/Low freshness is reported separately and does not block Trading Ensemble or Contango.");
        var dynamicVisibleBars=Field<TextBox>(surface,"VisibleBarsText");
        var dynamicPerformanceBars=Field<TextBlock>(surface,"TradingPerformanceBarsText");
        dynamicVisibleBars.Text="3017";
        double fourDigitWidth=dynamicVisibleBars.Width;
        Check(fourDigitWidth<60,"The four-digit visible-bars field was not narrowed");
        dynamicVisibleBars.Text="9999";
        Check(Math.Abs(dynamicVisibleBars.Width-fourDigitWidth)<0.01,
            "Equal digit counts must keep the same visible-bars width");
        dynamicVisibleBars.Text="10000";
        Check(dynamicVisibleBars.Width>fourDigitWidth,
            "The visible-bars field did not grow when a fifth digit appeared");
        dynamicVisibleBars.Text="48";
        dynamicPerformanceBars.Text="150";
        Call(surface,"UpdateNumericFieldWidths");
        Check(dynamicPerformanceBars.Width<42,
            "The three-digit performance-period field was not narrowed");
        // Offscreen preview: no Loaded/provider work, exports or user preference writes.
        Set(surface,"_scoreSelectionReady",false);
        Set(surface,"_tradingEnsembleCalculationStarted",true);
        Set(surface,"_initialCalculationStarted",true);
        string data=Path.Combine(root,"research/artifacts/event_hypotheses_xhigh_v1/baseline/data/Breeze");
        var inputs=Rules2InputData.Load(data,Path.Combine(root,"research/rules2_vix_term_structure/vix_term_structure_rules2.csv")).Inputs;
        var prices=new PriceSeries("SPY",inputs.Select(p=>new PricePoint(p.Date,p.Open,p.High,p.Low,p.Close,p.Volume)).ToList());
        BreadthSeries Breadth(string name,int period,Func<InputRow,double> selector)=>new(name,period,
            inputs.Select(p=>new BreadthPoint(p.Date,selector(p),selector(p),selector(p),selector(p),500)).ToList(),true);
        var sp50=Breadth("S&P50",50,p=>p.B50);var sp100=Breadth("S&P100",100,p=>p.B100);
        var sp200=Breadth("S&P200",200,p=>p.B200);var nasdaq=Breadth("Nasdaq100",100,p=>p.N100);
        var technical=TechnicalIndicatorCalculator.Calculate(prices);
        var fuzzy=FuzzyMarketStateCalculator.Calculate(prices,sp50,sp100,sp200,nasdaq,technical);
        Check(ResearchHoldConfidenceCalculator.TryCalculate(1,null,null,out var rules1,out var error,out _),error);
        var rules2=Rules2HoldConfidenceCalculator.Calculate(Rules2HoldConfidenceCalculator.CalculateFeatures(inputs),1);
        Set(surface,"_rules1Confidence",rules1);Set(surface,"_rules2Confidence",rules2);
        Set(surface,"_fuzzyStates",fuzzy);Set(surface,"_technicalIndicators",technical);
        Set(surface,"_sp50Series",sp50);Set(surface,"_sp100Series",sp100);Set(surface,"_sp200Series",sp200);
        Set(surface,"_nasdaq100Series",nasdaq);Set(surface,"_sp500PriceSeries",prices);
        int dualSaturationIndex=Enumerable.Range(1,technical.Points.Count-1).First(index=>
            TechnicalIndicatorCalculator.IsDisplayedAtLowerSaturation(technical.Points[index].MyRsiRep) &&
            TechnicalIndicatorCalculator.IsDisplayedAtLowerSaturation(technical.Points[index].MyRsiRep10));
        TechnicalIndicatorPoint dualCurrent=technical.Points[dualSaturationIndex];
        TechnicalIndicatorPoint dualPrevious=technical.Points[dualSaturationIndex-1];
        string myRsiWarning=(string)Call(surface,"BuildMyRsiLowerSaturationWarning",dualCurrent.Date)!;
        MyRsiExitThreshold slowThreshold=TechnicalIndicatorCalculator.FindNextSessionExitThreshold(
            prices,dualCurrent.Date,TechnicalIndicatorCalculator.MyRsiPeriod)!;
        MyRsiExitThreshold fastThreshold=TechnicalIndicatorCalculator.FindNextSessionExitThreshold(
            prices,dualCurrent.Date,TechnicalIndicatorCalculator.FastMyRsiPeriod)!;
        string earliestBoundary=(Math.Min(slowThreshold.Close,fastThreshold.Close)-0.01)
            .ToString("F2",CultureInfo.CurrentCulture);
        string slowState=TechnicalIndicatorCalculator.IsFirstDisplayedLowerSaturation(
            dualCurrent.MyRsiRep,dualPrevious.MyRsiRep)?"впервые достиг −1":"равен −1";
        string fastState=TechnicalIndicatorCalculator.IsFirstDisplayedLowerSaturation(
            dualCurrent.MyRsiRep10,dualPrevious.MyRsiRep10)?"впервые достиг −1":"равен −1";
        Check(!myRsiWarning.Contains(Environment.NewLine) &&
              myRsiWarning.StartsWith("СОБЫТИЕ MyRSI: ",StringComparison.Ordinal) &&
              myRsiWarning.Contains($"MyRSI 14,8 {slowState}") &&
              myRsiWarning.Contains($"MyRSI 10,8 {fastState}") &&
              myRsiWarning.Contains("Для выхода хотя бы одного MyRSI выше −1") &&
              myRsiWarning.Contains($"цена закрытия SPY выше {earliestBoundary}") &&
              !myRsiWarning.Contains("не ниже",StringComparison.OrdinalIgnoreCase),
            "Combined MyRSI warning must use one human-readable line and the earliest strict boundary");
        var chart=Field<FuzzyStateChart>(surface,"FuzzyChart");
        chart.SetData(prices,fuzzy,technical);chart.SetScoreComparison(rules1,rules2);chart.SetShowCandles(true);
        chart.SetViewport(inputs[^200].Date,inputs[^1].Date);
        var ensembles=Field<TradingEnsembleChart>(surface,"TradingEnsembleChart");
        typeof(TradingEnsembleChart).GetField("PaneLayoutChanged",Private)!.SetValue(ensembles,null);
        var testSeries=new Dictionary<string,TradingEnsembleSeries>();
        for(int k=1;k<=3;k++)
        {
            int package=k;
            testSeries["GPU-ZZ"+k]=new("GPU-ZZ"+k,inputs.Select((p,i)=>
            {
                double ensemble=i==inputs.Count-1?60:50+30*Math.Sin(i*.045+package*.2);
                double[] deciles=i==inputs.Count-1
                    ? [60,60,60,60,60,40,40,40,40,40]
                    : Enumerable.Range(0,10).Select(n=>50+20*Math.Sin(i*.06+n*.15+package*.2)).ToArray();
                return new TradingEnsemblePoint(p.Date,ensemble,deciles);
            }).ToArray(),[], ModelCount: package switch { 1 => 600, 2 => 319, _ => 900 },
                ArchitectureCounts: package switch
                {
                    2 => new Dictionary<int,int> { [1] = 150, [3] = 169 },
                    _ => new Dictionary<int,int> { [3] = package == 1 ? 600 : 900 }
                },
                ValidFromDate: inputs[0].Date,
                Last125BenchmarkPercent: 100+package,
                BenchmarkPercentByLookback: new Dictionary<int,double>
                {
                    [140]=90+package,
                    [150]=100+package
                },
                ModelComposition: package switch
                {
                    1 => [new TradingModelComposition(3,4,300),new TradingModelComposition(3,3,300)],
                    2 => [new TradingModelComposition(1,4,100),new TradingModelComposition(1,3,50),
                          new TradingModelComposition(3,4,100),new TradingModelComposition(3,3,69)],
                    _ => [new TradingModelComposition(3,4,500),new TradingModelComposition(3,3,400)]
                });
        }
        Set(surface,"_tradingEnsembles",testSeries);
        ensembles.SetData(testSeries,prices,technical);ensembles.SetPackages(testSeries.Keys);
        ensembles.SetViewport(inputs[^200].Date,inputs[^1].Date);
        var tabs=Field<TabControl>(surface,"BreadthTabs");
        Call(surface,"ConfigureHistorySlider",sp200);
        var state=Field<TextBlock>(surface,"StatusText");
        string longStatus="Торговые ансамбли: ZZ1: готов (600 моделей, до 2026-10-28); ZZ2: готов (319 моделей, до 2026-10-28); ZZ3: готов (900 моделей, до 2026-10-28)";
        var progressLevel=typeof(BreezeWindow).Assembly.GetType("BreezeVL.BreadthProgressLevel")!;
        typeof(BreezeWindow).GetMethod("SetStatus",Private)!.Invoke(surface,[longStatus,Enum.Parse(progressLevel,"Normal")]);
        string output=Path.Combine(root,"research/artifacts/rules2_dll_requirements_20261029/implementation/screenshots");Directory.CreateDirectory(output);
        typeof(BreezeWindow).GetMethod("WriteHoldConfidenceCsv",BindingFlags.NonPublic|BindingFlags.Static)!
            .Invoke(null,[Path.Combine(Path.GetDirectoryName(output)!,"rules2_export_check.csv"),rules2,true]);
        void Frame(string name,int width,int height,object plot,double dpi=96)
        {
            surface.Measure(new Size(width,height));surface.Arrange(new Rect(0,0,width,height));surface.UpdateLayout();
            Call(plot,"RenderSeries");
            surface.UpdateLayout();
            Check(Field<Canvas>(plot,"_canvas").Children.Count>10,"Preview has no rendered chart geometry");
            var bitmap=new RenderTargetBitmap((int)(width*dpi/96),(int)(height*dpi/96),dpi,dpi,PixelFormats.Pbgra32);bitmap.Render(surface);
            using var stream=File.Create(Path.Combine(output,name+".png"));var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));encoder.Save(stream);
        }
        var one=Field<RadioButton>(surface,"Rules1Selector");var two=Field<RadioButton>(surface,"Rules2Selector");
        two.IsChecked=true;Call(surface,"PopulateMarketSetupRuleTree");Call(surface,"RefreshMarketSetupData");
        var setupSummary=Field<TextBlock>(surface,"MarketSetupCatalogSummary");
        var setupTitle=Field<TextBlock>(surface,"MarketSetupRuleTitle");
        var setupDescription=Field<TextBlock>(surface,"MarketSetupRuleDescription");
        var setupTree=Field<TreeView>(surface,"MarketSetupRuleTree");
        Check(setupSummary.Text.StartsWith("Rules2:") && !setupTitle.Text.StartsWith("T02"),
            "Rules2 selection did not replace the Market Setup catalogue");
        Check(setupDescription.Text.Contains("Вес Rules2") && setupTree.Items.Count==5,
            "Rules2 Market Setup description/families are missing");
        string rules2SetupTitle=setupTitle.Text;
        one.IsChecked=true;Call(surface,"PopulateMarketSetupRuleTree");Call(surface,"RefreshMarketSetupData");
        Check(setupSummary.Text.StartsWith("Rules1:") && setupTitle.Text!=rules2SetupTitle &&
              !setupDescription.Text.Contains("Вес Rules2"),
            "Rules1 selection did not restore its own Market Setup catalogue");
        Set(surface,"_contangoInitializationStarted",true);
        Set(surface,"_vixTermExportTask",Task.FromResult("old export"));
        Call(surface,"ResetContangoForRecalculation");
        Check(!Field<bool>(surface,"_contangoInitializationStarted") &&
              Field<Task<string>?>(surface,"_vixTermExportTask")==null,
            "Recalculate did not invalidate the completed VIX index/export cycle");

        var termChart=new ContangoChart { Width=720, Height=360 };
        termChart.Measure(new Size(720,360));
        termChart.Arrange(new Rect(0,0,720,360));
        termChart.SetSnapshot(new VixTermSnapshot(new DateTime(2026,11,27),new DateTime(2026,11,27),
        [
            new VixTermPoint(20,23.000),new VixTermPoint(50,22.900),
            new VixTermPoint(81,22.750),new VixTermPoint(112,22.800)
        ],22.91));
        termChart.Refresh();
        var termCanvas=Field<Canvas>(termChart,"_canvas");
        var hoverTarget=termCanvas.Children.OfType<System.Windows.Shapes.Polyline>().Single(line=>
            AutomationProperties.GetName(line)=="VIX term curve hover target");
        Check(Math.Abs(hoverTarget.StrokeThickness-12.0)<0.001 &&
              hoverTarget.Stroke==Brushes.Transparent,
            "VIX term hover corridor must be an invisible 12-pixel stroke");
        var hoverTimer=Field<System.Windows.Threading.DispatcherTimer>(termChart,"_hoverTimer");
        var hoverPopup=Field<Popup>(termChart,"_hoverPopup");
        Check(hoverTimer.Interval==TimeSpan.FromMilliseconds(400) &&
              hoverPopup.StaysOpen && !hoverPopup.IsHitTestVisible &&
              hoverPopup.PopupAnimation==PopupAnimation.None,
            "VIX term hover popup must wait 400 ms, persist and remain noninteractive");
        IReadOnlyList<Point> hoverCoordinates=Field<IReadOnlyList<Point>>(termChart,"_hoverCoordinates");
        var selectHover=typeof(ContangoChart).GetMethod("SelectHoverPoint",
            BindingFlags.NonPublic|BindingFlags.Static)!;
        double firstMid=(hoverCoordinates[0].X+hoverCoordinates[1].X)/2.0;
        Check((int)selectHover.Invoke(null,[hoverCoordinates,firstMid-0.01])! == 0 &&
              (int)selectHover.Invoke(null,[hoverCoordinates,firstMid])! == 1,
            "VIX term hover must switch contracts at the segment midpoint");
        string hoverText=(string)Call(termChart,"BuildHoverText",2)!;
        Check(hoverText.Contains("M3 · 2026-11-27") &&
              hoverText.Contains("Цена: 22.750") &&
              hoverText.Contains("До экспирации: 81 дн.") &&
              hoverText.Contains("Расчётная дата экспирации: 2027-02-16") &&
              hoverText.Contains("M2→M3: -0.66% (-0.150) · бэквордация") &&
              hoverText.Contains("M3→M4: +0.22% (+0.050) · контанго"),
            "VIX term hover card is missing the selected contract or adjacent transitions");
        Call(termChart,"ShowHoverHalo",2);
        Set(termChart,"_hoverIndex",2);
        Call(termChart,"DismissHover");
        Check(Field<IReadOnlyList<VixTermPoint>>(termChart,"_hoverPoints").Count==4 &&
              Field<IReadOnlyList<Point>>(termChart,"_hoverCoordinates").Count==4 &&
              Field<int>(termChart,"_hoverIndex")==-1 &&
              Field<System.Windows.Shapes.Ellipse?>(termChart,"_hoverHalo")==null,
            "Leaving the VIX term curve must dismiss only the hover UI and retain curve data");
        Call(termChart,"ShowHoverHalo",0);
        Check(Field<System.Windows.Shapes.Ellipse?>(termChart,"_hoverHalo") is not null &&
              ((string)Call(termChart,"BuildHoverText",0)!).Contains("M1 · 2026-11-27"),
            "A second VIX term hover must work without RenderChart or a date change");
        Call(termChart,"DismissHover");
        Console.WriteLine("VIX term hover: 12 px corridor, midpoint snapping, 400 ms delay and card content passed.");
        one.IsChecked=true;Call(surface,"ApplySelectedScoreModel");
        var date=inputs[^50].Date;
        Set(surface,"_cursorDate",(DateTime?)date);
        Call(surface,"SetCursorPinned",true);
        Call(surface,"UpdateOperationalPosition",date,rules1.Points.FirstOrDefault(p=>p.Date==date),null);
        Frame("rules1_wide",1500,920,chart);
        var fuzzyCanvas=Field<Canvas>(chart,"_canvas");
        Check(fuzzyCanvas.Children.OfType<TextBlock>().Any(t=>t.Text=="Оценка 1") &&
              fuzzyCanvas.Children.OfType<TextBlock>().Any(t=>t.Text=="Оценка 2"),
            "Separate Rules1/Rules2 score legends are missing");
        Check(!fuzzyCanvas.Children.OfType<TextBlock>().Any(t=>
                  t.Text is "EMA20" or "EMA50" or "EMA100" or "EMA200"),
            "EMA legend remains on Fuzzy map");
        var fuzzyEma=Field<CheckBox>(surface,"FuzzyShowEma");
        chart.SetCursorDate(date);
        string[] EmaLayers()=>fuzzyCanvas.Children.OfType<System.Windows.Shapes.Path>()
            .Select(path=>path.Tag as string).OfType<string>().ToArray();
        Check(fuzzyEma.IsChecked==true &&
              EmaLayers().SequenceEqual(new[]{"EMA20","EMA50","EMA100","EMA200"}),
            "Fuzzy map must show all four price EMA layers by default");
        fuzzyEma.IsChecked=false;
        Call(chart,"RenderSeries");
        Check(EmaLayers().Length==0 && Field<DateTime?>(chart,"_cursorDate")==date,
            "Disabling Fuzzy EMA must remove the overlays and retain the cursor");
        fuzzyEma.IsChecked=true;
        Call(chart,"RenderSeries");
        Check(EmaLayers().Length==4 && Field<DateTime?>(chart,"_cursorDate")==date,
            "Re-enabling Fuzzy EMA must restore all overlays and retain the cursor");

        var missedStopCard=Field<Border>(surface,"TradingMissedStopCard");
        var originalExecutions=Field<IReadOnlyDictionary<DateTime,IReadOnlyList<TradingChandelierExecutionGroup>>>(
            surface,"_tradingChandelierExecutionDetails");
        Set(surface,"_tradingChandelierExecutionDetails",
            new Dictionary<DateTime,IReadOnlyList<TradingChandelierExecutionGroup>>
            {
                [date.Date]=new[]{new TradingChandelierExecutionGroup("GPU-ZZ1",[new(710,710)])}
            });
        Call(surface,"UpdateTradingMissedStopCard",date);
        Check(missedStopCard.Visibility==Visibility.Visible &&
              ((Panel)missedStopCard.Parent).Children[1]==Field<StackPanel>(surface,"TradingAnalysisCards"),
            "The missed-stop card must appear before the other cards on a stop date");
        Call(surface,"UpdateTradingMissedStopCard",date.AddDays(1));
        Check(missedStopCard.Visibility==Visibility.Collapsed,
            "The missed-stop card must hide when the cursor moves to a date without a stop");
        Set(surface,"_tradingChandelierExecutionDetails",originalExecutions);
        Check(ScorePalette.Rules2Boundaries.SequenceEqual(new[]{0.0,41.0,45.0,55.0,59.0,100.0}),
            "Rules2 calibrated score boundaries changed");
        Check(fuzzyCanvas.Children.OfType<TextBlock>().Count(t=>t.Text=="50")>=2,
            "Both score legends must mark the fixed trading centre at 50");
        var refresh=Field<Button>(surface,"RefreshButton");
        Point statusOrigin=state.TranslatePoint(new Point(0,0),surface);
        Point refreshOrigin=refresh.TranslatePoint(new Point(0,0),surface);
        double statusCenter=statusOrigin.Y+state.ActualHeight/2;
        double refreshCenter=refreshOrigin.Y+refresh.ActualHeight/2;
        Check(Math.Abs(statusCenter-refreshCenter)<1 && state.ActualWidth>0,
            "Top status moved to a second row instead of staying beside Help");
        Check(state.TextWrapping==TextWrapping.NoWrap && state.TextTrimming==TextTrimming.CharacterEllipsis && state.ToolTip!=null,
            "Top status must remain one-line/ellipsized with the full hover tooltip");
        two.IsChecked=true;Check(one.IsChecked==false,"Model selectors must exclude one another");
        two.IsChecked=false; // Real user click cannot clear a RadioButton; restore for the selected-model fixture.
        two.IsChecked=true;Call(surface,"ApplySelectedScoreModel");
        Check(Field<DateTime?>(surface,"_cursorDate")==date,"Model switch changed cursor date");
        Check(Field<bool>(surface,"_cursorPinned"),"Model switch unpinned cursor");
        int bars=Field<int>(surface,"_visibleBarCount");
        Call(surface,"IncreaseVisibleBarsClick",null,new RoutedEventArgs());
        Check(Field<int>(surface,"_visibleBarCount")==64,"Shared navigation sequence did not advance 48→64");
        Call(surface,"DecreaseVisibleBarsClick",null,new RoutedEventArgs());
        Check(Field<int>(surface,"_visibleBarCount")==bars,"Shared navigation did not restore range");
        Call(surface,"SetExactVisibleBarCount",19);
        Check(Field<int>(surface,"_visibleBarCount")==19,"Exact visible-bar input was not retained");
        Call(surface,"IncreaseVisibleBarsClick",null,new RoutedEventArgs());
        Check(Field<int>(surface,"_visibleBarCount")==24,"Plus did not choose the next sequence value after manual input");
        Call(surface,"DecreaseVisibleBarsClick",null,new RoutedEventArgs());
        Check(Field<int>(surface,"_visibleBarCount")==16,"Minus did not choose the previous sequence value");
        Call(surface,"SetExactVisibleBarCount",bars);
        Call(surface,"UpdateOperationalPosition",date,rules2.Points.FirstOrDefault(p=>p.Date==date),null);
        Frame("rules2_wide",1500,920,chart);Frame("rules2_narrow",900,800,chart);
        Frame("rules2_narrow_125pct",900,800,chart,120);
        var text=Field<TextBlock>(surface,"OperationalPositionText");
        Check(text.Inlines.OfType<System.Windows.Documents.Run>().Count(r=>r.FontWeight==FontWeights.Bold)==2,"Score and target must be bold");
        Check(!text.Text.Contains("выше порога")&&!text.Text.Contains("ниже порога"),"Redundant threshold distance remains");
        var missing=rules2.Points.Last(p=>!double.IsFinite(p.Value));
        Call(surface,"UpdateOperationalPosition",missing.Date,missing,null);
        Check(text.Text.Contains("сохраняется прежняя позиция"),"Missing-score position explanation is absent");
        Frame("rules2_missing_score",1500,920,chart);
        tabs.SelectedItem=Field<TabItem>(surface,"TradingEnsemblesTab");
        Call(surface,"ApplyTradingEnsembleOptions");
        Call(surface,"ApplyCursorValues",date);
        Call(surface,"UpdateBottomNavigationForSelectedTab");
        var performanceControls=Field<StackPanel>(surface,"TradingPerformancePeriodControls");
        var performanceBarsText=Field<TextBlock>(surface,"TradingPerformanceBarsText");
        Check(performanceControls.Visibility==Visibility.Visible && performanceBarsText.Text=="150",
            "Trading Ensemble must show the 150-bar performance-period control in the bottom strip");
        Check(performanceControls.Children.OfType<RepeatButton>().All(button=>
              button.Background is SolidColorBrush background && background.Color==Color.FromRgb(194,237,203) &&
              button.BorderBrush is SolidColorBrush border && border.Color==Color.FromRgb(134,220,151)),
            "Performance-period minus and plus buttons must match the light-green boundary color");
        var tradingCursor=Field<TextBlock>(surface,"TradingCursorValuesText");
        string tradingCursorText=string.Concat(tradingCursor.Inlines
            .OfType<System.Windows.Documents.Run>().Select(run=>run.Text));
        Check(tradingCursor.Visibility==Visibility.Visible &&
              tradingCursorText.Contains("Активные децели ") &&
              tradingCursorText.Contains("Активные децели без люстры") &&
              tradingCursorText.Contains("%)   Stop "),
            "Trading cursor row must show actual and no-chandelier decile positions: " +
            $"visibility={tradingCursor.Visibility}; text={tradingCursorText}");
        Check(tradingCursor.Inlines.OfType<System.Windows.Documents.Run>().Any(run=>
              run.Text.StartsWith("ZZ1 ") && run.Foreground is SolidColorBrush brush &&
              brush.Color==Color.FromRgb(32,116,75)),
            "Trading cursor ZZ values must reuse the corresponding Ensemble % package color");
        string ensembleDescription=Field<string>(surface,"_tradingAnalysisReportText");
        Check(ensembleDescription.Contains("Состав: всего 600 моделей") &&
              ensembleDescription.Contains("Elman — 600: 4 индикатора — 300; 3 индикатора — 300") &&
              ensembleDescription.Contains("Состав: всего 319 моделей") &&
              ensembleDescription.Contains("Classic MLP — 150: 4 индикатора — 100; 3 индикатора — 50") &&
              ensembleDescription.Contains("Elman — 169: 4 индикатора — 100; 3 индикатора — 69") &&
              ensembleDescription.Contains("Состав: всего 900 моделей") &&
              ensembleDescription.Contains("Elman — 900: 4 индикатора — 500; 3 индикатора — 400") &&
              ensembleDescription.Contains("TorchSharp for GPT / GPU · видеокарта\r\n",StringComparison.Ordinal) &&
              !ensembleDescription.Contains("TorchSharp for GPT / GPU · видеокарта ·",StringComparison.Ordinal) &&
              ensembleDescription.Contains("Изменения активных децилей на следующую сессию не предполагаются") &&
              ensembleDescription.Contains("Последнее значение:") &&
              ensembleDescription.Contains('%') &&
              !ensembleDescription.Contains("Фактический состав:") &&
              ensembleDescription.Contains("SuperSmoother(8)") &&
              ensembleDescription.Contains("Режим: независимые децели") &&
              ensembleDescription.Contains("Ансамбль\tПрофит*\tПрофит с люстрой*\tStr%, 150 баров") &&
              ensembleDescription.Contains("* Период: 2018-07-15"),
            "Trading Ensemble report is incomplete: " + ensembleDescription);
        IReadOnlyList<IReadOnlyList<double>> scenarioDeciles=Enumerable.Range(0,5)
            .Select(scenario=>(IReadOnlyList<double>)Enumerable.Range(0,10)
                .Select(decile=>decile==0?new[]{45.0,47.0,49.0,51.0,55.0}[scenario]:60.0)
                .ToArray())
            .ToArray();
        var sensitivitySeries=new TradingEnsembleSeries("GPU-ZZ1",
            new[]{new TradingEnsemblePoint(inputs[^1].Date,55.0,
                new[]{49.0,60.0,60.0,60.0,60.0,60.0,60.0,60.0,60.0,60.0})},
            new[]{new TradingForecastPoint(inputs[^1].Date.AddDays(1),
                new[]{40.0,45.0,55.0,65.0,70.0},true,scenarioDeciles)},100);
        Set(surface,"_tradingEnsembles",new Dictionary<string,TradingEnsembleSeries>
        {
            ["GPU-ZZ1"]=sensitivitySeries
        });
        MethodInfo sensitivityMethod=typeof(BreezeWindow).GetMethod(
            "BuildTradingSensitivityCard",Private)!;
        string SensitivityReport(TradingActiveMode mode)
        {
            object?[] parameters={new[]{"GPU-ZZ1"},mode,null};
            sensitivityMethod.Invoke(surface,parameters);
            return (string)parameters[2]!;
        }
        Check(SensitivityReport(TradingActiveMode.ProportionalEnsembles)
                  .Contains("Изменения ансамблей 0–10 на следующую сессию") &&
              SensitivityReport(TradingActiveMode.QuantumEnsembles)
                  .Contains("Изменения ансамблей 0/10 на следующую сессию") &&
              SensitivityReport(TradingActiveMode.IndependentDeciles)
                  .Contains("+1%: добавится 1; уберётся 0; итог +1") &&
              SensitivityReport(TradingActiveMode.IndependentDeciles)
                  .Contains("+2%: добавится 1; уберётся 0; итог +1"),
            "Next-session sensitivity card must follow all three trading modes");
        Set(surface,"_tradingEnsembles",testSeries);
        var tradingAnalysisTitleBlock=Field<TextBlock>(surface,"TradingAnalysisTitle");
        Check(tradingAnalysisTitleBlock.TextWrapping==TextWrapping.Wrap &&
              tradingAnalysisTitleBlock.TextTrimming==TextTrimming.None,
            "Active-ensemble title must wrap instead of being truncated with an ellipsis");
        var analysisCards=Field<StackPanel>(surface,"TradingAnalysisCards");
        var packageRuns=analysisCards.Children.OfType<Border>()
            .Select(border=>border.Child).OfType<StackPanel>()
            .SelectMany(panel=>panel.Children.OfType<TextBlock>())
            .SelectMany(block=>block.Inlines.OfType<System.Windows.Documents.Run>())
            .ToArray();
        Check(packageRuns.Any(run=>run.Text=="ZZ1" && run.Foreground is SolidColorBrush brush &&
              brush.Color==Color.FromRgb(32,116,75)),
            "Active-ensemble ZZ labels must use the same package colors as the Ensemble % lines");
        Call(surface,"SetExactVisibleBarCount",200);
        Frame("ensemble_expanded",1500,920,ensembles);
        var canvas=Field<Canvas>(ensembles,"_canvas");

        var historySlider=Field<Slider>(surface,"HistorySlider");
        int anchoredStart=inputs.Count-176;
        DateTime anchoredDate=inputs[anchoredStart+39].Date;

        void CheckCursorMatchesExactDate(DateTime expectedDate,int expectedRealBars,string stage)
        {
            IReadOnlyList<DateTime> visibleDates=Field<IReadOnlyList<DateTime>>(ensembles,"_dates");
            int exactIndex=visibleDates.ToList().FindIndex(value=>value==expectedDate);
            Check(exactIndex>=0,$"{stage}: cursor date {expectedDate:yyyy-MM-dd} is outside the viewport");
            Check(visibleDates.Count(value=>value<=inputs[^1].Date)==expectedRealBars,
                $"{stage}: expected {expectedRealBars} real bars, got " +
                visibleDates.Count(value=>value<=inputs[^1].Date));
            var exactCursor=Field<System.Windows.Shapes.Line?>(ensembles,"_cursorLine");
            Check(exactCursor is not null,$"{stage}: exact cursor line was not rendered");
            if(exactCursor is null || exactIndex<0) return;
            int futureIndex=Field<int>(ensembles,"_futureDateIndex");
            double coordinate=exactIndex+(futureIndex>=0 && exactIndex>=futureIndex ? 1.0 : 0.0);
            double expectedX=Field<double>(ensembles,"_plotLeft")+
                Field<double>(ensembles,"_plotWidth")*coordinate/Field<double>(ensembles,"_slots");
            Check(Math.Abs(exactCursor.X1-expectedX)<0.001,
                $"{stage}: cursor line was snapped to another date");
        }

        void VerifyCursorAnchoredZoom(bool pinned)
        {
            Call(surface,"SetCursorPinned",false);
            Call(surface,"SetExactVisibleBarCount",96);
            historySlider.Value=anchoredStart;
            Call(surface,"ApplyHistoryViewport");
            Set(surface,"_cursorDate",(DateTime?)anchoredDate);
            Call(surface,"ApplyCursorValues",anchoredDate);
            Call(surface,"SetCursorPinned",pinned);
            Call(ensembles,"RenderSeries");
            CheckCursorMatchesExactDate(anchoredDate,96,$"initial {(pinned?"pinned":"hover")} viewport");
            double initialCursorX=Field<System.Windows.Shapes.Line>(ensembles,"_cursorLine").X1;
            foreach(int expectedCount in new[]{128,192})
            {
                Call(surface,"ZoomVisibleBarsAtCursor",1);
                Call(surface,"ApplyHistoryViewport");
                Call(ensembles,"RenderSeries");
                Check(Field<int>(surface,"_visibleBarCount")==expectedCount,
                    $"Cursor zoom did not advance to {expectedCount} bars");
                CheckCursorMatchesExactDate(anchoredDate,expectedCount,
                    $"{(pinned?"pinned":"hover")} zoom to {expectedCount}");
                double currentCursorX=Field<System.Windows.Shapes.Line>(ensembles,"_cursorLine").X1;
                Check(Math.Abs(currentCursorX-initialCursorX)<6.0,
                    $"Cursor anchor drifted before reaching history end at {expectedCount} bars");
            }
            double previousCursorX=Field<System.Windows.Shapes.Line>(ensembles,"_cursorLine").X1;
            foreach(int expectedCount in new[]{256,384,512})
            {
                Call(surface,"ZoomVisibleBarsAtCursor",1);
                Call(surface,"ApplyHistoryViewport");
                Call(ensembles,"RenderSeries");
                CheckCursorMatchesExactDate(anchoredDate,expectedCount,
                    $"{(pinned?"pinned":"hover")} boundary zoom to {expectedCount}");
                double currentCursorX=Field<System.Windows.Shapes.Line>(ensembles,"_cursorLine").X1;
                Check((int)Math.Round(historySlider.Value)==inputs.Count-expectedCount,
                    $"Right history edge was not clamped at {expectedCount} bars");
                Check(currentCursorX>previousCursorX,
                    $"Cursor did not move right after reaching history end at {expectedCount} bars");
                previousCursorX=currentCursorX;
            }
            IReadOnlyList<DateTime> zoomedDates=Field<IReadOnlyList<DateTime>>(ensembles,"_dates");
            int futureIndex=Field<int>(ensembles,"_futureDateIndex");
            if(futureIndex>=0)
                Check(Field<double>(ensembles,"_slots")>zoomedDates.Count-1,
                    "The true history end must retain its forecast gap and right-axis reserve");

            foreach(int expectedCount in new[]{384,256,192,128,96})
            {
                Call(surface,"ZoomVisibleBarsAtCursor",-1);
                Call(surface,"ApplyHistoryViewport");
                Call(ensembles,"RenderSeries");
                Check(Field<int>(surface,"_visibleBarCount")==expectedCount,
                    $"Cursor zoom did not return to {expectedCount} bars");
                CheckCursorMatchesExactDate(anchoredDate,expectedCount,
                    $"{(pinned?"pinned":"hover")} reverse zoom to {expectedCount}");
                Check((int)Math.Round(historySlider.Value)<inputs.Count-expectedCount,
                    $"Zoom-in incorrectly remained locked to the right edge at {expectedCount} bars");
            }

            Call(surface,"IncreaseVisibleBarsClick",null,new RoutedEventArgs());
            Call(surface,"ApplyHistoryViewport");
            Call(ensembles,"RenderSeries");
            Check(Field<int>(surface,"_visibleBarCount")==128,
                "Plus button did not advance 96→128 bars");
            CheckCursorMatchesExactDate(anchoredDate,128,"plus button 96→128");
            Call(surface,"DecreaseVisibleBarsClick",null,new RoutedEventArgs());
            Call(surface,"ApplyHistoryViewport");
            Call(ensembles,"RenderSeries");
            Check(Field<int>(surface,"_visibleBarCount")==96,
                "Minus button did not return 128→96 bars");
            CheckCursorMatchesExactDate(anchoredDate,96,"minus button 128→96");
        }

        VerifyCursorAnchoredZoom(true);
        VerifyCursorAnchoredZoom(false);

        void VerifyLastBarSequence(bool pinned)
        {
            Call(surface,"SetCursorPinned",false);
            Call(surface,"SetExactVisibleBarCount",32);
            historySlider.Value=historySlider.Maximum;
            Call(surface,"ApplyHistoryViewport");
            Set(surface,"_cursorDate",(DateTime?)inputs[^1].Date);
            Call(surface,"ApplyCursorValues",inputs[^1].Date);
            Call(surface,"SetCursorPinned",pinned);
            Call(ensembles,"RenderSeries");
            CheckCursorMatchesExactDate(inputs[^1].Date,32,
                $"last bar initial {(pinned?"pinned":"hover")} 32");
            foreach(int expectedCount in new[]{48,64,48,32,24,16,12,8})
            {
                int direction=expectedCount>Field<int>(surface,"_visibleBarCount") ? 1 : -1;
                Call(surface,"ZoomVisibleBarsAtCursor",direction);
                Call(surface,"ApplyHistoryViewport");
                Call(ensembles,"RenderSeries");
                Check(Field<int>(surface,"_visibleBarCount")==expectedCount,
                    $"Last-bar sequence did not reach {expectedCount} bars");
                CheckCursorMatchesExactDate(inputs[^1].Date,expectedCount,
                    $"last bar {(pinned?"pinned":"hover")} at {expectedCount}");
            }
        }

        VerifyLastBarSequence(true);
        VerifyLastBarSequence(false);

        Call(surface,"SetCursorPinned",false);
        Call(surface,"SetExactVisibleBarCount",32);
        historySlider.Value=100;
        Call(surface,"ApplyHistoryViewport");
        DateTime interiorLastDate=inputs[131].Date;
        Set(surface,"_cursorDate",(DateTime?)interiorLastDate);
        Call(surface,"ApplyCursorValues",interiorLastDate);
        Call(ensembles,"RenderSeries");
        CheckCursorMatchesExactDate(interiorLastDate,32,"interior 32-bar viewport");
        Check(Field<int>(ensembles,"_futureDateIndex")==-1,
            "Interior history unexpectedly contains a forecast date");
        IReadOnlyList<DateTime> interiorDates=Field<IReadOnlyList<DateTime>>(ensembles,"_dates");
        Check(Math.Abs(Field<double>(ensembles,"_slots")-(interiorDates.Count-1))<0.000001,
            "Interior history retains artificial right-side slots");
        double interiorRightX=Field<System.Windows.Shapes.Line>(ensembles,"_cursorLine").X1;
        Check(Math.Abs(interiorRightX-(Field<double>(ensembles,"_plotLeft")+
              Field<double>(ensembles,"_plotWidth")))<0.001,
            "The final interior bar does not use the rightmost data coordinate");

        Call(surface,"SetCursorPinned",false);
        Call(surface,"SetExactVisibleBarCount",inputs.Count);
        Call(surface,"ApplyHistoryViewport");
        var denseRenderTimer=System.Diagnostics.Stopwatch.StartNew();
        Call(ensembles,"RenderSeries");
        denseRenderTimer.Stop();
        int denseRectangles=canvas.Children.OfType<System.Windows.Shapes.Rectangle>().Count();
        Check(denseRectangles<500,
            $"Dense full-history view created {denseRectangles} rectangle visuals instead of the compact price line");
        UIElement firstDenseVisual=canvas.Children[0];
        ensembles.SetViewport(inputs[0].Date,inputs[^1].Date);
        Check(ReferenceEquals(firstDenseVisual,canvas.Children[0]),
            "Reapplying an unchanged viewport rebuilt the chart");
        Console.WriteLine($"Trading Ensemble dense render: {inputs.Count} bars, " +
                          $"{canvas.Children.Count} visuals, {denseRenderTimer.ElapsedMilliseconds} ms.");
        Call(surface,"SetExactVisibleBarCount",200);
        historySlider.Value=historySlider.Maximum;
        Call(surface,"ApplyHistoryViewport");
        Set(surface,"_cursorDate",(DateTime?)date);
        Call(surface,"ApplyCursorValues",date);
        Call(surface,"SetCursorPinned",true);
        Call(ensembles,"RenderSeries");

        var recentBoundary=canvas.Children.OfType<System.Windows.Shapes.Rectangle>()
            .SingleOrDefault(rectangle=>System.Windows.Automation.AutomationProperties.GetName(rectangle)==
                "Recent trading bars boundary");
        Check(recentBoundary is not null && Math.Abs(recentBoundary.Opacity-0.5)<1e-9 &&
              recentBoundary.Fill is SolidColorBrush boundaryBrush &&
              boundaryBrush.Color==Color.FromRgb(134,220,151) && recentBoundary.Height>400,
            "Trading Ensemble must show one 50%-opacity light-green recent-period boundary through all panes");
        double boundaryAt150=Canvas.GetLeft(recentBoundary!);
        Call(surface,"DecreaseTradingPerformanceBarsClick",null,new RoutedEventArgs());
        Check(performanceBarsText.Text=="140" &&
              Field<string>(surface,"_tradingAnalysisReportText").Contains("Str%, 140 баров") &&
              Field<string>(surface,"_tradingAnalysisReportText").Contains("91,0%"),
            "The minus button must switch the report and source-compatible Str% to 140 trading bars");
        Call(ensembles,"RenderSeries");
        recentBoundary=canvas.Children.OfType<System.Windows.Shapes.Rectangle>()
            .SingleOrDefault(rectangle=>System.Windows.Automation.AutomationProperties.GetName(rectangle)==
                "Recent trading bars boundary");
        double boundaryAt140=recentBoundary is null ? double.NaN : Canvas.GetLeft(recentBoundary);
        Check(recentBoundary is not null && boundaryAt140>boundaryAt150,
            $"Reducing the recent-performance period must move its boundary to the right: 150={boundaryAt150}, 140={boundaryAt140}");
        Call(surface,"IncreaseTradingPerformanceBarsClick",null,new RoutedEventArgs());
        Check(performanceBarsText.Text=="150" &&
              Field<string>(surface,"_tradingAnalysisReportText").Contains("101,0%"),
            "The plus button must restore the default 150-bar period");
        Call(surface,"ApplyTradingEnsembleOptions");
        var displayStops=Field<IReadOnlyDictionary<DateTime,IReadOnlyList<double>>>(
            surface,"_tradingChandelierStops");
        var displayExecutions=Field<IReadOnlyDictionary<DateTime,IReadOnlyList<double>>>(
            surface,"_tradingChandelierExecutions");
        Check(displayStops.Values.All(stops=>stops.Count<=1),
            "Trading chart stop cache must contain at most one maximum stop per date");
        Check(displayExecutions.Values.All(executions=>executions.Count<=1),
            "Trading chart execution cache must contain at most one maximum fill per date");
        DateTime lastTradingDate=Field<IReadOnlyDictionary<string,TradingEnsembleSeries>>(
            surface,"_tradingEnsembles").Values.SelectMany(series=>series.Points)
            .Max(point=>point.Date.Date);
        Check(displayStops.Keys.Any(stopDate=>stopDate.Date>lastTradingDate),
            "An open latest-bar position must expose its already calculated stop on the next trading session");
        var projectedStop=canvas.Children.OfType<System.Windows.Shapes.Ellipse>()
            .SingleOrDefault(marker=>System.Windows.Automation.AutomationProperties.GetName(marker)==
                "Projected next-session chandelier stop");
        Check(projectedStop is not null && projectedStop.Fill==Brushes.Transparent &&
              projectedStop.Stroke==Brushes.Black,
            "The next-session chandelier must be drawn as a hollow black circle in the future slot");
        DateTime projectedDate=displayStops.Keys.Where(stopDate=>stopDate.Date>lastTradingDate).Min();
        var stopDetails=Field<IReadOnlyDictionary<DateTime,IReadOnlyList<TradingChandelierStopGroup>>>(
            surface,"_tradingChandelierStopDetails");
        Check(stopDetails.TryGetValue(projectedDate,out var projectedGroups) &&
              projectedGroups.Count>0 && projectedGroups.All(group=>group.Stops.Count>0),
            "Projected stop must retain its package and lot-level breakdown for the hover hint");
        var projectedStopHit=canvas.Children.OfType<System.Windows.Shapes.Path>()
            .SingleOrDefault(marker=>System.Windows.Automation.AutomationProperties.GetName(marker)==
                "Состав действующих стопов");
        var projectedHitGeometry=projectedStopHit?.Data as GeometryGroup;
        Check(projectedStopHit is not null && projectedStopHit.IsHitTestVisible &&
              projectedStopHit.Fill==Brushes.Transparent && projectedHitGeometry is not null &&
              projectedHitGeometry.Children.OfType<EllipseGeometry>().Any() &&
              projectedHitGeometry.Children.OfType<EllipseGeometry>()
                  .All(hit=>Math.Abs(hit.RadiusX-12.0)<1e-9 && Math.Abs(hit.RadiusY-12.0)<1e-9),
            "Every chandelier stop must have a shared transparent 12-pixel hover target");
        var executionHitPath=canvas.Children.OfType<System.Windows.Shapes.Path>()
            .SingleOrDefault(marker=>System.Windows.Automation.AutomationProperties.GetName(marker)==
                "Состав исполненных стопов");
        var executionHitGeometry=executionHitPath?.Data as GeometryGroup;
        Check(executionHitGeometry is not null &&
              executionHitGeometry.Children.OfType<EllipseGeometry>().Any() &&
              executionHitGeometry.Children.OfType<EllipseGeometry>()
                  .All(hit=>Math.Abs(hit.RadiusX-12.0)<1e-9 && Math.Abs(hit.RadiusY-12.0)<1e-9),
            "Every executed chandelier cross must have a shared transparent 12-pixel hover target");
        var activeMode=Field<ComboBox>(surface,"TradingActiveMode");
        Check(activeMode.SelectedIndex==1 && Math.Abs(activeMode.Width-126.0)<1e-9 &&
              ((ComboBoxItem)activeMode.Items[0]).Content?.ToString()=="Ансамбли 0–10" &&
              ((ComboBoxItem)activeMode.Items[2]).Content?.ToString()=="Ансамбли 0/10",
            "Trading mode combo must be shortened and contain three modes with Active Deciles selected by default");
        var copyTradingButton=Field<Button>(surface,"CopyTradingEnsemblesButton");
        Check(VisualTreeHelper.GetParent(copyTradingButton) is WrapPanel,
            "Trading report copy button must be in the top selector toolbar");
        foreach(string name in new[]{"TradingShowGpuZz1","TradingShowGpuZz2","TradingShowGpuZz3",
                    "TradingShowTorchZz1","TradingShowTorchZz2","TradingShowTorchZz1Jordan",
                    "TradingShowTorchZz2Jordan","TradingShowEncogZz1","TradingShowEncogZz2"})
            Check(Field<CheckBox>(surface,name).IsChecked==true,$"{name} must be checked by default");
        Check(Field<CheckBox>(surface,"TradingShowEma").IsChecked==false,
            "Trading EMA must remain unchecked by default");
        Field<CheckBox>(surface,"TradingShowGpuZz2").IsChecked=false;
        Field<CheckBox>(surface,"TradingShowTorchZz1Jordan").IsChecked=false;
        Field<CheckBox>(surface,"TradingShowEncogZz2").IsChecked=false;
        Field<CheckBox>(surface,"TradingShowEma").IsChecked=true;
        Check(!Field<bool>(surface,"_restoringTradingOptions"),
            "Trading option restoration guard remained active after construction");
        Call(surface,"TradingEnsembleOptionsChanged",
            Field<CheckBox>(surface,"TradingShowEma"),new RoutedEventArgs());
        Check(File.Exists(BreezeLayoutStore.FilePath),
            $"Trading Ensemble checkbox changes did not save BreezeLayout.json; " +
            $"path={BreezeLayoutStore.FilePath}");
        var restoredSurface=new BreezeWindow();
        Check(Field<CheckBox>(restoredSurface,"TradingShowGpuZz1").IsChecked==true &&
              Field<CheckBox>(restoredSurface,"TradingShowGpuZz2").IsChecked==false &&
              Field<CheckBox>(restoredSurface,"TradingShowTorchZz1Jordan").IsChecked==false &&
              Field<CheckBox>(restoredSurface,"TradingShowEncogZz2").IsChecked==false &&
              Field<CheckBox>(restoredSurface,"TradingShowEma").IsChecked==true,
            "Trading Ensemble checkbox states were not restored in a new Breeze window");
        Field<CheckBox>(surface,"TradingShowGpuZz2").IsChecked=true;
        Field<CheckBox>(surface,"TradingShowTorchZz1Jordan").IsChecked=true;
        Field<CheckBox>(surface,"TradingShowEncogZz2").IsChecked=true;
        Field<CheckBox>(surface,"TradingShowEma").IsChecked=false;
        Check(canvas.Children.OfType<TextBlock>().Any(t=>t.Text=="Active Deciles"),
            "Default active pane title must retain the concise Active Deciles label");
        var targetPositions=Field<IReadOnlyDictionary<DateTime,TradingActivePosition>>(
            surface,"_tradingTargetActivePositions");
        TradingActivePosition lastTarget=targetPositions[lastTradingDate];
        int RequestedDeciles(int barIndex)=>testSeries.Values.Sum(series=>
            series.Points[barIndex].Deciles.Count(value=>value>=50.0));
        int shiftedBar=Enumerable.Range(1,inputs.Count-1)
            .First(index=>RequestedDeciles(index-1)!=RequestedDeciles(index));
        TradingActivePosition shiftedTarget=targetPositions[inputs[shiftedBar].Date];
        Check(Math.Abs(shiftedTarget.Value-RequestedDeciles(shiftedBar))<1e-9 &&
              Math.Abs(shiftedTarget.Value-RequestedDeciles(shiftedBar-1))>1e-9,
            "Orange signal must be dated on its formation bar, not shifted to the next SPY bar");
        Check(!targetPositions.Keys.Any(signalDate=>signalDate.Date>lastTradingDate.Date),
            "Orange signal line must not create a future tail after the latest real bar");
        var actualPositions=Field<IReadOnlyDictionary<DateTime,TradingActivePosition>>(
            surface,"_tradingActualActivePositions");
        var heldPositions=Field<IReadOnlyDictionary<DateTime,TradingActivePosition>>(
            surface,"_tradingHeldActivePositions");
        DateTime[] orderedTradingDates=targetPositions.Keys.OrderBy(date=>date).ToArray();
        var executionDates=displayExecutions.Keys.Select(date=>date.Date).ToHashSet();
        foreach(DateTime loopDate in orderedTradingDates)
        {
            int dateIndex=Array.IndexOf(orderedTradingDates,loopDate);
            bool stopWindow=executionDates.Contains(loopDate.Date) ||
                (dateIndex>0 && executionDates.Contains(orderedTradingDates[dateIndex-1].Date));
            if (!stopWindow && actualPositions.TryGetValue(loopDate,out TradingActivePosition displayed))
                Check(Math.Abs(displayed.Value-targetPositions[loopDate].Value)<1e-9,
                    $"Blue chandelier line must not lead or lag the orange signal outside a Stop window: {loopDate:yyyy-MM-dd}");
        }
        DateTime? frozenDate=orderedTradingDates.Cast<DateTime?>().FirstOrDefault(date=>
            date.HasValue && executionDates.Contains(date.Value.Date) &&
            targetPositions.TryGetValue(date.Value,out TradingActivePosition target) &&
            heldPositions.TryGetValue(date.Value,out TradingActivePosition held) &&
            target.Value>held.Value);
        if (frozenDate.HasValue)
            Check(Math.Abs(actualPositions[frozenDate.Value].Value-heldPositions[frozenDate.Value].Value)<1e-9,
                "Blue chandelier line must show the held quantity on a Stop date");
        TradingActivePosition lastActual=actualPositions[lastTradingDate];
        Check(canvas.Children.OfType<TextBlock>().Any(t=>t.Text==
                  $"С люстрой: {lastActual.Value:0} ({lastActual.Percentage:0.0}%)" &&
                  t.Foreground?.ToString()==Brushes.DarkBlue.ToString()) &&
              canvas.Children.OfType<TextBlock>().Any(t=>t.Text==
                  $"Без люстры: {lastTarget.Value:0} ({lastTarget.Percentage:0.0}%)" &&
                  t.Foreground?.ToString()==Brushes.DarkOrange.ToString()),
            "Decile summary must show actual and no-chandelier positions in matching colors");
        string analysisTitle=Field<TextBlock>(surface,"TradingAnalysisTitle").Text;
        Check(analysisTitle.Contains("Состояние активных ансамблей") &&
              analysisTitle.Contains("Действующие Stop ·") &&
              analysisTitle.Contains("Верхняя точка:") &&
              analysisTitle.Contains(" × ") &&
              !analysisTitle.Contains("Выставить Stop:") &&
              !analysisTitle.Contains("Last "),
            "Analysis title must show the complete current stop plan instead of the obsolete Last summary");
        var openTargetHint=canvas.Children.OfType<System.Windows.Shapes.Polyline>()
            .FirstOrDefault(line=>System.Windows.Automation.AutomationProperties.GetName(line)==
                "Без люстры — оранжевая линия — подсказка линии");
        var heldHint=canvas.Children.OfType<System.Windows.Shapes.Polyline>()
            .FirstOrDefault(line=>System.Windows.Automation.AutomationProperties.GetName(line)==
                "С люстрой — синяя линия — подсказка линии");
        var hintTimer=Field<System.Windows.Threading.DispatcherTimer>(ensembles,"_activeLineHintTimer");
        var hintPopup=Field<Popup>(ensembles,"_activeLineHintPopup");
        Check(openTargetHint?.Tag is string openTargetText &&
              heldHint?.Tag is string heldText &&
              hintTimer.Interval==TimeSpan.FromMilliseconds(400) &&
              hintPopup.StaysOpen && hintPopup.PopupAnimation==PopupAnimation.None &&
              openTargetText.Contains("без защитной люстры") &&
              openTargetText.Contains("после закрытия самого бара D") &&
              openTargetText.Contains("следующем торговом открытии") &&
              heldText.Contains("В обычных местах совпадает") &&
              heldText.Contains("никуда относительно неё не сдвигается") &&
              heldText.Contains("торговую сессию D+1"),
            "Both active lines must expose unambiguous chandelier semantics after a 400 ms hover");
        Call(ensembles,"BeginChandelierStopHint",projectedStopHit,projectedDate,
            displayStops[projectedDate][0],new Point(100,100));
        var hintText=Field<TextBlock>(ensembles,"_activeLineHintText");
        string stopHintText=string.Concat(hintText.Inlines
            .OfType<System.Windows.Documents.Run>().Select(run=>run.Text));
        Check(stopHintText.Contains($"Действующие Stop · {projectedDate:yyyy-MM-dd}") &&
              stopHintText.Contains("Верхняя точка:") && stopHintText.Contains("ZZ"),
            "Stop hint must show its date, highest level and package breakdown");
        Call(ensembles,"CloseActiveLineHint",projectedStopHit);
        DateTime planSignalDate=new(2026,11,27);
        DateTime planExecutionDate=new(2026,11,30);
        ensembles.SetActualActivePositions(new Dictionary<DateTime,TradingActivePosition>
        {
            [new DateTime(2026,11,25)]=new(5,50),
            [planSignalDate]=new(5,50)
        });
        ensembles.SetHeldActivePositions(new Dictionary<DateTime,TradingActivePosition>
        {
            [new DateTime(2026,11,25)]=new(5,50),
            [planSignalDate]=new(5,50)
        });
        ensembles.SetScheduledActivePositions(new Dictionary<DateTime,TradingActivePosition>
        {
            [new DateTime(2026,11,25)]=new(5,50),
            [planSignalDate]=new(7,70)
        });
        ensembles.SetTargetActivePositions(new Dictionary<DateTime,TradingActivePosition>
        {
            [new DateTime(2026,11,25)]=new(6,60),
            [planSignalDate]=new(7,70)
        });
        ensembles.SetChandelierStopDetails(
            new Dictionary<DateTime,IReadOnlyList<TradingChandelierStopGroup>>
            {
                [new DateTime(2026,11,25)]=new[]{new TradingChandelierStopGroup("GPU-ZZ3",
                    new[]{100.0,100.0,95.0,95.0,95.0,95.0})},
                [planExecutionDate]=new[]{new TradingChandelierStopGroup("GPU-ZZ3",
                    Enumerable.Repeat(101.0,5).ToArray())}
            });
        var planHintOwner=new System.Windows.Shapes.Path();
        Call(ensembles,"BeginChandelierStopHint",planHintOwner,planExecutionDate,
            101.0,new Point(100,100));
        stopHintText=string.Concat(hintText.Inlines
            .OfType<System.Windows.Documents.Run>().Select(run=>run.Text));
        Check(stopHintText.Contains("GPU ZZ3: 101.00 × 5") &&
              stopHintText.Contains("Перенесено с прошлой сессии: 5 лотов") &&
              !stopHintText.Contains("Выставить Stop:") &&
              stopHintText.Contains("Купить на открытии: +2 лота") &&
              stopHintText.Contains("Цель после открытия: 7 лотов") &&
              stopHintText.Contains("Для новых лотов Stop будет рассчитан после закрытия бара"),
            $"Projected stop hint must explain the complete next-session action plan: {stopHintText}");
        Call(ensembles,"CloseActiveLineHint",planHintOwner);
        DateTime executionHintDate=new(2026,11,25);
        ensembles.SetChandelierExecutionDetails(
            new Dictionary<DateTime,IReadOnlyList<TradingChandelierExecutionGroup>>
            {
                [executionHintDate]=new[]{new TradingChandelierExecutionGroup("GPU-ZZ3",
                    new[]{new TradingChandelierExecution(100.0,100.0),
                          new TradingChandelierExecution(100.0,100.0)})}
            });
        var executionHintOwner=new System.Windows.Shapes.Path();
        Call(ensembles,"BeginChandelierExecutionHint",executionHintOwner,executionHintDate,
            100.0,new Point(100,100));
        string executionHintText=string.Concat(hintText.Inlines
            .OfType<System.Windows.Documents.Run>().Select(run=>run.Text));
        Check(executionHintText.Contains("Исполнено: 2 из 6") &&
              executionHintText.Contains("Исполнено: 100.00 × 2") &&
              executionHintText.Contains("Не исполнено: 95.00 × 4") &&
              executionHintText.Contains("Позиция перед Stop: 7 лотов") &&
              executionHintText.Contains("Позиция после Stop: 5 лотов") &&
              executionHintText.Contains("Новый сигнал без люстры: 6 лотов") &&
              executionHintText.Contains("Отложено к покупке: +1 лот") &&
              !executionHintText.Contains("(гэп)"),
            $"Execution hint must list normal fills once and lower unexecuted stops: {executionHintText}");
        ensembles.SetChandelierExecutionDetails(
            new Dictionary<DateTime,IReadOnlyList<TradingChandelierExecutionGroup>>
            {
                [executionHintDate]=new[]{new TradingChandelierExecutionGroup("GPU-ZZ3",
                    new[]{new TradingChandelierExecution(100.0,90.0),
                          new TradingChandelierExecution(100.0,90.0)})}
            });
        Call(ensembles,"BeginChandelierExecutionHint",executionHintOwner,executionHintDate,
            90.0,new Point(100,100));
        executionHintText=string.Concat(hintText.Inlines
            .OfType<System.Windows.Documents.Run>().Select(run=>run.Text));
        Check(executionHintText.Contains("Stop 100.00 → исполнено 90.00") &&
              executionHintText.Contains("(гэп)"),
            "Execution hint must show a separate execution price only for a gap");
        Call(ensembles,"CloseActiveLineHint",executionHintOwner);
        Set(ensembles,"_activeLineHintOwner",openTargetHint);
        hintPopup.IsOpen=true;
        Call(ensembles,"CloseActiveLineHint",openTargetHint);
        Check(!hintPopup.IsOpen && !hintTimer.IsEnabled,
            "Leaving an active line must close its popup immediately and cancel the delay timer");
        activeMode.SelectedIndex=0;
        tradingCursorText=string.Concat(tradingCursor.Inlines
            .OfType<System.Windows.Documents.Run>().Select(run=>run.Text));
        Check(tradingCursorText.Contains("Активные ансамбли ") &&
              tradingCursorText.Contains("Активные ансамбли без люстры ") &&
              tradingCursorText.Contains("%)   Stop "),
            "Trading cursor row must show both ensemble positions after a mode switch");
        string ensembleModeReport=Field<string>(surface,"_tradingAnalysisReportText");
        Check(ensembleModeReport.Contains("Режим: ансамбль") && ensembleModeReport!=ensembleDescription,
            "Efficiency report did not switch from deciles to ensemble mode");
        Check(ensembleDescription.Contains("101,0%") && ensembleModeReport.Contains("101,0%") &&
              ensembleModeReport.Contains("Str%: исходное среднее по отдельным моделям"),
            "Source-compatible recent-period Str% must stay identical across trading modes");
        var quantityMethod=typeof(BreezeWindow).GetMethod("TradingDesiredQuantity",BindingFlags.NonPublic|BindingFlags.Static)!;
        Type activeModeType=typeof(BreezeWindow).Assembly.GetType("BreezeVL.TradingActiveMode")!;
        object proportionalMode=Enum.Parse(activeModeType,"ProportionalEnsembles");
        object decileMode=Enum.Parse(activeModeType,"IndependentDeciles");
        object quantumMode=Enum.Parse(activeModeType,"QuantumEnsembles");
        var quantityPoint=new TradingEnsemblePoint(date,65.0,new double[]{60,60,60,60,40,40,40,40,40,40});
        Check((int)quantityMethod.Invoke(null,new object[]{quantityPoint,proportionalMode,600})! == 7 &&
              (int)quantityMethod.Invoke(null,new object[]{quantityPoint,decileMode,600})! == 4,
            "Source modes require proportional ensemble sizing with away-from-zero rounding, or independent deciles");
        Check((int)quantityMethod.Invoke(null,new object[]{quantityPoint with { EnsemblePercent=50.0 },proportionalMode,6})! == 3 &&
              (int)quantityMethod.Invoke(null,new object[]{quantityPoint with { EnsemblePercent=49.0 },proportionalMode,600})! == 5,
            "Ensemble sizing must retain the reference small-package branch and intermediate positions below 50%");
        Check((int)quantityMethod.Invoke(null,new object[]{quantityPoint with { EnsemblePercent=50.0 },quantumMode,600})! == 10 &&
              (int)quantityMethod.Invoke(null,new object[]{quantityPoint with { EnsemblePercent=49.9 },quantumMode,600})! == 0,
            "Quantum ensemble mode must switch all ten units at the 50% threshold");
        var summedPackages=new List<(TradingEnsemblePoint Point,int ModelCount)>
        {
            (quantityPoint with { EnsemblePercent=0.0 },600),
            (quantityPoint with { EnsemblePercent=100.0 },600),
            (quantityPoint with { EnsemblePercent=100.0 },600)
        };
        (double Value,double Percentage)? proportionalMetrics=
            BreezeWindow.TradingActiveMetrics(summedPackages,TradingActiveMode.ProportionalEnsembles);
        (double Value,double Percentage)? quantumMetrics=
            BreezeWindow.TradingActiveMetrics(summedPackages,TradingActiveMode.QuantumEnsembles);
        Check(proportionalMetrics.HasValue && quantumMetrics.HasValue &&
              Math.Abs(proportionalMetrics.Value.Value-20.0)<1e-9 &&
              Math.Abs(quantumMetrics.Value.Value-20.0)<1e-9 &&
              Math.Abs(proportionalMetrics.Value.Percentage-200.0/3.0)<1e-9 &&
              Math.Abs(quantumMetrics.Value.Percentage-200.0/3.0)<1e-9,
            "Both ensemble modes must sum package positions and retain percentage of the combined maximum");
        CheckChandelierSimulation();
        CheckRealEnsembleProfit(root);
        Frame("ensemble_active_ensembles",1500,920,ensembles);
        Check(canvas.Children.OfType<TextBlock>().Any(t=>t.Text=="Active Ensembles"),
            "Ensembles mode did not switch the active pane title");
        targetPositions=Field<IReadOnlyDictionary<DateTime,TradingActivePosition>>(
            surface,"_tradingTargetActivePositions");
        lastTarget=targetPositions[lastTradingDate];
        actualPositions=Field<IReadOnlyDictionary<DateTime,TradingActivePosition>>(
            surface,"_tradingActualActivePositions");
        lastActual=actualPositions[lastTradingDate];
        Check(canvas.Children.OfType<TextBlock>().Any(t=>t.Text==
                  $"С люстрой: {lastActual.Value:0} ({lastActual.Percentage:0.0}%)" &&
                  t.Foreground?.ToString()==Brushes.DarkBlue.ToString()) &&
              canvas.Children.OfType<TextBlock>().Any(t=>t.Text==
                  $"Без люстры: {lastTarget.Value:0} ({lastTarget.Percentage:0.0}%)" &&
                  t.Foreground?.ToString()==Brushes.DarkOrange.ToString()),
            "Ensemble mode must show both summed positions");
        Check(Field<TextBlock>(surface,"TradingAnalysisTitle").Text.Contains(
                  "Состояние активных ансамблей"),
            "Proportional mode must retain the current stop-plan heading");
        activeMode.SelectedIndex=2;
        Call(ensembles,"RenderSeries");
        targetPositions=Field<IReadOnlyDictionary<DateTime,TradingActivePosition>>(
            surface,"_tradingTargetActivePositions");
        lastTarget=targetPositions[lastTradingDate];
        actualPositions=Field<IReadOnlyDictionary<DateTime,TradingActivePosition>>(
            surface,"_tradingActualActivePositions");
        lastActual=actualPositions[lastTradingDate];
        Check(canvas.Children.OfType<TextBlock>().Any(t=>t.Text=="Active Ensembles 0/10") &&
              canvas.Children.OfType<TextBlock>().Any(t=>t.Text==
                   $"С люстрой: {lastActual.Value:0} ({lastActual.Percentage:0.0}%)" &&
                  t.Foreground?.ToString()==Brushes.DarkBlue.ToString()) &&
              canvas.Children.OfType<TextBlock>().Any(t=>t.Text==
                   $"Без люстры: {lastTarget.Value:0} ({lastTarget.Percentage:0.0}%)" &&
                  t.Foreground?.ToString()==Brushes.DarkOrange.ToString()),
            "Quantum mode must show actual and no-chandelier summed 0/10 positions");
        Check(Field<string>(surface,"_tradingAnalysisReportText").Contains("квантовая позиция 0/10 по порогу 50%"),
            "Efficiency report did not switch to quantum ensemble trading");
        TextBlock quantumModeText=Field<StackPanel>(surface,"TradingAnalysisCards")
            .Children.OfType<Border>()
            .Select(border=>border.Child).OfType<StackPanel>()
            .SelectMany(panel=>panel.Children.OfType<TextBlock>())
            .Single(text=>text.Text.Contains("квантовая позиция 0/10",StringComparison.Ordinal));
        Check(quantumModeText.TextWrapping==TextWrapping.Wrap,
            "Trading mode description must reflow instead of clipping when the analysis panel is resized");
        Check(Field<TextBlock>(surface,"TradingAnalysisTitle").Text.Contains(
                  "Состояние активных ансамблей"),
            "Quantum mode must retain the current stop-plan heading");
        activeMode.SelectedIndex=1;
        ensembles.SetCollapsedPanes(new bool[4]);
        Frame("ensemble_expanded",1500,920,ensembles);
        var weights=ensembles.GetPaneBoundaries();
        canvas.Children.OfType<Button>().ElementAt(2).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(ensembles.GetCollapsedPanes()[2],"Deciles collapse button failed");
        Check(ensembles.GetPaneBoundaries()==weights,"Collapse must preserve expanded weights");
        Frame("ensemble_deciles_collapsed",1500,920,ensembles);
        Check(Equals(canvas.Children.OfType<Button>().ElementAt(2).Content,"▲"),
            "Collapsed Deciles must use an upward triangle");
        var persistentDividers=canvas.Children.OfType<System.Windows.Shapes.Rectangle>()
            .Where(rectangle=>System.Windows.Automation.AutomationProperties.GetName(rectangle)
                .StartsWith("Trading pane divider ",StringComparison.Ordinal))
            .ToArray();
        Check(persistentDividers.Length==3,
            "All three gray divider strips must remain visible when Deciles is collapsed");
        double[] collapsedDividerYs=Field<double[]>(ensembles,"_dividerYs");
        Check(ensembles.TryBeginPaneResize(new Point(500,collapsedDividerYs[1])),
            "Divider beside collapsed Deciles must remain draggable");
        ensembles.ResizePane(new Point(500,collapsedDividerYs[1]+18));
        ensembles.EndPaneResize();
        Check(ensembles.GetCollapsedPanes()[2],
            "Dragging beside collapsed Deciles must not reopen it");
        Check(ensembles.GetPaneBoundaries()!=weights,
            "Dragging beside collapsed Deciles did not resize the nearest expanded panes");
        weights=ensembles.GetPaneBoundaries();
        for(int i=0;i<4;i++)if(!ensembles.GetCollapsedPanes()[i])
            canvas.Children.OfType<Button>().ElementAt(i).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(ensembles.GetCollapsedPanes().All(c=>c),"All pane headers must remain available");
        Frame("ensemble_all_collapsed",900,800,ensembles);
        ensembles.SetCollapsedPanes(new bool[4]);
        Frame("ensemble_restored",1500,920,ensembles);
        Check(ensembles.GetPaneBoundaries()==weights,"Restore must preserve original proportions");

        TradingEnsembleSeries sourceSeries=testSeries["GPU-ZZ1"];
        var staleSeries=new TradingEnsembleSeries("GPU-ZZ1",
            sourceSeries.Points.Take(sourceSeries.Points.Count-1).ToArray(),
            new[]{new TradingForecastPoint(inputs[^1].Date,new double[]{40,45,50,55,60},true)},
            sourceSeries.ModelCount);
        ensembles.SetData(new Dictionary<string,TradingEnsembleSeries>{{"GPU-ZZ1",staleSeries}},prices,technical);
        ensembles.SetPackages(new[]{"GPU-ZZ1"});
        ensembles.SetViewport(inputs[^20].Date,inputs[^1].Date);
        ensembles.SetTargetActivePositions(new Dictionary<DateTime,TradingActivePosition>
        {
            [inputs[^2].Date]=new(5,50)
        });
        ensembles.SetActualActivePositions(new Dictionary<DateTime,TradingActivePosition>
        {
            [inputs[^2].Date]=new(3,30)
        });
        Call(ensembles,"RenderSeries");
        int staleFutureIndex=Field<int>(ensembles,"_futureDateIndex");
        IReadOnlyList<DateTime> staleDates=Field<IReadOnlyList<DateTime>>(ensembles,"_dates");
        Check(staleDates.Contains(inputs[^1].Date.Date) &&
              (staleFutureIndex<0 || staleDates[staleFutureIndex].Date>inputs[^1].Date.Date),
            "A newly downloaded SPY candle must stay a real date even when ensemble data ends one bar earlier");
        Check(!canvas.Children.OfType<TextBlock>().Any(text=>text.Text.StartsWith("Без люстры:",StringComparison.Ordinal)),
            "The Last signal/held label must not reuse a previous date when the latest real date has no position");

        DateTime nextForecastDate=inputs[^1].Date.AddDays(1);
        while(nextForecastDate.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            nextForecastDate=nextForecastDate.AddDays(1);
        var forecastSeries=staleSeries with
        {
            Forecasts=new[]{new TradingForecastPoint(nextForecastDate,new double[]{40,45,50,55,60},true)}
        };
        ensembles.SetData(new Dictionary<string,TradingEnsembleSeries>{{"GPU-ZZ1",forecastSeries}},prices,technical);
        Call(ensembles,"RenderSeries");
        int futureDateIndex=Field<int>(ensembles,"_futureDateIndex");
        Check(futureDateIndex>=0 &&
              Field<IReadOnlyList<DateTime>>(ensembles,"_dates")[futureDateIndex].Date==nextForecastDate.Date,
            "Only a date strictly after the latest SPY candle may occupy the forecast slot");

        int calculationGeneration=Field<int>(surface,"_tradingEnsembleCalculationGeneration");
        Set(surface,"_tradingEnsembleCalculationStarted",true);
        Call(surface,"InvalidateTradingEnsembleResults");
        Check(!Field<bool>(surface,"_tradingEnsembleCalculationStarted") &&
              Field<int>(surface,"_tradingEnsembleDataGeneration")==-1 &&
              Field<int>(surface,"_tradingEnsembleCalculationGeneration")==calculationGeneration+1 &&
              Field<IReadOnlyDictionary<string,TradingEnsembleSeries>>(surface,"_tradingEnsembles").Count==0,
            "Recalculate invalidation must cancel stale ensemble state and allow a clean retry");
        Console.WriteLine("RulesSwitchUI passed: full window layouts at 100/125%, shared navigation, pinned cursor, model selection, bold runs, missing data and collapse/restore.");
        Environment.Exit(0);
    }

    static void CheckChandelierSimulation()
    {
        DateTime latestSignalDate=new(2026,12,10);
        DateTime projectedStopDate=new(2026,12,11);
        Check(BreezeWindow.TradingActiveStopPlanDate(latestSignalDate,
                  new[]{latestSignalDate,projectedStopDate})==projectedStopDate &&
              BreezeWindow.TradingActiveStopPlanDate(latestSignalDate,
                  new[]{latestSignalDate}) is null,
            "Only a projected Stop after the latest signal date may be labelled active");
        Check(BreezeWindow.TradingPositionPlanSignalDate(latestSignalDate,
                  new[]{latestSignalDate.AddDays(-1),latestSignalDate},
                  new[]{latestSignalDate.AddDays(-1),latestSignalDate})==latestSignalDate,
            "The next-session plan must use the post-Stop position from the latest signal date");

        DateTime first=new(2026,1,5);
        var prices=new[]
        {
            new PricePoint(first,100,100,99,100,1),
            new PricePoint(first.AddDays(1),100,110,100,109,1),
            new PricePoint(first.AddDays(2),100,102,99,101,1),
            new PricePoint(first.AddDays(3),101,102,100,101,1),
            new PricePoint(first.AddDays(4),102,104,101,103,1),
            new PricePoint(first.AddDays(5),103,105,102,104,1)
        };
        var points=prices.Select(p=>new TradingEnsemblePoint(p.Date,100,
            Enumerable.Repeat(100.0,10).ToArray())).ToArray();
        var series=new TradingEnsembleSeries("test",points,Array.Empty<TradingForecastPoint>(),10);
        TradingChandelierResult result=TradingChandelierSimulation.Run(prices,series,0,5,
            TradingActiveMode.QuantumEnsembles,3000);
        double expectedStop=110*(1.0-TradingChandelierSimulation.StopPercent/100.0);
        Check(result.StopsByDate[first.AddDays(2)].Count==10 &&
              result.StopsByDate[first.AddDays(2)].All(value=>Math.Abs(value-expectedStop)<1e-9),
            "A dated chandelier marker must show the order prepared on the previous bar");
        Check(result.ExecutedStopsByDate[first.AddDays(2)].Count==10 &&
              result.ExecutedStopsByDate[first.AddDays(2)].All(value=>Math.Abs(value-100.0)<1e-9),
            "A gap below the chandelier must record the opening price as the actual fill");
        Check(result.ExecutionDetailsByDate[first.AddDays(2)].Count==10 &&
              result.ExecutionDetailsByDate[first.AddDays(2)].All(item=>
                  Math.Abs(item.StopLevel-expectedStop)<1e-9 &&
                  Math.Abs(item.ExecutionPrice-100.0)<1e-9),
            "Execution details must retain both the armed stop and the gap fill price");
        Check(!result.StopsByDate.ContainsKey(first.AddDays(1)) &&
              !result.StopsByDate.ContainsKey(first.AddDays(3)) &&
              !result.StopsByDate.ContainsKey(first.AddDays(4)) &&
              result.StopsByDate[first.AddDays(5)].Count==10,
            "A stop exit must skip D+1, re-enter on the following bar and activate its new stop one bar later");
        Check(result.HeldQuantityByDate[first]==0 &&
              result.HeldQuantityByDate[first.AddDays(1)]==10 &&
              result.HeldQuantityByDate[first.AddDays(2)]==0 &&
              result.HeldQuantityByDate[first.AddDays(3)]==0 &&
              result.HeldQuantityByDate[first.AddDays(4)]==10,
            "Actual held quantities must reflect the stop exit and the skipped re-entry bar");
        Check(result.ProtectedTargetBySignalDate[first]==10 &&
              result.ProtectedTargetBySignalDate[first.AddDays(1)]==10 &&
              result.ProtectedTargetBySignalDate[first.AddDays(2)]==0 &&
              result.ProtectedTargetBySignalDate[first.AddDays(3)]==10 &&
              result.ProtectedTargetBySignalDate[first.AddDays(4)]==10,
            "Protected signal targets must match raw signals except on the stop date that blocks the next opening");
        double expectedNextStop=105*(1.0-TradingChandelierSimulation.StopPercent/100.0);
        Check(result.NextBarStops.Count==10 &&
              result.NextBarStops.All(value=>Math.Abs(value-expectedNextStop)<1e-9),
            "The latest close must expose the already known chandelier level for the next trading session");
        Check(double.IsFinite(result.ProfitPercent),"Chandelier simulation Profit must be finite");
        double rawProfit=BreezeWindow.CalculateModeProfitWithoutChandelierPercent(
            prices,series,0,5,TradingActiveMode.QuantumEnsembles);
        Check(Math.Abs(rawProfit-(40.0/3000.0*100.0))<1e-9 &&
              Math.Abs(rawProfit-result.ProfitPercent)>1e-9,
            "Efficiency Profit must use next-open position changes without chandelier exits");

        var partialPoints=new[]
        {
            new TradingEnsemblePoint(prices[0].Date,50,Enumerable.Repeat(50.0,10).ToArray()),
            new TradingEnsemblePoint(prices[1].Date,100,Enumerable.Repeat(100.0,10).ToArray()),
            new TradingEnsemblePoint(prices[2].Date,100,Enumerable.Repeat(100.0,10).ToArray())
        };
        var partialSeries=new TradingEnsembleSeries("partial",partialPoints,
            Array.Empty<TradingForecastPoint>(),10);
        TradingChandelierResult partial=TradingChandelierSimulation.Run(prices,partialSeries,0,2,
            TradingActiveMode.ProportionalEnsembles,3000);
        Check(partial.HeldQuantityByDate[prices[1].Date]==5 &&
              partial.HeldQuantityByDate[prices[2].Date]==5,
            "Actual held quantities must retain the five newer lots after a partial stop exit");
        Check(partial.ProtectedTargetBySignalDate[prices[0].Date]==5 &&
              partial.ProtectedTargetBySignalDate[prices[1].Date]==10 &&
              partial.ProtectedTargetBySignalDate[prices[2].Date]==5,
            "Protected targets must stay on signal dates and reflect the partial stop re-entry lock");

        var noStopPrices=Enumerable.Range(0,5).Select(index=>
            new PricePoint(first.AddDays(index),100+index,101+index,100+index,101+index,1)).ToArray();
        var noStopPoints=noStopPrices.Select((price,index)=>new TradingEnsemblePoint(price.Date,
            35+index*10,Enumerable.Range(0,10).Select(decile=>decile<index+2?60.0:40.0).ToArray())).ToArray();
        var noStopSeries=new TradingEnsembleSeries("all-modes",noStopPoints,
            Array.Empty<TradingForecastPoint>(),600);
        foreach(TradingActiveMode mode in Enum.GetValues<TradingActiveMode>())
        {
            TradingChandelierResult noStop=TradingChandelierSimulation.Run(noStopPrices,noStopSeries,0,4,mode,3000);
            Check(noStopPoints.All(point=>
                    noStop.ProtectedTargetBySignalDate[point.Date]==
                    BreezeWindow.TradingDesiredQuantity(point,mode,noStopSeries.ModelCount)),
                $"Protected targets must equal raw same-date signals without stop/re-entry events in {mode}");
        }
        var reductionPrices=Enumerable.Range(0,4).Select(index=>
            new PricePoint(first.AddDays(index),100+index,101+index,100+index,101+index,1)).ToArray();
        double[][] reductionDeciles=
        [
            Enumerable.Repeat(60.0,10).ToArray(),
            Enumerable.Range(0,10).Select(index=>index<9?60.0:40.0).ToArray(),
            Enumerable.Range(0,10).Select(index=>index<7?60.0:40.0).ToArray(),
            Enumerable.Range(0,10).Select(index=>index<7?60.0:40.0).ToArray()
        ];
        var reductionSeries=new TradingEnsembleSeries("reductions",
            reductionPrices.Select((price,index)=>new TradingEnsemblePoint(
                price.Date,reductionDeciles[index].Average(),reductionDeciles[index])).ToArray(),
            Array.Empty<TradingForecastPoint>(),10);
        TradingChandelierResult reductions=TradingChandelierSimulation.Run(
            reductionPrices,reductionSeries,0,3,TradingActiveMode.IndependentDeciles,3000);
        Check(reductions.HeldQuantityByDate[reductionPrices[1].Date]==10 &&
              reductions.HeldQuantityByDate[reductionPrices[2].Date]==9 &&
              reductions.HeldQuantityByDate[reductionPrices[3].Date]==7,
            "Normal reductions must execute at the following opening");
        Check(reductions.StopsByDate[reductionPrices[2].Date].Count==9 &&
              reductions.StopsByDate[reductionPrices[3].Date].Count==7,
            "Normal reductions must preserve chandelier orders for every remaining lot");
        Console.WriteLine("Chandelier simulation: 3.75% rising stop, gap execution and one-bar re-entry delay passed.");
    }

    static void CheckRealEnsembleProfit(string root)
    {
        if (string.Equals(Environment.GetEnvironmentVariable("BREEZE_SKIP_REAL_ENSEMBLE_AUDIT"), "1",
                StringComparison.Ordinal)) return;
        string audit=Path.Combine(root,"research/ensemble_fix_20261102");
        string results=Path.Combine(audit,"result-short.json");
        if(!File.Exists(results)) return; // Optional local packages, never required on other machines.
        using var report=System.Text.Json.JsonDocument.Parse(File.ReadAllText(results));
        var history=File.ReadLines(@"D:\fear_greed_close\Breeze\SPY.csv").Skip(1).Select(line=>
        {
            string[] c=line.Split(',');
            return new PricePoint(DateTime.Parse(c[0],CultureInfo.InvariantCulture),
                double.Parse(c[1],CultureInfo.InvariantCulture),double.Parse(c[2],CultureInfo.InvariantCulture),
                double.Parse(c[3],CultureInfo.InvariantCulture),double.Parse(c[4],CultureInfo.InvariantCulture),
                double.Parse(c[5],CultureInfo.InvariantCulture));
        }).ToList();
        int start=history.FindIndex(p=>p.Date>=new DateTime(2018,7,15));
        var profitMethod=typeof(BreezeWindow).GetMethod("CalculateModeProfitPercent",BindingFlags.NonPublic|BindingFlags.Static)!;
        foreach(var row in report.RootElement.EnumerateArray())
        {
            string key=row.GetProperty("Key").GetString()!;
            var points=File.ReadLines(Path.Combine(audit,key+"-validated-series.csv")).Skip(1).Select(line=>
            {
                string[] c=line.Split(',');
                return new TradingEnsemblePoint(DateTime.Parse(c[0],CultureInfo.InvariantCulture),
                    double.Parse(c[1],CultureInfo.InvariantCulture),c.Skip(2).Select(s=>double.Parse(s,CultureInfo.InvariantCulture)).ToArray());
            }).ToArray();
            var series=new TradingEnsembleSeries(key,points,Array.Empty<TradingForecastPoint>(),row.GetProperty("Count").GetInt32());
            Type modeType=typeof(BreezeWindow).Assembly.GetType("BreezeVL.TradingActiveMode")!;
            int end=history.FindLastIndex(p=>p.Date.Date<=points[^1].Date.Date);
            foreach(string modeName in new[]{"IndependentDeciles","ProportionalEnsembles"})
            {
                object mode=Enum.Parse(modeType,modeName);
                double actual=(double)profitMethod.Invoke(null,new object[]{history,series,start,end,mode})!;
                Check(double.IsFinite(actual),
                    $"{key} mode {modeName}: chandelier Profit must remain finite");
            }
        }
        Console.WriteLine("Real ensemble Profit: all package ledgers remain finite with the permanent 3.75% chandelier and one-bar re-entry delay.");
    }
}
