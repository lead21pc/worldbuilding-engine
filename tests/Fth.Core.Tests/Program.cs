using System.Diagnostics;
using Fth.Core;
using Fth.Core.Tests;

Console.OutputEncoding = new System.Text.UTF8Encoding(false);
if (args.Length > 0 && args[0] == "--worker")
    return Workers.Run(args[1..]);
if (args.Length > 0 && args[0] == "--fake-claude")
    return FakeClaude.Run(args[1..]);
if (args.Length > 0 && args[0] == "--update-control-hashes")
    return ControlFiles.UpdateHashes();
Directory.CreateDirectory(Fixture.TemporaryDirectory);
if (args.Length > 1 && args[0] == "--live")
    return LiveCases.Run(args[1..]);
var only = args.Contains("--only") ? args.ElementAtOrDefault(Array.IndexOf(args, "--only") + 1) : null;
var cases = new List<(string Group, string Name, Action Run)>();
void Add(string group, string name, Action run)
{
    var caseName = System.Text.RegularExpressions.Regex.Replace(name, "([a-z0-9])([A-Z])", "$1_$2").Replace('-', '_').ToLowerInvariant();
    cases.Add((group, caseName, run));
}

ProtocolTests.Register(Add);
EvidenceTests.Register(Add);
StateTests.Register(Add);
DurabilityTests.Register(Add);
CanonTests.Register(Add);
ModelTests.Register(Add);
PrivateControlTests.Register(Add);
ConventionsTests.Register(Add);
var selected = cases.Where(testCase => only is null || (testCase.Group + "/" + testCase.Name).Contains(only,
    StringComparison.OrdinalIgnoreCase)).ToArray();
if (selected.Length == 0)
{
    Console.WriteLine("FAIL: No matching test cases.");
    return 2;
}

var pass = 0;
var fail = 0;
var skip = 0;
var timer = Stopwatch.StartNew();
var outputLock = new object();
Parallel.ForEach(selected, new ParallelOptions { MaxDegreeOfParallelism = 3 }, testCase =>
{
    try
    {
        testCase.Run();
        lock (outputLock)
        {
            pass++;
            Console.WriteLine("PASS " + testCase.Group + "/" + testCase.Name);
        }
    }
    catch (Skip exception)
    {
        lock (outputLock)
        {
            skip++;
            Console.WriteLine("SKIP " + testCase.Group + "/" + testCase.Name + ": " + exception.Message);
        }
    }
    catch (Exception exception)
    {
        lock (outputLock)
        {
            fail++;
            Console.WriteLine("FAIL " + testCase.Group + "/" + testCase.Name + ": " + exception);
        }
    }
});
Console.WriteLine($"PASS={pass} FAIL={fail} SKIP={skip}; {timer.Elapsed.TotalSeconds:F2}s");
return fail == 0 ? 0 : 1;
