if (args.Length == 0 || args is ["--help"] or ["-h"])
{
    Console.WriteLine("Gubb.Demos runs named, paced Gubb demonstrations.");
    Console.WriteLine("Usage: Gubb.Demos --list");
    Console.WriteLine("No demonstrations are available yet.");
    return 0;
}

if (args is ["--list"])
{
    Console.WriteLine("Available demonstrations: none");
    return 0;
}

Console.Error.WriteLine("No demonstrations are available yet. Use --help or --list.");
return 2;
