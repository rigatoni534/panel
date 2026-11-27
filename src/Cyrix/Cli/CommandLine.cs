namespace Cyrix.Cli;

public enum AppMode
{
    Default,
    Server,
    Client,
}

public sealed class CommandLineOptions
{
    public AppMode Mode { get; init; }

    public bool Gui { get; init; }

    public bool Setup { get; init; }

    public bool ShowHelp { get; init; }

    public bool ShowVersion { get; init; }
}

public static class CommandLine
{
    public static CommandLineOptions Parse(string[] args)
    {
        var mode = AppMode.Default;
        var gui = false;
        var setup = false;
        var help = false;
        var version = false;

        foreach (var raw in args)
        {
            switch (raw.Trim().ToLowerInvariant())
            {
                case "--server":
                case "-s":
                    mode = AppMode.Server;
                    break;
                case "--client":
                case "-c":
                    mode = AppMode.Client;
                    break;
                case "--gui":
                case "-g":
                    gui = true;
                    break;
                case "--setup":
                    setup = true;
                    break;
                case "--help":
                case "-h":
                case "/?":
                    help = true;
                    break;
                case "--version":
                case "-v":
                    version = true;
                    break;
            }
        }

        return new CommandLineOptions
        {
            Mode = mode,
            Gui = gui,
            Setup = setup,
            ShowHelp = help,
            ShowVersion = version,
        };
    }
}
