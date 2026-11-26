using SlimCs;

if (args.Length > 1 && args[0] == "--dis")
{
    // slimcs --dis <file>: print bytecode
    Console.Write(SlimScript.Parse(File.ReadAllText(args[1])).Disassemble());
    return;
}

if (args.Length > 0)
{
    // slimcs <file>: run a script file
    Print(SlimScript.Run(File.ReadAllText(args[0])));
    return;
}

Console.WriteLine("SlimCs REPL  (:q to quit)");
while (true)
{
    Console.Write("> ");
    var line = Console.ReadLine();
    if (line is null || line == ":q") break;
    if (line.Length == 0) continue;
    try { Print(SlimScript.Run(line)); }
    catch (Exception e) { Console.WriteLine($"error: {e.Message}"); }
}

static void Print(object? value)
{
    if (value is not null) Console.WriteLine(value);
}
