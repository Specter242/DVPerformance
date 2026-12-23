using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Performance;

// known.exe MANAGED [KNOWN.CS]: compares the marks in Known.cs with the game's assemblies, and writes them there if asked.
internal static class Program
{
    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            var file = Path.Combine(args[0], new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        };
        var changed = 0;
        var source = args.Length > 1 ? File.ReadAllText(args[1]) : null;
        foreach (var m in Known.Methods)
        {
            var now = Known.Mark(m[1], m[2], m[3]);
            if (now == m[4])
                continue;
            changed++;
            Console.WriteLine($"{m[0]}: {m[2]}.{m[3]} {(m[4] == "" ? "new" : m[4])} -> {now}");
            string Row(string mark) => "new[] { " + string.Join(", ", m.Take(4).Concat(new[] { mark }).Select(s => $"\"{s}\"")) + " }";
            source = source?.Replace(Row(m[4]), Row(now));
        }
        if (source != null)
            File.WriteAllText(args[1], source);
        Console.WriteLine($"{Known.Methods.Length} methods, {changed} changed");
        return changed == 0 || source != null ? 0 : 1;
    }
}
