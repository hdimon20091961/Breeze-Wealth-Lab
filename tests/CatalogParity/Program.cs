using WealthLab.Core;
using System.IO;
using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var dll = Path.GetFullPath(args[0]);
var output = Path.GetFullPath(args[1]);
AssemblyLoadContext.Default.Resolving += (context, name) =>
{
    string path = Path.Combine(@"C:\Program Files\Quantacula, LLC\WealthLab 8", name.Name + ".dll");
    return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
};
var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(dll);
var flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
var r1 = assembly.GetType("BreezeVL.ResearchHoldConfidenceCalculator", true)!;
var r2 = assembly.GetType("BreezeVL.Rules2HoldConfidenceCalculator", true)!;
var sizing = assembly.GetType("BreezeVL.ModelPositionSizing", true)!;
var pointType = assembly.GetType("BreezeVL.HoldConfidencePoint", true)!;
var target = sizing.GetMethod("TargetContracts", flags, null, [pointType], null)!;
var properties = new[] { "Date", "Value", "RawValue", "EntryThreshold", "ExitThreshold",
    "ScoreBeforeStockDrawdowns", "TrendComponent", "BreadthComponent", "PhaseComponent",
    "VolatilityComponent", "ContangoComponent", "ZweigComponent", "TitanicPenalty", "ShockPenalty" };
using var writer = new StreamWriter(output);
var spy = File.ReadLines(@"D:\fear_greed_close\Breeze\SPY.csv").Skip(1).Select(line => line.Split(',')).ToArray();
var dates = spy.Select(row => DateTime.Parse(row[0], CultureInfo.InvariantCulture)).ToArray();
Type TypeOf(string name) => assembly.GetType("BreezeVL." + name, true)!;
object Create(string name, params object?[] values) => Activator.CreateInstance(TypeOf(name), values)!;
Array CreateArray(string name, Func<int, object> factory)
{
    Array values = Array.CreateInstance(TypeOf(name), dates.Length);
    for (int i = 0; i < dates.Length; i++) values.SetValue(factory(i), i);
    return values;
}
var stage = TypeOf("NasdaqRepairStage");
var repair = Create("NasdaqRepairSeries", 25.0, 30.0, 70.0, 75.0, 3, 1, 96,
    CreateArray("NasdaqRepairPoint", i =>
    {
        int age = i % 120;
        return Create("NasdaqRepairPoint", dates[i], 75.0, 75.0, age == 0, age == 0,
            Enum.ToObject(stage, age < 96 ? 2 : 0), age < 96 ? age : -1,
            age < 96 ? dates[i-age] : null, 1, false, null);
    }));
var scoreVxn = TypeOf("VxnReversalCalculator").GetMethod("ScoreValueForAge", flags)!;
var vxn = Create("VxnReversalSeries", "synthetic", "", CreateArray("VxnReversalPoint", i =>
{
    int age = i % 23;
    double multiplier = i / 23 % 2 == 0 ? 1 : .5;
    double score = (double)scoreVxn.Invoke(null, [age, multiplier])!;
    return Create("VxnReversalPoint", dates[i], true, 25.0, age == 0, age < 11, age, score);
}));
var stocks = dates.Select((date, index) => (date,index)).ToDictionary(x => x.date, x => x.index % 4);
// Read local daily provider snapshots without invoking Wealth-Lab or updating any price files.
BarHistory ReadQx(string provider, string symbol, int recordBytes)
{
    string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WealthLab8", provider, "Daily", symbol + ".QX");
    byte[] bytes = File.ReadAllBytes(file);
    int offset = Enumerable.Range(4, Math.Min(bytes.Length - 8, 1024)).Single(i =>
    {
        int count = BitConverter.ToInt32(bytes, i);
        return count > 0 && (long)count * recordBytes + i + 4 == bytes.Length;
    }) + 4;
    var bars = new BarHistory(symbol, HistoryScale.Daily);
    for (int i = offset; i < bytes.Length; i += recordBytes)
    {
        DateTime date = new(BitConverter.ToInt64(bytes, i));
        bars.Add(date, BitConverter.ToDouble(bytes, i+8), BitConverter.ToDouble(bytes, i+16),
            BitConverter.ToDouble(bytes, i+24), BitConverter.ToDouble(bytes, i+32), BitConverter.ToDouble(bytes, i+40));
    }
    return bars;
}
var advances = ReadQx("WealthData", "$NASDAQ_ADVN", 48);
var declines = ReadQx("WealthData", "$NASDAQ_DECLN", 48);
var actualRepair = TypeOf("NasdaqRepairCalculator").GetMethod("Calculate", flags)!.Invoke(null, [advances, declines, dates])!;
var qqq = ReadQx("WealthData", "QQQ", 48);
Array qqqPoints = Array.CreateInstance(TypeOf("PricePoint"), qqq.Count);
for (int i = 0; i < qqq.Count; i++)
    qqqPoints.SetValue(Create("PricePoint", qqq.DateTimes[i], qqq.Open[i], qqq.High[i], qqq.Low[i], qqq.Close[i], qqq.Volume[i]), i);
var qqqPrices = Create("PriceSeries", "QQQ", qqqPoints);
var vxnBars = ReadQx("Yahoo! Finance", "^VXN", 56);
var vxnHistory = Create("VxnHistoryLoadResult", vxnBars, "Yahoo! Finance", "");
var actualVxn = TypeOf("VxnReversalCalculator").GetMethod("Calculate", flags)!.Invoke(null, [vxnHistory, dates, qqqPrices])!;
var actualStocks = File.ReadLines(@"D:\fear_greed_close\Breeze\rules1_sp500_stock_drawdowns.csv").Skip(1)
    .Select(row => row.Split(',')).ToDictionary(row => DateTime.Parse(row[0]), row => int.Parse(row[2]));
foreach (int profile in Enumerable.Range(0, 3))
foreach (int model in new[] { 1, 2, 3, 4 })
{
    bool rules1 = model != 2;
    string label = model switch { 2 => "Rules2", 3 => "Rules1Synthetic", 4 => "Rules1WithActualAdapters", _ => "Rules1" };
    object?[] parameters = model == 1 ? [profile, null, null, null, null, null, null] :
        model == 3 ? [profile, repair, vxn, null, null, null, stocks] :
        model == 4 ? [profile, actualRepair, actualVxn, null, null, null, actualStocks] : [profile, null, null];
    var type = rules1 ? r1 : r2;
    if (!(bool)type.GetMethod("TryCalculate", flags)!.Invoke(null, parameters)!)
        throw new InvalidOperationException($"{label}: {parameters[rules1 ? 4 : 2]}");
    object series = parameters[rules1 ? 3 : 1]!;
    var points = (IEnumerable)series.GetType().GetProperty("Points")!.GetValue(series)!;
    int count = 0;
    foreach (object point in points)
    {
        writer.WriteLine($"{label},{profile}," + string.Join(",", properties.Select(p =>
            pointType.GetProperty(p)!.GetValue(point) switch
            {
                DateTime date => date.ToString("yyyy-MM-dd"),
                double value => value.ToString("R", CultureInfo.InvariantCulture),
                object value => value.ToString(),
                _ => ""
            })) + "," + target.Invoke(null, [point]));
        count++;
    }
    Console.WriteLine($"{label} profile {profile}: {count} dates");
}



// Recovery on the same recorded SPY history, at every supported slider value.
Array prices = CreateArray("PricePoint", i => Create("PricePoint", dates[i],
    double.Parse(spy[i][1]), double.Parse(spy[i][2]), double.Parse(spy[i][3]),
    double.Parse(spy[i][4]), double.Parse(spy[i][5])));
object priceSeries = Create("PriceSeries", "SPY", prices);
Type recoveryType = TypeOf("Sp500Recovery");
var recoveryBuild = recoveryType.GetMethod("Build", flags)!;
string[] recoveryProperties = ["Date", "Gain3", "Gain4", "Gain5", "Rsi", "Entry", "Signal", "Holding", "Stage", "Held",
    "Activation", "FloorDate", "EntryPrice", "FloorPrice", "Stop", "TakeProfit"];
foreach (int step in Enumerable.Range(16, 9))
{
    var days = (IEnumerable)recoveryBuild.Invoke(null, [priceSeries, step / 4.0, null, null, null])!;
    foreach (object pair in days)
    {
        object day = pair.GetType().GetProperty("Value")!.GetValue(pair)!;
        writer.WriteLine($"Recovery,{step}," + string.Join(",", recoveryProperties.Select(p =>
            day.GetType().GetProperty(p)!.GetValue(day) switch
            {
                DateTime date => date.ToString("yyyy-MM-dd"),
                double value => value.ToString("R", CultureInfo.InvariantCulture),
                object value => value.ToString(),
                _ => ""
            })));
    }
}
