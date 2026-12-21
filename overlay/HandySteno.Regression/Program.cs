using System.Text;
using HandySteno.Regression;

// One scenario in one theme. scripts/regression.py starts many of them and puts the results together.
Console.OutputEncoding = Encoding.UTF8;
string Value(string name, string usual) => Array.IndexOf(args, name) is var at and >= 0 && at + 1 < args.Length ? args[at + 1] : usual;
if (args.Length == 0 || !Scenarios.All.TryGetValue(args[0], out var play))
{
    Console.WriteLine("Сценарии: " + string.Join(", ", Scenarios.All.Keys));
    return args is ["--list"] ? 0 : 2;
}
// --visible: on the usual desktop, to look with one's own eyes.
if (!args.Contains("--here") && !args.Contains("--visible")) return HiddenDesktop.RunSelf(args, TimeSpan.FromMinutes(4));
var size = Value("--size", "1180x780").Split('x').Select(int.Parse).ToArray();
return Scenarios.Run(play, new(Value("--app", ""), Value("--out", ""), Value("--theme", "light"), size[0], size[1]));
