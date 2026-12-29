// Self-check of the engine-independent code against a real installation.
// dotnet run --project tests/core -- "C:/path/to/Dominion Wars" [filter]
using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using DW.Formats;

var data = new GameData(args[0]);
int failed = 0;
// every public static method "void X(GameData)" of a class named *Tests is a test
foreach (var m in Assembly.GetExecutingAssembly().GetTypes().Where(t => t.Name.EndsWith("Tests"))
             .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)))
{
    string name = m.DeclaringType!.Name + "." + m.Name;
    if (args.Length > 1 && !name.Contains(args[1], StringComparison.OrdinalIgnoreCase)) continue;
    var sw = Stopwatch.StartNew();
    try { m.Invoke(null, [data]); Console.WriteLine($"ok   {name} ({sw.ElapsedMilliseconds} ms)"); }
    catch (TargetInvocationException e) { failed++; Console.WriteLine($"FAIL {name}: {e.InnerException}"); }
}
return failed == 0 ? 0 : 1;

static class Check
{
    public static void That(bool ok, string what) { if (!ok) throw new Exception(what); }
}
